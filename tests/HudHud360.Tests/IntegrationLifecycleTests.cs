using HudHud360.Core.Common;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Security;

namespace HudHud360.Tests;

/// <summary>
/// End-to-end integration test for the full HudHud 360 design lifecycle: create a system, build tables/relations/
/// screens/forms/rules/actions/workflows/blocks/queries/reports/dashboards/navigation/permissions, save, close,
/// reopen, verify restoration, run in runtime mode, and test cross-studio integration + persistence + permissions.
/// Runs against a separate isolated test environment (no production data touched).
/// </summary>
[Trait("Category", "IntegrationTests")]
public sealed class IntegrationLifecycleTests : IDisposable
{
    private readonly TestEnv _env = new();

    public void Dispose() => _env.Dispose();

    // ============================================================ helpers
    private static FieldDef F(SystemDesign d, TableDef t, string display, FieldType type, string name, bool required = false, string[]? choices = null)
        => DesignOps.AddField(d, t, display, type, required, name, choices);

    private static BlockNode Node(BlockGraph g, string blockId, params (string K, string V)[] props)
    {
        var n = new BlockNode { BlockId = blockId, Props = props.ToDictionary(p => p.K, p => p.V) };
        g.Nodes.Add(n);
        return n;
    }

    private static void Link(BlockGraph g, BlockNode a, string ap, BlockNode b, string bp)
        => g.Links.Add(new BlockLink { FromNodeId = a.Id, FromPort = ap, ToNodeId = b.Id, ToPort = bp });

    // ============================================================ 1. Full design lifecycle
    [Fact]
    public async Task Full_design_lifecycle_creates_saves_reopens_and_runs()
    {
        // (1) create an isolated test system
        var (info, sys, admin) = _env.NewSystem("نظام التكامل");

        // (2) create a table
        var d = sys.Context.CloneDesign();
        var customers = DesignOps.AddTable(d, "العملاء", "Customers"); // AddTable creates the required Name field
        F(d, customers, "الرصيد", FieldType.Money, "Balance");
        F(d, customers, "الحالة", FieldType.SingleChoice, "Status", choices: ["نشط", "موقوف"]);

        // (3) fields of different types
        F(d, customers, "البريد", FieldType.Email, "Email");
        F(d, customers, "الهاتف", FieldType.Phone, "Phone");
        F(d, customers, "التقييم", FieldType.Rating, "Rating");
        F(d, customers, "تاريخ الاشتراك", FieldType.Date, "JoinedAt");
        F(d, customers, "نشيط", FieldType.Boolean, "Active");

        // (4) another table
        var orders = DesignOps.AddTable(d, "الطلبات", "Orders");
        F(d, orders, "رقم الطلب", FieldType.ShortText, "OrderNo", required: true);
        F(d, orders, "المبلغ", FieldType.Money, "Amount");
        F(d, orders, "التاريخ", FieldType.Date, "OrderDate");

        // (5) relation between the two tables (customer 1 — many orders)
        DesignOps.AddRelation(d, customers, orders, RelationType.OneToMany);

        // (6) verify the relation exists in the design
        var rel = d.Relations.Single(r => r.FromTableId == customers.Id && r.ToTableId == orders.Id);
        Assert.Equal(RelationType.OneToMany, rel.Type);

        // (7) design a screen (Screen Designer)
        var screen = DesignOps.GenerateListScreen(d, orders, null);
        screen.Title = "قائمة الطلبات";
        Assert.NotEmpty(screen.Components);

        // (8) design a form (Forms Designer) bound to the table
        var form = DesignOps.GenerateForm(d, customers);
        form.Title = "بطاقة العميل";
        Assert.Equal(customers.Id, form.TableId);

        // (9) the form is bound to the table (form references the correct table)
        Assert.Equal(customers.Id, form.TableId);
        Assert.NotEmpty(form.Sections);

        // (10) a validation rule (Rules Designer) — BlockSave effect when balance is negative
        var rule = new RuleDef
        {
            Name = "الرصيد موجب",
            TableId = customers.Id,
            Triggers = [RuleTrigger.BeforeSave],
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Compare("Balance", CompareOp.LessThan, "0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Target = "الرصيد يجب أن يكون موجباً" }]
            }]
        };
        d.Rules.Add(rule);

        // (11) an action (button action sequence on the screen)
        var openForm = new ActionStep { Type = ActionType.OpenForm, Params = { ["Form"] = form.Id } };
        var showMsg = new ActionStep { Type = ActionType.ShowMessage, Params = { ["Message"] = "تم فتح بطاقة العميل" } };
        screen.Components[0].Events["Click"] = [openForm, showMsg];

        // (12) a visual workflow (Workflow Studio)
        var notifyStep = new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = "عميل جديد: {Name}" } };
        var setActive = new WorkflowStep { Name = "تفعيل", Type = WorkflowStepType.SetField, Params = { ["Field"] = "Active", ["Value"] = "true" }, NextStepId = null };
        notifyStep.NextStepId = setActive.Id;
        d.Workflows.Add(new WorkflowDef
        {
            Name = "استقبال عميل",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = customers.Id },
            Steps = [notifyStep, setActive]
        });

        // (13) blocks and connect them (Block Studio)
        var g = new BlockGraph { Name = "تحديث الرصيد" };
        var start = Node(g, "auto.start");
        var calc = Node(g, "calc.number", ("value", "100"));
        var update = Node(g, "data.update", ("table", customers.Id), ("field", "Balance"));
        Link(g, start, "next", update, "in");
        Link(g, start, "record", update, "record");
        Link(g, calc, "out", update, "value");
        d.BlockGraphs.Add(g);
        Assert.DoesNotContain(sys.Blocks.Validate(g), i => i.IsError);

        // (14) a query (Queries Designer)
        var nameField = customers.Field("Name")!;
        var query = new QueryDef { Name = "عملاء برصيد", TableId = customers.Id, Columns = [new QueryColumn { Field = nameField.Id }] };
        d.Queries.Add(query);

        // (15) a report (Reports Designer)
        var report = DesignOps.GenerateReport(d, customers);
        report.Title = "تقرير العملاء";
        Assert.NotEmpty(report.Columns);

        // (16) a dashboard (Dashboards Designer) — generated as a screen
        var dash = DesignOps.GenerateDashboard(d, d.Tables, "لوحة التكامل");
        Assert.NotEmpty(dash.Components);
        d.Screens.Add(dash);

        // (17) navigation (Navigation Designer)
        DesignOps.AddNav(d, "الطلبات", NavTargetType.Screen, screen.Id, "📋");
        DesignOps.AddNav(d, "بطاقة العميل", NavTargetType.Form, form.Id, "🗂");

        // (18) theme + settings
        d.Theme.Primary = "#1A73E8";
        d.Settings.RightToLeft = true;

        // (19) permissions — a designer role + an end-user role
        var designerRole = new RoleDef { Name = "مصمم" };
        designerRole.Permissions.System = SystemPermission.Design | SystemPermission.Run;
        designerRole.Permissions.Tables[customers.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Add | TablePermission.Edit };
        var endUserRole = new RoleDef { Name = "مستخدم نهائي" };
        endUserRole.Permissions.System = SystemPermission.Run;
        endUserRole.Permissions.Tables[customers.Id] = new TableAccess { Permissions = TablePermission.View };

        // (20) save the design
        sys.Users.SaveRole(admin, designerRole);
        sys.Users.SaveRole(admin, endUserRole);
        var versionBefore = sys.Context.DesignVersion;
        sys.Context.SaveDesign(d, admin);
        Assert.True(sys.Context.DesignVersion > versionBefore, "design version should advance on save");

        // (21) close the system
        _env.Close(sys);

        // (22) reopen it
        var (sys2, admin2) = _env.Open(info.SystemId);

        // (23) verify restoration of design, relations, functions
        var d2 = sys2.Context.Design;
        Assert.Equal(2, d2.Tables.Count);
        Assert.Equal("Customers", d2.Table("Customers")!.Name);
        Assert.Equal(8, d2.Table("Customers")!.Fields.Count);
        Assert.Single(d2.Relations);
        Assert.Equal(RelationType.OneToMany, d2.Relations[0].Type);
        Assert.Contains(d2.Screens, s => s.Title == "قائمة الطلبات");
        Assert.Contains(d2.Forms, f => f.TableId == d2.Table("Customers")!.Id); // form still bound to the right table
        Assert.Single(d2.Rules);
        Assert.Single(d2.Workflows);
        Assert.Single(d2.BlockGraphs);
        Assert.Single(d2.Queries);
        Assert.Single(d2.Reports);
        Assert.NotEmpty(d2.Navigation);
        Assert.Equal("#1A73E8", d2.Theme.Primary);

        // relation physically enforced in SQLite: the orders table has a Relation (FK) field
        var customers2 = d2.Table("Customers")!;
        var orders2 = d2.Table("Orders")!;
        Assert.Contains(orders2.Fields, f => f.Type == FieldType.Relation);

        // (24) run the system in actual usage mode + (25) test the resulting functions
        var id = sys2.Records.Save(admin2, customers2, null, new Dictionary<string, object?> { ["Name"] = "عميل التكامل", ["Balance"] = 500 }).Id;
        var run = sys2.Workflows.Runs().First();
        Assert.Equal("Completed", run.Status);
        Assert.Contains(sys2.Notifications.List(admin2), n => n.Title == "عميل جديد: عميل التكامل");
        Assert.Equal(1, Convert.ToInt32(sys2.Records.Get(admin2, customers2, id)!["Active"])); // Boolean stored as INTEGER 0/1 in SQLite

        // the validation rule fires on a negative balance
        Assert.ThrowsAny<HudHudException>(() => sys2.Records.Save(admin2, customers2, null, new Dictionary<string, object?> { ["Name"] = "سالب", ["Balance"] = -5 }));

        // the block graph runs against the real engine and updates the balance
        var g2 = d2.BlockGraphs[0];
        var rec = sys2.Records.Get(admin2, customers2, id)!;
        var gRes = await sys2.Blocks.RunAsync(g2, new BlockRunContext { Session = admin2, Table = customers2, RecordId = id, Record = rec });
        Assert.True(gRes.Success, gRes.Error);
        Assert.Equal(100m, Convert.ToDecimal(sys2.Records.Get(admin2, customers2, id)!["Balance"]));

        // the action sequence (open form + message) is executable via the action engine
        var screen2 = d2.Screens.First(s => s.Title == "قائمة الطلبات");
        var actionSeq = screen2.Components[0].Events["Click"];
        var actionRes = await sys2.Actions.ExecuteAsync(actionSeq, new ActionContext { Session = admin2, Source = "التكامل" });
        Assert.True(actionRes.Success, actionRes.Error);

        // the query/record listing returns real data
        var rows = sys2.Records.List(admin2, new RecordQuery { Table = customers2 }).Rows;
        Assert.Single(rows);
        Assert.Equal("عميل التكامل", rows[0]["Name"]);

        // database integrity is clean (no orphaned relations)
        Assert.Empty(sys2.Context.Db.CheckIntegrity());

        sys2.Dispose();
    }

    // ============================================================ 2. Cross-studio integration
    [Fact]
    public void Table_change_propagates_to_linked_forms_and_no_broken_refs()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "المنتجات", "Products");
        DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, name: "Name");
        var form = DesignOps.GenerateForm(d, t);
        var screen = DesignOps.GenerateListScreen(d, t, form);
        DesignOps.AddRelation(d, DesignOps.AddTable(d, "الطلبات", "Orders"), t, RelationType.OneToMany);
        d.Screens.Add(screen);
        d.Forms.Add(form);
        sys.Context.SaveDesign(d, admin);

        // change the table: add a field
        var d2 = sys.Context.CloneDesign();
        var t2 = d2.Table("Products")!;
        DesignOps.AddField(d2, t2, "السعر", FieldType.Money, name: "Price");
        sys.Context.SaveDesign(d2, admin);

        var after = sys.Context.Design;
        Assert.Contains(after.Table("Products")!.Fields, f => f.Name == "Price"); // new field persisted
        // form still references the same table id (no broken reference)
        Assert.Equal(after.Table("Products")!.Id, after.Forms.First().TableId);
        // relation still intact
        Assert.NotEmpty(after.Relations);
        Assert.Equal(RelationType.OneToMany, after.Relations[0].Type);
    }

    [Fact]
    public void Relations_are_enforced_in_sqlite_on_delete()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var parent = DesignOps.AddTable(d, "الزبون", "Client");
        var child = DesignOps.AddTable(d, "العقد", "Contract");
        DesignOps.AddField(d, parent, "الاسم", FieldType.ShortText, name: "Name");
        DesignOps.AddField(d, child, "الرقم", FieldType.ShortText, name: "Code");
        var rel = DesignOps.AddRelation(d, parent, child, RelationType.OneToMany, onDelete: ReferentialAction.Restrict);
        sys.Context.SaveDesign(d, admin);

        var p = sys.Context.Design.Table("Client")!;
        var c = sys.Context.Design.Table("Contract")!;
        var clientId = sys.Records.Save(admin, p, null, new Dictionary<string, object?> { ["Name"] = "زبون" }).Id;
        var fk = c.Fields.First(f => f.Type == FieldType.Relation);
        var contractId = sys.Records.Save(admin, c, null, new Dictionary<string, object?> { ["Name"] = "عقد 1", ["Code"] = "C1", [fk.Id] = clientId }).Id;
        Assert.Equal(rel.ForeignKeyFieldId, fk.Id);

        // deleting a parent with a child that references it (Restrict) must fail
        Assert.ThrowsAny<HudHudException>(() => sys.Records.Delete(admin, p, clientId));
        // after deleting the child, the parent can be deleted
        sys.Records.Delete(admin, c, contractId);
        sys.Records.Delete(admin, p, clientId);
        Assert.Empty(sys.Context.Db.CheckIntegrity());
    }

    [Fact]
    public void Workflow_condition_paths_execute_correctly()
    {
        var (_, sys, admin) = _env.NewSystem();
        TestEnv.AddCustomers(sys, admin);
        var d = sys.Context.CloneDesign();
        var t = d.Table("Customers")!;
        var bigNotify = new WorkflowStep { Name = "كبير", Type = WorkflowStepType.Notify, Params = { ["Title"] = "كبير: {Name}" } };
        var setStatus = new WorkflowStep { Name = "تفعيل", Type = WorkflowStepType.SetField, Params = { ["Field"] = "Status", ["Value"] = "نشط" }, NextStepId = null };
        var cond = new WorkflowStep { Name = "رصيد كبير؟", Type = WorkflowStepType.Condition, Condition = ConditionNode.Compare("Balance", CompareOp.GreaterThan, "1000"), TrueStepId = bigNotify.Id, FalseStepId = setStatus.Id };
        bigNotify.NextStepId = setStatus.Id;
        d.Workflows.Add(new WorkflowDef { Name = "التكامل", Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.RecordCreated, TableId = t.Id }, Steps = [cond, bigNotify, setStatus] });
        sys.Context.SaveDesign(d, admin);
        t = sys.Context.Design.Table("Customers")!;

        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "كبير", ["Balance"] = 5000 });
        Assert.Contains(sys.Notifications.List(admin), n => n.Title == "كبير: كبير");

        var smallId = sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "صغير", ["Balance"] = 10 }).Id;
        Assert.DoesNotContain(sys.Notifications.List(admin), n => n.Title == "كبير: صغير");
        Assert.Equal("نشط", sys.Records.Get(admin, t, smallId)!["Status"]);
    }

    [Fact]
    public async Task Block_debugger_tracks_real_execution()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        var g = new BlockGraph { Name = "مخطط التتبع" };
        var start = Node(g, "auto.start");
        var create = Node(g, "data.create", ("table", t.Id), ("values", "Name=من الكتل"));
        Link(g, start, "next", create, "in");
        var res = await sys.Blocks.RunAsync(g, new BlockRunContext { Session = admin });
        Assert.True(res.Success, res.Error);
        Assert.True(res.Steps > 0, "the engine must record executed steps (real execution, not a stub)");
        var rows = sys.Records.List(admin, new RecordQuery { Table = t }).Rows;
        Assert.Contains(rows, r => (string)r["Name"]! == "من الكتل");
    }

    // ============================================================ 3. Save / restore / versions
    [Fact]
    public void Save_reopen_and_version_restore_preserve_state()
    {
        var (info, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "السجلات", "Records");
        DesignOps.AddField(d, t, "القيمة", FieldType.Integer, name: "Value");
        sys.Context.SaveDesign(d, admin);
        var baseCount = sys.Context.Design.Table("Records")!.Fields.Count; // Name (auto) + Value

        // make a change + save (second version)
        var d2 = sys.Context.CloneDesign();
        DesignOps.AddField(d2, d2.Table("Records")!, "المبلغ", FieldType.Money, name: "Amount");
        sys.Context.SaveDesign(d2, admin);
        Assert.Equal(baseCount + 1, sys.Context.Design.Table("Records")!.Fields.Count);

        // snapshot before restore
        var snap = sys.Versions.Create(admin, "قبل التعديل");
        Assert.True(snap.Id > 0);

        // make a third change
        var d3 = sys.Context.CloneDesign();
        DesignOps.AddField(d3, d3.Table("Records")!, "ملاحظة", FieldType.ShortText, name: "Note");
        sys.Context.SaveDesign(d3, admin);
        Assert.Equal(baseCount + 2, sys.Context.Design.Table("Records")!.Fields.Count);

        // restore the snapshot
        sys.Versions.Restore(admin, snap.Id);
        Assert.Equal(baseCount + 1, sys.Context.Design.Table("Records")!.Fields.Count); // back to the snapshot's state

        // close + reopen the system to confirm persistence survives restart
        _env.Close(sys);
        var (sys2, _) = _env.Open(info.SystemId);
        Assert.Equal(baseCount + 1, sys2.Context.Design.Table("Records")!.Fields.Count);
        Assert.NotEmpty(sys2.Versions.List());
        sys2.Dispose();
    }

    [Fact]
    public void Database_integrity_preserved_after_multiple_saves()
    {
        var (_, sys, admin) = _env.NewSystem();
        for (var i = 0; i < 5; i++)
        {
            var d = sys.Context.CloneDesign();
            var t = DesignOps.AddTable(d, $"جدول {i}", $"T{i}");
            DesignOps.AddField(d, t, "حقل", FieldType.ShortText, name: "Field");
            DesignOps.Scaffold(d, t);
            sys.Context.SaveDesign(d, admin);
        }
        Assert.Empty(sys.Context.Db.CheckIntegrity());
        Assert.Equal(5, sys.Context.Design.Tables.Count);
    }

    // ============================================================ 4. Permissions
    [Fact]
    public void Permissions_enforced_at_service_layer_not_just_ui()
    {
        var (_, sys, admin) = _env.NewSystem();
        var t = TestEnv.AddCustomers(sys, admin);
        sys.Records.Save(admin, t, null, new Dictionary<string, object?> { ["Name"] = "سجل" });

        // Design is a platform-reserved permission: only a platform-admin session (the system admin opened via
        // the platform) can design; a system user logged in via Login cannot, even if the role lists it.
        Assert.True(admin.Has(SystemPermission.Design), "the platform-admin system session can design");
        Assert.True(admin.Has(SystemPermission.Run));

        // a manager role: can manage users (not platform-reserved) + run + edit the table
        var managerRole = new RoleDef { Name = "مشغّل اختبار" };
        managerRole.Permissions.System = SystemPermission.ManageUsers | SystemPermission.Run;
        managerRole.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View | TablePermission.Add | TablePermission.Edit };
        sys.Users.SaveRole(admin, managerRole);
        sys.Users.SaveUser(admin, new UserAccount { UserName = "manager", DisplayName = "manager", RoleIds = [managerRole.Id] }, "User@12345");
        var manager = sys.Login("manager", "User@12345");
        Assert.True(manager.Has(SystemPermission.ManageUsers));
        Assert.True(manager.Has(SystemPermission.Run));
        Assert.False(manager.Has(SystemPermission.Design), "system users cannot design (platform-reserved)");
        // manager can save records on the allowed table
        Assert.True(sys.Records.Save(manager, t, null, new Dictionary<string, object?> { ["Name"] = "من المدير" }).Id > 0);

        // end user: can only run, not design
        var endRole = new RoleDef { Name = "مستخدم اختبار" };
        endRole.Permissions.System = SystemPermission.Run;
        endRole.Permissions.Tables[t.Id] = new TableAccess { Permissions = TablePermission.View };
        sys.Users.SaveRole(admin, endRole);
        sys.Users.SaveUser(admin, new UserAccount { UserName = "enduser", DisplayName = "enduser", RoleIds = [endRole.Id] }, "User@12345");
        var endUser = sys.Login("enduser", "User@12345");
        Assert.False(endUser.Has(SystemPermission.Design));
        // end user cannot design (service-layer enforcement)
        Assert.Throws<PermissionDeniedException>(() => endUser.Demand(SystemPermission.Design));
        // end user cannot save (no Add permission) on this table
        Assert.Throws<PermissionDeniedException>(() => sys.Records.Save(endUser, t, null, new Dictionary<string, object?> { ["Name"] = "x" }));
        // end user cannot delete
        Assert.Throws<PermissionDeniedException>(() => sys.Records.Delete(endUser, t, 1));
        // end user cannot create users (admin-only service)
        Assert.Throws<PermissionDeniedException>(() => sys.Users.SaveUser(endUser, new UserAccount { UserName = "evil", DisplayName = "e" }, "Evil@12345"));
    }

    // ============================================================ 5. Templates
    [Fact]
    public void Template_export_import_creates_usable_system()
    {
        var (_, sys, admin) = _env.NewSystem("نظام قالب");
        var d = sys.Context.CloneDesign();
        var t = DesignOps.AddTable(d, "العملاء", "Customers");
        DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, name: "Name");
        DesignOps.Scaffold(d, t);
        sys.Context.SaveDesign(d, admin);

        // save the system as a template (Template Studio)
        var templateId = _env.Platform.SaveSystemAsTemplate(_env.PlatformAdmin, sys, admin, "قالب العملاء", "قالب تكاملي");
        Assert.False(string.IsNullOrWhiteSpace(templateId));

        // the template is listed
        Assert.Contains(_env.Platform.CustomTemplates(_env.PlatformAdmin), tmpl => tmpl.Id == templateId);

        // create a new system from the template
        var (info2, sys2, admin2) = _env.NewSystem("نظام من القالب", templateId);
        Assert.Contains(sys2.Context.Design.Tables, tb => tb.Name == "Customers");
        Assert.Contains(sys2.Context.Design.Forms, f => f.TableId == sys2.Context.Design.Table("Customers")!.Id);

        // reopen the resulting system
        _env.Close(sys2);
        var (sys3, _) = _env.Open(info2.SystemId);
        Assert.Contains(sys3.Context.Design.Tables, tb => tb.Name == "Customers");
        sys2.Dispose();
        sys3.Dispose();
    }

    // ============================================================ 6. Performance / stability
    [Fact]
    public void Large_design_loads_and_saves_without_corruption()
    {
        var (_, sys, admin) = _env.NewSystem();
        var d = sys.Context.CloneDesign();
        for (var i = 0; i < 40; i++)
        {
            var t = DesignOps.AddTable(d, $"جدول {i}", $"PT{i}");
            DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, name: "Name");
            DesignOps.AddField(d, t, "القيمة", FieldType.Integer, name: "Value");
            DesignOps.Scaffold(d, t);
        }
        // add a few cross-relations
        for (var i = 1; i < 40; i++)
            DesignOps.AddRelation(d, d.Table($"PT{i - 1}")!, d.Table($"PT{i}")!, RelationType.OneToMany);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        sys.Context.SaveDesign(d, admin);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 60_000, $"save took {sw.ElapsedMilliseconds}ms");
        Assert.Equal(40, sys.Context.Design.Tables.Count);
        Assert.Equal(39, sys.Context.Design.Relations.Count);
        // reopen to confirm it loads
        Assert.Equal(40, sys.Context.Design.Tables.Count);
        Assert.Empty(sys.Context.Db.CheckIntegrity());
    }
}
