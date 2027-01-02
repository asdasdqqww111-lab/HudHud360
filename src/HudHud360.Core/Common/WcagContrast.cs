namespace HudHud360.Core.Common;

/// <summary>WCAG 2.1 contrast grading for a measured ratio.</summary>
public enum WcagGrade { Fail, Aa, Aaa }

/// <summary>
/// WCAG 2.1 relative-luminance contrast math (Phase 4), pure and deterministic.
/// Used by the appearance designer badge, the Trust Center and visual snapshot tests.
/// Colors are "#RRGGBB" (alpha ignored if present); invalid input yields ratio 1 (worst) rather than throwing,
/// so a badge can never crash the designer.
/// </summary>
public static class WcagContrast
{
    public static (int R, int G, int B)? Parse(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var h = hex.Trim().TrimStart('#');
        if (h.Length == 8) h = h[2..]; // #AARRGGBB -> RRGGBB
        if (h.Length != 6 || !int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)) return null;
        return ((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
    }

    public static double RelativeLuminance(int r, int g, int b)
    {
        static double Channel(int c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    public static double Ratio(string? fgHex, string? bgHex)
    {
        var fg = Parse(fgHex); var bg = Parse(bgHex);
        if (fg is null || bg is null) return 1.0;
        var l1 = RelativeLuminance(fg.Value.R, fg.Value.G, fg.Value.B);
        var l2 = RelativeLuminance(bg.Value.R, bg.Value.G, bg.Value.B);
        var (hi, lo) = l1 >= l2 ? (l1, l2) : (l2, l1);
        return (hi + 0.05) / (lo + 0.05);
    }

    public static WcagGrade Grade(double ratio) => ratio >= 7.0 ? WcagGrade.Aaa : ratio >= 4.5 ? WcagGrade.Aa : WcagGrade.Fail;

    public static string GradeLabelAr(double ratio) => Grade(ratio) switch
    {
        WcagGrade.Aaa => "AAA ✓",
        WcagGrade.Aa => "AA ✓",
        _ => "ضعيف ✗"
    };

    /// <summary>
    /// Finds the nearest adjustment of <paramref name="fgHex"/> (blend toward black or toward white, whichever
    /// reaches the target with the smaller change) that achieves at least <paramref name="target"/> against
    /// <paramref name="bgHex"/>. Returns "#RRGGBB" uppercase, or the original when it already passes.
    /// </summary>
    public static string SuggestFix(string fgHex, string bgHex, double target = 4.5)
    {
        var fg = Parse(fgHex);
        if (fg is null || Ratio(fgHex, bgHex) >= target) return fgHex;
        var bgLum = Parse(bgHex) is { } b ? RelativeLuminance(b.R, b.G, b.B) : 0;

        string Blend(double t, bool towardWhite)
        {
            static int Mix(int c, double t, bool w) => (int)Math.Round(w ? c + (255 - c) * t : c * (1 - t));
            return $"#{Mix(fg.Value.R, t, towardWhite):X2}{Mix(fg.Value.G, t, towardWhite):X2}{Mix(fg.Value.B, t, towardWhite):X2}";
        }

        string? best = null; var bestT = double.MaxValue;
        foreach (var towardWhite in new[] { false, true })
        {
            // Binary search the smallest blend in this direction reaching the target (ratio is monotonic per direction).
            if (Ratio(Blend(1.0, towardWhite), bgHex) < target) continue;
            var (lo, hi) = (0.0, 1.0);
            for (var i = 0; i < 40; i++)
            {
                var mid = (lo + hi) / 2;
                if (Ratio(Blend(mid, towardWhite), bgHex) >= target) hi = mid; else lo = mid;
            }
            if (hi < bestT) { bestT = hi; best = Blend(hi, towardWhite); }
        }
        _ = bgLum;
        return best ?? Blend(1.0, bgLum < 0.18);
    }
}
