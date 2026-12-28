using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «مكتب المخاطبات الرسمية» in the exact format the
/// platform imports (ZIP containing <c>package.json</c> + <c>design.json</c>,
/// <c>IncludesData=false</c>), mirroring the other template builders byte-for-byte in structure:
/// the platform's own <see cref="Json"/> serializer and <see cref="ArchiveTools"/> write the
/// files, so the package is format-compatible with what the platform itself exports. The
/// resulting file is named <c>HudHud360-OfficialCorrespondence-1.0.0.hh360</c> and imports
/// through the standard import path (in the template library it appears under the name
/// «مكتب المخاطبات الرسمية», in the «مستوردة» category).
/// </summary>
public static class OfficialCorrespondencePackageBuilder
{
    public const string Version = "1.0.0";
    public const string FileName = "HudHud360-OfficialCorrespondence-1.0.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = OfficialCorrespondenceTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#1E3A5F",
            Icon = "📄"
        };

        var info = new SystemInfo
        {
            SystemId = OfficialCorrespondenceTemplate.Id,
            Name = OfficialCorrespondenceTemplate.Name,
            Description = "مكتب المخاطبات الرسمية: نظام إنشاء وإصدار وحفظ وطباعة الوثائق الرسمية — ملفات هوية متعددة بصور شعار وتوقيع وختم يرفعها المستخدم، أنواع وثائق وحقول مخصصة وقوالب بعناصر نائبة تُعرَّف وقت التشغيل، مسودات بلا رقم، إصدار ذري برقم فريد من تسلسلات (موحد أو لكل نوع مع بادئة وخانات وسنة) ولقطات كاملة محفوظة، سجل صادر ومنع حذف الصادرة، إلغاء بسبب وتصحيح بمسودة مرتبطة، مرفقات منصة مشمولة في النسخ الاحتياطي، تقارير وتصدير Word وPDF، وصلاحيات تنفيذية وتدقيق. هيكل فقط بلا بيانات تجريبية.",
            Color = "#1E3A5F",
            Icon = "📄",
            HasLogo = false,
            StoragePath = "",
            TemplateId = OfficialCorrespondenceTemplate.Id,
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
