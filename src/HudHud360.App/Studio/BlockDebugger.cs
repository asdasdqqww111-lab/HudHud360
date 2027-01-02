using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Blocks;

namespace HudHud360.App.Studio;

/// <summary>
/// Block Debugger: connects to the real block execution engine. Pick a saved block graph,
/// choose a table (and optionally an existing record), run it with full tracing, and inspect
/// every step — entry, inputs, outputs, control flow and errors — exactly as the engine
/// produced them. Dry-run mode (default) simulates data changes so a graph can be verified
/// before any data is written; the run uses the live engine, not a mock.
/// </summary>
public sealed class BlockDebugger : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _graphs = new();
    private readonly ComboBox _tableCombo = new();
    private readonly TextBox _recordId = new() { Text = "" };
    private readonly CheckBox _dryRun = new() { Content = "تجربة فقط (لا كتابة بيانات)", IsChecked = true };
    private readonly TextBox _trace = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas") };
    private readonly TextBlock _summary = new();
    private readonly TextBlock _status = new();
    private string? _graphId, _failedNode;
    private int _revision;
    private readonly Button _run;

    public string Title => "تصحيح الكتل"; public string Icon => "alert-triangle";
    public FrameworkElement View { get; }

    public BlockDebugger(StudioWindow w)
    {
        _w = w;
        var (graphsPanel, graphs) = Kit.ListWithTools("مخططات الكتل", ("↻ تحديث", () => Ui.Run(Reload, "تحديث المخططات"), "إعادة تحميل قائمة المخططات"));
        _graphs = graphs;
        _graphs.MaxHeight = 250;
        _graphs.SelectionChanged += (_, _) =>
        {
            if (_graphs.SelectedItem is not ListBoxItem { Tag: string id } || _graphId == id) return;
            _graphId = id; ResetTrace();
        };

        var controls = new StackPanel { Margin = new Thickness(6) };
        controls.Children.Add(Ui.Btn("✎ تحرير المخطط", () =>
        {
            if (_graphId is { } id) _w.Show<BlockStudio>().OpenGraph(id, _failedNode);
            else _w.Show<BlockStudio>();
        }, tooltip: "العودة إلى المخطط وتحديد الكتلة المتعثرة إن وجدت"));
        controls.Children.Add(Kit.Row("الجدول (اختياري)", _tableCombo));
        controls.Children.Add(Kit.Row("رقم السجل (اختياري)", _recordId));
        controls.Children.Add(_dryRun);
        _run = Ui.Btn("▶ تشغيل مع التتبع", () => _ = RunAsync(), "Hh.PrimaryButton", "تنفيذ المخطط عبر المحرك الحقيقي وتظهر كل خطوة");
        controls.Children.Add(_run);
        controls.Children.Add(Ui.Btn("🕘 إصدارات التصميم", () => _w.Show<VersionsDesigner>()));
        Kit.LiveStatus(_summary); Kit.LiveStatus(_status);
        System.Windows.Automation.AutomationProperties.SetName(_trace, "سجل تتبع التنفيذ");

        _summary.Margin = new Thickness(0, 6, 0, 2);
        _status.Margin = new Thickness(0, 0, 0, 4);

        var left = new StackPanel { Children = { graphsPanel, controls } };
        var center = new DockPanel();
        DockPanel.SetDock(_summary, Dock.Top); DockPanel.SetDock(_status, Dock.Top);
        center.Children.Add(_summary); center.Children.Add(_status); center.Children.Add(_trace);
        View = Kit.ThreePane("blockdebug", "المخططات", "التتبع", Kit.Scroll(left), Kit.Panel(center), null, 300, 0);
        Reload();
    }

    internal void OpenGraph(string id)
    {
        _graphId = id;
        Reload();
    }

    public void Reload()
    {
        if (_w.Design.BlockGraph(_graphId) is null) _graphId = null;
        _graphs.Items.Clear();
        foreach (var g in _w.Design.BlockGraphs.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            _graphs.Items.Add(Kit.Item($"{g.Name} ({g.Nodes.Count} كتلة)", g.Id, $"{g.Id} — {g.Links.Count} رابط"));
        Kit.Select(_graphs, o => (string?)o == _graphId);

        _tableCombo.Items.Clear();
        foreach (var (id, label) in Kit.Tables(_w)) _tableCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        _tableCombo.SelectedIndex = 0;
        ResetTrace();
    }

    private void ResetTrace()
    {
        _revision++; _failedNode = null;
        _status.Text = ""; _dryRun.IsChecked = true; _recordId.Clear();
        _trace.Text = "اختر مخططاً ثم اضغط «تشغيل مع التتبع». تُقرأ البيانات من التصميم المحفوظ.";
        _summary.Text = "في انتظار التشغيل.";
    }

    private async Task RunAsync()
    {
        if (!_run.IsEnabled) return;
        _run.IsEnabled = false;
        var revision = _revision;
        _failedNode = null; _status.Text = "";
        try { await TraceAsync(revision); }
        catch (Exception ex)
        {
            if (_revision == revision) { _summary.Text = "فشل التتبع"; _status.Text = ex.Message; _trace.Clear(); }
        }
        finally { _run.IsEnabled = true; }
    }

    private async Task TraceAsync(int revision)
    {
        if (_graphId is null) { Ui.Error("اختر مخطط كتل أولاً."); return; }
        var g = _w.Design.BlockGraph(_graphId);
        if (g is null) { Ui.Error("المخطط غير موجود."); return; }
        var tableId = (_tableCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var t = _w.S.Sys.Context.Design.Table(tableId);
        if (tableId is not null && t is null) { Ui.Error("احفظ الجدول قبل التتبع."); return; }

        var ctrl = new BlockDebugController(_w.S.Sys.Blocks);
        var issues = ctrl.Validate(g, _w.Design).Where(i => i.IsError).ToList();
        if (issues.Count > 0)
        {
            _failedNode = issues.FirstOrDefault(i => i.NodeId != null)?.NodeId;
            _summary.Text = $"المخطط غير صالح: {issues.Count} خطأ";
            _trace.Text = string.Join("\n", issues.Select(i => $"✖ {i.Message}"));
            return;
        }

        var session = _w.S.User;
        long? recordId = long.TryParse(_recordId.Text.Trim(), out var rid) ? rid : null;
        Dictionary<string, object?>? record = null;
        if (!string.IsNullOrWhiteSpace(_recordId.Text) && (recordId is null or <= 0 || t is null))
        { Ui.Error("اختر جدولاً وأدخل رقم سجل موجباً أو اترك خانة السجل فارغة."); return; }
        if (recordId is not null && t is not null)
        {
            var row = _w.S.Sys.Records.Get(session, t, recordId.Value);
            if (row is null) { Ui.Error($"لم يُعثر على السجل رقم {recordId} في «{t}»."); return; }
            record = row;
        }

        var dry = _dryRun.IsChecked == true;
        if (!dry && !Ui.Confirm("أُوقف وضع التجربة. قد يعدّل المخطط البيانات الحقيقية أو يحذفها. هل تريد المتابعة؟", danger: true, yes: "تشغيل فعلي")) return;
        _trace.Text = "جارٍ التنفيذ…";
        _summary.Text = "جارٍ التشغيل…";
        var result = await ctrl.RunAsync(Json.DeepClone(g), session, t, recordId, record, dryRun: dry);
        if (revision != _revision) return;
        _failedNode = result.Result.FailedNodeId;
        _summary.Text = $"{(dry ? "تجربة" : "تشغيل فعلي")} · {(result.Result.Success ? "✅ نجاح" : "❌ فشل")} · {result.Result.Steps} خطوة · {result.Trace.Count} حدث تتبع";
        if (!result.Result.Success) _status.Text = result.Result.Error ?? "";
        var lines = result.Trace.Select(e => $"[{e.At:HH:mm:ss.fff}] {e.Kind}: {e.Title} — {e.Detail ?? ""}").ToList();
        if (result.Result.Log.Count > 0) { lines.Add(""); lines.Add("— سجل التنفيذ —"); lines.AddRange(result.Result.Log); }
        _trace.Text = string.Join("\n", lines);
    }
}
