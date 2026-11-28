// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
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
        }

        public static void Run(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            var site = new Site(request);
            site.ReadLegs();
            if (Network.Needed(request, site)) { Network.Run(request, plan, cancel); return; }
            plan.Messages.AddRange(site.Messages);
            plan.Movements.Clear();
            plan.Movements.AddRange(Served(site));
            string ends = Planner.Count(request.Ends.Length, "open road end");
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
            var results = Evaluate(site, cancel);
            plan.DesignsTried = results.Count;
            var solved = new List<Result>();
            foreach (var result in results) if (result.Failure == null) solved.Add(result);
            solved.Sort(Compare);
            plan.DesignsPassed = solved.Count;

            // The best that passes every rule; then the next ones, each a different kind where there are enough kinds (Next
            // design should show something new), filled up with the next best of any kind.
            InterchangePlan best = null;
            var refused = new List<string>();
            var spare = new List<InterchangePlan>();
            var labels = new HashSet<string>();
            int looked = 0;
            foreach (var result in solved)
            {
                cancel.ThrowIfCancellationRequested();
                if (best != null && (best.Alternatives.Count >= Alternatives || looked >= 12)) break;
                string label = Label.Name(result.Layout, result.Design, (int)result.Metrics[(int)Term.Levels]);
                if (best != null && labels.Contains(label) && spare.Count >= Alternatives) continue;
                var built = Materialise(site, result, plan.Movements);
                var broken = Rules.Check(request, built);
                if (broken.Count > 0) { refused.Add(result.Design.Key + ": " + broken[0]); continue; }
                if (best != null) looked++;
                if (best == null) best = built;
                else if (labels.Contains(label)) spare.Add(built);
                else best.Alternatives.Add(built);
                labels.Add(label);
            }
            if (best != null)
                for (int i = 0; i < spare.Count && best.Alternatives.Count < Alternatives; i++) best.Alternatives.Add(spare[i]);
            if (best != null) best.Alternatives.Sort((a, b) => a.Score.CompareTo(b.Score));
            if (best == null)
            {
                plan.SummaryLine = ends + ": no design fits.";
                plan.Messages.Add(Explain(results, refused));
                return;
            }
            Copy(best, plan);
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

        internal static string Summary(string ends, InterchangePlan plan) =>
            string.Format(CultureInfo.InvariantCulture, "{0}, {1}: {2}.", ends, Planner.Count(plan.Movements.Count, "way") + " through", plan.Label);

        /// <summary>The movements a plan serves: every way from one leg to another, U-turns back down the same road left out.</summary>
        internal static List<Movement> Served(Site site)
        {
            var served = new List<Movement>();
            var ends = site.Request.Ends;
            var leg = new int[ends.Length];
            for (int i = 0; i < leg.Length; i++) leg[i] = -1;
            foreach (var l in site.Legs) { leg[l.In.End] = l.Index; leg[l.Out.End] = l.Index; }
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
            if (site.Kind == SiteKind.System4 && site.FourLegs == null && designs.Count > 0) site.FourLegs = Grammar.PrepareFourLegs(site, designs[0], cancel);
            var results = new Result[designs.Count];
            var options = new ParallelOptions { CancellationToken = cancel };
            Parallel.For(0, designs.Count, options, index => results[index] = Solve(site, designs[index], weights, cancel));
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
                var crossings = Levels.Find(layout);
                foreach (var crossing in crossings)
                    if (crossing.Sine < math.sin(math.radians(Standards.MinimumCrossingDegrees)) && crossing.A != crossing.B)
                    { result.Failure = "two roads cross too shallowly"; return result; }
                // The manuals' grades where the land allows; steeper (up to 18%, inside the game's 20%) where the ends are
                // further apart in height than that allows. Each step up costs in the score.
                string why = null;
                int steeper = 0;
                for (; steeper < 3; steeper++)
                {
                    if (steeper > 0)
                        foreach (var strand in layout.Strands)
                            strand.Grade = steeper == 1 ? math.min(Standards.SteepestGrade, strand.Grade * 1.5f) : Standards.SteepestGrade;
                    if (Levels.Solve(layout, crossings, weights, out why)) break;
                }
                System.Threading.Interlocked.Add(ref LevelTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                if (steeper == 3) { result.Failure = why; return result; }
                Levels.MarkBridges(layout, crossings);
                result.Crossings = crossings;
                result.Metrics = Score.Measure(layout, crossings, design);
                // Never more levels than the cap (fewer under Low profile).
                int most = Standards.MostLevelsFor(site.Request.Priority);
                if (result.Metrics[(int)Term.Levels] > most) { result.Failure = "it would stack " + (int)result.Metrics[(int)Term.Levels] + " levels (the most is " + most + ")"; return result; }
                result.Metrics[(int)Term.Safety] += steeper;
                result.Score = Score.Total(result.Metrics, weights);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                // A design the solver trips over is a design that doesn't fit; the plan carries on with the others.
                result.Failure = "the solver failed (" + exception.GetType().Name + ")";
            }
            return result;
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
        internal static InterchangePlan Materialise(Site site, Result result, List<Movement> movements)
        {
            var built = new InterchangePlan();
            built.Movements.AddRange(movements);
            var layout = result.Layout;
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
            to.Alternatives.AddRange(from.Alternatives);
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

        /// <summary>Why nothing fits, in plain words: the most common reason, with what to do about it.</summary>
        private static string Explain(List<Result> results, List<string> refused)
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
            if (refused.Count > 0) return "No design passed every rule here (" + refused[0] + "). Try a bigger area or another Size.";
            // No design at all: the grammar found no way to pair the roads (two run too nearly side by side).
            if (results.Count == 0 || most == null) return "No design fits here: none of the designs takes roads meeting at this angle. Draw the area where they cross more squarely.";
            if (most.Contains("leave the area") || most.Contains("no room")) return "Not enough room for any design here: draw a bigger area or set Size towards Compact.";
            return "No design fits here: " + most + ". Try a bigger area or another Size.";
        }
    }
}
