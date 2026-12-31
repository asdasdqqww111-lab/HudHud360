using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Operations;

/// <summary>Advisory, non-throwing diagnostics for a complex operation definition. Nothing here mutates the definition or invents logic: every finding is derived from the stored nodes, variables and design references.</summary>
public enum OperationDiagnosticSeverity { Error, Warning, Info }

public sealed record OperationDiagnostic(OperationDiagnosticSeverity Severity, string Code, string Message, string? NodeId = null, string? FixHint = null);

/// <summary>Overall readiness of an operation for a non-technical user.</summary>
public enum OperationHealth { Healthy, Incomplete, NeedsFix }

public static class OperationAnalyzer
{
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
    private static bool Writes(K kind) => kind is K.Create or K.Update or K.Delete;
    private static bool Loop(K kind) => kind is K.While or K.DoWhile or K.Repeat or K.ForEach;
    private static bool Terminal(K kind) => kind is K.Return or K.End or K.Stop;
    private static bool HasNext(K kind) => kind is not (K.End or K.Stop or K.Return or K.Continue or K.Break or K.Switch);
    private static bool ItemKind(K kind) => kind is K.Map or K.Sort or K.Group or K.Filter;
    private static string Display(OperationNode n) => string.IsNullOrEmpty(n.Name) ? n.Kind.ToString() : n.Name;
    private static string NodeTarget(OperationNode node) => !Blank(node.Target) ? node.Target : node.Kind switch
    {
        K.Return => "Result", K.ForEach => "Item", K.Repeat => "Index", _ => ""
    };
    private static bool ValidName(string? key) => !Blank(key) && key!.Length <= 128 && key.Trim() == key && key.IndexOfAny(['.', '[', ']']) < 0;

    private static Type SchemaTypeOf(OperationVariable v) => v.Type switch
    {
        T.Decimal => typeof(decimal), T.Integer => typeof(long), T.Double => typeof(double),
        T.String => typeof(string), T.Boolean => typeof(bool), T.Date or T.DateTime => typeof(DateTime),
        T.Guid => typeof(Guid), _ => typeof(object)
    };

    /// <summary>Overall health: any error means the operation needs fixing; warnings mean it is incomplete; otherwise healthy.</summary>
    public static OperationHealth HealthOf(ComplexOperation op, SystemDesign? design)
    {
        var issues = Analyze(op, design);
        if (issues.Any(i => i.Severity == OperationDiagnosticSeverity.Error)) return OperationHealth.NeedsFix;
        if (issues.Any(i => i.Severity == OperationDiagnosticSeverity.Warning)) return OperationHealth.Incomplete;
        return OperationHealth.Healthy;
    }

    public static string HealthText(OperationHealth health) => health switch
    {
        OperationHealth.NeedsFix => "تحتاج إلى إصلاح",
        OperationHealth.Incomplete => "غير مكتملة",
        _ => "سليمة"
    };

    public static IReadOnlyList<OperationDiagnostic> Analyze(ComplexOperation op, SystemDesign? design)
    {
        var issues = new List<OperationDiagnostic>();
        void Error(string code, string message, string? nodeId = null, string? hint = null) =>
            issues.Add(new(OperationDiagnosticSeverity.Error, code, message, nodeId, hint));
        void Warn(string code, string message, string? nodeId = null, string? hint = null) =>
            issues.Add(new(OperationDiagnosticSeverity.Warning, code, message, nodeId, hint));

        var nodes = op.Nodes ?? [];
        var variables = op.Variables ?? [];

        if (Blank(op.Name)) Error("name-required", "اسم العملية مطلوب.", null, "اكتب اسمًا واضحًا للعملية في خصائص العملية.");
        if (op.TimeoutMs is < 1 or > 600_000 || op.MaxSteps is < 1 or > 100_000 || op.MaxRows is < 1 or > 10_000)
            Error("limits", "حدود التنفيذ خارج النطاق المسموح (1–100000 خطوة، 1–10000 صف، 1–600000 مللي ثانية).", null, "راجع إعدادات العملية المتقدمة.");
        if (nodes.Count > 1000) Error("limits", "عدد الخطوات يتجاوز 1000.", null, "قسّم العملية إلى عمليات فرعية أصغر.");
        if (variables.Count > 512) Error("limits", "عدد المتغيرات يتجاوز 512.", null, "احذف المتغيرات غير المستخدمة.");

        var starts = nodes.Where(n => n.Kind == K.Start).ToList();
        if (starts.Count == 0) Error("no-start", "لا توجد عقدة بداية في العملية.", null, "أضف عقدة «بداية» واحدة — هي نقطة انطلاق التنفيذ.");
        if (starts.Count > 1) Error("multiple-start", $"توجد {starts.Count} عقد بداية؛ يجب أن توجد واحدة فقط.", starts[1].Id, "احذف عقد البداية الزائدة.");
        if (!nodes.Any(n => Terminal(n.Kind)))
            Warn("no-exit", "لا توجد نهاية للعملية (نهاية أو إرجاع أو إيقاف).", null, "أضف عقدة «نهاية» أو «إرجاع» في آخر مسار تنفيذ.");

        var byId = new Dictionary<string, OperationNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            if (Blank(n.Id)) { Error("node-id", "عقدة بلا معرّف.", null, "احذف العقدة وأعد إضافتها."); continue; }
            if (!byId.TryAdd(n.Id, n)) Error("duplicate-id", $"معرّف العقدة «{n.Id}» مكرر.", n.Id, "احذف إحدى العقدتين المكررتين.");
        }
        foreach (var group in nodes.Where(n => !Blank(n.Name)).GroupBy(n => n.Name.Trim(), StringComparer.OrdinalIgnoreCase))
            if (group.Count() > 1)
                Warn("duplicate-name", $"اسم الخطوة «{group.Key}» مكرر في العملية.", group.First().Id, "ميّز الخطوات بأسماء مختلفة لتسهيل تتبعها.");

        // Variables
        var seenVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variables)
        {
            if (!ValidName(v.Name)) { Error("variable-name", $"اسم المتغير «{v.Name}» غير صالح.", null, "استخدم اسمًا بلا مسافات في الطرفين وبلا . أو [ أو ]."); continue; }
            if (!seenVars.Add(v.Name)) Error("variable-duplicate", $"المتغير «{v.Name}» معرّف أكثر من مرة.", null, "احذف التكرار بحيث يبقى تعريف واحد لكل اسم.");
            if (!Enum.IsDefined(v.Type)) Error("variable-type", $"نوع المتغير «{v.Name}» غير معروف.", null, "اختر نوعًا من القائمة.");
            if (v.Scope == S.Group && Blank(v.Group)) Error("variable-group", $"حدد مجموعة المتغير «{v.Name}».", null, "اكتب اسم المجموعة أو غيّر نطاق المتغير.");
            if (v.Type == T.Enum && (v.Choices ?? "").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Length == 0)
                Error("variable-choices", $"حدد خيارات «{v.Name}» مفصولة بـ |.", null, "مثال: مفتوح|مغلق");
        }

        // Reachability from the (first) start, following real edges only.
        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (starts.Count > 0)
        {
            var queue = new Queue<string>();
            queue.Enqueue(starts[0].Id); reachable.Add(starts[0].Id);
            while (queue.TryDequeue(out var id))
            {
                if (!byId.TryGetValue(id, out var n)) continue;
                foreach (var to in Edges(n))
                    if (!Blank(to) && byId.ContainsKey(to) && reachable.Add(to)) queue.Enqueue(to);
            }
        }

        // Schema for expression checks, mirroring the engine compiler.
        var schema = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variables)
            if (ValidName(v.Name)) schema.TryAdd(v.Name, SchemaTypeOf(v));
        foreach (var n in nodes)
        {
            var target = NodeTarget(n);
            if (!Blank(target)) schema.TryAdd(target, typeof(object));
            if (n.Kind == K.Parallel) foreach (var name in n.Bindings?.Keys ?? Enumerable.Empty<string>()) schema.TryAdd(name, typeof(object));
            foreach (var name in n.ParallelOperations?.Keys ?? Enumerable.Empty<string>())
                if ((n.AwaitBranch ?? "").Length == 0 || string.Equals(n.AwaitBranch, name, StringComparison.OrdinalIgnoreCase))
                    schema[name] = typeof(Dictionary<string, object?>);
        }
        schema.TryAdd("Error", typeof(string));

        void CheckExpr(string? expr, OperationNode? node, string what)
        {
            if (Blank(expr)) return;
            var local = new Dictionary<string, Type>(schema, StringComparer.OrdinalIgnoreCase);
            var group = node?.Group ?? "";
            foreach (var v in variables.Where(v => v.Scope == S.Group && v.Group != group)) local.Remove(v.Name);
            if (node is not null && ItemKind(node.Kind)) { local["Item"] = typeof(object); local["Index"] = typeof(long); }
            try { HudHudExpressionLanguage.Check(expr!, local); }
            catch (HudHudException ex)
            {
                Error("bad-expression",
                    node is null ? $"تعبير غير صالح في {what}: {ex.UserMessage}" : $"تعبير غير صالح في «{Display(node)}» ({what}): {ex.UserMessage}",
                    node?.Id, "راجع صياغة المعادلة وأسماء المتغيرات بين قوسين [ ].");
            }
        }

        foreach (var v in variables.Where(v => !Blank(v.Default))) CheckExpr(v.Default, null, $"القيمة الافتراضية للمتغير «{v.Name}»");
        if (!Blank(op.IdempotencyKey)) CheckExpr(op.IdempotencyKey, null, "تعبير مفتاح منع التكرار");

        var namesSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            var isReachable = reachable.Contains(n.Id);
            if (n.Kind != K.Comment && starts.Count > 0 && !isReachable)
                Warn("unlinked-step", $"الخطوة «{Display(n)}» ({n.Kind}) غير مرتبطة بمسار التنفيذ ولن تُنفّذ أبدًا.", n.Id,
                    "اربطها من الخطوة السابقة أو احذفها.");

            foreach (var (label, to) in new[] { ("التالي", n.Next), ("البديل", n.Alternate), ("عند الخطأ", n.OnError) })
                if (!Blank(to) && !byId.ContainsKey(to))
                    Error("broken-link", $"وصلة «{label}» في «{Display(n)}» تشير إلى خطوة غير موجودة.", n.Id, "أعد ربط الوصلة بخطوة موجودة أو امسحها.");
            foreach (var (key, to) in n.Cases ?? [])
                if (!byId.ContainsKey(to))
                    Error("broken-link", $"حالة «{key}» في «{Display(n)}» تشير إلى خطوة غير موجودة.", n.Id, "أعد ربط الحالة بخطوة موجودة أو احذفها.");

            if (isReachable && HasNext(n.Kind) && Blank(n.Next) && n.Kind != K.Switch)
                Error("missing-next", $"الخطوة «{Display(n)}» تفتقر إلى الوصلة التالية.", n.Id, "اربط مخرج «التالي» بالخطوة اللاحقة.");

            var expressionRequired = Loop(n.Kind) || n.Kind is K.Set or K.If or K.Switch or K.Validate or K.Wait
                || n.Kind is K.Update or K.Delete or K.Filter or K.Sort or K.Group or K.Merge
                || (n.Kind == K.Map && (n.Bindings?.Count ?? 0) == 0);
            if (expressionRequired && Blank(n.Expression))
                Error("expression-required", $"الخطوة «{Display(n)}» تحتاج إلى تعبير/معادلة.", n.Id, "اكتب التعبير في خصائص الخطوة أو استخدم منشئ المعادلات المرئي.");

            var targetRequired = n.Kind is K.Set or K.Call or K.Read or K.Query or K.Filter or K.Sort or K.Group or K.Merge or K.Map
                || n.Kind is K.ExportExcel or K.CreateWord or K.CreatePresentation;
            if (targetRequired && Blank(NodeTarget(n)))
                Error("target-required", $"الخطوة «{Display(n)}» تحتاج إلى متغير نتيجة.", n.Id, "حدد اسم المتغير الذي ستُحفظ فيه النتيجة.");

            if (n.Kind == K.Switch && (n.Cases?.Count ?? 0) == 0)
                Error("switch-cases", $"عقدة الحالات «{Display(n)}» بلا أي حالة.", n.Id, "أضف حالة واحدة على الأقل أو غيّر نوع العقدة.");
            if (n.Kind == K.CreateWord && !(n.Bindings?.Keys.Any(k => string.Equals(k, "Body", StringComparison.OrdinalIgnoreCase)) ?? false))
                Error("word-body", $"عقدة Word «{Display(n)}» تحتاج رابط «Body» (نص القالب).", n.Id, "أضف رابطًا باسم Body يحتوي نص قالب المستند.");
            if (n.Kind == K.CreatePresentation && (n.Bindings?.Count ?? 0) == 0)
                Error("presentation-slides", $"عقدة PowerPoint «{Display(n)}» تحتاج شريحة واحدة على الأقل.", n.Id, "أضف روابط: عنوان الشريحة ← نص نقاطها.");
            if ((n.Kind is K.Create or K.Update or K.Parallel) && (n.Bindings?.Count ?? 0) == 0 && (n.ParallelOperations?.Count ?? 0) == 0)
                Error("bindings-required", $"الخطوة «{Display(n)}» تحتاج إلى روابط قيم.", n.Id, "أضف رابطًا واحدًا على الأقل بين الحقول والتعبيرات.");
            if (n.Kind == K.Parallel && (n.Bindings?.Count ?? 0) > 32)
                Error("parallel-limit", $"عقدة التوازي «{Display(n)}» تتجاوز 32 تعبيرًا.", n.Id, "قلّل عدد التعبيرات المتوازية.");

            CheckExpr(n.Expression, n, "المعادلة");
            foreach (var (key, expr) in n.Bindings ?? []) CheckExpr(expr, n, $"رابط «{key}»");
            if (ItemKind(n.Kind) || n.Kind == K.Merge) CheckExpr(ReferenceExpression(n.Reference), n, "المصدر");

            CheckDataNode(n, design, Error, Warn);
            CheckCallNode(n, design, Error, Warn);
        }

        if (nodes.Any(n => Writes(n.Kind)) && Blank(op.IdempotencyKey))
            Error("idempotency-required", "العملية تكتب بيانات لكن مفتاح منع التكرار غير محدد؛ لن يقبلها المحرك.", null,
                "حدد تعبير مفتاح منع التكرار (مثل [RequestId]) في إعدادات العملية.");

        return issues;
    }

    private static IEnumerable<string> Edges(OperationNode n)
    {
        if (!Blank(n.Next)) yield return n.Next;
        if (!Blank(n.Alternate)) yield return n.Alternate;
        if (!Blank(n.OnError)) yield return n.OnError;
        foreach (var to in n.Cases?.Values ?? Enumerable.Empty<string>()) if (!Blank(to)) yield return to;
    }

    private static string ReferenceExpression(string? reference) =>
        string.IsNullOrEmpty(reference) ? "[]" : reference.StartsWith('[') ? reference : $"[{reference}]";

    private static void CheckDataNode(OperationNode n, SystemDesign? design,
        Action<string, string, string?, string?> error, Action<string, string, string?, string?> warn)
    {
        if (n.Kind is not (K.Read or K.Query or K.Create or K.Update or K.Delete or K.ExportExcel)) return;
        if (design is null) return;
        var display = Display(n);
        if (n.Kind == K.Query && design.Queries.Any(q => string.Equals(q.Id, n.Reference, StringComparison.OrdinalIgnoreCase))) return;
        var table = design.Table(n.Reference);
        if (table is null)
        {
            error("table-missing", $"الخطوة «{display}» تشير إلى جدول/استعلام غير موجود: «{n.Reference}».", n.Id,
                "اختر جدولًا أو استعلامًا موجودًا في هذا النظام.");
            return;
        }
        if (n.Kind is K.Create or K.Update && n.Bindings is not null)
        {
            foreach (var key in n.Bindings.Keys)
            {
                var f = table.Field(key);
                if (f is null)
                {
                    error("field-missing", $"الحقل «{key}» غير موجود في جدول «{table.DisplayName}» (خطوة «{display}»).", n.Id,
                        "اختر حقلًا موجودًا في الجدول.");
                }
                else if (!FieldTypeInfo.HasColumn(f.Type) || f.Type is FieldType.AutoNumber or FieldType.Calculated || n.Kind == K.Update && f.ReadOnly)
                {
                    error("field-readonly", $"الحقل «{key}» في «{display}» غير قابل للكتابة.", n.Id,
                        "اختر حقلًا قابلًا للكتابة.");
                }
            }
        }
    }

    private static void CheckCallNode(OperationNode n, SystemDesign? design,
        Action<string, string, string?, string?> error, Action<string, string, string?, string?> warn)
    {
        if (design is null) return;
        var display = Display(n);
        if (n.Kind == K.Call && !Blank(n.Reference))
        {
            var child = design.ComplexOperations.FirstOrDefault(o => string.Equals(o.OperationId, n.Reference, StringComparison.OrdinalIgnoreCase));
            if (child is null)
                error("call-missing", $"الخطوة «{display}» تستدعي عملية غير موجودة.", n.Id, "اختر عملية موجودة في هذا النظام أو احذف الاستدعاء.");
            else if (child.Status != OperationStatus.Published)
                warn("call-unpublished", $"العملية الفرعية «{child.Name}» غير منشورة؛ لن تعمل عند تنفيذ هذه العملية.", n.Id,
                    "انشر العملية الفرعية أولًا.");
        }
        foreach (var (key, id) in n.ParallelOperations ?? new Dictionary<string, string>())
        {
            var child = design.ComplexOperations.FirstOrDefault(o => string.Equals(o.OperationId, id, StringComparison.OrdinalIgnoreCase));
            if (child is null)
                error("branch-missing", $"فرع التوازي «{key}» في «{display}» يشير إلى عملية غير موجودة.", n.Id, "اختر عملية منشورة موجودة.");
            else if (child.Status != OperationStatus.Published)
                error("branch-unpublished", $"فرع التوازي «{key}» («{child.Name}») غير منشور؛ المحرك يشترط عملية منشورة دون آثار جانبية.", n.Id,
                    "انشر العملية الفرعية واجعلها حسابية فقط.");
        }
    }
}
