using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Operations;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Tests;

public sealed class OperationParallelTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private ComplexOperationsEngine Engine => _sys.Operations;
    public OperationParallelTests() => (_, _sys, _admin) = _env.NewSystem();
    public void Dispose() => _env.Dispose();

    private void Save(params ComplexOperation[] operations)
    {
        var design = _sys.Context.CloneDesign();
        design.ComplexOperations.AddRange(operations);
        _sys.Context.SaveDesign(design, _admin);
    }

    private static ComplexOperation Flow(params OperationNode[] body)
    {
        var op = new ComplexOperation { Status = OperationStatus.Published, Nodes = [new() { Kind = K.Start }, .. body] };
        for (var i = 0; i < op.Nodes.Count - 1; i++) op.Nodes[i].Next = op.Nodes[i + 1].Id;
        return op;
    }

    private static OperationNode Return(string expr) => new() { Kind = K.Return, Expression = expr };
    private static OperationNode Parallel(ComplexOperation a, ComplexOperation b, string awaitBranch = "") => new()
    {
        Kind = K.Parallel, ParallelOperations = { ["Left"] = a.OperationId, ["Right"] = b.OperationId }, AwaitBranch = awaitBranch
    };

    [Fact]
    public async Task Published_wait_all_maps_inputs_fields_and_defaults_and_exposes_named_outputs()
    {
        var left = Flow(new() { Kind = K.Set, Target = "Fee", Expression = "[qty] * [Rate]" }, Return("[qty]"));
        left.Variables = [new() { Name = "qty", Type = T.Integer }, new() { Name = "Rate", Default = "1.5" }, new() { Name = "Fee", Scope = S.Output }];
        var right = Flow(Return("[Qty] * [Price]"));
        right.Variables = [new() { Name = "Qty" }, new() { Name = "Price", Scope = S.Field }];
        var parent = Flow(new() { Kind = K.Set, Target = "price", Expression = "10" }, Parallel(left, right), Return("[Left.Fee] + [right.Result]"));
        parent.Variables = [new() { Name = "QTY" }, new() { Name = "Left", Type = T.Dictionary, Scope = S.Output }];
        Save(left, right, parent);
        var args = new Dictionary<string, object?> { ["qty"] = 4m };
        var result = await Engine.RunAsync(_admin, parent.OperationId, args);
        Assert.Equal(46m, result.Outputs["Result"]);
        var output = Assert.IsType<Dictionary<string, object?>>(result.Outputs["Left"]);
        Assert.Equal(4L, output["Result"]);
        Assert.Equal(6m, output["Fee"]);
        Assert.Equal(parent.Nodes.Count + left.Nodes.Count + right.Nodes.Count, result.Trace.Count);
        Assert.All(result.Trace, f => Assert.Empty(f.Variables));
        args["qty"] = 4.1m;
        await Assert.ThrowsAsync<HudHudException>(() => Engine.RunAsync(_admin, parent.OperationId, args));
    }

    [Fact]
    public async Task Repeated_child_isolated_from_sibling_caller_shared_state_transaction_and_debugger()
    {
        var child = Flow(new() { Kind = K.Set, Target = "Count", Expression = "[Count]+1" },
            new() { Kind = K.Set, Target = "Number", Expression = "[Count]" }, Return("[Items]"));
        child.Variables = [new() { Name = "Items", Type = T.List }, new() { Name = "Count", Scope = S.Shared, Default = "3" },
            new() { Name = "Number", Scope = S.Output }];
        child.IdempotencyKey = "NULL"; // would fail if the caller's live transaction reached a worker
        Save(child);
        var parent = Flow(new() { Kind = K.Begin }, Parallel(child, child), new() { Kind = K.Commit }, Return("[Count]"));
        parent.Variables = [new() { Name = "Items", Type = T.List }, new() { Name = "Count", Scope = S.Shared, Default = "90" },
            new() { Name = "Left", Scope = S.Output, Type = T.Dictionary }, new() { Name = "Right", Scope = S.Output, Type = T.Dictionary }];
        var args = ComplexOperationsEngine.ParseInputs("""{"Items":[5,7]}""");
        var seen = new List<string>();
        var result = await Engine.PreviewAsync(_admin, parent, args, (frame, _) => { seen.Add(frame.NodeId); return Task.CompletedTask; });
        Assert.Equal(parent.Nodes.Select(n => n.Id), seen);
        Assert.Equal(90m, result.Outputs["Result"]);
        List<object?> Items(string branch)
        {
            var output = Assert.IsType<Dictionary<string, object?>>(result.Outputs[branch]);
            Assert.Equal(4m, output["Number"]);
            return Assert.IsType<List<object?>>(output["Result"]);
        }
        Items("Left").Clear();
        Assert.Equal(2, Items("Right").Count);
        Assert.Equal(2, Assert.IsType<List<object?>>(args["Items"]).Count);
    }

    [Fact]
    public async Task Selected_failure_propagates_other_fault_is_observed_and_wait_all_publishes_atomically()
    {
        var good = Flow(Return("5"));
        var bad = Flow(new() { Kind = K.Validate, Expression = "false" }, Return("7"));
        Save(good, bad);
        var join = Parallel(good, bad, "left");
        var parent = Flow(join, Return("[Left.Result]"));
        var result = await Engine.PreviewAsync(_admin, parent);
        Assert.Equal(5m, result.Outputs["Result"]);
        Assert.DoesNotContain("Right", result.Trace[^1].Variables.Keys);
        parent.Nodes[^1].Expression = "1";
        join.AwaitBranch = "Right";
        await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, parent));
        join.AwaitBranch = "";
        await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, parent));
        join.Optional = true;
        var after = (await Engine.PreviewAsync(_admin, parent)).Trace[^1].Variables;
        Assert.Contains("Error", after.Keys);
        Assert.DoesNotContain("Left", after.Keys);
        Assert.DoesNotContain("Right", after.Keys);
    }

    [Fact]
    public async Task Selected_join_cancels_busy_peer_and_wait_all_honors_node_and_caller_cancellation()
    {
        var busy = Flow(new() { Kind = K.If, Expression = "SUM([Items]) > 0" }, Return("0"));
        busy.Nodes[1].Alternate = busy.Nodes[2].Id;
        busy.Nodes[1].Next = busy.Nodes[1].Id;
        busy.Variables = [new() { Name = "Items", Type = T.List }];
        busy.MaxSteps = 100_000; // engine cap (1-100000, enforced at compile); the margin comes from the burn rate below, not the budget
        busy.MaxRows = 10_000; // engine cap for rows (1-10000)
        var good = Flow(Return("9"));
        Save(busy, good);
        var join = Parallel(busy, good, "Right");
        var parent = Flow(join, Return("[Right.Result]"));
        parent.MaxSteps = 100_000; // aggregate ceiling for the parallel branches (see busy.MaxSteps note)
        parent.MaxRows = 10_000;
        parent.Variables = [new() { Name = "Items", Type = T.List }];
        var args = new Dictionary<string, object?> { ["Items"] = Enumerable.Repeat(1m, 10_000).ToList() }; // max row budget: each busy-loop iteration sums 10k values, so the 100k shared step budget lasts tens of seconds while cancellation normally lands in <1s even on a loaded runner
        var result = await Engine.PreviewAsync(_admin, parent, args).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(9m, result.Outputs["Result"]);
        Assert.DoesNotContain("Left", result.Trace[^1].Variables.Keys);
        join.AwaitBranch = "";
        join.TimeoutMs = 20;
        join.Optional = true;
        parent.Nodes[^1].Expression = "0";
        result = await Engine.PreviewAsync(_admin, parent, args).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("Error", result.Trace[^1].Variables.Keys);
        Assert.DoesNotContain("Right", result.Trace[^1].Variables.Keys);
        join.TimeoutMs = 0;
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine.PreviewAsync(_admin, parent, args, (f, _) =>
        {
            if (f.NodeId == join.Id) stop.CancelAfter(20);
            return Task.CompletedTask;
        }, stop.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task All_children_require_action_and_role_even_when_not_awaited()
    {
        var good = Flow(Return("1"));
        var restricted = Flow(Return("2")); restricted.AllowedRoles = "Staff";
        var parent = Flow(Parallel(good, restricted, "Left"), Return("[Left.Result]"));
        Save(good, restricted, parent);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(_admin, parent.OperationId));
        var role = new RoleDef { Name = "Staff", Permissions = new() { System = SystemPermission.Run } };
        role.Permissions.Actions[UserSession.ActionKeys.Operation(restricted.OperationId)] = false;
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Engine.RunAsync(new UserSession(new(), [role]), parent.OperationId));
        role.Permissions.Actions.Clear();
        Assert.Equal(1m, (await Engine.RunAsync(new UserSession(new(), [role]), parent.OperationId)).Outputs["Result"]);
    }

    [Fact]
    public async Task Child_limits_and_aggregate_step_budget_apply_also_inside_regular_calls()
    {
        var good = Flow(Return("1"));
        var shortChild = Flow(Return("2")); shortChild.MaxSteps = 1;
        var small = Flow(Return("[Items]")); small.Variables = [new() { Name = "Items", Type = T.List }]; small.MaxRows = 1;
        var nested = Flow(Parallel(good, good), Return("1")); nested.MaxSteps = 5;
        Save(good, shortChild, small, nested);
        var call = Flow(new() { Kind = K.Call, Target = "Out", Reference = nested.OperationId }, Return("1"));
        var join = Flow(Parallel(good, good), Return("1")); join.MaxSteps = 6;
        foreach (var op in new[] { call, join, Flow(Parallel(good, shortChild), Return("1")) })
            Assert.Equal(ErrorCategory.Security, (await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, op))).Category);
        join.MaxSteps = 7;
        Assert.Equal(7, (await Engine.PreviewAsync(_admin, join)).Trace.Count);
        var rows = Flow(Parallel(good, small), Return("1")); rows.Variables = small.Variables;
        var args = ComplexOperationsEngine.ParseInputs("""{"Items":[1,2]}""");
        Assert.Equal(ErrorCategory.Security, (await Assert.ThrowsAsync<HudHudException>(() => Engine.PreviewAsync(_admin, rows, args))).Category);
    }

    [Fact]
    public void Compiler_rejects_unknown_unpublished_impure_malformed_and_missing_inputs_even_if_unselected()
    {
        var good = Flow(Return("1"));
        var draft = Flow(Return("1")); draft.Status = OperationStatus.Draft;
        var retry = Flow(new() { Kind = K.Set, Target = "A", Expression = "1", Retries = 1 }, Return("1"));
        var lookup = Flow(Return("IF(false, LOOKUP('a','b'), 0)"));
        var defaults = Flow(Return("1")); defaults.Variables = [new() { Name = "Unused", Default = "LOOKUP('a','b')" }];
        var missing = Flow(Return("[Required]")); missing.Variables = [new() { Name = "Required" }];
        var invalid = Flow(Return("[Undeclared]"));
        var effects = new[] { K.Read, K.Query, K.Create, K.Update, K.Delete, K.Begin, K.Call, K.Wait, K.Rules, K.Parallel }
            .Select(kind => Flow(new() { Kind = kind }, Return("1"))).ToArray();
        foreach (var op in effects.Append(retry).Append(lookup).Append(defaults).Append(draft))
            Assert.False(ComplexOperationsEngine.IsParallelCandidate(op));
        ComplexOperation[] denied = [.. effects, draft, retry, lookup, defaults, missing, invalid];
        Save([good, .. denied]);
        foreach (var op in denied.Append(Flow(Return("0"))))
            Assert.Throws<HudHudException>(() => Engine.Validate(Flow(Parallel(good, op, "Left"), Return("1"))));
    }

    [Fact]
    public void Malformed_joins_fail_before_dispatch_and_legacy_bindings_remain_compatible()
    {
        var child = Flow(Return("1")); Save(child);
        void Reject(Action<OperationNode> change)
        {
            var join = Parallel(child, child);
            change(join);
            Assert.Throws<HudHudException>(() => Engine.Validate(Flow(join, Return("1"))));
        }
        Reject(n => n.Kind = K.Comment);
        Reject(n => n.Bindings["x"] = "1");
        Reject(n => n.ParallelOperations["left"] = child.OperationId);
        Reject(n => n.ParallelOperations["a.b"] = child.OperationId);
        Reject(n => n.ParallelOperations["x"] = null!);
        Reject(n => n.ParallelOperations = null!);
        Reject(n => n.AwaitBranch = null!);
        Reject(n => n.AwaitBranch = "missing");
        Reject(n => n.ParallelOperations = Enumerable.Range(0, 33).ToDictionary(i => $"v{i}", _ => child.OperationId));
        var legacy = Json.Deserialize<OperationNode>("""{"kind":"Parallel","bindings":{"x":"1","y":"2"}}""");
        Engine.Validate(Flow(legacy, Return("[x]+[y]")));
        legacy.AwaitBranch = "x";
        Assert.Throws<HudHudException>(() => Engine.Validate(Flow(legacy, Return("1"))));
    }
}
