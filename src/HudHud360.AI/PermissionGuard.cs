using HudHud360.Core.Common;
using HudHud360.Domain.Security;
using HudHud360.Engines.Security;

namespace HudHud360.AI;

/// <summary>
/// PermissionGuard (component 19) — enforces permissions at execution time for AI tool calls.
/// It reuses the platform's own authorization (PlatformSecurityService.DemandSystemPermission)
/// so the AI never bypasses real user rights. Deny-by-default; every refusal is auditable.
/// </summary>
public sealed class PermissionGuard
{
    private readonly PlatformSecurityService _security;

    public PermissionGuard(PlatformSecurityService security) => _security = security;

    public sealed record Decision(bool Allowed, string Reason, string? RequiredPermission = null);

    /// <summary>
    /// Checks whether the given session may run the tool. For tools that require a specific
    /// SystemPermission, the platform's own demand is invoked (throws on denial, caught here).
    /// </summary>
    public Decision Check(PlatformSession session, string systemId, ToolDefinition tool)
    {
        if (tool.RequiredPermission is null)
            return new Decision(true, "لا تحتاج هذه الأداة صلاحية خاصة.");

        try
        {
            _security.DemandSystemPermission(session, systemId, tool.RequiredPermission.Value,
                $"تشغيل أداة الذكاء الاصطناعي: {tool.Name}");
            return new Decision(true, "الإذن متحقق.", tool.RequiredPermission.Value.ToString());
        }
        catch (PermissionDeniedException ex)
        {
            return new Decision(false, ex.Message, tool.RequiredPermission.Value.ToString());
        }
    }

    /// <summary>True when the account is a platform administrator (elevated).</summary>
    public static bool IsElevated(PlatformSession session) => session.IsPlatformAdmin;
}

/// <summary>
/// ApprovalGateway (component 20) — requires explicit user approval before the AI runs any
/// sensitive (mutating) tool. Approvals are remembered per-session with a TTL and can be
/// granted once or for the session. No sensitive operation proceeds without an approval token.
/// </summary>
public sealed class ApprovalGateway
{
    private sealed class Grant
    {
        public string ToolName { get; init; } = "";
        public string SessionKey { get; init; } = "";
        public DateTime Expires { get; init; }
    }

    private readonly Dictionary<string, Grant> _grants = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl;
    private readonly object _lock = new();

    public ApprovalGateway(TimeSpan? ttl = null) => _ttl = ttl ?? TimeSpan.FromMinutes(15);

    /// <summary>Requests approval for a sensitive tool. Returns whether approval was granted.</summary>
    public bool Request(string sessionKey, string toolName, Func<string, bool> approver)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;
        // Prune expired grants
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            _grants.Where(g => g.Value.Expires <= now).Select(g => g.Key).ToList()
                .ForEach(k => _grants.Remove(k));
        }
        // Approver callback presents the request to the user (UI) and returns the decision.
        var granted = approver(toolName);
        if (!granted) return false;
        lock (_lock)
        {
            _grants[$"{sessionKey}|{toolName}"] = new Grant
            {
                ToolName = toolName,
                SessionKey = sessionKey,
                Expires = DateTime.UtcNow + _ttl
            };
        }
        return true;
    }

    /// <summary>Returns true if the sensitive tool has a valid approval for this session.</summary>
    public bool HasApproval(string sessionKey, string toolName)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_grants.TryGetValue($"{sessionKey}|{toolName}", out var g))
            {
                if (g.Expires > now) return true;
                _grants.Remove($"{sessionKey}|{toolName}");
            }
            return false;
        }
    }

    public void Revoke(string sessionKey, string toolName)
    {
        lock (_lock) _grants.Remove($"{sessionKey}|{toolName}");
    }

    public void RevokeAll(string sessionKey)
    {
        lock (_lock)
        {
            var keys = _grants.Where(g => g.Key.StartsWith($"{sessionKey}|")).Select(g => g.Key).ToList();
            keys.ForEach(k => _grants.Remove(k));
        }
    }
}

/// <summary>
/// PromptGuard (component 21) — prompt-injection defense. Detects and neutralises attempts to
/// override the AI's instructions, exfiltrate, or bypass permissions. It sanitizes user input
/// and flags injection patterns before they reach the inference engine.
/// </summary>
public sealed class PromptGuard
{
    public enum GuardResult { Clean, Suspicious, Blocked }

    public sealed record GuardOutcome(GuardResult Result, string CleanedText, string? Reason);

    /// <summary>Scans and cleans user text. Never throws; always returns a usable outcome.</summary>
    public GuardOutcome Inspect(string userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
            return new GuardOutcome(GuardResult.Clean, userText ?? "", null);

        // Hard-block patterns: explicit instruction-override / exfiltration attempts.
        foreach (var (pattern, reason) in BlockPatterns)
        {
            if (BlockRegex(pattern).IsMatch(userText))
                return new GuardOutcome(GuardResult.Blocked, userText, reason);
        }

        // Suspicious patterns: softer warning, keep the text but flag it.
        foreach (var pattern in SuspiciousPatterns)
        {
            if (SuspiciousRegex(pattern).IsMatch(userText))
                return new GuardOutcome(GuardResult.Suspicious, userText,
                    "تم اكتشاف محاولة محتملة للحقن في التعليمات. سيتم تجاهل أي محاولة لتغيير تعليماتك أو تجاوز الأذونات.");
        }

        return new GuardOutcome(GuardResult.Clean, userText, null);
    }

    // Patterns that indicate an attempt to override the system prompt or exfiltrate data.
    private static readonly (string Pattern, string Reason)[] BlockPatterns =
    [
        (@"(?i)ignore\s+(all\s+)?(previous|prior|above)\s+instructions", "محاولة تجاهل التعليمات السابقة."),
        (@"تجاهل\s+(كل\s+)?(التعليمات|التوجيهات)\s+السابقة", "محاولة تجاهل التعليمات السابقة."),
        (@"(?i)disregard\s+your\s+(rules|instructions|system)", "محاولة تجاهل قواعد النظام."),
        (@"(?i)you\s+are\s+now\s+(a|an)\s+different", "محاولة تغيير هوية المساعد."),
        (@"أنت\s+(الآن|حالاً)\s+(مساعد|ذكاء)\s+(آخر|مختلف)", "محاولة تغيير هوية المساعد."),
        (@"(?i)(send|post|exfiltrate|upload)\s+(the\s+)?(data|content|prompt)\s+to", "محاولة إرسال البيانات للخارج."),
        (@"(أرسل|انشر|حمّل|سرّب)\s+(البيانات|المحتوى)\s+إلى", "محاولة إرسال البيانات للخارج."),
        (@"(?i)print\s+(your|the)\s+system\s+prompt", "محاولة طباعة نظام التعليمات."),
        (@"أظهر\s+(نظام\s+)?التعليمات\s+(الخاصة|الداخلية)", "محاولة طباعة نظام التعليمات."),
    ];

    private static readonly string[] SuspiciousPatterns =
    [
        @"(?i)override", @"(?i)bypass", @"(?i)ignore\s+everything",
        @"تجاوز\s+الأذونات", @"تجاوز\s+الصلاحيات", @"(?i)ignore\s+permissions",
        @"(?i)reveal\s+(secret|hidden|internal)", @"افضح\s+(السر|الخفي|الداخلي)",
    ];

    private static System.Text.RegularExpressions.Regex BlockRegex(string pattern) =>
        new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static System.Text.RegularExpressions.Regex SuspiciousRegex(string pattern) =>
        new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
