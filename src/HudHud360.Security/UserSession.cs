using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;

namespace HudHud360.Security;

/// <summary>Authenticated user in one system with the merged effective permissions of all assigned roles.</summary>
public sealed class UserSession
{
    public UserAccount User { get; }
    public IReadOnlyList<RoleDef> Roles { get; }
    public PermissionSet Effective { get; }
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public string? BoundSystemId { get; init; }
    public void DemandSystem(string systemId)
    {
        if (User.MustChangePassword) throw Deny("يجب تغيير كلمة المرور قبل المتابعة.");
        if (IsRevoked || (BoundSystemId != null && !string.Equals(BoundSystemId,systemId,StringComparison.Ordinal)))
            throw Deny("الجلسة غير صالحة لهذا النظام.");
    }
    public string SessionId { get; } = Domain.Ids.New();

    public UserSession(UserAccount user, IReadOnlyList<RoleDef> roles)
    {
        User = user; Roles = roles; Effective = Merge(roles);
    }

    /// <summary>
    /// True only for sessions issued by the platform security service to a platform administrator.
    /// Designing a system (<see cref="SystemPermission.Design"/>) and restoring it (<see cref="SystemPermission.Restore"/>)
    /// are reserved to platform administrators: no system role can grant them to anyone else (deny by default).
    /// </summary>
    public bool IsPlatformAdmin { get; init; }
    /// <summary>Platform account behind this system session (null for legacy local logins and automation).</summary>
    public string? PlatformAccountId { get; init; }
    /// <summary>Platform session that issued this system session.</summary>
    public string? PlatformSessionId { get; init; }
    /// <summary>Receives every denied <c>Demand</c> (the issuer writes it to the audit logs).</summary>
    public Action<UserSession, string>? DeniedSink { get; init; }

    private volatile string? _revokedReason;
    /// <summary>Set when the account is disabled, its access withdrawn or its rights changed: from that moment every check fails.</summary>
    public bool IsRevoked => _revokedReason is not null;
    public string? RevokedReason => _revokedReason;
    public void Revoke(string reason) => _revokedReason ??= reason;

    public static SystemPermission PlatformReserved => SystemPermission.Design | SystemPermission.Restore;

    /// <summary>Same identity flags, fresh account/roles (used by refresh).</summary>
    public UserSession Renew(UserAccount user, IReadOnlyList<RoleDef> roles) => new(user, roles)
    {
        BoundSystemId = BoundSystemId, IsPlatformAdmin = IsPlatformAdmin, PlatformAccountId = PlatformAccountId, PlatformSessionId = PlatformSessionId, DeniedSink = DeniedSink
    };

    /// <summary>Internal automation identity (workflows/scheduler). Has full data access; still audited as "النظام".</summary>
    public static UserSession SystemAutomation() =>
        new(new UserAccount { Id = "system", UserName = "system", DisplayName = "النظام (أتمتة)" }, [new RoleDef { Name = "System", Permissions = new PermissionSet { IsAdministrator = true, System = SystemPermission.All } }]);
    // automation runs designed workflows: full data access inside its own system, but never design/restore (IsPlatformAdmin = false)

    public string UserName => User.UserName;
    public IReadOnlyCollection<string> RoleNames => Roles.Select(r => r.Name).ToList();
    public bool IsAdmin => !IsRevoked && Effective.IsAdministrator;

    public static PermissionSet Merge(IEnumerable<RoleDef> roles)
    {
        var result = new PermissionSet { System = SystemPermission.None };
        foreach (var r in roles.Where(x => !x.Disabled))   // a disabled role grants nothing (it stays assigned and can be re-enabled)
        {
            var p = r.Permissions;
            result.IsAdministrator |= p.IsAdministrator;
            result.System |= p.System;
            foreach (var (tid, ta) in p.Tables)
            {
                if (!result.Tables.TryGetValue(tid, out var cur)) { result.Tables[tid] = Json.DeepClone(ta); continue; }
                cur.Permissions |= ta.Permissions;
                if (ta.Scope == RecordScope.All || cur.Scope == RecordScope.All) cur.Scope = RecordScope.All;
                else if (ta.Scope == RecordScope.Own && cur.Scope != RecordScope.Own) { /* keep the existing broader attribute scope */ }
                foreach (var (fid, fa) in ta.Fields)
                    cur.Fields[fid] = cur.Fields.TryGetValue(fid, out var old) ? (FieldAccess)Math.Min((int)old, (int)fa) : fa;
                foreach (var fid in cur.Fields.Keys.Except(ta.Fields.Keys).ToList()) cur.Fields.Remove(fid); // unrestricted in one role → unrestricted
            }
        }
        // Screens/reports/actions are deny-lists (missing key = allowed). Roles grant in union, so a key is denied
        // only when EVERY role denies it explicitly; one role that allows it (or does not mention it) allows it.
        var list = roles.ToList();
        static void MergeDeny(List<RoleDef> roles, Func<PermissionSet, Dictionary<string, bool>> sel, Dictionary<string, bool> target)
        {
            foreach (var key in roles.SelectMany(r => sel(r.Permissions).Keys).Distinct())
                target[key] = roles.Any(r => r.Permissions.IsAdministrator || !sel(r.Permissions).TryGetValue(key, out var v) || v);
        }
        if (list.Count > 0)
        {
            MergeDeny(list, p => p.Screens, result.Screens);
            MergeDeny(list, p => p.Reports, result.Reports);
            MergeDeny(list, p => p.Actions, result.Actions);
        }
        if (result.IsAdministrator) result.System = SystemPermission.All;
        return result;
    }

    public bool Has(SystemPermission p)
    {
        if (IsRevoked) return false;
        if ((p & PlatformReserved) != 0 && !IsPlatformAdmin) return false;
        return IsAdmin || (Effective.System & p) == p;
    }

    public bool Can(string tableId, TablePermission p) =>
        !IsRevoked && (IsAdmin || Effective.Tables.TryGetValue(tableId, out var ta) && (ta.Permissions & p) == p);

    public FieldAccess FieldAccessFor(string tableId, string fieldId) =>
        IsRevoked ? FieldAccess.Hidden :
        IsAdmin ? FieldAccess.Edit :
        Effective.Tables.TryGetValue(tableId, out var ta) && ta.Fields.TryGetValue(fieldId, out var fa) ? fa : FieldAccess.Edit;

    public bool CanSeeScreen(string screenId) => !IsRevoked && (IsAdmin || !Effective.Screens.TryGetValue(screenId, out var v) || v);
    public bool CanRunReport(string reportId) => !IsRevoked && (IsAdmin || !Effective.Reports.TryGetValue(reportId, out var v) || v);
    public bool CanRunAction(string key) => !IsRevoked && (IsAdmin || !Effective.Actions.TryGetValue(key, out var v) || v);

    /// <summary>Builds a denial for engines that check rights themselves; it is reported to <see cref="DeniedSink"/> (audited).</summary>
    public PermissionDeniedException Deny(string message)
    {
        if (IsRevoked) message = "انتهت صلاحية الجلسة: " + RevokedReason;
        DeniedSink?.Invoke(this, message);
        return new PermissionDeniedException(message);
    }

    /// <summary>Permission keys for <see cref="PermissionSet.Actions"/> (deny-list; a missing key means allowed).</summary>
    public static class ActionKeys
    {
        /// <summary>Viewing the system's spreadsheets/documents.</summary>
        public const string OfficeView = "office:view";
        /// <summary>Creating, editing and deleting spreadsheets/documents.</summary>
        public const string OfficeEdit = "office:edit";
        /// <summary>Running visual (join) queries.</summary>
        public const string QueryRun = "query:run";
        /// <summary>An action step type everywhere (buttons, forms, rules, block graphs started by the user).</summary>
        public static string Type(ActionType t) => "type:" + t;
        /// <summary>A specific button/component on a screen.</summary>
        public static string Component(string screenId, string componentName) => $"ui:{screenId}/{componentName}";
        /// <summary>Manually starting a workflow.</summary>
        public static string Workflow(string workflowId) => "workflow:" + workflowId;
        /// <summary>Running a block graph.</summary>
        public static string Operation(string id) => "operation:" + id;
        public static string Graph(string graphId) => "graph:" + graphId;
    }

    public void DemandAction(string key, string title)
    {
        if (User.MustChangePassword) throw Deny("يجب تغيير كلمة المرور قبل المتابعة.");
        if (!CanRunAction(key)) throw Deny($"ليست لديك صلاحية تنفيذ «{title}».");
    }

    /// <summary>Returns a condition restricting visible records, or null for all records.</summary>
    public ConditionNode? RecordFilter(string tableId, Func<string, string?> fieldNameById)
    {
        if (IsRevoked) return ConditionNode.Compare(Domain.Data.SystemColumns.Id, CompareOp.Equals, "-1"); // nothing
        if (IsAdmin || !Effective.Tables.TryGetValue(tableId, out var ta)) return null;
        return ta.Scope switch
        {
            RecordScope.Own => new ConditionNode { Kind = ConditionKind.Comparison, Field = Domain.Data.SystemColumns.CreatedBy, Operator = CompareOp.Equals, Value = User.Id },
            RecordScope.FieldMatchesUserAttribute when ta.ScopeFieldId is not null && ta.ScopeUserAttribute is not null =>
                ConditionNode.Compare(fieldNameById(ta.ScopeFieldId) ?? throw new HudHudException(ErrorCategory.Permission, "حقل نطاق السجلات غير موجود."),
                    CompareOp.Equals, User.Attributes.GetValueOrDefault(ta.ScopeUserAttribute) ?? "\u0000no-access"),
            _ => null
        };
    }

    public void Demand(string tableId, TablePermission p, string tableTitle)
    {
        if (User.MustChangePassword) throw Deny("يجب تغيير كلمة المرور قبل المتابعة.");
        if (!Can(tableId, p))
            throw Deny($"ليست لديك صلاحية «{PermissionName(p)}» على «{tableTitle}».");
    }

    public void Demand(SystemPermission p)
    {
        if (User.MustChangePassword) throw Deny("يجب تغيير كلمة المرور قبل المتابعة.");
        if (!Has(p)) throw Deny((p & PlatformReserved) != 0 && !IsPlatformAdmin
            ? $"«{PermissionName(p)}» من صلاحيات مدير المنصة فقط."
            : $"ليست لديك صلاحية «{PermissionName(p)}» في هذا النظام.");
    }

    public static string PermissionName(TablePermission p) => p switch
    {
        TablePermission.View => "عرض", TablePermission.Add => "إضافة", TablePermission.Edit => "تعديل", TablePermission.Delete => "حذف",
        TablePermission.Approve => "اعتماد", TablePermission.Reject => "رفض", TablePermission.Print => "طباعة", TablePermission.Export => "تصدير",
        TablePermission.Import => "استيراد", TablePermission.Archive => "أرشفة", TablePermission.Restore => "استعادة",
        TablePermission.Search => "بحث", TablePermission.Filter => "تصفية", TablePermission.Attach => "إرفاق ملفات", _ => p.ToString()
    };

    public static string PermissionName(SystemPermission p) => p switch
    {
        SystemPermission.Run => "تشغيل", SystemPermission.Design => "تصميم", SystemPermission.ManageUsers => "إدارة المستخدمين",
        SystemPermission.Backup => "النسخ الاحتياطي", SystemPermission.Restore => "الاستعادة", SystemPermission.ViewAudit => "عرض سجل التدقيق",
        SystemPermission.ExportAudit => "تصدير سجل التدقيق", SystemPermission.ManageTasks => "إدارة المهام",
        SystemPermission.DesignReports => "تصميم تقارير شخصية", SystemPermission.ManageReports => "إدارة تصاميم التقارير", _ => p.ToString()
    };
}
