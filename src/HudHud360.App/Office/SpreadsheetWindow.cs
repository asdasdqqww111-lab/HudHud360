using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Office.Formulas;
using HudHud360.Office.Sheets;
using HudHud360.Security;

namespace HudHud360.App.Office;

/// <summary>Display state of one cell for binding.</summary>
public sealed class CellVm
{
    public string Text { get; init; } = "";
    public FontWeight Weight { get; init; } = FontWeights.Normal;
    public FontStyle Style { get; init; } = FontStyles.Normal;
    public TextAlignment Align { get; init; } = TextAlignment.Left;
    public Brush? Fill { get; init; }
    public Brush? Fore { get; init; }
    public TextDecorationCollection? Decorations { get; init; }
    public double Size { get; init; } = 13;
    public FontFamily? Family { get; init; }
    public TextWrapping Wrap { get; init; } = TextWrapping.NoWrap;
    public VerticalAlignment VAlign { get; init; } = VerticalAlignment.Center;
    public Thickness Border { get; init; }
    public Brush? BorderBrush { get; init; }
    public string? Note { get; init; }
    public Visibility NoteMark => Note is null ? Visibility.Collapsed : Visibility.Visible;
    public static readonly CellVm Empty = new();
}

/// <summary>One grid row; the indexer returns the display state of column i (bound as "[i]").</summary>
public sealed class SheetRowVm(SpreadsheetWindow owner, int row) : INotifyPropertyChanged
{
    public int Row { get; } = row;
    public CellVm this[int col] => owner.CellView(Row, col);
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
}

/// <summary>Grid column that renders a CellVm (text, font, colors, borders, note marker). Editing goes through the formula bar.</summary>
public sealed class SheetColumn : DataGridColumn
{
    public int Index { get; init; }
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var p = $"[{Index}].";
        var tb = new TextBlock { Padding = new Thickness(4, 1, 4, 1) };
        tb.SetBinding(TextBlock.TextProperty, new Binding(p + nameof(CellVm.Text)));
        tb.SetBinding(TextBlock.FontWeightProperty, new Binding(p + nameof(CellVm.Weight)));
        tb.SetBinding(TextBlock.FontStyleProperty, new Binding(p + nameof(CellVm.Style)));
        tb.SetBinding(TextBlock.TextAlignmentProperty, new Binding(p + nameof(CellVm.Align)));
        tb.SetBinding(TextBlock.ForegroundProperty, new Binding(p + nameof(CellVm.Fore)) { TargetNullValue = DependencyProperty.UnsetValue });
        tb.SetBinding(TextBlock.TextDecorationsProperty, new Binding(p + nameof(CellVm.Decorations)));
        tb.SetBinding(TextBlock.FontSizeProperty, new Binding(p + nameof(CellVm.Size)));
        tb.SetBinding(TextBlock.FontFamilyProperty, new Binding(p + nameof(CellVm.Family)) { TargetNullValue = DependencyProperty.UnsetValue });
        tb.SetBinding(TextBlock.TextWrappingProperty, new Binding(p + nameof(CellVm.Wrap)));
        tb.SetBinding(FrameworkElement.VerticalAlignmentProperty, new Binding(p + nameof(CellVm.VAlign)));
        var mark = new Polygon { Points = [new Point(0, 0), new Point(7, 0), new Point(7, 7)], HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, ToolTip = "تعليق" };
        mark.SetResourceReference(Shape.FillProperty, "Hh.Danger");
        mark.SetBinding(UIElement.VisibilityProperty, new Binding(p + nameof(CellVm.NoteMark)));
        var grid = new Grid();
        grid.Children.Add(tb); grid.Children.Add(mark);
        var border = new Border { Child = grid };
        border.SetBinding(Border.BackgroundProperty, new Binding(p + nameof(CellVm.Fill)));
        border.SetBinding(Border.BorderThicknessProperty, new Binding(p + nameof(CellVm.Border)));
        border.SetBinding(Border.BorderBrushProperty, new Binding(p + nameof(CellVm.BorderBrush)));
        border.SetBinding(FrameworkElement.ToolTipProperty, new Binding(p + nameof(CellVm.Note)));
        return border;
    }
    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}

/// <summary>
/// Spreadsheet editor: virtualized grid, formula bar (Excel syntax, whitelisted functions), multiple sheets, cell styles and borders,
/// merge, freeze panes, hidden rows/columns, sort/filter, find/replace, conditional formatting, data validation, protection, notes,
/// charts, pivot tables, page setup/print, copy/paste (TSV, compatible with Excel), fill-down, XLSX import/export with a
/// compatibility report, and saving to the system's Office store.
/// </summary>
public sealed partial class SpreadsheetWindow : HhWindow
{
    private readonly SystemSession _s;
    private string? _id;
    private string _name;
    private Workbook _wb;
    private Sheet _sheet;
    private readonly DataGrid _grid;
    private readonly DataGrid _frozenGrid;
    private readonly TextBox _formula = new() { FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Consolas, Segoe UI"), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _nameBox = new() { Width = 90, FlowDirection = FlowDirection.LeftToRight, ToolTip = "اسم الخلية – اكتب مرجعاً (مثل C12) ثم Enter للانتقال" };
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);
    private readonly TextBlock _flags = Ui.Text("", 12, muted: true);
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly List<SheetRowVm> _rows = [];
    private List<SheetRowVm> _view = [];
    private List<SheetRowVm> _frozenView = [];
    private readonly bool _canEdit;
    private bool _dirty;
    private CellRef _cur = new(0, 0);
    private int _rowCount, _colCount;
    private readonly CultureInfo _culture;
    private const double DefaultColPx = 90;

    public SpreadsheetWindow(SystemSession s, string? id, string name, Workbook wb) : base("جدول: " + name, 1280, 820)
    {
        _s = s; _id = id; _name = name; _wb = wb; _sheet = wb.Sheets[0];
        _canEdit = s.User.CanRunAction(UserSession.ActionKeys.OfficeEdit);
        _culture = s.Sys.Context.Display.NumberCulture;
        _grid = NewGrid();
        _frozenGrid = NewGrid();
        _frozenGrid.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _frozenGrid.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _frozenGrid.BorderThickness = new Thickness(0, 0, 0, 2);
        _frozenGrid.Visibility = Visibility.Collapsed;
        _grid.Loaded += (_, _) => SyncScroll();
        _formula.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); Move(1, 0); e.Handled = true; }
            else if (e.Key == Key.Tab) { Commit(); Move(0, 1); e.Handled = true; }
            else if (e.Key == Key.Escape) { _formula.Text = _wb.GetInput(_sheet, _cur) ?? ""; FocusGrid(); e.Handled = true; }
        };
        _formula.IsReadOnly = !_canEdit;
        _nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (CellRef.TryParse(_nameBox.Text.Trim(), out var r)) { EnsureSize(r.Row + 1, r.Col + 1); Select(r); FocusGrid(); }
            else if (CellRange.TryParse(_nameBox.Text.Trim(), out var range)) { EnsureSize(range.Bottom + 1, range.Right + 1); SelectRange(range); FocusGrid(); }
            else _nameBox.Text = _cur.ToString();
            e.Handled = true;
        };

        Content = BuildLayout();
        LoadSheet(_sheet);
        Closing += (_, e) =>
        {
            if (!_dirty || !_canEdit) return;
            var c = Ui.Choose("تغييرات غير محفوظة", $"حفظ التغييرات على «{_name}»؟", ["حفظ", "تجاهل التغييرات", "إلغاء"], x => x);
            if (c == "حفظ") { if (!Save()) e.Cancel = true; }
            else if (c != "تجاهل التغييرات") e.Cancel = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (e.Key == Key.S && ctrl) { Ui.Run(() => Save(), "حفظ"); e.Handled = true; }
            else if (e.Key == Key.F && ctrl) { Ui.Run(() => ShowFind(false), "بحث"); e.Handled = true; }
            else if (e.Key == Key.H && ctrl) { Ui.Run(() => ShowFind(true), "استبدال"); e.Handled = true; }
            else if (e.Key == Key.P && ctrl) { Ui.Run(Print, "طباعة"); e.Handled = true; }
        };
    }

    private DataGrid NewGrid()
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeColumns = true,
            CanUserResizeRows = false, HeadersVisibility = DataGridHeadersVisibility.All, RowHeaderWidth = 44, GridLinesVisibility = DataGridGridLinesVisibility.All,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, MinRowHeight = 32, FontSize = 13
        };
        VirtualizingPanel.SetVirtualizationMode(g, VirtualizationMode.Recycling);
        g.LoadingRow += (_, e) =>
        {
            var row = ((SheetRowVm)e.Row.Item).Row;
            e.Row.Header = row + 1;
            e.Row.Height = _sheet.RowHeights.TryGetValue(row, out var h) ? Math.Max(8, h * 4 / 3) : double.NaN;
            e.Row.MinHeight = double.IsNaN(e.Row.Height) ? 26 : 8;
        };
        g.CurrentCellChanged += (_, _) => OnCurrentCell(g);
        g.PreviewTextInput += GridTextInput;
        g.PreviewKeyDown += GridKeyDown;
        g.PreviewMouseDown += (_, _) => (g == _grid ? _frozenGrid : _grid).SelectedCells.Clear();
        return g;
    }

    private void SyncScroll()
    {
        if (FindChild<ScrollViewer>(_grid) is not { } main) return;
        main.ScrollChanged += (_, e) =>
        {
            if (e.HorizontalChange != 0 && FindChild<ScrollViewer>(_frozenGrid) is { } top) top.ScrollToHorizontalOffset(e.HorizontalOffset);
            // Logical scroll extent: the frozen header grid follows the main grid's horizontal offset only;
            // its vertical extent stays 0 so it can never show a phantom scrollbar or offset rows.
            if (FindChild<ScrollViewer>(_frozenGrid) is { } fg && fg.ScrollableHeight > 0) fg.ScrollToVerticalOffset(0);
        };
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    private FrameworkElement BuildLayout()
    {
        Button B(string t, Action a, string tip, bool edit = true) { var b = Ui.Btn(t, a, tooltip: tip); b.IsEnabled = !edit || _canEdit; b.Padding = new Thickness(8, 3, 8, 3); return b; }
        // Strikethrough uses a real TextDecoration (not the S+U+0336 combining character).
        var strike = B("S", () => StyleSel(st => st.Strike = !st.Strike), "يتوسطه خط");
        strike.Content = new TextBlock { Text = "S", TextDecorations = TextDecorations.Strikethrough, VerticalAlignment = VerticalAlignment.Center };
        // Two-row toolbar: row 1 = file & cell actions; row 2 = fonts & formatting combos (all with defaults).
        var toolbar = new StackPanel { Margin = new Thickness(8, 6, 8, 2) };
        var row1 = new WrapPanel();
        var row2 = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var el in new UIElement[]
        {
            B("💾 حفظ", () => Save(), "حفظ (Ctrl+S)"),
            B("⬇ تصدير XLSX", ExportXlsx, "تصدير ملف Excel مع تقرير التوافق", edit: false),
            B("⬆ استيراد XLSX", ImportXlsx, "استيراد ملف Excel (معاينة وتقرير توافق قبل الاستبدال)"),
            B("🖨 طباعة", Print, "طباعة / PDF حسب إعداد الصفحة (Ctrl+P)", edit: false),
            Sep(),
            B("⊞ دمج", MergeSelection, "دمج الخلايا المحددة / إلغاء الدمج"),
            B("∑", AutoSum, "جمع تلقائي أسفل التحديد"),
            B("ƒx", InsertFunction, "إدراج دالة"),
            B("⤓ تعبئة", FillDown, "نسخ الخلية الأولى في التحديد إلى بقية الخلايا مع تعديل المراجع النسبية (Ctrl+D)"),
            B("✕ مسح", ClearSelection, "مسح محتوى التحديد (Delete)"),
        }) row1.Children.Add(el);
        foreach (var el in new UIElement[]
        {
            B("B", () => StyleSel(st => st.Bold = !st.Bold), "عريض (Ctrl+B)"),
            B("I", () => StyleSel(st => st.Italic = !st.Italic), "مائل (Ctrl+I)"),
            B("U", () => StyleSel(st => st.Underline = !st.Underline), "تسطير (Ctrl+U)"),
            strike,
            FontCombo(),
            FontSizeCombo(),
            Sep(),
            B("⇤", () => StyleSel(st => st.Align = "start"), "محاذاة لبداية السطر"),
            B("↔", () => StyleSel(st => st.Align = "center"), "توسيط"),
            B("⇥", () => StyleSel(st => st.Align = "end"), "محاذاة لنهاية السطر"),
            B("↵", () => StyleSel(st => st.Wrap = !st.Wrap), "التفاف النص"),
            Sep(),
            FormatCombo(),
            FillCombo(),
            ColorCombo(),
            BorderCombo(),
        }) row2.Children.Add(el);
        toolbar.Children.Add(row1);
        toolbar.Children.Add(row2);

        var menus = new WrapPanel { Margin = new Thickness(8, 0, 8, 4) };
        foreach (var el in new UIElement[]
        {
            Menu("الصفوف والأعمدة ▾",
                ("إدراج صفوف فوق التحديد", () => Structure(true, true), true),
                ("حذف صفوف التحديد", () => Structure(true, false), true),
                ("إدراج أعمدة قبل التحديد", () => Structure(false, true), true),
                ("حذف أعمدة التحديد", () => Structure(false, false), true),
                ("-", () => { }, false),
                ("إخفاء الصفوف المحددة", () => HideSel(true, true), true),
                ("إخفاء الأعمدة المحددة", () => HideSel(false, true), true),
                ("إظهار كل الصفوف والأعمدة", ShowAll, true),
                ("-", () => { }, false),
                ("ارتفاع الصف…", SetRowHeight, true),
                ("عرض العمود…", SetColWidth, true),
                ("ملاءمة عرض العمود تلقائيًا", AutoFitColumns, true),
                ("＋ 200 صف", () => EnsureSize(_rowCount + 200, _colCount), false),
                ("＋ 10 أعمدة", () => EnsureSize(_rowCount, _colCount + 10), false)),
            Menu("البيانات ▾",
                ("فرز…", SortDialog, true),
                ("فرز تصاعدي حسب العمود الحالي", () => QuickSort(true), true),
                ("فرز تنازلي حسب العمود الحالي", () => QuickSort(false), true),
                ("-", () => { }, false),
                ("تشغيل/إيقاف التصفية", ToggleFilter, true),
                ("تصفية العمود الحالي…", FilterColumnDialog, true),
                ("مسح معايير التصفية", ClearFilterCriteria, true),
                ("-", () => { }, false),
                ("التحقق من البيانات…", ValidationDialog, true),
                ("إظهار الخلايا المخالفة للتحقق", ShowInvalid, false),
                ("-", () => { }, false),
                ("بحث… (Ctrl+F)", () => ShowFind(false), false),
                ("استبدال… (Ctrl+H)", () => ShowFind(true), true)),
            Menu("التنسيق الشرطي ▾",
                ("قاعدة جديدة للتحديد…", ConditionalDialog, true),
                ("إدارة القواعد…", ManageRules, true)),
            Menu("إدراج ▾",
                ("رسم بياني من التحديد…", ChartDialog, true),
                ("الرسوم البيانية في الورقة…", ChartsList, false),
                ("-", () => { }, false),
                ("جدول محوري من التحديد…", PivotDialog, true),
                ("تحديث الجداول المحورية", RefreshPivots, true),
                ("-", () => { }, false),
                ("ملاحظة على الخلية…", EditNote, true),
                ("حذف الملاحظة", () => SetNote(null), true)),
            Menu("عرض ▾",
                ("تجميد الصفوف والأعمدة قبل الخلية الحالية", () => FreezeAt(_cur.Row, _cur.Col), true),
                ("تجميد الصف الأول", () => FreezeAt(1, 0), true),
                ("تجميد العمود الأول", () => FreezeAt(0, 1), true),
                ("إلغاء التجميد", () => FreezeAt(0, 0), true),
                ("-", () => { }, false),
                ("إظهار/إخفاء خطوط الشبكة", ToggleGridlines, false),
                ("تبديل اتجاه الورقة", ToggleDirection, true)),
            Menu("الصفحة والحماية ▾",
                ("إعداد الصفحة…", PageSetupDialog, true),
                ("تعيين التحديد كنطاق طباعة", SetPrintArea, true),
                ("-", () => { }, false),
                ("حماية الورقة…", ProtectDialog, true),
                ("إلغاء حماية الورقة…", UnprotectDialog, true),
                ("تبديل قفل الخلايا المحددة", ToggleLock, true)),
        }) menus.Children.Add(el);

        var fx = Ui.Text("ƒx", 14, true); fx.Margin = new Thickness(8, 0, 8, 0);
        fx.ToolTip = "مساعد الصيغ المحلي: يشرح الصيغة الحالية بالعربية ويقترح صيغاً شائعة — يعمل على جهازك فقط";
        fx.Cursor = System.Windows.Input.Cursors.Hand;
        fx.MouseLeftButtonUp += (_, _) => ShowFormulaHelper();
        var formulaRow = new DockPanel { Margin = new Thickness(8, 0, 8, 6) };
        DockPanel.SetDock(_nameBox, Dock.Left); DockPanel.SetDock(fx, Dock.Left);
        formulaRow.Children.Add(_nameBox); formulaRow.Children.Add(fx); formulaRow.Children.Add(_formula);

        var addSheet = B("＋", AddSheet, "ورقة جديدة");
        var bottom = new DockPanel { Margin = new Thickness(8, 4, 8, 6) };
        _flags.Margin = new Thickness(12, 0, 12, 0);
        var statusView = new ScrollViewer { Content = _status, MaxWidth = 320, MaxHeight = 90,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(addSheet, Dock.Left); DockPanel.SetDock(statusView, Dock.Right); DockPanel.SetDock(_flags, Dock.Right);
        bottom.Children.Add(addSheet); bottom.Children.Add(statusView); bottom.Children.Add(_flags);
        bottom.Children.Add(new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top); DockPanel.SetDock(menus, Dock.Top); DockPanel.SetDock(formulaRow, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom); DockPanel.SetDock(_frozenGrid, Dock.Top);
        root.Children.Add(toolbar); root.Children.Add(menus); root.Children.Add(formulaRow); root.Children.Add(bottom); root.Children.Add(_frozenGrid); root.Children.Add(_grid);
        return root;

        static UIElement Sep() { var b = new Border { Width = 1, Margin = new Thickness(6, 2, 6, 2) }; b.SetResourceReference(Border.BackgroundProperty, "Hh.Border"); return b; }
    }

    private Button Menu(string text, params (string Label, Action Action, bool Edit)[] items)
    {
        var menu = new ContextMenu();
        foreach (var (label, action, edit) in items)
        {
            if (label == "-") { menu.Items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = label, IsEnabled = !edit || _canEdit };
            var a = action; var l = label;
            mi.Click += (_, _) => Ui.Run(() => { CommitIfEditing(); a(); }, l);
            menu.Items.Add(mi);
        }
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 4, 0) };
        b.Click += (_, _) => { menu.PlacementTarget = b; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; };
        return b;
    }

    private ComboBox FontCombo()
    {
        var cb = new ComboBox { Width = 130, ToolTip = "الخط", IsEnabled = _canEdit };
        foreach (var f in new[] { "Tajawal", "Cairo", "Noto Naskh Arabic", "Segoe UI", "Traditional Arabic", "Arial", "Times New Roman", "Courier New" })
            cb.Items.Add(new ComboBoxItem { Content = f, Tag = f });
        cb.SelectedIndex = 0;
        cb.DropDownClosed += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: string f }) StyleSel(st => st.FontName = f == "Tajawal" ? null : f); };
        return cb;
    }

    private ComboBox FormatCombo()
    {
        var cb = new ComboBox { Width = 120, ToolTip = "تنسيق الأرقام", IsEnabled = _canEdit };
        foreach (var (f, l) in new (string?, string)[] { (null, "عام"), ("N0", "رقم 1,234"), ("N2", "رقم 1,234.56"), ("0%", "نسبة %"), ("0.00%", "نسبة 0.00%"), ("yyyy/MM/dd", "تاريخ"), ("yyyy/MM/dd HH:mm", "تاريخ ووقت"), ("HH:mm", "وقت") })
            cb.Items.Add(new ComboBoxItem { Content = l, Tag = f });
        cb.SelectedIndex = 0; // "عام" default — never an empty-looking combo
        cb.DropDownClosed += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: var t }) StyleSel(st => st.Format = (string?)t); };
        return cb;
    }

    private ComboBox FillCombo() => ColorPicker("لون التعبئة", "بلا تعبئة", (st, c) => st.Fill = c, ("#FFF2CC", "أصفر"), ("#E2EFDA", "أخضر"), ("#DDEBF7", "أزرق"), ("#FCE4D6", "برتقالي"), ("#F8CBAD", "أحمر فاتح"), ("#EDEDED", "رمادي"));
    private ComboBox ColorCombo() => ColorPicker("لون الخط", "تلقائي", (st, c) => st.Color = c, ("#C00000", "أحمر"), ("#1F4E79", "أزرق داكن"), ("#375623", "أخضر داكن"), ("#7F6000", "بني"), ("#7030A0", "بنفسجي"), ("#808080", "رمادي"));

    private ComboBox ColorPicker(string tip, string none, Action<CellStyle, string?> apply, params (string Hex, string Label)[] colors)
    {
        var cb = new ComboBox { Width = 100, ToolTip = tip, IsEnabled = _canEdit };
        cb.Items.Add(new ComboBoxItem { Content = none, Tag = null });
        foreach (var (hex, l) in colors)
        {
            var sw = new Border { Width = 12, Height = 12, Background = SheetPrinter.Brush(hex), Margin = new Thickness(0, 0, 6, 0) };
            cb.Items.Add(new ComboBoxItem { Content = Ui.Row(sw, new TextBlock { Text = l }), Tag = hex });
        }
        cb.SelectedIndex = 0; // ""default"" item (بلا تعبئة / تلقائي) — never blank
        cb.DropDownClosed += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: var t }) StyleSel(st => apply(st, (string?)t)); };
        return cb;
    }

    private ComboBox FontSizeCombo()
    {
        var cb = new ComboBox { Width = 58, ToolTip = "حجم الخط", IsEnabled = _canEdit };
        foreach (var n in new[] { 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36 }) cb.Items.Add(new ComboBoxItem { Content = n.ToString(), Tag = (double)n });
        cb.SelectedIndex = 2; // 11pt default size
                cb.DropDownClosed += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: double v }) StyleSel(st => st.FontSize = Math.Abs(v - 11) < 0.01 ? null : v); };
        return cb;
    }

    private ComboBox BorderCombo()
    {
        var cb = new ComboBox { Width = 110, ToolTip = "الحدود", IsEnabled = _canEdit };
        cb.Items.Add(new ComboBoxItem { Content = "اختر حدودًا…", Tag = "prompt" });
        foreach (var (m, l) in new[] { ("all", "▦ كل الحدود"), ("outline", "▢ حدود خارجية"), ("thick", "▣ خارجية سميكة"), ("none", "بلا حدود") })
            cb.Items.Add(new ComboBoxItem { Content = l, Tag = m });
        cb.DropDownClosed += (_, _) =>
        {
            if (cb.SelectedItem is not ComboBoxItem { Tag: string m } || m == "prompt") return;
            Ui.Run(() =>
            {
                _wb.SetBorders(_sheet, SelRange(), m == "thick" ? "outline" : m, null, m == "thick" ? 2 : 1);
                MarkDirty(); RefreshRows();
            }, "الحدود");
            cb.SelectedIndex = 0; // back to the "اختر حدودًا…" prompt, never blank
        };
        cb.SelectedIndex = 0;
        return cb;
    }

    // ------------------------------------------------------------------ grid model
    internal CellVm CellView(int row, int col)
    {
        var cr = new CellRef(row, col);
        var merge = _sheet.Merges.Count == 0 ? null : _sheet.MergeAt(cr);
        if (merge is { } m && m.TopLeft != cr)
        {   // inside a merged area: no own content, same fill as the merged cell, no inner borders
            var top = _wb.EffectiveStyle(_sheet, m.TopLeft);
            return top?.Fill is { } mf ? new CellVm { Fill = SheetPrinter.Brush(mf) } : CellVm.Empty;
        }
        var cell = _sheet.Get(cr);
        if (cell is null) return CellVm.Empty;
        var st = _wb.EffectiveStyle(_sheet, cr);
        var isNum = cell.Value is double;
        var rtl = _sheet.RightToLeft;
        TextAlignment Align(string? a) => a switch
        {
            "center" => TextAlignment.Center,
            "start" => TextAlignment.Left,   // FlowDirection makes Left = start
            "end" => TextAlignment.Right,
            _ => isNum ? (rtl ? TextAlignment.Left : TextAlignment.Right) : (cell.Value is FormulaError or bool ? TextAlignment.Center : TextAlignment.Left)
        };
        // numbers align to the visual right in both directions: in RTL "Left" (start) is the visual right
        TextDecorationCollection? deco = null;
        if (st?.Underline == true || st?.Strike == true)
        {
            deco = [];
            if (st.Underline) foreach (var d in TextDecorations.Underline) deco.Add(d);
            if (st.Strike) foreach (var d in TextDecorations.Strikethrough) deco.Add(d);
            deco.Freeze();
        }
        var border = new Thickness();
        if (st?.Border is { Length: > 0 } b)
        {
            var w = Math.Max(1, st.BorderWeight);
            // Thickness.Left is the start side under the grid's FlowDirection
            border = new Thickness(b.Contains('S') ? w : 0, b.Contains('T') ? w : 0, b.Contains('E') ? w : 0, b.Contains('B') ? w : 0);
        }
        var fill = st?.Fill is { } f ? SheetPrinter.Brush(f) : null;
        var ink = cell.Value is FormulaError ? TryFindResource("Hh.Danger") as Brush : st?.Color is { } c ? SheetPrinter.Brush(c) : null;
        return new CellVm
        {
            Text = Workbook.Display(cell.Value, st, _culture),
            Weight = st?.Bold == true ? FontWeights.Bold : FontWeights.Normal,
            Style = st?.Italic == true ? FontStyles.Italic : FontStyles.Normal,
            Align = Align(st?.Align),
            Fill = fill,
            Fore = ThemeService.Readable(ink, fill ?? (ink is not null ? TryFindResource("Hh.Surface") as Brush : null)),
            Decorations = deco,
            Size = st?.FontSize is { } fs ? fs * 13 / 11 : 13,
            Family = string.IsNullOrWhiteSpace(st?.FontName) ? null : new FontFamily(st!.FontName),
            Wrap = st?.Wrap == false ? TextWrapping.NoWrap : TextWrapping.Wrap,
            VAlign = st?.VAlign switch { "top" => VerticalAlignment.Top, "bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Center },
            Border = border,
            BorderBrush = st?.BorderColor is { } bc ? SheetPrinter.Brush(bc) : (TryFindResource("Hh.Border") as Brush ?? ThemeService.Brush("#454A55", System.Windows.Media.Colors.Gray)),
            Note = cell.Note
        };
    }

    private void LoadSheet(Sheet sheet)
    {
        _sheet = sheet;
        var dir = sheet.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _grid.FlowDirection = dir; _frozenGrid.FlowDirection = dir;
        _rowCount = 0; _colCount = 0; _rows.Clear(); _grid.Columns.Clear(); _frozenGrid.Columns.Clear();
        EnsureSize(Math.Max(sheet.UsedRows + 100, 300), Math.Max(sheet.UsedCols + 5, 26));
        ApplyViewSettings();
        BuildTabs();
        Select(new CellRef(Math.Min(sheet.FrozenRows, CellRef.MaxRows - 1), 0));
        UpdateStatus();
    }

    /// <summary>Applies hidden rows/columns, filter, freeze panes, gridlines and column widths to the grids.</summary>
    private void ApplyViewSettings()
    {
        foreach (var col in _grid.Columns.OfType<SheetColumn>())
            col.Visibility = _sheet.IsColVisible(col.Index) ? Visibility.Visible : Visibility.Collapsed;
        var frozenCols = Enumerable.Range(0, Math.Min(_sheet.FrozenCols, _colCount)).Count(_sheet.IsColVisible);
        _grid.FrozenColumnCount = frozenCols; _frozenGrid.FrozenColumnCount = frozenCols;
        var lines = _sheet.ShowGridlines ? DataGridGridLinesVisibility.All : DataGridGridLinesVisibility.None;
        _grid.GridLinesVisibility = lines; _frozenGrid.GridLinesVisibility = lines;
        RebuildView();
    }

    private void RebuildView()
    {
        var frozen = Math.Min(_sheet.FrozenRows, _rowCount);
        _frozenView = _rows.Take(frozen).Where(r => _sheet.IsRowVisible(r.Row)).ToList();
        _view = _rows.Skip(frozen).Where(r => _sheet.IsRowVisible(r.Row)).ToList();
        _frozenGrid.ItemsSource = null; _frozenGrid.ItemsSource = _frozenView;
        _frozenGrid.Visibility = _frozenView.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _grid.HeadersVisibility = _frozenView.Count > 0 ? DataGridHeadersVisibility.Row : DataGridHeadersVisibility.All;
        _grid.ItemsSource = null; _grid.ItemsSource = _view;
        var flags = new List<string>();
        if (_sheet.Protection.IsProtected) flags.Add("🔒 محمية");
        if (_sheet.Filter is not null) flags.Add(_sheet.FilteredRows.Count > 0 ? $"⏷ تصفية ({_sheet.FilteredRows.Count} صف مخفي)" : "⏷ تصفية");
        if (_sheet.HiddenRows.Count > 0) flags.Add($"{_sheet.HiddenRows.Count} صف مخفي");
        if (_sheet.HiddenCols.Count > 0) flags.Add($"{_sheet.HiddenCols.Count} عمود مخفي");
        if (_sheet.FrozenRows > 0 || _sheet.FrozenCols > 0) flags.Add("❄ تجميد");
        _flags.Text = string.Join("  ·  ", flags);
    }

    private void EnsureSize(int rows, int cols)
    {
        rows = Math.Min(rows, CellRef.MaxRows); cols = Math.Min(cols, CellRef.MaxCols);
        for (var c = _colCount; c < cols; c++)
        {
            var width = _sheet.ColumnWidths.TryGetValue(c, out var w) ? w * 7 : DefaultColPx;
            var col = new SheetColumn { Index = c, Header = CellRef.ColName(c), Width = width, MinWidth = 4 };
            if (!_sheet.IsColVisible(c)) col.Visibility = Visibility.Collapsed;
            _grid.Columns.Add(col);
            var twin = new SheetColumn { Index = c, Header = CellRef.ColName(c), MinWidth = 4 };
            BindingOperations.SetBinding(twin, DataGridColumn.WidthProperty, new Binding(nameof(DataGridColumn.Width)) { Source = col, Mode = BindingMode.TwoWay });
            BindingOperations.SetBinding(twin, DataGridColumn.VisibilityProperty, new Binding(nameof(DataGridColumn.Visibility)) { Source = col });
            _frozenGrid.Columns.Add(twin);
        }
        _colCount = Math.Max(_colCount, cols);
        if (rows > _rowCount)
        {
            for (var r = _rowCount; r < rows; r++) _rows.Add(new SheetRowVm(this, r));
            _rowCount = rows;
            RebuildView();
        }
    }

    /// <summary>Stores column widths changed by dragging in the grid (character units, like Excel).</summary>
    private void SyncWidths()
    {
        foreach (var col in _grid.Columns.OfType<SheetColumn>())
        {
            var px = col.ActualWidth > 0 ? col.ActualWidth : col.Width.DisplayValue;
            if (double.IsNaN(px) || px <= 0 || col.Visibility != Visibility.Visible) continue;
            var stored = _sheet.ColumnWidths.TryGetValue(col.Index, out var w) ? w * 7 : DefaultColPx;
            if (Math.Abs(px - stored) > 1) _sheet.ColumnWidths[col.Index] = Math.Round(px / 7, 2);
        }
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var sh in _wb.Sheets)
        {
            var tb = new ToggleButton { Content = (sh.Protection.IsProtected ? "🔒 " : "") + sh.Name, IsChecked = sh == _sheet, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(2, 0, 2, 0) };
            var target = sh;
            tb.Click += (_, _) => Ui.Run(() => { CommitIfEditing(); SyncWidths(); LoadSheet(target); }, "تبديل الورقة");
            var menu = new ContextMenu();
            var rn = new MenuItem { Header = "إعادة تسمية", IsEnabled = _canEdit }; rn.Click += (_, _) => Ui.Run(() => RenameSheet(target), "إعادة تسمية");
            var del = new MenuItem { Header = "حذف الورقة", IsEnabled = _canEdit && _wb.Sheets.Count > 1 }; del.Click += (_, _) => Ui.Run(() => DeleteSheet(target), "حذف ورقة");
            menu.Items.Add(rn); menu.Items.Add(del);
            tb.ContextMenu = menu;
            _tabs.Children.Add(tb);
        }
    }

    // ------------------------------------------------------------------ selection & editing
    private void OnCurrentCell(DataGrid g)
    {
        if (g.CurrentCell.Column is SheetColumn col && g.CurrentCell.Item is SheetRowVm row)
        {
            _cur = new CellRef(row.Row, col.Index);
            _nameBox.Text = _cur.ToString();
            _formula.Text = _wb.GetInput(_sheet, _cur) ?? "";
            HudHudFormatService.ApplyEditorDirection(_formula, _formula.Text); // direction follows the first strong character
            _formula.IsReadOnly = !_canEdit || _wb.IsLocked(_sheet, _cur);
            UpdateStatus();
        }
    }

    private (DataGrid Grid, SheetRowVm? Item) Locate(int row)
    {
        var frozen = _frozenView.FirstOrDefault(r => r.Row == row);
        if (frozen is not null) return (_frozenGrid, frozen);
        // nearest visible row at or after the requested one (hidden rows cannot be selected)
        var idx = _view.FindIndex(r => r.Row >= row);
        return (_grid, idx >= 0 ? _view[idx] : _view.LastOrDefault());
    }

    private void Select(CellRef r)
    {
        if (r.Row >= _rowCount || r.Col >= _colCount) EnsureSize(r.Row + 1, r.Col + 1);
        var (g, item) = Locate(r.Row);
        if (item is null) return;
        var col = g.Columns[r.Col];
        _grid.SelectedCells.Clear(); _frozenGrid.SelectedCells.Clear();
        var info = new DataGridCellInfo(item, col);
        g.CurrentCell = info;
        g.SelectedCells.Add(info);
        g.ScrollIntoView(item, col);
        OnCurrentCell(g);
    }

    private void SelectRange(CellRange range)
    {
        Select(range.TopLeft);
        foreach (var item in _view.Where(v => v.Row >= range.Top && v.Row <= range.Bottom))
            for (var c = range.Left; c <= range.Right && c < _grid.Columns.Count; c++)
                if (!(item.Row == range.Top && c == range.Left)) _grid.SelectedCells.Add(new DataGridCellInfo(item, _grid.Columns[c]));
        UpdateStatus();
    }

    private void Move(int dr, int dc)
    {
        var row = _cur.Row; var col = _cur.Col;
        // skip hidden rows/columns while moving
        do row = Math.Clamp(row + dr, 0, CellRef.MaxRows - 1); while (dr != 0 && !_sheet.IsRowVisible(row) && row > 0 && row < CellRef.MaxRows - 1);
        do col = Math.Clamp(col + dc, 0, CellRef.MaxCols - 1); while (dc != 0 && !_sheet.IsColVisible(col) && col > 0 && col < CellRef.MaxCols - 1);
        Select(new CellRef(row, col)); FocusGrid();
    }

    private void FocusGrid() => Dispatcher.BeginInvoke(() =>
    {
        var (g, item) = Locate(_cur.Row);
        g.Focus();
        if (item is not null && g.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row) row.Focus();
    });

    private void GridTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_canEdit || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if (_wb.IsLocked(_sheet, _cur)) { _status.Text = "الخلية مقفلة لأن الورقة محمية."; e.Handled = true; return; }
        // typing on a cell starts editing it in the formula bar (like a spreadsheet)
        _formula.Text = e.Text;
        _formula.Focus();
        _formula.CaretIndex = _formula.Text.Length;
        e.Handled = true;
    }

    private void GridKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.F2 when _canEdit: _formula.Focus(); _formula.CaretIndex = _formula.Text.Length; e.Handled = true; break;
            case Key.Delete when _canEdit: ClearSelection(); e.Handled = true; break;
            case Key.Enter: Move(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1, 0); e.Handled = true; break;
            case Key.C when ctrl: Ui.Run(Copy, "نسخ"); e.Handled = true; break;
            case Key.X when ctrl && _canEdit: Ui.Run(() => { Copy(); ClearSelection(); }, "قص"); e.Handled = true; break;
            case Key.V when ctrl && _canEdit: Ui.Run(Paste, "لصق"); e.Handled = true; break;
            case Key.D when ctrl && _canEdit: Ui.Run(FillDown, "تعبئة"); e.Handled = true; break;
            case Key.B when ctrl && _canEdit: StyleSel(st => st.Bold = !st.Bold); e.Handled = true; break;
            case Key.I when ctrl && _canEdit: StyleSel(st => st.Italic = !st.Italic); e.Handled = true; break;
            case Key.U when ctrl && _canEdit: StyleSel(st => st.Underline = !st.Underline); e.Handled = true; break;
            case Key.Home when ctrl: Select(new CellRef(0, 0)); e.Handled = true; break;
            case Key.End when ctrl: Select(new CellRef(Math.Max(0, _sheet.UsedRows - 1), Math.Max(0, _sheet.UsedCols - 1))); e.Handled = true; break;
        }
    }

    private void CommitIfEditing() { if (_formula.IsKeyboardFocused) Commit(); }

    private void Commit()
    {
        if (!_canEdit) return;
        var input = _formula.Text;
        var old = _wb.GetInput(_sheet, _cur) ?? "";
        if (input == old) return;
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        try { _wb.Set(_sheet, _cur, input.Length == 0 ? null : NormalizeInput(input)); }
        catch (Exception ex) when (ex is CellValidationException or SheetProtectedException)
        {
            Ui.Error(ex.Message, ex is SheetProtectedException ? "ورقة محمية" : "قيمة غير مسموحة");
            _formula.Text = old;
            return;
        }
        watch.Stop();
        MarkDirty();
        if (_sheet.Filter is not null) { _wb.ApplyFilter(_sheet); RebuildView(); }
        RefreshRows();
        _status.Text = $"أُعيد حساب {_wb.LastRecalcCount} خلية في {watch.ElapsedMilliseconds} م.ث";
    }

    /// <summary>Accepts Arabic-Indic digits and the Arabic decimal separator in plain numbers.</summary>
    private static string NormalizeInput(string input)
    {
        if (input.StartsWith('=') || input.StartsWith('\'')) return input;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
            sb.Append(ch switch { >= '٠' and <= '٩' => (char)('0' + (ch - '٠')), '٫' => '.', '٬' => ',', _ => ch });
        var s = sb.ToString();
        return double.TryParse(s.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out _) && s.Contains(',') ? s.Replace(",", "") : (s == input.Replace('٫', '.') || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? s : input);
    }

    private void RefreshRows()
    {
        // only realized rows matter; refreshing the view models is cheap and keeps bindings consistent
        foreach (var r in _rows) r.Refresh();
        UpdateStatus();
    }

    private IEnumerable<CellRef> SelectedRefs() =>
        _grid.SelectedCells.Concat(_frozenGrid.SelectedCells).Where(c => c.Item is SheetRowVm && c.Column is SheetColumn)
            .Select(c => new CellRef(((SheetRowVm)c.Item).Row, ((SheetColumn)c.Column).Index)).DefaultIfEmpty(_cur).Distinct();

    private (int Top, int Left, int Bottom, int Right) Bounds()
    {
        var refs = SelectedRefs().ToList();
        return (refs.Min(r => r.Row), refs.Min(r => r.Col), refs.Max(r => r.Row), refs.Max(r => r.Col));
    }

    private CellRange SelRange() { var (t, l, b, r) = Bounds(); return new CellRange(t, l, b, r); }

    private void StyleSel(Action<CellStyle> change)
    {
        if (!_canEdit) return;
        Ui.Run(() =>
        {
            Workbook.GuardFormatting(_sheet);
            foreach (var r in SelectedRefs())
            {
                var st = _sheet.Get(r)?.Style?.Clone() ?? new CellStyle();
                change(st);
                _wb.SetStyle(_sheet, r, st);
            }
            MarkDirty(); RefreshRows();
        }, "تنسيق");
    }

    private void ClearSelection()
    {
        if (!_canEdit) return;
        Ui.Run(() =>
        {
            var refs = SelectedRefs().ToList();
            var locked = refs.Count(r => _wb.IsLocked(_sheet, r) && _sheet.Get(r)?.Input is not null);
            foreach (var r in refs.Where(r => !_wb.IsLocked(_sheet, r))) _wb.SetNoRecalc(_sheet, r, null);
            _wb.RecalculateAll();
            _formula.Text = _wb.GetInput(_sheet, _cur) ?? "";
            MarkDirty(); RefreshRows();
            if (locked > 0) _status.Text = $"لم تُمسح {locked} خلية مقفلة (الورقة محمية).";
        }, "مسح");
    }

    private void Copy()
    {
        var (t, l, b, r) = Bounds();
        var sb = new StringBuilder();
        for (var row = t; row <= b; row++)
        {
            if (!_sheet.IsRowVisible(row)) continue; // like Excel after filtering: copy visible rows
            var first = true;
            for (var col = l; col <= r; col++)
            {
                if (!_sheet.IsColVisible(col)) continue;
                if (!first) sb.Append('\t');
                first = false;
                var cell = _sheet.Get(new CellRef(row, col));
                sb.Append(Workbook.Display(cell?.Value, cell?.Style, CultureInfo.InvariantCulture).Replace('\t', ' ').Replace("\r", "").Replace('\n', ' '));
            }
            sb.Append("\r\n");
        }
        Clipboard.SetText(sb.ToString());
        _status.Text = $"نُسخت {(b - t + 1) * (r - l + 1)} خلية";
    }

    private void Paste()
    {
        if (!Clipboard.ContainsText()) return;
        var lines = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        if (lines.Length * (long)lines.Max(l => l.Split('\t').Length) > 200_000) { Ui.Error("المحتوى الملصوق كبير جداً (الحد 200,000 خلية)."); return; }
        var (t, l, _, _) = Bounds();
        var rejected = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var parts = lines[i].Split('\t');
            for (var j = 0; j < parts.Length; j++)
            {
                var v = parts[j];
                // pasted text is data: a leading "=" from an external source stays text unless it is a valid formula
                if (v.StartsWith('=')) { try { FormulaParser.Parse(v); } catch (FormulaSyntaxException) { v = "'" + v; } }
                var target = new CellRef(t + i, l + j);
                var input = v.Length == 0 ? null : NormalizeInput(v);
                if (_wb.IsLocked(_sheet, target)) { rejected.Add(target + " (مقفلة)"); continue; }
                if (_wb.ValidateInput(_sheet, target, input) is { } err) { rejected.Add($"{target}: {err}"); continue; }
                _wb.SetNoRecalc(_sheet, target, input);
            }
        }
        EnsureSize(t + lines.Length + 20, Math.Max(_colCount, l + lines.Max(x => x.Split('\t').Length) + 2));
        _wb.RecalculateAll();
        if (_sheet.Filter is not null) { _wb.ApplyFilter(_sheet); RebuildView(); }
        MarkDirty(); RefreshRows(); OnCurrentCell(_grid);
        if (rejected.Count > 0) Ui.Info($"لم تُلصق {rejected.Count} خلية:\n" + string.Join("\n", rejected.Take(15)) + (rejected.Count > 15 ? "\n…" : ""), "لصق جزئي");
    }

    /// <summary>Copies the top row of the selection downwards, shifting relative references (A1 → A2 …).</summary>
    private void FillDown()
    {
        var (t, l, b, r) = Bounds();
        if (b == t) return;
        Workbook.GuardFormatting(_sheet);
        for (var col = l; col <= r; col++)
        {
            var src = _wb.GetInput(_sheet, new CellRef(t, col));
            for (var row = t + 1; row <= b; row++)
            {
                var target = new CellRef(row, col);
                if (_wb.IsLocked(_sheet, target)) continue;
                var input = src is null ? null : FormulaShift.Shift(src, row - t, 0);
                if (_wb.ValidateInput(_sheet, target, input) is not null) continue;
                _wb.SetNoRecalc(_sheet, target, input);
            }
            var st = _sheet.Get(new CellRef(t, col))?.Style;
            if (st is not null) for (var row = t + 1; row <= b; row++) _wb.SetStyle(_sheet, new CellRef(row, col), st.Clone());
        }
        _wb.RecalculateAll();
        MarkDirty(); RefreshRows();
    }

    private void AutoSum()
    {
        var (t, l, b, r) = Bounds();
        if (t == b && l == r)
        {   // single cell: sum the contiguous numbers above it
            var top = t - 1;
            while (top >= 0 && _sheet.Get(new CellRef(top, l))?.Value is double) top--;
            if (top == t - 1) { _formula.Text = "=SUM()"; _formula.Focus(); _formula.CaretIndex = 5; return; }
            _wb.Set(_sheet, _cur, $"=SUM({new CellRef(top + 1, l)}:{new CellRef(t - 1, l)})");
        }
        else
        {
            EnsureSize(b + 2, _colCount);
            for (var col = l; col <= r; col++) _wb.Set(_sheet, new CellRef(b + 1, col), $"=SUM({new CellRef(t, col)}:{new CellRef(b, col)})");
        }
        MarkDirty(); RefreshRows(); OnCurrentCell(_grid);
    }

    private void InsertFunction()
    {
        var fn = Ui.Choose("إدراج دالة", "اختر الدالة:", FormulaFunctions.Names.OrderBy(x => x).ToList(), x => x);
        if (fn is null) return;
        _formula.Text = (_formula.Text.StartsWith('=') ? _formula.Text : "=") + fn + "(";
        _formula.Focus(); _formula.CaretIndex = _formula.Text.Length;
    }

    private void ToggleDirection()
    {
        _sheet.RightToLeft = !_sheet.RightToLeft;
        var dir = _sheet.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _grid.FlowDirection = dir; _frozenGrid.FlowDirection = dir;
        MarkDirty(); RefreshRows();
    }

    private void AddSheet()
    {
        var name = Ui.Prompt("ورقة جديدة", "اسم الورقة:", $"ورقة{_wb.Sheets.Count + 1}");
        if (name is null) return;
        var sh = _wb.AddSheet(name);
        sh.RightToLeft = _sheet.RightToLeft;
        MarkDirty(); SyncWidths(); LoadSheet(sh);
    }

    private void RenameSheet(Sheet sh)
    {
        var name = Ui.Prompt("إعادة تسمية الورقة", "الاسم الجديد:", sh.Name);
        if (name is null || name == sh.Name) return;
        _wb.RenameSheet(sh, name);
        MarkDirty(); LoadSheet(_sheet);
    }

    private void DeleteSheet(Sheet sh)
    {
        if (!Ui.Confirm($"حذف الورقة «{sh.Name}» وكل محتواها؟ الصيغ التي تشير إليها ستعطي ‎#REF!", danger: true, yes: "حذف")) return;
        _wb.RemoveSheet(sh.Name);
        MarkDirty(); LoadSheet(_wb.Sheets[0]);
    }

    private void MarkDirty()
    {
        _dirty = true;
        Title = "جدول: " + _name + " •";
    }

    private void UpdateStatus()
    {
        var refs = SelectedRefs().ToList();
        var nums = refs.Select(r => _sheet.Get(r)?.Value).OfType<double>().ToList();
        var info = nums.Count > 1 ? $"المجموع: {nums.Sum().ToString("N2", _culture)}   المتوسط: {nums.Average().ToString("N2", _culture)}   العدد: {nums.Count}" : "";
        var note = _sheet.Get(_cur)?.Note is { } n ? "   📝 " + n : "";
        var merged = _sheet.MergeAt(_cur) is { } m ? $"   ⊞ {m}" : "";
        _status.Text = $"{_sheet.Name} – {_cur}{merged}   {info}{note}";
    }

    // ------------------------------------------------------------------ persistence
    private bool Save()
    {
        CommitIfEditing();
        if (!_canEdit) { Ui.Error("ليست لديك صلاحية تعديل الجداول."); return false; }
        if (_id is null)
        {
            var n = Ui.Prompt("حفظ الجدول", "اسم الجدول:", _name);
            if (n is null) return false;
            _name = n;
        }
        SyncWidths();
        _id = _s.Sys.Office.SaveSheet(_s.User, _id, _name, _wb);
        _dirty = false;
        Title = "جدول: " + _name;
        _status.Text = "تم الحفظ";
        return true;
    }

    private void ExportXlsx()
    {
        CommitIfEditing();
        var path = Ui.SaveFile("Excel (*.xlsx)|*.xlsx", _name + ".xlsx");
        if (path is null) return;
        SyncWidths();
        var report = WorkbookIO.ExportXlsx(_wb, path);
        _s.Sys.Audit.Write(_s.User, "تصدير جدول", newValues: new { _name, path = global::System.IO.Path.GetFileName(path), warnings = report.Warnings.Count }, source: "المستندات والجداول");
        _status.Text = "تم التصدير: " + global::System.IO.Path.GetFileName(path);
        if (report.HasWarnings) Ui.Info(report.ToText(), "تقرير توافق التصدير");
    }

    private void ImportXlsx()
    {
        var path = Ui.OpenFile("Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm");
        if (path is null) return;
        var imported = WorkbookIO.ImportXlsx(path, out var report);
        // preview: what will be imported and what cannot be converted, before anything is replaced
        var fileName = global::System.IO.Path.GetFileName(path);
        var summary = $"الملف: {fileName}\n" +
                      $"الأوراق: {string.Join("، ", imported.Sheets.Select(s => $"{s.Name} ({s.UsedCells.Count():N0} خلية)"))}\n\n" + report.ToText();
        var hasContent = _wb.Sheets.Any(s => s.UsedCells.Any());
        string? choice = Ui.Choose<string>("معاينة الاستيراد", summary + "\nكيف تريد الاستيراد؟",
            hasContent ? new[] { "إضافة كأوراق جديدة", "استبدال كل المحتوى الحالي", "إلغاء" } : new[] { "استيراد", "إلغاء" }, x => x);
        if (choice is null or "إلغاء") return;
        if (choice == "إضافة كأوراق جديدة")
        {
            // re-import into the current workbook: sheets are copied cell by cell with unique names
            foreach (var src in imported.Sheets) CopySheetInto(src);
            foreach (var sh in _wb.Sheets) _wb.ApplyFilter(sh);
            _wb.RecalculateAll();
            MarkDirty(); BuildTabs(); LoadSheet(_wb.Sheets[^1]);
            return;
        }
        if (choice == "استبدال كل المحتوى الحالي" && !Ui.Confirm("سيُستبدل محتوى الجدول الحالي بالكامل. لن تتغير النسخة المحفوظة حتى تضغط «حفظ». متابعة؟", danger: true, yes: "استبدال")) return;
        _wb = imported;
        MarkDirty(); LoadSheet(_wb.Sheets[0]);
    }

    /// <summary>Appends a sheet from another workbook (inputs, styles, notes and sheet settings) under a unique name.</summary>
    private void CopySheetInto(Sheet src)
    {
        var name = src.Name; var i = 2;
        while (_wb.Sheet(name) is not null) name = $"{src.Name} ({i++})";
        var dst = _wb.AddSheet(name);
        dst.RightToLeft = src.RightToLeft; dst.ShowGridlines = src.ShowGridlines;
        dst.FrozenRows = src.FrozenRows; dst.FrozenCols = src.FrozenCols;
        foreach (var (k, v) in src.ColumnWidths) dst.ColumnWidths[k] = v;
        foreach (var (k, v) in src.RowHeights) dst.RowHeights[k] = v;
        dst.HiddenRows.UnionWith(src.HiddenRows); dst.HiddenCols.UnionWith(src.HiddenCols);
        dst.Merges.AddRange(src.Merges); dst.ConditionalRules.AddRange(src.ConditionalRules); dst.Validations.AddRange(src.Validations);
        dst.Filter = src.Filter;
        dst.PageSetup = src.PageSetup;
        foreach (var (r, c) in src.UsedCells)
        {
            if (c.Input is not null) _wb.SetNoRecalc(dst, r, c.Input);
            if (c.Style is not null) _wb.SetStyle(dst, r, c.Style.Clone());
            if (c.Note is not null) _wb.SetNote(dst, r, c.Note);
        }
        dst.Protection = src.Protection; // last, so copying is not blocked
    }
}
