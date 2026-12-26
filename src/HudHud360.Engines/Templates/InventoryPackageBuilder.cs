using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «نظام إدارة المخزون الاحترافي» in the exact format the
/// platform imports (ZIP containing <c>package.json</c> + <c>design.json</c>, <c>IncludesData=false</c>).
/// Uses the platform's own <see cref="Json"/> serializer and <see cref="ArchiveTools"/> so the produced
/// bytes are byte-for-byte format-compatible with what <c>PlatformService.ExportPackageCore</c> writes for a
/// design-only system — this is the real, supported template import format, not a custom one.
/// </summary>
public static class InventoryPackageBuilder
{
    public const string Version = "1.0.0";
    public const string FileName = "HudHud360-InventoryManagement-1.0.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = InventoryManagementTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#F5A623",
            Icon = "📦"
        };

        var info = new SystemInfo
        {
            SystemId = InventoryManagementTemplate.Id,
            Name = InventoryManagementTemplate.Name,
            Description = "نظام إدارة مخزون احترافي: أصناف بتصنيفات ووحدات، سجل حركات شامل للوارد والصادر، رصيد مشتق من الحركات عبر استعلامات SQL، تقارير واستعلامات وبحث وإعدادات ونسخ احتياطي واستعادة، صلاحيات دقيقة.",
            Color = "#F5A623",
            Icon = "📦",
            HasLogo = false,
            StoragePath = "",
            TemplateId = InventoryManagementTemplate.Id,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow,
            LastOpenedAt = null,
            LastBackupAt = null,
            DesignVersion = 1,
            AppVersion = PlatformService.AppVersion,
            IsFavorite = false,
            IntegrityStatus = "سليم"
        };

        var manifest = new PackageManifest
        {
            Format = PackageManifest.FormatName,
            FormatVersion = 1,
            IncludesData = false,
            PortableKeyIncluded = false,
            Info = info,
            DesignVersion = 1,
            DatabaseVersion = SystemDbInitializer.CurrentVersion,
            AppVersion = PlatformService.AppVersion,
            CreatedAt = DateTime.UtcNow.ToString("O"),
            Files = []
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        if (File.Exists(destination)) File.Delete(destination);
        using (var fs = File.Create(destination))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            ArchiveTools.AddText(zip, "design.json", Json.Serialize(payload));
            ArchiveTools.AddText(zip, "package.json", Json.Serialize(manifest));
        }
        return (destination, ArchiveTools.FileHash(destination));
    }
}
