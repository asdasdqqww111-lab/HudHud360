using System.Globalization;
using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Design;
using HudHud360.Engines.Notifications;
using HudHud360.Engines.Rules;
using HudHud360.Engines.Tasks;
using HudHud360.Engines.Templates;
using HudHud360.Engines.Transactions;
using HudHud360.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines.Blocks;

/// <summary>A record flowing through a block graph (keeps its table so fields can be resolved).</summary>
public sealed record BlockRecord(TableDef Table, Dictionary<string, object?> Values)
{
    public long? Id => Values.TryGetValue(SystemColumns.Id, out var v) && Core.Expressions.Values.TryNumber(v, out var d) ? (long)d : null;
    public override string ToString() => Table.DisplayField is { } f && Values.TryGetValue(f.Name, out var v) ? Core.Expressions.Values.Text(v) : $"{Table} #{Id}";
}

public sealed class BlockRunContext
{
    public required UserSession Session { get; init; }
    public IActionHost? Host { get; init; }
    public TableDef? Table { get; init; }
    public long? RecordId { get; init; }
    public Dictionary<string, object?> Record { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int Depth { get; init; }
    /// <summary>When true, data-changing blocks are simulated and logged (test mode).</summary>
    public bool DryRun { get; init; }
    /// <summary>When set, data.create/data.update/data.delete blocks join this transaction (atomic multi-step).</summary>
    public Transactions.TxScope? Tx { get; init; }
    /// <summary>Optional trace sink for the Block Debugger: one event per step, input and output.</summary>
    public Action<BlockTraceEvent>? OnTrace { get; init; }
}

public sealed class BlockRunResult
{
    public bool Success { get; set; } = true;
    public string? Error { get; set; }
    public string? FailedNodeId { get; set; }
    public List<string> Log { get; } = [];
    public int Steps { get; set; }
}

/// <summary>One trace event emitted by the block engine while a graph runs — the data the Block Debugger displays.</summary>
public sealed class BlockTraceEvent
{
    public required string NodeId { get; init; }
    public required string Title { get; init; }
    public required string BlockId { get; init; }
    /// <summary>start (step entered), output (pure value produced), flow (control jump), done, error.</summary>
    public required string Kind { get; init; }
    public string? Detail { get; init; }
    public DateTime At { get; init; } = DateTime.Now;
}

public sealed record BlockIssue(string? NodeId, string Message, bool IsError = true);

public sealed class BlockBuildResult
{
    public List<string> Created { get; } = [];
    public List<RoleTemplate> Roles { get; } = [];
    public List<BlockIssue> Issues { get; } = [];
}

/// <summary>Validates, executes and applies Block Studio graphs. Blocks never run arbitrary code: each block maps to a safe engine call.</summary>
public sealed class BlockEngine(SystemServices sys, Func<IEnumerable<BlockDefinition>>? library = null)
{
    public const int MaxDepth = 8;
    public const int MaxSteps = 20000;

    public IEnumerable<BlockDefinition> Library => library?.Invoke() ?? [];
    public IEnumerable<BlockDefinition> AllDefinitions => BlockCatalog.All.Concat(Library);
    public BlockDefinition? Definition(string blockId) => BlockCatalog.Find(blockId, Library);

    private static bool IsFlowNode(BlockDefinition d) => d.Ports.Any(p => p.Type == PortType.Flow);

    // ------------------------------------------------------------------ validation

    public bool CanConnect(BlockGraph g, string fromNodeId, string fromPort, string toNodeId, string toPort, out string reason)
    {
        reason = "";
        var fn = g.Nodes.FirstOrDefault(n => n.Id == fromNodeId); var tn = g.Nodes.FirstOrDefault(n => n.Id == toNodeId);
        if (fn is null || tn is null) { reason = "الكتلة غير موجودة."; return false; }
        if (fn.Id == tn.Id) { reason = "لا يمكن ربط الكتلة بنفسها."; return false; }
        var fd = Definition(fn.BlockId); var td = Definition(tn.BlockId);
        var fp = fd?.Outputs.FirstOrDefault(p => p.Name == fromPort); var tp = td?.Inputs.FirstOrDefault(p => p.Name == toPort);
        if (fp is null || tp is null) { reason = "المنفذ غير موجود."; return false; }
        if (!BlockCatalog.Compatible(fp.Type, tp.Type))
        {
            reason = $"لا يمكن ربط منفذ من نوع «{BlockCatalog.PortTypeName(fp.Type)}» بمنفذ من نوع «{BlockCatalog.PortTypeName(tp.Type)}»" +
                     (fp.Type == PortType.Text && tp.Type == PortType.Number ? " — استخدم كتلة «تحويل إلى رقم»." : ".");
            return false;
        }
        if (tp.Type != PortType.Flow && g.Links.Any(l => l.ToNodeId == toNodeId && l.ToPort == toPort)) { reason = "هذا المدخل موصول مسبقاً؛ احذف الرابط القديم أولاً."; return false; }
        if (tp.Type != PortType.Flow && DependsOn(g, fn.Id, tn.Id)) { reason = "هذا الربط يُنشئ حلقة دائرية في البيانات."; return false; }
        return true;
    }

    private static bool DependsOn(BlockGraph g, string nodeId, string target)
    {
        var seen = new HashSet<string>(); var stack = new Stack<string>([nodeId]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n == target) return true;
            if (!seen.Add(n)) continue;
            foreach (var l in g.Links.Where(l => l.ToNodeId == n)) stack.Push(l.FromNodeId);
        }
        return false;
    }

    public List<BlockIssue> Validate(BlockGraph g, SystemDesign? design = null)
    {
        design ??= sys.Context.Design;
        var issues = new List<BlockIssue>();
        var ids = g.Nodes.Select(n => n.Id).ToHashSet();
        if(ids.Count!=g.Nodes.Count || ids.Any(string.IsNullOrWhiteSpace)) return [new(null,"توجد معرّفات كتل فارغة أو مكررة. صحّحها قبل التنفيذ.")];
        foreach (var n in g.Nodes)
        {
            var d = Definition(n.BlockId);
            if (d is null) { issues.Add(new(n.Id, $"نوع كتلة غير معروف «{n.BlockId}» (ربما من مكتبة غير مثبتة).")); continue; }
            var title = n.Title ?? d.Name;
            foreach (var p in d.Properties.Where(p => p.Required && string.IsNullOrWhiteSpace(n.P(p.Name) ?? p.Default)))
                issues.Add(new(n.Id, $"الكتلة «{title}»: الخاصية «{p.Label}» مطلوبة."));
            foreach (var p in d.Inputs.Where(p => p.Required && p.Type != PortType.Flow && !g.Links.Any(l => l.ToNodeId == n.Id && l.ToPort == p.Name)))
            {
                var hasPropFallback = d.Properties.Any(pp => string.Equals(pp.Name, p.Name, StringComparison.OrdinalIgnoreCase) && n.P(pp.Name) is not null);
                if (!hasPropFallback) issues.Add(new(n.Id, $"الكتلة «{title}»: المدخل «{p.Label}» غير موصول."));
            }
            foreach (var p in d.Properties.Where(p => p.Editor == "table" && n.P(p.Name) is { } tid && design.Table(tid) is null))
                issues.Add(new(n.Id, $"الكتلة «{title}»: الجدول المحدد غير موجود في النظام."));
            foreach (var p in d.Properties.Where(p => p.Editor == "expression" && n.P(p.Name) is not null))
                if (!ExpressionParser.TryParse(n.P(p.Name)!, out _, out var err)) issues.Add(new(n.Id, $"الكتلة «{title}»: خطأ في المعادلة — {err}"));
            if (d.Inner is not null && d.Inner.Nodes.Count == 0) issues.Add(new(n.Id, $"الكتلة المركبة «{title}» فارغة.", false));
        }
        foreach (var l in g.Links)
        {
            if (!ids.Contains(l.FromNodeId) || !ids.Contains(l.ToNodeId)) { issues.Add(new(null, "يوجد رابط يشير إلى كتلة محذوفة.")); continue; }
            var fd = Definition(g.Nodes.First(n => n.Id == l.FromNodeId).BlockId); var td = Definition(g.Nodes.First(n => n.Id == l.ToNodeId).BlockId);
            var fp = fd?.Outputs.FirstOrDefault(p => p.Name == l.FromPort); var tp = td?.Inputs.FirstOrDefault(p => p.Name == l.ToPort);
            if (fd is null || td is null) continue;
            if (fp is null || tp is null) { issues.Add(new(l.ToNodeId, "رابط يشير إلى منفذ غير موجود.")); continue; }
            if (!BlockCatalog.Compatible(fp.Type, tp.Type)) issues.Add(new(l.ToNodeId, $"نوع غير متوافق: «{BlockCatalog.PortTypeName(fp.Type)}» → «{BlockCatalog.PortTypeName(tp.Type)}»."));
        }
        foreach (var grp in g.Links.Where(l => Definition(g.Nodes.FirstOrDefault(n => n.Id == l.ToNodeId)?.BlockId ?? "")?.Inputs.FirstOrDefault(p => p.Name == l.ToPort)?.Type is { } t && t != PortType.Flow)
                     .GroupBy(l => (l.ToNodeId, l.ToPort)).Where(x => x.Count() > 1))
            issues.Add(new(grp.Key.ToNodeId, $"المدخل «{grp.Key.ToPort}» موصول بأكثر من مصدر."));
        // data cycles
        foreach (var n in g.Nodes)
            foreach (var l in g.Links.Where(l => l.ToNodeId == n.Id && !IsFlowLink(g, l)))
                if (DependsOnData(g, l.FromNodeId, n.Id)) { issues.Add(new(n.Id, "حلقة دائرية في تدفق البيانات.")); break; }
        var hasFlow = g.Nodes.Any(n => Definition(n.BlockId) is { } d && IsFlowNode(d));
        var hasBuild = g.Nodes.Any(n => n.BlockId.StartsWith("build."));
        if (hasFlow && !g.Nodes.Any(n => StartNode(n))) issues.Add(new(null, "لا توجد كتلة بداية (بداية يدوية أو عند حدث).", false));
        if(hasFlow && g.Nodes.Any(StartNode))
        {
            var flow=g.Links.Where(l=>IsFlowLink(g,l)).ToLookup(l=>l.FromNodeId,l=>l.ToNodeId);
            var pending=new Queue<string>(g.Nodes.Where(StartNode).Select(n=>n.Id));
            var seen=new HashSet<string>();
            while(pending.TryDequeue(out var id)) if(seen.Add(id)) foreach(var next in flow[id]) pending.Enqueue(next);
            foreach(var n in g.Nodes.Where(n=>!seen.Contains(n.Id) && Definition(n.BlockId) is {} def && IsFlowNode(def)))
                issues.Add(new(n.Id,"لا يوجد مسار تنفيذ من البداية إلى هذه الكتلة.",false));
        }
        if (!hasFlow && !hasBuild && g.Nodes.Count > 0) issues.Add(new(null, "المخطط لا يحتوي كتلاً تنفيذية؛ لن يحدث شيء عند تشغيله.", false));
        return issues;
    }

    private bool IsFlowLink(BlockGraph g, BlockLink l) =>
        Definition(g.Nodes.FirstOrDefault(n => n.Id == l.ToNodeId)?.BlockId ?? "")?.Inputs.FirstOrDefault(p => p.Name == l.ToPort)?.Type == PortType.Flow;

    private bool DependsOnData(BlockGraph g, string nodeId, string target)
    {
        var seen = new HashSet<string>(); var stack = new Stack<string>([nodeId]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n == target) return true;
            if (!seen.Add(n)) continue;
            foreach (var l in g.Links.Where(l => l.ToNodeId == n && !IsFlowLink(g, l))) stack.Push(l.FromNodeId);
        }
        return false;
    }

    private static bool StartNode(BlockNode n) => n.BlockId is "auto.start" or "auto.on_record";

    // ------------------------------------------------------------------ execution

    public Task<BlockRunResult> RunAsync(BlockGraph g, BlockRunContext ctx, CancellationToken ct = default) =>
        sys.Engine.InvokeAsync("blocks",ctx.Session,()=>RunCoreAsync(g,ctx,ct),r=>r.Success);

    private async Task<BlockRunResult> RunCoreAsync(BlockGraph g, BlockRunContext ctx, CancellationToken ct)
    {
        var result = new BlockRunResult();
        if (ctx.Depth > MaxDepth) { result.Success = false; result.Error = "تجاوز الحد الأقصى لتداخل المخططات (حماية من الحلقات)."; return result; }
        if (!ctx.Session.CanRunAction(global::HudHud360.Security.UserSession.ActionKeys.Graph(g.Id)))
        { result.Success = false; result.Error = $"ليست لديك صلاحية تشغيل المخطط «{g.Name}»."; return result; }
        var errors = Validate(g).Where(i => i.IsError).ToList();
        if (errors.Count > 0) { result.Success = false; result.Error = "المخطط غير صالح: " + string.Join("؛ ", errors.Select(e => e.Message)); result.FailedNodeId = errors[0].NodeId; return result; }
        var runner = new Runner(this, g, ctx, result, ct);
        try
        {
            foreach (var start in g.Nodes.Where(StartNode)) await runner.Execute(start, null).ConfigureAwait(false);
            result.Log.Add($"اكتمل التنفيذ ({result.Steps} خطوة).");
        }
        catch (OperationCanceledException) { result.Success = false; result.Error = "أُلغي التنفيذ."; }
        catch (Exception ex)
        {
            sys.Context.Logger.LogError(ex, "فشل تنفيذ مخطط الكتل {Graph}", g.Name);
            result.Success = false; result.Error = "خطأ غير متوقع أثناء التنفيذ: " + ex.Message; result.FailedNodeId = runner.CurrentNode;
            ctx.OnTrace?.Invoke(new BlockTraceEvent { NodeId = runner.CurrentNode ?? "", Title = "خطأ في التنفيذ", BlockId = "", Kind = "error", Detail = ex.Message });
        }
        if (!ctx.DryRun)
            sys.Audit.Write(ctx.Session, "تشغيل مخطط كتل", ctx.Table?.Id, ctx.Table?.Name, ctx.RecordId, newValues: new { Graph = g.Name, result.Success, result.Error, result.Steps }, result: result.Success ? "نجاح" : "فشل", source: "استوديو الكتل");
        return result;
    }

    private sealed class BlockFailure(string? nodeId, string message) : Exception(message) { public string? NodeId { get; } = nodeId; }

    private sealed class Runner(BlockEngine engine, BlockGraph g, BlockRunContext ctx, BlockRunResult result, CancellationToken ct)
    {
        private readonly Dictionary<string, Dictionary<string, object?>> _outputs = [];
        private readonly HashSet<string> _evaluating = [];
        private readonly Dictionary<string, Runner> _subRunners = [];
        public string? CurrentNode { get; private set; }
        /// <summary>For composite inner graphs: values supplied from the outer node.</summary>
        public Func<string, string, (bool Found, object? Value)>? External { get; init; }
        /// <summary>For composite inner graphs: continue in the outer graph when an exposed flow output fires.</summary>
        public Func<string, string, Task<bool>>? ExternalFlow { get; init; }

        private SystemServices Sys => engine.SysRef;
        private UserSession S => ctx.Session;
        private BlockNode Node(string id) => g.Nodes.First(n => n.Id == id);
        private BlockDefinition Def(BlockNode n) => engine.Definition(n.BlockId) ?? throw new BlockFailure(n.Id, $"نوع كتلة غير معروف «{n.BlockId}».");
        private string Title(BlockNode n) => n.Title ?? engine.Definition(n.BlockId)?.Name ?? n.BlockId;
        private string Fail(BlockNode n, string msg) => $"الكتلة «{Title(n)}»: {msg}";

        private void Step(BlockNode n)
        {
            ct.ThrowIfCancellationRequested();
            if (++result.Steps > MaxSteps) throw new BlockFailure(n.Id, "تجاوز الحد الأقصى لعدد الخطوات (حلقة لا نهائية محتملة).");
            ctx.OnTrace?.Invoke(new BlockTraceEvent { NodeId = n.Id, Title = Title(n), BlockId = n.BlockId, Kind = "start", Detail = $"الخطوة #{result.Steps}" });
        }

        // ---- data pulling
        public object? Input(BlockNode n, string port)
        {
            if (External?.Invoke(n.Id, port) is { Found: true } ext) return ext.Value;
            var link = g.Links.FirstOrDefault(l => l.ToNodeId == n.Id && l.ToPort == port);
            if (link is null) return null;
            return Output(Node(link.FromNodeId), link.FromPort);
        }

        private bool Linked(BlockNode n, string port) => g.Links.Any(l => l.ToNodeId == n.Id && l.ToPort == port) || External?.Invoke(n.Id, port) is { Found: true };

        public object? Output(BlockNode n, string port)
        {
            if (_outputs.TryGetValue(n.Id, out var o) && o.TryGetValue(port, out var v)) return v;
            var d = Def(n);
            if (d.Inner is not null && !IsFlowNode(d))
            {
                var sub = Sub(n, d);
                var exp = d.Exposed.FirstOrDefault(e => e.Name == port) ?? throw new BlockFailure(n.Id, Fail(n, $"المنفذ «{port}» غير معرّف."));
                return sub.Output(sub.Node(exp.InnerNodeId), exp.InnerPort);
            }
            if (IsFlowNode(d))
            {
                if (d.Inner is not null && d.Exposed.FirstOrDefault(e => e.Name == port) is { } ex2 && _subRunners.TryGetValue(n.Id, out var sr))
                    return sr.Output(sr.Node(ex2.InnerNodeId), ex2.InnerPort);
                // Outputs of flow nodes exist only after execution (or are context values for start nodes)
                if (StartNode(n)) return port == "record" ? CurrentRecord() : null;
                throw new BlockFailure(n.Id, Fail(n, $"المخرج «{port}» غير متاح بعد؛ يجب تنفيذ الكتلة قبل استخدام مخرجاتها."));
            }
            if (!_evaluating.Add(n.Id)) throw new BlockFailure(n.Id, Fail(n, "حلقة دائرية في البيانات."));
            try
            {
                CurrentNode = n.Id; Step(n);
                var outs = EvaluatePure(n);
                _outputs[n.Id] = outs;
                ctx.OnTrace?.Invoke(new BlockTraceEvent { NodeId = n.Id, Title = Title(n), BlockId = n.BlockId, Kind = "output", Detail = string.Join("، ", outs.Select(kv => $"{kv.Key}={Values.Text(kv.Value)}")) });
                return outs.GetValueOrDefault(port);
            }
            finally { _evaluating.Remove(n.Id); }
        }

        private BlockRecord? CurrentRecord() => ctx.Table is null ? null : new BlockRecord(ctx.Table, new(ctx.Record, StringComparer.OrdinalIgnoreCase));

        private void ClearPureCache()
        {
            foreach (var n in g.Nodes) if (engine.Definition(n.BlockId) is { } d && !IsFlowNode(d)) _outputs.Remove(n.Id);
        }

        private TableDef TableProp(BlockNode n, string prop = "table") =>
            Sys.Context.Design.Table(n.P(prop)) ?? throw new BlockFailure(n.Id, Fail(n, "الجدول غير محدد أو غير موجود."));

        private static FieldDef FieldOf(BlockNode n, TableDef t, string? idOrName, string what = "الحقل") =>
            (idOrName is null ? null : t.Field(idOrName)) ?? throw new BlockFailure(n.Id, $"{what} «{idOrName}» غير موجود في الجدول «{t}».");

        private IExpressionScope Scope(BlockNode n, params (string Name, object? Value)[] vars)
        {
            IExpressionScope parent = ctx.Table is null
                ? new DictionaryScope(ctx.Record, null, S.UserName, S.RoleNames)
                : RulesEngine.Scope(ctx.Table, ctx.Record, S);
            var scope = new DictionaryScope(null, parent, S.UserName, S.RoleNames);
            foreach (var (name, value) in vars) scope.Set(name, value is BlockRecord br ? br.ToString() : value);
            return scope;
        }

        private object? PropOrInput(BlockNode n, string port, string prop)
        {
            if (Linked(n, port)) return Input(n, port);
            var raw = n.P(prop);
            if (raw is null) return null;
            return raw.StartsWith('=') ? ExpressionEvaluator.Evaluate(raw[1..], Scope(n)) : raw;
        }

        private static decimal Num(BlockNode n, object? v, string label)
        {
            if (Values.TryNumber(v, out var d)) return d;
            throw new BlockFailure(n.Id, $"القيمة «{Values.Text(v)}» في «{label}» ليست رقماً.");
        }

        private ConditionNode? SimpleFilter(BlockNode n, TableDef t)
        {
            if (n.P("field") is not { } f) return null;
            var field = FieldOf(n, t, f);
            var op = Enum.TryParse<CompareOp>(n.P("operator") ?? "Equals", out var o) ? o : CompareOp.Equals;
            return ConditionNode.Compare(field.Name, op, n.P("value"));
        }

        private Dictionary<string, object?> EvaluatePure(BlockNode n)
        {
            var r = new Dictionary<string, object?>();
            switch (n.BlockId)
            {
                case "data.query":
                {
                    var t = TableProp(n);
                    var limit = int.TryParse(n.P("limit"), out var lim) ? Math.Clamp(lim, 1, 100000) : 1000;
                    var rows = Sys.Records.List(S, new RecordQuery { Table = t, Filter = SimpleFilter(n, t), Limit = limit }).Rows;
                    r["list"] = rows.Select(x => new BlockRecord(t, x)).ToList(); r["count"] = (decimal)rows.Count; break;
                }
                case "data.get":
                {
                    var t = TableProp(n); var id = (long)Num(n, Input(n, "id"), "رقم السجل");
                    var row = Sys.Records.Get(S, t, id) ?? throw new BlockFailure(n.Id, Fail(n, $"السجل رقم {id} غير موجود."));
                    r["record"] = new BlockRecord(t, row); break;
                }
                case "data.count":
                {
                    var t = TableProp(n);
                    ConditionNode? filter = n.P("field") is { } f ? ConditionNode.Compare(FieldOf(n, t, f).Name, CompareOp.Equals, n.P("value")) : null;
                    r["count"] = (decimal)Sys.Records.Count(S, t, filter); break;
                }
                case "data.field":
                {
                    if (Input(n, "record") is not BlockRecord rec) throw new BlockFailure(n.Id, Fail(n, "لا يوجد سجل موصول."));
                    var f = FieldOf(n, rec.Table, n.P("field"));
                    var v = rec.Values.GetValueOrDefault(f.Name);
                    r["value"] = v; r["text"] = Values.Text(v); break;
                }
                case "calc.number": r["out"] = Num(n, n.P("value") ?? "0", "القيمة"); break;
                case "calc.text": r["out"] = n.P("value") ?? ""; break;
                case "calc.bool": r["out"] = Values.Truthy(n.P("value") ?? "true"); break;
                case "calc.today": r["out"] = DateTime.Today; break;
                case "calc.math":
                {
                    var a = Num(n, Input(n, "a"), "أ"); var b = Num(n, Input(n, "b"), "ب");
                    r["out"] = (n.P("op") ?? "+") switch
                    {
                        "+" => a + b, "-" => a - b, "*" => a * b,
                        "/" => b == 0 ? throw new BlockFailure(n.Id, Fail(n, "قسمة على صفر.")) : a / b,
                        "%" => b == 0 ? throw new BlockFailure(n.Id, Fail(n, "قسمة على صفر.")) : a % b,
                        "max" => Math.Max(a, b), "min" => Math.Min(a, b), var op => throw new BlockFailure(n.Id, Fail(n, $"عملية غير معروفة {op}"))
                    };
                    break;
                }
                case "calc.concat": r["out"] = Values.Text(Input(n, "a")) + (n.P("separator") ?? "") + Values.Text(Input(n, "b")); break;
                case "calc.to_text": r["out"] = Input(n, "value") is BlockRecord br ? br.ToString() : Values.Text(Input(n, "value")); break;
                case "calc.to_number": r["out"] = Num(n, Input(n, "value"), "القيمة"); break;
                case "calc.expression":
                {
                    var scope = Scope(n, ("a", Input(n, "a")), ("b", Input(n, "b")), ("c", Input(n, "c")));
                    try { r["out"] = ExpressionEvaluator.Evaluate(n.P("expression") ?? "", scope); }
                    catch (Exception ex) when (ex is not BlockFailure) { throw new BlockFailure(n.Id, Fail(n, "خطأ في المعادلة: " + ex.Message)); }
                    break;
                }
                case "cond.compare":
                {
                    var a = Input(n, "a"); var b = Linked(n, "b") ? Input(n, "b") : n.P("value");
                    var cmp = Values.Compare(a, b);
                    r["out"] = (n.P("op") ?? "=") switch
                    {
                        "=" => cmp == 0 || Values.Text(a) == Values.Text(b), "!=" => !(cmp == 0 || Values.Text(a) == Values.Text(b)),
                        ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, "<=" => cmp <= 0,
                        "contains" => Values.Text(a).Contains(Values.Text(b), StringComparison.CurrentCultureIgnoreCase),
                        "empty" => Values.IsEmpty(a), _ => false
                    };
                    break;
                }
                case "cond.and": r["out"] = Values.Truthy(Input(n, "a")) && Values.Truthy(Input(n, "b")); break;
                case "cond.or": r["out"] = Values.Truthy(Input(n, "a")) || Values.Truthy(Input(n, "b")); break;
                case "cond.not": r["out"] = !Values.Truthy(Input(n, "a")); break;
                case "valid.not_empty": r["out"] = !Values.IsEmpty(Input(n, "value")); break;
                case "valid.regex":
                {
                    try { r["out"] = Regex.IsMatch(Values.Text(Input(n, "value")), n.P("pattern") ?? "", RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
                    catch (ArgumentException ex) { throw new BlockFailure(n.Id, Fail(n, "نمط غير صالح: " + ex.Message)); }
                    catch (RegexMatchTimeoutException) { throw new BlockFailure(n.Id, Fail(n, "استغرق فحص النمط وقتاً طويلاً.")); }
                    break;
                }
                case "chart.aggregate":
                {
                    var t = TableProp(n);
                    var agg = Enum.TryParse<AggregateKind>(n.P("aggregate"), out var a) ? a : AggregateKind.Count;
                    string? vf = agg == AggregateKind.Count ? null : FieldOf(n, t, n.P("field")).Id;
                    var g2 = Sys.Records.Aggregate(S, t, agg, vf, null, null, null);
                    r["out"] = g2.Count == 0 ? 0m : g2[0].Value; break;
                }
                case "sec.user": r["out"] = S.User.ToString(); break;
                case "sec.has_role": r["out"] = S.IsAdmin || S.RoleNames.Contains(n.P("role") ?? "", StringComparer.OrdinalIgnoreCase); break;
                default:
                    if (n.BlockId.StartsWith("build.")) { r["table"] = null; break; }
                    throw new BlockFailure(n.Id, Fail(n, "هذه الكتلة لا تُقيَّم كقيمة."));
            }
            return r;
        }

        // ---- flow execution
        private Runner Sub(BlockNode n, BlockDefinition d, Transactions.TxScope? tx = null)
        {
            if (_subRunners.TryGetValue(n.Id, out var existing)) return existing;
            if (ctx.Depth + 1 > MaxDepth) throw new BlockFailure(n.Id, "تجاوز الحد الأقصى لتداخل الكتل المركبة.");
            var inner = d.Inner!;
            var sub = new Runner(engine, inner, new BlockRunContext { Session = S, Host = ctx.Host, Table = ctx.Table, RecordId = ctx.RecordId, Record = ctx.Record, Depth = ctx.Depth + 1, DryRun = ctx.DryRun, Tx = tx ?? ctx.Tx }, result, ct)
            {
                External = (innerNode, innerPort) =>
                {
                    var exp = d.Exposed.FirstOrDefault(e => e.InnerNodeId == innerNode && e.InnerPort == innerPort);
                    if (exp is null) return (false, null);
                    var port = d.Inputs.FirstOrDefault(p => p.Name == exp.Name);
                    if (port is null || port.Type == PortType.Flow) return (false, null);
                    return (true, Input(n, exp.Name));
                },
                ExternalFlow = async (innerNode, innerPort) =>
                {
                    var exp = d.Exposed.FirstOrDefault(e => e.InnerNodeId == innerNode && e.InnerPort == innerPort && d.Outputs.Any(p => p.Name == e.Name && p.Type == PortType.Flow));
                    if (exp is null) return false;
                    await Follow(n, exp.Name).ConfigureAwait(false);
                    return true;
                }
            };
            _subRunners[n.Id] = sub;
            return sub;
        }

        private async Task Follow(BlockNode from, string port)
        {
            ctx.OnTrace?.Invoke(new BlockTraceEvent { NodeId = from.Id, Title = Title(from), BlockId = from.BlockId, Kind = "flow", Detail = $"استمرار إلى «{port}»" });
            if (ExternalFlow is not null && await ExternalFlow(from.Id, port).ConfigureAwait(false)) return;
            foreach (var l in g.Links.Where(l => l.FromNodeId == from.Id && l.FromPort == port).ToList())
                await Execute(Node(l.ToNodeId), l.ToPort).ConfigureAwait(false);
        }

        private void SetOut(BlockNode n, string port, object? value)
        {
            if (!_outputs.TryGetValue(n.Id, out var o)) _outputs[n.Id] = o = [];
            o[port] = value;
        }

        private ActionContext ActionCtx() => new() { Session = S, Host = ctx.Host, Table = ctx.Table, RecordId = ctx.RecordId, Record = ctx.Record, Source = "مخطط كتل", Depth = ctx.Depth };

        private string Export(string baseName, string ext)
        {
            Directory.CreateDirectory(Sys.Context.Paths.Exports);
            var safe = string.Concat(baseName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return Path.Combine(Sys.Context.Paths.Exports, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}");
        }

        public async Task Execute(BlockNode n, string? entryPort)
        {
            Step(n); CurrentNode = n.Id;
            var d = Def(n);
            if (d.Inner is not null)
            {
                var exp = d.Exposed.FirstOrDefault(e => e.Name == (entryPort ?? "in")) ?? throw new BlockFailure(n.Id, Fail(n, "مدخل التنفيذ غير معرّف في الكتلة المركبة."));
                if (d.BlockId == "txn.run")
                {
                    // A transactional composite block: every data operation in the inner graph joins one atomic transaction.
                    await Sys.Transactions.RunAsync(S, "مخطط كتل: معاملة", async scope =>
                    {
                        var sub = Sub(n, d, scope);
                        await sub.Execute(sub.Node(exp.InnerNodeId), exp.InnerPort).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    return;
                }
                var sub = Sub(n, d);
                await sub.Execute(sub.Node(exp.InnerNodeId), exp.InnerPort).ConfigureAwait(false);
                return;
            }
            var dry = ctx.DryRun;
            switch (n.BlockId)
            {
                case "auto.start":
                case "auto.on_record":
                    result.Log.Add($"▶ {Title(n)}");
                    await Follow(n, "next").ConfigureAwait(false); return;
                case "auto.for_each":
                {
                    if (Input(n, "list") is not IEnumerable<BlockRecord> list) throw new BlockFailure(n.Id, Fail(n, "المدخل ليس قائمة سجلات."));
                    var items = list.ToList();
                    result.Log.Add($"🔁 {Title(n)}: {items.Count} عنصر");
                    foreach (var item in items)
                    {
                        SetOut(n, "item", item);
                        ClearPureCache();
                        await Follow(n, "body").ConfigureAwait(false);
                    }
                    await Follow(n, "done").ConfigureAwait(false); return;
                }
                case "data.create":
                {
                    var t = TableProp(n);
                    var scope = Scope(n, ("a", Input(n, "a")), ("b", Input(n, "b")));
                    var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in (n.P("values") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var eq = line.IndexOf('=');
                        if (eq <= 0) throw new BlockFailure(n.Id, Fail(n, $"سطر غير صالح «{line}» (الصيغة: الحقل=القيمة)."));
                        var f = FieldOf(n, t, line[..eq].Trim());
                        var raw = line[(eq + 1)..].Trim();
                        values[f.Name] = raw.StartsWith('=') ? ExpressionEvaluator.Evaluate(raw[1..], scope) : raw;
                    }
                    if (dry) { result.Log.Add($"(تجربة) إنشاء سجل في «{t}»: {string.Join("، ", values.Select(kv => $"{kv.Key}={Values.Text(kv.Value)}"))}"); SetOut(n, "id", 0m); }
                    else if (ctx.Tx is { } tx)
                    {
                        var newId = tx.Save(t, values, new Records.SaveOptions { Source = "مخطط كتل" });
                        SetOut(n, "id", (decimal)newId);
                        result.Log.Add($"✔ أُنشئ السجل رقم {newId} في «{t}» (ضمن معاملة)");
                    }
                    else
                    {
                        var saved = Sys.Records.Save(S, t, null, values, new Records.SaveOptions { Source = "مخطط كتل" });
                        SetOut(n, "id", (decimal)saved.Id);
                        result.Log.Add($"✔ أُنشئ السجل رقم {saved.Id} في «{t}»");
                    }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "data.update":
                {
                    if (Input(n, "record") is not BlockRecord rec || rec.Id is not long id) throw new BlockFailure(n.Id, Fail(n, "لا يوجد سجل موصول."));
                    var f = FieldOf(n, rec.Table, n.P("field"));
                    var value = PropOrInput(n, "value", "value");
                    if (dry) result.Log.Add($"(تجربة) تعديل «{f}» في السجل {id} إلى «{Values.Text(value)}»");
                    else if (ctx.Tx is { } tx)
                    {
                        tx.Update(rec.Table, id, new Dictionary<string, object?> { [f.Name] = value }, new Records.SaveOptions { Source = "مخطط كتل" });
                        rec.Values[f.Name] = value;
                        result.Log.Add($"✔ عُدّل «{f}» في السجل {id} (ضمن معاملة)");
                    }
                    else
                    {
                        Sys.Records.Save(S, rec.Table, id, new Dictionary<string, object?> { [f.Name] = value }, new Records.SaveOptions { Source = "مخطط كتل" });
                        rec.Values[f.Name] = value;
                        result.Log.Add($"✔ عُدّل «{f}» في السجل {id}");
                    }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "data.delete":
                {
                    if (Input(n, "record") is not BlockRecord rec || rec.Id is not long id) throw new BlockFailure(n.Id, Fail(n, "لا يوجد سجل موصول."));
                    if (dry) result.Log.Add($"(تجربة) حذف السجل {id} من «{rec.Table}»");
                    else if (ctx.Tx is { } tx) { tx.Delete(rec.Table, id, "حذف من مخطط كتل"); result.Log.Add($"✔ حُذف السجل {id} من «{rec.Table}» (ضمن معاملة)"); }
                    else { Sys.Records.Delete(S, rec.Table, id, "حذف من مخطط كتل", "مخطط كتل"); result.Log.Add($"✔ حُذف السجل {id} من «{rec.Table}»"); }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "cond.if":
                {
                    var ok = Values.Truthy(Input(n, "condition"));
                    result.Log.Add($"◇ {Title(n)}: {(ok ? "صح" : "خطأ")}");
                    await Follow(n, ok ? "then" : "else").ConfigureAwait(false); return;
                }
                case "valid.assert":
                    if (!Values.Truthy(Input(n, "condition"))) throw new BlockFailure(n.Id, n.P("message") ?? "فشل التحقق.");
                    await Follow(n, "next").ConfigureAwait(false); return;
                case "notify.send":
                {
                    var title = Interp(n.P("title") ?? "إشعار") ?? "إشعار";
                    var body = string.Join(" ", new[] { Interp(n.P("body")), Linked(n, "text") ? Values.Text(Input(n, "text")) : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (dry) result.Log.Add($"(تجربة) إشعار: {title}");
                    else { Sys.Notifications.Send(NotificationCategories.Automation, title, body, important: Values.Truthy(n.P("important")), tableId: ctx.Table?.Id, recordId: ctx.RecordId); result.Log.Add($"🔔 {title}"); }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "action.message":
                {
                    var msg = string.Join(" ", new[] { Interp(n.P("message")), Linked(n, "text") ? Values.Text(Input(n, "text")) : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (ctx.Host is null || dry) result.Log.Add($"💬 {msg}");
                    else await ctx.Host.ShowMessageAsync(n.P("title") ?? "رسالة", msg).ConfigureAwait(false);
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "action.audit":
                    if (!dry) Sys.Audit.Write(S, n.P("operation") ?? "حدث مخصص", ctx.Table?.Id, ctx.Table?.Name, ctx.RecordId, newValues: Values.Text(Input(n, "text")), source: "مخطط كتل");
                    result.Log.Add($"📝 {n.P("operation")}");
                    await Follow(n, "next").ConfigureAwait(false); return;
                case "wf.run":
                {
                    var wf = Sys.Context.Design.Workflow(n.P("workflow")) ?? throw new BlockFailure(n.Id, Fail(n, "سير العمل غير موجود."));
                    var rec = Input(n, "record") as BlockRecord;
                    if (dry) result.Log.Add($"(تجربة) تشغيل سير العمل «{wf.Name}»");
                    else
                    {
                        var runId = await Sys.Workflows.StartManualAsync(wf, rec?.Table ?? ctx.Table, rec?.Id ?? ctx.RecordId, S).ConfigureAwait(false);
                        result.Log.Add(runId is null ? $"لم يبدأ سير العمل «{wf.Name}» (معطل أو مكرر)" : $"⚙ بدأ سير العمل «{wf.Name}» (رقم {runId})");
                    }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "wf.task":
                {
                    var rec = Input(n, "record") as BlockRecord;
                    var task = new TaskItem
                    {
                        Title = Interp(n.P("title") ?? "مهمة") ?? "مهمة",
                        AssigneeRoleId = n.P("role") is { } role ? (Sys.Users.FindRole(role)?.Id ?? throw new BlockFailure(n.Id, Fail(n, $"الدور «{role}» غير موجود."))) : null,
                        DueAt = int.TryParse(n.P("dueDays"), out var days) ? DateTime.Now.AddDays(days).ToString("yyyy-MM-dd HH:mm:ss") : null,
                        TableId = rec?.Table.Id ?? ctx.Table?.Id, RecordId = rec?.Id ?? ctx.RecordId
                    };
                    if (dry) result.Log.Add($"(تجربة) إنشاء مهمة «{task.Title}»");
                    else result.Log.Add($"☑ أُنشئت المهمة رقم {Sys.Tasks.Create(S, task).Id}");
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "report.export":
                {
                    var rep = Sys.Context.Design.Report(n.P("report")) ?? throw new BlockFailure(n.Id, Fail(n, "التقرير غير موجود."));
                    var fmt = n.P("format") ?? "pdf";
                    var exporter = Sys.Exporter ?? throw new BlockFailure(n.Id, Fail(n, "خدمة التصدير غير متاحة."));
                    if (dry) { result.Log.Add($"(تجربة) تصدير التقرير «{rep}» بصيغة {fmt}"); SetOut(n, "path", null); }
                    else { var p = exporter.ExportReport(S, rep.Id, fmt, Export(rep.Title, fmt)); SetOut(n, "path", p); result.Log.Add($"📑 صُدّر التقرير إلى {p}"); }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "file.export_table":
                {
                    var t = TableProp(n); var fmt = n.P("format") ?? "csv";
                    var exporter = Sys.Exporter ?? throw new BlockFailure(n.Id, Fail(n, "خدمة التصدير غير متاحة."));
                    if (dry) { result.Log.Add($"(تجربة) تصدير «{t}» بصيغة {fmt}"); SetOut(n, "path", null); }
                    else { var p = exporter.ExportTable(S, t, fmt, Export(t.DisplayName, fmt)); SetOut(n, "path", p); result.Log.Add($"💾 صُدّر الجدول إلى {p}"); }
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                case "nav.open_screen":
                {
                    var screen = Sys.Context.Design.Screen(n.P("screen")) ?? throw new BlockFailure(n.Id, Fail(n, "الشاشة غير موجودة."));
                    if (ctx.Host is null || dry) result.Log.Add($"🧭 (بدون واجهة) فتح الشاشة «{screen}»");
                    else await ctx.Host.OpenScreenAsync(screen.Id, false, false, ActionCtx()).ConfigureAwait(false);
                    await Follow(n, "next").ConfigureAwait(false); return;
                }
                default:
                    throw new BlockFailure(n.Id, Fail(n, "لا يمكن تنفيذ هذه الكتلة كخطوة."));
            }
        }

        private string? Interp(string? template)
        {
            if (template is null) return null;
            return ctx.Table is null ? template : RulesEngine.Interpolate(template, ctx.Table, ctx.Record, S);
        }
    }

    internal SystemServices SysRef => sys;

    // ------------------------------------------------------------------ build (design-time application)

    /// <summary>Applies build.* blocks to a (cloned) design. Caller previews the migration plan and saves.</summary>
    public BlockBuildResult ApplyToDesign(BlockGraph g, SystemDesign design)
    {
        var res = new BlockBuildResult();
        var tables = new Dictionary<string, TableDef>();
        foreach (var n in g.Nodes.Where(n => n.BlockId == "build.table"))
        {
            var name = n.P("name");
            if (string.IsNullOrWhiteSpace(name)) { res.Issues.Add(new(n.Id, "اسم الجدول مطلوب.")); continue; }
            var existing = design.Tables.FirstOrDefault(t => t.DisplayName == name.Trim());
            if (existing is not null) { tables[n.Id] = existing; res.Issues.Add(new(n.Id, $"الجدول «{name}» موجود مسبقاً؛ سيُستخدم كما هو.", false)); continue; }
            var t = DesignOps.AddTable(design, name, withNameField: false);
            try { FieldSpec.AddFields(design, t, n.P("fields") ?? "الاسم:نص قصير*"); }
            catch (HudHudException ex) { res.Issues.Add(new(n.Id, ex.Message)); design.Tables.Remove(t); continue; }
            if (t.Fields.Count == 0) DesignOps.AddField(design, t, "الاسم", FieldType.ShortText, true, "Name");
            t.DisplayFieldId = t.Fields.FirstOrDefault(f => f.Type == FieldType.ShortText)?.Id ?? t.Fields[0].Id;
            tables[n.Id] = t; res.Created.Add($"جدول «{t.DisplayName}» ({t.Fields.Count} حقول)");
        }
        TableDef? Linked(BlockNode n, string port)
        {
            var l = g.Links.FirstOrDefault(x => x.ToNodeId == n.Id && x.ToPort == port);
            return l is not null && tables.TryGetValue(l.FromNodeId, out var t) ? t : null;
        }
        foreach (var n in g.Nodes.Where(n => n.BlockId == "build.relation"))
        {
            var p = Linked(n, "parent"); var c = Linked(n, "child");
            if (p is null || c is null) { res.Issues.Add(new(n.Id, "يجب وصل الجدول الأب والجدول الفرعي بكتل «بناء جدول».")); continue; }
            var type = Enum.TryParse<RelationType>(n.P("type"), out var rt) ? rt : RelationType.OneToMany;
            DesignOps.AddRelation(design, p, c, type);
            res.Created.Add($"علاقة {p.DisplayName} ← {c.DisplayName}");
        }
        foreach (var n in g.Nodes.Where(n => n.BlockId is "build.form" or "build.screen" or "build.report" or "build.role"))
        {
            var t = Linked(n, "table");
            if (t is null) { res.Issues.Add(new(n.Id, "يجب وصل الكتلة بكتلة «بناء جدول».")); continue; }
            switch (n.BlockId)
            {
                case "build.form":
                    if (design.Forms.Any(f => f.TableId == t.Id)) break;
                    DesignOps.GenerateForm(design, t, Enum.TryParse<Domain.Ui.FormPresentation>(n.P("presentation"), out var fp) ? fp : Domain.Ui.FormPresentation.Dialog);
                    res.Created.Add($"نموذج «{t.DisplayName}»"); break;
                case "build.screen":
                {
                    var form = design.Forms.FirstOrDefault(f => f.TableId == t.Id) ?? DesignOps.GenerateForm(design, t);
                    var s = DesignOps.GenerateListScreen(design, t, form);
                    DesignOps.AddNav(design, t.DisplayName, Domain.Ui.NavTargetType.Screen, s.Id, t.Icon ?? "▦");
                    res.Created.Add($"شاشة «{s.Title}»"); break;
                }
                case "build.report": DesignOps.GenerateReport(design, t); res.Created.Add($"تقرير «{t.DisplayName}»"); break;
                case "build.role":
                {
                    var perm = (n.P("permissions") ?? "view") switch
                    {
                        "full" => TablePermission.All,
                        "edit" => TablePermission.View | TablePermission.Add | TablePermission.Edit | TablePermission.Print | TablePermission.Export,
                        _ => TablePermission.View | TablePermission.Print
                    };
                    var name = n.P("name") ?? "دور جديد";
                    var role = res.Roles.FirstOrDefault(r => r.Name == name) ?? new RoleTemplate { Name = name };
                    if (!res.Roles.Contains(role)) res.Roles.Add(role);
                    role.TablesByName[t.Name] = perm;
                    res.Created.Add($"صلاحية الدور «{name}» على «{t.DisplayName}»"); break;
                }
            }
        }
        var dashNodes = g.Nodes.Where(n => n.BlockId == "build.dashboard").ToList();
        if (dashNodes.Count > 0)
        {
            var dashTables = dashNodes.SelectMany(n => g.Links.Where(l => l.ToNodeId == n.Id).Select(l => tables.GetValueOrDefault(l.FromNodeId))).OfType<TableDef>().Distinct().ToList();
            if (dashTables.Count > 0) { DesignOps.GenerateDashboard(design, dashTables); res.Created.Add("لوحة معلومات"); }
        }
        if (res.Created.Count > 0) DesignOps.EnsureStandardNavigation(design);
        return res;
    }

    // ------------------------------------------------------------------ composite blocks & library files

    /// <summary>Turns the selected nodes into a reusable composite block. Links crossing the selection become exposed ports.</summary>
    public BlockDefinition CreateComposite(BlockGraph g, IReadOnlyCollection<string> nodeIds, string name, string? description = null, string icon = "◈")
    {
        if (nodeIds.Count == 0) throw new HudHudException(ErrorCategory.Validation, "حدد كتلة واحدة على الأقل.");
        if (string.IsNullOrWhiteSpace(name)) throw new HudHudException(ErrorCategory.Validation, "اسم الكتلة المركبة مطلوب.");
        var sel = nodeIds.ToHashSet();
        var inner = new BlockGraph { Name = name, Nodes = g.Nodes.Where(n => sel.Contains(n.Id)).Select(Json.DeepClone).ToList(), Links = g.Links.Where(l => sel.Contains(l.FromNodeId) && sel.Contains(l.ToNodeId)).Select(Json.DeepClone).ToList() };
        if (inner.Nodes.Any(n => StartNode(n))) throw new HudHudException(ErrorCategory.Validation, "لا يمكن تضمين كتلة بداية داخل كتلة مركبة.");
        var def = new BlockDefinition { BlockId = "custom." + Domain.Ids.New(), Name = name.Trim(), Description = description ?? "", Category = BlockCategory.Composite, Icon = icon, Inner = inner };
        var used = new HashSet<string>();
        string Unique(string n) { var x = n; var i = 2; while (!used.Add(x)) x = n + i++; return x; }
        foreach (var node in inner.Nodes)
        {
            var d = Definition(node.BlockId);
            if (d is null) continue;
            foreach (var p in d.Inputs.Where(p => !inner.Links.Any(l => l.ToNodeId == node.Id && l.ToPort == p.Name)))
            {
                var en = Unique(p.Type == PortType.Flow ? (used.Contains("in") ? "in_" + node.Id[..4] : "in") : p.Name);
                def.Ports.Add(new PortDef { Name = en, Label = $"{p.Label} ({node.Title ?? d.Name})", Type = p.Type, Direction = PortDirection.Input, Required = p.Required });
                def.Exposed.Add(new ExposedPort { Name = en, InnerNodeId = node.Id, InnerPort = p.Name });
            }
            foreach (var p in d.Outputs.Where(p => !inner.Links.Any(l => l.FromNodeId == node.Id && l.FromPort == p.Name)))
            {
                var en = Unique(p.Type == PortType.Flow ? (used.Contains("next") ? "next_" + node.Id[..4] : "next") : p.Name);
                def.Ports.Add(new PortDef { Name = en, Label = $"{p.Label} ({node.Title ?? d.Name})", Type = p.Type, Direction = PortDirection.Output });
                def.Exposed.Add(new ExposedPort { Name = en, InnerNodeId = node.Id, InnerPort = p.Name });
            }
        }
        def.Dependencies = inner.Nodes.Select(n => n.BlockId).Where(id => id.StartsWith("custom.")).Distinct().ToList();
        return def;
    }

    public static string ExportBlock(BlockDefinition def) => Json.Serialize(new BlockPackage { Block = def }, true);

    public static BlockDefinition ImportBlock(string json, IEnumerable<BlockDefinition> existingLibrary)
    {
        BlockPackage pkg;
        try { pkg = Json.Deserialize<BlockPackage>(json); }
        catch (Exception ex) when (ex is global::System.Text.Json.JsonException or HudHudException) { throw new HudHudException(ErrorCategory.Validation, "ملف الكتلة غير صالح.", ex); }
        if (pkg.Format != BlockPackage.FormatName || pkg.Block is null) throw new HudHudException(ErrorCategory.Validation, $"الملف ليس كتلة {Brand.Name}.");
        var b = pkg.Block;
        if (string.IsNullOrWhiteSpace(b.BlockId) || string.IsNullOrWhiteSpace(b.Name)) throw new HudHudException(ErrorCategory.Validation, "بيانات الكتلة ناقصة.");
        if (!b.BlockId.StartsWith("custom.")) throw new HudHudException(ErrorCategory.Validation, "لا يمكن استيراد كتلة تحمل معرّف كتلة مدمجة.");
        var lib = existingLibrary.ToList();
        var missing = b.Dependencies.Where(dep => lib.All(x => x.BlockId != dep) && BlockCatalog.Find(dep) is null).ToList();
        if (missing.Count > 0) throw new HudHudException(ErrorCategory.Validation, $"الكتلة تعتمد على كتل غير موجودة: {string.Join("، ", missing)}");
        var unknown = (b.Inner?.Nodes ?? []).Select(n => n.BlockId).Where(id => BlockCatalog.Find(id, lib) is null && !b.Dependencies.Contains(id)).Distinct().ToList();
        if (unknown.Count > 0) throw new HudHudException(ErrorCategory.Validation, $"الكتلة تحتوي أنواع كتل غير معروفة: {string.Join("، ", unknown)}");
        return b;
    }

    public sealed class BlockPackage
    {
        public const string FormatName = "HudHud360.Block";
        public string Format { get; set; } = FormatName;
        public string AppVersion { get; set; } = "1.2.1";
        public BlockDefinition? Block { get; set; }
    }
}
