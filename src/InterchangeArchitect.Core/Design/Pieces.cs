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

        /// <summary>The shortest piece a street starts with at its open end.</summary>
        private const float StreetEndPiece = 40f;

        public static void Emit(Layout layout, List<Crossing> crossings, Ground ground, InterchangePlan plan)
        {
            var site = layout.Site;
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
                    Position = site.ToWorld(new float3(node.Position.x, height, node.Position.y)), Kind = node.Kind == NodeKind.Junction ? JointKind.Junction : (JointKind)(int)node.Kind,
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
                float minimum = math.max(strand.Role == Role.Crossroad ? 8f : Standards.MinimumPiece(strand.Width),
                    2f * GameShapes.NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab) + 0.2f);

                var hard = new List<float> { 0f, length };
                foreach (var attachment in strand.Attachments) hard.Add(attachment.Station);
                hard.Sort();
                // How far the next piece end must keep from each node: the node's cut on this road (a junction's corner and the
                // largest node offset of the roads meeting it, GameShapes) plus this road's own offset at the far end.
                float own = GameShapes.NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab);
                var rooms = new Dictionary<float, float>();
                void Room(float station, int node)
                {
                    float room = math.max(minimum, GameShapes.Cut(layout, strand, node) + own + 0.2f);
                    rooms[station] = rooms.TryGetValue(station, out float known) ? math.max(known, room) : room;
                }
                Room(0f, strand.StartNode);
                Room(length, strand.EndNode);
                // A street's first piece at its open end: the game folded 12-24 m ones (docs/PLANNER-REQUESTS 9, service4 sites).
                // Motor roads only: a raised path's pieces stop at 36 m, so a footbridge link couldn't be cut at all.
                if (Modes.IsStreet(strand.Class))
                    foreach (var (station, node) in new[] { (0f, strand.StartNode), (length, strand.EndNode) })
                        if (layout.Nodes[node].Kind == NodeKind.OpenEnd) rooms[station] = math.max(rooms[station], math.min(StreetEndPiece, length));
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
                // Where the plan changes from line to arc or turns the other way: one cubic follows one segment well, not two.
                var bends = new List<float>();
                {
                    float travelled = 0f;
                    var segments = strand.Path.Segments;
                    for (int s = 0; s + 1 < segments.Count; s++)
                    {
                        travelled += segments[s].Length;
                        if (math.abs(segments[s].Curvature - segments[s + 1].Curvature) > 1e-5f) bends.Add(travelled);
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
                hard.Sort();

                // Soft breaks: split ends, ground and bridge changes, and the bends of an elevated profile.
                var soft = new List<float>();
                if (strand.SplitStart > 0f) soft.Add(strand.SplitStart);
                if (strand.SplitEnd > 0f) soft.Add(length - strand.SplitEnd);
                for (int k = 1; k < count; k++)
                    if ((elevation[k] > 0.75f) != (elevation[k - 1] > 0.75f)) soft.Add(strand.Stations[k]);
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
                        Subdivide(strand, elevation, stops[s], stops[s + 1], minimum, RoomAt(stops[s]), RoomAt(stops[s + 1]), zones, cuts);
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
                    plan.Pieces.Add(Piece(layout, strand, s0, s1, plan.Joints[previousJoint], plan.Joints[endJoint], previousJoint, endJoint, site));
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
                    float2 a = lower.Points[segment], b = lower.Points[segment + 1];
                    float distance = Plan.DistanceToSegment(point, a, b, out float fraction);
                    float below = math.lerp(lower.Heights[segment], lower.Heights[segment + 1], fraction);
                    if (below > strand.Heights[k] - 2f) continue;
                    // As the rule measures it (Rules: the lower deck's width, the upper deck's beam), a little wider.
                    float lowerHalf = lower.HalfWidth + (elevationOf(lower, segment) > 0.75f ? 0.5f : 0f);
                    if (distance >= GameShapes.PillarNeed(lowerHalf, strand.Width + 1f, heading, b - a) + 0.3f) continue;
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
        private static void Subdivide(Strand strand, float[] elevation, float a, float b, float minimum, float roomA, float roomB, List<(float From, float To)> zones, List<float> cuts)
        {
            bool elevated = false;
            for (int k = 0; k < strand.Points.Length; k++)
                if (strand.Stations[k] >= a - 0.1f && strand.Stations[k] <= b + 0.1f && elevation[k] > 0.75f) elevated = true;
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
                if (float.IsNaN(best) && target >= low && target <= high) best = target;
                if (float.IsNaN(best)) break;
                cuts.Add(best);
                previous = best;
            }
        }

        private static PlannedPiece Piece(Layout layout, Strand strand, float s0, float s1, PlanJoint start, PlanJoint end, int startJoint, int endJoint, Site site)
        {
            float length = s1 - s0;
            float turn = strand.Path.TurnBetween(s0, s1);
            // A cubic follows an arc with handles of 4/3 tan(θ/4) R; as a fraction of the length that is 4/3 tan(θ/4) / θ.
            float handle = math.abs(turn) < 1e-4f ? length / 3f : length * (4f / 3f) * math.tan(turn / 4f) / turn;
            float2 p0 = strand.Path.PointAt(s0), p3 = strand.Path.PointAt(s1);
            float2 t0 = Plan.Direction(strand.Path.AngleAt(math.min(s1, s0 + 0.01f))), t1 = Plan.Direction(strand.Path.AngleAt(math.max(s0, s1 - 0.01f)));
            float y0 = start.Position.y, y1 = end.Position.y;
            float2 c0 = p0 + t0 * handle, c1 = p3 - t1 * handle;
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
            else prefab = Layout.OneWayPrefab(lanes);
            var piece = new PlannedPiece
            {
                Prefab = prefab, Role = split ? Role.Split : strand.Role, Lanes = lanes, TwoWay = strand.TwoWay, Strand = strand.Id,
                Start = start.Position, End = end.Position, StartJoint = startJoint, EndJoint = endJoint, Length = length, Width = strand.Width,
                StartControl = site.ToWorld(new float3(c0.x, math.lerp(y0, y1, 1f / 3f), c0.y)),
                EndControl = site.ToWorld(new float3(c1.x, math.lerp(y0, y1, 2f / 3f), c1.y)),
                StartElevation = math.max(0f, start.Elevation), EndElevation = math.max(0f, end.Elevation),
                StartNode = start.Node, EndNode = end.Node, Class = strand.Class,
            };
            // The build forces every end over 0.75 m elevated (NetBuildSystem), so that is what makes a piece a bridge.
            piece.Elevated = math.max(piece.StartElevation, piece.EndElevation) > 0.75f;
            // A same-prefab piece carrying straight on from an open end merges with the old edge (GAME-FACTS 9): mark it.
            var request = site.Request;
            int endIndex = start.End >= 0 ? start.End : end.End;
            if (endIndex >= 0 && string.Equals(request.Ends[endIndex].Prefab, prefab, System.StringComparison.OrdinalIgnoreCase))
            {
                float2 road = math.normalizesafe(request.Ends[endIndex].Direction.xz);
                float2 along = math.normalizesafe((start.End >= 0 ? piece.StartControl - piece.Start : piece.End - piece.EndControl).xz);
                // Inbound ends point into the gap along the piece; outbound ends point into the gap against it.
                piece.MergesWithEnd = math.abs(math.dot(road, along)) > math.cos(math.radians(20f));
            }
            return piece;
        }
    }
}
