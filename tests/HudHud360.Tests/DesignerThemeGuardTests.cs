using System.Text.RegularExpressions;
using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>
/// Regression guards for three field defects found in the report designer / theming round:
///   P1 — opening the advanced report designer crashed with "Cannot call this method on the Empty Rect"
///        (hit-testing inflated Rect.Empty before the first asynchronous render completed);
///   P2 — system-template names rendered black on dark in night mode (content foreground left to
///        inheritance through ListBox/ListView item templates instead of an explicit TemplateBinding);
///   P3 — appearance colour edits were silently wiped: editing a colour kept a built-in Mode, so the
///        Settings dark/light toggles rewrote the saved colours with factory bases.
/// The App project is not referenced here, so — like UiThemeTests — these pin the invariants in the
/// shipped sources/XAML; the Windows CI compiles them and runs the full suite.
/// </summary>
[Trait("Category", "UITests")]
public sealed class DesignerThemeGuardTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("HudHud360.sln");
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    private static string DesignSurface => Read("src", "HudHud360.App", "ReportStudio", "DesignSurface.cs");
    private static string DesignerView => Read("src", "HudHud360.App", "ReportStudio", "DesignerView.cs");
    private static string PreviewView => Read("src", "HudHud360.App", "ReportStudio", "PreviewView.cs");
    private static string PlatformXaml => Read("src", "HudHud360.App", "Themes", "Platform.xaml");
    private static string ManagerXaml => Read("src", "HudHud360.App", "Manager", "ManagerWindow.xaml");
    private static string AppearanceWindow => Read("src", "HudHud360.App", "Manager", "AppearanceWindow.cs");
    private static string ManagerVm => Read("src", "HudHud360.App", "Manager", "ManagerViewModel.cs");

    private static string Between(string text, string from, string to)
    {
        var a = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, $"marker not found: {from}");
        var b = text.IndexOf(to, a, StringComparison.Ordinal);
        Assert.True(b > a, $"end marker not found after: {from}");
        return text[a..b];
    }

    // ================================================================== P1 designer Rect.Empty handling
    [Fact]
    public void Designer_hit_testing_never_inflates_or_contains_an_empty_rect()
    {
        var surface = DesignSurface;
        var hitElement = Between(surface, "HitElement(Point pg)", "HitBand(Point pg)");
        var guard = hitElement.IndexOf("if (r.IsEmpty) continue;", StringComparison.Ordinal);
        var inflate = hitElement.IndexOf("r.Inflate(0, 3)", StringComparison.Ordinal);
        Assert.True(guard >= 0, "HitElement must skip elements whose band layout is not computed yet");
        Assert.True(inflate > guard, "the IsEmpty guard must run before Inflate (Inflate on Rect.Empty throws)");

        var hitHandle = Between(surface, "private int HitHandle", "// ------------------------------------------------------------------ rendering");
        Assert.Contains("rect.IsEmpty", hitHandle);

        Assert.Contains("!er.IsEmpty", surface); // rubber-band selection skips unlaid-out elements
        Assert.Contains("BandRect(b) is { IsEmpty: false }", surface); // HitBand
    }

    [Fact]
    public void Designer_drag_completion_uses_trygetvalue_never_the_throwing_indexer()
    {
        // _design.BandOffsets[id] throws KeyNotFoundException when a band was added after the last
        // render; drag/snap/drop paths must look the offset up and cancel the gesture when absent.
        Assert.DoesNotContain("BandOffsets[", DesignSurface);
        Assert.Contains("_design.BandOffsets.TryGetValue(f.Band.Id, out var off)", DesignSurface);
        Assert.Contains("OnMouseLeftButtonUp", DesignSurface);
    }

    [Fact]
    public void Designer_scroll_into_view_and_preview_transform_stay_guarded()
    {
        Assert.Contains("if (!r.IsEmpty) _surface.BringIntoView(r)", DesignerView);
        Assert.Contains("host.ActualWidth <= 0 || host.ActualHeight <= 0", PreviewView);
    }

    // ================================================================== P2 template-name foregrounds
    [Fact]
    public void Item_templates_bind_content_foreground_to_the_item_foreground()
    {
        // ComboBoxItem already binds TextElement.Foreground="{TemplateBinding Foreground}" — its items
        // were never reported unreadable. ListBoxItem/ListViewItem must do the same so every state
        // (normal/hover/selected/disabled) drives the presented text colour directly.
        var count = Regex.Matches(PlatformXaml, Regex.Escape("TextElement.Foreground=\"{TemplateBinding Foreground}\"")).Count;
        Assert.True(count >= 3, $"expected ComboBoxItem + ListBoxItem + ListViewItem bindings, found {count}");

        var listBoxItem = Between(PlatformXaml, """<ControlTemplate TargetType="ListBoxItem">""", """<Style TargetType="ListView">""");
        Assert.Contains("TextElement.Foreground=\"{TemplateBinding Foreground}\" ", listBoxItem);
    }

    [Fact]
    public void Template_and_system_cards_carry_explicit_theme_colours()
    {
        var cardTitle = Between(PlatformXaml, """x:Key="Hh.TypeCardTitle" """, """x:Key="Hh.TypeBody" """);
        Assert.Contains("""<Setter Property="Foreground" Value="{DynamicResource Hh.Text}"/>""", cardTitle);

        // Manager → Templates card: surface background + explicit name/icon foregrounds.
        Assert.Matches("MinHeight=\"126\"[^>]*Background=\"\\{DynamicResource Hh\\.Surface\\}\"", ManagerXaml);
        Assert.Matches("Text=\"\\{Binding Name\\}\"[^>]*Foreground=\"\\{DynamicResource Hh\\.Text\\}\"", ManagerXaml);
        Assert.Matches("Text=\"\\{Binding Icon\\}\"[^>]*Foreground=\"\\{DynamicResource Hh\\.Text\\}\"", ManagerXaml);
        Assert.Matches("Text=\"\\{Binding Integrity\\}\"[^>]*Foreground=\"\\{DynamicResource Hh\\.Muted\\}\"", ManagerXaml);
    }

    [Fact]
    public void Builtin_palettes_keep_names_readable_on_cards_and_selection()
    {
        // The exact surfaces a template name can sit on: card surface and selected item.
        foreach (var def in new[] { new ThemeDef(), ThemePalette.PlatformLight(), ThemePalette.HighContrast(true), ThemePalette.HighContrast(false) })
        {
            var p = ThemePalette.From(def);
            Assert.True(Contrast.Ratio(p.Text, p.Surface) >= Contrast.Text, $"{def.Name}: text on surface");
            Assert.True(Contrast.Ratio(p.Text, p.Bg) >= Contrast.Text, $"{def.Name}: text on background");
            Assert.True(Contrast.Ratio(p.SelectionText, p.SelectionBg) >= Contrast.Text, $"{def.Name}: selected text");
            Assert.True(Contrast.Ratio(p.Muted, p.Surface) >= Contrast.Text, $"{def.Name}: muted text (descriptions)");
        }
    }

    // ================================================================== P3 appearance customization wiring
    [Fact]
    public void Appearance_colour_edits_mark_the_draft_custom()
    {
        Assert.Contains("private void ChangedColor(Action mutate) => Changed(() => { mutate(); _draft.Mode = AppearanceMode.Custom; });",
            AppearanceWindow.ReplaceLineEndings("\n"));
        // swatch picker, HEX box, RGB box, per-colour reset, safe-contrast fix
        var uses = Regex.Matches(AppearanceWindow, Regex.Escape("ChangedColor(() =>")).Count;
        Assert.True(uses >= 5, $"expected >= 5 ChangedColor uses in colour paths, found {uses}");
    }

    [Fact]
    public void Settings_toggles_switch_mode_without_rewriting_saved_colours()
    {
        // The toggles must go through AppearancePrefs.SwitchMode (remembers polarity per mode, preserves
        // identity customizations) and must never copy factory colours over the saved customization again.
        var region = Between(ManagerVm, "private void ApplyAppearanceMode()", "[RelayCommand]");
        Assert.Contains("prefs.SwitchMode(mode)", region);
        Assert.Contains("ApplyAppearance(prefs)", region);
        Assert.DoesNotContain("CopyColorsFrom", region);
    }

    [Fact]
    public void Query_sql_editor_uses_the_muted_brush_not_the_muted_text_style_key()
    {
        // "Hh.MutedText" is a TextBlock *Style* key in Platform.xaml; the muted brush is "Hh.Muted".
        // Using the style key as a Foreground brush crashed the studio on open:
        // "'System.Windows.Style' is not a valid value for property 'Foreground'".
        Assert.Contains("<SolidColorBrush x:Key=\"Hh.Muted\"", PlatformXaml);
        Assert.Contains("<Style x:Key=\"Hh.MutedText\"", PlatformXaml);
        var editor = Read("src", "HudHud360.App", "Studio", "QuerySqlEditor.cs");
        Assert.DoesNotContain("ForegroundProperty, \"Hh.MutedText\"", editor);
        Assert.DoesNotContain("Res(\"Hh.MutedText\"", editor);
        Assert.Contains("ForegroundProperty, \"Hh.Muted\"", editor);
    }

    [Fact]
    public void Complex_operations_mode_and_wizard_buttons_never_null_the_style()
    {
        // ".Style = null" blocks the implicit themed Button style, leaving the light default
        // Aero chrome under pale theme text (washed-out unreadable mode/wizard buttons).
        // ClearValue(StyleProperty) restores the implicit themed style instead.
        foreach (var file in new[] { "ComplexOperationsStudio.Home.cs", "ComplexOperationsStudio.Wizard.cs" })
        {
            var src = Read("src", "HudHud360.App", "Studio", file);
            Assert.DoesNotContain(".Style = null", src);
            Assert.Contains("ClearValue(FrameworkElement.StyleProperty)", src);
        }
    }

    [Fact]
    public void Appearance_screen_surfaces_section_build_failures_inside_the_window()
    {
        Assert.Contains("تعذر بناء قسم تخصيص المظهر", AppearanceWindow);
        Assert.Contains("sectionCache[sec.Id] = view; }", AppearanceWindow.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Appearance_chrome_groups_actions_and_tracks_dirty_state()
    {
        // grouped action bar with separators, stateful undo/redo, unsaved-changes marker,
        // section search, and collapsed panels that keep a reopen strip (never width 0)
        Assert.Contains("_undoButton.IsEnabled", AppearanceWindow);
        Assert.Contains("_redoButton.IsEnabled", AppearanceWindow);
        Assert.Contains("_dirtyCaption", AppearanceWindow);
        Assert.Contains("FilterSections", AppearanceWindow);
        Assert.Contains("new GridLength(collapse ? 44 : 244)", AppearanceWindow);
        Assert.Contains("new GridLength(collapse ? 44 : 340)", AppearanceWindow);
        Assert.DoesNotContain("new GridLength(0)", AppearanceWindow);
    }

    [Fact]
    public void Appearance_screen_is_reachable_from_settings_and_persists_on_startup()
    {
        Assert.Contains("OpenAppearanceCommand", ManagerXaml);
        Assert.Contains("تخصيص المظهر والواجهة", ManagerXaml);
        var app = Read("src", "HudHud360.App", "App.xaml.cs");
        Assert.Contains("LoadIfExists(AppHost.Paths.Root)", app);
        Assert.Contains("theme.ApplyAppearance(appearance)", app);
    }
}
