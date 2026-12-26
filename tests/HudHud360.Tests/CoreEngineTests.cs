using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Runtime;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HudHud360.Tests;

public sealed class CoreEngineTests
{
    private static HudHudCoreEngine Kernel(int history=16) => new(null,NullLogger.Instance,new EngineOptions(2,history));
    private sealed class Probe(string name,List<string> order):IDisposable
    {
        public void Dispose()=>order.Add("-"+name);
    }
    [Fact]
    public void Graph_starts_in_order_and_releases_in_reverse_after_failure()
    {
        using var engine=Kernel();var sequence=new List<string>();
        engine.Add("child",()=>{sequence.Add("child");return new Probe("child",sequence);},"root");
        engine.Add("root",()=>{sequence.Add("root");return new Probe("root",sequence);});
        engine.Add("fault",()=>throw new FormatException(),"child");
        Assert.Throws<FormatException>(engine.Start);
        Assert.Equal(["root","child","-child","-root"],sequence);
        Assert.Equal(EngineState.Failed,engine.Snapshot().Last().State);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Missing_or_circular_dependencies_reject_before_initialization(bool cycle)
    {
        using var e=Kernel();int count=0;e.Add("a",()=>++count,"b"); if(cycle)e.Add("b",()=>++count,"a");
        Assert.Throws<InvalidOperationException>(e.Start); Assert.Equal(0,count);
    }
    [Fact]
    public void Registry_rejects_conflicts_and_enforces_dependency_lifecycle()
    {
        using var e=Kernel();e.Add("root",()=>new object());e.Add("child",()=>new object(),"root");
        Assert.Throws<InvalidOperationException>(()=>e.Add("ROOT",()=>1));
        Assert.Throws<InvalidOperationException>(()=>e.Register("wrong",new Version(99,0),()=>1));
        e.Start();using(e.Enter("child")){Assert.Throws<InvalidOperationException>(()=>e.Suspend("root"));}
        e.Suspend("root");Assert.Throws<HudHudException>(()=>e.Service<object>("child"));e.Resume("root");
        var previous=e.Service<object>("child"); e.Stop("child"); e.Restart("child");Assert.NotSame(previous,e.Service<object>("child"));
    }
    [Fact]
    public async Task Shutdown_defers_resource_release_until_last_call()
    {
        var e=Kernel(); var sequence=new List<string>(); e.Add("db",()=>new Probe("db",sequence));e.Start();
        var lease=e.Enter("db");e.Dispose();Assert.True(e.Shutdown.IsCancellationRequested);Assert.Empty(sequence);
        Assert.Throws<ObjectDisposedException>(()=>e.Enter("db"));lease.Dispose();lease.Dispose();await e.Drained;
        Assert.Equal(["-db"],sequence);
    }
    [Fact]
    public async Task Trace_flows_only_to_children_and_listener_failure_does_not_change_result()
    {
        using var e=Kernel(2);e.Add("a",()=>1);e.Start();e.Published+=_=>throw new FormatException();
        var trace=await e.InvokeAsync("a",null,async()=>{var id=e.Current!.Trace;await Task.Yield();Assert.Equal(id,e.Invoke("a",null,()=>e.Current!.Trace));return id;});
        Assert.Null(e.Current);Assert.All(e.History(),x=>Assert.Equal(trace,x.Trace));
        Assert.Throws<IOException>(()=>e.Invoke<int>("a",null,()=>throw new IOException("private")));
        Assert.Equal(2,e.History().Length);Assert.Equal("IOException",e.History()[1].Error);
        Assert.Equal(1,e.Snapshot()[0].Errors);Assert.Equal(0,e.Snapshot()[0].Active);
    }
    [Fact]
    public async Task System_binding_is_preserved_on_renewal_and_stops_foreign_reads_and_writes()
    {
        using var env=new TestEnv();var (_,a,actor)=env.NewSystem("أ");var (_,b,other)=env.NewSystem("ب");
        var table=TestEnv.AddCustomers(b,other);
        var user=actor.Renew(actor.User,actor.Roles);Assert.Equal(a.Context.Info.SystemId,user.BoundSystemId);
        Assert.Throws<PermissionDeniedException>(()=>b.Records.Save(user,table,null,new Dictionary<string,object?>{{"Name","مرفوض"}}));
        Assert.Throws<PermissionDeniedException>(()=>b.Search.Global(user,"x"));
        Assert.Throws<PermissionDeniedException>(()=>b.Context.SaveDesign(b.Context.CloneDesign(),user));
        await Assert.ThrowsAsync<PermissionDeniedException>(()=>b.Diagnostics.InspectAsync(user));
        Assert.Equal(0,b.Records.Count(other,table));Assert.Empty(b.Context.Db.CheckIntegrity());
    }
    [Fact]
    public void Two_open_editors_cannot_replace_a_newer_committed_design()
    {
        using var env=new TestEnv();var (info,a,first)=env.NewSystem();var (b,second)=env.Open(info.SystemId);
        var stale=b.Context.CloneDesign();TestEnv.AddCustomers(a,first);stale.Settings.AutoBackupHours=3;
        Assert.Throws<HudHudException>(()=>b.Context.SaveDesign(stale,second));
        var (current,_)=env.Open(info.SystemId);Assert.NotNull(current.Context.Design.Table("Customers"));Assert.Empty(current.Context.Db.CheckIntegrity());
    }
    [Fact]
    public async Task Health_inspects_real_sqlite_audit_and_design_without_mutation()
    {
        using var env=new TestEnv();var (_,s,user)=env.NewSystem();TestEnv.AddCustomers(s,user);
        var version=s.Context.DesignVersion;var h=await s.Diagnostics.InspectAsync(user);
        Assert.True(h.Healthy,h.Summary());Assert.Equal(5,h.Checks.Count);Assert.Equal(version,s.Context.DesignVersion);
        Assert.True(h.WorkingSetBytes>0);Assert.True(h.ManagedBytes>0);
        Assert.All(s.Engine.Snapshot(),x=>Assert.Equal(0,x.Active));
        user.Revoke("انتهت");await Assert.ThrowsAsync<PermissionDeniedException>(()=>s.Diagnostics.InspectAsync(user));
    }
    [Fact]
    public async Task Coordinator_retries_only_opted_in_steps_and_compensates_backwards()
    {
        using var env=new TestEnv();var (_,s,u)=env.NewSystem();int tries=0;var undo=new List<int>();
        Task Revert(int n,CancellationToken ct){undo.Add(n);return Task.CompletedTask;}
        LocalStep<int>[] steps=[new("one","design",[],(_,_)=>++tries==1?throw new TimeoutException():Task.FromResult(2),Revert,true,1),
            new("two","design",["one"],(x,_)=>Task.FromResult(x["one"]*2),Revert),
            new("fail","design",["two"],(_,_)=>throw new IOException())];
        var c=s.Diagnostics.Coordinator;
        await Assert.ThrowsAsync<IOException>(()=>c.Run(u,"job",steps,TimeSpan.FromSeconds(5)));
        Assert.Equal(2,tries);Assert.Equal([4,2],undo);
        await Assert.ThrowsAsync<HudHudException>(()=>c.Run<int>(u,"job",[steps[0] with {ReplaySafe=false}],TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<HudHudException>(()=>c.Run<int>(u,"job",[steps[0] with {After=["one"]}],TimeSpan.FromSeconds(1)));
        Assert.Equal(2,tries);
    }
    [Fact]
    public async Task Duplicate_inflight_run_is_refused_and_cancellation_releases_key()
    {
        using var env=new TestEnv();var (_,s,u)=env.NewSystem();var c=s.Diagnostics.Coordinator;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var token=new CancellationTokenSource();
        LocalStep<int>[] steps=[new("wait","design",[],async (_,ct)=>{entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);return 1;})];
        var work=c.Run(u,"key",steps,TimeSpan.FromSeconds(10),token.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<HudHudException>(()=>c.Run(u,"key",steps,TimeSpan.FromSeconds(1)));
        token.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>work);
        var result=await c.Run<int>(u,"key",[new("next","design",[],(_,_)=>Task.FromResult(42))],TimeSpan.FromSeconds(5));
        Assert.Equal(42,result["next"]);
    }
    [Fact]
    public async Task Parallel_work_is_bounded_and_join_sees_only_direct_dependencies()
    {
        using var env=new TestEnv();var (_,s,u)=env.NewSystem();int active=0;
        var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs=Enumerable.Range(0,12).Select(i=>new LocalStep<int>(i.ToString(),"design",[],async (_,ct)=>{
            int n=Interlocked.Increment(ref active);Assert.InRange(n,1,3);if(n==3)start.TrySetResult();
            await start.Task.WaitAsync(ct);Interlocked.Decrement(ref active);return i;})).ToList();
        jobs.Add(new("join","design",["1","3"],(d,_)=>{Assert.Equal(2,d.Count);return Task.FromResult(d.Values.Sum());}));
        var result=await s.Diagnostics.Coordinator.Run(u,"parallel",jobs,TimeSpan.FromSeconds(5));
        Assert.Equal(4,result["join"]);Assert.Equal(0,active);
    }
    [Fact]
    public async Task Local_search_matches_sync_results_and_honors_cancellation()
    {
        using var env=new TestEnv();var (_,s,user)=env.NewSystem();var t=TestEnv.AddCustomers(s,user);
        s.Records.Save(user,t,null,new Dictionary<string,object?>{{"Name","هديل"}});
        var found=await s.Search.GlobalAsync(user,"هديل");Assert.NotEmpty(found);Assert.Equal(s.Search.Global(user,"هديل"),found);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>s.Search.GlobalAsync(user,"هديل",new CancellationToken(true)));
        Assert.All(s.Engine.Snapshot(),x=>Assert.Equal(0,x.Active));
    }
    [Fact]
    public async Task Cache_keeps_no_values_and_is_invalidated_by_design_change()
    {
        using var env=new TestEnv();var (info,s,u)=env.NewSystem();var d=s.Context.CloneDesign();var op=OperationTemplates.Create()[5];
        op.Status=OperationStatus.Published;op.SystemId=info.SystemId;d.ComplexOperations.Add(op);s.Context.SaveDesign(d,u);
        async Task<object?> Run(int n)=>(await s.Operations.RunAsync(u,op.OperationId,new Dictionary<string,object?>{{"Sales",new[]{n,n}}})).Outputs["Result"];
        Assert.Equal(2m,await Run(2));Assert.Equal(9m,await Run(9));Assert.Equal(1,s.Operations.PlanHits);
        d.ComplexOperations.Single().Nodes.Last().Expression="17";s.Context.SaveDesign(d,u);
        Assert.Equal(17m,await Run(1));Assert.Equal(1,s.Operations.PlanHits);
        u.Revoke("انتهت");await Assert.ThrowsAsync<PermissionDeniedException>(()=>Run(9));
    }
    [Theory]
    [InlineData("CONVERT(1,\"كم\",\"m\")",1000)] [InlineData("CONVERT(32,\"F\",\"C\")",0)]
    [InlineData("CONVERT(1,\"h\",\"s\")",3600)] [InlineData("CONVERT(1,\"kg\",\"g\")",1000)]
    public void Checked_unit_conversion(string text,int expected)=>Assert.Equal((decimal)expected,HudHudExpressionLanguage.Evaluate(text,new Dictionary<string,object?>()));
    [Theory]
    [InlineData("CONVERT(2,\"m\",\"s\")")] [InlineData("CONVERT(-1,\"K\",\"C\")")] [InlineData("CONVERT(1,\"kg\",\"?\")")]
    public void Invalid_conversions_are_rejected(string text)=>Assert.ThrowsAny<HudHudException>(()=>HudHudExpressionLanguage.Evaluate(text,new Dictionary<string,object?>()));
}
