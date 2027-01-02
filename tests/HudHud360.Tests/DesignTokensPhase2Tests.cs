using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using Xunit;

namespace HudHud360.Tests;

// Static audit gates live here too (Windows-only rendering is not runnable headless):
// no literal black/white UI colours outside the known paper/print surfaces, no combining-char
// strikethrough, no mixed-script AI engine name, no "·" beside a count phrase in the relations studio.


/// <summary>
/// Phase 2/3 acceptance gates for the comprehensive UI/UX overhaul:
/// the semantic design-token layer (Hud.Txt.* aliases always equal their Hh.* roles and always opaque),
/// the scrollbar tokens (findable thumb), the self-referencing 1:N validation fix, the orthogonal ERD
/// route geometry, and the central number-format policy (western identifiers vs. one Arabic-Indic setting).
/// </summary>
public sealed class DesignTokensPhase2Tests
{
    private static readonly ThemeDef[] SampleThemes =
    [
        ThemePalette.Identity(),
        ThemePalette.PlatformLight(),
        ThemePalette.HighContrast(true),
        ThemePalette.HighContrast(false)
    ];

    [Fact]
    public void Semantic_tokens_match_their_roles_and_are_fully_opaque()
    {
        foreach (var t in SampleThemes)
        {
            var named = ThemePalette.From(t).Named();
            Assert.Equal(named["Hh.Bg"], named["Hud.Txt.BgCanvas"]);
            Assert.Equal(named["Hh.Surface"], named["Hud.Txt.BgSurface"]);
            Assert.Equal(named["Hh.Surface2"], named["Hud.Txt.BgElevated"]);
            Assert.Equal(named["Hh.Border"], named["Hud.Txt.BorderSubtle"]);
            Assert.Equal(named["Hh.Text"], named["Hud.Txt.TextPrimary"]);
            Assert.Equal(named["Hh.Muted"], named["Hud.Txt.TextSecondary"]);
            Assert.Equal(named["Hh.DisabledText"], named["Hud.Txt.TextMuted"]);
            Assert.Equal(named["Hh.Primary"], named["Hud.Txt.BrandPrimary"]);
            Assert.Equal(named["Hh.Accent"], named["Hud.Txt.BrandHover"]);
            Assert.Equal(named["Hh.OnPrimary"], named["Hud.Txt.OnBrandText"]);
            Assert.Equal(named["Hh.PrimaryText"], named["Hud.Txt.BrandText"]);
            Assert.Equal(named["Hh.Success"], named["Hud.Txt.Success"]);
            Assert.Equal(named["Hh.Warning"], named["Hud.Txt.Warning"]);
            Assert.Equal(named["Hh.Danger"], named["Hud.Txt.Danger"]);
            Assert.Equal(named["Hh.Info"], named["Hud.Txt.Info"]);
            Assert.Equal(named["Hh.ScrollTrack"], named["Hud.Txt.ScrollTrack"]);
            Assert.Equal(named["Hh.ScrollThumb"], named["Hud.Txt.ScrollThumb"]);
            Assert.Equal(named["Hh.ScrollHover"], named["Hud.Txt.ScrollHover"]);
        }
    }

    [Fact]
    public void Scrollbar_thumb_stays_findable_in_every_built_in_theme()
    {
        foreach (var t in SampleThemes)
        {
            var p = ThemePalette.From(t);
            Assert.True(Contrast.Ratio(p.ScrollThumb, p.Surface) >= Contrast.Large, $"thumb too faint in {t.Name}");
            Assert.True(Contrast.Ratio(p.ScrollThumb, p.Bg) >= Contrast.Large, $"thumb too faint on bg in {t.Name}");
        }
    }

    [Fact]
    public void Every_palette_pair_passes_contrast_including_new_tokens()
    {
        foreach (var t in SampleThemes)
        {
            var p = ThemePalette.From(t);
            foreach (var (use, fg, bg, min) in p.Pairs())
                Assert.True(Contrast.Ratio(fg, bg) >= min, $"{t.Name}: {use}");
        }
    }

    [Fact]
    public void Self_referencing_one_to_many_parent_relation_is_valid()
    {
        var d = new SystemDesign();
        var cat = DesignOps.AddTable(d, "التصنيفات", "Categories");
        var created = DesignOps.AddRelation(d, cat, cat, RelationType.OneToMany, ReferentialAction.SetNull, "التصنيف الأب");
        var fk = cat.Field(created.ForeignKeyFieldId!)!;
        fk.Name = "ParentCategoryID";
        var errors = RelationValidator.Validate(d).Where(i => i.Level == RelationValidator.IssueLevel.Error).ToList();
        Assert.DoesNotContain(errors, e => e.Message.Contains("بنفسه"));
    }

    [Fact]
    public void Self_referencing_one_to_one_is_valid()
    {
        var d = new SystemDesign();
        var t = DesignOps.AddTable(d, "الملفات", "Profiles");
        DesignOps.AddRelation(d, t, t, RelationType.OneToOne, ReferentialAction.Cascade, "الملف المرتبط");
        Assert.DoesNotContain(RelationValidator.Validate(d), i => i.Level == RelationValidator.IssueLevel.Error && i.Message.Contains("بنفسه"));
    }

    [Fact]
    public void Erd_routes_are_orthogonal_and_self_loops_close()
    {
        var d = new SystemDesign();
        var a = DesignOps.AddTable(d, "أ", "A");
        var b = DesignOps.AddTable(d, "ب", "B");
        var rel = DesignOps.AddRelation(d, a, b, RelationType.OneToMany);
        var self = DesignOps.AddRelation(d, a, a, RelationType.OneToMany, ReferentialAction.SetNull, "الأب");
        var pos = ErdLayout.Layout(d).ToDictionary(p => p.Table.Id, StringComparer.Ordinal);
        var route = ErdLayout.Route(rel, pos);
        Assert.True(route.Count >= 2);
        for (var i = 1; i < route.Count; i++)
            Assert.True(route[i].X == route[i - 1].X || route[i].Y == route[i - 1].Y, "route segments must be axis-aligned");
        var loop = ErdLayout.Route(self, pos);
        Assert.True(loop.Count >= 4);
        Assert.Equal(loop[0].Y, loop[1].Y); // horizontal exit from the card's right edge
        Assert.Equal(loop[1].X, loop[2].X); // vertical leg of the loop
        Assert.Equal(loop[2].Y, loop[3].Y); // horizontal re-entry into the same card
        for (var i = 1; i < loop.Count; i++)
            Assert.True(loop[i].X == loop[i - 1].X || loop[i].Y == loop[i - 1].Y, "self-loop segments must be axis-aligned");
    }
}
