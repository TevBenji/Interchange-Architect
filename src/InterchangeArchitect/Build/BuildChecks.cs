// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// Game-free: compiled into the tests by link, so keep game types out.
using System;
using System.Collections.Generic;
using System.Globalization;
using InterchangeArchitect.Core;
using Unity.Mathematics;

namespace InterchangeArchitect.Build
{
    /// <summary>One of the game's error marks on a build's temporaries, as plain data.</summary>
    public struct GateError
    {
        /// <summary>The game's ErrorType name, e.g. "OverlapExisting".</summary>
        public string Type;
        public float3 Location;

        /// <summary>The marked temporary is one of the build's own new pieces (it has no original).</summary>
        public bool OwnerNew;

        /// <summary>It hits something, and that is one of the build's own new pieces too.</summary>
        public bool HasTarget, TargetNew;

        /// <summary>Both are road pieces themselves, not a pillar or another object standing on one.</summary>
        public bool BothEdges;

        /// <summary>The prefab names of what it is on and what it hits ("" when none).</summary>
        public string OwnerName, TargetName;

        public string Text;
    }

    /// <summary>
    /// The short list of the game's errors that the build may let through, each harmless for a stated reason; everything else
    /// stops the build. Never a blanket override and never clearance: a crossing the game finds too low is a broken crossing.
    /// Like Anarchy's per-error switches, but decided per mark, from where it is and what it is on.
    /// </summary>
    public static class GateAllowList
    {
        /// <summary>How far from a planned split or merge our own branches may still overlap: they part at 3-5° (GAME-FACTS 6).</summary>
        public const float SplitReach = 60f;

        public static readonly string[] Entries =
        {
            "our own new pieces overlapping each other within 60 m of a planned split or merge, where the branches have not parted yet",
            "a city road the game takes down and puts back on the very same line with the same prefab (it rejoins a road's edges under a new bridge)",
        };

        /// <summary>
        /// A player can let a refused build go through anyway, as Anarchy does for hand-placed pieces: a file named
        /// InterchangeArchitect.forcebuild in the game's LocalLow folder turns it on. The author left this out on purpose
        /// (every forced build in the test city came out wrong), so it is opt-in and every forced mark is written to the log.
        /// </summary>
        public static bool ForceAnywhere
        {
            get
            {
                try
                {
                    return System.IO.File.Exists(System.IO.Path.Combine(
                        System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
                        "AppData", "LocalLow", "Colossal Order", "Cities Skylines II", "InterchangeArchitect.forcebuild"));
                }
                catch
                {
                    return false;
                }
            }
        }
        /// <summary>Which entry lets this mark through, or null when it stops the build.</summary>
        public static string Allows(GateError error, IReadOnlyList<PlanJoint> joints)
        {
            if (error.Type == "NotEnoughClearance") return null;
            // Pieces only: a pillar of ours standing on a ramp of ours below is a pillar on a road, never harmless.
            if (error.Type == "OverlapExisting" && error.OwnerNew && error.HasTarget && error.TargetNew && error.BothEdges && NearSplit(error.Location, joints))
                return Entries[0];
            return null;
        }

        private static bool NearSplit(float3 at, IReadOnlyList<PlanJoint> joints)
        {
            if (joints == null) return false;
            foreach (var joint in joints)
            {
                bool split = joint.Kind == JointKind.Diverge || joint.Kind == JointKind.Merge || joint.Kind == JointKind.Fork || joint.Kind == JointKind.Join;
                if (split && math.distance(joint.Position.xz, at.xz) <= SplitReach) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The game's refusals, sorted and said in plain words. Every mark the allow list doesn't cover stops the build: forced through
    /// in the test city (29 November 2026, runs 20261129-160727, -162749 and -181450), no kind of refusal came out as a proper
    /// interchange every time, so none is forced, and an Anarchy-like "Build anyway" was left out. A refusal is fixed in the
    /// design's geometry, never by forcing it.
    /// </summary>
    public static class ErrorGate
    {
        public sealed class Verdict
        {
            public readonly List<string> Allowed = new List<string>();
            public readonly List<GateError> Forced = new List<GateError>();
            public readonly List<GateError> Refused = new List<GateError>();
        }

        /// <summary>
        /// What building each refusal anyway did in those runs, said with the refusal so the player knows why nothing was built.
        /// Kinds not listed weren't seen there.
        /// </summary>
        public static readonly Dictionary<string, string> WhenForced = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NotEnoughClearance"] = "a ramp ran into the side of the bridge it met",
            ["InvalidShape"] = "most such places came out with ramps on top of each other or notched where they met",
        };

        public const string ChangesRoadWords = "The game would join or rebuild a road the design only passes, and Remove couldn't put it back.";
        public const string UnnamedWords = "The game marked pieces with an error it didn't name.";
        public const string GoneWords = "A road the design joins changed just before the build. Press Build again.";

        /// <summary>Marks of one kind this close together are one place: a crossing marks both roads at the same spot.</summary>
        public const float SamePlace = 30f;

        /// <summary>Sorts every mark: let through by the allow list, or refused; <paramref name="forceAll"/> (the test runner's) forces the rest.</summary>
        public static Verdict Judge(IReadOnlyList<GateError> errors, IReadOnlyList<PlanJoint> joints, bool forceAll = false)
        {
            var verdict = new Verdict();
            foreach (var error in errors)
            {
                string entry = GateAllowList.Allows(error, joints);
                if (entry != null) verdict.Allowed.Add(error.Text + ": allowed (" + entry + ")");
                else if (forceAll) verdict.Forced.Add(error);
                else verdict.Refused.Add(error);
            }
            return verdict;
        }

        /// <summary>Why the build was refused, in plain words: what the game said, what building it anyway did, and what to try.</summary>
        public static string Why(IReadOnlyList<GateError> refused)
        {
            if (refused == null || refused.Count == 0) return "";
            var said = new List<string>();
            var forced = new List<string>();
            foreach (var error in refused)
            {
                string words = Said(error.Type);
                if (!said.Contains(words)) said.Add(words);
                if (WhenForced.TryGetValue(error.Type ?? "", out string result) && !forced.Contains(result)) forced.Add(result);
            }
            string text = "The game says " + string.Join("; ", said) + ".";
            if (forced.Count > 0) text += " Built anyway in testing, " + string.Join(", and ", forced) + ".";
            return text + " Try the next design, another size or a larger area.";
        }

        /// <summary>
        /// One line per place, for the panel: what the game said and where, from the middle of the area, and the roads there:
        /// "Too little clearance, 140 m north-east of the middle: a 1-lane and a 3-lane one-way highway".
        /// </summary>
        public static List<string> Lines(IReadOnlyList<GateError> marks, float2 middle)
        {
            var places = new List<(string Type, float3 At, List<string> Roads)>();
            foreach (var mark in marks ?? new GateError[0])
            {
                int index = places.FindIndex(place => place.Type == mark.Type && math.distance(place.At.xz, mark.Location.xz) < SamePlace);
                if (index < 0) { places.Add((mark.Type, mark.Location, new List<string>())); index = places.Count - 1; }
                foreach (string name in new[] { mark.OwnerName, mark.TargetName })
                {
                    string road = Road(name);
                    if (road.Length > 0 && !places[index].Roads.Contains(road)) places[index].Roads.Add(road);
                }
            }
            var lines = new List<string>();
            foreach (var (type, at, roads) in places)
            {
                // A highway's two carriageways read the same from afar: say it once.
                string line = What(type) + ", " + Where(at, middle) + (roads.Count > 0 ? ": " + string.Join(" and ", roads) : "");
                if (!lines.Contains(line)) lines.Add(line);
            }
            return lines;
        }

        /// <summary>"140 m north-east of the middle", or "at the middle".</summary>
        public static string Where(float3 at, float2 middle)
        {
            float2 offset = at.xz - middle;
            float distance = math.length(offset);
            if (distance < 10f) return "at the middle";
            string[] names = { "east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east" };
            float angle = math.degrees(math.atan2(offset.y, offset.x));
            int index = (int)math.floor(((angle % 360f + 360f + 22.5f) % 360f) / 45f) % 8;
            return string.Format(CultureInfo.InvariantCulture, "{0:0} m {1} of the middle", math.round(distance / 10f) * 10f, names[index]);
        }

        /// <summary>A road prefab in words: "a 3-lane one-way highway"; other prefabs by their own name; "" for none.</summary>
        public static string Road(string prefab)
        {
            if (string.IsNullOrEmpty(prefab) || prefab == "?") return "";
            foreach (var (start, kind) in new[] { ("Highway Oneway - ", "one-way highway"), ("Highway Twoway - ", "two-way highway") })
                if (prefab.StartsWith(start, StringComparison.Ordinal))
                {
                    string lanes = prefab.Substring(start.Length).Split(' ')[0];
                    return "a " + lanes + "-lane " + kind;
                }
            return "a '" + prefab + "'";
        }

        /// <summary>The start of a place's line: what the game said, as a noun phrase.</summary>
        public static string What(string type)
        {
            switch (type)
            {
                case "NotEnoughClearance": return "Too little clearance";
                case "InvalidShape": return "Too sharp a bend or split";
                case "SteepSlope": return "Too steep";
                case "OverlapExisting": return "Runs into something";
                default:
                    string said = Said(type);
                    return char.ToUpperInvariant(said[0]) + said.Substring(1);
            }
        }

        /// <summary>What the game said, in plain words.</summary>
        public static string Said(string type)
        {
            switch (type)
            {
                case "NotEnoughClearance": return "a road passes too close under or over another";
                case "InvalidShape": return "a road piece bends or splits too sharply";
                case "SteepSlope": return "a road is too steep";
                case "OverlapExisting": return "a road or pillar runs into something already there";
                case "TightCurve": return "a curve is too tight";
                case "ShortDistance": return "a road piece is too short";
                case "LongDistance": return "a road piece is too long";
                case "InWater": return "a road is in water";
                case "LowElevation": return "a bridge is too low";
                default: return string.IsNullOrEmpty(type) ? "something is wrong" : "'" + type + "'";
            }
        }
    }

    /// <summary>Plain-data checks of what was built, shared by the tool and the tests.</summary>
    public static class BuildChecks
    {
        /// <summary>
        /// Points along each planned piece, bucketed by place, for "does this built edge lie along the plan": the game cuts, merges
        /// and splits pieces (GAME-FACTS 13), so what was built is told by where it runs, never by its end points alone.
        /// </summary>
        public sealed class PlanCoverage
        {
            private const float Bucket = 16f;
            private const float Step = 2f;
            private readonly Dictionary<long, List<(float3 Point, int Piece, bool Ground)>> points = new Dictionary<long, List<(float3, int, bool)>>();
            public readonly float Across, Up;

            public PlanCoverage(IReadOnlyList<PlannedPiece> pieces, float across = 2.5f, float up = 3f)
            {
                Across = across;
                Up = up;
                for (int index = 0; index < pieces.Count; index++)
                {
                    var piece = pieces[index];
                    float length = math.max(1f, math.distance(piece.Start, piece.StartControl) + math.distance(piece.StartControl, piece.EndControl) + math.distance(piece.EndControl, piece.End));
                    int steps = math.max(2, (int)math.ceil(length / Step));
                    for (int step = 0; step <= steps; step++)
                    {
                        float t = step / (float)steps;
                        var point = Bezier(piece.Start, piece.StartControl, piece.EndControl, piece.End, t);
                        long key = Key(point.xz);
                        if (!points.TryGetValue(key, out var list)) points[key] = list = new List<(float3, int, bool)>();
                        list.Add((point, index, OnGround(piece, t)));
                    }
                }
            }

            /// <summary>The planned piece passing nearest this point within reach, or −1.</summary>
            public int Nearest(float3 point)
            {
                int best = -1;
                float bestDistance = float.MaxValue;
                int2 cell = (int2)math.floor(point.xz / Bucket);
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!points.TryGetValue(Key(cell + new int2(x, z)), out var list)) continue;
                        foreach (var (planned, piece, ground) in list)
                        {
                            float distance = math.distance(planned.xz, point.xz);
                            // Half a step of slack: the samples are 2 m apart along the piece.
                            if (distance > Across + Step * 0.5f || math.abs(planned.y - point.y) > (ground ? math.max(Up, GroundUp) : Up) || distance >= bestDistance) continue;
                            bestDistance = distance;
                            best = piece;
                        }
                    }
                return best;
            }

            /// <summary>How much of a built curve (its sample points) runs along the plan, 0..1.</summary>
            public float Fraction(IReadOnlyList<float3> samples)
            {
                if (samples.Count == 0) return 0f;
                int near = 0;
                foreach (var sample in samples) if (Nearest(sample) >= 0) near++;
                return near / (float)samples.Count;
            }

            private static long Key(float2 point) => Key((int2)math.floor(point / Bucket));
            private static long Key(int2 cell) => ((long)cell.x << 32) ^ (uint)cell.y;
        }

        /// <summary>
        /// Whether built lines (points at most 4 m apart) run along a planned piece its whole length: every point inside its two
        /// end joints lies on one of them. One point near a joint isn't enough, since the neighbouring pieces built there reach it too.
        /// </summary>
        public static bool Covered(PlannedPiece piece, IReadOnlyList<float3[]> lines, float reach = 3f)
        {
            float length = math.distance(piece.Start, piece.StartControl) + math.distance(piece.StartControl, piece.EndControl) + math.distance(piece.EndControl, piece.End);
            int steps = math.max(2, (int)math.ceil(length / 4f));
            // Lines with a point near the piece's box: a line passing within reach has a point within reach + 4 m.
            float2 low = math.min(math.min(piece.Start.xz, piece.End.xz), math.min(piece.StartControl.xz, piece.EndControl.xz)) - reach - 4f;
            float2 high = math.max(math.max(piece.Start.xz, piece.End.xz), math.max(piece.StartControl.xz, piece.EndControl.xz)) + reach + 4f;
            var near = new List<float3[]>();
            foreach (var line in lines)
                foreach (var point in line)
                    if (math.all(point.xz >= low) && math.all(point.xz <= high)) { near.Add(line); break; }
            var one = new float3[1];
            for (int step = 1; step < steps; step++)
            {
                one[0] = Bezier(piece.Start, piece.StartControl, piece.EndControl, piece.End, step / (float)steps);
                float up = OnGround(piece, step / (float)steps) ? math.max(reach, GroundUp) : reach;
                bool on = false;
                foreach (var line in near) if (OnLine(one, line, reach, up)) { on = true; break; }
                if (!on) return false;
            }
            return true;
        }

        // A piece on the ground is laid on the ground the game finds, which can lie metres off the straight line between its
        // pinned ends (3-4 m on the test sites' unshaped hill and valley, 30 November 2026): its height is matched this loosely,
        // still short of the 6.5 m a path keeps over a road (the closest two ways stack, GAME-FACTS 10), so nothing over or
        // under it is taken for it.
        private const float GroundUp = 6f;
        private const float GroundElevation = 1f;

        private static bool OnGround(PlannedPiece piece, float t) => math.lerp(piece.StartElevation, piece.EndElevation, t) < GroundElevation;

        public enum Kind { Ours, Merged, City }

        /// <summary>
        /// An edge that appeared with the build: all of it along the plan is ours; none of it, a city road the game renewed
        /// (it splits and rebuilds round joins); some of it, a city road the game merged with one of our pieces.
        /// </summary>
        /// <summary>Every point of one line lies within <paramref name="reach"/> (across, and up) of another line's polyline.</summary>
        public static bool OnLine(IReadOnlyList<float3> points, IReadOnlyList<float3> line, float reach, float up = -1f)
        {
            if (up < 0f) up = reach;
            if (points.Count == 0 || line.Count < 2) return false;
            foreach (var point in points)
            {
                bool near = false;
                for (int index = 0; index + 1 < line.Count && !near; index++)
                {
                    float3 a = line[index], b = line[index + 1];
                    float2 ab = b.xz - a.xz;
                    float t = math.lengthsq(ab) > 1e-6f ? math.saturate(math.dot(point.xz - a.xz, ab) / math.lengthsq(ab)) : 0f;
                    float3 nearest = math.lerp(a, b, t);
                    near = math.distance(nearest.xz, point.xz) <= reach && math.abs(nearest.y - point.y) <= up;
                }
                if (!near) return false;
            }
            return true;
        }

        public static Kind Classify(float fraction) => fraction >= 0.999f ? Kind.Ours : fraction <= 0.001f ? Kind.City : Kind.Merged;

        public static float3 Bezier(float3 a, float3 b, float3 c, float3 d, float t)
        {
            float u = 1f - t;
            return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
        }

        /// <summary>A built road for the crossing check: its line, its nodes and its kind.</summary>
        public sealed class Road
        {
            public int Id;
            public float3[] Line = new float3[0];
            public long StartNode, EndNode;
            public bool Ours, Highway;

            /// <summary>A track or a path rather than a road: they need other heights (GAME-FACTS 10).</summary>
            public bool Track, Path;

            /// <summary>Built as a tunnel, or raised on a bridge (the game's own composition at the crossing).</summary>
            public bool Tunnel, Raised;
        }

        public struct Crossing
        {
            public int Upper, Lower;
            public float3 At;

            /// <summary>Deck to deck, in metres.</summary>
            public float Clearance;

            /// <summary>
            /// What the game keeps exactly as planned: a road 7.5 m over a highway, 8.0 over a street (GAME-FACTS 2) and 8.6 over a
            /// track; a track 8.0 over anything; a path 6.5 (GAME-FACTS 10). A road over a path was not measured: 7.5 is assumed.
            /// Under a road on the ground a tunnel needs 12.1 m for a track, 6.5 for a path and 12.3 for a road.
            /// </summary>
            public float Needed;
        }

        /// <summary>
        /// Every place two roads cross in plan away from a node they share, with at least one of them ours, and the height
        /// between their decks there.
        /// </summary>
        public static List<Crossing> Crossings(IReadOnlyList<Road> roads)
        {
            var crossings = new List<Crossing>();
            for (int i = 0; i < roads.Count; i++)
                for (int j = i + 1; j < roads.Count; j++)
                {
                    var a = roads[i];
                    var b = roads[j];
                    if (!a.Ours && !b.Ours) continue;
                    if (a.StartNode == b.StartNode || a.StartNode == b.EndNode || a.EndNode == b.StartNode || a.EndNode == b.EndNode) continue;
                    for (int p = 0; p + 1 < a.Line.Length; p++)
                        for (int q = 0; q + 1 < b.Line.Length; q++)
                        {
                            if (!Intersect(a.Line[p].xz, a.Line[p + 1].xz, b.Line[q].xz, b.Line[q + 1].xz, out float s, out float t)) continue;
                            float3 onA = math.lerp(a.Line[p], a.Line[p + 1], s), onB = math.lerp(b.Line[q], b.Line[q + 1], t);
                            bool aUpper = onA.y >= onB.y;
                            var lower = aUpper ? b : a;
                            var upper = aUpper ? a : b;
                            crossings.Add(new Crossing
                            {
                                Upper = upper.Id, Lower = lower.Id, At = (onA + onB) * 0.5f,
                                Clearance = math.abs(onA.y - onB.y), Needed = Needed(upper, lower),
                            });
                        }
                }
            return crossings;
        }

        private static float Needed(Road upper, Road lower) =>
            lower.Tunnel && !upper.Raised ? (lower.Track ? 12.1f : lower.Path ? 6.5f : 12.3f)
            : upper.Path ? 6.5f : upper.Track ? 8f : lower.Track ? 8.6f : lower.Highway || lower.Path ? 7.5f : 8f;

        private static bool Intersect(float2 a, float2 b, float2 c, float2 d, out float s, out float t)
        {
            s = t = 0f;
            float2 r = b - a, q = d - c;
            float denominator = r.x * q.y - r.y * q.x;
            if (math.abs(denominator) < 1e-6f) return false;
            float2 w = c - a;
            s = (w.x * q.y - w.y * q.x) / denominator;
            t = (w.x * r.y - w.y * r.x) / denominator;
            return s >= 0f && s < 1f && t >= 0f && t < 1f;
        }

        /// <summary>
        /// The game's lane graph as plain data: each lane runs from one path point to another (Game.Net.Lane), and a car can
        /// carry on into any lane that starts where it ends.
        /// </summary>
        public sealed class LaneGraph
        {
            private readonly Dictionary<long, List<int>> startingAt = new Dictionary<long, List<int>>();
            private readonly List<long> ends = new List<long>();

            public int Count => ends.Count;

            /// <summary>Adds a lane from one point key to another; returns its index.</summary>
            public int Add(long start, long end)
            {
                if (!startingAt.TryGetValue(start, out var list)) startingAt[start] = list = new List<int>();
                list.Add(ends.Count);
                ends.Add(end);
                return ends.Count - 1;
            }

            /// <summary>Whether any of the goal lanes can be driven to from any of the start lanes.</summary>
            public bool Reaches(IEnumerable<int> starts, ICollection<int> goals)
            {
                if (goals.Count == 0) return false;
                var seen = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (int start in starts)
                    if (seen.Add(start)) queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int lane = queue.Dequeue();
                    if (goals.Contains(lane)) return true;
                    if (!startingAt.TryGetValue(ends[lane], out var next)) continue;
                    foreach (int following in next)
                        if (seen.Add(following)) queue.Enqueue(following);
                }
                return false;
            }
        }

        /// <summary>"14 ramps, 6 bridges, 3 levels": what a plan builds, in words.</summary>
        public static (int Ramps, int Bridges, int Levels) Count(InterchangePlan plan)
        {
            var ramps = new HashSet<int>();
            int bridges = 0;
            var byStrand = new Dictionary<int, List<PlannedPiece>>();
            foreach (var piece in plan.Pieces)
            {
                if (piece.Role == Role.Direct || piece.Role == Role.SemiDirect || piece.Role == Role.Loop || piece.Role == Role.Diagonal || piece.Role == Role.Collector)
                    ramps.Add(piece.Strand);
                if (!byStrand.TryGetValue(piece.Strand, out var list)) byStrand[piece.Strand] = list = new List<PlannedPiece>();
                list.Add(piece);
            }
            // A bridge is a run of elevated pieces along one road.
            foreach (var list in byStrand.Values)
            {
                bool inBridge = false;
                foreach (var piece in list)
                {
                    if (piece.Elevated && !inBridge) bridges++;
                    inBridge = piece.Elevated;
                }
            }
            if (plan.Metrics.TryGetValue("bridges", out float measured) && measured > 0f) bridges = (int)math.round(measured);
            int levels = plan.Metrics.TryGetValue("levels", out float planned) ? (int)math.round(planned) : 1;
            return (ramps.Count, bridges, math.max(1, levels));
        }

        /// <summary>A network's other links in words, from the planner's own counts: ", 2 street links, 3 path links, 1 footbridge"; empty when none.</summary>
        public static string Links(InterchangePlan plan)
        {
            var parts = new List<string>();
            foreach (var (metric, thing) in new[] { ("street links", "street link"), ("path links", "path link"), ("track links", "track link"), ("footbridges", "footbridge"),
                ("underpasses", "underpass"), ("tunnels", "rail tunnel"), ("cuttings", "rail cutting") })
                if (plan.Metrics.TryGetValue(metric, out float value) && value >= 0.5f) parts.Add(Words((int)math.round(value), thing));
            return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
        }

        public static string Words(int count, string thing) =>
            string.Format(CultureInfo.InvariantCulture, "{0} {1}{2}", count, thing, count == 1 ? "" : thing.EndsWith("s") ? "es" : "s");
    }
}
