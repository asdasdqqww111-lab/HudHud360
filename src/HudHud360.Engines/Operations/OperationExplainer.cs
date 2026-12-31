using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Operations;

public sealed record OperationExplanation(
    string Goal,
    IReadOnlyList<string> Inputs,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> Tables,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<string> Formulas,
    IReadOnlyList<string> Calls,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> StepNodeIds,
    IReadOnlyList<OperationDiagnostic> Issues,
    string StatusText,
    string LastModifiedText,
    int Version,
    string Narrative);

/// <summary>Builds a faithful explanation of a stored operation. Every line is derived from the actual definition; nothing is assumed or invented.</summary>
public static class OperationExplainer
{
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);

    public static string KindLabel(K kind) => kind switch
    {
        K.Start => "بداية", K.End => "نهاية", K.Return => "إرجاع نتيجة", K.Stop => "إيقاف", K.Break => "خروج من الحلقة", K.Continue => "متابعة الحلقة",
        K.Set => "تعيين / معادلة", K.If => "شرط", K.Switch => "حالات متعددة", K.Validate => "تحقق", K.Repeat => "تكرار بعدد", K.ForEach => "لكل عنصر",
        K.While => "طالما", K.DoWhile => "نفذ ثم تحقق", K.Call => "استدعاء عملية", K.Parallel => "حسابات متوازية", K.Wait => "انتظار",
        K.Rules => "قواعد الأعمال", K.Read => "قراءة بيانات", K.Query => "استعلام", K.Create => "إنشاء سجل", K.Update => "تحديث سجل", K.Delete => "حذف سجل",
        K.Filter => "تصفية", K.Sort => "فرز", K.Group => "تجميع بيانات", K.Merge => "دمج قائمتين", K.Map => "تحويل", K.Begin => "بدء معاملة",
        K.Commit => "اعتماد المعاملة", K.Rollback => "تراجع عن المعاملة", K.Comment => "تعليق",
        K.ExportExcel => "تصدير Excel", K.CreateWord => "إنشاء مستند Word", K.CreatePresentation => "إنشاء عرض PowerPoint", _ => kind.ToString()
    };

    private static string TypeLabel(T type) => type switch
    {
        T.Decimal => "رقم عشري", T.Integer => "عدد صحيح", T.Double => "رقم عشري مزدوج", T.String => "نص", T.Boolean => "منطقي (صح/خطأ)",
        T.Date => "تاريخ", T.DateTime => "تاريخ ووقت", T.TimeSpan => "مدة", T.Guid => "معرّف", T.Enum => "قائمة خيارات",
        T.Object => "كائن", T.List => "قائمة", T.Dictionary => "سجل/قاموس", T.DataTable => "جدول بيانات", _ => type.ToString()
    };

    public static OperationExplanation Explain(ComplexOperation op, SystemDesign? design)
    {
        var nodes = op.Nodes ?? [];
        var variables = op.Variables ?? [];
        var byId = nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var inputs = variables.Where(v => v.Scope is S.Input or S.Field)
            .Select(v => $"{v.Name} ({TypeLabel(v.Type)})" + (v.Nullable ? " — اختياري" : " — مطلوب") + (!Blank(v.Default) ? $" — الافتراضي: {v.Default}" : ""))
            .ToList();
        var outputs = variables.Where(v => v.Scope == S.Output)
            .Select(v => $"{v.Name} ({TypeLabel(v.Type)})").ToList();
        foreach (var n in nodes.Where(n => n.Kind == K.Return))
        {
            var target = !Blank(n.Target) ? n.Target : "Result";
            var line = $"إرجاع «{target}»" + (!Blank(n.Expression) ? $" = {n.Expression}" : "");
            if (!outputs.Contains(line)) outputs.Add(line);
        }

        string TableName(string reference) =>
            design?.Table(reference)?.DisplayName ?? (Blank(reference) ? "" : reference);
        var tables = nodes
            .Where(n => n.Kind is K.Read or K.Query or K.Create or K.Update or K.Delete or K.ExportExcel or K.Rules && !Blank(n.Reference))
            .Select(n => TableName(n.Reference)).Where(t => !Blank(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var conditions = nodes.Where(n => n.Kind == K.If)
            .Select(n => $"شرط في «{NameOf(n)}»: {n.Expression}").Where(s => !s.EndsWith(':')).ToList();
        var formulas = new List<string>();
        foreach (var n in nodes)
        {
            if (n.Kind == K.Set && !Blank(n.Expression))
                formulas.Add($"«{NameOf(n)}»: [{n.Target}] = {n.Expression}");
            if (n.Kind == K.Map)
                foreach (var (key, expr) in n.Bindings ?? [])
                    formulas.Add($"«{NameOf(n)}» ({key}): {expr}");
            if (n.Kind == K.Validate && !Blank(n.Expression))
                formulas.Add($"تحقق «{NameOf(n)}»: {n.Expression}");
        }

        var calls = new List<string>();
        foreach (var n in nodes)
        {
            if (n.Kind == K.Call)
            {
                var child = design?.ComplexOperations.FirstOrDefault(o => string.Equals(o.OperationId, n.Reference, StringComparison.OrdinalIgnoreCase));
                calls.Add($"«{NameOf(n)}» تستدعي «{child?.Name ?? n.Reference}»");
            }
            if (n.Kind == K.Parallel)
                foreach (var (key, id) in n.ParallelOperations ?? [])
                {
                    var child = design?.ComplexOperations.FirstOrDefault(o => string.Equals(o.OperationId, id, StringComparison.OrdinalIgnoreCase));
                    calls.Add($"فرع متوازٍ «{key}» في «{NameOf(n)}»: «{child?.Name ?? id}»");
                }
        }

        var (steps, stepIds) = Linearize(op, byId, TableName);
        var issues = OperationAnalyzer.Analyze(op, design);
        var goal = !Blank(op.Description) ? op.Description :
            $"عملية «{op.Name}»" + (!Blank(op.Category) ? $" ضمن فئة {op.Category}" : "") +
            $": {nodes.Count} خطوة، {variables.Count} متغير. لم يُكتب وصف أعمق للهدف في تعريف العملية.";

        var statusText = op.Status switch
        {
            OperationStatus.Published => "منشورة (تعمل عند التنفيذ)",
            OperationStatus.Archived => "مؤرشفة (لا تعمل)",
            _ => "مسودة (قابلة للتعديل، لا تعمل بعد)"
        };
        var narrative = BuildNarrative(op, goal, inputs, outputs, tables, conditions, formulas, calls, steps, issues, statusText);

        return new(goal, inputs, outputs, tables, conditions, formulas, calls, steps, stepIds, issues,
            statusText, op.UpdatedAt.ToLocalTime().ToString("g"), op.Version, narrative);
    }

    private static string NameOf(OperationNode n) => string.IsNullOrEmpty(n.Name) ? n.Kind.ToString() : n.Name;

    private static (List<string> Steps, List<string> Ids) Linearize(ComplexOperation op, Dictionary<string, OperationNode> byId, Func<string, string> tableName)
    {
        var steps = new List<string>();
        var ids = new List<string>();
        var start = (op.Nodes ?? []).FirstOrDefault(n => n.Kind == K.Start);
        if (start is null)
        {
            foreach (var n in op.Nodes ?? []) { steps.Add(Describe(n, tableName)); ids.Add(n.Id); }
            return (steps, ids);
        }
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(OperationNode node, string branchLabel, int depth)
        {
            if (depth > 24 || steps.Count >= 120) return;
            if (!visited.Add(node.Id)) { steps.Add($"{Indent(depth)}↩ يتفرع عودة إلى «{NameOf(node)}»"); ids.Add(node.Id); return; }
            steps.Add(Describe(node, tableName, branchLabel, depth));
            ids.Add(node.Id);
            if (node.Kind is K.End or K.Stop) return;
            Walkedges(node, byId, tableName, Walk, depth);
        }
        void Walkedges(OperationNode node, Dictionary<string, OperationNode> map, Func<string, string> tn,
            Action<OperationNode, string, int> walk, int depth)
        {
            void Go(string? to, string label)
            {
                if (!Blank(to) && map.TryGetValue(to!, out var dest)) walk(dest, label, depth + 1);
                else if (!Blank(to)) { steps.Add($"{Indent(depth + 1)}⚠ وصلة «{label}» إلى خطوة غير موجودة"); ids.Add(""); }
            }
            if (node.Kind is K.Return or K.Break or K.Continue) return;
            if (node.Kind == K.Switch)
            {
                foreach (var (key, to) in node.Cases ?? []) Go(to, $"حالة «{key}»");
                Go(node.Alternate, "الافتراضي");
            }
            else if (node.Kind == K.If)
            {
                Go(node.Next, "نعم");
                Go(node.Alternate, "لا");
            }
            else if (node.Kind is K.While or K.DoWhile or K.Repeat or K.ForEach)
            {
                Go(node.Next, "جسم الحلقة");
                Go(node.Alternate, "خروج الحلقة");
            }
            else Go(node.Next, "التالي");
            Go(node.OnError, "عند الخطأ");
        }
        Walk(start, "", 0);
        // Any node never reached is still listed honestly at the end.
        foreach (var n in op.Nodes ?? [])
            if (!ids.Contains(n.Id) && n.Kind != K.Comment)
            {
                steps.Add($"غير مرتبطة: {Describe(n, tableName)}");
                ids.Add(n.Id);
            }
        return (steps, ids);
    }

    private static string Indent(int depth) => depth <= 0 ? "" : new string(' ', Math.Min(depth, 4) * 3);

    private static string Describe(OperationNode n, Func<string, string> tableName, string branchLabel = "", int depth = 0)
    {
        var parts = new List<string> { $"{Indent(depth)}{(Blank(branchLabel) ? "" : branchLabel + ": ")}{NameOf(n)} ({KindLabel(n.Kind)})" };
        if (!Blank(n.Expression)) parts.Add($"— {n.Expression}");
        if (!Blank(n.Target)) parts.Add($"← [{n.Target}]");
        if (!Blank(n.Reference) && n.Kind is K.Read or K.Query or K.Create or K.Update or K.Delete or K.ExportExcel or K.Rules or K.Call or K.Filter or K.Sort or K.Group or K.Merge or K.Map)
            parts.Add($"‹{tableName(n.Reference)}›");
        if (n.Kind == K.If && !Blank(n.Expression)) parts.Add("(عند التحقق يُتّبع مسار «نعم»، وإلا «لا»)");
        var bindings = n.Bindings;
        if (bindings is { Count: > 0 } && n.Kind is K.Create or K.Update)
            parts.Add("(" + string.Join("، ", bindings.Select(b => $"{b.Key} = {b.Value}")) + ")");
        else if (bindings is { Count: > 0 } && n.Kind == K.CreateWord)
            parts.Add("(قالب مستند)");
        if (!Blank(n.Comment)) parts.Add($"— تعليق: {n.Comment}");
        return string.Join(" ", parts);
    }

    private static string BuildNarrative(ComplexOperation op, string goal, List<string> inputs, List<string> outputs,
        List<string> tables, List<string> conditions, List<string> formulas, List<string> calls,
        List<string> steps, IReadOnlyList<OperationDiagnostic> issues, string statusText)
    {
        static string Section(string title, IReadOnlyList<string> lines) =>
            lines.Count == 0 ? $"{title}: لا شيء معرّف." : $"{title}:\n" + string.Join("\n", lines.Select(l => "• " + l));
        var errorCount = issues.Count(i => i.Severity == OperationDiagnosticSeverity.Error);
        var warnCount = issues.Count(i => i.Severity == OperationDiagnosticSeverity.Warning);
        return string.Join("\n\n",
            $"ملخص عملية «{op.Name}»",
            $"الهدف: {goal}",
            $"الحالة: {statusText} — الإصدار {op.Version} — آخر تعديل {op.UpdatedAt.ToLocalTime():g}",
            Section("المدخلات", inputs),
            Section("المخرجات", outputs),
            Section("الجداول والاستعلامات المستخدمة", tables),
            Section("الشروط", conditions),
            Section("المعادلات والحسابات", formulas),
            Section("عمليات مستدعاة", calls),
            steps.Count == 0 ? "الخطوات: لا توجد خطوات." : "خطوات التنفيذ بالترتيب:\n" + string.Join("\n", steps),
            errorCount + warnCount == 0
                ? "التحليل: لا توجد أخطاء أو تحذيرات مكتشفة في التعريف الحالي."
                : $"التحليل: {errorCount} خطأ و{warnCount} تحذير. راجع لوحة التحليل للتفاصيل وطريقة الإصلاح.");
    }
}
