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

        /// <summary>
        /// Builds the closest design even where it breaks the rules or the game objects, then says what to fix (on by default since
        /// 1.2.1). A new name for 1.2.0's off-by-default "Anarchy", so every saved settings file starts with it on.
        /// </summary>
        [SettingsUIHidden] public bool AnarchyOn { get; set; }

        /// <summary>The settings a plan depends on, as one string: a plan made under another one is stale.</summary>
        public string PlanSignature() => Priority + "|" + Size.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + ShapeGround + "|" + AnarchyOn;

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
            AnarchyOn = true;
        }

        /// <summary>
        /// The Options page labels for one locale: the game builds its label ids from type and property names, so without these
        /// the page shows the raw ids. Values come from the localization tables, so the page follows the game's language.
        /// </summary>
        public MemorySource Labels(string locale)
        {
            Dictionary<string, string> words = Localization.WordsFor(locale);
            string W(string id) => words.TryGetValue(id, out string value) ? value : id;
            var labels = new Dictionary<string, string>
            {
                [GetSettingsLocaleID()] = W("IA.Options.SettingsName"),
                [GetOptionTabLocaleID(Section)] = W("IA.Options.Tab"),
                [GetOptionGroupLocaleID(ToolGroup)] = W("IA.Options.Tool"),
                [GetOptionGroupLocaleID(HelpGroup)] = W("IA.Options.Help"),
                [GetBindingMapLocaleID()] = W("IA.Options.BindingMap"),
                [GetBindingKeyLocaleID(ToggleToolAction)] = W("IA.Options.ToggleKey"),
                [GetOptionLabelLocaleID(nameof(ToggleToolBinding))] = W("IA.Options.OpenInterchange"),
                [GetOptionDescLocaleID(nameof(ToggleToolBinding))] = W("IA.Options.OpenInterchange.Desc"),
                [GetOptionLabelLocaleID(nameof(ReportBug))] = W("IA.Options.ReportBug"),
                [GetOptionDescLocaleID(nameof(ReportBug))] = W("IA.Options.ReportBug.Desc"),
                [GetOptionLabelLocaleID(nameof(Discord))] = W("IA.Options.Discord"),
                [GetOptionDescLocaleID(nameof(Discord))] = W("IA.Options.Discord.Desc"),
            };
            return new MemorySource(labels);
        }
    }
}
