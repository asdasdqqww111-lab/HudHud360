using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.App.Office;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;

namespace HudHud360.App.Studio;

/// <summary>
/// Visual query / relations designer: base table, joins through Relation fields (forward many→one or reverse one→many),
/// columns with aggregates and grouping, per-table filters, sorting and limit — with a live preview on real data and the
/// generated (parameterized) SQL shown read-only for transparency. No free SQL can be typed.
/// </summary>
public sealed class QueriesDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _list;
    private readonly StackPanel _editor = new();
    private readonly DataGrid _preview = QueryGrid.Create();
    private readonly TextBox _sql = new() { IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap, Height = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _previewInfo = Ui.Text("", 12, muted: true);
    private string? _id;
    private const int PageSize=100;
    private int _offset, _revision;
    private readonly Button _previous, _next;
    public void Open(string id) { _id=id; Reload(); }
    public string Title => "الاستعلامات"; public string Icon => "🔗";
    public FrameworkElement View { get; }

    public QueriesDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("الاستعلامات", ("＋ استعلام", Add, "استعلام جديد"), ("⧉", Duplicate, "تكرار"), ("🗑", Delete, "حذف"));
        _list = list;
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: string id }) { _id = id; Build(); } };
        var previewPanel = new DockPanel();
        Kit.LiveStatus(_previewInfo);
        _previous=Ui.Btn("السابقة",()=>_ = PreviewPage(_offset-PageSize));
        _next=Ui.Btn("التالية",()=>_ = PreviewPage(_offset+PageSize));
        var pbar = Kit.Tools(Ui.Btn("▶ معاينة على البيانات", Preview, "Hh.PrimaryButton", "تشغيل الاستعلام على البيانات المحفوظة (يتطلب حفظ تغييرات الجداول أولاً)"), _previous, _next, _previewInfo);
        DockPanel.SetDock(pbar, Dock.Top);
        var sqlBox = Kit.Row("SQL الناتج (للاطلاع فقط – القيم تُمرَّر كمعاملات)", _sql);
        DockPanel.SetDock(sqlBox, Dock.Bottom);
        previewPanel.Children.Add(pbar); previewPanel.Children.Add(sqlBox); previewPanel.Children.Add(_preview);
        View = Kit.ThreePane("queries", "الاستعلامات", "المعاينة", Kit.Panel(panel), Kit.Panel(Kit.Scroll(_editor)), Kit.Panel(previewPanel), 240, 520);
    }

    private QueryDef? Query => _w.Design.Queries.FirstOrDefault(q => q.Id == _id);

    public void Reload()
    {
        _list.Items.Clear();
        foreach (var q in _w.Design.Queries) _list.Items.Add(Kit.Item($"🔗 {q.Name}  ({_w.Design.Table(q.TableId)?.DisplayName ?? "⚠"})", q.Id));
        if (Query is null) _id = _w.Design.Queries.FirstOrDefault()?.Id;
        Kit.Select(_list, o => (string?)o == _id);
        Build();
    }

    private void Add()
    {
        var t = Ui.Choose("استعلام جديد", "الجدول الأساسي:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
        if (t is null) return;
        var q = new QueryDef { Name = "استعلام " + (_w.Design.Queries.Count + 1), TableId = t.Id };
        q.Columns.AddRange(t.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.Signature)).Take(5).Select(f => new QueryColumn { Alias = "t", Field = f.Name }));
        _w.Change("استعلام جديد", () => _w.Design.Queries.Add(q));
        _id = q.Id; Reload();
    }

    private void Duplicate()
    {
        if (Query is not { } q) return;
        var c = Json.DeepClone(q); c.Id = Domain.Ids.New(); c.Name += " (نسخة)";
        _w.Change("تكرار استعلام", () => _w.Design.Queries.Add(c));
        _id = c.Id; Reload();
    }

    private void Delete()
    {
        if (Query is not { } q) return;
        var uses=Engines.Design.StudioData.QueryUses(_w.Design,q).ToList();
        if(uses.Count>0) { Ui.Info("الاستعلام مستخدم في:\n"+string.Join("\n",uses)); return; }
        if (!Ui.Confirm($"حذف الاستعلام «{q.Name}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف استعلام", () => _w.Design.Queries.Remove(q));
        _id = null; Reload();
    }

    private Dictionary<string, TableDef> Aliases(QueryDef q)
    {
        var map = new Dictionary<string, TableDef>();
        if (_w.Design.Table(q.TableId) is { } bt) map["t"] = bt;
        foreach (var j in q.Joins) if (_w.Design.Table(j.TableId) is { } jt) map[j.Alias] = jt;
        return map;
    }

    private static string AliasLabel(string alias, TableDef t) => alias == "t" ? $"{t.DisplayName} (أساسي)" : $"{t.DisplayName} [{alias}]";

    private void Build()
    {
        _revision++; _previous.IsEnabled=_next.IsEnabled=false; _offset=0;
        _preview.ItemsSource=null; _preview.Columns.Clear(); _sql.Clear(); _previewInfo.Text="";
        _editor.Children.Clear();
        _editor.Children.Add(Ui.Text("هذا القسم يبني الاستعلامات ويربط الجداول بحقول علاقات موجودة. تعريف العلاقات نفسها (الجداول المرتبطة وإجراءات الحذف) يتم من «استوديو العلاقات».", 12, muted: true, wrap: true));
        if (Query is not { } q) { _editor.Children.Add(Ui.Text("أنشئ استعلاماً لربط عدة جداول عبر حقول العلاقة واستخراج بيانات مجمعة.", 13, muted: true, wrap: true)); return; }
        var aliases = Aliases(q);
        _editor.Children.Add(Kit.Row("اسم الاستعلام", Kit.Text(_w, "اسم الاستعلام", () => q.Name, v => q.Name = v ?? q.Name, after: Reload)));
        _editor.Children.Add(Kit.Row("الجدول الأساسي", Kit.Combo(_w, "الجدول الأساسي", Kit.Tables(_w, allowNone: false), () => q.TableId, v => { q.TableId = v ?? q.TableId; q.Joins.Clear(); q.Columns.RemoveAll(c => c.Alias != "t"); q.Filters.Clear(); }, Build)));

        // ---------------- joins
        _editor.Children.Add(Ui.Text("الربط بين الجداول", 15, bold: true));
        foreach (var j in q.Joins.ToList())
        {
            var from = aliases.GetValueOrDefault(j.FromAlias); var to = aliases.GetValueOrDefault(j.Alias);
            var rel = from?.Field(j.RelationFieldId) ?? to?.Field(j.RelationFieldId);
            var text = $"{(j.Kind == JoinKind.Inner ? "⨝ مطابق" : "⟕ مع الكل")}: {(from is null ? "⚠" : AliasLabel(j.FromAlias, from))} ← {(to is null ? "⚠" : AliasLabel(j.Alias, to))} عبر «{rel?.DisplayName ?? "⚠"}»";
            var kind = Ui.Btn("⇆", () => _w.Change("نوع الربط", () => j.Kind = j.Kind == JoinKind.Left ? JoinKind.Inner : JoinKind.Left), tooltip: "تبديل: مع الكل (LEFT) / المطابق فقط (INNER)");
            var del = Ui.Btn("🗑", () => _w.Change("حذف ربط", () =>
            {
                var removed = new HashSet<string> { j.Alias };
                // remove dependent joins too
                bool changed; do { changed = false; foreach (var x in q.Joins.Where(x => removed.Contains(x.FromAlias) && removed.Add(x.Alias))) changed = true; } while (changed);
                q.Joins.RemoveAll(x => removed.Contains(x.Alias));
                q.Columns.RemoveAll(c => removed.Contains(c.Alias)); q.Sort.RemoveAll(s => removed.Contains(s.Alias));
                foreach (var a in removed) q.Filters.Remove(a);
            }));
            var row = Kit.Tools(kind, del, Ui.Text(text, 12.5, wrap: true));
            kind.Click += (_, _) => Build(); del.Click += (_, _) => Build();
            _editor.Children.Add(row);
        }
        _editor.Children.Add(Ui.Btn("＋ ربط جدول", () => AddJoin(q, aliases)));

        // ---------------- columns
        _editor.Children.Add(Ui.Text("الأعمدة", 15, bold: true));
        var sources = q.Columns.Where(c => c.Operation == null).Select(c =>
        {
            var field = aliases.GetValueOrDefault(c.Alias)?.Field(c.Field);
            var key = $"{c.Alias}.{field?.Name ?? c.Field}";
            return (key, $"{c.Caption ?? field?.DisplayName ?? c.Field} — {key}");
        }).ToList();
        var aggregating = q.Columns.Any(c => c.Aggregate != QueryAggregate.None);
        foreach (var c in q.Columns.ToList())
        {
            var t = aliases.GetValueOrDefault(c.Alias);
            var f = t?.Field(c.Field);
            var label = t is null ? "⚠" : $"{AliasLabel(c.Alias, t)} ← {f?.DisplayName ?? c.Field}";
            var agg = new ComboBox { Width = 110 };
            foreach (var (v, l) in new[] { (QueryAggregate.None, aggregating ? "تجميع حسب" : "القيمة"), (QueryAggregate.Count, "عدد"), (QueryAggregate.CountDistinct,"عدد فريد"), (QueryAggregate.Sum, "مجموع"), (QueryAggregate.Avg, "متوسط"), (QueryAggregate.Min, "أدنى"), (QueryAggregate.Max, "أعلى") })
                agg.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = c.Aggregate == v });
            agg.SelectionChanged += (_, _) => { if (agg.SelectedItem is ComboBoxItem { Tag: QueryAggregate a } && a != c.Aggregate) { _w.Change("تجميع عمود", () => c.Aggregate = a); Build(); } };
            var up = Ui.Btn("▲", () => { _w.Change("ترتيب الأعمدة", () => Kit.Move(q.Columns, c, -1)); Build(); });
            var del = Ui.Btn("🗑", () => { _w.Change("حذف عمود", () => q.Columns.Remove(c)); Build(); });
            var caption = Kit.Text(_w, "عنوان العمود", () => c.Caption, v => c.Caption = v);
            caption.Width = 140; caption.ToolTip = "عنوان العمود في النتيجة (اختياري)";
            if (c.Operation != null)
            {
                _editor.Children.Add(Kit.Tools(up, del, caption, ProjectionPicker.Editor(_w, "عملية العمود", c.Operation,
                    sources, v => c.Operation = v, Build, removable: false)));
                continue;
            }
            _editor.Children.Add(Kit.Tools(up, del, agg, caption, Ui.Text(label, 12.5, wrap: true)));
        }
        _editor.Children.Add(Kit.Tools(Ui.Btn("＋ عمود", () => AddColumn(q, aliases)), Ui.Btn("＋ عمود عملية", () =>
        {
            if (ProjectionPicker.Pick(_w, "حساب من أعمدة الناتج", sources) is not { } binding) return;
            _w.Change("إضافة عمود عملية", () => q.Columns.Add(new QueryColumn { Operation = binding, Caption = binding.Output }));
            Build();
        })));

        // ---------------- filters
        _editor.Children.Add(Ui.Text("التصفية", 15, bold: true));
        _editor.Children.Add(ProjectionPicker.Editor(_w, "تصفية الناتج بعملية منطقية قبل الحد", q.FilterOperation,
            sources, v => q.FilterOperation = v, Build));
        foreach (var (alias, t) in aliases)
        {
            q.Filters.TryGetValue(alias, out var cond);
            var a = alias; var tt = t;
            _editor.Children.Add(Ui.Row(Ui.Btn("✎", () =>
            {
                var res = Runtime.FilterDialog.Edit(_w.S, tt, cond, "تصفية " + tt.DisplayName);
                if (!res.Accepted) return;
                _w.Change("تصفية الاستعلام", () => { if (res.Filter is null or { IsEmptyGroup: true }) q.Filters.Remove(a); else q.Filters[a] = res.Filter; });
                Build();
            }), Ui.Text($"{AliasLabel(alias, t)}: {LogicKit.Describe(cond, t)}", 12.5, wrap: true)));
        }

        _editor.Children.Add(Kit.Check(_w,"إزالة الصفوف المكررة (DISTINCT)",()=>q.Distinct,v=>q.Distinct=v,Build));
        if (aggregating || q.Having!=null)
        {
            var having=Kit.Tools(Ui.Btn("شرط بعد التجميع",()=>EditHaving(q)),Ui.Btn("مسح الشرط",()=>{_w.Change("مسح HAVING",()=>q.Having=null); Build();}));
            _editor.Children.Add(having);
            if(q.Having!=null) _editor.Children.Add(Ui.Text(Core.Expressions.ConditionEvaluator.Describe(q.Having,n=>n),12,wrap:true));
        }
        // ---------------- sort & limit
        _editor.Children.Add(Ui.Text("الفرز والحد", 15, bold: true));
        foreach (var s in q.Sort.ToList())
        {
            var t = aliases.GetValueOrDefault(s.Alias);
            var dir = Ui.Btn(s.Descending ? "↓ تنازلي" : "↑ تصاعدي", () => { _w.Change("اتجاه الفرز", () => s.Descending = !s.Descending); Build(); });
            var del = Ui.Btn("🗑", () => { _w.Change("حذف فرز", () => q.Sort.Remove(s)); Build(); });
            _editor.Children.Add(Kit.Tools(dir, del, Ui.Text($"{(t is null ? "⚠" : AliasLabel(s.Alias, t))} ← {t?.Field(s.Field)?.DisplayName ?? s.Field}", 12.5)));
        }
        _editor.Children.Add(Ui.Btn("＋ فرز", () => AddSort(q, aliases)));
        _editor.Children.Add(Kit.Row("الحد الأقصى للصفوف", Kit.Number(_w, "حد الصفوف", () => (double?)q.Limit, v => q.Limit = (int)Math.Clamp(v ?? 1000, 1, Engines.Records.QueryService.MaxRows))));
        _editor.Children.Add(Kit.Check(_w, "تضمين السجلات المؤرشفة", () => q.IncludeArchived, v => q.IncludeArchived = v));
    }

    private (string Alias, TableDef Table)? PickAlias(QueryDef q, Dictionary<string, TableDef> aliases, string title) =>
        aliases.Count == 1 ? (aliases.First().Key, aliases.First().Value)
        : Ui.Choose(title, "الجدول:", aliases.Select(kv => new AliasItem(kv.Key, kv.Value)).ToList(), x => AliasLabel(x.Alias, x.Table)) is { } it ? (it.Alias, it.Table) : null;

    private sealed record AliasItem(string Alias, TableDef Table);
    private sealed record LinkOption(string FromAlias, TableDef Target, FieldDef Field, bool Reverse, string Label);

    private void AddJoin(QueryDef q, Dictionary<string, TableDef> aliases)
    {
        // every relation from or to an already-included table is a possible join
        var options = new List<LinkOption>();
        foreach (var (alias, t) in aliases)
        {
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId is not null))
                if (_w.Design.Table(f.Settings.RelationTableId) is { } target)
                    options.Add(new(alias, target, f, false, $"{AliasLabel(alias, t)} ← {target.DisplayName}  (عبر «{f.DisplayName}»)"));
            foreach (var other in _w.Design.Tables)
                foreach (var f in other.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t.Id))
                    options.Add(new(alias, other, f, true, $"{AliasLabel(alias, t)} → {other.DisplayName}  (سجلات «{other.DisplayName}» المرتبطة عبر «{f.DisplayName}»)"));
        }
        if (options.Count == 0) { Ui.Info("لا توجد حقول علاقة تربط هذا الجدول بجداول أخرى. أضف حقلاً من نوع «علاقة» في مصمم البيانات."); return; }
        var pick = Ui.Choose("ربط جدول", "اختر العلاقة:", options, o => o.Label);
        if (pick is null) return;
        var alias2 = NextAlias(aliases.Keys);
        _w.Change("ربط جدول", () => q.Joins.Add(new QueryJoin { Alias = alias2, TableId = pick.Target.Id, FromAlias = pick.FromAlias, RelationFieldId = pick.Field.Id, Kind = JoinKind.Left }));
        Build();
    }

    private static string NextAlias(IEnumerable<string> used)
    {
        var set = used.ToHashSet();
        for (var i = 1; ; i++) if (!set.Contains("j" + i)) return "j" + i;
    }

    private void AddColumn(QueryDef q, Dictionary<string, TableDef> aliases)
    {
        if (PickAlias(q, aliases, "عمود جديد") is not { } a) return;
        var fields = a.Table.OrderedFields.Where(x => FieldTypeInfo.HasColumn(x.Type) && x.Type is not (FieldType.Secret or FieldType.Signature))
            .Select(x => new FieldItem(x.Name, x.DisplayName)).Append(new FieldItem(SystemColumns.Id, "الرقم")).Append(new FieldItem(SystemColumns.CreatedAt, "تاريخ الإنشاء")).ToList();
        var f = Ui.Choose("عمود جديد", "الحقل:", fields, x => x.Label);
        if (f is null) return;
        _w.Change("إضافة عمود", () => q.Columns.Add(new QueryColumn { Alias = a.Alias, Field = f.Name }));
        Build();
    }

    private void AddSort(QueryDef q, Dictionary<string, TableDef> aliases)
    {
        if (PickAlias(q, aliases, "فرز") is not { } a) return;
        var f = Ui.Choose("فرز", "الحقل:", a.Table.OrderedFields.Where(x => FieldTypeInfo.HasColumn(x.Type) && x.Type is not (FieldType.Secret or FieldType.Signature)).Select(x => new FieldItem(x.Name, x.DisplayName)).ToList(), x => x.Label);
        if (f is null) return;
        _w.Change("إضافة فرز", () => q.Sort.Add(new QuerySort { Alias = a.Alias, Field = f.Name }));
        Build();
    }

    private sealed record FieldItem(string Name, string Label);

    private void EditHaving(QueryDef q)
    {
        var fields=q.Columns.Where(c=>c.Operation==null && c.Aggregate!=QueryAggregate.None && q.Columns.Count(x=>x.Operation==null && string.Equals(x.Field,c.Field,StringComparison.OrdinalIgnoreCase))==1).ToList();
        if(fields.Count==0) { Ui.Info("اختر عموداً تجميعياً غير مكرر في المخرجات أولاً."); return; }
        var dialog=new FormDialog("شرط بعد التجميع (HAVING)");
        var field=dialog.Add("العمود",new ComboBox { ItemsSource=fields.Select(c=>new Core.Ui.ActionOption(c.Field,$"{c.Caption??c.Field} · {c.Aggregate}")).ToList(),SelectedIndex=0 });
        var ops=new[]{CompareOp.Equals,CompareOp.NotEquals,CompareOp.GreaterThan,CompareOp.GreaterOrEqual,CompareOp.LessThan,CompareOp.LessOrEqual};
        var op=dialog.Add("المقارنة",new ComboBox { ItemsSource=ops.Select(o=>ConditionNode.ArabicOps[o]).ToList(),SelectedIndex=2 });
        var value=dialog.Add("القيمة",new TextBox());
        var append=dialog.Add("",new CheckBox { Content="إضافة للشرط السابق (و)",IsChecked=q.Having!=null,IsEnabled=q.Having!=null });
        dialog.Validate=()=>string.IsNullOrWhiteSpace(value.Text)?"أدخل قيمة.":null;
        if(dialog.ShowDialog()!=true) return;
        var node=ConditionNode.Compare(fields[field.SelectedIndex].Field,ops[op.SelectedIndex],value.Text.Trim());
        _w.Change("تصفية التجميع",()=>q.Having=append.IsChecked==true && q.Having!=null ? ConditionNode.All(q.Having,node):node); Build();
    }
    private void Preview() => _ = PreviewPage(0);
    private async Task PreviewPage(int offset)
    {
        try { await PreviewPageCore(offset); }
        catch (Exception ex) { ErrorHandler.Handle(ex, "معاينة الاستعلام"); }
    }

    private async Task PreviewPageCore(int offset)
    {
        if (Query is not { } q || offset<0) return;
        var revision=++_revision;
        _previous.IsEnabled=_next.IsEnabled=false;
        _previewInfo.Text="جارٍ التحميل…";
        var copy = Json.DeepClone(q);
        var snapshot=Json.Serialize(copy,false);
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        var r = await Ui.Busy(() => _w.S.Sys.Queries.RunPage(_w.S.User,copy,offset,PageSize), "معاينة الاستعلام");
        if (revision!=_revision) return;
        if (r==null || Query!=q || Json.Serialize(q,false)!=snapshot) { _previewInfo.Text="أعد المعاينة"; _preview.ItemsSource=null; _sql.Clear(); return; }
        _offset=offset; _previous.IsEnabled=offset>0; _next.IsEnabled=r.Truncated && offset+PageSize<(q.Limit<=0?1000:q.Limit);
        QueryGrid.Fill(_preview, r);
        _sql.Text = r.Sql;
        _previewInfo.Text = $"صفحة {1+offset/PageSize} · {r.Rows.Count:N0} صف · {sw.ElapsedMilliseconds} م.ث" + (r.Truncated && !_next.IsEnabled ? " (بلغت الحد)" : "");
    }
}
