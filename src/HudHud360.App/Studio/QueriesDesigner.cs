using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Records;
using static HudHud360.Core.Common.Identifiers;

namespace HudHud360.App.Studio;

/// <summary>
/// Query studio (sections 1–17): system/table explorer with live metadata and real context actions,
/// a visual builder (base table, relation joins, aggregated/operation columns, per-table filters,
/// HAVING, sort, limit — compiled to parameterized SQL by QueryService), a free-SQL editor that runs
/// read-only parameterized SELECTs, a dynamic-parameters panel, saved queries with metadata
/// (description/category/tags/favorite, JSON import/export) and multiple result tabs with paging,
/// find/sort/copy/export/print and a guarded single-table edit mode. Opening any table with data
/// shows its real columns and rows through the shared QueryGrid.
/// </summary>
public sealed class QueriesDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private SystemSession _s => _w.S;

    // ---- explorer
    private readonly ListBox _savedList = new();
    private readonly TextBox _savedSearch = new();
    private readonly TreeView _explorer = new();
    private readonly HashSet<TreeViewItem> _metaDone = [];
    // ---- mode tabs
    private readonly TabControl _modeTabs = new();
    private readonly TabItem _visualTabItem = new() { Header = "المنشئ المرئي" };
    private readonly TabItem _sqlTabItem = new() { Header = "محرر SQL" };
    private readonly TabItem _paramsTabItem = new() { Header = "المعلمات (@)" };
    private readonly StackPanel _visualPanel = new();
    private readonly StackPanel _paramsPanel = new();
    private readonly QuerySqlEditor _sqlEditor = new();
    private readonly ComboBox _sqlFetchBox = new() { Width = 90, ToolTip = "أقصى صفوف تُجلب من SQL الحر" };
    private readonly TextBox _sqlPreview = new() { IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap, Height = 86, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    // ---- results
    private readonly TabControl _resultTabs = new();
    private readonly List<ResultTab> _tabs = [];
    private int _sqlCounter;
    // ---- status / log
    private readonly TextBlock _status = Ui.Text("", 12.5, bold: true);
    private readonly TextBlock _caretStatus = Ui.Text("", 12, muted: true);
    private readonly ListBox _log = new();
    private readonly Border _logBorder;
    private readonly DispatcherTimer _viewSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private readonly Dictionary<string, ColumnViewState> _viewStates = [];
    private readonly Dictionary<string, Func<object?>> _paramProviders = new(StringComparer.OrdinalIgnoreCase);
    // ---- layout toggles
    private readonly ColumnDefinition _explorerCol = new() { Width = new GridLength(300), MinWidth = 170, MaxWidth = 560 };
    private readonly GridSplitter _expSplitter = new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns, ShowsPreview = true };
    private readonly RowDefinition _modeRow = new() { Height = new GridLength(320), MinHeight = 130 };
    private readonly RowDefinition _resultsRow = new() { Height = new GridLength(1, GridUnitType.Star), MinHeight = 110 };
    private readonly GridSplitter _midSplitter = new() { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, ShowsPreview = true };
    private bool _explorerVisible = true, _modeVisible = true, _resultsVisible = true, _logVisible;
    private double _explorerWidth = 300, _modeHeight = 320;

    private string? _id;
    private QueryDef? _ephemeral;
    private string? _lastSql;

    private sealed class ResultTab
    {
        public string Key = "";
        public string Title = "";
        public QueryResultsPane Pane = null!;
        public TabItem Item = null!;
        public QueryDef? VisualQuery;
        public string? SqlText;
        public bool SqlMode;
        public bool IsTable;
        public TableDef? Table;
        public int Revision;
        public int Offset;
    }

    public string Title => "الاستعلامات";
    public string Icon => "🔗";
    public FrameworkElement View { get; }

    public QueriesDesigner(StudioWindow w)
    {
        _w = w;

        // ---------------------------------------------------------- toolbar
        var runBtn = Ui.Btn("▶ تشغيل", () => _ = RunCurrentAsync(), "Hh.PrimaryButton", "تشغيل الاستعلام الحالي (Ctrl+Enter)");
        var toolbar = Ui.Row(
            runBtn,
            Ui.Btn("💾 حفظ التصميم", () => _w.Save(), tooltip: "حفظ التصميم وتطبيق التغييرات (Ctrl+S)"),
            Ui.Btn("＋ استعلام جديد", Add),
            Ui.Btn("⬆ استيراد استعلامات", ImportQueries),
            Ui.Btn("⬇ تصدير استعلامات", ExportQueries),
            Ui.Btn("🗂 المستكشف", () => ToggleExplorer(), tooltip: "إظهار/إخفاء مستكشف الجداول والاستعلامات المحفوظة"),
            Ui.Btn("🛠 المنشئ والمحرر", () => ToggleModeArea(), tooltip: "إظهار/إخفاء منطقة المنشئ المرئي / محرر SQL"),
            Ui.Btn("📊 النتائج", () => ToggleResults(), tooltip: "إظهار/إخفاء لوحة النتائج"),
            Ui.Btn("📜 سجل التنفيذ", () => ToggleLog(), tooltip: "إظهار/إخفاء سجل التشغيل والأخطاء"));
        toolbar.Margin = new Thickness(2, 2, 2, 4);

        // ---------------------------------------------------------- explorer
        var explorerDock = new DockPanel();
        var savedTools = Ui.Row(
            Ui.Btn("＋", Add, tooltip: "استعلام جديد"),
            Ui.Btn("⧉", Duplicate, tooltip: "تكرار الاستعلام المحدد"),
            Ui.Btn("✎", Rename, tooltip: "إعادة تسمية"),
            Ui.Btn("🗑", Delete, tooltip: "حذف الاستعلام"),
            Ui.Btn("★", ToggleFavorite, tooltip: "تبديل المفضلة"));
        DockPanel.SetDock(savedTools, Dock.Top);
        var savedTitle = Ui.Text("الاستعلامات المحفوظة", 13, bold: true);
        DockPanel.SetDock(savedTitle, Dock.Top);
        DockPanel.SetDock(_savedSearch, Dock.Top);
        Hint.SetText(_savedSearch, "بحث بالاسم/الوصف/الوسوم/التصنيف…");
        _savedSearch.TextChanged += (_, _) => RefreshSavedList();
        DockPanel.SetDock(_savedList, Dock.Top);
        _savedList.Height = 168;
        _savedList.SelectionChanged += (_, _) =>
        {
            if (_savedList.SelectedItem is ListBoxItem { Tag: string id } && id != _id)
            {
                PersistEditorSql();
                SelectSaved(id);
            }
        };
        var treeTitle = Ui.Text("قواعد وجداول النظام (نقطة يمين الجدول للإجراءات)", 13, bold: true);
        treeTitle.Margin = new Thickness(0, 8, 0, 2);
        DockPanel.SetDock(treeTitle, Dock.Top);
        explorerDock.Children.Add(savedTools);
        explorerDock.Children.Add(savedTitle);
        explorerDock.Children.Add(_savedSearch);
        explorerDock.Children.Add(_savedList);
        explorerDock.Children.Add(treeTitle);
        explorerDock.Children.Add(_explorer);
        var explorerBorder = new Border { Child = explorerDock, Padding = new Thickness(6) };
        explorerBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        explorerBorder.BorderThickness = new Thickness(0, 0, 1, 0);
        explorerBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        // ---------------------------------------------------------- mode tabs
        var visualDock = new DockPanel();
        var sqlPreviewBox = Kit.Row("SQL الناتج من آخر تشغيل (القيم تُمرَّر كمعاملات)", _sqlPreview);
        DockPanel.SetDock(sqlPreviewBox, Dock.Bottom);
        var visualTools = Ui.Row(
            Ui.Btn("▶ معاينة SQL", () => _ = PreviewSqlAsync()),
            Ui.Btn("⇄ فتح في محرر SQL", OpenSqlInEditor, tooltip: "نسخ SQL الناتج إلى محرر SQL (يبقى المنشئ كما هو)"));
        DockPanel.SetDock(visualTools, Dock.Bottom);
        visualDock.Children.Add(sqlPreviewBox);
        visualDock.Children.Add(visualTools);
        visualDock.Children.Add(Kit.Scroll(_visualPanel));
        _visualTabItem.Content = visualDock;

        var sqlDock = new DockPanel();
        var sqlBar = Ui.Row(
            Ui.Btn("▶ تشغيل SQL", () => _ = RunCurrentAsync(), "Hh.PrimaryButton"),
            Ui.Btn("⇄ تطبيق على المنشئ المرئي", ApplySqlToVisual, tooltip: "تحويل SELECT بسيط الجدول الواحد إلى إعدادات المنشئ المرئي دون فقدان أيٍّ منهما"),
            _sqlFetchBox,
            Ui.Text("SQL حر للقراءة فقط: SELECT واحد، بلا تعديل — تُربط القيم بمعاملات @Name وتُسجَّل كل عملية في التدقيق.", 12, muted: true));
        DockPanel.SetDock(sqlBar, Dock.Bottom);
        sqlDock.Children.Add(sqlBar);
        sqlDock.Children.Add(_sqlEditor);
        _sqlTabItem.Content = sqlDock;
        foreach (var n in new[] { 100, 1000, 10000, 100000 })
            _sqlFetchBox.Items.Add(new ComboBoxItem { Content = n.ToString("N0"), Tag = n, IsSelected = n == 1000 });

        _paramsTabItem.Content = Kit.Scroll(_paramsPanel);
        _modeTabs.Items.Add(_visualTabItem);
        _modeTabs.Items.Add(_sqlTabItem);
        _modeTabs.Items.Add(_paramsTabItem);
        _modeTabs.SelectionChanged += (_, _) =>
        {
            // entering SQL mode: prefill from the saved text or a safe template when empty
            if (_modeTabs.SelectedItem == _sqlTabItem && string.IsNullOrWhiteSpace(_sqlEditor.Sql.Trim()))
                _sqlEditor.SetText(SqlTemplateFor(Query));
            _sqlEditor.TextEdited += OnEditorEdited;
        };
        _sqlEditor.CompletionProvider = CompletionSuggestions;
        _sqlEditor.Sql = "";

        // ---------------------------------------------------------- body grid
        var center = new Grid();
        center.RowDefinitions.Add(_modeRow);
        center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        center.RowDefinitions.Add(_resultsRow);
        var modeHost = new Border { Child = _modeTabs, Padding = new Thickness(4) };
        modeHost.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        modeHost.BorderThickness = new Thickness(0, 0, 0, 1);
        center.Children.Add(modeHost);
        Grid.SetRow(modeHost, 0);
        center.Children.Add(_midSplitter);
        Grid.SetRow(_midSplitter, 1);
        center.Children.Add(_resultTabs);
        Grid.SetRow(_resultTabs, 2);
        _resultTabs.Items.Add(new TabItem { Header = "النتائج", IsEnabled = false, Visibility = Visibility.Collapsed });

        var body = new Grid();
        body.ColumnDefinitions.Add(_explorerCol);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(explorerBorder);
        body.Children.Add(_expSplitter);
        Grid.SetColumn(_expSplitter, 1);
        body.Children.Add(center);
        Grid.SetColumn(center, 2);

        // ---------------------------------------------------------- log + status
        _logBorder = new Border { Child = _log, Height = 104, Padding = new Thickness(4) };
        _logBorder.Visibility = Visibility.Collapsed;
        _logBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        _logBorder.BorderThickness = new Thickness(0, 1, 0, 0);
        _logBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        var dbName = Path.GetFileName(_s.Sys.Context.Database);
        var statusBar = new Border { Padding = new Thickness(8, 3, 8, 3) };
        statusBar.Child = Ui.Row(_status, Ui.Text("·", 12, muted: true), _caretStatus,
            Ui.Text($"النظام: {_s.Sys.Context.Info.Name} · القاعدة: {dbName}", 12, muted: true));
        statusBar.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        statusBar.BorderThickness = new Thickness(0, 1, 0, 0);
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(toolbar);
        root.Children.Add(body);
        Grid.SetRow(body, 1);
        root.Children.Add(_logBorder);
        Grid.SetRow(_logBorder, 2);
        root.Children.Add(statusBar);
        Grid.SetRow(statusBar, 3);
        root.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { _ = RunCurrentAsync(); e.Handled = true; }
            else if (e.Key == Key.F5) { _ = RunCurrentAsync(); e.Handled = true; }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { _w.Save(); e.Handled = true; }
        };
        View = root;

        LoadViewStates();
        _viewSaveTimer.Tick += (_, _) => { _viewSaveTimer.Stop(); SaveViewStates(); };
        RefreshSavedList();
        RefreshExplorer();
        _id = _w.Design.Queries.FirstOrDefault()?.Id;
        BuildVisual();
        BuildParamsPanel();
        _sqlEditor.SetText(SqlTemplateFor(Query));
        RefreshSavedSelection();
    }

    public void Reload()
    {
        _metaDone.Clear();
        RefreshSavedList();
        RefreshExplorer();
        if (Query is null) _id = _w.Design.Queries.FirstOrDefault()?.Id;
        BuildVisual();
        BuildParamsPanel();
        RefreshSavedSelection();
    }

    private QueryDef? Query => _ephemeral ?? _w.Design.Queries.FirstOrDefault(q => q.Id == _id);
    private ResultTab? ActiveTab => _tabs.FirstOrDefault(t => ReferenceEquals(t.Item, _resultTabs.SelectedItem));

    // ==================================================================== layout toggles

    private void ToggleExplorer()
    {
        _explorerVisible = !_explorerVisible;
        if (_explorerVisible) { _explorerCol.Width = new GridLength(_explorerWidth); _expSplitter.Visibility = Visibility.Visible; }
        else { _explorerWidth = _explorerCol.Width.Value; _explorerCol.Width = new GridLength(0); _expSplitter.Visibility = Visibility.Collapsed; }
    }

    private void ToggleModeArea()
    {
        _modeVisible = !_modeVisible;
        if (_modeVisible) { _modeRow.Height = new GridLength(_modeHeight); _modeRow.MinHeight = 130; _midSplitter.Visibility = Visibility.Visible; }
        else { _modeHeight = _modeRow.Height.Value; _modeRow.Height = new GridLength(0); _modeRow.MinHeight = 0; _midSplitter.Visibility = Visibility.Collapsed; }
    }

    private void ToggleResults()
    {
        _resultsVisible = !_resultsVisible;
        _resultsRow.Height = _resultsVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _resultsRow.MinHeight = _resultsVisible ? 110 : 0;
        if (!_resultsVisible) _midSplitter.Visibility = Visibility.Collapsed;
        else if (_modeVisible) _midSplitter.Visibility = Visibility.Visible;
    }

    private void ToggleLog()
    {
        _logVisible = !_lsible;
        _logBorder.Visibility = _logVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AppendLog(string message)
    {
        _log.Items.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_log.Items.Count > 300) _log.Items.RemoveAt(0);
        _log.SelectedIndex = _log.Items.Count - 1;
        _log.ScrollIntoView(_log.SelectedItem);
        if (!_logVisible) ToggleLog();
    }

    // ==================================================================== saved queries

    private void RefreshSavedList()
    {
        var term = Kit.SearchKey(_savedSearch.Text);
        var current = _id;
        _savedList.Items.Clear();
        foreach (var q in _w.Design.Queries)
        {
            var hay = $"{q.Name} {q.Description} {q.Category} {string.Join(" ", q.Tags)}";
            if (term.Length > 0 && !Kit.SearchKey(hay).Contains(term)) continue;
            var label = $"{(q.Favorite ? "★ " : "")}{q.Name}" + (string.IsNullOrWhiteSpace(q.Category) ? "" : $"  [{q.Category}]") +
                        $"  ({_w.Design.Table(q.TableId)?.DisplayName ?? "⚠ جدول محذوف"})";
            _savedList.Items.Add(Kit.Item(label, q.Id, q.Description));
        }
        Kit.Select(_savedList, o => (string?)o == current);
    }

    private void RefreshSavedSelection() => Kit.Select(_savedList, o => (string?)o == _id);

    private void SelectSaved(string? id)
    {
        _ephemeral = null;
        _id = id;
        BuildVisual();
        BuildParamsPanel();
        _sqlEditor.SetText(SqlTemplateFor(Query));
        RefreshSavedSelection();
    }

    private void PersistEditorSql()
    {
        if (_ephemeral is not null || _modeTabs.SelectedItem != _sqlTabItem) return;
        if (Query is not { } q) return;
        var text = _sqlEditor.Sql;
        if (!string.IsNullOrWhiteSpace(text) && q.Sql != text)
            _w.Change("نص SQL للاستعلام", () => q.Sql = text);
    }

    private void Add()
    {
        var t = Ui.Choose("استعلام جديد", "الجدول الأساسي:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
        if (t is null) return;
        var q = CreateQuery(t);
        _ephemeral = null;
        _id = q.Id;
        RefreshSavedList();
        SelectSaved(q.Id);
    }

    private QueryDef CreateQuery(TableDef t)
    {
        var q = new QueryDef { Name = "استعلام " + (_w.Design.Queries.Count + 1), TableId = t.Id };
        q.Columns.AddRange(t.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.Signature)).Take(5).Select(f => new QueryColumn { Alias = "t", Field = f.Name }));
        _w.Change("استعلام جديد", () => _w.Design.Queries.Add(q));
        return q;
    }

    private void NewQueryFromTable(TableDef t)
    {
        var q = CreateQuery(t);
        _ephemeral = null;
        _id = q.Id;
        RefreshSavedList();
        SelectSaved(q.Id);
        _modeTabs.SelectedItem = _visualTabItem;
        Ui.Info($"أُنشئ استعلام جديد من جدول «{t.DisplayName}». عدّل الأعمدة والشروط في المنشئ المرئي ثم اضغط تشغيل.");
    }

    private void Duplicate()
    {
        if (Query is not { } q || _ephemeral is not null) { if (_ephemeral is not null) Ui.Info("الاستعلام الحالي جدول مفتوح للعرض وليس استعلاماً محفوظاً. احفظه أولاً بإنشاء استعلام من الجدول."); return; }
        var c = Json.DeepClone(q);
        c.Id = Domain.Ids.New();
        c.Name += " (نسخة)";
        _w.Change("تكرار استعلام", () => _w.Design.Queries.Add(c));
        _id = c.Id;
        RefreshSavedList();
        SelectSaved(c.Id);
    }

    private void Rename()
    {
        if (Query is not { } q || _ephemeral is not null) return;
        var n = Ui.Prompt("إعادة تسمية الاستعلام", "الاسم الجديد:", q.Name);
        if (string.IsNullOrWhiteSpace(n)) return;
        _w.Change("إعادة تسمية استعلام", () => q.Name = n.Trim());
        RefreshSavedList();
    }

    private void ToggleFavorite()
    {
        if (Query is not { } q || _ephemeral is not null) return;
        _w.Change("مفضلة الاستعلام", () => q.Favorite = !q.Favorite);
        RefreshSavedList();
    }

    private void Delete()
    {
        if (Query is not { } q || _ephemeral is not null) return;
        var uses = Engines.Design.StudioData.QueryUses(_w.Design, q).ToList();
        if (uses.Count > 0) { Ui.Info("الاستعلام مستخدم في:\n" + string.Join("\n", uses)); return; }
        if (!Ui.Confirm($"حذف الاستعلام «{q.Name}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف استعلام", () => _w.Design.Queries.Remove(q));
        _id = _w.Design.Queries.FirstOrDefault()?.Id;
        RefreshSavedList();
        SelectSaved(_id);
    }

    private void ImportQueries()
    {
        var path = Ui.OpenFile("استعلامات HudHud360 JSON (*.json)|*.json");
        if (path is null) return;
        try
        {
            var list = Json.Deserialize<List<QueryDef>>(File.ReadAllText(path));
            var added = 0;
            _w.Change("استيراد استعلامات", () =>
            {
                foreach (var q in list)
                {
                    q.Id = Domain.Ids.New();
                    var baseName = string.IsNullOrWhiteSpace(q.Name) ? "استعلام مستورد" : q.Name;
                    var name = baseName;
                    var n = 2;
                    while (_w.Design.Queries.Any(x => x.Name == name)) name = $"{baseName} ({n++})";
                    q.Name = name;
                    _w.Design.Queries.Add(q);
                    added++;
                }
            });
            if (added > 0) { _id = _w.Design.Queries.Last().Id; RefreshSavedList(); SelectSaved(_id); }
            AppendLog($"استيراد استعلامات: أُضيف {added} من {Path.GetFileName(path)}");
        }
        catch (Exception ex) { Ui.Error($"تعذّر استيراد الملف. تأكد أنه JSON استعلامات سليم صادر من هذا الاستوديو.\n{ex.Message}"); }
    }

    private void ExportQueries()
    {
        var queries = Query is { } q && _ephemeral is null ? [q] : _w.Design.Queries.ToList();
        if (queries.Count == 0) { Ui.Info("لا توجد استعلامات محفوظة لتصديرها."); return; }
        var path = Ui.SaveFile("استعلامات HudHud360 JSON (*.json)|*.json", "queries-export.json");
        if (path is null) return;
        try
        {
            File.WriteAllText(path, Json.Serialize(queries, true), new UTF8Encoding(false));
            _s.Sys.Audit.Write(_s.User, "تصدير تعاريف استعلامات", newValues: new { count = queries.Count }, source: "استوديو الاستعلامات");
            AppendLog($"صُدّرت {queries.Count:N0} تعريف استعلام إلى {Path.GetFileName(path)}");
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "تصدير الاستعلامات"); }
    }

    // ==================================================================== explorer

    private void RefreshExplorer()
    {
        _explorer.Items.Clear();
        var root = new TreeViewItem { Header = $"🗄 {_s.Sys.Context.Info.Name} — {_w.Design.Tables.Count} جدول", IsExpanded = true };
        foreach (var t in _w.Design.Tables.OrderBy(t => t.DisplayName))
        {
            var node = new TreeViewItem { Header = $"{t.Icon ?? "▦"} {t.DisplayName} ({t.Name})", Tag = t, ContextMenu = TableContextMenu(t) };
            node.MouseDoubleClick += (_, _) => _ = OpenTableAsync(t, false, null);

            var cols = new TreeViewItem { Header = "الأعمدة" };
            foreach (var f in t.OrderedFields)
            {
                var target = f.Type == FieldType.Relation && f.Settings.RelationTableId is not null
                    ? " ← " + (_w.Design.Table(f.Settings.RelationTableId)?.DisplayName ?? "⚠")
                    : "";
                var marks = (f.Required ? " •مطلوب" : "") + (f.Unique ? " •فريد" : "") + (f.ReadOnly ? " •للقراءة" : "");
                cols.Items.Add(new TreeViewItem { Header = $"{f.Name} · {f.DisplayName} · {FieldTypeInfo.ArabicNames.GetValueOrDefault(f.Type, f.Type.ToString())}{target}{marks}" });
            }
            node.Items.Add(cols);

            var rels = new TreeViewItem { Header = "العلاقات" };
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId is not null))
                rels.Items.Add(new TreeViewItem { Header = $"«{f.DisplayName}» ← {_w.Design.Table(f.Settings.RelationTableId)?.DisplayName ?? "⚠"}" });
            foreach (var other in _w.Design.Tables)
                foreach (var f in other.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t.Id))
                    rels.Items.Add(new TreeViewItem { Header = $"«{other.DisplayName}» عبر «{f.DisplayName}» ← هذا الجدول" });
            if (rels.Items.Count == 0) rels.Items.Add(new TreeViewItem { Header = "(لا علاقات)" });
            node.Items.Add(rels);

            var idx = new TreeViewItem { Header = "الفهارس (التصميم)" };
            foreach (var ix in t.Indexes)
                idx.Items.Add(new TreeViewItem { Header = $"{ix.Name} ({string.Join(", ", ix.FieldIds.Select(fid => t.Field(fid)?.Name ?? fid))})" + (ix.Unique ? " فريد" : "") });
            if (idx.Items.Count == 0) idx.Items.Add(new TreeViewItem { Header = "(لا فهارس معرّفة)" });
            node.Items.Add(idx);

            var meta = new TreeViewItem { Header = "📐 البنية الحية وعدد السجلات (تُحمَّل عند فتح العقدة)…", Tag = "meta" };
            node.Items.Add(meta);
            node.Expanded += (_, _) => _ = EnsureMetaChildrenAsync(node, t, meta);
            root.Items.Add(node);
        }
        _explorer.Items.Add(root);
    }

    private async Task EnsureMetaChildrenAsync(TreeViewItem node, TableDef t, TreeViewItem meta)
    {
        if (!_metaDone.Add(node)) return;
        var metaInfo = await Ui.Busy(() => _s.Sys.Queries.GetTableInfo(_s.User, t.Id), "فحص بنية الجدول");
        if (metaInfo is null) { meta.Header = "📐 تعذّر تحميل البنية الحية (تحتاج صلاحية عرض الجدول)."; return; }
        var pk = metaInfo.Columns.Where(c => c.PrimaryKeyOrdinal > 0).Select(c => c.Name).ToList();
        meta.Header = $"📐 حي: {metaInfo.RowCount:N0} سجل · PK: {(pk.Count == 0 ? "(لا يوجد)" : string.Join(", ", pk))} · FK: {metaInfo.ForeignKeys.Count} · فهارس: {metaInfo.Indexes.Count}";
        foreach (var fk in metaInfo.ForeignKeys)
            meta.Items.Add(new TreeViewItem { Header = $"FK: {fk.FromColumn} ← {fk.ReferencedTable}.{fk.ReferencedColumn}" });
        foreach (var ix in metaInfo.Indexes)
            meta.Items.Add(new TreeViewItem { Header = $"Index: {ix}" });
        foreach (var c in metaInfo.Columns.Where(c => c.PrimaryKeyOrdinal > 0 || c.NotNull))
            meta.Items.Add(new TreeViewItem { Header = $"عمود {c.Name} ({c.DeclaredType})" + (c.PrimaryKeyOrdinal > 0 ? $" PK#{c.PrimaryKeyOrdinal}" : "") + (c.NotNull ? " NOT NULL" : "") });
    }

    private ContextMenu TableContextMenu(TableDef t)
    {
        var menu = new ContextMenu();
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("📊 فتح كجدول", () => _ = OpenTableAsync(t, false, null));
        Add("✎ تحرير الجدول", () => _ = OpenTableAsync(t, true, null));
        Add("🗄 فتح تصميم الجدول", () => { if (!_w.ShowSection("البيانات")) Ui.Info("تعذّر فتح قسم «البيانات» من الاستوديو."); });
        Add("🔗 إنشاء استعلام جديد من الجدول", () => NewQueryFromTable(t));
        Add("👁 عرض البيانات", () => _ = OpenTableAsync(t, false, null));
        Add("🧱 عرض البنية", () => _ = ShowStructureAsync(t));
        Add("⇄ عرض العلاقات", () => ShowRelations(t));
        Add("🔍 بحث داخل الجدول", () => _ = OpenTableAsync(t, false, ""));
        Add("⧉ نسخ اسم الجدول", () => Clipboard.SetText(t.Name));
        Add("⧉ نسخ أسماء الأعمدة", () => Clipboard.SetText(string.Join(", ", t.OrderedFields.Select(f => f.Name))));
        Add("↻ تحديث البيانات الوصفية", RefreshExplorer);
        return menu;
    }

    private async Task ShowStructureAsync(TableDef t)
    {
        var meta = await Ui.Busy(() => _s.Sys.Queries.GetTableInfo(_s.User, t.Id), "فحص بنية الجدول");
        if (meta is null) return;
        var sb = new StringBuilder();
        sb.AppendLine($"الجدول: {t.DisplayName} ({t.Name})");
        sb.AppendLine($"عدد السجلات: {meta.RowCount:N0}");
        sb.AppendLine();
        sb.AppendLine("الأعمدة (الحية من SQLite):");
        foreach (var c in meta.Columns)
            sb.AppendLine($"• {c.Name} — {c.DeclaredType}" + (c.PrimaryKeyOrdinal > 0 ? $" [PK{c.PrimaryKeyOrdinal}]" : "") + (c.NotNull ? " NOT NULL" : "") + (c.DefaultValue is not null ? $" افتراضي {c.DefaultValue}" : ""));
        if (meta.ForeignKeys.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("مفاتيح خارجية:");
            foreach (var fk in meta.ForeignKeys) sb.AppendLine($"• {fk.FromColumn} ← {fk.ReferencedTable}.{fk.ReferencedColumn}");
        }
        if (meta.Indexes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("فهارس:");
            foreach (var ix in meta.Indexes) sb.AppendLine($"• {ix}");
        }
        Ui.Info(sb.ToString(), "بنية الجدول");
    }

    private void ShowRelations(TableDef t)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"علاقات «{t.DisplayName}»:");
        var any = false;
        foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId is not null))
        {
            any = true;
            sb.AppendLine($"• يرتبط عبر «{f.DisplayName}» بـ «{_w.Design.Table(f.Settings.RelationTableId)?.DisplayName ?? "⚠"}»");
        }
        foreach (var other in _w.Design.Tables)
            foreach (var f in other.Fields.Where(f => f.Type == FieldType.Relation && f.Settings.RelationTableId == t.Id))
            {
                any = true;
                sb.AppendLine($"• «{other.DisplayName}» يرتبط بهذا الجدول عبر «{f.DisplayName}»");
            }
        if (!any) sb.AppendLine("(لا علاقات معرّفة بعد — عرّف حقل علاقة من مصمم البيانات.)");
        Ui.Info(sb.ToString(), "علاقات الجدول");
    }

    // ==================================================================== open table / run orchestration

    private async Task OpenTableAsync(TableDef t, bool wantEdit, string? findTerm)
    {
        var meta = await Ui.Busy(() => _s.Sys.Queries.GetTableInfo(_s.User, t.Id), "فتح الجدول");
        if (meta is null) return;
        var visible = t.OrderedFields
            .Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.Signature) && _s.User.FieldAccessFor(t.Id, f.Id) != FieldAccess.Hidden)
            .ToList();
        var q = new QueryDef { Name = t.DisplayName, TableId = t.Id, Limit = Engines.Records.QueryService.MaxRows };
        q.Columns.Add(new QueryColumn { Alias = "t", Field = SystemColumns.Id });
        q.Columns.AddRange(visible.Select(f => new QueryColumn { Alias = "t", Field = f.Name }));
        _ephemeral = q;
        _id = null;
        var tab = EnsureResultTab("tbl:" + t.Id, t.DisplayName, isTable: true);
        if (tab is null) return;
        tab.VisualQuery = q;
        tab.SqlMode = false;
        BuildVisual();
        BuildParamsPanel();
        tab.Pane.SetTableContext(t, visible, meta.HasPrimaryKey);
        await RunTabAsync(tab, 0, tab.Pane.PageSize);
        if (wantEdit)
        {
            if (!meta.HasPrimaryKey)
                Ui.Info($"الجدول «{t.DisplayName}» بلا مفتاح أساسي في القاعدة الحية — يبقى للعرض فقط حتى لا يُعدَّل سجل خاطئ.");
            else
                tab.Pane.RequestEditMode(true);
        }
        if (findTerm is not null) tab.Pane.FocusFind(findTerm);
        AppendLog($"فُتح جدول «{t.DisplayName}»: {meta.RowCount:N0} سجل" + (meta.HasPrimaryKey ? "" : " (بلا PK — عرض فقط)"));
    }

    private ResultTab? EnsureResultTab(string key, string title, bool isTable = false)
    {
        var existing = _tabs.FirstOrDefault(t => t.Key == key);
        if (existing is not null) { _resultTabs.SelectedItem = existing.Item; return existing; }
        if (_tabs.Count >= 8) { Ui.Info("يمكن فتح ثمانية تبويبات نتائج كحد أقصى. أغلق تبويباً أولاً."); return null; }
        var tab = new ResultTab { Key = key, Title = title, IsTable = isTable };
        var pane = new QueryResultsPane(_s);
        tab.Pane = pane;
        var headerText = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4, 0, 4, 0), ToolTip = "إغلاق تبويب النتائج" };
        close.Click += (_, _) => CloseResultTab(tab);
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(headerText);
        header.Children.Add(close);
        var item = new TabItem { Header = header, Content = pane, ToolTip = title };
        tab.Item = item;
        pane.PageRequested += (off, size) => _ = RunTabAsync(tab, off, size);
        pane.SortRequested += (col, desc) => ApplyVisualSort(tab, col, desc);
        pane.ColumnsChanged += () => { _viewStates[key] = pane.CaptureColumnState(); ScheduleViewStateSave(); };
        pane.Log += AppendLog;
        _tabs.Add(tab);
        _resultTabs.Items.Add(item);
        _resultTabs.SelectedItem = item;
        return tab;
    }

    private void CloseResultTab(ResultTab tab)
    {
        if (tab.Pane.HasUnsavedEdits && !Ui.Confirm("توجد تعديلات تحرير غير محفوظة في هذا التبويب. إغلاقه سيفقدها. إغلاق؟", danger: true, yes: "إغلاق وفقدان التعديلات"))
            return;
        _resultTabs.Items.Remove(tab.Item);
        _tabs.Remove(tab);
    }

    private async Task RunCurrentAsync()
    {
        try
        {
            var active = ActiveTab;
            if (_modeTabs.SelectedItem == _sqlTabItem)
            {
                var tab = active is { SqlMode: true } ? active : EnsureResultTab("sql:" + (++_sqlCounter), "SQL " + _sqlCounter);
                if (tab is null) return;
                tab.SqlMode = true;
                tab.VisualQuery = null;
                await RunSqlTabAsync(tab);
                return;
            }
            if (active is { IsTable: true } && _ephemeral is not null && ReferenceEquals(active.VisualQuery, _ephemeral))
            {
                await RunTabAsync(active, 0, active.Pane.PageSize);
                return;
            }
            var q = Query;
            if (q is null) { Ui.Info("اختر استعلاماً محفوظاً من القائمة أو افتح جدولاً من المستكشف أولاً."); return; }
            var key = _ephemeral is not null ? "tbl:" + q.TableId : "q:" + q.Id;
            var vtab = EnsureResultTab(key, q.Name, isTable: _ephemeral is not null);
            if (vtab is null) return;
            vtab.VisualQuery = q;
            vtab.SqlMode = false;
            await RunTabAsync(vtab, 0, vtab.Pane.PageSize);
        }
        catch (Exception ex) { ErrorHandler.Handle(ex, "تشغيل الاستعلام"); }
    }

    private async Task RunTabAsync(ResultTab tab, int offset, int size)
    {
        if (tab.SqlMode) { await RunSqlTabAsync(tab); return; }
        var q = tab.VisualQuery;
        if (q is null) return;
        if (!TryCollectParameters(q, out var parameters, out var error)) { Ui.Error(error!); AppendLog($"توقفت العملية: {error}"); return; }
        var revision = ++tab.Revision;
        var copy = Json.DeepClone(q);
        var snapshot = Json.Serialize(copy, false);
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        tab.Pane.SetStatus("جارٍ التشغيل…");
        var r = await Ui.Busy(() => _s.Sys.Queries.RunPage(_s.User, copy, offset, size, parameters), "تشغيل الاستعلام");
        if (r is null) { if (revision == tab.Revision) tab.Pane.SetStatus("تعذّر التشغيل — راجع رسالة الخطأ."); return; }
        if (revision != tab.Revision || !_tabs.Contains(tab)) return;
        if (!ReferenceEquals(q, _ephemeral) && Json.Serialize(q, false) != snapshot)
        {
            tab.Pane.SetStatus("تغيّر الاستعلام أثناء التشغيل — أعد التشغيل.");
            _sqlPreview.Text = "";
            return;
        }
        var limit = q.Limit <= 0 ? 1000 : q.Limit;
        var hasNext = r.Truncated && offset + size < limit;
        tab.Offset = offset;
        if (!tab.Pane.ShowServerResult(r, offset, hasNext)) return;
        ConfigurePane(tab, q.Name);
        tab.Pane.ApplyColumnState(_viewStates.TryGetValue(tab.Key, out var st) ? st : null);
        _sqlPreview.Text = r.Sql;
        _lastSql = r.Sql;
        var ms = sw.ElapsedMilliseconds;
        tab.Pane.SetStatus($"{r.Rows.Count:N0} صف · {ms:N0} م.ث" + (r.Truncated ? " · توجد نتائج أكثر — الصفحة التالية متاحة" : ""));
        _status.Text = $"«{q.Name}» — {r.Rows.Count:N0} صف في {ms:N0} م.ث" + (r.Truncated ? " (لم تُجلب كل النتائج)" : "");
        AppendLog($"تشغيل «{q.Name}»: {r.Rows.Count} صف ({ms} م.ث)");
    }

    private async Task RunSqlTabAsync(ResultTab tab)
    {
        var fromEditor = _modeTabs.SelectedItem == _sqlTabItem && ReferenceEquals(ActiveTab, tab);
        var sql = (fromEditor ? _sqlEditor.Sql : tab.SqlText ?? "").Trim();
        if (string.IsNullOrWhiteSpace(sql)) { Ui.Info("اكتب استعلام SELECT واحداً في محرر SQL أولاً."); return; }
        tab.SqlText = sql;
        if (fromEditor && _ephemeral is null && Query is { } cur && cur.Sql != sql)
            _w.Change("نص SQL للاستعلام", () => cur.Sql = sql);
        if (!TryCollectParameters(Query, out var parameters, out var error)) { Ui.Error(error!); AppendLog($"توقفت العملية: {error}"); return; }
        var revision = ++tab.Revision;
        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        tab.Pane.SetStatus("جارٍ تشغيل SQL…");
        var fetchLimit = _sqlFetchBox.SelectedItem is ComboBoxItem { Tag: int n } ? n : 1000;
        var r = await Ui.Busy(() => _s.Sys.Queries.RunSql(_s.User, sql, parameters, fetchLimit), "تشغيل SQL");
        if (r is null) { if (revision == tab.Revision) tab.Pane.SetStatus("تعذّر تشغيل SQL — راجع رسالة الخطأ."); return; }
        if (revision != tab.Revision || !_tabs.Contains(tab)) return;
        if (!tab.Pane.ShowClientResult(r)) return;
        ConfigurePane(tab, tab.Title);
        tab.Pane.ApplyColumnState(_viewStates.TryGetValue(tab.Key, out var st) ? st : null);
        _sqlPreview.Text = r.Sql;
        _lastSql = r.Sql;
        var ms = sw.ElapsedMilliseconds;
        tab.Pane.SetStatus($"{r.Rows.Count:N0} صف محمّل · {ms:N0} م.ث" + (r.Truncated ? $" · بلغ حد الجلب {fetchLimit:N0} (اقتُطع)" : ""));
        _status.Text = $"SQL — {r.Rows.Count:N0} صف في {ms:N0} م.ث";
        AppendLog($"تشغيل SQL حر: {r.Rows.Count} صف ({ms} م.ث)");
    }

    private void ConfigurePane(ResultTab tab, string name)
    {
        var clean = string.Concat(name.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch))).Trim();
        tab.Pane.DumpName = clean.Length > 0 ? clean : "نتيجة-استعلام";
        tab.Pane.ReportNote = tab.SqlMode
            ? "استعلام SQL حر للقراءة فقط"
            : ParametersSummary(tab.VisualQuery);
        tab.Pane.ExportGuard = () =>
        {
            if (tab.SqlMode)
            {
                _s.User.DemandAction(UserSession.ActionKeys.QueryRun, "تشغيل الاستعلامات");
                foreach (var tn in QueryService.ReferencedTables(tab.SqlText ?? ""))
                    if (_w.Design.Tables.FirstOrDefault(t => string.Equals(t.Name, tn, StringComparison.OrdinalIgnoreCase)) is { } tt)
                        _s.User.Demand(tt.Id, TablePermission.Export, tt.ToString());
                return true;
            }
            if (tab.VisualQuery is { } q) _s.Sys.Queries.DemandOutput(_s.User, q, true);
            return true;
        };
    }

    private string? ParametersSummary(QueryDef? q)
    {
        if (q is null || q.Parameters.Count == 0) return null;
        var parts = q.Parameters
            .Select(p => $"@{p.Name}={(_paramProviders.TryGetValue(p.Name.Trim().TrimStart('@'), out var get) ? get()?.ToString() : null) ?? p.DefaultValue ?? "(فارغ)"}")
            .ToList();
        return "المعلمات: " + string.Join("، ", parts);
    }

    private void ApplyVisualSort(ResultTab tab, int columnIndex, bool descending)
    {
        var q = tab.VisualQuery;
        if (q is null || columnIndex < 0 || columnIndex >= q.Columns.Count) return;
        var col = q.Columns[columnIndex];
        if (col.Operation is not null) { Ui.Info("أعمدة العمليات المحسوبة لا تُفرز من الترويسة. أضف فرزاً من المنشئ المرئي."); return; }
        _w.Change("فرز من ترويسة النتائج", () =>
        {
            q.Sort.Clear();
            q.Sort.Add(new QuerySort { Alias = col.Alias, Field = col.Field, Descending = descending });
        });
        BuildVisual();
        _ = RunTabAsync(tab, 0, tab.Pane.PageSize);
    }

    private async Task PreviewSqlAsync()
    {
        var q = Query;
        if (q is null) { Ui.Info("اختر استعلاماً أولاً."); return; }
        var tab = ActiveTab is { SqlMode: false } ? ActiveTab : EnsureResultTab(_ephemeral is not null ? "tbl:" + q.TableId : "q:" + q.Id, q.Name, isTable: _ephemeral is not null);
        if (tab is null) return;
        tab.VisualQuery = q;
        if (!TryCollectParameters(q, out var parameters, out var error)) { Ui.Error(error!); return; }
        var copy = Json.DeepClone(q);
        var r = await Ui.Busy(() => _s.Sys.Queries.RunPage(_s.User, copy, 0, 1, parameters), "معاينة SQL");
        if (r is null) return;
        _sqlPreview.Text = r.Sql;
        _lastSql = r.Sql;
        AppendLog("بُنيت معاينة SQL من المنشئ المرئي (صف واحد للمعاينة).");
    }

    private void OpenSqlInEditor()
    {
        if (string.IsNullOrWhiteSpace(_lastSql)) { Ui.Info("شغّل الاستعلام أو «معاينة SQL» أولاً لتوليد النص."); return; }
        _sqlEditor.SetText(_lastSql);
        _modeTabs.SelectedItem = _sqlTabItem;
        _sqlEditor.FocusEditor();
    }

    // ==================================================================== parameters

    private bool TryCollectParameters(QueryDef? q, out Dictionary<string, object?> values, out string? error)
    {
        values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = null;
        if (q is null) return true;
        foreach (var p in q.Parameters)
        {
            var key = p.Name.Trim().TrimStart('@');
            if (key.Length == 0) continue;
            object? v = _paramProviders.TryGetValue(key, out var get) ? get() : null;
            if ((v is null || v is string { Length: 0 }) && !string.IsNullOrEmpty(p.DefaultValue)) v = p.DefaultValue;
            if (p.Required && (v is null || v is string { Length: 0 }))
            {
                error = $"المعلمة المطلوبة «@{key}» بلا قيمة. حدّدها من تبويب «المعلمات» أو عيّن قيمة افتراضية.";
                return false;
            }
            values[key] = ConvertParameterValue(p, v);
        }
        return true;
    }

    private static object? ConvertParameterValue(QueryParameterDef p, object? v)
    {
        if (v is null) return null;
        return p.Type switch
        {
            "number" when v is string s && double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            "number" when v is string s2 && double.TryParse(s2, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.CurrentCulture, out var d2) => d2,
            "lookup" when v is string sl && long.TryParse(sl, out var l) => l,
            _ => v
        };
    }

    private void BuildParamsPanel()
    {
        _paramProviders.Clear();
        _paramsPanel.Children.Clear();
        _paramsPanel.Children.Add(Ui.Text("معلمات وقت التشغيل: تُربط دائماً كقيم SQL Parameters آمنة (لا تندمج في النص أبداً). في المنشئ المرئي استخدم @الاسم كقيمة شرط كاملة (مثل «يساوي @ItemName»)، وفي SQL الحر تُستخدم مباشرة مثل @ItemName مع LIKE.", 12, muted: true, wrap: true));
        var q = Query;
        if (q is null)
        {
            _paramsPanel.Children.Add(Ui.Text("اختر استعلاماً محفوظاً لتعريف معلماته.", 13, muted: true, wrap: true));
            return;
        }
        foreach (var p in q.Parameters.ToList())
        {
            var card = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var head = Ui.Row(
                Kit.Text(_w, "اسم المعلمة", () => p.Name, v => p.Name = v ?? "", after: BuildParamsPanel),
                Kit.Combo(_w, "نوع المعلمة", new[] { ("text", "نص"), ("number", "رقم"), ("date", "تاريخ"), ("choice", "قائمة"), ("lookup", "سجل مرتبط") },
                    () => p.Type, v => { p.Type = v; BuildParamsPanel(); }),
                Kit.Check(_w, "مطلوبة", () => p.Required, v => p.Required = v),
                Ui.Btn("🗑", () => { _w.Change("حذف معلمة", () => q.Parameters.Remove(p)); BuildParamsPanel(); }, tooltip: "حذف المعلمة"));
            head.Children.Insert(0, Ui.Text("@" + p.Name, 13, bold: true));
            card.Children.Add(head);
            card.Children.Add(Kit.Row("الوصف", Kit.Text(_w, "وصف المعلمة", () => p.Description, v => p.Description = v)));
            card.Children.Add(Kit.Row("القيمة الافتراضية", Kit.Text(_w, "القيمة الافتراضية", () => p.DefaultValue, v => p.DefaultValue = v)));
            if (p.Type == "choice")
                card.Children.Add(Kit.Row("الخيارات (افصل بفاصلة أو سطر)", Kit.Text(_w, "خيارات المعلمة", () => p.Choices, v => p.Choices = v, multiline: true)));
            if (p.Type == "lookup")
                card.Children.Add(Kit.Row("جدول السجلات", Kit.Combo(_w, "جدول ربط المعلمة", Kit.Tables(_w, allowNone: false), () => p.LookupTableId, v => { p.LookupTableId = v; BuildParamsPanel(); })));
            card.Children.Add(Kit.Row("قيمة التشغيل الحالية", ValueEditorFor(p)));
            _paramsPanel.Children.Add(new Border { Child = card, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6) });
        }
        _paramsPanel.Children.Add(Ui.Btn("＋ إضافة معلمة", () =>
        {
            _w.Change("إضافة معلمة", () => q.Parameters.Add(new QueryParameterDef { Name = "Param" + (q.Parameters.Count + 1), Type = "text" }));
            BuildParamsPanel();
        }));
    }

    private FrameworkElement ValueEditorFor(QueryParameterDef p)
    {
        var key = p.Name.Trim().TrimStart('@');
        switch (p.Type)
        {
            case "date":
            {
                var dp = new DatePicker { Width = 170 };
                if (DateTime.TryParse(p.DefaultValue, System.Globalization.CultureInfo.InvariantCulture, out var d0)) dp.SelectedDate = d0;
                _paramProviders[key] = () => dp.SelectedDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                return dp;
            }
            case "choice":
            {
                var options = (p.Choices ?? "").Split(new[] { '\n', '\r', ',', '،' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                var cb = new ComboBox { Width = 220, IsEditable = true, ItemsSource = options };
                if (!string.IsNullOrEmpty(p.DefaultValue)) cb.Text = p.DefaultValue;
                _paramProviders[key] = () => string.IsNullOrWhiteSpace(cb.Text) ? null : cb.Text.Trim();
                return cb;
            }
            case "lookup":
            {
                object? pickedId = long.TryParse(p.DefaultValue, out var did) ? did : null;
                var label = Ui.Text(pickedId is null ? "(لم يُختر سجل)" : $"id={pickedId}", 12.5);
                var btn = Ui.Btn("اختيار سجل…", () =>
                {
                    var t = p.LookupTableId is null ? null : _w.Design.Table(p.LookupTableId);
                    if (t is null) { Ui.Info("اختر جدول الربط أولاً."); return; }
                    var rows = _s.Sys.Records.List(_s.User, new RecordQuery { Table = t, Limit = 500, IncludeLookups = false })
                        .Rows;
                    var picked = Ui.Choose("اختيار سجل مرتبط", t.DisplayName, rows, r =>
                    {
                        var id = r.TryGetValue(SystemColumns.Id, out var v) ? Convert.ToString(v) : "?";
                        var disp = t.DisplayField is { } df && r.TryGetValue(df.Name, out var dv) ? FieldValues.Display(df, dv, _s.Sys.Context.Display) : "";
                        return $"#{id} {disp}".Trim();
                    });
                    if (picked is null) return;
                    pickedId = Convert.ToInt64(picked[SystemColumns.Id], System.Globalization.CultureInfo.InvariantCulture);
                    label.Text = $"id={pickedId}";
                });
                _paramProviders[key] = () => pickedId;
                return Ui.Row(btn, label);
            }
            default:
            {
                var tb = new TextBox { Width = 220, Text = p.DefaultValue ?? "" };
                Hint.SetText(tb, p.Type == "number" ? "رقم…" : "قيمة…");
                _paramProviders[key] = () => string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim();
                return tb;
            }
        }
    }

    // ==================================================================== SQL helpers

    private string SqlTemplateFor(QueryDef? q)
    {
        if (q?.Sql is { Length: > 0 } s) return s;
        var t = q is null ? null : _w.Design.Table(q.TableId);
        if (t is null) return "-- اكتب SELECT واحداً للقراءة فقط. القيم تُمرَّر بمعاملات مثل @ItemName.\nSELECT *\nLIMIT 1000";
        var cols = t.OrderedFields
            .Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.Signature))
            .Take(5).Select(f => Q(f.Name));
        return $"-- SQL حر للقراءة فقط (SELECT واحد بلا أي تعديل). تُربط القيم بمعاملات @Name.\nSELECT {string.Join(", ", cols)}\nFROM {Q(t.Name)}\nLIMIT 1000";
    }

    private void OnEditorEdited()
    {
        _caretStatus.Text = $"سطر {_sqlEditor.CaretLine} · عمود {_sqlEditor.CaretColumn}";
    }

    private IEnumerable<string> CompletionSuggestions(string token)
    {
        var design = _w.Design;
        var result = new List<string>();
        if (token.EndsWith('.'))
        {
            var prefix = token[..^1].Trim().Trim('"', '[', ']', '`');
            var table = design.Tables.FirstOrDefault(t => string.Equals(t.Name, prefix, StringComparison.OrdinalIgnoreCase) || string.Equals(t.DisplayName, prefix, StringComparison.OrdinalIgnoreCase));
            if (table is null && prefix == "t") table = Query is null ? null : design.Table(Query.TableId);
            if (table is not null)
            {
                result.Add("*");
                result.AddRange(table.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type)).Select(f => f.Name));
                result.Add(SystemColumns.Id);
                return result;
            }
            return result;
        }
        if (token.StartsWith('@'))
        {
            var q = Query;
            if (q is not null) result.AddRange(q.Parameters.Select(p => "@" + p.Name.Trim().TrimStart('@')));
            return result;
        }
        result.AddRange("SELECT FROM WHERE GROUP BY ORDER BY HAVING LIMIT OFFSET JOIN LEFT INNER RIGHT OUTER ON AS DISTINCT AND OR NOT IN IS NULL LIKE BETWEEN EXISTS CASE WHEN THEN ELSE END ASC DESC UNION ALL WITH COUNT SUM AVG MIN MAX CAST COALESCE".Split(' '));
        result.AddRange(design.Tables.Select(t => Q(t.Name)));
        if (Query is { } cur && design.Table(cur.TableId) is { } bt)
            result.AddRange(bt.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type)).Select(f => f.Name));
        return result;
    }

    private void ApplySqlToVisual()
    {
        var q = Query;
        if (q is null || _ephemeral is not null) { Ui.Info("اختر استعلاماً محفوظاً أولاً، ثم طبّق النص عليه."); return; }
        if (!TryBuildVisualFromSql(_sqlEditor.Sql, q, out var error))
        {
            Ui.Info($"لا يمكن تحويل هذا النص إلى المنشئ المرئي: {error}\nيبقى النص في المحرر كما هو (قابل للتشغيل والحفظ)، ولم تتغيّر إعدادات المنشئ المرئي.");
            return;
        }
        BuildVisual();
        _modeTabs.SelectedItem = _visualTabItem;
        Ui.Info("طُبّق SQL على المنشئ المرئي بنجاح. راجع الأعمدة والشروط ثم شغّل — نص SQL باقٍ في تبويبه دون مساس.");
    }

    private bool TryBuildVisualFromSql(string sql, QueryDef q, out string error)
    {
        error = "";
        var text = sql.Trim().TrimEnd(';').Trim();
        var m = Regex.Match(text, @"^\s*SELECT\s+(DISTINCT\s+)?(?<cols>.+?)\s+FROM\s+[""\[]?(?<tbl>[A-Za-z_][A-Za-z0-9_]*)[""\]]?(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) { error = "الصيغة المدعومة: SELECT [DISTINCT] أعمدة FROM جدول واحد…"; return false; }
        var table = _w.Design.Tables.FirstOrDefault(t => string.Equals(t.Name, m.Groups["tbl"].Value, StringComparison.OrdinalIgnoreCase));
        if (table is null) { error = $"الجدول «{m.Groups["tbl"].Value}» غير موجود في هذا النظام."; return false; }
        var rest = m.Groups["rest"].Value.Trim();
        if (Regex.IsMatch(rest, @"\b(JOIN|GROUP|HAVING|UNION|INTERSECT|EXCEPT)\b|\(", RegexOptions.IgnoreCase))
        { error = "النص يحتوي ربطاً أو تجميعاً أو أقواساً — هذه تُبنى من المنشئ المرئي بلوحات الربط والتجميع، ويبقى النص الحر كما هو في المحرر."; return false; }

        int? limit = null;
        var limitM = Regex.Match(rest, @"\bLIMIT\s+(?<n>\d+)\s*$", RegexOptions.IgnoreCase);
        if (limitM.Success) { limit = int.Parse(limitM.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture); rest = rest[..limitM.Index].Trim(); }
        var sorts = new List<QuerySort>();
        var orderM = Regex.Match(rest, @"\bORDER\s+BY\s+(?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (orderM.Success)
        {
            rest = rest[..orderM.Index].Trim();
            foreach (var part in SplitTopLevel(orderM.Groups["o"].Value, ','))
            {
                var seg = part.Trim();
                var desc = false;
                if (Regex.IsMatch(seg, @"\bDESC\s*$", RegexOptions.IgnoreCase)) { desc = true; seg = Regex.Replace(seg, @"\s*\bDESC\s*$", "", RegexOptions.IgnoreCase).Trim(); }
                else seg = Regex.Replace(seg, @"\s*\bASC\s*$", "", RegexOptions.IgnoreCase).Trim();
                var field = BareField(seg);
                if (!FieldOk(table, field)) { error = $"حقل الفرز «{seg}» غير معروف في «{table.DisplayName}»."; return false; }
                sorts.Add(new QuerySort { Alias = "t", Field = field, Descending = desc });
            }
        }
        var filters = new List<ConditionNode>();
        if (rest.Length > 0)
        {
            if (!rest.StartsWith("WHERE", StringComparison.OrdinalIgnoreCase)) { error = "بنية غير مدعومة بعد اسم الجدول."; return false; }
            var where = rest["WHERE".Length..].Trim();
            foreach (var condText in Regex.Split(where, @"\s+AND\s+", RegexOptions.IgnoreCase))
            {
                var cm = Regex.Match(condText.Trim(), @"^(?<f>[A-Za-z_][A-Za-z0-9_.]*|""[^""]+""|\[[^\]]+\])\s*(?<op><=|>=|!=|<>|=|>|<|LIKE)\s*(?<v>.+)$", RegexOptions.IgnoreCase);
                if (!cm.Success) { error = $"شرط غير مفهوم: «{condText.Trim()}»."; return false; }
                var field = BareField(cm.Groups["f"].Value);
                if (!FieldOk(table, field)) { error = $"حقل الشرط «{field}» غير معروف في «{table.DisplayName}»."; return false; }
                var raw = cm.Groups["v"].Value.Trim();
                var value = raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'' ? raw[1..^1].Replace("''", "'") : raw;
                var opText = cm.Groups["op"].Value.ToUpperInvariant();
                if (opText == "LIKE")
                {
                    value = value.Trim('%');
                    filters.Add(ConditionNode.Compare(field, CompareOp.Contains, value));
                }
                else
                {
                    var op = opText switch { "=" => CompareOp.Equals, "!=" or "<>" => CompareOp.NotEquals, ">" => CompareOp.GreaterThan, ">=" => CompareOp.GreaterOrEqual, "<" => CompareOp.LessThan, _ => CompareOp.LessOrEqual };
                    filters.Add(ConditionNode.Compare(field, op, value));
                }
            }
        }

        var columns = new List<QueryColumn>();
        foreach (var rawItem in SplitTopLevel(m.Groups["cols"].Value, ','))
        {
            var item = rawItem.Trim();
            if (item.Length == 0) continue;
            string? caption = null;
            var asM = Regex.Match(item, @"^(?<e>.+?)\s+AS\s+(?<a>[A-Za-z_][A-Za-z0-9_]*)$", RegexOptions.IgnoreCase);
            if (asM.Success) { item = asM.Groups["e"].Value.Trim(); caption = asM.Groups["a"].Value; }
            if (item == "*" || item.EndsWith(".*", StringComparison.Ordinal))
            {
                foreach (var f in table.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.Signature)))
                    columns.Add(new QueryColumn { Alias = "t", Field = f.Name });
                continue;
            }
            var aggM = Regex.Match(item, @"^(?<fn>COUNT|SUM|AVG|MIN|MAX)\s*\(\s*(?<arg>DISTINCT\s+)?(?<f>[^)]+)\)$", RegexOptions.IgnoreCase);
            if (aggM.Success)
            {
                var fn = aggM.Groups["fn"].Value.ToUpperInvariant();
                var arg = aggM.Groups["f"].Value.Trim();
                var field = arg == "*" ? SystemColumns.Id : BareField(arg);
                if (arg != "*" && !FieldOk(table, field)) { error = $"حقل التجميع «{arg}» غير معروف."; return false; }
                var agg = fn switch { "COUNT" => aggM.Groups["arg"].Success ? QueryAggregate.CountDistinct : QueryAggregate.Count, "SUM" => QueryAggregate.Sum, "AVG" => QueryAggregate.Avg, "MIN" => QueryAggregate.Min, _ => QueryAggregate.Max };
                columns.Add(new QueryColumn { Alias = "t", Field = field, Aggregate = agg, Caption = caption });
                continue;
            }
            var f2 = BareField(item);
            if (!FieldOk(table, f2)) { error = $"العمود «{item}» غير معروف في «{table.DisplayName}»."; return false; }
            columns.Add(new QueryColumn { Alias = "t", Field = f2, Caption = caption });
        }
        if (columns.Count == 0) { error = "لم تُبنَ أعمدة."; return false; }

        var distinct = m.Groups[1].Success;
        _w.Change("تطبيق SQL على المنشئ المرئي", () =>
        {
            q.TableId = table.Id;
            q.Distinct = distinct;
            q.Joins.Clear();
            q.Columns.Clear();
            q.Columns.AddRange(columns);
            q.Filters.Clear();
            if (filters.Count > 0) q.Filters["t"] = filters.Count == 1 ? filters[0] : ConditionNode.All([.. filters]);
            q.Sort.Clear();
            q.Sort.AddRange(sorts);
            if (limit is { } lim) q.Limit = Math.Clamp(lim, 1, Engines.Records.QueryService.MaxRows);
            q.Having = null;
            q.FilterOperation = null;
        });
        return true;
    }

    private static string BareField(string s)
    {
        var t = s.Trim().Trim('"', '[', ']', '`');
        var dot = t.LastIndexOf('.');
        return dot >= 0 ? t[(dot + 1)..].Trim().Trim('"', '[', ']', '`') : t;
    }

    private static bool FieldOk(TableDef t, string field) =>
        SystemColumns.All.Any(c => string.Equals(c, field, StringComparison.OrdinalIgnoreCase)) || t.Field(field) is not null;

    private static List<string> SplitTopLevel(string s, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        var inString = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (inString) { if (ch == '\'') inString = false; continue; }
            if (ch == '\'') inString = true;
            else if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (ch == separator && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        parts.Add(s[start..]);
        return parts;
    }

    // ==================================================================== view state persistence

    private string ViewStatePath => Path.Combine(_s.Sys.Context.Root, "Layouts", "query-views.json");

    private void LoadViewStates()
    {
        try
        {
            if (File.Exists(ViewStatePath))
                _viewStates = Json.Deserialize<Dictionary<string, ColumnViewState>>(File.ReadAllText(ViewStatePath));
        }
        catch { /* corrupt view-state file: start empty rather than block the studio */ }
    }

    private void ScheduleViewStateSave() { _viewSaveTimer.Stop(); _viewSaveTimer.Start(); }

    private void SaveViewStates()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewStatePath)!);
            File.WriteAllText(ViewStatePath, Json.Serialize(_viewStates, false), new UTF8Encoding(false));
        }
        catch { /* view preferences are best-effort; never fail the studio for them */ }
    }

    // ==================================================================== visual builder (carried over from the original designer)

    private Dictionary<string, TableDef> Aliases(QueryDef q)
    {
        var map = new Dictionary<string, TableDef>();
        if (_w.Design.Table(q.TableId) is { } bt) map["t"] = bt;
        foreach (var j in q.Joins) if (_w.Design.Table(j.TableId) is { } jt) map[j.Alias] = jt;
        return map;
    }

    private static string AliasLabel(string alias, TableDef t) => alias == "t" ? $"{t.DisplayName} (أساسي)" : $"{t.DisplayName} [{alias}]";

    private void BuildVisual()
    {
        _visualPanel.Children.Clear();
        _visualPanel.Children.Add(Ui.Text("هذا القسم يبني الاستعلامات ويربط الجداول بحقول علاقات موجودة. تعريف العلاقات نفسها (الجداول المرتبطة وإجراءات الحذف) يتم من «استوديو العلاقات»..SQL الحر في تبويب «محرر SQL»..", 12, muted: true, wrap: true));
        if (Query is not { } q) { _visualPanel.Children.Add(Ui.Text("أنشئ استعلاماً لربط عدة جداول عبر حقول العلاقة واستخراج بيانات مجمعة، أو افتح جدولاً من المستكشف لعرض سجلاته الحقيقية وتحريرها.", 13, muted: true, wrap: true)); return; }
        var aliases = Aliases(q);
        _visualPanel.Children.Add(Kit.Row("اسم الاستعلام", Kit.Text(_w, "اسم الاستعلام", () => q.Name, v => q.Name = v ?? q.Name, after: RefreshSavedList)));
        _visualPanel.Children.Add(Kit.Row("الوصف", Kit.Text(_w, "وصف الاستعلام", () => q.Description, v => q.Description = v, multiline: true)));
        _visualPanel.Children.Add(Kit.Row("التصنيف", Kit.Text(_w, "تصنيف الاستعلام", () => q.Category, v => q.Category = v)));
        _visualPanel.Children.Add(Kit.Row("الوسوم (افصل بفاصلة)", Kit.Text(_w, "وسوم الاستعلام", () => string.Join("، ", q.Tags), v => q.Tags = (v ?? "").Split(['،', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(), after: RefreshSavedList)));
        _visualPanel.Children.Add(Kit.Check(_w, "مفضلة ★", () => q.Favorite, v => q.Favorite = v, RefreshSavedList));
        _visualPanel.Children.Add(Kit.Row("الجدول الأساسي", Kit.Combo(_w, "الجدول الأساسي", Kit.Tables(_w, allowNone: false), () => q.TableId, v => { q.TableId = v ?? q.TableId; q.Joins.Clear(); q.Columns.RemoveAll(c => c.Alias != "t"); q.Filters.Clear(); }, BuildVisual)));

        // ---------------- joins
        _visualPanel.Children.Add(Ui.Text("الربط بين الجداول", 15, bold: true));
        foreach (var j in q.Joins.ToList())
        {
            var from = aliases.GetValueOrDefault(j.FromAlias); var to = aliases.GetValueOrDefault(j.Alias);
            var rel = from?.Field(j.RelationFieldId) ?? to?.Field(j.RelationFieldId);
            var text = $"{(j.Kind == JoinKind.Inner ? "⨝ مطابق" : "⟕ مع الكل")}: {(from is null ? "⚠" : AliasLabel(j.FromAlias, from))} ← {(to is null ? "⚠" : AliasLabel(j.Alias, to))} عبر «{rel?.DisplayName ?? "⚠"}»";
            var kind = Ui.Btn("⇆", () => _w.Change("نوع الربط", () => j.Kind = j.Kind == JoinKind.Left ? JoinKind.Inner : JoinKind.Left), tooltip: "تبديل: مع الكل (LEFT) / المطابق فقط (INNER)");
            var del = Ui.Btn("🗑", () => _w.Change("حذف ربط", () =>
            {
                var removed = new HashSet<string> { j.Alias };
                bool changed; do { changed = false; foreach (var x in q.Joins.Where(x => removed.Contains(x.FromAlias) && removed.Add(x.Alias))) changed = true; } while (changed);
                q.Joins.RemoveAll(x => removed.Contains(x.Alias));
                q.Columns.RemoveAll(c => removed.Contains(c.Alias)); q.Sort.RemoveAll(s => removed.Contains(s.Alias));
                foreach (var a in removed) q.Filters.Remove(a);
            }));
            var row = Kit.Tools(kind, del, Ui.Text(text, 12.5, wrap: true));
            kind.Click += (_, _) => BuildVisual(); del.Click += (_, _) => BuildVisual();
            _visualPanel.Children.Add(row);
        }
        _visualPanel.Children.Add(Ui.Btn("＋ ربط جدول", () => AddJoin(q, aliases)));

        // ---------------- columns
        _visualPanel.Children.Add(Ui.Text("الأعمدة", 15, bold: true));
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
            foreach (var (v, l) in new[] { (QueryAggregate.None, aggregating ? "تجميع حسب" : "القيمة"), (QueryAggregate.Count, "عدد"), (QueryAggregate.CountDistinct, "عدد فريد"), (QueryAggregate.Sum, "مجموع"), (QueryAggregate.Avg, "متوسط"), (QueryAggregate.Min, "أدنى"), (QueryAggregate.Max, "أعلى") })
                agg.Items.Add(new ComboBoxItem { Content = l, Tag = v, IsSelected = c.Aggregate == v });
            agg.SelectionChanged += (_, _) => { if (agg.SelectedItem is ComboBoxItem { Tag: QueryAggregate a } && a != c.Aggregate) { _w.Change("تجميع عمود", () => c.Aggregate = a); BuildVisual(); } };
            var up = Ui.Btn("▲", () => { _w.Change("ترتيب الأعمدة", () => Kit.Move(q.Columns, c, -1)); BuildVisual(); });
            var del = Ui.Btn("🗑", () => { _w.Change("حذف عمود", () => q.Columns.Remove(c)); BuildVisual(); });
            var caption = Kit.Text(_w, "عنوان العمود", () => c.Caption, v => c.Caption = v);
            caption.Width = 140; caption.ToolTip = "عنوان العمود في النتيجة (اختياري)";
            if (c.Operation != null)
            {
                _visualPanel.Children.Add(Kit.Tools(up, del, caption, ProjectionPicker.Editor(_w, "عملية العمود", c.Operation,
                    sources, v => c.Operation = v, BuildVisual, removable: false)));
                continue;
            }
            _visualPanel.Children.Add(Kit.Tools(up, del, agg, caption, Ui.Text(label, 12.5, wrap: true)));
        }
        _visualPanel.Children.Add(Kit.Tools(Ui.Btn("＋ عمود", () => AddColumn(q, aliases)), Ui.Btn("＋ عمود عملية", () =>
        {
            if (ProjectionPicker.Pick(_w, "حساب من أعمدة الناتج", sources) is not { } binding) return;
            _w.Change("إضافة عمود عملية", () => q.Columns.Add(new QueryColumn { Operation = binding, Caption = binding.Output }));
            BuildVisual();
        })));

        // ---------------- filters
        _visualPanel.Children.Add(Ui.Text("التصفية", 15, bold: true));
        _visualPanel.Children.Add(ProjectionPicker.Editor(_w, "تصفية الناتج بعملية منطقية قبل الحد", q.FilterOperation,
            sources, v => q.FilterOperation = v, BuildVisual));
        foreach (var (alias, t) in aliases)
        {
            q.Filters.TryGetValue(alias, out var cond);
            var a = alias; var tt = t;
            _visualPanel.Children.Add(Ui.Row(Ui.Btn("✎", () =>
            {
                var res = Runtime.FilterDialog.Edit(_w.S, tt, cond, "تصفية " + tt.DisplayName);
                if (!res.Accepted) return;
                _w.Change("تصفية الاستعلام", () => { if (res.Filter is null or { IsEmptyGroup: true }) q.Filters.Remove(a); else q.Filters[a] = res.Filter; });
                BuildVisual();
            }), Ui.Text($"{AliasLabel(alias, t)}: {LogicKit.Describe(cond, t)}", 12.5, wrap: true)));
        }

        _visualPanel.Children.Add(Ui.Text("شروط متقدمة: يساوي/لا يساوي/أكبر/أصغر/يحتوي/يبدأ/ينتهي/بين قيمتين/ضمن قائمة/فارغ/نطاق تاريخ — من محرر التصفية أعلاه، وقيمها تمرَّر كمعاملات. لاستخدام معلمة اكتب @الاسم كقيمة شرط كاملة.", 12, muted: true, wrap: true));
        _visualPanel.Children.Add(Kit.Check(_w, "إزالة الصفوف المكررة (DISTINCT)", () => q.Distinct, v => q.Distinct = v, BuildVisual));
        if (aggregating || q.Having != null)
        {
            var having = Kit.Tools(Ui.Btn("شرط بعد التجميع", () => EditHaving(q)), Ui.Btn("مسح الشرط", () => { _w.Change("مسح HAVING", () => q.Having = null); BuildVisual(); }));
            _visualPanel.Children.Add(having);
            if (q.Having != null) _visualPanel.Children.Add(Ui.Text(Core.Expressions.ConditionEvaluator.Describe(q.Having, n => n), 12, wrap: true));
        }
        // ---------------- sort & limit
        _visualPanel.Children.Add(Ui.Text("الفرز والحد", 15, bold: true));
        foreach (var s in q.Sort.ToList())
        {
            var t = aliases.GetValueOrDefault(s.Alias);
            var dir = Ui.Btn(s.Descending ? "↓ تنازلي" : "↑ تصاعدي", () => { _w.Change("اتجاه الفرز", () => s.Descending = !s.Descending); BuildVisual(); });
            var del = Ui.Btn("🗑", () => { _w.Change("حذف فرز", () => q.Sort.Remove(s)); BuildVisual(); });
            _visualPanel.Children.Add(Kit.Tools(dir, del, Ui.Text($"{(t is null ? "⚠" : AliasLabel(s.Alias, t))} ← {t?.Field(s.Field)?.DisplayName ?? s.Field}", 12.5)));
        }
        _visualPanel.Children.Add(Ui.Btn("＋ فرز", () => AddSort(q, aliases)));
        _visualPanel.Children.Add(Kit.Row("الحد الأقصى للصفوف", Kit.Number(_w, "حد الصفوف", () => (double?)q.Limit, v => q.Limit = (int)Math.Clamp(v ?? 1000, 1, Engines.Records.QueryService.MaxRows))));
        _visualPanel.Children.Add(Kit.Check(_w, "تضمين السجلات المؤرشفة", () => q.IncludeArchived, v => q.IncludeArchived = v));
    }

    private (string Alias, TableDef Table)? PickAlias(QueryDef q, Dictionary<string, TableDef> aliases, string title) =>
        aliases.Count == 1 ? (aliases.First().Key, aliases.First().Value)
        : Ui.Choose(title, "الجدول:", aliases.Select(kv => new AliasItem(kv.Key, kv.Value)).ToList(), x => AliasLabel(x.Alias, x.Table)) is { } it ? (it.Alias, it.Table) : null;

    private sealed record AliasItem(string Alias, TableDef Table);
    private sealed record LinkOption(string FromAlias, TableDef Target, FieldDef Field, bool Reverse, string Label);

    private void AddJoin(QueryDef q, Dictionary<string, TableDef> aliases)
    {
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
        BuildVisual();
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
        BuildVisual();
    }

    private void AddSort(QueryDef q, Dictionary<string, TableDef> aliases)
    {
        if (PickAlias(q, aliases, "فرز") is not { } a) return;
        var f = Ui.Choose("فرز", "الحقل:", a.Table.OrderedFields.Where(x => FieldTypeInfo.HasColumn(x.Type) && x.Type is not (FieldType.Secret or FieldType.Signature)).Select(x => new FieldItem(x.Name, x.DisplayName)).ToList(), x => x.Label);
        if (f is null) return;
        _w.Change("إضافة فرز", () => q.Sort.Add(new QuerySort { Alias = a.Alias, Field = f.Name }));
        BuildVisual();
    }

    private sealed record FieldItem(string Name, string Label);

    private void EditHaving(QueryDef q)
    {
        var fields = q.Columns.Where(c => c.Operation == null && c.Aggregate != QueryAggregate.None && q.Columns.Count(x => x.Operation == null && string.Equals(x.Field, c.Field, StringComparison.OrdinalIgnoreCase)) == 1).ToList();
        if (fields.Count == 0) { Ui.Info("اختر عموداً تجميعياً غير مكرر في المخرجات أولاً."); return; }
        var dialog = new FormDialog("شرط بعد التجميع (HAVING)");
        var field = dialog.Add("العمود", new ComboBox { ItemsSource = fields.Select(c => new Core.Ui.ActionOption(c.Field, $"{c.Caption ?? c.Field} · {c.Aggregate}")).ToList(), SelectedIndex = 0 });
        var ops = new[] { CompareOp.Equals, CompareOp.NotEquals, CompareOp.GreaterThan, CompareOp.GreaterOrEqual, CompareOp.LessThan, CompareOp.LessOrEqual };
        var op = dialog.Add("المقارنة", new ComboBox { ItemsSource = ops.Select(o => ConditionNode.ArabicOps[o]).ToList(), SelectedIndex = 2 });
        var value = dialog.Add("القيمة", new TextBox());
        var append = dialog.Add("", new CheckBox { Content = "إضافة للشرط السابق (و)", IsChecked = q.Having != null, IsEnabled = q.Having != null });
        dialog.Validate = () => string.IsNullOrWhiteSpace(value.Text) ? "أدخل قيمة." : null;
        if (dialog.ShowDialog() != true) return;
        var node = ConditionNode.Compare(fields[field.SelectedIndex].Field, ops[op.SelectedIndex], value.Text.Trim());
        _w.Change("تصفية التجميع", () => q.Having = append.IsChecked == true && q.Having != null ? ConditionNode.All(q.Having, node) : node);
        BuildVisual();
    }

    // kept for section-host compatibility (other sections expose Open(id) similarly)
    public void Open(string id) { PersistEditorSql(); SelectSaved(id); }
}

}
-host compatibility (other sections expose Open(id) similarly)
    public void Open(string id) { PersistEditorSql(); SelectSaved(id); }
}
