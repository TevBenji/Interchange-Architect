// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using System.Linq;
using InterchangeArchitect.Core;
using Unity.Mathematics;

namespace InterchangeArchitect.Tool
{
    /// <summary>
    /// Lanes by hand: the panel shows one road end's lanes at a time with the ways through from it, and the player gives a way
    /// its own number of lanes. The design then splits the road there: the wide road ends and narrower ones carry on side by side.
    /// Choices are kept by each end's place and heading, like picked ends by place, so they last through a re-plan or a bigger
    /// area; the heading tells apart the roads of a junction, which all end at its one node.
    /// </summary>
    public sealed partial class InterchangeToolSystem
    {
        private readonly List<(Arm From, Arm To, int Lanes)> laneChoices = new List<(Arm, Arm, int)>();
        private Arm? laneEnd;

        /// <summary>A road end by its place and the way it heads in.</summary>
        private readonly struct Arm
        {
            public readonly float3 Position, Heading;
            public Arm(OpenEnd end) { Position = end.Position; Heading = end.Direction; }
            public bool Is(OpenEnd end) => SiteSnapshot.Picked(new[] { Position }, end.Position) && math.dot(math.normalizesafe(Heading.xz), math.normalizesafe(end.Direction.xz)) > 0.99f;
        }

        /// <summary>The road end whose lanes are on show in the panel, for the preview's ring; null when none.</summary>
        internal float3? LaneEndShown => State.LaneEnd.Length > 0 ? laneEnd?.Position : null;

        /// <summary>Shows the next (or previous) road end with a choice of lanes.</summary>
        public void StepLaneEnd(int step)
        {
            var ends = Choosable();
            if (ends.Count == 0) return;
            int index = laneEnd.HasValue ? ends.FindIndex(end => laneEnd.Value.Is(end)) : -1;
            laneEnd = new Arm(ends[((math.max(index, 0) + step) % ends.Count + ends.Count) % ends.Count]);
            ShowLanes();
        }

        /// <summary>Gives the way on show at <paramref name="way"/> that many lanes (0: the planner's choice) and plans again.</summary>
        public void SetWayLanes(int way, int lanes)
        {
            if (State.Stage == ToolStage.Building || PlannedSnapshot == null || !laneEnd.HasValue) return;
            var from = Choosable().FirstOrDefault(end => laneEnd.Value.Is(end));
            var ways = from == null ? new List<(OpenEnd To, string Words)>() : Ways(from);
            if (way < 0 || way >= ways.Count) return;
            lanes = math.clamp(lanes, 0, from.LanesIn);
            var to = ways[way].To;
            laneChoices.RemoveAll(choice => choice.From.Is(from) && choice.To.Is(to));
            if (lanes > 0) laneChoices.Add((new Arm(from), new Arm(to), lanes));
            Log($"lanes by hand: {ways[way].Words} from {State.LaneEnd}: {(lanes > 0 ? lanes.ToString() : "the planner's choice")}");
            Replan();
        }

        /// <summary>The player's lanes as the planner takes them: by the ends' indices in this snapshot.</summary>
        private LaneChoice[] Choices(OpenEnd[] ends)
        {
            int Find(Arm arm, bool inbound) => System.Array.FindIndex(ends, end => (inbound ? end.LanesIn : end.LanesOut) > 0 && arm.Is(end));
            return laneChoices.Select(choice => new LaneChoice { From = Find(choice.From, true), To = Find(choice.To, false), Lanes = choice.Lanes })
                .Where(choice => choice.From >= 0 && choice.To >= 0).ToArray();
        }

        /// <summary>The road ends bringing traffic in that have two ways through or more: the ones with lanes to share out.</summary>
        private List<OpenEnd> Choosable() =>
            // Only a design whose ramps take the player's lanes offers them: a service interchange's or a network's ramps don't.
            ShownPlan == null || !ShownPlan.Buildable || !ShownPlan.LanesByHand ? new List<OpenEnd>()
                : (PlannedSnapshot?.Ends ?? new OpenEnd[0]).Where(end => end.LanesIn > 0 && Ways(end).Count >= 2).ToList();

        /// <summary>
        /// The ways through from an end in the design on show, left turns first (they take the left lanes), each in words: "Left to
        /// the north". U-turns aren't offered.
        /// </summary>
        private List<(OpenEnd To, string Words)> Ways(OpenEnd from)
        {
            var ends = PlannedSnapshot.Ends;
            int index = System.Array.IndexOf(ends, from);
            var plan = ShownPlan;
            if (index < 0 || plan == null) return new List<(OpenEnd, string)>();
            float2 middle = Middle(ends);
            bool left = PlannedSnapshot.LeftHandTraffic;
            return plan.Movements.Where(movement => movement.From == index && math.abs(movement.TurnDegrees) < 150f)
                .OrderBy(movement => left ? movement.TurnDegrees : -movement.TurnDegrees)
                .Select(movement => (ends[movement.To], Localization.Text("IA.Msg.Way",
                    Localization.Text(movement.TurnDegrees > 20f ? "IA.Way.Left" : movement.TurnDegrees < -20f ? "IA.Way.Right" : "IA.Way.Straight"),
                    Localization.Text("IA.Dir." + SiteWords.Compass(ends[movement.To].Position.xz - ends[movement.To].Direction.xz * 50f, middle)))))
                .ToList();
        }

        private static float2 Middle(OpenEnd[] ends)
        {
            float2 middle = float2.zero;
            foreach (var end in ends) middle += end.Position.xz;
            return middle / math.max(1, ends.Length);
        }

        /// <summary>The end on show and its ways, into the panel's state; hidden only when no end has a choice of lanes.</summary>
        private void ShowLanes()
        {
            var ends = Choosable();
            var from = laneEnd.HasValue ? ends.FirstOrDefault(end => laneEnd.Value.Is(end)) : null;
            from = from ?? ends.FirstOrDefault();
            laneEnd = from != null ? new Arm(from) : (Arm?)null;
            if (from == null) { State.LaneEnd = ""; State.LaneEndLanes = 0; State.LaneWays = new string[0]; State.WayLanes = new int[0]; Touch(); return; }
            var ways = Ways(from);
            // Back along its road from where it ends: a junction's roads all end at its middle.
            State.LaneEnd = Localization.Text("IA.Lane.From", Localization.Text("IA.Dir." + SiteWords.Compass(from.Position.xz - from.Direction.xz * 50f, Middle(PlannedSnapshot.Ends))));
            State.LaneEndLanes = from.LanesIn;
            State.LaneWays = ways.Select(way => way.Words).ToArray();
            State.WayLanes = ways.Select(way => laneChoices.Where(choice => choice.From.Is(from) && choice.To.Is(way.To)).Select(choice => choice.Lanes).FirstOrDefault()).ToArray();
            Touch();
        }
    }
}
