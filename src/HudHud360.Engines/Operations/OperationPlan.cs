using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;

namespace HudHud360.Engines.Operations;

public sealed partial class ComplexOperationsEngine
{
    private sealed record Plan(ComplexOperation Definition, Dictionary<string, OperationNode> Nodes,
        OperationNode Start, Dictionary<string, Plan> Calls)
    {
        public Dictionary<string, Dictionary<string, Plan>> Parallel { get; } = [];
    }

    private static bool Writes(K kind) => kind is K.Create or K.Update or K.Delete;
    private static bool Loop(K kind) => kind is K.While or K.DoWhile or K.Repeat or K.ForEach;
    private static bool Terminal(K kind) => kind is K.Return or K.End or K.Stop;
    private static string Target(OperationNode node) => !Blank(node.Target) ? node.Target : node.Kind switch
    {
        K.Return => "Result", K.ForEach => "Item", K.Repeat => "Index", _ => ""
    };
    private static bool Input(OperationVariable v) => v.Scope is S.Field or S.Input;
    private static bool ValidName(string key) => !Blank(key) && key.Length <= 128 && key.Trim() == key && key.IndexOfAny(['.', '[', ']']) < 0;

    private ComplexOperation Published(string id)
    {
        var matching = sys.Context.Design.ComplexOperations.Where(op => op.OperationId == id).Take(2).ToList();
        return matching.Count == 1 && matching[0].Status == OperationStatus.Published ? matching[0]
            : throw new HudHudException(ErrorCategory.NotFound, "لا توجد عملية منشورة بهذا المعرّف في النظام الحالي.");
    }

    // Cache compiled metadata only. No session, authorization decision, result or trace is shared.
    private readonly Lock _cacheGate=new();
    private readonly Dictionary<string,(int Version, Dictionary<string,Plan> Plans, Dictionary<string,string> Sources)> _cache=[];
    internal int PlanHits { get; private set; }
    private Dictionary<string,Plan> PublishedPlans(ComplexOperation root)
    {
        int version=sys.Context.DesignVersion;
        static string Fingerprint(ComplexOperation op)=>global::System.Text.Json.JsonSerializer.Serialize(op);
        lock(_cacheGate)
        {
            if(_cache.TryGetValue(root.OperationId,out var entry) && entry.Version==version &&
                entry.Sources.All(p=>Fingerprint(Published(p.Key))==p.Value))
            {
                PlanHits++;return entry.Plans;
            }
        }
        var plans=Compile(root);
        if(plans.Values.Sum(p=>p.Nodes.Count)<=256 && plans.Count<=16)
        {
            var frozen=plans.ToDictionary(p=>p.Key,p=>Fingerprint(p.Value.Definition));
            if(frozen.Values.Sum(v=>v.Length)<=131072 && version==sys.Context.DesignVersion)
                lock(_cacheGate)
                {
                    if(_cache.Count>=16)_cache.Remove(_cache.Keys.First());
                    _cache[root.OperationId]=(version,plans,frozen);
                }
        }
        return plans;
    }
    public void Validate(ComplexOperation operation) => Compile(operation);

    private Dictionary<string, Plan> Compile(ComplexOperation root)
    {
        var plans = new Dictionary<string, Plan>();
        var path = new HashSet<string>();
        var pure = new HashSet<string>();
        int totalNodes = 0;
        Plan Build(ComplexOperation source)
        {
            if (path.Count >= 16 || !path.Add(source.OperationId)) throw Invalid("استدعاء دائري أو عميق جداً؛ راجع العمليات الفرعية.");
            try
            {
                if (plans.TryGetValue(source.OperationId, out var cached)) return cached;
                if (Blank(source.Name) || Blank(source.OperationId) || source.OperationId.Length > 128 || source.Version < 1 || !Enum.IsDefined(source.Status))
                    throw Invalid("تحقق من الاسم والمعرّف والإصدار والحالة.");
                if (!Blank(source.SystemId) && source.SystemId != sys.Context.Info.SystemId) throw Invalid("هذه العملية تخص نظاماً آخر.");
                if (source.TimeoutMs is < 1 or > 600_000 || source.MaxSteps is < 1 or > 100_000 || source.MaxRows is < 1 or > 10_000)
                    throw Invalid("حدود التنفيذ: 1–100000 خطوة، 1–10000 صف، 1–600000 مللي ثانية.");
                if (source.Nodes.Count is < 2 or > 1000 || source.Variables.Count > 512 || (totalNodes += source.Nodes.Count) > 5000 || plans.Count >= 128)
                    throw Invalid("تحقق من عدد العقد أو المتغيرات أو العمليات الفرعية.");
                // DeepClone omits null properties, which would silently change a malformed join into wait-all.
                if (source.Nodes.Any(n => n.ParallelOperations is null || n.AwaitBranch is null))
                    throw Invalid("تحقق من قائمة العمليات المتوازية والفرع المنتظر.");
                var op = Json.DeepClone(source); // Freeze even designer previews before the first debugger pause.
                var schema = new Dictionary<string, Type>(Names);
                foreach (var v in op.Variables)
                {
                    if (!ValidName(v.Name) || !Enum.IsDefined(v.Type) || !Enum.IsDefined(v.Scope) || !schema.TryAdd(v.Name, SchemaType(v)))
                        throw Invalid($"المتغير «{v.Name}» مكرر أو غير صالح.");
                    if (v.Scope == S.Group && Blank(v.Group)) throw Invalid($"حدد مجموعة المتغير «{v.Name}».");
                    if (v.Type == OperationType.Enum && Parts(v.Choices).Length == 0) throw Invalid($"حدد خيارات «{v.Name}» مفصولة بعلامة |.");
                }
                var nodes = new Dictionary<string, OperationNode>();
                foreach (var n in op.Nodes)
                {
                    if (Blank(n.Id) || n.Id.Length > 128 || !nodes.TryAdd(n.Id, n) || !Enum.IsDefined(n.Kind)) throw Invalid("عقدة غير معروفة أو معرّف مفقود أو مكرر.");
                    if (n.Bindings.Count > 128 || n.Cases.Count > 128 || n.Bindings.Keys.Distinct(Names).Count() != n.Bindings.Count)
                        throw Invalid($"راجع عدد الروابط وتكرار أسمائها في «{n}».");
                    void Declare(string name)
                    {
                        if (!ValidName(name)) throw Invalid($"اسم هدف غير صالح في «{n}».");
                        schema.TryAdd(name, typeof(object));
                    }
                    if (!Blank(Target(n))) Declare(Target(n));
                    if (n.Kind == K.Parallel) foreach (var name in n.Bindings.Keys) Declare(name);
                    ValidateParallel(n);
                    foreach (var name in n.ParallelOperations.Keys)
                    {
                        if (n.AwaitBranch.Length > 0 && !Names.Equals(n.AwaitBranch, name)) continue;
                        if (schema.TryGetValue(name, out var type) && type != typeof(object) && type != typeof(Dictionary<string, object?>))
                            throw Invalid($"نتيجة الفرع «{name}» تتطلب متغير قاموس أو كائن.");
                        schema[name] = typeof(Dictionary<string, object?>);
                    }
                }
                if (nodes.Values.Count(n => n.Kind == K.Start) != 1) throw Invalid("تحتاج العملية إلى عقدة بداية واحدة فقط.");
                if (nodes.Values.Any(n => Writes(n.Kind)) && Blank(op.IdempotencyKey)) throw Invalid("حدّد تعبير مفتاح منع التكرار للعملية التي تكتب بيانات.");
                var plan = new Plan(op, nodes, nodes.Values.Single(n => n.Kind == K.Start), new());
                plans.Add(op.OperationId, plan);
                schema.TryAdd("Error", typeof(string));
                void Check(string expr, string group = "", bool item = false)
                {
                    if (Blank(expr)) throw Invalid("أدخل تعبيراً صالحاً.");
                    var local = new Dictionary<string, Type>(schema, Names);
                    foreach (var v in op.Variables.Where(v => v.Scope == S.Group && v.Group != group)) local.Remove(v.Name);
                    if (item) { local["Item"] = typeof(object); local["Index"] = typeof(long); }
                    HudHudExpressionLanguage.Check(expr, local);
                }
                foreach (var v in op.Variables.Where(v => !Blank(v.Default))) Check(v.Default, v.Scope == S.Group ? v.Group : "");
                if (!Blank(op.IdempotencyKey)) Check(op.IdempotencyKey);
                foreach (var n in op.Nodes)
                {
                    try
                    {
                        ValidateNode(n);
                        bool item = n.Kind is K.Map or K.Sort or K.Group or K.Filter;
                        if (!Blank(n.Expression)) Check(n.Expression, n.Group, item);
                        if (item || n.Kind == K.Merge) Check(ReferenceExpression(n.Reference), n.Group);
                        foreach (var expr in n.Bindings.Values) Check(expr, n.Group, item);
                        if (n.ParallelOperations.Count > 0)
                        {
                            var branches = plan.Parallel[n.Id] = new(Names);
                            var available = schema.Keys.ToHashSet(Names);
                            foreach (var v in op.Variables.Where(v => v.Scope == S.Group && v.Group != n.Group)) available.Remove(v.Name);
                            foreach (var (key, id) in n.ParallelOperations)
                            {
                                var sourceChild = Published(id);
                                if (!IsProjectionCandidate(sourceChild)) throw Invalid($"الفرع «{key}» يتطلب عملية حسابية منشورة دون آثار جانبية.");
                                // Build all branches, even those not awaited, so authorization runs on every plan.
                                var child = Build(sourceChild);
                                if (pure.Add(id) && !IsParallelCandidate(child.Definition)) throw Invalid($"لا يسمح بجلب بيانات إضافية في الفرع «{key}».");
                                foreach (var v in child.Definition.Variables.Where(Input))
                                    if (!v.Nullable && Blank(v.Default) && !available.Contains(v.Name))
                                        throw Invalid($"أضف المدخل «{v.Name}» المطلوب للفرع «{key}» إلى العملية الأم.");
                                branches.Add(key, child);
                            }
                        }
                        if (n.Kind == K.Call)
                        {
                            if (path.Contains(n.Reference)) throw Invalid("لا يُسمح بالاستدعاء الدائري.");
                            var child = Build(Published(n.Reference));
                            plan.Calls[n.Id] = child;
                            var args = child.Definition.Variables.Where(Input).ToDictionary(v => v.Name, Names);
                            if (n.Bindings.Keys.Any(k => !args.ContainsKey(k)) || args.Values.Any(v => v.Scope == S.Input && !v.Nullable && Blank(v.Default) && !n.Bindings.Keys.Contains(v.Name, Names)))
                                throw Invalid("طابق أسماء المدخلات المطلوبة مع معاملات العملية الفرعية.");
                        }
                    }
                    catch (HudHudException ex) { throw Invalid($"العقدة «{n}»: {ex.UserMessage}"); }
                }
                CheckFlow(plan);
                return plan;
            }
            catch (HudHudException ex) { throw Invalid($"العملية «{source.Name}»: {ex.UserMessage}"); }
            finally { path.Remove(source.OperationId); }
        }
        try { Build(root); return plans; }
        catch (Exception ex) when (ex is ArgumentException or NullReferenceException or global::System.Text.Json.JsonException)
        { throw Invalid("تعريف عملية غير صالح؛ تحقق من القيم الفارغة والمعرّفات والروابط."); }
    }

    private static string ReferenceExpression(string reference) => reference.StartsWith('[') ? reference : $"[{reference}]";

    private static void ValidateParallel(OperationNode n)
    {
        if (n.ParallelOperations.Count == 0)
        {
            if (n.AwaitBranch.Length != 0) throw Invalid("اختر فرعاً من العمليات المتوازية.");
            return;
        }
        if (n.Kind != K.Parallel || n.Bindings.Count > 0) throw Invalid("استخدم إما تعبيرات أو عمليات في عقدة التوازي.");
        if (n.ParallelOperations.Count > 32 || n.ParallelOperations.Any(p => !ValidName(p.Key) || Blank(p.Value)) ||
            n.ParallelOperations.Keys.Distinct(Names).Count() != n.ParallelOperations.Count)
            throw Invalid("حدّد حتى 32 فرعاً بأسماء متغيرات صالحة وغير مكررة وعمليات منشورة.");
        if (n.AwaitBranch.Length > 0 && !n.ParallelOperations.Keys.Contains(n.AwaitBranch, Names))
            throw Invalid("الفرع المنتظر غير موجود.");
    }

    private void ValidateNode(OperationNode n)
    {
        var k = n.Kind;
        if (n.TimeoutMs is < 0 or > 600_000 || n.Retries is < 0 or > 3) throw Invalid("راجع المهلة وعدد المحاولات (0–3).");
        if ((n.Retries > 0 || n.Optional || !Blank(n.OnError)) && (Writes(k) || Loop(k) || Terminal(k) || k is K.Begin or K.Commit or K.Rollback or K.Call or K.Break or K.Continue or K.ExportExcel or K.CreateWord or K.CreatePresentation))
            throw Invalid("لا يمكن تخطي أو تكرار عقدة تحكم أو كتابة أو إنشاء ملف أو استدعاء؛ عالج الأخطاء قبلها.");
        if ((Loop(k) || k is K.Set or K.If or K.Switch or K.Validate or K.Wait or K.Update or K.Delete or K.Filter or K.Sort or K.Group or K.Merge || k == K.Map && n.Bindings.Count == 0) && Blank(n.Expression))
            throw Invalid("التعبير مطلوب.");
        if (k is K.Set or K.Call or K.Read or K.Query or K.Filter or K.Sort or K.Group or K.Merge or K.Map && Blank(n.Target))
            throw Invalid("حدد متغير النتيجة.");
        if (k is K.ExportExcel or K.CreateWord or K.CreatePresentation && Blank(n.Target))
            throw Invalid("حدد متغير نتيجة عقدة المكتب (مسار الملف المنشأ).");
        if (k == K.ExportExcel) _ = sys.Records.Table(n.Reference);
        if (k == K.CreateWord && !n.Bindings.Keys.Any(key => string.Equals(key, "Body", StringComparison.OrdinalIgnoreCase)))
            throw Invalid("عقدة Word تحتاج رابط «Body» (نص القالب) ضمن روابط القيم.");
        if (k == K.CreatePresentation && n.Bindings.Count == 0)
            throw Invalid("عقدة PowerPoint تحتاج رابطاً واحداً على الأقل: عنوان الشريحة ← نص النقاط.");
        if (k is K.Create or K.Update or K.Parallel && n.Bindings.Count == 0 && n.ParallelOperations.Count == 0) throw Invalid("أضف روابط القيم أو فروع العمليات المتوازية.");
        if (k == K.Switch && n.Cases.Count == 0) throw Invalid("أضف حالة واحدة على الأقل.");
        if (n.Bindings.Count > 0 && k is not (K.Map or K.Create or K.Update or K.Rules or K.Call or K.Parallel or K.CreateWord or K.CreatePresentation))
            throw Invalid("هذه العقدة لا تقبل روابط قيم. استخدم عقدة تحويل أو تعيين.");
        if (k == K.Parallel && n.Bindings.Count > 32) throw Invalid("الحد الأقصى 32 تعبيراً متوازياً.");
        if (k is K.Filter or K.Sort or K.Group or K.Merge or K.Map && Blank(n.Reference)) throw Invalid("اختر قائمة المصدر.");
        if (k == K.Query && sys.Context.Design.Queries.Any(q => q.Id == n.Reference)) return;
        if (k is K.Query or K.Read or K.Rules or K.Create or K.Update or K.Delete)
        {
            var table = sys.Records.Table(n.Reference);
            if (k is K.Create or K.Update or K.Rules)
                foreach (var key in n.Bindings.Keys)
                {
                    var f = table.Field(key) ?? throw Invalid($"الحقل «{key}» غير موجود.");
                    if (k != K.Rules && (!FieldTypeInfo.HasColumn(f.Type) || f.Type is FieldType.AutoNumber or FieldType.Calculated || k == K.Update && f.ReadOnly))
                        throw Invalid($"الحقل «{key}» غير قابل للكتابة.");
                }
        }
    }

    private sealed record LoopPath(string Id, LoopPath? Parent, int Depth);

    // Check every control-flow path, including exception branches and implicit break/continue edges.
    private static void CheckFlow(Plan plan)
    {
        var seen = new Dictionary<string, (int Depth, LoopPath? Path)>();
        var todo = new Queue<(OperationNode Node, int Depth, LoopPath? Path)>();
        todo.Enqueue((plan.Start, 0, null));
        bool exit = false;
        while (todo.TryDequeue(out var state))
        {
            var (n, depth, path) = state;
            if (Loop(n.Kind) && path?.Id == n.Id) path = path.Parent;
            if (Terminal(n.Kind)) path = null;
            if (!seen.TryAdd(n.Id, (depth, path)))
            {
                if (seen[n.Id] != (depth, path)) throw Invalid($"مسارات حلقات أو معاملات متعارضة في «{n}».");
                continue;
            }
            void Edge(string id, LoopPath? loops)
            {
                if (Blank(id) || !plan.Nodes.TryGetValue(id, out var dest) || dest.Kind == K.Start) throw Invalid($"أكمل وصلة صحيحة من «{n}».");
                todo.Enqueue((dest, depth, loops));
            }
            if (Terminal(n.Kind))
            {
                if (depth != 0 && n.Kind != K.Stop) throw Invalid($"أغلق المعاملة قبل «{n}».");
                exit = true; continue;
            }
            if (n.Kind == K.Begin) depth++;
            if (n.Kind is K.Commit or K.Rollback) depth--;
            if (depth is < 0 or > 16) throw Invalid($"حدود المعاملة غير صحيحة عند «{n}».");
            if (!Blank(n.OnError)) Edge(n.OnError, path);
            if (Loop(n.Kind))
            {
                if (path?.Depth >= 16) throw Invalid("تجاوز تداخل الحلقات الحد المسموح.");
                Edge(n.Next, new LoopPath(n.Id, path, (path?.Depth ?? 0) + 1)); Edge(n.Alternate, path);
            }
            else if (n.Kind is K.Break or K.Continue)
            {
                if (path is null) throw Invalid($"ضع «{n}» داخل حلقة.");
                if (n.Kind == K.Break) Edge(plan.Nodes[path.Id].Alternate, path.Parent); else Edge(path.Id, path);
            }
            else if (n.Kind == K.Switch)
            {
                if (n.Optional && Blank(n.OnError)) Edge(n.Next, path);
                foreach (var target in n.Cases.Values) Edge(target, path);
                Edge(n.Alternate, path);
            }
            else
            {
                Edge(n.Next, path);
                if (n.Kind == K.If) Edge(n.Alternate, path);
            }
        }
        if (!exit) throw Invalid("لا يوجد مسار خروج. أضف نهاية أو إرجاعاً.");
        if (plan.Nodes.Values.FirstOrDefault(n => n.Kind != K.Comment && !seen.ContainsKey(n.Id)) is { } unused)
            throw Invalid($"العقدة «{unused}» غير متصلة بمسار التنفيذ.");
    }
}
