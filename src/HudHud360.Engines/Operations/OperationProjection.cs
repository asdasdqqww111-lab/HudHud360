using System.Diagnostics;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Security;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    /// <summary>A single ordered result set. Never cache across requests or share between users.</summary>
    public sealed record Projection(int MaxRows, Func<IReadOnlyDictionary<string, object?>, object?> Evaluate);

    // An explicit synchronous subset: even a retry on a Set can introduce a delay. Never enter
    // ExecuteAsync here: SaveAtomic may already own SQLite's writer lock (including in a workflow).
    public static bool IsProjectionCandidate(ComplexOperation op) => op.Status == OperationStatus.Published &&
        op.Nodes.Count is >= 2 and <= 128 && op.Variables.Count <= 64 &&
        op.Nodes.All(n => n.Retries == 0 && n.Kind is K.Start or K.Comment or K.End or K.Return or K.Stop
            or K.Set or K.If or K.Switch or K.Validate);

    public static bool ProjectionField(FieldDef f) => FieldTypeInfo.HasColumn(f.Type) &&
        f.Type is not (FieldType.Secret or FieldType.Signature or FieldType.Image or FieldType.File);

    private static bool UsesLookup(ExprNode node) => node switch
    {
        CallNode call => Names.Equals(call.Name, "LOOKUP") || call.Args.Any(UsesLookup),
        BinaryNode b => UsesLookup(b.Left) || UsesLookup(b.Right),
        UnaryNode u => UsesLookup(u.Operand),
        _ => false
    };

    public Projection BindRow(UserSession session, TableDef table, OperationBinding binding, bool validation = false)
    {
        table = sys.Context.Design.Tables.FirstOrDefault(t => t.Id == table.Id)
            ?? throw Invalid("جدول الربط غير موجود في النظام الحالي.");
        if (!session.Can(table.Id, TablePermission.View)) throw new PermissionDeniedException("لا تملك صلاحية عرض بيانات العملية.");
        return BindProjection(session, binding, source =>
        {
            var f = table.Field(source);
            if (f == null) return null;
            if (!ProjectionField(f) || session.FieldAccessFor(table.Id, f.Id) == FieldAccess.Hidden)
                throw new PermissionDeniedException("حقل العملية محجوب أو غير صالح للقراءة.");
            return f.Name;
        }, validation);
    }

    // The query service supplies only columns already authorized and selected by the query;
    // KPIs supply only the scoped aggregate and its count. No repository lookups are possible.
    internal Projection BindProjection(UserSession session, OperationBinding binding, Func<string, string?> resolve,
        bool validation = false)
    {
        session.DemandSystem(sys.Context.Info.SystemId);
        var version = sys.Context.DesignVersion;
        var id = binding.OperationId;
        // Demand/Deny can write an audit on a second connection. Use side-effect-free checks instead.
        if (!session.Has(SystemPermission.Run) || !session.CanRunAction(UserSession.ActionKeys.Operation(id)))
            throw new PermissionDeniedException("لا تملك صلاحية تشغيل العملية المرتبطة.");
        if (Blank(id) || binding.Inputs is null || binding.Inputs.Count > 64) throw Invalid("ربط العملية غير صالح.");
        var source = Published(id);
        if (!Blank(source.AllowedRoles) && !session.Roles.Any(r => !r.Disabled && Parts(source.AllowedRoles).Any(a => Names.Equals(a, r.Name) || a == r.Id)))
            throw new PermissionDeniedException("لا يسمح دور المستخدم بتشغيل العملية المرتبطة.");
        if (!IsProjectionCandidate(source)) throw Invalid("اختر عملية حسابية منشورة دون قراءة أو كتابة أو استدعاء أو انتظار أو إعادة محاولة.");
        var plan = PublishedPlans(source)[id];
        var op = plan.Definition;
        if (!IsProjectionCandidate(op) || op.Nodes.Select(n => n.Expression).Concat(op.Variables.Select(v => v.Default))
            .Any(expr => !Blank(expr) && UsesLookup(HudHudExpressionLanguage.Check(expr))))
            throw Invalid("لا يسمح بجلب بيانات إضافية في عملية مرتبطة.");

        var output = binding.Output;
        var validateOnly = validation && op.Nodes.Any(n => n.Kind == K.Validate) &&
            !op.Nodes.Any(n => n.Kind == K.Return) && !op.Variables.Any(v => v.Scope == OperationScope.Output);
        if (!validateOnly && (Blank(output) || !op.Nodes.Any(n => n.Kind == K.Return && Names.Equals(Target(n), output)) &&
            !op.Variables.Any(v => v.Scope == OperationScope.Output && Names.Equals(v.Name, output))))
            throw Invalid("اختر مخرجاً موجوداً في العملية.");
        var inputs = op.Variables.Where(Input).ToDictionary(v => v.Name, Names);
        var mappings = new Dictionary<string, string>(Names);
        foreach (var (key, value) in binding.Inputs)
            if (!inputs.ContainsKey(key) || Blank(value) || !mappings.TryAdd(key, value)) throw Invalid("راجع أسماء مدخلات العملية.");
        var fields = new List<(OperationVariable Variable, string Key)>();
        foreach (var v in inputs.Values)
        {
            var mapped = mappings.TryGetValue(v.Name, out var key);
            if (resolve(key ?? v.Name) is { } field) fields.Add((v, field));
            else if (mapped || v.Scope == OperationScope.Field || (!v.Nullable && Blank(v.Default)))
                throw Invalid($"اربط المدخل «{v.Name}» بحقل متاح.");
        }

        int maxRows = Math.Min(op.MaxRows, 5_000), rows = 0, stepsLeft = 50_000;
        var elapsed = new Stopwatch();
        var retained = new ValueBudget(maxRows);
        object? Evaluate(IReadOnlyDictionary<string, object?> row)
        {
            if (version != sys.Context.DesignVersion) throw new HudHudException(ErrorCategory.Conflict, "تغير التصميم؛ أعد تحميله.");
            if (++rows > maxRows || stepsLeft < 1) throw Limit();
            var remaining = Math.Min(250, 2_000 - (int)elapsed.ElapsedMilliseconds);
            if (remaining <= 0) throw Invalid("تجاوزت العملية المرتبطة مهلة الحساب.");
            elapsed.Start();
            using var timer = new CancellationTokenSource(remaining);
            try
            {
                var run = new RunState(sys, session, false, null, Math.Min(stepsLeft, Math.Min(256, op.MaxSteps)), maxRows);
                run.Check(timer.Token);
                var args = new Dictionary<string, object?>(Names);
                foreach (var (v, key) in fields)
                {
                    // SQLite stores money as REAL and Boolean as INTEGER. Do not pass collections,
                    // reflection targets, or any object capable of invoking user code to the interpreter.
                    var value = row.GetValueOrDefault(key);
                    args[v.Name] = value switch
                    {
                        double d when v.Type == OperationType.Decimal && Values.TryNumber(d, out var m) => m,
                        long b when v.Type == OperationType.Boolean && b is 0 or 1 => b == 1,
                        null or string or long or int or decimal or double or bool or DateTime or Guid or TimeSpan => value,
                        _ => throw Invalid("مدخلات العمليات المرتبطة قيم مفردة فقط.")
                    };
                }
                // The projection subset runs on the synchronous interpreter path (InvokeSync): no Task is
                // blocked on and no synchronization context is captured, so record saves cannot deadlock (HH-008).
                var result = new Invocation(run, plan).InvokeSync(args, timer.Token);
                run.Check(timer.Token);
                stepsLeft -= run.Trace.Count;
                if (validateOnly) return true;
                if (!result.TryGetValue(output, out var scalar) || scalar is global::System.Collections.IEnumerable and not string)
                    throw Invalid("لم تُرجع العملية القيمة المفردة المطلوبة.");
                return retained.Copy(scalar);
            }
            catch (OperationCanceledException) { throw Invalid("انتهت مهلة العملية المرتبطة."); }
            finally { elapsed.Stop(); }
        }
        return new(maxRows, Evaluate);
    }
}
