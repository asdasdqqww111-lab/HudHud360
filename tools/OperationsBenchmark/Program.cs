using System.Diagnostics;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Platform;
using HudHud360.Security;

var root = Directory.CreateTempSubdirectory("hh-ops-bench-");
try
{
    var platform = new PlatformService(new PlatformPaths(root.FullName), new KeyFileProtector(Path.Combine(root.FullName,"keys","bench.key")));
    var ps = platform.Security.SetupFirstAdmin("owner", "قياس معزول", Guid.NewGuid().ToString("N")+"!Az1");
    var info = platform.CreateSystem(ps,new NewSystemRequest{Name="قياس محرك العمليات"});
    using var sys = platform.Open(ps,info.SystemId);
    var user = platform.Security.IssueSystemSession(ps,sys);
    var d = sys.Context.CloneDesign();
    var invoice = OperationTemplates.Create()[0];
    var average = OperationTemplates.Create()[5];
    var parallel = OperationTemplates.Create()[12];
    foreach(var op in new[]{invoice,average,parallel})
    {
        op.SystemId=info.SystemId; op.Status=OperationStatus.Published;
        d.ComplexOperations.Add(op);
    }
    sys.Context.SaveDesign(d,user);
    async Task Measure(ComplexOperation op, Dictionary<string,object?> input, decimal expected)
    {
        var times = new List<double>();
        for(int i=0;i<=100;i++)
        {
            var start=Stopwatch.GetTimestamp();
            var output=await sys.Operations.RunAsync(user,op.OperationId,input);
            var ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(!Equals(output.Outputs["Result"],expected)) throw new Exception("Unexpected result: "+op.Name);
            if(i>0) times.Add(ms);
        }
        times.Sort();
        Console.WriteLine($"{op.Name}: n=100, p50={(times[49]+times[50])/2:0.000} ms, p95={times[94]:0.000} ms, verified={expected}");
    }
    await Measure(invoice,new(){["Quantity"]=2,["UnitPrice"]=100,["DiscountRate"]=10,["TaxRate"]=15},207m);
    await Measure(average,new(){["Sales"]=Enumerable.Range(1,1000).ToArray()},500.5m);
    await Measure(parallel,new(){["Revenue"]=100,["Cost"]=20,["Rate"]=10},70m);
}
finally { HudHud360.Data.Sqlite.SqliteDb.ReleaseAll(); root.Delete(true); }
