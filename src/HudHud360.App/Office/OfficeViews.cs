using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Syncfusion.UI.Xaml.Grid;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Documents;
using HudHud360.Engines.Records;
using HudHud360.Office.Documents;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;
using HudHud360.Security;

namespace HudHud360.App.Office;

/// <summary>Runtime page: the system's spreadsheets and documents (create, open, rename, delete, import XLSX/DOCX).</summary>
public sealed class OfficeFilesView : DockPanel
{
    private readonly SystemSession _s;
    private readonly DataGrid _grid = new() { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Single };
    private readonly bool _canEdit;
    private Row[] _catalog = [];
    private readonly TextBox _find = new() { MinWidth = 200, MaxWidth = 360 };
    private readonly TextBlock _count = Ui.Text("", 12, muted: true, wrap: true);

    private sealed record Row(OfficeFileInfo Info)
    {
        public string Icon => Info.Kind == OfficeKind.Sheet ? "📊 جدول" : "📝 مستند";
        public string Name => Info.Name;
        public string Modified => Info.ModifiedUtc == DateTime.MinValue ? "—" : Info.ModifiedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
        public string Size => Ui.Size(Info.Size);
    }

    public OfficeFilesView(SystemSession s)
    {
        _s = s;
        _canEdit = s.User.CanRunAction(UserSession.ActionKeys.OfficeEdit);
        DataGridTextColumn C(string h, string p, double w) => new() { Header = h, Binding = new Binding(p), Width = w > 0 ? w : new DataGridLength(1, DataGridLengthUnitType.Star) };
        _grid.Columns.Add(C("النوع", nameof(Row.Icon), 100));
        _grid.Columns.Add(C("الاسم", nameof(Row.Name), 0));
        _grid.Columns.Add(C("آخر تعديل", nameof(Row.Modified), 150));
        _grid.Columns.Add(C("الحجم", nameof(Row.Size), 90));
        _grid.MouseDoubleClick += (_, _) => Ui.Run(Open, "فتح");

        Button B(string t, Action a, string? tip = null, bool edit = true, string? style = null) { var b = Ui.Btn(t, a, style, tip); b.IsEnabled = !edit || _canEdit; return b; }
        var bar = Ui.Row(
            B("＋ جدول جديد", () => new SpreadsheetWindow(_s, null, "جدول جديد", new Workbook()) { Owner = Window.GetWindow(this) }.Show(), "جدول بيانات بصيغ ومعادلات", style: "Hh.PrimaryButton"),
            B("＋ مستند جديد", () => new DocumentWindow(_s, null, "مستند جديد", new DocModel()) { Owner = Window.GetWindow(this) }.Show(), "مستند نصي منسق"),
            B("فتح", Open, edit: false),
            B("⬆ استيراد XLSX/DOCX", () => _ = ImportAsync(), "إنشاء جدول أو مستند من ملف"),
            B("✎ إعادة تسمية", Rename),
            B("🗑 حذف", Delete),
            B("⟳", Reload, "تحديث", edit: false));
        bar.Margin = new Thickness(0, 0, 0, 6);
        var hint = Ui.Text("الجداول والمستندات تُحفظ داخل مجلد النظام وتُضمَّن في النسخ الاحتياطي والتصدير.", 12, muted: true, wrap: true);
        hint.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(hint, Dock.Top);
        Hint.SetText(_find, "🔍 بحث في المستندات والجداول");
        _find.TextChanged += (_, _) => ApplySearch();
        var filter = Ui.Row(_find, Ui.Btn("✕", _find.Clear, "Hh.GhostButton", "مسح البحث"), _count);
        DockPanel.SetDock(filter, Dock.Top);
        Children.Add(bar); Children.Add(filter); Children.Add(hint); Children.Add(_grid);
        Reload();
    }

    private void Reload()
    {
        _catalog = _s.Sys.Office.List(_s.User).Select(f => new Row(f)).ToArray();
        ApplySearch();
    }

    private void ApplySearch()
    {
        var key = Core.Localization.CaptionSearch.Key(_find.Text);
        var results = _catalog.Where(r => Core.Localization.CaptionSearch.Matches(r.Name, key)).ToArray();
        _grid.ItemsSource = results;
        _count.Text = results.Length == 0 ? "لا توجد نتائج" : $"{results.Length} من {_catalog.Length}";
    }
    private OfficeFileInfo? Selected => (_grid.SelectedItem as Row)?.Info;

    private void Open()
    {
        if (Selected is not { } f) return;
        Window w = f.Kind == OfficeKind.Sheet
            ? new SpreadsheetWindow(_s, f.Id, f.Name, _s.Sys.Office.OpenSheet(_s.User, f.Id))
            : new DocumentWindow(_s, f.Id, f.Name, _s.Sys.Office.OpenDocument(_s.User, f.Id));
        w.Owner = Window.GetWindow(this);
        w.Closed += (_, _) => Ui.Run(Reload, "تحديث");
        w.Show();
    }

    private async Task ImportAsync()
    {
        try { await ImportCoreAsync(); }
        catch (Exception ex) { ErrorHandler.Handle(ex, "استيراد ملف"); }
    }

    private async Task ImportCoreAsync()
    {
        var path = Ui.OpenFile("Excel / Word (*.xlsx;*.docx)|*.xlsx;*.docx");
        if (path is null) return;
        var name = global::System.IO.Path.GetFileNameWithoutExtension(path);
        var isSheet = path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);
        if (isSheet)
        {
            // preview with the compatibility report before anything is stored (a new file is created; nothing is overwritten)
            CompatibilityReport? report = null;
            var wb = await Ui.Busy(() => WorkbookIO.ImportXlsx(path, out report), "قراءة الملف");
            if (wb is null || report is null) return;
            var sheets = string.Join("، ", wb.Sheets.Select(x => $"{x.Name} ({x.UsedCells.Count():N0} خلية)"));
            if (!Ui.Confirm($"الأوراق: {sheets}\n\n{report.ToText()}\nسيُنشأ جدول جديد باسم «{name}».", "معاينة الاستيراد", yes: "استيراد")) return;
            var sid = await Ui.Busy(() => _s.Sys.Office.SaveSheet(_s.User, null, name, wb), "استيراد");
            if (sid is not null) Reload();
            return;
        }
        CompatibilityReport? docReport = null;
        var doc = await Ui.Busy(() => DocModel.ImportDocx(path, out docReport), "قراءة الملف");
        if (doc is null || docReport is null) return;
        var images = doc.Blocks.Count(b => b.Kind == BlockKind.Image);
        if (!Ui.Confirm($"الفقرات: {doc.AllParagraphs().Count():N0}   الجداول: {doc.Blocks.Count(b => b.Kind == BlockKind.Table):N0}   الصور: {images:N0}\n\n{docReport.ToText()}\nسيُنشأ مستند جديد باسم «{name}».", "معاينة الاستيراد", yes: "استيراد")) return;
        var id = await Ui.Busy(() => _s.Sys.Office.SaveDocument(_s.User, null, name, doc), "استيراد");
        if (id is not null) Reload();
    }

    private void Rename()
    {
        if (Selected is not { } f) return;
        var n = Ui.Prompt("إعادة تسمية", "الاسم الجديد:", f.Name);
        if (n is null) return;
        _s.Sys.Office.Rename(_s.User, f.Id, n); Reload();
    }

    private void Delete()
    {
        if (Selected is not { } f || !Ui.Confirm($"حذف «{f.Name}» نهائياً؟ (يمكن استرجاعه من نسخة احتياطية سابقة فقط)", danger: true, yes: "حذف")) return;
        _s.Sys.Office.Delete(_s.User, f.Id); Reload();
    }
}

/// <summary>Runtime page: runs the queries designed in Studio and shows/exports the result (or opens it as a spreadsheet).</summary>
public sealed class QueriesView : DockPanel
{
    private readonly SystemSession _s;
    private readonly ComboBox _pick = new() { Width = 260 };
    private readonly SfDataGrid _grid = QueryGrid.Create();
    private readonly TextBlock _info = Ui.Text("", 12, muted: true);
    private QueryResult? _last;
    private int _generation;

    public QueriesView(SystemSession s)
    {
        _s = s;
        QueryGrid.Attach(_grid, s, "querygrid.columns:queriesview");
        foreach (var q in s.Sys.Context.Design.Queries) _pick.Items.Add(new ComboBoxItem { Content = q.Name, Tag = q });
        _pick.SelectionChanged+=(_,_)=>{ _generation++; _last=null; _grid.ItemsSource=null; _grid.Columns.Clear(); _info.Text=""; };
        _pick.SelectedIndex = _pick.Items.Count > 0 ? 0 : -1;
        var bar = Ui.Row(_pick, Ui.Btn("▶ تشغيل", () => _ = RunAsync(), "Hh.PrimaryButton"), Ui.Btn("📊 فتح كجدول", OpenAsSheet, tooltip: "فتح النتيجة في محرر الجداول لإجراء حسابات"), Ui.Btn("⬇ XLSX", Export), _info);
        bar.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_pick.Items.Count == 0 ? Ui.Text("لا توجد استعلامات. صمّمها من الاستوديو ← الاستعلامات.", 13, muted: true) : _grid);
    }

    private QueryDef? Current => (_pick.SelectedItem as ComboBoxItem)?.Tag as QueryDef;

    private async Task RunAsync()
    {
      try {
        if (Current is not { } q) return;
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        var generation=++_generation; _last=null; _grid.ItemsSource=null; _info.Text="جارٍ التشغيل…";
        var result = await Ui.Busy(() => _s.Sys.Queries.Run(_s.User, q), "تشغيل الاستعلام");
        if(generation!=_generation || Current!=q) return;
        _last=result;
        if (_last is null) { _info.Text="تعذّر التشغيل"; return; }
        QueryGrid.Fill(_grid, _last);
        _info.Text = $"{_last.Rows.Count:N0} صف في {sw.ElapsedMilliseconds} م.ث" + (_last.Truncated ? " (تم الاقتطاع عند الحد الأقصى)" : "");
      } catch (Exception ex) { ErrorHandler.Handle(ex, "تشغيل الاستعلام"); }
    }

    internal static Workbook ToWorkbook(QueryResult r, string name)
    {
        var wb = new Workbook();
        var sh = wb.Sheets[0];
        wb.RenameSheet(sh, string.Concat(name.Where(ch => !"!'[]*?/\\:".Contains(ch))).Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 31)] : "النتيجة");
        for (var c = 0; c < r.Captions.Count; c++)
        {
            wb.SetNoRecalc(sh, new CellRef(0, c), "'" + r.Captions[c]);
            wb.SetStyle(sh, new CellRef(0, c), new CellStyle { Bold = true, Fill = "#DDEBF7" });
        }
        for (var i = 0; i < r.Rows.Count; i++)
            for (var c = 0; c < r.Rows[i].Length; c++)
                wb.SetNoRecalc(sh, new CellRef(i + 1, c), r.Rows[i][c] switch
                {
                    null => null,
                    double or long or int or decimal => Convert.ToDouble(r.Rows[i][c]).ToString("R", global::System.Globalization.CultureInfo.InvariantCulture),
                    var v => "'" + v // always text: never interpreted as a formula
                });
        wb.RecalculateAll();
        return wb;
    }

    private void OpenAsSheet()
    {
        if (_last is null || Current is not { } q) { Ui.Info("شغّل الاستعلام أولاً."); return; }
        _s.User.DemandAction(UserSession.ActionKeys.OfficeEdit,"تحرير الجداول");
        _s.Sys.Queries.DemandOutput(_s.User,q,true);
        new SpreadsheetWindow(_s, null, q.Name, ToWorkbook(_last, q.Name)) { Owner = Window.GetWindow(this) }.Show();
    }

    private void Export()
    {
        if (_last is null || Current is not { } q) { Ui.Info("شغّل الاستعلام أولاً."); return; }
        if (!_s.User.CanRunAction(UserSession.ActionKeys.Type(ActionType.ExportXlsx))) { Ui.Error("ليست لديك صلاحية التصدير."); return; }
        _s.Sys.Queries.DemandOutput(_s.User,q,true);
        var path = Ui.SaveFile("Excel (*.xlsx)|*.xlsx", q.Name + ".xlsx");
        if (path is null) return;
        var report = WorkbookIO.ExportXlsx(ToWorkbook(_last, q.Name), path);
        if (report.HasWarnings) Ui.Info(report.ToText(), "تقرير توافق التصدير");
        _s.Sys.Audit.Write(_s.User, "تصدير نتيجة استعلام", newValues: new { q.Name, rows = _last.Rows.Count }, source: "منشئ الاستعلامات");
        _info.Text = "تم التصدير";
    }
}

/// <summary>
/// One result row as a real bound object. Cells bind through the string indexer ("0", "1", …) — the same
/// proven pattern <c>RecordGrid</c> uses for dictionaries — instead of raw <c>object?[]</c> arrays whose
/// numeric indexer paths rendered headers but no values in DataGrid cells. <see cref="RowNumber"/> backs the
/// optional "#" column.
/// </summary>
internal sealed class QueryGridRow
{
    private readonly object?[] _values;
    public QueryGridRow(object?[] values, long rowNumber = 0) { _values = values; RowNumber = rowNumber; }
    public long RowNumber { get; }
    public IReadOnlyList<object?> Values => _values;
    public object? this[string key] =>
        int.TryParse(key, System.Globalization.NumberStyles.Integer, global::System.Globalization.CultureInfo.InvariantCulture, out var i) && (uint)i < (uint)_values.Length
            ? _values[i]
            : null;
}

/// <summary>Shows NULL distinctly ("∅") instead of an indistinguishable empty cell; other values pass through.</summary>
internal sealed class NullDisplayConverter : IValueConverter
{
    public static readonly NullDisplayConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is null or DBNull ? "∅" : value is DateTime dt ? dt.ToString("yyyy-MM-dd HH:mm", culture) : value;
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is string s && s == "∅" ? null! : value;
}

/// <summary>
/// Read-only query results grid, served by SfDataGrid since the QueryGrid expansion:
/// typed projection of <see cref="QueryResult"/> (numeric/date/bool columns sort correctly),
/// in-memory sorting over the loaded result, column drag/resize/chooser, TSV copy, and
/// per-user layout persistence via the shared SfGridLayout layer (see Runtime/SfGridLayout.cs).
/// No editing/deleting is exposed — query results are engine outputs, not records.
///
/// The native <see cref="Fill(DataGrid, QueryResult, long, bool)"/> overload remains only for
/// QueryResultsPane, whose buffered single-table edit mode is built on DataGrid editing;
/// retire it when that pane's edit mode is redesigned.
/// </summary>
internal static class QueryGrid
{
    public static SfDataGrid Create() => new()
    {
        AutoGenerateColumns = false,
        AllowEditing = false,
        AllowFiltering = false,
        AllowSorting = true,
        ShowSortNumbers = true,
        AllowDraggingColumns = true,
        AllowResizingColumns = true,
        SelectionMode = GridSelectionMode.Extended,
        ShowRowHeader = false
    };

    /// <summary>Legacy native fill for the editable QueryResultsPane only (see class remarks).</summary>
    public static void Fill(DataGrid g, QueryResult r, long firstRowNumber = 1, bool rowNumbers = false)
    {
        g.Columns.Clear();
        if (rowNumbers)
            g.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Binding("RowNumber"), Width = 52, MinWidth = 40, CanUserSort = false, IsReadOnly = true });
        for (var i = 0; i < r.Captions.Count; i++)
            g.Columns.Add(new DataGridTextColumn
            {
                Header = r.Captions[i],
                Binding = new Binding($"[{i}]") { Converter = NullDisplayConverter.Instance },
                Width = DataGridLength.Auto,
                MinWidth = 80,
                // Sorting is applied by re-running the query (visual mode) or by the host pane (SQL mode).
                // Letting the grid sort POCO rows would compare mixed types unpredictably.
                CanUserSort = false
            });
        var rows = new List<QueryGridRow>(r.Rows.Count);
        for (var i = 0; i < r.Rows.Count; i++)
            rows.Add(new QueryGridRow(r.Rows[i], firstRowNumber + i));
        g.ItemsSource = rows;
    }

    /// <summary>
    /// Projects a query result to a typed DataTable and rebuilds the SfDataGrid columns.
    /// Sorting is in-memory over this loaded result (complete up to the engine's row limit,
    /// which hosts already surface via Truncated); each Fill starts from the engine's order.
    /// </summary>
    public static void Fill(SfDataGrid g, QueryResult r, long firstRowNumber = 1, bool rowNumbers = false)
    {
        g.SortColumnDescriptions.Clear();
        var types = InferTypes(r);
        var dt = new DataTable();
        if (rowNumbers) dt.Columns.Add("__rownum", typeof(long));
        for (var i = 0; i < types.Length; i++) dt.Columns.Add("__c" + i, types[i]);
        for (var i = 0; i < r.Rows.Count; i++)
        {
            var dr = dt.NewRow();
            if (rowNumbers) dr["__rownum"] = firstRowNumber + i;
            var src = r.Rows[i];
            for (var c = 0; c < types.Length; c++)
                dr["__c" + c] = ConvertValue(c < src.Length ? src[c] : null, types[c]);
            dt.Rows.Add(dr);
        }
        g.Columns.Clear();
        if (rowNumbers)
            g.Columns.Add(new GridNumericColumn { MappingName = "__rownum", HeaderText = "#", Width = 52, MinimumWidth = 40, NumberDecimalDigits = 0, AllowSorting = false, AllowEditing = false, AllowDragging = false });
        for (var i = 0; i < types.Length; i++)
        {
            var t = types[i];
            GridColumn col = t == typeof(double) ? new GridNumericColumn()
                : t == typeof(long) ? new GridNumericColumn { NumberDecimalDigits = 0 }
                : t == typeof(DateTime) ? new GridDateTimeColumn()
                : t == typeof(bool) ? new GridCheckBoxColumn()
                : new GridTextColumn();
            col.MappingName = "__c" + i;
            col.HeaderText = i < r.Captions.Count ? r.Captions[i] : (i < r.Columns.Count ? r.Columns[i] : "__c" + i);
            col.Width = 180;
            col.MinimumWidth = 80;
            col.MaximumWidth = 600;
            col.AllowEditing = false;
            col.AllowFiltering = false;
            col.AllowGrouping = false;
            if (col is GridNumericColumn numeric) numeric.CellStyleSelector = HudHud360.App.Runtime.SfNegativeNumberSelector.Instance;
            g.Columns.Add(col);
        }
        g.FrozenColumnCount = rowNumbers ? 1 : 0;
        g.ItemsSource = dt;
        ApplyBoundLayout(g);
    }

    private enum ColumnKind { None, Bool, Date, Integral, Real, Text }

    private static Type[] InferTypes(QueryResult r)
    {
        var types = new Type[r.Captions.Count];
        for (var c = 0; c < types.Length; c++)
        {
            var kind = ColumnKind.None;
            foreach (var row in r.Rows)
            {
                if (c >= row.Length) continue;
                var v = row[c];
                if (v is null or DBNull) continue;
                var k = v switch
                {
                    bool => ColumnKind.Bool,
                    DateTime => ColumnKind.Date,
                    byte or sbyte or short or ushort or int or uint or long or ulong => ColumnKind.Integral,
                    float or double or decimal => ColumnKind.Real,
                    _ => ColumnKind.Text
                };
                if (kind == ColumnKind.None) kind = k;
                else if (kind != k)
                {
                    // Integral+Real promote to double; every other mix falls back to text.
                    if (kind is ColumnKind.Integral or ColumnKind.Real && k is ColumnKind.Integral or ColumnKind.Real) kind = ColumnKind.Real;
                    else { kind = ColumnKind.Text; break; }
                }
                if (kind == ColumnKind.Text) break;
            }
            types[c] = kind switch
            {
                ColumnKind.Bool => typeof(bool),
                ColumnKind.Date => typeof(DateTime),
                ColumnKind.Integral => typeof(long),
                ColumnKind.Real => typeof(double),
                _ => typeof(string)
            };
        }
        return types;
    }

    private static object ConvertValue(object? v, Type target)
    {
        if (v is null or DBNull) return target == typeof(string) ? "∅" : DBNull.Value;
        try
        {
            if (target == typeof(string))
                return v is DateTime dt ? dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "∅";
            if (target == typeof(long)) return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            if (target == typeof(double)) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (target == typeof(DateTime)) return v is DateTime d0 ? d0 : DateTime.Parse(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "", CultureInfo.InvariantCulture);
            if (target == typeof(bool)) return Convert.ToBoolean(v, CultureInfo.InvariantCulture);
        }
        catch (Exception) { return target == typeof(string) ? "∅" : DBNull.Value; }
        return DBNull.Value;
    }

    // ---- Shared layout persistence (SfGridLayout layer) ----

    private sealed class LayoutBinding
    {
        public required SystemSession Session { get; init; }
        public required string Key { get; init; }
    }

    private static readonly ConditionalWeakTable<SfDataGrid, LayoutBinding> Bindings = new();

    /// <summary>
    /// Binds layout persistence (resize/drag/unload) and, unless <paramref name="copyEnabled"/> is false,
    /// Ctrl+C copy + the column chooser to this grid under a per-surface preference key.
    /// </summary>
    public static void Attach(SfDataGrid grid, SystemSession session, string key, bool copyEnabled = true)
    {
        var binding = new LayoutBinding { Session = session, Key = key };
        if (Bindings.TryGetValue(grid, out _)) Bindings.Remove(grid);
        Bindings.Add(grid, binding);
        grid.ResizingColumns += (_, e) =>
        {
            if (e.Reason == ColumnResizingReason.Resized) SaveLayout(grid, binding);
        };
        grid.QueryColumnDragging += (_, e) =>
        {
            if (e.Reason != QueryColumnDraggingReason.Dropping || e.Cancel) return;
            grid.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => SaveLayout(grid, binding)));
        };
        grid.Unloaded += (_, _) => SaveLayout(grid, binding);
        if (copyEnabled)
        {
            grid.KeyDown += (_, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { HudHud360.App.Runtime.SfGridCopy.Copy(grid); e.Handled = true; }
            };
            var menu = new ContextMenu { FlowDirection = session.Sys.Context.Display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            menu.Opening += (_, _) => menu.FlowDirection = grid.FlowDirection;
            var copy = new MenuItem { Header = "⧉ نسخ التحديد" };
            copy.Click += (_, _) => HudHud360.App.Runtime.SfGridCopy.Copy(grid);
            menu.Items.Add(copy);
            var choose = new MenuItem { Header = "▦ اختيار الأعمدة" };
            choose.Click += (_, _) => HudHud360.App.Runtime.SfGridColumns.ShowChooser(grid, () => SaveLayout(grid, binding), "__rownum");
            menu.Items.Add(choose);
            grid.ContextMenu = menu;
        }
        ApplyBoundLayout(grid);
    }

    private static void SaveLayout(SfDataGrid grid, LayoutBinding binding)
        => HudHud360.App.Runtime.SfGridLayoutStore.Save(binding.Session.Sys.Users, binding.Session.User, binding.Key, HudHud360.App.Runtime.SfGridLayout.Capture(grid));

    private static void ApplyBoundLayout(SfDataGrid grid)
    {
        if (!Bindings.TryGetValue(grid, out var binding)) return;
        if (HudHud360.App.Runtime.SfGridLayoutStore.Load(binding.Session.Sys.Users, binding.Session.User, binding.Key) is { } state)
            HudHud360.App.Runtime.SfGridLayout.Apply(grid, state, "__rownum");
    }
}
