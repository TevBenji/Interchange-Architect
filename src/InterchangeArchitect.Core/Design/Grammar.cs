// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>How a service interchange serves the two turns off (or onto) one highway direction.</summary>
    internal enum ServiceForm
    {
        /// <summary>One diagonal ramp to an at-grade terminal; both turns are made there.</summary>
        Diagonal,
        /// <summary>One loop ramp to a terminal; both turns are made there (parclo A for entries, B for exits).</summary>
        Loop,
        /// <summary>A diagonal for the right turn and a loop for the left turn, each its own ramp.</summary>
        Both,
    }

    /// <summary>A movement of a design: from one leg to another, its turn and the form that serves it.</summary>
    internal struct DesignMovement
    {
        public int From, To;
        public float Turn;
        public RampForm Form;
        public bool Through;
    }

    /// <summary>
    /// One design: the choice of parts, before any geometry. The key names it the same way every time, so ties between
    /// designs break by key and the result is repeatable.
    /// </summary>
    internal sealed class Design
    {
        public SiteKind Kind;

        // 3 legs: the pair that carries straight on (−1 for an all-fork Y) and the forms of the turning movements.
        public int MainA = -1, MainB = -1, Stem = -1;
        public readonly List<DesignMovement> Movements = new List<DesignMovement>();

        // Service: per highway direction (0 from the first highway leg, 1 from the second), how traffic leaves and joins it.
        public ServiceForm[] Off = new ServiceForm[2], On = new ServiceForm[2];
        public bool Spread, SinglePoint;

        /// <summary>Service: how the ramps meet the crossroad (roundabout families, ServiceRings); Junctions for the grammar's own.</summary>
        public ServiceTerminal Terminal;

        /// <summary>4 legs: collector-distributor roads beside each main line that has a loop's entry and exit (Caltrans F-4).</summary>
        public bool Collectors;

        public string Key;

        public string MakeKey()
        {
            var text = new StringBuilder();
            if (Kind == SiteKind.Service4)
            {
                text.Append("Service ").Append(SinglePoint ? "single-point" : Spread ? "spread" : "tight");
                if (Terminal != ServiceTerminal.Junctions) text.Append(' ').Append(Terminal);
                for (int d = 0; d < 2; d++) text.Append(" | d").Append(d).Append(" off ").Append(Off[d]).Append(" on ").Append(On[d]);
            }
            else
            {
                text.Append(Kind == SiteKind.Service3 ? "Service3" : Kind == SiteKind.System4 ? "System4" : "System3");
                if (Collectors) text.Append(" collectors");
                text.Append(MainA < 0 ? " Y" : string.Format(CultureInfo.InvariantCulture, " main {0}-{1} stem {2}", MainA, MainB, Stem));
                foreach (var movement in Movements)
                    if (!movement.Through) text.Append(" | ").Append(movement.From).Append('>').Append(movement.To).Append(' ').Append(movement.Form);
            }
            return Key = text.ToString();
        }
    }

    /// <summary>
    /// The grammar: every design the site allows, as parts. A 3-leg site: which pair carries straight on (or none, the
    /// all-fork Y), and each left turn by loop or semi-direct flyover (right turns are direct). A service site: per highway
    /// direction, exits by diagonal, loop or both and entries the same, terminals tight or spread, or one single point.
    /// Topology rules prune here, before any geometry: exits and entries only on the slow side (built in: canonical
    /// right-hand traffic, every exit and entry is on the right), and loops only where a loop's turn is a sensible
    /// three-quarter circle (CD 122 and Caltrans use loops for left turns of about 90°).
    /// </summary>
    internal static class Grammar
    {
        /// <summary>Through roads may bend this much at most: more and the pair isn't a through route. Guess.</summary>
        private const float ThroughDegrees = 60f;

        /// <summary>A sweeping (turbine-style) flyover's radius against a tight (stack-style) one's: real turbines run 121–141 m
        /// where stacks' tightest connectors run 60 m and up (OSM samples, Lummen and Prins Clausplein).</summary>
        public const float SweepScale = 1.7f;

        /// <summary>An all-fork Y only where every pair of legs turns at least this much. Guess.</summary>
        private const float YStraightDegrees = 25f;

        /// <summary>A left turn this sharp or gentler can't be a loop (a loop would turn 195°–315°).</summary>
        private const float LoopMinimumDegrees = 45f, LoopMaximumDegrees = 165f;

        public static float Turn(Leg from, Leg to) => math.degrees(Plan.Turn(from.In.Heading, to.Out.Heading));

        public static List<Design> Enumerate(Site site)
        {
            var designs = new List<Design>();
            switch (site.Kind)
            {
                case SiteKind.System3:
                case SiteKind.Service3:
                    ThreeLegs(site, designs);
                    break;
                case SiteKind.Service4:
                    Service(designs);
                    break;
                case SiteKind.System4:
                    FourLegs(site, designs);
                    break;
            }
            foreach (var design in designs) design.MakeKey();
            return designs;
        }

        private static void ThreeLegs(Site site, List<Design> designs)
        {
            var legs = site.Legs;
            for (int a = 0; a < 3; a++)
                for (int b = a + 1; b < 3; b++)
                {
                    int c = 3 - a - b;
                    // A service trumpet keeps the highways as the through road; the road is the stem.
                    if (site.Kind == SiteKind.Service3 && !(legs[a].Highway && legs[b].Highway)) continue;
                    if (math.abs(Turn(legs[a], legs[b])) > ThroughDegrees || math.abs(Turn(legs[b], legs[a])) > ThroughDegrees) continue;
                    var turning = new[] { (a, c), (b, c), (c, a), (c, b) };
                    var options = new List<RampForm[]>();
                    foreach (var (from, to) in turning)
                    {
                        float turn = Turn(legs[from], legs[to]);
                        if (turn <= 0f) options.Add(new[] { RampForm.Direct });
                        else if (turn >= LoopMinimumDegrees && turn <= LoopMaximumDegrees) options.Add(new[] { RampForm.Loop, RampForm.SemiDirect, RampForm.Sweep });
                        else options.Add(new[] { RampForm.SemiDirect, RampForm.Sweep });
                    }
                    // Every combination of the turning movements' forms.
                    int combinations = 1;
                    foreach (var option in options) combinations *= option.Length;
                    for (int combination = 0; combination < combinations; combination++)
                    {
                        var design = new Design { Kind = site.Kind, MainA = a, MainB = b, Stem = c };
                        design.Movements.Add(new DesignMovement { From = a, To = b, Turn = Turn(legs[a], legs[b]), Through = true });
                        design.Movements.Add(new DesignMovement { From = b, To = a, Turn = Turn(legs[b], legs[a]), Through = true });
                        int rest = combination;
                        for (int m = 0; m < turning.Length; m++)
                        {
                            var form = options[m][rest % options[m].Length];
                            rest /= options[m].Length;
                            design.Movements.Add(new DesignMovement { From = turning[m].Item1, To = turning[m].Item2, Turn = Turn(legs[turning[m].Item1], legs[turning[m].Item2]), Form = form });
                        }
                        designs.Add(design);
                    }
                }
            // The all-fork Y only where no pair of legs carries nearly straight on (a T's through road would fork for nothing).
            float straightest = 180f;
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                    if (a != b) straightest = math.min(straightest, math.abs(Turn(legs[a], legs[b])));
            if (site.Kind == SiteKind.System3 && straightest >= YStraightDegrees)
            {
                // The all-fork Y: every leg's road splits in two and every leg's road is two merged; each turn is a direct connector.
                var y = new Design { Kind = site.Kind };
                for (int from = 0; from < 3; from++)
                    for (int to = 0; to < 3; to++)
                        if (from != to) y.Movements.Add(new DesignMovement { From = from, To = to, Turn = Turn(legs[from], legs[to]), Form = RampForm.Direct });
                designs.Add(y);
            }
        }

        private static void Service(List<Design> designs)
        {
            var forms = new[] { ServiceForm.Diagonal, ServiceForm.Loop, ServiceForm.Both };
            foreach (bool spread in new[] { false, true })
                for (int off0 = 0; off0 < 3; off0++)
                    for (int on0 = 0; on0 < 3; on0++)
                        for (int off1 = 0; off1 < 3; off1++)
                            for (int on1 = 0; on1 < 3; on1++)
                            {
                                var design = new Design { Kind = SiteKind.Service4, Spread = spread };
                                design.Off[0] = forms[off0]; design.On[0] = forms[on0];
                                design.Off[1] = forms[off1]; design.On[1] = forms[on1];
                                designs.Add(design);
                            }
            var single = new Design { Kind = SiteKind.Service4, SinglePoint = true };
            designs.Add(single);
            ServiceRings.Enumerate(designs);
            ServiceCollectors.Enumerate(designs);
        }

        // ── building a design's layout ──

        /// <summary>Builds the layout of a design, or returns it with <see cref="Layout.Failure"/> set.</summary>
        public static Layout Build(Site site, Design design)
        {
            Layout last = null;
            // The stems' trunks run a little further each try, until the ramps find room.
            for (int extension = 0; extension < 3; extension++)
            {
                var layout = new Layout(site);
                bool done = design.Kind == SiteKind.Service4 ? BuildService(layout, design)
                    : design.Kind == SiteKind.System4 ? BuildFourLegs(layout, design, extension)
                    : design.MainA < 0 ? BuildY(layout, design, extension) : BuildThreeLegs(layout, design, extension);
                if (done) return layout;
                last = layout;
                if (design.Kind == SiteKind.Service4 || layout.Failure == null || layout.Failure.StartsWith("main")) break;
            }
            return last;
        }

        private static Strand Mainline(Layout layout, Carriageway from, Carriageway to, int corridor)
        {
            var standards = layout.Standards;
            var path = layout.Through(from, to, Role.Mainline, standards.MainlineRadius, Standards.MinimumRadius(Role.Mainline) * 0.5f);
            return path == null ? null : MainlineAlong(layout, from, to, path, corridor);
        }

        /// <summary>A main line between two carriageways along a path already found (a network's highway link).</summary>
        internal static Strand MainlineAlong(Layout layout, Carriageway from, Carriageway to, Path path, int corridor)
        {
            var standards = layout.Standards;
            var strand = layout.AddStrand(Role.Mainline, path, layout.EndNode(from), layout.EndNode(to), from.Lanes, OneWayWidth(from), CarriagePrefab(from), corridor);
            strand.EndPrefab = CarriagePrefab(to);
            strand.SplitStart = from.Approach?.Length ?? 0f;
            strand.SplitEnd = to.Approach?.Length ?? 0f;
            // Unequal ends: lanes change one at a time before the far end.
            int lanes = from.Lanes, target = to.Lanes;
            while (lanes != target)
            {
                lanes += target > lanes ? 1 : -1;
                float station = path.Length - strand.SplitEnd - 20f - (math.abs(target - lanes) + 0.5f) * standards.LaneChangeSpacing;
                station = math.max(strand.SplitStart + 20f, station);
                strand.LaneChanges.Add((station, lanes));
                layout.AddNode(NodeKind.LaneChange, path.PointAt(station), strand.Id, station);
            }
            return strand;
        }

        private static float OneWayWidth(Carriageway carriage) => Standards.OneWayWidth(carriage.Lanes);

        private static string CarriagePrefab(Carriageway carriage) => carriage.Approach != null ? Layout.OneWayPrefab(carriage.Lanes) : carriage.Prefab;

        /// <summary>
        /// A stem's trunks: the inbound road runs on from the gap to its fork (narrowing to two lanes, one lane at a time, so
        /// the fork splits cleanly into two one-lane ramps), and the outbound road starts at the merge of two ramps.
        /// </summary>
        private static bool Trunks(Layout layout, Leg leg, float toward, int corridor, out LayoutNode fork, out LayoutNode join)
        {
            var standards = layout.Standards;
            fork = join = null;
            float spacing = standards.LaneChangeSpacing;
            float minimum = Standards.MinimumPiece(Standards.OneWayWidth(math.max(leg.In.Lanes, leg.Out.Lanes))) + 2f;
            // Inbound.
            // ponytail: every ramp is one lane, so a wide stem drops lanes before its fork (scored as lane changes); multi-lane
            // connectors with auxiliary lanes are the upgrade when wide highways need the capacity.
            int drops = math.max(0, leg.In.Lanes - 2);
            // Room for every drop and a whole piece before the first, however near the fork has to be.
            float reach = math.max(math.max(minimum, drops * spacing + minimum + 2f), toward);
            var inPath = (leg.In.Approach != null ? Path.From(leg.In.Node, leg.In.Approach.StartAngle).Then(leg.In.Approach) : Path.From(leg.In.Point, leg.In.Angle)).Line(reach);
            fork = layout.AddNode(NodeKind.Fork, inPath.EndPoint);
            var trunkIn = layout.AddStrand(Role.Trunk, inPath, layout.EndNode(leg.In), fork.Id, leg.In.Lanes, OneWayWidth(leg.In), CarriagePrefab(leg.In), corridor);
            trunkIn.SplitStart = leg.In.Approach?.Length ?? 0f;
            for (int drop = 1; drop <= drops; drop++)
            {
                float station = inPath.Length - (drops - drop + 1) * spacing;
                if (station < trunkIn.SplitStart + minimum) { layout.Failure = "stem: no room for its lanes to narrow"; return false; }
                trunkIn.LaneChanges.Add((station, leg.In.Lanes - drop));
                layout.AddNode(NodeKind.LaneChange, inPath.PointAt(station), trunkIn.Id, station);
            }
            // Outbound.
            int adds = math.max(0, leg.Out.Lanes - 2);
            reach = math.max(math.max(minimum, adds * spacing + minimum + 2f), toward);
            float2 joinPoint = leg.Out.Point - Plan.Direction(leg.Out.Angle) * reach;
            var outPath = Path.From(joinPoint, leg.Out.Angle).Line(reach);
            if (leg.Out.Approach != null) outPath.Then(leg.Out.Approach);
            join = layout.AddNode(NodeKind.Join, joinPoint);
            var trunkOut = layout.AddStrand(Role.Trunk, outPath, join.Id, layout.EndNode(leg.Out), math.min(2, leg.Out.Lanes), OneWayWidth(leg.Out), CarriagePrefab(leg.Out), corridor);
            trunkOut.SplitEnd = leg.Out.Approach?.Length ?? 0f;
            for (int add = 1; add <= adds; add++)
            {
                float station = add * spacing;
                trunkOut.LaneChanges.Add((station, 2 + add));
                layout.AddNode(NodeKind.LaneChange, outPath.PointAt(station), trunkOut.Id, station);
            }
            return true;
        }

        private static bool BuildThreeLegs(Layout layout, Design design, int extension)
        {
            var site = layout.Site;
            var standards = layout.Standards;
            Leg a = site.Legs[design.MainA], b = site.Legs[design.MainB], c = site.Legs[design.Stem];
            var ab = Mainline(layout, a.In, b.Out, 0);
            var ba = Mainline(layout, b.In, a.Out, 0);
            if (ab == null || ba == null) { layout.Failure = "main line: the two roads don't line up for a through road"; return false; }
            // The stem runs in towards the through road and forks a ramp's turn short of it (closer first, further on retries).
            float toMain = AlongTo(c, a.Mouth, b.Mouth) - Standards.CarriagewayGap(math.max(ab.Width, ba.Width)) * 0.5f - ab.Width * 0.5f;
            float offset = standards.ForkLead + standards.ConnectorRadius * (0.5f + 0.6f * extension);
            if (!Trunks(layout, c, toMain - offset, 1, out var fork, out var join)) return false;
            Strand Main(int from) => from == design.MainA ? ab : ba;
            Strand MainInto(int to) => to == design.MainB ? ab : ba;

            var specs = new List<RampSpec>();
            var forkSides = BranchSides(site, design, c.Index, true);
            var joinSides = BranchSides(site, design, c.Index, false);
            foreach (var movement in design.Movements)
            {
                if (movement.Through) continue;
                var spec = new RampSpec { Form = movement.Form, Movement = design.Movements.IndexOf(movement), Name = Name(site, movement) };
                spec.Role = movement.Form == RampForm.Loop ? Role.Loop : movement.Form == RampForm.SemiDirect || movement.Form == RampForm.Sweep ? Role.SemiDirect : Role.Direct;
                spec.Radius = standards.Radius(spec.Role) * (movement.Form == RampForm.Sweep ? SweepScale : 1f);
                if (movement.To == c.Index)
                {
                    var main = Main(movement.From);
                    spec.Start = Anchor.Exit(main.Id, 0f, main.Path.Length);
                    spec.End = Anchor.Branch(join.Id, c.Out.Angle, joinSides[movement.From] > 0);
                }
                else
                {
                    var main = MainInto(movement.To);
                    spec.Start = Anchor.Branch(fork.Id, c.In.Angle, forkSides[movement.To] > 0);
                    spec.End = Anchor.Entry(main.Id, 0f, main.Path.Length);
                }
                specs.Add(spec);
            }
            return PlaceAll(layout, specs);
        }

        /// <summary>How far along a leg's heading (from its carriageway starts) the line through two points lies.</summary>
        private static float AlongTo(Leg leg, float2 a, float2 b)
        {
            float2 direction = math.normalizesafe(b - a), normal = Plan.Left(direction);
            float denominator = math.dot(leg.Heading, normal);
            if (math.abs(denominator) < 0.2f) return 0f;
            float2 start = (leg.In.Point + leg.Out.Point) * 0.5f;
            return math.dot(a - start, normal) / denominator;
        }

        /// <summary>How far along a leg's heading (from its carriageway starts) a point lies.</summary>
        private static float AlongTo(Leg leg, float2 point) => math.dot(point - (leg.In.Point + leg.Out.Point) * 0.5f, leg.Heading);

        /// <summary>
        /// Which side each branch takes at a stem's fork (+1 left, by how far left it turns) or merge (+1 left, by which side
        /// its source leg lies on), so the two branches never cross where they split or join.
        /// </summary>
        private static Dictionary<int, int> BranchSides(Site site, Design design, int stem, bool fork)
        {
            var sides = new Dictionary<int, int>();
            var others = new List<(float Key, int Leg)>();
            var leg = site.Legs[stem];
            foreach (var movement in design.Movements)
            {
                if (fork && movement.From == stem) others.Add((movement.Turn, movement.To));
                if (!fork && movement.To == stem)
                {
                    float2 heading = leg.Out.Heading;
                    others.Add((Plan.Cross(heading, site.Legs[movement.From].Mouth - leg.Out.Point), movement.From));
                }
            }
            others.Sort((x, y) => x.Key != y.Key ? x.Key.CompareTo(y.Key) : x.Leg.CompareTo(y.Leg));
            for (int i = 0; i < others.Count; i++) sides[others[i].Leg] = i == others.Count - 1 ? 1 : -1;
            return sides;
        }

        private static bool BuildY(Layout layout, Design design, int extension)
        {
            var site = layout.Site;
            var standards = layout.Standards;
            var forks = new LayoutNode[3];
            var joins = new LayoutNode[3];
            float2 centre = site.Centre;
            for (int leg = 0; leg < 3; leg++)
                if (!Trunks(layout, site.Legs[leg], AlongTo(site.Legs[leg], centre) - (standards.ForkLead + standards.ConnectorRadius * (0.8f + 0.5f * extension)), 1 + leg, out forks[leg], out joins[leg])) return false;
            var specs = new List<RampSpec>();
            for (int leg = 0; leg < 3; leg++)
            {
                var forkSides = BranchSides(site, design, leg, true);
                var joinSides = BranchSides(site, design, leg, false);
                foreach (var movement in design.Movements)
                {
                    if (movement.From == leg)
                    {
                        var spec = new RampSpec { Form = RampForm.Direct, Role = Role.Direct, Radius = standards.ConnectorRadius, Movement = design.Movements.IndexOf(movement), Name = Name(site, movement) };
                        spec.Start = Anchor.Branch(forks[leg].Id, site.Legs[leg].In.Angle, forkSides[movement.To] > 0);
                        var target = site.Legs[movement.To];
                        var targetSides = BranchSides(site, design, movement.To, false);
                        spec.End = Anchor.Branch(joins[movement.To].Id, target.Out.Angle, targetSides[leg] > 0);
                        specs.Add(spec);
                    }
                }
            }
            return PlaceAll(layout, specs);
        }

        /// <summary>Places ramps right turns first, then loops, then flyovers: flyovers find their way round what is already there.</summary>
        private static bool PlaceAll(Layout layout, List<RampSpec> specs)
        {
            // A windmill's ramp joins its road next to the middle, inside the right turn joining the same road: it goes first.
            int Order(RampSpec spec) => spec.Form == RampForm.Collector ? -2 : spec.Form == RampForm.Windmill ? -1 : spec.Form == RampForm.Loop ? 1
                : spec.Form == RampForm.SemiDirect || spec.Form == RampForm.Sweep || spec.Form == RampForm.Windmill || (spec.Start.Kind == AnchorKind.Branch && spec.Start.Straight) ? 2 : 0;
            var ordered = new List<(int Order, int Index, RampSpec Spec)>();
            for (int i = 0; i < specs.Count; i++) ordered.Add((Order(specs[i]), i, specs[i]));
            ordered.Sort((x, y) => x.Order != y.Order ? x.Order.CompareTo(y.Order) : x.Index.CompareTo(y.Index));
            foreach (var (_, _, spec) in ordered)
                if (layout.Place(spec) == null) return false;
            return true;
        }

        private static string Name(Site site, DesignMovement movement) =>
            string.Format(CultureInfo.InvariantCulture, "the ramp from road {0} to road {1}", movement.From + 1, movement.To + 1);


        // ── four legs: two highways crossing ──

        /// <summary>
        /// Two highways crossing: each carries straight on; each right turn is a direct ramp; each left turn a loop (after the
        /// crossing, cloverleaf style), a tight flyover through the middle (stack) or a wide one round the outside (turbine).
        /// With two or more loops, collector roads may take the loops' weaving off the main lines (Caltrans F-4). 3^4 forms,
        /// plus the collector variants (114 designs: the cloverleaf, cloverstack, turbine and stack among them), plus the windmill
        /// left turns with loops (25 more: the windmill and the clovermill).
        /// </summary>
        private static void FourLegs(Site site, List<Design> designs)
        {
            var legs = site.Legs;
            var lefts = new List<(int From, int To, float Turn)>();
            var rights = new List<(int From, int To, float Turn)>();
            for (int from = 0; from < 4; from++)
                for (int to = 0; to < 4; to++)
                {
                    if (from == to || math.abs(Turn(legs[from], legs[to])) < 30f) continue;
                    float turn = Turn(legs[from], legs[to]);
                    if (turn > 0f) lefts.Add((from, to, turn)); else rights.Add((from, to, turn));
                }
            if (lefts.Count != 4 || rights.Count != 4) return;
            void Add(RampForm[] chosen)
            {
                int loops = 0;
                foreach (var form in chosen) if (form == RampForm.Loop) loops++;
                foreach (bool collectors in new[] { false, true })
                {
                    if (collectors && loops < 2) continue;
                    var design = new Design { Kind = SiteKind.System4, Collectors = collectors };
                    for (int from = 0; from < 4; from++)
                        for (int to = 0; to < 4; to++)
                            if (from != to && math.abs(Turn(legs[from], legs[to])) < 30f)
                                design.Movements.Add(new DesignMovement { From = from, To = to, Turn = Turn(legs[from], legs[to]), Through = true });
                    foreach (var (from, to, turn) in rights) design.Movements.Add(new DesignMovement { From = from, To = to, Turn = turn, Form = RampForm.Direct });
                    for (int i = 0; i < 4; i++) design.Movements.Add(new DesignMovement { From = lefts[i].From, To = lefts[i].To, Turn = lefts[i].Turn, Form = chosen[i] });
                    designs.Add(design);
                }
            }
            var forms = new[] { RampForm.Loop, RampForm.SemiDirect, RampForm.Sweep };
            for (int combination = 0; combination < 81; combination++)
            {
                var chosen = new RampForm[4];
                int rest = combination;
                for (int i = 0; i < 4; i++) { chosen[i] = forms[rest % 3]; rest /= 3; }
                Add(chosen);
            }
            // Windmill left turns, with loops only (the windmill and the clovermill): their ramps pass the middle beside the
            // road they join, which mixes badly with flyovers cutting through it.
            for (int combination = 0; combination < (Windmills ? 15 : 0); combination++)
            {
                var chosen = new RampForm[4];
                for (int i = 0; i < 4; i++) chosen[i] = (combination & (1 << i)) != 0 ? RampForm.Loop : RampForm.Windmill;
                Add(chosen);
            }
        }

        /// <summary>The windmill left turns are enumerated (off until their shape reads as a real windmill in the gallery).</summary>
        internal static bool Windmills;

        /// <summary>A windmill's tight turn: between a loop and a stack's flyover (DE WP: "much sharper turns" than a turbine).</summary>
        internal static float WindmillRadius(Standards standards) => standards.ConnectorRadius * 0.8f;

        /// <summary>
        /// 4-leg designs share their parts: the right turns are the same in every design and each left turn has three forms, so
        /// the right turns are placed once (the base) and each left turn's form once on that base; a design takes its four. Two
        /// left turns placed apart can clash: then that design is searched afresh, as designs with collector roads always are.
        /// </summary>
        internal static int FourLegFallbacks;

        internal sealed class FourLegParts
        {
            public Layout Base;
            public int MainNodes, BaseNodes, BaseLog;
            public readonly Dictionary<(int Movement, RampForm Form), Layout> Lefts = new Dictionary<(int, RampForm), Layout>();
        }

        public static FourLegParts PrepareFourLegs(Site site, Design sample, System.Threading.CancellationToken cancel)
        {
            var parts = new FourLegParts();
            var baseLayout = new Layout(site);
            if (!FourLegMains(baseLayout, sample, 0, out var context)) { parts.Base = baseLayout; return parts; }
            parts.MainNodes = baseLayout.Nodes.Count;
            var rights = new List<RampSpec>();
            foreach (var movement in sample.Movements)
                if (!movement.Through && movement.Form == RampForm.Direct) rights.Add(FourLegSpec(baseLayout, sample, movement, context));
            PlaceAll(baseLayout, rights);
            parts.Base = baseLayout;
            parts.BaseNodes = baseLayout.Nodes.Count;
            parts.BaseLog = baseLayout.Log.Count;
            if (baseLayout.Failure != null) return parts;
            var keys = new List<(int, RampForm)>();
            for (int index = 0; index < sample.Movements.Count; index++)
                if (!sample.Movements[index].Through && sample.Movements[index].Turn > 0f)
                    foreach (var form in new[] { RampForm.Loop, RampForm.SemiDirect, RampForm.Sweep }) keys.Add((index, form));
            var solved = new Layout[keys.Count];
            System.Threading.Tasks.Parallel.For(0, keys.Count, new System.Threading.Tasks.ParallelOptions { CancellationToken = cancel }, i =>
            {
                var (index, form) = keys[i];
                var layout = new Layout(site);
                FourLegMains(layout, sample, 0, out var own);
                layout.Replay(baseLayout, parts.MainNodes);
                var movement = sample.Movements[index];
                movement.Form = form;
                var spec = FourLegSpec(layout, sample, movement, own);
                spec.Movement = index;
                if (layout.Place(spec) != null) layout.Log[layout.Log.Count - 1].Movement = index;
                solved[i] = layout;
            });
            for (int i = 0; i < keys.Count; i++) parts.Lefts[keys[i]] = solved[i];
            return parts;
        }

        private sealed class FourLegContext
        {
            public Strand[] MainIn = new Strand[4], MainOut = new Strand[4];
            public readonly Dictionary<int, float> Middle = new Dictionary<int, float>();
            public readonly Dictionary<int, Strand> Host = new Dictionary<int, Strand>();
            public float Near, Width;
        }

        /// <summary>The two highways' carriageways, and where each crosses the other highway.</summary>
        private static bool FourLegMains(Layout layout, Design design, int extension, out FourLegContext context)
        {
            var legs = layout.Site.Legs;
            context = new FourLegContext();
            foreach (var movement in design.Movements)
            {
                if (!movement.Through || context.MainIn[movement.From] != null) continue;
                // Each highway's two carriageways cross the other highway's: corridors 0 and 2 decide which goes over.
                int corridor = math.min(movement.From, movement.To) == 0 || math.max(movement.From, movement.To) == 0 ? 0 : 2;
                var strand = Mainline(layout, legs[movement.From].In, legs[movement.To].Out, corridor);
                if (strand == null) { layout.Failure = "main line: the highways don't line up"; return false; }
                context.MainIn[movement.From] = strand;
                context.MainOut[movement.To] = strand;
            }
            for (int i = 0; i < 4; i++) if (context.MainIn[i] == null || context.MainOut[i] == null) { layout.Failure = "main line: the highways don't pair up"; return false; }
            foreach (var strand in context.MainIn) context.Width = math.max(context.Width, strand.Width);
            context.Near = Standards.CarriagewayGap(context.Width) * 0.5f + context.Width * 0.5f + 10f + extension * 20f;
            // Where each carriageway crosses the other highway: before it, ramps leave for right turns and flyovers; after it,
            // for loops (and the mirror for entries).
            foreach (var strand in context.MainIn)
            {
                float best = float.NaN;
                foreach (var other in context.MainIn)
                    if (other.Corridor != strand.Corridor && Crossing(strand, other, out float at, out _) && (float.IsNaN(best) || at < best)) best = at;
                if (float.IsNaN(best)) { layout.Failure = "main line: the highways don't cross inside the area"; return false; }
                context.Middle[strand.Id] = best + Standards.CarriagewayGap(context.Width) * 0.5f;
                context.Host[strand.Id] = strand;
            }
            return true;
        }

        private static RampSpec FourLegSpec(Layout layout, Design design, DesignMovement movement, FourLegContext context)
        {
            var standards = layout.Standards;
            var from = context.Host[context.MainIn[movement.From].Id];
            var to = context.Host[context.MainOut[movement.To].Id];
            float fromMiddle = context.Middle[from.Id], toMiddle = context.Middle[to.Id], near = context.Near;
            var spec = new RampSpec { Form = movement.Form, Movement = design.Movements.IndexOf(movement), Name = Name(layout.Site, movement) };
            spec.Role = movement.Form == RampForm.Loop ? Role.Loop : movement.Form == RampForm.Direct ? Role.Direct : Role.SemiDirect;
            spec.Radius = movement.Form == RampForm.Windmill ? WindmillRadius(standards) : standards.Radius(spec.Role) * (movement.Form == RampForm.Sweep ? SweepScale : 1f);
            // Ramps that leave before the crossing (or join after it) have their leads towards it: they keep a lead's length
            // further off, so no lead runs into the bridge over the other highway.
            float leads = standards.ExitLead + Standards.MinimumPiece(context.Width);
            if (movement.Form == RampForm.Loop)
            {
                spec.Start = Anchor.Exit(from.Id, fromMiddle + near, from.Path.Length);
                spec.End = Anchor.Entry(to.Id, 0f, toMiddle - near);
            }
            else
            {
                spec.Start = Anchor.Exit(from.Id, 0f, fromMiddle - near - leads);
                spec.End = Anchor.Entry(to.Id, toMiddle + near + leads, to.Path.Length);
                // A windmill's turn is done before the crossing, in its quadrant, outside any loop there (Bonn/Siegburg): it leaves
                // well upstream and runs on beside the road it joins from before the middle.
                if (movement.Form == RampForm.Windmill)
                {
                    spec.Start = Anchor.Exit(from.Id, 0f, fromMiddle - near - leads - 2f * spec.Radius);
                    spec.End.LeadFrom = toMiddle - near - context.Width;
                }
            }
            return spec;
        }

        private static bool BuildFourLegs(Layout layout, Design design, int extension)
        {
            var site = layout.Site;
            var parts = site.FourLegs;
            bool windmill = design.Movements.Exists(movement => movement.Form == RampForm.Windmill);
            if (parts != null && !design.Collectors && !windmill && extension == 0 && parts.Base.Failure == null && FourLegMains(layout, design, 0, out _))
            {
                // Take the shared parts; fall back to a fresh search if the left turns' parts are missing or clash.
                layout.Replay(parts.Base, parts.MainNodes);
                var lefts = new List<Strand>();
                bool whole = true;
                for (int index = 0; index < design.Movements.Count && whole; index++)
                {
                    var movement = design.Movements[index];
                    if (movement.Through || movement.Turn <= 0f) continue;
                    if (!parts.Lefts.TryGetValue((index, movement.Form), out var part) || part.Failure != null)
                    {
                        if (part != null) { layout.Failure = part.Failure; return false; }
                        whole = false;
                        break;
                    }
                    int before = layout.Strands.Count;
                    layout.Replay(part, parts.BaseNodes, parts.BaseLog);
                    for (int s = before; s < layout.Strands.Count; s++) lefts.Add(layout.Strands[s]);
                }
                for (int a = 0; a < lefts.Count && whole; a++)
                    for (int b = a + 1; b < lefts.Count && whole; b++)
                        if (layout.Clash(lefts[a], lefts[b])) whole = false;
                foreach (var strand in lefts) if (whole && !layout.Spaced(strand)) whole = false;
                if (whole) return true;
                System.Threading.Interlocked.Increment(ref FourLegFallbacks);
                // A fresh layout for the search.
                var fresh = new Layout(site);
                bool done = BuildFourLegsSearched(fresh, design, extension);
                layout.Adopt(fresh);
                return done;
            }
            return BuildFourLegsSearched(layout, design, extension);
        }

        private static bool BuildFourLegsSearched(Layout layout, Design design, int extension)
        {
            var standards = layout.Standards;
            if (!FourLegMains(layout, design, extension, out var context)) return false;
            var mainIn = context.MainIn;
            var mainOut = context.MainOut;
            float near = context.Near, width = context.Width;
            // Collector roads: beside a carriageway that a loop leaves after the crossing and another loop joins before it.
            if (design.Collectors)
            {
                foreach (var strand in mainIn)
                {
                    bool loopOff = false, loopOn = false;
                    foreach (var movement in design.Movements)
                    {
                        if (movement.Form != RampForm.Loop) continue;
                        if (mainIn[movement.From] == strand) loopOff = true;
                        if (mainOut[movement.To] == strand) loopOn = true;
                    }
                    if (!(loopOff && loopOn)) continue;
                    // Far enough out that the loops leave and join it a nose spacing from its own ends.
                    float at = context.Middle[strand.Id], reach = near + 2.5f * standards.LoopRadius + standards.ExitLead + standards.SpacingSame;
                    var collector = new RampSpec
                    {
                        Name = "a collector road", Form = RampForm.Collector, Role = Role.Collector, Radius = standards.ConnectorRadius * 2f,
                        Start = Anchor.Exit(strand.Id, 0f, at - reach), End = Anchor.Entry(strand.Id, at + reach, strand.Path.Length),
                    };
                    var placed = layout.Place(collector);
                    if (placed == null) return false;
                    placed.Corridor = strand.Corridor;
                    float crossing = float.NaN;
                    foreach (var other in mainIn)
                        if (other.Corridor != strand.Corridor && Crossing(placed, other, out float c, out _) && (float.IsNaN(crossing) || c < crossing)) crossing = c;
                    if (float.IsNaN(crossing)) continue;
                    context.Middle[placed.Id] = crossing + Standards.CarriagewayGap(width) * 0.5f;
                    context.Host[strand.Id] = placed;
                }
            }
            var specs = new List<RampSpec>();
            foreach (var movement in design.Movements)
                if (!movement.Through) specs.Add(FourLegSpec(layout, design, movement, context));
            return PlaceAll(layout, specs);
        }

        // ── service ──

        /// <summary>
        /// Service designs share their parts: the two highway directions' ramps lie on opposite sides of the highway and never
        /// meet, so each direction's choice (exit form × entry form × terminal spacing, 18 per direction) is solved once and
        /// every design that uses it takes the result. The rule check at the end still sees the whole design.
        /// </summary>
        internal sealed class ServiceParts
        {
            public readonly Dictionary<(int Direction, ServiceForm Off, ServiceForm On, bool Spread), Layout> Solved =
                new Dictionary<(int, ServiceForm, ServiceForm, bool), Layout>();
            public int BaseNodes;
        }

        public static ServiceParts PrepareService(Site site, System.Threading.CancellationToken cancel)
        {
            var parts = new ServiceParts();
            var keys = new List<(int, ServiceForm, ServiceForm, bool)>();
            foreach (bool spread in new[] { false, true })
                for (int d = 0; d < 2; d++)
                    foreach (var off in new[] { ServiceForm.Diagonal, ServiceForm.Loop, ServiceForm.Both })
                        foreach (var on in new[] { ServiceForm.Diagonal, ServiceForm.Loop, ServiceForm.Both })
                            keys.Add((d, off, on, spread));
            var solved = new Layout[keys.Count];
            int baseNodes = 0;
            System.Threading.Tasks.Parallel.For(0, keys.Count, new System.Threading.Tasks.ParallelOptions { CancellationToken = cancel }, index =>
            {
                var (d, off, on, spread) = keys[index];
                var design = new Design { Kind = SiteKind.Service4, Spread = spread };
                design.Off[d] = off;
                design.On[d] = on;
                var layout = new Layout(site);
                BuildService(layout, design, null, d);
                solved[index] = layout;
                if (index == 0) baseNodes = layout.BaseNodes;
            });
            for (int index = 0; index < keys.Count; index++) parts.Solved[keys[index]] = solved[index];
            parts.BaseNodes = baseNodes;
            return parts;
        }

        private static bool BuildService(Layout layout, Design design) =>
            design.Terminal != ServiceTerminal.Junctions ? ServiceRings.Build(layout, design) : BuildService(layout, design, layout.Site.Parts, -1);

        /// <summary>A service site's highway direction as a main line (the roundabout families share the grammar's).</summary>
        internal static Strand ServiceMainline(Layout layout, Carriageway from, Carriageway to) => Mainline(layout, from, to, 0);

        /// <summary>Builds a service design: from its solved parts when given, else searching (only <paramref name="only"/> direction when ≥ 0).</summary>
        private static bool BuildService(Layout layout, Design design, ServiceParts parts, int only)
        {
            var site = layout.Site;
            var standards = layout.Standards;
            Leg h0 = null, h1 = null, r0 = null, r1 = null;
            foreach (var leg in site.Legs)
            {
                if (leg.Highway) { if (h0 == null) h0 = leg; else h1 = leg; }
                else { if (r0 == null) r0 = leg; else r1 = leg; }
            }
            var directions = new[] { Mainline(layout, h0.In, h1.Out, 0), Mainline(layout, h1.In, h0.Out, 0) };
            if (directions[0] == null || directions[1] == null) { layout.Failure = "main line: the highways don't line up"; return false; }
            var crossPath = layout.Through(r0.In, r1.Out, Role.Crossroad, standards.CrossroadRadius, Standards.MinimumRadius(Role.Crossroad));
            if (crossPath == null) { layout.Failure = "main line: the roads don't line up for a crossroad"; return false; }
            var end0 = site.Request.Ends[r0.In.End];
            var crossroad = layout.AddStrand(Role.Crossroad, crossPath, layout.EndNode(r0.In), layout.EndNode(r1.Out),
                r0.In.Lanes + r0.Out.Lanes, end0.Width > 0f ? end0.Width : 8f + 4f * (r0.In.Lanes + r0.Out.Lanes - 2), r0.Prefab, 1);
            crossroad.EndPrefab = r1.Prefab;
            crossroad.TwoWay = true;
            crossroad.Class = Modes.Of(end0);
            crossroad.Grade = standards.Grade(Role.Crossroad);

            // Where the crossroad crosses each carriageway.
            var crossAt = new float[2];
            var directionAt = new float[2];
            for (int d = 0; d < 2; d++)
                if (!Crossing(crossroad, directions[d], out crossAt[d], out directionAt[d])) { layout.Failure = "main line: the crossroad doesn't cross the highway inside the area"; return false; }
            float middle = (crossAt[0] + crossAt[1]) * 0.5f;
            float2 centre = crossPath.PointAt(middle);
            float highwayWidth = math.max(directions[0].Width, directions[1].Width);
            float near = Standards.CarriagewayGap(highwayWidth) * 0.5f + highwayWidth * 0.5f + 12f;

            layout.BaseNodes = layout.Nodes.Count;
            if (parts != null && !design.SinglePoint && !design.Collectors)
            {
                for (int d = 0; d < 2; d++)
                {
                    var part = parts.Solved[(d, design.Off[d], design.On[d], design.Spread)];
                    if (part.Failure != null) { layout.Failure = part.Failure; return false; }
                    layout.Replay(part, parts.BaseNodes);
                }
                return true;
            }
            LayoutNode single = null;
            if (design.SinglePoint) single = layout.AddNode(NodeKind.Terminal, centre, crossroad.Id, middle);

            // The roads the ramps leave and join: each highway direction, or the collector road beside it (ServiceCollectors).
            var hosts = ServiceCollectors.Hosts(layout, design, directions, directionAt, near, only);
            if (hosts == null) return false;
            var specs = new List<RampSpec>();
            for (int d = 0; d < 2; d++)
            {
                if (only >= 0 && d != only) continue;
                var main = directions[d];
                var host = hosts[d];
                float station = directionAt[d];
                float At(float s) => host == main ? s : ServiceCollectors.Along(host, main.Path.PointAt(s));
                // On a collector road its own ends are noses too: ramps keep an exit's (or entry's) spacing from them.
                float low = host == main ? 0f : standards.SpacingSame + 10f, high = host == main ? host.Path.Length : host.Path.Length - standards.SpacingSame - 10f;
                float2 heading = Plan.Direction(main.Path.AngleAt(station));
                // The crossroad's stations on this direction's right, and the crossroad side facing upstream.
                int outward = Plan.Cross(heading, crossPath.PointAt(middle + 30f) - centre) < 0f ? 1 : -1;
                float2 crossHeading = Plan.Direction(crossPath.AngleAt(middle));
                int upstreamSide = Plan.Cross(crossHeading, -heading) > 0f ? 1 : -1;
                // Diagonals' terminals sit tight by the highway or spread out (the design's choice); loops reach out as far as they need.
                float first = near + (design.Spread ? standards.SpreadExtra : 0f), last = first + standards.TightTerminal;
                float loopLast = near + 4f * standards.LoopRadius + standards.TightTerminal;
                // A loop that slips onto or off the crossroad runs beside it for its taper: the diagonals' junction may sit out past it.
                if (design.Off[d] == ServiceForm.Both || design.On[d] == ServiceForm.Both) last = math.max(last, loopLast);
                // With collector roads the loops sit further out along it: the diagonals' junctions may too.
                if (design.Collectors) last += 2f * standards.TightTerminal;
                float from = math.min(middle + outward * first, middle + outward * last), to = math.max(middle + outward * first, middle + outward * last);
                float loopFrom = math.min(middle + outward * near, middle + outward * loopLast), loopTo = math.max(middle + outward * near, middle + outward * loopLast);
                float before = station - near, after = station + near;
                if (design.SinglePoint)
                {
                    float2 inward = -outward * crossHeading;
                    var off = Spec(standards, "the exit", Role.Diagonal, RampForm.Diagonal);
                    off.Start = Anchor.Exit(main.Id, 0f, before);
                    off.End = Anchor.At(single.Id, Plan.Angle(math.normalize(heading + inward)));
                    var on = Spec(standards, "the entry", Role.Diagonal, RampForm.Diagonal);
                    on.Start = Anchor.At(single.Id, Plan.Angle(math.normalize(heading - inward)));
                    on.End = Anchor.Entry(main.Id, after, main.Path.Length);
                    specs.Add(off);
                    specs.Add(on);
                    continue;
                }
                int diagonalShare = d * 2, loopShare = d * 2 + 1;
                bool diagonalPair = design.Off[d] != ServiceForm.Loop && design.On[d] != ServiceForm.Loop;
                // Two loops share a terminal only when both meet the crossroad skewed (parclo AB); slip loops keep their own.
                bool loopPair = design.Off[d] == ServiceForm.Loop && design.On[d] == ServiceForm.Loop;
                // Loops first: they sit in the corners next to the highway, the diagonals outside them.
                if (design.On[d] != ServiceForm.Diagonal)
                {
                    var loop = Spec(standards, "the loop onto the highway", Role.Loop, RampForm.Loop);
                    // A loop only one direction uses slips off the crossroad (parclo A4); one both directions use meets it skewed (A2).
                    float approach = design.On[d] == ServiceForm.Both ? SlipApproach : 60f;
                    loop.Start = Anchor.Terminal(crossroad.Id, loopFrom, loopTo, upstreamSide, loopPair ? loopShare : -1, outward, approach);
                    loop.End = Anchor.Entry(host.Id, low, At(before));
                    specs.Add(loop);
                }
                if (design.Off[d] != ServiceForm.Diagonal)
                {
                    var loop = Spec(standards, "the loop off the highway", Role.Loop, RampForm.Loop);
                    loop.Start = Anchor.Exit(host.Id, At(after), high);
                    float approach = design.Off[d] == ServiceForm.Both ? SlipApproach : 60f;
                    loop.End = loopPair ? Shared(layout, crossroad, loopShare, -upstreamSide, false, loopFrom, loopTo, outward, approach)
                        : Anchor.Terminal(crossroad.Id, loopFrom, loopTo, -upstreamSide, -1, outward, approach);
                    specs.Add(loop);
                }
                if (design.Off[d] != ServiceForm.Loop)
                {
                    var off = Spec(standards, "the exit", Role.Diagonal, RampForm.Diagonal);
                    off.Start = Anchor.Exit(host.Id, low, At(before));
                    off.End = Anchor.Terminal(crossroad.Id, from, to, upstreamSide, diagonalPair ? diagonalShare : -1, outward, DiagonalApproach);
                    specs.Add(off);
                }
                if (design.On[d] != ServiceForm.Loop)
                {
                    var on = Spec(standards, "the entry", Role.Diagonal, RampForm.Diagonal);
                    on.Start = diagonalPair ? Shared(layout, crossroad, diagonalShare, -upstreamSide, true, from, to, outward, DiagonalApproach)
                        : Anchor.Terminal(crossroad.Id, from, to, -upstreamSide, -1, outward, DiagonalApproach);
                    on.End = Anchor.Entry(host.Id, At(after), high);
                    specs.Add(on);
                }
            }
            // Placed in the order written: each direction's loops, then its diagonals; shared terminals after their first ramp.
            foreach (var spec in specs)
            {
                Resolve(layout, crossroad, spec.Start, true);
                Resolve(layout, crossroad, spec.End, false);
                if (layout.Place(spec) == null) return false;
            }
            return true;
        }

        /// <summary>
        /// How a loop only one direction uses meets the crossroad: skewed like a slip, but at a junction angle the game can
        /// shape (GameShapes; a 5° slip off a street makes a node longer than any piece beside it).
        /// </summary>
        internal const float SlipApproach = 50f;

        /// <summary>
        /// How a diagonal meets the crossroad: square on. (65° the other way, 115° here, took the S out of some diamond ramps
        /// but pinched each pair into a cusp at its junction and lost the shallow-angle sites: a beauty review and the sweep,
        /// 28 November 2026.) Past 90° a terminal's lean flips (Layout.Poses).
        /// </summary>
        internal const float DiagonalApproach = 90f;

        private static RampSpec Spec(Standards standards, string name, Role role, RampForm form) =>
            new RampSpec { Name = name, Role = role, Form = form, Radius = standards.Radius(role) };

        /// <summary>A terminal that a ramp on the other side of the crossroad already made, or a new one if it isn't there yet.</summary>
        private static Anchor Shared(Layout layout, Strand crossroad, int share, int side, bool leaving, float from, float to, int outward, float approach = 90f)
        {
            return Anchor.Terminal(crossroad.Id, from, to, side, share, outward, approach);
        }

        /// <summary>Turns a shared-terminal anchor into its node once the first ramp has placed it.</summary>
        internal static void Resolve(Layout layout, Strand crossroad, Anchor anchor, bool start)
        {
            if (anchor.Kind != AnchorKind.Terminal || anchor.Share < 0 || !layout.ShareNodes.TryGetValue(anchor.Share, out int node)) return;
            float2 road = Plan.Direction(crossroad.Path.AngleAt(layout.Nodes[node].HostStation));
            float2 outward = road * anchor.Outward, side = Plan.Left(road) * anchor.Side;
            float theta = math.radians(anchor.Approach);
            anchor.Kind = AnchorKind.Node;
            anchor.Node = node;
            anchor.Angle = Plan.Angle(start ? outward * math.cos(theta) + side * math.sin(theta) : -outward * math.cos(theta) - side * math.sin(theta));
        }

        /// <summary>Where one road's path crosses another's: stations on each.</summary>
        internal static bool Crossing(Strand a, Strand b, out float stationA, out float stationB)
        {
            stationA = stationB = 0f;
            for (int i = 0; i + 1 < a.Points.Length; i++)
                for (int j = 0; j + 1 < b.Points.Length; j++)
                    if (Plan.Intersect(a.Points[i], a.Points[i + 1], b.Points[j], b.Points[j + 1], out float alongA, out float alongB))
                    {
                        stationA = math.lerp(a.Stations[i], a.Stations[i + 1], alongA);
                        stationB = math.lerp(b.Stations[j], b.Stations[j + 1], alongB);
                        return true;
                    }
            return false;
        }
    }
}
