// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// Cuts every road into the pieces the game builds (PRD FR-16, FR-17, GAME-FACTS 3–6) and writes them into the plan:
    /// - a piece ends at every node (diverge, merge, terminal, lane change) and where the road changes between ground and bridge;
    /// - an elevated piece is at most 80 m, a ground one 200 m, and none turns more than 60° (one cubic stays on the arc);
    /// - the game makes a piece's height a straight line between its ends, so an elevated road also breaks where its profile
    ///   bends by more than <see cref="Standards.HeightTolerance"/>;
    /// - no piece ends over a road below (its pillar would stand on it), nor inside a ramp's lead, where it still runs beside
    ///   the road it leaves (the game exempts only the pieces that share the node).
    /// </summary>
    internal static class Pieces
    {
        private const float MaximumTurn = math.PI / 3f;

        /// <summary>Smoothed, a curve is cut into enough even pieces that each turns about this much in all (a target, not a limit).</summary>
        private const float MaximumSmoothTurn = math.PI / 4f;

        /// <summary>The shortest piece a street starts with at its open end.</summary>
        private const float StreetEndPiece = 40f;

        public static void Emit(Layout layout, List<Crossing> crossings, Ground ground, InterchangePlan plan)
        {
            var site = layout.Site;
            bool smooth = !site.Request.Rough && !layout.Plain && Smooth.On("cuts");
            float GroundAt(float2 point)
            {
                if (ground == null) return site.Ground(point);
                float value = ground.Sample(point);
                return math.isfinite(value) ? value : site.Ground(point);
            }

            // Joints: one per node, at its solved height.
            var nodeJoint = new int[layout.Nodes.Count];
            foreach (var node in layout.Nodes)
            {
                float height = Levels.NodeHeight(layout, node.Id, -1, out bool known);
                if (!known) height = site.Ground(node.Position);
                node.Height = height;
                nodeJoint[node.Id] = plan.Joints.Count;
                plan.Joints.Add(new PlanJoint
                {
                    Position = site.ToWorld(new float3(node.Position.x, height, node.Position.y)), Kind = node.Kind == NodeKind.Junction ? JointKind.Junction : node.Kind == NodeKind.Joint ? JointKind.Joint : (JointKind)(int)node.Kind,
                    End = node.End, Node = node.GameNode, Elevation = height - GroundAt(node.Position),
                });
            }

            // Every road's samples, for finding the roads under a pillar.
            var roads = new SpatialBuckets<(int Strand, int Segment)>(32f);
            foreach (var strand in layout.Strands)
                for (int segment = 0; segment + 1 < strand.Points.Length; segment++)
                    roads.Add(math.min(strand.Points[segment], strand.Points[segment + 1]), math.max(strand.Points[segment], strand.Points[segment + 1]), (strand.Id, segment));

            foreach (var strand in layout.Strands)
            {
                int count = strand.Points.Length;
                var elevation = new float[count];
                for (int k = 0; k < count; k++) elevation[k] = strand.Heights[k] - GroundAt(strand.Points[k]);
                float length = strand.Path.Length;
                // A road's own node offset at both ends (a crossroad carriageway may be a one-way highway, with a highway's offset).
                float widest = strand.Width;
                if (strand.WidthFollowsLanes)
                {
                    int start = layout.Nodes[strand.StartNode].End, end = layout.Nodes[strand.EndNode].End;
                    if (start >= 0) widest = math.max(widest, Standards.OneWayWidth(site.Request.Ends[start].LanesIn));
                    if (end >= 0) widest = math.max(widest, Standards.OneWayWidth(site.Request.Ends[end].LanesOut));
                }
                float minimum = math.max(strand.Role == Role.Crossroad ? 8f : Standards.MinimumPiece(widest),
                    2f * GameShapes.NodeOffset(strand.Role, strand.Class, widest, strand.Prefab) + 0.2f);

                // On a steep street a short bridge approach can put its pillar over the preceding road piece.
                if (layout.SpaceStreetPillars && Modes.IsStreet(strand.Class) && System.Array.Exists(elevation, height => height > 0.75f))
                    minimum = math.max(minimum, GameShapes.PillarNeed(strand.HalfWidth + 0.5f, strand.Width + 1f, new float2(1f, 0f), new float2(1f, 0f)) + 0.5f);
                var hard = new List<float> { 0f, length };
                foreach (var attachment in strand.Attachments) hard.Add(attachment.Station);
                hard.Sort();
                // How far the next piece end must keep from each node: the node's cut on this road (a junction's corner and the
                // largest node offset of the roads meeting it, GameShapes) plus this road's own offset at the far end.
                float own = GameShapes.NodeOffset(strand.Role, strand.Class, widest, strand.Prefab);
                var rooms = new Dictionary<float, float>();
                void Room(float station, int node)
                {
                    float room = math.max(minimum, GameShapes.Cut(layout, strand, node) + own + 0.2f);
                    // Every edge meeting a street junction needs half the widest street's width (12 m at most) before its next node (GameRules.JunctionEdges).
                    float junctionRoom = JunctionStreetRoom(layout, strand, node);
                    if (junctionRoom > 0f) room = math.max(room, junctionRoom + 0.2f);
                    rooms[station] = rooms.TryGetValue(station, out float known) ? math.max(known, room) : room;
                }
                Room(0f, strand.StartNode);
                Room(length, strand.EndNode);
                // A street's first piece at its open end: the game folded 12-24 m ones (docs/PLANNER-REQUESTS 9, service4 sites).
                // Motor roads only: a raised path's pieces stop at 36 m, so a footbridge link couldn't be cut at all.
                if (Modes.IsStreet(strand.Class))
                    foreach (var (station, node) in new[] { (0f, strand.StartNode), (length, strand.EndNode) })
                        if (layout.Nodes[node].Kind == NodeKind.OpenEnd) rooms[station] = math.max(rooms[station], math.min(StreetEndPiece, length));
                // A highway's end carried straight on up a grade over 5 %: the game refuses the one edge it merges the two into, unless
                // this first piece is long enough that the two together pass its longest edge (GameRules.SteepMerge).
                foreach (var (station, start) in new[] { (0f, true), (length, false) })
                {
                    var node = layout.Nodes[start ? strand.StartNode : strand.EndNode];
                    if (!Smooth.Merges(layout, strand, start) || !site.Request.Ends[node.End].Highway || !GameRules.SteepMerge(site.Request.Ends[node.End])) continue;
                    // Never longer than the game builds one: with the city's edge unknown (0) the merge-free piece is 205 m, and
                    // holding that much uncut made a 482 m piece the rules refused (his 30 November site's highway link).
                    rooms[station] = math.max(rooms[station], math.min(math.min(GameRules.MergeFreePiece(site.Request.Ends[node.End]), length), GameRules.LongestEdge));
                }
                foreach (var attachment in strand.Attachments) Room(attachment.Station, attachment.Node);
                float RoomAt(float station) => rooms.TryGetValue(station, out float room) ? room : minimum;
                // Two sets of no-break zones: the hard ones (leads, splits, over a road below) bind every cut; the soft ones also
                // reach a node offset further past each lead (the roads part before a node, GameShapes) and keep pillars off the
                // roads below, and bind every cut but a crossing's span edge, which the deck over the road needs more.
                // A span edge sits past the crossing's own pillar zone already (Crossing.Span), so pillar zones bind the other cuts.
                var hardZones = Levels.NoCutZones(layout, strand, crossings);
                var pillars = new List<(float From, float To)>();
                PillarZones(layout, strand, elevation, roads, pillars);
                var zones = Levels.NoCutZones(layout, strand, crossings, true);
                PillarZones(layout, strand, elevation, roads, zones);
                bool OnPillarZone(float station)
                {
                    foreach (var (from, to) in pillars) if (station > from + 0.01f && station < to - 0.01f) return true;
                    return false;
                }
                // The held stretch's ends are where pieces should end; one whose pillar would stand on a road below slides out a
                // few metres (the 0.4 m planning margin over the 8 m covers the deck's slope over that).
                var spans = new List<float>();
                float Out(float edge, float direction)
                {
                    for (float slide = 0f; slide <= 6f; slide += 1f)
                        if (!OnPillarZone(edge + direction * slide)) return math.clamp(edge + direction * slide, 0f, length);
                    return edge;
                }
                foreach (var (from, to, _) in Levels.HeldStretches(layout, strand, crossings, false))
                {
                    spans.Add(Out(from, -1f));
                    spans.Add(Out(to, 1f));
                }
                // Over a cutting the road's bridge ends where the deck is clear of the track or path below, its ends well up
                // over the cutting's banks, so the whole piece is a bridge (a piece laid on the ground would drop into it).
                foreach (var (from, to) in Levels.CuttingSpans(layout, strand, crossings))
                {
                    spans.Add(Out(from, -1f));
                    spans.Add(Out(to, 1f));
                }
                // Where the plan changes from line to arc or turns the other way: one cubic follows one segment well, not two.
                var bends = new List<float>();
                {
                    float travelled = 0f;
                    var segments = strand.Path.Segments;
                    // A spiral's curvature steps by a small share of the road's sharpest at each of its short arcs: on a road the
                    // pass eased only a real jump (in a lead it kept as laid) needs a break; a road left as laid breaks at every one.
                    float sharpest = 0f;
                    foreach (var segment in segments) sharpest = math.max(sharpest, math.abs(segment.Curvature));
                    float jump = smooth && strand.Laid != null ? math.max(1e-5f, 0.3f * sharpest) : 1e-5f;
                    for (int s = 0; s + 1 < segments.Count; s++)
                    {
                        travelled += segments[s].Length;
                        if (math.abs(segments[s].Curvature - segments[s + 1].Curvature) > jump) bends.Add(travelled);
                    }
                }

                bool InZone(float station, bool span = false)
                {
                    foreach (var (from, to) in span ? hardZones : zones) if (station > from + 0.01f && station < to - 0.01f) return true;
                    return false;
                }
                // A crossing's held stretch ends in nodes wherever it can: the deck over the road is then a straight line between
                // two ends at full height.
                foreach (float edge in spans)
                {
                    bool clear = edge > RoomAt(0f) && edge < length - RoomAt(length) && !InZone(edge, true);
                    foreach (float other in hard) if (math.abs(other - edge) < RoomAt(other)) clear = false;
                    if (clear) hard.Add(edge);
                }
                // A ramp's first piece ends as soon as it has parted from the road beside it, where it is still within the
                // join band of it (Levels.Beside): the game builds the piece's height as a straight line, and a longer one
                // would rise out of the band beside the other road (docs/PLANNER-REQUESTS 11, 12).
                foreach (bool first in new[] { true, false })
                {
                    var end = layout.Nodes[first ? strand.StartNode : strand.EndNode];
                    bool split = first ? end.Kind == NodeKind.Diverge || end.Kind == NodeKind.Fork : end.Kind == NodeKind.Merge || end.Kind == NodeKind.Join;
                    if (!split || end.Host == strand.Id) continue;
                    float parted = (first ? strand.LeadStart : strand.LeadEnd) + own + 2f;
                    float station = first ? parted : length - parted;
                    bool clear = parted < length * 0.5f && !InZone(station);
                    foreach (float other in hard) if (math.abs(other - station) < RoomAt(other)) clear = false;
                    if (clear) hard.Add(station);
                }
                // A split's reverse curve is two pieces, cut where the halves have parted (Levels.SplitBreak), unless that is over a
                // road below or where a pillar can't stand.
                if (smooth && Smooth.On("splitcut"))
                    foreach (bool first in new[] { true, false })
                    {
                        float split = first ? strand.SplitStart : strand.SplitEnd;
                        if (split <= 0f) continue;
                        float station = Levels.SplitBreak(layout, strand, first);
                        if (float.IsNaN(station)) continue;
                        bool clear = !InZone(station, true) && !InZone(station);
                        foreach (float other in hard) if (math.abs(other - station) < RoomAt(other)) clear = false;
                        if (clear) hard.Add(station);
                    }
                // The piece the game merges into the city's road ends where the smooth pass held the road straight and on the
                // road's own grade, so the merged edge is one straight road (Smooth.CityPiece).
                if (smooth && Smooth.On("citycut"))
                    foreach (bool first in new[] { true, false })
                    {
                        if (!Smooth.Merges(layout, strand, first) || length < 3f * Smooth.CityPiece) continue;
                        // Up a steep end the first piece must be long instead (the room above).
                        var cityEnd = site.Request.Ends[layout.Nodes[first ? strand.StartNode : strand.EndNode].End];
                        if (cityEnd.Highway && GameRules.SteepMerge(cityEnd)) continue;
                        float station = first ? Smooth.CityPiece : length - Smooth.CityPiece;
                        // Only where the road runs straight on there: a cut inside a bend would crowd out the one where it starts.
                        if (math.abs(strand.Path.TurnBetween(first ? 0f : station, first ? station : length)) > math.radians(1f)) continue;
                        // Optional, like the split's: never over a road below or where a pillar can't stand.
                        bool clear = !InZone(station, true) && !InZone(station);
                        foreach (float other in hard) if (math.abs(other - station) < RoomAt(other)) clear = false;
                        if (clear) hard.Add(station);
                    }
                hard.Sort();

                // Soft breaks: split ends, ground and bridge changes, and the bends of an elevated profile.
                var soft = new List<float>();
                if (strand.SplitStart > 0f) soft.Add(strand.SplitStart);
                if (strand.SplitEnd > 0f) soft.Add(length - strand.SplitEnd);
                for (int k = 1; k < count; k++)
                    if ((elevation[k] > 0.75f) != (elevation[k - 1] > 0.75f)) soft.Add(strand.Stations[k]);
                // A tunnel's portals: the cutting ends there and the tunnel begins. The game builds the piece into the portal as its
                // own cutting (GAME-FACTS 10), so that piece ends a portal piece in, and the rest are tunnel pieces.
                if (strand.Tunnel != null)
                    for (int k = 1; k < count; k++)
                        if (strand.Tunnel[k] != strand.Tunnel[k - 1])
                        {
                            float portal = strand.Stations[strand.Tunnel[k] ? k : k - 1];
                            soft.Add(portal);
                            soft.Add(portal + (strand.Tunnel[k] ? 1f : -1f) * Modes.PortalPiece(strand.Class));
                        }
                Bends(strand, elevation, soft);
                soft.Sort();

                var cuts = new List<float>();
                for (int h = 0; h + 1 < hard.Count; h++)
                {
                    float a = hard[h], b = hard[h + 1];
                    if (b - a < 0.01f) continue;
                    // Crossing edges first, then the other soft breaks where they leave every piece long enough.
                    var stops = new List<float> { a, b };
                    bool Fits(float station, bool span = false)
                    {
                        if (station <= a + RoomAt(a) || station >= b - RoomAt(b) || InZone(station, span)) return false;
                        foreach (float stop in stops) if (math.abs(stop - station) < RoomAt(stop)) return false;
                        return true;
                    }
                    foreach (float station in spans) if (Fits(station, true)) stops.Add(station);
                    foreach (float station in bends) if (Fits(station)) stops.Add(station);
                    foreach (float station in soft) if (Fits(station)) stops.Add(station);
                    stops.Sort();
                    for (int s = 0; s + 1 < stops.Count; s++)
                    {
                        cuts.Add(stops[s]);
                        Subdivide(strand, elevation, stops[s], stops[s + 1], minimum, RoomAt(stops[s]), RoomAt(stops[s + 1]), zones, cuts, smooth ? Turned(strand) : null);
                    }
                }
                cuts.Add(length);
                cuts.Sort();

                // The pieces, joined end to end.
                int previousJoint = nodeJoint[strand.StartNode];
                for (int c = 0; c + 1 < cuts.Count; c++)
                {
                    float s0 = cuts[c], s1 = cuts[c + 1];
                    if (s1 - s0 < 0.05f) continue;
                    int endJoint;
                    if (c + 1 == cuts.Count - 1) endJoint = nodeJoint[strand.EndNode];
                    else
                    {
                        int node = NodeAt(strand, s1);
                        if (node >= 0) endJoint = nodeJoint[node];
                        else
                        {
                            float2 point = strand.Path.PointAt(s1);
                            float height = Levels.HeightAt(strand, s1);
                            endJoint = plan.Joints.Count;
                            plan.Joints.Add(new PlanJoint { Position = site.ToWorld(new float3(point.x, height, point.y)), Kind = JointKind.Joint, Elevation = height - GroundAt(point) });
                        }
                    }
                    plan.Pieces.Add(Piece(layout, strand, s0, s1, plan.Joints[previousJoint], plan.Joints[endJoint], previousJoint, endJoint, site, smooth));
                    previousJoint = endJoint;
                }
            }
        }

        /// <summary>
        /// Where a raised road may not end a piece because the pillar under the node would stand on a road below it that it
        /// doesn't cross there (running beside or under it), beam and all (GameShapes.PillarNeed). Added to the zones, merged.
        /// </summary>
        private static void PillarZones(Layout layout, Strand strand, float[] elevation, SpatialBuckets<(int Strand, int Segment)> roads, List<(float From, float To)> zones)
        {
            var near = new List<(int Strand, int Segment)>();
            var added = new List<(float From, float To)>();
            float elevationOf(Strand road, int k) => road.Heights[k] - road.Original[k];
            for (int k = 0; k < strand.Points.Length; k++)
            {
                if (elevation[k] <= 0.75f) continue;
                float2 point = strand.Points[k];
                float2 heading = Plan.Direction(strand.Path.AngleAt(strand.Stations[k]));
                near.Clear();
                roads.Within(point, 30f, near);
                foreach (var (other, segment) in near)
                {
                    if (other == strand.Id) continue;
                    var lower = layout.Strands[other];
                    // A pillar stands on the ground over a tunnel.
                    if (lower.Tunnel != null && lower.Tunnel[segment] && lower.Tunnel[segment + 1]) continue;
                    float2 a = lower.Points[segment], b = lower.Points[segment + 1];
                    float distance = Plan.DistanceToSegment(point, a, b, out float fraction);
                    float below = math.lerp(lower.Heights[segment], lower.Heights[segment + 1], fraction);
                    if (below > strand.Heights[k] - 2f) continue;
                    // As the rule measures it (Rules: the lower deck's width, the upper deck's beam), a little wider.
                    float lowerHalf = 0.5f * lower.WidthAt(math.lerp(lower.Stations[segment], lower.Stations[segment + 1], fraction)) + (elevationOf(lower, segment) > 0.75f ? 0.5f : 0f);
                    if (distance >= GameShapes.PillarNeed(lowerHalf, strand.WidthAt(strand.Stations[k]) + 1f, heading, b - a) + 0.3f + layout.PillarMargin) continue;
                    added.Add((strand.Stations[k] - Layout.Step * 0.55f, strand.Stations[k] + Layout.Step * 0.55f));
                    break;
                }
            }
            if (added.Count == 0) return;
            added.AddRange(zones);
            added.Sort((x, y) => x.From.CompareTo(y.From));
            zones.Clear();
            foreach (var (from, to) in added)
            {
                if (zones.Count > 0 && from <= zones[zones.Count - 1].To) zones[zones.Count - 1] = (zones[zones.Count - 1].From, math.max(zones[zones.Count - 1].To, to));
                else zones.Add((from, to));
            }
        }

        private static int NodeAt(Strand strand, float station)
        {
            foreach (var attachment in strand.Attachments) if (math.abs(attachment.Station - station) < 0.01f) return attachment.Node;
            return -1;
        }

        /// <summary>Minimum edge length into a street junction (GameRules.JunctionEdges): half the widest other street meeting at this node, 12 m at most; 0 when not a street junction.</summary>
        private static float JunctionStreetRoom(Layout layout, Strand self, int nodeId)
        {
            if (Modes.FamilyOf(self.Class) != Family.Motor) return 0f;
            int arms = 0;
            float widest = 0f;
            foreach (var other in layout.Strands)
            {
                int hits = 0;
                if (other.StartNode == nodeId) hits++;
                if (other.EndNode == nodeId) hits++;
                if (hits == 0)
                    foreach (var attachment in other.Attachments)
                        if (attachment.Node == nodeId) { hits += 2; break; }
                if (hits == 0) continue;
                arms += hits;
                // A strand passing through the junction (hits >= 2) meets it with another piece of its own width.
                if ((other.Id != self.Id || hits >= 2) && Modes.IsStreet(other.Class)) widest = math.max(widest, other.Width);
            }
            var node = layout.Nodes[nodeId];
            if (node.End >= 0)
            {
                arms++;
                var end = layout.Site.Request.Ends[node.End];
                if (!end.Highway && Modes.IsStreet(Modes.Of(end))) widest = math.max(widest, end.Width);
            }
            return arms >= 3 && widest > 0f ? math.min(widest * 0.5f, GameRules.JunctionRoom) : 0f;
        }

        /// <summary>
        /// Bends of the profile, by Douglas–Peucker on (station, height) at the height tolerance. Every road, not only
        /// bridges: a road below a bridge is also built as straight lines between its piece ends, and a sag left inside one
        /// piece would rise under the bridge.
        /// </summary>
        private static void Bends(Strand strand, float[] elevation, List<float> into) => Simplify(strand, 0, strand.Points.Length - 1, into);

        private static void Simplify(Strand strand, int first, int last, List<float> into)
        {
            if (last - first < 2) return;
            float s0 = strand.Stations[first], s1 = strand.Stations[last], h0 = strand.Heights[first], h1 = strand.Heights[last];
            int worst = -1;
            float most = Standards.HeightTolerance;
            for (int k = first + 1; k < last; k++)
            {
                float line = math.lerp(h0, h1, (strand.Stations[k] - s0) / math.max(1e-3f, s1 - s0));
                float off = math.abs(strand.Heights[k] - line);
                if (off > most) { most = off; worst = k; }
            }
            if (worst < 0) return;
            into.Add(strand.Stations[worst]);
            Simplify(strand, first, worst, into);
            Simplify(strand, worst, last, into);
        }

        /// <summary>
        /// Cuts a stretch that is too long or turns too much into even pieces: each cut goes to the free station nearest its even
        /// place that keeps the piece before it short enough (out of no-break zones, a node's room from the last cut), else to
        /// the even place itself. (Skipping a cut whose zone had no usable edge, as before, left pieces of 85-130 m beside
        /// flyovers' leads and pillars.)
        /// </summary>
        private static void Subdivide(Strand strand, float[] elevation, float a, float b, float minimum, float roomA, float roomB, List<(float From, float To)> zones, List<float> cuts, float[] turned = null)
        {
            // Smoothed (turned given): a curve is cut into enough even pieces by all it turns either way, an S included, and a
            // raised stretch finely enough that a joint changes grade by about GradeStep at most (the game builds a raised piece's
            // height as a straight line, so a vertical curve shows as a joint at every piece end). The hard limits stay as rough.
            float Turn(float from, float to) => turned != null ? Along(strand, turned, to) - Along(strand, turned, from) : math.abs(strand.Path.TurnBetween(from, to));
            bool elevated = false;
            // A tunnel's pieces as short as a bridge's: the game draws each straight between its ends under the ground too.
            for (int k = 0; k < strand.Points.Length; k++)
                if (strand.Stations[k] >= a - 0.1f && strand.Stations[k] <= b + 0.1f && (elevation[k] > 0.75f || (strand.Tunnel != null && strand.Tunnel[k]))) elevated = true;
            // An end in the air makes the whole piece a bridge (the build forces it), even over a fill between samples.
            // (A little under the build's 0.75 m: an end's elevation is read off the graded ground at the joint, a hair off the samples.)
            elevated |= Along(strand, elevation, a) > 0.5f || Along(strand, elevation, b) > 0.5f;
            float limit = (elevated ? Modes.LongestRaisedPiece(strand.Class) : Standards.MaximumGroundPiece) - 0.5f;
            bool Blocked(float station)
            {
                foreach (var (from, to) in zones) if (station > from + 0.01f && station < to - 0.01f) return true;
                return false;
            }
            float previous = a;
            for (int guard = 0; guard < 64; guard++)
            {
                float rest = b - previous;
                int left = (int)math.max(math.ceil(rest / limit), math.ceil(math.abs(strand.Path.TurnBetween(previous, b)) / MaximumTurn));
                // Smoothed, a curve is cut into more, even pieces (by all it turns, and on a raised vertical curve by its change of
                // grade), but those extra cuts are a nicety: never forced where a pillar or a parting can't have one.
                bool needed = left > 1;
                if (turned != null) left = math.max(left, (int)math.ceil(Turn(previous, b) / MaximumSmoothTurn));
                if (turned != null && elevated && Smooth.On("vertical")) left = math.max(left, (int)math.ceil(GradeChange(strand, previous, b) / GradeStep - 0.25f));
                if (left <= 1) break;
                float target = previous + rest / left;
                float low = previous + (previous == a ? roomA : minimum), high = math.min(previous + limit, b - roomB);
                // One cubic follows at most MaximumTurn of arc.
                while (high > low && math.abs(strand.Path.TurnBetween(previous, high)) > MaximumTurn) high -= 1f;
                // Free stations: every metre, and every zone's edges (between two zones that nearly touch, only the edges are free).
                var free = new List<float>();
                for (float station = math.ceil(low); station <= high; station += 1f) free.Add(station);
                foreach (var (from, to) in zones) { free.Add(from); free.Add(to); }
                float best = float.NaN;
                foreach (float station in free)
                    if (station >= low && station <= high && (float.IsNaN(best) || math.abs(station - target) < math.abs(best - target)) && !Blocked(station)) best = station;
                // Nothing free within reach: the even place itself, in the zone (most zones keep a margin, and the rule check
                // judges the pillar and the parting there); a piece over 80 m is refused outright.
                if (float.IsNaN(best) && needed && target >= low && target <= high) best = target;
                // Still no cut, but the stretch left is longer than the game builds one (the node offsets and the zones
                // around it reach past the even place): cut it anyway, keeping the piece ends a minimum apart. A place no
                // zone blocks is taken where there is one — a split's branches must part before their first pieces end, a
                // lead must run clear — and only a stretch whose every metre a zone covers is cut through one.
                if (float.IsNaN(best) && rest > limit)
                {
                    float forcedLow = previous + minimum, forcedHigh = b - minimum;
                    if (forcedHigh > forcedLow + 0.5f)
                    {
                        float clear = float.NaN;
                        for (float station = math.ceil(forcedLow); station <= forcedHigh; station += 1f)
                            if (!Blocked(station) && (float.IsNaN(clear) || math.abs(station - target) < math.abs(clear - target))) clear = station;
                        best = float.IsNaN(clear) ? math.clamp(target, forcedLow, forcedHigh) : clear;
                    }
                }
                if (float.IsNaN(best)) break;
                cuts.Add(best);
                previous = best;
            }
        }

        /// <summary>The most a smoothed raised road's grade changes at one joint, rise over run.</summary>
        private const float GradeStep = 0.025f;

        /// <summary>How much a road turns either way from its start to each of its samples, radians.</summary>
        private static float[] Turned(Strand strand)
        {
            var turned = new float[strand.Stations.Length];
            for (int k = 1; k < turned.Length; k++)
            {
                // Within one sample a road turns one way only, but a sample can hold an inflection: half-samples catch it.
                float middle = (strand.Stations[k - 1] + strand.Stations[k]) * 0.5f;
                turned[k] = turned[k - 1] + math.abs(strand.Path.TurnBetween(strand.Stations[k - 1], middle)) + math.abs(strand.Path.TurnBetween(middle, strand.Stations[k]));
            }
            return turned;
        }

        /// <summary>A per-sample value at a station, linear between samples.</summary>
        private static float Along(Strand strand, float[] values, float station)
        {
            var stations = strand.Stations;
            int last = stations.Length - 1;
            if (station <= 0f) return values[0];
            if (station >= stations[last]) return values[last];
            int index = math.min(last - 1, (int)(station / (stations[last] / last)));
            return math.lerp(values[index], values[index + 1], math.saturate((station - stations[index]) / math.max(1e-4f, stations[index + 1] - stations[index])));
        }

        /// <summary>How much the planned grade changes in all between two stations, rise over run.</summary>
        private static float GradeChange(Strand strand, float from, float to)
        {
            float change = 0f, previous = float.NaN;
            for (int k = 1; k < strand.Stations.Length; k++)
            {
                if (strand.Stations[k] < from || strand.Stations[k - 1] > to) continue;
                float grade = (strand.Heights[k] - strand.Heights[k - 1]) / math.max(1e-3f, strand.Stations[k] - strand.Stations[k - 1]);
                if (!float.IsNaN(previous)) change += math.abs(grade - previous);
                previous = grade;
            }
            return change;
        }

        /// <summary>The largest curvature along a plan cubic, sampled.</summary>
        private static float Sharpest(float2 p0, float2 p1, float2 p2, float2 p3)
        {
            float sharpest = 0f;
            for (int k = 0; k <= 16; k++)
            {
                float t = k / 16f, u = 1f - t;
                float2 first = 3f * u * u * (p1 - p0) + 6f * u * t * (p2 - p1) + 3f * t * t * (p3 - p2);
                float2 second = 6f * u * (p2 - 2f * p1 + p0) + 6f * t * (p3 - 2f * p2 + p1);
                float speed = math.length(first);
                if (speed > 1e-4f) sharpest = math.max(sharpest, math.abs(Plan.Cross(first, second)) / (speed * speed * speed));
            }
            return sharpest;
        }

        /// <summary>
        /// The cubic's handles along its end tangents that come closest to the road between two stations: with the ends and
        /// tangents fixed the cubic is linear in the two handle lengths, so it is a 2x2 least-squares problem.
        /// </summary>
        private static (float2, float2) Fit(Path path, float s0, float s1, float2 p0, float2 t0, float2 p3, float2 t1, float2 c0, float2 c1)
        {
            float aa = 0f, ab = 0f, bb = 0f, ra = 0f, rb = 0f;
            for (int i = 1; i < 12; i++)
            {
                float u = i / 12f, v = 1f - u;
                float b0 = v * v * v, b1 = 3f * v * v * u, b2 = 3f * v * u * u, b3 = u * u * u;
                float2 target = path.PointAt(math.lerp(s0, s1, u)) - (b0 + b1) * p0 - (b2 + b3) * p3;
                float2 x = b1 * t0, y = -b2 * t1;
                aa += math.dot(x, x); ab += math.dot(x, y); bb += math.dot(y, y);
                ra += math.dot(x, target); rb += math.dot(y, target);
            }
            float determinant = aa * bb - ab * ab;
            if (math.abs(determinant) < 1e-9f) return (c0, c1);
            float length = s1 - s0, alpha = (ra * bb - rb * ab) / determinant, beta = (rb * aa - ra * ab) / determinant;
            // A handle outside a sane range means the fit chased noise: the arc's own handles serve.
            if (alpha < 0.05f * length || beta < 0.05f * length || alpha > 0.7f * length || beta > 0.7f * length) return (c0, c1);
            return (p0 + t0 * alpha, p3 - t1 * beta);
        }

        /// <summary>An end's elevation as the build sends it: up from 0, down only for a track or path clearly below the ground.</summary>
        private static float Below(float elevation, LegClass kind) => elevation < -0.75f && Modes.Dips(kind) ? elevation : math.max(0f, elevation);

        private static PlannedPiece Piece(Layout layout, Strand strand, float s0, float s1, PlanJoint start, PlanJoint end, int startJoint, int endJoint, Site site, bool smooth = false)
        {
            float length = s1 - s0;
            float turn = strand.Path.TurnBetween(s0, s1);
            // A cubic follows an arc with handles of 4/3 tan(θ/4) R; as a fraction of the length that is 4/3 tan(θ/4) / θ.
            float handle = math.abs(turn) < 1e-4f ? length / 3f : length * (4f / 3f) * math.tan(turn / 4f) / turn;
            float2 p0 = strand.Path.PointAt(s0), p3 = strand.Path.PointAt(s1);
            float2 t0 = Plan.Direction(strand.Path.AngleAt(math.min(s1, s0 + 0.01f))), t1 = Plan.Direction(strand.Path.AngleAt(math.max(s0, s1 - 0.01f)));
            float y0 = start.Position.y, y1 = end.Position.y;
            float2 c0 = p0 + t0 * handle, c1 = p3 - t1 * handle;
            // Over a spiral the curvature isn't constant: the handles that follow the road best, by least squares, unless that
            // cubic comes out sharper anywhere than the road it follows (then the arc's own handles, the gentler of the two).
            if (smooth && Smooth.On("fit") && math.abs(strand.Path.CurvatureAt(s0 + 0.01f) - strand.Path.CurvatureAt(s1 - 0.01f)) > 1e-6f)
            {
                var (f0, f1) = Fit(strand.Path, s0, s1, p0, t0, p3, t1, c0, c1);
                float road = 0f;
                for (int k = 0; k <= 12; k++) road = math.max(road, math.abs(strand.Path.CurvatureAt(math.lerp(s0, s1, k / 12f))));
                float fitted = Sharpest(p0, f0, f1, p3), arc = Sharpest(p0, c0, c1, p3), floor = 1f / Smooth.RadiusFloor(strand);
                if ((fitted <= road * 1.03f && fitted <= math.max(floor, road)) || fitted <= arc) (c0, c1) = (f0, f1);
            }
            float mid = (s0 + s1) * 0.5f;
            bool split = (strand.SplitStart > 0f && mid < strand.SplitStart) || (strand.SplitEnd > 0f && mid > strand.Path.Length - strand.SplitEnd);
            int lanes = strand.LanesAt(mid);
            string prefab;
            // A street, path or track keeps its ends' own prefab (bus and bike lanes run on through it), changing half way.
            // A ring keeps its own too: a roundabout on a crossroad is the crossroad's one-way road, a network's hub a highway.
            if (strand.Role == Role.Crossroad || strand.Role == Role.Street || strand.Role == Role.Path || strand.Role == Role.Track || (strand.Role == Role.Ring && strand.Prefab != ""))
                prefab = mid < strand.Path.Length * 0.5f ? strand.Prefab : strand.EndPrefab;
            else if (strand.Role == Role.Mainline || strand.Role == Role.Trunk)
                prefab = lanes == strand.Lanes && mid < strand.Path.Length * 0.5f ? strand.Prefab
                    : lanes == strand.LanesAt(strand.Path.Length) && mid >= strand.Path.Length * 0.5f ? strand.EndPrefab : Layout.OneWayPrefab(lanes);
            // A street interchange's slip roads and flyovers are one-way streets, never highway ramps.
            else if (Modes.IsStreet(strand.Class) && strand.Prefab != "") prefab = strand.Prefab;
            else prefab = Layout.OneWayPrefab(lanes);
            var piece = new PlannedPiece
            {
                Prefab = prefab, Role = split ? Role.Split : strand.Role, Lanes = lanes, TwoWay = strand.TwoWay, Strand = strand.Id,
                Start = start.Position, End = end.Position, StartJoint = startJoint, EndJoint = endJoint, Length = length, Width = strand.Width,
                StartControl = site.ToWorld(new float3(c0.x, math.lerp(y0, y1, 1f / 3f), c0.y)),
                EndControl = site.ToWorld(new float3(c1.x, math.lerp(y0, y1, 2f / 3f), c1.y)),
                // Below the ground only a track's or path's tunnel and its portal: elsewhere a piece lies on its (lowered) ground.
                StartElevation = Below(start.Elevation, strand.Class), EndElevation = Below(end.Elevation, strand.Class),
                StartNode = start.Node, EndNode = end.Node, Class = strand.Class,
            };
            if (site.DivideWideArterials && strand.LaneChanges.Count > 0 && prefab == Layout.OneWayPrefab(lanes))
                piece.Width = Standards.OneWayWidth(lanes);
            // The build forces every end over 0.75 m elevated (NetBuildSystem), so that is what makes a piece a bridge.
            piece.Elevated = math.max(piece.StartElevation, piece.EndElevation) > 0.75f;
            int middle = math.clamp((int)math.round(mid / (strand.Stations[strand.Stations.Length - 1] / (strand.Stations.Length - 1))), 0, strand.Stations.Length - 1);
            // A tunnel piece is under the ground all along, both ends at a tunnel's depth: a piece into a portal from the cutting
            // before it is the game's own cutting (GAME-FACTS 10), and nothing over it gets a tunnel's exceptions.
            bool tunnel = strand.Tunnel != null && math.max(piece.StartElevation, piece.EndElevation) <= -(Modes.TunnelDepth(strand.Class) - 0.5f);
            for (int k = 0; tunnel && k < strand.Stations.Length; k++)
                if (strand.Stations[k] >= s0 && strand.Stations[k] <= s1) tunnel = strand.Tunnel[k];
            piece.Structure = tunnel ? Structure.Tunnel : piece.Elevated ? Structure.Bridge
                : strand.Original != null && strand.Original[middle] - strand.Heights[middle] > 1f ? Structure.Cutting : Structure.Ground;
            piece.MergesWithEnd = MergesWithEnd(piece, start, end, site);
            return piece;
        }

        internal static bool MergesWithEnd(PlannedPiece piece, PlanJoint start, PlanJoint end, Site site)
        {
            // A same-prefab piece carrying straight on from an open end merges with the old edge (GAME-FACTS 9): mark it.
            var request = site.Request;
            int endIndex = start.End >= 0 ? start.End : end.End;
            if (endIndex >= 0 && string.Equals(request.Ends[endIndex].Prefab, piece.Prefab, System.StringComparison.OrdinalIgnoreCase))
            {
                float2 road = math.normalizesafe(request.Ends[endIndex].Direction.xz);
                float2 along = math.normalizesafe((start.End >= 0 ? piece.StartControl - piece.Start : piece.End - piece.EndControl).xz);
                // Inbound ends point into the gap along the piece; outbound ends point into the gap against it.
                return math.abs(math.dot(road, along)) > math.cos(math.radians(20f));
            }
            return false;
        }
    }
}
