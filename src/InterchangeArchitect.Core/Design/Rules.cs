// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using System.Globalization;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// The hard rules a finished plan must pass, checked on the plan itself (world coordinates, the pieces the game would
    /// build), so a test, the search and the game side all judge it the same way. Each broken rule is one plain line.
    /// </summary>
    internal static class Rules
    {
        public static List<string> Check(PlanRequest request, InterchangePlan plan) => Check(request, plan, null);

        /// <summary>The rule check, also naming the strands of the pieces each broken rule is about (for a network to drop the link).</summary>
        public static List<string> Check(PlanRequest request, InterchangePlan plan, HashSet<int> culprits)
        {
            var broken = new List<string>();
            var standards = new Standards(request.Size);
            var pieces = plan.Pieces;
            var joints = plan.Joints;
            int Mark(string text) { if (broken.Count < 40) broken.Add(text); return 0; }
            void Blame(int piece) { if (culprits != null && piece >= 0) culprits.Add(pieces[piece].Strand); }
            void BlameJoint(int joint) { if (culprits != null) for (int i = 0; i < pieces.Count; i++) if (pieces[i].StartJoint == joint || pieces[i].EndJoint == joint) culprits.Add(pieces[i].Strand); }
            string At(float3 p) => string.Format(CultureInfo.InvariantCulture, "({0:0}, {1:0})", p.x, p.z);
            bool service = false;
            foreach (var piece in pieces) if (piece.Role == Role.Crossroad) service = true;

            var samples = new float3[pieces.Count][];
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                int count = math.max(4, (int)math.ceil(piece.Length / 4f) + 1);
                samples[i] = new float3[count];
                for (int k = 0; k < count; k++) samples[i][k] = Bezier(piece, k / (float)(count - 1));

                // Joints: pieces meeting there carry its exact position, or the game won't merge them.
                if (!piece.Start.Equals(joints[piece.StartJoint].Position) || !piece.End.Equals(joints[piece.EndJoint].Position)) { Blame(i); Mark("piece " + i + " doesn't end exactly on its joints"); };
                // Piece limits (GAME-FACTS 1, 3).
                bool street = piece.Role == Role.Crossroad || piece.Role == Role.Street || piece.Role == Role.Path;
                float minimum = street ? 4f : Standards.MinimumPiece(piece.Width) - 0.5f;
                if (piece.Length < minimum) { Blame(i); Mark(string.Format(CultureInfo.InvariantCulture, "a {0:0} m piece at {1} is shorter than its node offsets ({2:0} m)", piece.Length, At(piece.Start), minimum)); };
                float longest = piece.Elevated ? Modes.LongestRaisedPiece(piece.Class) : Standards.MaximumGroundPiece;
                if (piece.Length > longest + 0.5f) { Blame(i); Mark(string.Format(CultureInfo.InvariantCulture, "a {0:0} m piece at {1} is longer than the game builds in one ({2:0} m)", piece.Length, At(piece.Start), longest)); };
                // Grades.
                float run = math.max(1f, piece.Length);
                float grade = math.abs(piece.End.y - piece.Start.y) / run;
                // The manuals' grade is what the planner aims for (and scores); the hard limit is the game's, with a margin.
                float allowed = Modes.SteepestGrade(piece.Class) + 0.003f;
                if (grade > allowed) { Blame(i); Mark(string.Format(CultureInfo.InvariantCulture, "a piece at {0} climbs {1:0.0}% (its limit is {2:0.0}%)", At(piece.Start), grade * 100f, allowed * 100f)); };
                // Radii: the role's least (the Compact value), and the game's floor of half width + node offset + 1 m.
                float tightest = Tightest(samples[i]);
                // A cubic only approximates its arc and the sampled radius is noisy, so the roles' least radii carry a margin; a
                // two-way road's halves part on a reverse curve that a cubic follows least closely of all.
                float least = piece.Role == Role.Mainline || piece.Role == Role.Trunk ? 140f : piece.Role == Role.Split ? 40f
                    : piece.Role == Role.Street || piece.Role == Role.Path || piece.Role == Role.Track ? Modes.LeastRadius(piece.Class) * 0.75f
                    : Standards.MinimumRadius(piece.Role) * 0.75f;
                // Ramps never carry bus lanes: buses leave the highway like everyone else.
                if (Ramp(piece.Role) && (piece.Prefab ?? "").IndexOf("bus", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    { Blame(i); Mark("a ramp at " + At(piece.Start) + " carries bus lanes"); };
                least = math.max(least, piece.Width + 3f);
                if (tightest < least) { Blame(i); Mark(string.Format(CultureInfo.InvariantCulture, "a {0} curve at {1} is {2:0} m radius (least {3:0} m)", piece.Role, At(piece.Start), tightest, least)); };
            }

            // The shapes the game folds or refuses: junction room, splits (GameShapes).
            GameShapes.Check(plan, samples, Mark, Blame);

            // Boundary: everything inside the drawn area.
            var boundary = request.Boundary ?? new float2[0];
            if (boundary.Length >= 3)
                for (int i = 0; i < pieces.Count; i++)
                    foreach (var point in samples[i])
                        if (!Plan.Contains(boundary, point.xz) && EdgeDistance(boundary, point.xz) > 1f) { Blame(i); Mark("a piece at " + At(point) + " leaves the area"); break; }

            // Clearance and overlap: pieces that don't share a joint may only come close in plan 8 m apart in height (GAME-FACTS 2).
            var boxes = new (float2 Min, float2 Max)[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                float2 min = float.MaxValue, max = float.MinValue;
                foreach (var point in samples[i]) { min = math.min(min, point.xz); max = math.max(max, point.xz); }
                float pad = Width(pieces[i]) * 0.5f;
                boxes[i] = (min - pad, max + pad);
            }
            // The game only exempts edges that share a node; one road's own pieces run end to end and never overlap.
            for (int i = 0; i < pieces.Count; i++)
                for (int j = 0; j < pieces.Count; j++)
                {
                    var a = pieces[i];
                    var b = pieces[j];
                    if (i == j || a.Strand == b.Strand) continue;
                    if (a.StartJoint == b.StartJoint || a.StartJoint == b.EndJoint || a.EndJoint == b.StartJoint || a.EndJoint == b.EndJoint) continue;
                    if (boxes[i].Max.x < boxes[j].Min.x || boxes[j].Max.x < boxes[i].Min.x || boxes[i].Max.y < boxes[j].Min.y || boxes[j].Max.y < boxes[i].Min.y) continue;
                    if (Overlap(samples[i], Width(a) * 0.5f, a.Class, samples[j], Width(b) * 0.5f, b.Class, out float3 where, out float gap))
                    {
                        Blame(i);
                        Blame(j);
                        Mark(string.Format(CultureInfo.InvariantCulture, "two roads meet at {0} only {1:0.0} m apart in height ({2} and {3})", At(where), gap, a.Role, b.Role));
                    }
                }

            // Height: no deck higher over the ground than the game builds a road (its elevation range, GAME-FACTS 1).
            for (int i = 0; i < pieces.Count; i++)
                if (math.max(pieces[i].StartElevation, pieces[i].EndElevation) > Modes.HighestElevation(pieces[i].Class) + 0.5f)
                { Blame(i); Mark(string.Format(CultureInfo.InvariantCulture, "a deck at {0} is {1:0} m over the ground (the game builds it at most {2:0} m up)",
                    At(pieces[i].Start), math.max(pieces[i].StartElevation, pieces[i].EndElevation), Modes.HighestElevation(pieces[i].Class))); }

            // Pillars: an elevated node never stands on a road below (GAME-FACTS 5).
            for (int jointIndex = 0; jointIndex < joints.Count; jointIndex++)
            {
                var joint = joints[jointIndex];
                if (joint.Elevation <= 0.75f) continue;
                // The deck over the pillar: its widest piece there sets the cross beam, its heading the beam's direction.
                float deck = 0f;
                float2 heading = new float2(1f, 0f);
                for (int i = 0; i < pieces.Count; i++)
                {
                    if (pieces[i].StartJoint != jointIndex && pieces[i].EndJoint != jointIndex) continue;
                    if (Width(pieces[i]) <= deck) continue;
                    deck = Width(pieces[i]);
                    heading = pieces[i].StartJoint == jointIndex ? (pieces[i].StartControl - pieces[i].Start).xz : (pieces[i].End - pieces[i].EndControl).xz;
                }
                string hit = "";
                bool OnRoad()
                {
                    for (int i = 0; i < pieces.Count; i++)
                    {
                        var piece = pieces[i];
                        if (piece.StartJoint == jointIndex || piece.EndJoint == jointIndex) continue;
                        for (int k = 0; k + 1 < samples[i].Length; k++)
                        {
                            float distance = Plan.DistanceToSegment(joint.Position.xz, samples[i][k].xz, samples[i][k + 1].xz, out float fraction);
                            float below = math.lerp(samples[i][k].y, samples[i][k + 1].y, fraction);
                            float need = GameShapes.PillarNeed(Width(piece) * 0.5f, deck, heading, samples[i][k + 1].xz - samples[i][k].xz);
                            if (distance < need - 0.25f && below < joint.Position.y - 2f)
                            {
                                hit = string.Format(CultureInfo.InvariantCulture, " ({0} {1:0.0} m off, needs {2:0.0} m)", piece.Role, distance, need);
                                return true;
                            }
                        }
                    }
                    return false;
                }
                if (OnRoad()) { BlameJoint(jointIndex); Mark("a pillar at " + At(joint.Position) + " would stand on a road below" + hit); }
            }

            // Modes at joints: a highway never meets a path or a track, and a track joins only its own kind.
            var classesAt = new List<LegClass>[joints.Count];
            for (int i = 0; i < pieces.Count; i++)
                foreach (int joint in new[] { pieces[i].StartJoint, pieces[i].EndJoint })
                {
                    if (classesAt[joint] == null) classesAt[joint] = new List<LegClass>();
                    if (!classesAt[joint].Contains(pieces[i].Class)) classesAt[joint].Add(pieces[i].Class);
                }
            for (int j = 0; j < joints.Count; j++)
            {
                var classes = classesAt[j];
                if (classes == null || classes.Count < 2) continue;
                bool highway = false, walk = false, track = false;
                foreach (var kind in classes)
                {
                    highway |= kind == LegClass.Highway;
                    walk |= Modes.FamilyOf(kind) == Family.Walk;
                    track |= Modes.FamilyOf(kind) == Family.Rail;
                }
                if ((highway && (walk || track)) || track) BlameJoint(j);
                if (highway && (walk || track)) Mark("a highway meets a " + (walk ? "path" : "track") + " at " + At(joints[j].Position));
                else if (track) Mark("a track joins " + (classes.Count > 2 || Modes.FamilyOf(classes[0]) != Modes.FamilyOf(classes[1]) ? "a road or path" : "another kind of track") + " at " + At(joints[j].Position));
            }

            // Joints: lane balance and the slow side.
            var incoming = new List<int>[joints.Count];
            var outgoing = new List<int>[joints.Count];
            for (int j = 0; j < joints.Count; j++) { incoming[j] = new List<int>(); outgoing[j] = new List<int>(); }
            for (int i = 0; i < pieces.Count; i++) { outgoing[pieces[i].StartJoint].Add(i); incoming[pieces[i].EndJoint].Add(i); }
            float side = request.LeftHandTraffic ? -1f : 1f;
            for (int j = 0; j < joints.Count; j++)
            {
                var joint = joints[j];
                bool twoWay = false;
                foreach (int i in incoming[j]) twoWay |= pieces[i].TwoWay;
                foreach (int i in outgoing[j]) twoWay |= pieces[i].TwoWay;
                if (twoWay || joint.Kind == JointKind.OpenEnd) continue;
                int lanesIn = 0, lanesOut = 0;
                foreach (int i in incoming[j]) lanesIn += pieces[i].Lanes;
                foreach (int i in outgoing[j]) lanesOut += pieces[i].Lanes;
                string where = At(joint.Position);
                switch (joint.Kind)
                {
                    case JointKind.Diverge:
                    case JointKind.Fork:
                        // AASHTO lane balance (WSDOT 1360.04(1)): approach = beyond + exit − 1, or a clean split; no lane may vanish.
                        if (incoming[j].Count != 1 || outgoing[j].Count != 2) { Mark("a split at " + where + " doesn't have one road in and two out"); break; }
                        if (lanesIn > lanesOut || lanesIn < lanesOut - 1) Mark(string.Format(CultureInfo.InvariantCulture, "lane balance: {0} lanes split into {1} at {2}", lanesIn, lanesOut, where));
                        if (joint.Kind == JointKind.Diverge && !SlowSide(pieces, incoming[j][0], outgoing[j], side, true)) Mark("an exit at " + where + " leaves on the fast side");
                        break;
                    case JointKind.Merge:
                    case JointKind.Join:
                        if (incoming[j].Count != 2 || outgoing[j].Count != 1) { Mark("a merge at " + where + " doesn't have two roads in and one out"); break; }
                        if (lanesOut < lanesIn - 1) Mark(string.Format(CultureInfo.InvariantCulture, "lane balance: {0} lanes merge into {1} at {2}", lanesIn, lanesOut, where));
                        if (joint.Kind == JointKind.Merge && !SlowSide(pieces, outgoing[j][0], incoming[j], side, false)) Mark("an entry at " + where + " joins on the fast side");
                        break;
                    case JointKind.LaneChange:
                        if (math.abs(lanesIn - lanesOut) != 1) Mark("lanes change by more than one at " + where);
                        break;
                    case JointKind.Joint:
                        if (incoming[j].Count != 1 || outgoing[j].Count != 1 || lanesIn != lanesOut) Mark("a plain joint at " + where + " isn't one road carrying on");
                        break;
                }
            }

            // Spacing of ramp noses along every main line (WSDOT Exh. 1360-3, scaled by Size).
            var byStrand = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i].Role != Role.Mainline && pieces[i].Role != Role.Split && pieces[i].Role != Role.Collector) continue;
                if (!byStrand.TryGetValue(pieces[i].Strand, out var list)) byStrand[pieces[i].Strand] = list = new List<int>();
                list.Add(i);
            }
            // Loops at a joint: between two loops of a cloverleaf the weave is the turning roadway's, shorter (WSDOT Exh. 1360-3).
            var loopAt = new bool[joints.Count];
            foreach (var piece in pieces)
                if (piece.Role == Role.Loop) { loopAt[piece.StartJoint] = true; loopAt[piece.EndJoint] = true; }
            foreach (var list in byStrand.Values)
            {
                var noses = new List<(float Station, bool Exit, bool Loop, int Joint)>();
                float station = 0f;
                foreach (int i in list)
                {
                    station += pieces[i].Length;
                    var kind = joints[pieces[i].EndJoint].Kind;
                    if (kind == JointKind.Diverge || kind == JointKind.Merge) noses.Add((station, kind == JointKind.Diverge, loopAt[pieces[i].EndJoint], pieces[i].EndJoint));
                }
                for (int a = 0; a < noses.Count; a++)
                    for (int b = a + 1; b < noses.Count; b++)
                    {
                        float gap = noses[b].Station - noses[a].Station;
                        float need = noses[a].Exit == noses[b].Exit ? standards.SpacingSame : noses[a].Exit ? standards.SpacingExitEntry
                            : noses[a].Loop && noses[b].Loop ? standards.SpacingLoops(!service) : standards.SpacingWeave(!service);
                        if (gap < need - 1f) Mark(string.Format(CultureInfo.InvariantCulture, "two ramp noses at {2} only {0:0} m apart (least {1:0} m)", gap, need, At(joints[noses[b].Joint].Position)));
                    }
            }

            // Every movement can be driven: follow the pieces from the end it arrives at to the end it leaves by.
            var next = new List<int>[joints.Count];
            for (int j = 0; j < joints.Count; j++) next[j] = new List<int>();
            foreach (var piece in pieces)
            {
                next[piece.StartJoint].Add(piece.EndJoint);
                if (piece.TwoWay) next[piece.EndJoint].Add(piece.StartJoint);
            }
            var jointOf = new Dictionary<int, int>();
            for (int j = 0; j < joints.Count; j++) if (joints[j].End >= 0) jointOf[joints[j].End] = j;
            var reached = new Dictionary<int, bool[]>();
            foreach (var movement in plan.Movements)
            {
                if (!jointOf.TryGetValue(movement.From, out int from) || !jointOf.TryGetValue(movement.To, out int to)) { Mark("no way through from road end " + movement.From + " to road end " + movement.To); continue; }
                if (!reached.TryGetValue(from, out var seen)) reached[from] = seen = Reach(next, from);
                if (!seen[to] || to == from) Mark("no way through from road end " + movement.From + " to road end " + movement.To);
            }
            return broken;
        }

        public static float Width(PlannedPiece piece) => piece.Width + (piece.Elevated ? 1f : 0f);

        /// <summary>
        /// Whether a piece's deck (its centre and both edges, sample by sample) lies over the other's footprint less than the
        /// crossing gap apart in height.
        /// </summary>
        private static bool Overlap(float3[] a, float halfA, LegClass classA, float3[] b, float halfB, LegClass classB, out float3 where, out float gap)
        {
            where = default;
            gap = 0f;
            for (int p = 0; p < a.Length; p++)
            {
                float2 along = math.normalizesafe(a[math.min(p + 1, a.Length - 1)].xz - a[math.max(p - 1, 0)].xz);
                float2 side = Plan.Left(along) * (halfA - 0.25f);
                for (int edge = -1; edge <= 1; edge++)
                {
                    float2 point = a[p].xz + side * edge;
                    for (int q = 0; q + 1 < b.Length; q++)
                    {
                        // The other piece's footprint ends square at its ends (no round caps): project, don't clamp.
                        float2 segment = b[q + 1].xz - b[q].xz;
                        float lengthSquared = math.max(1e-6f, math.lengthsq(segment));
                        float fraction = math.dot(point - b[q].xz, segment) / lengthSquared;
                        if (fraction < 0f || fraction > 1f) continue;
                        float distance = math.abs(Plan.Cross(segment, point - b[q].xz)) / math.sqrt(lengthSquared);
                        if (distance >= halfB - 0.25f) continue;
                        float under = math.lerp(b[q].y, b[q + 1].y, fraction);
                        gap = math.abs(a[p].y - under);
                        float need = a[p].y >= under ? Modes.Gap(classA, classB) : Modes.Gap(classB, classA);
                        if (gap >= need - 0.05f) continue;
                        where = new float3(point.x, a[p].y, point.y);
                        return true;
                    }
                }
            }
            return false;
        }

        public static float3 Bezier(PlannedPiece piece, float t)
        {
            float u = 1f - t;
            return u * u * u * piece.Start + 3f * u * u * t * piece.StartControl + 3f * u * t * t * piece.EndControl + t * t * t * piece.End;
        }

        private static float Tightest(float3[] points)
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

        /// <summary>The branch that isn't the through road leaves (or joins) on the slow side: the right for right-hand traffic.</summary>
        private static bool SlowSide(List<PlannedPiece> pieces, int through, List<int> branches, float side, bool exit)
        {
            var main = pieces[through];
            foreach (int i in branches)
            {
                var other = pieces[i];
                if (other.Strand == main.Strand) continue;
                float3 joint = exit ? other.Start : other.End;
                // The through road's heading at the joint: the end of the piece arriving (exit) or the start of the one leaving (entry).
                float2 heading = math.normalizesafe(exit ? (main.End - main.EndControl).xz : (main.StartControl - main.Start).xz);
                float2 point = Bezier(other, 0.5f).xz;
                if (Plan.Cross(heading, point - joint.xz) * side > 0f) return false;
            }
            return true;
        }

        private static float EdgeDistance(float2[] polygon, float2 point)
        {
            float nearest = float.MaxValue;
            for (int i = 0, previous = polygon.Length - 1; i < polygon.Length; previous = i++)
                nearest = math.min(nearest, Plan.DistanceToSegment(point, polygon[previous], polygon[i], out _));
            return nearest;
        }

        /// <summary>Every joint traffic can get to from one joint.</summary>
        private static bool[] Reach(List<int>[] next, int from)
        {
            var seen = new bool[next.Length];
            var queue = new Queue<int>();
            queue.Enqueue(from);
            seen[from] = true;
            while (queue.Count > 0)
                foreach (int other in next[queue.Dequeue()])
                    if (!seen[other]) { seen[other] = true; queue.Enqueue(other); }
            return seen;
        }

        private static bool Ramp(Role role) =>
            role == Role.Direct || role == Role.SemiDirect || role == Role.Loop || role == Role.Diagonal || role == Role.Trunk || role == Role.Split;
    }
}
