using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Core.Validation;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using Syncfusion.UI.Xaml.Grid;

namespace HudHud360.App.Runtime;

/// <summary>
/// Developer pilot (Phase 2 — see docs/Syncfusion-Pilot-Plan.md): an isolated read-only
/// SfDataGrid over real records, using the same <c>Records.List</c> boundary as
/// <see cref="RecordGrid"/>. Opened from the Manager card menu (platform admins only);
/// it replaces nothing and owns no production data path.
/// </summary>
public sealed class SfDataGridPilotWindow : HhWindow, ISystemWindow
{
    private readonly SfGridPilotViewModel _vm;
    private readonly SfDataGrid _grid = new();
    private readonly TextBlock _status = Ui.Text("", 12, muted: true);

    public string SystemId { get; }

    public SfDataGridPilotWindow(SystemSession session, TableDef table)
        : base($"مختبر SfDataGrid — {table}", 1240, 720)
    {
        SystemId = session.SystemId;
        SystemSessions.Attach(session, this);
        var display = session.Sys.Context.Display;
        UiLanguage = display.Language;
        FlowDirection = display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = $"مختبر SfDataGrid — {session.Sys.Context.Info.Name} / {table} — {Brand.Name}";
        // Per-system theme into this window's resources first (same as RuntimeWindow),
        // so the Syncfusion header/cell styles below resolve the HudHud Hh.* tokens.
        AppHost.Services.GetService(typeof(ThemeService)).As<ThemeService>()?.Apply(session.Sys.Context.Design.Theme, Resources);

        _vm = new SfGridPilotViewModel(session, table);
        DataContext = _vm;
        BuildGrid(session, table);

        var root = new DockPanel();
        var bar = new WrapPanel { Margin = new Thickness(10, 10, 10, 4) };
        bar.Children.Add(Ui.Text($"النظام «{session.Sys.Context.Info.Name}» — الجدول «{table}» (بيلوت تطوير للقراءة فقط)", 13));
        bar.Children.Add(Ui.Btn("⟳ تحميل", () => _vm.LoadCommand.Execute(null), tooltip: "إعادة تحميل السجلات"));
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        _status.SetBinding(TextBlock.TextProperty, new Binding(nameof(SfGridPilotViewModel.Status)));
        var bottom = new DockPanel { Margin = new Thickness(10, 4, 10, 10) };
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        _grid.Margin = new Thickness(10, 0, 10, 0);
        root.Children.Add(_grid);
        Content = root;
        Loaded += (_, _) => _vm.LoadCommand.Execute(null);
    }

    /// <summary>Column derivation mirrors RecordGrid.BuildColumns: visible, permitted fields in design order.</summary>
    private void BuildGrid(SystemSession session, TableDef table)
    {
        _grid.AutoGenerateColumns = false;
        _grid.AllowEditing = false;
        _grid.AllowSorting = true;
        _grid.AllowFiltering = true;
        _grid.AllowGrouping = false;
        _grid.FrozenColumnCount = 1;
        _grid.ShowRowHeader = false;
        AutomationProperties.SetName(_grid, "شبكة SfDataGrid التجريبية");
        _grid.SetResourceReference(BackgroundProperty, "Hh.Surface");
        _grid.SetResourceReference(ForegroundProperty, "Hh.Text");
        _grid.HeaderStyle = BuildHeaderStyle();
        AddCellForegroundStyle();
        _grid.SetBinding(SfDataGrid.ItemsSourceProperty, new Binding(nameof(SfGridPilotViewModel.Rows)));

        _grid.Columns.Add(new GridNumericColumn
        {
            MappingName = SystemColumns.Id, HeaderText = "#", Width = 64,
            NumberDecimalDigits = 0, AllowEditing = false, AllowFiltering = false,
        });
        foreach (var f in SfGridPilotViewModel.VisibleFields(session, table))
        {
            GridColumn col = f.Type switch
            {
                _ when FieldTypeInfo.IsNumeric(f.Type) => new GridNumericColumn
                {
                    NumberDecimalDigits = f.Type is FieldType.Integer or FieldType.AutoNumber or FieldType.Rating or FieldType.Duration ? 0 : 2,
                    TextAlignment = TextAlignment.Left,
                },
                // NOTE: skill example uses Pattern = DateTimePattern.ShortDate, but that enum type is not in
                // Syncfusion.UI.Xaml.Grid for this package version (verified by CI build) — default pattern for the pilot.
                _ when FieldTypeInfo.IsDate(f.Type) => new GridDateTimeColumn(),
                FieldType.Boolean => new GridCheckBoxColumn(),
                _ => new GridTextColumn(),
            };
            col.MappingName = f.Name;
            col.HeaderText = f.DisplayName;
            col.Width = FieldTypeInfo.IsNumeric(f.Type) ? 120
                : FieldTypeInfo.IsDate(f.Type) ? 130
                : f.Type == FieldType.Boolean ? 90 : 170;
            col.AllowSorting = !f.Settings.DisableListSort;
            col.AllowEditing = false;
            _grid.Columns.Add(col);
        }
    }

    private Brush? BrushRes(string key) =>
        (Resources.Contains(key) ? Resources[key] : Application.Current?.Resources[key]) as Brush;

    private Style BuildHeaderStyle()
    {
        var style = new Style(typeof(GridHeaderCellControl));
        if (BrushRes("Hh.Surface2") is { } bg) style.Setters.Add(new Setter(Control.BackgroundProperty, bg));
        if (BrushRes("Hh.Text") is { } fg) style.Setters.Add(new Setter(Control.ForegroundProperty, fg));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        return style;
    }

    /// <summary>Foreground-only implicit cell style: HudHud ink without fighting the grid's own selection visuals.</summary>
    private void AddCellForegroundStyle()
    {
        if (BrushRes("Hh.Text") is not { } fg) return;
        var style = new Style(typeof(GridCell));
        style.Setters.Add(new Setter(Control.ForegroundProperty, fg));
        Resources.Add(style.TargetType, style); // keyed by target type = implicit style (styling.md pattern)
    }
}

/// <summary>
/// Pilot ViewModel: loads real records through the production Records service (server-side
/// query, newest first, capped page) and projects them to a typed <see cref="DataTable"/>
/// for SfDataGrid. No sample data — an empty table stays empty.
/// </summary>
public sealed partial class SfGridPilotViewModel : ObservableObject
{
    private const int PageRows = 200;

    private readonly SystemSession _s;
    private readonly TableDef _table;
    private readonly List<FieldDef> _fields;

    [ObservableProperty] private DataTable? _rows;
    [ObservableProperty] private string _status = "لم يتم التحميل بعد";

    public SfGridPilotViewModel(SystemSession session, TableDef table)
    {
        _s = session;
        _table = table;
        _fields = VisibleFields(session, table).ToList();
    }

    /// <summary>Same field filter as RecordGrid: listed, permitted, non-heavy fields, design order, capped.</summary>
    public static IEnumerable<FieldDef> VisibleFields(SystemSession session, TableDef table)
    {
        var u = session.User;
        return table.OrderedFields
            .Where(f => !f.HiddenInLists && f.Type is not (FieldType.RichText or FieldType.Signature or FieldType.Secret))
            .Where(f => u.FieldAccessFor(table.Id, f.Id) != FieldAccess.Hidden)
            .Take(12);
    }

    [RelayCommand]
    private void Load() => Ui.Run(() =>
    {
        var q = new RecordQuery
        {
            Table = _table,
            Sort = [new SortSpec { Path = SystemColumns.Id, Descending = true }],
            Limit = PageRows,
            Offset = 0,
        };
        var r = _s.Sys.Records.List(_s.User, q);
        var display = _s.Sys.Context.Display;
        var dt = new DataTable(_table.Name);
        dt.Columns.Add(SystemColumns.Id, typeof(long));
        foreach (var f in _fields) dt.Columns.Add(f.Name, ColumnType(f));
        foreach (var row in r.Rows)
        {
            var dr = dt.NewRow();
            dr[SystemColumns.Id] = row.TryGetValue(SystemColumns.Id, out var idv) && idv is not null ? Convert.ToInt64(idv) : 0L;
            foreach (var f in _fields)
            {
                row.TryGetValue(f.Name, out var v);
                dr[f.Name] = f.Type switch
                {
                    _ when FieldTypeInfo.IsNumeric(f.Type) => Num(v),
                    _ when FieldTypeInfo.IsDate(f.Type) => Dt(v),
                    FieldType.Boolean => Bool(v),
                    FieldType.Relation => row.TryGetValue(f.Name + RecordRepository.DisplaySuffix, out var d) && d is not null ? Values.Text(d) : Values.Text(v),
                    FieldType.Image or FieldType.File => v is null ? "" : "📎",
                    _ => FieldValues.Display(f, v, display),
                };
            }
            dt.Rows.Add(dr);
        }
        Rows = dt;
        Status = r.Total == 0
            ? "لا توجد سجلات لعرضها"
            : $"المعروض {dt.Rows.Count} من {r.Total} سجل (الصفوف الأحدث، بحد {PageRows} — بيلوت للقراءة فقط)";
    }, "تحميل بيانات البيلوت");

    private static Type ColumnType(FieldDef f) => f.Type switch
    {
        _ when FieldTypeInfo.IsNumeric(f.Type) => typeof(double),
        _ when FieldTypeInfo.IsDate(f.Type) => typeof(DateTime),
        FieldType.Boolean => typeof(bool),
        _ => typeof(string),
    };

    private static object Num(object? v)
    {
        try { return v is null ? DBNull.Value : Convert.ToDouble(v, CultureInfo.InvariantCulture); }
        catch { return double.TryParse(Values.Text(v), CultureInfo.InvariantCulture, out var d) ? d : DBNull.Value; }
    }

    private static object Dt(object? v)
    {
        if (v is DateTime dt) return dt;
        return DateTime.TryParse(Values.Text(v), CultureInfo.InvariantCulture, out var d) ? d : DBNull.Value;
    }

    private static object Bool(object? v)
    {
        try { return v is null ? DBNull.Value : Convert.ToBoolean(v); }
        catch { return DBNull.Value; }
    }
}
