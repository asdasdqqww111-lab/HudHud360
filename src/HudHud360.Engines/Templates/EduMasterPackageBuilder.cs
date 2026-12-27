using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for the educational template «الأكاديمية الشاملة»
/// (EduMaster) in the exact format the platform imports (ZIP containing <c>package.json</c> +
/// <c>design.json</c>, <c>IncludesData=false</c>). Mirrors <see cref="NewWarehousePackageBuilder"/>
/// byte-for-byte in structure: the platform's own <see cref="Json"/> serializer and
/// <see cref="ArchiveTools"/> write the files. The resulting file is named
/// <c>HudHud360-EduMaster-1.0.0.hh360</c> and imports through the standard import path
/// (in the template library it appears under its name «الأكاديمية الشاملة — قالب تعليمي»).
/// </summary>
public static class EduMasterPackageBuilder
{
    public const string Version = "1.0.0";
    public const string FileName = "HudHud360-EduMaster-1.0.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = EduMasterTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#2563EB",
            Icon = "🎓"
        };

        var info = new SystemInfo
        {
            SystemId = EduMasterTemplate.Id,
            Name = EduMasterTemplate.Name,
            Description = "قالب تعليمي شامل يمرّن كل استوديوهات المنصة على نظام مدرسة ومكتبة: جداول وعلاقات بأنواع حذف متعددة، قواعد حساب ومنع وإخفاء، استعلامات بانضمامات وتجميعات وعمليات إسقاط، عمليات معقدة (منها عملية مركّبة تستدعي أخرى)، سير عمل (إشعار/مهام/اعتماد)، مخططا كتل، تقارير ولوحات معلومات، رصيد مشتق للمكتبة، وستة أدوار. هيكل فقط بلا بيانات تجريبية — كل عنصر مشروح في وصفه لتعليم المنصة.",
            Color = "#2563EB",
            Icon = "🎓",
            HasLogo = false,
            StoragePath = "",
            TemplateId = EduMasterTemplate.Id,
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
