// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using Colossal.Json;
using Colossal.Localization;
using Game.Input;
using Game.Modding;
using Game.Settings;

namespace InterchangeArchitect.Settings
{
    /// <summary>Saved settings and the Options page. Property names are save format: name them once and keep them.</summary>
    [FileLocation("ModsSettings/InterchangeArchitect/InterchangeArchitect")]
    [SettingsUIKeyboardAction(ToggleToolAction, ActionType.Button)]
    [SettingsUIShowGroupName(HelpGroup)]
    public sealed class InterchangeSettings : ModSetting
    {
        public const string ToggleToolAction = "ToggleInterchangeTool";
        public const string BugReportAddress = "https://github.com/TevBenji/Interchange-Architect/issues/new";
        // TODO: this mod's own Discord thread. While it is empty, the Discord buttons stay hidden here and in the panel.
        public const string DiscordAddress = "https://discord.com/channels/263634513861541888/1577506235677417512";

        private const string Section = "Main";
        private const string ToolGroup = "Tool";
        private const string HelpGroup = "Help";

        public InterchangeSettings(IMod mod) : base(mod)
        {
            SetDefaults();
        }

        // Ctrl+Shift+J: J is free in the game's own key map (I opens info views), and Stepped Streets has Ctrl+Shift+S and
        // Footbridge Builder Ctrl+Shift+F.
        [SettingsUIKeyboardBinding(BindingKeyboard.J, ToggleToolAction, ctrl: true, shift: true)]
        [SettingsUISection(Section, ToolGroup)]
        public ProxyBinding ToggleToolBinding { get; set; }

        // The panel's top-left corner as a fraction of the screen, so a new resolution can't lose it; below 0 is its usual
        // place. Set from the panel, so not on the Options page.
        [SettingsUIHidden] public float PanelX { get; set; }
        [SettingsUIHidden] public float PanelY { get; set; }
        [SettingsUIHidden] public bool PanelCollapsed { get; set; }

        // What the planner favours, how long its ramps run and whether it reshapes the ground: set from the panel, where the
        // plan they change is on show, so not on the Options page.
        [SettingsUIHidden] public Core.Priority Priority { get; set; }

        /// <summary>0 Compact … 1 Realistic.</summary>
        [SettingsUIHidden] public float Size { get; set; }

        [SettingsUIHidden] public bool ShapeGround { get; set; }

        // The planner's tunable numbers, set from the panel's Tuning block. Each is pushed into the core planner as an
        // override, so a slider takes effect on the next plan: no rebuild, no restart, and the file stays for anything the
        // panel doesn't show.
        /// <summary>Interface language: "zh" or "en". Saved with the other panel settings, set by the panel button.</summary>
        [SettingsUIHidden] public string Language { get; set; }

        // The language a fresh install starts in. The private build define IA_ZH_DEFAULT (our own copy, Chinese first); the
        // submitted source is built without it and starts in English, the language of the rest of the mod.
#if IA_ZH_DEFAULT
        private const string DefaultLanguage = "zh";
#else
        private const string DefaultLanguage = "en";
#endif
        [SettingsUIHidden] public float SplitDegrees { get; set; }
        [SettingsUIHidden] public float DepartureDegrees { get; set; }
        [SettingsUIHidden] public float JointBand { get; set; }
        [SettingsUIHidden] public float GradeBoost { get; set; }
        [SettingsUIHidden] public int IgnoreRules { get; set; }

        /// <summary>
        /// The reload button: forget the panel values, read the tuning file again and take its numbers into the settings, so
        /// the sliders show what the planner will use and a file edited outside the game takes effect at once.
        /// </summary>
        public void PullTuning()
        {
            Core.PlannerTuning.Reload();
            SplitDegrees = Core.PlannerTuning.Get(Core.PlannerTuning.SplitDegrees, SplitDegrees);
            DepartureDegrees = Core.PlannerTuning.Get(Core.PlannerTuning.DepartureDegrees, DepartureDegrees);
            JointBand = Core.PlannerTuning.Get(Core.PlannerTuning.JointBand, JointBand);
            GradeBoost = Core.PlannerTuning.Get(Core.PlannerTuning.GradeBoost, GradeBoost);
            IgnoreRules = (int)System.Math.Round(Core.PlannerTuning.Get(Core.PlannerTuning.IgnoreRules, IgnoreRules));
            PushTuning();
        }

        /// <summary>Hands every panel tuning value to the core planner (it wins over the tuning file).</summary>
        public void PushTuning()
        {
            Core.PlannerTuning.Set(Core.PlannerTuning.SplitDegrees, SplitDegrees);
            Core.PlannerTuning.Set(Core.PlannerTuning.DepartureDegrees, DepartureDegrees);
            Core.PlannerTuning.Set(Core.PlannerTuning.JointBand, JointBand);
            Core.PlannerTuning.Set(Core.PlannerTuning.GradeBoost, GradeBoost);
            Core.PlannerTuning.Set(Core.PlannerTuning.IgnoreRules, IgnoreRules);
        }

        /// <summary>The settings a plan depends on, as one string: a plan made under another one is stale.</summary>
        public string PlanSignature() => Priority + "|" + Size.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + ShapeGround
            + "|" + SplitDegrees.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + DepartureDegrees.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + JointBand.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + GradeBoost.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + IgnoreRules;

        [Exclude]
        [SettingsUIButton]
        [SettingsUISection(Section, HelpGroup)]
        public bool ReportBug { set => UnityEngine.Application.OpenURL(BugReportAddress); }

        [Exclude]
        [SettingsUIButton]
        [SettingsUISection(Section, HelpGroup)]
        [SettingsUIHideByCondition(typeof(InterchangeSettings), nameof(NoDiscordAddress))]
        public bool Discord { set => UnityEngine.Application.OpenURL(DiscordAddress); }

        public bool NoDiscordAddress() => DiscordAddress.Length == 0;

        public override void SetDefaults()
        {
            PanelX = PanelY = -1f;
            PanelCollapsed = false;
            Priority = Core.Priority.Balanced;
            Size = 0.5f;
            ShapeGround = true;
            // The values this build was tuned with: the same defaults as InterchangeArchitect.tuning.txt.
            Language = DefaultLanguage;
            SplitDegrees = 15f;
            DepartureDegrees = 16f;
            JointBand = 7.5f;
            GradeBoost = 1.2f;
            IgnoreRules = 1;
        }

        /// <summary>
        /// English labels for the Options page. The game builds its label ids from type and property names, so without these
        /// the page shows the raw ids.
        /// </summary>
        public MemorySource Labels()
        {
            var labels = new Dictionary<string, string>
            {
                [GetSettingsLocaleID()] = "Interchange Architect",
                [GetOptionTabLocaleID(Section)] = "Interchange Architect",
                [GetOptionGroupLocaleID(ToolGroup)] = "Tool",
                [GetOptionGroupLocaleID(HelpGroup)] = "Help",
                [GetBindingMapLocaleID()] = "Interchange Architect",
                [GetBindingKeyLocaleID(ToggleToolAction)] = "Open Interchange Architect",
            };
            void Label(string property, string label, string description)
            {
                labels[GetOptionLabelLocaleID(property)] = label;
                labels[GetOptionDescLocaleID(property)] = description;
            }

            Label(nameof(ToggleToolBinding), "Open Interchange Architect", "Opens or closes the Interchange Architect tool.");
            Label(nameof(ReportBug), "Report a bug", "Opens a new issue on GitHub. Add a screenshot and your InterchangeArchitect.log.");
            Label(nameof(Discord), "Discord", "Questions, ideas and news.");
            return new MemorySource(labels);
        }
    }
}
