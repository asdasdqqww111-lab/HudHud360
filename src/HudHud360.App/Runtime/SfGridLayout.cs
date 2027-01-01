using System.Data;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Engines.Security;
using HudHud360.Security;
using Syncfusion.UI.Xaml.Grid;

namespace HudHud360.App.Runtime;

/// <summary>Per-user SfDataGrid layout persisted via UserService preferences (never touched by theme switches).</summary>
internal sealed class GridColumnState
{
    public List<string> Order { get; set; } = [];
    public Dictionary<string, double> Widths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Hidden { get; set; } = [];
    public double RowHeight { get; set; }
}

/// <summary>Shared SfDataGrid column-layout capture/apply used by RecordGrid and the query results grid.</summary>
internal static class SfGridLayout
{
    public static GridColumnState Capture(SfDataGrid grid) => new()
    {
        Order = grid.Columns.Select(c => c.MappingName ?? "").Where(n => n.Length > 0).ToList(),
        Widths = grid.Columns.Where(c => !string.IsNullOrWhiteSpace(c.MappingName)).ToDictionary(c => c.MappingName!, c => c.Width, StringComparer.OrdinalIgnoreCase),
        Hidden = grid.Columns.Where(c => c.IsHidden && !string.IsNullOrWhiteSpace(c.MappingName)).Select(c => c.MappingName!).ToList(),
        RowHeight = grid.RowHeight
    };

    /// <summary>
    /// Reorders/resizes/hides columns from a saved state. Unknown (removed/renamed) columns are ignored,
    /// new columns append at the end, and the pinned column (e.g. the record id) always stays first —
    /// so a schema change can never break or blank the grid.
    /// </summary>
    public static void Apply(SfDataGrid grid, GridColumnState state, string? pinFirst = null)
    {
        var byName = new Dictionary<string, GridColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in grid.Columns)
            if (!string.IsNullOrWhiteSpace(c.MappingName)) byName[c.MappingName] = c;
        var ordered = new List<GridColumn>();
        if (pinFirst is not null && byName.TryGetValue(pinFirst, out var pinned)) ordered.Add(pinned);
        foreach (var name in state.Order)
        {
            if (pinFirst is not null && string.Equals(name, pinFirst, StringComparison.OrdinalIgnoreCase)) continue;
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
}

/// <summary>Loads/saves <see cref="GridColumnState"/> through the existing per-user preference store. Best-effort: never throws.</summary>
internal static class SfGridLayoutStore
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

/// <summary>Shared column-chooser dialog (visibility toggles via the documented IsHidden, never remove/add).</summary>
internal static class SfGridColumns
{
    public static void ShowChooser(SfDataGrid grid, Action? afterApply = null, params string[] pinned)
    {
        var dlg = new FormDialog("اختيار الأعمدة", 420, "تطبيق");
        var checks = new List<(GridColumn Column, CheckBox Box)>();
        foreach (var col in grid.Columns)
        {
            if (string.IsNullOrWhiteSpace(col.MappingName) || pinned.Contains(col.MappingName, StringComparer.OrdinalIgnoreCase)) continue;
            var box = new CheckBox { Content = col.HeaderText ?? col.MappingName, IsChecked = !col.IsHidden, Margin = new Thickness(0, 3, 0, 3) };
            checks.Add((col, box));
            dlg.AddElement(box);
        }
        if (dlg.ShowDialog() != true) return;
        foreach (var (col, box) in checks) col.IsHidden = box.IsChecked != true;
        afterApply?.Invoke();
    }
}

/// <summary>Shared TSV copy for SfDataGrid selections (visible columns, display order).</summary>
internal static class SfGridCopy
{
    public static bool Copy(SfDataGrid grid)
    {
        var rows = grid.SelectedItems.OfType<DataRowView>().ToList();
        if (rows.Count == 0) return false;
        var cols = grid.Columns.Where(c => !c.IsHidden && !string.IsNullOrWhiteSpace(c.MappingName)).ToList();
        var text = FormatTsv(rows,
            cols.Select(c => c.MappingName!).ToList(),
            cols.Select(c => string.IsNullOrWhiteSpace(c.HeaderText) ? c.MappingName! : c.HeaderText!).ToList());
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

internal static class SfGridValues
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

/// <summary>Conditional formatting for numeric columns: negative values in the danger brush (theme-aware).</summary>
internal sealed class SfNegativeNumberSelector : StyleSelector
{
    public static readonly SfNegativeNumberSelector Instance = new();
    private static readonly Style Negative = new(typeof(GridCell))
    {
        Setters = { new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Hh.Danger")) }
    };

    public override Style? SelectStyle(object item, DependencyObject container)
    {
        if (item is DataRowView { Row: { } row } && container is GridCell { ColumnBase.GridColumn.MappingName: { } name }
            && row.Table.Columns.Contains(name) && SfGridValues.IsNegativeNumber(row[name]))
            return Negative;
        return base.SelectStyle(item, container);
    }
}
