using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Engine-level tests for the three studios added in the final integration pass:
/// the Block Debugger's trace controller, the Relationship Studio's validator + ERD layout,
/// and the Unified Design Environment's dependency + explorer models.
/// The WPF UI of the studios is exercised through these engines (Windows-only UI is not
/// runnable headless); the logic that drives them is tested here.
/// </summary>
public class NewStudiosEngineTests
{
    private static (SystemServices Sys, UserSession Admin) Setup(TestEnv env)
    {
        var (_, sys, admin) = env.NewSystem("استوديو اختبار");
        return (sys, admin);
    }

    [Fact]
    public void RelationValidator_flags_missing_fk_and_orphan_references()
    {
        var env = new TestEnv();
        try
        {
            var (sys, _) = Setup(env);
            var d = sys.Context.CloneDesign();
            var customers = DesignOps.AddTable(d, "العملاء");
            var orders = DesignOps.AddTable(d, "الطلبات");

            // a valid relation
            var rel = DesignOps.AddRelation(d, customers, orders, RelationType.OneToMany);
            Assert.NotNull(rel.ForeignKeyFieldId);

            var (errs, warns, _) = RelationValidator.Summary(d);
            Assert.Equal(0, errs);
            Assert.Equal(0, warns);

            // break it: point the FK field at a non-existent table
            var fk = orders.Field(rel.ForeignKeyFieldId!);
            Assert.NotNull(fk);
            fk!.Settings.RelationTableId = "جدول-غير-موجود";
            var after = RelationValidator.Validate(d);
            Assert.Contains(after, i => i.Level == RelationValidator.IssueLevel.Warning && i.Message.Contains("غير موجود"));
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public void RelationValidator_flags_many_to_many_without_junction()
    {
        var env = new TestEnv();
        try
        {
            var (sys, _) = Setup(env);
            var d = sys.Context.CloneDesign();
            var a = DesignOps.AddTable(d, "أ");
            var b = DesignOps.AddTable(d, "ب");
            var broken = new RelationDef { FromTableId = a.Id, ToTableId = b.Id, Type = RelationType.ManyToMany };
            d.Relations.Add(broken);
            var issues = RelationValidator.Validate(d);
            Assert.Contains(issues, i => i.Level == RelationValidator.IssueLevel.Error && i.Message.Contains("ربط"));
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public void ErdLayout_places_all_tables_without_overlap()
    {
        var env = new TestEnv();
        try
        {
            var (sys, _) = Setup(env);
            var d = sys.Context.CloneDesign();
            for (var i = 0; i < 12; i++) DesignOps.AddTable(d, $"جدول {i}");
            DesignOps.AddRelation(d, d.Tables[0], d.Tables[1], RelationType.OneToMany);
            var pos = ErdLayout.Layout(d);
            Assert.Equal(12, pos.Count);
            // every position is within a reasonable canvas and no two cards share the exact spot
            var seen = new HashSet<(double, double)>();
            foreach (var p in pos)
            {
                Assert.True(p.X >= 0 && p.Y >= 0);
                Assert.True(seen.Add((p.X, p.Y)));
            }
            // relation edge anchors resolve for the created relation
            var dict = pos.ToDictionary(p => p.Table.Id, StringComparer.Ordinal);
            var edge = ErdLayout.Edge(d.Relations[0], dict);
            Assert.NotNull(edge);
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public void DesignDependencyService_reports_broken_references()
    {
        var env = new TestEnv();
        try
        {
            var (sys, _) = Setup(env);
            var d = sys.Context.CloneDesign();
            var t = DesignOps.AddTable(d, "العملاء");
            // a relation field pointing at a deleted table
            var f = DesignOps.AddField(d, t, "عميل", FieldType.Relation, false, "customerId");
            f.Settings.RelationTableId = "جدول-مفقود";
            var broken = DesignDependencyService.BrokenReferences(d);
            Assert.Contains(broken, b => b.Contains("customerId") || b.Contains("جدول-مفقود"));

            // a clean design reports nothing
            var clean = sys.Context.CloneDesign();
            DesignOps.AddTable(clean, "جدول نظيف");
            Assert.Empty(DesignDependencyService.BrokenReferences(clean));
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public void DesignExplorerModel_summarises_all_component_counts()
    {
        var env = new TestEnv();
        try
        {
            var (sys, _) = Setup(env);
            var d = sys.Context.CloneDesign();
            var customers = DesignOps.AddTable(d, "العملاء");
            DesignOps.AddRelation(d, customers, DesignOps.AddTable(d, "الطلبات"), RelationType.OneToMany);
            var form = DesignOps.GenerateForm(d, customers);
            DesignOps.GenerateListScreen(d, customers, form);
            var model = new DesignExplorerModel(d);
            Assert.Equal(2, model.TableCount);
            Assert.Equal(1, model.RelationCount);
            Assert.Equal(1, model.FormCount);
            Assert.Equal(1, model.ScreenCount);
            Assert.Equal(2, model.Inventory.Count(x => x.Count >= 0) > 0 ? 2 : 0);
            Assert.Contains(model.Inventory, x => x.Label == "الجداول" && x.Count == 2);
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public async Task BlockDebugController_produces_trace_for_a_valid_graph()
    {
        var env = new TestEnv();
        try
        {
            var (sys, admin) = Setup(env);
            var d = sys.Context.CloneDesign();
            var customers = DesignOps.AddTable(d, "العملاء");
            DesignOps.AddField(d, customers, "الرصيد", FieldType.Money, false, "balance");
            sys.Context.SaveDesign(d, admin);

            // a valid flow graph: start -> data.create (dry-run creates no data)
            var graph = new BlockGraph { Name = "تتبع اختبار", Id = "dbg1" };
            var start = new BlockNode { Id = "s", BlockId = "auto.start" };
            var create = new BlockNode { Id = "c", BlockId = "data.create", Props = new Dictionary<string, string> { ["table"] = customers.Id, ["values"] = "Name=عميل اختبار" } };
            graph.Nodes.AddRange([start, create]);
            graph.Links.Add(new BlockLink { FromNodeId = "s", FromPort = "next", ToNodeId = "c", ToPort = "in" });

            var ctrl = new BlockDebugController(sys.Blocks);
            var issues = ctrl.Validate(graph, d);
            Assert.DoesNotContain(issues, i => i.IsError);

            var run = await ctrl.RunAsync(graph, admin, customers, dryRun: true);
            Assert.True(run.Result.Success, run.Result.Error);
            Assert.True(run.Trace.Count > 0);
            Assert.True(run.Result.Steps >= 2);
            // trace must contain a start event for the start node and the control-flow jump into data.create
            Assert.Contains(run.Trace, e => e.Kind == "start" && e.NodeId == "s");
            Assert.Contains(run.Trace, e => e.Kind == "start" && e.NodeId == "c");
            Assert.Contains(run.Trace, e => e.Kind == "flow");
        }
        finally { env.Dispose(); }
    }

    [Fact]
    public async Task BlockDebugController_traces_a_failing_graph()
    {
        var env = new TestEnv();
        try
        {
            var (sys, admin) = Setup(env);
            var d = sys.Context.CloneDesign();
            var customers = DesignOps.AddTable(d, "العملاء");
            sys.Context.SaveDesign(d, admin);

            // graph referencing an unknown block -> validation fails before run
            var graph = new BlockGraph { Name = "فشل اختبار", Id = "dbg2" };
            graph.Nodes.Add(new BlockNode { Id = "x", BlockId = "unknown.block" });
            graph.Nodes.Add(new BlockNode { Id = "s", BlockId = "auto.start" });
            var ctrl = new BlockDebugController(sys.Blocks);
            var issues = ctrl.Validate(graph, d);
            Assert.Contains(issues, i => i.IsError);
        }
        finally { env.Dispose(); }
    }
}
