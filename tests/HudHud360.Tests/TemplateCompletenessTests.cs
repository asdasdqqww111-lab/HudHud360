using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;

namespace HudHud360.Tests;

/// <summary>
/// Completeness gate for every shipped template in the template screen: each template must build a
/// complete, runnable system — tables/fields/relations, forms/screens, validation &amp; notification
/// rules, workflows, visual queries, reports, a home dashboard, standard navigation and at least two
/// roles whose table permissions reference real tables. The runnable test goes further: it creates a
/// real system from every template and actually executes every query and builds every report against
/// the created database (a fresh template system is empty, so every result must be empty — and,
/// more importantly, must not throw). No template may contain demo data.
/// </summary>
public sealed class TemplateCompletenessTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    // ------------------------------------------------------------------ structure & references
    [Fact]
    public void EveryTemplate_BuildsCompleteDesign()
    {
        foreach (var tpl in TemplateCatalog.All)
        {
            var result = tpl.Build();
            var d = result.Design;
            var ctx = $"template {tpl.Id}";

            Assert.True(d.Tables.Count >= 2, $"{ctx}: expected >=2 tables, got {d.Tables.Count}");
            Assert.True(d.Relations.Count >= 1, $"{ctx}: expected >=1 relation");
            Assert.True(d.Screens.Count >= 3, $"{ctx}: expected >=3 screens, got {d.Screens.Count}");
            Assert.True(d.Forms.Count >= 2, $"{ctx}: expected >=2 forms, got {d.Forms.Count}");
            Assert.True(d.Rules.Count >= 1, $"{ctx}: expected >=1 rule");
            Assert.True(d.Workflows.Count >= 1, $"{ctx}: expected >=1 workflow");
            Assert.True(d.Queries.Count >= 2, $"{ctx}: expected >=2 queries, got {d.Queries.Count}");
            Assert.True(d.Reports.Count >= 2, $"{ctx}: expected >=2 reports, got {d.Reports.Count}");
            Assert.True(d.Navigation.Count > 0, $"{ctx}: navigation is empty");
            Assert.False(string.IsNullOrWhiteSpace(d.HomeScreenId), $"{ctx}: no home screen");
            Assert.Contains(d.Screens, s => s.Id == d.HomeScreenId);
            Assert.True(result.Roles.Count >= 2, $"{ctx}: expected >=2 roles, got {result.Roles.Count}");
            Assert.Empty(DesignValidator.Validate(d));

            var tableNames = d.Tables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var role in result.Roles)
            {
                Assert.False(string.IsNullOrWhiteSpace(role.Name), $"{ctx}: role without name");
                Assert.NotEmpty(role.TablesByName);
                foreach (var tableName in role.TablesByName.Keys)
                    Assert.True(tableNames.Contains(tableName), $"{ctx}: role '{role.Name}' references missing table '{tableName}'");
            }

            foreach (var q in d.Queries) ValidateQuery(d, q, ctx);
            foreach (var r in d.Reports) ValidateReport(d, r, ctx);
            foreach (var rule in d.Rules) ValidateRule(d, rule, ctx);
            foreach (var wf in d.Workflows) ValidateWorkflow(d, wf, ctx);
            AssertNoTypoChoices(d, ctx);
        }
    }

    private static void ValidateQuery(SystemDesign d, QueryDef q, string ctx)
    {
        var baseTable = d.Table(q.TableId);
        Assert.True(baseTable is not null, $"{ctx}: query '{q.Name}' references missing base table");
        var byAlias = new Dictionary<string, TableDef> { ["t"] = baseTable! };
        foreach (var join in q.Joins)
        {
            var jt = d.Table(join.TableId);
            Assert.True(jt is not null, $"{ctx}: query '{q.Name}' join '{join.Alias}' references missing table");
            byAlias[join.Alias] = jt!;
            var from = byAlias.TryGetValue(join.FromAlias, out var f) ? f : baseTable!;
            Assert.True(from.Field(join.RelationFieldId) is not null || jt!.Field(join.RelationFieldId) is not null,
                $"{ctx}: query '{q.Name}' join '{join.Alias}' relation field does not resolve");
        }
        foreach (var col in q.Columns)
        {
            if (col.Operation is not null || string.IsNullOrWhiteSpace(col.Field)) continue;
            if (string.Equals(col.Field, "id", StringComparison.OrdinalIgnoreCase)) continue;
            var table = byAlias.TryGetValue(col.Alias ?? "t", out var t) ? t : baseTable!;
            Assert.True(table.Field(col.Field) is not null,
                $"{ctx}: query '{q.Name}' column '{col.Alias}.{col.Field}' does not exist on '{table.Name}'");
        }
        foreach (var sort in q.Sort)
        {
            if (string.Equals(sort.Field, "id", StringComparison.OrdinalIgnoreCase)) continue;
            var table = byAlias.TryGetValue(sort.Alias ?? "t", out var t) ? t : baseTable!;
            Assert.True(table.Field(sort.Field) is not null,
                $"{ctx}: query '{q.Name}' sort '{sort.Alias}.{sort.Field}' does not exist on '{table.Name}'");
        }
        foreach (var (alias, filter) in q.Filters)
        {
            var table = byAlias.TryGetValue(alias, out var t) ? t : baseTable!;
            ValidateConditionFields(table, filter, $"{ctx}: query '{q.Name}' filter");
        }
    }

    private static void ValidateReport(SystemDesign d, ReportDef r, string ctx)
    {
        var table = d.Table(r.TableId);
        Assert.True(table is not null, $"{ctx}: report '{r.Name}' references missing table");
        if (!string.IsNullOrWhiteSpace(r.QueryId))
            Assert.Contains(d.Queries, q => q.Id == r.QueryId);
        foreach (var col in r.Columns)
        {
            if (col.Operation is not null || string.IsNullOrWhiteSpace(col.Path) || col.Path.StartsWith('=') || col.Path.StartsWith("query:")) continue;
            var first = col.Path.Split('.')[0];
            Assert.True(table!.Field(first) is not null,
                $"{ctx}: report '{r.Name}' column '{col.Path}' does not exist on '{table.Name}'");
        }
        if (!string.IsNullOrWhiteSpace(r.GroupBy))
            Assert.True(table!.Field(r.GroupBy.Split('.')[0]) is not null,
                $"{ctx}: report '{r.Name}' group-by '{r.GroupBy}' does not exist");
        foreach (var sort in r.Sort)
            Assert.True(table!.Field(sort.Path.Split('.')[0]) is not null,
                $"{ctx}: report '{r.Name}' sort '{sort.Path}' does not exist");
        if (r.Filter is not null) ValidateConditionFields(table!, r.Filter, $"{ctx}: report '{r.Name}' filter");
    }

    private static void ValidateRule(SystemDesign d, RuleDef rule, string ctx)
    {
        var table = d.Table(rule.TableId);
        Assert.True(table is not null, $"{ctx}: rule '{rule.Name}' references missing table");
        foreach (var branch in rule.Branches)
        {
            if (branch.Condition is not null) ValidateConditionFields(table!, branch.Condition, $"{ctx}: rule '{rule.Name}'");
            foreach (var effect in branch.Effects)
            {
                if (effect.Target is null) continue;
                if (effect.Type is not (RuleEffectType.Hide or RuleEffectType.Show or RuleEffectType.Disable
                        or RuleEffectType.Enable or RuleEffectType.SetRequired or RuleEffectType.SetValue)) continue;
                var resolves = table!.Field(effect.Target) is not null
                    || d.Tables.Any(t => t.Field(effect.Target) is not null);
                Assert.True(resolves, $"{ctx}: rule '{rule.Name}' target '{effect.Target}' does not resolve to any field");
            }
        }
    }

    private static void ValidateWorkflow(SystemDesign d, WorkflowDef wf, string ctx)
    {
        if (wf.Trigger?.TableId is { Length: > 0 } tableId)
        {
            var table = d.Table(tableId);
            Assert.True(table is not null, $"{ctx}: workflow '{wf.Name}' references missing table");
            if (!string.IsNullOrWhiteSpace(wf.Trigger.FieldId))
                Assert.True(table!.Field(wf.Trigger.FieldId) is not null,
                    $"{ctx}: workflow '{wf.Name}' trigger field does not exist on '{table.Name}'");
        }
    }

    private static void ValidateConditionFields(TableDef table, ConditionNode? node, string ctx)
    {
        if (node is null) return;
        if (node.Kind == ConditionKind.Comparison && !string.IsNullOrWhiteSpace(node.Field))
        {
            var f = node.Field;
            if (string.Equals(f, "id", StringComparison.OrdinalIgnoreCase) || f.StartsWith('_')) return;
            Assert.True(table.Field(f) is not null, $"{ctx}: condition field '{f}' does not exist on '{table.Name}'");
        }
        foreach (var child in node.Children) ValidateConditionFields(table, child, ctx);
    }

    private static void AssertNoTypoChoices(SystemDesign d, string ctx)
    {
        foreach (var t in d.Tables)
        foreach (var f in t.Fields)
            foreach (var choice in f.Settings.Choices)
                Assert.False(choice.Contains("مكسوبة"), $"{ctx}: field {t.Name}.{f.Name} still contains the typo choice «{choice}»");
    }

    // ------------------------------------------------------------------ actually runnable
    [Fact]
    public void EveryTemplate_CreatesSystemWithRunnableQueriesAndReports()
    {
        foreach (var tpl in TemplateCatalog.All)
        {
            var (info, sys, admin) = _env.NewSystem("اكتمال القالب " + tpl.Id, tpl.Id);
            try
            {
                var d = sys.Context.Design;
                Assert.Empty(DesignValidator.Validate(d));
                Assert.All(d.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t))); // structure only, no demo data

                foreach (var q in d.Queries)
                {
                    var result = sys.Queries.Run(admin, q);
                    Assert.NotNull(result);
                    Assert.Empty(result.Rows);
                }

                foreach (var r in d.Reports)
                {
                    var data = ReportDataBuilder.Build(sys, admin, r);
                    Assert.NotNull(data);
                    Assert.Equal(0, data.RowCount);
                    Assert.NotEmpty(data.Columns);
                }
            }
            finally
            {
                _env.Close(sys);
            }
        }
    }
}
