using System.Collections.Concurrent;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Data.Sqlite;
using HudHud360.Domain.Security;
using HudHud360.Engines.Platform;
using HudHud360.Engines.System;
using HudHud360.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Security;

/// <summary>
/// Proof of a successful platform sign-in. Only <see cref="PlatformSecurityService"/> can create one, and every protected
/// operation re-validates it against the database (session row, account state, security stamp, idle timeout), so a
/// disabled account or an ended session is refused immediately even if the object is still held by the UI.
/// </summary>
public sealed class PlatformSession
{
    internal PlatformSession(string sessionId, PlatformAccount a, DateTime startedAt)
    {
        SessionId = sessionId; AccountId = a.Id; UserName = a.UserName; DisplayName = a.ToString();
        IsPlatformAdmin = a.IsPlatformAdmin; MustChangePassword = a.MustChangePassword; StartedAt = startedAt;
    }

    public string SessionId { get; }
    public string AccountId { get; }
    public string UserName { get; }
    public string DisplayName { get; }
    /// <summary>Snapshot taken at sign-in, used to choose the interface. Authorization always re-reads the account.</summary>
    public bool IsPlatformAdmin { get; }
    public bool MustChangePassword { get; internal set; }
    public DateTime StartedAt { get; }
}

/// <summary>A sensitive operation needs the password again (see <see cref="PlatformSecurityService.Reauthenticate"/>).</summary>
public sealed class ReauthenticationRequiredException(string operation)
    : HudHudException(ErrorCategory.Security, $"العملية «{operation}» حساسة: أعد إدخال كلمة المرور للمتابعة.")
{
    public string Operation { get; } = operation;
}

/// <summary>Raised when an account's access changes so that open windows can refresh or close right away.</summary>
public sealed record AccessChange(string AccountId, string? SystemId, string Reason, bool CanReissue);

/// <summary>
/// Platform identity and access control: accounts, first-run setup, sign-in with lockout, sessions, re-authentication,
/// explicit system assignments, delegated (system-scoped) user management and the append-only security log.
/// Deny by default: anything not explicitly granted is refused, and the refusal is logged.
/// </summary>
public sealed class PlatformSecurityService
{
    private readonly PlatformService _platform;
    private readonly SqliteDb _db;
    private readonly ILogger _log;
    private readonly object _auditLock = new();
    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public const string AdminOnlyMessage = "هذه العملية متاحة لمدير المنصة فقط.";
    public const string NoAccessMessage = "لا تملك صلاحية الوصول إلى هذا النظام.";

    public event Action<AccessChange>? AccessChanged;

    internal PlatformSecurityService(PlatformService platform, string platformDb, ILogger log)
    {
        _platform = platform; _db = new SqliteDb(platformDb); _log = log;
    }

    private DateTime Now => Clock();
    private static string Iso(DateTime d) => d.ToUniversalTime().ToString("o");
    private static DateTime? ParseIso(string? s) => string.IsNullOrEmpty(s) ? null : DateTime.Parse(s, null, global::System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();

    // ------------------------------------------------------------------ policy

    public PlatformSecurityPolicy Policy
    {
        get
        {
            var json = _platform.GetSetting("security_policy");
            PlatformSecurityPolicy p;
            try { p = string.IsNullOrEmpty(json) ? new() : Json.Deserialize<PlatformSecurityPolicy>(json); }
            catch (HudHudException ex) { _log.LogWarning(ex, "سياسة الأمان تالفة؛ تُستخدم القيم الافتراضية"); p = new(); }
            p.Normalize();
            return p;
        }
    }

    public void SetPolicy(PlatformSession s, PlatformSecurityPolicy policy)
    {
        DemandAdmin(s, "تعديل سياسة الأمان", sensitive: true);
        policy.Normalize();
        var old = Policy;
        _platform.SetSettingCore("security_policy", Json.Serialize(policy, false));
        Audit(s, "تعديل سياسة الأمان", details: Json.Serialize(new { Old = old, New = policy }, false));
    }

    // ------------------------------------------------------------------ accounts (storage)

    private static PlatformAccount Read(string json) => Json.Deserialize<PlatformAccount>(json);

    private PlatformAccount? Find(string idOrName)
    {
        using var c = _db.Open();
        var json = c.ExecuteScalar<string?>("SELECT json FROM accounts WHERE id = @x OR user_name = @x COLLATE NOCASE", new { x = idOrName?.Trim() ?? "" });
        return json is null ? null : Read(json);
    }

    private void Write(PlatformAccount a, SqliteConnection? conn = null, SqliteTransaction? tx = null)
    {
        var own = conn is null; var c = conn ?? _db.Open();
        try
        {
            c.Execute("INSERT INTO accounts(id, user_name, is_admin, is_active, json) VALUES (@id, @n, @adm, @act, @j) " +
                      "ON CONFLICT(id) DO UPDATE SET user_name = @n, is_admin = @adm, is_active = @act, json = @j",
                new { id = a.Id, n = a.UserName, adm = a.IsPlatformAdmin ? 1 : 0, act = a.IsActive ? 1 : 0, j = Json.Serialize(a, false) }, tx);
        }
        finally { if (own) c.Dispose(); }
    }

    private List<PlatformAccount> All()
    {
        using var c = _db.Open();
        return c.Query<string>("SELECT json FROM accounts ORDER BY user_name").Select(Read).ToList();
    }

    public bool NeedsSetup
    {
        get { using var c = _db.Open(); return c.ExecuteScalar<long>("SELECT COUNT(*) FROM accounts") == 0; }
    }

    private static string ValidateUserName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 2 or > 64 || name.Any(ch => char.IsWhiteSpace(ch) || ch is '"' or '\'' or ';' or '@' or '\\' or '/'))
            throw new HudHudException(ErrorCategory.Validation, "اسم المستخدم يجب أن يكون من 2 إلى 64 حرفاً دون مسافات أو رموز (\" ' ; @ / \\).");
        return name;
    }

    /// <summary>Enforces the configured composition rules (and, for an existing account, the reuse-history rule).</summary>
    private void EnsurePassword(string password, string userName, PlatformAccount? existing = null)
    {
        var policy = Policy;
        PasswordHasher.EnsurePolicy(password, policy.MinPasswordLength, policy.PasswordStrength, userName);
        if (existing is not null && policy.PasswordStrength.HistoryCount > 0 &&
            PasswordHasher.IsReused(password, existing.PasswordHash, existing.PasswordHistory))
            throw new HudHudException(ErrorCategory.Validation, "لا تجوز إعادة استخدام كلمة مرور سابقة. اختر كلمة مرور جديدة لم تُستعمل من قبل.");
    }

    // ------------------------------------------------------------------ first run, sign-in, sessions

    /// <summary>Creates the first platform administrator. Possible exactly once (no default account or password exists).</summary>
    public PlatformSession SetupFirstAdmin(string userName, string displayName, string password, string? machine = null)
    {
        userName = ValidateUserName(userName);
        EnsurePassword(password, userName);
        var a = new PlatformAccount { UserName = userName, DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName : displayName.Trim(), PasswordHash = PasswordHasher.Hash(password), IsPlatformAdmin = true };
        using (var c = _db.Open())
        using (var tx = c.BeginTransaction(deferred: false))
        {
            if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM accounts", transaction: tx) > 0)
                throw new HudHudException(ErrorCategory.Conflict, "تم إعداد مدير المنصة مسبقاً. سجّل الدخول بحسابك.");
            Write(a, c, tx);
            tx.Commit();
        }
        Audit(null, "إعداد أول تشغيل: إنشاء مدير المنصة", target: a.UserName, accountId: a.Id, userName: a.UserName);
        return Login(userName, password, machine);
    }

    public PlatformSession Login(string userName, string password, string? machine = null)
    {
        const string generic = "اسم المستخدم أو كلمة المرور غير صحيحة.";
        var policy = Policy;
        var a = Find(userName ?? "");
        if (a is null) { Audit(null, "تسجيل دخول", target: userName, result: "فشل", details: "مستخدم غير موجود", userName: userName); throw new HudHudException(ErrorCategory.Security, generic); }
        if (!a.IsActive) { Audit(null, "تسجيل دخول", target: a.UserName, result: "فشل", details: "حساب معطل", accountId: a.Id, userName: a.UserName); throw new HudHudException(ErrorCategory.Security, "هذا الحساب معطل. تواصل مع مدير المنصة."); }
        if (a.LockedUntil is { } until && until > Now)
        {
            Audit(null, "تسجيل دخول", target: a.UserName, result: "فشل", details: "حساب مقفل", accountId: a.Id, userName: a.UserName);
            throw new HudHudException(ErrorCategory.Security, $"الحساب مقفل مؤقتاً بسبب محاولات فاشلة متكررة. حاول بعد {Math.Ceiling((until - Now).TotalMinutes)} دقيقة.");
        }
        if (!PasswordHasher.Verify(password, a.PasswordHash))
        {
            RegisterFailure(a, policy);
            Audit(null, "تسجيل دخول", target: a.UserName, result: "فشل", details: "كلمة مرور خاطئة", accountId: a.Id, userName: a.UserName);
            throw new HudHudException(ErrorCategory.Security, generic);
        }
        a.FailedAttempts = 0; a.LockedUntil = null; a.LastLoginAt = Now;
        if (PasswordHasher.NeedsRehash(a.PasswordHash)) a.PasswordHash = PasswordHasher.Hash(password);
        Write(a);
        var id = Domain.Ids.New() + Domain.Ids.New();
        using (var c = _db.Open())
            c.Execute("INSERT INTO platform_sessions(id, account_id, user_name, stamp, started_at, last_seen_at, machine) VALUES (@id, @a, @u, @st, @now, @now, @m)",
                new { id, a = a.Id, u = a.UserName, st = a.SecurityStamp, now = Iso(Now), m = machine });
        Audit(a, "تسجيل دخول", details: machine);
        return new PlatformSession(id, a, Now);
    }

    private void RegisterFailure(PlatformAccount a, PlatformSecurityPolicy policy)
    {
        a.FailedAttempts++;
        if (a.FailedAttempts >= policy.LockoutThreshold) { a.LockedUntil = Now.AddMinutes(policy.LockoutMinutes); a.FailedAttempts = 0; }
        Write(a);
    }

    public void Logout(PlatformSession s, string reason = "تسجيل خروج")
    {
        EndSessionRow(s.SessionId, reason);
        RevokeLive(e => e.PlatformSessionId == s.SessionId, reason);
        Audit(s, "تسجيل خروج", details: reason == "تسجيل خروج" ? null : reason);
    }

    /// <summary>Records activity (call at most every few seconds from the UI).</summary>
    public void Touch(PlatformSession s)
    {
        using var c = _db.Open();
        c.Execute("UPDATE platform_sessions SET last_seen_at = @now WHERE id = @id AND ended_at IS NULL", new { id = s.SessionId, now = Iso(Now) });
    }

    private void EndSessionRow(string sessionId, string reason)
    {
        using var c = _db.Open();
        c.Execute("UPDATE platform_sessions SET ended_at = @now, end_reason = @r WHERE id = @id AND ended_at IS NULL", new { id = sessionId, now = Iso(Now), r = reason });
    }

    /// <summary>Marks sessions left open by a crash as ended (called at application start).</summary>
    public int EndStaleSessions(string reason = "إغلاق غير طبيعي للبرنامج")
    {
        using var c = _db.Open();
        return c.Execute("UPDATE platform_sessions SET ended_at = @now, end_reason = @r WHERE ended_at IS NULL", new { now = Iso(Now), r = reason });
    }

    /// <summary>
    /// Re-validates a session against the database. Throws <see cref="ErrorCategory.Security"/> when the session ended,
    /// timed out, the account was disabled/locked or its security stamp changed (password reset, sessions ended…).
    /// </summary>
    public PlatformAccount Verify(PlatformSession? s)
    {
        if (s is null) throw new HudHudException(ErrorCategory.Security, "يجب تسجيل الدخول أولاً.");
        (string stamp, string last, string? ended, string? reason)? row;
        using (var c = _db.Open())
            row = c.QueryFirstOrDefault<(string, string, string?, string?)?>("SELECT stamp, last_seen_at, ended_at, end_reason FROM platform_sessions WHERE id = @id AND account_id = @a", new { id = s.SessionId, a = s.AccountId });
        if (row is null) throw new HudHudException(ErrorCategory.Security, "جلسة غير معروفة. سجّل الدخول من جديد.");
        if (row.Value.ended is not null) throw new HudHudException(ErrorCategory.Security, "انتهت الجلسة: " + (row.Value.reason ?? "تسجيل خروج"));
        var a = Find(s.AccountId);
        string? end = a is null ? "الحساب غير موجود."
            : !a.IsActive ? "تم تعطيل الحساب."
            : a.SecurityStamp != row.Value.stamp ? "تغيّرت بيانات الدخول أو أُنهيت الجلسات من قبل مدير المنصة."
            : null;
        var idle = Policy.IdleMinutes;
        if (end is null && idle > 0 && ParseIso(row.Value.last) is { } seen && Now - seen >= TimeSpan.FromMinutes(idle))
            end = $"انتهت الجلسة بعد {idle} دقيقة دون نشاط.";
        if (end is not null)
        {
            EndSessionRow(s.SessionId, end);
            RevokeLive(e => e.PlatformSessionId == s.SessionId, end);
            throw new HudHudException(ErrorCategory.Security, "انتهت الجلسة: " + end);
        }
        return a!;
    }

    /// <summary>
    /// Like <see cref="Verify"/>, but also refuses accounts that must change their password first: until they do, the only
    /// things such a session can do are changing the password and signing out.
    /// </summary>
    private PlatformAccount Ready(PlatformSession? s)
    {
        var a = Verify(s);
        if (a.MustChangePassword) throw new HudHudException(ErrorCategory.Security, "يجب تغيير كلمة المرور قبل المتابعة.");
        return a;
    }

    public bool IsAdmin(PlatformSession s)
    {
        try { return Verify(s).IsPlatformAdmin; }
        catch (HudHudException ex) when (ex.Category == ErrorCategory.Security) { return false; }
    }

    /// <summary>Authorizes a platform-administration operation. Refusals are written to the security log.</summary>
    public PlatformAccount DemandAdmin(PlatformSession? s, string operation, bool sensitive = false, string? systemId = null, string? target = null)
    {
        PlatformAccount a;
        try { a = Ready(s); }
        catch (HudHudException ex) when (ex.Category == ErrorCategory.Security)
        {
            Audit(s, operation, systemId, target, "مرفوض", ex.UserMessage);
            throw;
        }
        if (!a.IsPlatformAdmin)
        {
            Audit(s, operation, systemId, target, "مرفوض", "ليس مدير منصة");
            throw new PermissionDeniedException(AdminOnlyMessage);
        }
        if (sensitive)
        {
            using var c = _db.Open();
            var until = ParseIso(c.ExecuteScalar<string?>("SELECT elevated_until FROM platform_sessions WHERE id = @id", new { id = s!.SessionId }));
            if (until is null || until < Now) throw new ReauthenticationRequiredException(operation);
        }
        return a;
    }

    /// <summary>Confirms the password for sensitive operations (valid for <see cref="PlatformSecurityPolicy.ReauthMinutes"/>).</summary>
    public void Reauthenticate(PlatformSession s, string password)
    {
        var a = Verify(s);
        if (!PasswordHasher.Verify(password, a.PasswordHash))
        {
            RegisterFailure(a, Policy);
            Audit(s, "إعادة المصادقة", result: "فشل");
            throw new HudHudException(ErrorCategory.Security, "كلمة المرور غير صحيحة.");
        }
        a.FailedAttempts = 0; Write(a);
        using var c = _db.Open();
        c.Execute("UPDATE platform_sessions SET elevated_until = @u WHERE id = @id", new { id = s.SessionId, u = Iso(Now.AddMinutes(Policy.ReauthMinutes)) });
        Audit(s, "إعادة المصادقة");
    }

    // ------------------------------------------------------------------ account administration

    public PlatformAccount Me(PlatformSession s) => Strip(Verify(s));

    private static PlatformAccount Strip(PlatformAccount a) { var c = Json.DeepClone(a); c.PasswordHash = ""; c.SecurityStamp = ""; return c; }

    public List<PlatformAccount> Accounts(PlatformSession s, string? search = null)
    {
        DemandAdmin(s, "عرض المستخدمين");
        var q = All().Select(Strip);
        if (!string.IsNullOrWhiteSpace(search))
            q = q.Where(a => a.UserName.Contains(search, StringComparison.CurrentCultureIgnoreCase) || a.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase) || (a.Email ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase));
        return q.ToList();
    }

    public PlatformAccount CreateAccount(PlatformSession s, PlatformAccount account, string password, bool mustChangePassword = true)
    {
        DemandAdmin(s, "إنشاء مستخدم", sensitive: account.IsPlatformAdmin, target: account.UserName);
        account.UserName = ValidateUserName(account.UserName);
        if (Find(account.UserName) is not null) throw new HudHudException(ErrorCategory.Conflict, "اسم المستخدم مستخدم مسبقاً.");
        EnsurePassword(password, account.UserName);
        var a = new PlatformAccount
        {
            UserName = account.UserName, DisplayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.UserName : account.DisplayName.Trim(),
            Email = account.Email, IsPlatformAdmin = account.IsPlatformAdmin, IsActive = account.IsActive, Attributes = new(account.Attributes), Notes = account.Notes,
            PasswordHash = PasswordHasher.Hash(password), MustChangePassword = mustChangePassword
        };
        Write(a);
        Audit(s, "إنشاء مستخدم", target: a.UserName, details: Json.Serialize(new { a.DisplayName, a.IsPlatformAdmin, a.IsActive, a.MustChangePassword }, false));
        return Strip(a);
    }

    /// <summary>Updates profile fields and the administrator flag (password and stamp are never taken from the input).</summary>
    public PlatformAccount UpdateAccount(PlatformSession s, PlatformAccount input)
    {
        var cur = Find(input.Id) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        var adminChange = cur.IsPlatformAdmin != input.IsPlatformAdmin;
        DemandAdmin(s, "تعديل مستخدم", sensitive: adminChange, target: cur.UserName);
        var name = ValidateUserName(input.UserName);
        if (Find(name) is { } other && other.Id != cur.Id) throw new HudHudException(ErrorCategory.Conflict, "اسم المستخدم مستخدم مسبقاً.");
        var before = new { cur.UserName, cur.DisplayName, cur.Email, cur.IsPlatformAdmin, cur.IsActive };
        cur.UserName = name; cur.DisplayName = string.IsNullOrWhiteSpace(input.DisplayName) ? name : input.DisplayName.Trim();
        cur.Email = input.Email; cur.Attributes = new(input.Attributes); cur.Notes = input.Notes;
        if (adminChange)
        {
            if (!input.IsPlatformAdmin) GuardLastAdmin(cur.Id);
            cur.IsPlatformAdmin = input.IsPlatformAdmin;
            cur.SecurityStamp = Domain.Ids.New();          // the account's open sessions must sign in again with the new role
        }
        Write(cur);
        if (adminChange) RevokeAccount(cur.Id, "تغيّر دور الحساب في المنصة.", reissue: false);
        Audit(s, adminChange ? (cur.IsPlatformAdmin ? "منح صلاحية مدير المنصة" : "سحب صلاحية مدير المنصة") : "تعديل مستخدم", target: cur.UserName,
            details: Json.Serialize(new { Before = before, After = new { cur.UserName, cur.DisplayName, cur.Email, cur.IsPlatformAdmin, cur.IsActive } }, false));
        return Strip(cur);
    }

    private void GuardLastAdmin(string exceptAccountId)
    {
        if (!All().Any(a => a.Id != exceptAccountId && a.IsActive && a.IsPlatformAdmin))
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن إزالة آخر مدير منصة نشط.");
    }

    public void SetActive(PlatformSession s, string accountId, bool active)
    {
        var a = Find(accountId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        DemandAdmin(s, active ? "تفعيل مستخدم" : "تعطيل مستخدم", target: a.UserName);
        if (!active && a.IsPlatformAdmin) GuardLastAdmin(a.Id);
        if (!active && a.Id == s.AccountId) throw new HudHudException(ErrorCategory.Conflict, "لا يمكنك تعطيل حسابك الحالي.");
        a.IsActive = active;
        if (active) { a.FailedAttempts = 0; a.LockedUntil = null; a.DisabledAt = null; }
        else { a.DisabledAt = Now; a.SecurityStamp = Domain.Ids.New(); }
        Write(a);
        if (!active) { EndAllSessionRows(a.Id, "تم تعطيل الحساب."); RevokeAccount(a.Id, "تم تعطيل الحساب.", reissue: false); }
        Audit(s, active ? "تفعيل مستخدم" : "تعطيل مستخدم", target: a.UserName);
    }

    public void ResetPassword(PlatformSession s, string accountId, string newPassword, bool mustChange = true)
    {
        var a = Find(accountId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        DemandAdmin(s, "إعادة تعيين كلمة مرور", sensitive: true, target: a.UserName);
        EnsurePassword(newPassword, a.UserName, a);
        PasswordHasher.PushHistory(a.PasswordHistory, a.PasswordHash, Policy.PasswordStrength.HistoryCount);
        a.PasswordHash = PasswordHasher.Hash(newPassword); a.MustChangePassword = mustChange; a.FailedAttempts = 0; a.LockedUntil = null;
        a.SecurityStamp = Domain.Ids.New();
        Write(a);
        if (a.Id != s.AccountId) { EndAllSessionRows(a.Id, "أعاد مدير المنصة تعيين كلمة المرور."); RevokeAccount(a.Id, "أعاد مدير المنصة تعيين كلمة المرور.", reissue: false); }
        else KeepCurrentSession(s, a);
        Audit(s, "إعادة تعيين كلمة مرور", target: a.UserName, details: mustChange ? "يجب التغيير عند الدخول" : null); // never the password itself
    }

    public void ChangeOwnPassword(PlatformSession s, string current, string newPassword)
    {
        var a = Verify(s);
        if (!PasswordHasher.Verify(current, a.PasswordHash))
        {
            RegisterFailure(a, Policy);
            Audit(s, "تغيير كلمة المرور", result: "فشل", details: "كلمة المرور الحالية غير صحيحة");
            throw new HudHudException(ErrorCategory.Security, "كلمة المرور الحالية غير صحيحة.");
        }
        if (current == newPassword) throw new HudHudException(ErrorCategory.Validation, "اختر كلمة مرور مختلفة عن الحالية.");
        EnsurePassword(newPassword, a.UserName, a);
        PasswordHasher.PushHistory(a.PasswordHistory, a.PasswordHash, Policy.PasswordStrength.HistoryCount);
        a.PasswordHash = PasswordHasher.Hash(newPassword); a.MustChangePassword = false; a.SecurityStamp = Domain.Ids.New();
        Write(a);
        KeepCurrentSession(s, a);   // other sessions of this account end; this one continues
        s.MustChangePassword = false;
        Audit(s, "تغيير كلمة المرور");
    }

    private void KeepCurrentSession(PlatformSession s, PlatformAccount a)
    {
        using var c = _db.Open();
        c.Execute("UPDATE platform_sessions SET stamp = @st WHERE id = @id", new { st = a.SecurityStamp, id = s.SessionId });
        c.Execute("UPDATE platform_sessions SET ended_at = @now, end_reason = @r WHERE account_id = @a AND id <> @id AND ended_at IS NULL",
            new { a = a.Id, id = s.SessionId, now = Iso(Now), r = "تغيّرت كلمة المرور." });
    }

    private void EndAllSessionRows(string accountId, string reason)
    {
        using var c = _db.Open();
        c.Execute("UPDATE platform_sessions SET ended_at = @now, end_reason = @r WHERE account_id = @a AND ended_at IS NULL", new { a = accountId, now = Iso(Now), r = reason });
    }

    /// <summary>Ends every session of an account immediately (open system windows lose all rights at once).</summary>
    public void EndSessions(PlatformSession s, string accountId)
    {
        var a = Find(accountId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        DemandAdmin(s, "إنهاء جلسات مستخدم", target: a.UserName);
        a.SecurityStamp = Domain.Ids.New();
        Write(a);
        EndAllSessionRows(a.Id, "أنهى مدير المنصة الجلسات.");
        RevokeAccount(a.Id, "أنهى مدير المنصة الجلسات.", reissue: false);
        Audit(s, "إنهاء جلسات مستخدم", target: a.UserName);
    }

    public List<PlatformSessionRecord> Sessions(PlatformSession s, string? accountId = null, bool activeOnly = true, int limit = 500)
    {
        DemandAdmin(s, "عرض الجلسات");
        using var c = _db.Open();
        var rows = c.Query<(string Id, string AccountId, string UserName, string Started, string Last, string? Ended, string? Reason, string? Machine)>(
            "SELECT id, account_id, user_name, started_at, last_seen_at, ended_at, end_reason, machine FROM platform_sessions" +
            " WHERE (@a IS NULL OR account_id = @a) AND (@act = 0 OR ended_at IS NULL) ORDER BY started_at DESC LIMIT @l",
            new { a = accountId, act = activeOnly ? 1 : 0, l = limit });
        return rows.Select(r => new PlatformSessionRecord
        {
            Id = r.Id[..Math.Min(8, r.Id.Length)], AccountId = r.AccountId, UserName = r.UserName, StartedAt = ParseIso(r.Started) ?? default,
            LastSeenAt = ParseIso(r.Last) ?? default, EndedAt = ParseIso(r.Ended), EndReason = r.Reason, Machine = r.Machine
        }).ToList();
    }

    // ------------------------------------------------------------------ assignments

    private static SystemAssignment ReadAssignment(string json) => Json.Deserialize<SystemAssignment>(json);

    private List<SystemAssignment> AssignmentsWhere(string where, object args)
    {
        using var c = _db.Open();
        return c.Query<string>("SELECT json FROM assignments WHERE " + where, args).Select(ReadAssignment).ToList();
    }

    private SystemAssignment? AssignmentFor(string accountId, string systemId) =>
        AssignmentsWhere("account_id = @a AND system_id = @s", new { a = accountId, s = systemId }).FirstOrDefault();

    private void WriteAssignment(SystemAssignment x)
    {
        using var c = _db.Open();
        c.Execute("INSERT INTO assignments(id, account_id, system_id, json) VALUES (@id, @a, @s, @j) ON CONFLICT(id) DO UPDATE SET json = @j",
            new { id = x.Id, a = x.AccountId, s = x.SystemId, j = Json.Serialize(x, false) });
    }

    /// <summary>Roles and user profiles stored in a system database (read without opening the system's services).</summary>
    private (List<RoleDef> Roles, List<UserAccount> Users) SystemDirectory(string systemId)
    {
        var info = _platform.GetCore(systemId);
        var path = new SystemPaths(info.StoragePath).Database;
        if (!File.Exists(path)) throw new HudHudException(ErrorCategory.NotFound, "قاعدة بيانات النظام غير موجودة.");
        using var c = new SqliteDb(path).Open();
        var roles = c.Query<string>("SELECT json FROM _hh_roles").Select(Json.Deserialize<RoleDef>).ToList();
        foreach (var r in roles) r.Permissions.UpgradeFormat();
        var users = c.Query<string>("SELECT json FROM _hh_users").Select(Json.Deserialize<UserAccount>).ToList();
        return (roles, users);
    }

    public List<RoleDef> SystemRoles(PlatformSession s, string systemId)
    {
        var a = Ready(s);
        if (!a.IsPlatformAdmin && !HasDelegated(a, systemId, SystemPermission.ManageUsers)) { DenySystem(s, "عرض أدوار نظام", systemId); }
        return SystemDirectory(systemId).Roles.OrderBy(r => r.Name).ToList();
    }

    /// <summary>Local (pre-1.3) user profiles of a system that a platform account may be linked to.</summary>
    public List<UserAccount> LinkableProfiles(PlatformSession s, string systemId)
    {
        DemandAdmin(s, "عرض ملفات مستخدمي نظام", systemId: systemId);
        var linked = AssignmentsWhere("system_id = @s", new { s = systemId }).Select(x => x.LinkedSystemUserId).Where(x => x is not null).ToHashSet();
        return SystemDirectory(systemId).Users.Where(u => !UserService.IsPlatformProfile(u) && !linked.Contains(u.Id))
            .Select(u => { u.PasswordHash = ""; return u; }).OrderBy(u => u.UserName).ToList();
    }

    /// <summary>Grants (or updates) access of one account to one system with its roles inside that system.</summary>
    public SystemAssignment Assign(PlatformSession s, string accountId, string systemId, IEnumerable<string> roleIds, DateTime? validFrom = null, DateTime? validTo = null, string? linkSystemUserId = null)
    {
        var acc = Find(accountId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        var sys = _platform.GetCore(systemId);   // the system id is resolved against the registry, never trusted as-is
        var admin = DemandAdmin(s, "تخصيص نظام لمستخدم", systemId: systemId, target: acc.UserName);
        if (validFrom is { } f && validTo is { } t && t <= f) throw new HudHudException(ErrorCategory.Validation, "تاريخ نهاية الوصول يجب أن يكون بعد تاريخ البداية.");
        var dir = SystemDirectory(systemId);
        var ids = roleIds.Distinct().ToList();
        var unknown = ids.Where(id => dir.Roles.All(r => r.Id != id)).ToList();
        if (unknown.Count > 0) throw new HudHudException(ErrorCategory.Validation, "دور غير موجود في هذا النظام.");
        if (ids.Count == 0 && !acc.IsPlatformAdmin) throw new HudHudException(ErrorCategory.Validation, "اختر دوراً واحداً على الأقل داخل النظام.");
        var existing = AssignmentFor(acc.Id, systemId);
        if (!string.IsNullOrWhiteSpace(linkSystemUserId))
        {
            var prof = dir.Users.FirstOrDefault(u => u.Id == linkSystemUserId) ?? throw new HudHudException(ErrorCategory.NotFound, "ملف المستخدم المطلوب ربطه غير موجود في النظام.");
            if (UserService.IsPlatformProfile(prof) && prof.Id != acc.Id) throw new HudHudException(ErrorCategory.Conflict, "هذا الملف مرتبط بحساب منصة آخر.");
            if (AssignmentsWhere("system_id = @s AND account_id <> @a", new { s = systemId, a = acc.Id }).Any(x => x.LinkedSystemUserId == linkSystemUserId))
                throw new HudHudException(ErrorCategory.Conflict, "هذا الملف مرتبط بحساب منصة آخر.");
        }
        var x = existing ?? new SystemAssignment { AccountId = acc.Id, SystemId = systemId };
        var before = existing is null ? null : Json.Serialize(existing, false);
        x.RoleIds = ids; x.ValidFrom = validFrom?.ToUniversalTime(); x.ValidTo = validTo?.ToUniversalTime();
        x.LinkedSystemUserId = string.IsNullOrWhiteSpace(linkSystemUserId) ? (existing?.LinkedSystemUserId) : linkSystemUserId;
        x.IsActive = true; x.AssignedBy = admin.UserName; if (existing is null) x.AssignedAt = Now;
        WriteAssignment(x);
        RevokeLive(e => e.AccountId == acc.Id && e.SystemId == systemId, "تغيّرت صلاحياتك في هذا النظام.", reissue: true);
        Audit(s, existing is null ? "تخصيص نظام لمستخدم" : "تعديل تخصيص نظام", systemId, acc.UserName,
            details: Json.Serialize(new { System = sys.Name, Roles = ids.Select(id => dir.Roles.First(r => r.Id == id).Name), x.ValidFrom, x.ValidTo, x.LinkedSystemUserId, Before = before }, false));
        return x;
    }

    /// <summary>Withdraws (suspends) or restores access; suspended assignments are kept for history.</summary>
    public void SetAssignmentActive(PlatformSession s, string assignmentId, bool active)
    {
        var x = AssignmentsWhere("id = @id", new { id = assignmentId }).FirstOrDefault() ?? throw new HudHudException(ErrorCategory.NotFound, "التخصيص غير موجود.");
        var acc = Find(x.AccountId);
        DemandAdmin(s, active ? "إعادة تفعيل وصول" : "سحب وصول", systemId: x.SystemId, target: acc?.UserName);
        x.IsActive = active;
        WriteAssignment(x);
        if (!active) RevokeLive(e => e.AccountId == x.AccountId && e.SystemId == x.SystemId, "سحب مدير المنصة وصولك إلى هذا النظام.");
        Audit(s, active ? "إعادة تفعيل وصول" : "سحب وصول", x.SystemId, acc?.UserName);
    }

    public void RemoveAssignment(PlatformSession s, string assignmentId)
    {
        var x = AssignmentsWhere("id = @id", new { id = assignmentId }).FirstOrDefault() ?? throw new HudHudException(ErrorCategory.NotFound, "التخصيص غير موجود.");
        var acc = Find(x.AccountId);
        DemandAdmin(s, "حذف تخصيص نظام", systemId: x.SystemId, target: acc?.UserName);
        using (var c = _db.Open()) c.Execute("DELETE FROM assignments WHERE id = @id", new { id = assignmentId });
        RevokeLive(e => e.AccountId == x.AccountId && e.SystemId == x.SystemId, "سحب مدير المنصة وصولك إلى هذا النظام.");
        Audit(s, "حذف تخصيص نظام", x.SystemId, acc?.UserName, details: Json.Serialize(x, false));
    }

    /// <summary>Assignments of an account (administrators: any account; others: their own only).</summary>
    public List<SystemAssignment> AssignmentsOf(PlatformSession s, string accountId)
    {
        var a = Ready(s);
        if (!a.IsPlatformAdmin && accountId != a.Id) { Audit(s, "عرض تخصيصات مستخدم آخر", target: accountId, result: "مرفوض"); throw new PermissionDeniedException(AdminOnlyMessage); }
        return AssignmentsWhere("account_id = @a", new { a = accountId });
    }

    /// <summary>Who can use a system (administrators, or a user who manages that system's users).</summary>
    public List<(SystemAssignment Assignment, PlatformAccount Account)> AssignmentsForSystem(PlatformSession s, string systemId)
    {
        var a = Ready(s);
        if (!a.IsPlatformAdmin && !HasDelegated(a, systemId, SystemPermission.ManageUsers)) DenySystem(s, "عرض مستخدمي نظام", systemId);
        var accounts = All().ToDictionary(x => x.Id);
        return AssignmentsWhere("system_id = @s", new { s = systemId })
            .Where(x => accounts.ContainsKey(x.AccountId)).Select(x => (x, Strip(accounts[x.AccountId]))).OrderBy(t => t.Item2.UserName).ToList();
    }

    // ------------------------------------------------------------------ system access

    /// <summary>Ids of the systems the session may open (null = every system, for platform administrators).</summary>
    public HashSet<string>? AccessibleSystemIds(PlatformSession s)
    {
        var a = Ready(s);
        if (a.IsPlatformAdmin) return null;
        var now = Now;
        return AssignmentsWhere("account_id = @a", new { a = a.Id }).Where(x => x.IsEffective(now)).Select(x => x.SystemId).ToHashSet();
    }

    public bool CanAccess(PlatformSession s, string systemId) => AccessibleSystemIds(s) is not { } ids || ids.Contains(systemId);

    /// <summary>Refuses (and logs) access to a system that is not explicitly assigned to the account.</summary>
    public void DemandSystemAccess(PlatformSession s, string systemId, string operation = "فتح نظام")
    {
        PlatformAccount a;
        try { a = Ready(s); }
        catch (HudHudException ex) when (ex.Category == ErrorCategory.Security) { Audit(s, operation, systemId, result: "مرفوض", details: ex.UserMessage); throw; }
        if (a.IsPlatformAdmin) return;
        var x = AssignmentFor(a.Id, systemId);
        if (x is null || !x.IsEffective(Now)) DenySystem(s, operation, systemId, x is null ? "غير مخصص" : x.StatusText(Now));
    }

    [global::System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void DenySystem(PlatformSession s, string operation, string systemId, string? why = null)
    {
        Audit(s, operation, systemId, result: "مرفوض", details: why);
        throw new PermissionDeniedException(NoAccessMessage);
    }

    /// <summary>True when a non-administrator holds <paramref name="p"/> inside the system through an effective assignment.</summary>
    private bool HasDelegated(PlatformAccount a, string systemId, SystemPermission p)
    {
        if ((p & UserSession.PlatformReserved) != 0) return false;
        var x = AssignmentFor(a.Id, systemId);
        if (x is null || !x.IsEffective(Now)) return false;
        var dir = SystemDirectory(systemId);
        var eff = UserSession.Merge(dir.Roles.Where(r => x.RoleIds.Contains(r.Id)).ToList());
        return eff.IsAdministrator || (eff.System & p) == p;
    }

    /// <summary>Platform administrator, or a user whose roles in that system grant <paramref name="p"/> (system-scoped delegation).</summary>
    public void DemandSystemPermission(PlatformSession s, string systemId, SystemPermission p, string operation)
    {
        var a = Ready(s);
        if (a.IsPlatformAdmin) return;
        if (!HasDelegated(a, systemId, p)) DenySystem(s, operation, systemId, "لا يملك الصلاحية داخل النظام");
    }

    private sealed record LiveSession(string AccountId, string SystemId, string PlatformSessionId, WeakReference<UserSession> Ref);
    private readonly ConcurrentDictionary<string, LiveSession> _live = new();
    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<UserService, object> _roleHooks = new();

    /// <summary>A role edited inside a system takes effect at once: sessions holding it are revoked and re-issued with the new rights.</summary>
    private void HookRoleChanges(UserService users, string systemId)
    {
        if (!_roleHooks.TryAdd(users, new object())) return;   // once per opened system (thread-safe)
        users.RoleChanged += (roleId, reason) =>
            RevokeLive(e => e.SystemId == systemId && e.Ref.TryGetTarget(out var us) && us.User.RoleIds.Contains(roleId), reason, reissue: true);
    }

    /// <summary>
    /// Issues the session used inside an opened system. The system id comes from the opened context (not from the UI).
    /// Platform administrators act with the system's built-in administrator role; everybody else gets exactly the roles of
    /// their assignment, and never design/restore rights.
    /// </summary>
    public UserSession IssueSystemSession(PlatformSession s, SystemServices sys)
    {
        var systemId = sys.Context.Info.SystemId;
        DemandSystemAccess(s, systemId, "فتح نظام");
        var a = Ready(s);
        var x = AssignmentFor(a.Id, systemId);
        var users = sys.Users;
        HookRoleChanges(users, systemId);
        List<string> roleIds;
        if (a.IsPlatformAdmin)
        {
            var adminRole = users.EnsureBuiltInRoles();
            roleIds = [adminRole.Id, .. (x?.RoleIds ?? [])];
        }
        else roleIds = x!.RoleIds;
        var profile = users.UpsertPlatformProfile(x?.ProfileId ?? a.Id, a.UserName, a.ToString(), a.Email, roleIds, active: true, a.Attributes);
        var roles = users.Roles().Where(r => profile.RoleIds.Contains(r.Id)).ToList();
        var session = new UserSession(profile, roles)
        {
            BoundSystemId = systemId, IsPlatformAdmin = a.IsPlatformAdmin, PlatformAccountId = a.Id, PlatformSessionId = s.SessionId,
            DeniedSink = (us, msg) => OnSystemDenied(sys, us, msg)
        };
        foreach (var dead in _live.Where(kv => !kv.Value.Ref.TryGetTarget(out _)).Select(kv => kv.Key).ToList()) _live.TryRemove(dead, out _);
        _live[session.SessionId] = new LiveSession(a.Id, systemId, s.SessionId, new WeakReference<UserSession>(session));
        if (x is not null) { x.LastOpenedAt = Now; WriteAssignment(x); }
        sys.Audit.Write(session, "تسجيل دخول", source: "المنصة");
        Audit(s, "فتح نظام", systemId);
        return session;
    }

    private void OnSystemDenied(SystemServices sys, UserSession us, string message)
    {
        try
        {
            sys.Audit.Write(us, "محاولة وصول مرفوضة", result: "مرفوض", source: "الصلاحيات", reason: message);
            Audit(us.PlatformAccountId, us.UserName, "محاولة وصول مرفوضة داخل نظام", sys.Context.Info.SystemId, null, "مرفوض", message);
        }
        catch (Exception ex) when (ex is HudHudException or SqliteException or IOException)
        {
            _log.LogWarning(ex, "تعذر تسجيل محاولة وصول مرفوضة");
        }
    }

    /// <summary>For the periodic guard of an open system window: null when still valid, otherwise why it must end.</summary>
    public string? CheckSystemSession(PlatformSession s, string systemId, UserSession us)
    {
        if (us.IsRevoked) return us.RevokedReason;
        try { DemandSystemAccess(s, systemId, "متابعة جلسة نظام"); return null; }
        catch (HudHudException ex) when (ex.Category is ErrorCategory.Security or ErrorCategory.Permission or ErrorCategory.NotFound)
        {
            us.Revoke(ex.UserMessage);
            return ex.UserMessage;
        }
    }

    private void RevokeLive(Func<LiveSession, bool> match, string reason, bool reissue = false)
    {
        foreach (var (key, e) in _live.ToList())
        {
            if (!match(e)) continue;
            if (e.Ref.TryGetTarget(out var us)) us.Revoke(reason);
            _live.TryRemove(key, out _);
            RaiseChanged(new AccessChange(e.AccountId, e.SystemId, reason, reissue));
        }
    }

    private void RevokeAccount(string accountId, string reason, bool reissue) => RevokeLive(e => e.AccountId == accountId, reason, reissue);

    private void RaiseChanged(AccessChange change)
    {
        try { AccessChanged?.Invoke(change); }
        catch (Exception ex) when (ex is HudHudException or InvalidOperationException)
        {
            _log.LogWarning(ex, "فشل إشعار تغيير الصلاحيات");
        }
    }

    // ------------------------------------------------------------------ delegated management inside one system

    /// <summary>
    /// A user who manages a system's users (system permission ManageUsers, e.g. an operational system manager) can change the roles of
    /// other users already assigned to that system, but never beyond their own rights, never for platform administrators and never for themselves.
    /// </summary>
    public void SetSystemRoles(PlatformSession s, string systemId, string accountId, IEnumerable<string> roleIds)
    {
        var (actorSession, target, x, dir) = DelegationContext(s, systemId, accountId, "تغيير أدوار مستخدم في نظام");
        var ids = roleIds.Distinct().ToList();
        if (ids.Count == 0) throw new HudHudException(ErrorCategory.Validation, "اختر دوراً واحداً على الأقل.");
        foreach (var id in ids.Concat(x.RoleIds))
        {
            var role = dir.Roles.FirstOrDefault(r => r.Id == id) ?? throw new HudHudException(ErrorCategory.Validation, "دور غير موجود في هذا النظام.");
            if (!UserService.WithinRights(actorSession, role.Permissions, out var why))
            {
                Audit(s, "تغيير أدوار مستخدم في نظام", systemId, target.UserName, "مرفوض", why);
                throw new PermissionDeniedException($"لا يمكنك منح أو تعديل الدور «{role.Name}»: {why}");
            }
        }
        var before = x.RoleIds.ToList();
        x.RoleIds = ids;
        WriteAssignment(x);
        RevokeLive(e => e.AccountId == target.Id && e.SystemId == systemId, "تغيّرت صلاحياتك في هذا النظام.", reissue: true);
        Audit(s, "تغيير أدوار مستخدم في نظام", systemId, target.UserName, details: Json.Serialize(new { Before = before, After = ids }, false));
    }

    /// <summary>Delegated suspend/resume of another user's access to the same system.</summary>
    public void SetSystemAccess(PlatformSession s, string systemId, string accountId, bool active)
    {
        var (actorSession, target, x, dir) = DelegationContext(s, systemId, accountId, active ? "استئناف وصول مستخدم لنظام" : "إيقاف وصول مستخدم لنظام");
        foreach (var id in x.RoleIds)
            if (dir.Roles.FirstOrDefault(r => r.Id == id) is { } role && !UserService.WithinRights(actorSession, role.Permissions, out _))
                throw new PermissionDeniedException("لا يمكنك إيقاف مستخدم يملك صلاحيات أعلى من صلاحياتك.");
        x.IsActive = active;
        WriteAssignment(x);
        if (!active) RevokeLive(e => e.AccountId == target.Id && e.SystemId == systemId, "أوقف مدير النظام وصولك إلى هذا النظام.");
        Audit(s, active ? "استئناف وصول مستخدم لنظام" : "إيقاف وصول مستخدم لنظام", systemId, target.UserName);
    }

    private (UserSession Actor, PlatformAccount Target, SystemAssignment X, (List<RoleDef> Roles, List<UserAccount> Users) Dir) DelegationContext(PlatformSession s, string systemId, string accountId, string op)
    {
        var a = Ready(s);
        _platform.GetCore(systemId);
        var dir = SystemDirectory(systemId);
        UserSession actor;
        if (a.IsPlatformAdmin) actor = new UserSession(new UserAccount { Id = a.Id, UserName = a.UserName }, []) { IsPlatformAdmin = true };
        else
        {
            var mine = AssignmentFor(a.Id, systemId);
            if (mine is null || !mine.IsEffective(Now)) DenySystem(s, op, systemId, "غير مخصص");
            actor = new UserSession(new UserAccount { Id = a.Id, UserName = a.UserName }, dir.Roles.Where(r => mine.RoleIds.Contains(r.Id)).ToList());
            if (!actor.Has(SystemPermission.ManageUsers)) { Audit(s, op, systemId, accountId, "مرفوض", "لا يملك إدارة المستخدمين في النظام"); throw new PermissionDeniedException("ليست لديك صلاحية إدارة مستخدمي هذا النظام."); }
            if (accountId == a.Id) { Audit(s, op, systemId, a.UserName, "مرفوض", "محاولة تعديل صلاحيات النفس"); throw new PermissionDeniedException("لا يمكنك تعديل صلاحياتك بنفسك."); }
        }
        var target = Find(accountId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        if (target.IsPlatformAdmin && !a.IsPlatformAdmin) { Audit(s, op, systemId, target.UserName, "مرفوض", "الهدف مدير منصة"); throw new PermissionDeniedException("لا يمكنك تعديل صلاحيات مدير المنصة."); }
        var x = AssignmentFor(target.Id, systemId) ?? throw new HudHudException(ErrorCategory.NotFound, "هذا المستخدم غير مخصص لهذا النظام. التخصيص من صلاحيات مدير المنصة.");
        return (actor, target, x, dir);
    }

    // ------------------------------------------------------------------ security log

    public void Audit(PlatformSession? s, string action, string? systemId = null, string? target = null, string result = "نجاح", string? details = null, string? accountId = null, string? userName = null) =>
        Audit(accountId ?? s?.AccountId, userName ?? s?.UserName, action, systemId, target, result, details);

    private void Audit(PlatformAccount a, string action, string? details = null) => Audit(a.Id, a.UserName, action, null, null, "نجاح", details);

    private void Audit(string? accountId, string? userName, string action, string? systemId, string? target, string result, string? details)
    {
        lock (_auditLock)
        {
            using var c = _db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var e = new SecurityAuditEntry
            {
                At = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), AccountId = accountId, UserName = userName, Action = action, SystemId = systemId,
                Target = target, Result = result, Details = details,
                PrevHash = c.ExecuteScalar<string?>("SELECT hash FROM security_audit ORDER BY id DESC LIMIT 1", transaction: tx) ?? "GENESIS"
            };
            e.Hash = Hash(e);
            c.Execute("INSERT INTO security_audit(at, account_id, user_name, action, system_id, target, result, details, prev_hash, hash) VALUES (@At, @AccountId, @UserName, @Action, @SystemId, @Target, @Result, @Details, @PrevHash, @Hash)", e, tx);
            tx.Commit();
        }
    }

    private static string Hash(SecurityAuditEntry e) => SystemContext.Sha256(string.Join("\u001f", e.PrevHash, e.At, e.AccountId, e.UserName, e.Action, e.SystemId, e.Target, e.Result, e.Details));

    private const string AuditSelect = "SELECT id AS Id, at AS At, account_id AS AccountId, user_name AS UserName, action AS Action, system_id AS SystemId, target AS Target, result AS Result, details AS Details, prev_hash AS PrevHash, hash AS Hash FROM security_audit";

    public List<SecurityAuditEntry> SecurityLog(PlatformSession s, string? text = null, string? accountId = null, string? result = null, int limit = 1000)
    {
        DemandAdmin(s, "عرض سجل الأمان");
        using var c = _db.Open();
        return c.Query<SecurityAuditEntry>(AuditSelect + " WHERE (@t IS NULL OR action LIKE @t ESCAPE '\\' OR user_name LIKE @t ESCAPE '\\' OR target LIKE @t ESCAPE '\\' OR details LIKE @t ESCAPE '\\') AND (@a IS NULL OR account_id = @a) AND (@r IS NULL OR result = @r) ORDER BY id DESC LIMIT @l",
            new { t = string.IsNullOrWhiteSpace(text) ? null : "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%", a = accountId, r = result, l = Math.Clamp(limit, 1, 100000) }).ToList();
    }

    /// <summary>Recomputes the hash chain of the security log.</summary>
    public (bool Intact, long? BrokenAt, long Count) VerifySecurityLog(PlatformSession s)
    {
        DemandAdmin(s, "فحص سلامة سجل الأمان");
        return VerifySecurityLogCore();
    }

    internal (bool Intact, long? BrokenAt, long Count) VerifySecurityLogCore()
    {
        using var c = _db.Open();
        var prev = "GENESIS"; long n = 0;
        foreach (var e in c.Query<SecurityAuditEntry>(AuditSelect + " ORDER BY id", buffered: false))
        {
            n++;
            if (e.PrevHash != prev || Hash(e) != e.Hash) return (false, e.Id, n);
            prev = e.Hash;
        }
        return (true, null, n);
    }
}
