// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using Unity.Mathematics;

namespace InterchangeArchitect.Core.Design
{
    internal enum Family { Motor, Walk, Rail }

    /// <summary>
    /// What each class of open end is, which classes may join, and the limits their roads keep.
    /// Path values are the game's, measured for Footbridge Builder (its docs/GAME-FACTS.md, 5–6 November 2026): Pavement Path
    /// 3 m wide, steepest 0.20, a raised piece at most 40 m (36 m used), a deck 6.2–6.3 m over a road, 3 m over a path.
    /// Track values are placeholders until the game side measures them (docs/GAME-FACTS.md, "Tracks"): flatter, wider
    /// curves and more clearance than roads, as real railways need.
    /// </summary>
    internal static class Modes
    {
        public static LegClass Of(OpenEnd end)
        {
            if (end == null) return LegClass.Unknown;
            if (end.Class != LegClass.Unknown) return end.Class;
            string name = (end.Prefab ?? "").ToLowerInvariant();
            bool road = name.Contains("road") || name.Contains("street") || name.Contains("avenue") || name.Contains("highway");
            if (name.Contains("subway")) return LegClass.Subway;
            if (name.Contains("tram") && !road) return LegClass.Tram;
            if ((name.Contains("train") || name.Contains("rail")) && !road) return LegClass.Train;
            bool lanes = end.LanesIn + end.LanesOut > 0;
            if (!lanes && (name.Contains("bicycle") || name.Contains("bike") || name.Contains("cycle"))) return LegClass.BikePath;
            if (!lanes && (name.Contains("path") || name.Contains("pedestrian") || name.Contains("pavement") || name.Contains("walk"))) return LegClass.Path;
            if (end.Highway) return LegClass.Highway;
            if (name.Contains("bus")) return LegClass.BusRoad;
            if (name.Contains("bicycle") || name.Contains("bike")) return LegClass.BikeRoad;
            return end.LanesIn + end.LanesOut >= 4 || end.Width >= 24f ? LegClass.Arterial : LegClass.Local;
        }

        public static Family FamilyOf(LegClass kind)
        {
            switch (kind)
            {
                case LegClass.Path: case LegClass.BikePath: return Family.Walk;
                case LegClass.Train: case LegClass.Tram: case LegClass.Subway: return Family.Rail;
                default: return Family.Motor;
            }
        }

        public static bool IsStreet(LegClass kind) => FamilyOf(kind) == Family.Motor && kind != LegClass.Highway;

        /// <summary>
        /// How much a link between two classes costs on top of its length, or NaN when they never join: streets join streets,
        /// paths join paths (a bike path a path, at a price), tracks only their own kind; highways are the interchange's.
        /// </summary>
        public static float JoinCost(LegClass a, LegClass b)
        {
            if (a == b) return 0f;
            if (IsStreet(a) && IsStreet(b)) return 40f;
            if (FamilyOf(a) == Family.Walk && FamilyOf(b) == Family.Walk) return 40f;
            return float.NaN;
        }

        /// <summary>The role a link of this class plays.</summary>
        public static Role RoleOf(LegClass kind) =>
            kind == LegClass.Highway ? Role.Mainline : FamilyOf(kind) == Family.Walk ? Role.Path : FamilyOf(kind) == Family.Rail ? Role.Track : Role.Street;

        /// <summary>Roads of these roles meet at grade where they cross (a junction or a crossing of a path), not on a bridge.</summary>
        public static bool MeetAtGrade(Role a, Role b) => AtGrade(a) && AtGrade(b);

        private static bool AtGrade(Role role) => role == Role.Street || role == Role.Crossroad || role == Role.Path;

        public static float DesignRadius(LegClass kind, Standards standards)
        {
            switch (kind)
            {
                case LegClass.Train: return 300f;
                case LegClass.Subway: return 160f;
                case LegClass.Tram: return 40f;
                case LegClass.Path: case LegClass.BikePath: return 15f;
                case LegClass.Highway: return standards.MainlineRadius;
                default: return standards.CrossroadRadius;
            }
        }

        public static float LeastRadius(LegClass kind)
        {
            switch (kind)
            {
                case LegClass.Train: return 150f;
                case LegClass.Subway: return 80f;
                case LegClass.Tram: return 25f;
                case LegClass.Path: case LegClass.BikePath: return 6f;
                case LegClass.Highway: return Standards.MinimumRadius(Role.Mainline) * 0.5f;
                default: return Standards.MinimumRadius(Role.Crossroad);
            }
        }

        /// <summary>The grade a road of this class is planned at.</summary>
        public static float DesignGrade(LegClass kind, Standards standards)
        {
            switch (kind)
            {
                case LegClass.Train: return 0.03f;
                case LegClass.Subway: return 0.04f;
                case LegClass.Tram: return 0.07f;
                case LegClass.Path: case LegClass.BikePath: return 0.12f;
                case LegClass.Highway: return standards.Grade(Role.Mainline);
                default: return standards.Grade(Role.Crossroad);
            }
        }

        /// <summary>The steepest a piece of this class may be built (the rule check's limit).</summary>
        public static float SteepestGrade(LegClass kind)
        {
            switch (kind)
            {
                case LegClass.Train: return 0.04f;
                case LegClass.Subway: return 0.05f;
                case LegClass.Tram: return 0.09f;
                // 0.95 of the path's 0.20, as Footbridge Builder builds them.
                case LegClass.Path: case LegClass.BikePath: return 0.19f;
                default: return Standards.SteepestGrade;
            }
        }

        public static float DefaultWidth(LegClass kind, int lanes)
        {
            switch (kind)
            {
                case LegClass.Path: case LegClass.BikePath: return 3f;
                case LegClass.Train: case LegClass.Subway: return 8f;
                case LegClass.Tram: return 6f;
                default: return 8f + 4f * math.max(0, lanes - 2);
            }
        }

        /// <summary>The longest raised piece the game builds of this class.</summary>
        public static float LongestRaisedPiece(LegClass kind) => FamilyOf(kind) == Family.Walk ? 36f : Standards.MaximumElevatedPiece;

        /// <summary>The highest a piece of this class may be built over the ground: paths ±20 m, roads and tracks ±50 m (GAME-FACTS 1, 10).</summary>
        public static float HighestElevation(LegClass kind) => FamilyOf(kind) == Family.Walk ? 20f : Standards.HighestElevation;

        /// <summary>
        /// Deck to deck over a crossing, by what goes over what: 8 m between roads (GAME-FACTS 2); a path 6.8 m over a road
        /// (the game's least 6.3 m and half a metre) and 3 m over a path; a road 5.5 m over a path (its 1.75 m underside and
        /// the path's 2 m top, with a margin); 9 m over a track and 8.5 m for a track over anything (placeholders).
        /// </summary>
        public static float Gap(LegClass over, LegClass under)
        {
            Family top = FamilyOf(over), bottom = FamilyOf(under);
            if (bottom == Family.Rail) return 9f;
            if (top == Family.Rail) return 8.5f;
            if (top == Family.Walk) return bottom == Family.Walk ? 3f : 6.8f;
            if (bottom == Family.Walk) return 5.5f;
            return Standards.CrossingGap;
        }
    }
}
