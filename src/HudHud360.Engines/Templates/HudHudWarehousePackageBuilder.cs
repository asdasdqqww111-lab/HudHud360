using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «هدهد مخزن» (HudHud Warehouse) in the exact format the
/// platform imports (ZIP containing <c>package.json</c> + <c>design.json</c>, <c>IncludesData=false</c>).
/// Uses the platform's own <see cref="Json"/> serializer and <see cref="ArchiveTools"/> so the produced
/// bytes are byte-for-byte format-compatible with what <c>PlatformService.ExportPackageCore</c> writes for
/// a design-only system — the real, supported template import format, not a custom one. Structure only:
/// no demo or operational data is included (the package starts empty with zero balances).
/// </summary>
public static class HudHudWarehousePackageBuilder
{
    public const string Version = "1.0.0";
    public const string FileName = "HudHud360-HudHudWarehouse-1.0.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = HudHudWarehouseTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#F5A623",
            Icon = "📦"
        };

        var info = new SystemInfo
        {
            SystemId = HudHudWarehouseTemplate.Id,
            Name = HudHudWarehouseTemplate.Name,
            Description = "هدهد مخزن: نظام مخزن أحادي ذكي. حركات وارد/صادر بحفظ مباشر (لا دورة اعتماد)، رصيد مخزون مخزّن يُحدّث ذرياً مع كل حركة (السالب مسموح)، لوحات تحكم وإدارة أصناف وتفاصيل صنف وسجل حركات، جرد مقارن، تقارير وطباعات عربية RTL، نسخ احتياطي، صلاحيات دقيقة. هيكل فقط بلا بيانات تجريبية.",
            Color = "#F5A623",
            Icon = "📦",
            HasLogo = false,
            StoragePath = "",
            TemplateId = HudHudWarehouseTemplate.Id,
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
