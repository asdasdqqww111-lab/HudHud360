using System.Diagnostics;
using HudHud360.Domain.Security;
using HudHud360.Security;
using HudHud360.Engines.Design;
using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Runtime;

public sealed record SystemHealth(int Version, long ManagedBytes, long WorkingSetBytes, double CpuMs,
    IReadOnlyDictionary<string,string[]> Checks, EngineStatus[] Engines)
{
    public bool Healthy=>Checks.Values.All(x=>x.Length==0)&&Engines.All(x=>x.State==EngineState.Running);
    public string Summary()=>string.Join("\n",new[]{Healthy?"اجتاز النظام الفحوص المحددة":"توجد ملاحظات تستدعي المراجعة",
        $"التصميم: {Version} | الذاكرة المُدارة: {ManagedBytes/1048576} م.ب | العملية: {WorkingSetBytes/1048576} م.ب",
        $"وقت المعالج التراكمي: {CpuMs:F0} م.ث | المحركات: {Engines.Length}",""}
        .Concat(Checks.OrderBy(c=>c.Key).Select(c=>$"{c.Key}: "+(c.Value.Length==0?"سليم":$"{c.Value.Length} — "+string.Join("؛ ",c.Value.Take(3)))))
        .Concat(["","المحرك | الاستدعاءات | الأخطاء | مجموع الزمن (م.ث)"])
        .Concat(Engines.Select(x=>$"{x.Name} | {x.Calls} | {x.Errors} | {x.Milliseconds:F2}")));
}

/// <summary>Non-mutating checks against this open system only. No telemetry or record values.</summary>
public sealed class SystemDiagnostics
{
    private readonly SystemServices _sys;
    internal readonly LocalCoordinator Coordinator;
    internal SystemDiagnostics(SystemServices sys){_sys=sys;Coordinator=new(sys.Engine);}
    public Task<SystemHealth> InspectAsync(UserSession actor,CancellationToken ct=default)=>
        _sys.Engine.InvokeAsync("diagnostics",actor,async ()=>
        {
            actor.Demand(SystemPermission.Design);
            var c=_sys.Context;var version=c.DesignVersion;
            LocalStep<string[]> Probe(string id,string service,Func<string[]> check,params string[] after)=>
                new(id,service,after,(_,token)=>{token.ThrowIfCancellationRequested();actor.Demand(SystemPermission.Design);return Task.FromResult(check());},ReplaySafe:true,Retries:1);
            var checks=await Coordinator.Run<string[]>(actor,"system-health",[
                Probe("قاعدة البيانات والمفاتيح الخارجية","database",()=>c.Db.CheckIntegrity().ToArray()),
                Probe("المراجع","design",()=>DesignDependencyService.BrokenReferences(c.CloneDesign()).ToArray()),
                Probe("المخطط","design",()=>c.Schema.Plan(c.CloneDesign()).Errors.ToArray(),"قاعدة البيانات والمفاتيح الخارجية"),
                Probe("سلسلة التدقيق","audit",()=>_sys.Audit.VerifyChain().Intact?[]:["انقطاع في تسلسل سجل التدقيق"],"قاعدة البيانات والمفاتيح الخارجية"),
                Probe("العمليات المنشورة","operations",()=>{
                    var issues=new List<string>();
                    foreach(var op in c.CloneDesign().ComplexOperations.Where(o=>o.Status==OperationStatus.Published))
                    {
                        ct.ThrowIfCancellationRequested();
                        try{_sys.Operations.Validate(op);}catch(Core.Common.HudHudException e){issues.Add($"{op.Name}: {e.UserMessage}");}
                    }
                    return issues.ToArray();},"المراجع")],TimeSpan.FromMinutes(3),ct).ConfigureAwait(false);
            actor.Demand(SystemPermission.Design);
            if(version!=c.DesignVersion)throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Conflict,"تغير التصميم أثناء الفحص. أعد المحاولة.");
            using var process=Process.GetCurrentProcess();
            return new SystemHealth(version,GC.GetTotalMemory(false),process.WorkingSet64,process.TotalProcessorTime.TotalMilliseconds,checks,_sys.Engine.Snapshot());
        });
}
