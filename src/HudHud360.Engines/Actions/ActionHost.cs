using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Security;

namespace HudHud360.Engines.Actions;

/// <summary>UI capabilities required by navigation/dialog/file actions. Implemented by the Runtime window.
/// When no host is present (automation), UI-only actions are skipped and logged.</summary>
public interface IActionHost
{
    Task ShowMessageAsync(string title, string message, bool isError = false);
    Task<bool> ConfirmAsync(string message);
    Task OpenScreenAsync(string screenId, bool asDialog, bool newTab, ActionContext ctx);
    Task<long?> OpenFormAsync(string formId, long? recordId, ActionContext ctx);
    Task CloseScreenAsync();
    Task NavigateBackAsync();
    Task RefreshAsync(string? componentName);
    Task ApplyFilterAsync(string? componentName, ConditionNode? filter, string? searchText);
    Task<bool> SaveCurrentFormAsync();
    Task<string?> PickOpenFileAsync(string title, string filter);
    Task<string?> PickSaveFileAsync(string title, string defaultName, string filter);
    Task OpenFileAsync(string path);
    Task PrintReportAsync(string reportId, ConditionNode? filter);
    Task OpenImportAsync(TableDef table);
    Task<string?> RunBackupAsync();
    Task RunRestoreAsync();
}

/// <summary>Export capabilities implemented by HudHud360.Reporting and injected at composition time.</summary>
public interface IExportService
{
    string ExportReport(UserSession s, string reportId, string format, string path, ConditionNode? extraFilter = null);
    /// <param name="filter">Designed (screen/action) filter.</param>
    /// <param name="userFilter">Ad-hoc filter typed by the user: needs the Filter right and may not touch hidden fields.</param>
    string ExportTable(UserSession s, TableDef table, string format, string path, ConditionNode? filter = null, string? search = null, ConditionNode? userFilter = null);
    /// <summary>Writes rows computed by an engine (e.g. the item card running balance) with the platform renderers (1.5).
    /// The caller has already enforced permissions.</summary>
    string ExportTabular(UserSession s, TabularExport data, string format, string path) =>
        throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Unexpected, "خدمة تصدير الجداول المحسوبة غير متاحة.");
}

/// <summary>Engine-computed table handed to the export renderers (PDF for printing, XLSX, CSV).</summary>
public sealed class TabularExport
{
    public string Title { get; init; } = "";
    public string? Subtitle { get; init; }
    public string? FilterDescription { get; init; }
    public bool Landscape { get; init; }
    public List<(string Header, bool Numeric, double Width)> Columns { get; } = [];
    public List<string?[]> Rows { get; } = [];
    public string?[] Totals { get; set; } = [];
    public List<string> Signatures { get; } = [];
}

/// <summary>Execution context of an action sequence.</summary>
public sealed class ActionContext
{
    public required UserSession Session { get; init; }
    public IActionHost? Host { get; init; }
    public TableDef? Table { get; set; }
    public long? RecordId { get; set; }
    public Dictionary<string, object?> Record { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object?> Variables { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<long> SelectedIds { get; set; } = [];
    public long? TaskId { get; set; }
    public string Source { get; init; } = "زر";
    /// <summary>Permission key of the component that started the sequence (see UserSession.ActionKeys.Component).</summary>
    public string? ComponentKey { get; init; }
    public int Depth { get; init; }
}

public sealed record ActionLogEntry(DateTime At, string Step, bool Success, string Message);

public sealed class ActionRunResult
{
    public bool Success { get; set; } = true;
    public bool Cancelled { get; set; }
    public bool PermissionDenied { get; set; }
    public List<ActionLogEntry> Log { get; } = [];
    public string? Error { get; set; }
}
