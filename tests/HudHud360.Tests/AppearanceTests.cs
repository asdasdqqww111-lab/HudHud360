using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>
/// Appearance &amp; UI Customization (Settings screen): preset themes, mode resolution, sanitization/clamping,
/// contrast safety, local file storage, corrupt-file recovery, and safe import/export of theme documents.
/// </summary>
public sealed class AppearanceTests : IDisposable
{
    private readonly List<string> _temps = [];

    private string TempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hh360-appearance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _temps.Add(dir);
        return dir;
    }

    public void Dispose()
    {
        foreach (var dir in _temps)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort test cleanup */ }
        }
    }

    private static AppearancePrefs Sanitized(AppearancePrefs prefs, List<string>? issues = null) =>
        AppearanceValidator.Sanitize(prefs, issues ?? []);

    // ================================================================== AP01 presets
    [Fact]
    public void AP01_Builtin_Presets_Are_Unique_And_Complete()
    {
        var ids = AppearanceThemes.Builtin.Select(b => b.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("hudhud-classic", ids);
        Assert.Contains("hudhud-light", ids);
        Assert.Contains("hudhud-high-contrast", ids);
        Assert.All(AppearanceThemes.Builtin, b => Assert.False(string.IsNullOrWhiteSpace(b.Name)));
        Assert.All(AppearanceThemes.Builtin, b => Assert.False(string.IsNullOrWhiteSpace(b.Prefs.Primary)));
    }

    // ================================================================== AP02 modes
    [Fact]
    public void AP02_Mode_Darkness_Follows_The_Chosen_Surfaces()
    {
        Assert.True(AppearancePrefs.ForMode(AppearanceMode.Dark).IsDarkEffective);
        Assert.False(AppearancePrefs.ForMode(AppearanceMode.Light).IsDarkEffective);
        Assert.True(AppearancePrefs.ForMode(AppearanceMode.HighContrast).IsDarkEffective);
        var customLight = new AppearancePrefs { Mode = AppearanceMode.Custom, Background = "#FFFFFF", Surface = "#FFFFFF" };
        Assert.False(customLight.IsDarkEffective);
    }

    // ================================================================== AP03 mapping to ThemeDef
    [Fact]
    public void AP03_ToThemeDef_Maps_Colours_Font_Scale_And_Density()
    {
        var prefs = new AppearancePrefs
        {
            Mode = AppearanceMode.Custom,
            Name = "تجريبي",
            Primary = "#112233",
            FontFamily = "Arial",
            FontSize = 20,
            TextScale = 1.5,
            CornerRadius = 12,
            Spacing = 10,
            Density = UiDensity.Compact,
            Shadows = false
        };
        var def = prefs.ToThemeDef();
        Assert.Equal("#112233", def.Primary);
        Assert.Equal("Arial", def.FontFamily);
        Assert.Equal(30, def.FontSize);                    // 20 × 1.5
        Assert.Equal(12, def.CornerRadius);
        Assert.Equal(10 * AppearancePrefs.DensityFactor(UiDensity.Compact), def.Spacing, 6);
        Assert.False(def.Shadows);
    }

    // ================================================================== AP04 sanitization
    [Fact]
    public void AP04_Sanitize_Clamps_Ranges_And_Falls_Back_Invalid_Colours()
    {
        var issues = new List<string>();
        var prefs = Sanitized(new AppearancePrefs
        {
            Primary = "ليس-لونًا",
            FontSize = 999,
            TextScale = 42,
            CornerRadius = -5,
            Spacing = 0,
            BgOpacity = 0,
            IconScale = 99,
            SidebarWidth = 3
        }, issues);
        Assert.Equal("#F5A623", prefs.Primary);
        Assert.Equal(24, prefs.FontSize);
        Assert.Equal(1.6, prefs.TextScale);
        Assert.Equal(0, prefs.CornerRadius);
        Assert.Equal(4, prefs.Spacing);
        Assert.Equal(0.15, prefs.BgOpacity);
        Assert.Equal(1.8, prefs.IconScale);
        Assert.Equal(180, prefs.SidebarWidth);
        Assert.NotEmpty(issues);
    }

    // ================================================================== AP05 contrast
    [Fact]
    public void AP05_Contrast_Warnings_And_Safe_Fix()
    {
        var prefs = new AppearancePrefs { Text = "#000000", Background = "#000000", Surface = "#050505", MutedText = "#111111", Primary = "#205080" };
        Assert.NotEmpty(AppearanceValidator.ContrastWarnings(prefs));

        AppearanceValidator.EnsureSafeContrast(prefs);
        Assert.True(Contrast.Ratio(prefs.Text, prefs.Background) >= Contrast.Text - 0.01);
        Assert.True(Contrast.Ratio(prefs.MutedText, prefs.Surface) >= Contrast.Text - 0.01);
        Assert.Empty(AppearanceValidator.ContrastWarnings(prefs));
    }

    // ================================================================== AP06 palette safety for every preset
    [Fact]
    public void AP06_Every_Preset_Resolves_To_A_Readable_Palette()
    {
        foreach (var preset in AppearanceThemes.Builtin)
        {
            var palette = ThemePalette.From(Sanitized(preset.Prefs.Clone()).ToThemeDef());
            Assert.True(Contrast.Ratio(palette.Text, palette.Surface) >= Contrast.Text - 0.01, preset.Id);
            Assert.True(Contrast.Ratio(palette.Text, palette.Bg) >= Contrast.Text - 0.01, preset.Id);
            Assert.True(Contrast.Ratio(palette.Muted, palette.Surface) >= Contrast.Text - 0.1, preset.Id);
        }
    }

    // ================================================================== AP07 store roundtrip + custom themes
    [Fact]
    public void AP07_Store_Save_Load_And_Custom_Theme_Files()
    {
        var root = TempRoot();
        var prefs = new AppearancePrefs { Name = "عملي", Primary = "#ABCDEF", FontSize = 16 };
        AppearanceStore.Save(root, prefs);

        var loaded = AppearanceStore.LoadOrDefault(root);
        Assert.Equal("#ABCDEF", loaded.Primary);
        Assert.Equal(16, loaded.FontSize);

        var script = AppearanceStore.SaveCustomTheme(root, prefs, "سمتي الأولى");
        Assert.True(File.Exists(script));
        Assert.Contains("سمتي الأولى", AppearanceStore.ListCustomThemeNames(root));
        var theme = AppearanceStore.LoadCustomTheme(root, "سمتي الأولى");
        Assert.NotNull(theme);
        Assert.Equal("#ABCDEF", theme!.Primary);

        Assert.True(AppearanceStore.DeleteCustomTheme(root, "سمتي الأولى"));
        Assert.False(AppearanceStore.DeleteCustomTheme(root, "hudhud-classic")); // built-ins are unreachable through the store
        Assert.True(AppearanceStore.DeleteSaved(root));
        Assert.Equal(AppearanceMode.Dark, AppearanceStore.LoadOrDefault(root).Mode);
    }

    // ================================================================== AP08 corrupt file recovery
    [Fact]
    public void AP08_Corrupt_Prefs_File_Falls_Back_To_Defaults_With_A_Backup()
    {
        var root = TempRoot();
        File.WriteAllText(AppearanceStore.PrefsPath(root), "{ هذا ليس JSON صالحًا ]]]");
        var issues = new List<string>();
        var loaded = AppearanceStore.LoadOrDefault(root, issues);
        Assert.Equal(AppearanceMode.Dark, loaded.Mode);
        Assert.NotEmpty(Directory.GetFiles(root, "appearance.corrupt-*.json"));
        Assert.NotEmpty(issues);
    }

    // ================================================================== AP09 import safety
    [Fact]
    public void AP09_Import_Parses_Data_Only_And_Rejects_Junk()
    {
        var original = new AppearancePrefs { Name = "مستورد", Primary = "#102030" };
        var json = AppearanceStore.ExportJson(original);
        var imported = AppearanceStore.ImportJson(json);
        Assert.Equal("#102030", imported.Primary);

        // unknown fields are ignored, known design values survive, nothing executable can enter
        var tampered = json.Replace("\"Primary\": \"#102030\"", "\"Primary\": \"#102030\", \"EvilCode\": \"rm -rf\", \"Permissions\": \"admin\"");
        var cleaned = AppearanceStore.ImportJson(tampered);
        Assert.Equal("#102030", cleaned.Primary);

        Assert.Throws<FormatException>(() => AppearanceStore.ImportJson("{broken"));
        Assert.Throws<FormatException>(() => AppearanceStore.ImportJson(new string('x', AppearanceStore.MaxImportBytes + 10)));
    }

    // ================================================================== AP10 background images
    [Fact]
    public void AP10_Missing_Or_Unsupported_Background_Image_Degrades_Safely()
    {
        var issues = new List<string>();
        var missing = Sanitized(new AppearancePrefs
        {
            BackgroundKind = AppearanceBackgroundKind.Image,
            BgImagePath = Path.Combine(TempRoot(), "nope.png")
        }, issues);
        Assert.Equal(AppearanceBackgroundKind.Color, missing.BackgroundKind);
        Assert.NotEmpty(issues);

        var real = Path.Combine(TempRoot(), "bg.png");
        File.WriteAllBytes(real, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var ok = Sanitized(new AppearancePrefs { BackgroundKind = AppearanceBackgroundKind.Image, BgImagePath = real });
        Assert.Equal(AppearanceBackgroundKind.Image, ok.BackgroundKind);

        var exe = Path.Combine(TempRoot(), "setup.exe");
        File.WriteAllBytes(exe, new byte[] { 1, 2, 3 });
        Assert.NotNull(AppearanceValidator.ImageProblem(exe));
    }

    // ================================================================== AP11 density ordering
    [Fact]
    public void AP11_Density_Orders_Spacing_Comfortable_Standard_Compact()
    {
        Assert.True(AppearancePrefs.DensityFactor(UiDensity.Comfortable)
            > AppearancePrefs.DensityFactor(UiDensity.Standard)
            && AppearancePrefs.DensityFactor(UiDensity.Standard)
            > AppearancePrefs.DensityFactor(UiDensity.Compact));
    }

    // ================================================================== AP12 history is capped
    [Fact]
    public void AP12_History_Stays_Bounded()
    {
        var prefs = new AppearancePrefs();
        for (var i = 0; i < 200; i++) prefs.AddHistory("حدث " + i);
        Assert.Equal(60, prefs.History.Count);
        Assert.Equal("حدث 199", prefs.History[^1].Text);
    }

    // ================================================================== AP13 edited colours persist as Custom
    [Fact]
    public void AP13_Custom_Mode_And_Edited_Colours_Survive_Save_Load()
    {
        // Colour edits in the Appearance screen mark the draft Custom (ChangedColor); the saved
        // document must come back after a restart with the mode and the edited colours intact —
        // this is what stops the Settings dark/light toggles from rewriting them with factory bases.
        var root = TempRoot();
        var prefs = AppearancePrefs.ForMode(AppearanceMode.Dark);
        prefs.Mode = AppearanceMode.Custom;
        prefs.Primary = "#2E86DE";
        prefs.Accent = "#54B9FF";
        prefs.Background = "#101418";
        prefs.Surface = "#1B222B";
        prefs.Text = "#EAF2F8";
        AppearanceStore.Save(root, prefs);

        var loaded = AppearanceStore.LoadOrDefault(root);
        Assert.Equal(AppearanceMode.Custom, loaded.Mode);
        Assert.Equal("#2E86DE", loaded.Primary);
        Assert.Equal("#54B9FF", loaded.Accent);
        Assert.Equal("#101418", loaded.Background);
        Assert.Equal("#1B222B", loaded.Surface);
        Assert.Equal("#EAF2F8", loaded.Text);

        var def = loaded.ToThemeDef();
        Assert.Equal("#2E86DE", def.Primary);
        Assert.True(def.IsDark); // dark background decides darkness, whatever the mode flag says
    }

    // ================================================================== AP14 every edited token round-trips
    [Fact]
    public void AP14_All_Edited_Tokens_Round_Trip_Without_Sanitizer_Resets()
    {
        var root = TempRoot();
        var prefs = new AppearancePrefs
        {
            Mode = AppearanceMode.Custom, Primary = "#8854D0", Accent = "#B33771",
            Background = "#141020", Surface = "#1E1830", Text = "#F3EEFF", MutedText = "#B9AFD6", Border = "#4A3F6B",
            Danger = "#FF7B72", Success = "#3FB68B", Warning = "#F2B84B", Info = "#6CB4FF",
            InputBackground = "#241B3D", SelectionBackground = "#3A2A5E", SelectionText = "#FFFFFF",
            DisabledBackground = "#2A2438", DisabledText = "#9A92AD", InputBorder = "#5A4E7D", FocusBackground = "#2E2150"
        };
        AppearanceStore.Save(root, prefs);

        var loaded = AppearanceStore.LoadOrDefault(root);
        Assert.Equal(AppearanceMode.Custom, loaded.Mode);
        Assert.Equal(prefs.Primary, loaded.Primary);
        Assert.Equal(prefs.Accent, loaded.Accent);
        Assert.Equal(prefs.Background, loaded.Background);
        Assert.Equal(prefs.Surface, loaded.Surface);
        Assert.Equal(prefs.Text, loaded.Text);
        Assert.Equal(prefs.MutedText, loaded.MutedText);
        Assert.Equal(prefs.Border, loaded.Border);
        Assert.Equal(prefs.Danger, loaded.Danger);
        Assert.Equal(prefs.Success, loaded.Success);
        Assert.Equal(prefs.Warning, loaded.Warning);
        Assert.Equal(prefs.Info, loaded.Info);
        Assert.Equal(prefs.InputBackground, loaded.InputBackground);
        Assert.Equal(prefs.SelectionBackground, loaded.SelectionBackground);
        Assert.Equal(prefs.SelectionText, loaded.SelectionText);
        Assert.Equal(prefs.DisabledBackground, loaded.DisabledBackground);
        Assert.Equal(prefs.DisabledText, loaded.DisabledText);
        Assert.Equal(prefs.InputBorder, loaded.InputBorder);
        Assert.Equal(prefs.FocusBackground, loaded.FocusBackground);

        var def = loaded.ToThemeDef();
        Assert.Equal("#8854D0", def.Primary);
        Assert.Equal("#141020", def.Background);
        Assert.True(def.IsDark);
    }
}
