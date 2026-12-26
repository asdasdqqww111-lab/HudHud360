using System.Text.Json;
using HudHud360.Domain.Security;

namespace HudHud360.AI;

/// <summary>
/// ToolDefinition (component 17) — schema describing an AI tool (function-calling).
/// </summary>
public sealed class ToolDefinition
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "general";
    /// <summary>True when running this tool can change data / is sensitive and needs approval.</summary>
    public bool Sensitive { get; init; }
    /// <summary>The SystemPermission required to run this tool.</summary>
    public SystemPermission? RequiredPermission { get; init; }
    /// <summary>JSON schema of the arguments.</summary>
    public string ParametersJson { get; init; } = "{}";
    public JsonElement Parameters => JsonSerializer.Deserialize<JsonElement>(ParametersJson);
}

/// <summary>
/// ToolRegistry (component 16) — discovers and registers the AI tools, and validates calls.
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, ToolDefinition> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<JsonElement, AiContext, AiToolResult>> _handlers = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ToolDefinition> All => _tools.Values.ToList();

    public ToolRegistry Register(ToolDefinition def, Func<JsonElement, AiContext, AiToolResult> handler)
    {
        _tools[def.Name] = def;
        _handlers[def.Name] = handler;
        return this;
    }

    public ToolDefinition? Find(string name) => _tools.TryGetValue(name, out var d) ? d : null;

    public IReadOnlyList<string> Names => _tools.Keys.ToList();

    /// <summary>Runs a tool after validation. Never runs unknown tools.</summary>
    public AiToolResult Invoke(string name, JsonElement args, AiContext ctx)
    {
        if (!_handlers.TryGetValue(name, out var handler))
            return AiToolResult.Fail($"الأداة «{name}» غير معروفة.");
        try
        {
            return handler(args, ctx);
        }
        catch (Exception ex)
        {
            return AiToolResult.Fail($"خطأ أثناء تنفيذ الأداة «{name}»: {ex.Message}");
        }
    }
}

/// <summary>Result of executing an AI tool.</summary>
public sealed record AiToolResult(bool Success, string Output, string? ToolName = null)
{
    public static AiToolResult Ok(string output, string? name = null) => new(true, output, name);
    public static AiToolResult Fail(string output, string? name = null) => new(false, output, name);
}

public interface IAiToolBackend
{
    string ListTables();
    string GetTableInfo(string table);
    string QueryRecords(string table, string? filter);
    string CreateRecord(string table, JsonElement values);
}

/// <summary>
/// PlatformToolBinder (component 18) — binds the platform's real engines to AI tools so the
/// intelligence can operate on the actual system (records, schema, templates, reports, etc.)
/// while respecting permissions. The binding is done once at startup; the AI never sees raw
/// engine internals beyond what a tool exposes.
/// </summary>
public sealed class PlatformToolBinder
{
    private readonly ToolRegistry _registry;
    private readonly IAiToolBackend? _backend;

    public PlatformToolBinder(ToolRegistry registry, IAiToolBackend? backend = null)
    {
        _registry = registry;
        _backend = backend;
    }

    public ToolRegistry RegisterStandardTools()
    {
        _registry.Register(new ToolDefinition
        {
            Name = "query_records",
            Description = "استعلام سجلات من جدول في النظام الحالي وعرض النتائج.",
            Category = "data",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = """{"type":"object","properties":{"table":{"type":"string"},"filter":{"type":"string"}},"required":["table"]}"""
        }, (_, __) => _backend is null
            ? AiToolResult.Fail("تعذر تنفيذ الأداة: لا توجد جلسة نظام محددة.", "query_records")
            : AiToolResult.Ok(_backend.QueryRecords(
                GetRequiredString(_, "table"), GetOptionalString(_, "filter")), "query_records"));

        _registry.Register(new ToolDefinition
        {
            Name = "get_table_info",
            Description = "عرض معلومات جدول: الحقول، الأنواع، والعلاقات.",
            Category = "schema",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = """{"type":"object","properties":{"table":{"type":"string"}},"required":["table"]}"""
        }, (_, __) => _backend is null
            ? AiToolResult.Fail("تعذر تنفيذ الأداة: لا توجد جلسة نظام محددة.", "get_table_info")
            : AiToolResult.Ok(_backend.GetTableInfo(GetRequiredString(_, "table")), "get_table_info"));

        _registry.Register(new ToolDefinition
        {
            Name = "list_tables",
            Description = "قائمة الجداول الموجودة في النظام الحالي.",
            Category = "schema",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = "{}"
        }, (_, __) => _backend is null
            ? AiToolResult.Fail("تعذر تنفيذ الأداة: لا توجد جلسة نظام محددة.", "list_tables")
            : AiToolResult.Ok(_backend.ListTables(), "list_tables"));

        _registry.Register(new ToolDefinition
        {
            Name = "create_record",
            Description = "إنشاء سجل جديد في جدول. إجراء مؤثّر يتطلب موافقة.",
            Category = "data",
            Sensitive = true,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = """{"type":"object","properties":{"table":{"type":"string"},"values":{"type":"object"}},"required":["table"]}"""
        }, (_, __) => _backend is null
            ? AiToolResult.Fail("تعذر تنفيذ الأداة: لا توجد جلسة نظام محددة.", "create_record")
            : AiToolResult.Ok(_backend.CreateRecord(
                GetRequiredString(_, "table"), GetRequiredObject(_, "values")), "create_record"));

        _registry.Register(new ToolDefinition
        {
            Name = "run_report",
            Description = "تشغيل تقرير وعرض نتائجه.",
            Category = "reports",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = """{"type":"object","properties":{"report":{"type":"string"}},"required":["report"]}"""
        }, (_, __) => AiToolResult.Fail("أداة التقارير غير موصولة بمحرك التقارير في هذا السياق؛ لم يُنفّذ شيء.", "run_report"));

        _registry.Register(new ToolDefinition
        {
            Name = "list_templates",
            Description = "عرض القوالب الجاهزة المتاحة.",
            Category = "templates",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = "{}"
        }, (_, __) => AiToolResult.Fail("أداة القوالب غير موصولة بمصدر القوالب في هذا السياق؛ لم يُنفّذ شيء.", "list_templates"));

        _registry.Register(new ToolDefinition
        {
            Name = "search_knowledge",
            Description = "البحث في ذاكرة المعرفة عن معلومات عن المنصة.",
            Category = "knowledge",
            Sensitive = false,
            RequiredPermission = SystemPermission.Run,
            ParametersJson = """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}"""
        }, (_, __) => AiToolResult.Fail("أداة المعرفة غير موصولة بمخزن المعرفة في هذا السياق؛ لم يُنفّذ شيء.", "search_knowledge"));

        _registry.Register(new ToolDefinition
        {
            Name = "export_data",
            Description = "تصدير بيانات أو تقرير. إجراء مؤثّر يتطلب موافقة.",
            Category = "data",
            Sensitive = true,
            RequiredPermission = SystemPermission.ExportAudit,
            ParametersJson = """{"type":"object","properties":{"what":{"type":"string"}},"required":["what"]}"""
        }, (_, __) => AiToolResult.Fail("التصدير غير موصول بمحرك تصدير في هذا السياق؛ لم يُنفّذ شيء.", "export_data"));

        return _registry;
    }

    private static string GetRequiredString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new ArgumentException($"المعامل «{name}» مطلوب.");
        return value.GetString()!;
    }

    private static string? GetOptionalString(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static JsonElement GetRequiredObject(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"المعامل «{name}» يجب أن يكون كائناً.");
        return value;
    }
}
