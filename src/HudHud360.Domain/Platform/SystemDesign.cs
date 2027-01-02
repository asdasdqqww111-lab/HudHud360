using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;

namespace HudHud360.Domain.Platform;

/// <summary>
/// The complete design (metadata) of one system. Persisted as JSON inside System.db and mirrored to System.json.
/// User data is NOT stored here – it lives in real SQLite tables.
/// </summary>
public sealed class SystemDesign
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<TableDef> Tables { get; set; } = [];
    public List<RelationDef> Relations { get; set; } = [];
    public List<ScreenDef> Screens { get; set; } = [];
    public List<FormDef> Forms { get; set; } = [];
    /// <summary>Published form-design snapshots (see FormPublisher). Empty for legacy systems; the live Forms remain the editable drafts.</summary>
    public List<FormVersionSnapshot> FormVersions { get; set; } = [];
    public List<RuleDef> Rules { get; set; } = [];
    public List<WorkflowDef> Workflows { get; set; } = [];
    public List<ReportDef> Reports { get; set; } = [];
    public List<QueryDef> Queries { get; set; } = [];
    public List<BlockGraph> BlockGraphs { get; set; } = [];
    public List<ComplexOperation> ComplexOperations { get; set; } = [];
    public List<NavItem> Navigation { get; set; } = [];
    public NavigationSettings NavigationSettings { get; set; } = new();
    public ThemeDef Theme { get; set; } = new();
    public List<ThemeDef> CustomThemes { get; set; } = [];
    public TaskSettings Tasks { get; set; } = new();
    public SystemSettings Settings { get; set; } = new();
    public string? HomeScreenId { get; set; }
    /// <summary>Native warehouse module (null for other systems). Added in 1.5; older designs simply lack it.</summary>
    public InventoryModuleDef? Inventory { get; set; }
    /// <summary>Native «هدهد مخزن» warehouse template (null for other systems). The warehouse engine activates when enabled.</summary>
    public WarehouseModuleDef? Warehouse { get; set; }
    /// <summary>Derived-balance stock family («مخزن جديد»: balance = SUM of signed movement effects; null elsewhere).</summary>
    public DerivedStockDef? DerivedStock { get; set; }
    /// <summary>Reusable screen layouts saved from the designer (applied as copies).</summary>
    public List<ScreenDef> SavedLayouts { get; set; } = [];

    public TableDef? Table(string? idOrName) => idOrName is null ? null :
        Tables.FirstOrDefault(t => t.Id == idOrName) ?? Tables.FirstOrDefault(t => string.Equals(t.Name, idOrName, StringComparison.OrdinalIgnoreCase));
    public ScreenDef? Screen(string? id) => id is null ? null : Screens.FirstOrDefault(s => s.Id == id || s.Name == id);
    public FormDef? Form(string? id) => id is null ? null : Forms.FirstOrDefault(s => s.Id == id || s.Name == id);
    public ReportDef? Report(string? id) => id is null ? null : Reports.FirstOrDefault(s => s.Id == id || s.Name == id);
    public RelationDef? Relation(string? id) => id is null ? null : Relations.FirstOrDefault(s => s.Id == id);
    public WorkflowDef? Workflow(string? id) => id is null ? null : Workflows.FirstOrDefault(s => s.Id == id || s.Name == id);
    public BlockGraph? BlockGraph(string? id) => id is null ? null : BlockGraphs.FirstOrDefault(s => s.Id == id || s.Name == id);
}

public sealed class TaskSettings
{
    public List<string> Statuses { get; set; } = ["جديدة", "قيد التنفيذ", "بانتظار الاعتماد", "مكتملة", "مرفوضة", "ملغاة"];
    public List<string> Priorities { get; set; } = ["منخفضة", "متوسطة", "عالية", "عاجلة"];
    public string CompletedStatus { get; set; } = "مكتملة";
}

public sealed class SystemSettings
{
    public bool RightToLeft { get; set; } = true;
    public string Language { get; set; } = "ar";
    public string DateFormat { get; set; } = "yyyy/MM/dd";
    /// <summary>Culture name for number separators; empty = standard 1,234.56.</summary>
    public string NumberCulture { get; set; } = "";
    /// <summary>1 = settings honored by the engines (older designs stored an unused "ar-SA" default).</summary>
    public int SettingsVersion { get; set; }
    public List<string> AllowedExtensions { get; set; } =
        [".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".txt", ".csv", ".xlsx", ".xls", ".docx", ".doc", ".pptx", ".zip", ".rar", ".7z", ".mp3", ".mp4", ".json", ".xml"];
    public double MaxAttachmentMb { get; set; } = 100;
    public int AutoBackupHours { get; set; }
    public int BackupRetention { get; set; } = 10;
    public string? BackupFolder { get; set; }
    public int LockoutThreshold { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int MinPasswordLength { get; set; } = 8;
    /// <summary>Composition + reuse-history rules for this system's local accounts (enforced in UserService).</summary>
    public Security.PasswordStrength PasswordStrength { get; set; } = new();
    /// <summary>Minutes without keyboard/mouse input before the open session is logged out (0 = disabled).</summary>
    public int IdleLogoutMinutes { get; set; } = 30;
    /// <summary>When true, the runtime asks for a reason before deleting a record (stored in the audit log).</summary>
    public bool RequireDeleteReason { get; set; }
    /// <summary>Minutes without keyboard/mouse input before the open windows are covered by a password lock
    /// overlay (windows and drafts stay alive underneath). 0 = disabled. Additive (Phase 4); unset designs default off.</summary>
    public int IdleLockMinutes { get; set; }
    /// <summary>Developer mode: reveals technical studio tools (block debugger, unified environment) and internal
    /// names/GUIDs in designer lists. Off by default so day-to-day navigation stays clean (Phase 4).</summary>
    public bool DeveloperMode { get; set; }
}
