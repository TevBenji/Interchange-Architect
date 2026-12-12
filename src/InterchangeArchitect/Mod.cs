// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;
using InterchangeArchitect.Settings;
using InterchangeArchitect.Tool;

namespace InterchangeArchitect
{
    public sealed class Mod : IMod
    {
        internal static readonly ILog Logger = LogManager.GetLogger(nameof(InterchangeArchitect)).SetShowsErrorsInUI(false);

        internal static InterchangeSettings Settings { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            Register("localization", () => Localization.Install(Game.SceneFlow.GameManager.instance?.localizationManager));
            Logger.Info($"Interchange Architect {typeof(Mod).Assembly.GetName().Version} loading");
            Register("settings", () =>
            {
                Settings = new InterchangeSettings(this);
                AssetDatabase.global.LoadSettings(nameof(InterchangeArchitect), Settings, new InterchangeSettings(this));
                Settings.RegisterInOptionsUI();
                // Before any GetAction: the actions come from the binding properties.
                Settings.RegisterKeyBindings();
                // The Options page labels are localization entries too: one set per supported locale, guarded like the words.
                var localization = GameManager.instance.localizationManager;
                if (localization != null)
                {
                    string[] locales = null;
                    try { locales = localization.GetSupportedLocales(); }
                    catch (System.Exception error) { Logger.Warn("Interchange Architect: cannot list game locales: " + error.Message); }
                    var added = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                    foreach (string locale in locales ?? new string[0])
                    {
                        if (string.IsNullOrEmpty(locale) || !added.Add(locale)) continue;
                        try { localization.AddSource(locale, Settings.Labels(locale)); }
                        catch (System.Exception error) { Logger.Warn("Interchange Architect: Options labels for " + locale + " not added: " + error.Message); }
                    }
                }
            });
            Register("crash check", () =>
            {
                Diagnostics.CrashCheck.ReportLastSession();
                updateSystem.UpdateAt<Diagnostics.CrashCheck>(SystemUpdatePhase.UIUpdate);
            });
            Register("build tool", () => updateSystem.UpdateAt<Build.BuildToolSystem>(SystemUpdatePhase.ToolUpdate));
            // The builders hand their Apply to the build tool in the same frame, so they update just before it.
            Register("road builder", () => updateSystem.UpdateBefore<Build.NetBuildSystem, Build.BuildToolSystem>(SystemUpdatePhase.ToolUpdate));
            Register("removal", () => updateSystem.UpdateBefore<Build.RemoveBuildSystem, Build.BuildToolSystem>(SystemUpdatePhase.ToolUpdate));
            Register("ground shaping", () => updateSystem.UpdateAt<Build.TerrainBuildSystem>(SystemUpdatePhase.ToolUpdate));
            Register("the interchange tool", () => updateSystem.UpdateAt<InterchangeToolSystem>(SystemUpdatePhase.ToolUpdate));
            Register("the tool hotkey", () => updateSystem.UpdateAt<ToolHotkeySystem>(SystemUpdatePhase.ToolUpdate));
            Register("the preview", () => updateSystem.UpdateAt<InterchangePreviewSystem>(SystemUpdatePhase.Rendering));
            Register("the panel", () => updateSystem.UpdateAt<Panel.PanelSystem>(SystemUpdatePhase.UIUpdate));
#if IA_DEV
            Register("the dev harness", Dev.DevHarness.StartIfAsked);
#endif
        }

        public void OnDispose()
        {
            Register("removing the settings", () => Settings?.UnregisterInOptionsUI());
            Register("localization", Localization.Shutdown);
            Register("closing the crash check's diary", Diagnostics.CrashCheck.CloseSession);
            Settings = null;
        }

        // Each area registers inside its own try/catch, so a broken one is logged by name and never takes the game down.
        private static void Register(string area, Action action)
        {
            try { action(); }
            catch (Exception exception) { Logger.Error(exception, "Interchange Architect: " + area + " failed"); }
        }
    }
}
