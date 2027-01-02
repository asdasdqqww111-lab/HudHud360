using System.IO.Compression;
using System.Security.Cryptography;
using HudHud360.Core.Common;

namespace HudHud360.Engines.Platform;

public sealed class ArchiveFileEntry
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>Safe zip helpers (zip-slip protection, hashing, size limits).</summary>
internal static class ArchiveTools
{
    public const long MaxEntrySize = 8L * 1024 * 1024 * 1024;

    /// <summary>Ceiling on the total uncompressed size <see cref="ExtractSafe"/> will write — stops multi-entry
    /// disk-fill archives whose entries each stay under the per-entry cap.</summary>
    public const long MaxTotalExtractedSize = 32L * 1024 * 1024 * 1024;

    public static string FileHash(string path)
    {
        // Shared access: callers legitimately hash files the app itself holds open
        // (e.g. the live SQLite database when proving a sandbox copy left production untouched).
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static ArchiveFileEntry AddFile(ZipArchive zip, string sourcePath, string entryPath)
    {
        entryPath = entryPath.Replace('\\', '/');
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using (var src = File.OpenRead(sourcePath))
        using (var dst = entry.Open()) src.CopyTo(dst);
        return new ArchiveFileEntry { Path = entryPath, Size = new FileInfo(sourcePath).Length, Sha256 = FileHash(sourcePath) };
    }

    public static void AddText(ZipArchive zip, string entryPath, string text)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new global::System.Text.UTF8Encoding(false));
        w.Write(text);
    }

    public static string? ReadText(ZipArchive zip, string entryPath)
    {
        var e = zip.GetEntry(entryPath);
        if (e is null) return null;
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    public static IEnumerable<ArchiveFileEntry> AddDirectory(ZipArchive zip, string dir, string prefix)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            yield return AddFile(zip, f, prefix + "/" + Path.GetRelativePath(dir, f).Replace('\\', '/'));
    }

    /// <summary>Extracts all entries into <paramref name="destination"/>, rejecting entries that escape it,
    /// entries over the per-entry cap, or a running total over <paramref name="maxTotalBytes"/>.</summary>
    public static void ExtractSafe(ZipArchive zip, string destination, long maxTotalBytes = MaxTotalExtractedSize)
    {
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        long total = 0;
        foreach (var e in zip.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue;
            var target = Path.GetFullPath(Path.Combine(destination, e.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new HudHudException(ErrorCategory.Integrity, $"الملف يحتوي مساراً غير آمن: {e.FullName}");
            if (e.Length > MaxEntrySize) throw new HudHudException(ErrorCategory.Integrity, "الملف يحتوي عنصراً بحجم غير منطقي.");
            total += e.Length;
            if (total > maxTotalBytes) throw new HudHudException(ErrorCategory.Integrity, "الحجم الإجمالي لعناصر الملف يتجاوز الحد الأقصى الآمن.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
    }

    public static List<string> VerifyEntries(ZipArchive zip, IEnumerable<ArchiveFileEntry> expected)
    {
        var problems = new List<string>();
        foreach (var f in expected)
        {
            var e = zip.GetEntry(f.Path);
            if (e is null) { problems.Add($"الملف مفقود: {f.Path}"); continue; }
            using var s = e.Open();
            var hash = Convert.ToHexString(SHA256.HashData(s));
            if (!string.Equals(hash, f.Sha256, StringComparison.OrdinalIgnoreCase)) problems.Add($"بصمة غير مطابقة: {f.Path}");
        }
        return problems;
    }

    public static long DirectorySize(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    public static void CopyDirectory(string src, string dst)
    {
        if (!Directory.Exists(src)) return;
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }

    public static void DeleteDirectoryRobust(string dir)
    {
        if (!Directory.Exists(dir)) return;
        for (var i = 0; ; i++)
        {
            try { Directory.Delete(dir, true); return; }
            catch (IOException) when (i < 5) { Data.Sqlite.SqliteDb.ReleaseAll(); Thread.Sleep(200 * (i + 1)); }
            catch (UnauthorizedAccessException) when (i < 5) { Thread.Sleep(200 * (i + 1)); }
        }
    }
}
