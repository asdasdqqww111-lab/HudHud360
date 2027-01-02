using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;

namespace HudHud360.Engines.Platform;

public sealed class BackupManifest
{
    public const string FormatName = "HudHud360.Backup";
    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = 1;
    public string SystemId { get; set; } = "";
    public string SystemName { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string AppVersion { get; set; } = "1.2.1";
    public int DesignVersion { get; set; }
    public int DatabaseVersion { get; set; }
    public string Kind { get; set; } = "manual";
    public string? Note { get; set; }
    public bool PortableKeyIncluded { get; set; }
    public List<ArchiveFileEntry> Files { get; set; } = [];
}

public sealed class PackageManifest
{
    public const string FormatName = "HudHud360.Package";
    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = 1;
    public bool IncludesData { get; set; }
    public bool PortableKeyIncluded { get; set; }
    public SystemInfo Info { get; set; } = new();
    public int DesignVersion { get; set; }
    public int DatabaseVersion { get; set; }
    public string AppVersion { get; set; } = "1.2.1";
    public string CreatedAt { get; set; } = "";
    public List<ArchiveFileEntry> Files { get; set; } = [];
}

public sealed record BackupVerification(bool Ok, List<string> Problems, BackupManifest? Manifest);

public sealed class IntegrityReport
{
    public List<string> Problems { get; } = [];
    public List<string> Checks { get; } = [];
    public bool Ok => Problems.Count == 0;
    public string Status => Ok ? "سليم" : $"توجد {Problems.Count} مشكلة";
}

public sealed class NewSystemRequest
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Color { get; set; } = "#C9A227";
    public string? Icon { get; set; }
    /// <summary>Built-in template id, "custom:{id}" for a saved template, or null for a blank system.</summary>
    public string? TemplateId { get; set; }
    public string AdminUserName { get; set; } = "admin";
    public string AdminDisplayName { get; set; } = "مسؤول النظام";
    public string AdminPassword { get; set; } = "";
}

public sealed class CustomTemplatePayload
{
    public SystemDesign Design { get; set; } = new();
    public List<RoleTemplate> Roles { get; set; } = [];
    public string Icon { get; set; } = "▦";
    public string Color { get; set; } = "#C9A227";
}

/// <summary>
/// Plugin manifest. Declarative parts (templates, blocks, themes) never load code. The optional <see cref="Code"/> part names
/// an assembly whose functions can only run in the isolated HudHud360.PluginHost process, and only after the administrator allows it.
/// </summary>
public sealed class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.2.1";
    public string? Author { get; set; }
    public string? Description { get; set; }
    public string MinAppVersion { get; set; } = "0.1.0";
    /// <summary>Optional upper bound (inclusive); empty = any newer host. Additive (Phase 4).</summary>
    public string MaxAppVersion { get; set; } = "";
    public List<Domain.Logic.BlockDefinition> Blocks { get; set; } = [];
    public List<Domain.Ui.ThemeDef> Themes { get; set; } = [];
    public List<PluginTemplate> Templates { get; set; } = [];
    public PluginCodeSpec? Code { get; set; }
}

public sealed class PluginCodeSpec
{
    /// <summary>Assembly file name relative to the manifest folder, e.g. "MyCompany.Vat.dll".</summary>
    public string Assembly { get; set; } = "";
}

public sealed class PluginTemplate
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Category { get; set; } = "إضافات";
    public CustomTemplatePayload Payload { get; set; } = new();
}
