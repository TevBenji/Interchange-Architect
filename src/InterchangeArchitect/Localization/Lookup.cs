// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;

namespace InterchangeArchitect
{
    /// <summary>Asks the game for a message by id and formats its arguments.</summary>
    internal static partial class Localization
    {
        /// <summary>Keys asked for before the table had them, logged once each so a typo is visible.</summary>
        private static readonly HashSet<string> MissingKeys = new HashSet<string>();

        /// <summary>
        /// One message in the game's language: the template comes from the game table ("{0}" placeholders), the English
        /// text is the fallback, and the key is the last resort. Arguments are plain values.
        /// </summary>
        public static string Text(string key, params object[] args)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string template = null;
            try
            {
                Colossal.Localization.LocalizationManager manager = Game.SceneFlow.GameManager.instance?.localizationManager;
                if (manager?.activeDictionary != null) manager.activeDictionary.TryGetValue(key, out template);
            }
            catch { }
            if (string.IsNullOrEmpty(template)) EnglishWords.TryGetValue(key, out template);
            if (string.IsNullOrEmpty(template))
            {
                if (MissingKeys.Add(key)) Mod.Logger.Warn("Interchange Architect localization: no template for " + key);
                return key;
            }
            if (args != null)
                for (int i = 0; i < args.Length; i++) args[i] = Render(args[i]);
            try { return string.Format(System.Globalization.CultureInfo.InvariantCulture, template, args); }
            catch (Exception error)
            {
                if (MissingKeys.Add("format:" + key)) Mod.Logger.Warn("Interchange Architect localization: bad format for " + key + ": " + error.Message);
                return template;
            }
        }
    }
}
