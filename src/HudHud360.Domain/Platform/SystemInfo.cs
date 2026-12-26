namespace HudHud360.Domain.Platform;

/// <summary>Registry entry describing a system (persisted in HudHud360.Platform.db and System.json).</summary>
public sealed class SystemInfo
{
    public string SystemId { get; set; } = Ids.NewSystemId();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Color { get; set; } = "#C9A227";
    public string? Icon { get; set; }
    public bool HasLogo { get; set; }
    public string StoragePath { get; set; } = "";
    public string? TemplateId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastOpenedAt { get; set; }
    public DateTime? LastBackupAt { get; set; }
    public int DesignVersion { get; set; }
    public string AppVersion { get; set; } = "1.1.0";
    public bool IsFavorite { get; set; }
    public string IntegrityStatus { get; set; } = "غير مفحوص";
    public DateTime? IntegrityCheckedAt { get; set; }
}
