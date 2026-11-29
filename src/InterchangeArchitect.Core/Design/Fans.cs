// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// How highway legs beyond the core are joined: each with a fan of its own ramps whose left turns are tight flyovers, wide
    /// sweeping ones or loops where a loop's turn fits; or (Bundle) sharing a neighbour's approach, with ramps of its own only
    /// for the ways the shared approach can't take (as two motorways merge before a big interchange and part after it).
    /// </summary>
    internal enum FanStyle { None, Tight, Sweep, Loops, Bundle }

    internal static partial class Network
    {
        /// <summary>Highway legs beyond the core's that each get a fan of their own ramps; with more, they join by spurs.</summary>
        private const int MostFans = 2;

        internal static bool SpineStraight;

        /// <summary>A fan's ramp pays this much per road it crosses, so it keeps out of the busy middle where it can.</summary>
        private const float FanCrossingCost = 160f;

        /// <summary>Hosts tried at each end of a fan's ramp before it is left out.</summary>
        private const int FanHosts = 4;

        /// <summary>
        /// Highway legs the core interchange doesn't take (a fifth or sixth leg) each get a fan. Its inbound road runs on as the
        /// ramp to the highway it turns most to the left for (its spine), and the ramps to every other highway peel off that on
        /// the right; its outbound road starts as the ramp from the highway that turns most to the left into it, and the ramps
        /// from the others join it from the right. Every highway leg then reaches every other on a ramp of its own: direct for
        /// right turns, flyovers (tight or sweeping) or loops for left turns, braided over each other where they cross, with
        /// no ring and no weaving through the core. A ramp may also leave or join one of the core's ramps that carries only
        /// the right traffic (a shared exit that splits, a merge before the main road).
        /// </summary>
        private static void Fans(Site site, Attempt attempt, HashSet<Leg> used, Dictionary<(int, int), string> dropped, Dictionary<(int, int), int> retries, FanStyle style)
        {
            var layout = attempt.Layout;
            var highways = new List<Leg>();
            foreach (var leg in site.Legs) if (leg.Class == LegClass.Highway && !leg.KeptTwoWay) highways.Add(leg);
            var fans = new List<Leg>();
            var core = new List<Leg>();
            foreach (var leg in highways) (used.Contains(leg) ? core : fans).Add(leg);
            fans.RemoveAll(leg => attempt.Passing.Contains(leg));
            highways.RemoveAll(leg => attempt.Passing.Contains(leg));
            if (fans.Count == 0 || core.Count < 3) return;
            var spines = new List<(Strand Strand, int Lanes, bool Inbound)>();

            // Spines first, to the core leg each turns most to the left for (and from the one that turns most left into it).
            foreach (var leg in fans)
            {
                var targets = new List<Leg>(core);
                targets.Sort((a, b) => SpineStraight ? math.abs(Grammar.Turn(leg, a)).CompareTo(math.abs(Grammar.Turn(leg, b))) : Grammar.Turn(leg, b).CompareTo(Grammar.Turn(leg, a)));
                foreach (var target in targets)
                {
                    if (dropped.ContainsKey((leg.In.End, target.In.End))) continue;
                    var spine = FanRamp(site, attempt, leg, target, style, Tries(retries, leg, target), out _);
                    if (spine != null) { spines.Add((spine, leg.In.Lanes, true)); break; }
                }
                var sources = new List<Leg>(core);
                sources.Sort((a, b) => SpineStraight ? math.abs(Grammar.Turn(a, leg)).CompareTo(math.abs(Grammar.Turn(b, leg))) : Grammar.Turn(b, leg).CompareTo(Grammar.Turn(a, leg)));
                foreach (var source in sources)
                {
                    if (dropped.ContainsKey((source.In.End, leg.In.End))) continue;
                    var spine = FanRamp(site, attempt, source, leg, style, Tries(retries, source, leg), out _);
                    if (spine != null) { spines.Add((spine, leg.Out.Lanes, false)); break; }
                }
            }

            // Every other way between a fan and any highway: right turns first (they keep to the outside), then left turns.
            var movements = new List<(float Turn, Leg From, Leg To)>();
            foreach (var from in highways)
                foreach (var to in highways)
                    if (from != to && (fans.Contains(from) || fans.Contains(to))) movements.Add((Grammar.Turn(from, to), from, to));
            movements.Sort((a, b) => a.Turn != b.Turn ? a.Turn.CompareTo(b.Turn) : a.From.Index != b.From.Index ? a.From.Index.CompareTo(b.From.Index) : a.To.Index.CompareTo(b.To.Index));
            foreach (var (_, from, to) in movements)
            {
                if (Reaches(layout, from, to)) continue;
                string words = "from the highway from the " + Compass(site, from) + " to the highway to the " + Compass(site, to);
                if (dropped.TryGetValue((from.In.End, to.In.End), out string why) || FanRamp(site, attempt, from, to, style, Tries(retries, from, to), out why) == null)
                {
                    attempt.LeftOut.Add("Left out: " + words + ". " + Sentence(why ?? "its ramp doesn't fit beside the others"));
                    attempt.Explained.Add((from.In.End, to.In.End));
                }
            }

            foreach (var (strand, lanes, inbound) in spines) Narrow(layout, strand, inbound, lanes);
            foreach (var leg in fans)
            {
                bool hasIn = OpenEndNode(layout, leg.In.End) >= 0, hasOut = OpenEndNode(layout, leg.Out.End) >= 0;
                if (hasIn || hasOut) used.Add(leg);
                if (hasIn && !hasOut) attempt.HalfLeft.Add((leg, leg.Out.End, "no ramp from another highway fits into it"));
                if (hasOut && !hasIn) attempt.HalfLeft.Add((leg, leg.In.End, "no ramp to another highway fits from it"));
                if (hasIn || hasOut) attempt.Fans++;
            }
        }

        /// <summary>
        /// More highway legs than get fans: the two with the most room round them get ramps of their own (a whole highway
        /// crossing the core when two face each other); the rest share a neighbour's approach instead (<see cref="Spurs"/>).
        /// </summary>
        private static void Crowd(Site site, Attempt attempt, HashSet<Leg> used)
        {
            var highways = new List<Leg>();
            var extra = new List<Leg>();
            foreach (var leg in site.Legs)
                if (leg.Class == LegClass.Highway && !leg.KeptTwoWay) { highways.Add(leg); if (!used.Contains(leg)) extra.Add(leg); }
            if (extra.Count <= MostFans || highways.Count - extra.Count < 3) return;
            var chosen = ChooseFans(extra, highways);
            foreach (var leg in extra) if (!chosen.Contains(leg)) attempt.Passing.Add(leg);
        }

        /// <summary>
        /// A way between two highway legs that turns back more than this is left out: the two leave the area side by side, and
        /// a ramp between them would double back on itself (TevBenji: leave out what makes no sense, with the reason).
        /// </summary>
        private const float TurnBackDegrees = 150f;

        /// <summary>The highway whose approach a leg shares in the end (the leg itself when it shares none).</summary>
        private static Leg Root(Attempt attempt, Leg leg)
        {
            for (int depth = 0; depth < 64 && attempt.Shares.TryGetValue(leg, out var host); depth++) leg = host;
            return leg;
        }

        /// <summary>
        /// Every way between two joined highway legs that the roads placed don't serve yet gets a ramp of its own (right turns
        /// first, then left turns), from a road carrying only the first leg's traffic to one carrying only traffic to the
        /// other: the ways between legs that share an approach, and anything the core's ramps can't take. A way that turns
        /// back on itself is left out with its reason, as is a ramp that doesn't fit.
        /// </summary>
        private static void Fill(Site site, Attempt attempt, Dictionary<(int, int), string> dropped, Dictionary<(int, int), int> retries, FanStyle style)
        {
            var layout = attempt.Layout;
            var joined = new List<Leg>();
            foreach (var leg in site.Legs)
                if (leg.Class == LegClass.Highway && !leg.KeptTwoWay && OpenEndNode(layout, leg.In.End) >= 0 && OpenEndNode(layout, leg.Out.End) >= 0) joined.Add(leg);
            var movements = new List<(float Turn, Leg From, Leg To)>();
            foreach (var from in joined)
                foreach (var to in joined)
                    if (from != to) movements.Add((Grammar.Turn(from, to), from, to));
            movements.Sort((a, b) => a.Turn != b.Turn ? a.Turn.CompareTo(b.Turn) : a.From.Index != b.From.Index ? a.From.Index.CompareTo(b.From.Index) : a.To.Index.CompareTo(b.To.Index));
            var fill = style == FanStyle.Bundle ? FanStyle.Loops : style;
            foreach (var (turn, from, to) in movements)
            {
                if (attempt.Explained.Contains((from.In.End, to.In.End)) || Reaches(layout, from, to)) continue;
                // On a big site only the ways between a highway and the one whose approach it shares (the core serves the rest;
                // a ramp for every pair of ten highways never found its levels and took minutes to find that out).
                if (joined.Count > 6 && !(attempt.Shares.TryGetValue(from, out var fromHost) && fromHost == to) && !(attempt.Shares.TryGetValue(to, out var toHost) && toHost == from)) continue;
                string words = "from the highway from the " + Compass(site, from) + " to the highway to the " + Compass(site, to);
                if (math.abs(turn) > TurnBackDegrees)
                {
                    attempt.LeftOut.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "Left out: {0}. The two leave the area side by side, so the way between them turns back {1:0}°, nearly a U-turn; nobody drives it through here.", words, math.abs(turn)));
                    attempt.Explained.Add((from.In.End, to.In.End));
                    continue;
                }
                Note("fill " + words);
                // Fewer options than a fan's own ramps: many-highway sites ask this for every way the shared approaches miss.
                if (dropped.TryGetValue((from.In.End, to.In.End), out string why) || FanRamp(site, attempt, from, to, fill, Tries(retries, from, to), out why, 6) == null)
                {
                    attempt.LeftOut.Add("Left out: " + words + ". " + Sentence(why ?? "its ramp doesn't fit beside the others"));
                    attempt.Explained.Add((from.In.End, to.In.End));
                }
            }
        }

        /// <summary>
        /// The legs that get fans when there are more than <see cref="MostFans"/>: a pair facing each other (one whole highway)
        /// with the most room from the other legs, else the single legs with the most room.
        /// </summary>
        private static List<Leg> ChooseFans(List<Leg> fans, List<Leg> highways)
        {
            float Room(Leg leg)
            {
                float least = 180f;
                foreach (var other in highways)
                    if (other != leg) least = math.min(least, math.degrees(math.acos(math.clamp(math.dot(leg.Heading, other.Heading), -1f, 1f))));
                return least;
            }
            List<Leg> best = null;
            float bestRoom = -1f;
            for (int a = 0; a < fans.Count; a++)
                for (int b = a + 1; b < fans.Count; b++)
                {
                    if (math.dot(fans[a].Heading, fans[b].Heading) > -0.85f) continue;
                    float room = math.min(Room(fans[a]), Room(fans[b]));
                    if (room > bestRoom) { bestRoom = room; best = new List<Leg> { fans[a], fans[b] }; }
                }
            if (best != null) return best;
            var sorted = new List<Leg>(fans);
            sorted.Sort((x, y) => Room(y) != Room(x) ? Room(y).CompareTo(Room(x)) : x.Index.CompareTo(y.Index));
            return sorted.GetRange(0, MostFans);
        }

        /// <summary>A fan's ramp is placed again after the levels or rules turned it down: its other options first.</summary>
        private const int FanRetries = 2;

        private static int Tries(Dictionary<(int, int), int> retries, Leg from, Leg to) =>
            retries.TryGetValue((from.In.End, to.In.End), out int tried) ? tried : 0;

        /// <summary>The node of an open end in the layout, or −1 (never adds one: a node nothing joins would be a dead end).</summary>
        private static int OpenEndNode(Layout layout, int end)
        {
            foreach (var node in layout.Nodes) if (node.Kind == NodeKind.OpenEnd && node.End == end) return node.Id;
            return -1;
        }

        /// <summary>Whether the roads already placed take traffic from one leg to another.</summary>
        private static bool Reaches(Layout layout, Leg from, Leg to)
        {
            int start = OpenEndNode(layout, from.In.End), finish = OpenEndNode(layout, to.Out.End);
            return start >= 0 && finish >= 0 && Reachable(layout, start)[finish];
        }

        /// <summary>
        /// Every node traffic can get to from one node along the roads placed (one-way roads their way): one walk over the
        /// roads, not a shortest-route search, as many-highway sites ask it hundreds of times.
        /// </summary>
        private static bool[] Reachable(Layout layout, int from)
        {
            var next = new List<int>[layout.Nodes.Count];
            for (int i = 0; i < next.Length; i++) next[i] = new List<int>();
            var stops = new List<(float Station, int Node)>();
            foreach (var strand in layout.Strands)
            {
                stops.Clear();
                stops.Add((0f, strand.StartNode));
                foreach (var attachment in strand.Attachments) stops.Add((attachment.Station, attachment.Node));
                stops.Add((strand.Path.Length, strand.EndNode));
                for (int i = 0; i + 1 < stops.Count; i++)
                {
                    next[stops[i].Node].Add(stops[i + 1].Node);
                    if (strand.TwoWay) next[stops[i + 1].Node].Add(stops[i].Node);
                }
            }
            var seen = new bool[next.Length];
            var queue = new Queue<int>();
            queue.Enqueue(from);
            seen[from] = true;
            while (queue.Count > 0)
                foreach (int node in next[queue.Dequeue()])
                    if (!seen[node]) { seen[node] = true; queue.Enqueue(node); }
            return seen;
        }

        /// <summary>
        /// Streets with no way onto the highways (the core is highways only): each highway leg gets a pair of slip roads to the
        /// nearest street, half a diamond, off its road in before the core's first exit and back onto its road out after the
        /// core's last entry. Its traffic reaches every street that way and every street reaches it, through the streets' own
        /// junctions: the service connection that weaves the streets into the one structure.
        /// </summary>
        private static void Slips(Site site, Attempt attempt, Dictionary<(int, int), string> dropped)
        {
            var layout = attempt.Layout;
            var standards = layout.Standards;
            var streets = new List<Strand>();
            foreach (var strand in layout.Strands)
            {
                if (strand.Role == Role.Crossroad) return;
                if (strand.Role == Role.Street && strand.TwoWay) streets.Add(strand);
            }
            if (streets.Count == 0) return;
            foreach (var leg in site.Legs)
            {
                if (leg.Class != LegClass.Highway || leg.KeptTwoWay || dropped.ContainsKey((leg.In.End, -9))) continue;
                Strand roadIn = RoadIn(layout, leg), roadOut = RoadOut(layout, leg);
                if (roadIn == null || roadOut == null) continue;
                // Already joined both ways to a street (a diamond where one crosses it): nothing to add.
                int legIn = OpenEndNode(layout, leg.In.End), legOut = OpenEndNode(layout, leg.Out.End);
                var fromLeg = Reachable(layout, legIn);
                bool reachesStreet = false, reachedFromStreet = false;
                foreach (var other in streets)
                {
                    reachesStreet |= fromLeg[other.StartNode];
                    reachedFromStreet |= !reachedFromStreet && Reachable(layout, other.StartNode)[legOut];
                }
                if (reachesStreet && reachedFromStreet) continue;
                float firstExit = roadIn.Path.Length, lastEntry = 0f;
                foreach (var attachment in roadIn.Attachments) if (attachment.Kind != NodeKind.LaneChange) firstExit = math.min(firstExit, attachment.Station);
                foreach (var attachment in roadOut.Attachments) if (attachment.Kind != NodeKind.LaneChange) lastEntry = math.max(lastEntry, attachment.Station);
                // The street nearest the plain stretch of the leg's approach, at a free place on it.
                float2 aim = roadIn.Path.PointAt(math.min(firstExit, roadIn.Path.Length) * 0.5f);
                Strand street = null;
                float station = 0f, nearest = 450f;
                foreach (var candidate in streets)
                    for (float at = JunctionGap; at <= candidate.Path.Length - JunctionGap; at += 10f)
                    {
                        float distance = math.distance(candidate.Path.PointAt(at), aim);
                        if (distance < nearest && Free(layout, candidate, at)) { nearest = distance; street = candidate; station = at; }
                    }
                if (street == null) continue;
                float2 point = street.Path.PointAt(station);
                int side = Plan.Cross(Plan.Direction(street.Path.AngleAt(station)), aim - point) > 0f ? 1 : -1;
                int share = 300 + leg.Index;
                float from = math.max(JunctionGap, station - 60f), to = math.min(street.Path.Length - JunctionGap, station + 60f);
                string words = "the highway from the " + Compass(site, leg);
                var off = new RampSpec { Name = "the slip road off " + words, Form = RampForm.Diagonal, Role = Role.Diagonal, Radius = standards.ServiceRampRadius, CrossingCost = 200f };
                off.Start = Anchor.Exit(roadIn.Id, roadIn.SplitStart + 30f, firstExit);
                off.End = Anchor.Terminal(street.Id, from, to, side, share, 1);
                var onto = new RampSpec { Name = "the slip road onto " + words.Replace("from the", "to the"), Form = RampForm.Diagonal, Role = Role.Diagonal, Radius = standards.ServiceRampRadius, CrossingCost = 200f };
                onto.Start = Anchor.Terminal(street.Id, from, to, side, share, 1);
                onto.End = Anchor.Entry(roadOut.Id, lastEntry, roadOut.Path.Length - roadOut.SplitEnd - 30f);
                var link = new Link { From = leg, Words = "a slip road", Key = -9 };
                foreach (var spec in new[] { off, onto })
                {
                    Grammar.Resolve(layout, street, spec.Start, true);
                    Grammar.Resolve(layout, street, spec.End, false);
                    var ramp = layout.Place(spec);
                    if (ramp == null) { Note($"slip {Compass(site, leg)}: {layout.Failure}"); layout.Failure = null; continue; }
                    ramp.Class = LegClass.Highway;
                    ramp.HoldLeads = true;
                    link.Strands.Add(ramp.Id);
                }
                if (link.Strands.Count > 0) { attempt.Links.Add(link); attempt.Slips++; }
            }
        }

        /// <summary>
        /// One fan ramp from a leg to another: from its open end when its inbound road isn't placed yet (an inbound spine), or
        /// off a road carrying only its traffic; into the other's open end when its outbound road isn't placed yet (an outbound
        /// spine), or onto a road carrying traffic only to it.
        /// </summary>
        private static Strand FanRamp(Site site, Attempt attempt, Leg from, Leg to, FanStyle style, int retry, out string why, int most = 12)
        {
            why = null;
            var layout = attempt.Layout;
            var standards = layout.Standards;
            float turn = Grammar.Turn(from, to);
            bool spineIn = OpenEndNode(layout, from.In.End) < 0, spineOut = OpenEndNode(layout, to.Out.End) < 0;
            bool spine = spineIn || spineOut;
            var form = turn <= 0f ? RampForm.Direct : style == FanStyle.Sweep ? RampForm.Sweep
                : style == FanStyle.Loops && !spine && turn >= 45f && turn <= 165f ? RampForm.Loop : RampForm.SemiDirect;
            // The other kind of flyover is the second choice for a left turn.
            var forms = form == RampForm.Direct ? new[] { form } : new[] { form, form == RampForm.Sweep ? RampForm.SemiDirect : RampForm.Sweep };
            var starts = new List<Anchor>();
            var ends = new List<Anchor>();
            if (spineIn) starts.Add(Anchor.OpenEnd(from.In));
            else foreach (var (host, a, b) in PureFrom(layout, from)) starts.Add(Anchor.Exit(host.Id, a, b));
            if (spineOut) ends.Add(Anchor.OpenEnd(to.Out));
            else foreach (var (host, a, b) in PureTo(layout, to)) ends.Add(Anchor.Entry(host.Id, a, b));
            if (starts.Count == 0 || ends.Count == 0) { why = "the roads it would leave or join aren't there"; return null; }
            int lanes = spineIn ? from.In.Lanes : spineOut ? to.Out.Lanes : 1;
            string name = "the ramp from the highway from the " + Compass(site, from) + " to the highway to the " + Compass(site, to);
            // Every option in order (main roads first, then the ramps off them; this ramp's form, then the other), starting
            // further down the list after each time this ramp was turned down.
            var options = new List<(RampForm Form, int Start, int End)>();
            for (int sum = 0; sum <= 2 * (FanHosts - 1); sum++)
                for (int s = 0; s <= sum; s++)
                {
                    int e = sum - s;
                    if (s >= starts.Count || e >= ends.Count || s >= FanHosts || e >= FanHosts) continue;
                    foreach (var f in forms) options.Add((f, s, e));
                }
            for (int k = 0; k < options.Count && k < most; k++)
            {
                var (f, s, e) = options[(k + retry) % options.Count];
                var role = f == RampForm.Loop ? Role.Loop : f == RampForm.Direct ? Role.Direct : Role.SemiDirect;
                var spec = new RampSpec
                {
                    Name = name, Form = f, Role = role, Radius = standards.Radius(role) * (f == RampForm.Sweep ? Grammar.SweepScale : 1f),
                    // Turned down before: weigh crossings more and look further, so it finds a way over fewer roads.
                    Lanes = lanes, CrossingCost = FanCrossingCost * (1 + retry), Candidates = 4 + 4 * retry, Start = starts[s], End = ends[e],
                    // It starts and ends low: room to climb a level at 1.5 times its grade before it crosses anything.
                    Climb = Standards.CrossingGap / (standards.Grade(role) * 1.5f),
                    // No swinging out round the whole structure: a fan's ramp turns little more than its movement does.
                    ExtraTurn = math.radians(40f),
                    MostLength = 1.5f * math.distance(from.Mouth, to.Mouth) + 250f,
                };
                var placed = layout.Place(spec);
                if (placed == null) { why = why ?? layout.Failure; layout.Failure = null; continue; }
                placed.Class = LegClass.Highway;
                placed.HoldLeads = true;
                // An outbound spine leaves its road as a one-lane ramp and widens as the others join it.
                if (spineOut && !spineIn) placed.Lanes = 1;
                var link = new Link { From = from, To = to, Words = name, Key = -8 };
                link.Strands.Add(placed.Id);
                attempt.Links.Add(link);
                return placed;
            }
            return null;
        }

        /// <summary>The road a leg's traffic enters by (its main line, trunk or spine), or null.</summary>
        private static Strand RoadIn(Layout layout, Leg leg)
        {
            int node = OpenEndNode(layout, leg.In.End);
            if (node < 0) return null;
            foreach (var strand in layout.Strands) if (strand.StartNode == node && !strand.TwoWay) return strand;
            return null;
        }

        private static Strand RoadOut(Layout layout, Leg leg)
        {
            int node = OpenEndNode(layout, leg.Out.End);
            if (node < 0) return null;
            foreach (var strand in layout.Strands) if (strand.EndNode == node && !strand.TwoWay) return strand;
            return null;
        }

        /// <summary>
        /// Roads a ramp from this leg may leave, best first: its own road in before any other ramp leaves it (so the fan's
        /// ramps keep outside the core's), a ramp that leaves it (a shared exit that splits), then anywhere along its road in
        /// (its traffic is on it the whole way).
        /// </summary>
        private static List<(Strand Host, float From, float To)> PureFrom(Layout layout, Leg leg)
        {
            var found = new List<(Strand, float, float)>();
            var road = RoadIn(layout, leg);
            if (road == null) return found;
            float first = road.Path.Length;
            foreach (var attachment in road.Attachments)
                if (attachment.Kind == NodeKind.Diverge || attachment.Kind == NodeKind.Merge) { first = attachment.Station; break; }
            var ramps = new List<(Strand, float, float)>();
            var nodes = new List<int>();
            foreach (var attachment in road.Attachments) if (attachment.Kind == NodeKind.Diverge) nodes.Add(attachment.Node);
            if (layout.Nodes[road.EndNode].Kind == NodeKind.Fork) nodes.Add(road.EndNode);
            foreach (var other in layout.Strands)
                if (!other.TwoWay && other.Role != Role.Mainline && nodes.Contains(other.StartNode)) ramps.Add((other, 0f, other.Path.Length));
            return Order(found, road, first < road.Path.Length ? (0f, first) : (0f, road.Path.Length), ramps);
        }

        /// <summary>Roads a ramp to this leg may join, best first: the mirror of <see cref="PureFrom"/>.</summary>
        private static List<(Strand Host, float From, float To)> PureTo(Layout layout, Leg leg)
        {
            var found = new List<(Strand, float, float)>();
            var road = RoadOut(layout, leg);
            if (road == null) return found;
            float last = 0f;
            foreach (var attachment in road.Attachments)
                if (attachment.Kind == NodeKind.Diverge || attachment.Kind == NodeKind.Merge) last = attachment.Station;
            var ramps = new List<(Strand, float, float)>();
            var nodes = new List<int>();
            foreach (var attachment in road.Attachments) if (attachment.Kind == NodeKind.Merge) nodes.Add(attachment.Node);
            if (layout.Nodes[road.StartNode].Kind == NodeKind.Join) nodes.Add(road.StartNode);
            foreach (var other in layout.Strands)
                if (!other.TwoWay && other.Role != Role.Mainline && nodes.Contains(other.EndNode)) ramps.Add((other, 0f, other.Path.Length));
            return Order(found, road, (last, road.Path.Length), ramps);
        }

        private static List<(Strand Host, float From, float To)> Order(List<(Strand, float, float)> found, Strand road, (float From, float To) outer,
            List<(Strand, float, float)> ramps)
        {
            found.Add((road, outer.From, outer.To));
            if (ramps.Count > 0) found.Add(ramps[0]);
            if (outer.To - outer.From < road.Path.Length - 1f) found.Add((road, 0f, road.Path.Length));
            for (int i = 1; i < ramps.Count; i++) found.Add(ramps[i]);
            return found;
        }

        /// <summary>
        /// A spine's lanes: an inbound one drops a lane at each exit it hands on until one is left (a clean split), and drops any
        /// left over on the way to its own merge; an outbound one leaves its road with one lane and gains one at each entry.
        /// </summary>
        private static void Narrow(Layout layout, Strand spine, bool inbound, int legLanes)
        {
            var standards = layout.Standards;
            spine.LaneChanges.Clear();
            int lanes = spine.Lanes;
            if (!inbound)
            {
                foreach (var attachment in spine.Attachments)
                    if (attachment.Kind == NodeKind.Merge && lanes < legLanes) spine.LaneChanges.Add((attachment.Station, ++lanes));
                return;
            }
            float last = 0f;
            foreach (var attachment in spine.Attachments)
            {
                if (attachment.Kind != NodeKind.Diverge) continue;
                if (lanes > 1) spine.LaneChanges.Add((attachment.Station, --lanes));
                last = attachment.Station + math.max(LeadOf(layout, attachment.Node), 20f);
            }
            if (lanes <= 1) return;
            // Lanes still to drop before the merge: one at a time between the last exit's lead and the spine's own end lead.
            float piece = Standards.MinimumPiece(spine.Width) + 2f;
            float from = math.max(last + piece, spine.SplitStart + piece), to = spine.Path.Length - spine.LeadEnd - piece;
            float spacing = math.max(piece, standards.LaneChangeSpacing * 0.5f);
            if (to - from < (lanes - 1) * spacing - spacing + 1f)
            {
                // ponytail: no room for lane drops, so the spine starts narrower and the lane ends at the open end's node (a
                // merge there); a longer spine is the fix if this ever shows in game.
                spine.Lanes = 1;
                spine.LaneChanges.Clear();
                return;
            }
            for (int drop = 0; lanes > 1; drop++)
            {
                float station = from + drop * spacing;
                spine.LaneChanges.Add((station, --lanes));
                layout.AddNode(NodeKind.LaneChange, spine.Path.PointAt(station), spine.Id, station);
            }
        }

        private static float LeadOf(Layout layout, int node)
        {
            foreach (var strand in layout.Strands) if (strand.StartNode == node) return strand.LeadStart;
            return 0f;
        }
    }
}
