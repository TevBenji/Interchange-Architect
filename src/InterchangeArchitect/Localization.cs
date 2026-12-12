// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.

namespace InterchangeArchitect
{
    /// <summary>
    /// The mod's words, as the game's own localization: every string has a stable id ("IA.*") and is registered with the
    /// game's LocalizationManager, so the panel follows the game's language and asks it for the text. The words themselves
    /// live in <c>lang/&lt;locale&gt;.json</c> next to the mod (built-in tables in <c>Localization/Words.cs</c> as the
    /// fallback). This class is only the state; registration, lookup and rendering are its partial files.
    /// </summary>
    internal static partial class Localization
    {
        public const string English = "en-US";
        public const string Chinese = "zh-HANS";

        public static string Locale { get; private set; } = English;

    }
}
