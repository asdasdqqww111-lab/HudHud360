using System.Collections.Concurrent;
using HudHud360.Core.Common;
using HudHud360.Security;

namespace HudHud360.Engines.Runtime;

/// <summary>Trusted local steps, never deserialized from design files. Retries require an explicit
/// replay-safe declaration. Compensation is best effort, after all running siblings have settled.</summary>
internal sealed record LocalStep<T>(string Id,string Engine,string[] After,
    Func<IReadOnlyDictionary<string,T>,CancellationToken,Task<T>> Run,
    Func<T,CancellationToken,Task>? Undo=null, bool ReplaySafe=false, int Retries=0);

internal sealed class LocalCoordinator(HudHudCoreEngine engine)
{
    private readonly ConcurrentDictionary<string,byte> _busy=[];
    private readonly SemaphoreSlim _workers=new(engine.Options.Parallelism);
    private readonly AsyncLocal<bool> _inStep=new();
    internal async Task<IReadOnlyDictionary<string,T>> Run<T>(UserSession actor,string key,IReadOnlyList<LocalStep<T>> steps,
        TimeSpan limit,CancellationToken ct=default)
    {
        if(_inStep.Value || steps.Count is <1 or >128 || limit<=TimeSpan.Zero || limit>TimeSpan.FromMinutes(30))
            throw new HudHudException(ErrorCategory.Validation,"خطة التنفيذ غير صالحة أو متداخلة.");
        var all=steps.Select(x=>x with {After=[..x.After]}).ToList();
        var known=engine.Snapshot().Where(x=>x.State==EngineState.Running).Select(x=>x.Name).ToHashSet();
        var ids=new HashSet<string>();
        foreach(var s in all)
            if(!known.Contains(s.Engine)||string.IsNullOrWhiteSpace(s.Id)||!ids.Add(s.Id)||s.After.Length>128||s.After.Distinct().Count()!=s.After.Length||
               s.Retries is <0 or >3 || s.Retries!=0&&!s.ReplaySafe)throw new HudHudException(ErrorCategory.Validation,"خطوة غير صالحة أو مكررة.");
        var done=new HashSet<string>();var layers=new List<LocalStep<T>[]>();
        while(all.Count!=0)
        {
            var ready=all.Where(x=>x.After.All(done.Contains)).ToArray();
            if(ready.Length==0)throw new HudHudException(ErrorCategory.Validation,"تبعية مفقودة أو دائرية.");
            layers.Add(ready);foreach(var step in ready){done.Add(step.Id);all.Remove(step);}
        }
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct,engine.Shutdown);
        cancel.CancelAfter(limit);
        var token=cancel.Token;
        var completed=new ConcurrentStack<(LocalStep<T> Step,T Result)>();
        var results=new ConcurrentDictionary<string,T>();
        async Task RunStep(LocalStep<T> step)
        {
            await _workers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                _inStep.Value=true;
                var inputs=step.After.ToDictionary(id=>id,id=>results[id]);
                for(int attempt=0;;attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var value=await engine.InvokeAsync(step.Engine,actor,()=>step.Run(inputs,token)).ConfigureAwait(false);
                        completed.Push((step,value)); results[step.Id]=value; return;
                    }
                    catch(Exception ex) when(attempt<step.Retries && (ex is TimeoutException || ex is Microsoft.Data.Sqlite.SqliteException {SqliteErrorCode:5 or 6}))
                    { await Task.Delay(30<<attempt,token).ConfigureAwait(false); }
                }
            }
            catch{cancel.Cancel();throw;}
            finally{_inStep.Value=false;_workers.Release();}
        }
        if(!_busy.TryAdd(key,0))throw new HudHudException(ErrorCategory.Conflict,"الطلب قيد التنفيذ بالفعل.");
        try
        {
            foreach(var layer in layers)
            {
                token.ThrowIfCancellationRequested();
                await Task.WhenAll(layer.Select(step=>Task.Run(()=>RunStep(step),token))).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();return results;
        }
        catch(Exception original)
        {
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            List<Exception> errors=[original];
            while(completed.TryPop(out var pair))if(pair.Step.Undo!=null)
                try{await pair.Step.Undo(pair.Result,budget.Token).ConfigureAwait(false);}catch(Exception e){errors.Add(e);}
            if(errors.Count>1)throw new AggregateException(errors);
            throw;
        }
        finally{_busy.TryRemove(key,out _);}
    }
}
