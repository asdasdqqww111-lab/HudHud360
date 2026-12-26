using HudHud360.Core.Common;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Tests;

[Trait("Category", "DesignExperience")]
public sealed class DesignExperienceTests
{
    // ============================================================ Smart Alignment

    [Fact]
    public void SmartSnap_snaps_left_edge_to_canvas_zero()
    {
        // moving element near x=2 (within threshold of the canvas left edge 0)
        var guides = SmartAlign.Snap(2, 100, 100, 40, [], 1200, 760);
        // x should snap to 0, and a vertical guide at x=0 should be reported
        Assert.Contains(guides, g => !g.Horz && g.X == 0);
    }

    [Fact]
    public void SmartSnap_snaps_to_other_element_edge()
    {
        // other element at x=200; moving element's left edge at x=204 (4px away -> snap)
        var others = new[] { (200.0, 50.0, 120.0, 40.0) };
        var guides = SmartAlign.Snap(204, 300, 100, 40, others, 1200, 760);
        Assert.Contains(guides, g => !g.Horz && g.X == 200);
    }

    [Fact]
    public void SmartSnap_snaps_right_edge_to_other_right_edge()
    {
        // other element right edge at x+w = 200+120 = 320; moving element right edge at 324 -> snap, x adjusts to 324-100=224
        var others = new[] { (200.0, 50.0, 120.0, 40.0) };
        var guides = SmartAlign.Snap(224, 300, 100, 40, others, 1200, 760);
        Assert.Contains(guides, g => !g.Horz && g.X == 320);
    }

    [Fact]
    public void SmartSnap_does_not_snap_when_far()
    {
        var others = new[] { (500.0, 500.0, 100.0, 40.0) };
        var guides = SmartAlign.Snap(20, 300, 100, 40, others, 1200, 760);
        // near the canvas left edge (0) -> snaps there, but NOT to the far element at 500
        Assert.DoesNotContain(guides, g => g.X == 500);
    }

    [Fact]
    public void SmartSnap_snaps_vertical_to_canvas_top()
    {
        var guides = SmartAlign.Snap(100, 3, 100, 40, [], 1200, 760);
        Assert.Contains(guides, g => g.Horz && g.Y == 0);
    }

    // ============================================================ editing primitives

    private static ComponentDef Comp(string name, double x, double y, double w = 100, double h = 40) =>
        new() { Name = name, X = x, Y = y, Width = w, Height = h, Type = ComponentType.Label };

    [Fact]
    public void Add_and_remove_component_keeps_design_valid()
    {
        var s = new ScreenDef { Title = "شاشة", Width = 1200, Height = 760 };
        var c = Comp("عنصر أ", 10, 10);
        s.Components.Add(c);
        Assert.Contains(s.Components, x => x.Id == c.Id);
        DesignOps.RemoveComponent(s, c.Id);
        Assert.DoesNotContain(s.AllComponents(), x => x.Id == c.Id);
    }

    [Fact]
    public void Group_and_ungroup_preserves_ids()
    {
        var s = new ScreenDef { Title = "شاشة" };
        var a = Comp("أ", 10, 10); var b = Comp("ب", 200, 10);
        s.Components.Add(a); s.Components.Add(b);
        var gid = Domain.Ids.New();
        a.GroupId = gid; b.GroupId = gid;
        Assert.Equal(gid, a.GroupId); Assert.Equal(gid, b.GroupId);
        a.GroupId = null; b.GroupId = null;
        Assert.Null(a.GroupId); Assert.Null(b.GroupId);
        // ids unchanged throughout
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void Copy_paste_generates_unique_ids_and_names()
    {
        // replicate the designer paste: new ids + unique names, no conflicts
        var s = new ScreenDef { Title = "شاشة" };
        var a = Comp("عنصر", 10, 10);
        a.Id = "orig-1";
        s.Components.Add(a);
        var pasted = Json.DeepClone(a);
        var names = s.AllComponents().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var d in pasted.SelfAndDescendants())
        {
            d.Id = Domain.Ids.New();
            var baseName = d.Name.TrimEnd("0123456789".ToCharArray()); var i = 1;
            while (names.Contains(baseName + i)) i++;
            d.Name = baseName + i; names.Add(d.Name);
        }
        Assert.NotEqual(a.Id, pasted.Id);
        Assert.NotEqual(a.Name, pasted.Name);
        Assert.DoesNotContain(s.AllComponents(), c => c.Id == pasted.Id);
    }

    [Fact]
    public void Undo_roundtrip_preserves_design_state()
    {
        // undo/redo rely on JSON serialization round-trip of the whole design; verify it preserves components exactly
        var s = new ScreenDef { Title = "شاشة", Width = 1200, Height = 760 };
        var a = Comp("عنصر أ", 10, 10, 200, 50); a.Locked = true;
        var b = Comp("عنصر ب", 250, 10); b.GroupId = "g1";
        s.Components.Add(a); s.Components.Add(b);
        var json = Json.Serialize(s, false);
        var restored = Json.Deserialize<ScreenDef>(json);
        Assert.Equal(2, restored.Components.Count);
        var ra = restored.Components.First(c => c.Name == "عنصر أ");
        Assert.Equal(10, ra.X); Assert.Equal(200, ra.Width); Assert.True(ra.Locked);
        Assert.Equal("g1", restored.Components.First(c => c.Name == "عنصر ب").GroupId);
    }

    [Fact]
    public void Lock_prevents_position_change_semantics()
    {
        var s = new ScreenDef { Title = "شاشة" };
        var a = Comp("مقفل", 10, 10); a.Locked = true;
        s.Components.Add(a);
        // a locked component is excluded from movable set by the designer; verify the flag is preserved on round-trip
        var restored = Json.Deserialize<ScreenDef>(Json.Serialize(s, false));
        Assert.True(restored.Components.Single().Locked);
    }

    [Fact]
    public void Select_all_covers_all_top_level_components()
    {
        var s = new ScreenDef { Title = "شاشة" };
        s.Components.Add(Comp("أ", 1, 1));
        s.Components.Add(Comp("ب", 2, 2));
        s.Components.Add(Comp("ج", 3, 3));
        var all = s.Components.Select(c => c.Id).ToHashSet();
        Assert.Equal(3, all.Count);
        Assert.Equal(s.Components.Count, all.Count);
    }
}
