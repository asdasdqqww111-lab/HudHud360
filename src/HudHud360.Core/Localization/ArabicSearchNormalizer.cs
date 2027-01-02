using System.Text;

namespace HudHud360.Core.Localization;

/// <summary>
/// Unified Arabic + numeric search normalization (Phase 2): shared by the Command Palette, lookup
/// combo filtering and caption search so "مدرسة" finds "مدرسه", "أحمد" finds "احمد", and Arabic-Indic
/// digits (٠-٩ / ۰-۹) match western digits. Search-only: never rewrites stored text or identifiers.
/// Rules: أ إ آ ٱ → ا, ة → ه, ى → ي, ؤ → و, ئ → ي; strip harakat (U+064B–U+065F, U+0670) and tatweel
/// (U+0640); Arabic-Indic/Persian digits → 0-9; Latin folded to lowercase.
/// </summary>
public static class ArabicSearchNormalizer
{
    /// <summary>Normalizes free text into a comparable search key (also collapses whitespace runs).</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var b = new StringBuilder(text.Length);
        var lastWasSpace = true; // trims leading whitespace too
        foreach (var c in text.Trim())
        {
            if (c == 'ـ' || (c >= 'ً' && c <= 'ٟ') || c == 'ٰ') continue;
            char mapped = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                >= '٠' and <= '٩' => (char)('0' + c - '٠'),
                >= '۰' and <= '۹' => (char)('0' + c - '۰'),
                _ => c
            };
            if (char.IsWhiteSpace(mapped))
            {
                if (!lastWasSpace) b.Append(' ');
                lastWasSpace = true;
                continue;
            }
            b.Append(char.ToLowerInvariant(mapped));
            lastWasSpace = false;
        }
        return b.ToString().Trim();
    }

    /// <summary>Splits normalized text into word tokens (letters/digits runs).</summary>
    public static string[] Tokens(string? text)
    {
        var n = Normalize(text);
        if (n.Length == 0) return [];
        return n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Tokenized prefix match: every query token must be a prefix of some candidate token
    /// (word-order tolerant), with a substring fallback for single-token queries
    /// (so "حمد" still finds "أحمد" and "12" finds "INV-12-A").
    /// </summary>
    public static bool Matches(string? query, string? candidate)
    {
        var q = Tokens(query);
        if (q.Length == 0) return true;
        var c = Tokens(candidate);
        if (c.Length == 0) return false;
        var normalizedCandidate = Normalize(candidate);
        return q.All(qt => c.Any(ct => ct.StartsWith(qt, StringComparison.Ordinal))
                            || normalizedCandidate.Contains(qt, StringComparison.Ordinal));
    }

    /// <summary>
    /// Relevance 0..100: exact normalized equality 100, candidate-prefix 80, full token-prefix
    /// coverage 60–79 (scaled by token hits), substring 40, no match 0.
    /// </summary>
    public static double Score(string? query, string? candidate)
    {
        var q = Tokens(query);
        var normalizedCandidate = Normalize(candidate);
        if (q.Length == 0 || normalizedCandidate.Length == 0) return 0;
        var nq = Normalize(query);
        if (normalizedCandidate == nq) return 100;
        if (normalizedCandidate.StartsWith(nq, StringComparison.Ordinal)) return 80;
        var c = Tokens(candidate);
        var hits = q.Count(qt => c.Any(ct => ct.StartsWith(qt, StringComparison.Ordinal)));
        if (hits == q.Length) return 60 + 19.0 * hits / Math.Max(1, c.Length);
        if (hits > 0) return 30 + 20.0 * hits / q.Length;
        return normalizedCandidate.Contains(nq, StringComparison.Ordinal) ? 40 : 0;
    }

    /// <summary>Returns the best (score desc) matches, capped at <paramref name="maxResults"/>.</summary>
    public static IReadOnlyList<(T Item, double Score)> TopMatches<T>(IEnumerable<T> items, Func<T, string?> titleOf, string? query, int maxResults)
    {
        var scored = items
            .Select(item => (Item: item, Score: Score(query, titleOf(item))))
            .Where(x => string.IsNullOrWhiteSpace(query) || x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(Math.Max(1, maxResults))
            .ToList();
        return scored;
    }
}
