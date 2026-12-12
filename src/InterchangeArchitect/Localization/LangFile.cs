// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Colossal.Json;

namespace InterchangeArchitect
{
    /// <summary>
    /// The words as data: <c>lang/&lt;locale&gt;.json</c> next to the mod, one flat object of id to text. The game's own JSON
    /// reader loads them, so a broken file is logged and skipped and the rest still load; English is registered everywhere
    /// else as the fallback.
    /// </summary>
    internal static class LangFile
    {
        private static string directory;

        /// <summary>
        /// Where the language files live: next to the mod. The game may load a mod's assembly without a file path
        /// (Assembly.Location is empty), so this also looks for the mod's folder under the game's user data.
        /// </summary>
        internal static string Directory => directory ??= FindDirectory();

        private static string FindDirectory()
        {
            string location = "";
            try { location = typeof(Mod).Assembly.Location ?? ""; } catch { }
            if (!string.IsNullOrEmpty(location))
            {
                string beside = Path.Combine(Path.GetDirectoryName(location) ?? "", "lang");
                if (System.IO.Directory.Exists(beside)) return beside;
            }
            try
            {
                string data = UnityEngine.Application.persistentDataPath;
                foreach (string root in new[] { Path.Combine(data, "Mods"), Path.Combine(data, ".cache", "Mods", "pdx_mods") })
                {
                    if (!System.IO.Directory.Exists(root)) continue;
                    foreach (string folder in System.IO.Directory.GetDirectories(root))
                    {
                        if (System.IO.File.Exists(Path.Combine(folder, "InterchangeArchitect.dll"))
                            || System.IO.File.Exists(Path.Combine(folder, "InterchangeArchitect.Core.dll")))
                        {
                            string candidate = Path.Combine(folder, "lang");
                            if (System.IO.Directory.Exists(candidate)) return candidate;
                        }
                    }
                }
            }
            catch (Exception error)
            {
                Mod.Logger.Warn("Interchange Architect localization: cannot look for the language folder: " + error.Message);
            }
            string fallback = Path.Combine(Path.GetDirectoryName(location) ?? "", "lang");
            Mod.Logger.Warn("Interchange Architect localization: no language folder found next to '" + location + "' or under "
                + SafeDataPath() + "; English built-in words only");
            return fallback;
        }

        private static string SafeDataPath()
        {
            try { return UnityEngine.Application.persistentDataPath; } catch { return "(no data path)"; }
        }

        /// <summary>Every readable language file under <see cref="Directory"/>, by locale ("zh-HANS" from "zh-HANS.json").</summary>
        internal static Dictionary<string, Dictionary<string, string>> All()
        {
            var languages = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            string directory;
            try { directory = Directory; } catch { return languages; }
            FileInfo[] files;
            try
            {
                var info = new DirectoryInfo(directory);
                if (!info.Exists) return languages;
                files = info.GetFiles("*.json");
            }
            catch (Exception error)
            {
                Mod.Logger.Warn("Interchange Architect localization: cannot list " + directory + ": " + error.Message);
                return languages;
            }
            foreach (FileInfo file in files)
            {
                try
                {
                    string locale = Path.GetFileNameWithoutExtension(file.Name);
                    if (!IsLocaleName(locale)) continue;
                    Dictionary<string, string> words = Parse(File.ReadAllText(file.FullName, Encoding.UTF8));
                    if (words.Count == 0) continue;
                    languages[locale] = words;
                    Mod.Logger.Info("Interchange Architect localization: " + locale + " from " + file.FullName + " (" + words.Count + " words)");
                }
                catch (Exception error)
                {
                    Mod.Logger.Warn("Interchange Architect localization: " + file.FullName + " not used: " + error.Message);
                }
            }
            return languages;
        }

        /// <summary>A locale file name: "en-US", "zh-HANS", "pt-BR" and the like (letters, digits, dash, underscore).</summary>
        internal static bool IsLocaleName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 3 || name.Length > 16) return false;
            int dashes = 0;
            foreach (char c in name)
            {
                if (c == '-') { dashes++; continue; }
                if (!char.IsLetterOrDigit(c) && c != '_') return false;
            }
            return dashes >= 1;
        }

        /// <summary>
        /// A flat JSON object of string to string. Non-string values are refused with the id in the message; duplicate ids are
        /// refused with a message pointing at tools/check-l10n.ps1. The game reader ignores text after the closing brace; the
        /// checker rejects that and non-string values.
        /// </summary>
        internal static Dictionary<string, string> Parse(string json)
        {
            Variant loaded;
            try { loaded = JSON.Load(json); }
            catch (ArgumentException) { throw new FormatException("duplicate id (run tools/check-l10n.ps1 to find it)"); }
            if (!(loaded is ProxyObject root)) throw new FormatException("a flat JSON object is expected");
            var words = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Variant> pair in root)
            {
                if (!(pair.Value is ProxyString text)) throw new FormatException("not a string: " + pair.Key);
                words[pair.Key] = text.ToString();
            }
            return words;
        }
    }
}
