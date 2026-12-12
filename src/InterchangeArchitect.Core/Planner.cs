// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using InterchangeArchitect.Core.Design;
using Unity.Mathematics;

namespace InterchangeArchitect.Core
{
    /// <summary>What the player cares about most when several designs work (PRD FR-12).</summary>
    public enum Priority { Balanced, TrafficFlow, Looks, Compact, Cheapest, LowProfile, Quiet, FitsTheLand, RoomToGrow, Safety }

    /// <summary>What a piece of road does in the interchange.</summary>
    public enum Role
    {
        /// <summary>A highway carrying straight on through the interchange.</summary>
        Mainline,
        /// <summary>A two-way road's halves running apart into a divided pair.</summary>
        Split,
        /// <summary>A road that ends here, up to where it forks into ramps (or from where its ramps merge).</summary>
        Trunk,
        /// <summary>A ramp turning the way it leaves (an outer connection).</summary>
        Direct,
        /// <summary>A ramp that leaves on the slow side and turns back across the other roads (a flyover).</summary>
        SemiDirect,
        /// <summary>A ramp turning three quarters of a circle.</summary>
        Loop,
        /// <summary>A service ramp between the highway and an at-grade terminal on the crossroad.</summary>
        Diagonal,
        /// <summary>The ordinary road a service interchange joins.</summary>
        Crossroad,
        /// <summary>A collector-distributor road: beside a main line, it takes the ramps' exits and entries off it (Caltrans F-4).</summary>
        Collector,
        /// <summary>An ordinary road joining road ends of a network at grade (junctions where it meets other streets).</summary>
        Street,
        /// <summary>A pedestrian or bike path; over a highway it is a footbridge.</summary>
        Path,
        /// <summary>A train, tram or subway track: joins only its own kind and is grade-separated from everything else.</summary>
        Track,
        /// <summary>A one-way circulating road that every leg of a hub interchange leaves and joins (a multi-level rotary).</summary>
        Ring,
    }

    public enum ObstacleKind { Road, Rail, Building, Water }

    /// <summary>Something in or near the area the interchange must keep clear of: copied from the game like the ends.</summary>
    public sealed class Obstacle
    {
        public ObstacleKind Kind;

        /// <summary>A road's or rail's centreline (with its heights), or a building's or water's outline (closed, heights unused).</summary>
        public float3[] Points = new float3[0];

        /// <summary>Half a road's or rail's width.</summary>
        public float HalfWidth;

        /// <summary>A building people live in: the Quiet priority keeps ramps away from it.</summary>
        public bool Homes;
    }

    /// <summary>Ground heights on a regular grid (rows along z), as the terrain snapshot copies them.</summary>
    public sealed class HeightGrid
    {
        public float2 Origin;
        public float Cell = 8f;
        public int Columns, Rows;
        public float[] Heights = new float[0];

        /// <summary>Bilinear height; points outside take the nearest edge.</summary>
        public float Sample(float2 point)
        {
            if (Columns < 2 || Rows < 2 || Heights.Length < Columns * Rows) return 0f;
            float2 coordinate = math.clamp((point - Origin) / Cell, 0f, new float2(Columns - 1, Rows - 1));
            int column = math.min((int)coordinate.x, Columns - 2), row = math.min((int)coordinate.y, Rows - 2);
            float2 fraction = coordinate - new float2(column, row);
            int index = row * Columns + column;
            return math.lerp(math.lerp(Heights[index], Heights[index + 1], fraction.x),
                math.lerp(Heights[index + Columns], Heights[index + Columns + 1], fraction.x), fraction.y);
        }
    }

    /// <summary>Everything the planner knows about a site, copied from the game; nothing in it touches the game.</summary>
    public sealed class PlanRequest
    {
        /// <summary>The drawn area, corners in order on the ground plane (x, z).</summary>
        public float2[] Boundary = new float2[0];

        public OpenEnd[] Ends = new OpenEnd[0];

        /// <summary>The city drives on the left: the planner mirrors its designs.</summary>
        public bool LeftHandTraffic;

        /// <summary>The ground; flat at the ends' ground height when missing.</summary>
        public HeightGrid Terrain;

        /// <summary>Existing roads, rails, buildings and water near the area, not counting the open ends' own roads.</summary>
        public Obstacle[] Obstacles = new Obstacle[0];

        public Priority Priority;

        /// <summary>0 Compact (city-friendly lengths) … 1 Realistic (full real-world lengths); the middle by default.</summary>
        public float Size = 0.5f;

        /// <summary>Cut and fill so ramps sit on the ground instead of tall bridges where they can (on by default).</summary>
        public bool ShapeGround = true;

        /// <summary>
        /// The player's anarchy switch (off by default): where no design passes every rule, the one breaking the fewest is built
        /// anyway, saying what it breaks (Planner.Lawless); the game's own objections at Build are let through and said too.
        /// </summary>
        public bool Anarchy;

        /// <summary>Breaks exact ties between designs; the same request and seed always give the same plan.</summary>
        public uint Seed;

        /// <summary>
        /// Lanes the player gave a way through by hand: the ramp from one end to another carries that many where the rules allow
        /// (lane balance still wins); every other way gets the rules' own.
        /// </summary>
        public LaneChoice[] LaneChoices = new LaneChoice[0];

        /// <summary>The lanes the player chose from one end to another (indices into <see cref="Ends"/>); 0 when none.</summary>
        internal int ChosenLanes(int from, int to)
        {
            if (LaneChoices == null) return 0;
            foreach (var choice in LaneChoices) if (choice != null && choice.From == from && choice.To == to) return choice.Lanes;
            return 0;
        }

        /// <summary>The design picker: empty plans the best design (Auto); a family's name (as the plan's <see cref="InterchangePlan.Fits"/> list them) plans only that family.</summary>
        public string Family = "";

        /// <summary>A recipe to plan exactly (a saved design, or one changed in the editor); null for none. Wins over <see cref="Family"/>.</summary>
        public Recipe Recipe;

        /// <summary>The saved design <see cref="Recipe"/> came from, for the plan's words; empty for an unsaved one.</summary>
        public string RecipeName = "";

        /// <summary>The player's saved designs, so the plan can say which of them fit here.</summary>
        public SavedDesign[] Saved = new SavedDesign[0];

        /// <summary>What every try of one planning run found for the picker (copies of the request share it).</summary>
        internal Design.Picker.Survey Survey;

        /// <summary>The planner's last try on a tight site: the tightest curves, short tapers and closer nose spacing the rules allow.</summary>
        internal bool Tight;

        /// <summary>Each road that can start further back starts there (<see cref="OpenEnd.Back"/>): its last stretch is rebuilt.</summary>
        internal bool Rebuilt;

        /// <summary>The last resort on four highways meeting (Planner.LeavingOutMore): only designs leaving out three or four turns.</summary>
        internal bool LeaveOutMore;

        /// <summary>The anarchy pass (Planner.Lawless): the search keeps the design breaking the fewest rules when none passes.</summary>
        internal bool BuildBroken;

        /// <summary>One highway read as a city road (Planner.OneAsStreet): a crossroad of one-way pairs is a service site's too.</summary>
        internal bool DividedCrossroad;

        /// <summary>Plans without the smooth pass (Smooth), for comparing before and after.</summary>
        internal bool Rough;

        /// <summary>Which of the best few frames a skewed site is laid out on (0: the best).</summary>
        internal int Frame;

        internal LargeSiteSearch LargeSearch;
        internal bool KeepArterialsTwoWay;

        /// <summary>The same request with nothing picked: Auto.</summary>
        internal PlanRequest Unpicked()
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.Family = "";
            copy.Recipe = null;
            copy.RecipeName = "";
            return copy;
        }

        internal PlanRequest WithTwoWayArterials()
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.KeepArterialsTwoWay = true;
            return copy;
        }

        /// <summary>
        /// The same request with every highway end (or only the ends <paramref name="only"/> lists), and where it could start
        /// instead, read as a city road; null when there is none.
        /// </summary>
        internal PlanRequest WithHighwaysAsStreets(ICollection<int> only = null)
        {
            if (Ends == null || !System.Array.Exists(Ends, end => Modes.Of(end) == LegClass.Highway)) return null;
            OpenEnd Street(OpenEnd end)
            {
                if (end == null || Modes.Of(end) != LegClass.Highway) return end;
                var copy = end.Copy();
                copy.Highway = false;
                copy.Class = LegClass.Arterial;
                copy.Back = Street(end.Back);
                return copy;
            }
            var request = (PlanRequest)MemberwiseClone();
            request.Ends = new OpenEnd[Ends.Length];
            for (int index = 0; index < Ends.Length; index++) request.Ends[index] = only == null || only.Contains(index) ? Street(Ends[index]) : Ends[index];
            return request;
        }

        internal PlanRequest WithLargeSearch(LargeSiteSearch search)
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.LargeSearch = search;
            return copy;
        }

        /// <summary>The same request laid out on another of its best frames.</summary>
        internal PlanRequest OnFrame(int frame)
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.Frame = frame;
            return copy;
        }

        /// <summary>The same request with every road that can start further back starting there; null when none can.</summary>
        internal PlanRequest Back(bool highwaysOnly = false)
        {
            // The two halves of a divided road rebuilt from places too far apart along it no longer pair (his north pair: the
            // 6-lane half from 152 m back, the 4-lane one from 266 m, "no partner" for both): such a pair keeps its own ends.
            var kept = new System.Collections.Generic.HashSet<OpenEnd>();
            if (Ends != null)
                for (int a = 0; a < Ends.Length; a++)
                    for (int b = 0; b < Ends.Length; b++)
                        if (a != b && Site.Halves(Ends[a], Ends[b]) && (Ends[a].Back != null || Ends[b].Back != null)
                            && !Site.Halves(Ends[a].Back ?? Ends[a], Ends[b].Back ?? Ends[b]))
                        { kept.Add(Ends[a]); kept.Add(Ends[b]); }
            // A level end whose stretch further out climbs over the game's merge grade: carrying the road on from the rebuilt
            // start, the game would merge the two edges and refuse them (GameRules.SteepMerge), so that road keeps its level end.
            // SteepMerge models a merge refusal for a highway end (and for a city end whose prefab is a highway read as a road),
            // so a street's rebuilt start may climb freely. Only hold the end back when the game could not free the merge by
            // making the first piece longer (up to the longest piece the game builds): MergeFreePiece is 205 m minus the road
            // left beyond the rebuilt start (or the whole 205 m when that edge is unknown), so a rebuilt start whose merge room
            // exceeds the longest piece the game builds cannot pass. The exact boundary (MergeFreePiece == LongestEdge) is left
            // rebuildable only when a first stretch of exactly that length falls out and the road left beyond it is exactly 5 m.
            bool Steeper(OpenEnd end) => end?.Back != null && (end.Highway || (end.Prefab ?? "").StartsWith("Highway", System.StringComparison.OrdinalIgnoreCase)) && !GameRules.SteepMerge(end) && GameRules.SteepMerge(end.Back)
                && GameRules.MergeFreePiece(end.Back) > GameRules.LongestEdge;
            // A divided road's halves are planned as a pair: holding one back moves it away from the other, so both keep their ends.
            if (Ends != null)
                for (int a = 0; a < Ends.Length; a++)
                    for (int b = 0; b < Ends.Length; b++)
                        if (a != b && Site.Halves(Ends[a], Ends[b]) && (Steeper(Ends[a]) || Steeper(Ends[b])))
                        { kept.Add(Ends[a]); kept.Add(Ends[b]); }
            bool Rebuild(OpenEnd end) => end?.Back != null && !kept.Contains(end) && !Steeper(end) && (!highwaysOnly || Modes.Of(end) == LegClass.Highway);
            if (Ends == null || !System.Array.Exists(Ends, Rebuild)) return null;
            bool Moves(OpenEnd end) => end?.Back != null && !kept.Contains(end) && !Steeper(end);
            if (highwaysOnly && !System.Array.Exists(Ends, end => Moves(end) && !Rebuild(end))) return null;
            var copy = (PlanRequest)MemberwiseClone();
            copy.Ends = System.Array.ConvertAll(Ends, end => Rebuild(end) ? end.Back : end);
            copy.Rebuilt = true;
            return copy;
        }

        /// <summary>The same request inside another area.</summary>
        internal PlanRequest WithBoundary(float2[] boundary)
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.Boundary = boundary;
            return copy;
        }

        /// <summary>The same request at another Size (and tightness).</summary>
        internal PlanRequest At(float size, bool tight)
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.Size = size;
            copy.Tight = tight;
            return copy;
        }
    }

    /// <summary>The lanes the player gave the way from one open end to another.</summary>
    public sealed class LaneChoice
    {
        /// <summary>The end traffic arrives at and the end it leaves by, as indices into the request's ends.</summary>
        public int From, To;

        public int Lanes;
    }

    /// <summary>Junction: an at-grade crossing or T of streets or paths, every road through it breaking there.</summary>
    public enum JointKind { OpenEnd, Diverge, Merge, Fork, Join, Terminal, LaneChange, Joint, Junction }

    /// <summary>
    /// What a piece is built as: on the ground; a bridge (both ends forced elevated); in a cutting (the planned ground is lowered
    /// for it, and the game lays it on that ground, or builds its own lowered piece where it runs into a tunnel's portal); in a
    /// tunnel (both ends deep under the ground, which stays as it is).
    /// </summary>
    public enum Structure { Ground, Bridge, Cutting, Tunnel }

    /// <summary>A node of the plan: where pieces meet. Pieces meeting here carry its exact position, so the game merges them.</summary>
    public sealed class PlanJoint
    {
        public float3 Position;
        public JointKind Kind;

        /// <summary>Height over the planned ground.</summary>
        public float Elevation;

        /// <summary>The open end this joint is (index into the request's ends), or −1.</summary>
        public int End = -1;

        /// <summary>The game's node there (packed), for open ends; 0 for a new node.</summary>
        public long Node;
    }

    /// <summary>One piece of road to build: a cubic curve of one prefab, its ends at their own elevations.</summary>
    public sealed class PlannedPiece
    {
        public string Prefab = "";
        public float3 Start, StartControl, EndControl, End;

        /// <summary>Height over the ground the game holds each end at; 0 lays it on the ground.</summary>
        public float StartElevation, EndElevation;

        /// <summary>An existing node an end joins (packed as in <see cref="OpenEnd.Node"/>); 0 for a new one.</summary>
        public long StartNode, EndNode;

        public Role Role;

        /// <summary>Lanes the way traffic runs; a two-way piece's lanes both ways together.</summary>
        public int Lanes = 1;

        public bool TwoWay;

        /// <summary>A bridge: both ends at least the game's 8 m over the planned ground.</summary>
        public bool Elevated;

        /// <summary>Which of the plan's roads this piece belongs to; pieces of one road share it, start to end in order.</summary>
        public int Strand;

        /// <summary>The joints at each end (indices into <see cref="InterchangePlan.Joints"/>).</summary>
        public int StartJoint, EndJoint;

        public float Length;

        /// <summary>Kerb to kerb (an elevated deck is 1 m wider).</summary>
        public float Width;

        /// <summary>
        /// The piece carries straight on from an open end with the end's own prefab, so the game merges it into the old edge
        /// and deletes that edge (GAME-FACTS 9): removing it later must split the merged edge back at the old node.
        /// </summary>
        public bool MergesWithEnd;

        /// <summary>What the piece carries: a highway's ramps are Highway; streets, paths and tracks their ends' class.</summary>
        public LegClass Class = LegClass.Highway;

        /// <summary>
        /// How it is built: Ground, Bridge (as <see cref="Elevated"/>), Cutting, Tunnel. A tunnel piece's end elevations are
        /// negative (its depth under the ground); a cutting's are 0 over the lowered ground.
        /// </summary>
        public Structure Structure;
    }

    /// <summary>An open end the plan leaves as it is, and why.</summary>
    public sealed class UnconnectedEnd
    {
        public int End;
        public string Reason = "";
    }

    /// <summary>The ground the build shapes: a target height per texel, NaN where it stays as it is.</summary>
    public sealed class GroundRaster
    {
        public float2 Origin;
        public float Cell;
        public int Columns, Rows;
        public float[] Target = new float[0];
    }

    public sealed class InterchangePlan
    {
        /// <summary>What the player should know; failures land here too, never as exceptions.</summary>
        public readonly List<string> Messages = new List<string>();

        /// <summary>The open ends in plain words for the panel, e.g. "8 open ends: two highways crossing at 72°" (every plan has one).</summary>
        public string SiteLine = "";

        /// <summary>Open ends the plan doesn't join, each with the reason (also in <see cref="Messages"/>).</summary>
        public readonly List<UnconnectedEnd> Unconnected = new List<UnconnectedEnd>();

        /// <summary>
        /// Movements the planner chose not to serve, one plain line each with why ("Left out: path to highway. People can't
        /// walk on highways; the path crosses on a footbridge instead."), for the panel to show.
        /// </summary>
        public readonly List<string> LeftOut = new List<string>();

        public readonly List<Movement> Movements = new List<Movement>();
        public readonly List<PlannedPiece> Pieces = new List<PlannedPiece>();
        public readonly List<PlanJoint> Joints = new List<PlanJoint>();
        public string SummaryLine = "";
        public double Milliseconds;

        /// <summary>The nearest named type, e.g. "Trumpet B" or "Parclo A4".</summary>
        public string Label = "";

        /// <summary>One line of plain English: why this design.</summary>
        public string Reason = "";

        /// <summary>What the design is made of, in words, e.g. "one loop and two sweeping flyovers, 3 levels".</summary>
        public string Description = "";

        /// <summary>The design's parts: stable text, for comparing plans.</summary>
        public string DesignKey = "";

        /// <summary>Lower is better; comparable between designs of one request.</summary>
        public float Score;

        /// <summary>The measured terms behind the score (deck area in m², earthwork in m³, ...).</summary>
        public readonly Dictionary<string, float> Metrics = new Dictionary<string, float>();

        public GroundRaster Ground;
        public float Cut, Fill;

        /// <summary>Designs enumerated for the site, and how many passed the rules.</summary>
        public int DesignsTried, DesignsPassed;

        /// <summary>The next-best designs, best first, each a whole plan (for Next design).</summary>
        public readonly List<InterchangePlan> Alternatives = new List<InterchangePlan>();

        /// <summary>The design picker's list: every named family, then the saved designs, each with whether it fits here and why not.</summary>
        public readonly List<DesignFit> Fits = new List<DesignFit>();

        /// <summary>The picked design can't be built here: why, in plain words (empty otherwise).</summary>
        public string PickFailed = "";

        /// <summary>Families to try instead: ones that fit when the pick doesn't, or a roomier one when it would look cramped.</summary>
        public readonly List<string> Others = new List<string>();

        /// <summary>The picked design would look cramped here: why and what to do (empty when it looks fine, and under Auto).</summary>
        public string Cramped = "";

        /// <summary>The design as a recipe, to save or change; null for a network.</summary>
        public Recipe Recipe;

        /// <summary>The recipe's turns in words for this site, e.g. "From the west to the north", one per <see cref="Recipe.Turns"/>.</summary>
        public readonly List<string> RecipeTurns = new List<string>();

        public bool Buildable => Pieces.Count > 0;

        /// <summary>The design's ramps take the lanes the player gives a way through by hand (<see cref="PlanRequest.LaneChoices"/>).</summary>
        public bool LanesByHand;

        /// <summary>The Size the plan was made at: below the one asked for when the area was too tight for it (−1: not planned).</summary>
        public float Size = -1f;

        /// <summary>Made with a tight site's closer ramp spacing and shorter tapers.</summary>
        public bool Tight;

        /// <summary>
        /// Made with the roads that could start further back starting there (<see cref="OpenEnd.Back"/>): the build takes up their
        /// last stretches inside the area and the interchange rebuilds them.
        /// </summary>
        public bool Rebuilt;

        /// <summary>Streets that no grade-separated design fits, meeting at a plain junction instead (its messages say why).</summary>
        internal bool AtGrade;

        /// <summary>How many different frames the site's search found (1 when it is on a clean frame already).</summary>
        internal int Frames = 1;

        /// <summary>
        /// Which of these ends the plan builds from their <see cref="OpenEnd.Back"/>, by index: a rebuilt plan's pieces reach that
        /// point. Only those roads' last stretches are taken up; an end the plan leaves unconnected keeps its road.
        /// </summary>
        public bool[] RebuildsEnds(OpenEnd[] ends)
        {
            var rebuilt = new bool[ends?.Length ?? 0];
            if (!Rebuilt) return rebuilt;
            for (int index = 0; index < rebuilt.Length; index++)
            {
                var back = ends[index].Back;
                if (back == null) continue;
                foreach (var piece in Pieces)
                    if (math.distance(piece.Start.xz, back.Position.xz) < 1f || math.distance(piece.End.xz, back.Position.xz) < 1f) { rebuilt[index] = true; break; }
            }
            return rebuilt;
        }
    }

    /// <summary>One allowance for the entire large-site request, including rebuilt ends, alternative frames and sizes.</summary>
    internal sealed class LargeSiteSearch
    {
        internal sealed class BudgetExhaustedException : System.Exception { }

        // Calibrated on 50-end mixed and highway sites. Batching 64 pose pairs or road samples into a unit
        // lets long alignments and dense level solves use more of the same request-wide allowance.
        internal const int BlockSize = 64;
        internal const int DefaultWorkLimit = 4_250_000;
        public readonly CancellationToken Cancellation;
        internal int Remaining { get; private set; }
        public InterchangePlan Best;

        public LargeSiteSearch(CancellationToken cancellation, int allowance = DefaultWorkLimit)
        {
            Cancellation = cancellation;
            Remaining = allowance;
        }

        public void Spend(long work = 1)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (work > Remaining) throw new BudgetExhaustedException();
            Remaining -= (int)work;
        }

        public void Remember(InterchangePlan plan, PlanRequest request = null)
        {
            if (plan == null || !plan.Buildable || !Better(plan, Best)) return;
            if (request != null)
            {
                plan.SiteLine = Design.SiteLine.Describe(request);
                plan.SummaryLine = Search.Summary(Planner.Count(request.Ends.Length, "open end"), plan);
                plan.Size = request.Size;
                plan.Tight = request.Tight;
                plan.Rebuilt = request.Rebuilt;
            }
            Best = plan;
        }

        internal static bool Better(InterchangePlan candidate, InterchangePlan current)
        {
            if (current == null || !current.Buildable) return true;
            if (candidate.Unconnected.Count != current.Unconnected.Count) return candidate.Unconnected.Count < current.Unconnected.Count;
            if (candidate.Movements.Count != current.Movements.Count) return candidate.Movements.Count > current.Movements.Count;
            return Planner.Shortfall(candidate) < Planner.Shortfall(current);
        }
    }

    /// <summary>Designs the interchange for a site. Pure and deterministic: the same request always gives the same plan.</summary>
    public static class Planner
    {
        public static InterchangePlan Plan(PlanRequest request, CancellationToken cancel)
        {
            // Twenty separate open ends enter the best-effort network search. Smaller sites keep their full design search.
            if ((request?.Ends?.Length ?? 0) < 20)
            {
                var plan = PlanSite(request, cancel);
                // A wide arterial can feed a grade-separated fan or remain the street at a service interchange.
                // If dividing it leaves ends behind, retain the original street topology as a candidate.
                if (Site.HasWideApproaches(request) && (!plan.Buildable || plan.Unconnected.Count > 0) &&
                    System.Array.Exists(request.Ends, end => end != null && !Site.Invisible(end) && Modes.IsStreet(Modes.Of(end))))
                    plan = Keep(plan, PlanSite(request.WithTwoWayArterials(), cancel), Site.WideRoadCount(request) > 6);
                if (!plan.Buildable) plan = AsStreets(request, plan, cancel);
                if (!plan.Buildable) plan = OneAsStreet(request, plan, cancel);
                if (!plan.Buildable) plan = LeavingOutMore(request, plan, cancel);
                if (!plan.Buildable && request.Anarchy) plan = Lawless(request, plan, cancel);
                return plan;
            }
            return PlanLarge(request, new LargeSiteSearch(cancel));
        }

        /// <summary>
        /// Four highways meeting where no design serves every turn and no city-road design fits either (AsStreets): the tight tries
        /// once more, each allowed to leave out three or four turns (only those: Search), so the through roads and the turns that
        /// fit are built rather than nothing. The plan names the turns it leaves out.
        /// </summary>
        private static InterchangePlan LeavingOutMore(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            if (request?.Ends == null || request.Ends.Length == 0 || Design.Picker.Picking(request) || System.Array.Exists(request.Ends, end => end?.AtJunction == true))
                return plan;
            var site = new Site(request, considerArterials: true);
            site.ReadLegs();
            if (site.Kind != SiteKind.System4) return plan;
            var clock = Stopwatch.StartNew();
            var tight = request.At(0f, true);
            tight.LeaveOutMore = true;
            var more = Tight(PlanAt(tight, cancel), request.Size);
            var back = tight.Back();
            if (back != null) more = Keep(more, Tight(PlanAt(back, cancel), request.Size));
            if (!more.Buildable) return plan;
            // This pass records nothing for the design picker (Search): its partial designs are no family's. The picker shows the
            // full search's list, with each family's own reason it doesn't fit.
            more.Fits.AddRange(plan.Fits);
            more.Milliseconds = plan.Milliseconds + clock.Elapsed.TotalMilliseconds;
            return more;
        }

        /// <summary>
        /// Anarchy (the player's switch): nothing passes every rule, so the tries are made once more (as drawn, rebuilt, then
        /// tight), each keeping the design that breaks the fewest (Search.Lawless), which says what it breaks. A site where no design
        /// takes shape at all still says how much room it needs: there is nothing to build.
        /// </summary>
        private static InterchangePlan Lawless(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            if (request?.Ends == null || request.Ends.Length == 0 || System.Array.Exists(request.Ends, end => end?.AtJunction == true)) return plan;
            var clock = Stopwatch.StartNew();
            var loose = request.At(request.Size, request.Tight);
            loose.BuildBroken = true;
            var built = PlanSite(loose, cancel);
            if (!built.Buildable) return plan;
            // The anarchy line first, before the tight try's note.
            var shown = new List<InterchangePlan> { built };
            shown.AddRange(built.Alternatives);
            foreach (var each in shown)
            {
                int at = each.Messages.FindIndex(message => message.StartsWith(Design.Search.AnarchyLine, System.StringComparison.Ordinal));
                if (at > 0) { string line = each.Messages[at]; each.Messages.RemoveAt(at); each.Messages.Insert(0, line); }
            }
            built.SiteLine = plan.SiteLine;
            built.Milliseconds = plan.Milliseconds + clock.Elapsed.TotalMilliseconds;
            return built;
        }

        /// <summary>Said first on a plan made with the highways read as city roads.</summary>
        internal const string StreetsLine = "A highway interchange has no room here, so this is a city-road design: the highways meet as city roads, with junctions for the turns.";

        /// <summary>
        /// No highway design fits (his 15.9 ha cross of three 28 m highways and a pair): the street designs with the highways read
        /// as arterials. Only a grade-separated street design is kept, and only then, so a site any design fitted plans as before.
        /// </summary>
        private static InterchangePlan AsStreets(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            var streets = request?.WithHighwaysAsStreets();
            if (streets == null || !StreetSite(streets)) return plan;
            var street = Plan(streets, cancel);
            string family = Design.Picker.FamilyOf(street.Label);
            if (!street.Buildable || street.AtGrade || (family != StreetDesigns.FlyoverName && family != StreetDesigns.UnderpassName && family != StreetDesigns.RoundaboutName))
            {
                // When a city-road flyover was closer than a full highway interchange, say how much room it needs instead of
                // quoting only the highway figures.
                string closer = StreetDesigns.Short(streets);
                if (closer != null)
                    for (int i = 0; i < plan.Messages.Count; i++)
                        if (plan.Messages[i].StartsWith("Too small: needs about ", System.StringComparison.Ordinal))
                        {
                            string highway = plan.Messages[i].Substring("Too small: needs ".Length).TrimEnd('.');
                            plan.Messages[i] = "Too small: needs about " + closer + " for a city-road flyover (a highway interchange needs " + highway + ").";
                            break;
                        }
                return plan;
            }
            return Adopt(plan, street, StreetsLine);
        }

        /// <summary>Said first on a plan made with one highway read as a city road.</summary>
        internal const string OneStreetLine = "A highway interchange has no room here, so one highway meets the other as a city road, with junctions for its turns.";

        /// <summary>
        /// Two highways crossing where no highway design and no city-road design fits (four one-way pairs on 10 ha): one highway
        /// carries on and the other is read as a city road it crosses, a diamond's junctions on that road serving every turn
        /// (Grammar.BuildService). The quieter highway is tried as the city road first; the first that joins everything is kept.
        /// A design picked in the picker is looked for here too (as AsStreets), since the plan's list marks these designs as fitting.
        /// </summary>
        private static InterchangePlan OneAsStreet(PlanRequest request, InterchangePlan plan, CancellationToken cancel)
        {
            if (request?.Ends == null || request.Ends.Length == 0 || System.Array.Exists(request.Ends, end => end?.AtJunction == true))
                return plan;
            var site = new Site(request, considerArterials: true);
            site.ReadLegs();
            if (site.Kind != SiteKind.System4) return plan;
            // Fewer lanes, then narrower, then ending nearer the middle: the busier, longer highway carries on whichever way round
            // the site is drawn.
            (int, float, float) Quieter(int axis)
            {
                int lanes = 0;
                float width = 0f, reach = float.MaxValue;
                foreach (var leg in new[] { site.Legs[axis], site.Legs[axis + 2] })
                {
                    lanes += leg.In.Lanes + leg.Out.Lanes;
                    width += leg.In.Width + leg.Out.Width;
                    reach = math.min(reach, math.distance(leg.Realigned ? leg.OpenMouth : leg.Mouth, site.Centre));
                }
                return (lanes, width, reach);
            }
            InterchangePlan refusedPick = null;
            foreach (int first in Quieter(1).CompareTo(Quieter(0)) < 0 ? new[] { 1, 0 } : new[] { 0, 1 })
            {
                var ends = new HashSet<int>();
                foreach (var leg in new[] { site.Legs[first], site.Legs[first + 2] })
                    foreach (var carriage in new[] { leg.In, leg.Out })
                        if (carriage.End >= 0) ends.Add(carriage.End);
                var service = request.WithHighwaysAsStreets(ends);
                service.DividedCrossroad = true;
                // Only a design joining every end with every turn: anything less is the last resort's (LeavingOutMore).
                var each = PlanSite(service, cancel);
                if (Shortfall(each) == 0 && !each.AtGrade) return Adopt(plan, each, OneStreetLine);
                if (refusedPick != null || !Design.Picker.Picking(request)) continue;
                // A pick for another kind of site is settled on the first try, before the tight tries find what fits here: Auto's
                // list says what does.
                if (!each.Fits.Exists(fit => fit.Fits))
                {
                    var auto = PlanSite(service.Unpicked(), cancel);
                    each.Fits.Clear();
                    each.Fits.AddRange(auto.Fits);
                }
                if (each.Fits.Exists(fit => fit.Fits)) refusedPick = each;
            }
            // A pick that builds neither way: the city-road designs that fit join the picker's list and the families to try, and a
            // pick made for this kind of site (a service design picked on two highways crossing) gives its own reason, not that it
            // is for another kind of site.
            if (refusedPick != null)
            {
                Merge(plan.Fits, refusedPick.Fits);
                if (plan.Others.Count == 0)
                    foreach (var fit in Design.Picker.Others(request, plan.Fits))
                        if (plan.Others.Count < 3) plan.Others.Add(fit.Name);
                var pick = refusedPick.Fits.Find(fit => request.Recipe != null ? fit.Saved && fit.Name == request.RecipeName : !fit.Saved && fit.Name == request.Family);
                if (pick != null && pick.Applies)
                {
                    plan.PickFailed = refusedPick.PickFailed;
                    plan.SummaryLine = refusedPick.SummaryLine;
                    plan.Messages.Clear();
                    plan.Messages.AddRange(refusedPick.Messages);
                }
            }
            return plan;
        }

        /// <summary>A plan made with highways read as city roads, said so first, keeping the highway families' reasons for the picker.</summary>
        private static InterchangePlan Adopt(InterchangePlan plan, InterchangePlan street, string line)
        {
            street.SiteLine = plan.SiteLine;
            street.Milliseconds += plan.Milliseconds;
            street.Messages.Insert(0, line);
            foreach (var alternative in street.Alternatives) alternative.Messages.Insert(0, line);
            // The picker keeps the highway families' own reasons (read as streets they would only say they need highways).
            var fits = new List<DesignFit>(plan.Fits);
            Merge(fits, street.Fits);
            street.Fits.Clear();
            street.Fits.AddRange(fits);
            return street;
        }

        /// <summary>A city-road plan's design list into a highway one's: each family once, the city-road reason where it applies.</summary>
        private static void Merge(List<DesignFit> into, List<DesignFit> from)
        {
            foreach (var fit in from)
            {
                int at = into.FindIndex(each => each.Name == fit.Name);
                if (at < 0) into.Add(fit); else if (fit.Applies) into[at] = fit;
            }
        }

        /// <summary>Streets crossing or meeting that a street design can take, as the ends are or started further back.</summary>
        private static bool StreetSite(PlanRequest request)
        {
            foreach (var each in new[] { request, request.Back() })
            {
                if (each == null) continue;
                var site = new Site(each, considerArterials: true);
                site.ReadLegs();
                if (site.Kind == SiteKind.Street3 || site.Kind == SiteKind.Street4) return true;
            }
            return false;
        }

        internal static InterchangePlan PlanLarge(PlanRequest request, LargeSiteSearch search)
        {
            var cancel = search.Cancellation;
            var limited = request.WithLargeSearch(search);
            var clock = Stopwatch.StartNew();
            try
            {
                var plan = PlanSite(limited, cancel);
                cancel.ThrowIfCancellationRequested();
                var best = search.Best != null && LargeSiteSearch.Better(search.Best, plan) ? search.Best : plan;
                if (best != plan)
                {
                    best.Milliseconds = plan.Milliseconds;
                    best.Fits.AddRange(plan.Fits);
                }
                return best;
            }
            catch (LargeSiteSearch.BudgetExhaustedException)
            {
                cancel.ThrowIfCancellationRequested();
                var plan = search.Best ?? new InterchangePlan { SiteLine = Count(request.Ends.Length, "open end"), SummaryLine = "No design passed within the search budget." };
                if (search.Best == null)
                    for (int end = 0; end < request.Ends.Length; end++)
                        plan.Unconnected.Add(new UnconnectedEnd { End = end, Reason = "no connection passed the checks before the search ended" });
                plan.Messages.Add("Planning reached the search budget for this many road ends. Draw a smaller area to try the remaining connections.");
                Design.Picker.Finish(limited, plan);
                plan.Milliseconds = clock.Elapsed.TotalMilliseconds;
                return plan;
            }
        }

        private static InterchangePlan PlanSite(PlanRequest request, CancellationToken cancel)
        {
            var clock = Stopwatch.StartNew();
            Design.Picker.Start(request);
            // A junction being replaced: its roads all end on its one node, so they start only from where they could.
            if (request?.Ends != null && System.Array.Exists(request.Ends, end => end != null && end.AtJunction))
            {
                if (System.Array.Exists(request.Ends, end => end != null && end.AtJunction && end.Back == null))
                {
                    var refused = new InterchangePlan { SiteLine = Design.SiteLine.Describe(request), SummaryLine = "The junction can't be rebuilt." };
                    refused.Messages.Add("One of the roads at this junction can't be taken up (a building, zoning, a stop or another road along it), so the junction can't become an interchange.");
                    return refused;
                }
                var junctionRequest = request;
                request = request.Back();
                // A junction is rebuilt from where its arms can be taken up: any arm still on the junction's own node (held back by
                // a grade, or a paired half) leaves the site unplannable, so say so rather than plan a garbled
                // site from that node.
                bool armStuck = request == null;
                if (!armStuck)
                    for (int index = 0; index < junctionRequest.Ends.Length; index++)
                    {
                        OpenEnd arm = junctionRequest.Ends[index];
                        if (arm == null || !arm.AtJunction || arm.Back == null) continue;
                        if (ReferenceEquals(request.Ends[index], arm)) { armStuck = true; break; }
                    }
                if (armStuck)
                {
                    var keptEnds = new InterchangePlan { SiteLine = Design.SiteLine.Describe(junctionRequest), SummaryLine = "The junction can't be rebuilt." };
                    keptEnds.Messages.Add("One of the roads at this junction can't be taken up level with where they meet, so the junction can't become an interchange.");
                    return keptEnds;
                }
            }
            var plan = PlanAt(request, cancel);
            // No room as the roads are: first with their last stretches inside the area rebuilt (a proper interchange at the
            // Size asked), then at the Compact lengths with the tightest curves, tapers and nose spacing the rules allow (and a
            // turn left out where its ramp still can't fit), as they are and rebuilt. Each kept only when it joins more.
            if (request != null && request.Ends != null && request.Ends.Length > 0 && Shortfall(plan) > 0)
            {
                var back = request.Back();
                var rebuilt = back != null ? PlanAt(back, cancel) : null;
                if (rebuilt != null) plan = Keep(plan, rebuilt);
                // Multiple approach fans need room for broad curves between diverges. Try the intermediate spacing before compact tapers.
                bool wideFans = request.Size >= 0.5f && Design.Site.WideRoadCount(request) > 6;
                if (wideFans)
                    foreach (float scale in new[] { 0.5f, 0.6f, 0.4f })
                    {
                        if (plan.Buildable && plan.Unconnected.Count == 0) break;
                        plan = Keep(plan, PlanAt(request.At(request.Size * scale, false), cancel), true);
                    }
                if (Shortfall(plan) > 0) plan = Keep(plan, Tight(PlanAt(request.At(0f, true), cancel), request.Size), wideFans);
                if (Shortfall(plan) > 0 && back != null) plan = Keep(plan, Tight(PlanAt(back.At(0f, true), cancel), request.Size), wideFans);
                // Moving street ends back with the highways can leave their junction out of reach. Keep the streets
                // at the player's ends while the highways use their longer approaches.
                if (plan.Unconnected.Count > 0 && !System.Array.Exists(request.Ends, end => end?.AtJunction == true))
                {
                    var highways = request.Back(highwaysOnly: true);
                    if (highways != null) plan = Keep(plan, Tight(PlanAt(highways.At(0f, true), cancel), request.Size), wideFans);
                }
                // A broad fan can run out of merge space at either extreme. Keep the same ends and try intermediate ramp lengths.
                if (!wideFans && Shortfall(plan) > 0 && request.Size >= 0.5f && Design.Site.HasWideApproaches(request))
                    plan = Keep(plan, PlanAt(request.At(request.Size * 0.5f, false), cancel));
                // Nothing fits even rebuilt: say why, measured to where the roads could start.
                if (!plan.Buildable && rebuilt != null) plan = rebuilt;
            }
            Design.Picker.Finish(request, plan);
            plan.Milliseconds = clock.Elapsed.TotalMilliseconds;
            return plan;
        }

        private static InterchangePlan Keep(InterchangePlan best, InterchangePlan other, bool preferConnected = false)
        {
            if (preferConnected && best.Buildable && other.Buildable)
            {
                if (best.Unconnected.Count != other.Unconnected.Count) return other.Unconnected.Count < best.Unconnected.Count ? other : best;
                if (best.Movements.Count != other.Movements.Count) return other.Movements.Count > best.Movements.Count ? other : best;
            }
            return Shortfall(other) < Shortfall(best) ? other : best;
        }

        private static InterchangePlan Tight(InterchangePlan plan, float size)
        {
            if (!plan.Buildable || plan.AtGrade) return plan;
            string tight = string.Format(CultureInfo.InvariantCulture,
                "The area is tight for Size {0:0.0} here, so this design uses Compact lengths with the shortest ramps and tightest curves the rules allow. Draw a bigger area for a roomier one.", size);
            plan.Messages.Insert(0, tight);
            foreach (var alternative in plan.Alternatives) alternative.Messages.Insert(0, tight);
            return plan;
        }

        /// <summary>How far a plan falls short of joining every end at one interchange: 0 when it does.</summary>
        internal static int Shortfall(InterchangePlan plan)
        {
            if (!plan.Buildable) return 1000;
            bool ring = plan.DesignKey.StartsWith("Hub", System.StringComparison.Ordinal) && plan.Label.Contains("otary");
            // Highways that cross with no interchange between them serve nobody who wants to change highway.
            bool none = plan.Metrics.TryGetValue("interchange", out float joined) && joined == 0f && plan.Messages.Exists(m => m.StartsWith("The highways cross without", System.StringComparison.Ordinal));
            // A ring for highway traffic is the last resort: it weighs more than a few ways left out.
            int missing = plan.Metrics.TryGetValue("unserved movements", out float movements) ? (int)movements : plan.LeftOut.Count;
            return 10 * plan.Unconnected.Count + (ring ? 50 : 0) + (none ? 100 : 0) + 2 * missing;
        }

        /// <summary>
        /// The plan on the site's best frame, and while it still falls short, on the next best: a few centimetres' difference in
        /// the ends, or a bigger area, can reorder frames that score alike, and the plan must not turn on that.
        /// </summary>
        private static InterchangePlan PlanAt(PlanRequest request, CancellationToken cancel)
        {
            var plan = PlanOnFrame(request, cancel);
            for (int frame = 1; frame < plan.Frames && frame < Design.Site.MostTries && Shortfall(plan) > 0; frame++)
            {
                cancel.ThrowIfCancellationRequested();
                plan = Keep(plan, PlanOnFrame(request.OnFrame(frame), cancel));
            }
            return plan;
        }

        private static InterchangePlan PlanOnFrame(PlanRequest request, CancellationToken cancel)
        {
            var plan = new InterchangePlan();
            if (request != null) { plan.Size = request.Size; plan.Tight = request.Tight; plan.Rebuilt = request.Rebuilt; }
            var ends = request?.Ends ?? new OpenEnd[0];
            cancel.ThrowIfCancellationRequested();
            plan.SiteLine = Design.SiteLine.Describe(request);
            if (ends.Length == 0)
            {
                plan.SummaryLine = "No open road ends in the area.";
                plan.Messages.Add("Draw the area over the open ends of the roads to join.");
            }
            else
            {
                plan.Movements.AddRange(Core.Movements.Between(ends));
                Search.Run(request, plan, cancel);
            }
            request?.LargeSearch?.Remember(plan);
            foreach (var alternative in plan.Alternatives) { alternative.Size = plan.Size; alternative.Tight = plan.Tight; alternative.Rebuilt = plan.Rebuilt; }
            return plan;
        }

        internal static string Count(int count, string thing) =>
            string.Format(CultureInfo.InvariantCulture, "{0} {1}{2}", count, thing, count == 1 ? "" : thing.EndsWith("s") ? "es" : "s");
    }
}
