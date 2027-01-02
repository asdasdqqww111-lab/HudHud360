using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

// ============================================================================ Reports
/// <summary>Report designer: columns (fields, related paths, expressions), aggregates, grouping, filter, sorting,
/// header/footer, logo, page numbers, signatures, orientation, RTL — with live preview on real data.</summary>
public sealed class ReportsDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _reports;
    private readonly StackPanel _editor = new();
    private readonly StackPanel _inspector = new();
    private string? _reportId; private int _col = -1;
    public string Title => "التقارير"; public string Icon => "file-text";
    public FrameworkElement View { get; }

    public ReportsDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("التقارير", ("＋ تقرير", Add, "تقرير جديد لجدول"), ("من استعلام",AddQuery,"كل أعمدة الاستعلام المحفوظ"), ("⧉", Duplicate, "تكرار"), ("🗑", Delete, "حذف"));
        _reports = list;
        _reports.SelectionChanged += (_, _) => { if (_reports.SelectedItem is ListBoxItem { Tag: string id }) { _reportId = id; _col = -1; Build(); } };
        View = Kit.ThreePane("reports", "التقارير", "الخصائص", Kit.Panel(panel), Kit.Panel(Kit.Scroll(_editor)), Kit.Panel(Kit.Scroll(_inspector)), 240, 320);
    }

    private ReportDef? Report => _w.Design.Report(_reportId);
    private TableDef? Table => _w.Design.Table(Report?.TableId);

    public void Reload()
    {
        _reports.Items.Clear();
        foreach (var r in _w.Design.Reports) _reports.Items.Add(Kit.Item($"📄 {r}  ({_w.Design.Table(r.TableId)?.DisplayName ?? "⚠"})", r.Id));
        if (Report is null) _reportId = _w.Design.Reports.FirstOrDefault()?.Id;
        Kit.Select(_reports, o => (string?)o == _reportId);
        if (_reports.Items.Count == 0) Build();
    }

    private void Add()
    {
        var t = Ui.Choose("تقرير جديد", "الجدول:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
        if (t is null) return;
        ReportDef? r = null;
        _w.Change("تقرير جديد", () => r = DesignOps.GenerateReport(_w.Design, t));
        _reportId = r!.Id; Reload();
    }

    public void Open(string id) { _reportId=id; Reload(); }
    private void AddQuery()
    {
        if(_w.Design.Queries.Count==0) { Ui.Info("أنشئ استعلاماً أولاً."); return; }
        if(Ui.Choose("مصدر التقرير","الاستعلام:",_w.Design.Queries,x=>x.Name) is not {} q) return;
        var report=new ReportDef{ Name=Identifiers.Suggest("QueryReport",_w.Design.Reports.Select(r=>r.Name),"Report"),Title=q.Name,TableId=q.TableId,QueryId=q.Id,Landscape=q.Columns.Count>5 };
        _w.Change("تقرير مرتبط باستعلام",()=>_w.Design.Reports.Add(report)); _reportId=report.Id; Reload();
    }
    private void Duplicate()
    {
        if (Report is not { } r) return;
        var c = Json.DeepClone(r); c.Id = Domain.Ids.New(); c.Title += " (نسخة)"; c.Name = Identifiers.Suggest(r.Name + "Copy", _w.Design.Reports.Select(x => x.Name), "Report");
        _w.Change("تكرار تقرير", () => _w.Design.Reports.Add(c));
        _reportId = c.Id; Reload();
    }

    private void Delete()
    {
        if (Report is not { } r || !Ui.Confirm($"حذف التقرير «{r}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف تقرير", () =>
        {
            _w.Design.Reports.Remove(r);
            void Strip(List<NavItem> items) { items.RemoveAll(n => n.TargetType == NavTargetType.Report && n.TargetId == r.Id); foreach (var n in items) Strip(n.Children); }
            Strip(_w.Design.Navigation);
        });
        _reportId = null; Reload();
    }

    /// <summary>Selectable column paths: own fields and one level of related-table fields (Relation.Field).</summary>
    private List<(string Path, string Label)> Paths(TableDef t)
    {
        var list = t.OrderedFields.Select(f => (f.Name, f.DisplayName)).ToList();
        list.Add((SystemColumns.Id, "الرقم"));
        list.Add((SystemColumns.CreatedAt, "تاريخ الإنشاء")); list.Add((SystemColumns.CreatedBy, "أنشأه"));
        list.Add((SystemColumns.UpdatedAt, "آخر تعديل")); list.Add((SystemColumns.UpdatedBy, "عدّله"));
        foreach (var rf in t.OrderedFields.Where(f => f.Type == FieldType.Relation))
            if (_w.Design.Table(rf.Settings.RelationTableId) is { } rt)
                list.AddRange(rt.OrderedFields.Where(f => f.Type != FieldType.Relation).Select(f => ($"{rf.Name}.{f.Name}", $"{rf.DisplayName} › {f.DisplayName}")));
        return list;
    }

    private void Build()
    {
        _editor.Children.Clear();
        if (Report is not { } r || Table is not { } t) { _editor.Children.Add(Ui.Text(_w.Design.Reports.Count == 0 ? "لا توجد تقارير. اضغط «＋ تقرير»." : "التقرير مرتبط بجدول محذوف.", 13, muted: true, wrap: true)); BuildInspector(); return; }
        if(r.QueryId is {} queryId)
        {
            _inspector.Children.Clear();
            var source=_w.Design.Queries.FirstOrDefault(q=>q.Id==queryId);
            _editor.Children.Add(Ui.Text("تقرير مرتبط باستعلام",16,bold:true));
            _editor.Children.Add(Kit.Row("مصدر البيانات",Kit.Combo(_w,"مصدر التقرير",_w.Design.Queries.Select(q=>(q.Id,q.Name)),()=>queryId,id=>{r.QueryId=id; r.TableId=_w.Design.Queries.First(q=>q.Id==id).TableId;},Build)));
            _editor.Children.Add(Kit.Row("العنوان",Kit.Text(_w,"عنوان التقرير",()=>r.Title,v=>r.Title=v??r.Title,after:Reload)));
            _editor.Children.Add(Kit.Row("العنوان الفرعي",Kit.Text(_w,"العنوان الفرعي",()=>r.Subtitle,v=>r.Subtitle=v)));
            _editor.Children.Add(Kit.Check(_w,"تخطيط أفقي",()=>r.Landscape,v=>r.Landscape=v));
            _editor.Children.Add(Kit.Check(_w,"عرض أرقام الصفحات",()=>r.ShowPageNumbers,v=>r.ShowPageNumbers=v));
            if(source!=null)
            {
                _editor.Children.Add(Kit.Tools(Ui.Btn("معاينة التقرير",Preview,"Hh.PrimaryButton"), Ui.Btn("تعديل الاستعلام",()=>_w.Show<QueriesDesigner>().Open(queryId))));
                _inspector.Children.Add(Ui.Text("أعمدة الاستعلام",15,bold:true));
                foreach(var col in source.Columns) _inspector.Children.Add(Ui.Text($"{col.Caption??col.Field} · {AggNameQuery(col)}",13,wrap:true));
            }
            _editor.Children.Add(Ui.Text("الأعمدة والتجميعات والتصفية تتبع آخر إصدار محفوظ للاستعلام. لا يُصدَر تقرير مقتطع.",13,muted:true,wrap:true));
            return;
        }
        _editor.Children.Add(Kit.Tools(Ui.Text($"📄 {r}", 16, bold: true, wrap: true), Ui.Btn("👁 معاينة", Preview, "Hh.PrimaryButton"), Ui.Btn("✨ تصميم الطباعة المتقدم", AdvancedLayout, tooltip: "تصميم مرئي حر للصفحة (رأس/تذييل/صور/توقيعات/ترقيم) يطابق PDF والطباعة")));
        _editor.Children.Add(Ui.Text($"الجدول: {t.DisplayName}", 12, muted: true));
        var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
        var a = Kit.Row("العنوان", Kit.Text(_w, "عنوان التقرير", () => r.Title, v => r.Title = v ?? "", after: Reload));
        var b = Kit.Row("العنوان الفرعي", Kit.Text(_w, "العنوان الفرعي", () => r.Subtitle, v => r.Subtitle = v)); Grid.SetColumn(b, 1);
        g.Children.Add(a); g.Children.Add(b);
        _editor.Children.Add(g);

        _editor.Children.Add(Ui.Text("الأعمدة", 15, bold: true));
        _editor.Children.Add(Kit.Tools(Ui.Btn("＋ أعمدة", () => AddColumns(r, t)), Ui.Btn("＋ عمود محسوب", () => AddExpression(r)), Ui.Btn("＋ عمود عملية", () =>
        {
            if (ProjectionPicker.Pick(_w, "عمود عملية", ProjectionPicker.Fields(t)) is not { } binding) return;
            _w.Change("عمود عملية", () => r.Columns.Add(new ReportColumn { Path = "@op:" + Domain.Ids.New(), Operation = binding, Header = binding.Output }));
            _col = r.Columns.Count - 1; Build();
        }), Ui.Btn("▲", () => MoveCol(r, -1)), Ui.Btn("▼", () => MoveCol(r, 1)), Ui.Btn("🗑", () => RemoveCol(r))));
        var cols = new ListBox { MinHeight = 120 };
        var paths = Paths(t).ToDictionary(x => x.Path, x => x.Label, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < r.Columns.Count; i++)
        {
            var c = r.Columns[i];
            var label = c.Header ?? (c.Path.StartsWith('=') ? c.Path : paths.GetValueOrDefault(c.Path, "⚠ " + c.Path));
            cols.Items.Add(Kit.Item($"{i + 1}. {label}" + (c.Aggregate != AggregateKind.None ? $"  Σ{AggName(c.Aggregate)}" : "") + (c.Width != 1 ? $"  ×{c.Width:0.#}" : ""), i));
        }
        if (_col >= 0 && _col < cols.Items.Count) cols.SelectedIndex = _col;
        cols.SelectionChanged += (_, _) => { _col = cols.SelectedIndex; BuildInspector(); };
        _editor.Children.Add(cols);

        _editor.Children.Add(Ui.Text("البيانات", 15, bold: true));
        _editor.Children.Add(Ui.Row(Ui.Text("التصفية: " + LogicKit.Describe(r.Filter, t), 12.5, wrap: true), Ui.Btn("✎", () =>
        {
            var res = Runtime.FilterDialog.Edit(_w.S, t, r.Filter);
            if (!res.Accepted) return;
            _w.Change("تصفية التقرير", () => r.Filter = res.Filter is { IsEmptyGroup: true } ? null : res.Filter); Build();
        })));
        _editor.Children.Add(Kit.Row("التجميع حسب", Kit.Combo(_w, "تجميع التقرير", Paths(t).Select(x => ((string?)x.Path, x.Label)).Prepend((null, "— بدون —")), () => r.GroupBy, v => r.GroupBy = v)));
        var sortText = r.Sort.Count == 0 ? "بدون" : string.Join("، ", r.Sort.Select(s => $"{paths.GetValueOrDefault(s.Path, s.Path)} {(s.Descending ? "↓" : "↑")}"));
        _editor.Children.Add(Ui.Row(Ui.Text("الترتيب: " + sortText, 12.5), Ui.Btn("＋", () =>
        {
            var p = Ui.Choose("ترتيب", "الحقل:", Paths(t).Select(x => new PathBox(x.Path, x.Label)).ToList(), x => x.Label);
            if (p is null) return;
            var desc = Ui.Confirm("ترتيب تنازلي؟", "اتجاه الترتيب", yes: "تنازلي", no: "تصاعدي");
            _w.Change("ترتيب التقرير", () => r.Sort.Add(new SortSpec { Path = p.Path, Descending = desc })); Build();
        }), Ui.Btn("مسح", () => { _w.Change("مسح الترتيب", () => r.Sort.Clear()); Build(); })));
        _editor.Children.Add(Kit.Check(_w, "إظهار الإجماليات العامة", () => r.ShowGrandTotals, v => r.ShowGrandTotals = v));
        _editor.Children.Add(Kit.Check(_w, "تضمين السجلات المؤرشفة", () => r.IncludeArchived, v => r.IncludeArchived = v));

        _editor.Children.Add(Ui.Text("الطباعة", 15, bold: true));
        _editor.Children.Add(Kit.Row("نص الترويسة", Kit.Text(_w, "ترويسة التقرير", () => r.HeaderText, v => r.HeaderText = v, multiline: true)));
        _editor.Children.Add(Kit.Row("نص التذييل", Kit.Text(_w, "تذييل التقرير", () => r.FooterText, v => r.FooterText = v, multiline: true)));
        _editor.Children.Add(Kit.Row("خانات التوقيع (مفصولة بفواصل)", Kit.Text(_w, "التوقيعات", () => string.Join("، ", r.Signatures), v => r.Signatures = (v ?? "").Split([',', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList()), "مثال: المحاسب، المدير المالي"));
        var wrap = new WrapPanel();
        wrap.Children.Add(Kit.Check(_w, "الشعار", () => r.ShowLogo, v => r.ShowLogo = v));
        wrap.Children.Add(Kit.Check(_w, "أرقام الصفحات", () => r.ShowPageNumbers, v => r.ShowPageNumbers = v));
        wrap.Children.Add(Kit.Check(_w, "تاريخ الطباعة", () => r.ShowPrintDate, v => r.ShowPrintDate = v));
        wrap.Children.Add(Kit.Check(_w, "أفقي", () => r.Landscape, v => r.Landscape = v));
        wrap.Children.Add(Kit.Check(_w, "من اليمين لليسار", () => r.RightToLeft, v => r.RightToLeft = v));
        foreach (UIElement c in wrap.Children) if (c is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 14, 0);
        _editor.Children.Add(wrap);
        BuildInspector();
    }

    private static string AggNameQuery(QueryColumn col) => col.Operation!=null ? "عملية" : col.Aggregate switch { QueryAggregate.None=>"قيمة", QueryAggregate.Sum=>"مجموع", QueryAggregate.Avg=>"متوسط", QueryAggregate.Count=>"عدد", QueryAggregate.CountDistinct=>"عدد فريد",QueryAggregate.Min=>"أدنى",_=>"أعلى" };
    private sealed record PathBox(string Path, string Label);

    public static string AggName(AggregateKind a) => a switch { AggregateKind.Count => "عدد", AggregateKind.Sum => "مجموع", AggregateKind.Average => "متوسط", AggregateKind.Min => "أدنى", AggregateKind.Max => "أعلى", AggregateKind.CountDistinct => "عدد مميز", _ => "بدون" };

    private void AddColumns(ReportDef r, TableDef t)
    {
        var avail = Paths(t).Where(p => r.Columns.All(c => !string.Equals(c.Path, p.Path, StringComparison.OrdinalIgnoreCase))).Select(p => new PathBox(p.Path, p.Label)).ToList();
        var d = new FormDialog("إضافة أعمدة", 440);
        var lb = d.Add("الحقول", new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = avail, DisplayMemberPath = nameof(PathBox.Label), Height = 320 });
        if (d.ShowDialog() != true || lb.SelectedItems.Count == 0) return;
        var add = lb.SelectedItems.Cast<PathBox>().Select(p => new ReportColumn { Path = p.Path }).ToList();
        _w.Change("إضافة أعمدة", () => r.Columns.AddRange(add));
        Build();
    }

    private void AddExpression(ReportDef r)
    {
        var d = new FormDialog("عمود محسوب", 460);
        var h = d.Add("عنوان العمود", new TextBox());
        var e = d.Add("التعبير", new TextBox { FlowDirection = FlowDirection.LeftToRight, Text = "[Price] * [Qty]" });
        d.Validate = () => string.IsNullOrWhiteSpace(h.Text) ? "العنوان مطلوب." : !Core.Expressions.ExpressionParser.TryParse(e.Text.TrimStart('='), out _, out var err) ? "خطأ في التعبير: " + err : null;
        if (d.ShowDialog() != true) return;
        _w.Change("عمود محسوب", () => r.Columns.Add(new ReportColumn { Path = "=" + e.Text.TrimStart('='), Header = h.Text.Trim() }));
        Build();
    }

    private void MoveCol(ReportDef r, int d) { if (_col < 0 || _col >= r.Columns.Count) return; var c = r.Columns[_col]; _w.Change("ترتيب الأعمدة", () => Kit.Move(r.Columns, c, d)); _col = Math.Clamp(_col + d, 0, r.Columns.Count - 1); Build(); }
    private void RemoveCol(ReportDef r) { if (_col < 0 || _col >= r.Columns.Count) return; var i = _col; _w.Change("حذف عمود", () => r.Columns.RemoveAt(i)); _col = -1; Build(); }

    private void BuildInspector()
    {
        _inspector.Children.Clear();
        if (Report is not { } r || _col < 0 || _col >= r.Columns.Count) { _inspector.Children.Add(Ui.Text("اختر عموداً لتعديل خصائصه.", 13, muted: true)); return; }
        var c = r.Columns[_col];
        _inspector.Children.Add(Ui.Text("خصائص العمود", 15, bold: true));
        if (c.Operation != null && Table is { } t)
            _inspector.Children.Add(ProjectionPicker.Editor(_w, "عملية العمود", c.Operation, ProjectionPicker.Fields(t), v => c.Operation = v, Build, removable: false));
        else _inspector.Children.Add(Ui.Text(c.Path, 11, muted: true));
        _inspector.Children.Add(Kit.Row("العنوان", Kit.Text(_w, "عنوان العمود", () => c.Header, v => c.Header = v, after: Build)));
        if (c.Path.StartsWith('='))
            _inspector.Children.Add(Kit.Row("التعبير", Kit.Text(_w, "تعبير العمود", () => c.Path[1..], v =>
            {
                if (v is null || !Core.Expressions.ExpressionParser.TryParse(v.TrimStart('='), out _, out var err)) throw new HudHudException(ErrorCategory.Validation, "تعبير غير صالح.");
                c.Path = "=" + v.TrimStart('=');
            }, ltr: true, after: Build)));
        _inspector.Children.Add(Kit.Row("الإجمالي", Kit.Combo(_w, "إجمالي العمود", Kit.EnumItems<AggregateKind>(AggName), () => c.Aggregate, v => c.Aggregate = v, Build)));
        _inspector.Children.Add(Kit.Row("التنسيق", Kit.Text(_w, "تنسيق العمود", () => c.Format, v => c.Format = v, ltr: true), "أرقام: N0، N2، P0 • تواريخ: yyyy/MM/dd"));
        _inspector.Children.Add(Kit.Row("العرض النسبي", Kit.Number(_w, "عرض العمود", () => c.Width, v => c.Width = Math.Clamp(v ?? 1, 0.2, 10), Build)));
    }

    /// <summary>Opens (or creates by safe conversion, with backup) the layout design of this report in the advanced designer.</summary>
    private void AdvancedLayout()
    {
        if (Report is not { } r) return;
        if (_w.S.Sys.Context.Design.Report(r.Id) is null || _w.IsDirty)
        { Ui.Info("احفظ تصميم النظام أولاً (Ctrl+S) ثم افتح تصميم الطباعة المتقدم لهذا التقرير."); return; }
        var rs = new ReportStudio.ReportServices(_w.S);
        var saved = _w.S.Sys.Context.Design.Report(r.Id)!;
        var doc = ReportStudio.ReportStudioPage.DesignFor(rs, saved) ?? ReportStudio.ReportStudioPage.Migrate(rs, saved);
        if (doc is null) return;
        var page = new ReportStudio.ReportStudioPage(rs, doc, openDesigner: true);
        var win = new HhWindow("تصميم الطباعة: " + r, 1400, 860, false) { Owner = _w, Content = page };
        win.Closing += (_, e) => { if (!page.ConfirmClose()) e.Cancel = true; };
        win.Show();
    }

    private void Preview()
    {
        if (Report is not { } r) return;
        var win = new HhWindow("معاينة: " + r, 1100, 700, true) { Owner = _w };
        var note = Ui.Text(_w.IsDirty ? "معاينة بالتصميم الحالي على البيانات الحقيقية. التصدير متاح بعد الحفظ." : "معاينة على البيانات الحقيقية.", 11, muted: true);
        note.Margin = new Thickness(12, 6, 12, 0);
        var dp = new DockPanel(); DockPanel.SetDock(note, Dock.Top);
        dp.Children.Add(note);
        dp.Children.Add(new Runtime.ReportView(_w.S, Json.DeepClone(r), null));
        win.Content = dp;
        win.ShowDialog();
    }
}

// ============================================================================ Dashboards
/// <summary>Dashboards are screens of kind Dashboard (KPIs/charts on real data). This section creates them, adds widgets
/// through a guided wizard and opens them in the screen designer for free layout.</summary>
public sealed class DashboardsDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _list;
    private readonly StackPanel _body = new();
    private string? _id;
    public string Title => "لوحات المعلومات"; public string Icon => "chart-bar";
    public FrameworkElement View { get; }

    public DashboardsDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("اللوحات", ("＋ لوحة", Add, "لوحة جديدة"), ("🗑", Delete, "حذف"));
        _list = list;
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: string id }) { _id = id; Build(); } };
        View = Kit.ThreePane("dashboards", "لوحات المعلومات", null, Kit.Panel(panel), Kit.Panel(Kit.Scroll(_body)), null, 240);
    }

    private ScreenDef? Dash => _w.Design.Screens.FirstOrDefault(s => s.Id == _id && s.Kind == ScreenKind.Dashboard);

    public void Reload()
    {
        _list.Items.Clear();
        foreach (var s in _w.Design.Screens.Where(s => s.Kind == ScreenKind.Dashboard)) _list.Items.Add(Kit.Item($"📊 {s}", s.Id));
        if (Dash is null) _id = _w.Design.Screens.FirstOrDefault(s => s.Kind == ScreenKind.Dashboard)?.Id;
        Kit.Select(_list, o => (string?)o == _id);
        if (_list.Items.Count == 0) Build();
    }

    private void Add()
    {
        var auto = Ui.Confirm("إنشاء لوحة تلقائية بمؤشرات ورسوم لكل الجداول، أم لوحة فارغة؟", "لوحة جديدة", yes: "تلقائية", no: "فارغة");
        ScreenDef? s = null;
        if (auto)
        {
            var tables = _w.Design.Tables.Where(t => !t.IsJunction).ToList();
            if (tables.Count == 0) { Ui.Info("أضف جداول أولاً."); return; }
            _w.Change("لوحة تلقائية", () => s = DesignOps.GenerateDashboard(_w.Design, tables));
        }
        else
        {
            var name = Kit.Ask("لوحة جديدة", "العنوان:", "لوحة المعلومات");
            if (string.IsNullOrWhiteSpace(name)) return;
            _w.Change("لوحة جديدة", () =>
            {
                s = new ScreenDef { Title = name.Trim(), Kind = ScreenKind.Dashboard, Icon = "📊", Name = Identifiers.Suggest("Dashboard", _w.Design.Screens.Select(x => x.Name), "Dashboard") };
                s.Components.Add(new ComponentDef { Type = ComponentType.Label, Name = "lblTitle", Text = name.Trim(), X = 16, Y = 12, Width = 600, Height = 40, Props = { [PropKeys.FontSize] = "22", [PropKeys.FontWeight] = "Bold" } });
                _w.Design.Screens.Add(s);
            });
        }
        _id = s?.Id; Reload();
    }

    private void Delete()
    {
        if (Dash is not { } s || !Ui.Confirm($"حذف اللوحة «{s}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف لوحة", () =>
        {
            _w.Design.Screens.Remove(s);
            void Strip(List<NavItem> items) { items.RemoveAll(n => n.TargetId == s.Id); foreach (var n in items) Strip(n.Children); }
            Strip(_w.Design.Navigation);
        });
        _id = null; Reload();
    }

    private void Build()
    {
        _body.Children.Clear();
        if (Dash is not { } s) { _body.Children.Add(Ui.Text("لا توجد لوحات. اللوحات تعرض مؤشرات ورسوماً من البيانات الحقيقية فقط.", 13, muted: true, wrap: true)); return; }
        _body.Children.Add(Ui.Text($"📊 {s}", 16, bold: true));
        _body.Children.Add(Kit.Tools(Ui.Btn("＋ مؤشر KPI", () => AddWidget(s, ComponentType.Kpi), "Hh.PrimaryButton"), Ui.Btn("＋ رسم بياني", () => AddWidget(s, ComponentType.Chart), "Hh.PrimaryButton"),
            Ui.Btn("＋ استعلام",()=>AddQueryWidget(s),tooltip:"جدول تفاعلي للقراءة من استعلام محفوظ"), Ui.Btn("＋ جدول بيانات", () => AddWidget(s, ComponentType.DataGrid)), Ui.Btn("✎ فتح في مصمم الشاشات", () => _w.Show<ScreenDesigner>().Open(s.Id))));
        var widgets = s.AllComponents().Where(c => c.Type is ComponentType.Kpi or ComponentType.Chart or ComponentType.DataGrid).ToList();
        _body.Children.Add(Ui.Text($"{widgets.Count} عنصر تحليلي:", 13));
        foreach (var c in widgets)
        {
            var t = _w.Design.Table(c.Prop(PropKeys.TableId));
            var desc = c.Type switch
            {
                ComponentType.Kpi => $"🔢 {c.Text} — {ReportsDesigner.AggName(Enum.TryParse<AggregateKind>(c.Prop(PropKeys.Aggregate), out var a) ? a : AggregateKind.Count)} {t?.Field(c.Prop(PropKeys.ValueFieldId) ?? "")?.DisplayName} من {t?.DisplayName ?? "⚠"}",
                ComponentType.Chart => $"📈 {c.Text} — {c.Prop(PropKeys.ChartType) ?? "Bar"} حسب {t?.Field(c.Prop(PropKeys.GroupFieldId) ?? "")?.DisplayName ?? c.Prop(PropKeys.GroupFieldId)} من {t?.DisplayName ?? "⚠"}",
                _ when c.Prop(PropKeys.QueryId) is {} qid => "استعلام: "+(_w.Design.Queries.FirstOrDefault(q=>q.Id==qid)?.Name??"غير متاح"),
                _ => $"▦ {t?.DisplayName ?? "⚠"}"
            };
            var cc = c;
            if (c.Type == ComponentType.Kpi) _body.Children.Add(ProjectionPicker.Kpi(_w, c, Build));
            _body.Children.Add(Kit.Panel(Kit.Tools(Ui.Text(desc, 12.5, wrap: true), Ui.Btn("🗑", () => { _w.Change("حذف عنصر", () => DesignOps.RemoveComponent(s, cc.Id)); Build(); }))));
        }
        _body.Children.Add(Ui.Btn("👁 معاينة حية", () =>
        {
            var win = new HhWindow("معاينة: " + s, Math.Clamp(s.Width + 40, 600, 1600), Math.Clamp(s.Height + 60, 400, 1000), true) { Owner = _w };
            win.Content = new Runtime.ScreenView(_w.S, Json.DeepClone(s), new PreviewHost()) { PreviewMode = true };
            win.ShowDialog();
        }));
    }

    private void AddQueryWidget(ScreenDef s)
    {
        if(_w.Design.Queries.Count==0) { Ui.Info("أنشئ استعلاماً أولاً."); return; }
        if(Ui.Choose("نتائج استعلام","مصدر الجدول:",_w.Design.Queries,q=>q.Name) is not {} query) return;
        var widget=new ComponentDef{ Name=Identifiers.Suggest("QueryGrid",s.AllComponents().Select(c=>c.Name),"Grid"),Type=ComponentType.DataGrid,Text=query.Name,X=16,Y=s.Components.Select(c=>c.Y+c.Height).DefaultIfEmpty().Max()+16, Width=Math.Max(260,s.Width-32),Height=320,Props={ [PropKeys.QueryId]=query.Id } };
        _w.Change("ربط اللوحة باستعلام",()=>{s.Components.Add(widget);s.Height=Math.Max(s.Height,widget.Y+widget.Height+16);}); Build();
    }
    private void AddWidget(ScreenDef s, ComponentType type)
    {
        var tables = _w.Design.Tables.Where(x => !x.IsJunction).ToList();
        if (tables.Count == 0) { Ui.Info("أضف جداول أولاً."); return; }
        var d = new FormDialog(type == ComponentType.Kpi ? "مؤشر جديد" : type == ComponentType.Chart ? "رسم بياني جديد" : "جدول بيانات", 480);
        var title = d.Add("العنوان", new TextBox());
        var table = d.Add("الجدول", new ComboBox { ItemsSource = tables, DisplayMemberPath = nameof(TableDef.DisplayName), SelectedIndex = 0 });
        ComboBox? agg = null, value = null, group = null, chart = null, period = null;
        if (type is ComponentType.Kpi or ComponentType.Chart)
        {
            agg = d.Add("الدالة", new ComboBox { ItemsSource = new[] { AggregateKind.Count, AggregateKind.Sum, AggregateKind.Average, AggregateKind.Min, AggregateKind.Max }.Select(a => new KeyValuePair<AggregateKind, string>(a, ReportsDesigner.AggName(a))).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 });
            value = d.Add("حقل القيمة (للمجموع/المتوسط...)", new ComboBox { DisplayMemberPath = nameof(FieldDef.DisplayName) });
        }
        if (type == ComponentType.Chart)
        {
            group = d.Add("التجميع حسب", new ComboBox { DisplayMemberPath = nameof(FieldDef.DisplayName) });
            chart = d.Add("نوع الرسم", new ComboBox { ItemsSource = new[] { ("Bar", "أعمدة"), ("Line", "خطي"), ("Pie", "دائري"), ("Donut", "حلقي"), ("HorizontalBar", "أشرطة أفقية"), ("Area", "مساحي") }.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 });
        }
        if (type is ComponentType.Kpi or ComponentType.Chart)
            period = d.Add(type == ComponentType.Kpi ? "مقارنة بالفترة السابقة" : "فترة التاريخ (إن كان التجميع بتاريخ)", new ComboBox { ItemsSource = new[] { ("", "بدون"), ("day", "يوم"), ("week", "أسبوع"), ("month", "شهر"), ("year", "سنة") }.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = type == ComponentType.Kpi ? 0 : 3 });
        void Fill()
        {
            if (table.SelectedItem is not TableDef t) return;
            if (value is not null) value.ItemsSource = t.OrderedFields.Where(f => FieldTypeInfo.IsNumeric(f.Type)).ToList();
            if (group is not null)
            {
                var g = t.OrderedFields.Where(f => f.Type is FieldType.SingleChoice or FieldType.Relation or FieldType.Boolean or FieldType.ShortText || FieldTypeInfo.IsDate(f.Type)).ToList();
                g.Add(new FieldDef { Id = SystemColumns.CreatedAt, Name = SystemColumns.CreatedAt, DisplayName = "تاريخ الإنشاء", Type = FieldType.DateTime });
                group.ItemsSource = g; group.SelectedIndex = 0;
            }
            if (string.IsNullOrWhiteSpace(title.Text) || title.Tag is "auto") { title.Text = type == ComponentType.Kpi ? $"عدد {t.DisplayName}" : t.DisplayName; title.Tag = "auto"; }
        }
        table.SelectionChanged += (_, _) => Fill(); Fill();
        d.Validate = () =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) return "العنوان مطلوب.";
            if (agg?.SelectedValue is AggregateKind k && k != AggregateKind.Count && value?.SelectedItem is null) return "اختر حقل القيمة.";
            if (group is not null && group.SelectedItem is null) return "اختر حقل التجميع.";
            return null;
        };
        if (d.ShowDialog() != true) return;
        var tt = (TableDef)table.SelectedItem!;
        var (w, h) = type switch { ComponentType.Kpi => (260d, 120d), ComponentType.Chart => (520d, 320d), _ => (760d, 320d) };
        var maxY = s.Components.Select(c => c.Y + c.Height).DefaultIfEmpty(60).Max();
        // place to the side of the last widget of the same row when space allows
        var sameRow = s.Components.Where(c => c.Type is ComponentType.Kpi or ComponentType.Chart && c.Y + c.Height >= maxY - 1).ToList();
        double x = 16, y = maxY + 16;
        if (sameRow.Count > 0) { var right = sameRow.Max(c => c.X + c.Width) + 16; if (right + w <= s.Width) { x = right; y = sameRow.Min(c => c.Y); } }
        var names = s.AllComponents().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prefix = type == ComponentType.Kpi ? "kpi" : type == ComponentType.Chart ? "chart" : "grid"; var i = 1; while (names.Contains(prefix + i)) i++;
        var comp = new ComponentDef { Type = type, Name = prefix + i, Text = title.Text.Trim(), X = x, Y = y, Width = w, Height = h, Props = { [PropKeys.TableId] = tt.Id } };
        if (agg?.SelectedValue is AggregateKind ak) comp.Props[PropKeys.Aggregate] = ak.ToString();
        if (value?.SelectedItem is FieldDef vf) comp.Props[PropKeys.ValueFieldId] = vf.Id;
        if (group?.SelectedItem is FieldDef gf) comp.Props[PropKeys.GroupFieldId] = gf.Id;
        if (chart?.SelectedValue is string ck) comp.Props[PropKeys.ChartType] = ck;
        if (period?.SelectedValue is string pk && pk.Length > 0) { comp.Props[PropKeys.Period] = pk; if (type == ComponentType.Kpi) comp.Props[PropKeys.ComparePrevious] = "true"; }
        if (type == ComponentType.DataGrid) comp.Props[PropKeys.ShowToolbar] = "compact";
        _w.Change("إضافة عنصر للوحة", () => { s.Components.Add(comp); if (y + h + 16 > s.Height) s.Height = y + h + 16; });
        Build();
    }
}
