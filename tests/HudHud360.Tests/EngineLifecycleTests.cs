using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Engines.Templates;
using HudHud360.Engines.Workflow;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Regression tests for the "Cannot access a disposed object. Object name: 'HudHudCoreEngine'"
/// crash seen when leaving a system: window-close cleanup (event unsubscribe, service access)
/// routinely runs after the system engine was already released, and in-flight work must drain
/// before services are disposed — never the other way round.
/// </summary>
public sealed class EngineLifecycleTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    private static Dictionary<string, object?> ItemRow(string name) => new()
    {
        ["Name"] = name, ["Category"] = "منتج", ["Unit"] = "قطعة", ["IsActive"] = true
    };

    // ================================================================== EL01 open/close/reopen cycles
    [Fact]
    public void EL01_Open_Close_Reopen_Cycles_Preserve_Data()
    {
        var (info, sys, admin) = _env.NewSystem("اختبار دورة الحياة", MakhzanNewTemplate.Id);
        var items = sys.Context.Design.Table("Items")!;
        var id = sys.Records.Save(admin, items, null, ItemRow("صنف دورة الحياة")).Id;
        _env.Close(sys);

        for (var cycle = 0; cycle < 3; cycle++)
        {
            var (reopened, _) = _env.Open(info.SystemId);
            try
            {
                var table = reopened.Context.Design.Table("Items")!;
                var row = reopened.Context.Repository.Get(table, id);
                Assert.NotNull(row);
                Assert.Equal("صنف دورة الحياة", Values.Text(row!["Name"]));
            }
            finally { _env.Close(reopened); }
        }
    }

    // ================================================================== EL02 idempotent dispose + safe cleanup access
    [Fact]
    public void EL02_Dispose_Is_Idempotent_And_Cleanup_Access_Is_Safe()
    {
        var (_, sys, admin) = _env.NewSystem("اختبار التخلص", MakhzanNewTemplate.Id);
        var items = sys.Context.Design.Table("Items")!;
        Action<HudHud360.Engines.Records.RecordEvent> handler = _ => { };
        sys.Records.RecordChanged += handler;

        sys.Dispose();
        sys.Dispose(); // second dispose must be a no-op, not an exception

        // Window-close cleanup pattern: unsubscribe + touch bus properties AFTER release.
        // This is exactly what RuntimeWindow.Closed used to do — it must not throw.
        sys.Records.RecordChanged -= handler;
        Assert.NotNull(sys.Records);
        Assert.NotNull(sys.Audit);
        Assert.NotNull(sys.Notifications);
        Assert.NotNull(sys.Tasks);

        // ...but real operations after disposal are still denied by the engine gate.
        Assert.ThrowsAny<ObjectDisposedException>(() =>
            sys.Records.Save(admin, items, null, ItemRow("بعد الإغلاق")));
    }

    // ================================================================== EL03 in-flight work drains before release
    [Fact]
    public async Task EL03_Dispose_During_InFlight_Work_Drains_Before_Release()
    {
        var (_, sys, admin) = _env.NewSystem("اختبار التفريغ", MakhzanNewTemplate.Id);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = sys.Engine.InvokeAsync("records", admin, async () =>
        {
            await gate.Task.ConfigureAwait(false);
            return 42;
        });

        sys.Dispose(); // closing while a call is in flight: services must NOT be released yet
        Assert.False(sys.Engine.Drained.IsCompleted);

        gate.SetResult(42);
        Assert.Equal(42, await running.WaitAsync(TimeSpan.FromSeconds(30)));
        await sys.Engine.Drained.WaitAsync(TimeSpan.FromSeconds(30)); // drained => fully released

        // A fresh Begin after drain is rejected with the disposed-engine error, by design.
        await Assert.ThrowsAnyAsync<ObjectDisposedException>(() =>
            sys.Engine.InvokeAsync<int>("records", admin, () => Task.FromResult(1)));
    }

    // ================================================================== EL04 scheduler disposal race
    [Fact]
    public void EL04_Scheduler_Dispose_Is_Safe_And_Late_Ticks_Are_NoOps()
    {
        var (_, sys, _) = _env.NewSystem("اختبار المجدول", MakhzanNewTemplate.Id);
        var sched = new AutomationScheduler(sys, TimeSpan.FromHours(1));

        sched.Dispose();
        sched.Dispose(); // idempotent
        Assert.Equal(0, sched.TickSafe()); // disposed scheduler never touches the system

        sys.Dispose();
        Assert.Equal(0, sched.TickSafe()); // even after the system itself was released
    }

    // ================================================================== EL05 every template: open/close/reopen
    [Fact]
    public void EL05_All_Templates_Open_Close_Reopen_Safely()
    {
        foreach (var tpl in TemplateCatalog.All)
        {
            var (info, sys, _) = _env.NewSystem("اختبار حياة " + tpl.Id, tpl.Id);
            var tableCount = sys.Context.Design.Tables.Count;
            _env.Close(sys);

            var (reopened, _) = _env.Open(info.SystemId);
            try
            {
                Assert.Equal(tableCount, reopened.Context.Design.Tables.Count);
                Assert.Empty(DesignValidator.Validate(reopened.Context.Design));
            }
            finally { _env.Close(reopened); }
        }
    }
}
