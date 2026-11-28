// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// The clearance and pillar approach first came from section2change's HeightRange.cs and PillarPlanner.cs (since measured
// again in game, GAME-FACTS 2 and 5, which agree):
// MIT License, Copyright (c) 2026 Ifliz (zilianli). Permission is hereby granted, free of charge, to any person obtaining a
// copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction,
// including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
// of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
// The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
// Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED.
// Modified by TevBenji, 2026-11: the values are re-measured in game; only the idea of named height limits is kept.
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// Every number the planner designs with, and where it comes from. Lengths that differ between a city-friendly and a
    /// real-world interchange take the player's Size (0 Compact … 1 Realistic): Realistic is the manual's value, Compact is a
    /// guess to tune in game (real lengths are long for a city game, PRD 7.2).
    /// </summary>
    internal sealed class Standards
    {
        // ── The game: measured in game on 27 November 2026 (docs/GAME-FACTS.md, runs 20261127-202632 to -204405) ──

        /// <summary>Pieces with both ends under this height over the ground follow the terrain, forced flags or not (GAME-FACTS 3).</summary>
        public const float RaisedHeight = 4f;

        /// <summary>
        /// Deck to deck where two roads cross: 7.5 m is the least the game keeps exactly over a highway, 8.0 m over a street
        /// (GAME-FACTS 2); below it the game re-shapes, refuses or joins the crossing. 8 m everywhere.
        /// </summary>
        public const float CrossingGap = 8f;

        /// <summary>Two roads this close in height where they touch are joined at grade by the game, with no error (GAME-FACTS 2).</summary>
        public const float JoinBand = 3.5f;

        /// <summary>Forced pieces (what the build sends) are bridges from 2 m up; under 1 m the game lays them on the ground (GAME-FACTS 4).</summary>
        public const float ElevatedFrom = 2f;

        /// <summary>The game cuts an elevated piece every 80 m and a ground one every 200 m (m_ElevatedLength, m_EdgeLengthRange).</summary>
        public const float MaximumElevatedPiece = 80f, MaximumGroundPiece = 200f;

        /// <summary>
        /// A piece's height is a straight line between its pinned ends (GAME-FACTS 3): pieces break where the profile bends by
        /// more than this, so the built deck stays within it of the plan.
        /// </summary>
        public const float HeightTolerance = 0.1f;

        /// <summary>The steepest slope every highway allows (m_MaxSlopeSteepness 0.2, GAME-FACTS 1).</summary>
        public const float GameGrade = 0.2f;

        /// <summary>The steepest the planner goes where the land leaves no choice: 90% of the game's limit, as the test runner's sites.</summary>
        public const float SteepestGrade = 0.18f;

        /// <summary>
        /// The highest a vanilla road may be built over the ground: PlaceableNetData's elevation range is −50..50 m for every
        /// vanilla road and ±100 m for Road Builder roads (GAME-FACTS 1). The ramps are vanilla one-way highways, so 50 m.
        /// The tallest pillar the game stands under a deck was not measured.
        /// </summary>
        public const float HighestElevation = 50f;

        /// <summary>
        /// The most road levels one design may stack at its busiest point: no fixed design maximum (TevBenji, 28 November),
        /// only the game's own: one level on the ground and one every crossing gap (8 m plus the 0.4 m planning margin) up
        /// to <see cref="HighestElevation"/>, so 6. Fewer still score better (Term.Levels); Low profile keeps to 3.
        /// </summary>
        public const int MostLevels = 1 + (int)(HighestElevation / (CrossingGap + 0.4f));

        public static int MostLevelsFor(Priority priority) => priority == Priority.LowProfile ? 3 : MostLevels;

        /// <summary>A pillar's centre must be at least half the lower road's width + 2 m from its middle (8 m from a 12 m road; 7.5 m refused).</summary>
        public static float PillarClear(float lowerHalfWidth) => lowerHalfWidth + 2.5f;

        /// <summary>
        /// Split and merge angles (GAME-FACTS 6): straight branches need 12° between them (10° InvalidShape); a branch that
        /// curves away at about 200 m radius builds from a 3° departure; never 0°. Ramps here leave at 5° on a 200 m arc.
        /// </summary>
        public const float StraightSplitDegrees = 12f, DepartureDegrees = 5f, LeadRadius = 200f;

        /// <summary>One-way highway width by lanes: 8 / 12 / 16 / 20 / 24 m for 1–5 (GAME-FACTS 1); an elevated deck is 1 m wider.</summary>
        public static float OneWayWidth(int lanes) => 4f * math.max(1, lanes) + 4f;

        /// <summary>
        /// A node's offset along a highway: max(2, base) + width / 2 (6 / 8 / 10 / 12 / 14 m, GAME-FACTS 1); a piece needs both
        /// ends' offsets plus 0.2 m (Footbridge Builder lesson: shorter pieces squash). Streets have no offset.
        /// </summary>
        public static float MinimumPiece(float width) => 2f * (2f + width * 0.5f) + 0.2f;

        /// <summary>
        /// The median car's speed on a curve (GAME-FACTS 7, Car06): v = 169.4 / (69.4 / R + 2.09) m/s, up to the ramp lane's
        /// 160 km/h, which it reaches from about R 40–50 m.
        /// </summary>
        public static float SpeedKph(float radius) => math.min(160f, 3.6f * 169.4f / (69.4f / math.max(1f, radius) + 2.09f));

        /// <summary>
        /// The game's build price per 8 m of one-way highway (GAME-FACTS 1): ground 8 per lane; elevated 60 / 84 / 108 / 132 /
        /// 156 plus 26 / 34 / 42 / 50 / 58 for every 10 m of height. Upkeep per 8 m: ground 1.2 per lane, elevated 9 / 12.6 /
        /// 16.2 / 19.8 / 23.4.
        /// </summary>
        public static float PricePer8(int lanes, bool elevated, float height)
        {
            lanes = math.clamp(lanes, 1, 5);
            if (!elevated) return 8f * lanes;
            return 60f + 24f * (lanes - 1) + math.round(math.max(0f, height) / 10f) * (26f + 8f * (lanes - 1));
        }

        public static float UpkeepPer8(int lanes, bool elevated) => elevated ? 9f + 3.6f * (math.clamp(lanes, 1, 5) - 1) : 1.2f * math.clamp(lanes, 1, 5);

        // ── Engineering (reference/research/data/interchange-catalogue.md) ──

        /// <summary>Least angle two roads may cross at: a shallower crossing needs a span longer than the 80 m the game builds in one piece. Guess (shallow crossings weren't measured).</summary>
        public const float MinimumCrossingDegrees = 22f;

        /// <summary>A road crossing a bank no steeper than 1 in 2 (common practice; guess until tuned).</summary>
        public const float BankGrade = 0.5f;

        /// <summary>Fill under a road beyond this becomes a bridge instead of an embankment. Guess.</summary>
        public const float FillLimit = 6f;

        /// <summary>Extra width either side of a graded corridor (Stepped Streets' road shoulders).</summary>
        public const float Shoulder = 1.5f;

        /// <summary>Distance between the centres of a divided highway's carriageways: their widths plus a 12 m median, as the runner's test sites.</summary>
        public static float CarriagewayGap(float width) => width + 12f;

        public readonly float Size;

        public Standards(float size) { Size = math.saturate(size); }

        private float Scale(float compact, float realistic) => math.lerp(compact, realistic, Size);

        /// <summary>Loop radius: Caltrans HDM 504.3(8) normally 46–61 m, avoid under 37 m (Compact uses that floor).</summary>
        public float LoopRadius => Scale(37f, 60f);

        /// <summary>Direct and semi-direct connectors: RAA 80 km/h → 250 m [likely]; Caltrans asks at least 259 m. Compact a guess.</summary>
        public float ConnectorRadius => Scale(80f, 250f);

        /// <summary>Service ramps to a terminal: RAA 60 km/h → 125 m [likely]. Compact a guess.</summary>
        public float ServiceRampRadius => Scale(45f, 120f);

        /// <summary>The through road's bends. Guess on both ends, to tune against OpenStreetMap (FR-25).</summary>
        public float MainlineRadius => Scale(300f, 700f);

        /// <summary>A crossroad's bends. Guess.</summary>
        public float CrossroadRadius => Scale(40f, 120f);

        /// <summary>An exit runs beside the main line this far before it turns away: CD 122 Table 3.32, 170 m 1-lane exit taper.</summary>
        public float ExitLead => Scale(55f, 170f);

        /// <summary>An entry joins over this length: CD 122 Table 3.21, 205 m rural motorway entry taper.</summary>
        public float EntryLead => Scale(70f, 205f);

        /// <summary>The two branches of a fork run apart this far before they turn. Guess.</summary>
        public float ForkLead => Scale(40f, 90f);

        /// <summary>Straight approach to an at-grade terminal: Caltrans L-6 asks 150 ft (46 m) of tangent before the terminal.</summary>
        public float TerminalLead => Scale(18f, 45f);

        /// <summary>Exit to exit or entry to entry, nose to nose: WSDOT Exh. 1360-3 (the AASHTO figure), 1,000 ft.</summary>
        public float SpacingSame => Scale(80f, 305f);

        /// <summary>Exit then entry: 500 ft (same figure).</summary>
        public float SpacingExitEntry => Scale(30f, 150f);

        /// <summary>
        /// Branch to branch along a ramp (a ramp that splits again, a fan's spine): its traffic is slow and already sorted, so
        /// about 0.8 of the main line's exit-to-exit spacing (guess, after WSDOT's shorter C-D road figure).
        /// </summary>
        public float SpacingOnRamp => Scale(60f, 240f);

        /// <summary>Entry then exit, a weave: 2,000 ft system, 1,600 ft service (same figure).</summary>
        public float SpacingWeave(bool system) => Scale(100f, system ? 610f : 490f);

        /// <summary>Between the two loops of a cloverleaf (entry then exit): WSDOT Exh. 1360-3 turning roadways, 800 ft system, 600 ft service.</summary>
        public float SpacingLoops(bool system) => Scale(60f, system ? 244f : 183f);

        /// <summary>A lane is dropped or added over this length, one lane at a time. Guess.</summary>
        public float LaneChangeSpacing => Scale(60f, 200f);

        /// <summary>How close a terminal may come to the highway: tight diamond terminals; spread ones sit further out. Guess.</summary>
        public float TightTerminal => Scale(45f, 90f);

        public float SpreadExtra => Scale(50f, 120f);

        /// <summary>
        /// Steepest grade by kind of road. Realistic: Caltrans 504.4(3) freeway connectors 6%, 504.2(5) ramps 8%, SD DOT loops
        /// 5–7%; the main line 4% is a guess. Compact allows 10% everywhere (game roads take 20%; guess to tune).
        /// </summary>
        public float Grade(Role role)
        {
            switch (role)
            {
                case Role.Mainline: case Role.Split: case Role.Trunk: return Scale(0.06f, 0.04f);
                case Role.Direct: case Role.SemiDirect: case Role.Collector: return Scale(0.10f, 0.06f);
                case Role.Loop: return Scale(0.10f, 0.07f);
                default: return Scale(0.10f, 0.08f);
            }
        }

        /// <summary>The design radius of a road by its role.</summary>
        public float Radius(Role role)
        {
            switch (role)
            {
                case Role.Loop: return LoopRadius;
                case Role.Direct: case Role.SemiDirect: case Role.Collector: return ConnectorRadius;
                case Role.Diagonal: return ServiceRampRadius;
                case Role.Crossroad: case Role.Street: case Role.Ring: return CrossroadRadius;
                case Role.Path: return Modes.DesignRadius(LegClass.Path, this);
                case Role.Track: return Modes.DesignRadius(LegClass.Train, this);
                default: return MainlineRadius;
            }
        }

        /// <summary>The tightest radius a rule accepts for a role: the Compact value, whatever the Size.</summary>
        public static float MinimumRadius(Role role) => new Standards(0f).Radius(role) * 0.999f;
    }
}
