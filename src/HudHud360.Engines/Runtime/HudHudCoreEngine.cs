using System.Diagnostics;
using HudHud360.Core.Common;
using HudHud360.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Runtime;

public enum EngineState { Registered, Running, Suspended, Stopped, Failed }
public sealed record EngineStatus(string Name, Version Version, EngineState State, string[] Dependencies,
    int Active, long Calls, long Errors, double Milliseconds, string? LastError);
public sealed record EngineEvent(DateTimeOffset Time, string Engine, string Phase, Guid Trace, double Ms, string? Error);
public sealed record ExecutionFrame(string? SystemId, string? UserId, Guid Trace, int Depth, string Engine);
public sealed record EngineOptions(int Parallelism = 3, int History = 128, int MaxDepth = 48);

/// <summary>One owner per platform or open system. Factories are trusted host code only.
/// Dependencies specify initialization and admission order, not arbitrary service lookup by designs.</summary>
public sealed class HudHudCoreEngine : IDisposable
{
    private sealed class Slot(string name, Version version, Func<object> factory, string[] dependencies)
    {
        internal readonly string Name = name;
        internal readonly Version Version = version;
        internal readonly Func<object> Factory = factory;
        internal readonly string[] Dependencies = dependencies;
        internal Slot[] Closure = [];
        internal object? Instance;
        internal EngineState State;
        internal int Active;
        internal long Calls, Errors;
        internal double Ms;
        internal string? LastError;
        internal EngineStatus Status() => new(Name, Version, State, [..Dependencies], Active, Calls, Errors, Ms, LastError);
    }
    private readonly Lock _gate = new();
    private readonly Dictionary<string,Slot> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Slot> _order = [];
    private readonly Queue<EngineEvent> _events = new();
    private readonly AsyncLocal<ExecutionFrame?> _frame = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly ILogger _log;
    private readonly string? _systemId;
    private bool _cancelled;
    private bool _sealed, _closing, _closed, _starting;
    private int _inflight;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Action? OnDrained { get; set; }
    public Task Drained => _drained.Task;
    public EngineOptions Options { get; }
    public ExecutionFrame? Current => _frame.Value;
    public CancellationToken Shutdown { get; }
    public event Action<EngineEvent>? Published;
    internal HudHudCoreEngine(string? systemId, ILogger log, EngineOptions? options=null)
    {
        _systemId=systemId; _log=log; Options=options??new(); Shutdown=_stop.Token;
        if (Options is {Parallelism: <1 or >16} or {History: <1 or >2048} or {MaxDepth: <1 or >128})
            throw new ArgumentOutOfRangeException(nameof(options));
    }
    internal void Add(string name, Func<object> factory, params string[] dependencies) =>
        Register(name,Version.Parse(Platform.PlatformService.AppVersion),factory,dependencies);
    internal void Register(string name, Version version, Func<object> factory, params string[] dependencies)
    {
        lock (_gate)
        {
            if (_sealed || _closing || string.IsNullOrWhiteSpace(name) || _slots.Count>=256 ||
                version.Major!=Version.Parse(Platform.PlatformService.AppVersion).Major ||
                !_slots.TryAdd(name,new(name,version,factory,[..dependencies]))) throw new InvalidOperationException($"تسجيل غير متوافق أو مكرر: {name}");
        }
    }
    private Slot Find(string name) => _slots.TryGetValue(name,out var s) ? s : throw new InvalidOperationException($"محرك غير مسجل: {name}");
    internal void Start()
    {
        lock (_gate)
        {
            if (_sealed || _closing) throw new InvalidOperationException();
            _sealed=true;
            var path=new HashSet<Slot>();
            void Visit(Slot s)
            {
                if (s.Closure.Length!=0) return;
                if (!path.Add(s)) throw new InvalidOperationException($"اعتماد دائري: {s.Name}");
                var chain=new HashSet<Slot>{s};
                foreach (var key in s.Dependencies) { var dep=Find(key); Visit(dep); chain.UnionWith(dep.Closure); }
                s.Closure=[..chain]; path.Remove(s); _order.Add(s);
            }
            foreach(var s in _slots.Values) Visit(s);
            _starting=true;
            try
            {
                foreach(var s in _order)
                {
                    try { s.Instance=s.Factory()??throw new InvalidOperationException(s.Name); s.State=EngineState.Running; }
                    catch(Exception e) { s.State=EngineState.Failed; s.LastError=e.GetType().Name; throw; }
                }
            }
            catch { Release(); throw; }
            finally { _starting=false; }
        }
    }
    internal T Service<T>(string name) where T:class
    {
        lock(_gate)
        {
            var s=Find(name);
            if (!_starting) Check(s);
            return s.Instance as T ?? throw new InvalidOperationException(name);
        }
    }
    private void Check(Slot slot)
    {
        if (_closing) throw new ObjectDisposedException(nameof(HudHudCoreEngine));
        foreach(var s in slot.Closure) if(s.State!=EngineState.Running)
            throw new HudHudException(ErrorCategory.Conflict,$"المحرك غير متاح: {s.Name}");
        if(slot.State!=EngineState.Running) throw new InvalidOperationException(slot.Name);
    }
    internal void Suspend(string name) => Transition(name, EngineState.Suspended);
    internal void Resume(string name) => Transition(name, EngineState.Running);
    internal void Stop(string name) => Transition(name, EngineState.Stopped);
    private void Transition(string name,EngineState next)
    {
        lock(_gate)
        {
            var s=Find(name);
            if (_closing || s.Active!=0 || s.Instance==null || (next==EngineState.Suspended && s.State!=EngineState.Running))
                throw new InvalidOperationException(name);
            if(next==EngineState.Running) foreach(var d in s.Dependencies) Check(Find(d));
            s.State=next;
        }
    }
    internal void Restart(string name)
    {
        lock(_gate)
        {
            var s=Find(name);
            // Never invalidate a reference captured by another initialized service.
            if(_closing || !_sealed || s.Active!=0 || _order.Any(x=>x!=s && x.Closure.Contains(s))) throw new InvalidOperationException(name);
            foreach(var d in s.Dependencies) Check(Find(d));
            var next=s.Factory()??throw new InvalidOperationException(name);
            var old=s.Instance; s.Instance=next; s.State=EngineState.Running;
            if(!ReferenceEquals(old,next)) (old as IDisposable)?.Dispose();
        }
    }
    public EngineStatus[] Snapshot() { lock(_gate) return _order.Select(x=>x.Status()).ToArray(); }
    public EngineEvent[] History() { lock(_gate) return _events.ToArray(); }
    internal IDisposable Enter(string name, UserSession? actor=null) => Begin(name,actor);
    private Call Begin(string name,UserSession? actor)
    {
        if (_systemId!=null) actor?.DemandSystem(_systemId);
        var parent=_frame.Value;
        if (parent?.Depth>=Options.MaxDepth) throw new HudHudException(ErrorCategory.Conflict,"تجاوز عمق استدعاء المحركات.");
        var next=new ExecutionFrame(_systemId,actor?.User.Id??parent?.UserId,parent?.Trace??Guid.NewGuid(),(parent?.Depth??0)+1,name);
        lock(_gate)
        {
            var s=Find(name); Check(s);
            foreach(var dep in s.Closure) dep.Active++;
            _inflight++; _frame.Value=next;
            return new Call(this,s,next,parent);
        }
    }
    private sealed class Call(HudHudCoreEngine owner,Slot slot,ExecutionFrame frame,ExecutionFrame? parent):IDisposable
    {
        private readonly long _start=Stopwatch.GetTimestamp();
        private int _done;
        internal string? Error;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _done,1)!=0)return;
            owner._frame.Value=parent;
            owner.Finish(slot,new(DateTimeOffset.UtcNow,slot.Name,Error==null?"completed":"failed",frame.Trace,Stopwatch.GetElapsedTime(_start).TotalMilliseconds,Error));
        }
    }
    internal T Invoke<T>(string name,UserSession? user,Func<T> work)
    {
        using var call=Begin(name,user);
        try {return work();} catch(Exception e){call.Error=e.GetType().Name;throw;}
    }
    internal async Task<T> InvokeAsync<T>(string name,UserSession? user,Func<Task<T>> work,Func<T,bool>? success=null)
    {
        using var call=Begin(name,user);
        try {var value=await work().ConfigureAwait(false); if(success!=null&&!success(value))call.Error="Rejected"; return value;}
        catch(Exception e){call.Error=e.GetType().Name;throw;}
    }
    private void Finish(Slot s,EngineEvent ev)
    {
        Action<EngineEvent>? listeners;
        lock(_gate)
        {
            foreach(var x in s.Closure)x.Active--;
            s.Calls++;s.Ms+=ev.Ms;
            if(ev.Error!=null){s.Errors++;s.LastError=ev.Error;}
            if(_events.Count==Options.History)_events.Dequeue(); _events.Enqueue(ev);
            listeners=Published;
            if(--_inflight==0 && _closing && _cancelled)Release();
        }
        if(ev.Error!=null) _log.LogWarning("Engine {Engine} trace {Trace}: {Code}",s.Name,ev.Trace,ev.Error);
        if(listeners!=null) foreach(Action<EngineEvent> callback in listeners.GetInvocationList())
            try{callback(ev);}catch(Exception e){_log.LogWarning("Engine event subscriber: {Code}",e.GetType().Name);}
    }
    private void Release()
    {
        if(_closed)return;
        _closed=_closing=true;
        for(int i=_order.Count-1;i>=0;i--)
        {
            var s=_order[i];
            try{(s.Instance as IDisposable)?.Dispose();}catch(Exception e){s.LastError=e.GetType().Name;s.Errors++;}
            s.Instance=null; if(s.State!=EngineState.Failed)s.State=EngineState.Stopped;
        }
        Published=null;
        try{OnDrained?.Invoke();_drained.TrySetResult();}catch(Exception e){_drained.TrySetException(e);}
        OnDrained=null;
        // The shutdown source outlives Dispose() while calls are in flight (deferred release):
        // disposing it here would make Shutdown-token registrations throw ObjectDisposedException.
        try{_stop.Dispose();}catch(ObjectDisposedException){}
    }
    public void Dispose()
    {
        lock(_gate){if(_closing)return;_closing=true;}
        try{_stop.Cancel();}catch(AggregateException e){_log.LogWarning("Shutdown errors: {Count}",e.InnerExceptions.Count);}
        lock(_gate){_cancelled=true;if(_inflight==0) Release();}
        // _stop is disposed in Release() once the last in-flight call drains (see above) — during
        // the drain window the Shutdown token must stay registrable.
    }
}
