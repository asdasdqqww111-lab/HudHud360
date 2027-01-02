using System.Collections.Concurrent;
using Dapper;
using HudHud360.Core.Common;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Security;

/// <summary>Users, roles, authentication and lockout for one system. Every mutating call requires ManageUsers.</summary>
public sealed class UserService(SystemContext ctx, AuditService audit)
{
    /// <summary>
    /// Raised after a role was changed, disabled or deleted (role id, reason). The platform security service revokes and re-issues
    /// the live sessions holding that role, so a change applies immediately and not at the next sign-in.
    /// </summary>
    public event Action<string, string>? RoleChanged;

    /// <summary>Live sessions issued by <see cref="Login"/> (weak refs). Disabling, deleting or resetting an account
    /// revokes them immediately — a disabled user must not keep working on a stale session snapshot.
    /// Platform-issued sessions are tracked (and revoked/re-issued) by the platform security service instead.</summary>
    private readonly ConcurrentDictionary<string, WeakReference<UserSession>> _liveSessions = new();

    private void TrackSession(UserSession session)
    {
        foreach (var dead in _liveSessions.Where(kv => !kv.Value.TryGetTarget(out _)).Select(kv => kv.Key).ToList())
            _liveSessions.TryRemove(dead, out _);
        _liveSessions[session.SessionId] = new WeakReference<UserSession>(session);
    }

    private void RevokeUserSessions(string userId, string reason, string? exceptSessionId = null)
    {
        foreach (var (key, weak) in _liveSessions.ToList())
        {
            if (!weak.TryGetTarget(out var target)) { _liveSessions.TryRemove(key, out _); continue; }
            if (target.User.Id == userId && target.SessionId != exceptSessionId)
            {
                target.Revoke(reason);
                _liveSessions.TryRemove(key, out _);
            }
        }
    }

    public bool HasAnyUser()
    {
        using var c = ctx.Db.Open();
        return c.ExecuteScalar<long>("SELECT COUNT(*) FROM _hh_users") > 0;
    }

    public List<UserAccount> Users()
    {
        using var c = ctx.Db.Open();
        return c.Query<string>("SELECT json FROM _hh_users ORDER BY user_name").Select(Json.Deserialize<UserAccount>).ToList();
    }

    public UserAccount? FindUser(string idOrName)
    {
        using var c = ctx.Db.Open();
        var json = c.ExecuteScalar<string?>("SELECT json FROM _hh_users WHERE id = @x OR user_name = @x COLLATE NOCASE", new { x = idOrName });
        return json is null ? null : Json.Deserialize<UserAccount>(json);
    }

    public List<RoleDef> Roles()
    {
        using var c = ctx.Db.Open();
        var roles = c.Query<string>("SELECT json FROM _hh_roles ORDER BY name").Select(Json.Deserialize<RoleDef>).ToList();
        foreach (var r in roles) r.Permissions.UpgradeFormat(); // pre-1.3 roles keep their behaviour (View ⇒ search/filter, Add/Edit ⇒ attach)
        return roles;
    }

    /// <summary>Password hash marker of profiles managed by the platform (they can never sign in locally).</summary>
    public const string PlatformProfileHash = "!platform-account";
    public static bool IsPlatformProfile(UserAccount u) => u.PasswordHash == PlatformProfileHash;

    /// <summary>
    /// Creates/updates the system profile of a platform account (called only by the platform security service).
    /// Roles and activation come from the platform assignment; attributes edited inside the system are kept.
    /// </summary>
    internal UserAccount UpsertPlatformProfile(string profileId, string userName, string displayName, string? email, IReadOnlyList<string> roleIds, bool active, IReadOnlyDictionary<string, string> attributes)
    {
        var existing = FindUser(profileId);
        var u = existing ?? new UserAccount { Id = profileId, PasswordHash = PlatformProfileHash, CreatedAt = DateTime.UtcNow };
        if (existing is null || IsPlatformProfile(existing))
        {
            // name shown in audit/tasks: the platform user name, unless an unrelated local account already uses it
            var clash = FindUser(userName);
            u.UserName = clash is null || clash.Id == profileId ? userName : userName + "@platform";
            u.PasswordHash = PlatformProfileHash;
        }
        u.DisplayName = displayName; u.Email = email ?? u.Email;
        u.RoleIds = roleIds.Distinct().ToList();
        u.IsActive = active;
        foreach (var (k, v) in attributes) u.Attributes[k] = v;
        if (active) u.LastLoginAt = DateTime.UtcNow;
        WriteUser(u);
        return u;
    }

    /// <summary>Deactivates a profile without touching its history (platform revocation).</summary>
    internal void DeactivateProfile(string profileId)
    {
        if (FindUser(profileId) is not { } u || !u.IsActive) return;
        u.IsActive = false;
        WriteUser(u);
    }

    /// <summary>Merged permissions of the given roles (no session needed; used for delegated checks).</summary>
    public PermissionSet EffectiveOf(IEnumerable<string> roleIds)
    {
        var ids = roleIds.ToHashSet();
        return UserSession.Merge(Roles().Where(r => ids.Contains(r.Id)).ToList());
    }

    /// <summary>
    /// True when <paramref name="role"/> grants nothing beyond <paramref name="actor"/>'s own effective rights
    /// ("a role can never exceed the rights of the person who creates or assigns it"). Platform administrators are unrestricted.
    /// </summary>
    public static bool WithinRights(UserSession actor, PermissionSet role, out string? why)
    {
        why = null;
        if (actor.IsPlatformAdmin && !actor.IsRevoked) return true;
        if (actor.IsRevoked) { why = "الجلسة منتهية."; return false; }
        if ((role.System & UserSession.PlatformReserved) != 0 || (role.IsAdministrator && !actor.IsAdmin))
        { why = "الدور يمنح صلاحيات إدارية لا تملكها (التصميم والاستعادة لمدير المنصة فقط)."; return false; }
        if (actor.IsAdmin) return true; // full rights inside this system (design/restore excluded above)
        var me = actor.Effective;
        var sys = role.IsAdministrator ? SystemPermission.All & ~UserSession.PlatformReserved : role.System;
        if ((sys & ~me.System) != 0) { why = $"الدور يمنح صلاحيات نظام لا تملكها: {sys & ~me.System}."; return false; }
        foreach (var (tid, ta) in role.Tables)
        {
            if (ta.Permissions == TablePermission.None) continue;
            if (!me.Tables.TryGetValue(tid, out var mine) || (ta.Permissions & ~mine.Permissions) != 0) { why = "الدور يمنح صلاحيات على جدول تتجاوز صلاحياتك."; return false; }
            if (mine.Scope != RecordScope.All && ta.Scope == RecordScope.All) { why = "الدور يمنح رؤية كل السجلات وأنت مقيد بنطاق سجلات."; return false; }
            foreach (var (fid, myAccess) in mine.Fields)
            {
                var granted = ta.Fields.TryGetValue(fid, out var g) ? g : FieldAccess.Edit;
                if ((int)granted < (int)myAccess) { why = "الدور يمنح وصولاً إلى حقل محجوب أو للقراءة فقط عندك."; return false; }
            }
        }
        static bool Exceeds(Dictionary<string, bool> mine, Dictionary<string, bool> granted) =>
            mine.Any(kv => !kv.Value && (!granted.TryGetValue(kv.Key, out var g) || g));
        if (Exceeds(me.Screens, role.Screens) || Exceeds(me.Reports, role.Reports) || Exceeds(me.Actions, role.Actions))
        { why = "الدور يسمح بشاشات أو تقارير أو إجراءات ممنوعة عليك."; return false; }
        return true;
    }

    public RoleDef? FindRole(string idOrName) => Roles().FirstOrDefault(r => r.Id == idOrName || string.Equals(r.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    private void WriteUser(UserAccount u)
    {
        using var c = ctx.Db.Open();
        c.Execute("INSERT INTO _hh_users(id, user_name, json) VALUES (@id, @n, @j) ON CONFLICT(id) DO UPDATE SET user_name = @n, json = @j",
            new { id = u.Id, n = u.UserName, j = Json.Serialize(u, false) });
    }

    /// <summary>The system's configured password-strength rules (strict defaults for older designs).</summary>
    private PasswordStrength Strength => ctx.Design.Settings.PasswordStrength ??= new PasswordStrength();

    /// <summary>Enforces composition rules and (for an existing account) the reuse-history rule.</summary>
    private void EnsureUserPassword(string password, string userName, UserAccount? existing)
    {
        var strength = Strength;
        PasswordHasher.EnsurePolicy(password, ctx.Design.Settings.MinPasswordLength, strength, userName);
        if (existing is not null && strength.HistoryCount > 0 &&
            PasswordHasher.IsReused(password, existing.PasswordHash, existing.PasswordHistory))
            throw new HudHudException(ErrorCategory.Validation, "لا تجوز إعادة استخدام كلمة مرور سابقة. اختر كلمة مرور جديدة لم تُستعمل من قبل.");
    }

    /// <summary>Bootstraps the first administrator and the built-in roles (only when no user exists).</summary>
    public UserAccount CreateInitialAdmin(string userName, string displayName, string password)
    {
        if (HasAnyUser()) throw new HudHudException(ErrorCategory.Conflict, "يوجد مستخدمون في هذا النظام مسبقاً.");
        PasswordHasher.EnsurePolicy(password, ctx.Design.Settings.MinPasswordLength, Strength, userName.Trim());
        var admin = EnsureBuiltInRoles();
        var u = new UserAccount { UserName = ValidateUserName(userName), DisplayName = displayName, PasswordHash = PasswordHasher.Hash(password), RoleIds = [admin.Id] };
        WriteUser(u);
        audit.Write(null, "إنشاء المسؤول الأول", newValues: new { u.UserName }, source: "النظام");
        return u;
    }

    /// <summary>Creates roles shipped with a template / package (table permissions mapped by table name). Existing role names are kept.</summary>
    public List<RoleDef> ApplyRoleTemplates(IEnumerable<RoleTemplate> templates)
    {
        var created = new List<RoleDef>();
        var existing = Roles();
        foreach (var rt in templates)
        {
            if (string.IsNullOrWhiteSpace(rt.Name) || existing.Any(r => string.Equals(r.Name, rt.Name, StringComparison.OrdinalIgnoreCase))) continue;
            var role = new RoleDef { Name = rt.Name.Trim(), Description = rt.Description, Permissions = new PermissionSet { System = (rt.System | SystemPermission.Run) & ~UserSession.PlatformReserved, FormatVersion = PermissionSet.CurrentFormat } };
            foreach (var (tableName, perm) in rt.TablesByName)
                if (ctx.Design.Table(tableName) is { } t) role.Permissions.Tables[t.Id] = new TableAccess { Permissions = PermissionSet.UpgradeLegacy(perm) };
            foreach (var (tableName, fields) in rt.FieldsByName)
                if (ctx.Design.Table(tableName) is { } t && role.Permissions.Tables.TryGetValue(t.Id, out var ta))
                    foreach (var (fieldName, access) in fields)
                        if (t.Field(fieldName) is { } f) ta.Fields[f.Id] = access;
            foreach (var (key, allowed) in rt.Actions) role.Permissions.Actions[key] = allowed;
            SaveRoleInternal(role);
            existing.Add(role); created.Add(role);
        }
        return created;
    }

    public RoleDef EnsureBuiltInRoles()
    {
        var roles = Roles();
        var admin = roles.FirstOrDefault(r => r.BuiltIn && r.Permissions.IsAdministrator);
        if (admin is null)
        {
            admin = new RoleDef { Name = "مسؤول النظام", Description = "صلاحيات كاملة على النظام وتصميمه", BuiltIn = true, Permissions = new PermissionSet { IsAdministrator = true, System = SystemPermission.All } };
            SaveRoleInternal(admin);
        }
        if (roles.All(r => r.Name != "مستخدم"))
        {
            var user = new RoleDef { Name = "مستخدم", Description = "تشغيل النظام وعرض البيانات وإضافتها وتعديلها", BuiltIn = true, Permissions = new PermissionSet { System = SystemPermission.Run } };
            user.Permissions.FormatVersion = PermissionSet.CurrentFormat;
            foreach (var t in ctx.Design.Tables) user.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Add | TablePermission.Edit | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter | TablePermission.Attach };
            SaveRoleInternal(user);
        }
        return admin;
    }

    private static string ValidateUserName(string name)
    {
        name = name.Trim();
        if (name.Length is < 2 or > 64 || name.Any(ch => char.IsWhiteSpace(ch) || ch is '"' or '\'' or ';'))
            throw new HudHudException(ErrorCategory.Validation, "اسم المستخدم يجب أن يكون من 2 إلى 64 حرفاً دون مسافات أو رموز تنصيص.");
        return name;
    }

    /// <summary>Local (pre-1.3) accounts. Accounts that sign in are managed by the platform administrator; profiles of platform
    /// accounts only accept display name / e-mail / attribute changes here (roles and access come from the platform assignment).</summary>
    public UserAccount SaveUser(UserSession session, UserAccount user, string? newPassword)
    {
        session.Demand(SystemPermission.ManageUsers);
        if (FindUser(user.Id) is { } prof && IsPlatformProfile(prof))
        {
            prof.DisplayName = user.DisplayName; prof.Email = user.Email; prof.Attributes = user.Attributes;
            WriteUser(prof);
            audit.Write(session, "تعديل بيانات ملف مستخدم", newValues: new { prof.UserName, prof.DisplayName, prof.Attributes }, source: "إدارة المستخدمين");
            return prof;
        }
        if (!session.IsPlatformAdmin) throw session.Deny("إنشاء الحسابات وتعديلها من صلاحيات مدير المنصة فقط.");
        user.UserName = ValidateUserName(user.UserName);
        var existing = FindUser(user.Id);
        var byName = FindUser(user.UserName);
        if (byName is not null && byName.Id != user.Id) throw new HudHudException(ErrorCategory.Conflict, "اسم المستخدم مستخدم مسبقاً.");
        if (existing is null && string.IsNullOrEmpty(newPassword)) throw new HudHudException(ErrorCategory.Validation, "كلمة المرور مطلوبة للمستخدم الجديد.");
        if (!string.IsNullOrEmpty(newPassword))
        {
            EnsureUserPassword(newPassword, user.UserName, existing);
            user.PasswordHistory = existing?.PasswordHistory ?? [];
            PasswordHasher.PushHistory(user.PasswordHistory, existing?.PasswordHash, Strength.HistoryCount);
            user.PasswordHash = PasswordHasher.Hash(newPassword);
        }
        else { user.PasswordHash = existing!.PasswordHash; user.PasswordHistory = existing.PasswordHistory; }
        if (existing is not null) { user.FailedAttempts = existing.FailedAttempts; user.LastLoginAt = existing.LastLoginAt; user.CreatedAt = existing.CreatedAt; }
        GuardLastAdmin(user);
        WriteUser(user);
        audit.Write(session, existing is null ? "إنشاء مستخدم" : "تعديل مستخدم", newValues: new { user.UserName, user.DisplayName, user.IsActive, user.RoleIds, PasswordChanged = !string.IsNullOrEmpty(newPassword) }, source: "إدارة المستخدمين");
        if (existing is not null && (!user.IsActive || !string.IsNullOrEmpty(newPassword)))
            RevokeUserSessions(user.Id, !user.IsActive ? "عطّل مسؤول النظام حسابك." : "غيّر مسؤول النظام كلمة المرور الخاصة بك.", session.SessionId);
        return user;
    }

    private void GuardLastAdmin(UserAccount changed)
    {
        var adminRoleIds = Roles().Where(r => r.Permissions.IsAdministrator).Select(r => r.Id).ToHashSet();
        var activeAdmins = Users().Where(u => u.Id != changed.Id && u.IsActive && u.RoleIds.Any(adminRoleIds.Contains)).Count();
        var stillAdmin = changed.IsActive && changed.RoleIds.Any(adminRoleIds.Contains);
        if (activeAdmins == 0 && !stillAdmin && FindUser(changed.Id) is not null)
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن إزالة صلاحية آخر مسؤول نشط في النظام.");
    }

    public void SetActive(UserSession session, string userId, bool active)
    {
        session.Demand(SystemPermission.ManageUsers);
        var u = FindUser(userId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        if (IsPlatformProfile(u)) throw new HudHudException(ErrorCategory.Conflict, "وصول هذا المستخدم يُدار من المنصة (تخصيص الأنظمة).");
        if (!session.IsPlatformAdmin) throw session.Deny("تفعيل الحسابات المحلية وتعطيلها من صلاحيات مدير المنصة فقط.");
        u.IsActive = active; if (active) { u.FailedAttempts = 0; u.LockedUntil = null; }
        GuardLastAdmin(u);
        WriteUser(u);
        audit.Write(session, active ? "تفعيل مستخدم" : "تعطيل مستخدم", newValues: new { u.UserName }, source: "إدارة المستخدمين");
        if (!active) RevokeUserSessions(u.Id, "عطّل مسؤول النظام حسابك.");
    }

    public void ResetPassword(UserSession session, string userId, string newPassword, bool mustChange = true)
    {
        session.Demand(SystemPermission.ManageUsers);
        var u = FindUser(userId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        if (IsPlatformProfile(u)) throw new HudHudException(ErrorCategory.Conflict, "كلمة مرور هذا المستخدم تُدار من المنصة (إدارة المستخدمين).");
        if (!session.IsPlatformAdmin) throw session.Deny("إعادة تعيين كلمات المرور من صلاحيات مدير المنصة فقط.");
        EnsureUserPassword(newPassword, u.UserName, u);
        PasswordHasher.PushHistory(u.PasswordHistory, u.PasswordHash, Strength.HistoryCount);
        u.PasswordHash = PasswordHasher.Hash(newPassword); u.MustChangePassword = mustChange; u.FailedAttempts = 0; u.LockedUntil = null;
        WriteUser(u);
        audit.Write(session, "إعادة تعيين كلمة مرور", newValues: new { u.UserName }, source: "إدارة المستخدمين");
        RevokeUserSessions(u.Id, "أعاد مسؤول النظام تعيين كلمة المرور الخاصة بك.", session.SessionId);
    }

    public void ChangeOwnPassword(UserSession session, string current, string newPassword)
    {
        var u = FindUser(session.User.Id) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        if (!PasswordHasher.Verify(current, u.PasswordHash)) throw new HudHudException(ErrorCategory.Security, "كلمة المرور الحالية غير صحيحة.");
        EnsureUserPassword(newPassword, u.UserName, u);
        PasswordHasher.PushHistory(u.PasswordHistory, u.PasswordHash, Strength.HistoryCount);
        u.PasswordHash = PasswordHasher.Hash(newPassword); u.MustChangePassword = false;
        WriteUser(u);
        session.User.MustChangePassword = false; // this live session is clear to operate again
        audit.Write(session, "تغيير كلمة المرور", source: "المستخدم");
        RevokeUserSessions(u.Id, "غيّرت كلمة المرور الخاصة بك من جلسة أخرى.", session.SessionId);
    }

    public void DeleteUser(UserSession session, string userId)
    {
        session.Demand(SystemPermission.ManageUsers);
        if (!session.IsPlatformAdmin) throw session.Deny("حذف الحسابات من صلاحيات مدير المنصة فقط.");
        var u = FindUser(userId) ?? throw new HudHudException(ErrorCategory.NotFound, "المستخدم غير موجود.");
        if (u.Id == session.User.Id) throw new HudHudException(ErrorCategory.Conflict, "لا يمكنك حذف حسابك الحالي.");
        var probe = Json.DeepClone(u); probe.IsActive = false; GuardLastAdmin(probe);
        using var c = ctx.Db.Open();
        c.Execute("DELETE FROM _hh_users WHERE id = @id", new { id = userId });
        audit.Write(session, "حذف مستخدم", oldValues: new { u.UserName }, source: "إدارة المستخدمين");
        RevokeUserSessions(u.Id, "حُذف حسابك من هذا النظام.");
    }

    private void SaveRoleInternal(RoleDef role)
    {
        role.Permissions.UpgradeFormat();
        using var c = ctx.Db.Open();
        c.Execute("INSERT INTO _hh_roles(id, name, json) VALUES (@id, @n, @j) ON CONFLICT(id) DO UPDATE SET name = @n, json = @j", new { id = role.Id, n = role.Name, j = Json.Serialize(role, false) });
    }

    public void SaveRole(UserSession session, RoleDef role)
    {
        session.Demand(SystemPermission.ManageUsers);
        if (string.IsNullOrWhiteSpace(role.Name)) throw new HudHudException(ErrorCategory.Validation, "اسم الدور مطلوب.");
        var dup = Roles().FirstOrDefault(r => r.Id != role.Id && string.Equals(r.Name, role.Name, StringComparison.OrdinalIgnoreCase));
        if (dup is not null) throw new HudHudException(ErrorCategory.Conflict, "يوجد دور بنفس الاسم.");
        var old = FindRole(role.Id);
        if (!WithinRights(session, role.Permissions, out var why)) throw session.Deny("لا يمكنك منح دور صلاحيات تتجاوز صلاحياتك: " + why);
        if (old is not null && !WithinRights(session, old.Permissions, out _)) throw session.Deny("لا يمكنك تعديل دور يملك صلاحيات أعلى من صلاحياتك.");
        if (old is { BuiltIn: true } && !session.IsPlatformAdmin) throw session.Deny("الأدوار الأساسية يعدّلها مدير المنصة فقط.");
        if (old is { BuiltIn: true, Permissions.IsAdministrator: true } && role.Disabled)
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن تعطيل دور مسؤول النظام الأساسي.");
        if (old is { BuiltIn: true, Permissions.IsAdministrator: true } && !role.Permissions.IsAdministrator)
            throw new HudHudException(ErrorCategory.Conflict, "لا يمكن إزالة صلاحية المسؤول من دور مسؤول النظام الأساسي.");
        SaveRoleInternal(role);
        if (old is not null) RoleChanged?.Invoke(role.Id, role.Disabled && !old.Disabled ? $"عُطّل الدور «{role.Name}»." : $"تغيرت صلاحيات الدور «{role.Name}».");
        audit.Write(session, old is null ? "إنشاء دور" : role.Disabled != old.Disabled ? (role.Disabled ? "تعطيل دور" : "تفعيل دور") : "تعديل دور", oldValues: old?.Permissions, newValues: new { role.Name, role.Permissions }, source: "إدارة الصلاحيات");
    }

    public RoleDef CopyRole(UserSession session, string roleId)
    {
        var src = FindRole(roleId) ?? throw new HudHudException(ErrorCategory.NotFound, "الدور غير موجود.");
        var copy = Json.DeepClone(src); copy.Id = Domain.Ids.New(); copy.BuiltIn = false;
        var n = 2; var baseName = src.Name + " (نسخة)"; copy.Name = baseName;
        while (FindRole(copy.Name) is not null) copy.Name = $"{baseName} {n++}";
        SaveRole(session, copy);
        return copy;
    }

    public void DeleteRole(UserSession session, string roleId)
    {
        session.Demand(SystemPermission.ManageUsers);
        var role = FindRole(roleId) ?? throw new HudHudException(ErrorCategory.NotFound, "الدور غير موجود.");
        if (role.BuiltIn) throw new HudHudException(ErrorCategory.Conflict, "لا يمكن حذف الأدوار الأساسية.");
        if (!WithinRights(session, role.Permissions, out _)) throw session.Deny("لا يمكنك حذف دور يملك صلاحيات أعلى من صلاحياتك.");
        if (Users().Any(u => u.RoleIds.Contains(roleId))) throw new HudHudException(ErrorCategory.Conflict, "لا يمكن حذف دور مرتبط بمستخدمين. أزل ارتباطهم أولاً.");
        using var c = ctx.Db.Open();
        c.Execute("DELETE FROM _hh_roles WHERE id = @id", new { id = roleId });
        audit.Write(session, "حذف دور", oldValues: new { role.Name }, source: "إدارة الصلاحيات");
        RoleChanged?.Invoke(roleId, $"حُذف الدور «{role.Name}».");
    }

    /// <summary>
    /// Verifies the current session user's password (Phase 4 idle-lock unlock). Does NOT create a new session
    /// and does not depend on the login path restrictions (platform-profile users unlock with the same password
    /// they entered the platform with, verified against their system profile hash). Attempts are audited.
    /// </summary>
    public bool VerifyPassword(UserSession session, string password)
    {
        var u = FindUser(session.User.Id) ?? FindUser(session.UserName);
        if (u is null || string.IsNullOrEmpty(password)) return false;
        var ok = PasswordHasher.Verify(password, u.PasswordHash);
        audit.Write(session, ok ? "فتح قفل الجلسة" : "محاولة فتح قفل فاشلة", result: ok ? "نجاح" : "فشل", source: "قفل الخمول");
        return ok;
    }

    /// <summary>Authenticates with lockout policy. Every attempt is logged.</summary>
    public UserSession Login(string userName, string password)
    {
        var settings = ctx.Design.Settings;
        var u = FindUser(userName?.Trim() ?? "");
        void Log(bool ok, string reason)
        {
            using var c = ctx.Db.Open();
            c.Execute("INSERT INTO _hh_login_log(at, user_name, success, reason) VALUES (@a, @u, @s, @r)", new { a = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), u = userName, s = ok ? 1 : 0, r = reason });
        }
        const string generic = "اسم المستخدم أو كلمة المرور غير صحيحة.";
        if (u is null) { Log(false, "مستخدم غير موجود"); throw new HudHudException(ErrorCategory.Security, generic); }
        // platform accounts never sign in locally: they enter through the platform (assignment checked there)
        if (IsPlatformProfile(u)) { Log(false, "حساب منصة: الدخول من المنصة فقط"); throw new HudHudException(ErrorCategory.Security, generic); }
        if (!u.IsActive) { Log(false, "حساب معطل"); throw new HudHudException(ErrorCategory.Security, generic); }
        if (u.LockedUntil is { } until && until > DateTime.UtcNow)
        { Log(false, "حساب مقفل"); throw new HudHudException(ErrorCategory.Security, $"الحساب مقفل مؤقتاً بسبب محاولات فاشلة متكررة. حاول بعد {Math.Ceiling((until - DateTime.UtcNow).TotalMinutes)} دقيقة."); }
        if (!PasswordHasher.Verify(password, u.PasswordHash))
        {
            u.FailedAttempts++;
            if (settings.LockoutThreshold > 0 && u.FailedAttempts >= settings.LockoutThreshold) { u.LockedUntil = DateTime.UtcNow.AddMinutes(settings.LockoutMinutes); u.FailedAttempts = 0; }
            WriteUser(u);
            Log(false, "كلمة مرور خاطئة");
            audit.Write(null, "محاولة دخول فاشلة", newValues: new { u.UserName }, result: "فشل", source: "تسجيل الدخول");
            throw new HudHudException(ErrorCategory.Security, generic);
        }
        u.FailedAttempts = 0; u.LockedUntil = null; u.LastLoginAt = DateTime.UtcNow;
        if (PasswordHasher.NeedsRehash(u.PasswordHash)) u.PasswordHash = PasswordHasher.Hash(password);
        WriteUser(u);
        Log(true, "دخول ناجح");
        var roles = Roles().Where(r => u.RoleIds.Contains(r.Id)).ToList();
        var session = new UserSession(u, roles) { BoundSystemId = ctx.Info.SystemId };
        TrackSession(session);
        audit.Write(session, "تسجيل دخول", source: "تسجيل الدخول");
        return session;
    }

    public List<(string At, string? UserName, bool Success, string? Reason)> LoginLog(UserSession session, int limit = 500)
    {
        session.Demand(SystemPermission.ManageUsers);
        using var c = ctx.Db.Open();
        return c.Query<(string, string?, bool, string?)>("SELECT at, user_name, success, reason FROM _hh_login_log ORDER BY id DESC LIMIT @l", new { l = limit }).ToList();
    }

    /// <summary>Refreshes a session after role changes (re-reads user and roles).</summary>
    public UserSession Refresh(UserSession s)
    {
        if (s.User.Id == "system") return s;
        if (s.IsRevoked) throw new HudHudException(ErrorCategory.Security, "انتهت الجلسة: " + s.RevokedReason);
        var u = FindUser(s.User.Id) ?? throw new HudHudException(ErrorCategory.Security, "انتهت الجلسة: المستخدم لم يعد موجوداً.");
        if (!u.IsActive) throw new HudHudException(ErrorCategory.Security, "انتهت الجلسة: تم تعطيل الحساب.");
        return s.Renew(u, Roles().Where(r => u.RoleIds.Contains(r.Id)).ToList());
    }

    public string? GetPreference(UserSession s, string key)
    {
        using var c = ctx.Db.Open();
        return c.ExecuteScalar<string?>("SELECT value FROM _hh_user_prefs WHERE user_id = @u AND key = @k", new { u = s.User.Id, k = key });
    }

    public void SetPreference(UserSession s, string key, string? value)
    {
        using var c = ctx.Db.Open();
        c.Execute("INSERT INTO _hh_user_prefs(user_id, key, value) VALUES (@u, @k, @v) ON CONFLICT(user_id, key) DO UPDATE SET value = @v", new { u = s.User.Id, k = key, v = value });
    }
}
