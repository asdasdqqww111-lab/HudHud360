using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;
using Microsoft.Extensions.Logging;
using Syncfusion.Data;
using Syncfusion.UI.Xaml.Grid;

namespace HudHud360.App.Runtime;

/// <summary>Data grid component: server-side search/filter/sort/paging, CRUD, bulk actions, archive, import/export/print.</summary>
public sealed class RecordGrid : DockPanel
{
    private readonly SystemSession _s;
    public TableDef Table { get; }
    private readonly ComponentDef? _def;
    private readonly IActionHost? _host;
    // SfDataGrid (Syncfusion) since the Phase-2 rollout: same public surface and server-side
    // search/sort/paging as before — only the grid engine changed (see docs/Syncfusion-Pilot-Plan.md).
    // Built-in filtering/grouping stay OFF deliberately: they would only operate on the current
    // server page. Advanced filtering is server-side (FilterDialog -> ConditionNode -> Records.List)
    // and sorting is server-side below; grouping waits for a server-side group query.
    private readonly SfDataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        AllowEditing = false,
        AllowFiltering = false,
        AllowGrouping = false,
        AllowSorting = true,
        ShowSortNumbers = true,
        AllowDraggingColumns = true,
        AllowResizingColumns = true,
        SelectionMode = GridSelectionMode.Extended,
        ShowRowHeader = false
    };
    private readonly TextBox _search = new() { MinWidth = 200, ToolTip = "بحث في الجدول" };
    private readonly TextBlock _empty = Ui.Text("لا توجد سجلات لعرضها", 14, muted: true, wrap: true);
    private readonly Button _prev, _next;
    private readonly TextBlock _info = Ui.Text("", 12, muted: true);
    private readonly CheckBox _archived = new() { Content = "المؤرشفة", ToolTip = "عرض السجلات المؤرشفة فقط" };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int _page; private long _total;
    private readonly int _pageSize;
    private readonly List<SortSpec> _sort = [];
    private readonly List<FieldDef> _columns = [];
    public ConditionNode? UserFilter { get; set; }
    public ConditionNode? FixedFilter { get; set; }
    public Dictionary<string, object?> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? SearchText { get => _search.Text; set => _search.Text = value ?? ""; }
    public event Action<long?>? SelectedChanged;
    public long? SelectedId => (_grid.SelectedItem as DataRowView)?.Row[SystemColumns.Id] is { } v ? Convert.ToInt64(v) : null;
    public IReadOnlyList<long> SelectedIds => _grid.SelectedItems.OfType<DataRowView>().Select(r => Convert.ToInt64(r.Row[SystemColumns.Id])).ToList();
    private FormDef? Form => _def?.Prop(PropKeys.FormId) is { } fid ? _s.Sys.Context.Design.Forms.FirstOrDefault(f => f.Id == fid) : _s.Sys.Context.Design.Forms.Where(f => f.TableId == Table.Id).OrderByDescending(f => f.Enabled).FirstOrDefault();

    public RecordGrid(SystemSession s, TableDef table, ComponentDef? def, IActionHost? host, bool toolbar = true)
    {
        _s = s; Table = table; _def = def; _host = host;
        _pageSize = (int)Math.Clamp(def?.PropDouble(PropKeys.PageSize, 50) ?? 50, 5, 1000);
        var u = s.User;
        bool Allowed(string key, TablePermission p) => (def?.PropBool(key, true) ?? true) && u.Can(table.Id, p);
        var wanted = def?.Prop(PropKeys.Columns)?.Split([',', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var fields = wanted is { Length: > 0 } ? wanted.Select(w => table.Field(w)).OfType<FieldDef>() : table.OrderedFields.Where(f => !f.HiddenInLists && f.Type is not (FieldType.RichText or FieldType.Signature or FieldType.Secret));
        _columns.AddRange(fields.Where(f => u.FieldAccessFor(table.Id, f.Id) != FieldAccess.Hidden).Take(wanted is { Length: > 0 } ? 100 : 12));
        BuildColumns();
        _grid.FrozenColumnCount = 1;
        ApplySavedColumnState();
        Hint.SetText(_search, "🔍 بحث في الجدول");
        _info.TextWrapping = TextWrapping.Wrap;

        var compact = def?.Prop(PropKeys.ShowToolbar) == "compact";
        bool Allowed2(string key, TablePermission p) => !compact && Allowed(key, p);
        if (toolbar && (compact || (def?.PropBool(PropKeys.ShowToolbar, true) ?? true)))
        {
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (Allowed2(PropKeys.AllowAdd, TablePermission.Add)) bar.Children.Add(Ui.Btn("＋ إضافة", Add, "Hh.PrimaryButton"));
            if (Allowed2(PropKeys.AllowEdit, TablePermission.View)) bar.Children.Add(Ui.Btn("✎ فتح", EditSelected));
            if (Allowed2(PropKeys.AllowDelete, TablePermission.Delete)) bar.Children.Add(Ui.Btn("🗑 حذف", DeleteSelected, "Hh.DangerButton"));
            if (u.Can(table.Id, TablePermission.Archive)) bar.Children.Add(Ui.Btn("🗄 أرشفة/استرجاع", ArchiveSelected));
            if (u.Can(table.Id, TablePermission.Edit)) bar.Children.Add(Ui.Btn("⇶ تعديل جماعي", BulkEdit));
            if (u.Can(table.Id, TablePermission.Filter)) bar.Children.Add(Ui.Btn("⏷ تصفية", EditFilter, tooltip: "تصفية متقدمة على الخادم"));
            if (u.Can(table.Id, TablePermission.Export)) bar.Children.Add(Ui.Btn(compact ? "📤 تصدير…" : "📤 تصدير", Export));
            if (u.Can(table.Id, TablePermission.Import)) bar.Children.Add(Ui.Btn("📥 استيراد", () => { if (ImportWizard.Run(_s, Table)) Reload(); }));
            if (u.Can(table.Id, TablePermission.Print)) bar.Children.Add(Ui.Btn("🖨 طباعة", Print));
            bar.Children.Add(Ui.Btn("⟳", Reload, tooltip: "تحديث"));
            if (!compact && u.Can(table.Id, TablePermission.Search)) bar.Children.Add(_search);
            if (u.Can(table.Id, TablePermission.Restore) || u.Can(table.Id, TablePermission.Archive)) bar.Children.Add(_archived);
            DockPanel.SetDock(bar, Dock.Top);
            Children.Add(bar);
        }
        var pager = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        _prev = Ui.Btn("⟨ السابق", () => { if (_page > 0) { _page--; Reload(); } });
        _next = Ui.Btn("التالي ⟩", () => { if ((_page + 1L) * _pageSize < _total) { _page++; Reload(); } });
        var density = Ui.Btn("☷", () => { _grid.RowHeight = _grid.RowHeight == 28 ? 36 : 28; SaveColumnState(); }, tooltip: "تبديل كثافة الصفوف");
        var chooser = Ui.Btn("▦", ShowColumnChooser, tooltip: "اختيار الأعمدة");
        var nav = Ui.Row(_prev, _next, density, chooser);
        DockPanel.SetDock(nav, Dock.Left); pager.Children.Add(nav); pager.Children.Add(_info);
        DockPanel.SetDock(pager, Dock.Bottom);
        Children.Add(pager);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Margin = new Thickness(8, 40, 8, 4); _empty.IsHitTestVisible = false;
        _empty.Visibility = Visibility.Collapsed;
        Children.Add(new Grid { Children = { _grid, _empty } });
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { _debounce.Stop(); _page = 0; Reload(); e.Handled = true; }
            if (e.Key == System.Windows.Input.Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
        };

        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _page = 0; Reload(); };
        _archived.Checked += (_, _) => { _page = 0; Reload(); }; _archived.Unchecked += (_, _) => { _page = 0; Reload(); };
        _grid.MouseDoubleClick += (_, _) => EditSelected();
        _grid.SelectionChanged += (_, _) => SelectedChanged?.Invoke(SelectedId);
        _grid.ContextMenu = BuildContextMenu();
        HookColumnPersistence();
        // Server-side sorting (parity with the previous native grid): cancel SfDataGrid's in-memory
        // sort, re-query with the new SortSpec, then mirror the descriptor for the header indicator
        // (programmatic descriptor changes do not re-raise SortColumnsChanging — see skill sorting.md).
        _grid.SortColumnsChanging += (_, e) =>
        {
            e.Cancel = true;
            e.CancelScroll = true;
            // Multi-column (Ctrl+click) server sort: merge the grid's delta into the current specs,
            // re-query, then mirror the descriptors for the header indicators (programmatic
            // descriptor changes do not re-raise SortColumnsChanging — see skill sorting.md).
            var merged = MergeServerSort(_sort, e.AddedItems, e.RemovedItems);
            _sort.Clear();
            _sort.AddRange(merged);
            _page = 0;
            Reload();
            _grid.SortColumnDescriptions.Clear();
            foreach (var spec in _sort)
                _grid.SortColumnDescriptions.Add(new SortColumnDescription { ColumnName = spec.Path, SortDirection = spec.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending });
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EditSelected(); e.Handled = true; }
            else if (e.Key == Key.Delete && u.Can(table.Id, TablePermission.Delete)) DeleteSelected();
            else if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { CopySelection(); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && _search.IsVisible) { _search.Focus(); e.Handled = true; }
            else if (e.Key == Key.F5) { Reload(); e.Handled = true; }
        };
        Loaded += (_, _) => { if (_grid.ItemsSource is null) Reload(); };
        Unloaded += (_, _) => SaveColumnState();
    }

    private void BuildColumns()
    {
        _grid.Columns.Clear();
        _grid.Columns.Add(new GridNumericColumn { MappingName = SystemColumns.Id, HeaderText = "#", Width = 60, NumberDecimalDigits = 0, AllowEditing = false, AllowFiltering = false, AllowDragging = false });
        foreach (var f in _columns)
        {
            // NOTE: the skill's GridDateTimeColumn Pattern example (DateTimePattern.ShortDate) does not
            // resolve in this package version (CI-verified) — dates use the column's default pattern.
            GridColumn col = f.Type switch
            {
                _ when FieldTypeInfo.IsNumeric(f.Type) => new GridNumericColumn { NumberDecimalDigits = f.Type is FieldType.Integer or FieldType.AutoNumber or FieldType.Rating or FieldType.Duration ? 0 : 2, TextAlignment = TextAlignment.Left },
                _ when FieldTypeInfo.IsDate(f.Type) => new GridDateTimeColumn(),
                FieldType.Boolean => new GridCheckBoxColumn(),
                _ => new GridTextColumn(),
            };
            col.MappingName = f.Name;
            col.HeaderText = f.DisplayName;
            col.Width = FieldTypeInfo.IsNumeric(f.Type) ? 120 : FieldTypeInfo.IsDate(f.Type) ? 130 : f.Type == FieldType.Boolean ? 90 : 190;
            col.MinimumWidth = 60;
            col.MaximumWidth = 380;
            col.AllowSorting = !f.Settings.DisableListSort;
            col.AllowEditing = false;
            if (col is GridNumericColumn numeric) numeric.CellStyleSelector = NegativeNumberSelector.Instance;
            _grid.Columns.Add(col);
        }
        _grid.Columns.Add(new GridDateTimeColumn { MappingName = SystemColumns.UpdatedAt, HeaderText = "آخر تعديل", Width = 140, AllowEditing = false });
        BuildSummaryRow();
    }

    /// <summary>Page-local totals (honestly labelled): SfDataGrid aggregates only the loaded page, so the title says so.</summary>
    private void BuildSummaryRow()
    {
        var cols = new ObservableCollection<ISummaryColumn>();
        foreach (var f in _columns.Where(f => FieldTypeInfo.IsNumeric(f.Type)))
            cols.Add(new GridSummaryColumn { Name = f.Name + "_pagesum", MappingName = f.Name, SummaryType = SummaryType.DoubleAggregate, Format = "{Sum}" });
        cols.Add(new GridSummaryColumn { Name = "pagecount", MappingName = SystemColumns.Id, SummaryType = SummaryType.CountAggregate, Format = "{Count}" });
        _grid.TableSummaryRows.Clear();
        _grid.TableSummaryRows.Add(new GridTableSummaryRow { Title = "مجموع الصفحة الحالية", ShowSummaryInRow = false, SummaryColumns = cols });
    }

    /// <summary>Projects service rows to a typed DataTable for SfDataGrid, with the same display rules as before.</summary>
    private DataTable Project(IReadOnlyList<Dictionary<string, object?>> rows, DisplayOptions display, IReadOnlyDictionary<string, string> names)
    {
        var dt = new DataTable(Table.Name);
        dt.Columns.Add(SystemColumns.Id, typeof(long));
        foreach (var f in _columns) dt.Columns.Add(f.Name, ColumnType(f));
        dt.Columns.Add(SystemColumns.UpdatedAt, typeof(DateTime));
        foreach (var row in rows)
        {
            var dr = dt.NewRow();
            dr[SystemColumns.Id] = row.TryGetValue(SystemColumns.Id, out var idv) && idv is not null ? Convert.ToInt64(idv) : 0L;
            foreach (var f in _columns)
            {
                row.TryGetValue(f.Name, out var v);
                dr[f.Name] = f.Type switch
                {
                    _ when FieldTypeInfo.IsNumeric(f.Type) => Num(v),
                    _ when FieldTypeInfo.IsDate(f.Type) => Dt(v),
                    FieldType.Boolean => Bool(v),
                    FieldType.Relation => row.TryGetValue(f.Name + RecordRepository.DisplaySuffix, out var d) && d is not null ? Values.Text(d) : Values.Text(v),
                    FieldType.Image or FieldType.File => v is null ? "" : names.GetValueOrDefault(Values.Text(v)) ?? "📎",
                    _ => FieldValues.Display(f, v, display),
                };
            }
            row.TryGetValue(SystemColumns.UpdatedAt, out var upd);
            dr[SystemColumns.UpdatedAt] = Dt(upd);
            dt.Rows.Add(dr);
        }
        return dt;
    }

    private static Type ColumnType(FieldDef f) => f.Type switch
    {
        _ when FieldTypeInfo.IsNumeric(f.Type) => typeof(double),
        _ when FieldTypeInfo.IsDate(f.Type) => typeof(DateTime),
        FieldType.Boolean => typeof(bool),
        _ => typeof(string),
    };

    private static object Num(object? v)
    {
        try { return v is null ? DBNull.Value : Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); }
        catch { return double.TryParse(Values.Text(v), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : DBNull.Value; }
    }

    private static object Dt(object? v)
    {
        if (v is DateTime dt) return dt;
        return DateTime.TryParse(Values.Text(v), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : DBNull.Value;
    }

    private static object Bool(object? v)
    {
        try { return v is null ? DBNull.Value : Convert.ToBoolean(v); }
        catch { return DBNull.Value; }
    }

    /// <summary>Merges a SortColumnsChanging delta (added/removed descriptors) into the current server sort specs.</summary>
    internal static List<SortSpec> MergeServerSort(IReadOnlyList<SortSpec> current, IEnumerable<SortColumnDescription> added, IEnumerable<SortColumnDescription> removed)
    {
        var removedNames = new HashSet<string>(removed.Select(r => r.ColumnName ?? ""), StringComparer.OrdinalIgnoreCase);
        var result = current.Where(spec => !removedNames.Contains(spec.Path)).Select(spec => new SortSpec { Path = spec.Path, Descending = spec.Descending }).ToList();
        foreach (var a in added)
        {
            if (string.IsNullOrWhiteSpace(a.ColumnName)) continue;
            var spec = new SortSpec { Path = a.ColumnName, Descending = a.SortDirection == ListSortDirection.Descending };
            var idx = result.FindIndex(x => string.Equals(x.Path, a.ColumnName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) result[idx] = spec; else result.Add(spec);
        }
        return result;
    }

    internal static bool IsNegativeNumber(object? value) => value switch
    {
        double d => d < 0,
        decimal m => m < 0,
        float f => f < 0,
        long l => l < 0,
        int i => i < 0,
        _ => false
    };

    /// <summary>Conditional formatting for numeric columns: negative values in the danger brush (theme-aware).</summary>
    private sealed class NegativeNumberSelector : StyleSelector
    {
        public static readonly NegativeNumberSelector Instance = new();
        private static readonly Style Negative = new(typeof(GridCell))
        {
            Setters = { new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Hh.Danger")) }
        };

        public override Style? SelectStyle(object item, DependencyObject container)
        {
            if (item is DataRowView { Row: { } row } && container is GridCell { ColumnBase.GridColumn.MappingName: { } name }
                && row.Table.Columns.Contains(name) && IsNegativeNumber(row[name]))
                return Negative;
            return base.SelectStyle(item, container);
        }
    }

    // ---- Column layout persistence (per user, in the system database via UserService preferences) ----

    private string ColumnStateKey => "recordgrid.columns:" + Table.Id;

    internal static GridColumnState CaptureColumnState(SfDataGrid grid) => new()
    {
        Order = grid.Columns.Select(c => c.MappingName ?? "").Where(n => n.Length > 0).ToList(),
        Widths = grid.Columns.Where(c => !string.IsNullOrWhiteSpace(c.MappingName)).ToDictionary(c => c.MappingName!, c => c.Width, StringComparer.OrdinalIgnoreCase),
        Hidden = grid.Columns.Where(c => c.IsHidden && !string.IsNullOrWhiteSpace(c.MappingName)).Select(c => c.MappingName!).ToList(),
        RowHeight = grid.RowHeight
    };

    internal static void ApplyColumnState(SfDataGrid grid, GridColumnState state)
    {
        var byName = new Dictionary<string, GridColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in grid.Columns)
            if (!string.IsNullOrWhiteSpace(c.MappingName)) byName[c.MappingName] = c;
        var ordered = new List<GridColumn>();
        if (byName.TryGetValue(SystemColumns.Id, out var idCol)) ordered.Add(idCol);
        foreach (var name in state.Order)
        {
            if (string.Equals(name, SystemColumns.Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (byName.TryGetValue(name, out var col) && !ordered.Contains(col)) ordered.Add(col);
        }
        foreach (var col in grid.Columns)
            if (!ordered.Contains(col)) ordered.Add(col);
        grid.Columns.Clear();
        foreach (var col in ordered) grid.Columns.Add(col);
        var hidden = new HashSet<string>(state.Hidden, StringComparer.OrdinalIgnoreCase);
        foreach (var col in grid.Columns)
        {
            if (string.IsNullOrWhiteSpace(col.MappingName)) continue;
            if (state.Widths.TryGetValue(col.MappingName, out var w) && w > 0)
            {
                var max = col.MaximumWidth > 0 ? col.MaximumWidth : w;
                col.Width = Math.Clamp(w, col.MinimumWidth, Math.Max(col.MinimumWidth, max));
            }
            col.IsHidden = hidden.Contains(col.MappingName);
        }
        if (state.RowHeight is >= 20 and <= 80) grid.RowHeight = state.RowHeight;
    }

    private void ApplySavedColumnState()
    {
        try
        {
            var json = _s.Sys.Users.GetPreference(_s.User, ColumnStateKey);
            if (!string.IsNullOrWhiteSpace(json)) ApplyColumnState(_grid, Core.Common.Json.Deserialize<GridColumnState>(json));
        }
        catch (Exception) { /* Corrupt or missing prefs must never break the grid. */ }
    }

    internal void SaveColumnState()
    {
        try { _s.Sys.Users.SetPreference(_s.User, ColumnStateKey, Core.Common.Json.Serialize(CaptureColumnState(_grid), false)); }
        catch (Exception ex) { AppHost.Log("RecordGrid").LogWarning(ex, "تعذر حفظ حالة أعمدة الشبكة"); }
    }

    private void HookColumnPersistence()
    {
        _grid.ResizingColumns += (_, e) =>
        {
            if (e.Reason == ColumnResizingReason.Resized) SaveColumnState();
        };
        _grid.QueryColumnDragging += (_, e) =>
        {
            if (e.Reason != QueryColumnDraggingReason.Dropping) return;
            if (e.From >= 0 && e.From < _grid.Columns.Count && _grid.Columns[e.From].MappingName == SystemColumns.Id) { e.Cancel = true; return; }
            var boundary = _grid.FrozenColumnCount + _grid.ResolveToStartColumnIndex();
            if ((e.From < boundary) != (e.To < boundary)) { e.Cancel = true; return; }
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(SaveColumnState));
        };
    }

    private ContextMenu BuildContextMenu()
    {
        bool Allowed(string key, TablePermission p) => (_def?.PropBool(key, true) ?? true) && _s.User.Can(Table.Id, p);
        var menu = new ContextMenu { FlowDirection = _s.Sys.Context.Display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            return item;
        }
        if (Allowed(PropKeys.AllowEdit, TablePermission.View)) menu.Items.Add(Item("✎ فتح", EditSelected));
        if (Allowed(PropKeys.AllowDelete, TablePermission.Delete)) menu.Items.Add(Item("🗑 حذف", DeleteSelected));
        if (_s.User.Can(Table.Id, TablePermission.Archive)) menu.Items.Add(Item("🗄 أرشفة/استرجاع", ArchiveSelected));
        if (_s.User.Can(Table.Id, TablePermission.Edit)) menu.Items.Add(Item("⇶ تعديل جماعي", BulkEdit));
        if (_s.User.Can(Table.Id, TablePermission.Filter)) menu.Items.Add(Item("⏷ تصفية", EditFilter));
        menu.Items.Add(Item("⧉ نسخ التحديد", CopySelection));
        menu.Items.Add(Item("▦ اختيار الأعمدة", ShowColumnChooser));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("⟳ تحديث", Reload));
        return menu;
    }

    private void ShowColumnChooser()
    {
        var dlg = new FormDialog("اختيار الأعمدة", 420, "تطبيق");
        var checks = new List<(GridColumn Column, CheckBox Box)>();
        foreach (var col in _grid.Columns)
        {
            if (string.IsNullOrWhiteSpace(col.MappingName) || col.MappingName == SystemColumns.Id) continue;
            var box = new CheckBox { Content = col.HeaderText ?? col.MappingName, IsChecked = !col.IsHidden, Margin = new Thickness(0, 3, 0, 3) };
            checks.Add((col, box));
            dlg.AddElement(box);
        }
        if (dlg.ShowDialog() != true) return;
        foreach (var (col, box) in checks) col.IsHidden = box.IsChecked != true;
        SaveColumnState();
    }

    internal void CopySelection()
    {
        var rows = _grid.SelectedItems.OfType<DataRowView>().ToList();
        if (rows.Count == 0) return;
        var cols = _grid.Columns.Where(c => !c.IsHidden && !string.IsNullOrWhiteSpace(c.MappingName)).ToList();
        var text = FormatTsv(rows,
            cols.Select(c => c.MappingName!).ToList(),
            cols.Select(c => string.IsNullOrWhiteSpace(c.HeaderText) ? c.MappingName! : c.HeaderText!).ToList());
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { /* Clipboard temporarily busy is common; copying is best-effort. */ }
    }

    internal static string FormatTsv(IEnumerable<DataRowView> rows, IReadOnlyList<string> mappingNames, IReadOnlyList<string> headers)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", headers.Select(SanitizeCell)));
        foreach (var row in rows)
            sb.AppendLine(string.Join("\t", mappingNames.Select(m => SanitizeCell(row.Row[m]?.ToString()))));
        return sb.ToString();
    }

    private static string SanitizeCell(string? value) => (value ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

    public ConditionNode? EffectiveFilter()
    {
        var parts = new[] { FixedFilter, UserFilter, _def?.Prop(PropKeys.Filter) is { } json ? Core.Common.Json.Deserialize<ConditionNode>(json) : null }.OfType<ConditionNode>().ToList();
        return parts.Count switch { 0 => null, 1 => parts[0], _ => ConditionNode.All([.. parts]) };
    }

    /// <summary>Fixed and designed filters (from the screen); the user's own filter is passed separately and needs the Filter right.</summary>
    private ConditionNode? DesignedFilter()
    {
        var parts = new[] { FixedFilter, _def?.Prop(PropKeys.Filter) is { } json ? Core.Common.Json.Deserialize<ConditionNode>(json) : null }.OfType<ConditionNode>().ToList();
        return parts.Count switch { 0 => null, 1 => parts[0], _ => ConditionNode.All([.. parts]) };
    }

    public void Reload() => Ui.Run(() =>
    {
        var q = new RecordQuery
        {
            Table = Table, Filter = DesignedFilter(), UserFilter = UserFilter, SearchText = string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text.Trim(),
            Sort = _sort.Count > 0 ? [.. _sort] : [new SortSpec { Path = SystemColumns.Id, Descending = true }],
            Limit = _pageSize, Offset = _page * _pageSize, OnlyArchived = _archived.IsChecked == true, IncludeArchived = _archived.IsChecked == true
        };
        var r = _s.Sys.Records.List(_s.User, q);
        _total = r.Total;
        if (_page > 0 && q.Offset >= _total)
        {
            _page = (int)(Math.Max(0, _total - 1) / _pageSize);
            q.Offset = _page * _pageSize;
            r = _s.Sys.Records.List(_s.User, q); _total = r.Total;
        }
        var display = _s.Sys.Context.Display;
        var files = _columns.Where(f => f.Type is FieldType.Image or FieldType.File).ToArray();
        var names = _s.Sys.Attachments.DisplayNames(_s.User, Table.Id,
            files.SelectMany(f => r.Rows.Select(row => Values.Text(row.GetValueOrDefault(f.Name)))));
        _prev.IsEnabled = _page > 0; _next.IsEnabled = (_page + 1L) * _pageSize < _total;
        _empty.Visibility = _total == 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = UiLanguage.T(this, UserFilter != null || q.SearchText != null ? "لا توجد نتائج مطابقة" : "لا توجد سجلات لعرضها");
        _grid.ItemsSource = Project(r.Rows, display, names);
        var from = _total == 0 ? 0 : _page * _pageSize + 1;
        _info.Text = $"{from}–{Math.Min(_total, (_page + 1) * _pageSize)} من {_total} سجل" + (UserFilter is not null ? " • مُصفّى" : "") + (_archived.IsChecked == true ? " • المؤرشفة" : "");
    }, "تحميل البيانات");

    public void Add()
    {
        var id = RecordFormWindow.Open(_s, Table, null, Form, Defaults, _host);
        if (id is not null) Reload();
    }

    public void EditSelected()
    {
        if (SelectedId is not { } id) return;
        RecordFormWindow.Open(_s, Table, id, Form, null, _host);
        Reload();
    }

    private void DeleteSelected()
    {
        var ids = SelectedIds;
        if (ids.Count == 0) return;
        var blocking = ids.Select(i => (i, _s.Sys.Records.AnalyzeDelete(Table, i))).Where(x => !x.Item2.CanDelete).ToList();
        if (blocking.Count > 0) { Ui.Error("لا يمكن حذف بعض السجلات:\n" + string.Join("\n", blocking.SelectMany(b => b.Item2.Blocking.Select(m => $"#{b.i}: {m}")).Take(15)), "حذف غير مسموح"); return; }
        if (!Ui.Confirm($"حذف {ids.Count} سجل نهائياً؟ (يمكن الرجوع إليها من النسخ الاحتياطية فقط)", "تأكيد الحذف", danger: true, yes: "حذف")) return;
        string? reason = null;
        if (_s.Sys.Context.Design.Settings.RequireDeleteReason) { reason = Ui.Prompt("سبب الحذف", "سبب الحذف:"); if (string.IsNullOrWhiteSpace(reason)) return; }
        foreach (var id in ids) _s.Sys.Records.Delete(_s.User, Table, id, reason, "جدول بيانات");
        Reload();
    }

    private void ArchiveSelected()
    {
        var ids = SelectedIds;
        if (ids.Count == 0) return;
        var archive = _archived.IsChecked != true;
        if (!Ui.Confirm(archive ? $"أرشفة {ids.Count} سجل؟ (تختفي من القوائم ويمكن استرجاعها)" : $"استرجاع {ids.Count} سجل من الأرشيف؟")) return;
        foreach (var id in ids) _s.Sys.Records.SetArchived(_s.User, Table, id, archive, "جدول بيانات");
        Reload();
    }

    private void BulkEdit()
    {
        var ids = SelectedIds;
        if (ids.Count == 0) { Ui.Info("حدد سجلاً واحداً أو أكثر أولاً."); return; }
        var editable = Table.OrderedFields.Where(f => f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula or FieldType.Image or FieldType.File or FieldType.Signature or FieldType.Secret)
            && _s.User.FieldAccessFor(Table.Id, f.Id) == FieldAccess.Edit).ToList();
        var dlg = new FormDialog($"تعديل جماعي ({ids.Count} سجل)", 520);
        var combo = dlg.Add("الحقل", new ComboBox { ItemsSource = editable, DisplayMemberPath = nameof(FieldDef.DisplayName) });
        var host = dlg.Add("القيمة الجديدة", new ContentControl());
        FieldEditor? editor = null;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is FieldDef f) { editor = new FieldEditor(_s, Table, f); host.Content = editor.Element; } };
        if (editable.Count > 0) combo.SelectedIndex = 0;
        dlg.Validate = () => editor is null ? "اختر حقلاً." : null;
        if (dlg.ShowDialog() != true || editor is null) return;
        var n = _s.Sys.Records.BulkUpdate(_s.User, Table, ids, editor.Field.Id, editor.CommitAndGet());
        Reload();
        Ui.Info($"تم تعديل {n} سجل.");
    }

    private void EditFilter()
    {
        var f = FilterDialog.Edit(_s, Table, UserFilter);
        if (f.Accepted) { UserFilter = f.Filter; _page = 0; Reload(); }
    }

    private void Export()
    {
        if (_s.Sys.Exporter is null) return;
        var path = Ui.SaveFile("Excel|*.xlsx|CSV (UTF-8)|*.csv|PDF|*.pdf", $"{Table.DisplayName}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx", "تصدير البيانات");
        if (path is null) return;
        var fmt = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var filter = DesignedFilter(); var search = string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text;
        _ = Export(path, fmt, filter, UserFilter, search, open: Ui.Confirm("تم تجهيز التصدير. هل تريد فتح الملف بعد الانتهاء؟", "تصدير", yes: "فتح", no: "لا"));
    }

    private async Task Export(string path, string fmt, ConditionNode? filter, ConditionNode? userFilter, string? search, bool open)
    {
        // the designed filter and the user's own filter travel separately so the engine checks the Filter right / hidden fields
        var done = await Ui.Busy(() => _s.Sys.Exporter!.ExportTable(_s.User, Table, fmt, path, filter, search, userFilter), "تصدير");
        if (done is not null && open) Ui.OpenWithShell(done);
    }

    private void Print()
    {
        if (_s.Sys.Exporter is null) return;
        var dir = System.IO.Path.Combine(_s.Sys.Context.Paths.Reports, "طباعة");
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"{Table.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
        _ = Export(path, "pdf", DesignedFilter(), UserFilter, string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text, open: true);
    }
}

/// <summary>Per-user SfDataGrid layout persisted via UserService preferences (never touched by theme switches).</summary>
internal sealed class GridColumnState
{
    public List<string> Order { get; set; } = [];
    public Dictionary<string, double> Widths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Hidden { get; set; } = [];
    public double RowHeight { get; set; }
}
