using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Engines.Tasks;

namespace HudHud360.Tests;

[Trait("Category", "EngineTests")]
public class AutomationTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public void Rules_hide_require_and_block_save()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t = d.Table("Customers")!;
        d.Rules.Add(new RuleDef { Name = "رصيد سالب", TableId = t.Id, Branches = [new RuleBranch { Condition = ConditionNode.Compare("Balance", CompareOp.LessThan, "0"), Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "لا يسمح بالرصيد السالب" }] }] });
        d.Rules.Add(new RuleDef { Name = "الهاتف للنشط", TableId = t.Id, Branches = [new RuleBranch { Condition = ConditionNode.Compare("Status", CompareOp.Equals, "نشط"), Effects = [new RuleEffect { Type = RuleEffectType.SetRequired, Target = t.Field("Phone")!.Id }] },
            new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.Hide, Target = t.Field("Phone")!.Id }] }] });
        sys.Context.SaveDesign(d, admin.UserName);
        t = sys.Context.Design.Table("Customers")!;
        var outcome = sys.Rules.Evaluate(t, new Dictionary<string, object?> { ["Status"] = "موقوف" }, RuleTrigger.FormLoad, admin);
        Assert.True(outcome.IsHidden(t.Field("Phone")!.Id));
        Assert.ThrowsAny<Exception>(() => sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "x", ["Balance"] = -5 }));
        Assert.ThrowsAny<Exception>(() => sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "x", ["Status"] = "نشط" }));
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "x", ["Status"] = "نشط", ["Phone"] = "0555000000" });
    }

    [Fact]
    public async Task Action_sequence_runs_in_order_and_stops_on_failure()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var steps = new List<ActionStep>
        {
            new() { Type = ActionType.Add, Params = { ["TableId"] = t.Id, ["Values"] = "{\"Name\":\"من إجراء\",\"Balance\":\"=10*5\"}" } },
            new() { Type = ActionType.SendNotification, Params = { ["Title"] = "تمت الإضافة" } },
            new() { Type = ActionType.Edit, Params = { ["TableId"] = t.Id, ["RecordId"] = "999999", ["Values"] = "{\"Name\":\"x\"}" } },
            new() { Type = ActionType.SendNotification, Params = { ["Title"] = "لن يُنفذ" } },
        };
        var r = await sys.Actions.ExecuteAsync(steps, new ActionContext { Session = admin });
        var row = sys.Records.List(admin, new Data.Records.RecordQuery { Table = t }).Rows.Single();
        Assert.Equal(50m, Convert.ToDecimal(row["Balance"]));
        var titles = sys.Notifications.List(admin).Select(n => n.Title).ToList();
        Assert.Contains("تمت الإضافة", titles);
        Assert.DoesNotContain("لن يُنفذ", titles);
        Assert.True(r.Log.Count >= 2);
    }

    [Fact]
    public void Multi_level_approval_task_flow()
    {
        var (_, sys, admin) = _env.NewSystem();
        var adminRole = sys.Users.FindRole("مسؤول النظام")!;
        var task = sys.Tasks.Create(admin, new TaskItem { Title = "اعتماد طلب" }, [new ApprovalLevel { Title = "المدير", RoleId = adminRole.Id }, new ApprovalLevel { Title = "المدير العام", RoleId = adminRole.Id }]);
        Assert.Equal("approval", task.Kind);
        string? outcome = null;
        sys.Tasks.TaskFinished += (t, o) => outcome = o.ToString();
        sys.Tasks.Approve(admin, task.Id, "موافق");
        Assert.Null(sys.Tasks.Get(task.Id)!.CompletedAt);
        Assert.Equal(1, sys.Tasks.Get(task.Id)!.CurrentLevel);
        sys.Tasks.Approve(admin, task.Id, "موافق نهائياً");
        var done = sys.Tasks.Get(task.Id)!;
        Assert.NotNull(done.CompletedAt);
        Assert.Equal("معتمدة", done.Status);
        Assert.NotNull(outcome);
        Assert.True(sys.Tasks.Events(task.Id).Count >= 3);
    }

    [Fact]
    public void Workflow_on_record_created_with_condition_notify_and_set_field()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t = d.Table("Customers")!;
        var notifyBig = new WorkflowStep { Name = "إشعار كبير", Type = WorkflowStepType.Notify, Params = { ["Title"] = "عميل كبير: {Name}" } };
        var setStatus = new WorkflowStep { Name = "تعيين الحالة", Type = WorkflowStepType.SetField, Params = { ["Field"] = "Status", ["Value"] = "نشط" }, NextStepId = null };
        var cond = new WorkflowStep { Name = "رصيد كبير؟", Type = WorkflowStepType.Condition, Condition = ConditionNode.Compare("Balance", CompareOp.GreaterThan, "1000"), TrueStepId = notifyBig.Id, FalseStepId = setStatus.Id };
        notifyBig.NextStepId = setStatus.Id;
        d.Workflows.Add(new WorkflowDef { Name = "استقبال عميل", Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = t.Id }, Steps = [cond, notifyBig, setStatus] });
        sys.Context.SaveDesign(d, admin.UserName);
        t = sys.Context.Design.Table("Customers")!;
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "الكبير", ["Balance"] = 5000 }).Id;
        var run = sys.Workflows.Runs().First();
        Assert.Equal("Completed", run.Status);
        Assert.Contains(sys.Notifications.List(admin), n => n.Title == "عميل كبير: الكبير");
        Assert.Equal("نشط", sys.Records.Get(admin, t, id)!["Status"]);
    }

    [Fact]
    public void Workflow_approval_step_waits_then_resumes_after_approve()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t = d.Table("Customers")!;
        d.Workflows.Add(new WorkflowDef
        {
            Name = "اعتماد العميل", Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = t.Id },
            Steps = [new WorkflowStep { Name = "اعتماد", Type = WorkflowStepType.Approval, Params = { ["Roles"] = "مسؤول النظام", ["Title"] = "اعتماد {Name}" } },
                     new WorkflowStep { Name = "تفعيل", Type = WorkflowStepType.SetField, Params = { ["Field"] = "Status", ["Value"] = "نشط" } }]
        });
        sys.Context.SaveDesign(d, admin.UserName);
        t = sys.Context.Design.Table("Customers")!;
        var id = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "ينتظر" }).Id;
        Assert.Equal("Waiting", sys.Workflows.Runs().First().Status);
        var task = sys.Tasks.List(admin, TaskListFilter.All).Single(x => x.Kind == "approval");
        sys.Tasks.Approve(admin, task.Id);
        Assert.Equal("Completed", sys.Workflows.Runs().First().Status);
        Assert.Equal("نشط", sys.Records.Get(admin, t, id)!["Status"]);
    }

    [Fact]
    public void Workflow_delay_is_resumed_by_tick()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t = d.Table("Customers")!;
        d.Workflows.Add(new WorkflowDef
        {
            Name = "تأخير", Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = t.Id },
            Steps = [new WorkflowStep { Name = "انتظار", Type = WorkflowStepType.Delay, Params = { ["Minutes"] = "0" } },
                     new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = "بعد الانتظار" } }]
        });
        sys.Context.SaveDesign(d, admin.UserName);
        sys.Records.Save(admin, sys.Context.Design.Table("Customers")!, null, new Dictionary<string, object?> { ["Name"] = "م" });
        Assert.Equal("Waiting", sys.Workflows.Runs().First().Status);
        Assert.Equal(0, sys.Workflows.Tick());
        // Simulate the passage of time (minimum delay is one minute).
        using (var c = sys.Context.Db.Open())
            Dapper.SqlMapper.Execute(c, "UPDATE _hh_workflow_runs SET resume_at = @t", new { t = DateTime.Now.AddMinutes(-1).ToString("yyyy-MM-dd HH:mm:ss") });
        Assert.Equal(1, sys.Workflows.Tick());
        Assert.Equal("Completed", sys.Workflows.Runs().First().Status);
        Assert.Contains(sys.Notifications.List(admin), n => n.Title == "بعد الانتظار");
    }

    private static BlockNode Node(BlockGraph g, string blockId, params (string K, string V)[] props)
    {
        var n = new BlockNode { BlockId = blockId, Props = props.ToDictionary(p => p.K, p => p.V) };
        g.Nodes.Add(n); return n;
    }
    private static void Link(BlockGraph g, BlockNode a, string ap, BlockNode b, string bp) => g.Links.Add(new BlockLink { FromNodeId = a.Id, FromPort = ap, ToNodeId = b.Id, ToPort = bp });

    [Fact]
    public async Task Block_graph_validates_types_and_executes_data_flow()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var g = new BlockGraph { Name = "إنشاء عميل محسوب" };
        var start = Node(g, "auto.start");
        var a = Node(g, "calc.number", ("value", "12"));
        var b = Node(g, "calc.number", ("value", "30"));
        var sum = Node(g, "calc.math", ("op", "+"));
        var create = Node(g, "data.create", ("table", t.Id), ("values", "Name=عميل الكتل\nBalance==a * 10"));
        var count = Node(g, "data.count", ("table", t.Id));
        var check = Node(g, "cond.compare", ("op", ">"), ("value", "0"));
        var iff = Node(g, "cond.if");
        var notify = Node(g, "notify.send", ("title", "نجح المخطط"));
        Link(g, a, "out", sum, "a"); Link(g, b, "out", sum, "b");
        Link(g, start, "next", create, "in"); Link(g, sum, "out", create, "a");
        Link(g, create, "next", iff, "in"); Link(g, count, "count", check, "a"); Link(g, check, "out", iff, "condition");
        Link(g, iff, "then", notify, "in");
        Assert.DoesNotContain(sys.Blocks.Validate(g), i => i.IsError);

        var text = Node(g, "calc.text", ("value", "abc"));
        Assert.False(sys.Blocks.CanConnect(g, text.Id, "out", sum.Id, "a", out var reason));
        Assert.Contains("تحويل إلى رقم", reason);
        g.Nodes.Remove(text);

        var r = await sys.Blocks.RunAsync(g, new BlockRunContext { Session = admin });
        Assert.True(r.Success, r.Error);
        var row = sys.Records.List(admin, new Data.Records.RecordQuery { Table = t }).Rows.Single();
        Assert.Equal(420m, Convert.ToDecimal(row["Balance"]));
        Assert.Contains(sys.Notifications.List(admin), n => n.Title == "نجح المخطط");

    }

    [Fact]
    public async Task Composite_block_wraps_inner_graph()
    {
        var (_, sys, admin) = _env.NewSystem();
        var g = new BlockGraph();
        var x = Node(g, "calc.math", ("op", "*"));
        var y = Node(g, "calc.math", ("op", "+"));
        Link(g, x, "out", y, "a");
        var def = sys.Blocks.CreateComposite(g, [x.Id, y.Id], "ضرب ثم جمع");
        Assert.Equal(3, def.Inputs.Count());
        Assert.Single(def.Outputs);
        var json = BlockEngine.ExportBlock(def);
        var imported = BlockEngine.ImportBlock(json, []);
        Assert.Equal(def.BlockId, imported.BlockId);

        // Run the composite through an engine whose library contains it.
        var engine = new BlockEngine(sys, () => [def]);
        var outer = new BlockGraph();
        var start = Node(outer, "auto.start");
        var n2 = Node(outer, "calc.number", ("value", "2")); var n3 = Node(outer, "calc.number", ("value", "3")); var n4 = Node(outer, "calc.number", ("value", "4"));
        var comp = Node(outer, def.BlockId);
        var ins = def.Inputs.Select(p => p.Name).ToList();
        Link(outer, n2, "out", comp, ins[0]); Link(outer, n3, "out", comp, ins[1]); Link(outer, n4, "out", comp, ins[2]);
        var toText = Node(outer, "calc.to_text");
        Link(outer, comp, def.Outputs.Single().Name, toText, "value");
        var msg = Node(outer, "notify.send", ("title", "الناتج"));
        Link(outer, start, "next", msg, "in"); Link(outer, toText, "out", msg, "text");
        var r = await engine.RunAsync(outer, new BlockRunContext { Session = admin });
        Assert.True(r.Success, r.Error);
        Assert.Contains(sys.Notifications.List(admin), n => n.Title == "الناتج" && n.Body == "10");
    }

    [Fact]
    public void Build_blocks_apply_tables_relations_screens_to_design()
    {
        var (_, sys, admin) = _env.NewSystem();
        var g = new BlockGraph();
        var cust = Node(g, "build.table", ("name", "العملاء"), ("fields", "الاسم:نص قصير*\nالهاتف:رقم هاتف"));
        var ord = Node(g, "build.table", ("name", "الطلبات"), ("fields", "رقم الطلب:رقم تلقائي\nالمبلغ:مبلغ مالي*"));
        var rel = Node(g, "build.relation", ("type", "OneToMany"));
        Link(g, cust, "table", rel, "parent"); Link(g, ord, "table", rel, "child");
        var scr = Node(g, "build.screen"); Link(g, cust, "table", scr, "table");
        var dash = Node(g, "build.dashboard"); Link(g, ord, "table", dash, "table");
        var d = sys.Context.CloneDesign();
        var res = sys.Blocks.ApplyToDesign(g, d);
        Assert.DoesNotContain(res.Issues, i => i.IsError);
        sys.Context.SaveDesign(d, admin.UserName);
        var D = sys.Context.Design;
        Assert.Equal(2, D.Tables.Count);
        Assert.Single(D.Relations);
        Assert.Contains(D.Screens, s => s.Kind == Domain.Ui.ScreenKind.Dashboard);
        Assert.Contains(D.Tables.Single(t => t.DisplayName == "الطلبات").Fields, f => f.Type == FieldType.Money && f.Required);
    }
}
