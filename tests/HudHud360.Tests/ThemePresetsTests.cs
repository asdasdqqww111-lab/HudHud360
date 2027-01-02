using HudHud360.Domain.Ui;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Phase 2 acceptance for the five factory presets: every preset's authored spec colours already read at
/// WCAG AA (≥4.5:1) for primary/secondary text on canvas + surface, and the full corrected palette passes
/// every platform pair. Plus theme import safety: corrupt/oversized/future-version documents are rejected
/// with Arabic FormatExceptions, while bad colours are sanitized token-by-token (never a crash).
/// </summary>
public sealed class ThemePresetsTests
{
    [Fact]
    public void There_are_exactly_the_five_spec_presets()
    {
        Assert.Equal(
            ["charcoal-gold", "pure-day", "warm-eye", "institutional-blue", "high-contrast"],
            ThemePresets.All.Select(p => p.Id).ToList());
    }

    [Theory]
    [InlineData("charcoal-gold")]
    [InlineData("pure-day")]
    [InlineData("warm-eye")]
    [InlineData("institutional-blue")]
    [InlineData("high-contrast")]
    public void Every_preset_passes_all_platform_contrast_pairs(string id)
    {
        var preset = ThemePresets.ById(id)!;
        var p = ThemePalette.From(preset.Def);
        foreach (var (use, fg, bg, min) in p.Pairs())
            Assert.True(Contrast.Ratio(fg, bg) >= min, $"{id}: {use} = {Contrast.Ratio(fg, bg):0.00}");
    }

    [Theory]
    [InlineData("pure-day", "#F4F6F9", "#FFFFFF", "#1B1D21", "#5A616B")]
    [InlineData("warm-eye", "#181614", "#221F1B", "#F2EDE4", "#CFC6B8")]
    [InlineData("institutional-blue", "#0D1522", "#152033", "#E8EEF7", "#A9BCD4")]
    public void Authored_spec_colours_read_at_least_4_5_to_1_before_correction(string id, string bg, string surface, string text, string muted)
    {
        Assert.True(Contrast.Ratio(text, bg) >= 4.5, $"{id} text/bg");
        Assert.True(Contrast.Ratio(text, surface) >= 4.5, $"{id} text/surface");
        Assert.True(Contrast.Ratio(muted, bg) >= 4.5, $"{id} muted/bg");
        Assert.True(Contrast.Ratio(muted, surface) >= 4.5, $"{id} muted/surface");
    }

    [Fact]
    public void Warm_preset_keeps_night_readable_text()
    {
        var preset = ThemePresets.ById("warm-eye")!;
        Assert.True(Contrast.Ratio(preset.Def.Text, preset.Def.Background) >= 7.0);
    }

    [Fact]
    public void Export_import_round_trips_through_the_versioned_envelope()
    {
        var original = AppearancePrefs.ForMode(AppearanceMode.Dark);
        original.Primary = "#3B82F6";
        var json = AppearanceStore.ExportJson(original);
        Assert.Contains("\"SchemaVersion\": 2", json);
        var imported = AppearanceStore.ImportJson(json);
        Assert.Equal("#3B82F6", imported.Primary);
    }

    [Theory]
    [InlineData("{broken json")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"SchemaVersion\":\"two\",\"Prefs\":{}}")]
    [InlineData("{\"SchemaVersion\":99,\"Prefs\":{}}")]
    [InlineData("{\"SchemaVersion\":2}")]
    public void Corrupt_theme_documents_are_rejected_safely(string json)
    {
        Assert.Throws<FormatException>(() => AppearanceStore.ImportJson(json));
    }

    [Fact]
    public void Oversized_theme_document_is_rejected()
    {
        Assert.Throws<FormatException>(() => AppearanceStore.ImportJson(new string('x', AppearanceStore.MaxImportBytes + 1)));
    }

    [Fact]
    public void Tampered_colours_are_sanitized_not_applied()
    {
        var doc = AppearancePrefs.ForMode(AppearanceMode.Dark).ToJson()
            .Replace("#F5A623", "not-a-color", StringComparison.OrdinalIgnoreCase);
        var imported = AppearanceStore.ImportJson(doc);
        Assert.Equal("#F5A623", imported.Primary); // fell back to the identity gold, no crash
    }

    [Fact]
    public void Legacy_bare_prefs_documents_still_import()
    {
        var bare = AppearancePrefs.ForMode(AppearanceMode.Dark).ToJson();
        var imported = AppearanceStore.ImportJson(bare);
        Assert.Equal("#F5A623", imported.Primary);
    }
}
