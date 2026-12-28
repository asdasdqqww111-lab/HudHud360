using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Builds the importable template package for «مخزن نيو» in the exact format the platform imports
/// (ZIP containing <c>package.json</c> + <c>design.json</c>, <c>IncludesData=false</c>), mirroring
/// the other template builders byte-for-byte in structure: the platform's own <see cref="Json"/>
/// serializer and <see cref="ArchiveTools"/> write the files, so the package is format-compatible
/// with what the platform itself exports. The resulting file is named
/// <c>HudHud360-MakhzanNew-1.1.0.hh360</c> and imports through the standard import path
/// (in the template library it appears under the name «مخزن نيو», in the «مستوردة» category).
/// </summary>
public static class MakhzanNewPackageBuilder
{
    public const string Version = "1.1.0";
    public const string FileName = "HudHud360-MakhzanNew-1.1.0.hh360";

    /// <summary>Builds the package ZIP at <paramref name="destination"/> and returns (path, sha256).</summary>
    public static (string Path, string Sha256) Build(string destination)
    {
        var result = MakhzanNewTemplate.Build();
        var payload = new CustomTemplatePayload
        {
            Design = result.Design,
            Roles = result.Roles,
            Color = "#1D4ED8",
            Icon = "📦"
        };

        var info = new SystemInfo
        {
            SystemId = MakhzanNewTemplate.Id,
            Name = MakhzanNewTemplate.Name,
            Description = "مخزن نيو: نظام إدارة مخزون إداري لمخزن واحد — بطاقة حركة موحدة واحدة للوارد والصادر تتكيف مع النوع (كمية واردة/صادرة ومورد/جهة)، رصيد مشتق دائمًا بحارس منصّة يفرض سياسة السالب، أصناف برقم فريد تلقائي ومنع تطابق كامل (اسم+نوع+وحدة) مع استقلال تام للمتشابهات ولقطات مختومة، رصيد افتتاحي وتسويات جرد كحركات مصنفة، كشف مخزون بأعمدته المطلوبة (الاسم مقترن برقمه أولًا)، إلغاء وتصحيح موثقان بروابط، جرد بالتقاط دفتري وتسويات مفحوصة، ولوحة وتقارير وسند صرف وصلاحيات وتدقيق ونسخ احتياطي. هيكل فقط بلا بيانات تجريبية.",
            Color = "#1D4ED8",
            Icon = "📦",
            HasLogo = false,
            StoragePath = "",
            TemplateId = MakhzanNewTemplate.Id,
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
