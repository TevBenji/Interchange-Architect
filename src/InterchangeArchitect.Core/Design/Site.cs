// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    internal enum SiteKind { None, System3, Service3, Service4, System4, Unsupported }

    /// <summary>
    /// One direction of a leg: where the interchange's own road starts (inbound) or ends (outbound), and the open end it hangs
    /// off. A two-way road's halves run apart first along <see cref="Approach"/>, so the planner only ever sees divided pairs.
    /// </summary>
    internal sealed class Carriageway
    {
        public int End = -1;
        public bool Inbound;
        public int Lanes;
        public float Width;
        public string Prefab = "";
        public float2 Node;
        public float NodeHeight;
        public long GameNode;

        /// <summary>The pose past the approach, heading the way traffic runs.</summary>
        public float2 Point;
        public float Angle;

        /// <summary>From the open end to <see cref="Point"/> (inbound) or from <see cref="Point"/> to the open end (outbound); null for one-way ends.</summary>
        public Path Approach;

        public float2 Heading => Plan.Direction(Angle);

        /// <summary>
        /// How wide a road that keeps this carriageway's own prefab is built: as measured, since a Road Builder highway can be
        /// wider than the game's own of its lanes. A divided two-way leg's halves are the game's one-way highways.
        /// </summary>
        public float BuiltWidth => Approach == null && Width > 0f ? Width : Standards.OneWayWidth(Lanes);
    }

    internal sealed class Leg
    {
        public int Index;

        /// <summary>The middle of the road where it meets the gap, and its heading into the gap.</summary>
        public float2 Mouth;
        public float2 Heading;
        public bool Highway;
        public bool TwoWay;
        public LegClass Class;

        /// <summary>A two-way road kept two-way through the interchange (a service interchange's crossroad).</summary>
        public bool KeptTwoWay;
        public Carriageway In, Out;
        public string Prefab => In?.Prefab ?? Out?.Prefab ?? "";
    }

    /// <summary>A fixed thing the plan must respect: an existing road (to cross only by bridge) or an outline to keep out of.</summary>
    internal sealed class SiteObstacle
    {
        public ObstacleKind Kind;
        public float2[] Points;
        public float[] Heights;
        public float HalfWidth;
        public bool Homes;
    }

    /// <summary>
    /// The request in the planner's own frame. Left-hand traffic is mirrored (x → −x), so everything after plans right-hand
    /// traffic only, and <see cref="ToWorld"/> mirrors the result back: the mirror of a sound right-hand design is a sound
    /// left-hand one, which keeps the slow-side rules and the labels identical for both sides.
    /// </summary>
    internal sealed class Site
    {
        public readonly PlanRequest Request;
        public readonly bool Mirrored;
        public readonly Standards Standards;
        public readonly float2[] Boundary;
        public readonly List<SiteObstacle> Obstacles = new List<SiteObstacle>();
        public readonly List<Leg> Legs = new List<Leg>();
        public readonly List<string> Messages = new List<string>();
        public SiteKind Kind;
        public string Description = "";

        /// <summary>The junction's middle: the point nearest every leg's line.</summary>
        public float2 Centre;

        /// <summary>A service site's solved parts, shared by its designs (set by the search before designs are solved).</summary>
        internal Grammar.ServiceParts Parts;

        /// <summary>A 4-leg site's shared parts (set by the search before designs are solved).</summary>
        internal Grammar.FourLegParts FourLegs;
        /// <summary>Ends to read (null: all): a network plans its interchange on the highway ends alone.</summary>
        public bool[] Include;

        /// <summary>
        /// Reading a network: paths and tracks (no driving lanes) are two-way legs too, and every leg but a highway's stays
        /// two-way (streets, paths and tracks are joined as they are, not split into one-way halves).
        /// </summary>
        public bool Network;
        private readonly float flatGround;
        public readonly float2 BoundaryMinimum, BoundaryMaximum;

        public Site(PlanRequest request)
        {
            Request = request;
            Mirrored = request.LeftHandTraffic;
            Standards = new Standards(request.Size);
            var boundary = request.Boundary ?? new float2[0];
            Boundary = new float2[boundary.Length];
            BoundaryMinimum = float.MaxValue;
            BoundaryMaximum = float.MinValue;
            for (int index = 0; index < boundary.Length; index++)
            {
                Boundary[index] = Canonical(boundary[index]);
                BoundaryMinimum = math.min(BoundaryMinimum, Boundary[index]);
                BoundaryMaximum = math.max(BoundaryMaximum, Boundary[index]);
            }
            float sum = 0f;
            int count = 0;
            foreach (var end in request.Ends)
                if (end != null) { sum += end.Position.y - end.HeightAboveGround; count++; }
            flatGround = count > 0 ? sum / count : 0f;
            foreach (var obstacle in request.Obstacles ?? new Obstacle[0])
            {
                if (obstacle?.Points == null || obstacle.Points.Length == 0) continue;
                var points = new float2[obstacle.Points.Length];
                var heights = new float[obstacle.Points.Length];
                for (int index = 0; index < points.Length; index++)
                {
                    points[index] = Canonical(obstacle.Points[index].xz);
                    heights[index] = obstacle.Points[index].y;
                }
                Obstacles.Add(new SiteObstacle { Kind = obstacle.Kind, Points = points, Heights = heights, HalfWidth = obstacle.HalfWidth, Homes = obstacle.Homes });
            }
        }

        public float2 Canonical(float2 world) => Mirrored ? new float2(-world.x, world.y) : world;

        public float2 ToWorld(float2 canonical) => Canonical(canonical);

        public float3 ToWorld(float3 canonical) => Mirrored ? new float3(-canonical.x, canonical.y, canonical.z) : canonical;

        /// <summary>The ground's height at a canonical point.</summary>
        public float Ground(float2 point) => Request.Terrain != null ? Request.Terrain.Sample(ToWorld(point)) : flatGround;

        public bool Inside(float2 point) => Boundary.Length < 3 || Plan.Contains(Boundary, point);

        public float BoundaryArea => Boundary.Length >= 3 ? Plan.PolygonArea(Boundary) : 0f;

        // ── legs ──

        /// <summary>Pairs the ends into legs and decides what kind of interchange the site asks for.</summary>
        public void ReadLegs()
        {
            var ends = Request.Ends;
            var used = new bool[ends.Length];
            var candidates = new List<(float Cost, int In, int Out)>();
            bool Skip(int index) => ends[index] == null || (Include != null && (index >= Include.Length || !Include[index]));
            for (int a = 0; a < ends.Length; a++)
            {
                if (Skip(a) || !(ends[a].LanesIn > 0 && ends[a].LanesOut == 0)) continue;
                for (int b = 0; b < ends.Length; b++)
                {
                    if (Skip(b) || !(ends[b].LanesOut > 0 && ends[b].LanesIn == 0) || Modes.Of(ends[a]) != Modes.Of(ends[b])) continue;
                    float2 headingA = math.normalizesafe(Canonical(ends[a].Direction.xz)), headingB = math.normalizesafe(Canonical(ends[b].Direction.xz));
                    float angle = math.degrees(math.acos(math.clamp(math.dot(headingA, headingB), -1f, 1f)));
                    float2 mean = math.normalizesafe(headingA + headingB);
                    float2 offset = Canonical(ends[b].Position.xz) - Canonical(ends[a].Position.xz);
                    float along = math.abs(math.dot(offset, mean)), across = math.abs(Plan.Cross(mean, offset));
                    // Halves of one divided road: near-parallel, side by side, not far apart (the runner's pairs sit 24–36 m apart).
                    if (angle > 20f || along > 40f || across < 4f || across > 90f) continue;
                    candidates.Add((angle + along + math.abs(across - 30f) * 0.2f, a, b));
                }
            }
            candidates.Sort((x, y) => x.Cost != y.Cost ? x.Cost.CompareTo(y.Cost) : x.In != y.In ? x.In.CompareTo(y.In) : x.Out.CompareTo(y.Out));
            foreach (var (_, a, b) in candidates)
            {
                if (used[a] || used[b]) continue;
                used[a] = used[b] = true;
                AddPair(a, b);
            }
            for (int index = 0; index < ends.Length; index++)
            {
                if (used[index] || Skip(index)) continue;
                var end = ends[index];
                if ((end.LanesIn > 0 && end.LanesOut > 0) || (Network && Modes.FamilyOf(Modes.Of(end)) != Family.Motor)) { used[index] = true; AddTwoWay(index); }
                else if (end.LanesIn + end.LanesOut > 0)
                    Messages.Add(string.Format(CultureInfo.InvariantCulture,
                        "The one-way road ending at ({0:0}, {1:0}) has no partner going the other way, so it is left out.", end.Position.x, end.Position.z));
            }
            // Legs in a fixed order round the gap (by angle of their mouth from the middle), so designs are named the same way every time.
            float2 middle = float2.zero;
            foreach (var leg in Legs) middle += leg.Mouth;
            if (Legs.Count > 0) middle /= Legs.Count;
            Legs.Sort((x, y) => Plan.Angle(x.Mouth - middle).CompareTo(Plan.Angle(y.Mouth - middle)));
            for (int index = 0; index < Legs.Count; index++) Legs[index].Index = index;
            Classify();
            Centre = FindCentre();
            foreach (var leg in Legs)
            {
                if (Network && leg.Class != LegClass.Highway) leg.KeptTwoWay = leg.TwoWay;
                if (leg.TwoWay && !leg.KeptTwoWay) SplitTwoWay(leg);
            }
        }

        private Carriageway Carriage(int index, bool inbound)
        {
            var end = Request.Ends[index];
            float2 heading = math.normalizesafe(Canonical(end.Direction.xz), new float2(1f, 0f));
            var carriage = new Carriageway
            {
                End = index, Inbound = inbound, Lanes = inbound ? end.LanesIn : end.LanesOut,
                Width = end.Width > 0f ? end.Width : Standards.OneWayWidth(inbound ? end.LanesIn : end.LanesOut),
                Prefab = end.Prefab ?? "", Node = Canonical(end.Position.xz), NodeHeight = end.Position.y, GameNode = end.Node,
            };
            carriage.Point = carriage.Node;
            // Inbound traffic heads into the gap; outbound traffic heads out of it.
            carriage.Angle = Plan.Angle(inbound ? heading : -heading);
            return carriage;
        }

        private void AddPair(int inbound, int outbound)
        {
            var leg = new Leg { In = Carriage(inbound, true), Out = Carriage(outbound, false) };
            leg.Mouth = (leg.In.Node + leg.Out.Node) * 0.5f;
            leg.Heading = math.normalizesafe(leg.In.Heading - leg.Out.Heading);
            leg.Highway = Request.Ends[inbound].Highway && Request.Ends[outbound].Highway;
            leg.Class = Modes.Of(Request.Ends[inbound]);
            Legs.Add(leg);
        }

        private void AddTwoWay(int index)
        {
            var end = Request.Ends[index];
            var leg = new Leg { In = Carriage(index, true), Out = Carriage(index, false), TwoWay = true, Highway = end.Highway, Class = Modes.Of(end) };
            leg.Mouth = leg.In.Node;
            leg.Heading = leg.In.Heading;
            // Each half is as wide as a one-way road of its lanes (the game's two-way highway is as wide as its one-way of all its lanes).
            leg.In.Width = Standards.OneWayWidth(end.LanesIn);
            leg.Out.Width = Standards.OneWayWidth(end.LanesOut);
            Legs.Add(leg);
        }

        /// <summary>
        /// A two-way road's halves run apart with a gentle S into a divided pair, so every ramp leaves and joins a one-way road
        /// on its slow side; the open end's node is shared by both halves.
        /// </summary>
        private void SplitTwoWay(Leg leg)
        {
            float gap = Standards.CarriagewayGap(math.max(leg.In.Width, leg.Out.Width));
            float radius = Standards.MainlineRadius * 0.5f, shift = gap * 0.5f;
            // A reverse curve of two arcs shifts sideways by s over sqrt(s (4R − s)); a little more leaves the CSC its straight.
            float length = math.sqrt(shift * (4f * radius - shift)) * 1.05f + 1f;
            float2 right = -Plan.Left(leg.Heading);
            float angle = Plan.Angle(leg.Heading);
            // The halves part at the node 5° either way and curve apart: the game refuses two branches leaving at 0° (GAME-FACTS 6).
            float part = math.radians(Standards.DepartureDegrees);
            leg.In.Point = leg.Mouth + leg.Heading * length + right * shift;
            leg.In.Approach = Path.Csc(leg.Mouth, angle - part, leg.In.Point, angle, -radius, radius);
            leg.Out.Point = leg.Mouth + leg.Heading * length - right * shift;
            leg.Out.Approach = Path.Csc(leg.Out.Point, angle + math.PI, leg.Mouth, angle + math.PI + part, radius, -radius);
        }

        private void Classify()
        {
            int highways = 0;
            foreach (var leg in Legs) if (leg.Highway) highways++;
            int count = Legs.Count;
            if (count < 2) { Kind = SiteKind.None; Description = Legs.Count == 1 ? "One road end" : "No pair of road ends"; return; }
            if (count == 3 && highways == 3) Kind = SiteKind.System3;
            else if (count == 3 && highways == 2) Kind = SiteKind.Service3;
            else if (count == 4 && highways == 4) Kind = SiteKind.System4;
            else if (count == 4 && highways == 2) Kind = SiteKind.Service4;
            else Kind = SiteKind.Unsupported;
            if (Kind == SiteKind.Service4)
            {
                // The highways carry straight on and the roads carry straight on: each pair must face each other across the gap.
                Leg h0 = null, h1 = null, r0 = null, r1 = null;
                foreach (var leg in Legs)
                {
                    if (leg.Highway) { if (h0 == null) h0 = leg; else h1 = leg; }
                    else { if (r0 == null) r0 = leg; else r1 = leg; }
                }
                bool facing = math.dot(h0.Heading, h1.Heading) < -0.6f && math.dot(r0.Heading, r1.Heading) < -0.6f;
                if (!facing || !r0.TwoWay || !r1.TwoWay) Kind = SiteKind.Unsupported;
                else { r0.KeptTwoWay = r1.KeptTwoWay = true; }
            }
            if (Kind == SiteKind.System4)
            {
                // Two highways crossing: the legs in order round the middle face each other two by two.
                var ordered = new List<Leg>(Legs);
                float2 middle = float2.zero;
                foreach (var leg in Legs) middle += leg.Mouth;
                middle /= Legs.Count;
                ordered.Sort((x, y) => Plan.Angle(x.Mouth - middle).CompareTo(Plan.Angle(y.Mouth - middle)));
                if (!(math.dot(ordered[0].Heading, ordered[2].Heading) < -0.6f && math.dot(ordered[1].Heading, ordered[3].Heading) < -0.6f)) Kind = SiteKind.Unsupported;
            }
            Description = string.Format(CultureInfo.InvariantCulture, "{0} roads: {1} highway{2}", count, highways, highways == 1 ? "" : "s");
        }

        private float2 FindCentre()
        {
            // Least squares: the point with the smallest sum of squared distances to each leg's line.
            float a11 = 0f, a12 = 0f, a22 = 0f, b1 = 0f, b2 = 0f;
            float2 mean = float2.zero;
            foreach (var leg in Legs)
            {
                float2 n = Plan.Left(leg.Heading);
                float c = math.dot(n, leg.Mouth);
                a11 += n.x * n.x; a12 += n.x * n.y; a22 += n.y * n.y; b1 += n.x * c; b2 += n.y * c;
                mean += leg.Mouth;
            }
            if (Legs.Count > 0) mean /= Legs.Count;
            float determinant = a11 * a22 - a12 * a12;
            return math.abs(determinant) < 1e-4f ? mean : new float2((a22 * b1 - a12 * b2) / determinant, (a11 * b2 - a12 * b1) / determinant);
        }

        /// <summary>The smallest angle between two legs' roads, in degrees.</summary>
        public float SmallestAngle()
        {
            float smallest = 180f;
            for (int a = 0; a < Legs.Count; a++)
                for (int b = a + 1; b < Legs.Count; b++)
                    smallest = math.min(smallest, math.degrees(math.acos(math.clamp(math.dot(-Legs[a].Heading, -Legs[b].Heading), -1f, 1f))));
            return smallest;
        }
    }
}
