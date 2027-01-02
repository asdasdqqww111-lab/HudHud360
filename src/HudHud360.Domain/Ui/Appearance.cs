using System.Text.Json;
using System.Text.Json.Serialization;

namespace HudHud360.Domain.Ui;

/// <summary>Platform appearance modes offered by the Appearance &amp; UI Customization screen.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppearanceMode { Dark, Light, Custom, HighContrast, Calm }

/// <summary>Interface density: Comfortable (roomy), Standard, Compact (dense grids/lists).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UiDensity { Comfortable, Standard, Compact }

/// <summary>What fills window backgrounds behind the themed surfaces.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppearanceBackgroundKind { Color, Gradient, Image }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppearanceGradientDirection { LeftToRight, TopToBottom, Diagonal }

public sealed class AppearanceHistoryEntry
{
    public string At { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>
/// The user's platform appearance customization: a versioned, plain-data document (design tokens only — never code).
/// Stored separately from every system database (<c>appearance.json</c> + a <c>Themes</c> folder under the platform
/// root) so it survives reinstalls via the platform data folder and can be imported/exported safely.
/// Conversion to <see cref="ThemeDef"/> is total: every value is clamped/validated first, and the resulting palette
/// still passes through the existing WCAG contrast correction in <see cref="ThemePalette.From"/> — a customization
/// can therefore restyle the whole platform but can never make text unreadable.
/// </summary>
/// <summary>
/// The polarity tokens of one display mode (backgrounds, text, borders and the optional input/selection
/// tokens). Switching Dark↔Light↔HighContrast remembers each mode's set here, so a mode toggle changes only
/// the polarity family while every other customization stays exactly as the user saved it — and toggling back
/// restores the precise previous shades instead of factory defaults.
/// </summary>
public sealed class AppearancePolarity
{
    public string Background { get; set; } = "";
    public string Surface { get; set; } = "";
    public string Text { get; set; } = "";
    public string MutedText { get; set; } = "";
    public string Border { get; set; } = "";
    public string? InputBackground { get; set; }
    public string? FocusBackground { get; set; }
    public string? SelectionBackground { get; set; }
    public string? SelectionText { get; set; }
    public string? DisabledBackground { get; set; }
    public string? DisabledText { get; set; }
    public string? InputBorder { get; set; }
    public string BgStart { get; set; } = "";
    public string BgEnd { get; set; } = "";

    public AppearancePolarity Clone() => new()
    {
        Background = Background, Surface = Surface, Text = Text, MutedText = MutedText, Border = Border,
        InputBackground = InputBackground, FocusBackground = FocusBackground,
        SelectionBackground = SelectionBackground, SelectionText = SelectionText,
        DisabledBackground = DisabledBackground, DisabledText = DisabledText, InputBorder = InputBorder,
        BgStart = BgStart, BgEnd = BgEnd
    };
}

public sealed class AppearancePrefs
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public AppearanceMode Mode { get; set; } = AppearanceMode.Dark;
    public string Name { get; set; } = "مظهر مخصص";

    // core colour tokens (map 1:1 onto ThemeDef)
    public string Primary { get; set; } = "#F5A623";
    public string Accent { get; set; } = "#FFB83D";
    public string Background { get; set; } = "#0C0E12";
    public string Surface { get; set; } = "#16181D";
    public string Text { get; set; } = "#F5F5F5";
    public string MutedText { get; set; } = "#A7A9AD";
    public string Border { get; set; } = "#454A55";
    public string? InputBackground { get; set; }
    public string? FocusBackground { get; set; }
    public string? SelectionBackground { get; set; }
    public string? SelectionText { get; set; }
    public string? DisabledBackground { get; set; }
    public string? DisabledText { get; set; }
    public string? InputBorder { get; set; }

    // status accents: stored and used by the live preview; the application palette derives its own
    // contrast-checked status colours in ThemePalette.From (packaged values stay readable everywhere).
    public string Danger { get; set; } = "#FF6B6B";
    public string Success { get; set; } = "#4CC38A";
    public string Warning { get; set; } = "#FFC14D";
    public string Info { get; set; } = "#6CB4FF";

    // typography (family/size map onto ThemeDef; weight is a preview token kept for the customization document)
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 14;
    public string FontWeight { get; set; } = "Normal";
    /// <summary>Accessibility multiplier applied on top of <see cref="FontSize"/> (0.85–1.6).</summary>
    public double TextScale { get; set; } = 1;

    // shape & spacing (map onto ThemeDef/DesignMetrics)
    public double CornerRadius { get; set; } = 8;
    public double Spacing { get; set; } = 8;
    public bool Shadows { get; set; } = true;
    public UiDensity Density { get; set; } = UiDensity.Standard;

    // background fill behind surfaces
    public AppearanceBackgroundKind BackgroundKind { get; set; } = AppearanceBackgroundKind.Color;
    public string BgStart { get; set; } = "#0C0E12";
    public string BgEnd { get; set; } = "#16181D";
    public AppearanceGradientDirection BgDirection { get; set; } = AppearanceGradientDirection.Diagonal;
    public string? BgImagePath { get; set; }
    public double BgOpacity { get; set; } = 1;
    public string BgStretch { get; set; } = "UniformToFill";

    // motion & misc tokens
    public bool Motion { get; set; } = true;
    public double MotionSpeed { get; set; } = 1;
    public bool ReduceMotion { get; set; }
    public double IconScale { get; set; } = 1;
    public double SidebarWidth { get; set; } = 240;

    public string? ActiveTheme { get; set; }
    public List<AppearanceHistoryEntry> History { get; set; } = [];

    // Per-mode remembered polarity tokens (see AppearancePolarity). Null = never customized for that mode;
    // the factory polarity of the mode is used until the user makes (and saves) their own shades for it.
    public AppearancePolarity? DarkPolarity { get; set; }
    public AppearancePolarity? LightPolarity { get; set; }
    public AppearancePolarity? ContrastPolarity { get; set; }
    public AppearancePolarity? CalmPolarity { get; set; }

    public AppearancePrefs Clone() => AppearanceJson.Deserialize(AppearanceJson.Serialize(this));

    /// <summary>Dark or light, decided by the actual background so artwork and defaults follow the chosen colours.</summary>
    public bool IsDarkEffective
    {
        get
        {
            if (Mode == AppearanceMode.Light) return false;
            var bg = Rgb.Parse(Background, new Rgb(0x0C, 0x0E, 0x12));
            return bg.Luminance < 0.35;
        }
    }

    public static double DensityFactor(UiDensity d) => d switch
    {
        UiDensity.Comfortable => 1.3,
        UiDensity.Compact => 0.78,
        _ => 1.0
    };

    /// <summary>The factory defaults for a mode (colours of the built-in identities; user's font/spacing kept by callers).</summary>
    public static AppearancePrefs ForMode(AppearanceMode mode)
    {
        var p = new AppearancePrefs { Mode = mode };
        switch (mode)
        {
            case AppearanceMode.Light:
                var l = ThemeDef.Light();
                p.Primary = l.Primary; p.Accent = l.Accent; p.Background = l.Background; p.Surface = l.Surface;
                p.Text = l.Text; p.MutedText = l.MutedText; p.Border = l.Border;
                p.Danger = "#C01F1F"; p.Success = "#1E7A46"; p.Warning = "#8A5A00"; p.Info = "#1B5FA8";
                p.BgStart = l.Background; p.BgEnd = "#FFFFFF";
                break;
            case AppearanceMode.HighContrast:
                var h = ThemePalette.HighContrast(true);
                p.Primary = h.Primary; p.Accent = h.Accent; p.Background = h.Background; p.Surface = h.Surface;
                p.Text = h.Text; p.MutedText = h.MutedText; p.Border = h.Border;
                p.InputBackground = h.InputBackground; p.FocusBackground = h.FocusBackground;
                p.SelectionBackground = h.SelectionBackground; p.SelectionText = h.SelectionText;
                p.DisabledBackground = h.DisabledBackground; p.DisabledText = h.DisabledText; p.InputBorder = h.InputBorder;
                p.BgStart = h.Background; p.BgEnd = h.Surface;
                break;
            case AppearanceMode.Calm:
                p.Primary = "#7FB3D5"; p.Accent = "#A9CCE3"; p.Background = "#0E1216"; p.Surface = "#161C22";
                p.Text = "#E8ECF0"; p.MutedText = "#9FB0BE"; p.Border = "#33414D";
                p.BgStart = "#0E1216"; p.BgEnd = "#161C22";
                break;
            default: // Dark & Custom start from the HudHud identity
                break;
        }
        return p;
    }

    /// <summary>Copies only the colour tokens (used when switching mode while keeping the user's sizes/fonts).</summary>
    public void CopyColorsFrom(AppearancePrefs other)
    {
        Primary = other.Primary; Accent = other.Accent; Background = other.Background; Surface = other.Surface;
        Text = other.Text; MutedText = other.MutedText; Border = other.Border;
        InputBackground = other.InputBackground; FocusBackground = other.FocusBackground;
        SelectionBackground = other.SelectionBackground; SelectionText = other.SelectionText;
        DisabledBackground = other.DisabledBackground; DisabledText = other.DisabledText; InputBorder = other.InputBorder;
        Danger = other.Danger; Success = other.Success; Warning = other.Warning; Info = other.Info;
        BgStart = other.BgStart; BgEnd = other.BgEnd;
    }

    private AppearancePolarity? PolarityBucket(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Dark => DarkPolarity,
        AppearanceMode.Light => LightPolarity,
        AppearanceMode.HighContrast => ContrastPolarity,
        AppearanceMode.Calm => CalmPolarity,
        _ => null
    };

    private void SetPolarityBucket(AppearanceMode mode, AppearancePolarity value)
    {
        switch (mode)
        {
            case AppearanceMode.Dark: DarkPolarity = value; break;
            case AppearanceMode.Light: LightPolarity = value; break;
            case AppearanceMode.HighContrast: ContrastPolarity = value; break;
            case AppearanceMode.Calm: CalmPolarity = value; break;
        }
    }

    /// <summary>Snapshots the current polarity tokens (the live Background..BgEnd family).</summary>
    public AppearancePolarity CapturePolarity() => new()
    {
        Background = Background, Surface = Surface, Text = Text, MutedText = MutedText, Border = Border,
        InputBackground = InputBackground, FocusBackground = FocusBackground,
        SelectionBackground = SelectionBackground, SelectionText = SelectionText,
        DisabledBackground = DisabledBackground, DisabledText = DisabledText, InputBorder = InputBorder,
        BgStart = BgStart, BgEnd = BgEnd
    };

    /// <summary>Writes a polarity set onto the live tokens. Identity colours and all non-colour tokens are untouched.</summary>
    public void ApplyPolarity(AppearancePolarity polarity)
    {
        Background = polarity.Background; Surface = polarity.Surface; Text = polarity.Text;
        MutedText = polarity.MutedText; Border = polarity.Border;
        InputBackground = polarity.InputBackground; FocusBackground = polarity.FocusBackground;
        SelectionBackground = polarity.SelectionBackground; SelectionText = polarity.SelectionText;
        DisabledBackground = polarity.DisabledBackground; DisabledText = polarity.DisabledText;
        InputBorder = polarity.InputBorder; BgStart = polarity.BgStart; BgEnd = polarity.BgEnd;
    }

    /// <summary>
    /// Switches the display mode without ever discarding a customization. The current mode's polarity tokens
    /// are remembered per mode; the target mode's remembered tokens (or its factory polarity on first visit)
    /// become live. Brand/status colours, fonts, sizes, spacing, radius, density, shadows and motion always
    /// carry over untouched, so toggling Dark→Light→Dark restores the exact previous look. A Custom look is
    /// remembered under its own polarity family (dark or light by its actual background).
    /// </summary>
    public void SwitchMode(AppearanceMode mode)
    {
        if (mode == Mode) return;
        var home = Mode == AppearanceMode.Custom
            ? (IsDarkEffective ? AppearanceMode.Dark : AppearanceMode.Light)
            : Mode;
        SetPolarityBucket(home, CapturePolarity());
        Mode = mode;
        if (mode == AppearanceMode.Custom) return; // the live tokens already are the custom set
        ApplyPolarity(PolarityBucket(mode) ?? ForMode(mode).CapturePolarity());
    }

    /// <summary>Resolves to the theme definition the platform consumes. Assumes sanitized values (see validator).</summary>
    public ThemeDef ToThemeDef() => new()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "مظهر مخصص" : Name,
        IsDark = IsDarkEffective,
        Primary = Primary, Accent = Accent, Background = Background, Surface = Surface,
        Text = Text, MutedText = MutedText, Border = Border,
        InputBackground = InputBackground, FocusBackground = FocusBackground,
        SelectionBackground = SelectionBackground, SelectionText = SelectionText,
        DisabledBackground = DisabledBackground, DisabledText = DisabledText, InputBorder = InputBorder,
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? "Segoe UI" : FontFamily,
        FontSize = Math.Clamp(FontSize * TextScale, 9, 32),
        CornerRadius = Math.Clamp(CornerRadius, 0, 24),
        Spacing = Math.Clamp(Spacing * DensityFactor(Density), 4, 20),
        Shadows = Shadows
    };

    public string ToJson() => AppearanceJson.Serialize(this);

    public void AddHistory(string text)
    {
        History.Add(new AppearanceHistoryEntry { At = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Text = text });
        if (History.Count > 60) History.RemoveRange(0, History.Count - 60);
    }
}

public static class AppearanceJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(AppearancePrefs p) => JsonSerializer.Serialize(p, Options);
    public static AppearancePrefs Deserialize(string json) =>
        JsonSerializer.Deserialize<AppearancePrefs>(json, Options)
        ?? throw new FormatException("تعذر قراءة إعدادات المظهر.");
}

/// <summary>
/// Validates/sanitizes a customization document: invalid colours fall back per-token with an Arabic issue note,
/// numbers are clamped to safe ranges (nothing may shrink a control below usability), and a missing/unsupported/
/// oversized background image degrades to a plain colour instead of breaking the UI.
/// </summary>
public static class AppearanceValidator
{
    public const double MaxImageBytes = 10 * 1024 * 1024;
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    public static AppearancePrefs Sanitize(AppearancePrefs p, List<string> issues)
    {
        static string Color(string? value, string fallback, string label, List<string> issues)
        {
            if (Rgb.TryParse(value, out var c)) return c.Hex;
            issues.Add($"لون «{label}» غير صالح ({value}) — أُعيد إلى القيمة الاحتياطية {fallback}.");
            return fallback;
        }
        static string? OptionalColor(string? value, string? fallback, string label, List<string> issues)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (Rgb.TryParse(value, out var c)) return c.Hex;
            issues.Add($"لون «{label}» غير صالح ({value}) — أُلغي التخصيص وعاد إلى الاشتقاق التلقائي.");
            return fallback;
        }
        static double Num(double value, double fallback, double min, double max, string label, List<string> issues)
        {
            if (!double.IsFinite(value)) { issues.Add($"قيمة «{label}» غير عددية — أُعيدت إلى {fallback}."); return fallback; }
            var c = Math.Clamp(value, min, max);
            if (c != value) issues.Add($"قيمة «{label}» خارج النطاق الآمن — قُصّت إلى {c}.");
            return c;
        }

        p.Version = AppearancePrefs.CurrentVersion;
        p.Primary = Color(p.Primary, "#F5A623", "اللون الرئيسي", issues);
        p.Accent = Color(p.Accent, "#FFB83D", "لون التمييز", issues);
        p.Background = Color(p.Background, "#0C0E12", "الخلفية العامة", issues);
        p.Surface = Color(p.Surface, "#16181D", "الأسطح والبطاقات", issues);
        p.Text = Color(p.Text, "#F5F5F5", "النص الأساسي", issues);
        p.MutedText = Color(p.MutedText, "#A7A9AD", "النص الثانوي", issues);
        p.Border = Color(p.Border, "#454A55", "الحدود العامة", issues);
        p.Danger = Color(p.Danger, "#FF6B6B", "الخطر", issues);
        p.Success = Color(p.Success, "#4CC38A", "النجاح", issues);
        p.Warning = Color(p.Warning, "#FFC14D", "التحذير", issues);
        p.Info = Color(p.Info, "#6CB4FF", "المعلومات", issues);
        p.BgStart = Color(p.BgStart, p.Background, "بداية التدرج", issues);
        p.BgEnd = Color(p.BgEnd, p.Surface, "نهاية التدرج", issues);
        p.InputBackground = OptionalColor(p.InputBackground, null, "خلفية الحقول", issues);
        p.FocusBackground = OptionalColor(p.FocusBackground, null, "خلفية التركيز", issues);
        p.SelectionBackground = OptionalColor(p.SelectionBackground, null, "خلفية التحديد", issues);
        p.SelectionText = OptionalColor(p.SelectionText, null, "نص التحديد", issues);
        p.DisabledBackground = OptionalColor(p.DisabledBackground, null, "خلفية المعطّل", issues);
        p.DisabledText = OptionalColor(p.DisabledText, null, "نص المعطّل", issues);
        p.InputBorder = OptionalColor(p.InputBorder, null, "حدود الحقول", issues);

        void Polarity(AppearancePolarity? bucket, AppearanceMode mode, string label)
        {
            if (bucket is null) return;
            var f = AppearancePrefs.ForMode(mode);
            bucket.Background = Color(bucket.Background, f.Background, label + " — الخلفية", issues);
            bucket.Surface = Color(bucket.Surface, f.Surface, label + " — الأسطح", issues);
            bucket.Text = Color(bucket.Text, f.Text, label + " — النص الأساسي", issues);
            bucket.MutedText = Color(bucket.MutedText, f.MutedText, label + " — النص الثانوي", issues);
            bucket.Border = Color(bucket.Border, f.Border, label + " — الحدود", issues);
            bucket.BgStart = Color(bucket.BgStart, f.BgStart, label + " — بداية التدرج", issues);
            bucket.BgEnd = Color(bucket.BgEnd, f.BgEnd, label + " — نهاية التدرج", issues);
            bucket.InputBackground = OptionalColor(bucket.InputBackground, null, label + " — خلفية الحقول", issues);
            bucket.FocusBackground = OptionalColor(bucket.FocusBackground, null, label + " — خلفية التركيز", issues);
            bucket.SelectionBackground = OptionalColor(bucket.SelectionBackground, null, label + " — خلفية التحديد", issues);
            bucket.SelectionText = OptionalColor(bucket.SelectionText, null, label + " — نص التحديد", issues);
            bucket.DisabledBackground = OptionalColor(bucket.DisabledBackground, null, label + " — خلفية المعطّل", issues);
            bucket.DisabledText = OptionalColor(bucket.DisabledText, null, label + " — نص المعطّل", issues);
            bucket.InputBorder = OptionalColor(bucket.InputBorder, null, label + " — حدود الحقول", issues);
        }
        Polarity(p.DarkPolarity, AppearanceMode.Dark, "قطبية الوضع الداكن المحفوظة");
        Polarity(p.LightPolarity, AppearanceMode.Light, "قطبية الوضع الفاتح المحفوظة");
        Polarity(p.ContrastPolarity, AppearanceMode.HighContrast, "قطبية التباين العالي المحفوظة");
        Polarity(p.CalmPolarity, AppearanceMode.Calm, "قطبية الوضع المريح المحفوظة");

        if (string.IsNullOrWhiteSpace(p.FontFamily) || p.FontFamily.Trim().Length > 80)
        {
            issues.Add("اسم الخط غير صالح — عاد إلى Segoe UI (الخطوط غير المتوفرة تُستبدل تلقائيًا بخط بديل من ويندوز).");
            p.FontFamily = "Segoe UI";
        }
        else p.FontFamily = p.FontFamily.Trim();
        if (p.FontWeight is not ("Normal" or "SemiBold" or "Bold")) p.FontWeight = "Normal";

        p.FontSize = Num(p.FontSize, 14, 10, 24, "حجم الخط", issues);
        p.TextScale = Num(p.TextScale, 1, 0.85, 1.6, "مقياس النص", issues);
        p.CornerRadius = Num(p.CornerRadius, 8, 0, 24, "انحناء الزوايا", issues);
        p.Spacing = Num(p.Spacing, 8, 4, 20, "المسافات", issues);
        p.BgOpacity = Num(p.BgOpacity, 1, 0.15, 1, "عتامة الخلفية", issues);
        p.MotionSpeed = Num(p.MotionSpeed, 1, 0.25, 3, "سرعة الحركة", issues);
        p.IconScale = Num(p.IconScale, 1, 0.7, 1.8, "حجم الأيقونات", issues);
        p.SidebarWidth = Num(p.SidebarWidth, 240, 180, 420, "عرض الشريط الجانبي", issues);
        if (p.BgStretch is not ("None" or "Fill" or "Uniform" or "UniformToFill"))
            p.BgStretch = "UniformToFill";

        if (p.BackgroundKind == AppearanceBackgroundKind.Image)
        {
            var problem = ImageProblem(p.BgImagePath);
            if (problem is not null)
            {
                issues.Add($"تعذّرت خلفية الصورة: {problem} — عادت الخلفية إلى اللون الموحّد بأمان.");
                p.BackgroundKind = AppearanceBackgroundKind.Color;
                p.BgImagePath = null;
            }
        }
        else if (p.BackgroundKind != AppearanceBackgroundKind.Color && p.BackgroundKind != AppearanceBackgroundKind.Gradient)
            p.BackgroundKind = AppearanceBackgroundKind.Color;

        return p;
    }

    /// <summary>Why an image cannot be used as a background, or null when it can (exists, supported, within size).</summary>
    public static string? ImageProblem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "لم يُختر ملف صورة.";
        if (!File.Exists(path)) return "الملف غير موجود على هذا الجهاز.";
        var ext = Path.GetExtension(path);
        if (!ImageExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return "نوع الملف غير مدعوم (PNG/JPG/BMP فقط).";
        try
        {
            if (new FileInfo(path).Length > MaxImageBytes) return "حجم الصورة يتجاوز 10MB.";
        }
        catch (Exception ex) { return ex.Message; }
        return null;
    }

    /// <summary>Human-readable contrast warnings for the stored colours (before the palette's automatic correction).</summary>
    public static List<string> ContrastWarnings(AppearancePrefs p)
    {
        var warnings = new List<string>();
        void Check(string fgHex, string bgHex, string label)
        {
            var ratio = Contrast.Ratio(fgHex, bgHex);
            if (ratio < Contrast.Text)
                warnings.Add($"{label}: التباين الحالي {ratio:0.0}:1 أقل من الحد الأدنى 4.5:1 — ستُصحَّح الألوان تلقائيًا عند التطبيق، أو استخدم «إصلاح التباين الآمن».");
        }
        Check(p.Text, p.Background, "النص الأساسي على الخلفية");
        Check(p.Text, p.Surface, "النص الأساسي على الأسطح/البطاقات");
        Check(p.MutedText, p.Surface, "النص الثانوي على الأسطح");
        Check(p.SelectionText ?? "#FFFFFF", p.SelectionBackground ?? p.Primary, "نص التحديد");
        return warnings;
    }

    /// <summary>Moves text colours to the nearest shades that truly reach 4.5:1 (the pre-palette safety fix).</summary>
    public static void EnsureSafeContrast(AppearancePrefs p)
    {
        var bg = Rgb.Parse(p.Background, Rgb.Black);
        var surface = Rgb.Parse(p.Surface, Rgb.Black);
        p.Text = Contrast.Ensure(Rgb.Parse(p.Text, Rgb.White), Contrast.Text, bg, surface).Hex;
        p.MutedText = Contrast.Ensure(Rgb.Parse(p.MutedText, Rgb.White), Contrast.Text, bg, surface).Hex;
        if (p.SelectionText is not null)
            p.SelectionText = Contrast.Ensure(Rgb.Parse(p.SelectionText, Rgb.White), Contrast.Text,
                Rgb.Parse(p.SelectionBackground ?? p.Primary, Rgb.Black)).Hex;
    }
}

/// <summary>The shipped preset themes. They are appearance settings only — no data, no templates, no code.
/// Built-ins can be reset by re-applying the preset; only user themes (files under <c>Themes/</c>) can be deleted.</summary>
public static class AppearanceThemes
{
    public sealed record Preset(string Id, string Name, AppearancePrefs Prefs);

    public static IReadOnlyList<Preset> Builtin = new List<Preset>
    {
        new("hudhud-classic", "HudHud Classic (الفحمي الذهبي)", AppearancePrefs.ForMode(AppearanceMode.Dark)),
        new("hudhud-dark", "HudHud Dark", new AppearancePrefs { Mode = AppearanceMode.Dark, Name = "HudHud Dark", Primary = "#E8B33D", Accent = "#F2C14E", Background = "#0B0D10", Surface = "#12151A", Text = "#F2F2F2", MutedText = "#9AA0A8", Border = "#3A4048", BgStart = "#0B0D10", BgEnd = "#12151A" }),
        new("hudhud-light", "HudHud Light", AppearancePrefs.ForMode(AppearanceMode.Light)),
        new("hudhud-gold", "HudHud Gold", new AppearancePrefs { Mode = AppearanceMode.Dark, Name = "HudHud Gold", Primary = "#C9A227", Accent = "#E3C35A", Background = "#141007", Surface = "#1E180B", Text = "#FAF3DC", MutedText = "#CBBE97", Border = "#5A4A22", BgStart = "#141007", BgEnd = "#1E180B" }),
        new("hudhud-graphite", "HudHud Graphite", new AppearancePrefs { Mode = AppearanceMode.Dark, Name = "HudHud Graphite", Primary = "#B9C4CE", Accent = "#D7E3EE", Background = "#17181A", Surface = "#202124", Text = "#F1F3F4", MutedText = "#AEB4BC", Border = "#45484D", BgStart = "#17181A", BgEnd = "#202124" }),
        new("hudhud-blue", "HudHud Blue", new AppearancePrefs { Mode = AppearanceMode.Dark, Name = "HudHud Blue", Primary = "#4EA1FF", Accent = "#7AB8FF", Background = "#0B1220", Surface = "#111C33", Text = "#EAF2FF", MutedText = "#A8BEDD", Border = "#2E4A75", BgStart = "#0B1220", BgEnd = "#111C33" }),
        new("hudhud-emerald", "HudHud Emerald", new AppearancePrefs { Mode = AppearanceMode.Dark, Name = "HudHud Emerald", Primary = "#2FBF8F", Accent = "#5FD6AC", Background = "#071410", Surface = "#0D2019", Text = "#E9FBF3", MutedText = "#A5CDB9", Border = "#24503F", BgStart = "#071410", BgEnd = "#0D2019" }),
        new("hudhud-high-contrast", "HudHud High Contrast", AppearancePrefs.ForMode(AppearanceMode.HighContrast)),
        new("hudhud-calm", "HudHud Calm (مريح للعين)", AppearancePrefs.ForMode(AppearanceMode.Calm)),
        new("hudhud-minimal", "HudHud Minimal", new AppearancePrefs { Mode = AppearanceMode.Light, Name = "HudHud Minimal", Primary = "#1B1D21", Accent = "#1B1D21", Background = "#FFFFFF", Surface = "#F7F7F7", Text = "#1B1D21", MutedText = "#5A616B", Border = "#D5D8DD", Danger = "#C01F1F", Success = "#1E7A46", Warning = "#8A5A00", Info = "#1B5FA8", BgStart = "#FFFFFF", BgEnd = "#F7F7F7" }),
    };

    public static Preset? FindBuiltin(string id) => Builtin.FirstOrDefault(b => b.Id == id);
}

/// <summary>
/// File storage for the customization document and user themes, entirely local:
/// <c>{root}/appearance.json</c> and <c>{root}/Themes/*.hh-theme.json</c>. Saves are atomic (temp + replace);
/// a corrupt file is backed up aside and defaults are used — the application never fails to start over appearance.
/// Imported files are parsed as data only (size-capped, unknown fields ignored, values sanitized); nothing in them
/// is ever executed and they cannot carry permissions or business data.
/// </summary>
public static class AppearanceStore
{
    public const string FileName = "appearance.json";
    public const string ThemesFolderName = "Themes";
    public const int MaxImportBytes = 512 * 1024;

    public static string PrefsPath(string root) => Path.Combine(root, FileName);
    public static string ThemesFolder(string root) => Path.Combine(root, ThemesFolderName);

    /// <summary>Loads the saved customization, or null when none was ever saved. Corrupt files yield defaults (+) a backup copy and the <paramref name="issues"/> note.</summary>
    public static AppearancePrefs? LoadIfExists(string root, List<string>? issues = null)
    {
        var path = PrefsPath(root);
        if (!File.Exists(path)) return null;
        try
        {
            var json = File.ReadAllText(path);
            var prefs = AppearanceJson.Deserialize(json);
            return AppearanceValidator.Sanitize(prefs, issues ?? new List<string>());
        }
        catch (Exception ex)
        {
            try
            {
                var backup = Path.Combine(root, $"appearance.corrupt-{DateTime.Now:yyyyMMddHHmmss}.json");
                File.Copy(path, backup, overwrite: true);
                issues?.Add($"ملف المظهر الحالي تالف ولم يُقرأ ({ex.Message}). حُفظت نسخة منه في {backup} وعادت المنصة إلى المظهر الافتراضي الآمن.");
            }
            catch { issues?.Add("ملف المظهر الحالي تالف ولم يُقرأ — عادت المنصة إلى المظهر الافتراضي الآمن."); }
            return AppearancePrefs.ForMode(AppearanceMode.Dark);
        }
    }

    public static AppearancePrefs LoadOrDefault(string root, List<string>? issues = null) =>
        LoadIfExists(root, issues) ?? AppearancePrefs.ForMode(AppearanceMode.Dark);

    public static void Save(string root, AppearancePrefs prefs)
    {
        Directory.CreateDirectory(root);
        var clean = AppearanceValidator.Sanitize(prefs.Clone(), new List<string>());
        var tmp = PrefsPath(root) + ".tmp";
        File.WriteAllText(tmp, clean.ToJson());
        File.Move(tmp, PrefsPath(root), overwrite: true);
    }

    public static bool DeleteSaved(string root)
    {
        var path = PrefsPath(root);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 60) cleaned = cleaned[..60];
        return string.IsNullOrWhiteSpace(cleaned) ? "theme" : cleaned;
    }

    public static string ThemePath(string root, string themeName) =>
        Path.Combine(ThemesFolder(root), SafeFileName(themeName) + ".hh-theme.json");

    public static string SaveCustomTheme(string root, AppearancePrefs prefs, string themeName)
    {
        Directory.CreateDirectory(ThemesFolder(root));
        var copy = prefs.Clone();
        copy.Name = themeName;
        copy.ActiveTheme = themeName;
        var clean = AppearanceValidator.Sanitize(copy, new List<string>());
        var path = ThemePath(root, themeName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, clean.ToJson());
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>Names of user themes (built-in presets are never listed here and can never be deleted through the store).</summary>
    public static List<string> ListCustomThemeNames(string root)
    {
        var folder = ThemesFolder(root);
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, "*.hh-theme.json")
            .Select(f => Path.GetFileName(f)[..^".hh-theme.json".Length])
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static AppearancePrefs? LoadCustomTheme(string root, string themeName)
    {
        var path = ThemePath(root, themeName);
        if (!File.Exists(path)) return null;
        return AppearanceValidator.Sanitize(AppearanceJson.Deserialize(File.ReadAllText(path)), new List<string>());
    }

    /// <summary>Deletes a user theme file. Returns false when no such user theme exists (built-ins are unreachable here).</summary>
    public static bool DeleteCustomTheme(string root, string themeName)
    {
        var path = ThemePath(root, themeName);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    /// <summary>Export envelope version: { SchemaVersion, Kind, Prefs }. Bare prefs documents (v1) still import.</summary>
    public const int ExportSchemaVersion = 2;

    /// <summary>Exports a theme as a documented, versioned envelope (pretty JSON).</summary>
    public static string ExportJson(AppearancePrefs prefs)
    {
        var inner = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(prefs.ToJson());
        var envelope = new Dictionary<string, object?>
        {
            ["SchemaVersion"] = ExportSchemaVersion,
            ["Kind"] = "hudhud-appearance",
            ["ExportedAt"] = DateTimeOffset.Now.ToString("O"),
            ["Prefs"] = inner
        };
        return System.Text.Json.JsonSerializer.Serialize(envelope, AppearanceJson.Options);
    }

    /// <summary>Parses an imported theme document as data only: size-capped, version-checked, unknown fields ignored, values sanitized. Corrupt input is rejected with an Arabic message — never partially applied.</summary>
    public static AppearancePrefs ImportJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new FormatException("ملف السمة فارغ.");
        if (json.Length > MaxImportBytes) throw new FormatException("ملف السمة يتجاوز الحجم الأقصى المسموح (512KB).");
        AppearancePrefs prefs;
        try
        {
            var innerJson = UnwrapEnvelope(json);
            prefs = AppearanceJson.Deserialize(innerJson);
        }
        catch (FormatException) { throw; }
        catch (Exception ex) { throw new FormatException($"تعذر قراءة ملف السمة: {ex.Message}", ex); }
        return AppearanceValidator.Sanitize(prefs, new List<string>());
    }

    private static string UnwrapEnvelope(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("SchemaVersion", out var versionEl))
            return json; // legacy bare-prefs document
        if (versionEl.ValueKind != System.Text.Json.JsonValueKind.Number || !versionEl.TryGetInt32(out var version))
            throw new FormatException("إصدار ملف السمة غير صالح (SchemaVersion).");
        if (version > ExportSchemaVersion)
            throw new FormatException($"إصدار ملف السمة ({version}) أحدث من المدعوم ({ExportSchemaVersion}). حدّث البرنامج ثم حاول الاستيراد مجددًا.");
        if (!root.TryGetProperty("Prefs", out var prefsEl) || prefsEl.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new FormatException("ملف السمة لا يحتوي على إعدادات صالحة (Prefs مفقود).");
        return prefsEl.GetRawText();
    }
}
