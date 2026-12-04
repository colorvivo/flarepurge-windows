using System;
using System.Collections.Generic;
using System.Globalization;

namespace FlarePurge.Core.Localization;

/// <summary>Whether the app's UI language is written right to left (Arabic, Hebrew…).</summary>
public static class TextDirection
{
    /// <summary>
    /// True when <paramref name="languageTag"/> (BCP-47, e.g. "ar", "he-IL") is a
    /// right-to-left language. Unknown or empty tags are left to right.
    /// </summary>
    public static bool IsRightToLeft(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag)) return false;
        try
        {
            return CultureInfo.GetCultureInfo(languageTag).TextInfo.IsRightToLeft;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// The language the UI is shown in: the first of the app's ranked languages
    /// (the user's override, else Windows' languages matched to the ones the app
    /// ships), as Windows.Globalization.ApplicationLanguages.Languages gives them.
    /// </summary>
    public static bool IsRightToLeft(IReadOnlyList<string> rankedLanguages)
        => rankedLanguages.Count > 0 && IsRightToLeft(rankedLanguages[0]);
}
