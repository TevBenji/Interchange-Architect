// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// The search (PRD FR-13): enumerate every design the grammar allows, solve each one's geometry and levels (in parallel;
    /// each result kept by its index, so the outcome never depends on timing), score the ones that solve, sort them by score,
    /// then by key, then by a hash of key and seed, and build the best few in full: graded ground, pieces, the rule check.
    /// The best that passes every rule is the plan; the next ones are its alternatives.
    /// </summary>
    internal static class Search
    {
        public const int Alternatives = 3;

        /// <summary>Time spent building layouts and solving levels, summed over threads (for the tests' timing report).</summary>
        internal static long BuildTicks, LevelTicks;

        internal sealed class Result
        {
            public Design Design;
            public Layout Layout;
            public List<Crossing> Crossings;
            public float[] Metrics;
            public float Score;
            public string Failure;
            public uint Tie;

            /// <summary>Turns the design leaves out (design movement indices) and why.</summary>
            public List<(int Movement, string Reason)> LeftOut = new List<(int, string)>();

            /// <summary>The design built in full and the rules it breaks, kept once something needed them (<see cref="Checked"/>).</summary>
            public InterchangePlan Built;
            public List<string> Broken;
        }

        /// <summary>A solved design built in full and checked against every rule, once: the picker and the choice share it.</summary>
        internal static InterchangePlan Checked(Site site, PlanRequest request, Result result, List<Movement> movements, out List<string> broken)
        {
            if (result.Built == null)
            {
                var built = Materialise(site, result, movements, out var checkedRules);
                var found = checkedRules != null && ReferenceEquals(request, site.Request) ? checkedRules : Rules.Check(request, built);
                // A deck whose banks reach both its ends is laid on the terrain by the game, down onto the road below (two
                // carriageways crossed side by side, his 30 November site): built once more with the banks held back from its ends.
                if (site.Request.ShapeGround && result.Crossings != null && found.Exists(GroundedDeck))
                {
                    Levels.MarkBridges(result.Layout, result.Crossings, openBanks: true);
                    var opened = Materialise(site, result, movements, out _, false);
                    var openedFound = Rules.Check(request, opened);
                    if (openedFound.Count < found.Count) { built = opened; found = openedFound; }
                    else Levels.MarkBridges(result.Layout, result.Crossings);
                }
                // A wide street's bridge: each pillar's beam reaches back over the street's own lower pieces (his 36 m streets,
                // 1 December): built once more with the street's pieces spaced past their pillars.
                // Only a street's pieces are spaced so (Pieces.Emit): a design without one is never built again for it.
                if (!result.Layout.SpaceStreetPillars && found.Exists(PillarOnRoad) && result.Layout.Strands.Exists(strand => Modes.IsStreet(strand.Class)))
                {
                    result.Layout.SpaceStreetPillars = true;
                    var spaced = Materialise(site, result, movements, out _, false);
                    var spacedFound = Rules.Check(request, spaced);
                    if (spacedFound.Count < found.Count) { built = spaced; found = spacedFound; }
                    else result.Layout.SpaceStreetPillars = false;
                }
                result.Broken = found;
                result.Built = built;
            }
            broken = result.Broken;
            return result.Built;
        }

        private static bool PillarOnRoad(string broken) => broken.Contains("would stand on a road below");

        private static bool GroundedDeck(string broken) =>
            broken.Contains("laid on the ground at both ends") || (broken.Contains(" on the ground at ") && broken.Contains(" passes over a "));

        /// <summary>What a left-out turn costs in the score: a design that serves every turn always wins.</summary>
        private const float LeftOutCost = 500f;

        public static void Run(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            var site = new Site(request, considerArterials: true);
            site.ReadLegs();
            plan.Frames = site.FrameCount;
            bool picking = Picker.Picking(request);
            if (Network.Needed(request, site))
            {
                Picker.Record(site, request, plan, null, null);
                if (picking) Picker.Refuse(plan, request); else Network.Run(request, plan, cancel);
                return;
            }
            plan.Messages.AddRange(site.Messages);
            plan.Movements.Clear();
            plan.Movements.AddRange(Served(site));
            string ends = Planner.Count(request.Ends.Length, "open road end");
            if (site.Kind == SiteKind.None || site.Kind == SiteKind.Unsupported) Picker.Record(site, request, plan, null, null);
            switch (site.Kind)
            {
                case SiteKind.None:
                    plan.SummaryLine = ends + ": nothing to join.";
                    plan.Messages.Add("Draw the area over the open ends of at least two roads.");
                    return;
                case SiteKind.Unsupported:
                    plan.SummaryLine = ends + ": " + site.Description + ".";
                    plan.Messages.Add("This version joins three highways, two highways crossing, or a highway crossing a two-way road. Draw the area over those ends.");
                    return;
            }
            // A pick this kind of site can't take is settled on the first try: the tight and rebuilt tries needn't search again.
            if (picking && Picker.Settled(request)) { Picker.Fail(site, request, plan, ends, null, new List<string>()); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var results = Evaluate(site, cancel);
            plan.DesignsTried = results.Count;
            var solved = new List<Result>();
            foreach (var result in results) if (result.Failure == null) solved.Add(result);
            solved.Sort(Compare);
            plan.DesignsPassed = solved.Count;
            double geometrySeconds = clock.Elapsed.TotalSeconds;
            // The design picker: what fits here, then only the picked family's or recipe's designs from here on.
            Picker.Record(site, request, plan, results, solved, cancel);
            if (picking) solved = Picker.Picked(request, solved);
            var refused = new List<string>();
            var best = Choose(site, request, plan, solved, refused, cancel);
            plan.Messages.Add(string.Format("Timing: geometry {0:0.0} s, rules {1:0.0} s", geometrySeconds, clock.Elapsed.TotalSeconds - geometrySeconds));
            // Nothing serves every turn within the rules: on the tight try, the designs again, each allowed to leave out a turn
            // (then two) whose ramp can't fit.
            for (int leaveOut = 1; leaveOut <= 2 && best == null && site.Tight && !picking && (site.Kind == SiteKind.System3 || site.Kind == SiteKind.System4); leaveOut++)
            {
                site.MayLeaveOut = leaveOut;
                site.FourLegs = null;
                // The shapes real ones have (opposite left turns alike: stack, turbine, cloverleaf and their halves): a tenth of the designs.
                var partial = Evaluate(site, cancel, site.Kind == SiteKind.System4 ? Network.Symmetric : (Predicate<Design>)null);
                plan.DesignsTried += partial.Count;
                var partialSolved = new List<Result>();
                foreach (var result in partial) if (result.Failure == null && result.LeftOut.Count > 0) partialSolved.Add(result);
                partialSolved.Sort(Compare);
                best = Choose(site, request, plan, partialSolved, refused, cancel);
                if (best != null) { solved = partialSolved; plan.DesignsPassed += partialSolved.Count; }
                else if (partialSolved.Count == 0) results = partial;
            }

            if (best == null && site.Tight && !picking)
            {
                // None of the one-interchange designs fits all the legs at once, even on the tight try: the network's builder
                // tries smaller cores with the other legs joined by ramps of their own before anything is given up.
                var network = new InterchangePlan();
                network.Movements.AddRange(plan.Movements);
                Network.Run(request, network, cancel);
                // Only when it joins the highways: highways crossing with no way between them help nobody.
                int highwayLegs = 0;
                foreach (var leg in site.Legs) if (leg.Highway) highwayLegs++;
                bool joins = highwayLegs < 3 || (network.Metrics.TryGetValue("interchange", out float joined) && joined > 0f);
                // Three or four highways meeting: a network that leaves one of them unconnected isn't their interchange; saying
                // how much room the real one needs is more use (06:27:12 got a half cloverleaf with a highway left out).
                if ((site.Kind == SiteKind.System3 || site.Kind == SiteKind.System4) && network.Unconnected.Count > 0) joins = false;
                if (network.Buildable && joins)
                {
                    plan.Movements.Clear();
                    Copy(network, plan);
                    plan.Movements.AddRange(network.Movements);
                    // Streets that no grade-separated design fits still meet, at a plain junction: the plan says why, and what to do.
                    if (site.Kind == SiteKind.Street3 || site.Kind == SiteKind.Street4)
                    {
                        plan.AtGrade = true;
                        plan.Messages.Add("No street flyover, underpass or two-level roundabout fits here: " + StreetCause(results, refused)
                            + ". The streets meet at a plain junction instead; draw a bigger area, or end the streets further from where they meet, for a grade-separated one.");
                    }
                    plan.Messages.AddRange(network.Messages);
                    plan.Unconnected.AddRange(network.Unconnected);
                    plan.LeftOut.AddRange(network.LeftOut);
                    plan.Reason = network.Reason;
                    plan.SummaryLine = network.SummaryLine;
                    plan.DesignsTried = results.Count + network.DesignsTried;
                    plan.DesignsPassed = network.DesignsPassed;
                    return;
                }
            }
            if (best == null && picking) { Diagnose(plan, results, solved, refused); Picker.Fail(site, request, plan, ends, Short(site), refused); return; }
            if (best == null)
            {
                plan.SummaryLine = ends + ": no design fits.";
                Diagnose(plan, results, solved, refused);
                plan.Messages.Add(Short(site) ?? Explain(results, refused, site.Standards.Size));
                if (Steep(site) is string steep) plan.Messages.Add(steep);
                return;
            }
            Copy(best, plan);
            plan.Movements.Clear();
            plan.Movements.AddRange(best.Movements);
            plan.LeftOut.AddRange(best.LeftOut);
            plan.Messages.AddRange(best.Messages);
            plan.Reason = Reason(site, best, solved, request.Priority);
            plan.SummaryLine = Summary(ends, plan);
            // Next design shows an alternative's own text, so each carries the site's messages and its own summary.
            foreach (var alternative in plan.Alternatives)
            {
                alternative.Reason = Reason(site, alternative, solved, request.Priority);
                alternative.SummaryLine = Summary(ends, alternative);
                alternative.Messages.InsertRange(0, site.Messages);
            }
        }

        /// <summary>
        /// The best design that passes every rule built in full; then the next ones, each a different kind where there are
        /// enough kinds (Next design should show something new), filled up with the next best of any kind.
        /// </summary>
        /// <summary>A two-highway design with collector roads and both loops and flyovers (the cloverstack family).</summary>
        private static bool CollectorHybrid(Design design)
        {
            if (!design.Collectors) return false;
            int loops = design.Movements.Count(movement => movement.Form == RampForm.Loop);
            return loops > 0 && loops < 4;
        }

        private static InterchangePlan Choose(Site site, PlanRequest request, InterchangePlan plan, List<Result> solved, List<string> refused, CancellationToken cancel)
        {
            InterchangePlan best = null;
            var spare = new List<InterchangePlan>();
            var labels = new HashSet<string>();
            // The chosen plans that are loop-and-flyover hybrids with collector roads (the real-scale look, below).
            var hybrids = new HashSet<InterchangePlan>();
            int looked = 0;
            string gameRefused = null;
            foreach (var result in solved)
            {
                cancel.ThrowIfCancellationRequested();
                if (best != null && (best.Alternatives.Count >= Alternatives || looked >= 12)) break;
                string label = Label.Name(result.Layout, result.Design, (int)result.Metrics[(int)Term.Levels]);
                if (best != null && labels.Contains(label) && spare.Count >= Alternatives) continue;
                var built = Checked(site, request, result, plan.Movements, out var broken);
                if (broken.Count > 0)
                {
                    // Every rule a design broke, not only the first: the log's counts then say how often each rule bit
                    // (the first line stays the first design's first rule, which the picker's wording quotes).
                    foreach (string text in broken) refused.Add(result.Design.Key + ": " + text);
                    if (best == null) gameRefused ??= broken.Find(GameRefusal.Said);
                    continue;
                }
                if (CollectorHybrid(result.Design)) hybrids.Add(built);
                if (best != null) looked++;
                if (best == null) best = built;
                else if (labels.Contains(label)) spare.Add(built);
                else best.Alternatives.Add(built);
                labels.Add(label);
            }
            if (best != null)
                for (int i = 0; i < spare.Count && best.Alternatives.Count < Alternatives; i++) best.Alternatives.Add(spare[i]);
            if (best != null && site.Kind == SiteKind.System4 && request.Size >= 0.75f && !Picker.Picking(request)
                && !hybrids.Contains(best) && !best.Alternatives.Exists(hybrids.Contains))
            {
                // The real-scale look of two highways crossing (loops and flyovers fanning off collector roads beside each)
                // takes more land and bridges than the cheapest design: Next design always offers the best one that passes
                // (not while the player has picked a family: then Next design keeps to it). Every hybrid is looked at in turn
                // until one passes; each is built and checked once (Checked), and a newer request cancels the search.
                foreach (var result in solved)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!CollectorHybrid(result.Design)) continue;
                    var built = Checked(site, request, result, plan.Movements, out var broken);
                    if (broken.Count > 0) continue;
                    best.Alternatives.Add(built);
                    break;
                }
            }
            if (best != null) best.Alternatives.Sort((a, b) => a.Score.CompareTo(b.Score));
            // The plan says in plain words when a better-scoring design was left out because the game would refuse it.
            if (best != null && gameRefused != null) best.Messages.Add("A design that scored better was left out: " + gameRefused + ".");
            return best;
        }

        internal static string Summary(string ends, InterchangePlan plan) =>
            string.Format(CultureInfo.InvariantCulture, "{0}, {1}: {2}.", ends, Planner.Count(plan.Movements.Count, "way") + " through", plan.Label);

        /// <summary>The movements a plan serves: every way from one leg to another, U-turns back down the same road left out.</summary>
        internal static List<Movement> Served(Site site)
        {
            var served = new List<Movement>();
            var ends = site.Request.Ends;
            var leg = new int[ends.Length];
            for (int i = 0; i < leg.Length; i++) leg[i] = -1;
            foreach (var l in site.Legs) foreach (var carriage in new[] { l.In, l.Out }) if (carriage.End >= 0) leg[carriage.End] = l.Index;
            foreach (var movement in Movements.Between(ends))
                if (leg[movement.From] >= 0 && leg[movement.To] >= 0 && leg[movement.From] != leg[movement.To]) served.Add(movement);
            return served;
        }

        /// <summary>Every design of the site, solved and scored (internal so tests can see them all).</summary>
        internal static List<Result> Evaluate(Site site, CancellationToken cancel, Predicate<Design> keep = null)
        {
            var designs = Grammar.Enumerate(site);
            if (keep != null) designs = designs.FindAll(keep);
            var weights = Weights.For(site.Request.Priority);
            if (site.Kind == SiteKind.Service4 && site.Parts == null) site.Parts = Grammar.PrepareService(site, cancel);
            if (site.Kind == SiteKind.System4 && site.FourLegs == null && designs.Count > 0 && site.MayLeaveOut == 0) site.FourLegs = Grammar.PrepareFourLegs(site, designs[0], cancel);
            var results = new Result[designs.Count];
            site.ForCandidates(designs.Count, cancel, index => results[index] = Solve(site, designs[index], weights, cancel));
            cancel.ThrowIfCancellationRequested();
            return new List<Result>(results);
        }

        private static Result Solve(Site site, Design design, Weights weights, CancellationToken cancel)
        {
            var result = new Result { Design = design, Tie = Hash(design.Key, site.Request.Seed) };
            if (cancel.IsCancellationRequested) { result.Failure = "cancelled"; return result; }
            try
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var layout = Grammar.Build(site, design);
                System.Threading.Interlocked.Add(ref BuildTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                result.Layout = layout;
                if (layout.Failure != null) { result.Failure = layout.Failure; return result; }
                // Spirals into every curve before the levels, so the crossings, the profiles and the score see the roads as built;
                // where the smoothed roads don't solve (a crossing moved a little too near to climb to), the roads as laid do.
                var undo = site.Request.Rough ? null : Smooth.Plan(layout);
                var grades = new float[layout.Strands.Count];
                for (int i = 0; i < grades.Length; i++) grades[i] = layout.Strands[i].Grade;
                bool solved = SolveLevels(layout, weights, out var crossings, out int steeper, out string why);
                if (!solved && undo != null)
                {
                    undo();
                    for (int i = 0; i < grades.Length; i++) layout.Strands[i].Grade = grades[i];
                    solved = SolveLevels(layout, weights, out crossings, out steeper, out why);
                }
                System.Threading.Interlocked.Add(ref LevelTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                if (!solved) { result.Failure = why; return result; }
                Levels.MarkBridges(layout, crossings);
                result.Crossings = crossings;
                result.LeftOut.AddRange(layout.LeftOut);
                result.Metrics = Score.Measure(layout, crossings, design);
                result.Metrics[(int)Term.Safety] += steeper;
                result.Score = Score.Total(result.Metrics, weights) + LeftOutCost * result.LeftOut.Count
                    + weights[Term.Levels] * math.max(0f, result.Metrics[(int)Term.Levels] - Standards.PreferredLevelsFor(site.Request.Priority));
            }
            catch (Exception exception) when (!(exception is OperationCanceledException) && !(exception is LargeSiteSearch.BudgetExhaustedException))
            {
                // A design the solver trips over is a design that doesn't fit; the plan carries on with the others.
                result.Failure = "the solver failed (" + exception.GetType().Name + ")";
            }
            return result;
        }

        /// <summary>
        /// The crossings and the levels: the manuals' grades where the land allows; steeper (up to 18%, inside the game's 20%)
        /// where the ends are further apart in height than that allows, each step up costing in the score.
        /// </summary>
        private static bool SolveLevels(Layout layout, Weights weights, out List<Crossing> crossings, out int steeper, out string why)
        {
            crossings = Levels.Find(layout);
            steeper = 0;
            why = null;
            foreach (var crossing in crossings)
                if (crossing.Sine < math.sin(math.radians(Standards.MinimumCrossingDegrees)) && crossing.A != crossing.B)
                { why = "two roads cross too shallowly"; return false; }
            for (; steeper < 3; steeper++)
            {
                if (steeper > 0)
                    foreach (var strand in layout.Strands)
                        strand.Grade = steeper == 1 ? math.min(Standards.SteepestGrade, strand.Grade * 1.5f) : Standards.SteepestGrade;
                if (Levels.Solve(layout, crossings, weights, out why)) return true;
            }
            return false;
        }

        internal static int Compare(Result a, Result b)
        {
            int byScore = a.Score.CompareTo(b.Score);
            if (byScore != 0) return byScore;
            int byKey = string.CompareOrdinal(a.Design.Key, b.Design.Key);
            return byKey != 0 ? byKey : a.Tie.CompareTo(b.Tie);
        }

        private static uint Hash(string key, uint seed)
        {
            uint hash = 2166136261u ^ seed;
            foreach (char c in key) hash = (hash ^ c) * 16777619u;
            return hash;
        }

        /// <summary>Builds a solved design in full: graded ground, the pieces, the label and the measured terms.</summary>
        internal static InterchangePlan Materialise(Site site, Result result, List<Movement> movements, bool polish = true) =>
            Materialise(site, result, movements, out _, polish);

        // The picker and network search can reuse the verdict that accepted the polished geometry.
        internal static InterchangePlan Materialise(Site site, Result result, List<Movement> movements, out List<string> checkedRules, bool polish = true)
        {
            // Lanes by hand reach the ramps of the highway-to-highway designs (Grammar.RampLanes, FourLegSpec) and no others.
            var built = new InterchangePlan { LanesByHand = site.Kind == SiteKind.System3 || site.Kind == SiteKind.System4 };
            var layout = result.Layout;
            var ends = site.Request.Ends;
            var legOf = new int[ends.Length];
            for (int i = 0; i < legOf.Length; i++) legOf[i] = -1;
            foreach (var leg in site.Legs) foreach (var carriage in new[] { leg.In, leg.Out }) if (carriage.End >= 0) legOf[carriage.End] = leg.Index;
            foreach (var movement in movements)
            {
                bool dropped = false;
                foreach (var (index, _) in result.LeftOut)
                    if (legOf[movement.From] == result.Design.Movements[index].From && legOf[movement.To] == result.Design.Movements[index].To) dropped = true;
                if (!dropped) built.Movements.Add(movement);
            }
            foreach (var (index, reason) in result.LeftOut)
            {
                var turn = result.Design.Movements[index];
                string why = reason == null ? "no curve fits" : reason.Substring(reason.IndexOf(": ", StringComparison.Ordinal) + 2);
                built.LeftOut.Add(string.Format(CultureInfo.InvariantCulture,
                    "Left out: the highway from the {0} to the highway to the {1}. Its ramp doesn't fit beside the others here ({2}); draw a bigger area round those two ends.",
                    Network.Compass(site, site.Legs[turn.From]), Network.Compass(site, site.Legs[turn.To]), why));
            }
            built.Messages.AddRange(built.LeftOut);
            if (polish) Levels.Polish(layout, result.Crossings);
            Ground ground = site.Request.ShapeGround ? Ground.Build(layout) : null;
            Pieces.Emit(layout, result.Crossings, ground, built);
            var metrics = (float[])result.Metrics.Clone();
            if (ground != null)
            {
                built.Ground = ground.ToRaster(site);
                built.Cut = ground.Cut;
                built.Fill = ground.Fill;
                metrics[(int)Term.Earthwork] = ground.Cut + ground.Fill;
            }
            for (int term = 0; term < metrics.Length; term++) built.Metrics[Score.Names[term]] = metrics[term];
            built.Score = result.Score;
            built.DesignKey = result.Design.Key;
            built.Label = Label.Name(layout, result.Design, (int)metrics[(int)Term.Levels]);
            built.Description = Label.Describe(layout, (int)metrics[(int)Term.Levels]);
            built.DesignsTried = 1;
            // The profile polish never costs a design: a polished design that breaks a rule is built again as the search solved it.
            checkedRules = polish && !site.Request.Rough ? Rules.Check(site.Request, built) : null;
            if (checkedRules != null && checkedRules.Count > 0)
            {
                Levels.Unpolish(layout, result.Crossings);
                return Materialise(site, result, movements, out checkedRules, false);
            }
            Picker.Describe(site, result, built);
            return built;
        }

        private static void Copy(InterchangePlan from, InterchangePlan to)
        {
            to.Pieces.AddRange(from.Pieces);
            to.Joints.AddRange(from.Joints);
            foreach (var pair in from.Metrics) to.Metrics[pair.Key] = pair.Value;
            to.Ground = from.Ground;
            to.Cut = from.Cut;
            to.Fill = from.Fill;
            to.Score = from.Score;
            to.DesignKey = from.DesignKey;
            to.Label = from.Label;
            to.Description = from.Description;
            to.LanesByHand = from.LanesByHand;
            to.Alternatives.AddRange(from.Alternatives);
            to.Recipe = from.Recipe;
            to.RecipeTurns.AddRange(from.RecipeTurns);
        }

        /// <summary>
        /// One line on why this design: the term it does best on against the next design, in the player's words, plus how
        /// big it is.
        /// </summary>
        private static string Reason(Site site, InterchangePlan chosen, List<Result> solved, Priority priority)
        {
            var weights = Weights.For(priority);
            Result own = null, other = null;
            foreach (var result in solved)
            {
                if (result.Design.Key == chosen.DesignKey) own = result;
                else if (other == null) other = result;
            }
            string why = "the only design that fits here";
            if (own != null && other != null)
            {
                int bestTerm = -1;
                float bestGain = 0f;
                for (int term = 0; term < own.Metrics.Length; term++)
                {
                    float gain = weights[(Term)term] * (other.Metrics[term] - own.Metrics[term]) / Score.Scale((Term)term);
                    if (gain > bestGain) { bestGain = gain; bestTerm = term; }
                }
                why = bestTerm >= 0 ? Phrase((Term)bestTerm) + " of the " + solved.Count + " designs that fit" : "the best balance of the " + solved.Count + " designs that fit";
            }
            int bridges = (int)chosen.Metrics["bridges"], levels = (int)chosen.Metrics["levels"];
            // A design no name fits says what it is.
            string name = chosen.Label == Label.Custom ? chosen.Label + " (" + chosen.Description + ")" : chosen.Label;
            return string.Format(CultureInfo.InvariantCulture, "{0}: {1} ({2}). {3}, {4}.", name, why, Words(priority),
                Planner.Count(bridges, "bridge"), Planner.Count(levels, "level"));
        }

        private static string Phrase(Term term)
        {
            switch (term)
            {
                case Term.BridgeArea: return "the least bridge deck";
                case Term.Bridges: return "the fewest bridges";
                case Term.Earthwork: return "the least earth moved";
                case Term.Land: return "the smallest footprint";
                case Term.Levels: return "the fewest levels";
                case Term.Height: return "the lowest roads";
                case Term.Travel: return "the shortest drives";
                case Term.RampSpeed: return "the fastest ramps";
                case Term.Weaving: return "the least weaving";
                case Term.LaneChanges: return "the fewest lane drops";
                case Term.Safety: return "the safest curves and merges";
                case Term.Noise: return "the quietest near homes";
                case Term.Looks: return "the most regular shape";
                case Term.Room: return "the most room to grow";
                case Term.Fit: return "the best fit to the land";
                case Term.Conflicts: return "the fewest turns across traffic";
                default: return "the lowest cost";
            }
        }

        private static string Words(Priority priority)
        {
            switch (priority)
            {
                case Priority.TrafficFlow: return "Traffic flow";
                case Priority.LowProfile: return "Low profile";
                case Priority.FitsTheLand: return "Fits the land";
                case Priority.RoomToGrow: return "Room to grow";
                default: return priority.ToString();
            }
        }

        /// <summary>
        /// Highway the designs' ramps need on every side of the middle at the most compact size, measured on square sites of
        /// three-lane highways (tests, 28 November 2026): two highways crossing plan with legs 300 m long, not 250 m; a T plans a
        /// trumpet with legs 254 m long, only a ring with 204 m.
        /// </summary>
        private static float FourWayRoom => Tuning.Get("fourwayroom", 200f);
        private static float ThreeWayRoom => Tuning.Get("threewayroom", 150f);

        /// <summary>
        /// A highway running into the area at over 5 %: the game joins a road carried straight on from it with its last edge, so
        /// its first stretch takes no ramp (GameRules.SteepMerge, Layout.SteepRoom). Null when no end is that steep.
        /// </summary>
        private static string Steep(Site site)
        {
            foreach (var end in site.Request.Ends)
            {
                if (end == null || !end.Highway || !GameRules.SteepMerge(end)) continue;
                float grade = math.abs(end.Direction.y) / math.length(end.Direction.xz) * 100f;
                return string.Format(CultureInfo.InvariantCulture,
                    "The highway ending at ({0:0}, {1:0}) runs in at a {2:0} % grade: the game joins a road carried straight on from it with its last stretch, so no ramp can leave or join it for its first {3:0} m. Draw the area further along that highway, or make its last stretch flatter.",
                    end.Position.x, end.Position.z, grade, math.min(GameRules.MergeFreePiece(end), GameRules.LongestEdge));
            }
            return null;
        }

        /// <summary>
        /// Highways that end too near the middle for any design of their site, in one short line: how much more room each side
        /// needs, the shortest first ("Too small: needs about 130 m more to the south, 110 m east.").
        /// </summary>
        private static string Short(Site site)
        {
            if (site.Kind != SiteKind.System4 && site.Kind != SiteKind.System3) return null;
            float need = site.Kind == SiteKind.System4 ? FourWayRoom : ThreeWayRoom;
            var shorts = new List<(float More, string Side)>();
            foreach (var leg in site.Legs)
            {
                float room = math.distance(leg.Realigned ? leg.OpenMouth : leg.Mouth, site.Centre);
                if (room < need) shorts.Add((math.ceil((need - room) / 10f) * 10f, Network.Compass(site, leg)));
            }
            if (shorts.Count == 0) return null;
            shorts.Sort((a, b) => b.More.CompareTo(a.More));
            var parts = shorts.ConvertAll(x => string.Format(CultureInfo.InvariantCulture, "{0:0} m", x.More));
            for (int i = 0; i < parts.Count; i++) parts[i] += (i == 0 ? " more to the " : " ") + shorts[i].Side;
            return "Too small: needs about " + string.Join(", ", parts) + ".";
        }

        /// <summary>Why no street design fits, in a few plain words: room for the slip roads, or the most common reason.</summary>
        private static string StreetCause(List<Result> results, List<string> refused)
        {
            var counts = new Dictionary<string, int>();
            string most = null;
            foreach (var result in results)
            {
                if (result.Failure == null) continue;
                int colon = result.Failure.IndexOf(": ", StringComparison.Ordinal);
                string cause = colon >= 0 ? result.Failure.Substring(colon + 2) : result.Failure;
                counts.TryGetValue(cause, out int count);
                counts[cause] = count + 1;
                if (most == null || counts[cause] > counts[most]) most = cause;
            }
            if (most == null) return refused.Count > 0 ? "the game would refuse their roads here" : "the streets don't meet at an angle a bridge takes";
            if (most.Contains("close") || most.Contains("room") || most.Contains("leave") || most.Contains("fit")) return "the streets end too near where they meet for the slip roads";
            return most;
        }

        /// <summary>Why nothing fits, in plain words: the most common reason, with what to do about it.</summary>
        private static string Explain(List<Result> results, List<string> refused, float size)
        {
            var counts = new Dictionary<string, int>();
            string most = null;
            foreach (var result in results)
            {
                if (result.Failure == null) continue;
                string reason = result.Failure;
                int colon = reason.IndexOf(": ", StringComparison.Ordinal);
                string cause = colon >= 0 ? reason.Substring(colon + 2) : reason;
                counts.TryGetValue(cause, out int count);
                counts[cause] = count + 1;
                if (most == null || counts[cause] > counts[most]) most = cause;
            }
            if (refused.Count > 0)
            {
                string causes = Causes(results, refused);
                return "No design passed every rule here. Causes: " + causes
                    + ". First: " + refused[0] + ". Try a bigger area or another Size.";
            }
            // No design at all: the grammar found no way to pair the roads (two run too nearly side by side).
            if (results.Count == 0 || most == null) return "No design fits here: none of the designs takes roads meeting at this angle. Draw the area where they cross more squarely.";
            // Already at Compact (the last tries always are), a smaller Size doesn't help: only more room does.
            if (most.Contains("leave the area") || most.Contains("no room"))
                return size <= 0.05f ? "Not enough room for any design here, even at Compact: draw a bigger area." : "Not enough room for any design here: draw a bigger area or set Size towards Compact.";
            return "No design fits here: " + most + ". Try a bigger area or another Size.";
        }

        /// <summary>
        /// What the run found, in the log: the designs the site took (six a line) and every failure with how many designs it
        /// turned down. Says what a picked design actually broke, which the picker's own wording leaves out.
        /// </summary>
        private static void Diagnose(InterchangePlan plan, List<Result> results, List<Result> solved, List<string> refused)
        {
            for (int first = 0; first < solved.Count; first += 6)
            {
                var row = new List<string>();
                for (int i = first; i < solved.Count && i < first + 6; i++) row.Add(solved[i].Design.Key);
                plan.Messages.Add("Fits " + (first / 6 + 1) + "/" + ((solved.Count + 5) / 6) + ": " + string.Join(" | ", row));
            }
            string causes = Causes(results, refused);
            if (causes != null) plan.Messages.Add("Causes: " + causes);
        }

        /// <summary>Every failure of a run, one per rule with how many designs it turned down (null when none).</summary>
        private static string Causes(List<Result> results, List<string> refused)
        {
            var merged = new Dictionary<string, int>();
            foreach (var result in results)
            {
                if (result.Failure == null) continue;
                string raw = result.Failure;
                int colon = raw.IndexOf(": ", StringComparison.Ordinal);
                string cause = Plain(colon >= 0 ? raw.Substring(colon + 2) : raw);
                merged.TryGetValue(cause, out int was);
                merged[cause] = was + 1;
            }
            // Choose runs twice, so the same design can be refused twice: a line counts once.
            var seen = new HashSet<string>();
            foreach (string line in refused)
            {
                if (!seen.Add(line)) continue;
                string cause = Cause(line);
                merged.TryGetValue(cause, out int was);
                merged[cause] = was + 1;
            }
            if (merged.Count == 0) return null;
            var ranked = new List<KeyValuePair<string, int>>(merged);
            ranked.Sort((a, b) => b.Value.CompareTo(a.Value));
            var parts = new List<string>();
            for (int i = 0; i < ranked.Count && i < 6; i++) parts.Add(ranked[i].Key + " x" + ranked[i].Value);
            return string.Join("; ", parts);
        }

        /// <summary>
        /// The text with its numbers and places taken out, so one fault counts once however many designs hit it
        /// ("two roads leaving one joint run side by side at (3320, -328) 4.0 m apart" and "… at (3313, -326) 5.0 m apart"
        /// read alike).
        /// </summary>
        private static string Plain(string text)
        {
            var plain = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsDigit(c) || c == '.' || c == '-' || c == ',')
                {
                    if (plain.Length == 0 || plain[plain.Length - 1] != '#') plain.Append('#');
                }
                else plain.Append(c);
            }
            string result = plain.ToString();
            int at = result.IndexOf(" at ", StringComparison.Ordinal);
            if (at > 12) result = result.Substring(0, at);
            return result.Trim().TrimEnd('.', ' ');
        }

        /// <summary>The rule a refused design broke: the design's key dropped, the rest as <see cref="Plain"/> makes it.</summary>
        private static string Cause(string refusedLine)
        {
            int colon = refusedLine.IndexOf(": ", StringComparison.Ordinal);
            return Plain(colon >= 0 ? refusedLine.Substring(colon + 2) : refusedLine);
        }
    }
}
