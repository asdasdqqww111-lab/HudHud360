using System.Collections;
using System.Diagnostics;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Engines.System;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private sealed partial class Invocation(RunState run, Plan plan, int parentCeiling = int.MaxValue, ParallelBudget? parallelBudget = null)
    {
        private readonly int _stepCeiling = Math.Min(parentCeiling, run.Trace.Count + plan.Definition.MaxSteps);
        private readonly ComplexOperation _op = plan.Definition;
        private readonly Dictionary<string, OperationVariable> _declarations = plan.Definition.Variables.ToDictionary(v => v.Name, Names);
        private readonly Dictionary<string, object?> _vars = new(Names);
        private readonly Stack<string> _points = new();
        private readonly Stack<LoopState> _loops = new();
        private readonly ValueBudget _budget = new(parallelBudget == null ? plan.Definition.MaxRows : run.MaxRows);
        private string? _group;
        private sealed class LoopState(OperationNode node, int count, IList? items)
        {
            public OperationNode Node { get; } = node;
            public int Count { get; } = count;
            public IList? Items { get; } = items;
            public int Iteration { get; set; }
        }

        private object? Eval(string expression, Dictionary<string, object?>? scope = null) =>
            HudHudExpressionLanguage.Evaluate(expression, scope ?? _vars, run.Session.UserName, run.Roles);
        private static bool Condition(object? x) => x is bool b ? b : throw Invalid("استخدم شرطاً يعيد قيمة منطقية.");
        private static IList Items(object? value) => value as IList ?? throw Invalid("المطلوب قائمة أو جدول بيانات.");
        private Dictionary<string, object?> Bind(OperationNode node, Dictionary<string, object?>? scope = null) =>
            node.Bindings.ToDictionary(kv => kv.Key, kv => Eval(kv.Value, scope), Names);

        private object? Prepare(string key, object? value)
        {
            value = _budget.Copy(value);
            if (!_declarations.TryGetValue(key, out var v)) return value;
            if (v.Scope == S.Group && v.Group != _group) throw Invalid($"المتغير «{key}» خارج مجموعته.");
            return Typed(v, value);
        }
        private void Store(string key, object? value)
        {
            _vars[key] = value;
            if (_declarations.GetValueOrDefault(key)?.Scope == S.Shared) run.Shared[key] = value;
        }
        private void Set(string key, object? value) => Store(key, Prepare(key, value));

        private void Initialize(OperationVariable v)
        {
            if (v.Scope == S.Shared && run.Shared.TryGetValue(v.Name, out var existing)) Set(v.Name, existing);
            else if (!Blank(v.Default)) Set(v.Name, Eval(v.Default));
            else if (v.Scope == S.Input || v.Nullable) Set(v.Name, null); // Field may instead bind on a single-row Read.
        }
        private void EnterGroup(string group)
        {
            if (_group == group) return;
            foreach (var v in _declarations.Values.Where(v => v.Scope == S.Group)) _vars.Remove(v.Name);
            _group = group;
            foreach (var v in _declarations.Values.Where(v => v.Scope == S.Group && v.Group == group)) Initialize(v);
        }

        public async Task<Dictionary<string, object?>> InvokeAsync(Dictionary<string, object?> args, CancellationToken parent)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(parent);
            deadline.CancelAfter(_op.TimeoutMs);
            var ct = deadline.Token;
            OperationNode? node = null;
            try
            {
                foreach (var (key, value) in args)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!_declarations.TryGetValue(key, out var v) || !Input(v)) throw Invalid($"المتغير «{key}» ليس مدخلاً معلناً.");
                    Set(key, value);
                }
                foreach (var v in _declarations.Values.Where(v => v.Scope != S.Group && !_vars.ContainsKey(v.Name)))
                {
                    ct.ThrowIfCancellationRequested();
                    Initialize(v);
                }
                string? digest = null;
                int initialWrites = run.Tx?.OperationCount ?? 0;
                if (run.Tx != null && !Blank(_op.IdempotencyKey))
                {
                    var key = Eval(_op.IdempotencyKey);
                    if (key is not (string or decimal or int or long or Guid) || Values.IsEmpty(key)) throw Invalid("مفتاح منع التكرار مطلوب كنص أو رقم أو معرّف.");
                    string? canonical = key is decimal amount ? amount.ToString("G29", Values.Inv) : Convert.ToString(key, Values.Inv);
                    digest = SystemContext.Sha256(Json.Serialize(new[] { _op.OperationId, canonical }, false));
                    if (!run.Debug && run.Tx.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='_hh_operation_requests'") > 0 &&
                        run.Tx.ExecuteScalar<long>("SELECT count(*) FROM _hh_operation_requests WHERE digest=@digest", new { digest }) > 0)
                        throw new HudHudException(ErrorCategory.Conflict, "سبق تنفيذ هذا الطلب؛ تحقق من مفتاح منع التكرار.");
                }
                node = plan.Start;
                while (true)
                {
                    run.Step(ct);
                    if (run.Trace.Count >= _stepCeiling) throw new HudHudException(ErrorCategory.Security, "تجاوز حد الخطوات. راجع شرط الخروج.");
                    parallelBudget?.Take();
                    EnterGroup(node.Group);
                    var frame = new OperationFrame(node.Id, node.ToString(), run.Debug ? run.Snapshots.Capture(_vars) : new Dictionary<string, object?>(), 0);
                    if (run.Before != null) await run.Before(frame, ct).WaitAsync(ct).ConfigureAwait(false);
                    run.Check(ct);
                    int index = run.Trace.Count;
                    run.Trace.Add(frame);
                    long start = Stopwatch.GetTimestamp();
                    string next;
                    try { next = await ExecuteStep(node, ct).ConfigureAwait(false); }
                    finally { run.Trace[index] = frame with { DurationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds }; }
                    run.Check(ct);
                    if (Terminal(node.Kind)) break;
                    node = plan.Nodes[next];
                }
                if (_points.Count != 0) throw Invalid("معاملة لم تُغلق.");
                var output = new Dictionary<string, object?>(Names);
                foreach (var v in _declarations.Values.Where(v => v.Scope == S.Output)) output[v.Name] = Typed(v, _vars.GetValueOrDefault(v.Name));
                if (node.Kind == K.Return && (!Blank(node.Expression) || !Blank(node.Target)))
                {
                    if (!_vars.TryGetValue(Target(node), out var value)) throw Invalid("متغير الإرجاع غير معيّن.");
                    output[Target(node)] = value;
                }
                if (!run.Debug && digest != null && run.Tx!.OperationCount > initialWrites)
                {
                    // Local system metadata only. Claim the hashed request atomically with its effects; on
                    // conflict the enclosing transaction rolls back every record, audit row and deferred event.
                    run.Tx.Execute("CREATE TABLE IF NOT EXISTS _hh_operation_requests (digest TEXT PRIMARY KEY)");
                    if (run.Tx.Execute("INSERT OR IGNORE INTO _hh_operation_requests(digest) VALUES (@digest)", new { digest }) != 1)
                        throw new HudHudException(ErrorCategory.Conflict, "سبق تنفيذ هذا الطلب؛ تحقق من مفتاح منع التكرار.");
                }
                return output;
            }
            catch (OperationCanceledException) when (!parent.IsCancellationRequested && ct.IsCancellationRequested)
            { throw Invalid($"انتهت مهلة العملية «{_op.Name}» عند «{node}»."); }
            catch (OperationCanceledException) { throw; }
            catch (PermissionDeniedException) { throw; }
            catch (Exception ex)
            {
                var error = ex as HudHudException;
                string message = ex is ValidationFailedException ? "تعذر حفظ السجل؛ راجع الحقول الإلزامية وقواعد التحقق والتفرّد." :
                    error?.UserMessage ?? "تعذر التنفيذ. راجع القيم والأنواع والقيود.";
                throw new HudHudException(error?.Category ?? ErrorCategory.Unexpected, $"العملية «{_op.Name}» / «{node?.ToString() ?? "المدخلات"}»: {message}", ex);
            }
        }

        private async Task<string> ExecuteStep(OperationNode n, CancellationToken ct)
        {
            // Recoverable nodes must not leave variable assignments behind on failure or timeout.
            var recoverable = n.Retries > 0 || n.Optional || !Blank(n.OnError);
            var saved = recoverable ? new Dictionary<string, object?>(_vars, Names) : null;
            var shared = recoverable ? new Dictionary<string, object?>(run.Shared, Names) : null;
            for (var attempt = 0; ; attempt++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (n.TimeoutMs > 0) timeout.CancelAfter(n.TimeoutMs);
                try
                {
                    var next = await Dispatch(n, timeout.Token).ConfigureAwait(false);
                    run.Check(timeout.Token);
                    return next;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HudHudException { Category: ErrorCategory.Validation or ErrorCategory.Expression or ErrorCategory.NotFound } || ex is OperationCanceledException && timeout.IsCancellationRequested))
                {
                    if (saved != null && shared != null)
                    {
                        _vars.Clear(); run.Shared.Clear();
                        foreach (var pair in saved) _vars.Add(pair.Key, pair.Value);
                        foreach (var pair in shared) run.Shared.Add(pair.Key, pair.Value);
                    }
                    if (attempt < n.Retries) { await Task.Delay(25 * (attempt + 1), ct).ConfigureAwait(false); continue; }
                    if (!Blank(n.OnError) || n.Optional)
                    {
                        _vars["Error"] = ex is OperationCanceledException ? "انتهت مهلة الخطوة" : "فشلت الخطوة";
                        return Blank(n.OnError) ? n.Next : n.OnError;
                    }
                    if (ex is OperationCanceledException) throw Invalid("انتهت مهلة الخطوة؛ عدّل زمن التنفيذ.");
                    throw;
                }
            }
        }

        private async Task<string> Dispatch(OperationNode n, CancellationToken ct)
        {
            switch (n.Kind)
            {
                case K.Start or K.End or K.Comment: break;
                case K.Stop: throw Invalid("أوقفت العملية دون حفظ التغييرات.");
                case K.Return:
                    if (!Blank(n.Expression)) Set(Target(n), Eval(n.Expression));
                    break;
                case K.Set: Set(n.Target, Eval(n.Expression)); break;
                case K.If: return Condition(Eval(n.Expression)) ? n.Next : n.Alternate;
                case K.Validate:
                    if (!Condition(Eval(n.Expression))) throw Invalid("لم يتحقق الشرط. راجع قيم المدخلات.");
                    break;
                case K.Switch: return n.Cases.GetValueOrDefault(Values.Text(Eval(n.Expression)), n.Alternate);
                case K.While or K.DoWhile or K.Repeat or K.ForEach: return Iterate(n);
                case K.Break: return _loops.Pop().Node.Alternate;
                case K.Continue: return _loops.Peek().Node.Id;
                case K.Wait:
                    long delay = Integer(Eval(n.Expression));
                    if (delay is < 0 or > 600_000) throw Invalid("زمن الانتظار غير صالح (مللي ثانية).");
                    await Task.Delay((int)delay, ct).ConfigureAwait(false);
                    break;
                case K.Call:
                    var child = await new Invocation(run, plan.Calls[n.Id], _stepCeiling).InvokeAsync(Bind(n), ct).ConfigureAwait(false);
                    foreach (var v in _declarations.Values.Where(v => v.Scope == S.Shared && run.Shared.ContainsKey(v.Name))) Set(v.Name, run.Shared[v.Name]);
                    Set(n.Target, child);
                    break;
                case K.Parallel:
                    var results = n.ParallelOperations.Count == 0
                        ? await EvaluateExpressions(n, new(_vars, Names), run.Session.UserName, run.Roles, ct).ConfigureAwait(false)
                        : await InvokeBranches(n, ct).ConfigureAwait(false);
                    var prepared = results.Select(x => (x.Key, Value: Prepare(x.Key, x.Value))).ToArray();
                    run.Check(ct);
                    foreach (var (key, result) in prepared) Store(key, result);
                    break;
                case K.Begin:
                    var name = "op_" + ++run.Checkpoint;
                    run.Tx!.Savepoint(name); _points.Push(name);
                    break;
                case K.Commit: run.Tx!.Transaction.Release(_points.Pop()); break;
                case K.Rollback: run.Tx!.RollbackTo(_points.Pop()); break;
                case K.Filter or K.Sort or K.Group or K.Map or K.Merge: Transform(n, ct); break;
                case K.ExportExcel or K.CreateWord or K.CreatePresentation: Office(n); break;
                default: Data(n); break;
            }
            return n.Next;
        }

        private string Iterate(OperationNode n)
        {
            if (!_loops.TryPeek(out var state) || state.Node.Id != n.Id)
            {
                var list = n.Kind == K.ForEach ? Items(Eval(n.Expression)) : null;
                long count = n.Kind == K.Repeat ? Integer(Eval(n.Expression)) : list?.Count ?? _op.MaxSteps;
                if (count < 0 || count > _op.MaxSteps) throw Invalid("عدد التكرارات خارج الحد المسموح.");
                state = new(n, (int)count, list); _loops.Push(state);
            }
            bool more = n.Kind switch
            {
                K.While => Condition(Eval(n.Expression)),
                K.DoWhile => state.Iteration == 0 || Condition(Eval(n.Expression)),
                _ => state.Iteration < state.Count
            };
            if (!more) { _loops.Pop(); return n.Alternate; }
            if (!Blank(Target(n))) Set(Target(n), state.Items == null ? (long)state.Iteration : state.Items[state.Iteration]);
            state.Iteration++;
            return n.Next;
        }
    }
}
