using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    // Shared by the picker and compiler. Check even unreachable LOOKUP calls and defaults.
    public static bool IsParallelCandidate(ComplexOperation op)
    {
        if (!IsProjectionCandidate(op)) return false;
        try
        {
            return !op.Nodes.Select(n => n.Expression).Concat(op.Variables.Select(v => v.Default)).Append(op.IdempotencyKey)
                .Any(expr => !Blank(expr) && UsesLookup(HudHudExpressionLanguage.Check(expr)));
        }
        catch (HudHudException) { return false; }
    }

    // Reserve steps before dispatch, not after joining: the enclosing operation's remaining
    // allowance is shared across all workers, including speculative branches and failed attempts.
    private sealed class ParallelBudget(int remaining)
    {
        public void Take()
        {
            if (Interlocked.Decrement(ref remaining) < 0)
                throw new HudHudException(ErrorCategory.Security, "تجاوزت الفروع المتوازية حد خطوات العملية.");
        }
    }

    private sealed partial class Invocation
    {
        private static Task<(string Key, object? Value)[]> EvaluateExpressions(OperationNode node,
            Dictionary<string, object?> snapshot, string user, string[] roles, CancellationToken ct) =>
            Task.WhenAll(node.Bindings.Select(binding => Task.Run(() =>
                (binding.Key, HudHudExpressionLanguage.Evaluate(binding.Value, snapshot, user, roles)), ct)));

        private sealed record Branch(string Key, Plan Child, RunState State, Dictionary<string, object?> Args)
        {
            public async Task<(string Key, object? Value)> Invoke(ParallelBudget budget, CancellationToken ct) =>
                (Key, await new Invocation(State, Child, parallelBudget: budget).InvokeAsync(Args, ct).ConfigureAwait(false));
        }

        private static async Task<(string Key, object? Value)> JoinSelected(Branch selected, List<Branch> branches,
            ParallelBudget budget, CancellationToken ct)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task peers = Task.WhenAll(branches.Where(b => b != selected).Select(b => Task.Run(() => b.Invoke(budget, stop.Token), stop.Token)));
            // Use this worker for the selected calculation. It must not be queued behind a busy
            // speculative branch on a constrained pool.
            try { return await selected.Invoke(budget, ct).ConfigureAwait(false); }
            finally
            {
                // Only the selected outcome matters. Observe every other fault and drain even
                // on selected failure or caller cancellation, before retrying or leaving the node.
                stop.Cancel();
                await peers.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        private async Task<(string Key, object? Value)[]> InvokeBranches(OperationNode node, CancellationToken ct)
        {
            // Complete every mapping on the caller thread before launching any work. Only inert
            // copies cross the boundary; no inherited shared variables, debugger, queries or Tx.
            var maxRows = Math.Min(_op.MaxRows, run.MaxRows);
            var inputs = new ValueBudget(maxRows);
            var branches = new List<Branch>();
            foreach (var (key, child) in plan.Parallel[node.Id])
            {
                run.Check(ct);
                var definition = child.Definition;
                var args = new Dictionary<string, object?>(Names);
                foreach (var v in definition.Variables.Where(Input))
                {
                    if (_vars.TryGetValue(v.Name, out var value)) args[v.Name] = inputs.Copy(value);
                    else if (!v.Nullable && Blank(v.Default)) throw Invalid($"المدخل «{v.Name}» غير معيّن للفرع «{key}».");
                }
                var state = new RunState(run.Sys, run.Session, false, null, definition.MaxSteps, Math.Min(maxRows, definition.MaxRows));
                branches.Add(new(key, child, state, args));
            }

            var budget = new ParallelBudget(_stepCeiling - run.Trace.Count);
            try
            {
                if (node.AwaitBranch.Length == 0)
                    return await Task.WhenAll(branches.Select(b => Task.Run(() => b.Invoke(budget, ct), ct))).ConfigureAwait(false);
                var selected = branches.Single(b => Names.Equals(b.Key, node.AwaitBranch));
                return [await Task.Run(() => JoinSelected(selected, branches, budget, ct), ct).ConfigureAwait(false)];
            }
            finally
            {
                foreach (var branch in branches) run.Trace.AddRange(branch.State.Trace);
                run.Check(ct);
            }
        }
    }
}
