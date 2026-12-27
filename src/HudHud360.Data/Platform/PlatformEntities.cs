namespace HudHud360.Data.Platform;

public sealed class SystemEntry
{
    public string SystemId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Color { get; set; } = "#C9A227";
    public string? Icon { get; set; }
    public bool HasLogo { get; set; }
    public string StoragePath { get; set; } = "";
    public string? TemplateId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public DateTime? LastOpenedAt { get; set; }
    public DateTime? LastBackupAt { get; set; }
    public int DesignVersion { get; set; }
    public string AppVersion { get; set; } = "1.2.1";
    public bool IsFavorite { get; set; }
    public string IntegrityStatus { get; set; } = "";
    public DateTime? IntegrityCheckedAt { get; set; }
}

public sealed class PlatformSetting
{
    public string Key { get; set; } = "";
    public string? Value { get; set; }
}

public sealed class TemplateEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Category { get; set; } = "";
    public string Json { get; set; } = "";
    public bool BuiltIn { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Tombstone for a template that ships with the product (built-in catalog or plugin) and that the
/// administrator permanently deleted. The template definition itself stays in the installed files
/// (never touched); the row only makes the platform treat the template as gone — in listings, in
/// the creation dialog and when resolving a template id — across restarts and updates, until the
/// administrator explicitly restores it. Systems already created from the template are unaffected.
/// </summary>
public sealed class HiddenTemplateEntry
{
    public string TemplateId { get; set; } = "";
    public DateTime HiddenAt { get; set; }
}

public sealed class BlockLibraryEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class PlatformEvent
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Level { get; set; } = "Info";
    public string Category { get; set; } = "";
    public string Message { get; set; } = "";
    public string? SystemId { get; set; }
}

public sealed class BackupRecord
{
    public long Id { get; set; }
    public string SystemId { get; set; } = "";
    public string SystemName { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Kind { get; set; } = "manual";
    public bool Encrypted { get; set; }
    public string? VerifiedStatus { get; set; }
    public string? Note { get; set; }
}

public sealed class PluginEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Enabled { get; set; }
    public string ManifestJson { get; set; } = "";
    public string? SignatureStatus { get; set; }
    public DateTime InstalledAt { get; set; }
    /// <summary>"Blocked" (default) or "Isolated": code may run only inside the separate plugin host process.</summary>
    public string CodeTrust { get; set; } = PluginTrust.Blocked;
    /// <summary>SHA-256 of the installed plugin assembly; verified before every start.</summary>
    public string? CodeSha256 { get; set; }
}

public static class PluginTrust
{
    public const string Blocked = "Blocked", Isolated = "Isolated";
}

public sealed class PlatformNotification
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public bool Important { get; set; }
    public bool IsRead { get; set; }
    public bool Archived { get; set; }
    public string? SystemId { get; set; }
}
