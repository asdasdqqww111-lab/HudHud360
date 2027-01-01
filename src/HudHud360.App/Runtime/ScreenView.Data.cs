using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.App.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Runtime;

/// <summary>Data-bound components of the screen renderer (choices, grids, lists, trees, charts, KPIs, calendars...).</summary>
public sealed partial class ScreenView
{
    private static HudHud360.Core.Common.HudHudException Invalid(string msg) => new(HudHud360.Core.Common.ErrorCategory.Validation, msg);

    private string Display(FieldDef f, IReadOnlyDictionary<string, object?> r)
    {
        r.TryGetValue(f.Name, out var v);
        if (f.Type == FieldType.Relation && r.TryGetValue(f.Name + RecordRepository.DisplaySuffix, out var d) && d is not null) return Values.Text(d);
        if (f.Type == FieldType.RichText) return FieldEditor.RtfToPlain(Values.Text(v));
        return FieldValues.Display(f, v, _s.Sys.Context.Display);
    }

    private static ConditionNode? Combine(ComponentDef c, ConditionNode? user)
    {
        var parts = new List<ConditionNode>();
        if (c.Prop(PropKeys.Filter) is { } json) parts.Add(Core.Common.Json.Deserialize<ConditionNode>(json));
        if (user is not null && !user.IsEmptyGroup) parts.Add(user);
        return parts.Count switch { 0 => null, 1 => parts[0], _ => ConditionNode.All([.. parts]) };
    }

    private static long IdOf(IReadOnlyDictionary<string, object?> r) => Convert.ToInt64(r[SystemColumns.Id], CultureInfo.InvariantCulture);

    private void OpenRecord(TableDef t, long id, Action reload)
    {
        RecordFormWindow.Open(_s, t, id, null, null, _host);
        reload();
    }

    // ---------------------------------------------------------------- choice inputs
    private List<KeyValuePair<object?, string>> ChoiceItems(ComponentDef c)
    {
        var items = new List<KeyValuePair<object?, string>>();
        if (TableOf(c) is { } t && _s.User.Can(t.Id, TablePermission.View))
        {
            var title = c.Prop(PropKeys.TitleFieldId) is { } tf ? t.Field(tf) : FieldEditor.DisplayFieldOf(t);
            foreach (var r in _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Limit = 1000, IncludeLookups = false, Sort = title is null ? [] : [new SortSpec { Path = title.Name }] }).Rows)
                items.Add(new(IdOf(r), title is not null && r.TryGetValue(title.Name, out var v) ? FieldValues.Display(title, v, _s.Sys.Context.Display) : $"#{IdOf(r)}"));
        }
        else if (c.Prop(PropKeys.FieldId) is { } fid && _s.Sys.Context.Design.Tables.Select(tt => tt.Field(fid)).OfType<FieldDef>().FirstOrDefault() is { } f)
            items.AddRange(f.Settings.Choices.Select(x => new KeyValuePair<object?, string>(x, x)));
        else
            items.AddRange(Split(c.Prop(PropKeys.Choices) ?? "").Select(x => new KeyValuePair<object?, string>(x, x)));
        return items;
    }

    private FrameworkElement CreateChoice(ComponentDef c)
    {
        var items = ChoiceItems(c);
        var initial = Eval(c.Prop(PropKeys.Value));
        if (c.Type == ComponentType.ComboBox)
        {
            var cb = new ComboBox { ItemsSource = items, DisplayMemberPath = "Value", SelectedValuePath = "Key", VerticalContentAlignment = VerticalAlignment.Center };
            if (initial is not null) cb.SelectedItem = items.FirstOrDefault(i => Values.Equals(i.Key, initial));
            Variables.TryAdd(VarName(c), cb.SelectedValue);
            var search=c.PropBool("Searchable")?new TextBox{Margin=new Thickness(0,0,0,3)}:null;
            bool updating=false;
            void Refilter()
            {
                var keep=cb.SelectedValue;
                var term=Core.Localization.CaptionSearch.Key(search?.Text);
                var filtered=items.Where(x=>Core.Localization.CaptionSearch.Matches(x.Value,term)).ToList();
                updating=true;
                try{cb.ItemsSource=filtered;cb.SelectedValue=keep;}
                finally{updating=false;}
                if(!Equals(keep,cb.SelectedValue)) SetVariable(VarName(c),cb.SelectedValue);
            }
            cb.SelectionChanged += (_, _) => { if(updating)return;SetVariable(VarName(c), cb.SelectedValue); Fire(c, "Changed"); };
            Register(c, TableOf(c)?.Id, () =>
            {
                items = ChoiceItems(c);Refilter();
                return Task.CompletedTask;
            });
            if(search!=null){Hint.SetText(search,"بحث");search.TextChanged+=(_,_)=>Refilter();return new StackPanel{Children={search,cb}};}
            return cb;
        }
        if (c.Type == ComponentType.MultiSelect)
        {
            var lb = new ListBox { ItemsSource = items, DisplayMemberPath = "Value", SelectionMode = SelectionMode.Multiple };
            lb.SelectionChanged += (_, _) => { SetVariable(VarName(c), lb.SelectedItems.Cast<KeyValuePair<object?, string>>().Select(i => Values.Text(i.Key)).ToList()); Fire(c, "Changed"); };
            return lb;
        }
        var panel = new WrapPanel { Orientation = c.Prop(PropKeys.Orientation) == "Vertical" ? Orientation.Vertical : Orientation.Horizontal };
        var group = "rb_" + c.Id;
        foreach (var it in items)
        {
            var key = it.Key;
            var rb = new RadioButton { Content = it.Value, GroupName = group, Margin = new Thickness(0, 2, 12, 2), IsChecked = initial is not null && Values.Equals(key, initial) };
            rb.Checked += (_, _) => { SetVariable(VarName(c), key); Fire(c, "Changed"); };
            panel.Children.Add(rb);
        }
        return panel;
    }

    // ---------------------------------------------------------------- grid / list / tree
    private FrameworkElement CreateQueryGrid(ComponentDef c,string id)
    {
        var source=_s.Sys.Context.Design.Queries.FirstOrDefault(q=>q.Id==id) ?? throw Invalid("احفظ الاستعلام المرتبط أولاً أو اختر مصدراً آخر.");
        var grid=Office.QueryGrid.Create();
        // Copy stays disabled on runtime screens (previous ClipboardCopyMode.None parity);
        // layout persistence is per screen component.
        Office.QueryGrid.Attach(grid, _s, "querygrid.columns:screen:" + c.Id, copyEnabled: false);
        var panel=new DockPanel(); var status=Ui.Text("",12,muted:true,wrap:true);
        int offset=0, revision=0; const int size=100;
        var prev=new Button{Content="السابقة",IsEnabled=false}; var next=new Button{Content="التالية",IsEnabled=false};
        var bar=Ui.Row(Ui.Text(c.Text??source.Name,13,bold:true),prev,next,status); DockPanel.SetDock(bar,Dock.Top);
        panel.Children.Add(bar); panel.Children.Add(grid);
        async Task Load(int start)
        {
            var generation=++revision; prev.IsEnabled=next.IsEnabled=false; status.Text="جارٍ التحميل…";
            grid.ItemsSource=null; grid.Columns.Clear();
            await Ui.RunAsync(async ()=>{
                var q=_s.Sys.Context.Design.Queries.FirstOrDefault(x=>x.Id==id) ?? throw Invalid("الاستعلام لم يعد متاحاً.");
                var result=await Task.Run(()=>_s.Sys.Queries.RunPage(_s.User,q,start,size));
                if(generation!=revision) return;
                Office.QueryGrid.Fill(grid,result);offset=start;
                prev.IsEnabled=start>0;next.IsEnabled=result.Truncated && offset+size<Math.Min(Engines.Records.QueryService.MaxRows,q.Limit<=0?1000:q.Limit);
                status.Text=$"صفحة {1+offset/size} · {result.Rows.Count} صف"+(result.Truncated && !next.IsEnabled?" · بلغ الحد":"");
            },"تحميل نتائج الاستعلام");
            if(generation==revision && grid.ItemsSource==null) status.Text="تعذّر تحميل الاستعلام";
        }
        prev.Click+=async(_,_)=>await Load(Math.Max(0,offset-size)); next.Click+=async(_,_)=>await Load(offset+size);
        Register(c,source.TableId,()=>Load(0));
        panel.Loaded+=async(_,_)=>await Load(0);
        return panel;
    }

    private FrameworkElement CreateGrid(ComponentDef c)
    {
        var t = RequireTable(c);
        var grid = new RecordGrid(_s, t, c, _host);
        var sel = new SelectionSource(t);
        grid.SelectedChanged += _ => sel.Set(grid.SelectedId, grid.SelectedIds);
        if (c.Events.TryGetValue("RowDoubleClick", out var dbl) && dbl.Count > 0)
            grid.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2 && e.OriginalSource is FrameworkElement { DataContext: Dictionary<string, object?> }) { e.Handled = true; _lastSelection = sel; Fire(c, "RowDoubleClick"); }
            };
        Register(c, t.Id, () => { grid.Reload(); return Task.CompletedTask; }, (f, s) =>
        {
            if (f is not null) grid.UserFilter = f.IsEmptyGroup ? null : f;
            if (s is not null && s != grid.SearchText) grid.SearchText = s; // the grid's own debounce reloads
            else grid.Reload();
        }, sel);
        return grid;
    }

    private FrameworkElement CreateList(ComponentDef c)
    {
        var t = RequireTable(c);
        var title = c.Prop(PropKeys.TitleFieldId) is { } tf ? t.Field(tf) : FieldEditor.DisplayFieldOf(t);
        var sub = t.OrderedFields.FirstOrDefault(f => f.Id != title?.Id && !f.HiddenInLists && f.Type is not (FieldType.Secret or FieldType.RichText or FieldType.Signature or FieldType.Image or FieldType.File));
        var lb = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var sel = new SelectionSource(t);
        ConditionNode? filter = null; string? search = null;
        var limit = (int)Math.Clamp(c.PropDouble(PropKeys.PageSize, 200), 10, 2000);
        void Load() => Ui.Run(() =>
        {
            lb.Items.Clear();
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, filter), SearchText = search, Limit = limit, Sort = [new SortSpec { Path = SystemColumns.Id, Descending = true }] }).Rows;
            foreach (var r in rows)
            {
                var panel = new StackPanel { Margin = new Thickness(2, 3, 2, 3), Children = { Ui.Text(FieldEditor.RowTitle(t, r), 13, bold: true) } };
                if (sub is not null && !Values.IsEmpty(r.GetValueOrDefault(sub.Name))) panel.Children.Add(Ui.Text($"{sub.DisplayName}: {Display(sub, r)}", 11, muted: true));
                lb.Items.Add(new ListBoxItem { Content = panel, Tag = IdOf(r) });
            }
            if (rows.Count == 0) lb.Items.Add(new ListBoxItem { Content = Ui.Text("لا توجد سجلات.", 12, muted: true), IsEnabled = false });
        }, "تحميل القائمة");
        lb.SelectionChanged += (_, _) => sel.Set((lb.SelectedItem as ListBoxItem)?.Tag as long?);
        lb.MouseDoubleClick += (_, _) =>
        {
            if (sel.Id is not { } id) return;
            if (c.Events.TryGetValue("RowDoubleClick", out var steps) && steps.Count > 0) { _lastSelection = sel; Fire(c, "RowDoubleClick"); }
            else OpenRecord(t, id, Load);
        };
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, (f, s) => { if (f is not null) filter = f; if (s is not null) search = s; Load(); }, sel);
        Load();
        return lb;
    }

    private FrameworkElement CreateTree(ComponentDef c)
    {
        var t = RequireTable(c);
        var parent = c.Prop(PropKeys.ParentFieldId) is { } pf ? t.Field(pf) : t.Fields.FirstOrDefault(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t.Id);
        var tv = new TreeView();
        var sel = new SelectionSource(t);
        long? ParentOf(Dictionary<string, object?> r) => parent is not null && Values.TryNumber(r.GetValueOrDefault(parent.Name), out var n) ? (long)n : null;
        void Load() => Ui.Run(() =>
        {
            tv.Items.Clear();
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, null), Limit = 5000, IncludeLookups = false }).Rows;
            var ids = rows.Select(IdOf).ToHashSet();
            var byParent = rows.Where(r => ParentOf(r) is { } p && ids.Contains(p)).GroupBy(r => ParentOf(r)!.Value).ToDictionary(g => g.Key, g => g.ToList());
            TreeViewItem Node(Dictionary<string, object?> r, int depth)
            {
                var id = IdOf(r);
                var item = new TreeViewItem { Header = FieldEditor.RowTitle(t, r), Tag = id, IsExpanded = depth < 1 };
                if (depth < 30 && byParent.TryGetValue(id, out var kids)) foreach (var k in kids) item.Items.Add(Node(k, depth + 1));
                return item;
            }
            // roots: no parent, or a parent that is not visible (permissions / archived)
            foreach (var r in rows.Where(r => ParentOf(r) is not { } p || !ids.Contains(p))) tv.Items.Add(Node(r, 0));
            tv.ToolTip = parent is null ? "لم يُحدد حقل الأب — تُعرض السجلات بدون تسلسل." : null;
        }, "تحميل الشجرة");
        tv.SelectedItemChanged += (_, _) => sel.Set((tv.SelectedItem as TreeViewItem)?.Tag as long?);
        tv.MouseDoubleClick += (_, e) => { if (sel.Id is { } id) { e.Handled = true; OpenRecord(t, id, Load); } };
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, null, sel);
        Load();
        return tv;
    }

    private FrameworkElement CreateFilterPanel(ComponentDef c)
    {
        var summary = Ui.Text("بدون تصفية", 12, muted: true);
        summary.VerticalAlignment = VerticalAlignment.Center;
        var target = c.Prop(PropKeys.TargetComponent);
        ConditionNode? current = null;
        TableDef? Table() => TableOf(c) ?? (target is not null && _componentTables.TryGetValue(target, out var tid) ? _s.Sys.Context.Design.Table(tid) : null);
        void ApplyTo(ConditionNode? f)
        {
            if (target is not null && _filters.TryGetValue(target, out var apply)) apply(f ?? new ConditionNode(), null);
            else ApplyFilter(null, f ?? new ConditionNode(), null);
            Fire(c, "Changed");
        }
        var edit = Ui.Btn("⏷ تصفية…", () =>
        {
            var t = Table() ?? throw Invalid("لم يُحدد الجدول أو المكوّن الهدف لهذه اللوحة.");
            var r = FilterDialog.Edit(_s, t, current);
            if (!r.Accepted) return;
            current = r.Filter;
            summary.Text = current is null ? "بدون تصفية" : $"{Math.Max(1, current.Children.Count)} شرط مطبق";
            ApplyTo(current);
        });
        var clear = Ui.Btn("مسح", () => { current = null; summary.Text = "بدون تصفية"; ApplyTo(null); });
        return Ui.Row(edit, clear, summary);
    }

    // ---------------------------------------------------------------- charts & KPIs
    private static AggregateKind Agg(ComponentDef c) => Enum.TryParse<AggregateKind>(c.Prop(PropKeys.Aggregate), true, out var a) && a != AggregateKind.None ? a : AggregateKind.Count;

    private FrameworkElement CreateChart(ComponentDef c)
    {
        var t = RequireTable(c);
        var chart = new ChartControl { Kind = ChartControl.Parse(c.Prop(PropKeys.ChartType)), Title = c.Text };
        var groupId = c.Prop(PropKeys.GroupFieldId);
        var isSys = groupId is not null && SystemColumns.All.Contains(groupId);
        var group = groupId is null || isSys ? null : t.Field(groupId);
        var period = c.Prop(PropKeys.Period);
        if (period is null && ((group is not null && FieldTypeInfo.IsDate(group.Type)) || (isSys && groupId!.EndsWith("_at", StringComparison.Ordinal)))) period = "month";
        var valueField = c.Prop(PropKeys.ValueFieldId) is { } vf ? t.Field(vf)?.Name : null;
        ConditionNode? userFilter = null;
        Task Load()
        {
            Ui.Run(() =>
            {
                var data = _s.Sys.Records.Aggregate(_s.User, t, Agg(c), valueField, group?.Name ?? groupId, period, Combine(c, userFilter), (int)c.PropDouble("MaxGroups", 24));
                chart.SetData(data.Select(g => new ChartPoint(GroupLabel(group, g.Key), (double)g.Value)));
            }, "تحميل الرسم البياني");
            return Task.CompletedTask;
        }
        Register(c, t.Id, Load, (f, _) => { userFilter = f is { IsEmptyGroup: true } ? null : f; Load(); });
        Load();
        chart.MouseLeftButtonUp += (_, _) => Fire(c, "Click");
        return new ScrollViewer { Content = chart, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight };
    }

    private string GroupLabel(FieldDef? group, string? key) => key is null ? "(فارغ)" :
        group is null || group.Type is FieldType.SingleChoice or FieldType.ShortText or FieldType.Relation or FieldType.Boolean or FieldType.Date or FieldType.DateTime ? key :
        FieldValues.Display(group, key, _s.Sys.Context.Display) is { Length: > 0 } d ? d : key;

    private FrameworkElement CreateKpi(ComponentDef c)
    {
        var t = RequireTable(c);
        var title = Ui.Text(c.Text ?? $"عدد {t.DisplayName}", 13, muted: true);
        var value = Ui.Text("—", 28, bold: true);
        value.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        var delta = Ui.Text("", 12, muted: true);
        var icon = Ui.Text(c.Prop(PropKeys.Icon) ?? t.Icon ?? "📈", 26);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, value, delta } };
        var dp = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
        DockPanel.SetDock(icon, Dock.Left); dp.Children.Add(icon); dp.Children.Add(stack);
        var hasClick = c.Events.TryGetValue("Click", out var clickSteps) && clickSteps.Count > 0;
        var card = new Border { Child = new ScrollViewer { Content = dp, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Cursor = hasClick ? Cursors.Hand : null };
        card.SetResourceReference(Border.CornerRadiusProperty, "Hh.CardRadius");
        card.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        var valueField = c.Prop(PropKeys.ValueFieldId) is { } vf ? t.Field(vf) : null;
        ConditionNode? userFilter = null;
        string Format(decimal v) => c.Prop(PropKeys.Format) is { } fmt ? v.ToString(fmt, CultureInfo.InvariantCulture)
            : valueField?.Type == FieldType.Money ? $"{v:#,0.##} {valueField.Settings.CurrencySymbol}".Trim() : ChartControl.Num((double)v);
        Task Load()
        {
            Ui.Run(() =>
            {
                var agg = Agg(c);
                value.Text = "—"; delta.Text = "";
                decimal Get(ConditionNode? f) => _s.Sys.Records.Kpi(_s.User, t, agg, valueField?.Name, f, c.KpiOperation);
                var baseFilter = Combine(c, userFilter);
                if (c.PropBool(PropKeys.ComparePrevious))
                {
                    var dateField = c.Prop(PropKeys.DateFieldId) is { } df ? t.Field(df)?.Id ?? df : SystemColumns.CreatedAt;
                    var periodKey = c.Prop(PropKeys.Period) ?? "month";
                    var (curStart, curEnd, prevStart) = PeriodRange(periodKey);
                    ConditionNode Range(DateTime a, DateTime b) => ConditionNode.All(
                        ConditionNode.Compare(dateField, CompareOp.GreaterOrEqual, a.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                        ConditionNode.Compare(dateField, CompareOp.LessThan, b.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                    ConditionNode With(ConditionNode r) => baseFilter is null ? r : ConditionNode.All(baseFilter, r);
                    var cur = Get(With(Range(curStart, curEnd)));
                    var prev = Get(With(Range(prevStart, curStart)));
                    value.Text = Format(cur);
                    var pct = prev == 0 ? (decimal?)null : (cur - prev) / Math.Abs(prev) * 100;
                    delta.Text = $"{PeriodName(periodKey)} • " + (pct is null ? $"الفترة السابقة: {Format(prev)}" : $"{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct.Value):0.#}% عن السابقة ({Format(prev)})");
                }
                else { value.Text = Format(Get(baseFilter)); delta.Text = ""; }
            }, "تحميل المؤشر");
            return Task.CompletedTask;
        }
        card.MouseLeftButtonUp += (_, _) => Fire(c, "Click");
        Register(c, t.Id, Load, (f, _) => { userFilter = f is { IsEmptyGroup: true } ? null : f; Load(); });
        Load();
        return card;
    }

    private static (DateTime Start, DateTime End, DateTime PrevStart) PeriodRange(string period)
    {
        var today = DateTime.Today;
        var weekStart = today.AddDays(-(int)today.DayOfWeek);
        var monthStart = new DateTime(today.Year, today.Month, 1);
        return period switch
        {
            "day" => (today, today.AddDays(1), today.AddDays(-1)),
            "week" => (weekStart, weekStart.AddDays(7), weekStart.AddDays(-7)),
            "year" => (new DateTime(today.Year, 1, 1), new DateTime(today.Year + 1, 1, 1), new DateTime(today.Year - 1, 1, 1)),
            _ => (monthStart, monthStart.AddMonths(1), monthStart.AddMonths(-1))
        };
    }

    private static string PeriodName(string p) => p switch { "day" => "اليوم", "week" => "هذا الأسبوع", "year" => "هذه السنة", _ => "هذا الشهر" };

    // ---------------------------------------------------------------- calendar / timeline / kanban / gantt
    private static FieldDef DateField(ComponentDef c, TableDef t) =>
        (c.Prop(PropKeys.DateFieldId) is { } df ? t.Field(df) : null) ?? t.OrderedFields.FirstOrDefault(f => FieldTypeInfo.IsDate(f.Type))
        ?? throw Invalid($"الجدول «{t.DisplayName}» لا يحتوي حقل تاريخ.");

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private FrameworkElement CreateCalendar(ComponentDef c)
    {
        var t = RequireTable(c);
        var date = DateField(c, t);
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var header = Ui.Text("", 15, bold: true); header.VerticalAlignment = VerticalAlignment.Center;
        var grid = new UniformGrid { Columns = 7 };
        var sel = new SelectionSource(t);
        string[] days = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
        string[] months = ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];
        void Load() => Ui.Run(() =>
        {
            header.Text = $"{months[month.Month - 1]} {month.Year}";
            grid.Children.Clear();
            foreach (var d in days) { var h = Ui.Text(d, 11, muted: true); h.HorizontalAlignment = HorizontalAlignment.Center; grid.Children.Add(h); }
            var f = ConditionNode.All(ConditionNode.Compare(date.Id, CompareOp.GreaterOrEqual, Day(month)), ConditionNode.Compare(date.Id, CompareOp.LessThan, Day(month.AddMonths(1))));
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, f), Limit = 2000, Sort = [new SortSpec { Path = date.Name }] }).Rows;
            var byDay = rows.GroupBy(r => Values.TryDate(r.GetValueOrDefault(date.Name), out var d) ? d.Day : 0).ToDictionary(g => g.Key, g => g.ToList());
            for (var i = 0; i < (int)month.DayOfWeek; i++) grid.Children.Add(new Border());
            for (var day = 1; day <= DateTime.DaysInMonth(month.Year, month.Month); day++)
            {
                var dateValue = month.AddDays(day - 1);
                var cell = new StackPanel();
                var dnum = Ui.Text(day.ToString(CultureInfo.InvariantCulture), 12, bold: true);
                if (dateValue == DateTime.Today) dnum.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
                cell.Children.Add(dnum);
                if (byDay.TryGetValue(day, out var items))
                {
                    foreach (var r in items.Take(3))
                    {
                        var id = IdOf(r);
                        var chip = new Button { Content = FieldEditor.RowTitle(t, r), FontSize = 12, Padding = new Thickness(4, 0, 4, 0), MinHeight = 22, HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 1) };
                        chip.Click += (_, _) => sel.Set(id);
                        chip.MouseDoubleClick += (_, e) => { e.Handled = true; OpenRecord(t, id, Load); };
                        cell.Children.Add(chip);
                    }
                    if (items.Count > 3) cell.Children.Add(Ui.Text($"+{items.Count - 3} أخرى", 10, muted: true));
                }
                var border = new Border { Child = cell, BorderThickness = new Thickness(0.5), Padding = new Thickness(3), MinHeight = 64, Background = Brushes.Transparent, ToolTip = "انقر مرتين لإضافة سجل في هذا اليوم" };
                border.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
                border.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount != 2 || e.OriginalSource is not Border || !_s.User.Can(t.Id, TablePermission.Add)) return;
                    var v = date.Type == FieldType.DateTime ? dateValue.ToString("yyyy-MM-dd 09:00:00", CultureInfo.InvariantCulture) : Day(dateValue);
                    if (RecordFormWindow.Open(_s, t, null, null, new Dictionary<string, object?> { [date.Name] = v }, _host) is not null) Load();
                };
                grid.Children.Add(border);
            }
        }, "تحميل التقويم");
        var nav = Ui.Row(
            Ui.Btn("→", () => { month = month.AddMonths(-1); Load(); }, tooltip: "الشهر السابق"),
            Ui.Btn("اليوم", () => { month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); Load(); }),
            Ui.Btn("←", () => { month = month.AddMonths(1); Load(); }, tooltip: "الشهر التالي"), header);
        var dp = new DockPanel();
        DockPanel.SetDock(nav, Dock.Top); dp.Children.Add(nav);
        dp.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, null, sel);
        Load();
        return dp;
    }

    private FrameworkElement CreateTimeline(ComponentDef c)
    {
        var t = RequireTable(c);
        var date = DateField(c, t);
        var titleId = FieldEditor.DisplayFieldOf(t)?.Id;
        var details = t.OrderedFields.Where(f => f.Id != date.Id && f.Id != titleId && !f.HiddenInLists && f.Type is FieldType.ShortText or FieldType.SingleChoice or FieldType.Money or FieldType.Relation).Take(2).ToList();
        var panel = new StackPanel();
        var sel = new SelectionSource(t);
        void Load() => Ui.Run(() =>
        {
            panel.Children.Clear();
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, null), Limit = (int)Math.Clamp(c.PropDouble(PropKeys.PageSize, 100), 5, 1000), Sort = [new SortSpec { Path = date.Name, Descending = true }] }).Rows;
            foreach (var r in rows)
            {
                var id = IdOf(r);
                var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Hh.Primary");
                var line = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
                line.SetResourceReference(Border.BackgroundProperty, "Hh.Border");
                var rail = new Grid { Width = 28, Children = { line, dot } };
                var body = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                body.Children.Add(Ui.Text(Display(date, r), 11, muted: true));
                body.Children.Add(Ui.Text(FieldEditor.RowTitle(t, r), 13, bold: true));
                foreach (var f in details) if (!Values.IsEmpty(r.GetValueOrDefault(f.Name))) body.Children.Add(Ui.Text($"{f.DisplayName}: {Display(f, r)}", 12));
                var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
                DockPanel.SetDock(rail, Dock.Right); row.Children.Add(rail); row.Children.Add(body);
                row.MouseLeftButtonDown += (_, e) => { sel.Set(id); if (e.ClickCount == 2) OpenRecord(t, id, Load); };
                panel.Children.Add(row);
            }
            if (rows.Count == 0) panel.Children.Add(Ui.Text("لا توجد أحداث.", 12, muted: true));
        }, "تحميل الخط الزمني");
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, null, sel);
        Load();
        return new ScrollViewer { Content = panel };
    }

    private FrameworkElement CreateKanban(ComponentDef c)
    {
        var t = RequireTable(c);
        var status = (c.Prop(PropKeys.StatusFieldId) is { } sf ? t.Field(sf) : null) ?? t.OrderedFields.FirstOrDefault(f => f.Type == FieldType.SingleChoice)
            ?? throw Invalid("لوحة كانبان تحتاج حقل اختيار واحد (الحالة).");
        var canMove = _s.User.Can(t.Id, TablePermission.Edit) && _s.User.FieldAccessFor(t.Id, status.Id) == FieldAccess.Edit;
        var board = new StackPanel { Orientation = Orientation.Horizontal };
        var sel = new SelectionSource(t);
        var money = t.OrderedFields.FirstOrDefault(f => f.Type == FieldType.Money);
        Point dragStart = default;
        void Load() => Ui.Run(() =>
        {
            board.Children.Clear();
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, null), Limit = 1500 }).Rows;
            var columns = status.Settings.Choices.Select(x => (string?)x).ToList();
            if (rows.Any(r => Values.IsEmpty(r.GetValueOrDefault(status.Name)))) columns.Insert(0, null);
            foreach (var extra in rows.Select(r => Values.Text(r.GetValueOrDefault(status.Name))).Where(v => v.Length > 0 && !status.Settings.Choices.Contains(v)).Distinct()) columns.Add(extra);
            foreach (var col in columns)
            {
                var colValue = col;
                var items = rows.Where(r => colValue is null ? Values.IsEmpty(r.GetValueOrDefault(status.Name)) : Values.Text(r.GetValueOrDefault(status.Name)) == colValue).ToList();
                var list = new StackPanel { Margin = new Thickness(4) };
                var sum = money is null ? "" : $"  •  {items.Sum(r => Values.TryNumber(r.GetValueOrDefault(money.Name), out var m) ? m : 0):#,0.##}";
                var head = Ui.Text($"{colValue ?? "(بدون)"}  •  {items.Count}{sum}", 13, bold: true);
                head.Margin = new Thickness(4, 4, 4, 8);
                foreach (var r in items.Take(300))
                {
                    var id = IdOf(r);
                    var content = new StackPanel { Children = { Ui.Text(FieldEditor.RowTitle(t, r), 13, bold: true, wrap: true) } };
                    if (money is not null && !Values.IsEmpty(r.GetValueOrDefault(money.Name))) content.Children.Add(Ui.Text(Display(money, r), 11, muted: true));
                    var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Child = content };
                    card.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
                    card.MouseLeftButtonDown += (_, e) =>
                    {
                        sel.Set(id);
                        dragStart = e.GetPosition(board);
                        if (e.ClickCount == 2) OpenRecord(t, id, Load);
                    };
                    card.MouseMove += (_, e) =>
                    {
                        if (!canMove || e.LeftButton != MouseButtonState.Pressed) return;
                        var p = e.GetPosition(board);
                        if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                        DragDrop.DoDragDrop(card, new DataObject("hh-record", id), DragDropEffects.Move);
                    };
                    list.Children.Add(card);
                }
                var colBorder = new Border { Width = Math.Max(200, c.PropDouble("ColumnWidth", 240)), CornerRadius = new CornerRadius(10), Margin = new Thickness(4), Padding = new Thickness(4), AllowDrop = canMove };
                colBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
                var colDock = new DockPanel();
                DockPanel.SetDock(head, Dock.Top);
                colDock.Children.Add(head);
                colDock.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                colBorder.Child = colDock;
                colBorder.Drop += (_, e) =>
                {
                    if (e.Data.GetData("hh-record") is not long rid) return;
                    Ui.Run(() =>
                    {
                        _s.Sys.Records.BulkUpdate(_s.User, t, [rid], status.Id, colValue);
                        Load();
                        Fire(c, "Changed");
                    }, "نقل البطاقة");
                };
                board.Children.Add(colBorder);
            }
        }, "تحميل لوحة كانبان");
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, null, sel);
        Load();
        return new ScrollViewer { Content = board, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private FrameworkElement CreateGantt(ComponentDef c)
    {
        var t = RequireTable(c);
        var start = DateField(c, t);
        var end = (c.Prop(PropKeys.EndDateFieldId) is { } ef ? t.Field(ef) : null) ?? t.OrderedFields.FirstOrDefault(f => FieldTypeInfo.IsDate(f.Type) && f.Id != start.Id);
        var canvas = new Canvas { FlowDirection = FlowDirection.LeftToRight };
        var sel = new SelectionSource(t);
        void Load() => Ui.Run(() =>
        {
            canvas.Children.Clear();
            var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Filter = Combine(c, null), Limit = 300, Sort = [new SortSpec { Path = start.Name }] }).Rows
                .Select(r => (Row: r, S: Values.TryDate(r.GetValueOrDefault(start.Name), out var s) ? s.Date : (DateTime?)null, E: end is not null && Values.TryDate(r.GetValueOrDefault(end.Name), out var e) ? e.Date : (DateTime?)null))
                .Where(x => x.S is not null).ToList();
            if (rows.Count == 0) { canvas.Children.Add(Ui.Text("لا توجد سجلات بتواريخ.", 12, muted: true)); canvas.Width = 300; canvas.Height = 40; return; }
            var min = rows.Min(x => x.S!.Value);
            var max = rows.Max(x => (x.E is { } e && e > x.S ? e : x.S)!.Value).AddDays(1);
            var totalDays = Math.Max(1, (max - min).TotalDays);
            const double labelW = 200;
            var labels = rows.Select(row =>
            {
                var label = Ui.Text(FieldEditor.RowTitle(t, row.Row), wrap: true);
                label.Width = labelW - 8;
                label.FlowDirection = FlowDirection.RightToLeft;
                label.TextAlignment = TextAlignment.Left;
                label.FontFamily = canvas.TryFindResource("Hh.Font") as System.Windows.Media.FontFamily ?? Ui.InterfaceFont();
                label.FontSize = canvas.TryFindResource("Hh.BodySize") is double body ? body : 14;
                label.Measure(new Size(label.Width, double.PositiveInfinity));
                return label;
            }).ToArray();
            var heights = labels.Select(label => Math.Max(32, Math.Ceiling(label.DesiredSize.Height) + 10)).ToArray();
            var dayW = Math.Clamp(1600 / totalDays, 4, 24);
            canvas.Width = labelW + totalDays * dayW + 20; canvas.Height = 42 + heights.Sum();
            for (var d = new DateTime(min.Year, min.Month, 1); d <= max; d = d.AddMonths(1))
            {
                var x = labelW + (d - min).TotalDays * dayW;
                if (x < labelW) continue;
                var tick = new System.Windows.Shapes.Line { X1 = x, X2 = x, Y1 = 0, Y2 = canvas.Height, StrokeThickness = 0.5 };
                tick.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Hh.Border");
                canvas.Children.Add(tick);
                var lbl = Ui.Text(d.ToString("yyyy-MM", CultureInfo.InvariantCulture), 10, muted: true);
                Canvas.SetLeft(lbl, x + 2); Canvas.SetTop(lbl, 2);
                canvas.Children.Add(lbl);
            }
            var todayX = labelW + (DateTime.Today - min).TotalDays * dayW;
            if (todayX > labelW && todayX < canvas.Width) canvas.Children.Add(new System.Windows.Shapes.Line { X1 = todayX, X2 = todayX, Y1 = 0, Y2 = canvas.Height, StrokeThickness = 1.5, ToolTip = "اليوم" }.WithResource(System.Windows.Shapes.Shape.StrokeProperty, "Hh.Danger"));
            var nextTop = 32d;
            for (var i = 0; i < rows.Count; i++)
            {
                var (r, s, e) = rows[i];
                var id = IdOf(r);
                var y = nextTop;
                var rowH = heights[i];
                nextTop += rowH;
                var name = labels[i];
                Canvas.SetLeft(name, 4); Canvas.SetTop(name, y + 5); canvas.Children.Add(name);
                var finish = e is { } ee && ee >= s ? ee : s!.Value;
                var x = labelW + (s!.Value - min).TotalDays * dayW;
                var w = Math.Max(dayW, ((finish.AddDays(1)) - s.Value).TotalDays * dayW);
                var bar = new Border { Width = w, Height = rowH - 10, CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = $"{FieldEditor.RowTitle(t, r)}\n{Day(s.Value)} ← {Day(finish)}" };
                bar.SetResourceReference(Border.BackgroundProperty, finish < DateTime.Today ? "Hh.Muted" : "Hh.Primary");
                bar.MouseLeftButtonDown += (_, ev) => { sel.Set(id); if (ev.ClickCount == 2) OpenRecord(t, id, Load); };
                Canvas.SetLeft(bar, x); Canvas.SetTop(bar, y + 5); canvas.Children.Add(bar);
            }
        }, "تحميل مخطط جانت");
        Register(c, t.Id, () => { Load(); return Task.CompletedTask; }, null, sel);
        Load();
        return new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // ---------------------------------------------------------------- record-bound components
    private void BindToSource(ComponentDef c, Action<SelectionSource?> show)
    {
        AfterBuild(() =>
        {
            var src = SourceOf(c);
            if (src is not null) src.Changed += _ => show(src);
            show(src);
        });
        Register(c, null, () => { show(SourceOf(c)); return Task.CompletedTask; });
    }

    private FrameworkElement CreateGallery(ComponentDef c)
    {
        var wrap = new WrapPanel();
        BindToSource(c, src => Ui.Run(() =>
        {
            wrap.Children.Clear();
            if (src?.Id is not { } id) { wrap.Children.Add(Ui.Text("اختر سجلاً لعرض مرفقاته.", 12, muted: true)); return; }
            var items = _s.Sys.Attachments.ForRecord(_s.User, src.Table.Id, id);
            if (items.Count == 0) wrap.Children.Add(Ui.Text("لا توجد مرفقات لهذا السجل.", 12, muted: true));
            foreach (var a in items)
            {
                var att = a;
                FrameworkElement thumb = a.IsImage ? new Image { Source = Ui.LoadFile(_s.Sys.Attachments.FullPath(a)), Width = 110, Height = 80, Stretch = Stretch.UniformToFill } : Ui.Text("📄", 40);
                var cell = new StackPanel { Width = 120, Margin = new Thickness(4), Cursor = Cursors.Hand, ToolTip = $"{a.FileName}\n{a.SizeText}", Children = { thumb, new TextBlock { Text = a.FileName, TextWrapping = TextWrapping.Wrap, FontSize = 12 } } };
                cell.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Ui.Run(() => Ui.OpenWithShell(_s.Sys.Attachments.Open(_s.User, att.Id))); };
                wrap.Children.Add(cell);
            }
        }, "تحميل المرفقات"));
        return new ScrollViewer { Content = wrap };
    }

    private FrameworkElement CreateDetails(ComponentDef c)
    {
        var panel = new StackPanel { Margin = new Thickness(6) };
        BindToSource(c, src => Ui.Run(() =>
        {
            panel.Children.Clear();
            if (src?.Id is not { } id) { panel.Children.Add(Ui.Text("اختر سجلاً لعرض تفاصيله.", 12, muted: true)); return; }
            var t = src.Table;
            var r = _s.Sys.Records.Get(_s.User, t, id);
            if (r is null) { panel.Children.Add(Ui.Text("السجل غير موجود.", 12, muted: true)); return; }
            panel.Children.Add(Ui.Text(FieldEditor.RowTitle(t, r), 16, bold: true));
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var row = 0;
            foreach (var f in t.OrderedFields.Where(f => _s.User.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden && f.Type is not (FieldType.Signature or FieldType.Image or FieldType.File)))
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = Ui.Text(f.DisplayName, 12, muted: true); var v = Ui.Text(Display(f, r), 13, wrap: true);
                Grid.SetRow(k, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
                k.Margin = v.Margin = new Thickness(0, 2, 0, 2);
                g.Children.Add(k); g.Children.Add(v); row++;
            }
            panel.Children.Add(g);
        }, "تحميل التفاصيل"));
        return new ScrollViewer { Content = panel };
    }

    private FrameworkElement CreateForm(ComponentDef c)
    {
        var form = c.Prop(PropKeys.FormId) is { } fid ? _s.Sys.Context.Design.Form(fid) : null;
        var t = (form is not null ? _s.Sys.Context.Design.Table(form.TableId) : TableOf(c)) ?? throw Invalid("حدد النموذج أو الجدول لهذا المكوّن.");
        form ??= _s.Sys.Context.Design.Forms.Where(f => f.TableId == t.Id).OrderByDescending(f => f.Enabled).FirstOrDefault();
        if (!_s.User.Can(t.Id, TablePermission.View)) throw new HudHud360.Core.Common.HudHudException(HudHud360.Core.Common.ErrorCategory.Permission, $"لا تملك صلاحية عرض «{t.DisplayName}».");
        long? initial = Values.TryNumber(Eval(c.Prop(PropKeys.Value)), out var n) ? (long)n : null;
        var panel = new RecordFormPanel(_s, t, initial, form, null, _host, embedded: true);
        CurrentForm ??= panel;
        panel.GotKeyboardFocus += (_, _) => CurrentForm = panel;
        panel.Saved += async (_, _) => { await RefreshTableAsync(t.Id); Fire(c, "Saved"); };
        panel.Deleted += async _ => await RefreshTableAsync(t.Id);
        AfterBuild(() =>
        {
            if (SourceOf(c) is { } src && src.Table.Id == t.Id)
                src.Changed += id => { if (!panel.IsDirty || Ui.Confirm("توجد تغييرات غير محفوظة في النموذج. تجاهلها وفتح السجل المحدد؟")) panel.LoadRecord(id); };
        });
        return panel;
    }

    private FrameworkElement CreateSignature(ComponentDef c)
    {
        var ink = new InkCanvas { Background = Brushes.White, DefaultDrawingAttributes = new DrawingAttributes { Color = Colors.Black, Width = 2.2, Height = 2.2, FitToCurve = true } };
        var t = TableOf(c);
        var field = t is not null && c.Prop(PropKeys.FieldId) is { } fid ? t.Field(fid) : null;
        var clear = Ui.Btn("مسح", () => ink.Strokes.Clear());
        Button action;
        if (t is not null && field is { Type: FieldType.Signature or FieldType.Image })
            action = Ui.Btn("اعتماد التوقيع للسجل المحدد", () =>
            {
                var src = SourceOf(c) ?? _lastSelection;
                if (src?.Id is not { } id || src.Table.Id != t.Id) throw Invalid("حدد سجلاً أولاً.");
                if (ink.Strokes.Count == 0) throw Invalid("لم يتم رسم توقيع.");
                var tmp = SaveInk(ink);
                try
                {
                    var a = _s.Sys.Attachments.Add(_s.User, tmp, t.Id, id, field.Id);
                    _s.Sys.Records.BulkUpdate(_s.User, t, [id], field.Id, a.Id);
                }
                finally { System.IO.File.Delete(tmp); }
                ink.Strokes.Clear();
                Ui.Info("تم حفظ التوقيع في السجل.");
                Fire(c, "Saved");
            }, "Hh.PrimaryButton");
        else
            action = Ui.Btn("حفظ كصورة…", () =>
            {
                if (ink.Strokes.Count == 0) return;
                var dest = Ui.SaveFile("PNG|*.png", "توقيع.png");
                if (dest is null) return;
                System.IO.File.Move(SaveInk(ink), dest, true);
            });
        var dp = new DockPanel();
        var bar = Ui.Row(action, clear);
        DockPanel.SetDock(bar, Dock.Bottom); dp.Children.Add(bar);
        var b = new Border { Child = ink, BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        dp.Children.Add(b);
        return dp;
    }

    private static string SaveInk(InkCanvas ink)
    {
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)ink.ActualWidth), Math.Max(1, (int)ink.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(ink);
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"signature_{Guid.NewGuid():N}.png");
        using (var fs = System.IO.File.Create(tmp))
        {
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            enc.Save(fs);
        }
        return tmp;
    }
}
