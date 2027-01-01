using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Engines.Security;
using HudHud360.Security;

namespace HudHud360.App.Runtime;

/// <summary>Per-user grid column layout persisted via UserService preferences (never touched by theme switches).
/// Shape is intentionally unchanged from the former Syncfusion-backed layer: saved layouts migrate as-is.</summary>
internal sealed class GridColumnState
{
    public List<string> Order { get; set; } = [];
    public Dictionary<string, double> Widths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Hidden { get; set; } = [];
    public double RowHeight { get; set; }
}

/// <summary>Mapping-name/header extraction for native DataGrid columns (the binding path is the identity).</summary>
internal static class GridMapping
{
    public static string? Name(DataGridColumn? col) =>
        (col as DataGridBoundColumn)?.Binding is Binding b ? b.Path?.Path : null;

    public static string Header(DataGridColumn col) =>
        col.Header?.ToString() is { Length: > 0 } h ? h : Name(col) ?? "";
}

/// <summary>Shared native-grid column-layout capture/apply.</summary>
internal static class GridLayout
{
    public static GridColumnState Capture(DataGrid grid)
    {
        var widths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var col in grid.Columns)
        {
            if (GridMapping.Name(col) is not { Length: > 0 } n || widths.ContainsKey(n)) continue;
            widths[n] = col.ActualWidth > 0 ? col.ActualWidth
                : double.IsNaN(col.Width.Value) || double.IsInfinity(col.Width.Value) ? 0 : col.Width.Value;
        }
        return new GridColumnState
        {
            Order = grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => GridMapping.Name(c)).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList(),
            Widths = widths,
            Hidden = grid.Columns.Where(c => c.Visibility == Visibility.Collapsed && !string.IsNullOrWhiteSpace(GridMapping.Name(c))).Select(c => GridMapping.Name(c)!).ToList(),
            RowHeight = double.IsNaN(grid.RowHeight) ? 0 : grid.RowHeight
        };
    }

    /// <summary>
    /// Reorders/resizes/hides columns from a saved state. Unknown (removed/renamed) columns are ignored,
    /// new columns append at the end, and the pinned column always stays first — so a schema change can
    /// never break or blank the grid.
    /// </summary>
    public static void Apply(DataGrid grid, GridColumnState state, string? pinFirst = null)
    {
        var byName = new Dictionary<string, DataGridColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in grid.Columns)
            if (GridMapping.Name(c) is { Length: > 0 } n) byName[n] = c;
        var ordered = new List<DataGridColumn>();
        if (pinFirst is not null && byName.TryGetValue(pinFirst, out var pinned)) ordered.Add(pinned);
        foreach (var name in state.Order)
        {
            if (pinFirst is not null && string.Equals(name, pinFirst, StringComparison.OrdinalIgnoreCase)) continue;
            if (byName.TryGetValue(name, out var col) && !ordered.Contains(col)) ordered.Add(col);
        }
        foreach (var col in grid.Columns)
            if (!ordered.Contains(col)) ordered.Add(col);
        for (var i = 0; i < ordered.Count; i++) ordered[i].DisplayIndex = i;
        var hidden = new HashSet<string>(state.Hidden, StringComparer.OrdinalIgnoreCase);
        foreach (var col in ordered)
        {
            if (GridMapping.Name(col) is not { Length: > 0 } name) continue;
            if (state.Widths.TryGetValue(name, out var w) && w > 0)
            {
                var max = col.MaxWidth;
                col.Width = double.IsInfinity(max) ? Math.Max(col.MinWidth, w) : Math.Clamp(w, col.MinWidth, Math.Max(col.MinWidth, max));
            }
            col.Visibility = hidden.Contains(name) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (state.RowHeight is >= 20 and <= 80) grid.RowHeight = state.RowHeight;
    }
}

/// <summary>Loads/saves <see cref="GridColumnState"/> through the existing per-user preference store. Best-effort: never throws.</summary>
internal static class GridLayoutStore
{
    public static GridColumnState? Load(UserService users, UserSession user, string key)
    {
        try
        {
            var json = users.GetPreference(user, key);
            return string.IsNullOrWhiteSpace(json) ? null : Json.Deserialize<GridColumnState>(json);
        }
        catch (Exception) { return null; }
    }

    public static bool Save(UserService users, UserSession user, string key, GridColumnState state)
    {
        try { users.SetPreference(user, key, Json.Serialize(state, false)); return true; }
        catch (Exception) { return false; }
    }
}

/// <summary>Shared column-chooser dialog (visibility toggles, never remove/add columns).</summary>
internal static class GridColumns
{
    public static void ShowChooser(DataGrid grid, Action? afterApply = null, params string[] pinned)
    {
        var dlg = new FormDialog("اختيار الأعمدة", 420, "تطبيق");
        var checks = new List<(DataGridColumn Column, CheckBox Box)>();
        foreach (var col in grid.Columns)
        {
            if (string.IsNullOrWhiteSpace(GridMapping.Name(col)) || pinned.Contains(GridMapping.Name(col)!, StringComparer.OrdinalIgnoreCase)) continue;
            var box = new CheckBox { Content = GridMapping.Header(col), IsChecked = col.Visibility == Visibility.Visible, Margin = new Thickness(0, 3, 0, 3) };
            checks.Add((col, box));
            dlg.AddElement(box);
        }
        if (dlg.ShowDialog() != true) return;
        foreach (var (col, box) in checks) col.Visibility = box.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        afterApply?.Invoke();
    }
}

/// <summary>Shared TSV copy for grid selections (visible columns, display order).</summary>
internal static class GridCopy
{
    public static bool Copy(DataGrid grid)
    {
        var items = grid.SelectedItems.Cast<object>().Where(i => i is not null).ToList();
        if (items.Count == 0) return false;
        var cols = grid.Columns.Where(c => c.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(GridMapping.Name(c))).ToList();
        var names = cols.Select(c => GridMapping.Name(c)!).ToList();
        var headers = cols.Select(GridMapping.Header).ToList();
        // DataTable-backed grids (query results, record lists) stay on the DataRowView path;
        // typed (POCO) listing grids resolve values by binding-path property.
        var text = items[0] is DataRowView
            ? FormatTsv(items.Cast<DataRowView>(), names, headers)
            : FormatObjectsTsv(items, names, headers);
        try { Clipboard.SetText(text); return true; }
        catch (ExternalException) { /* Clipboard temporarily busy is common; copying is best-effort. */ return false; }
    }

    public static string FormatTsv(IEnumerable<DataRowView> rows, IReadOnlyList<string> mappingNames, IReadOnlyList<string> headers)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", headers.Select(h => Sanitize(h, false))));
        foreach (var row in rows)
            sb.AppendLine(string.Join("\t", mappingNames.Select(m => Sanitize(row.Row[m], true))));
        return sb.ToString();
    }

    /// <summary>TSV for typed (POCO) grid items: values resolve by binding-path property reflection.</summary>
    public static string FormatObjectsTsv(IEnumerable<object> items, IReadOnlyList<string> mappingNames, IReadOnlyList<string> headers)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", headers.Select(h => Sanitize(h, false))));
        foreach (var item in items)
        {
            var props = item.GetType().GetProperties()
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            sb.AppendLine(string.Join("\t", mappingNames.Select(m =>
                Sanitize(props.TryGetValue(m, out var p) ? p.GetValue(item) : null, true))));
        }
        return sb.ToString();
    }

    private static string Sanitize(object? value, bool guardFormula)
    {
        var s = value switch
        {
            null or DBNull => "",
            string str => str,
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
        s = s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
        // Spreadsheet formula-injection guard: text cells starting with =, +, - or @ get an
        // apostrophe prefix so a copied value can never execute as a formula when pasted.
        // Numeric cells are untouched (a real -4 stays -4).
        if (guardFormula && value is string)
        {
            var t = s.TrimStart();
            if (t.Length > 0 && t[0] is '=' or '+' or '-' or '@')
                s = "'" + s;
        }
        return s;
    }
}

internal static class GridValues
{
    public static bool IsNegativeNumber(object? value) => value switch
    {
        double d => d < 0,
        decimal m => m < 0,
        float f => f < 0,
        long l => l < 0,
        int i => i < 0,
        _ => false
    };
}

/// <summary>
/// Bridges native grid typography to HudHud's theme tokens. Native DataGrid picks up the
/// platform styles from Themes/Platform.xaml; this only pins font/size to the same tokens
/// so every listing surface follows Dark/Light/High-Contrast without touching saved layouts.
/// </summary>
internal static class GridTheme
{
    public static void Apply(DataGrid grid)
    {
        grid.SetResourceReference(TextElement.FontFamilyProperty, "Hh.Font");
        grid.SetResourceReference(TextElement.FontSizeProperty, "Hh.TableCellSize");
    }
}

/// <summary>Shared factory + column helpers for read-only listing surfaces (themed, sortable, resizable/reorderable).</summary>
internal static class Grids
{
    public static DataGrid CreateReadOnly()
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            SelectionMode = DataGridSelectionMode.Extended,
            HeadersVisibility = DataGridHeadersVisibility.Column
        };
        GridTheme.Apply(grid);
        AttachNegativeFormatting(grid);
        return grid;
    }

    public static DataGridTextColumn Text(string header, string path, double width, double minWidth = 60) =>
        new() { Header = header, Binding = new Binding(path), Width = width, MinWidth = minWidth };

    public static DataGridCheckBoxColumn Check(string header, string path, double width, double minWidth = 60) =>
        new() { Header = header, Binding = new Binding(path), Width = width, MinWidth = minWidth };

    // Conditional formatting for numeric columns: negative values in the danger brush (theme-aware).
    // Values resolve from DataRowView rows (record/query grids) or by property reflection (typed grids).
    private static readonly ConcurrentDictionary<(Type Type, string Path), PropertyInfo?> Props = new();

    // The native DataGrid has no per-cell creation event, so cells are (re)formatted whenever
    // the container generator finishes realizing rows (initial load, scroll, reload, sort).
    private static void AttachNegativeFormatting(DataGrid grid)
    {
        grid.ItemContainerGenerator.StatusChanged += (_, _) =>
        {
            if (grid.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
                ApplyNegativeFormatting(grid);
        };
    }

    private static void ApplyNegativeFormatting(DataGrid grid)
    {
        foreach (var cell in FindCells(grid))
        {
            if (GridMapping.Name(cell.Column) is not { } path) continue;
            var item = (VisualTreeHelper.GetParent(cell) as DataGridRow)?.Item;
            object? v = item switch
            {
                null => null,
                DataRowView drv => drv.Row.Table.Columns.Contains(path) ? drv.Row[path] : null,
                _ => Props.GetOrAdd((item.GetType(), path), static k =>
                        k.Type.GetProperty(k.Path, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase))
                    ?.GetValue(item)
            };
            if (GridValues.IsNegativeNumber(v)) cell.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Danger");
            else cell.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private static IEnumerable<DataGridCell> FindCells(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is DataGridCell cell) yield return cell;
            foreach (var nested in FindCells(child)) yield return nested;
        }
    }
}

/// <summary>
/// Generalized per-surface layout binding: persists column order/widths/hidden/row-height
/// (debounced after reorder/resize activity, and always on unload), and (unless copy is
/// disabled for that surface) wires Ctrl+C TSV copy plus the column chooser.
/// </summary>
internal static class GridAttach
{
    private sealed class LayoutBinding
    {
        public required SystemSession Session { get; init; }
        public required string Key { get; init; }
        public string? PinFirst { get; init; }
        public DispatcherTimer? Timer { get; set; }
    }

    private static readonly ConditionalWeakTable<DataGrid, LayoutBinding> Bindings = new();

    public static void Attach(DataGrid grid, SystemSession session, string key, string? pinFirst = null, bool copyEnabled = true)
    {
        var binding = new LayoutBinding { Session = session, Key = key, PinFirst = pinFirst };
        binding.Timer = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => SaveLayout(grid, binding), grid.Dispatcher);
        if (Bindings.TryGetValue(grid, out _)) Bindings.Remove(grid);
        Bindings.Add(grid, binding);
        grid.ColumnReordered += (_, _) =>
        {
            // The pinned column (e.g. row number / record id) always returns to the front.
            if (pinFirst is not null)
                foreach (var c in grid.Columns)
                    if (string.Equals(GridMapping.Name(c), pinFirst, StringComparison.OrdinalIgnoreCase) && c.DisplayIndex != 0)
                        c.DisplayIndex = 0;
            ScheduleSave(binding);
        };
        grid.MouseLeftButtonUp += (_, _) => ScheduleSave(binding);
        grid.Unloaded += (_, _) => { binding.Timer?.Stop(); SaveLayout(grid, binding); };
        if (copyEnabled)
        {
            grid.KeyDown += (_, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { GridCopy.Copy(grid); e.Handled = true; }
            };
            var menu = new ContextMenu { FlowDirection = session.Sys.Context.Display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            menu.Opened += (_, _) => menu.FlowDirection = grid.FlowDirection;
            var copy = new MenuItem { Header = "⧉ نسخ التحديد" };
            copy.Click += (_, _) => GridCopy.Copy(grid);
            menu.Items.Add(copy);
            var choose = new MenuItem { Header = "▦ اختيار الأعمدة" };
            choose.Click += (_, _) => GridColumns.ShowChooser(grid, () => SaveLayout(grid, binding), pinFirst is null ? [] : [pinFirst]);
            menu.Items.Add(choose);
            grid.ContextMenu = menu;
        }
        ApplyBound(grid);
    }

    /// <summary>Re-applies the bound saved layout (call after a Fill rebuilds the columns).</summary>
    public static void ApplyBound(DataGrid grid)
    {
        if (!Bindings.TryGetValue(grid, out var binding)) return;
        if (GridLayoutStore.Load(binding.Session.Sys.Users, binding.Session.User, binding.Key) is { } state)
            GridLayout.Apply(grid, state, binding.PinFirst);
    }

    // Column widths/display indices have no change notifications on the native grid; saves
    // are scheduled on reorder, on mouse-up (which ends a resize drag over the grid), from
    // the column chooser, and always on unload.

    private static void ScheduleSave(LayoutBinding binding)
    {
        binding.Timer?.Stop();
        binding.Timer?.Start();
    }

    private static void SaveLayout(DataGrid grid, LayoutBinding binding)
        => GridLayoutStore.Save(binding.Session.Sys.Users, binding.Session.User, binding.Key, GridLayout.Capture(grid));
}
