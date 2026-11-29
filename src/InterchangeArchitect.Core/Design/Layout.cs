// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    internal enum NodeKind { OpenEnd, Diverge, Merge, Fork, Join, Terminal, LaneChange, Junction }

    internal sealed class LayoutNode
    {
        public int Id;
        public NodeKind Kind;
        public float2 Position;
        public int End = -1;
        public long GameNode;

        /// <summary>An open end's height, fixed; NaN for nodes whose height the profiles decide.</summary>
        public float FixedHeight = float.NaN;

        /// <summary>The road the node sits on part-way along (diverge, merge, terminal, lane change), and where; −1 for road ends.</summary>
        public int Host = -1;
        public float HostStation;
        public float Height;
    }

    /// <summary>One road of the plan from node to node: a main line, a trunk, a ramp or the crossroad.</summary>
    internal sealed class Strand
    {
        public int Id;
        public Role Role;
        public Path Path;
        public bool TwoWay;
        public int Lanes;
        public float Width;
        public string Prefab = "", EndPrefab = "";
        public int StartNode, EndNode;

        /// <summary>Strands that go over or under as one: a main line's two carriageways, a stem's two trunks.</summary>
        public int Corridor;

        /// <summary>Lengths at each end that may lie beside the roads sharing that node (the taper of an exit, a fork's split).</summary>
        public float LeadStart, LeadEnd;

        /// <summary>Lengths at each end that are a two-way road's halves running apart (built as Split pieces).</summary>
        public float SplitStart, SplitEnd;

        /// <summary>Lanes change to the given count from each station on (one lane at a time).</summary>
        public readonly List<(float Station, int Lanes)> LaneChanges = new List<(float, int)>();

        /// <summary>Nodes part-way along this road, in station order: (station, node, true for an exit or false for an entry or other).</summary>
        public readonly List<(float Station, int Node, NodeKind Kind)> Attachments = new List<(float, int, NodeKind)>();

        public int Movement = -1;
        public float Grade, DesignRadius;

        /// <summary>What the road carries (its pieces' class).</summary>
        public LegClass Class = LegClass.Highway;

        /// <summary>
        /// Keep within 3 m of the road it leaves or joins along its leads: the game splits a raised piece where it nears the
        /// ground, and the part still 4-9 m up beside the other road is then judged a crossing (NotEnoughClearance, in game
        /// 28 November). Set on the network's own ramps.
        /// </summary>
        public bool HoldLeads;

        // Sampled every few metres once the layout is done.
        public float2[] Points;
        public float[] Stations, Heights, Original;
        public bool[] Bridge;

        public float HalfWidth => Width * 0.5f;

        public int LanesAt(float station)
        {
            int lanes = Lanes;
            foreach (var change in LaneChanges) if (station >= change.Station) lanes = change.Lanes;
            return lanes;
        }

        public bool Touches(int node)
        {
            if (StartNode == node || EndNode == node) return true;
            foreach (var attachment in Attachments) if (attachment.Node == node) return true;
            return false;
        }

        public float StationOf(int node)
        {
            if (StartNode == node) return 0f;
            if (EndNode == node) return Path.Length;
            foreach (var attachment in Attachments) if (attachment.Node == node) return attachment.Station;
            return float.NaN;
        }
    }

    internal enum AnchorKind { Exit, Entry, Node, Terminal, Branch, Carriage }

    /// <summary>Where a ramp may start or end: a stretch of a road to leave or join, a node already there, or a stretch of crossroad.</summary>
    internal sealed class Anchor
    {
        public AnchorKind Kind;
        public int Host = -1;
        public float From, To;

        /// <summary>Terminal: the side of the crossroad's direction the ramp lies on (+1 left, −1 right).</summary>
        public int Side;

        /// <summary>Node: an existing node and the ramp's heading there.</summary>
        public int Node = -1;
        public float Angle;

        /// <summary>Exit or entry on a ramp that splits in two or takes another in (a fork or join, either side, FR-6 "shared exit then split").</summary>
        public bool Splits;

        /// <summary>
        /// Exit or entry where two highways part or join (a shared approach): kept from the host's other ramps only by what
        /// the game needs to build both (their leads and a piece), not by a whole weave, which no drawn area would hold.
        /// </summary>
        public bool Highways;

        /// <summary>Exit or entry: the lead turns back alongside the host once clear of it (a collector road), instead of running off.</summary>
        public bool Parallel;

        /// <summary>Exit or entry: the side its lead leaves or joins on, −1 right (the slow side) or +1 left (a branch only).</summary>
        public float LeadSide = -1f;

        /// <summary>Entry: the host station its lead must start at or before (NaN: the usual merge length), so the ramp runs beside the host from there on.</summary>
        public float LeadFrom = float.NaN;

        /// <summary>Terminal: the share group whose node a later ramp on the far side reuses (−1 none).</summary>
        public int Share = -1;

        public static Anchor Exit(int host, float from, float to) => new Anchor { Kind = AnchorKind.Exit, Host = host, From = from, To = to };
        public static Anchor Entry(int host, float from, float to) => new Anchor { Kind = AnchorKind.Entry, Host = host, From = from, To = to };
        public static Anchor At(int node, float angle) => new Anchor { Kind = AnchorKind.Node, Node = node, Angle = angle };

        /// <summary>A carriageway's open end: the ramp starts (inbound) or ends (outbound) there, through its approach if it has one.</summary>
        public static Anchor OpenEnd(Carriageway carriage) => new Anchor { Kind = AnchorKind.Carriage, Carriage = carriage };

        public Carriageway Carriage;

        /// <summary>
        /// A branch of a stem's fork (or merge): the movement that crosses the through road carries straight on, the other
        /// peels off to the right like an exit (or joins from the right like an entry), as a stem's two halves cross on one bridge.
        /// </summary>
        public static Anchor Branch(int node, float trunkAngle, bool straight) =>
            new Anchor { Kind = AnchorKind.Branch, Node = node, Angle = trunkAngle, Straight = straight };

        public bool Straight;
        public static Anchor Terminal(int host, float from, float to, int side, int share = -1, int outward = 1, float approach = 90f) =>
            new Anchor { Kind = AnchorKind.Terminal, Host = host, From = from, To = to, Side = side, Share = share, Outward = outward, Approach = approach };

        /// <summary>Terminal: which way along the crossroad's path leads away from the highway (+1 with it, −1 against).</summary>
        public int Outward = 1;

        /// <summary>
        /// Terminal: the angle the ramp makes with the crossroad, from the direction away from the highway (leaving) or towards
        /// it (arriving): 90° square on (a diagonal's T), 60° (a loop both turns use), small for a loop that only one direction
        /// uses, which slips off or on like an exit or entry.
        /// </summary>
        public float Approach = 90f;
    }

    /// <summary>
    /// How a ramp serves its turn: Direct turns the way it goes; SemiDirect leaves on the slow side and turns back across the
    /// roads, tight through the middle (stack style); Sweep is the same at a wider radius round the outside (turbine style);
    /// Loop turns three quarters of a circle; Diagonal runs to a crossroad terminal; Collector runs beside a main line;
    /// Windmill turns tight before the crossing and runs on beside the road it joins, through the middle (DE WP Windmühle:
    /// every left turn passes the main crossing structure once).
    /// </summary>
    internal enum RampForm { Direct, SemiDirect, Loop, Diagonal, Sweep, Collector, Windmill }

    internal sealed class RampSpec
    {
        public string Name = "";
        public RampForm Form;
        public Role Role;
        public int Movement = -1;
        public Anchor Start, End;
        public float Radius;

        /// <summary>Lanes the ramp carries (0: one, as the grammar's ramps).</summary>
        public int Lanes;

        /// <summary>What each road it crosses costs, in metres of road (a bridge, and a level more to look at).</summary>
        public float CrossingCost = 90f;

        /// <summary>Candidates that pass the checks compared on their crossings before the best is kept.</summary>
        public int Candidates = 3;

        /// <summary>
        /// Metres a ramp needs from its own ends before it can be up over another road (0: not checked). A crossing nearer
        /// than this to its ends is refused where the other road can't be the one above there (a main line, or a ramp near
        /// its own end): no order of levels would fit.
        /// </summary>
        public float Climb;

        /// <summary>How much more than its own turn a ramp's two arcs may turn in all (a gentle reverse curve), radians.</summary>
        public float ExtraTurn = math.PI * 0.5f;

        /// <summary>The longest the ramp may be, leads included (0: any length): no detours round the whole structure.</summary>
        public float MostLength;
    }

    /// <summary>
    /// One design's roads and nodes, built step by step. Ramps are placed in the order given, each by a search over its
    /// anchors (stations every few metres along the roads it leaves and joins) and radii: every pairing gets a closed-form
    /// circle–straight–circle connector, the cheapest few are checked against everything already placed, and the first
    /// that passes is kept.
    /// </summary>
    internal sealed class Layout
    {
        public const float Step = 4f;
        private const float StationStep = 12f;

        public readonly Site Site;
        public readonly Standards Standards;
        public readonly List<LayoutNode> Nodes = new List<LayoutNode>();
        public readonly List<Strand> Strands = new List<Strand>();
        public readonly Dictionary<int, int> ShareNodes = new Dictionary<int, int>();
        public string Failure;
        public int Placements;

        /// <summary>Each road's cut at each of its nodes (GameShapes.Cut), once the layout is done; keyed by strand and node.</summary>
        internal readonly Dictionary<long, float> Cuts = new Dictionary<long, float>();

        /// <summary>Nodes of the shared base (main lines, crossroad), before any ramp.</summary>
        public int BaseNodes;

        /// <summary>A placed ramp as a record, so another layout with the same base can take it without searching again.</summary>
        internal sealed class Placement
        {
            public Role Role;
            public Path Path;
            public int StartNode, EndNode, Movement;
            public float LeadStart, LeadEnd, Radius;
        }

        internal readonly List<Placement> Log = new List<Placement>();

        /// <summary>
        /// Adds another layout's placed ramps to this one. Both share the same base (the first <paramref name="baseNodes"/>
        /// nodes and the strands they hang off); nodes the other layout made are made again here.
        /// </summary>
        public void Replay(Layout source, int baseNodes, int firstPlacement = 0)
        {
            var map = new Dictionary<int, int>();
            int Map(int id)
            {
                if (id < baseNodes) return id;
                if (map.TryGetValue(id, out int mapped)) return mapped;
                var node = source.Nodes[id];
                var added = AddNode(node.Kind, node.Position, node.Host, node.HostStation);
                map[id] = added.Id;
                return added.Id;
            }
            float width = Standards.OneWayWidth(1);
            for (int i = firstPlacement; i < source.Log.Count; i++)
            {
                var placed = source.Log[i];
                var strand = AddStrand(placed.Role, placed.Path, Map(placed.StartNode), Map(placed.EndNode), 1, width, OneWayPrefab(1), Strands.Count + 100);
                strand.LeadStart = placed.LeadStart;
                strand.LeadEnd = placed.LeadEnd;
                strand.Movement = placed.Movement;
                strand.DesignRadius = placed.Radius;
                Log.Add(placed);
            }
        }

        /// <summary>
        /// Whether two ramps placed apart from each other run too close where they don't cross (they were each placed knowing
        /// only the roads before them; a design that combines them checks this, and searches afresh when they clash).
        /// </summary>
        public bool Clash(Strand a, Strand b)
        {
            float reach = a.HalfWidth + b.HalfWidth + 1f;
            for (int i = 0; i < a.Points.Length; i += 2)
                for (int j = 0; j + 1 < b.Points.Length; j++)
                {
                    if (Plan.DistanceToSegment(a.Points[i], b.Points[j], b.Points[j + 1], out _) >= reach) continue;
                    // Close: fine only where they actually cross, squarely enough.
                    bool crossing = false;
                    for (int k = math.max(0, i - 8); k < math.min(a.Points.Length - 1, i + 8) && !crossing; k++)
                        for (int m = math.max(0, j - 8); m < math.min(b.Points.Length - 1, j + 8) && !crossing; m++)
                            if (Plan.Intersect(a.Points[k], a.Points[k + 1], b.Points[m], b.Points[m + 1], out _, out _)
                                && math.abs(Plan.Cross(math.normalizesafe(a.Points[k + 1] - a.Points[k]), math.normalizesafe(b.Points[m + 1] - b.Points[m]))) >= math.sin(math.radians(Standards.MinimumCrossingDegrees)))
                                crossing = true;
                    if (!crossing) return true;
                }
            return false;
        }

        /// <summary>
        /// Whether a placed ramp's noses keep their spacing from every other nose on the roads it leaves and joins: ramps
        /// replayed from parts were each placed without the others.
        /// </summary>
        public bool Spaced(Strand strand)
        {
            bool loop = strand.Role == Role.Loop;
            var start = Nodes[strand.StartNode];
            var end = Nodes[strand.EndNode];
            if (start.Kind == NodeKind.Diverge && !Spacing(start.Host, start.HostStation, true, loop, strand.LeadStart, start.Id)) return false;
            if (end.Kind == NodeKind.Merge && !Spacing(end.Host, end.HostStation, false, loop, strand.LeadEnd, end.Id)) return false;
            return true;
        }

        /// <summary>Takes over another layout's roads and nodes (a fresh search made for the same design).</summary>
        public void Adopt(Layout other)
        {
            lock (Cuts) Cuts.Clear();
            Nodes.Clear(); Nodes.AddRange(other.Nodes);
            Strands.Clear(); Strands.AddRange(other.Strands);
            // The spatial index follows the roads: a stale one names strands and segments the adopted roads don't have
            // (an IndexOutOfRangeException in Clear when a network placed links on an adopted four-leg layout).
            index.Clear();
            foreach (var strand in Strands)
                for (int segment = 0; segment + 1 < strand.Points.Length; segment++)
                    index.Add(math.min(strand.Points[segment], strand.Points[segment + 1]), math.max(strand.Points[segment], strand.Points[segment + 1]), (strand.Id, segment));
            Log.Clear(); Log.AddRange(other.Log);
            ShareNodes.Clear();
            foreach (var pair in other.ShareNodes) ShareNodes[pair.Key] = pair.Value;
            Failure = other.Failure;
        }

        /// <summary>Tests' window into a failed placement: how often each reason turned a candidate down.</summary>
        internal static bool Diagnose;
        internal readonly Dictionary<string, int> Reasons = new Dictionary<string, int>();

        private readonly SpatialBuckets<(int Strand, int Segment)> index = new SpatialBuckets<(int, int)>(32f);
        private readonly List<(int Strand, int Segment)> near = new List<(int, int)>();

        public Layout(Site site)
        {
            Site = site;
            Standards = site.Standards;
            foreach (var obstacle in site.Obstacles)
                if (obstacle.Kind == ObstacleKind.Road || obstacle.Kind == ObstacleKind.Rail) fixedRoads.Add(obstacle);
        }

        private readonly List<SiteObstacle> fixedRoads = new List<SiteObstacle>();

        public LayoutNode AddNode(NodeKind kind, float2 position, int host = -1, float station = 0f)
        {
            var node = new LayoutNode { Id = Nodes.Count, Kind = kind, Position = position, Host = host, HostStation = station };
            Nodes.Add(node);
            if (host >= 0)
            {
                var attachments = Strands[host].Attachments;
                int at = 0;
                while (at < attachments.Count && attachments[at].Station < station) at++;
                attachments.Insert(at, (station, node.Id, kind));
            }
            return node;
        }

        /// <summary>
        /// An at-grade junction where two roads cross: one node, hosted by the first, that both break at (the game builds the
        /// crossing there). Their profiles meet at its height.
        /// </summary>
        public LayoutNode Junction(Strand host, float hostStation, Strand other, float otherStation)
        {
            var node = AddNode(NodeKind.Junction, host.Path.PointAt(hostStation), host.Id, hostStation);
            var attachments = other.Attachments;
            int at = 0;
            while (at < attachments.Count && attachments[at].Station < otherStation) at++;
            attachments.Insert(at, (otherStation, node.Id, NodeKind.Junction));
            return node;
        }

        /// <summary>The open end's node for a carriageway, shared by both halves of a two-way end.</summary>
        public int EndNode(Carriageway carriage)
        {
            foreach (var node in Nodes)
                if (node.Kind == NodeKind.OpenEnd && node.End == carriage.End) return node.Id;
            var added = AddNode(NodeKind.OpenEnd, carriage.Node);
            added.End = carriage.End;
            added.GameNode = carriage.GameNode;
            added.FixedHeight = carriage.NodeHeight;
            return added.Id;
        }

        public Strand AddStrand(Role role, Path path, int startNode, int endNode, int lanes, float width, string prefab, int corridor)
        {
            var strand = new Strand
            {
                Id = Strands.Count, Role = role, Path = path, StartNode = startNode, EndNode = endNode, Lanes = lanes, Width = width,
                Prefab = prefab, EndPrefab = prefab, Corridor = corridor, Grade = Standards.Grade(role), DesignRadius = Standards.Radius(role),
            };
            Strands.Add(strand);
            Index(strand);
            lock (Cuts) Cuts.Clear();
            return strand;
        }

        private void Index(Strand strand)
        {
            strand.Points = strand.Path.Sample(Step, out strand.Stations);
            for (int segment = 0; segment + 1 < strand.Points.Length; segment++)
            {
                float2 a = strand.Points[segment], b = strand.Points[segment + 1];
                index.Add(math.min(a, b), math.max(a, b), (strand.Id, segment));
            }
        }

        /// <summary>The best through road between two carriageways: their approaches and a CSC at the largest radius that fits.</summary>
        public Path Through(Carriageway from, Carriageway to, Role role, float radius, float minimumRadius)
        {
            for (float scale = 1f; radius * scale >= minimumRadius * 0.999f; scale *= 0.75f)
            {
                float r = math.max(minimumRadius, radius * scale);
                float expected = Plan.Wrap(to.Angle - from.Angle);
                Path best = null;
                foreach (var (s0, s1) in AllKinds)
                {
                    var csc = Path.Csc(from.Point, from.Angle, to.Point, to.Angle, s0 * r, s1 * r);
                    if (csc == null || math.abs(csc.Turn - expected) > 0.05f) continue;
                    if (best == null || csc.Length < best.Length) best = csc;
                }
                if (best != null)
                {
                    var path = from.Approach != null ? Path.From(from.Node, from.Approach.StartAngle).Then(from.Approach) : Path.From(from.Point, from.Angle);
                    path.Then(best);
                    if (to.Approach != null) path.Then(to.Approach);
                    return path;
                }
                if (r <= minimumRadius) break;
            }
            return null;
        }

        internal static readonly (int, int)[] AllKinds = { (1, 1), (-1, -1), (1, -1), (-1, 1) };

        // ── ramps ──

        private struct Pose
        {
            /// <summary>Where the ramp's middle (its CSC) starts or ends, and its heading there.</summary>
            public float2 Point;
            public float Angle;
            public float2 NodePoint;
            public float Station;

            /// <summary>The ramp's lead between its node and <see cref="Point"/>: from the node (start) or to it (end).</summary>
            public Path LeadPath;

            /// <summary>Length from the node within which the ramp may lie beside the roads sharing the node.</summary>
            public float Lead;

            /// <summary>For a slip road off or onto a crossroad, the host stations its lead runs beside (else From == To).</summary>
            public float SlipFrom, SlipTo;
        }

        /// <summary>
        /// An exit's lead: it leaves the main road 5° to the right and curves away at 200 m radius until it is clear of it,
        /// then runs straight out to the deceleration length (GAME-FACTS 6: a ramp curving away builds from a 3° departure).
        /// An entry's lead is the same, mirrored, ending at the merge.
        /// </summary>
        private static Path ExitLead(float2 node, float angle, float clear, float total, out float exempt, float side = -1f, bool parallel = false)
        {
            float departure = math.radians(Standards.DepartureDegrees), radius = Standards.LeadRadius;
            float arc = radius * (math.acos(math.clamp(math.cos(departure) - clear / radius, -1f, 1f)) - departure);
            exempt = arc + 2f;
            if (parallel)
            {
                // Turned back beside the road once clear of it (a collector road runs on alongside its highway).
                float turnBack = (departure + arc / radius) * radius;
                return Path.From(node, angle + side * departure).Arc(side / radius, arc).Arc(-side / radius, turnBack).Line(math.max(0f, total - arc - turnBack));
            }
            return Path.From(node, angle + side * departure).Arc(side / radius, arc).Line(math.max(0f, total - arc));
        }

        private static Path EntryLead(float2 node, float angle, float clear, float total, out float exempt, bool parallel = false, float side = -1f)
        {
            // Built backwards from the merge as a left-curving path, then turned round.
            float departure = math.radians(Standards.DepartureDegrees), radius = Standards.LeadRadius;
            float arc = radius * (math.acos(math.clamp(math.cos(departure) - clear / radius, -1f, 1f)) - departure);
            exempt = arc + 2f;
            if (parallel)
            {
                // Turned back beside the road once clear of it, and on straight alongside it (a windmill's run through the middle).
                float turnBack = (departure + arc / radius) * radius;
                float run = math.max(0f, total - arc - turnBack);
                var behind = Path.From(node, angle + departure + math.PI).Arc(1f / radius, arc).Arc(-1f / radius, turnBack).Line(run);
                return Path.From(behind.EndPoint, behind.EndAngle - math.PI).Line(run).Arc(1f / radius, turnBack).Arc(-1f / radius, arc);
            }
            float straight = math.max(0f, total - arc);
            var back = Path.From(node, angle - side * departure + math.PI).Arc(-side / radius, arc).Line(straight);
            return Path.From(back.EndPoint, back.EndAngle - math.PI).Line(straight).Arc(side / radius, arc);
        }

        /// <summary>Forks and merges of two ramps: straight branches 10° either side, 20° apart (GAME-FACTS 6: 12° is the least).</summary>
        public const float BranchDegrees = 10f;

        /// <summary>
        /// A loop leaves (or joins) on a short straight 20° off the main road: a long, gentle lead would carry the loop so far
        /// along that its own tail comes back across the lead.
        /// </summary>
        public const float LoopLeadDegrees = 20f;

        private static Path StraightLead(float2 node, float angle, bool exit, float clear, out float exempt)
        {
            float departure = math.radians(LoopLeadDegrees);
            float length = clear / math.sin(departure) + 2f;
            exempt = length;
            if (exit) return Path.From(node, angle - departure).Line(length);
            float2 start = node - Plan.Direction(angle + departure) * length;
            return Path.From(start, angle + departure).Line(length);
        }

        private List<Pose> Poses(Anchor anchor, bool start, float clearHalfWidth, bool loop)
        {
            var poses = new List<Pose>();
            switch (anchor.Kind)
            {
                case AnchorKind.Branch:
                {
                    var node = Nodes[anchor.Node];
                    float clear = 2f * clearHalfWidth + 1.5f;
                    if (anchor.Straight)
                    {
                        // Straight on, as far as the ramp needs before it turns: across the through road, round a loop.
                        float2 direction = Plan.Direction(anchor.Angle);
                        // At least as long as the other branch takes to peel clear, so their second pieces never sit side by side.
                        foreach (float extra in new[] { 0f, 80f, 170f, 280f })
                        {
                            float lead = math.max(Standards.ForkLead, 60f) + extra;
                            float2 far = start ? node.Position + direction * lead : node.Position - direction * lead;
                            poses.Add(new Pose
                            {
                                NodePoint = node.Position, Station = float.NaN, Angle = anchor.Angle, Point = far, Lead = math.min(lead, 60f),
                                LeadPath = start ? Path.From(node.Position, anchor.Angle).Line(lead) : Path.From(far, anchor.Angle).Line(lead),
                            });
                        }
                    }
                    else
                    {
                        var lead = start ? ExitLead(node.Position, anchor.Angle, clear, Standards.ForkLead, out float exempt)
                            : EntryLead(node.Position, anchor.Angle, clear, Standards.ForkLead, out exempt);
                        poses.Add(new Pose
                        {
                            NodePoint = node.Position, Station = float.NaN, LeadPath = lead, Lead = exempt,
                            Point = start ? lead.EndPoint : lead.StartPoint, Angle = start ? lead.EndAngle : lead.StartAngle,
                        });
                    }
                    break;
                }
                case AnchorKind.Carriage:
                {
                    // Through the two-way road's split where there is one, else straight on from the end for a few metres.
                    var carriage = anchor.Carriage;
                    const float straight = 10f;
                    var lead = carriage.Approach ?? (start ? Path.From(carriage.Node, carriage.Angle).Line(straight)
                        : Path.From(carriage.Node - Plan.Direction(carriage.Angle) * straight, carriage.Angle).Line(straight));
                    poses.Add(new Pose
                    {
                        NodePoint = carriage.Node, Station = float.NaN, LeadPath = lead, Lead = lead.Length,
                        Point = start ? lead.EndPoint : lead.StartPoint, Angle = start ? lead.EndAngle : lead.StartAngle,
                    });
                    break;
                }
                case AnchorKind.Node:
                {
                    var node = Nodes[anchor.Node];
                    bool terminal = node.Kind == NodeKind.Terminal;
                    float lead = terminal ? Standards.TerminalLead : math.max(Standards.ForkLead, (2f * clearHalfWidth + 1f) / (2f * math.sin(math.radians(BranchDegrees))));
                    float2 direction = Plan.Direction(anchor.Angle);
                    var pose = new Pose { NodePoint = node.Position, Station = float.NaN, Angle = anchor.Angle, Lead = terminal ? lead : math.min(lead, 40f) };
                    pose.Point = start ? node.Position + direction * lead : node.Position - direction * lead;
                    pose.LeadPath = start ? Path.From(node.Position, anchor.Angle).Line(lead) : Path.From(pose.Point, anchor.Angle).Line(lead);
                    poses.Add(pose);
                    break;
                }
                case AnchorKind.Exit:
                case AnchorKind.Entry:
                {
                    var host = Strands[anchor.Host];
                    bool exit = anchor.Kind == AnchorKind.Exit;
                    // Two highways part or join like a fork's branches, not like a slip road's taper.
                    float total = anchor.Highways ? Standards.ForkLead : exit ? Standards.ExitLead : Standards.EntryLead;
                    float clear = host.HalfWidth + clearHalfWidth + 1.5f;
                    float margin = Standards.MinimumPiece(host.Width) + 2f;
                    float from = math.max(anchor.From, host.SplitStart + margin), to = math.min(anchor.To, host.Path.Length - host.SplitEnd - margin);
                    // About twenty-five places along the road at most, however long it is.
                    float step = math.max(StationStep, (to - from) / 26f);
                    for (float station = from; station <= to; station += step)
                    {
                        float2 point = host.Path.PointAt(station);
                        float heading = host.Path.AngleAt(station);
                        float exempt;
                        float length = !exit && !float.IsNaN(anchor.LeadFrom) ? math.max(total, station - anchor.LeadFrom) : total;
                        var lead = loop ? StraightLead(point, heading, exit, clear, out exempt)
                            : exit ? ExitLead(point, heading, clear, length, out exempt, anchor.LeadSide, anchor.Parallel)
                            : EntryLead(point, heading, clear, length, out exempt, !float.IsNaN(anchor.LeadFrom) || anchor.Parallel, anchor.LeadSide);
                        poses.Add(new Pose
                        {
                            NodePoint = point, Station = station, LeadPath = lead, Lead = exempt,
                            Point = exit ? lead.EndPoint : lead.StartPoint, Angle = exit ? lead.EndAngle : lead.StartAngle,
                        });
                    }
                    break;
                }
                case AnchorKind.Terminal:
                {
                    var host = Strands[anchor.Host];
                    float lead = Standards.TerminalLead;
                    float from = math.max(anchor.From, 0f), to = math.min(anchor.To, host.Path.Length);
                    for (float station = from; station <= to; station += math.max(StationStep * 0.5f, (to - from) / 22f))
                    {
                        float2 point = host.Path.PointAt(station);
                        float heading = host.Path.AngleAt(station);
                        float2 road = Plan.Direction(heading), outward = road * anchor.Outward, side = Plan.Left(road) * anchor.Side;
                        // The crossroad's traffic away from the highway (leaving) or towards it (arriving) passes the ramp on its right.
                        float2 travel = start ? outward : -outward;
                        bool slow = Plan.Cross(travel, side) < 0f;
                        float approach = slow ? anchor.Approach : math.max(anchor.Approach, 60f);
                        if (approach < 30f)
                        {
                            // A slip road: off or on the crossroad like an exit or entry, curving away on its slow side.
                            float clear = host.HalfWidth + clearHalfWidth + 1.5f;
                            float roadAngle = Plan.Angle(travel);
                            var slip = start ? ExitLead(point, roadAngle, clear, lead, out float exempt) : EntryLead(point, roadAngle, clear, lead, out exempt);
                            // Leaving runs on ahead of the node the way traffic goes; arriving ran beside the host before it.
                            bool ahead = (math.dot(travel, road) > 0f) == start;
                            poses.Add(new Pose
                            {
                                NodePoint = point, Station = station, LeadPath = slip, Lead = exempt,
                                Point = start ? slip.EndPoint : slip.StartPoint, Angle = start ? slip.EndAngle : slip.StartAngle,
                                SlipFrom = ahead ? station : station - exempt, SlipTo = ahead ? station + exempt : station,
                            });
                            continue;
                        }
                        // Square on (90°) or skewed: leaving heads out from the road towards its side, arriving comes in from it.
                        float theta = math.radians(approach);
                        float2 direction = start ? outward * math.cos(theta) + side * math.sin(theta) : -outward * math.cos(theta) - side * math.sin(theta);
                        float rampAngle = Plan.Angle(direction);
                        float2 far = start ? point + direction * lead : point - direction * lead;
                        poses.Add(new Pose
                        {
                            NodePoint = point, Angle = rampAngle, Lead = lead, Station = station, Point = far,
                            LeadPath = start ? Path.From(point, rampAngle).Line(lead) : Path.From(far, rampAngle).Line(lead),
                        });
                    }
                    break;
                }
            }
            return poses;
        }

        private struct Candidate
        {
            public float Cost;
            public int Start, End;
            public float Radius;
            public int Kind;
        }

        /// <summary>Places a ramp; false (with <see cref="Failure"/> set) when no candidate passes.</summary>
        public Strand Place(RampSpec spec)
        {
            int lanes = math.max(1, spec.Lanes);
            float halfWidth = Standards.OneWayWidth(lanes) * 0.5f;
            bool loop = spec.Form == RampForm.Loop;
            var starts = Poses(spec.Start, true, halfWidth, loop);
            var ends = Poses(spec.End, false, halfWidth, loop);
            if (starts.Count == 0 || ends.Count == 0) { Failure = spec.Name + ": no room to leave or join"; return null; }
            float minimum = Standards.MinimumRadius(spec.Role);
            var radii = new[] { spec.Radius, spec.Radius * 1.35f, math.max(minimum, spec.Radius * 0.8f) };
            var candidates = new List<Candidate>();
            for (int s = 0; s < starts.Count; s++)
                for (int e = 0; e < ends.Count; e++)
                {
                    var a = starts[s];
                    var b = ends[e];
                    float chord = math.distance(a.Point, b.Point);
                    // A loop turns right whatever its heading change says: three quarters of a circle for a system left turn,
                    // half of one between a highway and a crossroad terminal.
                    float expected = Plan.Wrap(b.Angle - a.Angle);
                    if (loop && expected > 0f) expected -= 2f * math.PI;
                    for (int r = 0; r < radii.Length; r++)
                        for (int kind = 0; kind < AllKinds.Length; kind++)
                        {
                            var (s0, s1) = AllKinds[kind];
                            if (!KindAllowed(spec.Form, s0, s1)) continue;
                            if (!CscLength(a.Point, a.Angle, b.Point, b.Angle, s0 * radii[r], s1 * radii[r], out float length, out float turn, out float first, out float second)) continue;
                            if (math.abs(turn - expected) > 0.05f) continue;
                            // A loop is one tight circle: its two arcs both turn right, with little straight between.
                            if (spec.Form == RampForm.Loop && (first > -0.3f || second > -0.3f)) continue;
                            // Any other ramp turns the way it is going, with at most a gentle reverse: two arcs that nearly cancel
                            // would swing it round a needless circle.
                            if (spec.Form != RampForm.Loop && math.abs(first) + math.abs(second) > math.abs(turn) + spec.ExtraTurn) continue;
                            float cost = length + a.LeadPath.Length + b.LeadPath.Length + (r == 1 ? -20f : r == 2 ? 30f : 0f);
                            if (spec.MostLength > 0f && length + a.LeadPath.Length + b.LeadPath.Length > spec.MostLength) continue;
                            candidates.Add(new Candidate { Cost = cost, Start = s, End = e, Radius = radii[r], Kind = kind });
                        }
                }
            if (candidates.Count == 0) { Failure = spec.Name + ": no curve fits between its ends"; return null; }
            candidates.Sort((x, y) => x.Cost != y.Cost ? x.Cost.CompareTo(y.Cost) : x.Start != y.Start ? x.Start.CompareTo(y.Start)
                : x.End != y.End ? x.End.CompareTo(y.End) : x.Kind != y.Kind ? x.Kind.CompareTo(y.Kind) : x.Radius.CompareTo(y.Radius));

            // The cheapest few that pass, then the one with the fewest crossings (each crossing is a bridge).
            Strand best = null;
            Path bestPath = null;
            float bestCost = float.MaxValue;
            int bestCandidate = -1, passed = 0;
            string reason = null;
            // A candidate next to one that failed (start and end a step or two away, same curve kind and radius) almost always
            // fails the same way: skip those, so the check reaches further down the list instead of repeating itself.
            var failed = new HashSet<long>();
            long Neighbourhood(Candidate candidate) => ((long)(candidate.Start / 3) << 40) ^ ((long)(candidate.End / 3) << 16) ^ ((long)candidate.Kind << 8) ^ (long)(candidate.Radius * 4f);
            int checkedCount = 0;
            for (int c = 0; c < candidates.Count && checkedCount < 250 && passed < spec.Candidates; c++)
            {
                var candidate = candidates[c];
                if (candidate.Cost > bestCost) break;
                long neighbourhood = Neighbourhood(candidate);
                if (failed.Contains(neighbourhood)) continue;
                checkedCount++;
                var a = starts[candidate.Start];
                var b = ends[candidate.End];
                var (s0, s1) = AllKinds[candidate.Kind];
                var csc = Path.Csc(a.Point, a.Angle, b.Point, b.Angle, s0 * candidate.Radius, s1 * candidate.Radius);
                if (csc == null) continue;
                var path = Path.From(a.NodePoint, a.LeadPath.StartAngle).Then(a.LeadPath).Then(csc).Then(b.LeadPath);
                string why = Check(path, halfWidth, spec, a, b, out int crossings);
                if (why != null)
                {
                    failed.Add(neighbourhood);
                    reason = reason ?? why;
                    if (Diagnose) { Reasons.TryGetValue(why, out int seen); Reasons[why] = seen + 1; }
                    continue;
                }
                passed++;
                float cost = candidate.Cost + crossings * spec.CrossingCost;
                if (cost < bestCost) { bestCost = cost; bestPath = path; bestCandidate = c; }
            }
            Placements++;
            if (bestPath == null) { Failure = spec.Name + ": " + (reason ?? "no curve fits between its ends"); return null; }
            {
                var candidate = candidates[bestCandidate];
                var a = starts[candidate.Start];
                var b = ends[candidate.End];
                int startNode = NodeFor(spec.Start, a, true);
                int endNode = NodeFor(spec.End, b, false);
                best = AddStrand(spec.Role, bestPath, startNode, endNode, lanes, halfWidth * 2f, OneWayPrefab(lanes), Strands.Count + 100);
                best.LeadStart = a.Lead;
                best.LeadEnd = b.Lead;
                // A two-way road's halves part on their own approach: built as Split pieces, never cut.
                if (spec.Start.Kind == AnchorKind.Carriage && spec.Start.Carriage.Approach != null) best.SplitStart = spec.Start.Carriage.Approach.Length;
                if (spec.End.Kind == AnchorKind.Carriage && spec.End.Carriage.Approach != null) best.SplitEnd = spec.End.Carriage.Approach.Length;
                best.Movement = spec.Movement;
                best.DesignRadius = candidate.Radius;
                Log.Add(new Placement { Role = spec.Role, Path = bestPath, StartNode = startNode, EndNode = endNode, LeadStart = a.Lead, LeadEnd = b.Lead, Radius = candidate.Radius, Movement = spec.Movement });
            }
            return best;
        }

        private static bool KindAllowed(RampForm form, int first, int second)
        {
            switch (form)
            {
                case RampForm.Loop: return first < 0 && second < 0;
                case RampForm.SemiDirect: case RampForm.Sweep: case RampForm.Windmill: return !(first < 0 && second < 0);
                default: return true;
            }
        }

        /// <summary>CSC length and turns without building the path (the search tries thousands).</summary>
        private static bool CscLength(float2 from, float fromAngle, float2 to, float toAngle, float radius0, float radius1,
            out float length, out float turn, out float first, out float second)
        {
            length = turn = first = second = 0f;
            float2 centre0 = from + Plan.Left(Plan.Direction(fromAngle)) * radius0;
            float2 centre1 = to + Plan.Left(Plan.Direction(toAngle)) * radius1;
            float2 between = centre1 - centre0;
            float distance = math.length(between);
            float difference = radius1 - radius0;
            if (distance < 1e-3f || math.abs(difference) > distance) return false;
            float alpha = math.atan2(between.y, between.x) - math.asin(difference / distance);
            float straight = math.dot(between, Plan.Direction(alpha));
            first = Sweep(fromAngle, alpha, radius0);
            second = Sweep(alpha, toAngle, radius1);
            turn = first + second;
            length = math.abs(first * radius0) + straight + math.abs(second * radius1);
            return true;
        }

        private static float Sweep(float from, float to, float radius)
        {
            float twoPi = 2f * math.PI;
            float turn = radius > 0f ? to - from : from - to;
            turn = turn - twoPi * math.floor(turn / twoPi);
            if (turn > twoPi - 1e-4f) turn = 0f;
            return radius > 0f ? turn : -turn;
        }

        private int NodeFor(Anchor anchor, Pose pose, bool start)
        {
            switch (anchor.Kind)
            {
                case AnchorKind.Node: case AnchorKind.Branch: return anchor.Node;
                case AnchorKind.Carriage: return EndNode(anchor.Carriage);
                case AnchorKind.Exit: return AddNode(anchor.Splits ? NodeKind.Fork : NodeKind.Diverge, pose.NodePoint, anchor.Host, pose.Station).Id;
                case AnchorKind.Entry: return AddNode(anchor.Splits ? NodeKind.Join : NodeKind.Merge, pose.NodePoint, anchor.Host, pose.Station).Id;
                default:
                {
                    var node = AddNode(NodeKind.Terminal, pose.NodePoint, anchor.Host, pose.Station);
                    if (anchor.Share >= 0) ShareNodes[anchor.Share] = node.Id;
                    return node.Id;
                }
            }
        }

        /// <summary>Why a ramp path can't be built here, or null; counts the roads it crosses.</summary>
        private string Check(Path path, float halfWidth, RampSpec spec, Pose start, Pose end, out int crossings)
        {
            crossings = 0;
            // Cheapest checks first: noses' spacing needs no geometry at all.
            bool isLoop = spec.Form == RampForm.Loop;
            if (spec.Start.Kind == AnchorKind.Exit && !Spacing(spec.Start.Host, start.Station, true, isLoop, start.Lead, -1, spec.Start.Highways)) return "too close to another ramp";
            if (spec.End.Kind == AnchorKind.Entry && !Spacing(spec.End.Host, end.Station, false, isLoop, end.Lead, -1, spec.End.Highways)) return "too close to another ramp";
            if (spec.Start.Kind == AnchorKind.Terminal && !TerminalSpacing(spec.Start.Host, start)) return "too close to another junction";
            if (spec.End.Kind == AnchorKind.Terminal && !TerminalSpacing(spec.End.Host, end)) return "too close to another junction";
            // Room to climb from each end: past its lead (no piece ends there) and a piece, then the climb itself.
            float piece = Standards.MinimumPiece(2f * halfWidth) + Step;
            return Clear(path, halfWidth, spec.Start.Node, spec.Start.Host, start.Lead, spec.End.Node, spec.End.Host, end.Lead, out crossings,
                spec.Climb > 0f ? start.Lead + piece + spec.Climb : 0f, spec.Climb > 0f ? end.Lead + piece + spec.Climb : 0f);
        }

        /// <summary>
        /// Why a road along this path can't be built among the roads already placed, or null; counts the roads it crosses.
        /// Within the leads at either end it may lie beside the roads sharing its nodes (or hosting them).
        /// </summary>
        public string Clear(Path path, float halfWidth, int startNode, int startHost, float startLead, int endNode, int endHost, float endLead, out int crossings,
            float climbStart = 0f, float climbEnd = 0f)
        {
            crossings = 0;
            var points = path.Sample(Step, out var stations);
            int count = points.Length;
            float length = path.Length;
            for (int i = 0; i < count; i += 4)
                if (!Site.Inside(points[i])) return "it would leave the area";
            for (int i = 0; i < count; i++)
                if (!Site.Inside(points[i])) return "it would leave the area";
            foreach (var obstacle in Site.Obstacles)
            {
                if (obstacle.Kind != ObstacleKind.Building && obstacle.Kind != ObstacleKind.Water) continue;
                for (int i = 0; i < count; i += 2)
                    if (Plan.Contains(obstacle.Points, points[i])) return obstacle.Kind == ObstacleKind.Water ? "it would run through water" : "it would run through a building";
            }

            var crossingsAt = new List<(float Station, float Window)>();
            var pillarless = new List<(float Station, float Reach)>();
            var close = new List<int>();
            var closeRole = new List<Role>();
            float reach = halfWidth + 13f;
            for (int i = 0; i + 1 < count; i++)
            {
                near.Clear();
                index.Within((points[i] + points[i + 1]) * 0.5f, reach + Step, near);
                bool exemptStart = stations[i] <= startLead + Step, exemptEnd = stations[i] >= length - endLead - Step;
                bool isClose = false;
                var role = Role.Mainline;
                for (int n = 0; n < near.Count; n++)
                {
                    var (other, segment) = near[n];
                    var strand = Strands[other];
                    if ((exemptStart && (other == startHost || (startNode >= 0 && strand.Touches(startNode))))
                        || (exemptEnd && (other == endHost || (endNode >= 0 && strand.Touches(endNode))))) continue;
                    float2 b0 = strand.Points[segment], b1 = strand.Points[segment + 1];
                    float distance = Plan.DistanceToSegment(points[i], b0, b1, out _);
                    if (distance < halfWidth + strand.HalfWidth + 1f) { isClose = true; role = strand.Role; }
                    if (Plan.Intersect(points[i], points[i + 1], b0, b1, out float along, out _))
                    {
                        float sine = math.abs(Plan.Cross(math.normalizesafe(points[i + 1] - points[i]), math.normalizesafe(b1 - b0)));
                        if (sine < math.sin(math.radians(Standards.MinimumCrossingDegrees))) return "it would cross " + Words(strand.Role) + " too shallowly";
                        float station = math.lerp(stations[i], stations[i + 1], along);
                        crossingsAt.Add((station, (halfWidth + strand.HalfWidth + 1f) / sine + Step));
                        // Where it crosses over, no pillar of its own may stand within this of the crossing (GameShapes.PillarNeed).
                        // Which road goes over is the levels' choice, made later, so every crossing counts here: counting only the
                        // ground roads (where it is surely on top), the 50-end hilly mix found no network at all (29 November). A way
                        // under is still open to the candidates this doesn't refuse.
                        float cosine = math.sqrt(math.max(0f, 1f - sine * sine));
                        pillarless.Add((station, (GameShapes.PillarNeed(strand.HalfWidth + 0.5f, 2f * halfWidth + 1f, new float2(1f, 0f), new float2(cosine, sine)) + 1f) / sine));
                        if ((climbStart > 0f && station < climbStart) || (climbEnd > 0f && station > length - climbEnd))
                        {
                            // Low here, so the other road must be the one above: not a main line, nor a ramp near its own ends.
                            bool under = strand.Role == Role.Mainline || strand.Role == Role.Collector || strand.Role == Role.Trunk || strand.Role == Role.Split;
                            float room = math.max(climbStart, climbEnd), there = strand.Stations[segment];
                            if (under || there < room || there > strand.Path.Length - room)
                                return "it would cross " + Words(strand.Role) + " before it can climb over it";
                        }
                    }
                }
                if (isClose) { close.Add(i); closeRole.Add(role); }
            }
            // Fixed roads (existing ones nearby) may only be crossed, and squarely enough.
            foreach (var road in fixedRoads)
                for (int i = 0; i + 1 < count; i += 1)
                    for (int j = 0; j + 1 < road.Points.Length; j++)
                    {
                        float distance = Plan.DistanceToSegment(points[i], road.Points[j], road.Points[j + 1], out _);
                        if (distance > halfWidth + road.HalfWidth + 1f) continue;
                        bool crossing = false;
                        for (int k = math.max(0, i - 3); k < math.min(count - 1, i + 3); k++)
                            if (Plan.Intersect(points[k], points[k + 1], road.Points[j], road.Points[j + 1], out _, out _)) crossing = true;
                        if (!crossing) return "it would run along an existing road";
                    }
            foreach (int i in close)
            {
                bool explained = false;
                foreach (var (station, window) in crossingsAt)
                    if (math.abs(stations[i] - station) <= window) { explained = true; break; }
                if (!explained) return "it would run too close to " + Words(closeRole[close.IndexOf(i)]);
            }
            crossings = crossingsAt.Count;
            // Crossings so close together, or so shallow, that a deck over them would run further than the game builds one
            // piece (80 m) with nowhere between for a pillar: the plan's pieces would break the game's limit later.
            if (pillarless.Count > 0)
            {
                pillarless.Sort((x, y) => x.Station.CompareTo(y.Station));
                float from = pillarless[0].Station - pillarless[0].Reach, to = pillarless[0].Station + pillarless[0].Reach;
                foreach (var (station, reachOver) in pillarless)
                {
                    if (station - reachOver > to) { from = station - reachOver; to = station + reachOver; }
                    else to = math.max(to, station + reachOver);
                    if (to - from > Standards.MaximumElevatedPiece - 4f) return "it would cross roads too shallowly or too close together for a pillar between them";
                }
            }
            // A ramp never comes back across or beside itself (a bridge over its own lead is a costly, odd shape). Only a path
            // whose arcs turn more than half a circle in all can come back, so only those are looked at, cell by cell.
            float turning = 0f;
            foreach (var segment in path.Segments) turning += math.abs(segment.Curvature) * segment.Length;
            if (turning > math.PI * 0.9f)
            {
                float clearance = 2f * halfWidth + 2f;
                var cells = new Dictionary<long, List<int>>();
                long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
                for (int i = 0; i < count; i++)
                {
                    int x = (int)math.floor(points[i].x / clearance), y = (int)math.floor(points[i].y / clearance);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            if (cells.TryGetValue(Key(x + dx, y + dy), out var list))
                                foreach (int j in list)
                                    if (stations[i] - stations[j] >= 2f * clearance + 12f && math.distancesq(points[i], points[j]) < clearance * clearance)
                                        return "it would come back across itself";
                    if (!cells.TryGetValue(Key(x, y), out var own)) cells[Key(x, y)] = own = new List<int>();
                    own.Add(i);
                }
            }
            return null;
        }

        private bool Spacing(int host, float station, bool exit, bool loop, float lead, int self = -1, bool highways = false)
        {
            bool system = Site.Kind != SiteKind.Service4;
            var road = Strands[host];
            float piece = Standards.MinimumPiece(road.Width);
            var noses = road.Attachments;
            // A collector road's own ends are noses on it too: it leaves its main line where it starts and joins it where it ends.
            if (road.Role == Role.Collector)
            {
                noses = new List<(float Station, int Node, NodeKind Kind)>(road.Attachments);
                noses.Add((0f, road.StartNode, NodeKind.Diverge));
                noses.Add((road.Path.Length, road.EndNode, NodeKind.Merge));
            }
            foreach (var (other, node, kind) in noses)
            {
                if (node == self) continue;
                float gap = math.abs(other - station);
                if (kind == NodeKind.LaneChange) { if (gap < math.max(Standards.LaneChangeSpacing * 0.5f, lead + piece)) return false; continue; }
                // Two highways joining: room for both leads and a piece between, from any node on the road.
                if (highways) { if (kind != NodeKind.Junction && kind != NodeKind.Terminal && gap < lead + LeadAt(node) + piece) return false; continue; }
                if (kind != NodeKind.Diverge && kind != NodeKind.Merge) continue;
                bool otherExit = kind == NodeKind.Diverge;
                float need;
                if (exit == otherExit) need = road.Role == Role.Direct || road.Role == Role.SemiDirect ? Standards.SpacingOnRamp : Standards.SpacingSame;
                else
                {
                    bool weave = exit ? other < station : other > station;
                    // Between two loops of a cloverleaf the weave is the turning roadway's (WSDOT Exh. 1360-3: 800 ft system, 600 ft service).
                    need = !weave ? Standards.SpacingExitEntry : loop && IsLoopAt(node) ? Standards.SpacingLoops(system) : Standards.SpacingWeave(system);
                    // Between an exit and the entry after it, the main road runs beside both leads: their stretches may not
                    // meet, so a piece can end between them (the game exempts only pieces that share a node).
                    if (!weave) need = math.max(need, lead + LeadAt(node) + piece);
                }
                if (gap < need) return false;
            }
            return true;
        }

        private float LeadAt(int node)
        {
            foreach (var strand in Strands)
            {
                if (strand.StartNode == node && strand.Role != Role.Mainline && strand.Role != Role.Trunk) return strand.LeadStart;
                if (strand.EndNode == node && strand.Role != Role.Mainline && strand.Role != Role.Trunk) return strand.LeadEnd;
            }
            return 0f;
        }

        private bool IsLoopAt(int node)
        {
            foreach (var strand in Strands)
                if ((strand.StartNode == node || strand.EndNode == node) && strand.Role == Role.Loop) return true;
            return false;
        }

        private bool TerminalSpacing(int host, Pose pose)
        {
            float station = pose.Station;
            // Nothing joins the host beside a slip road's lead: the host would break there, and the lead would lie over a piece
            // it shares no node with.
            float piece = Strands[host].Role == Role.Crossroad ? 8f : Standards.MinimumPiece(Strands[host].Width);
            // A junction needs its room on the host both ways (GameShapes): never hard against the host's own ends (a 12 m
            // crossroad piece between a terminal and the open end was refused in game).
            // On a roundabout the junctions sit closer: a ring piece needs only its two junctions' cuts.
            bool ring = Strands[host].Role == Role.Ring, carriage = Strands[host].Role == Role.Crossroad && !Strands[host].TwoWay;
            // A diverging diamond's carriageway: a crossover's cut is bigger than a ring junction's.
            float end = ring ? RingGap : carriage ? RingGap + 10f : TerminalEndGap, gap = ring ? RingGap : carriage ? RingGap + 10f : TerminalGap;
            if (station < end || station > Strands[host].Path.Length - end) return false;
            foreach (var (other, node, _) in Strands[host].Attachments)
            {
                if (math.abs(other - station) < gap) return false;
                if (pose.SlipTo > pose.SlipFrom && other > pose.SlipFrom - piece && other < pose.SlipTo + piece) return false;
                if (SlipZone(node, out float from, out float to) && station > from - piece && station < to + piece) return false;
            }
            return true;
        }

        /// <summary>
        /// Where a slip road at a terminal runs beside its host, in host stations; false for a ramp that meets its host at an
        /// angle. Read from the placed roads, so replayed layouts know it too.
        /// </summary>
        internal bool SlipZone(int nodeId, out float from, out float to)
        {
            from = to = 0f;
            var node = Nodes[nodeId];
            if (node.Kind != NodeKind.Terminal || node.Host < 0) return false;
            float2 road = Plan.Direction(Strands[node.Host].Path.AngleAt(node.HostStation));
            foreach (var strand in Strands)
            {
                bool starts = strand.StartNode == nodeId, ends = strand.EndNode == nodeId;
                if (strand.Id == node.Host || (!starts && !ends)) continue;
                float along = math.dot(Plan.Direction(starts ? strand.Path.StartAngle : strand.Path.EndAngle), road);
                if (math.abs(along) < 0.866f) continue;
                float lead = starts ? strand.LeadStart : strand.LeadEnd;
                bool ahead = (along > 0f) == starts;
                from = ahead ? node.HostStation : node.HostStation - lead;
                to = ahead ? node.HostStation + lead : node.HostStation;
                return true;
            }
            return false;
        }

        public float TerminalGap => math.lerp(45f, 70f, Standards.Size);

        /// <summary>How far a terminal keeps from its host's ends: two junction cuts' worth (GameShapes) and a little more.</summary>
        public const float TerminalEndGap = 40f;

        /// <summary>Junction to junction round a roundabout: a ramp's cut and the crossroad's (GameShapes) with a little to spare.</summary>
        public const float RingGap = 32f;

        /// <summary>A road's role in the player's words, for messages.</summary>
        public static string Words(Role role)
        {
            switch (role)
            {
                case Role.Mainline: case Role.Split: return "the highway";
                case Role.Trunk: return "a road's end";
                case Role.Crossroad: return "the crossroad";
                case Role.Loop: return "a loop";
                default: return "another ramp";
            }
        }

        public static string OneWayPrefab(int lanes) => lanes == 1 ? "Highway Oneway - 1 lane" : "Highway Oneway - " + lanes + " lanes";

        // ── after the layout ──

        /// <summary>Length of the shortest way through the roads from one open end to another (two-way roads both ways), or ∞.</summary>
        public float Travel(int fromNode, int toNode)
        {
            // Sections between consecutive nodes along each strand, as a small directed graph.
            var edges = new List<(int From, int To, float Length)>();
            foreach (var strand in Strands)
            {
                var stops = new List<(float Station, int Node)> { (0f, strand.StartNode) };
                foreach (var attachment in strand.Attachments) stops.Add((attachment.Station, attachment.Node));
                stops.Add((strand.Path.Length, strand.EndNode));
                for (int i = 0; i + 1 < stops.Count; i++)
                {
                    float length = stops[i + 1].Station - stops[i].Station;
                    edges.Add((stops[i].Node, stops[i + 1].Node, length));
                    if (strand.TwoWay) edges.Add((stops[i + 1].Node, stops[i].Node, length));
                }
            }
            var distance = new float[Nodes.Count];
            var done = new bool[Nodes.Count];
            for (int i = 0; i < distance.Length; i++) distance[i] = float.PositiveInfinity;
            distance[fromNode] = 0f;
            for (int round = 0; round < Nodes.Count; round++)
            {
                int best = -1;
                for (int i = 0; i < distance.Length; i++) if (!done[i] && (best < 0 || distance[i] < distance[best])) best = i;
                if (best < 0 || float.IsPositiveInfinity(distance[best])) break;
                if (best == toNode && round > 0) break;
                done[best] = true;
                foreach (var edge in edges)
                    if (edge.From == best && distance[best] + edge.Length < distance[edge.To]) distance[edge.To] = distance[best] + edge.Length;
            }
            return distance[toNode];
        }
    }
}
