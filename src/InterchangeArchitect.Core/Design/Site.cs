// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// What kind of interchange a site asks for. Street3 and Street4: streets only (no highway), three meeting or two crossing,
    /// every leg two-way (StreetDesigns).
    /// </summary>
    internal enum SiteKind { None, System3, Service3, Service4, System4, Unsupported, Street3, Street4 }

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

        /// <summary>How the city's road climbs into the gap at its end, rise over run (the game's end direction carries it).</summary>
        public float NodeGrade;
        public long GameNode;

        /// <summary>The pose past the approach, heading the way traffic runs.</summary>
        public float2 Point;
        public float Angle;

        /// <summary>
        /// From the open end to <see cref="Point"/> (inbound) or from <see cref="Point"/> to the open end (outbound): a two-way
        /// road's halves running apart, or a one-way road swung onto the interchange's frame; null when the end is already on it.
        /// </summary>
        public Path Approach;

        /// <summary>The approach is a two-way road's halves running apart (built as Split pieces, no ramp leaves it).</summary>
        public bool Split;

        /// <summary>Length at the open end that is a two-way road's split.</summary>
        public float SplitLength => Split && Approach != null ? Approach.Length : 0f;

        public float2 Heading => Plan.Direction(Angle);

        /// <summary>
        /// The half a one-way road doesn't have: laid out where a divided highway's other carriageway would be, so every design
        /// keeps its shape, and its roads taken out again once the ramps are placed (Grammar.DropMissingHalves). Its end is
        /// <see cref="MissingEnd"/> − the real end's index: no open end, no two the same, and clear of the collector stack's
        /// temporary ports (−2 to −9).
        /// </summary>
        public bool Missing => End <= MissingEnd;

        public const int MissingEnd = -1000;

        /// <summary>
        /// How wide a road that keeps this carriageway's own prefab is built: as measured, since a Road Builder highway can be
        /// wider than the game's own of its lanes. A divided two-way leg's halves are the game's one-way highways.
        /// </summary>
        public float BuiltWidth => !Split && Width > 0f ? Width : Standards.OneWayWidth(Lanes);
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

        /// <summary>The leg this one's highway carries straight on to through a four-leg interchange (null elsewhere).</summary>
        public Leg Partner;

        /// <summary>Where the road really ends and its heading there, when the leg is swung onto the frame (<see cref="Mouth"/> and
        /// <see cref="Heading"/> are then the frame's).</summary>
        public float2 OpenMouth, OpenHeading;
        public bool Realigned;
        public string Prefab => In?.Prefab ?? Out?.Prefab ?? "";

        /// <summary>One carriageway of a one-way road: the other half is <see cref="Carriageway.Missing"/>.</summary>
        public bool OneWay => In.Missing || Out.Missing;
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
    internal sealed partial class Site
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

        /// <summary>The last try on a site too tight for the usual lengths: the tightest curves, short tapers and closer nose spacing the rules allow.</summary>
        public bool Tight;

        /// <summary>
        /// Turns a design may leave out when their ramps can't fit (each listed with why): the search's last try before no design
        /// fits at all, so a cramped site still gets the rest of its interchange.
        /// </summary>
        public int MayLeaveOut;
        private readonly float flatGround;
        public readonly float2 BoundaryMinimum, BoundaryMaximum;

        internal readonly bool DivideWideArterials;

        // With more than two extra approaches, loop ramps would carry several highways around the same core.
        internal readonly bool DirectionalFans;

        internal static bool HasWideApproaches(PlanRequest request) => request?.KeepArterialsTwoWay == false && WideRoadCount(request) >= 4;

        internal static int WideRoadCount(PlanRequest request)
        {
            if (request?.Ends == null || request.Ends.Length < 4 || request.Ends.Length > 16) return 0;
            int lanes = 0, highways = 0, twoWay = 0, counted = 0;
            foreach (var end in request.Ends)
            {
                if (end == null) return 0;
                if (Invisible(end)) continue;
                if (Modes.FamilyOf(Modes.Of(end)) != Family.Motor) return 0;
                // Streets kept two-way are joined by links as before, not fed by fans: the site is as big as its highways alone.
                if (request.KeepArterialsTwoWay && Modes.IsStreet(Modes.Of(end))) continue;
                counted++;
                lanes += end.LanesIn + end.LanesOut;
                if (!end.OneWay) twoWay++;
                if (end.Highway && end.OneWay) highways++;
            }
            int roads = twoWay + (counted - twoWay + 1) / 2;
            return roads <= 8 && lanes >= 30 && highways >= 6 ? roads : 0;
        }

        // Spend the shared allowance in index order so scheduling cannot change the last candidate reached.
        internal void ForCandidates(int count, CancellationToken cancel, Action<int> evaluate)
        {
            if (Request.LargeSearch == null)
            {
                Parallel.For(0, count, new ParallelOptions { CancellationToken = cancel }, evaluate);
                return;
            }
            for (int index = 0; index < count; index++)
            {
                cancel.ThrowIfCancellationRequested();
                Request.LargeSearch.Spend();
                evaluate(index);
            }
            cancel.ThrowIfCancellationRequested();
        }

        public Site(PlanRequest request, bool considerArterials = false)
        {
            Request = request;
            int wideRoads = WideRoadCount(request);
            DivideWideArterials = considerArterials && !request.KeepArterialsTwoWay && wideRoads >= 4;
            DirectionalFans = wideRoads > 6;
            Tight = request.Tight;
            FrameChoice = request.Frame;
            Mirrored = request.LeftHandTraffic;
            Standards = new Standards(request.Size, request.Tight);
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
            bool Skip(int index) => ends[index] == null || (Include != null && (index >= Include.Length || !Include[index])) || Invisible(ends[index]);
            for (int index = 0; index < ends.Length; index++)
                if (ends[index] != null && Invisible(ends[index]) && (Include == null || (index < Include.Length && Include[index])))
                    Messages.Add(string.Format(CultureInfo.InvariantCulture,
                        "The invisible path ending at ({0:0}, {1:0}) (another mod's hidden connector) is left as it is.", ends[index].Position.x, ends[index].Position.z));
            for (int a = 0; a < ends.Length; a++)
            {
                if (Skip(a)) continue;
                for (int b = 0; b < ends.Length; b++)
                    if (!Skip(b) && Halves(ends[a], ends[b], out float cost)) candidates.Add((cost, a, b));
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
                // A one-way road with no half going the other way (a road that only leaves the gap, or only comes in): a leg of
                // its own, every way into it (or out of it) served. A network joins its roads by links, which need both halves.
                else if (!Network && Modes.FamilyOf(Modes.Of(end)) == Family.Motor && end.LanesIn + end.LanesOut > 0) { used[index] = true; AddOneWay(index); }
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
            Realign();
            foreach (var leg in Legs)
            {
                if (Network && leg.Class != LegClass.Highway) leg.KeptTwoWay = leg.TwoWay;
                if (leg.TwoWay && !leg.KeptTwoWay) SplitTwoWay(leg);
            }
        }

        /// <summary>
        /// Another mod's hidden connector ('Invisible Car Path', 'Invisible Road Path': a few metres wide, one lane, joining an
        /// asset to the road network): not a road to build an interchange for.
        /// </summary>
        internal static bool Invisible(OpenEnd end) => (end.Prefab ?? "").StartsWith("Invisible ", System.StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether an end traffic arrives at and one it leaves by are the two halves of one divided road: the same kind of road,
        /// near-parallel, side by side, not far apart (the runner's pairs sit 24-36 m apart). Mirroring keeps every measure.
        /// </summary>
        internal static bool Halves(OpenEnd inbound, OpenEnd outbound) => Halves(inbound, outbound, out _);

        private static bool Halves(OpenEnd inbound, OpenEnd outbound, out float cost)
        {
            cost = 0f;
            if (inbound == null || outbound == null || !(inbound.LanesIn > 0 && inbound.LanesOut == 0) || !(outbound.LanesOut > 0 && outbound.LanesIn == 0)
                || Modes.Of(inbound) != Modes.Of(outbound)) return false;
            float2 headingA = math.normalizesafe(inbound.Direction.xz), headingB = math.normalizesafe(outbound.Direction.xz);
            float angle = math.degrees(math.acos(math.clamp(math.dot(headingA, headingB), -1f, 1f)));
            float2 mean = math.normalizesafe(headingA + headingB);
            float2 offset = outbound.Position.xz - inbound.Position.xz;
            float along = math.abs(math.dot(offset, mean)), across = math.abs(Plan.Cross(mean, offset));
            if (angle > 20f || along > 40f || across < 4f || across > 90f) return false;
            cost = angle + along + math.abs(across - 30f) * 0.2f;
            return true;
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
                NodeGrade = end.Direction.y / math.max(1e-4f, math.length(end.Direction.xz)),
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

        /// <summary>
        /// A one-way road as a leg: its own carriageway, and the missing half on the side a divided highway's other carriageway
        /// would be (canonical right-hand traffic: traffic into the gap on the right of the way in), a carriageway gap away.
        /// </summary>
        private void AddOneWay(int index)
        {
            var end = Request.Ends[index];
            bool inbound = end.LanesIn > 0;
            var real = Carriage(index, inbound);
            var missing = Carriage(index, !inbound);
            missing.End = Carriageway.MissingEnd - index;
            missing.Lanes = real.Lanes;
            missing.GameNode = 0;
            float2 heading = math.normalizesafe(Canonical(end.Direction.xz), new float2(1f, 0f));
            float2 right = -Plan.Left(heading);
            missing.Node = missing.Point = real.Node + (inbound ? -right : right) * Standards.CarriagewayGap(real.Width);
            var leg = new Leg { In = inbound ? real : missing, Out = inbound ? missing : real, Highway = end.Highway, Class = Modes.Of(end) };
            leg.Mouth = (leg.In.Node + leg.Out.Node) * 0.5f;
            leg.Heading = heading;
            Legs.Add(leg);
        }

        private void AddTwoWay(int index)
        {
            var end = Request.Ends[index];
            // A wide arterial can become divided at the city end of a large interchange. Its original prefab and
            // node stay on the request so the split meets the street the player actually drew.
            var roadClass = Modes.Of(end);
            bool divided = DivideWideArterials && roadClass == LegClass.Arterial && math.min(end.LanesIn, end.LanesOut) >= 2;
            var leg = new Leg { In = Carriage(index, true), Out = Carriage(index, false), TwoWay = true, Highway = end.Highway || divided, Class = divided ? LegClass.Highway : roadClass };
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
            // The halves part at the node 6.5° either way, 13° between them, and curve apart: the game refuses branches less than 12°
            // apart (GAME-FACTS 6), and at 5° either way they ran on top of each other for about 30 m (a forced build, 29 November 2026).
            // A street's halves part 19°: the game refuses a two-way street parting into one-way highways under 18° (GameRules).
            bool street = !Request.Ends[leg.In.End].Highway;
            float part = math.radians(((street ? GameRules.StreetSplitDegrees : Standards.StraightSplitDegrees) + 1f) * 0.5f);
            leg.In.Split = leg.Out.Split = true;
            if (leg.Realigned)
            {
                // Swung onto the frame: the halves part at the real end and curve round onto the frame's leg in one go.
                float2 coreRight = -Plan.Left(leg.Heading);
                float coreAngle = Plan.Angle(leg.Heading), open = Plan.Angle(leg.OpenHeading);
                leg.In.Point = leg.Mouth + leg.Heading * length + coreRight * shift;
                leg.Out.Point = leg.Mouth + leg.Heading * length - coreRight * shift;
                leg.In.Approach = Smooth(leg.OpenMouth, open - part, leg.In.Point, coreAngle, radius);
                leg.Out.Approach = Smooth(leg.Out.Point, coreAngle + math.PI, leg.OpenMouth, open + math.PI + part, radius);
                if (leg.In.Approach != null && leg.Out.Approach != null && !HalvesCross(leg.In.Approach, leg.Out.Approach))
                {
                    // The roads beyond start on the frame's heading, where the approaches end: from the open end's, they swung off
                    // by the frame's turn (a 1.5 km main line missed its far end by 124 m).
                    leg.In.Angle = coreAngle;
                    leg.Out.Angle = coreAngle + math.PI;
                    return;
                }
                // No curve fits from the real end, or the halves would cross each other on the way (a frame well off to one side of
                // the road: his 30 November site's two-way highway crossed itself 40 m out): the leg stays as drawn.
                leg.Realigned = false;
                leg.Mouth = leg.OpenMouth;
                leg.Heading = leg.OpenHeading;
            }
            float2 right = -Plan.Left(leg.Heading);
            float angle = Plan.Angle(leg.Heading);
            if (street)
            {
                // At 9.5° either way the halves are already heading apart fast: each runs straight on from the node and one arc
                // turns it parallel, the two `shift` either side of the street's line (a reverse curve's first arc would loop).
                float straight = (shift - radius * (1f - math.cos(part))) / math.sin(part);
                leg.In.Approach = Path.From(leg.Mouth, angle - part).Line(straight).Arc(1f / radius, radius * part);
                float along = math.dot(leg.In.Approach.EndPoint - leg.Mouth, leg.Heading);
                leg.In.Point = leg.Mouth + leg.Heading * along + right * shift;
                leg.Out.Point = leg.Mouth + leg.Heading * along - right * shift;
                leg.Out.Approach = Path.From(leg.Out.Point, angle + math.PI).Arc(1f / radius, radius * part).Line(straight);
                return;
            }
            leg.In.Point = leg.Mouth + leg.Heading * length + right * shift;
            leg.Out.Point = leg.Mouth + leg.Heading * length - right * shift;
            leg.In.Approach = Path.Csc(leg.Mouth, angle - part, leg.In.Point, angle, -radius, radius);
            leg.Out.Approach = Path.Csc(leg.Out.Point, angle + math.PI, leg.Mouth, angle + math.PI + part, radius, -radius);
        }

        /// <summary>Whether a two-way road's two halves, parting at one node, cross each other further out.</summary>
        private static bool HalvesCross(Path inbound, Path outbound)
        {
            var a = inbound.Sample(Layout.Step, out var stationsA);
            var b = outbound.Sample(Layout.Step, out var stationsB);
            float lengthB = outbound.Length;
            for (int i = 0; i + 1 < a.Length; i++)
            {
                if (stationsA[i + 1] < 10f) continue;
                // The outbound half runs from the frame back to the node: its last metres are the node.
                for (int j = 0; j + 1 < b.Length; j++)
                    if (lengthB - stationsB[j] >= 10f && Plan.Intersect(a[i], a[i + 1], b[j], b[j + 1], out _, out _)) return true;
            }
            return false;
        }

        /// <summary>A highway that bends more than this through the junction isn't one road carrying on: a player's bent highways
        /// reach about 60° (28 November 2026 play log); a right angle is two roads.</summary>
        public static float MostBend => Tuning.Get("mostbend", 90f);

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
                // ponytail: a service interchange's highway that only comes in (or only leaves) isn't laid out yet: the network joins it.
                if (!facing || !r0.TwoWay || !r1.TwoWay || h0.OneWay || h1.OneWay) Kind = SiteKind.Unsupported;
                else { r0.KeptTwoWay = r1.KeptTwoWay = true; }
            }
            if (Kind == SiteKind.System4)
            {
                // Two highways crossing: the legs are in order round the middle, so each carries on to the one across from it,
                // however it bends or is skewed on the way (real highways rarely meet square on).
                for (int index = 0; index < 4; index++) Legs[index].Partner = Legs[(index + 2) % 4];
                foreach (var leg in Legs)
                    if (math.abs(math.degrees(Plan.Turn(leg.In.Heading, leg.Partner.Out.Heading))) > MostBend) Kind = SiteKind.Unsupported;
            }
            // Streets only, every one two-way but at most one divided street crossing (StreetDesigns parts it into its halves); a
            // street that only comes in or only leaves has no half for the other way to part into.
            if (Kind == SiteKind.Unsupported && highways == 0 && (count == 3 || count == 4) && Legs.TrueForAll(leg => Modes.IsStreet(leg.Class) && !leg.OneWay)
                && Legs.FindAll(leg => !leg.TwoWay).Count <= (count == 4 ? 1 : 0))
            {
                // Streets only: two crossing, or three meeting with two of them carrying on (a T or a Y). Every street stays
                // two-way through the interchange with its own prefab, so its bus and bike lanes and pavements carry on.
                bool lined = false;
                if (count == 4)
                {
                    lined = true;
                    for (int index = 0; index < 4; index++)
                        lined &= math.abs(math.degrees(Plan.Turn(Legs[index].In.Heading, Legs[(index + 2) % 4].Out.Heading))) <= MostBend;
                }
                else
                    for (int a = 0; a < 3; a++)
                        for (int b = a + 1; b < 3; b++)
                            lined |= math.abs(math.degrees(Plan.Turn(Legs[a].In.Heading, Legs[b].Out.Heading))) <= StreetDesigns.ThroughDegrees;
                if (lined)
                {
                    Kind = count == 4 ? SiteKind.Street4 : SiteKind.Street3;
                    foreach (var leg in Legs) leg.KeptTwoWay = leg.TwoWay;
                }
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
