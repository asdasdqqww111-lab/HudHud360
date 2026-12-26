using System.Reflection;
using System.Text.Json;

namespace HudHud360.Core.Localization;

/// <summary>
/// UI string resources. Arabic is the source language (the literal strings in code); other languages are
/// embedded JSON dictionaries keyed by the Arabic text. Unknown strings fall back to Arabic, never to an empty label.
/// </summary>
public static class Loc
{
    public const string Arabic = "ar", English = "en";
    private static readonly Lazy<IReadOnlyDictionary<string, string>> _en = new(() => LoadEmbedded("en.json"));

    public static IReadOnlyList<(string Code, string Name)> Languages { get; } = [(Arabic, "العربية (من اليمين لليسار)"), (English, "English (left to right)")];

    public static IReadOnlyDictionary<string, string> Dictionary(string language) =>
        language == English ? _en.Value : new Dictionary<string, string>();

    /// <summary>Translates <paramref name="arabic"/> to <paramref name="language"/>; returns the input when no entry exists.</summary>
    public static string T(string arabic, string? language)
    {
        if (language != English || string.IsNullOrEmpty(arabic)) return arabic;
        if (_en.Value.TryGetValue(arabic, out var v)) return v;
        // keep leading/trailing decoration (spaces, icons) when the core text is known
        var trimmed = arabic.Trim();
        return trimmed.Length != arabic.Length && _en.Value.TryGetValue(trimmed, out var t) ? arabic.Replace(trimmed, t) : arabic;
    }

    public static bool TryTranslate(string arabic, string? language, out string translated)
    {
        translated = T(arabic, language);
        return !ReferenceEquals(translated, arabic) && translated != arabic;
    }

    private static Dictionary<string, string> LoadEmbedded(string name)
    {
        var asm = typeof(Loc).Assembly;
        var res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("Localization." + name, StringComparison.Ordinal))
                  ?? throw new InvalidOperationException("Missing localization resource " + name);
        using var s = asm.GetManifestResourceStream(res)!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
    }
}
