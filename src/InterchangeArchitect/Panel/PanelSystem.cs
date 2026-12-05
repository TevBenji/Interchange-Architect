// Placemaker — UI bindings, exactly as UI/src/contract.ts defines them (group "Placemaker").
//
// Each value is a ValueBinding<string> carrying JSON (never string[] — that broke mod load in
// PLT; RESEARCH-NOTES rule 22). The UI parses it (JSON.parse). The value is rebuilt only when
// its inputs changed (version stamps) and pushed only when the JSON actually differs
// (ValueBinding compares) — not ~100 bindings per frame like GRG.
// Adapted from Placemaker (jackwrichards, GPL-3.0). Modified by TevBenji, 2026-11: one Interchange Architect state value with the
// area, its open road ends, the design on show, the build and its report, the plan settings (each change plans again), and the
// panel's place and fold saved without touching the plan; by way of Stepped Streets and Footbridge Builder.
using System;
using System.Globalization;
using System.Text;
using Colossal.UI.Binding;
using Game.UI;
using InterchangeArchitect.Settings;
using InterchangeArchitect.Tool;
using UnityEngine.Scripting;

namespace InterchangeArchitect.Panel
{
    public sealed partial class PanelSystem : UISystemBase
    {
        private const string Group = "InterchangeArchitect";
        private InterchangeToolSystem _tool;
        private ValueBinding<string> _state;
        private bool _published, _updateFailed;
        private int _version;
        private string _settingsJson = "";
        private string _lastState = "{}";

        [Preserve]
        protected override void OnCreate()
        {
            try
            {
                base.OnCreate();
                _tool = World.GetOrCreateSystemManaged<InterchangeToolSystem>();
                AddBinding(_state = new ValueBinding<string>(Group, "state", "{}"));
                Trigger("toggleTool", () => _tool.Toggle());
                Trigger("close", () => _tool.Close());
                Trigger("clearArea", () => _tool.ClearArea());
                Trigger("undo", () => _tool.Undo());
                Trigger("build", () => _tool.Build());
                Trigger("removeLast", () => _tool.RemoveLast());
                Trigger("nextDesign", () => _tool.NextDesign());
                Trigger("growArea", () => _tool.GrowArea());
                Trigger<bool>("setPicking", value => _tool.SetPicking(value));
                Trigger<double>("stepLaneEnd", step => { if (!double.IsNaN(step)) _tool.StepLaneEnd(step < 0 ? -1 : 1); });
                // The tool clamps the lanes to the road's own.
                AddBinding(new TriggerBinding<double, double>(Group, "setWayLanes", (way, lanes) => Safe("setWayLanes", () =>
                {
                    if (double.IsNaN(way) || double.IsInfinity(way) || double.IsNaN(lanes) || double.IsInfinity(lanes)) return;
                    _tool.SetWayLanes((int)Math.Round(Math.Max(-1, Math.Min(1000, way))), (int)Math.Round(Math.Max(0, Math.Min(100, lanes))));
                })));
                AddPickerTriggers();
                // Plan settings: clamped here, saved, then the tool plans again with them.
                Trigger<string>("setPriority", name =>
                {
                    if (!Enum.TryParse(name ?? "", false, out Core.Priority priority) || !Enum.IsDefined(typeof(Core.Priority), priority)) return;
                    SavePlanSetting(settings => settings.Priority = priority);
                });
                Trigger<double>("setSize", value =>
                {
                    if (double.IsNaN(value) || double.IsInfinity(value)) return;
                    SavePlanSetting(settings => settings.Size = (float)Math.Max(0, Math.Min(1, Math.Round(value * 10) / 10)));
                });
                Trigger<bool>("setShapeGround", value => SavePlanSetting(settings => settings.ShapeGround = value));
                // The reload button: forget the panel numbers, read the tuning file again, and plan with what it says.
                Trigger("reloadTuning", () => SavePlanSetting(settings => settings.PullTuning()));
                // The language button: saved like the panel place, and no plan depends on it.
                Trigger<string>("setLanguage", value => SavePanel(settings => settings.Language = value == "en" ? "en" : "zh"));
                // Diagnostics: the panel's state, the tuning file and the end of the log in one file to send with a bug report.
                Trigger("exportDiagnostics", () => Safe("exportDiagnostics", () =>
                {
                    string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
                    string folder = System.IO.Path.Combine(home, "AppData", "LocalLow", "Colossal Order", "Cities Skylines II");
                    string target = System.IO.Path.Combine(folder, "Logs", "InterchangeArchitect-diagnostics.txt");
                    var text = new StringBuilder();
                    text.AppendLine("Interchange Architect diagnostics " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    text.AppendLine("--- panel state ---");
                    text.AppendLine(_lastState);
                    text.AppendLine("--- tuning file ---");
                    string tuning = System.IO.Path.Combine(folder, "InterchangeArchitect.tuning.txt");
                    text.AppendLine(System.IO.File.Exists(tuning) ? System.IO.File.ReadAllText(tuning) : "(none)");
                    text.AppendLine("--- log tail ---");
                    string log = System.IO.Path.Combine(folder, "Logs", "InterchangeArchitect.log");
                    if (System.IO.File.Exists(log))
                    {
                        string[] lines = System.IO.File.ReadAllLines(log);
                        int from = Math.Max(0, lines.Length - 200);
                        for (int index = from; index < lines.Length; index++) text.AppendLine(lines[index]);
                    }
                    System.IO.File.WriteAllText(target, text.ToString());
                    Mod.Logger.Info("Interchange Architect: diagnostics written to " + target);
                }));
                // The panel's tuning sliders: clamped here, saved, pushed into the planner, and the plan is made again.
                AddBinding(new TriggerBinding<string, double>(Group, "setTuning", (key, value) => Safe("setTuning", () =>
                {
                    if (key == null || double.IsNaN(value) || double.IsInfinity(value)) return;
                    SavePlanSetting(settings =>
                    {
                        switch (key)
                        {
                            case "split": settings.SplitDegrees = (float)Math.Max(8, Math.Min(30, value)); break;
                            case "departure": settings.DepartureDegrees = (float)Math.Max(8, Math.Min(30, value)); break;
                            case "band": settings.JointBand = (float)Math.Max(3.5, Math.Min(8, value)); break;
                            case "grade": settings.GradeBoost = (float)Math.Max(1, Math.Min(1.8, value)); break;
                            case "ignore": settings.IgnoreRules = (int)Math.Round(Math.Max(0, Math.Min(511, value))); break;
                            default: return;
                        }
                        settings.PushTuning();
                    });
                })));
                AddBinding(new TriggerBinding<double, double>(Group, "setPanelPlace", (x, y) => Safe("setPanelPlace", () => SavePanel(settings =>
                {
                    if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y)) return;
                    bool usual = x < 0 || y < 0;
                    settings.PanelX = usual ? -1f : (float)Math.Min(1, x);
                    settings.PanelY = usual ? -1f : (float)Math.Min(1, y);
                }))));
                Trigger<bool>("setPanelCollapsed", value => SavePanel(settings => settings.PanelCollapsed = value));
                // A key, never an address, so the panel can only open these two.
                Trigger<string>("openLink", key =>
                {
                    string link = key == "bug" ? InterchangeSettings.BugReportAddress : key == "discord" ? InterchangeSettings.DiscordAddress : "";
                    if (link.Length > 0) UnityEngine.Application.OpenURL(link);
                });
            }
            catch (Exception exception)
            {
                Enabled = false;
                Mod.Logger.Error(exception, "Interchange Architect: panel initialization failed");
            }
        }

        private void Trigger(string name, Action action) =>
            AddBinding(new TriggerBinding(Group, name, () => Safe(name, action)));

        private void Trigger<T>(string name, Action<T> action) =>
            AddBinding(new TriggerBinding<T>(Group, name, value => Safe(name, () => action(value))));

        private static void Safe(string name, Action action)
        {
            try { action(); }
            catch (Exception exception) { Mod.Logger.Error(exception, "Interchange Architect: panel trigger '" + name + "' failed"); }
        }

        private void SavePlanSetting(Action<InterchangeSettings> write)
        {
            var settings = Mod.Settings;
            if (settings == null) return;
            string before = settings.PlanSignature();
            write(settings);
            settings.ApplyAndSave();
            if (settings.PlanSignature() != before) _tool.SettingsChanged();
        }

        // The panel's place and fold: saved like a setting, but no plan depends on them.
        private static void SavePanel(Action<InterchangeSettings> write)
        {
            var settings = Mod.Settings;
            if (settings == null) return;
            write(settings);
            settings.ApplyAndSave();
        }

        [Preserve]
        protected override void OnUpdate()
        {
            try
            {
                base.OnUpdate();
                var settings = Mod.Settings;
                if (settings == null || _state == null || _tool == null) return;
                var state = _tool.State;
                bool current = _published && _version == state.Version;
                // The panel is hidden while the tool is closed and opening it moves the version, so until then there is nothing to rebuild.
                if (current && state.Stage == ToolStage.Closed) return;
                string settingsJson = SettingsJson(settings);
                if (current && settingsJson == _settingsJson) return;
                _lastState = StateJson(state, settingsJson);
                _state.Update(_lastState);
                _version = state.Version;
                _settingsJson = settingsJson;
                _published = true;
                _updateFailed = false;
            }
            catch (Exception exception)
            {
                // A repeated failure must remain visible in the log without flooding it every frame.
                if (!_updateFailed) Mod.Logger.Error(exception, "Interchange Architect: panel update failed");
                _updateFailed = true;
            }
        }

        private static string SettingsJson(InterchangeSettings settings)
        {
            var json = new StringBuilder("{\"panelX\":").Append(Number(settings.PanelX));
            json.Append(",\"panelY\":").Append(Number(settings.PanelY));
            json.Append(",\"panelCollapsed\":").Append(settings.PanelCollapsed ? "true" : "false");
            json.Append(",\"priority\":"); String(json, settings.Priority.ToString());
            json.Append(",\"size\":").Append(Number(settings.Size));
            json.Append(",\"shapeGround\":").Append(settings.ShapeGround ? "true" : "false");
            json.Append(",\"language\":"); String(json, settings.Language);
            json.Append(",\"tuning\":{\"split\":").Append(Number(settings.SplitDegrees));
            json.Append(",\"departure\":").Append(Number(settings.DepartureDegrees));
            json.Append(",\"band\":").Append(Number(settings.JointBand));
            json.Append(",\"grade\":").Append(Number(settings.GradeBoost));
            json.Append(",\"ignore\":").Append(Integer(settings.IgnoreRules)).Append('}');
            return json.Append('}').ToString();
        }

        private static string StateJson(ToolState state, string settingsJson)
        {
            var json = new StringBuilder("{\"stage\":");
            String(json, state.Stage.ToString());
            json.Append(",\"corners\":").Append(Integer(state.Corners));
            json.Append(",\"areaClosed\":").Append(state.AreaClosed ? "true" : "false");
            json.Append(",\"areaSquareMetres\":").Append(Number(state.AreaSquareMetres));
            json.Append(",\"openEnds\":").Append(Integer(state.OpenEnds));
            json.Append(",\"endsLine\":"); String(json, state.EndsLine);
            json.Append(",\"summary\":"); String(json, state.Summary);
            json.Append(",\"label\":"); String(json, state.Label);
            json.Append(",\"reason\":"); String(json, state.Reason);
            json.Append(",\"description\":"); String(json, state.Description);
            json.Append(",\"design\":").Append(Integer(state.Design));
            json.Append(",\"designs\":").Append(Integer(state.Designs));
            json.Append(",\"ramps\":").Append(Integer(state.Ramps));
            json.Append(",\"bridges\":").Append(Integer(state.Bridges));
            json.Append(",\"levels\":").Append(Integer(state.Levels));
            json.Append(",\"progress\":").Append(Number(state.Progress));
            json.Append(",\"canBuild\":").Append(state.CanBuild ? "true" : "false");
            json.Append(",\"canRemove\":").Append(state.CanRemove ? "true" : "false");
            json.Append(",\"removeSummary\":"); String(json, state.RemoveSummary);
            json.Append(",\"warning\":"); String(json, state.Warning);
            json.Append(",\"report\":"); Strings(json, state.Report);
            json.Append(",\"messages\":"); Strings(json, state.Messages);
            json.Append(",\"picking\":").Append(state.Picking ? "true" : "false");
            json.Append(",\"picked\":").Append(Integer(state.Picked));
            json.Append(",\"roomMetres\":").Append(Number(state.RoomMetres));
            json.Append(",\"roomLine\":"); String(json, state.RoomLine);
            json.Append(",\"laneEnd\":"); String(json, state.LaneEnd);
            json.Append(",\"laneEndLanes\":").Append(Integer(state.LaneEndLanes));
            json.Append(",\"laneWays\":[");
            for (int index = 0; index < (state.LaneWays?.Length ?? 0); index++)
            {
                if (index > 0) json.Append(',');
                json.Append("{\"words\":"); String(json, state.LaneWays[index]);
                json.Append(",\"lanes\":").Append(Integer(state.WayLanes != null && index < state.WayLanes.Length ? state.WayLanes[index] : 0)).Append('}');
            }
            json.Append(']');
            json.Append(",\"discord\":").Append(InterchangeSettings.DiscordAddress.Length > 0 ? "true" : "false");
            json.Append(",\"picker\":"); PickerJson(json, state.Picker);
            return json.Append(",\"settings\":").Append(settingsJson).Append('}').ToString();
        }

        private static void Strings(StringBuilder json, string[] values)
        {
            json.Append('[');
            var list = values ?? Array.Empty<string>();
            for (int index = 0; index < list.Length; index++)
            {
                if (index > 0) json.Append(',');
                String(json, list[index]);
            }
            json.Append(']');
        }

        private static string Integer(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static string Number(float value) => float.IsNaN(value) || float.IsInfinity(value)
            ? "null" : value.ToString("R", CultureInfo.InvariantCulture);

        private static void String(StringBuilder json, string value)
        {
            json.Append('"');
            foreach (char character in value ?? "")
            {
                switch (character)
                {
                    case '"': json.Append("\\\""); break;
                    case '\\': json.Append("\\\\"); break;
                    default:
                        if (character < 32 || char.IsSurrogate(character) || character == '\u2028' || character == '\u2029')
                            json.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        else json.Append(character);
                        break;
                }
            }
            json.Append('"');
        }
    }
}
