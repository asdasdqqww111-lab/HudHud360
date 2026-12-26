using HudHud360.Core.Ui;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;

namespace HudHud360.Tests;

public class ActionEditorTests
{
    [Fact]
    public void Picker_labels_are_bindable_and_never_blank()
    {
        var options = ActionDraft.Options([("t1", "العملاء"), ("t2", " ")], "stale", "السياق");
        var property = typeof(ActionOption).GetProperty("Label");
        Assert.NotNull(property);
        Assert.Equal("العملاء", property.GetValue(options[1]));
        Assert.Equal("t2", options[2].Label);
        Assert.Equal("stale", options[^1].Id);
        Assert.All(options, x => Assert.False(string.IsNullOrWhiteSpace(x.ToString())));
    }

    [Fact]
    public void Table_change_cannot_silently_retarget_form_or_field()
    {
        var a = new TableDef { Name = "Customers", Fields = [new() { Name = "Name" }] };
        var b = new TableDef { Name = "Bills" };
        var form = new FormDef { TableId = a.Id, Name = "CustomerForm" };
        var d = new SystemDesign { Tables = [a,b], Forms = [form] };
        Assert.Equal(form.Id, ActionDraft.Forms(d,a).Single().Id);
        Assert.Empty(ActionDraft.Forms(d,b));
        Assert.Contains("Customers", ActionDraft.Forms(d,null).Single().Label);
        var step = new ActionStep { Type = ActionType.Add, Params = { ["TableId"] = b.Id, ["FormId"] = form.Id } };
        Assert.NotNull(ActionDraft.Check(step,d,a));
        Assert.Equal(form.Id, step.P("FormId"));
        step.Params["TableId"] = a.Id;
        Assert.Null(ActionDraft.Check(step,d,null));
        step.Type = ActionType.SetField; step.Params.Remove("FormId"); step.Params["Field"] = "Name";
        Assert.Null(ActionDraft.Check(step,d,null));
        step.Params["TableId"] = b.Id;
        Assert.NotNull(ActionDraft.Check(step,d,null));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"Name\": 1}")]
    [InlineData("{\"Name\":\"a\",\"name\":\"b\"}")]
    [InlineData("{\"Name\":\"=2*\"}")]
    [InlineData("{\"Unknown\":\"x\"}")]
    [InlineData("{")]
    public void Invalid_mapping_is_caught_before_save(string raw)
    {
        var step = new ActionStep { Type = ActionType.Add, Params = { ["Values"] = raw } };
        Assert.NotNull(ActionDraft.Check(step, new(), new TableDef { Fields = [new() { Name = "Name" }] }));
        Assert.Equal(raw, step.P("Values"));
    }

    [Fact]
    public void Context_fields_and_formulas_are_allowed_but_invalid_conditions_are_not()
    {
        var step = new ActionStep { Type = ActionType.Add, Params = { ["Values"] = "{\"Name\":\"صنف\",\"Total\":\"=[Qty]*[Price]\"}" } };
        Assert.Null(ActionDraft.Check(step, new(), null));
        step.Condition = "[Status] =";
        Assert.NotNull(ActionDraft.Check(step, new(), null));
        Assert.False(ActionDraft.Writable(new() { Type = FieldType.Formula }));
        Assert.False(ActionDraft.Writable(new() { ReadOnly = true }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Picker_state_pairs_reach_AA_contrast(bool dark)
    {
        var p = ThemePalette.From(dark ? new ThemeDef() : ThemePalette.PlatformLight());
        foreach (var bg in new[]{p.Surface,p.Input,p.Hover,p.Focus}) Assert.True(Contrast.Ratio(p.Text,bg) >= 4.5);
        Assert.True(Contrast.Ratio(p.SelectionText,p.SelectionBg) >= 4.5);
        Assert.True(Contrast.Ratio(p.DisabledText,p.DisabledBg) >= 4.5);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("cancel")]
    [InlineData("error")]
    public async Task Form_defaults_are_evaluated_once_and_do_not_leak(string result)
    {
        using var env = new TestEnv();
        var (_,sys,admin) = env.NewSystem();
        var table = TestEnv.AddCustomers(sys,admin);
        var host = new FormHost(result);
        var old = new Dictionary<string,object?> { ["Name"] = "قديم", ["Phone"] = "05555" };
        var ctx = new ActionContext { Session = admin, Table = table, Host = host, Variables = { ["Defaults"] = old, ["Qty"] = 3m } };
        var step = new ActionStep { Type = ActionType.Add, Params = { ["FormId"] = "f", ["Values"] = "{\"Name\":\"عميل\",\"Balance\":\"=[Qty]*20\"}" } };
        var run = await sys.Actions.ExecuteAsync([step],ctx);
        Assert.Equal(result == "success", run.Success);
        Assert.Equal(result == "cancel", run.Cancelled);
        Assert.Equal("عميل", host.Seen!["Name"]); Assert.Equal("05555", host.Seen["Phone"]);
        Assert.Equal(60m, host.Seen["Balance"]);
        Assert.Same(old, ctx.Variables["Defaults"]);
        Assert.Equal("قديم", old["Name"]);
        Assert.Equal(result == "success" ? 45L : (long?)null, ctx.RecordId);
    }

    private sealed class FormHost(string result) : IActionHost
    {
        public IDictionary<string,object?>? Seen;
        public Task<long?> OpenFormAsync(string formId, long? recordId, ActionContext ctx)
        {
            Seen = (IDictionary<string,object?>)ctx.Variables["Defaults"]!;
            if (result == "error") throw new InvalidOperationException("test failure");
            return Task.FromResult<long?>(result == "cancel" ? null : 45L);
        }
        public Task ShowMessageAsync(string title,string message,bool isError=false) => throw new NotSupportedException();
        public Task<bool> ConfirmAsync(string message) => throw new NotSupportedException();
        public Task OpenScreenAsync(string screenId,bool asDialog,bool newTab,ActionContext ctx) => throw new NotSupportedException();
        public Task CloseScreenAsync() => throw new NotSupportedException();
        public Task NavigateBackAsync() => throw new NotSupportedException();
        public Task RefreshAsync(string? componentName) => throw new NotSupportedException();
        public Task ApplyFilterAsync(string? componentName,ConditionNode? filter,string? searchText) => throw new NotSupportedException();
        public Task<bool> SaveCurrentFormAsync() => throw new NotSupportedException();
        public Task<string?> PickOpenFileAsync(string title,string filter) => throw new NotSupportedException();
        public Task<string?> PickSaveFileAsync(string title,string defaultName,string filter) => throw new NotSupportedException();
        public Task OpenFileAsync(string path) => throw new NotSupportedException();
        public Task PrintReportAsync(string reportId,ConditionNode? filter) => throw new NotSupportedException();
        public Task OpenImportAsync(TableDef table) => throw new NotSupportedException();
        public Task<string?> RunBackupAsync() => throw new NotSupportedException();
        public Task RunRestoreAsync() => throw new NotSupportedException();
    }
}
