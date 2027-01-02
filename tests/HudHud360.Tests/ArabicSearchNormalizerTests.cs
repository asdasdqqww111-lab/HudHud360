using HudHud360.Core.Localization;
using Xunit;

namespace HudHud360.Tests;

/// <summary>Phase 2 gates for the unified Arabic search normalizer (palette + lookup filtering).</summary>
public sealed class ArabicSearchNormalizerTests
{
    [Theory]
    [InlineData("أحمد", "احمد")]
    [InlineData("إبراهيم", "ابراهيم")]
    [InlineData("آية", "ايه")]
    [InlineData("ٱقتصاد", "اقتصاد")]
    [InlineData("مدرسة", "مدرسه")]
    [InlineData("موسى", "موسي")]
    [InlineData("رؤوف", "رووف")]
    [InlineData("سئل", "سيل")]
    [InlineData("مُحَمَّد", "محمد")]            // harakat stripped
    [InlineData("محـــمد", "محمد")]              // tatweel stripped
    [InlineData("فاتورة ١٢٣", "فاتوره 123")]      // Arabic-Indic digits
    public void Normalize_unifies_hamza_ta_marbuta_digits_and_marks(string input, string expected)
    {
        Assert.Equal(expected, ArabicSearchNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_maps_persian_digits_and_latin_case()
    {
        Assert.Equal("invoice 123", ArabicSearchNormalizer.Normalize("INVOICE ۱۲۳"));
        Assert.Equal("inv-12", ArabicSearchNormalizer.Normalize("INV-12"));
    }

    [Theory]
    [InlineData("احمد", "أحمد خالد", true)]
    [InlineData("مدرسه", "المدرسة الحكومية", true)]
    [InlineData("خالد احمد", "أحمد خالد", true)]       // word order tolerant
    [InlineData("حمد", "أحمد", true)]                    // substring fallback
    [InlineData("123", "فاتورة ١٢٣", true)]              // digit scripts match
    [InlineData("سند وارد", "سند صادر", false)]
    [InlineData("xyz", "أحمد", false)]
    public void Matches_is_tokenized_prefix_with_substring_fallback(string query, string candidate, bool expected)
    {
        Assert.Equal(expected, ArabicSearchNormalizer.Matches(query, candidate));
    }

    [Fact]
    public void Score_prefers_exact_then_prefix_then_token_coverage()
    {
        Assert.Equal(100, ArabicSearchNormalizer.Score("احمد", "أحمد"));
        Assert.True(ArabicSearchNormalizer.Score("احمد", "أحمد خالد") > ArabicSearchNormalizer.Score("احمد", "محمد احمد علي"));
        Assert.True(ArabicSearchNormalizer.Score("سند", "سند وارد جديد") > ArabicSearchNormalizer.Score("سند", "مستندات"));
        Assert.Equal(0, ArabicSearchNormalizer.Score("غيرموجود", "أحمد"));
    }

    [Fact]
    public void TopMatches_orders_by_score_and_caps_results()
    {
        string[] items = ["فاتورة بيع", "سند وارد", "فاتورة شراء", "أمر توريد"];
        var top = ArabicSearchNormalizer.TopMatches(items, x => x, "فاتوره", 2);
        Assert.Equal(2, top.Count);
        Assert.All(top, t => Assert.Contains("فاتوره", ArabicSearchNormalizer.Normalize(t.Item)));
    }

    [Fact]
    public void Empty_query_matches_everything_with_zero_score()
    {
        Assert.True(ArabicSearchNormalizer.Matches("", "أي شيء"));
        Assert.Equal(0, ArabicSearchNormalizer.Score("", "أي شيء"));
        Assert.Equal("", ArabicSearchNormalizer.Normalize(null));
        Assert.Equal("", ArabicSearchNormalizer.Normalize("   "));
    }
}
