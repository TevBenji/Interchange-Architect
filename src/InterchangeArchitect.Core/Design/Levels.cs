// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>Two roads crossing in plan: where along each, how squarely, and which goes over.</summary>
    internal sealed class Crossing
    {
        public int A, B;
        public float StationA, StationB;
        public float Sine;
        public int Decision = -1;

        /// <summary>An existing road the plan may only pass over.</summary>
        public SiteObstacle Fixed;
        public float FixedHeight;

        public bool AOver;
        public int Over => AOver ? A : B;
        public int Under => AOver ? B : A;
        public float OverStation => AOver ? StationA : StationB;
        public float UnderStation => AOver ? StationB : StationA;

        /// <summary>Half the length along the upper road whose deck lies over the lower road's whole width (GAME-FACTS 2), plus 0.5 m.</summary>
        public float HalfSpan(Strand over, float underHalfWidth) =>
            (underHalfWidth + 0.5f) / Sine + (over.HalfWidth + 0.5f) * math.sqrt(math.max(0f, 1f - Sine * Sine)) / Sine;

        /// <summary>Half the length along the upper road where no node may stand: its pillar would be on the road below (GAME-FACTS 5).</summary>
        public float PillarSpan(float underHalfWidth, float overWidth = 0f) =>
            // The lower deck as the rule sees it (half a metre wider when raised), so the two never disagree by a hair.
            (GameShapes.PillarNeed(underHalfWidth + 0.5f, overWidth + 1f, new float2(1f, 0f), new float2(math.sqrt(math.max(0f, 1f - Sine * Sine)), Sine)) + 1f) / Sine;

        /// <summary>
        /// Half the stretch held at the crossing's height: the deck over the road and the no-node zone round it. The piece over
        /// the crossing ends at its edges, both ends at full height, so the straight line the game draws between them clears
        /// the road too (GAME-FACTS 3).
        /// </summary>
        public float Span(Strand over, float underHalfWidth) => math.max(HalfSpan(over, underHalfWidth), PillarSpan(underHalfWidth, over.Width));
    }

    /// <summary>
    /// The vertical design (PRD FR-9): find every crossing in plan, decide which road goes over (one decision per pair of
    /// corridors, tried exhaustively up to 2^8 as the lapsed patent CN103593491B does, greedily above), and solve every road's
    /// profile within its grade so each crossing has its clearance.
    ///
    /// A profile is the ground as nearly as the grade allows, lifted where a crossing needs it: each crossing's required
    /// height casts a cone falling away at the grade, each pinned end a cone either way, and the road keeps to the ground
    /// clamped between the highest lower cone and the lowest upper cone. If they cross, the road can't make it.
    /// </summary>
    internal static class Levels
    {
        private const int ExhaustiveDecisions = 8;

        /// <summary>The road whose profile last failed to fit on this thread (a network leaves out its link).</summary>
        [ThreadStatic] internal static int FailedStrand;

        /// <summary>Tests' window into profiles that didn't fit (filled only while <see cref="Layout.Diagnose"/> is on).</summary>
        internal static readonly List<string> Failures = new List<string>();

        public static List<Crossing> Find(Layout layout)
        {
            var crossings = new List<Crossing>();
            var strands = layout.Strands;
            var buckets = new SpatialBuckets<(int Strand, int Segment)>(32f);
            foreach (var strand in strands)
                for (int segment = 0; segment + 1 < strand.Points.Length; segment++)
                    buckets.Add(math.min(strand.Points[segment], strand.Points[segment + 1]), math.max(strand.Points[segment], strand.Points[segment + 1]), (strand.Id, segment));
            var near = new List<(int, int)>();
            var seen = new HashSet<long>();
            foreach (var a in strands)
                for (int i = 0; i + 1 < a.Points.Length; i++)
                {
                    near.Clear();
                    buckets.Within((a.Points[i] + a.Points[i + 1]) * 0.5f, Layout.Step, near);
                    foreach (var (other, j) in near)
                    {
                        if (other < a.Id || (other == a.Id && j <= i + 1)) continue;
                        if (!seen.Add(((long)a.Id << 48) ^ ((long)i << 32) ^ ((long)other << 16) ^ j)) continue;
                        var b = strands[other];
                        if (!Plan.Intersect(a.Points[i], a.Points[i + 1], b.Points[j], b.Points[j + 1], out float alongA, out float alongB)) continue;
                        float stationA = math.lerp(a.Stations[i], a.Stations[i + 1], alongA), stationB = math.lerp(b.Stations[j], b.Stations[j + 1], alongB);
                        if (AtSharedNode(layout, a, stationA, b, stationB)) continue;
                        float sine = math.abs(Plan.Cross(math.normalizesafe(a.Points[i + 1] - a.Points[i]), math.normalizesafe(b.Points[j + 1] - b.Points[j])));
                        // One crossing, however many sample segments it touches.
                        bool duplicate = false;
                        foreach (var existing in crossings)
                            if (existing.A == a.Id && existing.B == b.Id && math.abs(existing.StationA - stationA) < 8f && math.abs(existing.StationB - stationB) < 8f) { duplicate = true; break; }
                        if (duplicate) continue;
                        crossings.Add(new Crossing { A = a.Id, B = b.Id, StationA = stationA, StationB = stationB, Sine = math.max(0.05f, sine) });
                    }
                }
            // Existing roads nearby are always below.
            foreach (var road in layout.Site.Obstacles)
            {
                if (road.Kind != ObstacleKind.Road && road.Kind != ObstacleKind.Rail) continue;
                foreach (var a in strands)
                    for (int i = 0; i + 1 < a.Points.Length; i++)
                        for (int j = 0; j + 1 < road.Points.Length; j++)
                            if (Plan.Intersect(a.Points[i], a.Points[i + 1], road.Points[j], road.Points[j + 1], out float alongA, out float alongB))
                            {
                                float sine = math.abs(Plan.Cross(math.normalizesafe(a.Points[i + 1] - a.Points[i]), math.normalizesafe(road.Points[j + 1] - road.Points[j])));
                                crossings.Add(new Crossing
                                {
                                    A = a.Id, B = -1, StationA = math.lerp(a.Stations[i], a.Stations[i + 1], alongA), Sine = math.max(0.05f, sine),
                                    Fixed = road, FixedHeight = math.lerp(road.Heights[j], road.Heights[j + 1], alongB), AOver = true,
                                });
                            }
            }
            return crossings;
        }

        /// <summary>
        /// Roads sharing a node touch there by design; that one point is not a crossing. Anywhere else they cross, even close
        /// to the node (a ramp curling back over the road it left), they need the full gap.
        /// </summary>
        private static bool AtSharedNode(Layout layout, Strand a, float stationA, Strand b, float stationB)
        {
            // A closed road (a ring) meets itself where it closes: its two ends are one point, not a crossing.
            if (a.Id == b.Id)
            {
                float apart = math.abs(stationA - stationB);
                if (a.StartNode == a.EndNode) apart = math.min(apart, a.Path.Length - apart);
                return apart < 30f;
            }
            float2 point = a.Path.PointAt(stationA);
            foreach (var node in layout.Nodes)
                if (a.Touches(node.Id) && b.Touches(node.Id) && math.distance(node.Position, point) < 3f) return true;
            return false;
        }

        /// <summary>
        /// Chooses which road goes over at each crossing and solves the profiles; false when no choice lets every road keep
        /// its grade. Writes the heights into the strands.
        /// </summary>
        public static bool Solve(Layout layout, List<Crossing> crossings, Weights weights, out string failure)
        {
            failure = null;
            var strands = layout.Strands;
            foreach (var strand in strands)
            {
                strand.Original = new float[strand.Points.Length];
                for (int k = 0; k < strand.Points.Length; k++) strand.Original[k] = layout.Site.Ground(strand.Points[k]);
                strand.Heights = new float[strand.Points.Length];
            }
            // One decision per pair of corridors (or one corridor crossing itself).
            var decisions = new Dictionary<long, int>();
            foreach (var crossing in crossings)
            {
                if (crossing.Fixed != null || Settled(strands[crossing.A], strands[crossing.B], out _)) continue;
                int p = strands[crossing.A].Corridor, q = strands[crossing.B].Corridor;
                long key = ((long)math.min(p, q) << 32) | (uint)math.max(p, q);
                if (!decisions.TryGetValue(key, out int decision)) decisions[key] = decision = decisions.Count;
                crossing.Decision = decision;
            }
            int count = decisions.Count;
            bool[] best = null;
            float bestCost = float.MaxValue;
            string lastFailure = "the ramps can't climb over each other within their grades";
            void Try(bool[] choice)
            {
                Orient(layout, crossings, choice);
                if (!Profiles(layout, crossings, out string why)) { lastFailure = why ?? lastFailure; return; }
                float cost = VerticalCost(layout, crossings, weights);
                if (cost < bestCost - 1e-4f) { bestCost = cost; best = (bool[])choice.Clone(); }
            }
            if (count <= ExhaustiveDecisions)
            {
                for (int mask = 0; mask < (1 << count); mask++)
                {
                    var choice = new bool[count];
                    for (int bit = 0; bit < count; bit++) choice[bit] = (mask & (1 << bit)) != 0;
                    Try(choice);
                }
            }
            else
            {
                // ponytail: greedy flips above 2^8 (0.4's 4-leg stacks); a branch and bound if they leave good designs behind.
                var choice = new bool[count];
                Try(choice);
                // No start that fits: walk from it, each step flipping a decision of the road that failed (the one flipped
                // least so far, ties to the lowest), until the profiles fit (a min-conflicts repair; many-leg designs need it).
                if (best == null)
                {
                    var flips = new int[count];
                    for (int step = 0; step < 2 * count && best == null; step++)
                    {
                        int failed = FailedStrand, pick = -1;
                        foreach (var crossing in crossings)
                        {
                            int d = crossing.Decision;
                            if (d < 0 || (crossing.A != failed && crossing.B != failed)) continue;
                            if (pick < 0 || flips[d] < flips[pick] || (flips[d] == flips[pick] && d < pick)) pick = d;
                        }
                        if (pick < 0) break;
                        flips[pick]++;
                        choice[pick] = !choice[pick];
                        Try(choice);
                    }
                    if (best != null) choice = (bool[])best.Clone();
                }
                // ponytail: one pass of improving flips for many decisions (each flip solves every profile again).
                for (int pass = 0; pass < (count > 16 ? 1 : 2); pass++)
                    for (int bit = 0; bit < count; bit++)
                    {
                        choice[bit] = !choice[bit];
                        float before = bestCost;
                        Try(choice);
                        if (!(bestCost < before)) choice[bit] = !choice[bit];
                        else choice = (bool[])best.Clone();
                    }
            }
            if (best == null) { failure = lastFailure; return false; }
            Orient(layout, crossings, best);
            Profiles(layout, crossings, out _);
            return true;
        }

        /// <summary>Applies a choice: decision false puts the higher corridor id over (ramps over trunks over main lines).</summary>
        /// <summary>
        /// A through highway keeps its level (TevBenji, 27 November 2026: ramps fly over the main line, the main line doesn't lift
        /// onto bridges for them); only two through roads, or a highway and its crossroad, choose which goes over.
        /// </summary>
        private static bool Settled(Strand a, Strand b, out bool aOver)
        {
            // A main line keeps its level for a street or a path too: they go over it (a path over it is a footbridge).
            bool aMain = a.Role == Role.Mainline || a.Role == Role.Collector, bMain = b.Role == Role.Mainline || b.Role == Role.Collector;
            // The crossroad goes over the highway too: the highway stays on the land, the crossroad bridges it (TevBenji's
            // feedback on a ten-end network, 28 November 2026: "the main road bridging straight over the middle").
            if (aMain && b.Role == Role.Crossroad) { aOver = false; return true; }
            if (bMain && a.Role == Role.Crossroad) { aOver = true; return true; }
            if (aMain && (b.Role == Role.Street || b.Role == Role.Path || b.Role == Role.Ring)) { aOver = false; return true; }
            if (bMain && (a.Role == Role.Street || a.Role == Role.Path || a.Role == Role.Ring)) { aOver = true; return true; }
            // Tracks, streets and paths anywhere else: whichever the cost prefers (a track climbs far at its grade, so it
            // mostly stays down).
            if (IsNetwork(a.Role) || IsNetwork(b.Role)) { aOver = false; return false; }
            // A collector road runs beside its main line, at its level.
            bool aThrough = a.Role == Role.Mainline || a.Role == Role.Crossroad || a.Role == Role.Collector;
            bool bThrough = b.Role == Role.Mainline || b.Role == Role.Crossroad || b.Role == Role.Collector;
            aOver = !aThrough;
            return aThrough != bThrough && (a.Role == Role.Mainline || b.Role == Role.Mainline || a.Role == Role.Collector || b.Role == Role.Collector);
        }

        private static bool IsNetwork(Role role) => role == Role.Street || role == Role.Path || role == Role.Track || role == Role.Ring;

        private static void Orient(Layout layout, List<Crossing> crossings, bool[] choice)
        {
            foreach (var crossing in crossings)
            {
                if (crossing.Fixed != null) continue;
                if (Settled(layout.Strands[crossing.A], layout.Strands[crossing.B], out bool aOver)) { crossing.AOver = aOver; continue; }
                int p = layout.Strands[crossing.A].Corridor, q = layout.Strands[crossing.B].Corridor;
                bool flip = choice[crossing.Decision];
                if (p == q) crossing.AOver = (crossing.StationA > crossing.StationB) != flip;
                else crossing.AOver = (p > q) != flip;
            }
        }

        public static float UnderHalfWidth(Layout layout, Crossing crossing) =>
            crossing.Fixed != null ? crossing.Fixed.HalfWidth : layout.Strands[crossing.Under].HalfWidth;

        /// <summary>Solves every profile, owners before the roads pinned to them, until nothing moves.</summary>
        private static bool Profiles(Layout layout, List<Crossing> crossings, out string failure)
        {
            failure = null;
            var strands = layout.Strands;
            foreach (var strand in strands) Array.Copy(strand.Original, strand.Heights, strand.Original.Length);
            for (int round = 0; round < 8; round++)
            {
                float moved = 0f;
                // Main lines, trunks and the crossroad own the nodes ramps hang off, so they go first.
                for (int pass = 0; pass < 2; pass++)
                    foreach (var strand in strands)
                    {
                        // A collector road hangs off its main line and carries ramps itself: it is solved with the main lines (it was
                        // made after them, so after them in the list), before the ramps.
                        bool owner = strand.Role == Role.Mainline || strand.Role == Role.Trunk || strand.Role == Role.Crossroad || strand.Role == Role.Split || strand.Role == Role.Collector;
                        if (owner != (pass == 0)) continue;
                        if (!Profile(layout, strand, crossings, out float change)) { failure = "a road can't climb or drop to where it has to be within its grade"; return false; }
                        moved = math.max(moved, change);
                    }
                if (moved < 0.02f) break;
            }
            return true;
        }

        /// <summary>The height of a node: an open end's own, else the road it sits on.</summary>
        public static float NodeHeight(Layout layout, int node, int asking, out bool known)
        {
            var n = layout.Nodes[node];
            known = true;
            if (!float.IsNaN(n.FixedHeight)) return n.FixedHeight;
            if (n.Host >= 0 && n.Host != asking) return HeightAt(layout.Strands[n.Host], n.HostStation);
            // A fork or join belongs to the trunk that ends there.
            foreach (var strand in layout.Strands)
                if (strand.Role == Role.Trunk && strand.Id != asking && (strand.StartNode == node || strand.EndNode == node))
                    return HeightAt(strand, strand.StartNode == node ? 0f : strand.Path.Length);
            known = false;
            return 0f;
        }

        public static float HeightAt(Strand strand, float station)
        {
            var stations = strand.Stations;
            if (station <= 0f) return strand.Heights[0];
            int last = stations.Length - 1;
            if (station >= stations[last]) return strand.Heights[last];
            float step = stations[last] / last;
            int index = math.min(last - 1, (int)(station / step));
            float fraction = (station - stations[index]) / math.max(1e-4f, stations[index + 1] - stations[index]);
            return math.lerp(strand.Heights[index], strand.Heights[index + 1], math.saturate(fraction));
        }

        public static float GroundAt(Strand strand, float station)
        {
            int last = strand.Stations.Length - 1;
            float step = strand.Stations[last] / last;
            int index = math.clamp((int)math.round(station / step), 0, last);
            return strand.Original[index];
        }

        /// <summary>
        /// Planned a little over the 8 m: both roads are built as straight lines between their piece ends, which can sit a few
        /// centimetres off the profile on either road.
        /// </summary>
        private const float PlanningMargin = 0.4f;

        /// <summary>How high a road must be over a crossing: 8 m deck to deck over the road below (GAME-FACTS 2).</summary>
        public static float Required(Layout layout, Crossing crossing)
        {
            var over = layout.Strands[crossing.Over];
            if (crossing.Fixed != null)
                return crossing.FixedHeight + Modes.Gap(over.Class, crossing.Fixed.Kind == ObstacleKind.Rail ? LegClass.Train : LegClass.Local) + PlanningMargin;
            // The lower road may climb under the deck: its highest point beneath it counts.
            var under = layout.Strands[crossing.Under];
            float reach = crossing.HalfSpan(under, over.HalfWidth) + 1f;
            float highest = float.MinValue;
            for (float offset = -reach; offset <= reach; offset += 2f)
                highest = math.max(highest, HeightAt(under, crossing.UnderStation + offset));
            // A roundabout's deck curves and breaks at its junctions, often next to the span: twice the margin.
            return math.max(highest, HeightAt(under, crossing.UnderStation + reach)) + Modes.Gap(over.Class, under.Class) + (over.Role == Role.Ring ? 2f : 1f) * PlanningMargin;
        }

        private static bool Profile(Layout layout, Strand strand, List<Crossing> crossings, out float change)
        {
            change = 0f;
            int count = strand.Points.Length;
            var stations = strand.Stations;
            float grade = strand.Grade;
            var lower = new float[count];
            var upper = new float[count];
            for (int k = 0; k < count; k++) { lower[k] = float.MinValue; upper[k] = float.MaxValue; }
            var stretches = HeldStretches(layout, strand, crossings, true);
            foreach (var (from, to, required) in stretches)
                // One sample further each way, so the stretch's exact edges (between samples) are at full height too.
                for (int k = 0; k < count; k++)
                    if (stations[k] >= from - Layout.Step && stations[k] <= to + Layout.Step) lower[k] = math.max(lower[k], required);
            // No sag on the way up to a crossing or down from it: between an end and its nearest crossing the road stays at
            // least as high as the lower of the two, over a dip in the hill (a ramp that dips after its diverge and climbs
            // again, a street that sags past its bridge and climbs the hill: beauty review, 29 November 2026).
            if (stretches.Count > 0 && strand.Role != Role.Ring)
            {
                float startHeight = NodeHeight(layout, strand.StartNode, strand.Id, out _), endHeight = NodeHeight(layout, strand.EndNode, strand.Id, out _);
                var (firstFrom, _, firstRequired) = stretches[0];
                var (_, lastTo, lastRequired) = stretches[stretches.Count - 1];
                bool upClear = !Passes(crossings, strand, 0f, firstFrom), downClear = !Passes(crossings, strand, lastTo, strand.Path.Length);
                for (int k = 0; k < count; k++)
                {
                    if (upClear && stations[k] < firstFrom) lower[k] = math.max(lower[k], math.min(startHeight, firstRequired));
                    if (downClear && stations[k] > lastTo) lower[k] = math.max(lower[k], math.min(endHeight, lastRequired));
                }
            }
            // Cones: no lower bound may need a climb steeper than the grade.
            for (int k = 1; k < count; k++) lower[k] = math.max(lower[k], lower[k - 1] - grade * (stations[k] - stations[k - 1]));
            for (int k = count - 2; k >= 0; k--) lower[k] = math.max(lower[k], lower[k + 1] - grade * (stations[k + 1] - stations[k]));
            float start = NodeHeight(layout, strand.StartNode, strand.Id, out bool pinnedStart);
            float end = NodeHeight(layout, strand.EndNode, strand.Id, out bool pinnedEnd);
            // A road whose crossing stretch reaches back to its node on this one holds that node up too (a single point's ramps
            // cross the highway right beside it).
            foreach (var attachment in strand.Attachments)
                foreach (var other in layout.Strands)
                {
                    if (other.Id == strand.Id) continue;
                    bool starts = other.StartNode == attachment.Node, ends = other.EndNode == attachment.Node;
                    if (!starts && !ends) continue;
                    foreach (var (from, to, required) in HeldStretches(layout, other, crossings, true))
                    {
                        if (!(starts && from <= 0.01f) && !(ends && to >= other.Path.Length - 0.01f)) continue;
                        for (int k = 0; k < count; k++) lower[k] = math.max(lower[k], required - grade * math.abs(stations[k] - attachment.Station));
                    }
                }
            // A junction another road hosts holds this one at its height there, the grade either way.
            foreach (var attachment in strand.Attachments)
            {
                var node = layout.Nodes[attachment.Node];
                if (node.Host < 0 || node.Host == strand.Id) continue;
                float held = HeightAt(layout.Strands[node.Host], node.HostStation);
                for (int k = 0; k < count; k++)
                {
                    float away = math.abs(stations[k] - attachment.Station);
                    lower[k] = math.max(lower[k], held - grade * away);
                    upper[k] = math.min(upper[k], held + grade * away);
                }
            }
            Beside(layout, strand, lower, upper);
            for (int k = 0; k < count; k++)
            {
                if (pinnedStart) { lower[k] = math.max(lower[k], start - grade * stations[k]); upper[k] = math.min(upper[k], start + grade * stations[k]); }
                float toEnd = stations[count - 1] - stations[k];
                if (pinnedEnd) { lower[k] = math.max(lower[k], end - grade * toEnd); upper[k] = math.min(upper[k], end + grade * toEnd); }
                if (lower[k] > upper[k] + 0.05f)
                {
                    FailedStrand = strand.Id;
                    if (Layout.Diagnose) lock (Failures) Failures.Add($"{strand.Role} {strand.Id} at {stations[k]:0}/{stations[count - 1]:0}: lower {lower[k]:0.0} upper {upper[k]:0.0} start {start:0.0}{(pinnedStart ? "" : "?")} end {end:0.0}{(pinnedEnd ? "" : "?")} grade {grade:0.000}");
                    return false;
                }
            }
            var heights = strand.Heights;
            var previous = (float[])heights.Clone();
            for (int k = 0; k < count; k++) heights[k] = math.clamp(strand.Original[k], lower[k], math.max(lower[k], upper[k]));
            if (pinnedStart) heights[0] = start;
            if (pinnedEnd) heights[count - 1] = end;
            // A closed road (a ring) meets itself: both ends at the start's height.
            if (strand.StartNode == strand.EndNode) heights[count - 1] = heights[0];
            // Limit the grade between neighbours both ways; the bounds above are themselves within the grade, so this stays inside them.
            for (int pass = 0; pass < 6; pass++)
            {
                bool moved = false;
                for (int k = 1; k < count; k++)
                {
                    if (k == count - 1 && pinnedEnd) continue;
                    float most = grade * (stations[k] - stations[k - 1]);
                    float limited = math.clamp(heights[k], heights[k - 1] - most, heights[k - 1] + most);
                    if (limited != heights[k]) { heights[k] = limited; moved = true; }
                }
                for (int k = count - 2; k >= 0; k--)
                {
                    if (k == 0 && pinnedStart) continue;
                    float most = grade * (stations[k + 1] - stations[k]);
                    float limited = math.clamp(heights[k], heights[k + 1] - most, heights[k + 1] + most);
                    if (limited != heights[k]) { heights[k] = limited; moved = true; }
                }
                if (!moved) break;
            }
            // A road something passes over keeps its corners: a curve there is built as chords that can rise under the deck.
            bool under = false;
            foreach (var crossing in crossings) under |= crossing.Fixed == null && crossing.Under == strand.Id;
            if (!under) Round(heights, lower, upper, pinnedStart, pinnedEnd);
            // Where the road can't break, the game builds one straight piece: plan it straight, so a road crossing over it is
            // set against the height it really has. Its ends stay where they were, inside every bound the grade allows.
            // Kept as it was where a straight line would break a bound (a zone running out of a held stretch).
            foreach (var (from, to) in NoCutZones(layout, strand, crossings))
            {
                float h0 = HeightAt(strand, from), h1 = HeightAt(strand, to);
                bool fits = true;
                for (int k = 0; k < count && fits; k++)
                    if (stations[k] > from && stations[k] < to)
                    {
                        float line = math.lerp(h0, h1, (stations[k] - from) / (to - from));
                        fits = line >= lower[k] - 0.01f && line <= upper[k] + 0.01f;
                    }
                if (!fits) continue;
                for (int k = 0; k < count; k++)
                    if (stations[k] > from && stations[k] < to) heights[k] = math.lerp(h0, h1, (stations[k] - from) / (to - from));
            }
            for (int k = 0; k < count; k++) change = math.max(change, math.abs(heights[k] - previous[k]));
            return true;
        }

        /// <summary>How far a ramp may be above or below the road beside it along its lead (under the game's 3.5 m join band).</summary>
        private const float BesideBand = 3f;

        /// <summary>
        /// How far a ramp may be above or below the main line along the taper where their decks overlap: a merge whose main line
        /// ran 9.1 m down to 1.8 m above the ramp beside it built as junk when forced (run 20261129-160727).
        /// </summary>
        private const float TaperBand = 1f;

        /// <summary>How far past a taper the main line beside it stays on fill, so it is down off any bridge before the taper.</summary>
        private const float TaperFillRun = 40f;

        /// <summary>
        /// Along its lead, a ramp stays within <see cref="BesideBand"/> of the road it leaves or joins
        /// beside it, or of the other branch at a fork or join (held at the node's height). The game splits a raised piece where
        /// it nears the ground, and the part no longer sharing the node is judged as crossing the road beside it: 4-9 m apart
        /// was refused NotEnoughClearance (docs/PLANNER-REQUESTS 11, t-compact-next; 12, loops leaving a raised main line).
        /// </summary>
        private static void Beside(Layout layout, Strand strand, float[] lower, float[] upper)
        {
            var stations = strand.Stations;
            float length = strand.Path.Length;
            foreach (bool start in new[] { true, false })
            {
                var node = layout.Nodes[start ? strand.StartNode : strand.EndNode];
                bool split = start ? node.Kind == NodeKind.Diverge || node.Kind == NodeKind.Fork : node.Kind == NodeKind.Merge || node.Kind == NodeKind.Join;
                if (!split || node.Host == strand.Id) continue;
                // Its lead parts from the other road as it ends (it curves away until clear, Layout.ExitLead), and its first
                // piece ends a node offset past that at the earliest: the game builds that piece's height as a straight line.
                float reach = (start ? strand.LeadStart : strand.LeadEnd) + GameShapes.NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab) + 2f;
                var host = node.Host >= 0 ? layout.Strands[node.Host] : null;
                float held = host == null ? NodeHeight(layout, node.Id, strand.Id, out _) : 0f;
                for (int k = 0; k < stations.Length; k++)
                {
                    float along = start ? stations[k] : length - stations[k];
                    if (along > reach) continue;
                    // An exit runs on ahead beside its host, an entry came along beside it.
                    float hostStation = node.HostStation + (start ? along : -along);
                    float beside = host != null ? HeightAt(host, hostStation) : held;
                    // Where the two decks still overlap (the taper) they are one road surface: level with each other.
                    bool taper = host != null && math.distance(strand.Points[k], host.Path.PointAt(math.clamp(hostStation, 0f, host.Path.Length))) < host.HalfWidth + strand.HalfWidth;
                    float band = taper ? TaperBand : BesideBand;
                    // Never against a crossing's own bound: there the rule check turns the design down instead.
                    lower[k] = math.max(lower[k], math.min(beside - band, upper[k]));
                    upper[k] = math.min(upper[k], math.max(beside + band, lower[k]));
                }
            }
        }

        /// <summary>
        /// The stretches of a highway built on fill however high (<see cref="MarkBridges"/>): from a diverge or merge until the
        /// ramp has parted from the main line, both its lead and the main line beside it. On a bridge the game cuts each piece
        /// where it nears the ground, and the raised part by the node, which no longer shares a node with the other road, can't
        /// part from it in time: the cloverleaf on a 10 % slope was refused at every such loop, 6.9-11.2 m up
        /// (docs/PLANNER-REQUESTS 12). On fill the game lays both on the ground.
        /// </summary>
        private static List<(float From, float To)> GroundedStretches(Layout layout, Strand strand)
        {
            var stretches = new List<(float From, float To)>();
            if (strand.Class != LegClass.Highway) return stretches;
            float length = strand.Path.Length;
            // As a ramp: along its own lead.
            foreach (bool start in new[] { true, false })
            {
                var node = layout.Nodes[start ? strand.StartNode : strand.EndNode];
                bool split = start ? node.Kind == NodeKind.Diverge : node.Kind == NodeKind.Merge;
                if (!split || node.Host < 0 || node.Host == strand.Id || layout.Strands[node.Host].Class != LegClass.Highway) continue;
                float reach = Parted(strand, start);
                stretches.Add(start ? (0f, reach) : (length - reach, length));
            }
            // As a main line: beside each ramp's lead, ahead of an exit and behind an entry, and a run further each way so it is
            // down off any bridge before the taper starts.
            foreach (var attachment in strand.Attachments)
            {
                if (attachment.Kind != NodeKind.Diverge && attachment.Kind != NodeKind.Merge) continue;
                var node = layout.Nodes[attachment.Node];
                if (node.Host != strand.Id) continue;
                bool exit = attachment.Kind == NodeKind.Diverge;
                foreach (var ramp in layout.Strands)
                {
                    if (ramp.Id == strand.Id || ramp.Class != LegClass.Highway || (exit ? ramp.StartNode : ramp.EndNode) != attachment.Node) continue;
                    float reach = Parted(ramp, exit);
                    stretches.Add(exit ? (attachment.Station - TaperFillRun, attachment.Station + reach + TaperFillRun)
                        : (attachment.Station - reach - TaperFillRun, attachment.Station + TaperFillRun));
                }
            }
            return stretches;
        }

        /// <summary>How far from its node a ramp runs beside the road it leaves or joins: its lead, and its first piece's node room.</summary>
        private static float Parted(Strand ramp, bool start) =>
            (start ? ramp.LeadStart : ramp.LeadEnd) + GameShapes.NodeOffset(ramp.Role, ramp.Class, ramp.Width, ramp.Prefab) + 2f;

        /// <summary>
        /// Vertical curves: the profile's corners (a ramp meeting the hill at full grade, a sag between two slopes) are rounded
        /// with a running mean about 40 m wide, three times over, inside the same bounds. A V where two grades meet reads as a
        /// kink (beauty review, 28 November 2026: "V-shaped profile dips"); real crests and sags are curves.
        /// </summary>
        private static void Round(float[] heights, float[] lower, float[] upper, bool pinnedStart, bool pinnedEnd)
        {
            int count = heights.Length;
            if (count < 5) return;
            const int half = 5;
            var sums = new float[count + 1];
            for (int pass = 0; pass < 3; pass++)
            {
                sums[0] = 0f;
                for (int k = 0; k < count; k++) sums[k + 1] = sums[k] + heights[k];
                for (int k = 0; k < count; k++)
                {
                    if ((k == 0 && pinnedStart) || (k == count - 1 && pinnedEnd)) continue;
                    // The window shrinks near the ends, so a pinned end stays where it is and its neighbours lean towards it.
                    int reach = math.min(half, math.min(k, count - 1 - k));
                    float mean = (sums[k + reach + 1] - sums[k - reach]) / (2 * reach + 1);
                    heights[k] = math.clamp(mean, lower[k], math.max(lower[k], upper[k]));
                }
            }
        }

        /// <summary>
        /// Where a road may not break, so the game draws one straight piece across: beside a ramp's lead (its own, or one
        /// leaving or joining it, slip roads included), over a two-way road's split, and over a road below (a node there would
        /// stand its pillar on it). Merged and in station order.
        /// </summary>
        public static List<(float From, float To)> NoCutZones(Layout layout, Strand strand, List<Crossing> crossings, bool pieces = false)
        {
            var zones = new List<(float From, float To)>();
            float length = strand.Path.Length;
            // Past a lead's end by the road's own node offset too: the node there takes that much road with it, and the two
            // roads must have parted before it (GameShapes).
            float offset = pieces ? GameShapes.NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab) + 1f : 0f;
            foreach (var other in layout.Strands)
            {
                var start = layout.Nodes[other.StartNode];
                var end = layout.Nodes[other.EndNode];
                if (start.Host == strand.Id && (start.Kind == NodeKind.Diverge || start.Kind == NodeKind.Fork)) zones.Add((start.HostStation, start.HostStation + other.LeadStart + offset));
                if (end.Host == strand.Id && (end.Kind == NodeKind.Merge || end.Kind == NodeKind.Join)) zones.Add((end.HostStation - other.LeadEnd - offset, end.HostStation));
            }
            foreach (var attachment in strand.Attachments)
                if (layout.SlipZone(attachment.Node, out float from, out float to)) zones.Add((from, to));
            if (strand.LeadStart > 0f) zones.Add((0f, strand.LeadStart + offset));
            if (strand.LeadEnd > 0f) zones.Add((length - strand.LeadEnd - offset, length));
            if (strand.SplitStart > 0f) zones.Add((0f, strand.SplitStart));
            if (strand.SplitEnd > 0f) zones.Add((length - strand.SplitEnd, length));
            foreach (var crossing in crossings)
                if (crossing.Over == strand.Id)
                {
                    float half = crossing.Span(strand, UnderHalfWidth(layout, crossing));
                    zones.Add((crossing.OverStation - half, crossing.OverStation + half));
                }
            zones.Sort((x, y) => x.From.CompareTo(y.From));
            var merged = new List<(float From, float To)>();
            foreach (var (from, to) in zones)
            {
                float a = math.max(0f, from), b = math.min(length, to);
                if (b <= a) continue;
                if (merged.Count > 0 && a <= merged[merged.Count - 1].To) merged[merged.Count - 1] = (merged[merged.Count - 1].From, math.max(merged[merged.Count - 1].To, b));
                else merged.Add((a, b));
            }
            return merged;
        }

        /// <summary>Which samples are bridge: over a crossing's footprint, or too high over the ground for a fill.</summary>
        public static void MarkBridges(Layout layout, List<Crossing> crossings)
        {
            foreach (var strand in layout.Strands)
            {
                strand.Bridge = new bool[strand.Points.Length];
                for (int k = 0; k < strand.Points.Length; k++) strand.Bridge[k] = strand.Heights[k] - strand.Original[k] > Standards.FillLimit;
                foreach (var (from, to) in GroundedStretches(layout, strand))
                    for (int k = 0; k < strand.Points.Length; k++)
                        if (strand.Stations[k] >= from && strand.Stations[k] <= to) strand.Bridge[k] = false;
            }
            foreach (var over in layout.Strands)
                foreach (var (from, to, _) in HeldStretches(layout, over, crossings, false))
                    for (int k = 0; k < over.Points.Length; k++)
                        if (over.Stations[k] >= from && over.Stations[k] <= to) over.Bridge[k] = true;
        }

        /// <summary>
        /// The stretches of a road held at crossing height, each ending where a piece can end: a crossing's span, spans closer
        /// than a piece merged into one, and a span ending just short of a node carried on to it (a piece can't end between
        /// them, and the straight deck from a lower node would dip over the road).
        /// </summary>
        public static List<(float From, float To, float Required)> HeldStretches(Layout layout, Strand strand, List<Crossing> crossings, bool heights)
        {
            var stretches = new List<(float From, float To, float Required)>();
            foreach (var crossing in crossings)
            {
                if (crossing.Over != strand.Id) continue;
                float half = crossing.Span(strand, UnderHalfWidth(layout, crossing));
                stretches.Add((crossing.OverStation - half, crossing.OverStation + half, heights ? Required(layout, crossing) : 0f));
            }
            if (stretches.Count == 0) return stretches;
            float minimum = Standards.MinimumPiece(strand.Width) + Layout.Step;
            // At least a piece long, so a piece can end at both edges (a shorter one leaves the deck to slope off over the road).
            for (int i = 0; i < stretches.Count; i++)
            {
                var (from, to, required) = stretches[i];
                float grow = math.max(0f, minimum - (to - from)) * 0.5f;
                stretches[i] = (from - grow, to + grow, required);
            }
            stretches.Sort((x, y) => x.From.CompareTo(y.From));
            // A through road doesn't dip between bridges this close: its vertical curves need longer, and the dip reads as a
            // roller coaster.
            bool through = strand.Role == Role.Mainline || strand.Role == Role.Trunk || strand.Role == Role.Collector || strand.Role == Role.Ring;
            // Nor does a flyover (or a crossroad) between two of its crossings unless it can come all the way down and run on the
            // ground a while: a deck that dips and climbs again reads as two bridges with a sag (beauty review, 28 November 2026).
            bool ramp = strand.Role == Role.Direct || strand.Role == Role.SemiDirect || strand.Role == Role.Loop || strand.Role == Role.Crossroad;
            // ponytail: not where two highways cross: there a held deck runs over the main lines beside it long enough that no
            // pillar can stand under it (pieces over 80 m). Upgrade: hold the deck only where it is clear of the roads below.
            bool held = layout.Site.Kind != SiteKind.System4;
            float gap = through ? math.max(minimum, ThroughDip) : minimum;
            // A highway ring (a network's hub) lifted anywhere is lifted all round: one level, as a rotary's deck is. A street
            // roundabout follows the land between the roads it crosses, as any road does.
            if (strand.Role == Role.Ring && strand.Class == LegClass.Highway)
            {
                float most = float.MinValue;
                foreach (var stretch in stretches) most = math.max(most, stretch.Required);
                return new List<(float From, float To, float Required)> { (0f, strand.Path.Length, most) };
            }
            var merged = new List<(float From, float To, float Required)> { stretches[0] };
            for (int i = 1; i < stretches.Count; i++)
            {
                var last = merged[merged.Count - 1];
                if (stretches[i].From - last.To < gap) merged[merged.Count - 1] = (last.From, math.max(last.To, stretches[i].To), math.max(last.Required, stretches[i].Required));
                // A flyover too close to come down between two crossings stays up between them, its deck running straight from
                // one crossing's height to the other's (held in steps the grade smooths; each crossing keeps its own height, so
                // neither end is held higher than it was).
                else if (ramp && held && stretches[i].From - last.To < RampDip(strand) && !Passes(crossings, strand, last.To, stretches[i].From))
                {
                    const int steps = 4;
                    for (int k = 0; k < steps; k++)
                        merged.Add((math.lerp(last.To, stretches[i].From, k / (float)steps), math.lerp(last.To, stretches[i].From, (k + 1) / (float)steps),
                            math.lerp(last.Required, stretches[i].Required, k / (float)(steps - 1))));
                    merged.Add(stretches[i]);
                }
                else merged.Add(stretches[i]);
            }
            // Nodes and the leads beside them: a ramp's lead runs beside this road from its node, and no piece may end there, so
            // a stretch that reaches into a lead carries on to the lead's node.
            var nodes = new List<(float Station, float Before, float After, int Node)> { (0f, 0f, 0f, strand.StartNode), (strand.Path.Length, 0f, 0f, strand.EndNode) };
            foreach (var attachment in strand.Attachments)
            {
                float before = 0f, after = 0f;
                foreach (var other in layout.Strands)
                {
                    if (other.StartNode == attachment.Node && other.Id != strand.Id) after = math.max(after, other.LeadStart);
                    if (other.EndNode == attachment.Node && other.Id != strand.Id) before = math.max(before, other.LeadEnd);
                }
                nodes.Add((attachment.Station, before, after, attachment.Node));
            }
            // A lead's zone reaches past its end by the road's node offset (no piece end until the roads have parted, GameShapes).
            float offset = GameShapes.NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab) + 1f;
            for (int i = 0; i < merged.Count; i++)
            {
                var (from, to, required) = merged[i];
                foreach (var (node, lead, trail, id) in nodes)
                {
                    float before = lead > 0f ? lead + offset : 0f, after = trail > 0f ? trail + offset : 0f;
                    // No piece can end within the node's room (its cut and this road's offset, GameShapes): carried on to it.
                    float room = math.max(minimum, GameShapes.Cut(layout, strand, id) + offset);
                    // Carried on to a node, the stretch also reaches a room's length back from it, so its other end can be a piece end.
                    bool junction = room > minimum + 0.01f;
                    if (node > to && node - before - to < room) { to = node; if (junction) from = math.min(from, node - room); }
                    if (node < from && from - (node + after) < room) { from = node; if (junction) to = math.max(to, node + room); }
                    // A stretch ending inside the zone after a node (or starting inside the one before it) carries on through it.
                    if (after > 0f && node <= to && to < node + after) to = node + after;
                    if (before > 0f && node >= from && from > node - before) from = node - before;
                }
                merged[i] = (math.max(0f, from), math.min(strand.Path.Length, to), required);
            }
            return merged;
        }

        /// <summary>The least run of a through road between two of its bridges for it to come down in between.</summary>
        private const float ThroughDip = 150f;

        /// <summary>Whether a road passes under another between two of its stations (then it comes down between its bridges).</summary>
        private static bool Passes(List<Crossing> crossings, Strand strand, float from, float to)
        {
            foreach (var crossing in crossings)
                if (crossing.Under == strand.Id && crossing.Fixed == null && crossing.UnderStation > from && crossing.UnderStation < to) return true;
            return false;
        }

        /// <summary>The least run of a ramp between two of its bridges for it to come down in between: down and up at its grade, and 60 m on the ground.</summary>
        private static float RampDip(Strand strand) => 2f * (Standards.CrossingGap + PlanningMargin) / math.max(0.02f, strand.Grade) + 60f;

        /// <summary>The cost of a vertical choice: bridge deck, height, earth moved, levels, weighted by the Priority.</summary>
        private static float VerticalCost(Layout layout, List<Crossing> crossings, Weights weights)
        {
            MarkBridges(layout, crossings);
            float deck = 0f, earth = 0f, highest = 0f;
            foreach (var strand in layout.Strands)
                for (int k = 1; k < strand.Points.Length; k++)
                {
                    float run = strand.Stations[k] - strand.Stations[k - 1];
                    float rise = strand.Heights[k] - strand.Original[k];
                    highest = math.max(highest, rise);
                    if (strand.Bridge[k]) deck += run * strand.Width;
                    else earth += math.abs(rise) * (strand.Width + 2f * Standards.Shoulder + math.abs(rise) / Standards.BankGrade) * run;
                }
            return weights[Term.BridgeArea] * deck / Score.Scale(Term.BridgeArea) + weights[Term.Earthwork] * earth / Score.Scale(Term.Earthwork)
                + weights[Term.Height] * highest / Score.Scale(Term.Height) + weights[Term.Levels] * LevelCount(layout, crossings) / Score.Scale(Term.Levels);
        }

        /// <summary>
        /// Road levels at the busiest point (as the catalogue counts them): at each crossing, the distinct heights of every
        /// road passing within a few metres, a band of 5 m apart counting as a level.
        /// </summary>
        public static int LevelCount(Layout layout, List<Crossing> crossings)
        {
            int most = 1;
            var heights = new List<float>();
            foreach (var crossing in crossings)
            {
                if (crossing.Fixed != null) continue;
                float2 point = layout.Strands[crossing.Over].Path.PointAt(crossing.OverStation);
                heights.Clear();
                foreach (var strand in layout.Strands)
                {
                    float nearest = float.MaxValue, height = 0f;
                    for (int k = 0; k < strand.Points.Length; k++)
                    {
                        float distance = math.distancesq(strand.Points[k], point);
                        if (distance < nearest) { nearest = distance; height = strand.Heights[k]; }
                    }
                    if (math.sqrt(nearest) <= strand.HalfWidth + 6f) heights.Add(height);
                }
                heights.Sort();
                int levels = heights.Count > 0 ? 1 : 0;
                for (int i = 1; i < heights.Count; i++) if (heights[i] - heights[i - 1] >= 5f) levels++;
                most = math.max(most, levels);
            }
            return most;
        }
    }
}
