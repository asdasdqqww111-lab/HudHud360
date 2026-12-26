using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Design;
using HudHud360.Engines.Operations;
using HudHud360.Office.Presentations;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Tests;

public class ComplexOperationsEngineTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private ComplexOperationsEngine Engine => _sys.Operations;
    public ComplexOperationsEngineTests() => (_, _sys, _admin) = _env.NewSystem();
    public void Dispose() => _env.Dispose();

    private static ComplexOperation Flow(params OperationNode[] nodes)
    {
        var op = new ComplexOperation { Status = OperationStatus.Published, Nodes = [new() { Kind = K.Start }, .. nodes] };
        for (int i = 0; i < op.Nodes.Count - 1; i++)
            if (op.Nodes[i].Next == "" && op.Nodes[i].Kind is not (K.End or K.Return or K.Break or K.Continue or K.Stop or K.Switch)) op.Nodes[i].Next = op.Nodes[i + 1].Id;
        return op;
    }
    private static OperationVariable Var(string name, T type = T.Decimal, S scope = S.Input, string expr = "") =>
        new() { Name = name, Type = type, Scope = scope, Default = expr };
    private void Save(params ComplexOperation[] operations)
    {
        var d = _sys.Context.CloneDesign();
        d.ComplexOperations.AddRange(operations);
        _sys.Context.SaveDesign(d, _admin);
    }
    private static OperationNode Return(string expression) => new() { Kind = K.Return, Expression = expression };
    private static Dictionary<string, object?> Args(string json) => ComplexOperationsEngine.ParseInputs(json);
    private static UserSession User(Action<PermissionSet>? configure = null)
    {
        var role = new RoleDef { Name = "Staff", Permissions = new PermissionSet { System = SystemPermission.Run } };
        configure?.Invoke(role.Permissions);
        return new(new UserAccount { UserName = "staff" }, [role]);
    }

    [Fact]
    public async Task Published_only_id_role_action_and_reopen()
    {
        var draft = Flow(Return("0")); draft.Status = OperationStatus.Draft;
        var op = Flow(Return("[Amount] * 1.25")); op.AllowedRoles = "Staff"; op.Variables = [Var("Amount")];
        Save(draft, op);
        var user = User();
        var args = Args("{\"Amount\":2.4}");
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(user, draft.OperationId));
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(user, op.Name));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.PreviewAsync(user, op, args));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(User(p => p.Actions[UserSession.ActionKeys.Operation(op.OperationId)] = false), op.OperationId, args));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(_admin, op.OperationId, args));
        var system = _sys.Context.Info.SystemId;
        _env.Close(_sys);
        var (reopened, _) = _env.Open(system);
        var result = await reopened.Operations.RunAsync(user, op.OperationId, args);
        Assert.Equal(3m, result.Outputs["Result"]);
        Assert.All(result.Trace, frame => Assert.Empty(frame.Variables));
    }

    [Fact]
    public async Task Types_and_nested_json_roundtrip_without_unsafe_coercion()
    {
        var op = Flow(Return("[obj]"));
        op.Variables = [Var("obj", T.Dictionary), Var("qty", T.Integer), Var("flag", T.Boolean), Var("due", T.Date),
            Var("span", T.TimeSpan), Var("id", T.Guid), new() { Name = "state", Type = T.Enum, Choices = "Open|Closed" },
            new() { Name = "note", Type = T.String, Nullable = true }];
        var args = Args("""{"obj":{"Rows":[1.25,true,null]},"qty":1,"flag":false,"due":"2025-02-28","span":"03:05:06","id":"01234567-89ab-cdef-0123-456789abcdef","state":"Open"}""");
        var result = await Engine.PreviewAsync(_admin, op, args);
        var vars = result.Trace[0].Variables;
        Assert.Equal(1L, vars["qty"]); Assert.IsType<Guid>(vars["id"]); Assert.Null(vars["note"]);
        Assert.Equal(new DateTime(2025, 2, 28), vars["due"]); Assert.Equal(new TimeSpan(3, 5, 6), vars["span"]);
        var nested = Assert.IsType<Dictionary<string, object?>>(result.Outputs["Result"]);
        Assert.Equal(new object?[] { 1.25m, true, null }, Assert.IsType<List<object?>>(nested["Rows"]));
        foreach (var (key, invalid) in new Dictionary<string, object?> { ["qty"] = 1.2m, ["flag"] = "false", ["due"] = "2025-02-29", ["id"] = "bad", ["state"] = "Other", ["obj"] = new object() })
            await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, op, new Dictionary<string, object?>(args) { [key] = invalid }));
        Assert.Throws<HudHudException>(() => Args("[]"));
        Assert.Throws<HudHudException>(() => Args("{\"Quantity\":5,\"quantity\":7}"));
    }

    [Fact]
    public async Task Parallel_snapshot_shared_child_and_group_scope()
    {
        var child = Flow(new() { Kind = K.Set, Target = "shared", Expression = "[shared]+1" }, Return("[x] * 3"));
        child.Variables = [Var("x"), Var("shared", scope: S.Shared)]; Save(child);
        var op = Flow(new() { Kind = K.Parallel, Bindings = new() { ["x"] = "[x] + 1", ["y"] = "[x] + 2" } },
            new() { Kind = K.Call, Reference = child.OperationId, Bindings = new() { ["x"] = "[x]" }, Target = "child" },
            new() { Kind = K.Set, Group = "A", Target = "answer", Expression = "[y]+[child.Result]+[shared]+[inside]" }, new() { Kind = K.End });
        op.Variables = [Var("x"), Var("answer", scope: S.Output), Var("shared", scope: S.Shared, expr: "10"),
            new() { Name = "inside", Scope = S.Group, Group = "A", Default = "2" }];
        var result = await Engine.PreviewAsync(_admin, op, Args("{\"x\":1}"));
        Assert.Equal(22m, result.Outputs["answer"]); Assert.Single(result.Outputs);
        Assert.DoesNotContain("inside", result.Trace[^1].Variables.Keys);
        op.Nodes[3].Group = "B"; Assert.Throws<HudHudException>(() => Engine.Validate(op));
    }

    [Fact]
    public async Task Nested_repeat_foreach_continue_break_if_switch_while_do_while()
    {
        var op = Flow(new() { Id = "outer", Kind = K.Repeat, Expression = "2", Target = "n", Alternate = "do" },
            new() { Id = "inner", Kind = K.ForEach, Expression = "[items]", Alternate = "outer" },
            new() { Kind = K.Switch, Expression = "[Item]", Cases = new() { ["1"] = "continue", ["4"] = "break" }, Alternate = "add" },
            new() { Id = "continue", Kind = K.Continue }, new() { Id = "break", Kind = K.Break },
            new() { Id = "add", Kind = K.Set, Target = "sum", Expression = "[sum]+[Item]", Next = "inner" },
            new() { Id = "do", Kind = K.DoWhile, Expression = "false", Alternate = "while" },
            new() { Kind = K.Set, Target = "sum", Expression = "[sum]+1", Next = "do" },
            new() { Id = "while", Kind = K.While, Expression = "[sum]<13", Alternate = "if" },
            new() { Kind = K.Set, Target = "sum", Expression = "[sum]+1", Next = "while" },
            new() { Id = "if", Kind = K.If, Expression = "[sum]=13", Alternate = "stop" }, Return("[sum]"), new() { Id = "stop", Kind = K.Stop });
        op.Variables = [Var("items", T.List), Var("sum", scope: S.Local, expr: "0")];
        var result = await Engine.PreviewAsync(_admin, op, Args("{\"items\":[1,2,3,4,5]}"));
        Assert.Equal(13m, result.Outputs["Result"]);
        Assert.Equal(2, result.Trace.Count(f => f.NodeId == "break"));
        Assert.Equal(4, result.Trace.Count(f => f.NodeId == "add"));
        Assert.DoesNotContain(result.Trace, f => f.NodeId == "stop");
    }

    [Fact]
    public async Task Dataset_pipeline_filters_orders_maps_groups_and_merges()
    {
        var op = Flow(new() { Kind = K.Filter, Reference = "Rows", Target = "High", Expression = "[Item.Price] > 1" },
            new() { Kind = K.Sort, Reference = "High", Target = "Sorted", Expression = "[Item.Price]" },
            new() { Kind = K.Map, Reference = "Sorted", Target = "Mapped", Bindings = new() { ["Total"] = "[Item.Price]*2", ["Position"] = "[Index]" } },
            new() { Kind = K.Merge, Reference = "Mapped", Target = "Twice", Expression = "[Mapped]" },
            new() { Kind = K.Group, Reference = "Twice", Target = "Groups", Expression = "[Item.Total]" }, Return("[Groups]"));
        op.Variables = [Var("Rows", T.DataTable)];
        var args = Args("""{"Rows":[{"Price":5},{"Price":1},{"Price":2}]}""");
        var result = await Engine.PreviewAsync(_admin, op, args);
        var groups = Assert.IsType<List<object?>>(result.Outputs["Result"]);
        Assert.Equal(2, groups.Count);
        var g = Assert.IsType<Dictionary<string, object?>>(groups[0]);
        Assert.Equal(4m, g["Key"]); Assert.Equal(2, g["Count"]);
        op.MaxRows = 3;
        await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, op, args));
    }

    [Fact]
    public async Task Debugger_pauses_without_mutating_execution_and_cancels_uncooperative_pause()
    {
        var op = Flow(Return("SUM([Items])"));
        op.Variables = [Var("Items", T.List), Var("Password", T.String)];
        var args = Args("""{"Items":[1,2],"Password":"sensitive-value"}""");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Engine.PreviewAsync(_admin, op, args, (frame, _) =>
        {
            Assert.Equal("••••••", frame.Variables["Password"]);
            Assert.IsType<List<object?>>(frame.Variables["Items"]).Clear();
            ready.TrySetResult(); return resume.Task;
        });
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.False(task.IsCompleted);
        resume.SetResult();
        var result = await task;
        Assert.Equal(3m, result.Outputs["Result"]); Assert.Equal(2, result.Trace.Count);
        Assert.All(result.Trace, f => Assert.True(f.DurationMs >= 0));
        using var cts = new CancellationTokenSource();
        var cancel = Engine.PreviewAsync(_admin, op, args, (_, _) => Task.Delay(10000), cts.Token);
        cts.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancel.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(_sys.Audit.Query(new() { Text = "sensitive-value" }, _admin));
    }

    [Fact]
    public async Task Errors_timeout_recovery_and_execution_limits()
    {
        var op = Flow(new() { Kind = K.Wait, Expression = "5000", TimeoutMs = 10, Retries = 1, Optional = true },
            new() { Kind = K.Validate, Expression = "false", OnError = "recover" }, Return("1"), new() { Id = "recover", Kind = K.Return, Expression = "2" });
        Assert.Equal(2m, (await Engine.PreviewAsync(_admin, op)).Outputs["Result"]);
        op.TimeoutMs = 5; await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, op));
        var loop = Flow(new() { Id = "again", Kind = K.While, Expression = "true", Alternate = "done" },
            new() { Kind = K.Comment, Next = "again" }, new() { Id = "done", Kind = K.End });
        loop.MaxSteps = 10;
        Assert.Equal(ErrorCategory.Security, (await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, loop))).Category);
    }

    [Fact]
    public void Invalid_designs_rejected_before_running()
    {
        var recursive = Flow(new() { Kind = K.Call, Target = "x" }, Return("1")); recursive.Nodes[1].Reference = recursive.OperationId;
        var foreign = Flow(Return("1")); foreign.SystemId = "another-system";
        foreach (var op in new[] { recursive, foreign, Flow(Return("[Unknown]")), Flow(Return("EXEC('DROP TABLE')")),
            Flow(new() { Kind = K.Begin }, Return("0")), Flow(new() { Kind = K.Break }, Return("0")),
            Flow(new() { Kind = K.Set, Expression = "1", Target = "x", Next = "missing" }, Return("1")), Flow(Return("1"), Return("2")) })
            Assert.Throws<HudHudException>(() => Engine.Validate(op));
    }

    [Fact]
    public async Task Multi_table_preview_failure_commit_and_idempotency_replay_have_no_partial_effects()
    {
        var customers = TestEnv.AddCustomers(_sys, _admin);
        var d = _sys.Context.CloneDesign(); var second = DesignOps.AddTable(d, "التفاصيل", "Details"); _sys.Context.SaveDesign(d, _admin);
        var op = Flow(new() { Kind = K.Create, Reference = customers.Id, Target = "Created", Bindings = new() { ["Name"] = "'first'" } },
            new() { Kind = K.Create, Reference = second.Id, Bindings = new() { ["Name"] = "[Detail]" } },
            new() { Kind = K.Read, Reference = customers.Id, Target = "Row", Expression = "[Created]" }, Return("[Row.Name]"));
        op.Variables = [Var("Detail", T.String), Var("Key", T.String)]; op.IdempotencyKey = "[Key]";
        Save(op);
        var changes = 0; _sys.Records.RecordChanged += _ => changes++;
        var args = Args("""{"Detail":"second","Key":"request-test-0001"}""");
        var preview = await Engine.PreviewAsync(_admin, op, args);
        Assert.Equal("first", preview.Outputs["Result"]); Assert.Equal(0, changes);
        Assert.Equal(0, _sys.Records.Count(_admin, customers)); Assert.Equal(0, _sys.Records.Count(_admin, second));
        args["Detail"] = "";
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(_admin, op.OperationId, args));
        Assert.Equal(0, changes); Assert.Equal(0, _sys.Records.Count(_admin, customers));
        args["Detail"] = "second";
        Assert.Equal("first", (await Engine.RunAsync(_admin, op.OperationId, args)).Outputs["Result"]);
        Assert.Equal(ErrorCategory.Conflict, (await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(_admin, op.OperationId, args))).Category);
        Assert.Equal(2, changes); Assert.Equal(1, _sys.Records.Count(_admin, customers)); Assert.Equal(1, _sys.Records.Count(_admin, second));
        Assert.Empty(_sys.Audit.Query(new() { Text = "request-test-0001" }, _admin));
        Assert.NotEmpty(_sys.Notifications.List(_admin));
        op.Nodes[1].Retries = 1; Assert.Throws<HudHudException>(() => Engine.Validate(op));
    }

    [Fact]
    public async Task Savepoints_undo_only_inner_changes_and_delete_checks_record_and_field_rights()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        var id = _sys.Records.Save(_admin, table, null, new Dictionary<string, object?> { ["Name"] = "old" }).Id;
        var op = Flow(new() { Kind = K.Begin },
            new() { Kind = K.Update, Reference = table.Id, Expression = "[id]", Bindings = new() { ["Name"] = "'new'" } },
            new() { Kind = K.Begin }, new() { Kind = K.Delete, Reference = table.Id, Expression = "[id]" },
            new() { Kind = K.Rollback }, new() { Kind = K.Commit }, new() { Kind = K.End });
        op.Variables = [Var("id", T.Integer)]; op.IdempotencyKey = "[id]";
        Save(op); var args = new Dictionary<string, object?> { ["id"] = id };
        var own = User(p => p.Tables[table.Id] = new() { Permissions = TablePermission.All, Scope = RecordScope.Own });
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(own, op.OperationId, args));
        var limited = User(p => p.Tables[table.Id] = new() { Permissions = TablePermission.All, Fields = { [table.Field("Name")!.Id] = FieldAccess.Hidden } });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(limited, op.OperationId, args));
        Assert.Equal("old", _sys.Records.Get(_admin, table, id)!["Name"]);
        await Engine.RunAsync(_admin, op.OperationId, args);
        Assert.Equal("new", _sys.Records.Get(_admin, table, id)!["Name"]);
    }

    [Fact]
    public async Task Read_binds_declared_fields_and_omits_hidden_and_secret_values()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        var id = _sys.Records.Save(_admin, table, null, new Dictionary<string, object?>
            { ["Name"] = "visible", ["Balance"] = 7.25m, ["Pin"] = "unavailable" }).Id;
        var op = Flow(new() { Kind = K.Read, Reference = table.Id, Expression = "[id]", Target = "row" }, Return("[Balance]"));
        op.Variables = [Var("id", T.Integer), Var("Balance", scope: S.Field)];
        var args = new Dictionary<string, object?> { ["id"] = id };
        var result = await Engine.PreviewAsync(_admin, op, args);
        Assert.Equal(7.25m, result.Outputs["Result"]);
        Assert.DoesNotContain("Pin", Assert.IsType<Dictionary<string, object?>>(result.Trace[^1].Variables["row"]).Keys);
        Save(op);
        var user = User(p => p.Tables[table.Id] = new() { Permissions = TablePermission.View, Fields = { [table.Field("Balance")!.Id] = FieldAccess.Hidden } });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(user, op.OperationId, args));
    }

    [Fact]
    public async Task Nested_writes_share_parent_transaction_even_when_cancelled_after_save()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        var child = Flow(new() { Kind = K.Create, Reference = table.Id, Target = "id", Bindings = new() { ["Name"] = "'from-child'" } }, Return("[id]"));
        child.IdempotencyKey = "'single-request'";
        var parent = Flow(new() { Kind = K.Call, Reference = child.OperationId, Target = "out" },
            new() { Kind = K.Validate, Expression = "[allow]" }, Return("[out.Result]"));
        parent.Variables = [Var("allow", T.Boolean)];
        Save(child, parent);
        var args = new Dictionary<string, object?> { ["allow"] = false };
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(_admin, parent.OperationId, args));
        Assert.Equal(0, _sys.Records.Count(_admin, table));
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.PreviewAsync(_admin, parent, args, (frame, token) =>
        {
            if (frame.NodeId == parent.Nodes[2].Id) cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token));
        Assert.Equal(0, _sys.Records.Count(_admin, table));
        args["allow"] = true;
        var result = await Engine.RunAsync(_admin, parent.OperationId, args);
        Assert.True(Assert.IsType<long>(result.Outputs["Result"]) > 0);
        Assert.Equal(1, _sys.Records.Count(_admin, table));
    }

    [Fact]
    public async Task Concurrent_duplicate_rejected_while_preview_is_paused_after_writing()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        var op = Flow(new() { Kind = K.Create, Reference = table.Id, Bindings = new() { ["Name"] = "'test'" } }, new() { Kind = K.End });
        op.IdempotencyKey = "'unique'"; Save(op);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preview = Engine.PreviewAsync(_admin, op, before: (frame, _) =>
        {
            if (frame.NodeId != op.Nodes[2].Id) return Task.CompletedTask;
            paused.SetResult(); return resume.Task;
        });
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var other = Task.Run(() => Engine.RunAsync(_admin, op.OperationId));
            var ex = await Assert.ThrowsAsync<HudHudException>(() => other.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(ErrorCategory.Conflict, ex.Category);
        }
        finally { resume.SetResult(); await preview; }
        Assert.Equal(0, _sys.Records.Count(_admin, table));
    }

    [Fact]
    public async Task Saved_query_and_rules_use_real_system_services()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        _sys.Records.Save(_admin, table, null, new Dictionary<string, object?> { ["Name"] = "Customer", ["Balance"] = 42m });
        var design = _sys.Context.CloneDesign();
        var query = new QueryDef { TableId = table.Id, Columns = [new() { Field = "Balance" }] };
        design.Queries.Add(query);
        design.Rules.Add(new() { TableId = table.Id, Branches = [new() { Effects = [new() { Type = RuleEffectType.SetValue, Target = "Balance", Value = "=[Balance]+3" }] }] });
        _sys.Context.SaveDesign(design, _admin);
        var op = Flow(new() { Kind = K.Query, Reference = query.Id, Target = "Rows" },
            new() { Kind = K.Rules, Reference = table.Id, Bindings = new() { ["Balance"] = "SUM([Rows.Balance])" }, Target = "checked" }, Return("[checked.Balance]"));
        Save(op);
        Assert.Equal(45m, (await Engine.RunAsync(_admin, op.OperationId)).Outputs["Result"]);
        var limited = User(p => p.Tables[table.Id] = new() { Permissions = TablePermission.View, Fields = { [table.Field("Balance")!.Id] = FieldAccess.Hidden } });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(limited, op.OperationId));
    }

    [Fact]
    public async Task Office_nodes_produce_real_files_and_preview_writes_nothing()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        _sys.Records.Save(_admin, table, null, new Dictionary<string, object?> { ["Name"] = "Customer", ["Balance"] = 42m });
        var op = Flow(
            new() { Kind = K.ExportExcel, Reference = table.Id, Target = "xlsx" },
            new() { Kind = K.CreateWord, Target = "docx", Bindings = new() { ["Title"] = "\"تقرير العملاء\"", ["Body"] = "[BodyText]" } },
            new() { Kind = K.CreatePresentation, Target = "pptx", Bindings = new() { ["Title"] = "\"عرض العملاء\"", ["الملخص"] = "\"سطر واحد\"" } },
            Return("\"done\""));
        op.AllowedRoles = "Staff";
        op.Variables = [Var("BodyText", T.String), Var("customer", T.String),
            new() { Name = "xlsx", Type = T.String, Scope = S.Output },
            new() { Name = "docx", Type = T.String, Scope = S.Output },
            new() { Name = "pptx", Type = T.String, Scope = S.Output }];
        Save(op);
        var user = User(p =>
        {
            p.Actions[UserSession.ActionKeys.Operation(op.OperationId)] = true;
            p.Actions[UserSession.ActionKeys.OfficeView] = true;
            p.Tables[table.Id] = new() { Permissions = TablePermission.View | TablePermission.Export };
        });
        var args = new Dictionary<string, object?> { ["BodyText"] = "# العملاء\nالعميل: {customer}", ["customer"] = "سالم" };

        var folder = _sys.Context.Paths.Exports;
        var before = Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
        var preview = await Engine.PreviewAsync(_admin, op, args);
        Assert.Equal(folder, Path.GetDirectoryName(Assert.IsType<string>(preview.Outputs["xlsx"])));
        Assert.Equal(before, Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0);

        var result = await Engine.RunAsync(user, op.OperationId, args);
        var xlsx = Assert.IsType<string>(result.Outputs["xlsx"]);
        var docx = Assert.IsType<string>(result.Outputs["docx"]);
        var pptx = Assert.IsType<string>(result.Outputs["pptx"]);
        Assert.EndsWith(".xlsx", xlsx); Assert.EndsWith(".docx", docx); Assert.EndsWith(".pptx", pptx);
        Assert.True(File.Exists(xlsx)); Assert.True(File.Exists(docx)); Assert.True(File.Exists(pptx));
        var slides = PowerPointService.Read(pptx);
        Assert.Equal("عرض العملاء", slides[0].Title);
        Assert.Equal("الملخص", slides[1].Title);
        Assert.Contains("سطر واحد", slides[1].Bullets);
    }

    [Fact]
    public async Task Office_nodes_require_export_and_office_permissions()
    {
        var table = TestEnv.AddCustomers(_sys, _admin);
        var opExcel = Flow(new() { Kind = K.ExportExcel, Reference = table.Id, Target = "xlsx" }, Return("\"done\""));
        opExcel.AllowedRoles = "Staff";
        var opWord = Flow(new() { Kind = K.CreateWord, Target = "docx", Bindings = new() { ["Body"] = "\"نص\"" } }, Return("\"done\""));
        opWord.AllowedRoles = "Staff";
        Save(opExcel, opWord);
        var noExport = User(p =>
        {
            p.Actions[UserSession.ActionKeys.Operation(opExcel.OperationId)] = true;
            p.Tables[table.Id] = new() { Permissions = TablePermission.View };
        });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(noExport, opExcel.OperationId));
        var noOffice = User(p =>
        {
            p.Actions[UserSession.ActionKeys.Operation(opWord.OperationId)] = true;
            p.Actions[UserSession.ActionKeys.OfficeView] = false; // action keys are a deny-list: absent means allowed
        });
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(noOffice, opWord.OperationId));
    }

    [Fact]
    public async Task Office_node_failure_writes_no_partial_file()
    {
        var badWord = Flow(new() { Kind = K.CreateWord, Target = "docx", Bindings = new() { ["Body"] = "\"{missing_placeholder}\"" } }, Return("\"done\""));
        badWord.AllowedRoles = "Staff";
        var titleOnly = Flow(new() { Kind = K.CreatePresentation, Target = "pptx", Bindings = new() { ["Title"] = "\"عرض فارغ\"" } }, Return("\"done\""));
        titleOnly.AllowedRoles = "Staff";
        Save(badWord, titleOnly);

        UserSession Grants(ComplexOperation op) => User(p =>
        {
            p.Actions[UserSession.ActionKeys.Operation(op.OperationId)] = true;
            p.Actions[UserSession.ActionKeys.OfficeView] = true;
        });

        var folder = _sys.Context.Paths.Exports;
        Directory.CreateDirectory(folder);
        var docxBefore = Directory.GetFiles(folder, "*.docx").Length;
        var pptxBefore = Directory.GetFiles(folder, "*.pptx").Length;

        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(Grants(badWord), badWord.OperationId));
        Assert.Equal(docxBefore, Directory.GetFiles(folder, "*.docx").Length);

        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(Grants(titleOnly), titleOnly.OperationId));
        Assert.Equal(pptxBefore, Directory.GetFiles(folder, "*.pptx").Length);
    }

    [Fact]
    public async Task ExportExcel_with_unknown_table_fails_validation_before_writing()
    {
        var op = Flow(new() { Kind = K.ExportExcel, Reference = "no_such_table_xyz", Target = "xlsx" }, Return("\"done\""));
        await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, op, new Dictionary<string, object?>()));
    }
}
