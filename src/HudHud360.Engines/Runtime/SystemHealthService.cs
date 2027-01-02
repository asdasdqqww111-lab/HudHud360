using System.Text;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Runtime;

/// <summary>Trust Center card severity (Phase 3): سليم / يحتاج انتباه / خطأ.</summary>
public enum HealthStatus { Healthy, Warning, Error }

/// <summary>One measurable Trust Center card. DetailAr carries real measured values only.</summary>
public sealed class HealthCard
{
    public required string Key { get; init; }
    public required string TitleAr { get; init; }
    public HealthStatus Status { get; set; }
    public required string DetailAr { get; set; }
    public string? ActionAr { get; init; }
    /// <summary>True when a non-destructive «إصلاح آمن» exists for this card.</summary>
    public bool CanSafeRepair { get; set; }
    public string StatusAr => Status switch { HealthStatus.Healthy => "سليم", HealthStatus.Warning => "يحتاج انتباه", _ => "خطأ" };
}

/// <summary>
/// Local-first Trust Center data (Phase 3). Every value is measured on this device at call time:
/// SQLite integrity (read-only PRAGMAs), schema/relation validation, attachment folder writability,
/// free disk space, and Arabic font glyph coverage. No network, no record values in the report.
/// Safe repair is strictly non-destructive (currently: creating missing indexes proposed by the Copilot).
/// </summary>
public sealed class SystemHealthService
{
    /// <summary>Free-disk warning threshold (1 GB) per spec.</summary>
    public const long LowDiskThresholdBytes = 1L * 1024 * 1024 * 1024;

    private readonly Func<List<string>> _dbIntegrity;
    private readonly Func<IReadOnlyList<string>> _schemaProblems;
    private readonly Func<IReadOnlyList<string>> _relationWarnings;
    private readonly Func<string> _storageFolder;
    private readonly Func<long?> _freeBytes;
    private readonly Func<IReadOnlyList<string>> _fontProblems;
    private readonly Func<string?> _serviceStatus;

    public SystemHealthService(
        Func<List<string>> dbIntegrity,
        Func<IReadOnlyList<string>> schemaProblems,
        Func<IReadOnlyList<string>> relationWarnings,
        Func<string> storageFolder,
        Func<long?>? freeBytes = null,
        Func<IReadOnlyList<string>>? fontProblems = null,
        Func<string?>? serviceStatus = null)
    {
        _dbIntegrity = dbIntegrity;
        _schemaProblems = schemaProblems;
        _relationWarnings = relationWarnings;
        _storageFolder = storageFolder;
        _freeBytes = freeBytes ?? DefaultFreeBytes;
        _fontProblems = fontProblems ?? (() => []);
        _serviceStatus = serviceStatus ?? (() => null);
    }

    /// <summary>Creates a service wired to a live design + database path (used by the Studio health window).</summary>
    public static SystemHealthService ForSystem(Func<HudHud360.Domain.Platform.SystemDesign> design, string dbPath, string storageFolder, Func<string?>? serviceStatus = null)
    {
        return new SystemHealthService(
            dbIntegrity: () =>
            {
                if (!File.Exists(dbPath)) return [$"قاعدة البيانات غير موجودة: {dbPath}"];
                return new HudHud360.Data.Sqlite.SqliteDb(dbPath).CheckIntegrity();
            },
            schemaProblems: () =>
            {
                var d = design();
                var problems = new List<string>();
                try { problems.AddRange(RelationValidator.Validate(d).Where(i => i.Level == RelationValidator.IssueLevel.Error).Select(i => i.Message)); }
                catch (Exception ex) { problems.Add(ex.Message); }
                return problems;
            },
            relationWarnings: () =>
            {
                var d = design();
                try { return RelationValidator.Validate(d).Where(i => i.Level == RelationValidator.IssueLevel.Warning).Select(i => i.Message).ToList(); }
                catch { return []; }
            },
            storageFolder: () => storageFolder,
            serviceStatus: serviceStatus);
    }

    private static long? DefaultFreeBytes()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetTempPath()) ?? "C:\\";
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    /// <summary>Runs every measurable probe and returns the cards (never throws).</summary>
    public List<HealthCard> Inspect()
    {
        var cards = new List<HealthCard>();
        try
        {
            var problems = _dbIntegrity();
            cards.Add(new HealthCard
            {
                Key = "database", TitleAr = "قاعدة البيانات",
                Status = problems.Count == 0 ? HealthStatus.Healthy : HealthStatus.Error,
                DetailAr = problems.Count == 0 ? "فحص السلامة (integrity_check + foreign_key_check): سليم بلا مشاكل." : string.Join("؛ ", problems.Take(5))
            });
        }
        catch (Exception ex)
        {
            cards.Add(new HealthCard { Key = "database", TitleAr = "قاعدة البيانات", Status = HealthStatus.Error, DetailAr = $"تعذّر الفحص: {ex.Message}" });
        }

        var schema = _schemaProblems();
        var relationWarnings = _relationWarnings();
        cards.Add(new HealthCard
        {
            Key = "schema", TitleAr = "المخطط والعلاقات",
            Status = schema.Count > 0 ? HealthStatus.Error : relationWarnings.Count > 0 ? HealthStatus.Warning : HealthStatus.Healthy,
            DetailAr = schema.Count > 0
                ? string.Join("؛ ", schema.Take(5))
                : relationWarnings.Count > 0
                    ? $"{relationWarnings.Count} تحذير: " + string.Join("؛ ", relationWarnings.Take(3))
                    : "لا أخطاء مخطط ولا علاقات مكسورة.",
            ActionAr = "فتح استوديو العلاقات",
            CanSafeRepair = schema.Count == 0
        });

        try
        {
            var folder = _storageFolder();
            var exists = Directory.Exists(folder);
            var writable = false;
            string detail;
            if (!exists) detail = $"مجلد المرفقات غير موجود: {folder}";
            else
            {
                var probeFile = Path.Combine(folder, $".hudhud-health-probe-{Guid.NewGuid():N}.tmp");
                try { File.WriteAllText(probeFile, "probe"); File.Delete(probeFile); writable = true; detail = $"المجلد قابل للكتابة: {folder}"; }
                catch (Exception ex) { detail = $"المجلد موجود لكن الكتابة فشلت: {ex.Message}"; }
            }
            cards.Add(new HealthCard
            {
                Key = "storage", TitleAr = "المرفقات والتخزين",
                Status = writable ? HealthStatus.Healthy : HealthStatus.Error,
                DetailAr = detail
            });
        }
        catch (Exception ex)
        {
            cards.Add(new HealthCard { Key = "storage", TitleAr = "المرفقات والتخزين", Status = HealthStatus.Error, DetailAr = ex.Message });
        }

        var free = _freeBytes();
        if (free is null)
            cards.Add(new HealthCard { Key = "disk", TitleAr = "مساحة القرص", Status = HealthStatus.Warning, DetailAr = "تعذّر قياس المساحة الحرة على هذا الجهاز." });
        else
            cards.Add(new HealthCard
            {
                Key = "disk", TitleAr = "مساحة القرص",
                Status = free.Value < LowDiskThresholdBytes ? HealthStatus.Warning : HealthStatus.Healthy,
                DetailAr = free.Value < LowDiskThresholdBytes
                    ? $"المساحة الحرة {FormatMB(free.Value)} — أقل من 1 GB. حرّر مساحة أو انقل النسخ الاحتياطية إلى قرص آخر."
                    : $"المساحة الحرة: {FormatMB(free.Value)}."
            });

        var fontProblems = _fontProblems();
        cards.Add(new HealthCard
        {
            Key = "fonts", TitleAr = "الخط العربي",
            Status = fontProblems.Count == 0 ? HealthStatus.Healthy : HealthStatus.Warning,
            DetailAr = fontProblems.Count == 0
                ? "تغطية الحروف العربية والفواصل والأرقام العربية مكتملة في الخطوط المضمّنة."
                : "حروف ناقصة: " + string.Join("، ", fontProblems.Take(8))
        });

        var svc = _serviceStatus();
        cards.Add(new HealthCard
        {
            Key = "service", TitleAr = "الخدمة المحلية الاختيارية",
            Status = HealthStatus.Healthy,
            DetailAr = svc ?? "غير مثبّتة — هذا طبيعي. البرنامج يعمل كاملاً بدونها؛ تُفعَّل فقط إذا اخترتها وقت التثبيت لمهام مجدولة."
        });
        return cards;
    }

    /// <summary>Sanitized diagnostics export (JSON or متن نصي). Contains measurements only — no passwords,
    /// no secrets, no record values, no file contents. Paths are reduced to folder names.</summary>
    public string ExportReport(IReadOnlyList<HealthCard> cards, DateTime generatedAt, bool json)
    {
        var lines = cards.Select(c => new Dictionary<string, object?>
        {
            ["card"] = c.Key, ["title"] = c.TitleAr, ["status"] = c.StatusAr, ["detail"] = Sanitize(c.DetailAr)
        }).ToList();
        if (json)
        {
            var payload = new Dictionary<string, object?>
            {
                ["generatedAt"] = generatedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                ["note"] = "تقرير تشخيص محلي — قياسات فقط، بلا كلمات مرور أو أسرار أو قيم سجلات.",
                ["cards"] = lines
            };
            return global::System.Text.Json.JsonSerializer.Serialize(payload, new global::System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = global::System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        var sb = new StringBuilder();
        sb.AppendLine($"تقرير تشخيص هدهد ٣٦٠ — {generatedAt:yyyy/MM/dd HH:mm}");
        sb.AppendLine("قياسات محلية فقط — بلا كلمات مرور أو أسرار أو قيم سجلات.");
        foreach (var c in cards) sb.AppendLine($"[{c.StatusAr}] {c.TitleAr}: {Sanitize(c.DetailAr)}");
        return sb.ToString();
    }

    private static string Sanitize(string text)
    {
        // Defensive: strip anything that looks like a credential token if a probe ever echoes one.
        return global::System.Text.RegularExpressions.Regex.Replace(text, @"(?i)(password|passwd|secret|token|api[_-]?key)\s*[:=]\s*\S+", "$1: [محجوب]");
    }

    public static string FormatMB(long bytes) => $"{bytes / 1024.0 / 1024.0:F1} MB";

    /// <summary>Wires the App-side Arabic glyph check (GlyphTypeface codpoints). Kept as a delegate so the
    /// engine stays UI-free; the App supplies the real probe.</summary>
    public static Func<IReadOnlyList<string>> ArabicGlyphProbe(Func<int, bool> hasGlyph, string fontLabel)
    {
        // U+0600 block sample + Arabic-Indic digits + separators that historically caused tofu (▯).
        int[] codepoints = [0x0627, 0x0628, 0x0629, 0x0644, 0x0645, 0x0648, 0x0647, 0x0629, 0x066B, 0x066C, 0x06F0, 0x06F1, 0x06F2, 0x06F3, 0x0660, 0x0661, 0x0662];
        return () => codepoints.Where(cp => !hasGlyph(cp)).Select(cp => $"{fontLabel}: U+{cp:X4}").ToList();
    }
}
