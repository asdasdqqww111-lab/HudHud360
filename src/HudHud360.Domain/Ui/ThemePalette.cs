using System.Globalization;

namespace HudHud360.Domain.Ui;

/// <summary>An sRGB colour (no alpha) with WCAG 2.2 relative luminance and contrast helpers.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static bool TryParse(string? hex, out Rgb c)
    {
        c = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s[2..]; // #AARRGGBB: alpha is ignored for contrast purposes (themes use opaque colours)
        if (s.Length == 3) s = string.Concat(s.Select(ch => new string(ch, 2)));
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        c = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Parse(string? hex, Rgb fallback) => TryParse(hex, out var c) ? c : fallback;
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public override string ToString() => Hex;

    /// <summary>WCAG 2.2 relative luminance (0 = black, 1 = white).</summary>
    public double Luminance
    {
        get
        {
            static double Ch(byte v) { var s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(R) + 0.7152 * Ch(G) + 0.0722 * Ch(B);
        }
    }

    public Rgb Mix(Rgb other, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte M(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return new Rgb(M(R, other.R), M(G, other.G), M(B, other.B));
    }

    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);
}

/// <summary>WCAG 2.2 contrast measurement and correction.</summary>
public static class Contrast
{
    /// <summary>Minimum for normal text (SC 1.4.3 AA).</summary>
    public const double Text = 4.5;
    /// <summary>Minimum for large text (≥ 18pt, or 14pt bold) and for UI component boundaries / focus indicators (SC 1.4.11).</summary>
    public const double Large = 3.0;

    public static double Ratio(Rgb a, Rgb b)
    {
        double l1 = a.Luminance, l2 = b.Luminance;
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    public static double Ratio(string a, string b) => Ratio(Rgb.Parse(a, Rgb.Black), Rgb.Parse(b, Rgb.Black));

    /// <summary>
    /// Returns <paramref name="fg"/> unchanged when it already reaches <paramref name="min"/> against every background;
    /// otherwise moves it step by step toward white or black (whichever direction works) until it does. The hue is kept
    /// as long as possible so a user's brand colour stays recognisable.
    /// </summary>
    public static Rgb Ensure(Rgb fg, double min, params Rgb[] backgrounds)
    {
        if (backgrounds.Length == 0 || backgrounds.All(b => Ratio(fg, b) >= min)) return fg;
        Rgb? best = null;
        foreach (var target in new[] { Rgb.White, Rgb.Black })
        {
            for (var t = 0.04; t <= 1.0001; t += 0.04)
            {
                var c = fg.Mix(target, t);
                if (backgrounds.All(b => Ratio(c, b) >= min)) { if (best is null || Distance(c, fg) < Distance(best.Value, fg)) best = c; break; }
            }
        }
        // no single colour satisfies every background (e.g. very different light and dark backgrounds): maximise the worst case
        return best ?? new[] { Rgb.White, Rgb.Black }.OrderByDescending(c => backgrounds.Min(b => Ratio(c, b))).First();
    }

    private static int Distance(Rgb a, Rgb b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
}

/// <summary>
/// The complete, resolved colour set used by every style of the application. Built from a <see cref="ThemeDef"/>
/// (the platform theme or a system's own theme); every text/background combination that the styles use is corrected
/// to meet WCAG 2.2 AA, so a user-designed theme can never produce unreadable text.
/// </summary>
public sealed class ThemePalette
{
    public Rgb Bg, Surface, Surface2, Input, Focus, Hover, Text, Muted, Border, InputBorder, Primary, PrimaryText, OnPrimary, Accent,
        SelectionBg, SelectionText, DisabledBg, DisabledText, Danger, Success, Warning, Info, Shadow, ScrollTrack, ScrollThumb, ScrollHover;
    public Rgb OnAccent;
    public bool IsDark;
    /// <summary>Colours that were changed to reach the contrast minimums (empty for the built-in themes).</summary>
    public List<string> Corrections { get; } = [];

    /// <summary>The HudHud 360 dark/gold identity (the reference palette).</summary>
    public static ThemeDef Identity() => new();

    public static ThemeDef HighContrast(bool dark) => new()
    {
        Name = dark ? "داكن عالي التباين" : "فاتح عالي التباين", IsDark = dark,
        Background = dark ? "#000000" : "#FFFFFF", Surface = dark ? "#000000" : "#FFFFFF",
        InputBackground = dark ? "#070707" : "#FFFFFF", Text = dark ? "#FFFFFF" : "#000000",
        MutedText = dark ? "#EAEAEA" : "#202020", Border = dark ? "#CCCCCC" : "#343434",
        InputBorder = dark ? "#FFFFFF" : "#000000", Primary = dark ? "#FFDB65" : "#634300",
        Accent = dark ? "#FFF1AE" : "#482700", FocusBackground = dark ? "#181818" : "#F3F3F3",
        SelectionBackground = dark ? "#322900" : "#FFF0BB", SelectionText = dark ? "#FFFFFF" : "#000000",
        DisabledText = dark ? "#DEDEDE" : "#333333", DisabledBackground = dark ? "#161616" : "#EEEEEE"
    }; 

    /// <summary>Platform light identity: light gray / white with a darker gold (contrast-corrected like every theme).</summary>
    public static ThemeDef PlatformLight() => new()
    {
        Name = "هدهد الفاتح", IsDark = false, Primary = "#A8841A", Accent = "#8A6A00", Background = "#F3F4F6",
        Surface = "#FFFFFF", Text = "#1B1D21", MutedText = "#5A616B", Border = "#D5D8DD"
    };

    private static bool SameColors(ThemeDef a, ThemeDef b) =>
        new[] { (a.Primary, b.Primary), (a.Accent, b.Accent), (a.Background, b.Background), (a.Surface, b.Surface), (a.Text, b.Text), (a.MutedText, b.MutedText), (a.Border, b.Border) }
            .All(x => string.Equals(x.Item1?.Trim(), x.Item2?.Trim(), StringComparison.OrdinalIgnoreCase)) && a.IsDark == b.IsDark;

    /// <summary>The v1.0 default dark theme. Designs saved with it untouched are shown with the new identity (the stored design is not modified).</summary>
    public static ThemeDef LegacyDefault() => new() { Primary = "#C9A227", Accent = "#E3C35A", Background = "#1B1D21", Surface = "#26292E", Text = "#F2F2F2", MutedText = "#A9ADB3", Border = "#3A3E45" };

    public static ThemePalette From(ThemeDef t)
    {
        if (SameColors(t, LegacyDefault())) t = new ThemeDef();
        var identity = SameColors(t, new ThemeDef()) && t.InputBackground is null && t.FocusBackground is null && t.SelectionBackground is null
                       && t.SelectionText is null && t.DisabledBackground is null && t.DisabledText is null && t.InputBorder is null;
        if (identity)
        {
            t = t.Clone();
            t.InputBackground = "#20232A"; t.FocusBackground = "#292D35"; t.SelectionBackground = "#3A3020"; t.SelectionText = "#FFFFFF";
            t.DisabledBackground = "#30343C"; t.DisabledText = "#B0B3B8";
        }
        var p = new ThemePalette { IsDark = t.IsDark };
        var dark = t.IsDark;
        var fallbackBg = dark ? new Rgb(0x0C, 0x0E, 0x12) : new Rgb(0xF4, 0xF4, 0xF5);
        p.Bg = Rgb.Parse(t.Background, fallbackBg);
        p.Surface = Rgb.Parse(t.Surface, dark ? new Rgb(0x16, 0x18, 0x1D) : Rgb.White);
        var text0 = Rgb.Parse(t.Text, dark ? new Rgb(0xF5, 0xF5, 0xF5) : new Rgb(0x1E, 0x1F, 0x22));
        p.Input = Rgb.Parse(t.InputBackground, p.Surface.Mix(text0, dark ? 0.055 : 0.0));
        if (!dark && t.InputBackground is null) p.Input = Rgb.White;
        p.Focus = Rgb.Parse(t.FocusBackground, p.Surface.Mix(text0, dark ? 0.10 : 0.05));
        p.Surface2 = p.Surface.Mix(text0, dark ? 0.06 : 0.04);
        p.Hover = p.Focus;
        p.Primary = Rgb.Parse(t.Primary, new Rgb(0xF5, 0xA6, 0x23));
        p.Accent = Rgb.Parse(t.Accent, p.Primary);
        p.SelectionBg = Rgb.Parse(t.SelectionBackground, p.Surface.Mix(p.Primary, dark ? 0.16 : 0.22));
        p.DisabledBg = Rgb.Parse(t.DisabledBackground, p.Surface.Mix(text0, dark ? 0.13 : 0.08));
        p.Border = Rgb.Parse(t.Border, p.Surface.Mix(text0, 0.22));

        // text that keeps its own colour inside selected rows/items (e.g. secondary lines) must also stay readable on the selection background
        // Root fix for unreadable custom themes: every background must sit on the same side (dark or light) as the
        // main surface, otherwise NO text colour can be readable on all of them (e.g. a mid-tone input box in a dark theme).
        var darkPolarity = Contrast.Ratio(Rgb.White, p.Surface) >= Contrast.Ratio(Rgb.Black, p.Surface);
        p.IsDark = darkPolarity; // artwork follows the actual surface even when a custom flag is stale
        p.Bg = p.Polar("خلفية التطبيق", p.Bg, darkPolarity);
        p.Surface = p.Polar("البطاقات", p.Surface, darkPolarity);
        p.Surface2 = p.Polar("الأسطح الثانوية", p.Surface2, darkPolarity);
        p.Input = p.Polar("حقول الإدخال", p.Input, darkPolarity);
        p.Focus = p.Polar("التركيز", p.Focus, darkPolarity);
        p.Hover = p.Polar("المرور", p.Hover, darkPolarity);
        p.SelectionBg = p.Polar("خلفية التحديد", p.SelectionBg, darkPolarity);
        p.DisabledBg = p.Polar("خلفية المعطل", p.DisabledBg, darkPolarity);

        var textBgs = new[] { p.Bg, p.Surface, p.Surface2, p.Input, p.Focus, p.Hover, p.SelectionBg };
        p.Text = p.Fix("النص الأساسي", text0, Contrast.Text, textBgs);
        p.Muted = p.Fix("النص الثانوي", Rgb.Parse(t.MutedText, p.Text.Mix(p.Surface, 0.35)), Contrast.Text, textBgs);
        p.SelectionText = p.Fix("نص التحديد", Rgb.Parse(t.SelectionText, dark ? Rgb.White : Rgb.Black), Contrast.Text, p.SelectionBg);
        p.DisabledText = p.Fix("نص العناصر المعطلة", Rgb.Parse(t.DisabledText, p.Text.Mix(p.DisabledBg, 0.3)), Contrast.Text, p.DisabledBg, p.Surface);
        // input boundaries and focus indicators: SC 1.4.11 (3:1 against the surfaces around them)
        p.InputBorder = p.Fix("حدود الحقول", Rgb.Parse(t.InputBorder, p.Surface.Mix(p.Text, dark ? 0.40 : 0.45)), Contrast.Large, p.Surface, p.Input, p.Bg);
        p.Accent = p.Fix("مؤشر التركيز", p.Accent, Contrast.Large, p.Surface, p.Input, p.Bg);
        // gold used as text (links, headings, warnings) must read as normal text; the fill colour itself is kept
        p.PrimaryText = p.Fix("النص الذهبي", p.Primary, Contrast.Text, p.Surface, p.Surface2, p.Bg, p.Input, p.Hover, p.SelectionBg);
        var onPrimary = Contrast.Ratio(Rgb.Black, p.Primary) >= Contrast.Ratio(Rgb.White, p.Primary) ? new Rgb(0x0C, 0x0E, 0x12) : Rgb.White;
        p.OnPrimary = p.Fix("النص على الذهبي", onPrimary, Contrast.Text, p.Primary);
        p.OnAccent = Contrast.Ratio(Rgb.Black, p.Accent) >= Contrast.Ratio(Rgb.White, p.Accent) ? Rgb.Black : Rgb.White;
        p.Danger = p.Fix("لون الخطر", dark ? new Rgb(0xFF, 0x6B, 0x6B) : new Rgb(0xC0, 0x1F, 0x1F), Contrast.Text, textBgs);
        p.Success = p.Fix("لون النجاح", dark ? new Rgb(0x4C, 0xC3, 0x8A) : new Rgb(0x1E, 0x7A, 0x46), Contrast.Text, textBgs);
        p.Warning = p.Fix("لون التحذير", dark ? new Rgb(0xFF, 0xC1, 0x4D) : new Rgb(0x8A, 0x5A, 0x00), Contrast.Text, textBgs);
        p.Info = p.Fix("لون المعلومة", dark ? new Rgb(0x6C, 0xB4, 0xFF) : new Rgb(0x1B, 0x5F, 0xA8), Contrast.Text, textBgs);
        p.Shadow = Rgb.Black;
        // Scrollbar tokens: track sits just off the surface; thumb must stay findable (3:1 vs adjacent surfaces).
        p.ScrollTrack = p.Polar("مسار التمرير", p.Surface2, darkPolarity);
        p.ScrollThumb = p.Fix("مقبض التمرير", p.Surface2.Mix(p.Text, dark ? 0.38 : 0.40), Contrast.Large, p.Surface, p.Bg, p.ScrollTrack);
        p.ScrollHover = p.Fix("مقبض التمرير عند المرور", p.ScrollThumb.Mix(p.Text, 0.18), Contrast.Large, p.Surface, p.Bg, p.ScrollTrack);
        return p;
    }

    /// <summary>Dark backgrounds stay dark enough for light text (and light ones light enough for dark text) to reach 4.5:1 with margin.</summary>
    private Rgb Polar(string what, Rgb c, bool dark)
    {
        const double darkMax = 0.16, lightMin = 0.22;
        var target = dark ? Rgb.Black : Rgb.White;
        var r = c;
        for (var i = 1; i <= 20 && (dark ? r.Luminance > darkMax : r.Luminance < lightMin); i++) r = c.Mix(target, i * 0.05);
        if (r != c) Corrections.Add($"{what}: {c.Hex} → {r.Hex}");
        return r;
    }

    private Rgb Fix(string what, Rgb c, double min, params Rgb[] bgs)
    {
        var fixedC = Contrast.Ensure(c, min, bgs);
        if (fixedC != c) Corrections.Add($"{what}: {c.Hex} → {fixedC.Hex}");
        return fixedC;
    }

    /// <summary>Every foreground/background combination used by the styles, with the minimum it must reach.</summary>
    public IEnumerable<(string Use, Rgb Fg, Rgb Bg, double Min)> Pairs()
    {
        foreach (var (n, bg) in new[] { ("خلفية التطبيق", Bg), ("البطاقات واللوحات", Surface), ("الأسطح الثانوية/الصفوف المتناوبة", Surface2), ("حقول الإدخال", Input), ("التركيز", Focus), ("المرور (Hover)", Hover), ("خلفية التحديد", SelectionBg) })
        {
            yield return ($"النص الأساسي على {n}", Text, bg, Contrast.Text);
            yield return ($"النص الثانوي/Placeholder على {n}", Muted, bg, Contrast.Text);
            foreach (var (role, ink) in new[] { ("الخطأ", Danger), ("المعلومة", Info), ("التحذير", Warning), ("النجاح", Success) })
                yield return ($"{role} على {n}", ink, bg, Contrast.Text);
        }
        foreach (var (n, bg) in new[] { ("البطاقات", Surface), ("خلفية التطبيق", Bg), ("حقول الإدخال", Input) })
        {
            yield return ($"النص الذهبي على {n}", PrimaryText, bg, Contrast.Text);
            yield return ($"نص الخطر على {n}", Danger, bg, Contrast.Text);
            yield return ($"نص النجاح على {n}", Success, bg, Contrast.Text);
            yield return ($"نص التحذير على {n}", Warning, bg, Contrast.Text);
            yield return ($"حدود الحقول على {n}", InputBorder, bg, Contrast.Large);
            yield return ($"مؤشر التركيز على {n}", Accent, bg, Contrast.Large);
        }
        yield return ("نص التحديد على خلفية التحديد", SelectionText, SelectionBg, Contrast.Text);
        yield return ("رؤوس الجداول الذهبية على الأسطح الثانوية", PrimaryText, Surface2, Contrast.Text);
        yield return ("رؤوس الجداول الذهبية عند المرور", PrimaryText, Hover, Contrast.Text);
        yield return ("النص الذهبي على خلفية التحديد", PrimaryText, SelectionBg, Contrast.Text);
        yield return ("زر الخطر (نص) على خلفية الأزرار", Danger, Surface2, Contrast.Text);
        yield return ("زر الخطر (نص) عند المرور", Danger, Hover, Contrast.Text);
        yield return ("نص الأزرار عند المرور", OnAccent, Accent, Contrast.Text);
        yield return ("نص الأزرار الرئيسية على الذهبي", OnPrimary, Primary, Contrast.Text);
        yield return ("نص العناصر المعطلة على خلفيتها", DisabledText, DisabledBg, Contrast.Text);
        yield return ("نص العناصر المعطلة على البطاقات", DisabledText, Surface, Contrast.Text);
    }

    public IReadOnlyDictionary<string, Rgb> Named() => new Dictionary<string, Rgb>
    {
        ["Hh.Bg"] = Bg, ["Hh.Surface"] = Surface, ["Hh.Surface2"] = Surface2, ["Hh.Input"] = Input, ["Hh.Focus"] = Focus, ["Hh.Hover"] = Hover,
        ["Hh.Text"] = Text, ["Hh.Muted"] = Muted, ["Hh.Border"] = Border, ["Hh.InputBorder"] = InputBorder, ["Hh.Primary"] = Primary,
        ["Hh.PrimaryText"] = PrimaryText, ["Hh.OnPrimary"] = OnPrimary, ["Hh.Accent"] = Accent, ["Hh.Selection"] = SelectionBg,
        ["Hh.SelectionText"] = SelectionText, ["Hh.DisabledBg"] = DisabledBg, ["Hh.DisabledText"] = DisabledText, ["Hh.Danger"] = Danger,
        ["Hh.OnAccent"] = OnAccent,
        ["Hh.Success"] = Success, ["Hh.Warning"] = Warning, ["Hh.Info"] = Info,
        ["Hh.ScrollTrack"] = ScrollTrack, ["Hh.ScrollThumb"] = ScrollThumb, ["Hh.ScrollHover"] = ScrollHover,
        // Semantic design-token aliases (one DesignTokens layer resolved through DynamicResource).
        ["Hud.Txt.BgCanvas"] = Bg, ["Hud.Txt.BgSurface"] = Surface, ["Hud.Txt.BgElevated"] = Surface2,
        ["Hud.Txt.BorderSubtle"] = Border, ["Hud.Txt.TextPrimary"] = Text, ["Hud.Txt.TextSecondary"] = Muted,
        ["Hud.Txt.TextMuted"] = DisabledText, ["Hud.Txt.BrandPrimary"] = Primary, ["Hud.Txt.BrandHover"] = Accent,
        ["Hud.Txt.OnBrandText"] = OnPrimary, ["Hud.Txt.BrandText"] = PrimaryText,
        ["Hud.Txt.Success"] = Success, ["Hud.Txt.Warning"] = Warning, ["Hud.Txt.Danger"] = Danger, ["Hud.Txt.Info"] = Info,
        ["Hud.Txt.ScrollTrack"] = ScrollTrack, ["Hud.Txt.ScrollThumb"] = ScrollThumb, ["Hud.Txt.ScrollHover"] = ScrollHover,
    };
}

/// <summary>
/// The five factory appearance presets (Phase 2 simple mode). Colours are the authored spec values; the
/// palette engine still contrast-corrects every derived pair, so a preset can never ship unreadable text.
/// </summary>
public sealed record ThemePreset(string Id, string Name, string Description, ThemeDef Def, AppearanceMode Mode);

/// <summary>Factory presets shown as preview cards in AppearanceWindow's simple mode.</summary>
public static class ThemePresets
{
    public static IReadOnlyList<ThemePreset> All { get; } =
    [
        new("charcoal-gold", "فحمي ذهبي", "هوية المنصة الافتراضية: فحمي عميق ولمسة ذهبية.",
            new ThemeDef(), AppearanceMode.Dark),
        new("pure-day", "نهاري نقي", "فاتح وهادئ للمكاتب المضيئة والعمل النهاري الطويل.",
            new ThemeDef
            {
                Name = "نهاري نقي", IsDark = false,
                Background = "#F4F6F9", Surface = "#FFFFFF",
                Primary = "#E09112", Accent = "#B97E0D",
                Text = "#1B1D21", MutedText = "#5A616B", Border = "#D5D8DD"
            }, AppearanceMode.Light),
        new("warm-eye", "دافئ مريح للعين", "دافئ منخفض الإضاءة للعمل الليلي الطويل دون إجهاد البصر.",
            new ThemeDef
            {
                Name = "دافئ مريح للعين", IsDark = true,
                Background = "#181614", Surface = "#221F1B",
                Primary = "#E5A93C", Accent = "#C99535",
                Text = "#F2EDE4", MutedText = "#CFC6B8", Border = "#4A443B"
            }, AppearanceMode.Calm),
        new("institutional-blue", "أزرق مؤسسي", "أزرق هادئ برسمية المؤسسات والتقارير الرسمية.",
            new ThemeDef
            {
                Name = "أزرق مؤسسي", IsDark = true,
                Background = "#0D1522", Surface = "#152033",
                Primary = "#3B82F6", Accent = "#60A5FA",
                Text = "#E8EEF7", MutedText = "#A9BCD4", Border = "#2C3E55"
            }, AppearanceMode.Dark),
        new("high-contrast", "تباين عالٍ", "أقصى وضح ممكن: أسود نقي ونص أبيض وتمييز أصفر ساطع.",
            new ThemeDef
            {
                Name = "تباين عالٍ", IsDark = true,
                Background = "#000000", Surface = "#000000",
                Primary = "#FFD84D", Accent = "#FFD84D",
                Text = "#FFFFFF", MutedText = "#FFFFFF", Border = "#FFFFFF",
                InputBackground = "#000000", InputBorder = "#FFFFFF"
            }, AppearanceMode.HighContrast)
    ];

    /// <summary>Finds a preset by id (null when unknown).</summary>
    public static ThemePreset? ById(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
}
