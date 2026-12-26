namespace HudHud360.Domain.Security;

[Flags]
public enum TablePermission
{
    None = 0, View = 1, Add = 2, Edit = 4, Delete = 8, Approve = 16, Reject = 32, Print = 64, Export = 128, Import = 256,
    Archive = 512, Restore = 1024,
    /// <summary>Free-text search in the table (1.3).</summary>
    Search = 2048,
    /// <summary>Ad-hoc filters built by the user (designed screen filters always apply) (1.3).</summary>
    Filter = 4096,
    /// <summary>Uploading / linking attachments (1.3).</summary>
    Attach = 8192,
    All = View | Add | Edit | Delete | Approve | Reject | Print | Export | Import | Archive | Restore | Search | Filter | Attach
}

[Flags]
public enum SystemPermission
{
    None = 0, Run = 1, Design = 2, ManageUsers = 4, Backup = 8, Restore = 16, ViewAudit = 32, ExportAudit = 64, ManageTasks = 128,
    /// <summary>1.4: create and edit personal report designs (never changes system designs or templates).</summary>
    DesignReports = 256,
    /// <summary>1.4: manage system-level report designs, defaults and which built-in templates are visible in this system.</summary>
    ManageReports = 512,
    All = Run | Design | ManageUsers | Backup | Restore | ViewAudit | ExportAudit | ManageTasks | DesignReports | ManageReports
}

public enum FieldAccess { Edit, ReadOnly, Hidden }
public enum RecordScope { All, Own, FieldMatchesUserAttribute }

public sealed class TableAccess
{
    public TablePermission Permissions { get; set; } = TablePermission.None;
    public RecordScope Scope { get; set; } = RecordScope.All;
    /// <summary>For <see cref="RecordScope.FieldMatchesUserAttribute"/>: field id in table and user attribute key.</summary>
    public string? ScopeFieldId { get; set; }
    public string? ScopeUserAttribute { get; set; }
    public Dictionary<string, FieldAccess> Fields { get; set; } = [];
}

public sealed class PermissionSet
{
    /// <summary>Permission format. Null = written before 1.3 (no Search/Filter/Attach flags): upgraded on read so existing roles keep their behaviour.</summary>
    public int? FormatVersion { get; set; }
    public const int CurrentFormat = 2;

    /// <summary>Pre-1.3 roles: View implied search and filter; Add/Edit implied attaching files.</summary>
    public void UpgradeFormat()
    {
        if (FormatVersion is >= CurrentFormat) return;
        foreach (var ta in Tables.Values) ta.Permissions = UpgradeLegacy(ta.Permissions);
        FormatVersion = CurrentFormat;
    }

    public static TablePermission UpgradeLegacy(TablePermission p)
    {
        if (p.HasFlag(TablePermission.View)) p |= TablePermission.Search | TablePermission.Filter;
        if ((p & (TablePermission.Add | TablePermission.Edit)) != 0) p |= TablePermission.Attach;
        return p;
    }

    public bool IsAdministrator { get; set; }
    public SystemPermission System { get; set; } = SystemPermission.Run;
    public Dictionary<string, TableAccess> Tables { get; set; } = [];
    /// <summary>Screen id → allowed. Missing = allowed if the role can run the system.</summary>
    public Dictionary<string, bool> Screens { get; set; } = [];
    public Dictionary<string, bool> Reports { get; set; } = [];
    public Dictionary<string, bool> Actions { get; set; } = [];
}

public sealed class RoleDef
{
    public string Id { get; set; } = Domain.Ids.New();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public PermissionSet Permissions { get; set; } = new();
    public bool BuiltIn { get; set; }
    /// <summary>A disabled role stays assigned but grants nothing until it is enabled again (1.3).</summary>
    public bool Disabled { get; set; }
    public override string ToString() => Disabled ? Name + " (معطل)" : Name;
}

/// <summary>Role shipped with templates; table permissions referenced by table *name*.</summary>
public sealed class RoleTemplate
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public SystemPermission System { get; set; } = SystemPermission.Run;
    public Dictionary<string, TablePermission> TablesByName { get; set; } = [];
    /// <summary>Action keys granted (true) or denied (false) by the role (1.5).</summary>
    public Dictionary<string, bool> Actions { get; set; } = [];
    /// <summary>Per-table field access by field *name* (1.5).</summary>
    public Dictionary<string, Dictionary<string, FieldAccess>> FieldsByName { get; set; } = [];
}

public sealed class UserAccount
{
    public string Id { get; set; } = Domain.Ids.New();
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    /// <summary>Hashes of previous passwords (newest last), kept only to refuse reuse per the system password-strength history count.</summary>
    public List<string> PasswordHistory { get; set; } = [];
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public List<string> RoleIds { get; set; } = [];
    /// <summary>Free attributes (e.g. Department) used by record-level scopes.</summary>
    public Dictionary<string, string> Attributes { get; set; } = [];
    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? UserName : DisplayName;
}
