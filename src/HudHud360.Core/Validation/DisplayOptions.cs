using System.Globalization;

namespace HudHud360.Core.Validation;

/// <summary>Per-system display formatting (date format, number culture, language). Built from SystemSettings.</summary>
public sealed class DisplayOptions
{
    public static readonly DisplayOptions Default = new();
    private static readonly Lazy<HashSet<string>> KnownCultures = new(() =>
        CultureInfo.GetCultures(CultureTypes.SpecificCultures).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
    public string DateFormat { get; init; } = "yyyy/MM/dd";
    public string DateTimeFormat => DateFormat + " HH:mm";
    /// <summary>Culture used for number separators. Invariant gives 1,234.56.</summary>
    public CultureInfo NumberCulture { get; init; } = CultureInfo.InvariantCulture;
    public string Language { get; init; } = "ar";
    public bool RightToLeft { get; init; } = true;
    public bool IsEnglish => Language == "en";

    public static readonly IReadOnlyList<(string Value, string Label)> DateFormats =
        [("yyyy/MM/dd", "2026/12/31"), ("dd/MM/yyyy", "31/12/2026"), ("MM/dd/yyyy", "12/31/2026"), ("yyyy-MM-dd", "2026-12-31"), ("dd-MM-yyyy", "31-12-2026"), ("d MMM yyyy", "31 Dec 2026")];
    public static readonly IReadOnlyList<(string Value, string Label)> NumberCultures =
        [("", "قياسي 1,234.56"), ("ar-SA", "عربي (فواصل عربية)"), ("en-US", "English 1,234.56"), ("fr-FR", "Français 1 234,56"), ("de-DE", "Deutsch 1.234,56")];

    /// <summary>Builds options; invalid values fall back to safe defaults instead of failing at display time.</summary>
    public static DisplayOptions From(string? dateFormat, string? numberCulture, string? language, bool rightToLeft)
    {
        var fmt = string.IsNullOrWhiteSpace(dateFormat) ? "yyyy/MM/dd" : dateFormat.Trim();
        try { _ = new DateTime(2026, 12, 31).ToString(fmt, CultureInfo.InvariantCulture); }
        catch (FormatException) { fmt = "yyyy/MM/dd"; }
        var culture = CultureInfo.InvariantCulture;
        if (!string.IsNullOrWhiteSpace(numberCulture))
        {
            var name = numberCulture.Trim();
            // only known specific cultures; unknown names would yield a synthetic culture without separators
            if (KnownCultures.Value.Contains(name)) culture = CultureInfo.GetCultureInfo(name);
        }
        var lang = language is "en" ? "en" : "ar";
        return new DisplayOptions { DateFormat = fmt, NumberCulture = culture, Language = lang, RightToLeft = rightToLeft };
    }
}
