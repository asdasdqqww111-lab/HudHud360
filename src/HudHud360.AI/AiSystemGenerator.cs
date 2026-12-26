using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace HudHud360.AI;

internal static class AiJson
{
    public static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
}

/// <summary>
/// AiSystemGenerator (component 23) — turns a natural-language description into a concrete,
/// reviewable system specification (tables, fields, relations, suggested views/permissions).
/// Uses the deterministic SystemDesignParser (no model needed) and can be upgraded by the
/// ONNX engine. Nothing is applied until the user explicitly approves the generated plan.
/// </summary>
public sealed class AiSystemGenerator
{
    private readonly Tokenizer _tok;

    public AiSystemGenerator(Tokenizer tok) => _tok = tok;

    public sealed class SystemPlan
    {
        public string Title { get; set; } = "";
        public List<TablePlan> Tables { get; set; } = [];
        public List<RelationPlan> Relations { get; set; } = [];
        public List<string> Notes { get; set; } = [];
        public string SourceModel { get; set; } = "";
    }
    public sealed class TablePlan
    {
        public string Name { get; set; } = "";
        public List<FieldPlan> Fields { get; set; } = [];
    }
    public sealed class FieldPlan
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "نص";
        public bool Required { get; set; }
        public List<string> Choices { get; set; } = [];
    }
    public sealed class RelationPlan
    {
        public string Parent { get; set; } = "";
        public string Child { get; set; } = "";
        public string Type { get; set; } = "واحد-لـعدة";
    }

    public SystemPlan Generate(string description, AiContext ctx, string modelId)
    {
        var parsed = SystemDesignParser.Parse(description, ctx);
        var plan = new SystemPlan
        {
            Title = DeriveTitle(description),
            SourceModel = modelId,
        };

        foreach (var t in parsed.Tables)
        {
            plan.Tables.Add(new TablePlan
            {
                Name = t.Name,
                Fields = t.Fields.Select(f => new FieldPlan
                {
                    Name = f.Name,
                    Type = f.Type,
                    Required = f.Required,
                    Choices = f.Choices
                }).ToList()
            });
        }
        foreach (var r in parsed.Relations)
        {
            plan.Relations.Add(new RelationPlan
            {
                Parent = r.Parent,
                Child = r.Child,
                Type = r.Type
            });
        }
        plan.Notes.AddRange(parsed.Notes);
        return plan;
    }

    /// <summary>Serializes a plan to a JSON string suitable for preview / approval.</summary>
    public string ToJson(SystemPlan plan) => JsonSerializer.Serialize(plan, AiJson.Pretty);

    private static string DeriveTitle(string description)
    {
        var text = description.Trim();
        // First few words as a title
        var words = text.Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Take(4).ToArray();
        var title = string.Join(' ', words);
        return string.IsNullOrEmpty(title) ? "نظام جديد" : title;
    }
}

/// <summary>
/// AiDataAnalyst (component 24) — analyzes the data in the current system and produces
/// statistics, summaries and suggestions. Works locally on the system's tables/records.
/// </summary>
public sealed class AiDataAnalyst
{
    private readonly Tokenizer _tok;

    public AiDataAnalyst(Tokenizer tok) => _tok = tok;

    public sealed class AnalysisResult
    {
        public string Summary { get; set; } = "";
        public List<StatBlock> Stats { get; set; } = [];
        public List<string> Suggestions { get; set; } = [];
        public string SourceModel { get; set; } = "";
    }
    public sealed class StatBlock
    {
        public string Table { get; set; } = "";
        public int Records { get; set; }
        public List<string> Notes { get; set; } = [];
    }

    /// <summary>
    /// Builds an analysis from a set of table summaries provided by the bound platform tools.
    /// </summary>
    public AnalysisResult Analyze(IReadOnlyList<TableSummary> tables, string focus, string modelId)
    {
        var result = new AnalysisResult { SourceModel = modelId };
        var totalRecords = tables.Sum(t => t.RecordCount);
        var nonEmpty = tables.Where(t => t.RecordCount > 0).ToList();

        result.Summary = $"تم تحليل {tables.Count} جدول، منها {nonEmpty.Count} جدول به بيانات ({totalRecords} سجل). " +
                         (string.IsNullOrWhiteSpace(focus) ? "" : $"التركيز: {focus}.");

        foreach (var t in tables)
        {
            var sb = new StatBlock
            {
                Table = t.Name,
                Records = t.RecordCount,
            };
            if (t.RecordCount == 0) sb.Notes.Add("لا توجد بيانات في هذا الجدول.");
            else sb.Notes.Add($"السجلات: {t.RecordCount}.");
            result.Stats.Add(sb);
        }

        result.Suggestions.Add("راجع الجداول الفارغة وقرر إن كانت ضرورية.");
        result.Suggestions.Add("استخدم التقارير لمتابعة المؤشرات الرئيسية.");
        result.Suggestions.Add("يمكنك طلب تصميم تقرير مخصص من ذكاء هدهد ٣٦٠.");
        return result;
    }

    public string ToJson(AnalysisResult r) => JsonSerializer.Serialize(r, AiJson.Pretty);
}

public sealed record TableSummary(string Name, int RecordCount, int FieldCount);
