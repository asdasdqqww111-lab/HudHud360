using HudHud360.Core.Common;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Platform;

/// <summary>Result of creating an isolated sandbox run.</summary>
public sealed record SandboxRun(string Folder, string RunId, string ManifestPath);

/// <summary>
/// Sandbox preview isolation (Phase 4): creates a throwaway folder under
/// %LocalAppData%\HudHud360\Sandbox\&lt;SystemId&gt;\&lt;RunId&gt;\ containing the DRAFT design JSON, a read-only
/// COPY of the production database file (snapshot for inspection/preview tooling), and a manifest.
/// Nothing here ever writes into the production folder — cleanup deletes only inside the sandbox root
/// (guarded path check), so a stray path can never delete real data.
/// </summary>
public sealed class SandboxService
{
    private readonly string _root;

    public SandboxService(string? sandboxRoot = null) =>
        _root = sandboxRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HudHud360", "Sandbox");

    public string Root => _root;

    public SandboxRun Create(string systemId, string systemName, string draftDesignJson, string? productionDbPath, int designVersion)
    {
        if (string.IsNullOrWhiteSpace(systemId)) throw new HudHudException(ErrorCategory.Validation, "معرّف النظام مطلوب لإنشاء بيئة التجربة.");
        var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var folder = Path.Combine(_root, systemId, runId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "design-draft.json"), draftDesignJson);
        string? copiedDb = null, dbSha = null;
        if (!string.IsNullOrEmpty(productionDbPath) && File.Exists(productionDbPath))
        {
            copiedDb = Path.Combine(folder, "System-readonly-copy.db");
            // Shared-read copy: the production DB is usually open by the running app (SQLite WAL),
            // so a plain File.Copy can fail with a sharing violation on Windows. The -wal sidecar
            // (when present) is copied along so the snapshot pair stays consistent for preview.
            CopyShared(productionDbPath, copiedDb);
            var wal = productionDbPath + "-wal";
            if (File.Exists(wal)) CopyShared(wal, copiedDb + "-wal");
            dbSha = ArchiveTools.FileHash(copiedDb);
        }
        var manifest = new
        {
            Kind = "hudhud-sandbox",
            SystemId = systemId,
            SystemName = systemName,
            RunId = runId,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            DesignVersion = designVersion,
            WarningAr = "بيئة تجربة معزولة — نسخة للمعاينة فقط. أي تعديل هنا لا يمس بيانات الإنتاج.",
            CopiedDatabase = copiedDb is null ? null : Path.GetFileName(copiedDb),
            CopiedDatabaseSha256 = dbSha,
        };
        var manifestPath = Path.Combine(folder, "sandbox.json");
        File.WriteAllText(manifestPath, Json.Serialize(manifest));
        return new SandboxRun(folder, runId, manifestPath);
    }

    private static void CopyShared(string source, string dest)
    {
        using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    /// <summary>Deletes a sandbox run folder. Refuses anything outside the sandbox root (safety rail).</summary>
    public void Cleanup(string folder)
    {
        var full = Path.GetFullPath(folder);
        var root = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new HudHudException(ErrorCategory.Validation, "لا يمكن حذف مجلد خارج جذر بيئات التجربة المعزولة.");
        if (Directory.Exists(full)) ArchiveTools.DeleteDirectoryRobust(full);
    }

    /// <summary>Lists existing sandbox run folders for a system (newest first).</summary>
    public IReadOnlyList<string> ListRuns(string systemId)
    {
        var dir = Path.Combine(_root, systemId);
        return Directory.Exists(dir)
            ? Directory.GetDirectories(dir).OrderByDescending(d => d).ToList()
            : [];
    }
}
