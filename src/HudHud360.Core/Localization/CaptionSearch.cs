using System.Globalization;
using System.Text;

namespace HudHud360.Core.Localization;

/// <summary>Search-only key. Never rewrite captions, stored text, SQL or record identifiers.</summary>
public static class CaptionSearch
{
    public static string Key(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var b = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            if (c == 'ـ' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) continue;
            b.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ى' => 'ي',
                >= '٠' and <= '٩' => (char)('0' + c - '٠'),
                >= '۰' and <= '۹' => (char)('0' + c - '۰'),
                _ => c
            });
        }
        return b.ToString();
    }

    public static bool Matches(string? text, string key) => key.Length == 0 ||
        Key(text).Contains(key, StringComparison.OrdinalIgnoreCase);
}
