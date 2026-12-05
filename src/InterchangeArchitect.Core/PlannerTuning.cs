// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// Modified for this build: the panel's tuning sliders set the planner's numbers through here, so they take effect on the
// next plan without a rebuild or a restart.
namespace InterchangeArchitect.Core
{
    /// <summary>
    /// The planner's tunable numbers, as the panel sets them. A key set here wins over
    /// <c>InterchangeArchitect.tuning.txt</c>; clearing them puts the file and the built-in defaults back in charge.
    /// </summary>
    public static class PlannerTuning
    {
        // The keys the planner asks for (Design.Standards, Design.Rules, Design.Search, Design.Site).
        public const string SplitDegrees = "splitsplitdegrees";
        public const string DepartureDegrees = "departuredegrees";
        public const string JointBand = "sharedjointband";
        public const string CrossingDegrees = "minimumcrossingdegrees";
        public const string MostBend = "mostbend";
        public const string GradeBoost = "gradeboost";
        public const string IgnoreRules = "ignorerules";
        public const string PillarMargin = "pillarmargin";
        public const string BudgetSeconds = "budgetseconds";

        /// <summary>Sets one planner number from the panel.</summary>
        public static void Set(string key, float value) => Design.Tuning.Override(key, value);

        /// <summary>Forgets every panel number.</summary>
        public static void Clear() => Design.Tuning.ClearOverrides();

        /// <summary>The number the planner would use now: a panel value, else the file, else the built-in default.</summary>
        public static float Get(string key, float fallback) => Design.Tuning.Get(key, fallback);

        /// <summary>
        /// The reload button in the panel: drop every panel value and read InterchangeArchitect.tuning.txt again, so a file
        /// edited outside the game takes effect at once.
        /// </summary>
        public static void Reload()
        {
            Design.Tuning.ClearOverrides();
            Design.Tuning.ForceRefresh();
        }
    }
}
