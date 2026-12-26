using System.Diagnostics;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Engines.System;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;

using HudHud360.Core.Expressions;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private sealed partial class Invocation
    {
        /// <summary>
        /// Synchronous twin of <c>InvokeAsync</c> for the side-effect-free projection subset
        /// (<see cref="IsProjectionCandidate"/>: Start/Comment/End/Return/Stop/Set/If/Switch/Validate with no
        /// retries). Record saving and query/KPI evaluation call projections synchronously, so they must never
        /// block on a Task (HH-008): this path runs the same interpreter steps directly, with no async machinery,
        /// no synchronization-context capture and therefore no deadlock surface. Any other node kind is refused.
        /// </summary>
        public Dictionary<string, object?> InvokeSync(Dictionary<string, object?> args, CancellationToken parent)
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
                if (run.Tx != null && !Blank(_op.IdempotencyKey))
                {
                    // Read-only duplicate-request check, identical to the async path. The projection subset
                    // cannot write records, so no digest is ever recorded here.
                    var key = Eval(_op.IdempotencyKey);
                    if (key is not (string or decimal or int or long or Guid) || Values.IsEmpty(key)) throw Invalid("مفتاح منع التكرار مطلوب كنص أو رقم أو معرّف.");
                    string canonical = key is decimal amount ? amount.ToString("G29", Values.Inv) : Convert.ToString(key, Values.Inv)!;
                    string digest = SystemContext.Sha256(Json.Serialize(new[] { _op.OperationId, canonical }, false));
                    if (!run.Debug && run.Tx.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='_hh_operation_requests'") > 0 &&
                        run.Tx.ExecuteScalar<long>("SELECT count(*) FROM _hh_operation_requests WHERE digest=@digest", new { digest }) > 0)
                        throw new HudHudException(ErrorCategory.Conflict, "سبق تنفيذ هذا الطلب؛ تحقق من مفتاح منع التكرار.");
                }
                if (run.Before != null) throw Invalid("لا يدعم المسار المتزامن للعمليات المرتبطة نقاط إيقاف المصحح.");
                node = plan.Start;
                while (true)
                {
                    run.Step(ct);
                    if (run.Trace.Count >= _stepCeiling) throw new HudHudException(ErrorCategory.Security, "تجاوز حد الخطوات. راجع شرط الخروج.");
                    parallelBudget?.Take();
                    EnterGroup(node.Group);
                    var frame = new OperationFrame(node.Id, node.ToString(), run.Debug ? run.Snapshots.Capture(_vars) : new Dictionary<string, object?>(), 0);
                    run.Check(ct);
                    int index = run.Trace.Count;
                    run.Trace.Add(frame);
                    long start = Stopwatch.GetTimestamp();
                    string next;
                    try { next = ExecuteStepSync(node, ct); }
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
                throw new HudHudException(error?.Category ?? ErrorCategory.Unexpected, $"العملية «{_op.Name}» / «{node?.ToString() ?? "المدخلات"}»: {message}");
            }
        }

        private string ExecuteStepSync(OperationNode n, CancellationToken ct)
        {
            // Same recoverable-node semantics as ExecuteStep, minus the retry delay: projection
            // candidates are validated to have Retries == 0, so a retry request here is a hard error.
            var recoverable = n.Retries > 0 || n.Optional || !Blank(n.OnError);
            var saved = recoverable ? new Dictionary<string, object?>(_vars, Names) : null;
            var shared = recoverable ? new Dictionary<string, object?>(run.Shared, Names) : null;
            try
            {
                var next = DispatchSync(n, ct);
                run.Check(ct);
                return next;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HudHudException { Category: ErrorCategory.Validation or ErrorCategory.Expression or ErrorCategory.NotFound } || ex is OperationCanceledException))
            {
                if (saved != null && shared != null)
                {
                    _vars.Clear(); run.Shared.Clear();
                    foreach (var pair in saved) _vars.Add(pair.Key, pair.Value);
                    foreach (var pair in shared) run.Shared.Add(pair.Key, pair.Value);
                }
                if (n.Retries > 0) throw Invalid("المسار المتزامن للعمليات المرتبطة لا يدعم إعادة المحاولة.");
                if (!Blank(n.OnError) || n.Optional)
                {
                    _vars["Error"] = ex is OperationCanceledException ? "انتهت مهلة الخطوة" : "فشلت الخطوة";
                    return Blank(n.OnError) ? n.Next : n.OnError;
                }
                if (ex is OperationCanceledException) throw Invalid("انتهت مهلة الخطوة؛ عدّل زمن التنفيذ.");
                throw;
            }
        }

        private string DispatchSync(OperationNode n, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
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
                default: throw Invalid($"العقدة «{n.Kind}» غير مسموحة في العملية المرتبطة المتزامنة.");
            }
            return n.Next;
        }
    }
}
