// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// Modified for this build: the planner's tunable numbers are read from a plain text file the player edits, so a value
// can be tried in game without rebuilding the mod.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace InterchangeArchitect.Core.Design
{
    /// <summary>
    /// The planner's numbers that are worth trying on a real site, overridden by a small text file:
    /// <c>…\AppData\LocalLow\Colossal Order\Cities Skylines II\InterchangeArchitect.tuning.txt</c>, one
    /// <c>key = value</c> a line, <c>#</c> starting a comment. The file is re-read at most once a second, so editing it
    /// and planning again in game takes effect at once; a missing or half-written file leaves the built-in defaults.
    /// </summary>
    internal static class Tuning
    {
        private static readonly string File = System.IO.Path.Combine(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Colossal Order",
            "Cities Skylines II"), "InterchangeArchitect.tuning.txt");

        private static Dictionary<string, float> values = new Dictionary<string, float>();
        private static DateTime stamp = DateTime.MinValue;
        private static DateTime nextCheck = DateTime.MinValue;

        /// <summary>
        /// Values the panel set since the mod loaded: they win over the file, so a slider in game takes effect at once and
        /// the file stays the place for anything the panel doesn't show.
        /// </summary>
        private static readonly Dictionary<string, float> Overrides = new Dictionary<string, float>();

        /// <summary>Sets one value from the panel (a key the planner asks for, or nothing happens).</summary>
        public static void Override(string key, float value)
        {
            if (key == null) return;
            Overrides[key] = value;
        }

        /// <summary>Makes the next read come from the file again, even if it was read a moment ago.</summary>
        public static void ForceRefresh()
        {
            nextCheck = DateTime.MinValue;
            stamp = DateTime.MinValue;
        }

        /// <summary>Forgets every panel value, so the file and the built-in defaults decide again.</summary>
        public static void ClearOverrides() => Overrides.Clear();

        /// <summary>The value for a key, or <paramref name="fallback"/> when the file doesn't set it.</summary>
        public static float Get(string key, float fallback)
        {
            if (Overrides.TryGetValue(key, out float overridden)) return overridden;
            DateTime now = DateTime.UtcNow;
            if (now >= nextCheck)
            {
                nextCheck = now.AddSeconds(1);
                Refresh();
            }
            return values.TryGetValue(key, out float value) ? value : fallback;
        }

        private static void Refresh()
        {
            try
            {
                var info = new FileInfo(File);
                if (!info.Exists)
                {
                    values = new Dictionary<string, float>();
                    stamp = DateTime.MinValue;
                    return;
                }
                if (info.LastWriteTimeUtc == stamp) return;
                var read = new Dictionary<string, float>();
                foreach (string line in System.IO.File.ReadAllLines(File))
                {
                    int hash = line.IndexOf('#');
                    string text = hash >= 0 ? line.Substring(0, hash) : line;
                    int equals = text.IndexOf('=');
                    if (equals <= 0) continue;
                    string key = text.Substring(0, equals).Trim().ToLowerInvariant();
                    string raw = text.Substring(equals + 1).Trim();
                    if (key.Length == 0) continue;
                    if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) read[key] = value;
                }
                values = read;
                stamp = info.LastWriteTimeUtc;
            }
            catch
            {
                // A file caught mid-write keeps the values it had: the next check reads it again.
            }
        }
    }
}
