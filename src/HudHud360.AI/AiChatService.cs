using System.Text.Json;
using HudHud360.Engines.Security;

namespace HudHud360.AI;

/// <summary>
/// AiChatService (component 22) — orchestrates one AI turn end-to-end:
///   prompt-injection guard → RAG retrieval → inference → permission check → tool execution
///   (with approval gate for sensitive tools) → memory update → response.
/// Local-only: no network, no telemetry. Works with the heuristic engine out of the box and
/// upgrades to the ONNX local model when one is present.
/// </summary>
public sealed class AiChatService
{
    private readonly AiConfiguration _cfg;
    private readonly ModelRegistry _models;
    private readonly Tokenizer _tok;
    private readonly HeuristicInferenceEngine _heuristic;
    private readonly OnnxInferenceEngine _onnx;
    private readonly PromptComposer _composer;
    private readonly ResponseParser _parser;
    private readonly Retriever _retriever;
    private readonly AiMemoryStore _memory;
    private readonly ToolRegistry _tools;
    private readonly PermissionGuard _permission;
    private readonly ApprovalGateway _approval;
    private readonly PromptGuard _guard;
    private readonly InferenceScheduler _scheduler;
    private readonly PlatformSession? _session;
    private readonly string _systemId;
    private readonly Func<string, bool> _approver;

    public AiChatService(
        AiConfiguration cfg, ModelRegistry models, Tokenizer tok,
        HeuristicInferenceEngine heuristic, OnnxInferenceEngine onnx,
        PromptComposer composer, ResponseParser parser, Retriever retriever,
        AiMemoryStore memory, ToolRegistry tools, PermissionGuard permission,
        ApprovalGateway approval, PromptGuard guard, InferenceScheduler scheduler,
        PlatformSession? session, string systemId, Func<string, bool> approver)
    {
        _cfg = cfg; _models = models; _tok = tok;
        _heuristic = heuristic; _onnx = onnx;
        _composer = composer; _parser = parser;
        _retriever = retriever; _memory = memory;
        _tools = tools; _permission = permission;
        _approval = approval; _guard = guard; _scheduler = scheduler;
        _session = session; _systemId = systemId; _approver = approver;
    }

    public sealed record ChatReply(
        string Text,
        HeuristicInferenceEngine.Intent Intent,
        IReadOnlyList<AiToolCall> ToolCalls,
        IReadOnlyList<string> RagSources,
        PromptGuard.GuardResult GuardResult,
        bool OnnxUsed);

    public async Task<ChatReply> ChatAsync(string userText, CancellationToken ct = default)
    {
        // 1. Prompt-injection defense
        var guarded = _guard.Inspect(userText);
        if (guarded.Result == PromptGuard.GuardResult.Blocked)
        {
            var blockedReply = new ChatReply(
                "أعتذر، لكن هذا الطلب يبدو محاولة لتجاوز تعليماتي أو أذوناتك، لذا لم أتمكن من تنفيذه. يمكنني مساعدتك في تصميم أنظمة، تحليل البيانات، أو الإجابة من معرفة المنصة ضمن الصلاحيات المسموحة.",
                HeuristicInferenceEngine.Intent.Unknown, [], [], PromptGuard.GuardResult.Blocked, false);
            _memory.Add(new AiMessage(AiRole.User, userText));
            _memory.Add(new AiMessage(AiRole.Assistant, blockedReply.Text));
            return blockedReply;
        }

        // 2. RAG retrieval
        var rag = _cfg.RetrievalTopK > 0 ? _retriever.Retrieve(guarded.CleanedText, _cfg.RetrievalTopK) : [];

        // 3. Build context and infer
        var ctx = new AiContext
        {
            Config = _cfg,
            KnowledgeSnippets = rag,
            History = _memory.History,
            SystemPrompt = _composer.ComposeSystem(_cfg, _tools.Names)
        };

        var model = _models.Selected;
        bool onnxUsed = false;
        string rawText = "";
        HeuristicInferenceEngine.Intent intent = HeuristicInferenceEngine.Intent.Unknown;
        IReadOnlyList<AiToolCall> toolCalls = [];

        if (model.Backend == "onnx" && _onnx.IsLoaded && _cfg.OnnxEnabled)
        {
            onnxUsed = true;
            var composed = _composer.ComposeUser(guarded.CleanedText, rag, _memory.History);
            rawText = _onnx.Generate(composed, _cfg) ?? "";
        }

        if (string.IsNullOrWhiteSpace(rawText) && _cfg.HeuristicEnabled)
        {
            var heur = _heuristic.Infer(guarded.CleanedText, ctx);
            rawText = heur.Text;
            intent = heur.Intent;
            toolCalls = heur.ToolCalls;
        }

        // If ONNX produced text but no structured intent, try to parse JSON for tool calls.
        if (onnxUsed && toolCalls.Count == 0 && !string.IsNullOrWhiteSpace(rawText))
        {
            var parsed = _parser.Parse(rawText);
            toolCalls = parsed.ToolCalls;
        }

        var replyText = string.IsNullOrWhiteSpace(rawText)
            ? "لم يتوفر محرك استدلال جاهز لهذا الطلب. لم تُنفّذ أي عملية؛ فعّل المحرك الهيوريستيكي أو حمّل نموذج ONNX التجريبي المحلي."
            : rawText;
        var sources = rag.Select(s => s).ToList();

        // 4. Execute tool calls under permission + approval gate
        if (_cfg.ToolCallingEnabled && toolCalls.Count > 0 && _session is not null)
        {
            var executed = new List<string>();
            foreach (var call in toolCalls)
            {
                var def = _tools.Find(call.Name);
                if (def is null) { executed.Add($"تم تجاهل الأداة غير المعروفة: {call.Name}."); continue; }

                var decision = _permission.Check(_session, _systemId, def);
                if (!decision.Allowed)
                {
                    executed.Add($"تم منع أداة «{call.Name}»: {decision.Reason}");
                    continue;
                }

                if (def.Sensitive)
                {
                    // Approval is intentionally per mutation, never a reusable tool/session grant.
                    // This prevents a later model call from silently reusing an earlier consent.
                    if (!_approval.Request(_session.SessionId, call.Name, _approver))
                    {
                        executed.Add($"لم تتم الموافقة على أداة «{call.Name}»، فلم تُشغَّل.");
                        continue;
                    }
                }

                var result = _tools.Invoke(call.Name, call.Arguments, ctx);
                executed.Add(result.Output);
            }
            if (executed.Count > 0)
                replyText = replyText + "\n\nنتائج تنفيذ الأدوات:\n" + string.Join("\n", executed);
        }

        // 5. Memory
        _memory.Add(new AiMessage(AiRole.User, userText));
        _memory.Add(new AiMessage(AiRole.Assistant, replyText));

        return new ChatReply(replyText, intent, toolCalls, sources, guarded.Result, onnxUsed);
    }
}
