using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.System;

namespace HudHud360.App.Studio;

/// <summary>
/// Audit Log Viewer (Phase 4): filter the tamper-evident audit chain by text/user/table/record/operation/date,
/// inspect old→new value differences (sensitive fields masked), export CSV and verify the hash chain.
/// Read-only — requires audit-view permission (enforced by the engine like everywhere else).
/// </summary>
public sealed class AuditViewerSection : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly TextBox _text = new();
    private readonly ComboBox _user = new() { MinWidth = 130 };
    private readonly ComboBox _table = new() { MinWidth = 150 };
    private readonly ComboBox _op = new() { MinWidth = 130 };
    private readonly TextBox _record = new() { Width = 80 };
    private readonly CheckBox _fromOn = new() { Content = "من", VerticalAlignment = VerticalAlignment.Center };
    private readonly DatePicker _from = new() { SelectedDate = DateTime.Today.AddDays(-30) };
    private readonly CheckBox _toOn = new() { Content = "إلى", VerticalAlignment = VerticalAlignment.Center };
    private readonly DatePicker _to = new();
    private readonly ListBox _results = new();
    private readonly StackPanel _detail = new();
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private List<AuditEntry> _entries = [];

    public string Title => "سجل التدقيق";
    public string Icon => "list";
    public FrameworkElement View { get; }

    public AuditViewerSection(StudioWindow w)
    {
        _w = w;
        VirtualizingPanel.SetIsVirtualizing(_results, true);
        VirtualizingPanel.SetVirtualizationMode(_results, VirtualizationMode.Recycling);
        AutomationProperties.SetName(_results, "نتائج سجل التدقيق");
        _op.Items.Add("كل العمليات");
        foreach (var op in new[] { "إنشاء", "تعديل", "حذف", "تسجيل دخول", "عرض", "تصدير", "استيراد", "إعدادات" }) _op.Items.Add(op);
        _op.SelectedIndex = 0;
        _user.Items.Add("كل المستخدمين"); _user.SelectedIndex = 0;
        try { foreach (var u in w.S.Sys.Users.Users()) _user.Items.Add(u.UserName); _user.SelectedIndex = 0; }
        catch { /* permission may hide the list; free-text filter still works below */ }

        var filters = new WrapPanel();
        void Add(string label, UIElement el)
        {
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 6) };
            cell.Children.Add(Ui.Text(label, 12.5, muted: true));
            ((FrameworkElement)cell.Children[0]).Margin = new Thickness(0, 0, 4, 0);
            cell.Children.Add(el);
            filters.Children.Add(cell);
        }
        _text.Width = 180; Add("بحث:", _text);
        Add("المستخدم:", _user);
        Add("الجدول:", _table);
        Add("العملية:", _op);
        Add("رقم السجل:", _record);
        Add("", _fromOn); Add("", _from);
        Add("", _toOn); Add("", _to);
        filters.Children.Add(Ui.Btn("بحث", Search, "Hh.PrimaryButton", "تنفيذ البحث في سجل التدقيق"));
        filters.Children.Add(Ui.Btn("تصدير CSV", ExportCsv, tooltip: "تصدير النتائج الحالية إلى ملف CSV (الحقول الحساسة مقنّعة)"));
        filters.Children.Add(Ui.Btn("التحقق من السلسلة", VerifyChain, tooltip: "إعادة حساب بصمات سلسلة التدقيق للكشف عن أي عبث"));

        _results.SelectionChanged += (_, _) => ShowDetail();
        var top = new DockPanel { Margin = new Thickness(12, 12, 12, 6) };
        DockPanel.SetDock(_count, Dock.Right);
        top.Children.Add(_count);
        top.Children.Add(filters);
        var split = Infrastructure.Layout.LayoutKit.ResizableSide(
            Kit.Panel(_results), Kit.Panel(Kit.Scroll(_detail)), "studio/audit-split", 520, 260, 900);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(split);
        View = root;
    }

    public void Reload()
    {
        _table.Items.Clear();
        _table.Items.Add("كل الجداول");
        foreach (var t in _w.Design.Tables) _table.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
        _table.SelectedIndex = 0;
        Search();
    }

    private void Search()
    {
        Ui.Run(() =>
        {
            var f = new AuditFilter
            {
                Text = string.IsNullOrWhiteSpace(_text.Text) ? null : _text.Text.Trim(),
                UserName = _user.SelectedIndex > 0 ? _user.SelectedItem?.ToString() : null,
                TableId = (_table.SelectedItem as ComboBoxItem)?.Tag as string,
                Operation = _op.SelectedIndex > 0 ? _op.SelectedItem?.ToString() : null,
                RecordId = long.TryParse(_record.Text.Trim(), out var rid) ? rid : null,
                From = _fromOn.IsChecked == true ? _from.SelectedDate : null,
                To = _toOn.IsChecked == true ? _to.SelectedDate?.AddDays(1) : null,
                Limit = 1000
            };
            _entries = _w.S.Sys.Audit.Query(f, _w.S.User);
            _results.Items.Clear();
            foreach (var e in _entries)
                _results.Items.Add(Kit.Item($"#{e.Id}  {e.At}  •  {e.Operation}  •  {e.UserName ?? "—"}  •  {e.TableName ?? "—"}{(e.RecordId is { } r ? $"  •  {r}" : "")}  •  {e.Result}", e.Id));
            _count.Text = $"القيود: {_entries.Count}";
            ShowDetail();
        }, "البحث في سجل التدقيق");
    }

    private void ShowDetail()
    {
        _detail.Children.Clear();
        if (_results.SelectedItem is not ListBoxItem { Tag: long id }) { _detail.Children.Add(Ui.Text("اختر قيداً لعرض فروق القيم قبل/بعد.", 12.5, muted: true, wrap: true)); return; }
        var e = _entries.FirstOrDefault(x => x.Id == id);
        if (e is null) return;
        _detail.Children.Add(Ui.Text($"قيد #{e.Id} — {e.Operation}", 15, bold: true));
        _detail.Children.Add(Ui.Text($"الوقت: {e.At}\nالمستخدم: {e.UserName ?? e.UserId ?? "—"}\nالجدول: {e.TableName ?? e.TableId ?? "—"}{(e.RecordId is { } r ? $"\nرقم السجل: {r}" : "")}\nالنتيجة: {e.Result}{(string.IsNullOrWhiteSpace(e.Source) ? "" : $"\nالمصدر: {e.Source}")}{(string.IsNullOrWhiteSpace(e.Reason) ? "" : $"\nالسبب: {e.Reason}")}", 12.5, wrap: true));
        _detail.Children.Add(Ui.Text("فروق القيم:", 13, bold: true));
        var lines = AuditDiff.Describe(e.OldValues, e.NewValues);
        if (lines.Count == 0) _detail.Children.Add(Ui.Text("لا فروق مفصّلة مسجلة لهذا القيد.", 12.5, muted: true, wrap: true));
        foreach (var line in lines) _detail.Children.Add(Ui.Text(line, 12.5, wrap: true));
    }

    private void ExportCsv()
    {
        if (_entries.Count == 0) { Ui.Info("لا توجد نتائج للتصدير — نفّذ بحثاً أولاً."); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "ملف CSV|*.csv", FileName = "audit.csv", DefaultExt = ".csv" };
        if (dlg.ShowDialog() != true) return;
        Ui.Run(() =>
        {
            System.IO.File.WriteAllText(dlg.FileName, AuditDiff.ToCsv(_entries), new System.Text.UTF8Encoding(true));
            Ui.Info($"تم تصدير {_entries.Count} قيد إلى:\n{dlg.FileName}", "تصدير سجل التدقيق");
        }, "تصدير سجل التدقيق");
    }

    private void VerifyChain()
    {
        Ui.Run(() =>
        {
            var r = _w.S.Sys.Audit.VerifyChain();
            Ui.Info(r.Intact ? $"سلسلة سجل التدقيق سليمة ({r.Count} قيد) — لم يُكتشف أي عبث." : $"تنبيه: تم اكتشاف عبث أو خلل في سجل التدقيق عند القيد {r.BrokenAt}.", "سلامة سجل التدقيق");
        }, "التحقق من سلسلة التدقيق");
    }
}
