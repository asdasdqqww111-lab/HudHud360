using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Layouts;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;
using HudHud360.Domain.Security;
using HudHud360.Engines;
using HudHud360.Engines.Design;
using HudHud360.Reporting;
using HudHud360.Reporting.Layout;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.Tests;

public sealed class OperationProjectionTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private TableDef Customers => _sys.Records.Table("Customers");
    private readonly ComplexOperation _twice = Formula("[Amount] * 2", "Amount");
    private readonly ComplexOperation _positive = Formula("[Balance] > 0", "Balance");
    private OperationBinding Twice => new() { OperationId = _twice.OperationId, Inputs = { ["Amount"] = Customers.Field("Balance")!.Id } };
    private OperationBinding Positive => new() { OperationId = _positive.OperationId };

    public OperationProjectionTests()
    {
        (_, _sys, _admin) = _env.NewSystem();
        TestEnv.AddCustomers(_sys, _admin);
    }
    public void Dispose() => _env.Dispose();

    private static ComplexOperation Formula(string expression, string variable) => new()
    {
        Name = variable, Status = OperationStatus.Published,
        Variables = [new() { Name = variable, Type = OperationType.Decimal }],
        Nodes = [new() { Kind = K.Start, Next = "return" }, new() { Kind = K.Return, Id = "return", Expression = expression }]
    };

    private void Install(bool save = false)
    {
        var d = _sys.Context.CloneDesign();
        d.ComplexOperations.RemoveAll(x => x.OperationId == _twice.OperationId || x.OperationId == _positive.OperationId);
        d.ComplexOperations.AddRange([_twice, _positive]);
        if (save)
        {
            var t = d.Table("Customers")!;
            var f = DesignOps.AddField(d, t, "المجموع", FieldType.Money, name: "Total");
            f.Required = true;
            f.BeforeSaveCalculation = Twice;
            t.BeforeSaveValidation = Positive;
        }
        _sys.Context.SaveDesign(d, _admin);
    }

    private UserSession Staff(Action<PermissionSet>? change = null)
    {
        var p = new PermissionSet { System = SystemPermission.Run, Tables = { [Customers.Id] = new() { Permissions = TablePermission.All } } };
        change?.Invoke(p);
        return new UserSession(new() { UserName = "staff" }, [new() { Name = "Staff", Permissions = p }])
        {
            DeniedSink = (_, _) => throw new InvalidOperationException("Projections must not write a nested audit")
        };
    }
    private static Dictionary<string, object?> Data(decimal value) => new() { ["Name"] = "Customer", ["Balance"] = value };

    [Fact]
    public void Save_normalizes_calculations_validates_updates_and_rolls_back_transaction()
    {
        Install(save: true);
        var id = _sys.Records.Save(_admin, Customers, null, Data(10.125m)).Id;
        Assert.Equal(20.26, _sys.Records.Get(_admin, Customers, id)!["Total"]);
        Assert.Throws<ValidationFailedException>(() => _sys.Records.Save(_admin, Customers, id, Data(-1)));
        Assert.Throws<ValidationFailedException>(() => _sys.Transactions.Run(_admin, "test", tx =>
        {
            tx.Update(Customers, id, Data(15));
            tx.Save(Customers, Data(0));
        }));
        Assert.Equal(20.26, _sys.Records.Get(_admin, Customers, id)!["Total"]);
    }

    [Fact]
    public void Report_totals_query_calculation_filter_before_limit_and_scoped_Kpi()
    {
        Install();
        foreach (var n in new[] { -1, 2, 4 }) _sys.Records.Save(_admin, Customers, null, Data(n));
        var report = ReportDataBuilder.Build(_sys, _admin, new() { TableId = Customers.Id,
            Columns = [new() { Operation = Twice, Header = "Double", Aggregate = AggregateKind.Sum }] });
        Assert.Equal(3, report.RowCount);
        Assert.Contains("10", report.GrandTotals.Single());
        var binding = Twice;
        binding.Inputs["Amount"] = "t.Balance";
        var q = new QueryDef { TableId = Customers.Id, Limit = 1, FilterOperation = Positive,
            Columns = [new() { Operation = binding, Caption = "Double" }, new() { Field = "Balance" }], Sort = [new() { Field = "Balance" }] };
        var result = _sys.Queries.Run(_admin, q);
        Assert.Equal(4m, Assert.Single(result.Rows)[0]);
        Assert.True(result.Truncated);
        Assert.Equal("Double", result.Captions[0]);
        binding.Inputs["Amount"] = "Value";
        Assert.Equal(12m, _sys.Records.Kpi(_admin, Customers, AggregateKind.Sum, "Balance", ConditionNode.Compare("Balance", CompareOp.GreaterThan, "0"), binding));
        var own = Staff(p => p.Tables[Customers.Id].Scope = RecordScope.Own);
        Assert.Equal(0m, _sys.Records.Kpi(own, Customers, AggregateKind.Sum, "Balance", null, binding));
    }

    [Fact]
    public void Save_denies_missing_run_action_role_and_edit_without_calling_denied_sink()
    {
        _twice.AllowedRoles = "Staff";
        Install(save: true);
        var denied = new[] { _admin, Staff(p => p.System = SystemPermission.None),
            Staff(p => p.Actions[UserSession.ActionKeys.Operation(_twice.OperationId)] = false),
            Staff(p => p.Tables[Customers.Id].Fields[Customers.Field("Total")!.Id] = FieldAccess.ReadOnly),
            Staff(p => p.Tables[Customers.Id].Fields[Customers.Field("Balance")!.Id] = FieldAccess.Hidden) };
        foreach (var s in denied)
            Assert.Throws<PermissionDeniedException>(() => _sys.Transactions.Run(s, "test", tx => tx.Save(Customers, Data(10))));
        Assert.Equal(0, _sys.Records.Count(_admin, Customers));
        _sys.Records.Save(Staff(), Customers, null, Data(10));
    }

    [Fact]
    public void No_hidden_secret_unselected_or_unpublished_input_even_with_empty_data()
    {
        _positive.Status = OperationStatus.Draft;
        Install();
        var hidden = Staff(p => p.Tables[Customers.Id].Fields[Customers.Field("Balance")!.Id] = FieldAccess.Hidden);
        Assert.Throws<PermissionDeniedException>(() => ReportDataBuilder.Build(_sys, hidden, new() { TableId = Customers.Id, Columns = [new() { Operation = Twice }] }));
        var binding = Twice;
        binding.Inputs["Amount"] = "Pin";
        Assert.Throws<PermissionDeniedException>(() => _sys.Operations.BindRow(_admin, Customers, binding));
        Assert.Throws<PermissionDeniedException>(() => _sys.Records.Kpi(_admin, Customers, AggregateKind.Sum, "Pin", null, binding));
        Assert.Throws<HudHudException>(() => _sys.Operations.BindRow(_admin, Customers, Positive));
        binding.Inputs["Amount"] = "Balance";
        Assert.Throws<HudHudException>(() => _sys.Queries.Run(_admin, new() { TableId = Customers.Id,
            Columns = [new() { Field = "Name" }, new() { Operation = binding }] }));
    }

    [Fact]
    public void Denies_every_effectful_node_before_compilation_and_rejects_retries()
    {
        foreach (var kind in new[] { K.Read, K.Query, K.Create, K.Update, K.Delete, K.Call, K.Wait, K.Begin, K.Rules, K.Parallel })
        {
            _twice.Nodes[1].Kind = kind;
            Install();
            Assert.Throws<HudHudException>(() => _sys.Operations.BindRow(_admin, Customers, Twice));
        }
        _twice.Nodes[1].Kind = K.Return;
        _twice.Nodes[0].Retries = 1;
        Install();
        Assert.Throws<HudHudException>(() => _sys.Operations.BindRow(_admin, Customers, Twice));
    }

    [Fact]
    public void Persisted_report_layout_query_and_dashboard_use_the_named_output()
    {
        _twice.Nodes.Last().Target = "Combined";
        Install();
        var d = _sys.Context.CloneDesign();
        var row = Twice;
        row.Output = "Combined";
        var report = new ReportDef { TableId = Customers.Id, Name = "Computed", Title = "Computed",
            Columns = [new() { Path = "@op:test", Header = "Double", Operation = row }] };
        d.Reports.Add(report);
        var query = new QueryDef { TableId = Customers.Id, Name = "Grouped", Columns = [new() { Field = "Balance", Aggregate = QueryAggregate.Sum },
            new() { Operation = new() { OperationId = _twice.OperationId, Output = "Combined", Inputs = { ["Amount"] = "t.Balance" } } }] };
        d.Queries.Add(query);
        var kpi = new ComponentDef { Type = ComponentType.Kpi, Name = "Revenue", KpiOperation = new OperationBinding
            { OperationId = _twice.OperationId, Output = "Combined", Inputs = { ["Amount"] = "Value" } } };
        d.Screens.Add(new ScreenDef { Name = "Overview", Title = "Overview", Kind = ScreenKind.Dashboard, Components = [kpi] });
        _sys.Context.SaveDesign(d, _admin);
        _sys.Records.Save(_admin, Customers, null, Data(3));
        var saved = _sys.Context.Design;
        var layout = LegacyConverter.Convert(saved.Report(report.Id)!, Customers);
        var src = new LayoutDataSource(_sys, _admin, layout, DesignScope.System, null, null);
        Assert.Equal(6m, Assert.Single(src.Stream(default)).Raw[src.IndexOf("@op:test")]);
        Assert.Equal(6m, Assert.Single(_sys.Queries.Run(_admin, saved.Queries.Single(q => q.Id == query.Id)).Rows)[1]);
        var dashboard = saved.Screens.Single(s => s.Name == "Overview");
        Assert.Equal(6m, _sys.Records.Kpi(_admin, Customers, AggregateKind.Sum, "Balance", null, dashboard.Components.Single().KpiOperation));
    }

    [Fact]
    public void Validate_only_flow_blocks_invalid_records_and_lookup_is_not_available()
    {
        _positive.Nodes[1].Kind = K.Validate;
        _positive.Nodes[1].Next = "end";
        _positive.Nodes.Add(new() { Kind = K.End, Id = "end" });
        Install(save: true);
        _sys.Records.Save(_admin, Customers, null, Data(2));
        Assert.Throws<HudHudException>(() => _sys.Records.Save(_admin, Customers, null, Data(-2)));
        Assert.Equal(1, _sys.Records.Count(_admin, Customers));
        _twice.Nodes.Last().Expression = "LOOKUP(\"Relation\", \"Secret\")";
        Install();
        Assert.Throws<HudHudException>(() => _sys.Operations.BindRow(_admin, Customers, Twice));
    }

    [Fact]
    public void Enforces_budgets_strict_boolean_and_revocation()
    {
        _twice.MaxRows = 1;
        _positive.MaxSteps = 1;
        Install();
        var p = _sys.Operations.BindRow(_admin, Customers, Twice);
        Assert.Equal(2m, p.Evaluate(Data(1)));
        Assert.Throws<HudHudException>(() => p.Evaluate(Data(1)));
        Assert.Throws<HudHudException>(() => _sys.Operations.BindRow(_admin, Customers, Positive).Evaluate(Data(1)));
        var user = Staff();
        var revoked = _sys.Operations.BindRow(user, Customers, Twice);
        user.Revoke("test");
        Assert.Throws<PermissionDeniedException>(() => revoked.Evaluate(Data(1)));
        _sys.Records.Save(_admin, Customers, null, Data(1));
        var filter = Twice;
        filter.Inputs["Amount"] = "Balance";
        Assert.Throws<HudHudException>(() => _sys.Queries.Run(_admin, new() { TableId = Customers.Id,
            FilterOperation = filter, Columns = [new() { Field = "Balance" }] }));
    }
}
