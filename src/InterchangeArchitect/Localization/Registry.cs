// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using Colossal.Localization;

namespace InterchangeArchitect
{
    /// <summary>
    /// Registers the words with the game's LocalizationManager and follows its language changes. English is the base for every
    /// language the game supports, so a player whose language has no file yet still sees English rather than raw ids; a
    /// <c>lang/&lt;locale&gt;.json</c> on top of that is that language's translation.
    /// </summary>
    internal static partial class Localization
    {
        private static bool installed;
        private static LocalizationManager subscribed;
        private static Dictionary<string, Dictionary<string, string>> languageFiles;

        public static void Install(LocalizationManager manager)
        {
            if (manager == null || installed) return;
            installed = true;

            Dictionary<string, Dictionary<string, string>> files = LanguageFiles();
            var english = BuildWords(English);
            var chinese = BuildWords(Chinese);

            string[] supported;
            try { supported = manager.GetSupportedLocales() ?? new string[0]; }
            catch { supported = new string[0]; }
            var registered = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string locale in supported)
            {
                if (string.IsNullOrEmpty(locale) || registered.ContainsKey(locale)) continue;
                Dictionary<string, string> words = string.Equals(locale, Chinese, StringComparison.OrdinalIgnoreCase) ? chinese : BuildWords(locale);
                try
                {
                    manager.AddSource(locale, new MemorySource(words));
                    registered[locale] = words.Count;
                }
                catch (Exception error) { Mod.Logger.Warn("Interchange Architect locale " + locale + " not added: " + error.Message); }
            }

            Locale = manager.activeLocaleId ?? English;
            subscribed = manager;
            Mod.Logger.Info("Interchange Architect localization: active " + Locale + ", " + english.Count + " English words, "
                + chinese.Count + " Chinese words, " + files.Count + " language file(s), " + registered.Count + " locale(s) registered");
        }


        /// <summary>Stops following language changes; the words stay registered with the game until it unloads them.</summary>
        internal static void Shutdown()
        {
            if (subscribed != null) subscribed.onActiveDictionaryChanged -= OnLocaleChanged;
            subscribed = null;
            installed = false;
        }

        private static Dictionary<string, Dictionary<string, string>> LanguageFiles()
            => languageFiles ??= LangFile.All();

        /// <summary>The words for one locale: English base, Chinese for zh-HANS, then that locale's file.</summary>
        internal static Dictionary<string, string> WordsFor(string locale) => BuildWords(locale);

        private static Dictionary<string, string> BuildWords(string locale)
        {
            var words = new Dictionary<string, string>(EnglishWords);
            if (string.Equals(locale, Chinese, StringComparison.OrdinalIgnoreCase)) Merge(words, ChineseWords);
            if (LanguageFiles().TryGetValue(locale, out Dictionary<string, string> file) && file.Count > 0) Merge(words, file);
            return words;
        }

        private static void Merge(Dictionary<string, string> into, Dictionary<string, string> from)
        {
            foreach (var pair in from) into[pair.Key] = pair.Value;
        }

        private static void OnLocaleChanged()
        {
            LocalizationManager manager = Game.SceneFlow.GameManager.instance?.localizationManager;
            Locale = manager?.activeLocaleId ?? English;
            Mod.Logger.Info("Interchange Architect localization: now " + Locale);
        }
    }
}
