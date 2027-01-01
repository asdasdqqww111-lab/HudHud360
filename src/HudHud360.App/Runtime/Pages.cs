using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Reporting;
using Syncfusion.UI.Xaml.Grid;

namespace HudHud360.App.Runtime;

/// <summary>Report page: on-screen preview of the real report data (grouped, with totals) plus PDF/XLSX/CSV export and print.</summary>
public sealed class ReportView : DockPanel
{
    private readonly SystemSession _s;
    private readonly ReportDef _r;
    private ConditionNode? _filter;
    private readonly SfDataGrid _grid = SfGrids.CreateReadOnly();
    private readonly TextBlock _info = Ui.Text("", 12, muted: true);
    private readonly bool _previewByExport;
    private readonly Button _advanced;
    /// <summary>Set by the host to offer converting this classic report to the advanced layout engine (original is backed up and kept).</summary>
    public Action? OpenAdvanced { get => _openAdvanced; set { _openAdvanced = value; _advanced.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible; } }
    private Action? _openAdvanced;

    public ReportView(SystemSession s, ReportDef r, ConditionNode? filter)
    {
        _s = s; _r = r; _filter = filter;
        // Query-backed previews keep copying disabled; table-backed reports allow it.
        SfGridAttach.Attach(_grid, s, "reportview.columns:" + r.Id, copyEnabled: r.QueryId is null);
        if (!s.User.CanRunReport(r.Id)) throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Permission, "ليست لديك صلاحية تشغيل هذا التقرير.");
        var t = s.Sys.Context.Design.Table(r.TableId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "جدول التقرير غير موجود.");
        Margin = new Thickness(12);
        var title = Ui.Title(r.ToString());
        var bar = Ui.Row(
            Ui.Btn("🖨 طباعة / PDF", () => Export("pdf", true), "Hh.PrimaryButton"),
            Ui.Btn("Excel", () => Export("xlsx", false)),
            Ui.Btn("CSV", () => Export("csv", false)),
            Ui.Btn("PDF", () => Export("pdf", false)),
            Ui.Btn("⏷ تصفية إضافية", () => { var f = FilterDialog.Edit(_s, t, _filter); if (f.Accepted) { _filter = f.Filter; Load(); } }),
            Ui.Btn("⟳ تحديث", Load), _info);
        _advanced = Ui.Btn("✨ المحرر المتقدم", () => _openAdvanced?.Invoke(), tooltip: "تصميم مرئي كامل: رأس وتذييل وصور وتوقيعات وترقيم صفحات ومعاينة مطابقة للطباعة");
        _advanced.Visibility = Visibility.Collapsed;
        bar.Children.Add(_advanced);
        bool Allowed(bool export)
        {
            if(!s.User.Can(t.Id,export ? TablePermission.Export : TablePermission.Print)) return false;
            if(r.QueryId is not {} id) return true;
            var q=s.Sys.Context.Design.Queries.FirstOrDefault(x=>x.Id==id);
            if(q==null) return false;
            try { s.Sys.Queries.DemandOutput(s.User,q,export);return true; }
            catch(Core.Common.HudHudException) {return false;}
        }
        var printAllowed=Allowed(false);var exportAllowed=Allowed(true);
        _previewByExport=!printAllowed && exportAllowed;
        bar.Children[0].IsEnabled=printAllowed;
        bar.Children[1].IsEnabled=bar.Children[2].IsEnabled=bar.Children[3].IsEnabled=exportAllowed;
        if(r.QueryId!=null)
        {
            bar.Children[4].Visibility=Visibility.Collapsed;
            // (copy disabled above for query-backed previews)
        }
        var head = new StackPanel { Children = { title, bar } };
        DockPanel.SetDock(head, Dock.Top);
        Children.Add(head);
        Children.Add(_grid);
        Load();
    }

    private void Load() => Ui.Run(() =>
    {
        _grid.ItemsSource=null; _info.Text="";
        var data = ReportDataBuilder.Build(_s.Sys, _s.User, _r, _filter, exporting: _previewByExport);
        var table = new DataTable();
        var headers = new List<string>();
        foreach (var c in data.Columns)
        {
            var basis = c.Header.Replace(".", "·").Replace("/", "∕").Replace("[", "(").Replace("]", ")");
            if(string.IsNullOrWhiteSpace(basis)) basis="عمود";
            var h=basis;var n=2;
            while(headers.Contains(h,StringComparer.OrdinalIgnoreCase)) h=$"{basis} ({n++})";
            headers.Add(h);table.Columns.Add(h,typeof(string));
        }
        var grouped = data.Groups.Count > 1 || data.Groups.Any(g => g.Key is not null);
        foreach (var g in data.Groups)
        {
            if (grouped) { var hr = table.NewRow(); hr[0] = $"▌ {g.Key ?? "(بدون)"} — {g.Rows.Count} سجل"; table.Rows.Add(hr); }
            foreach (var row in g.Rows) table.Rows.Add(row.Cast<object>().Take(table.Columns.Count).ToArray());
            if (grouped && g.Totals.Any(x => x is not null)) { var tr = table.NewRow(); for (var i = 0; i < Math.Min(g.Totals.Length, table.Columns.Count); i++) tr[i] = g.Totals[i] is { } v ? "Σ " + v : null; table.Rows.Add(tr); }
        }
        if (data.GrandTotals.Any(x => x is not null)) { var gt = table.NewRow(); for (var i = 0; i < Math.Min(data.GrandTotals.Length, table.Columns.Count); i++) gt[i] = data.GrandTotals[i] is { } v ? "الإجمالي: " + v : null; table.Rows.Add(gt); }
        _grid.Columns.Clear();
        foreach (var h in headers)
            _grid.Columns.Add(new GridTextColumn { MappingName = h, HeaderText = h, Width = 180, MinimumWidth = 70, AllowEditing = false, AllowFiltering = false, AllowGrouping = false, AllowSorting = false });
        _grid.ItemsSource = table.DefaultView;
        SfGridAttach.ApplyBound(_grid);
        _info.Text = $"{data.RowCount} سجل" + (data.FilterDescription is { Length: > 0 } fd ? $" • {fd}" : "") + (_filter is not null ? " • تصفية إضافية" : "");
    }, "تحميل التقرير");

    private void Export(string format, bool open)
    {
        if (_s.Sys.Exporter is null) return;
        string? path;
        if (open)
        {
            var dir = System.IO.Path.Combine(_s.Sys.Context.Paths.Reports, "طباعة");
            System.IO.Directory.CreateDirectory(dir);
            path = System.IO.Path.Combine(dir, $"{_r.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
        }
        else path = Ui.SaveFile(format == "xlsx" ? "Excel|*.xlsx" : format == "pdf" ? "PDF|*.pdf" : "CSV|*.csv", $"{_r}_{DateTime.Now:yyyyMMdd}.{format}", "تصدير التقرير");
        if (path is null) return;
        _ = Do(path);
        async Task Do(string p)
        {
            var done = await Ui.Busy(() => open
                ? ExportService.Write(ReportDataBuilder.Build(_s.Sys, _s.User, _r, _filter), "pdf", p)
                : _s.Sys.Exporter!.ExportReport(_s.User, _r.Id, format, p, _filter), "تصدير التقرير");
            if (done is null) return;
            if (open) Ui.OpenWithShell(done);
            else if (Ui.Confirm($"تم التصدير إلى:\n{done}\n\nفتح الملف؟", "تم التصدير", yes: "فتح", no: "إغلاق")) Ui.OpenWithShell(done);
        }
    }
}

/// <summary>Permission-aware global search over records, attachments and tasks.</summary>
public sealed class GlobalSearchView : DockPanel
{
    public GlobalSearchView(SystemSession s, string text, RuntimeWindow host)
    {
        Margin = new Thickness(12);
        var list = new ListBox();
        var header = Ui.Title($"نتائج البحث عن «{text}»");
        DockPanel.SetDock(header, Dock.Top);
        Children.Add(header); Children.Add(list);
        CancellationTokenSource? active=null;
        Unloaded+=(_,_)=>{active?.Cancel();list.Items.Clear();};
        Loaded+=(_,_)=>_ = Ui.RunAsync(async ()=>
        {
            active?.Cancel();
            using var request=new CancellationTokenSource();active=request;
            list.Items.Clear();header.Text="جارٍ البحث محلياً…";
            List<Engines.Search.SearchHit> hits;
            try {hits=await s.Sys.Search.GlobalAsync(s.User,text,request.Token);}
            catch(OperationCanceledException){return;}
            finally{if(active==request){active=null;header.Text=$"نتائج البحث عن «{text}»";}}
            if(request.IsCancellationRequested||!IsLoaded||s.User.IsRevoked)return;
            foreach (var group in hits.GroupBy(h => h.Source))
            {
                list.Items.Add(new ListBoxItem { Content = Ui.Text($"{group.Key} ({group.Count()})", 14, bold: true), IsEnabled = false });
                foreach (var h in group)
                {
                    var panel = new StackPanel { Margin = new Thickness(14, 2, 2, 4), Children = { Ui.Text(h.Title, 13, bold: true) } };
                    if (!string.IsNullOrWhiteSpace(h.Snippet)) panel.Children.Add(Ui.Text(h.Snippet!, 11, muted: true, wrap: true));
                    list.Items.Add(new ListBoxItem { Content = panel, Tag = h });
                }
            }
            if (hits.Count == 0) list.Items.Add(new ListBoxItem { Content = Ui.Text("لا توجد نتائج مطابقة (يُبحث فقط فيما تملك صلاحية عرضه).", 13, muted: true), IsEnabled = false });
        }, "البحث");
        list.MouseDoubleClick += (_, _) => Ui.Run(() =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: Engines.Search.SearchHit h }) return;
            if (h.TaskId is { } tid) TaskDialog.Show(s, tid);
            else if (h.AttachmentId is { } aid) Ui.OpenWithShell(s.Sys.Attachments.Open(s.User, aid));
            else if (h.TableId is not null && h.RecordId is { } rid && s.Sys.Context.Design.Table(h.TableId) is { } t) RecordFormWindow.Open(s, t, rid, null, null, host);
        });
    }
}

/// <summary>Read-only audit log viewer with filters, CSV export (permission) and hash-chain verification.
/// The UI offers no edit/delete. Honest limit: a local administrator with file access can still alter the database file;
/// the hash chain detects such tampering but cannot prevent it.</summary>
public sealed class AuditView : DockPanel
{
    private readonly SystemSession _s;
    private readonly SfDataGrid _grid = SfGrids.CreateReadOnly();
    private readonly TextBox _text = new() { Width = 180, ToolTip = "بحث نصي" };
    private readonly TextBox _user = new() { Width = 120, ToolTip = "اسم المستخدم" };
    private readonly ComboBox _table = new() { Width = 170, DisplayMemberPath = "Value", SelectedValuePath = "Key" };
    private readonly DatePicker _from = new() { Width = 130, ToolTip = "من تاريخ" };
    private readonly DatePicker _to = new() { Width = 130, ToolTip = "إلى تاريخ" };
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private List<AuditEntry> _rows = [];

    public AuditView(SystemSession s)
    {
        _s = s;
        s.User.Demand(SystemPermission.ViewAudit);
        Margin = new Thickness(12);
        var tables = new List<KeyValuePair<string, string>> { new("", "كل الجداول") };
        tables.AddRange(s.Sys.Context.Design.Tables.Select(t => new KeyValuePair<string, string>(t.Id, t.DisplayName)));
        _table.ItemsSource = tables; _table.SelectedIndex = 0;
        GridTextColumn C(string h, string p, double w) => new() { HeaderText = h, MappingName = p, Width = w > 0 ? w : 280, MinimumWidth = 60, AllowEditing = false };
        _grid.Columns.Add(C("#", nameof(AuditEntry.Id), 60));
        _grid.Columns.Add(C("الوقت", nameof(AuditEntry.At), 140));
        _grid.Columns.Add(C("المستخدم", nameof(AuditEntry.UserName), 100));
        _grid.Columns.Add(C("العملية", nameof(AuditEntry.Operation), 110));
        _grid.Columns.Add(C("الجدول", nameof(AuditEntry.TableName), 110));
        _grid.Columns.Add(C("السجل", nameof(AuditEntry.RecordId), 60));
        _grid.Columns.Add(C("النتيجة", nameof(AuditEntry.Result), 70));
        _grid.Columns.Add(C("المصدر", nameof(AuditEntry.Source), 110));
        _grid.Columns.Add(C("قبل", nameof(AuditEntry.OldValues), 0));
        _grid.Columns.Add(C("بعد", nameof(AuditEntry.NewValues), 0));
        SfGridAttach.Attach(_grid, s, "audit.columns");
        var export = Ui.Btn("تصدير CSV", Export);
        export.IsEnabled = s.User.Has(SystemPermission.ExportAudit);
        var bar = Ui.Row(Ui.Btn("بحث", Load, "Hh.PrimaryButton"), _text, _user, _table, _from, _to, export, Ui.Btn("🔐 التحقق من سلامة السجل", Verify));
        var head = new StackPanel { Children = { Ui.Title("سجل التدقيق"), Ui.Text("السجل للقراءة فقط ولا يمكن تعديله أو حذفه من الواجهة. سلسلة التجزئة تكشف أي تلاعب مباشر بملف قاعدة البيانات.", 12, muted: true, wrap: true), bar, _status } };
        DockPanel.SetDock(head, Dock.Top);
        Children.Add(head); Children.Add(_grid);
        Load();
    }

    private AuditFilter Filter() => new()
    {
        Text = string.IsNullOrWhiteSpace(_text.Text) ? null : _text.Text.Trim(),
        UserName = string.IsNullOrWhiteSpace(_user.Text) ? null : _user.Text.Trim(),
        TableId = _table.SelectedValue as string is { Length: > 0 } t ? t : null,
        From = _from.SelectedDate, To = _to.SelectedDate?.AddDays(1).AddSeconds(-1), Limit = 2000
    };

    private void Load() => Ui.Run(() =>
    {
        _rows = _s.Sys.Audit.Query(Filter(), _s.User);
        _grid.ItemsSource = _rows;
        _status.Text = $"{_rows.Count} قيد" + (_rows.Count >= 2000 ? " (أول 2000 — ضيّق البحث)" : "");
    }, "تحميل سجل التدقيق");

    private void Export()
    {
        _s.User.Demand(SystemPermission.ExportAudit);
        var path = Ui.SaveFile("CSV|*.csv", $"سجل_التدقيق_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        if (path is null) return;
        System.IO.File.WriteAllText(path, AuditService.ToCsv(_rows), new System.Text.UTF8Encoding(true));
        _s.Sys.Audit.Write(_s.User, "تصدير سجل التدقيق", newValues: new { Count = _rows.Count, File = System.IO.Path.GetFileName(path) }, source: "سجل التدقيق");
        Ui.Info($"تم تصدير {_rows.Count} قيد.");
    }

    private void Verify()
    {
        var (intact, brokenAt, count) = _s.Sys.Audit.VerifyChain();
        if (intact) Ui.Info($"سلسلة التدقيق سليمة ({count} قيد). لم يُكتشف أي تعديل مباشر.", "التحقق من السلامة");
        else Ui.Error($"تم اكتشاف خلل في سلسلة التدقيق عند القيد رقم {brokenAt}.\nهذا يعني أن قاعدة البيانات عُدّلت خارج التطبيق.", "التحقق من السلامة");
    }
}
