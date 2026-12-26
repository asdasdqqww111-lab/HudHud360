using System.Text.Json;
using HudHud360.AI;
using Xunit;

namespace HudHud360.Tests;

/// <summary>Regression coverage for real AI tool boundaries (structured calls, fail-closed tools and mutation approval).</summary>
public sealed class AssistantRegressionTests
{
    [Fact]
    public void Structured_Request_Produces_A_Real_CreateRecord_ToolCall()
    {
        var engine = new HeuristicInferenceEngine(new Tokenizer());
        var request = "{\"tool\":\"create_record\",\"arguments\":{\"table\":\"Customers\",\"values\":{\"Name\":\"Ada\"}}}";

        var result = engine.Infer(request, new AiContext());

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal(HeuristicInferenceEngine.Intent.Command, result.Intent);
        Assert.Equal("create_record", call.Name);
        Assert.Equal("Ada", call.Arguments.GetProperty("values").GetProperty("Name").GetString());
    }

    [Fact]
    public void Missing_Backend_Fails_Closed_Instead_Of_Simulating_Success()
    {
        var tools = new PlatformToolBinder(new ToolRegistry()).RegisterStandardTools();
        using var args = JsonDocument.Parse("{\"table\":\"Customers\",\"values\":{\"Name\":\"Ada\"}}");

        var result = tools.Invoke("create_record", args.RootElement, new AiContext());

        Assert.False(result.Success);
        Assert.Contains("لا توجد جلسة", result.Output);
    }

    [Fact]
    public void CreateRecord_Backend_Result_Is_The_Persisted_ReadBack()
    {
        var backend = new RecordingBackend();
        var tools = new PlatformToolBinder(new ToolRegistry(), backend).RegisterStandardTools();
        using var args = JsonDocument.Parse("{\"table\":\"Customers\",\"values\":{\"Name\":\"Ada\"}}");

        var result = tools.Invoke("create_record", args.RootElement, new AiContext());

        Assert.True(result.Success);
        Assert.Equal("Customers", backend.Table);
        Assert.Equal("Ada", backend.Values!.Value.GetProperty("Name").GetString());
        Assert.Contains("readBack", result.Output);
    }

    [Fact]
    public void Approval_Is_Requested_For_Each_Mutation()
    {
        var gateway = new ApprovalGateway(TimeSpan.FromMinutes(5));
        var prompts = 0;
        Assert.True(gateway.Request("session", "create_record", _ => { prompts++; return true; }));
        Assert.True(gateway.HasApproval("session", "create_record"));
        Assert.True(gateway.Request("session", "create_record", _ => { prompts++; return true; }));
        Assert.Equal(2, prompts);
    }

    [Fact]
    public void Create_record_has_real_effect_and_invalid_input_does_not()
    {
        using var env = new TestEnv();
        var (_, sys, admin) = env.NewSystem();
        var table = TestEnv.AddCustomers(sys, admin);
        var tools = new PlatformToolBinder(new ToolRegistry(), new SystemAiToolBackend(sys, admin)).RegisterStandardTools();
        var ok = tools.Invoke("create_record", JsonSerializer.SerializeToElement(new { table="Customers", values=new { Name="Ada" } }), new AiContext());
        Assert.True(ok.Success, ok.Output);
        using var body = JsonDocument.Parse(ok.Output);
        Assert.Equal("Ada", sys.Records.Get(admin, table, body.RootElement.GetProperty("recordId").GetInt64())!["Name"]);
        var bad = tools.Invoke("create_record", JsonSerializer.SerializeToElement(new { table="Customers", values=new { nonexistent=1 } }), new AiContext());
        Assert.False(bad.Success);
        Assert.Equal(1, sys.Records.Count(admin, table));
    }

    [Fact]
    public void Active_session_prevents_restore()
    {
        using var env = new TestEnv();
        var (info, sys, admin) = env.NewSystem();
        var archive = env.Platform.Backup(env.PlatformAdmin, info.SystemId);
        var ex = Assert.Throws<HudHud360.Core.Common.HudHudException>(() => env.Platform.Restore(env.PlatformAdmin, info.SystemId, archive.Path));
        Assert.Equal(HudHud360.Core.Common.ErrorCategory.Conflict, ex.Category);
    }

    private sealed class RecordingBackend : IAiToolBackend
    {
        public string? Table { get; private set; }
        public JsonElement? Values { get; private set; }
        public string ListTables() => "[]";
        public string GetTableInfo(string table) => "{}";
        public string QueryRecords(string table, string? filter) => "{\"records\":[]}";
        public string CreateRecord(string table, JsonElement values)
        {
            Table = table;
            Values = values.Clone();
            return "{\"readBack\":{\"Name\":\"Ada\"}}";
        }
    }
}
