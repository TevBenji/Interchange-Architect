// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>One piece of a road's plan: a straight line (curvature 0) or a circular arc (curvature 1/R, positive to the left).</summary>
    internal readonly struct Segment
    {
        public readonly float2 Start;
        public readonly float StartAngle;
        public readonly float Curvature;
        public readonly float Length;

        public Segment(float2 start, float startAngle, float curvature, float length)
        {
            Start = start; StartAngle = startAngle; Curvature = curvature; Length = length;
        }

        public float AngleAt(float t) => StartAngle + Curvature * t;

        public float2 PointAt(float t)
        {
            if (math.abs(Curvature) < 1e-7f) return Start + Plan.Direction(StartAngle) * t;
            float a = StartAngle + Curvature * t;
            // The centre sits 1/k to the left of the start; the point turns round it.
            float2 centre = Start + Plan.Left(Plan.Direction(StartAngle)) / Curvature;
            return centre + new float2(math.sin(a), -math.cos(a)) / Curvature;
        }

        public float2 End => PointAt(Length);
        public float EndAngle => AngleAt(Length);
    }

    /// <summary>A road's plan line: segments end to end, each starting where and how the last one ended.</summary>
    internal sealed class Path
    {
        public readonly List<Segment> Segments = new List<Segment>();
        public float Length { get; private set; }

        /// <summary>Where each segment starts, in metres along the path: a spiral is many short arcs, so lookups search this.</summary>
        private readonly List<float> starts = new List<float>();

        public static Path From(float2 point, float angle) => new Path { start = point, startAngle = angle };

        private float2 start;
        private float startAngle;

        public float2 StartPoint => Segments.Count > 0 ? Segments[0].Start : start;
        public float StartAngle => Segments.Count > 0 ? Segments[0].StartAngle : startAngle;
        public float2 EndPoint => Segments.Count > 0 ? Segments[Segments.Count - 1].End : start;
        public float EndAngle => Segments.Count > 0 ? Segments[Segments.Count - 1].EndAngle : startAngle;

        /// <summary>Total signed turn in radians (positive left): a loop's is about ±3π/2.</summary>
        public float Turn
        {
            get { float turn = 0f; foreach (var segment in Segments) turn += segment.Curvature * segment.Length; return turn; }
        }

        public float MinimumRadius
        {
            get
            {
                float radius = float.PositiveInfinity;
                foreach (var segment in Segments)
                    if (math.abs(segment.Curvature) > 1e-7f && segment.Length > 0.5f) radius = math.min(radius, 1f / math.abs(segment.Curvature));
                return radius;
            }
        }

        public Path Line(float length) => Add(0f, length);

        public Path Arc(float curvature, float length) => Add(curvature, length);

        private Path Add(float curvature, float length)
        {
            if (length <= 1e-4f) return this;
            Segments.Add(new Segment(EndPoint, EndAngle, curvature, length));
            starts.Add(Length);
            Length += length;
            return this;
        }

        /// <summary>Appends another path that starts where this one ends (its own start pose is ignored, so tiny gaps close).</summary>
        public Path Then(Path other)
        {
            if (other == null) return this;
            foreach (var segment in other.Segments) Add(segment.Curvature, segment.Length);
            return this;
        }

        private int Find(float station, out float local)
        {
            local = 0f;
            if (Segments.Count == 0) return -1;
            // The first segment whose end reaches the station (the last one past the path's end).
            int low = 0, high = Segments.Count - 1;
            while (low < high)
            {
                int middle = (low + high) >> 1;
                if (station <= starts[middle] + Segments[middle].Length) high = middle;
                else low = middle + 1;
            }
            local = math.clamp(station - starts[low], 0f, Segments[low].Length);
            return low;
        }

        public float2 PointAt(float station)
        {
            int index = Find(station, out float local);
            return index < 0 ? start : Segments[index].PointAt(local);
        }

        public float AngleAt(float station)
        {
            int index = Find(station, out float local);
            return index < 0 ? startAngle : Segments[index].AngleAt(local);
        }

        public float CurvatureAt(float station)
        {
            int index = Find(station, out _);
            return index < 0 ? 0f : Segments[index].Curvature;
        }

        /// <summary>The stretch between two stations, as a path of its own.</summary>
        public Path Between(float from, float to)
        {
            from = math.clamp(from, 0f, Length);
            to = math.clamp(to, from, Length);
            var part = From(PointAt(from), AngleAt(from));
            for (int i = 0; i < Segments.Count; i++)
            {
                float a = math.max(from, starts[i]), b = math.min(to, starts[i] + Segments[i].Length);
                if (b > a) part.Add(Segments[i].Curvature, b - a);
            }
            return part;
        }

        /// <summary>Signed turn between two stations, in radians.</summary>
        // Each segment starts at the heading the last one ended on, so the turn is the difference of the headings.
        public float TurnBetween(float from, float to) =>
            to <= from ? 0f : AngleAt(math.min(to, Length)) - AngleAt(math.max(from, 0f));

        /// <summary>Points about every <paramref name="step"/> metres, both ends included.</summary>
        public float2[] Sample(float step, out float[] stations)
        {
            int count = math.max(2, (int)math.ceil(Length / step) + 1);
            var points = new float2[count];
            stations = new float[count];
            for (int index = 0; index < count; index++)
            {
                stations[index] = Length * index / (count - 1);
                points[index] = PointAt(stations[index]);
            }
            return points;
        }

        /// <summary>
        /// The plan-view box the path covers, exactly: its ends and each arc's cardinal points it sweeps through (a trimmed
        /// curve reaches no further). For turning a whole candidate down before it is sampled.
        /// </summary>
        public (float2 Min, float2 Max) Bounds()
        {
            float2 min = new float2(float.MaxValue, float.MaxValue), max = new float2(float.MinValue, float.MinValue);
            void Grow(float2 point) { min = math.min(min, point); max = math.max(max, point); }
            if (Segments.Count == 0) { Grow(start); return (min, max); }
            foreach (var segment in Segments)
            {
                Grow(segment.Start);
                Grow(segment.End);
                if (math.abs(segment.Curvature) < 1e-7f) continue;
                float from = segment.StartAngle, to = segment.StartAngle + segment.Curvature * segment.Length;
                float low = math.min(from, to), high = math.max(from, to);
                for (int k = -2; k <= 4; k++)
                {
                    float cardinal = k * math.PI * 0.5f;
                    if (cardinal > low && cardinal < high) Grow(segment.PointAt((cardinal - segment.StartAngle) / segment.Curvature));
                }
            }
            return (min, max);
        }

        /// <summary>
        /// The shortest circle–straight–circle path from one pose to another, the circles of signed radius (positive turns
        /// left), or null when the circles leave no straight between them. One formula serves all four kinds (LSL, RSR, LSR,
        /// RSL): the straight's heading α satisfies (c1 − c0)·left(α) = ρ1 − ρ0.
        /// </summary>
        public static Path Csc(float2 from, float fromAngle, float2 to, float toAngle, float radius0, float radius1)
        {
            float2 centre0 = from + Plan.Left(Plan.Direction(fromAngle)) * radius0;
            float2 centre1 = to + Plan.Left(Plan.Direction(toAngle)) * radius1;
            float2 between = centre1 - centre0;
            float distance = math.length(between);
            float difference = radius1 - radius0;
            if (distance < 1e-3f || math.abs(difference) > distance) return null;
            float alpha = math.atan2(between.y, between.x) - math.asin(difference / distance);
            float straight = math.dot(between, Plan.Direction(alpha));
            float first = Sweep(fromAngle, alpha, radius0), second = Sweep(alpha, toAngle, radius1);
            var path = From(from, fromAngle).Arc(1f / radius0, math.abs(first * radius0)).Line(straight).Arc(1f / radius1, math.abs(second * radius1));
            return path;
        }

        // Two tangent circular arcs join the poses without the diagonal common tangent of a circle-straight-circle alignment.
        public static Path Biarc(float2 from, float fromAngle, float2 to, float toAngle, float ratio = 1f)
        {
            if (!(ratio > 0f) || !math.isfinite(ratio)) return null;
            var chord = to - from;
            var first = Plan.Direction(fromAngle);
            var last = Plan.Direction(toAngle);
            float squared = math.lengthsq(chord);
            float along = math.dot(chord, first + ratio * last);
            float denominator = along + math.sqrt(along * along + 2f * ratio * math.max(0f, 1f - math.dot(first, last)) * squared);
            if (squared < 0.01f || denominator < 0.001f) return null;
            // The tangent lengths are in the requested ratio. Their two tangent points determine the shared arc heading.
            float distance = squared / denominator;
            var middle = (ratio * (from + distance * first) + to - ratio * distance * last) / (1f + ratio);
            var path = From(from, fromAngle);
            bool Append(float2 delta, float2 tangent, bool reverse)
            {
                float length = math.length(delta);
                if (length < 0.01f) return false;
                float cross = Plan.Cross(tangent, delta);
                float sweep = 2f * math.atan2(cross, math.dot(tangent, delta));
                if (math.abs(sweep) >= math.PI) return false;
                if (math.abs(cross) < 0.00001f * length) path.Line(length);
                else
                {
                    float curvature = 2f * cross / (length * length);
                    path.Arc(reverse ? -curvature : curvature, sweep / curvature);
                }
                return true;
            }
            return Append(middle - from, first, false) && Append(middle - to, -last, true) ? path : null;
        }

        /// <summary>The signed turn from one heading to another going the way a circle of this signed radius turns.</summary>
        private static float Sweep(float from, float to, float radius)
        {
            float twoPi = 2f * math.PI;
            float turn = radius > 0f ? to - from : from - to;
            turn = turn - twoPi * math.floor(turn / twoPi);
            if (turn > twoPi - 1e-4f) turn = 0f;
            return radius > 0f ? turn : -turn;
        }
    }

    /// <summary>Plan-view helpers on (x, z) pairs.</summary>
    internal static class Plan
    {
        public static float2 Direction(float angle) => new float2(math.cos(angle), math.sin(angle));

        public static float Angle(float2 direction) => math.atan2(direction.y, direction.x);

        /// <summary>The left of a heading in the game's plan (x east, z north, anticlockwise is left).</summary>
        public static float2 Left(float2 direction) => new float2(-direction.y, direction.x);

        public static float Cross(float2 a, float2 b) => a.x * b.y - a.y * b.x;

        /// <summary>Signed angle from one heading to another, in (−π, π].</summary>
        public static float Turn(float2 from, float2 to) => math.atan2(Cross(from, to), math.dot(from, to));

        public static float Wrap(float angle)
        {
            float twoPi = 2f * math.PI;
            angle -= twoPi * math.floor((angle + math.PI) / twoPi);
            return angle;
        }

        public static float DistanceToSegment(float2 point, float2 start, float2 end, out float fraction)
        {
            float2 direction = end - start;
            float lengthSquared = math.lengthsq(direction);
            fraction = lengthSquared > 1e-9f ? math.saturate(math.dot(point - start, direction) / lengthSquared) : 0f;
            return math.distance(point, start + direction * fraction);
        }

        /// <summary>Where two segments cross: fractions along each, or false when they don't.</summary>
        public static bool Intersect(float2 a0, float2 a1, float2 b0, float2 b1, out float alongA, out float alongB)
        {
            float2 r = a1 - a0, s = b1 - b0;
            float denominator = Cross(r, s);
            alongA = alongB = 0f;
            if (math.abs(denominator) < 1e-9f) return false;
            float2 q = b0 - a0;
            alongA = Cross(q, s) / denominator;
            alongB = Cross(q, r) / denominator;
            return alongA >= 0f && alongA <= 1f && alongB >= 0f && alongB <= 1f;
        }

        public static bool Contains(float2[] polygon, float2 point)
        {
            bool inside = false;
            for (int index = 0, previous = polygon.Length - 1; index < polygon.Length; previous = index++)
            {
                float2 a = polygon[index], b = polygon[previous];
                if ((a.y > point.y) != (b.y > point.y) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        public static float PolygonArea(IReadOnlyList<float2> polygon)
        {
            float twice = 0f;
            for (int index = 0, previous = polygon.Count - 1; index < polygon.Count; previous = index++)
                twice += Cross(polygon[previous], polygon[index]);
            return math.abs(twice) * 0.5f;
        }

        /// <summary>Convex hull (monotone chain), for the land an interchange encloses.</summary>
        public static List<float2> Hull(List<float2> points)
        {
            var sorted = new List<float2>(points);
            sorted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            var hull = new List<float2>();
            if (sorted.Count < 3) return sorted;
            for (int pass = 0; pass < 2; pass++)
            {
                int floor = hull.Count;
                for (int index = 0; index < sorted.Count; index++)
                {
                    var point = sorted[pass == 0 ? index : sorted.Count - 1 - index];
                    while (hull.Count >= floor + 2 && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], point - hull[hull.Count - 2]) <= 0f) hull.RemoveAt(hull.Count - 1);
                    hull.Add(point);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }
    }

    /// <summary>A uniform grid of buckets over the plan, for "what is near this point" queries (from Stepped Streets).</summary>
    internal sealed class SpatialBuckets<T>
    {
        private readonly float bucketSize;
        private readonly Dictionary<long, List<T>> buckets = new Dictionary<long, List<T>>();

        public SpatialBuckets(float bucketSize) { this.bucketSize = bucketSize; }

        private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        public void Add(float2 minimum, float2 maximum, T item)
        {
            int x0 = (int)math.floor(minimum.x / bucketSize), x1 = (int)math.floor(maximum.x / bucketSize);
            int y0 = (int)math.floor(minimum.y / bucketSize), y1 = (int)math.floor(maximum.y / bucketSize);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    long key = Key(x, y);
                    if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<T>();
                    list.Add(item);
                }
        }

        /// <summary>Items in every bucket the square of <paramref name="reach"/> round the point touches; an item may repeat.</summary>
        public void Clear() => buckets.Clear();

        public void Within(float2 point, float reach, List<T> into)
        {
            int x0 = (int)math.floor((point.x - reach) / bucketSize), x1 = (int)math.floor((point.x + reach) / bucketSize);
            int y0 = (int)math.floor((point.y - reach) / bucketSize), y1 = (int)math.floor((point.y + reach) / bucketSize);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if (buckets.TryGetValue(Key(x, y), out var list)) into.AddRange(list);
        }
    }
}
