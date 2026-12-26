using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HudHud360.AI;

/// <summary>
/// HeuristicInferenceEngine (component 6) — the always-on, no-model local intelligence.
/// A deterministic, rule-based Arabic-first natural-language understanding engine. It needs
/// no model, no network, no download — it is part of the shipped product and works on the
/// very first launch. It classifies intent, answers platform questions from the knowledge
/// base, proposes systems from natural-language descriptions, and produces JSON/tool calls.
/// </summary>
public sealed partial class HeuristicInferenceEngine
{
    private readonly Tokenizer _tok;

    public HeuristicInferenceEngine(Tokenizer tok) => _tok = tok;

    /// <summary>The kind of request the engine detected.</summary>
    public enum Intent { Greeting, Question, SystemDesign, DataAnalysis, Command, Unknown }

    public sealed record InferenceResult(
        Intent Intent,
        string Text,
        IReadOnlyList<AiToolCall> ToolCalls,
        JsonElement? Structured);

    public InferenceResult Infer(string userText, AiContext ctx)
    {
        var text = userText?.Trim() ?? "";
        if (text.Length == 0)
            return new InferenceResult(Intent.Unknown, "تفضل، ما الذي تريد أن أفعله؟", [], null);

        var lower = text.ToLowerInvariant();

        // Explicit structured requests are the supported UI-to-operation boundary. They are
        // intentionally parsed before natural-language heuristics and still pass permission
        // and approval gates in AiChatService.
        if (TryParseStructuredToolRequest(text, out var structuredCall))
            return new InferenceResult(Intent.Command, "تم استلام طلب منظم. سأتحقق من الصلاحيات وأطلب الموافقة عند الحاجة.", [structuredCall], null);

        // Greeting
        if (IsGreeting(lower))
            return new InferenceResult(Intent.Greeting,
                "مرحباً! أنا ذكاء هدهد ٣٦٠ المحلي. أستطيع تصميم أنظمة من وصفك، تحليل البيانات، الإجابة عن أسئلتك، وتشغيل أدوات النظام تحت إذنك. ماذا تود أن تفعل؟",
                [], null);

        // System design: "اصنع / أنشئ / صمم / جدول ..."
        if (LooksLikeSystemDesign(lower))
            return SystemDesign(lower, text, ctx);

        // Data analysis: "حلل / كم / إحصاء / تقرير عن"
        if (LooksLikeDataAnalysis(lower))
            return DataAnalysis(lower, text, ctx);

        // Command: starts with a verb we can route
        if (LooksLikeCommand(lower))
            return new InferenceResult(Intent.Command,
                "فهمت طلبك كأمر. لتنفيذه بسلاسة وأمان، راجع الأذونات ثم سأطلب موافقتك قبل أي إجراء مؤثّر.",
                [], null);

        // Default: answer from knowledge base / general
        return KnowledgeAnswer(text, ctx);
    }

    private static bool IsGreeting(string l) =>
        l is "مرحبا" or "مرحباً" or "مساء الخير" or "صباح الخير" or "أهلاً" or "أهلا" ||
        l.StartsWith("مرحبا") || l.StartsWith("مساء الخير") || l.StartsWith("صباح الخير");

    private static bool LooksLikeSystemDesign(string l) =>
        l.StartsWith("اصنع") || l.StartsWith("أنشئ") || l.StartsWith("أنشئي") || l.StartsWith("صمم") ||
        l.StartsWith("صممي") || l.StartsWith("صمّم") || l.StartsWith("جدول") ||
        l.Contains("نظام") && (l.Contains("جديد") || l.Contains("صُمم") || l.Contains("صمم") || l.Contains("أنشئ")) ||
        l.Contains("تصميم نظام") || l.Contains("أريد نظام") || l.Contains("لدي فكرة");

    private static bool LooksLikeDataAnalysis(string l) =>
        l.StartsWith("حلل") || l.StartsWith("حللي") || l.StartsWith("كم") || l.StartsWith("إحصاء") ||
        l.StartsWith(" statistics") || l.Contains("تحليل البيانات") || l.Contains("تقرير عن البيانات") ||
        l.Contains("أعداد") && l.Contains("تحليل");

    private static bool LooksLikeCommand(string l) =>
        l.StartsWith("افتح") || l.StartsWith("شغّل") || l.StartsWith("أنشئ") || l.StartsWith("عدّل") ||
        l.StartsWith("احذف") || l.StartsWith("أرسل") || l.StartsWith("ولّد");

    private InferenceResult SystemDesign(string lower, string text, AiContext ctx)
    {
        // Build a structured system proposal from the natural-language description.
        // Reuse the deterministic parsing idea: extract table names and fields.
        var proposal = SystemDesignParser.Parse(text, ctx);
        var json = JsonSerializer.SerializeToElement(proposal, JsonOpts);
        var reply = new StringBuilder();
        reply.AppendLine("فهمت وصفك. أقترح النظام التالي — راجعته ووافق عليه قبل التطبيق:");
        if (proposal.Tables.Count == 0)
            reply.AppendLine("لم أستطع استخراج جداول واضحة من الوصف. حاول ذكر الجداول والحقول، مثل: «جدول العملاء: الاسم، الهاتف، البريد».");
        else
        {
            reply.AppendLine($"• {proposal.Tables.Count} جدول:");
            foreach (var t in proposal.Tables)
                reply.AppendLine($"  - {t.Name} ({t.Fields.Count} حقل)");
        }
        if (proposal.Relations.Count > 0)
            reply.AppendLine($"• {proposal.Relations.Count} علاقة.");
        reply.Append("سأطلب موافقتك قبل إنشاء أي شيء.");
        return new InferenceResult(Intent.SystemDesign, reply.ToString(), [], json);
    }

    private InferenceResult DataAnalysis(string lower, string text, AiContext ctx)
    {
        var json = JsonSerializer.SerializeToElement(new
        {
            intent = "data_analysis",
            request = text,
            note = "سيقوم محلل البيانات باستخراج الإحصائيات من النظام الحالي."
        }, JsonOpts);
        var reply = "طلبك يبدو كتحليل للبيانات. سأعمل على استخراج الإجماليات والتفاصيل من النظام الحالي، وأعرض النتائج في جدول مع إمكانية تصديرها. أخبرني إن كنت تريد تحليلاً محدداً (مثل إجماليات، أو توزيع حسب حقل).";
        return new InferenceResult(Intent.DataAnalysis, reply, [], json);
    }

    private InferenceResult KnowledgeAnswer(string text, AiContext ctx)
    {
        // Try a simple retrieval from the provided knowledge snippets first.
        string? best = null; double bestScore = 0;
        foreach (var snippet in ctx.KnowledgeSnippets)
        {
            var score = Similarity(text, snippet);
            if (score > bestScore) { bestScore = score; best = snippet; }
        }
        if (best is not null && bestScore > 0.18)
        {
            return new InferenceResult(Intent.Question,
                $"{best}\n\n(إجابة محلية من ذاكرة المعرفة — لا اتصال بالإنترنت.)", [], null);
        }
        return new InferenceResult(Intent.Question,
            "سؤال جيد. بما أنني أعمل محلياً ولا أتصل بالإنترنت، سأجيب من معرفة هدهد ٣٦٠ المخزّنة. حاول صياغة السؤال بوضوح، أو اطلب تحليل بيانات أو تصميم نظام، وسأساعدك فوراً.",
            [], null);
    }

    private static bool TryParseStructuredToolRequest(string text, out AiToolCall call)
    {
        call = null!;
        if (!text.TrimStart().StartsWith('{')) return false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var name = root.TryGetProperty("tool", out var tool) ? tool.GetString() :
                root.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
            var args = root.TryGetProperty("arguments", out var arguments) ? arguments :
                root.TryGetProperty("args", out var argsValue) ? argsValue : root;
            if (string.IsNullOrWhiteSpace(name) || args.ValueKind != JsonValueKind.Object) return false;
            call = new AiToolCall(name!, args.Clone(), "طلب منظم صريح من واجهة المستخدم");
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static double Similarity(string a, string b)
    {
        var setA = Tokenize(a);
        var setB = Tokenize(b);
        if (setA.Count == 0 || setB.Count == 0) return 0;
        int inter = setA.Intersect(setB).Count();
        return 2.0 * inter / (setA.Count + setB.Count);
    }

    private static HashSet<string> Tokenize(string s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in ArabicTokenRegex().Matches(s))
            set.Add(m.Value);
        foreach (System.Text.RegularExpressions.Match m in LatinTokenRegex().Matches(s))
            set.Add(m.Value);
        return set;
    }

    [GeneratedRegex(@"[؀-ۿ]+")] private static partial Regex ArabicTokenRegex();
    [GeneratedRegex(@"[A-Za-z0-9_]+")] private static partial Regex LatinTokenRegex();

    internal static readonly JsonSerializerOptions JsonOpts = AiJson.Compact;
}

/// <summary>Shared context handed to the inference engine for one turn.</summary>
public sealed class AiContext
{
    public string SystemPrompt { get; set; } = "";
    public IReadOnlyList<string> KnowledgeSnippets { get; set; } = [];
    public IReadOnlyList<AiMessage> History { get; set; } = [];
    public AiConfiguration Config { get; set; } = AiConfiguration.Default;
}

/// <summary>A single tool call requested by the model/engine.</summary>
public sealed record AiToolCall(string Name, JsonElement Arguments, string? Reason);

/// <summary>A conversation message.</summary>
public sealed record AiMessage(AiRole Role, string Content, IReadOnlyList<AiToolCall>? ToolCalls = null);

public enum AiRole { System, User, Assistant, Tool }
