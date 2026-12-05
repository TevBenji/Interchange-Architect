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
            // The Size the plan was made at (smaller than asked on a tight site).
            var standards = new Standards(plan.Size >= 0f ? plan.Size : request.Size, plan.Tight || request.Tight);
            var pieces = plan.Pieces;
            var joints = plan.Joints;
            // One refusal is enough to drop a design, so the checks stop there: the rest of a failing design's work is wasted.
            // Tuning "stopfirstrule" = 0 keeps every check running, for a diagnostic run that counts each rule's hits.
            bool stopFirst = Tuning.Get("stopfirstrule", 1f) >= 0.5f;
            bool stop = false;

            int ignore = (int)Tuning.Get("ignorerules", 0f);
            // A rule the player has told us to ignore (anarchy) must not stop the scan either: stopping on it would skip
            // every check after it, so a design that breaks a rule they did NOT ignore would be let through unchecked.
            bool Ignorable(string text) => ignore != 0 && ((ignore & 16) != 0
                || ((ignore & 1) != 0 && text.Contains("pillar"))
                || ((ignore & 2) != 0 && (text.Contains("apart in height") || text.Contains("run side by side") || text.Contains("height gap")))
                || ((ignore & 4) != 0 && (text.Contains("split") || text.Contains("leave a node") || text.Contains("leaves a node")))
                || ((ignore & 8) != 0 && text.Contains("lane balance"))
                || ((ignore & 32) != 0 && text.Contains("climbs"))
                || ((ignore & 64) != 0 && (text.Contains("curves at") || text.Contains("radius")))
                || ((ignore & 128) != 0 && text.Contains("piece at"))
                || ((ignore & 256) != 0 && text.Contains("ramp noses")));
            int Mark(string text) { if (broken.Count < 40) broken.Add(text); if (stopFirst && !Ignorable(text)) stop = true; return 0; }

            // A design a player builds with anarchy may break rules the road tool only refuses or reshapes anyway: those
            // lines are dropped before the list is returned, whichever way the checks left it.
            List<string> Finish()
            {
                var dropped = new List<string>();
                foreach (string text in broken) if (Ignorable(text)) dropped.Add(text);
                foreach (string text in dropped) broken.Remove(text);
                return broken;
            }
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
                float least = LeastRadius(piece.Role, piece.Class, piece.Width);
                // Ramps never carry bus lanes: buses leave the highway like everyone else.
                if (Ramp(piece.Role) && (piece.Prefab ?? "").IndexOf("bus", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    { Blame(i); Mark("a ramp at " + At(piece.Start) + " carries bus lanes"); };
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
            for (int i = 0; i < pieces.Count && !stop; i++)
                for (int j = 0; j < pieces.Count && !stop; j++)
                {
                    var a = pieces[i];
                    var b = pieces[j];
                    if (i == j || a.Strand == b.Strand) continue;
                    bool shared = a.StartJoint == b.StartJoint || a.StartJoint == b.EndJoint || a.EndJoint == b.StartJoint || a.EndJoint == b.EndJoint;
                    if (boxes[i].Max.x < boxes[j].Min.x || boxes[j].Max.x < boxes[i].Min.x || boxes[i].Max.y < boxes[j].Min.y || boxes[j].Max.y < boxes[i].Min.y) continue;
                    if (shared)
                    {
                        // Highway pieces leaving one joint side by side: the game splits a raised one where it nears the ground,
                        // and the part beyond is judged as crossing the other (docs/PLANNER-REQUESTS 11, 12). Within the join band,
                        // or a full gap. (Streets meeting at a junction weren't seen refused this way.)
                        if (i < j && a.Class == LegClass.Highway && b.Class == LegClass.Highway && Overlap(samples[i], a, samples[j], b, boxes[j], out float3 at, out float apart, out _, Standards.SharedJointBand))
                        {
                            Blame(i);
                            Blame(j);
                            Mark(string.Format(CultureInfo.InvariantCulture, "two roads leaving one joint run side by side at {0} {1:0.0} m apart in height ({2} and {3})", At(at), apart, a.Role, b.Role));
                        }
                        continue;
                    }
                    if (Overlap(samples[i], a, samples[j], b, boxes[j], out float3 where, out float gap, out bool grounded))
                    {
                        Blame(i);
                        Blame(j);
                        Mark(string.Format(CultureInfo.InvariantCulture, "two roads meet at {0} only {1:0.0} m apart in height ({2} and {3})", At(where), gap, a.Role, b.Role));
                    }
                    // The game lays a piece that isn't raised on its ground, and its own cutting hits a road on the ground above it
                    // (GAME-FACTS 10): over anything but a tunnel, the road above must be a bridge.
                    else if (grounded)
                    {
                        Blame(i);
                        Blame(j);
                        Mark(string.Format(CultureInfo.InvariantCulture, "a {0} on the ground at {1} passes over a {2} that isn't in a tunnel", a.Role, At(where), b.Role));
                    }
                }

            // Pillars: an elevated node never stands on a road below (GAME-FACTS 5).
            for (int jointIndex = 0; jointIndex < joints.Count && !stop; jointIndex++)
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
                        // A pillar over a tunnel stands on the ground above it.
                        if (piece.StartJoint == jointIndex || piece.EndJoint == jointIndex || piece.Structure == Structure.Tunnel) continue;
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
            var swapped = new Dictionary<int, bool>();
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
                        if (joint.Kind == JointKind.Diverge && !SlowSide(pieces, joints, incoming[j][0], outgoing[j], side, true, swapped)) Mark("an exit at " + where + " leaves on the fast side");
                        break;
                    case JointKind.Merge:
                    case JointKind.Join:
                        if (incoming[j].Count != 2 || outgoing[j].Count != 1) { Mark("a merge at " + where + " doesn't have two roads in and one out"); break; }
                        if (lanesOut < lanesIn - 1) Mark(string.Format(CultureInfo.InvariantCulture, "lane balance: {0} lanes merge into {1} at {2}", lanesIn, lanesOut, where));
                        if (joint.Kind == JointKind.Merge && !SlowSide(pieces, joints, outgoing[j][0], incoming[j], side, false, swapped)) Mark("an entry at " + where + " joins on the fast side");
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
                        // A collector road's noses sit as close as a connector's (Layout.Spacing).
                        float same = pieces[list[0]].Role == Role.Collector ? standards.SpacingOnRamp : standards.SpacingSame;
                        float need = noses[a].Exit == noses[b].Exit ? same : noses[a].Exit ? standards.SpacingExitEntry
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
            if (stop) return Finish();
            // What the game itself would refuse (measured in game, GameRules): such a design is dropped before it is shown.
            foreach (var refusal in GameRules.Check(request, plan)) { Blame(refusal.Piece); Blame(refusal.Other); Mark(refusal.ToString()); }
            return Finish();
        }

        public static float Width(PlannedPiece piece) => piece.Width + (piece.Elevated ? 1f : 0f);

        /// <summary>
        /// Whether a piece's deck (its centre and both edges, sample by sample) lies over the other's footprint less than the
        /// crossing gap apart in height.
        /// </summary>
        /// <param name="band">Gaps under this are fine too (roads meeting at a joint), 0: none.</param>
        private static bool Overlap(float3[] a, PlannedPiece pieceA, float3[] b, PlannedPiece pieceB, (float2 Min, float2 Max) bounds, out float3 where, out float gap, out bool grounded, float band = 0f)
        {
            where = default;
            gap = 0f;
            grounded = false;
            float halfA = Width(pieceA) * 0.5f, halfB = Width(pieceB) * 0.5f;
            LegClass classA = pieceA.Class, classB = pieceB.Class;
            // Only a piece that isn't a bridge, over one that isn't a tunnel, can lie on ground the other runs below.
            bool mayGround = band == 0f && !pieceA.Elevated && pieceB.Structure != Structure.Tunnel;
            for (int p = 0; p < a.Length; p++)
            {
                float2 along = math.normalizesafe(a[math.min(p + 1, a.Length - 1)].xz - a[math.max(p - 1, 0)].xz);
                float2 side = Plan.Left(along) * (halfA - 0.25f);
                for (int edge = -1; edge <= 1; edge++)
                {
                    float2 point = a[p].xz + side * edge;
                    if (point.x < bounds.Min.x || point.y < bounds.Min.y || point.x > bounds.Max.x || point.y > bounds.Max.y) continue;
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
                        if (gap >= need - 0.05f || gap < band)
                        {
                            if (mayGround && !grounded && a[p].y > under + Standards.JoinBand) { grounded = true; where = new float3(point.x, a[p].y, point.y); }
                            continue;
                        }
                        where = new float3(point.x, a[p].y, point.y);
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>The tightest radius the rules accept on a piece of this kind (the smooth pass keeps clear of it too).</summary>
        public static float LeastRadius(Role role, LegClass kind, float width)
        {
            float least = role == Role.Mainline || role == Role.Trunk ? 140f : role == Role.Split ? 40f
                : role == Role.Street || role == Role.Path || role == Role.Track ? Modes.LeastRadius(kind) * 0.75f
                : Standards.MinimumRadius(role) * 0.75f;
            return math.max(least, width + 3f);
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

        /// <summary>
        /// The branch that isn't the through road leaves (or joins) on the slow side: the right for right-hand traffic. Or on
        /// the outside where a carriageway has swapped sides with its own highway's other carriageway (a braided interchange,
        /// as the Gothic and braided ones at Detroit M-10/I-94 and Oklahoma City I-40/I-44: the swap is what puts their left
        /// exits on the outside), with no road the other way beside the branch.
        /// </summary>
        private static bool SlowSide(List<PlannedPiece> pieces, List<PlanJoint> joints, int through, List<int> branches, float side, bool exit, Dictionary<int, bool> swapped)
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
                float across = Plan.Cross(heading, point - joint.xz);
                if (across * side > 0f && (!Swapped(pieces, joints, main.Strand, swapped) || OppositeBeside(pieces, joint.xz, heading, across > 0f ? 1f : -1f))) return false;
            }
            return true;
        }

        /// <summary>
        /// Whether a main line crosses its own highway's other carriageway (the one leaving by the leg it came in on and coming
        /// in by the leg it leaves by): it has swapped sides with it. Another highway's carriageway never counts, however
        /// skewed the crossing.
        /// </summary>
        private static bool Swapped(List<PlannedPiece> pieces, List<PlanJoint> joints, int strand, Dictionary<int, bool> known)
        {
            if (known.TryGetValue(strand, out bool found)) return found;
            // Each main line's open ends: where it comes in and where it leaves.
            bool Ends(int of, out float2 first, out float2 last)
            {
                bool hasFirst = false, hasLast = false;
                first = last = default;
                foreach (var piece in pieces)
                {
                    if (piece.Strand != of) continue;
                    if (joints[piece.StartJoint].Kind == JointKind.OpenEnd) { first = piece.Start.xz; hasFirst = true; }
                    if (joints[piece.EndJoint].Kind == JointKind.OpenEnd) { last = piece.End.xz; hasLast = true; }
                }
                return hasFirst && hasLast;
            }
            if (Ends(strand, out float2 start, out float2 end))
            {
                var partners = new HashSet<int>();
                foreach (var piece in pieces)
                    if (piece.Role == Role.Mainline && piece.Strand != strand && !partners.Contains(piece.Strand)
                        && Ends(piece.Strand, out float2 otherStart, out float2 otherEnd)
                        && math.distance(otherStart, end) < PartnerReach && math.distance(otherEnd, start) < PartnerReach)
                        partners.Add(piece.Strand);
                foreach (var a in pieces)
                {
                    if (a.Strand != strand || a.Role != Role.Mainline || found) continue;
                    foreach (var b in pieces)
                    {
                        if (!partners.Contains(b.Strand) || b.Role != Role.Mainline || found) continue;
                        for (int k = 0; k < 8 && !found; k++)
                            for (int m = 0; m < 8 && !found; m++)
                                found = Plan.Intersect(Bezier(a, k / 8f).xz, Bezier(a, (k + 1) / 8f).xz, Bezier(b, m / 8f).xz, Bezier(b, (m + 1) / 8f).xz, out _, out _);
                    }
                }
            }
            known[strand] = found;
            return found;
        }

        /// <summary>How far apart one leg's two open ends may be: its carriageways side by side (a leg is never this close to another).</summary>
        private const float PartnerReach = 120f;

        /// <summary>Whether a main line carrying traffic the other way runs beside a point, on the given side of a heading (+1 left).</summary>
        private static bool OppositeBeside(List<PlannedPiece> pieces, float2 at, float2 heading, float side)
        {
            foreach (var piece in pieces)
            {
                if (piece.Role != Role.Mainline) continue;
                for (int k = 0; k < 8; k++)
                {
                    float3 a = Bezier(piece, k / 8f), b = Bezier(piece, (k + 1) / 8f);
                    if (math.dot(math.normalizesafe(b.xz - a.xz), heading) > -0.7f) continue;
                    float distance = Plan.DistanceToSegment(at, a.xz, b.xz, out float fraction);
                    if (distance < 60f && Plan.Cross(heading, math.lerp(a.xz, b.xz, fraction) - at) * side > 0f) return true;
                }
            }
            return false;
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
