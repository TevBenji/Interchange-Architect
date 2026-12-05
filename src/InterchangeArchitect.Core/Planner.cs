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

        /// <summary>Plans without the smooth pass (Smooth), for comparing before and after.</summary>
        internal bool Rough;

        /// <summary>Which of the best few frames a skewed site is laid out on (0: the best).</summary>
        internal int Frame;

        internal LargeSiteSearch LargeSearch;
        internal bool KeepArterialsTwoWay;

        internal PlanRequest WithTwoWayArterials()
        {
            var copy = (PlanRequest)MemberwiseClone();
            copy.KeepArterialsTwoWay = true;
            return copy;
        }

        /// <summary>The same request with every highway end (and where it could start instead) read as a city road; null when there is none.</summary>
        internal PlanRequest WithHighwaysAsStreets()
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
            request.Ends = System.Array.ConvertAll(Ends, Street);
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
            bool Steeper(OpenEnd end) => end?.Back != null && !GameRules.SteepMerge(end) && GameRules.SteepMerge(end.Back);
            bool Rebuild(OpenEnd end) => end?.Back != null && !kept.Contains(end) && !Steeper(end) && (!highwaysOnly || Modes.Of(end) == LegClass.Highway);
            if (Ends == null || !System.Array.Exists(Ends, Rebuild)) return null;
            if (highwaysOnly && !System.Array.Exists(Ends, end => end?.Back != null && !Rebuild(end))) return null;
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
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int passes = 1;
                PassSeconds.Clear();
                // Only the outermost plan owns the clock: a nested plan (the highways read as streets) must not reset it.
                if (PlanDepth++ == 0) SincePlanStart.Restart();
                var plan = PlanSite(request, cancel);
                // A pick names one family: the fallbacks plan other families (widened arterials, the highways read as
                // streets), so on a pick they only cost time, and their messages are dropped with the plan they belong to.
                if (!Design.Picker.Picking(request))
                {
                    // A wide arterial can feed a grade-separated fan or remain the street at a service interchange.
                    // If dividing it leaves ends behind, retain the original street topology as a candidate.
                    if (!OverBudget() && Site.HasWideApproaches(request) && (!plan.Buildable || plan.Unconnected.Count > 0) &&
                        System.Array.Exists(request.Ends, end => end != null && !Site.Invisible(end) && Modes.IsStreet(Modes.Of(end))))
                    {
                        passes++;
                        plan = Keep(plan, PlanSite(request.WithTwoWayArterials(), cancel), Site.WideRoadCount(request) > 6);
                    }
                    if (!plan.Buildable && !OverBudget()) { passes++; plan = AsStreets(request, plan, cancel); }
                }
                var stops = new List<string>();
                for (int i = 0; i < PassSeconds.Count && i < 12; i++) stops.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0}", PassSeconds[i]));
                plan.Messages.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Timing: plan {0:0.0} s in {1} PlanSite pass(es), {2} attempt(s) [{3}] s",
                    clock.Elapsed.TotalSeconds, passes, PassSeconds.Count, string.Join(" + ", stops)));
                if (OverBudget())
                    plan.Messages.Add("Timing: stopped at the time budget (budgetseconds) before the full search: raise it, or draw a smaller area, for a complete answer.");
                PlanDepth--;
                return plan;
            }
            PlanDepth--;
            return PlanLarge(request, new LargeSiteSearch(cancel));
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
            street.SiteLine = plan.SiteLine;
            street.Milliseconds += plan.Milliseconds;
            street.Messages.Insert(0, StreetsLine);
            foreach (var alternative in street.Alternatives) alternative.Messages.Insert(0, StreetsLine);
            // The picker keeps the highway families' own reasons (read as streets they would only say they need highways).
            var fits = new List<DesignFit>(plan.Fits);
            foreach (var fit in street.Fits)
            {
                int at = fits.FindIndex(each => each.Name == fit.Name);
                if (at < 0) fits.Add(fit); else if (fit.Applies) fits[at] = fit;
            }
            street.Fits.Clear();
            street.Fits.AddRange(fits);
            return street;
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
            if (request?.Ends != null && System.Array.Exists(request.Ends, end => end.AtJunction))
            {
                if (System.Array.Exists(request.Ends, end => end.AtJunction && end.Back == null))
                {
                    var refused = new InterchangePlan { SiteLine = Design.SiteLine.Describe(request), SummaryLine = "The junction can't be rebuilt." };
                    refused.Messages.Add("One of the roads at this junction can't be taken up (a building, zoning, a stop or another road along it), so the junction can't become an interchange.");
                    return refused;
                }
                request = request.Back();
            }
            var plan = PlanAt(request, cancel);
            // No room as the roads are: first with their last stretches inside the area rebuilt (a proper interchange at the
            // Size asked), then at the Compact lengths with the tightest curves, tapers and nose spacing the rules allow (and a
            // turn left out where its ramp still can't fit), as they are and rebuilt. Each kept only when it joins more.
            if (request != null && request.Ends != null && request.Ends.Length > 0 && Shortfall(plan) > 0)
            {
                var back = request.Back();
                // A pick is answered from the family it names: rebuilding the ends replans the same family on a site the
                // picker will not show, which doubles the wait to report the same refusal.
                var rebuilt = back != null && !Design.Picker.Picking(request) ? PlanAt(back, cancel) : null;
                if (rebuilt != null) plan = Keep(plan, rebuilt);
                // A pick is answered from the one design family it names: the sweeps below only replan other lengths and
                // sizes of a family the pick will not show, so on a pick they just make a failure slower to report.
                if (!Design.Picker.Picking(request) && !OverBudget() && Tuning.Get("sizescans", 1f) >= 0.5f)
                {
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
                }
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
            var watch = Stopwatch.StartNew();
            var plan = PlanOnFrame(request, cancel);
            // A pick answers from the family it names: shifting the ends along it only replans the same family, so one
            // frame is enough (the frames exist to fit more of a family, which the picker isn't asking for).
            int frames = Design.Picker.Picking(request) ? 1 : math.min(plan.Frames, Design.Site.MostTries);
            for (int frame = 1; frame < frames && Shortfall(plan) > 0 && !OverBudget(); frame++)
            {
                cancel.ThrowIfCancellationRequested();
                plan = Keep(plan, PlanOnFrame(request.OnFrame(frame), cancel));
            }
            // Every full attempt on this site, for the log: which of them the time goes to.
            PassSeconds.Add(watch.Elapsed.TotalSeconds);
            return plan;
        }

        /// <summary>Each full attempt's seconds this plan, in order (see <see cref="Plan"/>).</summary>
        internal static readonly List<double> PassSeconds = new List<double>();

        /// <summary>Counts from the start of a plan, so a run can stop starting new attempts once its budget is spent.</summary>
        private static readonly Stopwatch SincePlanStart = Stopwatch.StartNew();
        private static int PlanDepth;

        /// <summary>Whether the plan's time budget ("budgetseconds", 0: no limit) is spent: no new attempt is started then.</summary>
        internal static bool OverBudget()
        {
            float budget = Tuning.Get("budgetseconds", 0f);
            return budget > 0f && SincePlanStart.Elapsed.TotalSeconds >= budget;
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
