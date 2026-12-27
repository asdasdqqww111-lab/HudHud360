using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «نظام هدهد الذكي لإدارة المخزون» in the exact format the
/// platform imports (ZIP containing <c>package.json</c> + <c>design.json</c>, <c>IncludesData=false</c>).
/// Mirrors <see cref="NewWarehousePackageBuilder"/> byte-for-byte in structure: the platform's own
/// <see cref="Json"/> serializer and <see cref="ArchiveTools"/> write the files, so the package is
/// format-compatible with what the platform itself exports — this is the real, supported template
/// import format, not a custom one. The resulting file is named
/// <c>HudHud360-SmartInventory-1.1.0.hh360</c> and imports through the standard import path
/// (in the template library it appears under the name «نظام هدهد الذكي لإدارة المخزون», in the «مستوردة» category).
/// </summary>
public static class SmartInventoryPackageBuilder
{
    public const string Version = "1.1.0";
    public const string FileName = "HudHud360-SmartInventory-1.1.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = SmartInventoryTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#0B6E4F",
            Icon = "🤖"
        };

        var info = new SystemInfo
        {
            SystemId = SmartInventoryTemplate.Id,
            Name = SmartInventoryTemplate.Name,
            Description = "نظام مخزون ذكي متكامل: أصناف بباركود وموقع وتكلفة، حركات وارد وصادر وتسويات معتمدة بأسباب موثّقة، رصيد مشتق دائمًا (وارد − صادر + تسويات) لا يُخزّن ولا يُدخَل يدويًا، منع الرصيد السالب بإعداد حقيقي، لقطات صنف تلقائية وتاريخ تسجيل تلقائي، تعبئة مورد افتراضي ذكية، كشف تكرار الأسماء والباركودات، تنبيهات انخفاض مصنّفة وفحص كتل وسير عمل مراجعة تسويات، تقارير واستعلامات شاملة ونسخ احتياطي واستعادة. هيكل فقط بلا بيانات تجريبية.",
            Color = "#0B6E4F",
            Icon = "🤖",
            HasLogo = false,
            StoragePath = "",
            TemplateId = SmartInventoryTemplate.Id,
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
