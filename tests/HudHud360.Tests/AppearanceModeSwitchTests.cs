using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>
/// Display-mode switching must never destroy a saved customization (§1–§6 of the theme-fix prompt):
/// toggling Dark↔Light↔HighContrast changes only the polarity family, remembers each mode's shades,
/// and preserves identity colours + typography/shape tokens across any sequence and across save/reload.
/// </summary>
public sealed class AppearanceModeSwitchTests
{
    private static AppearancePrefs CustomizedDark()
    {
        var p = AppearancePrefs.ForMode(AppearanceMode.Dark);
        p.Primary = "#8854D0"; p.Accent = "#B33771";
        p.Danger = "#FF5C5C"; p.Success = "#2FBF8F";
        p.Background = "#101820"; p.Surface = "#18222E"; p.Text = "#E8ECF0"; p.MutedText = "#9FB0BE";
        p.Border = "#33414D"; p.BgStart = "#101820"; p.BgEnd = "#18222E";
        p.FontFamily = "Tahoma"; p.FontSize = 16; p.CornerRadius = 14; p.Spacing = 10;
        p.Density = UiDensity.Compact; p.Shadows = false; p.SidebarWidth = 300;
        return p;
    }

    private static void AssertIdentityPreserved(AppearancePrefs p)
    {
        Assert.Equal("#8854D0", p.Primary);
        Assert.Equal("#B33771", p.Accent);
        Assert.Equal("#FF5C5C", p.Danger);
        Assert.Equal("#2FBF8F", p.Success);
        Assert.Equal("Tahoma", p.FontFamily);
        Assert.Equal(16, p.FontSize);
        Assert.Equal(14, p.CornerRadius);
        Assert.Equal(10, p.Spacing);
        Assert.Equal(UiDensity.Compact, p.Density);
        Assert.False(p.Shadows);
        Assert.Equal(300, p.SidebarWidth);
    }

    [Fact]
    public void Switch_to_light_changes_only_polarity_and_keeps_every_customization()
    {
        var p = CustomizedDark();
        p.SwitchMode(AppearanceMode.Light);
        Assert.Equal(AppearanceMode.Light, p.Mode);
        AssertIdentityPreserved(p);
        var factoryLight = AppearancePrefs.ForMode(AppearanceMode.Light);
        Assert.Equal(factoryLight.Background, p.Background);
        Assert.Equal(factoryLight.Surface, p.Surface);
        Assert.Equal(factoryLight.Text, p.Text);
        Assert.NotNull(p.DarkPolarity);
    }

    [Fact]
    public void Switch_back_to_dark_restores_the_exact_custom_shades()
    {
        var p = CustomizedDark();
        p.SwitchMode(AppearanceMode.Light);
        p.SwitchMode(AppearanceMode.Dark);
        Assert.Equal(AppearanceMode.Dark, p.Mode);
        AssertIdentityPreserved(p);
        Assert.Equal("#101820", p.Background);
        Assert.Equal("#18222E", p.Surface);
        Assert.Equal("#E8ECF0", p.Text);
        Assert.Equal("#9FB0BE", p.MutedText);
        Assert.Equal("#33414D", p.Border);
    }

    [Fact]
    public void High_contrast_round_trip_preserves_identity_and_restores_dark()
    {
        var p = CustomizedDark();
        p.SwitchMode(AppearanceMode.HighContrast);
        AssertIdentityPreserved(p);
        var hc = AppearancePrefs.ForMode(AppearanceMode.HighContrast);
        Assert.Equal(hc.Background, p.Background);
        Assert.Equal(hc.InputBackground, p.InputBackground); // contrast mode carries its own input tokens
        p.SwitchMode(AppearanceMode.Dark);
        AssertIdentityPreserved(p);
        Assert.Equal("#101820", p.Background);
        Assert.Null(p.InputBackground); // dark mode never had a custom input token
    }

    [Fact]
    public void Repeated_toggling_is_stable_and_never_erodes_customizations()
    {
        var p = CustomizedDark();
        var sequence = new[]
        {
            AppearanceMode.Light, AppearanceMode.Dark, AppearanceMode.HighContrast,
            AppearanceMode.Light, AppearanceMode.HighContrast, AppearanceMode.Dark
        };
        foreach (var mode in sequence)
        {
            p.SwitchMode(mode);
            Assert.Equal(mode, p.Mode);
            AssertIdentityPreserved(p);
        }
        Assert.Equal("#101820", p.Background); // final Dark shade is still the user's own
    }

    [Fact]
    public void Switch_to_same_mode_is_a_noop()
    {
        var p = CustomizedDark();
        var before = p.ToJson();
        p.SwitchMode(AppearanceMode.Dark);
        Assert.Equal(before, p.ToJson());
        Assert.Null(p.DarkPolarity);
    }

    [Fact]
    public void Custom_origin_is_remembered_under_its_polarity_family()
    {
        var p = CustomizedDark();
        p.Mode = AppearanceMode.Custom; // as after in-screen colour edits
        p.SwitchMode(AppearanceMode.Light);
        AssertIdentityPreserved(p);
        Assert.Equal(AppearanceMode.Light, p.Mode);
        p.SwitchMode(AppearanceMode.Dark);
        AssertIdentityPreserved(p);
        Assert.Equal("#101820", p.Background); // the custom dark shades came back via the dark bucket
    }

    [Fact]
    public void Acceptance_scenario_save_toggle_save_reload_never_loses_customization()
    {
        var root = Path.Combine(Path.GetTempPath(), "hh360-appearance-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1) customize + save (dark), with per-mode buckets built by real toggling
            var p = CustomizedDark();
            p.SwitchMode(AppearanceMode.Light);   // user peeked at light once...
            p.SwitchMode(AppearanceMode.Dark);    // ...and returned; dark bucket now holds their shades
            AppearanceStore.Save(root, p);

            // 2) reload (restart) -> toggle night/day/contrast sequence, saving after each step
            foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.HighContrast, AppearanceMode.Dark, AppearanceMode.Light, AppearanceMode.Dark })
            {
                var loaded = AppearanceStore.LoadOrDefault(root);
                loaded.SwitchMode(mode);
                AppearanceStore.Save(root, loaded);
                var again = AppearanceStore.LoadOrDefault(root);
                Assert.Equal(mode, again.Mode);
                AssertIdentityPreserved(again);
            }

            // 3) final reload: mode persisted and the custom dark look is fully intact
            var final = AppearanceStore.LoadOrDefault(root);
            Assert.Equal(AppearanceMode.Dark, final.Mode);
            AssertIdentityPreserved(final);
            Assert.Equal("#101820", final.Background);
            Assert.Equal("#18222E", final.Surface);
            Assert.Equal("#E8ECF0", final.Text);
            Assert.NotNull(final.DarkPolarity);
            Assert.NotNull(final.LightPolarity);
            Assert.NotNull(final.ContrastPolarity);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { /* temp cleanup best-effort */ }
        }
    }

    [Fact]
    public void Legacy_file_without_buckets_loads_and_switches_safely()
    {
        var root = Path.Combine(Path.GetTempPath(), "hh360-appearance-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            // shape of an appearance.json written before per-mode buckets existed
            const string legacy = """
                {"version":1,"mode":"Dark","name":"قديم","primary":"#8854D0","accent":"#B33771",
                 "background":"#101820","surface":"#18222E","text":"#E8ECF0","mutedText":"#9FB0BE","border":"#33414D",
                 "danger":"#FF5C5C","success":"#2FBF8F","warning":"#FFC14D","info":"#6CB4FF",
                 "fontFamily":"Tahoma","fontSize":16,"fontWeight":"Normal","textScale":1,
                 "cornerRadius":14,"spacing":10,"shadows":true,"density":"Compact",
                 "backgroundKind":"Color","bgStart":"#101820","bgEnd":"#18222E","bgDirection":"Diagonal",
                 "bgOpacity":1,"bgStretch":"UniformToFill","motion":true,"motionSpeed":1,"reduceMotion":false,
                 "iconScale":1,"sidebarWidth":240,"history":[]}
                """;
            File.WriteAllText(AppearanceStore.PrefsPath(root), legacy);
            var p = AppearanceStore.LoadOrDefault(root);
            Assert.Null(p.DarkPolarity);
            p.SwitchMode(AppearanceMode.Light);
            Assert.Equal("#8854D0", p.Primary);
            Assert.Equal("Tahoma", p.FontFamily);
            p.SwitchMode(AppearanceMode.Dark);
            Assert.Equal("#101820", p.Background);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { /* temp cleanup best-effort */ }
        }
    }

    [Fact]
    public void Corrupt_bucket_colours_are_sanitized_not_fatal()
    {
        var p = CustomizedDark();
        p.SwitchMode(AppearanceMode.Light); // creates a dark bucket
        p.DarkPolarity!.Background = "not-a-color";
        var issues = new List<string>();
        AppearanceValidator.Sanitize(p, issues);
        Assert.NotEqual("not-a-color", p.DarkPolarity.Background);
        p.SwitchMode(AppearanceMode.Dark);  // must not throw and must apply a valid shade
        Assert.Equal(p.DarkPolarity.Background, p.Background);
    }
}
