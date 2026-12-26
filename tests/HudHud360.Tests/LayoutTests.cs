using HudHud360.Core.Ui;
using HudHud360.Domain.Ui;

namespace HudHud360.Tests;

/// <summary>Layout persistence engine: round-trip, crash safety, corruption fallback, migration, validation and named layouts.</summary>
[Trait("Category", "UITests")]
public class LayoutTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hh-layout-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private LayoutStore NewStore() => new(_dir);

    private static PanelState Panel(string id, double size, PanelDock dock = PanelDock.End, PanelVisibility st = PanelVisibility.Normal) =>
        new() { Id = id, Size = size, Dock = dock, HomeDock = dock, State = st };

    [Fact]
    public void Panel_states_and_values_round_trip_through_disk()
    {
        var s = NewStore();
        s.SetPanel("studio-abc", Panel("studio.screens/inspector", 377, PanelDock.Start, PanelVisibility.Minimized));
        s.SetPanel("studio-abc", new PanelState { Id = "studio.data/list", Dock = PanelDock.Float, FloatX = 100, FloatY = 120, FloatWidth = 500, FloatHeight = 600, Pinned = true });
        s.SetValue("studio-abc", "studio/nav/width", 244);
        s.Save("studio-abc");

        var r = NewStore();
        var p = r.GetPanel("studio-abc", "studio.screens/inspector")!;
        Assert.Equal(377, p.Size);
        Assert.Equal(PanelDock.Start, p.Dock);
        Assert.Equal(PanelVisibility.Minimized, p.State);
        var f = r.GetPanel("studio-abc", "studio.data/list")!;
        Assert.Equal(PanelDock.Float, f.Dock);
        Assert.True(f.Pinned);
        Assert.Equal(500, f.FloatWidth);
        Assert.Equal(244, r.GetValue("studio-abc", "studio/nav/width"));
        Assert.True(double.IsNaN(r.GetPanel("studio-abc", "studio.data/list")!.Size)); // "unset" survives as NaN
        Assert.Empty(r.Problems);
    }

    [Fact]
    public void Writes_are_atomic_and_keep_the_previous_file_as_backup()
    {
        var s = NewStore();
        s.SetValue("runtime-x", "a/b", 1); s.Save("runtime-x");
        s.SetValue("runtime-x", "a/b", 2); s.Save("runtime-x");
        var path = s.PathOf("runtime-x");
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".bak"));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(2, NewStore().GetValue("runtime-x", "a/b"));
    }

    [Fact]
    public void Corrupt_file_falls_back_to_the_backup_and_keeps_a_copy_of_the_bad_file()
    {
        var s = NewStore();
        s.SetValue("manager", "manager/nav/width", 260); s.Save("manager");
        s.SetValue("manager", "manager/nav/width", 300); s.Save("manager");   // .bak now holds 260
        File.WriteAllText(s.PathOf("manager"), "{ this is not json");      // simulated crash / disk error

        var r = NewStore();
        Assert.Equal(260, r.GetValue("manager", "manager/nav/width"));
        Assert.Contains(r.Problems["manager"], p => p.Contains("النسخة الاحتياطية", StringComparison.Ordinal));
        Assert.NotEmpty(Directory.GetFiles(_dir, "manager.layout.json.corrupt-*"));
    }

    [Fact]
    public void Corrupt_file_and_backup_fall_back_to_defaults_without_throwing()
    {
        var s = NewStore();
        File.WriteAllText(s.PathOf("global"), "[]");
        File.WriteAllText(s.PathOf("global") + ".bak", "\u0000\u0001garbage");
        var f = NewStore().Load("global");
        Assert.Empty(f.Current.Panels);
        Assert.Equal(UiLayout.CurrentVersion, f.Version);
    }

    [Fact]
    public void Sanitize_repairs_sizes_offscreen_windows_and_double_maximise()
    {
        var l = new UiLayout();
        l.Panels["h/a"] = Panel("h/a", double.PositiveInfinity);
        l.Panels["h/b"] = Panel("h/b", 5, st: PanelVisibility.Maximized);
        l.Panels["h/c"] = new PanelState { Dock = PanelDock.Float, FloatX = 99999, FloatY = -5000, FloatWidth = 10, FloatHeight = double.NaN, State = PanelVisibility.Maximized };
        l.Values["h/x"] = double.NaN;
        var fixes = LayoutRules.Sanitize(l, (0, 0, 1920, 1080));
        Assert.NotEmpty(fixes);
        Assert.True(double.IsNaN(l.Panels["h/a"].Size));
        Assert.Equal(LayoutRules.MinPanelSize, l.Panels["h/b"].Size);
        var c = l.Panels["h/c"];
        Assert.InRange(c.FloatX, 0, 1920 - LayoutRules.MinVisibleOnScreen);
        Assert.InRange(c.FloatY, 0, 1080 - 40);
        Assert.True(c.FloatWidth >= LayoutRules.MinFloatSize && c.FloatHeight >= LayoutRules.MinFloatSize);
        Assert.Single(l.Panels.Values, p => p.State == PanelVisibility.Maximized);
        Assert.False(l.Values.ContainsKey("h/x"));
        Assert.Empty(LayoutRules.Sanitize(l, (0, 0, 1920, 1080))); // idempotent
    }

    [Fact]
    public void Unversioned_files_are_migrated()
    {
        var s = NewStore();
        File.WriteAllText(s.PathOf("old"), """{ "current": { "panels": { "h/p": { "dock": "End", "size": 300 } } } }""");
        var f = NewStore().Load("old");
        Assert.Equal(UiLayout.CurrentVersion, f.Current.Version);
        Assert.Equal(PanelDock.End, f.Current.Panels["h/p"].HomeDock);
        Assert.Equal(300, f.Current.Panels["h/p"].Size);
    }

    [Fact]
    public void Named_layouts_save_switch_copy_rename_delete()
    {
        var s = NewStore();
        s.SetPanel("st", Panel("h/p", 300));
        s.SaveAs("st", "عمل");
        Assert.Throws<InvalidOperationException>(() => s.SaveAs("st", "عمل"));
        Assert.Throws<ArgumentException>(() => s.SaveAs("st", "   "));
        s.SetPanel("st", Panel("h/p", 500));
        s.SaveAs("st", "عرض واسع");
        s.Switch("st", "عمل");
        Assert.Equal(300, s.GetPanel("st", "h/p")!.Size);
        Assert.Equal("عمل", s.ActiveName("st"));
        s.Copy("st", "عمل", "نسخة");
        s.Rename("st", "نسخة", "مراجعة");
        Assert.Equal(["عرض واسع", "عمل", "مراجعة"], s.Names("st").OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.True(s.Delete("st", "مراجعة"));
        Assert.False(s.Delete("st", "مراجعة"));
        Assert.Equal(300, s.GetPanel("st", "h/p")!.Size); // deleting a named layout never changes what is on screen
        s.Save("st");
        Assert.Equal(2, NewStore().Names("st").Count);
    }

    [Fact]
    public void Export_import_validates_and_never_overwrites()
    {
        var s = NewStore();
        s.SetPanel("st", Panel("h/p", 333));
        s.SaveAs("st", "تخطيطي");
        var file = Path.Combine(_dir, "x.hhlayout.json");
        s.Export("st", "تخطيطي", file);
        var n1 = s.Import("st", file);
        Assert.Equal("تخطيطي (2)", n1);
        File.WriteAllText(Path.Combine(_dir, "bad.json"), "{ nope");
        var before = s.Names("st").Count;
        Assert.Throws<InvalidOperationException>(() => s.Import("st", Path.Combine(_dir, "bad.json")));
        Assert.Equal(before, s.Names("st").Count);
    }

    [Fact]
    public void Reset_of_one_screen_keeps_other_screens_and_named_layouts()
    {
        var s = NewStore();
        s.SetPanel("st", Panel("studio.screens/inspector", 400));
        s.SetPanel("st", Panel("studio.data/list", 250));
        s.SetValue("st", "studio.screens/zoom", 1.5);
        s.SaveAs("st", "محفوظ");
        Assert.Equal(2, s.ResetHost("st", "studio.screens"));
        Assert.Null(s.GetPanel("st", "studio.screens/inspector"));
        Assert.NotNull(s.GetPanel("st", "studio.data/list"));
        s.ResetAll("st");
        Assert.Null(s.GetPanel("st", "studio.data/list"));
        Assert.Contains("محفوظ", s.Names("st"));
    }

    [Fact]
    public void Global_defaults_apply_under_system_layouts()
    {
        var s = NewStore();
        s.SetValue(LayoutStore.GlobalScope, "studio/nav/width", 210);
        s.SetValue(LayoutStore.GlobalScope, "runtime/nav/width", 250);
        s.SetValue("studio-1", "studio/nav/width", 300);
        var eff = s.Effective("studio-1");
        Assert.Equal(300, eff.Values["studio/nav/width"]);
        Assert.Equal(250, eff.Values["runtime/nav/width"]);
    }

    [Fact]
    public void Scope_names_cannot_escape_the_layouts_folder()
    {
        var s = NewStore();
        var p = s.PathOf("../../Data/Systems/x/System");
        Assert.Equal(Path.GetFullPath(_dir), Path.GetDirectoryName(Path.GetFullPath(p)));
        Assert.EndsWith(".layout.json", p);
    }
}
