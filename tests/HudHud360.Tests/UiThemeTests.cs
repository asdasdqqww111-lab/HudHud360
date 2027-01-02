using System.Text.RegularExpressions;
using System.Xml.Linq;
using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>
/// Readability / WCAG 2.2 AA checks of the central theme and static checks of Themes/Platform.xaml and the UI sources.
/// These are logic + static-analysis tests (they run on any OS). They do NOT render WPF; rendering on Windows is a
/// separate manual check documented in docs/UI-Report.md.
/// </summary>
[Trait("Category", "UITests")]
public class UiThemeTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }

    private static string AppDir => Path.Combine(Root(), "src", "HudHud360.App");

    private static void AssertAllPairsPass(ThemePalette p, string theme)
    {
        var fails = p.Pairs().Where(x => Contrast.Ratio(x.Fg, x.Bg) + 1e-9 < x.Min)
            .Select(x => $"{x.Use}: {x.Fg} على {x.Bg} = {Contrast.Ratio(x.Fg, x.Bg):F2} < {x.Min}").ToList();
        Assert.True(fails.Count == 0, $"{theme}: " + string.Join(" | ", fails));
    }

    [Fact]
    public void Wcag_ratio_matches_reference_values()
    {
        Assert.Equal(21.0, Contrast.Ratio("#000000", "#FFFFFF"), 2);
        Assert.Equal(1.0, Contrast.Ratio("#16181D", "#16181D"), 2);
        Assert.Equal(4.48, Contrast.Ratio("#777777", "#FFFFFF"), 2);   // the classic "just fails AA" gray
        Assert.True(Rgb.TryParse("#ABC", out var shortHex) && shortHex == new Rgb(0xAA, 0xBB, 0xCC));
        Assert.True(Rgb.TryParse("#80F5A623", out var argb) && argb == new Rgb(0xF5, 0xA6, 0x23));
        Assert.False(Rgb.TryParse("red", out _));
    }

    [Fact]
    public void Identity_palette_uses_the_exact_specified_colours_and_needs_no_correction()
    {
        var p = ThemePalette.From(ThemePalette.Identity());
        var expected = new Dictionary<string, string>
        {
            ["Hh.Bg"] = "#0C0E12", ["Hh.Surface"] = "#16181D", ["Hh.Input"] = "#20232A", ["Hh.Focus"] = "#292D35",
            ["Hh.Text"] = "#F5F5F5", ["Hh.Muted"] = "#A7A9AD", ["Hh.Primary"] = "#F5A623", ["Hh.Border"] = "#454A55",
            ["Hh.Selection"] = "#3A3020", ["Hh.SelectionText"] = "#FFFFFF", ["Hh.DisabledBg"] = "#30343C", ["Hh.DisabledText"] = "#B0B3B8",
        };
        var named = p.Named();
        foreach (var (k, v) in expected) Assert.Equal(v, named[k].Hex);
        Assert.Empty(p.Corrections);
        AssertAllPairsPass(p, "هوية هدهد الداكنة");
    }

    [Fact]
    public void Legacy_v1_default_theme_is_shown_with_the_new_identity()
    {
        var legacy = ThemePalette.From(ThemePalette.LegacyDefault()).Named();
        var identity = ThemePalette.From(ThemePalette.Identity()).Named();
        foreach (var (k, v) in identity) Assert.Equal(v, legacy[k]);
    }

    [Fact]
    public void Platform_light_theme_passes_every_pair()
    {
        AssertAllPairsPass(ThemePalette.From(ThemePalette.PlatformLight()), "المنصة الفاتحة");
    }

    [Theory]
    [InlineData("#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF", true)]   // white on white
    [InlineData("#111111", "#111111", "#111111", "#111111", "#111111", true)]   // dark on dark
    [InlineData("#EEEEEE", "#F5F5F5", "#DDDDDD", "#E0E0E0", "#FAFAFA", false)]  // light on light
    [InlineData("not-a-colour", "", "#12", "#GGGGGG", "#00000000", true)]    // garbage
    [InlineData("#FFFF00", "#00FFFF", "#FF00FF", "#FFFFFF", "#000000", false)] // clashing
    public void Any_user_theme_is_corrected_to_readable_colours(string primary, string bg, string surface, string text, string muted, bool dark)
    {
        var t = new ThemeDef { Name = "اختبار", Primary = primary, Accent = primary, Background = bg, Surface = surface, Text = text, MutedText = muted, Border = surface, IsDark = dark };
        var p = ThemePalette.From(t);
        AssertAllPairsPass(p, "سمة المستخدم");
    }

    [Fact]
    public void Two_hundred_random_themes_all_pass_after_correction()
    {
        var rnd = new Random(20261202);
        string C() => $"#{rnd.Next(0, 0x1000000):X6}";
        for (var i = 0; i < 200; i++)
        {
            var t = new ThemeDef { Primary = C(), Accent = C(), Background = C(), Surface = C(), Text = C(), MutedText = C(), Border = C(), IsDark = rnd.Next(2) == 0,
                InputBackground = rnd.Next(3) == 0 ? C() : null, SelectionBackground = rnd.Next(3) == 0 ? C() : null, DisabledBackground = rnd.Next(3) == 0 ? C() : null };
            AssertAllPairsPass(ThemePalette.From(t), $"عشوائية #{i}");
        }
    }

    // ---------------------------------------------------------------- Platform.xaml (static analysis)
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static XDocument PlatformXaml() => XDocument.Load(Path.Combine(AppDir, "Themes", "Platform.xaml"));

    [Fact]
    public void Platform_xaml_has_no_duplicate_keys_and_static_resources_are_defined_before_use()
    {
        var doc = PlatformXaml();
        var top = doc.Root!.Elements().ToList();
        var keys = top.Select(e => (string?)e.Attribute(X + "Key")).Where(k => k is not null && !k.StartsWith('{')).ToList();
        var dup = keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dup.Count == 0, "مفاتيح مكررة (تسبب انهيار التطبيق): " + string.Join(", ", dup));
        var implicitTypes = top.Where(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null).Select(e => (string)e.Attribute("TargetType")!).ToList();
        var dupTypes = implicitTypes.GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dupTypes.Count == 0, "أنماط ضمنية مكررة: " + string.Join(", ", dupTypes));

        var defined = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();
        var rx = new Regex(@"\{StaticResource\s+([^}\s]+)\}");
        foreach (var e in top)
        {
            foreach (var a in e.DescendantsAndSelf().Attributes())
                foreach (Match m in rx.Matches(a.Value))
                {
                    var k = m.Groups[1].Value;
                    if (k.StartsWith("{x:Type", StringComparison.Ordinal)) continue;
                    if (!defined.Contains(k) && !IsLocal(e, k)) problems.Add($"{k} مستخدم قبل تعريفه");
                }
            if ((string?)e.Attribute(X + "Key") is { } key) defined.Add(key);
            if (e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null) defined.Add("{x:Type " + (string)e.Attribute("TargetType")! + "}");
        }
        Assert.True(problems.Count == 0, string.Join(" | ", problems));
        static bool IsLocal(XElement scope, string key) => scope.Descendants().Any(d => (string?)d.Attribute(X + "Key") == key);
    }

    [Fact]
    public void Platform_xaml_fallback_brushes_equal_the_identity_palette()
    {
        var named = ThemePalette.From(ThemePalette.Identity()).Named();
        var brushes = PlatformXaml().Root!.Elements().Where(e => e.Name.LocalName == "SolidColorBrush")
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => ((string)e.Attribute("Color")!).ToUpperInvariant());
        var missing = named.Keys.Where(k => !brushes.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "مفاتيح غير معرفة في Platform.xaml: " + string.Join(", ", missing));
        var diff = named.Where(n => brushes[n.Key] != n.Value.Hex).Select(n => $"{n.Key}: xaml {brushes[n.Key]} ≠ {n.Value.Hex}").ToList();
        Assert.True(diff.Count == 0, string.Join(" | ", diff));
    }

    [Theory]
    [InlineData("Button"), InlineData("ToggleButton"), InlineData("TextBox"), InlineData("PasswordBox"), InlineData("RichTextBox")]
    [InlineData("CheckBox"), InlineData("RadioButton"), InlineData("ComboBox"), InlineData("ComboBoxItem"), InlineData("DatePicker"), InlineData("DatePickerTextBox")]
    [InlineData("Calendar"), InlineData("ContextMenu"), InlineData("MenuItem"), InlineData("Menu"), InlineData("ToolTip"), InlineData("ListBox"), InlineData("ListBoxItem")]
    [InlineData("ListView"), InlineData("ListViewItem"), InlineData("TreeView"), InlineData("TreeViewItem"), InlineData("TabControl"), InlineData("TabItem")]
    [InlineData("Expander"), InlineData("GroupBox"), InlineData("DataGrid"), InlineData("DataGridColumnHeader"), InlineData("DataGridRow"), InlineData("DataGridCell")]
    [InlineData("ScrollBar"), InlineData("GridSplitter"), InlineData("ProgressBar"), InlineData("Slider"), InlineData("Label")]
    public void Every_standard_control_has_a_themed_implicit_style(string type)
    {
        var styles = PlatformXaml().Root!.Elements().Where(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null).Select(e => (string)e.Attribute("TargetType")!);
        Assert.Contains(type, styles);
    }

    [Theory]
    [InlineData("Button"), InlineData("ToggleButton"), InlineData("TextBox"), InlineData("PasswordBox"), InlineData("CheckBox"), InlineData("RadioButton")]
    [InlineData("ComboBox"), InlineData("ComboBoxItem"), InlineData("DatePicker"), InlineData("MenuItem"), InlineData("ListBoxItem"), InlineData("ListViewItem")]
    [InlineData("TreeViewItem"), InlineData("TabItem"), InlineData("DataGridRow")]
    public void Interactive_controls_define_a_readable_disabled_state_without_opacity(string type)
    {
        var style = PlatformXaml().Root!.Elements().Single(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null && (string?)e.Attribute("TargetType") == type);
        var disabled = style.Descendants().Where(d => d.Name.LocalName == "Trigger" && (string?)d.Attribute("Property") == "IsEnabled" && (string?)d.Attribute("Value") == "False").ToList();
        Assert.True(disabled.Count > 0, $"{type}: لا توجد حالة معطل");
        Assert.Contains(disabled.SelectMany(d => d.Elements()), s => ((string?)s.Attribute("Value"))?.Contains("Hh.DisabledText", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(disabled.SelectMany(d => d.Elements()), s => (string?)s.Attribute("Property") == "Opacity");
    }

    [Fact]
    public void Platform_xaml_contains_no_scattered_colour_literals()
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Transparent", "Black" }; // shadow colour only
        var bad = PlatformXaml().Root!.Descendants()
            .Where(e => e.Name.LocalName is not ("SolidColorBrush" or "Color" or "DropShadowEffect"))
            .SelectMany(e => e.Attributes())
            .Where(a => Regex.IsMatch(a.Value, "^#[0-9A-Fa-f]{3,8}$") || (a.Name.LocalName is "Background" or "Foreground" or "Fill" or "Stroke" or "BorderBrush" && !a.Value.StartsWith('{') && !allowed.Contains(a.Value)))
            .Select(a => $"{a.Parent!.Name.LocalName}.{a.Name.LocalName}={a.Value}").ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    // ---------------------------------------------------------------- UI sources (static analysis)
    private static IEnumerable<(string File, string Text)> UiSources() =>
        Directory.GetFiles(AppDir, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            // printing renders onto paper with its own sizes (not screen UI)
            .Where(f => !f.EndsWith("SheetPrinter.cs", StringComparison.Ordinal) && !f.EndsWith("DocPrint.cs", StringComparison.Ordinal))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact]
    public void No_screen_text_is_smaller_than_12px()
    {
        var rx = new Regex(@"FontSize\s*=\s*""?(\d+(\.\d+)?)""?");
        var bad = UiSources().SelectMany(s => rx.Matches(s.Text).Where(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 12).Select(m => $"{s.File}: {m.Value}")).ToList();
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    [Fact]
    public void Drawing_text_helpers_clamp_to_the_minimum_font_size()
    {
        // helpers like Txt(dc, text, x, y, size) take the size as a parameter, so the FontSize= scan above cannot see them
        var decl = new Regex(@"\b(?:private|static|internal|public|TextBlock|FormattedText)[^;{=]*\bTxt\([^)]*\bsize\b[^)]*\)");
        var helpers = UiSources().SelectMany(s => decl.Matches(s.Text).Select(m => (s.File, Body: s.Text.Substring(m.Index, Math.Min(900, s.Text.Length - m.Index))))).ToList();
        Assert.True(helpers.Count >= 3, "عدد دوال الرسم المكتشفة: " + helpers.Count);
        var bad = helpers.Where(h => !h.Body.Contains("MinFontSize")).Select(h => h.File).ToList();
        Assert.True(bad.Count == 0, "دوال رسم نص لا تفرض الحد الأدنى للخط: " + string.Join(" | ", bad));
    }

    [Fact]
    public void Text_is_never_dimmed_with_opacity()
    {
        var rx = new Regex(@"new\s+(TextBlock|TextBox|Label)\s*\{[^}]*Opacity\s*=");
        var bad = UiSources().SelectMany(s => rx.Matches(s.Text).Select(m => $"{s.File}: {m.Value[..Math.Min(60, m.Value.Length)]}")).ToList();
        bad.AddRange(UiSources().Where(s => Regex.IsMatch(s.Text, @"\b(hint|label|text|title)\.Opacity\s*=\s*0\.", RegexOptions.IgnoreCase)).Select(s => s.File));
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    [Fact]
    public void Every_theme_resource_key_used_in_the_ui_exists()
    {
        var doc = PlatformXaml();
        var defined = new HashSet<string>(doc.Root!.Elements().Select(e => (string?)e.Attribute(X + "Key")).OfType<string>(), StringComparer.Ordinal);
        // Icon geometries live in Icons.xaml (merged into the same application resources at runtime)
        var iconsDoc = XDocument.Load(Path.Combine(AppDir, "Themes", "Icons.xaml"));
        foreach (var e in iconsDoc.Root!.Elements())
            if ((string?)e.Attribute(X + "Key") is { } ik) defined.Add(ik);
        foreach (var k in ThemePalette.From(ThemePalette.Identity()).Named().Keys) defined.Add(k);
        var rx = new Regex(@"""((?:Hh|Hud)\.[A-Za-z0-9.]+)""|Resource ((?:Hh|Hud)\.[A-Za-z0-9.]+)\}");
        var used = UiSources().SelectMany(s => rx.Matches(s.Text).Select(m => (s.File, Key: m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)));
        // trailing-dot captures are concatenation prefixes (UiKit.Icon builds "Hh.Icon." + name), not key usages
        var missing = used.Where(u => !u.Key.EndsWith(".", StringComparison.Ordinal) && !defined.Contains(u.Key)).Select(u => $"{u.File}: {u.Key}").Distinct().ToList();
        Assert.True(missing.Count == 0, "مفاتيح سمة غير معرفة (تظهر كعنصر بلا لون): " + string.Join(" | ", missing));
    }
}
