// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using System.Globalization;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// The shapes the game refuses as InvalidShape or OverlapExisting, as rules a plan can be checked against off-game
    /// (docs/PLANNER-REQUESTS.md: a 12 m crossroad piece beside a diamond terminal, loops leaving an elevated main line before
    /// they parted from it, pillars on the planner's own ramps).
    /// - A node takes the largest node offset of every road meeting it (a street meeting a highway ramp takes the ramp's 6 m),
    ///   and at a junction each road is cut back further, to where its edge meets the next road's edge widened by that offset.
    ///   A piece shorter than its two cuts folds over (GAME-FACTS 1 and 7; the game checks each side of a piece for folds).
    /// - A split's branches must leave at least 12° apart, or 3° with one curving away, and part before their first pieces
    ///   end (GAME-FACTS 6: every refused split ran side by side for its whole first piece).
    /// - A pillar is a post under the node with a cross beam the deck's width under it (Horizontal Pillar 8 under 1-2 lane
    ///   decks): it must stand clear of every road below, the beam's reach included (GAME-FACTS 5).
    /// </summary>
    internal static class GameShapes
    {
        /// <summary>Two roads meeting at a junction closer than this make a node the game can't shape.</summary>
        public const float LeastJunctionDegrees = 25f;

        /// <summary>The cross beam's half length under a 1-2 lane deck ("Horizontal Pillar 8"); wider decks are a guess (deck width − 4 m).</summary>
        public static float BeamHalf(float deckWidth) => math.max(4f, (deckWidth - 4f) * 0.5f);

        /// <summary>How far a pillar's centre must be from a road's middle: the post's clearance, plus the beam where it points at the road.</summary>
        public static float PillarNeed(float lowerHalfWidth, float upperWidth, float2 upperDirection, float2 lowerDirection)
        {
            float facing = math.abs(math.dot(math.normalizesafe(upperDirection), math.normalizesafe(lowerDirection)));
            // The beam lies across the upper deck: square across the lower road it adds nothing, along it its full half length.
            return Standards.PillarClear(lowerHalfWidth) + math.max(0f, BeamHalf(upperWidth) * facing - 1.5f);
        }

        /// <summary>The game's node offset for a road (m_MinNodeOffset, GAME-FACTS 1, 10): highways 2 + half their width, streets and paths 0.</summary>
        public static float NodeOffset(Role role, LegClass kind, float width, string prefab = null)
        {
            // A highway prefab carries its offset whatever the road does (a diverging diamond's carriageways).
            if (prefab != null && prefab.StartsWith("Highway", System.StringComparison.OrdinalIgnoreCase)) return 2f + width * 0.5f;
            if (role == Role.Crossroad || role == Role.Street || role == Role.Path) return 0f;
            if (role == Role.Track) return kind == LegClass.Subway ? 9f : kind == LegClass.Tram ? 8f : 10f;
            if (kind != LegClass.Highway && Modes.FamilyOf(kind) == Family.Motor) return 0f;
            return 2f + width * 0.5f;
        }

        private static bool Street(PlannedPiece piece) =>
            piece.Role == Role.Crossroad || piece.Role == Role.Street || piece.Role == Role.Path || piece.Role == Role.Track || piece.Class != LegClass.Highway;

        /// <summary>One road's cut at a node, given every road meeting it: its node offset plus the corner (see the class notes).</summary>
        public static float Cut(int self, IReadOnlyList<(float2 Direction, float HalfWidth, float Offset, int Strand)> roads, bool junction, out float narrowest)
        {
            float offset = 0f;
            foreach (var road in roads) offset = math.max(offset, road.Offset);
            narrowest = 180f;
            if (!junction) return offset;
            var own = roads[self];
            float corner = 0f;
            for (int i = 0; i < roads.Count; i++)
            {
                if (i == self || roads[i].Strand == own.Strand) continue;
                float cosine = math.clamp(math.dot(own.Direction, roads[i].Direction), -1f, 1f);
                float degrees = math.degrees(math.acos(cosine));
                narrowest = math.min(narrowest, degrees);
                // Nearly opposite: the other road carries this one's line on, no corner between them.
                if (degrees > 150f) continue;
                float sine = math.max(math.sin(math.radians(15f)), math.sqrt(1f - cosine * cosine));
                corner = math.max(corner, (roads[i].HalfWidth + offset + own.HalfWidth * cosine) / sine);
            }
            return offset + corner;
        }

        /// <summary>
        /// A road's cut at a node of the layout, for <see cref="Pieces"/> to keep its piece ends clear of it: the same sum as
        /// the rule, from the strands meeting the node.
        /// </summary>
        public static float Cut(Layout layout, Strand strand, int nodeId)
        {
            long key = ((long)strand.Id << 32) | (uint)nodeId;
            lock (layout.Cuts)
                if (layout.Cuts.TryGetValue(key, out float known)) return known;
            float cut = CutOf(layout, strand, nodeId);
            lock (layout.Cuts) layout.Cuts[key] = cut;
            return cut;
        }

        /// <summary>
        /// A road's prefab at a station, as Pieces builds it: a street, path, track or ring with a prefab of its own keeps its
        /// start's prefab to half way and its end's beyond (a city road meeting a highway straight across is one street of both).
        /// </summary>
        internal static string PrefabAt(Strand strand, float station) =>
            (strand.Role == Role.Crossroad || strand.Role == Role.Street || strand.Role == Role.Path || strand.Role == Role.Track || (strand.Role == Role.Ring && strand.Prefab != ""))
            && strand.EndPrefab != "" && station >= strand.Path.Length * 0.5f ? strand.EndPrefab : strand.Prefab;

        /// <summary>
        /// The same cut, worked out now and not kept: for checks made while the node's roads are still being placed. Given
        /// <paramref name="toward"/>, only the side of a road through the node that heads that way (the piece the rule measures).
        /// </summary>
        internal static float CutOf(Layout layout, Strand strand, int nodeId, float2 toward = default)
        {
            var node = layout.Nodes[nodeId];
            var roads = new List<(float2, float, float, int)>();
            var own = new List<int>();
            bool street = false;
            foreach (var other in layout.Strands)
            {
                void Add(float station, float sign)
                {
                    if (other.Id == strand.Id) own.Add(roads.Count);
                    float2 direction = Plan.Direction(other.Path.AngleAt(math.clamp(station, 0f, other.Path.Length))) * sign;
                    roads.Add((direction, other.HalfWidth + 0.5f, NodeOffset(other.Role, other.Class, other.Width, PrefabAt(other, station)), other.Id));
                    street |= other.Role == Role.Crossroad || other.Role == Role.Street || other.Role == Role.Path || other.Role == Role.Track || other.Class != LegClass.Highway;
                }
                if (other.StartNode == nodeId) Add(0f, 1f);
                if (other.EndNode == nodeId && other.EndNode != other.StartNode) Add(other.Path.Length, -1f);
                if (other.StartNode != nodeId && other.EndNode != nodeId)
                    foreach (var attachment in other.Attachments)
                        if (attachment.Node == nodeId) { Add(attachment.Station, 1f); Add(attachment.Station, -1f); }
            }
            if (own.Count == 0) return NodeOffset(strand.Role, strand.Class, strand.Width, strand.Prefab);
            bool junction = (node.Kind == NodeKind.Terminal || node.Kind == NodeKind.Junction) && street && roads.Count >= 3;
            // A road through the node is cut on both sides: the larger serves for either.
            float cut = 0f;
            foreach (int self in own)
                if (math.all(toward == float2.zero) || math.dot(roads[self].Item1, toward) > 0f) cut = math.max(cut, Cut(self, roads, junction, out _));
            return cut;
        }

        /// <summary>Adds every broken shape rule to <paramref name="mark"/>, naming the pieces through <paramref name="blame"/>.</summary>
        public static void Check(InterchangePlan plan, float3[][] samples, System.Func<string, int> mark, System.Action<int> blame)
        {
            var pieces = plan.Pieces;
            var joints = plan.Joints;
            string At(float3 p) => string.Format(CultureInfo.InvariantCulture, "({0:0}, {1:0})", p.x, p.z);
            var at = new List<(int Piece, bool Start)>[joints.Count];
            for (int j = 0; j < joints.Count; j++) at[j] = new List<(int, bool)>();
            for (int i = 0; i < pieces.Count; i++) { at[pieces[i].StartJoint].Add((i, true)); at[pieces[i].EndJoint].Add((i, false)); }
            float2 Away(int i, bool start) => math.normalizesafe(start ? (pieces[i].StartControl - pieces[i].Start).xz : (pieces[i].EndControl - pieces[i].End).xz);

            // Junction room: each piece's two cuts fit on its inner side.
            var cuts = new float[pieces.Count, 2];
            var roads = new List<(float2 Direction, float HalfWidth, float Offset, int Strand)>();
            for (int j = 0; j < joints.Count; j++)
            {
                roads.Clear();
                bool street = false;
                foreach (var (i, start) in at[j])
                {
                    var piece = pieces[i];
                    roads.Add((Away(i, start), Rules.Width(piece) * 0.5f, NodeOffset(piece.Role, piece.Class, piece.Width, piece.Prefab), piece.Strand));
                    street |= Street(piece);
                }
                bool junction = (joints[j].Kind == JointKind.Terminal || joints[j].Kind == JointKind.Junction) && street && at[j].Count >= 3;
                for (int k = 0; k < at[j].Count; k++)
                {
                    cuts[at[j][k].Piece, at[j][k].Start ? 0 : 1] = Cut(k, roads, junction, out float narrowest);
                    if (junction && narrowest < LeastJunctionDegrees)
                    {
                        blame(at[j][k].Piece);
                        mark(string.Format(CultureInfo.InvariantCulture, "two roads meet at the junction at {0} only {1:0}° apart (a junction needs {2:0}°)", At(joints[j].Position), narrowest, LeastJunctionDegrees));
                    }
                }
            }
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                // A curve shortens the inner side and its cuts alike, so the centre line's length is what counts.
                float need = cuts[i, 0] + cuts[i, 1] + 0.2f;
                if (piece.Length < need - 0.05f)
                {
                    blame(i);
                    mark(string.Format(CultureInfo.InvariantCulture, "a {0:0} m {1} piece at {2} is too short for the nodes at its ends (needs {3:0} m: {4:0} and {5:0})", piece.Length, piece.Role, At(piece.Start), need, cuts[i, 0], cuts[i, 1]));
                }
            }

            // Splits: branches far enough apart, and parted before their first pieces end.
            for (int j = 0; j < joints.Count; j++)
            {
                var kind = joints[j].Kind;
                bool split = kind == JointKind.Diverge || kind == JointKind.Fork || kind == JointKind.Merge || kind == JointKind.Join;
                if (kind == JointKind.Terminal)
                {
                    split = true;
                    foreach (var (i, _) in at[j]) split &= !Street(pieces[i]);
                }
                if (!split) continue;
                for (int side = 0; side < 2; side++)
                {
                    // Outgoing branches (a diverge's) or incoming ones (a merge's).
                    var branches = new List<int>();
                    foreach (var (i, start) in at[j]) if (start == (side == 0)) branches.Add(i);
                    for (int a = 0; a < branches.Count; a++)
                        for (int b = a + 1; b < branches.Count; b++)
                        {
                            int p = branches[a], q = branches[b];
                            bool outgoing = side == 0;
                            float apart = Degrees(Away(p, outgoing), Away(q, outgoing));
                            float later = Degrees(Heading(samples[p], outgoing, 40f), Heading(samples[q], outgoing, 40f));
                            // The curving-away allowance was measured beside a straight main line only: two ramps parting from
                            // one another 5° apart were refused even curving away (docs/PLANNER-REQUESTS 10).
                            bool curving = kind != JointKind.Fork && kind != JointKind.Join && apart >= 2.5f && later >= apart + 2f;
                            if (apart < Standards.StraightSplitDegrees && !curving)
                            {
                                blame(p); blame(q);
                                mark(string.Format(CultureInfo.InvariantCulture, "two roads leave the split at {0} only {1:0.0}° apart without curving away (least {2:0}°)", At(joints[j].Position), apart, Standards.StraightSplitDegrees));
                            }
                            foreach (var (one, other) in new[] { (p, q), (q, p) })
                            {
                                float offset = NodeOffset(pieces[one].Role, pieces[one].Class, pieces[one].Width, pieces[one].Prefab);
                                float2 far = Along(samples[one], outgoing, math.max(0f, pieces[one].Length - offset));
                                float clear = (Rules.Width(pieces[one]) + Rules.Width(pieces[other])) * 0.5f;
                                float parted = Distance(far, pieces, samples, pieces[other].Strand);
                                if (parted < clear - 0.25f)
                                {
                                    blame(one); blame(other);
                                    mark(string.Format(CultureInfo.InvariantCulture, "a piece leaving the split at {0} ends {1:0.0} m from the other road where it needs {2:0.0} m to have parted", At(joints[j].Position), parted, clear));
                                }
                            }
                        }
                }
            }
        }

        private static float Degrees(float2 a, float2 b) => math.degrees(math.acos(math.clamp(math.dot(a, b), -1f, 1f)));

        /// <summary>The heading (away from the split) a distance along a piece from its split end.</summary>
        private static float2 Heading(float3[] samples, bool fromStart, float distance)
        {
            float2 a = Along(samples, fromStart, distance), b = Along(samples, fromStart, distance + 4f);
            return math.normalizesafe(b - a);
        }

        /// <summary>The point a distance along a piece's samples, from its start or (backwards) from its end.</summary>
        private static float2 Along(float3[] samples, bool fromStart, float distance)
        {
            int count = samples.Length;
            float travelled = 0f;
            for (int k = 0; k + 1 < count; k++)
            {
                float2 a = samples[fromStart ? k : count - 1 - k].xz, b = samples[fromStart ? k + 1 : count - 2 - k].xz;
                float step = math.distance(a, b);
                if (travelled + step >= distance) return math.lerp(a, b, step > 1e-4f ? (distance - travelled) / step : 0f);
                travelled += step;
            }
            return samples[fromStart ? count - 1 : 0].xz;
        }

        private static float Distance(float2 point, List<PlannedPiece> pieces, float3[][] samples, int strand)
        {
            float nearest = float.MaxValue;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i].Strand != strand) continue;
                for (int k = 0; k + 1 < samples[i].Length; k++)
                    nearest = math.min(nearest, Plan.DistanceToSegment(point, samples[i][k].xz, samples[i][k + 1].xz, out _));
            }
            return nearest;
        }

        internal static float Tightest(float3[] points)
        {
            float tightest = float.PositiveInfinity;
            int span = math.max(1, points.Length / 6);
            for (int k = span; k + span < points.Length; k++)
            {
                float2 a = points[k - span].xz, b = points[k].xz, c = points[k + span].xz;
                float cross = Plan.Cross(b - a, c - a);
                if (math.abs(cross) < 1e-4f) continue;
                tightest = math.min(tightest, math.distance(a, b) * math.distance(b, c) * math.distance(c, a) / (2f * math.abs(cross)));
            }
            return tightest;
        }
    }
}
