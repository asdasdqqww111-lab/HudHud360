using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «نظام حسين الجديد» in the exact format the platform
/// imports (ZIP containing <c>package.json</c> + <c>design.json</c>, <c>IncludesData=false</c>), mirroring
/// <see cref="HusseinWarehousePackageBuilder"/> byte-for-byte in structure: the platform's own
/// <see cref="Json"/> serializer and <see cref="ArchiveTools"/> write the files, so the package is
/// format-compatible with what the platform itself exports. The resulting file is named
/// <c>HudHud360-HusseinNew-1.0.0.hh360</c> and imports through the standard import path
/// (in the template library it appears under the name «نظام حسين الجديد», in the «مستوردة» category).
/// </summary>
public static class HusseinNewPackageBuilder
{
    public const string Version = "1.0.0";
    public const string FileName = "HudHud360-HusseinNew-1.0.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = HusseinNewTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#0F766E",
            Icon = "🧾"
        };

        var info = new SystemInfo
        {
            SystemId = HusseinNewTemplate.Id,
            Name = HusseinNewTemplate.Name,
            Description = "نظام حسين الجديد: نظام إدارة مخزون إداري لمخزن واحد بهيكلية مستندات حقيقية — رؤوس وتفاصيل بأنواعها الأربعة (وارد/صادر/رصيد افتتاحي/تسوية جرد)، اعتماد وإلغاء بحركات عكسية داخل معاملات ذرية عبر عمليات منشورة، دفتر حركات موقع المصدر الوحيد للرصيد، ترقيم رسمي IN/OUT/OPEN/ADJ-YYYY-NNNN عند الاعتماد، أصناف بكود فريد تلقائي ومعرّف داخلي مستقل حتى مع تشابه الأسماء ولقطات مختومة، جرد بالتقاط دفتري موقّت وتسويات مفحوصة الحداثة، سياسة سالب تنفيذية من الإعدادات، بحث وتقارير وسندات صرف رسمية وصلاحيات وتدقيق ونسخ احتياطي. هيكل فقط بلا بيانات تجريبية.",
            Color = "#0F766E",
            Icon = "🧾",
            HasLogo = false,
            StoragePath = "",
            TemplateId = HusseinNewTemplate.Id,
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
