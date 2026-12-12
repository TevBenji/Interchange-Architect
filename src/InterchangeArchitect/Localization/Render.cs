// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Globalization;

namespace InterchangeArchitect
{
    /// <summary>Turns the arguments a message carries into text: plain values only (localized strings are passed already rendered).</summary>
    internal static partial class Localization
    {
        private static string Render(object value)
            => value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
    }
}