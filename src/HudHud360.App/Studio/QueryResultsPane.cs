using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.App.Office;
using HudHud360.Core.Common;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using HudHud360.Office.Sheets;

namespace HudHud360.App.Studio;

/// <summary>Persistable per-tab grid view state (hidden column indexes + widths), saved by the host per system.</summary>
public sealed record ColumnViewState(List<int> HiddenIndexes, List<double> Widths);

/// <summary>
/// Results pane of the query studio: server-paged visual results, fully-loaded SQL results with client paging,
/// find/sort, copy, CSV/XLSX/JSON export, a printable report, column show/hide with persisted view state, and a
/// guarded single-table edit mode (buffered changes, engine-validated save, confirm-before-delete, undo-unsaved
/// by reload — never silent data loss, never edits on tables without a primary key).
/// </summary>
public sealed class QueryResultsPane : DockPanel
{
    private readonly SystemSession _s;
    // Intentionally the native editable grid (not the read-only QueryGrid): this pane's buffered
    // single-table edit mode (EditRow, CellEditEnding, undo-by-reload) is built on DataGrid editing.
    // Read-only query surfaces use QueryGrid (native DataGrid) instead.
    private readonly DataGrid _grid = new() { IsReadOnly = true, AutoGenerateColumns = false, EnableRowVirtualization = true, EnableColumnVirtualization = true };
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private readonly TextBlock _pageInfo = Ui.Text("", 12.5, bold: true);
    private readonly Button _prev = Ui.Btn("⏮ السابقة", () => { });
    private readonly Button _next = Ui.Btn("⏭ التالية", () => { });
    private readonly ComboBox _pageSizeBox = new() { Width = 74, ToolTip = "عدد الصفوف في الصفحة" };
    private readonly TextBox _findBox = new() { Width = 190 };
    private readonly Button _editToggle = Ui.Btn("✎ تحرير الجدول", () => { });
    private readonly Button _addRow = Ui.Btn("＋ سجل جديد", () => { });
    private readonly Button _deleteRows = Ui.Btn("🗑 حذف المحدد", () => { });
    private readonly Button _saveEdits = Ui.Btn("💾 حفظ التعديلات", () => { }, "Hh.PrimaryButton");
    private readonly Button _discardEdits = Ui.Btn("↩ تراجع عن غير المحفوظ", () => { });
    private readonly WrapPanel _editBar;
    private readonly Popup _columnsPopup = new() { StaysOpen = false };
    private readonly Dictionary<DataGridColumn, int> _columnTags = [];
    private bool _busy;

    // server-paged (visual) state
    private QueryResult? _serverResult;
    private int _serverOffset;
    private bool _serverHasNext;
    // client-loaded (SQL) state
    private bool _clientMode;
    private List<string> _clientCaptions = [];
    private List<object?[]> _clientAll = [];
    private int _clientOffset;
    // shared view state
    private string? _findTerm;
    private int _sortColumn = -1;
    private bool _sortDesc;
    private bool _pageSortFallback;
    // table edit state
    private sealed class EditRow
    {
        public long? Id;
        public Dictionary<string, object?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, object?> Original { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public object? this[string key]
        {
            get => Values.TryGetValue(key, out var v) ? v : null;
            set => Values[key] = value;
        }
    }
    private TableDef? _editTable;
    private List<FieldDef> _editFields = [];
    private bool _editContextHasPk;
    private bool _editMode;
    private List<EditRow> _editRows = [];
    private readonly List<long> _pendingDeletes = [];
    private int _editOffset;
    private long _editTotal;

    /// <summary>Raised when paging in server mode (offset, page size).</summary>
    public event Action<int, int>? PageRequested;
    /// <summary>Raised on header sort in server visual mode (data column index, descending). Host re-runs with QuerySort.</summary>
    public event Action<int, bool>? SortRequested;
    public event Action<string>? Log;
    /// <summary>Raised when column visibility/widths change (host persists view state).</summary>
    public event Action? ColumnsChanged;
    /// <summary>Optional permission guard for exports/printing; throw HudHudException to block with its message.</summary>
    public Func<bool>? ExportGuard { get; set; }
    public string DumpName { get; set; } = "نتيجة-استعلام";
    public string? ReportNote { get; set; }

    public bool IsEditMode => _editMode;
    public bool HasUnsavedEdits => IsDirty();
    public bool IsClientMode => _clientMode;

    /// <summary>Enters/leaves table edit mode programmatically (same guards as the toolbar toggle).</summary>
    public void RequestEditMode(bool on)
    {
        if (on == _editMode) return;
        if (_editTable is null) return;
        ToggleEditMode();
    }
    public QueryResult? CurrentResult => _editMode ? null : _clientMode ? ClientSliceResult() : _serverResult;
    public int PageSize => _pageSizeBox.SelectedItem is ComboBoxItem { Tag: int n } ? n : 100;

    public QueryResultsPane(SystemSession s)
    {
        _s = s;
        Hint.SetText(_findBox, "بحث في النتائج… (Enter)");
        _findBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyFind(); };
        foreach (var n in new[] { 50, 100, 250, 1000 })
            _pageSizeBox.Items.Add(new ComboBoxItem { Content = n.ToString(CultureInfo.InvariantCulture), Tag = n, IsSelected = n == 100 });
        _pageSizeBox.SelectionChanged += (_, _) =>
        {
            if (_busy) return;
            if (_editMode) { _editOffset = 0; _ = LoadEditPageAsync(0); }
            else if (_clientMode) { _clientOffset = 0; RefillClient(); }
            else if (_serverResult is not null) PageRequested?.Invoke(0, PageSize);
        };

        _prev.Click += (_, _) => GoPrev();
        _next.Click += (_, _) => GoNext();
        _editToggle.Click += (_, _) => ToggleEditMode();
        _addRow.Click += (_, _) => AddEditRow();
        _deleteRows.Click += (_, _) => DeleteSelectedEditRows();
        _saveEdits.Click += (_, _) => _ = SaveEditsAsync();
        _discardEdits.Click += (_, _) => DiscardEdits();

        var bar = Ui.Row(
            _prev, _next, _pageInfo,
            Ui.Text("صفوف/صفحة:", 12.5), _pageSizeBox,
            _findBox, Ui.Btn("🔍 بحث", ApplyFind), Ui.Btn("✕ مسح", () => { _findBox.Clear(); ApplyFind(); }),
            _editToggle,
            Ui.Btn("⛶ الأعمدة", ShowColumnsPopup),
            Ui.Btn("⧉ نسخ المحدد", CopySelected),
            Ui.Btn("⧉ نسخ الكل", CopyAll),
            Ui.Btn("⬇ CSV", () => Export("csv")),
            Ui.Btn("⬇ XLSX", () => Export("xlsx")),
            Ui.Btn("⬇ JSON", () => Export("json")),
            Ui.Btn("🖨 تقرير", PrintReport));
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);

        _editBar = Ui.Row(_addRow, _deleteRows, _saveEdits, _discardEdits,
            Ui.Text("وضع التحرير: تعديلاتك تبقى في الذاكرة حتى «حفظ التعديلات» — التراجع يعيد التحميل من القاعدة دون فقدان أي تعديل محفوظ.", 12, muted: true));
        _editBar.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_editBar, Dock.Top);
        Children.Add(_editBar);

        var statusBar = Ui.Row(_status);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        Children.Add(statusBar);

        _grid.PreviewMouseLeftButtonDown += OnHeaderMouseDown;
        _grid.SelectionChanged += (_, _) => RefreshEditButtons();
        _grid.CellEditEnding += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => RefreshEditButtons());
        Children.Add(_grid);
        RefreshPagingUi();
        RefreshEditButtons();
    }

    public int Offset => _editMode ? _editOffset : _clientMode ? _clientOffset : _serverOffset;

    public void SetStatus(string text) => _status.Text = text;
    public void WriteLog(string message) => Log?.Invoke(message);

    public void FocusFind(string? term = null)
    {
        if (term is not null) _findBox.Text = term;
        ApplyFind();
        _findBox.Focus();
        _findBox.SelectAll();
    }

    // ------------------------------------------------------------------ result display

    /// <summary>Shows one server page (visual query). Returns false when unsaved edits block navigation.</summary>
    public bool ShowServerResult(QueryResult r, int offset, bool hasNext)
    {
        if (_editMode && IsDirty())
        {
            Ui.Error("لديك تعديلات غير محفوظة في وضع التحرير. احفظها أو تراجع عنها قبل تشغيل استعلام آخر حتى لا تضيع.");
            return false;
        }
        ExitEditModeCore();
        _clientMode = false;
        _serverResult = r;
        _serverOffset = offset;
        _serverHasNext = hasNext;
        _sortColumn = -1; _sortDesc = false; _pageSortFallback = false;
        RefillServer();
        return true;
    }

    /// <summary>Loads a complete SQL result set and pages over it locally.</summary>
    public bool ShowClientResult(QueryResult r)
    {
        if (_editMode && IsDirty())
        {
            Ui.Error("لديك تعديلات غير محفوظة في وضع التحرير. احفظها أو تراجع عنها قبل تشغيل استعلام آخر حتى لا تضيع.");
            return false;
        }
        ExitEditModeCore();
        _clientMode = true;
        _clientCaptions = r.Captions;
        _clientAll = r.Rows;
        _clientOffset = 0;
        _sortColumn = -1; _sortDesc = false;
        RefillClient();
        return true;
    }

    public void Clear()
    {
        _serverResult = null; _clientAll = []; _clientCaptions = [];
        _findTerm = null; _findBox.Clear();
        ExitEditModeCore();
        _grid.ItemsSource = null; _grid.Columns.Clear();
        _status.Text = ""; _pageInfo.Text = "";
        RefreshPagingUi();
    }

    private IEnumerable<object?[]> FilteredServerRows() =>
        _findTerm is null ? _serverResult!.Rows : _serverResult!.Rows.Where(r => RowMatches(r, _findTerm));

    private void RefillServer()
    {
        if (_serverResult is null) return;
        var rows = FilteredServerRows().ToList();
        var view = new QueryResult(_serverResult.Columns, _serverResult.Captions, rows, _serverResult.Sql, _serverResult.Truncated);
        QueryGrid.FillEditable(_grid, view, _serverOffset + 1, rowNumbers: true);
        TagColumns(_grid, 1);
        ApplySortArrows();
        _pageInfo.Text = $"صفحة {1 + _serverOffset / Math.Max(1, PageSize)} · {rows.Count:N0} صف" +
            (_findTerm is not null ? $" (مطابقة للبحث في الصفحة الحالية)" : "") +
            (_serverResult.Truncated ? " · توجد صفحات تالية" : "");
        RefreshPagingUi();
    }

    private List<object?[]> FilteredClientRows() =>
        _findTerm is null ? _clientAll : _clientAll.Where(r => RowMatches(r, _findTerm)).ToList();

    private QueryResult ClientSliceResult()
    {
        var all = FilteredClientRows();
        var slice = all.Skip(_clientOffset).Take(PageSize).ToList();
        return new QueryResult(_clientCaptions, _clientCaptions, slice, "", _clientOffset + slice.Count < all.Count);
    }

    private void RefillClient()
    {
        var all = FilteredClientRows();
        if (_clientOffset > 0 && _clientOffset >= all.Count && all.Count > 0) _clientOffset = Math.Max(0, (all.Count - 1) / PageSize * PageSize);
        var view = ClientSliceResult();
        QueryGrid.FillEditable(_grid, view, _clientOffset + 1, rowNumbers: true);
        TagColumns(_grid, 1);
        ApplySortArrows();
        var pages = Math.Max(1, (all.Count + PageSize - 1) / PageSize);
        _pageInfo.Text = $"صفحة {1 + _clientOffset / Math.Max(1, PageSize)} من {pages} · {all.Count:N0} صف محمّل" +
            (_findTerm is not null ? " (مطابقة للبحث)" : "");
        RefreshPagingUi();
    }

    private void TagColumns(DataGrid grid, int offset)
    {
        _columnTags.Clear();
        for (var i = 0; i < grid.Columns.Count; i++) _columnTags[grid.Columns[i]] = i - offset;
    }

    private void ApplySortArrows()
    {
        if (_sortColumn < 0) return;
        var colIndex = _editMode ? _sortColumn : _sortColumn + 1;
        if (colIndex < 0 || colIndex >= _grid.Columns.Count) return;
        var col = _grid.Columns[colIndex];
        if (col.Header is string h && !h.EndsWith("▲") && !h.EndsWith("▼"))
            col.Header = h + (_sortDesc ? " ▼" : " ▲");
    }

    private void GoPrev()
    {
        if (_busy) return;
        if (_editMode)
        {
            if (!ConfirmDiscardIfDirty()) return;
            _ = LoadEditPageAsync(Math.Max(0, _editOffset - PageSize));
        }
        else if (_clientMode) { _clientOffset = Math.Max(0, _clientOffset - PageSize); RefillClient(); }
        else if (_serverOffset > 0) PageRequested?.Invoke(Math.Max(0, _serverOffset - PageSize), PageSize);
    }

    private void GoNext()
    {
        if (_busy) return;
        if (_editMode)
        {
            if (!ConfirmDiscardIfDirty()) return;
            _ = LoadEditPageAsync(_editOffset + PageSize);
        }
        else if (_clientMode)
        {
            var total = FilteredClientRows().Count;
            if (_clientOffset + PageSize < total) { _clientOffset += PageSize; RefillClient(); }
        }
        else if (_serverHasNext) PageRequested?.Invoke(_serverOffset + PageSize, PageSize);
    }

    private void RefreshPagingUi()
    {
        if (_editMode)
        {
            _prev.IsEnabled = !_busy && _editOffset > 0;
            _next.IsEnabled = !_busy && _editOffset + PageSize < _editTotal;
            _pageInfo.Text = _editTable is null ? "" : $"سجلات {_editOffset + 1}–{Math.Min(_editOffset + PageSize, _editTotal)} من {_editTotal:N0}";
            return;
        }
        if (_clientMode)
        {
            var total = FilteredClientRows().Count;
            _prev.IsEnabled = !_busy && _clientOffset > 0;
            _next.IsEnabled = !_busy && _clientOffset + PageSize < total;
            return;
        }
        _prev.IsEnabled = !_busy && _serverResult is not null && _serverOffset > 0;
        _next.IsEnabled = !_busy && _serverHasNext;
    }

    // ------------------------------------------------------------------ find & sort

    private void ApplyFind()
    {
        _findTerm = string.IsNullOrWhiteSpace(_findBox.Text) ? null : _findBox.Text.Trim();
        if (_editMode) RefillEditGrid();
        else if (_clientMode) { _clientOffset = 0; RefillClient(); }
        else if (_serverResult is not null) RefillServer();
        if (_findTerm is not null)
            SetStatus(_clientMode ? $"بحث «{_findTerm}» في كل النتائج المحمّلة ({FilteredClientRows().Count:N0} مطابقة)." : "بحث مطبّق.");
    }

    private static bool RowMatches(object?[] row, string term)
    {
        foreach (var v in row)
            if (ResultExport.FormatCell(v).Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null && d is not DataGridColumnHeader) d = VisualTreeHelper.GetParent(d);
        if (d is not DataGridColumnHeader hdr || hdr.Column is null || !_columnTags.TryGetValue(hdr.Column, out var colIndex) || colIndex < 0) return;
        e.Handled = true;
        if (_editMode)
        {
            SetStatus("الفرز معطّل أثناء التحرير حتى لا تختلط الصفوف المعدّلة. احفظ أو تراجع ثم رتّب.");
            return;
        }
        if (colIndex == _sortColumn) _sortDesc = !_sortDesc;
        else { _sortColumn = colIndex; _sortDesc = false; }
        if (_clientMode)
        {
            var cmp = RowComparer(colIndex, _sortDesc);
            _clientAll = _clientAll.OrderBy(r => r, cmp).ToList();
            RefillClient();
        }
        else if (SortRequested is not null && !_pageSortFallback)
        {
            SortRequested(colIndex, _sortDesc);
        }
        else if (_serverResult is not null)
        {
            _pageSortFallback = true;
            var rows = FilteredServerRows().OrderBy(r => r, RowComparer(colIndex, _sortDesc)).ToList();
            var view = new QueryResult(_serverResult.Columns, _serverResult.Captions, rows, _serverResult.Sql, _serverResult.Truncated);
            QueryGrid.FillEditable(_grid, view, _serverOffset + 1, rowNumbers: true);
            TagColumns(_grid, 1);
            ApplySortArrows();
            SetStatus("فُرزت الصفحة الحالية فقط (تعذّر إعادة التشغيل مرتباً).");
        }
    }

    private static IComparer<object?[]> RowComparer(int col, bool desc) => Comparer<object?[]>.Create((a, b) =>
    {
        var x = col < a.Length ? a[col] : null;
        var y = col < b.Length ? b[col] : null;
        var c = CompareValues(x, y);
        return desc ? -c : c;
    });

    private static int CompareValues(object? x, object? y)
    {
        if (x is null && y is null) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (IsNum(x) && IsNum(y)) return Convert.ToDecimal(x, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(y, CultureInfo.InvariantCulture));
        if (x is DateTime dx && y is DateTime dy) return dx.CompareTo(dy);
        return string.Compare(ResultExport.FormatCell(x), ResultExport.FormatCell(y), StringComparison.CurrentCultureIgnoreCase);
    }

    private static bool IsNum(object v) => v is byte or short or int or long or float or double or decimal;

    // ------------------------------------------------------------------ copy & export & report

    private bool GuardExport()
    {
        try { return ExportGuard?.Invoke() ?? true; }
        catch (Exception ex) { Ui.Error(ex.Message); return false; }
    }

    private QueryResult? ExportSource()
    {
        if (_editMode) { Ui.Info("احفظ تعديلات التحرير أو تراجع عنها قبل التصدير، حتى لا تصدّر بيانات مؤقتة غير محفوظة."); return null; }
        if (_clientMode) return new QueryResult(_clientCaptions, _clientCaptions, FilteredClientRows(), "", false);
        return _serverResult;
    }

    private void Export(string format)
    {
        var r = ExportSource();
        if (r is null) { if (!_editMode) Ui.Info("لا توجد نتائج بعد. شغّل الاستعلام أولاً."); return; }
        if (!GuardExport()) return;
        try
        {
            switch (format)
            {
                case "csv":
                {
                    var path = Ui.SaveFile("CSV (*.csv)|*.csv", DumpName + ".csv");
                    if (path is null) return;
                    File.WriteAllText(path, ResultExport.ToCsv(r), new UTF8Encoding(false));
                    FinishExport(path, r);
                    break;
                }
                case "json":
                {
                    var path = Ui.SaveFile("JSON (*.json)|*.json", DumpName + ".json");
                    if (path is null) return;
                    File.WriteAllText(path, ResultExport.ToJson(r), new UTF8Encoding(false));
                    FinishExport(path, r);
                    break;
                }
                case "xlsx":
                {
                    var path = Ui.SaveFile("Excel (*.xlsx)|*.xlsx", DumpName + ".xlsx");
                    if (path is null) return;
                    var report = WorkbookIO.ExportXlsx(QueriesView.ToWorkbook(r, DumpName), path);
                    if (report.HasWarnings) Ui.Info(report.ToText(), "تقرير توافق التصدير");
                    FinishExport(path, r);
                    break;
                }
            }
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "تصدير النتائج"); }
    }

    private void FinishExport(string path, QueryResult r)
    {
        _s.Sys.Audit.Write(_s.User, "تصدير نتيجة استعلام", newValues: new { DumpName, rows = r.Rows.Count }, source: "استوديو الاستعلامات");
        SetStatus($"تم التصدير ({r.Rows.Count:N0} صف{(_clientMode ? "" : "، من الصفحة الحالية")}): {path}");
        WriteLog($"تصدير {r.Rows.Count:N0} صف إلى {Path.GetFileName(path)}");
    }

    private void CopySelected()
    {
        try
        {
            var lines = new List<string>();
            if (_editMode)
            {
                foreach (var item in _grid.SelectedItems)
                    if (item is EditRow row) lines.Add(string.Join("\t", _editFields.Select(f => ResultExport.FormatCell(row[f.Name]))));
            }
            else
            {
                foreach (var item in _grid.SelectedItems)
                    if (item is QueryGridRow row) lines.Add(string.Join("\t", row.Values.Select(ResultExport.FormatCell)));
            }
            if (lines.Count == 0) { Ui.Info("حدّد صفاً واحداً على الأقل أولاً."); return; }
            Clipboard.SetText(string.Join("\r\n", lines));
            SetStatus($"نُسخ {lines.Count:N0} صف إلى الحافظة.");
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "نسخ النتائج"); }
    }

    private void CopyAll()
    {
        var r = ExportSource();
        if (r is null) return;
        var sb = new StringBuilder();
        sb.Append(string.Join("\t", r.Captions.Select(ResultExport.FormatCell)));
        foreach (var row in r.Rows) { sb.Append("\r\n"); sb.Append(string.Join("\t", row.Select(ResultExport.FormatCell))); }
        Clipboard.SetText(sb.ToString());
        SetStatus($"نُسخت كل النتائج ({r.Rows.Count:N0} صف) مع العناوين." + (_clientMode ? "" : " (الصفحة الحالية)"));
    }

    private void PrintReport()
    {
        if (_editMode) { Ui.Info("احفظ تعديلات التحرير أو تراجع عنها قبل إنشاء التقرير."); return; }
        QueryResult? r;
        var note = ReportNote;
        if (_clientMode)
        {
            var all = FilteredClientRows();
            var take = all.Take(500).ToList();
            r = new QueryResult(_clientCaptions, _clientCaptions, take, "", all.Count > 500);
            if (all.Count > 500) note = (note is null ? "" : note + " — ") + $"ملخص أول 500 من {all.Count} صف محمّل.";
        }
        else r = _serverResult;
        if (r is null || r.Captions.Count == 0) { Ui.Info("شغّل الاستعلام أولاً ثم أنشئ التقرير."); return; }
        if (!GuardExport()) return;
        try
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() != true) return;
            var doc = BuildReportDocument(r, note);
            dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, DumpName);
            _s.Sys.Audit.Write(_s.User, "طباعة تقرير استعلام", newValues: new { DumpName, rows = r.Rows.Count }, source: "استوديو الاستعلامات");
            WriteLog($"طُبع تقرير «{DumpName}» ({r.Rows.Count:N0} صف)");
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "طباعة التقرير"); }
    }

    private FlowDocument BuildReportDocument(QueryResult r, string? note)
    {
        var doc = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            PagePadding = new Thickness(36),
            FontFamily = new FontFamily(Ui.InterfaceFont().ToString())
        };
        var head = new Paragraph();
        if (Ui.AppIcon is { } icon)
            head.Inlines.Add(new InlineUIContainer(new Image { Source = icon, Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 0) }));
        head.Inlines.Add(new Run(DumpName) { FontSize = 19, FontWeight = FontWeights.Bold });
        doc.Blocks.Add(head);
        var meta = $"تاريخ الإصدار: {DateTime.Now:yyyy-MM-dd HH:mm} · عدد الصفوف: {r.Rows.Count:N0}" + (note is { Length: > 0 } ? $" · {note}" : "");
        doc.Blocks.Add(new Paragraph(new Run(meta)) { FontSize = 12.5 });
        var table = new Table();
        foreach (var _ in r.Captions) table.Columns.Add(new TableColumn());
        var headerRow = new TableRow();
        foreach (var cap in r.Captions)
        {
            var cell = new TableCell(new Paragraph(new Run(cap) { FontWeight = FontWeights.Bold, FontSize = 12.5 }));
            cell.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x3B, 0x82, 0xF6));
            headerRow.Cells.Add(cell);
        }
        table.RowGroups.Add(new TableRowGroup { Rows = { headerRow } });
        var totals = new double?[r.Captions.Count];
        var numericOk = new bool[r.Captions.Count];
        Array.Fill(numericOk, true);
        foreach (var row in r.Rows)
        {
            var tr = new TableRow();
            for (var i = 0; i < r.Captions.Count; i++)
            {
                var v = i < row.Length ? row[i] : null;
                tr.Cells.Add(new TableCell(new Paragraph(new Run(ResultExport.FormatCell(v))) { FontSize = 12.5 }));
                if (v is not null)
                {
                    if (double.TryParse(ResultExport.FormatCell(v), NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) totals[i] = (totals[i] ?? 0) + d;
                    else numericOk[i] = false;
                }
            }
            table.RowGroups[0].Rows.Add(tr);
        }
        if (totals.Any(t => t is not null) && r.Rows.Count > 0)
        {
            var tr = new TableRow();
            for (var i = 0; i < r.Captions.Count; i++)
            {
                var text = i == 0 ? "المجموع" : (numericOk[i] && totals[i] is { } t ? t.ToString("N2", CultureInfo.InvariantCulture) : "");
                tr.Cells.Add(new TableCell(new Paragraph(new Run(text) { FontWeight = FontWeights.Bold, FontSize = 12.5 })));
            }
            table.RowGroups[0].Rows.Add(tr);
        }
        doc.Blocks.Add(table);
        doc.Blocks.Add(new Paragraph(new Run($"تم الإنشاء آلياً من استوديو الاستعلامات — {_s.User.UserName}")) { FontSize = 12, Margin = new Thickness(0, 10, 0, 0) });
        return doc;
    }

    // ------------------------------------------------------------------ columns popup / persisted state

    private void ShowColumnsPopup()
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        var offset = _editMode ? 1 : 1; // first column is "#" or "id"
        var host = new StackPanel();
        for (var i = offset; i < _grid.Columns.Count; i++)
        {
            var col = _grid.Columns[i];
            var idx = i;
            var cb = new CheckBox { Content = col.Header?.ToString() ?? $"عمود {i - offset + 1}", IsChecked = col.Visibility == Visibility.Visible, Margin = new Thickness(0, 2, 0, 2) };
            cb.Click += (_, _) =>
            {
                col.Visibility = cb.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                _columnsPopup.IsOpen = false;
                ColumnsChanged?.Invoke();
            };
            host.Children.Add(cb);
            _ = idx;
        }
        if (host.Children.Count == 0) host.Children.Add(Ui.Text("لا أعمدة بعد. شغّل الاستعلام أولاً.", 12.5, muted: true));
        var reset = Ui.Btn("إعادة إظهار الكل", () =>
        {
            foreach (var c in _grid.Columns) c.Visibility = Visibility.Visible;
            _columnsPopup.IsOpen = false;
            ColumnsChanged?.Invoke();
        });
        panel.Children.Add(host);
        panel.Children.Add(reset);
        var border = new Border { Child = panel, Padding = new Thickness(4) };
        border.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        border.BorderBrush = System.Windows.Media.Brushes.Gray;
        border.BorderThickness = new Thickness(1);
        _columnsPopup.Child = border;
        _columnsPopup.PlacementTarget = _grid;
        _columnsPopup.Placement = PlacementMode.Bottom;
        _columnsPopup.IsOpen = true;
    }

    public ColumnViewState CaptureColumnState()
    {
        var hidden = new List<int>();
        var widths = new List<double>();
        for (var i = 1; i < _grid.Columns.Count; i++)
        {
            if (_grid.Columns[i].Visibility != Visibility.Visible) hidden.Add(i - 1);
            widths.Add(double.IsNaN(_grid.Columns[i].ActualWidth) ? 0 : _grid.Columns[i].ActualWidth);
        }
        return new ColumnViewState(hidden, widths);
    }

    public void ApplyColumnState(ColumnViewState? state)
    {
        if (state is null) return;
        for (var i = 1; i < _grid.Columns.Count; i++)
        {
            var dataIndex = i - 1;
            if (state.HiddenIndexes.Contains(dataIndex)) _grid.Columns[i].Visibility = Visibility.Collapsed;
            if (dataIndex < state.Widths.Count && state.Widths[dataIndex] > 0)
                _grid.Columns[i].Width = new DataGridLength(state.Widths[dataIndex]);
        }
    }

    // ------------------------------------------------------------------ table edit mode

    /// <summary>Binds the single-table edit context (fields shown and editable, PK presence from live metadata).</summary>
    public void SetTableContext(TableDef table, IReadOnlyList<FieldDef> fields, bool hasPrimaryKey)
    {
        _editTable = table;
        _editFields = fields.Where(f => FieldTypeInfo.HasColumn(f.Type)).ToList();
        _editContextHasPk = hasPrimaryKey;
        RefreshEditToggle();
        RefreshEditButtons();
    }

    public void ClearTableContext()
    {
        _editTable = null;
        _editFields = [];
        _editMode = false;
        _editBar.Visibility = Visibility.Collapsed;
        RefreshEditToggle();
    }

    private void RefreshEditToggle()
    {
        var t = _editTable;
        if (t is null) { _editToggle.IsEnabled = false; _editToggle.ToolTip = "متاح عند فتح جدول واحد للتحرير."; return; }
        var user = _s.User;
        var canWrite = user.Can(t.Id, TablePermission.Edit) || user.Can(t.Id, TablePermission.Add) || user.Can(t.Id, TablePermission.Delete);
        _editToggle.IsEnabled = _editContextHasPk && canWrite;
        _editToggle.ToolTip = !_editContextHasPk
            ? "هذا الجدول بلا مفتاح أساسي — العرض فقط حتى لا يُعدَّل سجل خاطئ."
            : !canWrite
                ? "ليست لديك صلاحية إضافة/تعديل/حذف في هذا الجدول."
                : "تحرير سجلات هذا الجدول (تُحفظ عبر محرك السجلات وبصلاحياتك).";
        _editToggle.Content = _editMode ? "✎ إيقاف التحرير" : "✎ تحرير الجدول";
    }

    private void ToggleEditMode()
    {
        if (_editTable is null) return;
        if (_editMode)
        {
            if (!ConfirmDiscardIfDirty()) return;
            ExitEditModeCore();
            // restore the read-only server view of the same ephemeral table query
            if (_serverResult is not null) RefillServer();
            else { _grid.ItemsSource = null; _grid.Columns.Clear(); }
            RefreshPagingUi();
            return;
        }
        _ = LoadEditPageAsync(0, enterMode: true);
    }

    private void ExitEditModeCore()
    {
        _editMode = false;
        _editRows = [];
        _pendingDeletes.Clear();
        _editBar.Visibility = Visibility.Collapsed;
        _grid.IsReadOnly = true;
        RefreshEditToggle();
    }

    private bool CanUser(TablePermission p) => _editTable is not null && _s.User.Can(_editTable.Id, p);

    private async Task LoadEditPageAsync(int offset, bool enterMode = false)
    {
        if (_editTable is null || _busy) return;
        _busy = true;
        RefreshPagingUi(); RefreshEditButtons();
        try
        {
            var page = await Ui.Busy(() => _s.Sys.Records.List(_s.User, new RecordQuery
            {
                Table = _editTable,
                Limit = PageSize,
                Offset = offset,
                IncludeLookups = false,
                Sort = [new SortSpec { Path = SystemColumns.Id }]
            }), "تحميل سجلات الجدول");
            if (page is null) return;
            if (enterMode) { _editMode = true; _editBar.Visibility = Visibility.Visible; _grid.IsReadOnly = false; }
            _editOffset = offset;
            _editTotal = page.Total;
            _editRows = page.Rows.Select(r =>
            {
                var row = new EditRow { Id = Convert.ToInt64(r[SystemColumns.Id], CultureInfo.InvariantCulture) };
                row.Values[SystemColumns.Id] = row.Id;
                foreach (var f in _editFields)
                {
                    r.TryGetValue(f.Name, out var v);
                    row.Values[f.Name] = v;
                }
                row.Original = new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase);
                return row;
            }).ToList();
            _pendingDeletes.Clear();
            BuildEditColumns();
            RefillEditGrid();
            RefreshEditToggle();
            SetStatus($"وضع التحرير: {_editTable.DisplayName} — {_editRows.Count:N0} سجل في الصفحة. تعديل الخلية لا يُحفظ إلا بزر «حفظ التعديلات». حقول العلاقات تُحرَّر بقيم id.");
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "تحميل سجلات الجدول"); }
        finally { _busy = false; RefreshPagingUi(); RefreshEditButtons(); }
    }

    private sealed class BoolDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value switch
        {
            null => "∅",
            long l => l != 0 ? "نعم" : "لا",
            int n => n != 0 ? "نعم" : "لا",
            bool b => b ? "نعم" : "لا",
            string s => s,
            _ => value.ToString() ?? ""
        };
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => value switch
        {
            string s when s == "نعم" => 1L,
            string s when s == "لا" => 0L,
            string s when s == "∅" => null!,
            _ => value
        };
    }
    private static readonly BoolDisplayConverter BoolConv = new();

    private void BuildEditColumns()
    {
        _grid.Columns.Clear();
        _grid.Columns.Add(new DataGridTextColumn { Header = "id", Binding = new Binding("[id]"), IsReadOnly = true, Width = 64, CanUserSort = false });
        foreach (var f in _editFields)
        {
            var readOnly = f.ReadOnly
                || f.Type is FieldType.AutoNumber or FieldType.Secret or FieldType.Signature or FieldType.Calculated or FieldType.Formula
                || !FieldTypeInfo.HasColumn(f.Type)
                || _s.User.FieldAccessFor(_editTable!.Id, f.Id) == FieldAccess.Hidden;
            var col = new DataGridTextColumn
            {
                Header = f.DisplayName,
                Binding = f.Type == FieldType.Boolean
                    ? new Binding($"[{f.Name}]") { Converter = BoolConv }
                    : new Binding($"[{f.Name}]") { Converter = NullDisplayConverter.Instance },
                Width = DataGridLength.Auto,
                MinWidth = 90,
                CanUserSort = false,
                IsReadOnly = readOnly
            };
            _grid.Columns.Add(col);
        }
        TagColumns(_grid, 1);
    }

    private void RefillEditGrid()
    {
        if (!_editMode) return;
        var rows = _findTerm is null ? _editRows : _editRows.Where(r => _editFields.Any(f => ResultExport.FormatCell(r[f.Name]).Contains(_findTerm, StringComparison.OrdinalIgnoreCase))).ToList();
        _grid.ItemsSource = rows;
        RefreshPagingUi();
        RefreshEditButtons();
    }

    private bool RowDirty(EditRow row) =>
        row.Id is null || _editFields.Any(f => !string.Equals(ResultExport.FormatCell(row[f.Name]), ResultExport.FormatCell(row.Original.TryGetValue(f.Name, out var o) ? o : null), StringComparison.Ordinal));

    private bool IsDirty() => _editMode && (_pendingDeletes.Count > 0 || _editRows.Any(RowDirty));

    private bool ConfirmDiscardIfDirty()
    {
        if (!IsDirty()) return true;
        return Ui.Confirm("لديك تعديلات غير محفوظة. التراجع عنها يعني فقدانها (لن يُمسّ أي سجل محفوظ). متابعة؟", danger: true, yes: "تراجع عن التعديلات");
    }

    private void DiscardEdits()
    {
        if (!_editMode) return;
        if (!ConfirmDiscardIfDirty()) return;
        _ = LoadEditPageAsync(_editOffset);
    }

    private void AddEditRow()
    {
        if (!_editMode || _editTable is null) return;
        if (!CanUser(TablePermission.Add)) { Ui.Error("ليست لديك صلاحية إضافة سجلات في هذا الجدول."); return; }
        var row = new EditRow { Id = null };
        foreach (var f in _editFields)
        {
            row.Values[f.Name] = f.DefaultValue;
            row.Original[f.Name] = f.DefaultValue;
        }
        _editRows.Add(row);
        RefillEditGrid();
        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
        SetStatus("سجل جديد أُضيف للمسودة. عدّل خلاياه ثم «حفظ التعديلات».");
        RefreshEditButtons();
    }

    private void DeleteSelectedEditRows()
    {
        if (!_editMode || _editTable is null) return;
        if (!CanUser(TablePermission.Delete)) { Ui.Error("ليست لديك صلاحية حذف سجلات في هذا الجدول."); return; }
        var selected = _grid.SelectedItems.OfType<EditRow>().ToList();
        if (selected.Count == 0) { Ui.Info("حدّد سجلاً واحداً على الأقل للحذف."); return; }
        if (!Ui.Confirm($"حذف {selected.Count:N0} سجل نهائياً من «{_editTable.DisplayName}» عند الحفظ؟ لا يمكن التراجع بعد الحفظ.", danger: true, yes: "حذف"))
            return;
        foreach (var row in selected)
        {
            _editRows.Remove(row);
            if (row.Id is { } id) _pendingDeletes.Add(id);
        }
        RefillEditGrid();
        SetStatus($"وُسم {selected.Count:N0} سجل للحذف (يُنفَّذ عند «حفظ التعديلات»).");
        RefreshEditButtons();
    }

    private void RefreshEditButtons()
    {
        var t = _editTable;
        _addRow.IsEnabled = _editMode && t is not null && CanUser(TablePermission.Add);
        _deleteRows.IsEnabled = _editMode && t is not null && CanUser(TablePermission.Delete) && _grid.SelectedItems.OfType<EditRow>().Any();
        _saveEdits.IsEnabled = _editMode && t is not null && !_busy && IsDirty()
            && (CanUser(TablePermission.Edit) || CanUser(TablePermission.Add) || CanUser(TablePermission.Delete));
        _discardEdits.IsEnabled = _editMode && !_busy && IsDirty();
        _editToggle.IsEnabled = t is not null && (_editMode || (_editContextHasPk && (CanUser(TablePermission.Edit) || CanUser(TablePermission.Add) || CanUser(TablePermission.Delete))));
    }

    private async Task SaveEditsAsync()
    {
        if (!_editMode || _editTable is null || _busy) return;
        _busy = true;
        RefreshEditButtons();
        var errors = new List<string>();
        var applied = 0;
        try
        {
            await Ui.Busy(() =>
            {
                var errs = new List<string>();
                var done = 0;
                foreach (var row in _editRows.ToList())
                {
                    var isNew = row.Id is null;
                    if (isNew && !CanUser(TablePermission.Add)) { errs.Add("ليست لديك صلاحية إضافة سجلات."); continue; }
                    if (!isNew && !CanUser(TablePermission.Edit)) { errs.Add("ليست لديك صلاحية تعديل سجلات."); continue; }
                    var input = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    var rowHadError = false;
                    foreach (var f in _editFields)
                    {
                        if (f.ReadOnly || f.Type is FieldType.AutoNumber or FieldType.Secret or FieldType.Signature or FieldType.Calculated or FieldType.Formula) continue;
                        var current = row[f.Name];
                        var original = row.Original.TryGetValue(f.Name, out var o) ? o : null;
                        if (!isNew && string.Equals(ResultExport.FormatCell(current), ResultExport.FormatCell(original), StringComparison.Ordinal)) continue;
                        var normalized = FieldValues.Normalize(f, current, out var error);
                        if (error is not null) { rowHadError = true; errs.Add($"سجل {(isNew ? "جديد" : row.Id?.ToString(CultureInfo.InvariantCulture))} — الحقل «{f.DisplayName}»: {error}"); continue; }
                        input[f.Name] = normalized;
                    }
                    if (rowHadError) continue;
                    if (input.Count == 0 && isNew) { errs.Add("سجل جديد بلا قيم: املأ الخلايا أولاً أو احذفه."); continue; }
                    if (input.Count == 0) continue;
                    try
                    {
                        var save = _s.Sys.Records.Save(_s.User, _editTable, row.Id, input);
                        done++;
                        if (isNew) row.Id = save.Id;
                        row.Original = new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase);
                    }
                    catch (Exception ex) { errs.Add($"سجل {(isNew ? "جديد" : row.Id?.ToString(CultureInfo.InvariantCulture))}: {ex.Message}"); }
                }
                foreach (var id in _pendingDeletes.ToList())
                {
                    try
                    {
                        var impact = _s.Sys.Records.AnalyzeDelete(_editTable, id);
                        if (!impact.CanDelete)
                            errs.Add($"لا يمكن حذف السجل {id}: {string.Join("؛ ", impact.Blocking)}");
                        else
                        {
                            _s.Sys.Records.Delete(_s.User, _editTable, id);
                            done++;
                            _pendingDeletes.Remove(id);
                        }
                    }
                    catch (Exception ex) { errs.Add($"حذف السجل {id}: {ex.Message}"); }
                }
                applied = done;
                errors = errs;
                return true;
            }, "حفظ تعديلات الجدول");
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "حفظ تعديلات الجدول"); }
        finally { _busy = false; }

        if (errors.Count > 0)
        {
            Ui.Error($"حُفظ {applied:N0} تعديلاً وتعذّر {errors.Count:N0}. بقيت التعديلات الفاشلة في المسودة لتصحيحها:\n\n" + string.Join("\n", errors.Take(12)));
            SetStatus($"حفظ جزئي: {applied:N0} ناجح، {errors.Count:N0} خطأ — المسودة محفوظة كما هي.");
            WriteLog($"حفظ تحرير جزئي: {applied} ناجح / {errors.Count} خطأ");
            RefreshEditButtons();
        }
        else
        {
            SetStatus($"تم حفظ {applied:N0} تعديلاً بنجاح في «{_editTable.DisplayName}».");
            WriteLog($"حُفظ {applied:N0} تعديلاً في جدول {_editTable.Name}");
            await LoadEditPageAsync(_editOffset);
        }
    }
}
