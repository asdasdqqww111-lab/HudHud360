using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Shared enrichment helpers used by the shipped templates to attach complete, runnable
/// structure — visual queries, grouped reports, validation/notification rules, workflows
/// and standard roles — to a design that already has tables/relations/forms/screens.
/// Everything produced here is structure only: no records are ever inserted, and every
/// field/table reference is resolved against the live design objects passed in, so a
/// missing reference fails at build time instead of inside a created system.
/// </summary>
public static class TemplateEnrichment
{
    /// <summary>System permission granted to the full-access manager role of a template system.</summary>
    public const SystemPermission ManagerSystem =
        SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup |
        SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks |
        SystemPermission.DesignReports | SystemPermission.ManageReports;

    // ================================================================== queries
    /// <summary>
    /// Adds a simple visual query over one table (optionally joined by the caller afterwards).
    /// Column tokens: <c>Field</c>, <c>Alias.Field</c>, each optionally followed by <c>:Caption</c>.
    /// Sort tokens: <c>Field</c> ascending, <c>-Field</c> descending (alias prefix allowed).
    /// </summary>
    public static QueryDef AddQuery(SystemDesign d, TableDef t, string name, string columns,
        ConditionNode? filter = null, string? sort = null, bool distinct = false,
        string? description = null, int limit = 1000, string category = "قوالب جاهزة")
    {
        var q = new QueryDef
        {
            Name = name, TableId = t.Id, Distinct = distinct, Limit = limit,
            Category = category, Description = description ?? $"استعلام جاهز من قالب النظام: {name}",
            Tags = ["قالب", "جاهز"]
        };
        foreach (var raw in columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var caption = (string?)null;
            var body = raw;
            var colon = raw.IndexOf(':');
            if (colon > 0) { body = raw[..colon]; caption = raw[(colon + 1)..]; }
            var alias = "t";
            var field = body;
            var dot = body.IndexOf('.');
            if (dot > 0) { alias = body[..dot]; field = body[(dot + 1)..]; }
            caption ??= alias == "t" ? t.Field(field)?.DisplayName ?? field : field;
            q.Columns.Add(new QueryColumn { Alias = alias, Field = field, Caption = caption });
        }
        if (filter is not null) q.Filters["t"] = filter;
        if (!string.IsNullOrWhiteSpace(sort))
            foreach (var raw in sort.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var desc = raw.StartsWith('-');
                var body = desc ? raw[1..] : raw;
                var alias = "t";
                var field = body;
                var dot = body.IndexOf('.');
                if (dot > 0) { alias = body[..dot]; field = body[(dot + 1)..]; }
                q.Sort.Add(new QuerySort { Alias = alias, Field = field, Descending = desc });
            }
        d.Queries.Add(q);
        return q;
    }

    /// <summary>Adds a grouped aggregate query: rows grouped by <paramref name="groupField"/>,
    /// with one aggregate column (<paramref name="aggField"/> counted/summed/…; null counts the group field).</summary>
    public static QueryDef AddGroupQuery(SystemDesign d, TableDef t, string name, string groupField,
        string? aggField, QueryAggregate agg, string aggCaption,
        ConditionNode? filter = null, bool descending = false, string? description = null)
    {
        var q = new QueryDef
        {
            Name = name, TableId = t.Id, Limit = 1000, Category = "قوالب جاهزة",
            Description = description ?? $"استعلام مجمّع جاهز من قالب النظام: {name}",
            Tags = ["قالب", "جاهز", "مجمّع"]
        };
        q.Columns.Add(new QueryColumn { Alias = "t", Field = groupField, GroupBy = true, Caption = t.Field(groupField)?.DisplayName ?? groupField });
        q.Columns.Add(new QueryColumn { Alias = "t", Field = aggField ?? groupField, Aggregate = agg, Caption = aggCaption });
        if (filter is not null) q.Filters["t"] = filter;
        q.Sort.Add(new QuerySort { Alias = "t", Field = groupField, Descending = descending });
        d.Queries.Add(q);
        return q;
    }

    // ================================================================== reports
    /// <summary>Adds a table report. Column paths are field names or one-level lookup paths
    /// (<c>RelationField.TargetField</c>); <paramref name="totals"/> lists paths aggregated with Sum.</summary>
    public static ReportDef AddReport(SystemDesign d, TableDef t, string name, string title, string columns,
        ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false,
        string[]? totals = null, string? subtitle = null, params string[] signatures)
    {
        var r = new ReportDef
        {
            Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter,
            GroupBy = group, Landscape = landscape, RightToLeft = true,
            Signatures = signatures.Length > 0 ? new List<string>(signatures) : ["المعتمد", "المراجع"]
        };
        foreach (var raw in columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var first = raw.Split('.')[0];
            r.Columns.Add(new ReportColumn
            {
                Path = raw,
                Header = t.Field(first)?.DisplayName ?? raw,
                Aggregate = totals is not null && totals.Contains(raw) ? AggregateKind.Sum : AggregateKind.None
            });
        }
        if (!string.IsNullOrWhiteSpace(sort))
            foreach (var raw in sort.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                r.Sort.Add(new SortSpec { Path = raw.TrimStart('-'), Descending = raw.StartsWith('-') });
        d.Reports.Add(r);
        return r;
    }

    // ================================================================== rules
    /// <summary>Notification rule fired after a successful save when the condition holds.</summary>
    public static RuleDef AddNotifyRule(SystemDesign d, TableDef t, string name, ConditionNode cond, string message)
    {
        var r = new RuleDef
        {
            Name = name, TableId = t.Id, Triggers = [RuleTrigger.AfterSave],
            Branches = [new RuleBranch { Condition = cond, Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = message }] }]
        };
        d.Rules.Add(r);
        return r;
    }

    /// <summary>Validation rule that refuses the save while the condition holds.</summary>
    public static RuleDef AddBlockRule(SystemDesign d, TableDef t, string name, ConditionNode cond, string message)
    {
        var r = new RuleDef
        {
            Name = name, TableId = t.Id, Triggers = [RuleTrigger.BeforeSave],
            Branches = [new RuleBranch { Condition = cond, Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = message }] }]
        };
        d.Rules.Add(r);
        return r;
    }

    /// <summary>Make <paramref name="field"/> required while the condition holds (form-level dynamic rule).</summary>
    public static RuleDef AddRequiredRule(SystemDesign d, TableDef t, string name, ConditionNode cond, string field)
    {
        var r = new RuleDef
        {
            Name = name, TableId = t.Id,
            Branches = [new RuleBranch { Condition = cond, Effects = [new RuleEffect { Type = RuleEffectType.SetRequired, Target = t.Field(field)!.Id }] }]
        };
        d.Rules.Add(r);
        return r;
    }

    /// <summary>Hide <paramref name="field"/> while the condition holds (form-level dynamic rule).</summary>
    public static RuleDef AddHideRule(SystemDesign d, TableDef t, string name, ConditionNode cond, string field)
    {
        var r = new RuleDef
        {
            Name = name, TableId = t.Id,
            Branches = [new RuleBranch { Condition = cond, Effects = [new RuleEffect { Type = RuleEffectType.Hide, Target = t.Field(field)!.Id }] }]
        };
        d.Rules.Add(r);
        return r;
    }

    // ================================================================== workflows
    /// <summary>Workflow fired when <paramref name="field"/> reaches <paramref name="value"/>:
    /// an optional approval step (by role name) followed by a notification. Notify-only when no role is given.</summary>
    public static WorkflowDef AddStatusWorkflow(SystemDesign d, TableDef t, string field, string value,
        string name, string title, string? body = null, string? approvalRole = null)
    {
        var f = t.Field(field) ?? throw new InvalidOperationException($"{t.Name}.{field}");
        var wf = new WorkflowDef
        {
            Name = name,
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.StatusChanged, TableId = t.Id, FieldId = f.Id, Value = value }
        };
        if (approvalRole is not null)
            wf.Steps.Add(new WorkflowStep { Name = "اعتماد", Type = WorkflowStepType.Approval, Params = { ["Roles"] = approvalRole, ["Title"] = title } });
        var notify = new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = title } };
        if (body is not null) notify.Params["Body"] = body;
        wf.Steps.Add(notify);
        d.Workflows.Add(wf);
        return wf;
    }

    /// <summary>Workflow fired when a record is created in the table (notification only).</summary>
    public static WorkflowDef AddCreatedWorkflow(SystemDesign d, TableDef t, string name, string title, string? body = null)
    {
        var wf = new WorkflowDef
        {
            Name = name,
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = t.Id }
        };
        var notify = new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = title } };
        if (body is not null) notify.Params["Body"] = body;
        wf.Steps.Add(notify);
        d.Workflows.Add(wf);
        return wf;
    }

    /// <summary>Workflow fired <paramref name="offsetMinutes"/> from the date in <paramref name="field"/>
    /// (negative = before the date, e.g. −30 days for an expiry reminder).</summary>
    public static WorkflowDef AddDateWorkflow(SystemDesign d, TableDef t, string field, int offsetMinutes,
        string name, string title, string? body = null)
    {
        var f = t.Field(field) ?? throw new InvalidOperationException($"{t.Name}.{field}");
        var wf = new WorkflowDef
        {
            Name = name,
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.DateReached, TableId = t.Id, FieldId = f.Id, OffsetMinutes = offsetMinutes }
        };
        var notify = new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = title } };
        if (body is not null) notify.Params["Body"] = body;
        wf.Steps.Add(notify);
        d.Workflows.Add(wf);
        return wf;
    }

    // ================================================================== roles
    /// <summary>Full-access manager role over the given tables (inside this system only).</summary>
    public static RoleTemplate AddManagerRole(List<RoleTemplate> roles, string name, IEnumerable<TableDef> tables, string? description = null)
    {
        var r = new RoleTemplate
        {
            Name = name,
            Description = description ?? "يدير كل بيانات هذا النظام وإعداداته وتقاريره من داخل النظام فقط؛ ليس مديراً للمنصة.",
            System = ManagerSystem,
            TablesByName = tables.ToDictionary(t => t.Name, _ => TablePermission.All)
        };
        roles.Add(r);
        return r;
    }

    /// <summary>Read/print/export-only role over the given tables.</summary>
    public static RoleTemplate AddViewerRole(List<RoleTemplate> roles, string name, IEnumerable<TableDef> tables, string? description = null)
    {
        var r = new RoleTemplate
        {
            Name = name,
            Description = description ?? "عرض وطباعة وتصدير بيانات النظام دون أي تعديل.",
            System = SystemPermission.Run,
            TablesByName = tables.ToDictionary(t => t.Name, _ => TablePermission.View | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter)
        };
        roles.Add(r);
        return r;
    }
}
