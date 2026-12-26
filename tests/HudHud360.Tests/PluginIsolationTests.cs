using System.Diagnostics;
using System.Text.Json.Nodes;
using HudHud360.Core.Common;
using HudHud360.Data.Platform;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Plugins;

namespace HudHud360.Tests;

/// <summary>Code plugins run only in a separate HudHud360.PluginHost process, only when allowed, with limits.</summary>
[Trait("Category", "SecurityTests")]
public class PluginIsolationTests : IDisposable
{
    private readonly TestEnv _env = new();
    private readonly string _pluginDir;
    private readonly PluginHostOptions _opts;

    public PluginIsolationTests()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HudHud360.sln"))) d = d.Parent;
        var cfg = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name; // Debug/Release
        var built = Path.Combine(d!.FullName, "tests", "HudHud360.TestPlugin", "bin", cfg, "net10.0", "Contoso.TestPlugin.dll");
        Assert.True(File.Exists(built), "build the test plugin first: " + built);
        _pluginDir = Path.Combine(_env.Root, "incoming-plugin");
        Directory.CreateDirectory(_pluginDir);
        File.Copy(built, Path.Combine(_pluginDir, "Contoso.TestPlugin.dll"));
        File.WriteAllText(Path.Combine(_pluginDir, "plugin.json"), """
            { "id": "contoso.vat", "name": "ضريبة القيمة المضافة", "version": "1.0.0", "code": { "assembly": "Contoso.TestPlugin.dll" } }
            """);
        _opts = new PluginHostOptions { HostFolder = AppContext.BaseDirectory, CallTimeout = TimeSpan.FromSeconds(3), SandboxRoot = Path.Combine(_env.Root, "sandbox") };
        _env.Platform.PluginHostOptions = _opts;
    }

    public void Dispose() { _env.Platform.PluginRuntime.Dispose(); _env.Dispose(); }

    private IsolatedPluginProcess Direct() => new(Path.Combine(_pluginDir, "Contoso.TestPlugin.dll"), _opts);

    [Fact]
    public async Task Plugin_runs_in_a_different_process_with_clean_environment_and_empty_working_folder()
    {
        Environment.SetEnvironmentVariable("HUDHUD_TEST_SECRET", "top-secret");
        try
        {
            using var p = Direct();
            var fns = await p.ListAsync();
            Assert.Contains(fns, f => f.Name == "vat");
            var who = (JsonObject)(await p.InvokeAsync("whoami", []))!;
            Assert.NotEqual(Environment.ProcessId, who["pid"]!.GetValue<int>());
            Assert.Null(who["secret"]);
            Assert.True(who["envCount"]!.GetValue<int>() <= 10, "environment must be cleared");
            Assert.StartsWith(Path.GetFullPath(_opts.SandboxRoot), who["cwd"]!.GetValue<string>());
            Assert.Empty(Directory.GetFiles(who["cwd"]!.GetValue<string>()));
            Assert.Equal(115m, (await p.InvokeAsync("vat", new JsonObject { ["amount"] = 100 }))!.GetValue<decimal>());
            Assert.Equal("ok", (await p.InvokeAsync("chatty", []))!.GetValue<string>()); // Console output cannot corrupt the protocol
        }
        finally { Environment.SetEnvironmentVariable("HUDHUD_TEST_SECRET", null); }
    }

    [Fact]
    public async Task Hang_is_killed_at_timeout_and_crash_or_throw_does_not_affect_the_app()
    {
        using var p = Direct();
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<HudHudException>(() => p.InvokeAsync("hang", []));
        Assert.Contains("المهلة", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15));
        Assert.Equal(115m, (await p.InvokeAsync("vat", new JsonObject { ["amount"] = 100 }))!.GetValue<decimal>()); // auto-restart
        var crash = await Assert.ThrowsAsync<HudHudException>(() => p.InvokeAsync("crash", []));
        Assert.Contains("توقفت", crash.Message);
        var thrown = await Assert.ThrowsAsync<HudHudException>(() => p.InvokeAsync("throws", []));
        Assert.Contains("boom", thrown.Message);
        Assert.Equal(115m, (await p.InvokeAsync("vat", new JsonObject { ["amount"] = 100 }))!.GetValue<decimal>());
        Assert.True(p.Restarts >= 2);
        var missing = await Assert.ThrowsAsync<HudHudException>(() => p.InvokeAsync("nope", []));
        Assert.Contains("غير موجودة", missing.Message);
    }

    [Fact]
    public async Task Oversized_response_is_rejected_and_host_killed()
    {
        using var p = Direct();
        var ex = await Assert.ThrowsAsync<HudHudException>(() => p.InvokeAsync("big", []));
        Assert.Contains("الحد", ex.Message);
        Assert.Equal(115m, (await p.InvokeAsync("vat", new JsonObject { ["amount"] = 100 }))!.GetValue<decimal>());
    }

    [Fact]
    public async Task Code_is_blocked_until_admin_allows_it_and_tampering_is_detected()
    {
        var e = _env.Platform.InstallPlugin(_env.PlatformAdmin, Path.Combine(_pluginDir, "plugin.json"));
        Assert.Equal(PluginTrust.Blocked, e.CodeTrust);
        Assert.NotNull(e.CodeSha256);
        var rt = _env.Platform.PluginRuntime;
        await Assert.ThrowsAsync<PermissionDeniedException>(() => rt.InvokeAsync("contoso.vat", "vat", new JsonObject { ["amount"] = 10 }));

        _env.Platform.SetPluginCodeTrust(_env.PlatformAdmin, "contoso.vat", true);
        Assert.Equal(11.5m, (await rt.InvokeAsync("contoso.vat", "vat", new JsonObject { ["amount"] = 10 }))!.GetValue<decimal>());

        // tamper with the installed dll → refused until reinstalled (and reinstall resets trust to Blocked)
        rt.Stop("contoso.vat");
        var installed = _env.Platform.PluginAssemblyPath(_env.Platform.Plugins(_env.PlatformAdmin).Single(p => p.Id == "contoso.vat"))!;
        await File.AppendAllTextAsync(installed, "tampered");
        var tamper = await Assert.ThrowsAsync<HudHudException>(() => rt.InvokeAsync("contoso.vat", "vat", new JsonObject { ["amount"] = 10 }));
        Assert.Contains("البصمة", tamper.Message);

        _env.Platform.InstallPlugin(_env.PlatformAdmin, Path.Combine(_pluginDir, "plugin.json"));
        Assert.Equal(PluginTrust.Isolated, _env.Platform.Plugins(_env.PlatformAdmin).Single(p => p.Id == "contoso.vat").CodeTrust); // same original code → trust kept
        Assert.Equal(11.5m, (await rt.InvokeAsync("contoso.vat", "vat", new JsonObject { ["amount"] = 10 }))!.GetValue<decimal>());

        _env.Platform.RemovePlugin(_env.PlatformAdmin, "contoso.vat");
        Assert.False(Directory.Exists(_env.Platform.PluginFolder("contoso.vat")));
    }

    [Fact]
    public async Task Two_open_systems_do_not_share_plugin_process_or_scratch_folder()
    {
        var p=_env.Platform;var admin=_env.PlatformAdmin;
        p.InstallPlugin(admin,Path.Combine(_pluginDir,"plugin.json"));p.SetPluginCodeTrust(admin,"contoso.vat",true);
        var (_,a,_)=_env.NewSystem("alpha");var (_,b,_)=_env.NewSystem("beta");
        var x=await a.PluginInvoker!.InvokeAsync("contoso.vat","whoami",[]);
        var y=await b.PluginInvoker!.InvokeAsync("contoso.vat","whoami",[]);
        Assert.NotEqual(x!["pid"]!.GetValue<int>(),y!["pid"]!.GetValue<int>());
        Assert.NotEqual(x["cwd"]!.GetValue<string>(),y["cwd"]!.GetValue<string>());
        p.SetPluginCodeTrust(admin,"contoso.vat",false);
        await Assert.ThrowsAsync<PermissionDeniedException>(()=>b.PluginInvoker.InvokeAsync("contoso.vat","whoami",[]));
    }

    [Fact]
    public async Task Action_step_runs_plugin_function_and_respects_action_permissions()
    {
        _env.Platform.InstallPlugin(_env.PlatformAdmin, Path.Combine(_pluginDir, "plugin.json"));
        _env.Platform.SetPluginCodeTrust(_env.PlatformAdmin, "contoso.vat", true);
        var (_, sys, admin) = _env.NewSystem();
        var step = new ActionStep { Type = ActionType.RunPluginFunction, Params = { ["Plugin"] = "contoso.vat", ["Function"] = "vat", ["Args"] = "amount = =40 * 5\nrate = 10", ["Variable"] = "total" } };
        var ctx = new ActionContext { Session = admin };
        var res = await sys.Actions.ExecuteAsync([step], ctx);
        Assert.True(res.Success, res.Error);
        Assert.Equal(220m, Convert.ToDecimal(ctx.Variables["total"]));

        var role = new Domain.Security.RoleDef { Name = "بلا إضافات" };
        role.Permissions.Actions[UserSession.ActionKeys.Type(ActionType.RunPluginFunction)] = false;
        sys.Users.SaveRole(admin, role);
        sys.Users.SaveUser(admin, new Domain.Security.UserAccount { UserName = "np", DisplayName = "np", RoleIds = [role.Id] }, "User@12345");
        var denied = await sys.Actions.ExecuteAsync([step], new ActionContext { Session = sys.Login("np", "User@12345") });
        Assert.True(denied.PermissionDenied);
    }
}
