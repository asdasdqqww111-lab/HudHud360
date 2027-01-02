using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Tasks;
using HudHud360.Reporting.Import;

namespace HudHud360.App.Runtime;

/// <summary>Visual, permission-aware query builder: rows of (field, operator, value) joined by AND/OR. No raw SQL.</summary>
public static class FilterDialog
{
    public readonly record struct Result(bool Accepted, ConditionNode? Filter);

    private sealed class Row
    {
        public ComboBox Field = null!, Op = null!; public TextBox Value = null!, Value2 = null!; public FrameworkElement Element = null!;
    }

    public static Result Edit(SystemSession s, TableDef t, ConditionNode? current, string title = "تصفية متقدمة")
    {
        var fields = t.OrderedFields.Where(f => !f.Settings.ExcludeFilter && s.User.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden && f.Type is not (FieldType.Secret or FieldType.Signature or FieldType.RichText)).ToList();
        var sysFields = new List<FieldDef>
        {
            new() { Id = SystemColumns.Id, Name = SystemColumns.Id, DisplayName = "رقم السجل", Type = FieldType.Integer },
            new() { Id = SystemColumns.CreatedAt, Name = SystemColumns.CreatedAt, DisplayName = "تاريخ الإنشاء", Type = FieldType.DateTime },
            new() { Id = SystemColumns.CreatedBy, Name = SystemColumns.CreatedBy, DisplayName = "أنشئ بواسطة", Type = FieldType.ShortText },
            new() { Id = SystemColumns.UpdatedAt, Name = SystemColumns.UpdatedAt, DisplayName = "آخر تعديل", Type = FieldType.DateTime },
        };
        var all = fields.Concat(sysFields).ToList();
        var w = new HhWindow(title, 820, 520, true);
        var rows = new List<Row>();
        var list = new StackPanel();
        var logic = new ComboBox { Width = 200, Items = { "يجب تحقق كل الشروط (و)", "يكفي تحقق أي شرط (أو)" }, SelectedIndex = current?.Logic == LogicOp.Or ? 1 : 0 };
        var saved = new ComboBox { Width = 220, DisplayMemberPath = nameof(Engines.Search.SavedSearch.Name), ToolTip = "عمليات البحث المحفوظة" };
        void Refill() => saved.ItemsSource = s.Sys.Search.Saved(s.User, t.Id);
        Refill();

        void AddRow(ConditionNode? n)
        {
            var r = new Row
            {
                Field = new ComboBox { Width = 190, ItemsSource = all, DisplayMemberPath = nameof(FieldDef.DisplayName) },
                Op = new ComboBox { Width = 150, ItemsSource = ConditionNode.ArabicOps, DisplayMemberPath = "Value", SelectedValuePath = "Key" },
                Value = new TextBox { Width = 170 }, Value2 = new TextBox { Width = 110, ToolTip = "القيمة الثانية (بين)" }
            };
            r.Field.SelectedItem = n?.Field is null ? all.FirstOrDefault() : all.FirstOrDefault(f => f.Id == n.Field || f.Name == n.Field) ?? all.FirstOrDefault();
            r.Op.SelectedValue = n?.Operator ?? CompareOp.Contains;
            r.Value.Text = n?.Value ?? ""; r.Value2.Text = n?.Value2 ?? "";
            void Sync()
            {
                var op = r.Op.SelectedValue as CompareOp? ?? CompareOp.Equals;
                r.Value.IsEnabled = op is not (CompareOp.IsEmpty or CompareOp.IsNotEmpty);
                r.Value2.Visibility = op == CompareOp.Between ? Visibility.Visible : Visibility.Collapsed;
                if (r.Field.SelectedItem is FieldDef f && f.Settings.Choices.Count > 0) r.Value.ToolTip = "الخيارات: " + string.Join("، ", f.Settings.Choices);
                else r.Value.ToolTip = op == CompareOp.In ? "قيم مفصولة بفاصلة" : "القيمة. يمكن كتابة @اليوم أو @أنا";
            }
            r.Op.SelectionChanged += (_, _) => Sync(); r.Field.SelectionChanged += (_, _) => Sync(); Sync();
            var remove = Ui.Btn("✕", () => { rows.Remove(r); list.Children.Remove(r.Element); }, tooltip: "حذف الشرط");
            r.Element = Ui.Row(r.Field, r.Op, r.Value, r.Value2, remove);
            r.Element.Margin = new Thickness(0, 3, 0, 3);
            rows.Add(r); list.Children.Add(r.Element);
        }

        void LoadNode(ConditionNode? node)
        {
            rows.Clear(); list.Children.Clear();
            var items = node is null ? [] : node.Kind == ConditionKind.Group ? node.Children.Where(c => c.Kind == ConditionKind.Comparison).ToList() : node.Kind == ConditionKind.Comparison ? [node] : new List<ConditionNode>();
            foreach (var c in items) AddRow(c);
            if (rows.Count == 0) AddRow(null);
            logic.SelectedIndex = node?.Logic == LogicOp.Or ? 1 : 0;
        }
        LoadNode(current);

        ConditionNode? Build()
        {
            var nodes = new List<ConditionNode>();
            foreach (var r in rows)
            {
                if (r.Field.SelectedItem is not FieldDef f || r.Op.SelectedValue is not CompareOp op) continue;
                var v = r.Value.Text.Trim();
                if (v.Length == 0 && op is not (CompareOp.IsEmpty or CompareOp.IsNotEmpty)) continue;
                var n = ConditionNode.Compare(f.Id, op, v, op == CompareOp.Between ? r.Value2.Text.Trim() : null);
                if (v == "@اليوم") { n.RightKind = OperandKind.Today; n.Value = null; }
                else if (v == "@أنا") { n.RightKind = OperandKind.CurrentUser; n.Value = null; }
                nodes.Add(n);
            }
            if (nodes.Count == 0) return null;
            var g = logic.SelectedIndex == 1 ? ConditionNode.Any([.. nodes]) : ConditionNode.All([.. nodes]);
            Engines.Search.SearchService.Validate(t, new Engines.Search.VisualQuery { TableId = t.Id, Filter = g });
            return g;
        }

        Result result = new(false, current);
        var add = Ui.Btn("＋ شرط", () => AddRow(null));
        var clear = Ui.Btn("مسح التصفية", () => { result = new(true, null); w.DialogResult = true; });
        var apply = Ui.Btn("تطبيق", () => Ui.Run(() => { result = new(true, Build()); w.DialogResult = true; }), "Hh.PrimaryButton");
        var save = Ui.Btn("حفظ البحث…", () => Ui.Run(() =>
        {
            var q = new Engines.Search.VisualQuery { TableId = t.Id, Filter = Build() };
            var name = Ui.Prompt("حفظ البحث", "اسم البحث:");
            if (string.IsNullOrWhiteSpace(name)) return;
            var shared = s.User.IsAdmin && Ui.Confirm("هل تريد مشاركة هذا البحث مع جميع المستخدمين؟", "مشاركة", yes: "مشاركة", no: "لي فقط");
            s.Sys.Search.Save(s.User, name, q, shared); Refill();
        }));
        var del = Ui.Btn("حذف المحفوظ", () => Ui.Run(() => { if (saved.SelectedItem is Engines.Search.SavedSearch ss && Ui.Confirm($"حذف البحث «{ss.Name}»؟")) { s.Sys.Search.DeleteSaved(s.User, ss.Id); Refill(); } }));
        saved.SelectionChanged += (_, _) => { if (saved.SelectedItem is Engines.Search.SavedSearch ss) Ui.Run(() => LoadNode(ss.Query.Filter)); };
        var top = Ui.Row(Ui.Text("الربط:"), logic, Ui.Text("  محفوظ:"), saved, del);
        var bottom = Ui.Row(apply, add, save, clear, Ui.Btn("إلغاء", () => w.DialogResult = false));
        var dock = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(top); dock.Children.Add(bottom);
        dock.Children.Add(new ScrollViewer { Content = list, Margin = new Thickness(0, 10, 0, 10) });
        w.Content = dock;
        return w.ShowDialog() == true ? result : new(false, current);
    }
}

/// <summary>Searchable picker that returns one record id from a table.</summary>
public static class RecordPicker
{
    public static long? Pick(SystemSession s, TableDef t, string? title = null)
    {
        var w = new HhWindow(title ?? $"اختيار من {t.DisplayName}", 820, 560, true);
        var grid = new RecordGrid(s, t, null, null, toolbar: true) { Margin = new Thickness(12) };
        long? picked = null;
        var ok = Ui.Btn("اختيار", () => { picked = grid.SelectedId; if (picked is not null) w.DialogResult = true; }, "Hh.PrimaryButton");
        grid.SelectedChanged += id => ok.IsEnabled = id is not null;
        var dock = new DockPanel();
        var bar = Ui.Row(ok, Ui.Btn("إلغاء", () => w.DialogResult = false)); bar.Margin = new Thickness(12, 0, 12, 12);
        DockPanel.SetDock(bar, Dock.Bottom); dock.Children.Add(bar); dock.Children.Add(grid);
        w.Content = dock;
        grid.Reload();
        return w.ShowDialog() == true ? picked : null;
    }
}

/// <summary>Attachments of a record: add, open, export copy, soft-delete. Files live outside the database.</summary>
public sealed class AttachmentsPanel : DockPanel
{
    private readonly SystemSession _s; private readonly TableDef _t; private readonly long _id;
    private readonly DataGrid _grid = Grids.CreateReadOnly();

    public AttachmentsPanel(SystemSession s, TableDef t, long id)
    {
        _s = s; _t = t; _id = id;
        _grid.Columns.Add(Grids.Text("الملف", nameof(Engines.Files.AttachmentInfo.FileName), 260, 80));
        _grid.Columns.Add(Grids.Text("الحجم", nameof(Engines.Files.AttachmentInfo.SizeText), 90, 60));
        _grid.Columns.Add(Grids.Text("أضيف", nameof(Engines.Files.AttachmentInfo.AddedAt), 140, 80));
        _grid.Columns.Add(Grids.Text("بواسطة", nameof(Engines.Files.AttachmentInfo.AddedBy), 110, 60));
        GridAttach.Attach(_grid, s, "attachments.columns:" + t.Id);
        var canEdit = s.User.Can(t.Id, TablePermission.Edit);
        var bar = Ui.Row(
            Ui.Btn("＋ إرفاق ملفات", Add, "Hh.PrimaryButton"),
            Ui.Btn("فتح", () => Ui.Run(() => { if (_grid.SelectedItem is Engines.Files.AttachmentInfo a) Ui.OpenWithShell(_s.Sys.Attachments.Open(_s.User, a.Id)); })),
            Ui.Btn("حفظ نسخة…", SaveCopy),
            Ui.Btn("حذف", Remove, "Hh.DangerButton"));
        bar.IsEnabled = true; bar.Children[0].IsEnabled = canEdit; bar.Children[3].IsEnabled = canEdit;
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar); Children.Add(_grid);
        _grid.MouseDoubleClick += (_, _) => Ui.Run(() => { if (_grid.SelectedItem is Engines.Files.AttachmentInfo a) Ui.OpenWithShell(_s.Sys.Attachments.Open(_s.User, a.Id)); });
        AllowDrop = canEdit;
        Drop += (_, e) => Ui.Run(() =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { foreach (var f in files) _s.Sys.Attachments.Add(_s.User, f, _t.Id, _id); Reload(); }
        }, "إرفاق");
        Reload();
    }

    private void Reload() => Ui.Run(() => _grid.ItemsSource = _s.Sys.Attachments.ForRecord(_s.User, _t.Id, _id));

    private void Add() => Ui.Run(() =>
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "اختيار ملفات للإرفاق" };
        if (dlg.ShowDialog() != true) return;
        var errors = new List<string>();
        foreach (var f in dlg.FileNames)
        {
            try { _s.Sys.Attachments.Add(_s.User, f, _t.Id, _id); }
            catch (Core.Common.HudHudException ex) { errors.Add($"{System.IO.Path.GetFileName(f)}: {ex.Message}"); }
        }
        Reload();
        if (errors.Count > 0) Ui.Error(string.Join("\n", errors), "تعذر إرفاق بعض الملفات");
    }, "إرفاق");

    private void SaveCopy() => Ui.Run(() =>
    {
        if (_grid.SelectedItem is not Engines.Files.AttachmentInfo a) return;
        var dest = Ui.SaveFile("كل الملفات|*.*", a.FileName);
        if (dest is null) return;
        _s.Sys.Attachments.ExportTo(_s.User, a.Id, dest);
    });

    private void Remove() => Ui.Run(() =>
    {
        if (_grid.SelectedItem is not Engines.Files.AttachmentInfo a || !Ui.Confirm($"حذف المرفق «{a.FileName}»؟", "حذف مرفق", danger: true, yes: "حذف")) return;
        _s.Sys.Attachments.Delete(_s.User, a.Id);
        Reload();
    });
}

/// <summary>Tasks linked to one record.</summary>
public sealed class RecordTasksPanel : DockPanel
{
    private readonly SystemSession _s; private readonly TableDef _t; private readonly long _id;
    private readonly DataGrid _grid = Grids.CreateReadOnly();

    public RecordTasksPanel(SystemSession s, TableDef t, long id)
    {
        _s = s; _t = t; _id = id;
        TasksView.AddColumns(_grid);
        GridAttach.Attach(_grid, s, "recordtasks.columns");
        var bar = Ui.Row(Ui.Btn("＋ مهمة لهذا السجل", NewTask, "Hh.PrimaryButton"), Ui.Btn("فتح", () => { if (_grid.SelectedItem is TaskItem ti) { TaskDialog.Show(_s, ti.Id); Reload(); } }));
        bar.Children[0].IsEnabled = s.User.Has(SystemPermission.ManageTasks);
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar); Children.Add(_grid);
        _grid.MouseDoubleClick += (_, _) => { if (_grid.SelectedItem is TaskItem ti) { TaskDialog.Show(_s, ti.Id); Reload(); } };
        Reload();
    }

    private void Reload() => Ui.Run(() => _grid.ItemsSource = _s.Sys.Tasks.List(_s.User, TaskListFilter.All, null, _t.Id, _id));
    private void NewTask() { if (TaskDialog.Create(_s, _t.Id, _id)) Reload(); }
}

/// <summary>CSV/XLSX import wizard with column mapping, validation preview and undo-able batches.</summary>
public static class ImportWizard
{
    public static bool Run(SystemSession s, TableDef t)
    {
        s.User.Demand(t.Id, TablePermission.Import, t.DisplayName);
        var path = Ui.OpenFile("ملفات البيانات|*.xlsx;*.csv;*.txt|Excel|*.xlsx|CSV|*.csv;*.txt", "اختيار ملف للاستيراد");
        if (path is null) return false;
        // Phase 4 wizard step 1: pick the worksheet when the workbook has several (CSV has one sheet).
        string? sheet = null;
        if (path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            List<string> sheets = [];
            Ui.Run(() => sheets = TabularReader.ListSheets(path), "قراءة أوراق Excel");
            if (sheets.Count > 1)
            {
                sheet = Ui.Choose("اختيار ورقة Excel", "الملف يحتوي على عدة أوراق — اختر الورقة المراد استيرادها:", sheets, x => x);
                if (sheet is null) return false;
            }
            else if (sheets.Count == 1) sheet = sheets[0];
        }
        TabularFile? file = null;
        Ui.Run(() => file = TabularReader.Read(path, sheet), "قراءة الملف");
        if (file is null) return false;
        if (file.Rows.Count == 0) { Ui.Info("الملف لا يحتوي على صفوف بيانات."); return false; }
        var svc = new ImportService(s.Sys);
        var targets = new List<KeyValuePair<string, string>> { new("", "— تجاهل —") };
        targets.AddRange(t.OrderedFields.Where(ImportService.Importable).Select(f => new KeyValuePair<string, string>(f.Id, f.DisplayName + (f.Required ? " *" : ""))));

        var w = new HhWindow($"استيراد إلى {t.DisplayName} — {System.IO.Path.GetFileName(path)}", 900, 640, true);
        var mapPanel = new StackPanel();
        var preview = new TextBox { IsReadOnly = true, Height = 160, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Dictionary<int, ComboBox> combos = [];
        // (Re)builds the mapping rows from the current file content (auto-map + samples). Reused when the
        // header row changes in step 1 (Excel files with title rows above the real header).
        void RebuildMap()
        {
            mapPanel.Children.Clear();
            combos = [];
            var f = file ?? throw new InvalidOperationException("لم تُقرأ بيانات الملف بعد.");
            var mapNow = ImportService.AutoMap(t, f);
            for (var i = 0; i < f.Headers.Count; i++)
            {
                var sample = string.Join(" | ", f.Rows.Take(3).Select(r => i < r.Length ? r[i] ?? "" : "")).Trim();
                var cb = new ComboBox { Width = 240, ItemsSource = targets, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = mapNow.TryGetValue(i, out var fid) ? fid : "" };
                combos[i] = cb;
                var head = Ui.Text(f.Headers[i], 13, bold: true); head.Width = 200;
                var smp = Ui.Text(sample, 13, muted: true, wrap: true);
                smp.MaxWidth = 320;
                mapPanel.Children.Add(Ui.Row(head, Ui.Text("←"), cb, smp));
            }
            preview.Clear();
        }
        RebuildMap();
        var skip = new CheckBox { Content = "تخطي الصفوف غير الصالحة واستيراد الصالح فقط", IsChecked = true };
        Dictionary<int, string> Mapping() => combos.Where(c => c.Value.SelectedValue is string { Length: > 0 }).ToDictionary(c => c.Key, c => (string)c.Value.SelectedValue);
        var imported = false;
        var check = Ui.Btn("فحص البيانات", () => Ui.Run(() =>
        {
            var p = svc.Preview(s.User, t, file, Mapping());
            var lines = new List<string> { $"عدد الصفوف: {p.Rows.Count} — صالحة: {p.ValidCount} — بها أخطاء: {p.InvalidCount}" };
            lines.AddRange(p.Warnings.Select(x => "⚠ " + x));
            lines.AddRange(p.Rows.Where(r => !r.Valid).Take(50).Select(r => $"الصف {r.RowNumber}: {string.Join("؛ ", r.Errors)}"));
            preview.Text = string.Join("\n", lines);
        }, "فحص"));
        var go = Ui.Btn("استيراد", () => Ui.Run(() =>
        {
            var p = svc.Preview(s.User, t, file, Mapping());
            if (p.ValidCount == 0) { Ui.Error("لا توجد صفوف صالحة للاستيراد. راجع الربط والأخطاء."); return; }
            if (!Ui.Confirm($"سيتم استيراد {p.ValidCount} سجل" + (p.InvalidCount > 0 ? (skip.IsChecked == true ? $" وتخطي {p.InvalidCount} صف به أخطاء" : $" — يوجد {p.InvalidCount} صف به أخطاء وسيتوقف الاستيراد") : "") + ".\nيمكن التراجع عن هذه الدفعة لاحقاً.", "تأكيد الاستيراد")) return;
            var r = svc.Import(s.User, t, file, Mapping(), skip.IsChecked == true);
            imported = r.Inserted > 0;
            Ui.Info($"تم استيراد {r.Inserted} سجل، وتخطي {r.Skipped}." + (r.Errors.Count > 0 ? "\n" + string.Join("\n", r.Errors.Take(20)) : ""), "نتيجة الاستيراد");
            w.DialogResult = true;
        }, "استيراد"), "Hh.PrimaryButton");
        var undo = Ui.Btn("التراجع عن دفعة سابقة…", () => Ui.Run(() =>
        {
            var batches = svc.Batches(s.User, t.Id).Where(b => !b.Undone).ToList();
            if (batches.Count == 0) { Ui.Info("لا توجد دفعات استيراد قابلة للتراجع."); return; }
            var b = Ui.Choose("التراجع عن استيراد", "اختر الدفعة:", batches, x => $"{x.At} — {x.FileName} — {x.Count} سجل — {x.UserName}");
            if (b is null || !Ui.Confirm($"حذف {b.Count} سجل أُضيفت في هذه الدفعة؟ (السجلات التي عُدلت بعد الاستيراد أو ترتبط بها سجلات أخرى ستبقى)", "تأكيد", danger: true, yes: "تراجع")) return;
            var (deleted, kept) = svc.Undo(s.User, b.Id);
            imported = true;
            Ui.Info($"تم حذف {deleted} سجل." + (kept.Count > 0 ? $"\nبقي {kept.Count}:\n" + string.Join("\n", kept.Take(15)) : ""));
        }));
        var errBtn = Ui.Btn("تصدير تقرير الأخطاء", () => Ui.Run(() =>
        {
            var p = svc.Preview(s.User, t, file!, Mapping());
            if (p.InvalidCount == 0) { Ui.Info("لا توجد صفوف بها أخطاء في المعاينة الحالية."); return; }
            var savePath = Ui.SaveFile("تقارير نصية|*.txt", "import-errors.txt", "حفظ تقرير أخطاء الاستيراد");
            if (savePath is null) return;
            System.IO.File.WriteAllText(savePath, ImportService.BuildErrorReport(p, System.IO.Path.GetFileName(path)), new System.Text.UTF8Encoding(true));
            Ui.Info($"تم حفظ تقرير أخطاء الاستيراد ({p.InvalidCount} صف بها أخطاء).", "تصدير تقرير الأخطاء");
        }, "تصدير تقرير الأخطاء"));
        var body = new DockPanel { Margin = new Thickness(14) };
        var headText = Ui.Text($"تم العثور على {file!.Rows.Count} صف و{file.Headers.Count} عمود. اربط كل عمود بالحقل المناسب (الربط التلقائي مقترح وقابل للتعديل يدوياً):", 13);
        // Phase 4 wizard step 1 (Excel): choose the header row when title rows precede it; re-reads + re-maps.
        var headerRowBox = new ComboBox { Width = 180, Margin = new Thickness(8, 0, 0, 0), ToolTip = "صف العناوين في الورقة: «تلقائي» يكشف أغنى صف. اختر رقم الصف عند وجود صفوف عنوان إضافية في الأعلى" };
        headerRowBox.Items.Add("صف العناوين: تلقائي");
        for (var hr = 1; hr <= 10; hr++) headerRowBox.Items.Add($"صف العناوين: {hr}");
        headerRowBox.SelectedIndex = 0;
        headerRowBox.SelectionChanged += (_, _) =>
        {
            if (headerRowBox.SelectedIndex <= 0) return;
            var hr = headerRowBox.SelectedIndex;
            Ui.Run(() =>
            {
                var re = TabularReader.Read(path, sheet, headerRow: hr);
                if (re.Rows.Count == 0) { Ui.Info("الصف المختار لا يترك صفوف بيانات بعد العناوين — اختر صف عناوين أبكر."); return; }
                file = re;
                headText.Text = $"تم العثور على {re.Rows.Count} صف و{re.Headers.Count} عمود. اربط كل عمود بالحقل المناسب (الربط التلقائي مقترح وقابل للتعديل يدوياً):";
                RebuildMap();
            }, "إعادة قراءة الملف بصف عناوين مختلف");
        };
        var head2 = Ui.Row(headText, headerRowBox);
        var bottom = new StackPanel { Children = { Ui.Text("نتيجة الفحص:", 12, bold: true), preview, skip, Ui.Row(go, check, errBtn, undo, Ui.Btn("إلغاء", () => w.DialogResult = false)) } };
        DockPanel.SetDock(head2, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(head2); body.Children.Add(bottom);
        body.Children.Add(new ScrollViewer { Content = mapPanel, Margin = new Thickness(0, 8, 0, 8) });
        w.Content = body;
        w.ShowDialog();
        return imported;
    }
}
