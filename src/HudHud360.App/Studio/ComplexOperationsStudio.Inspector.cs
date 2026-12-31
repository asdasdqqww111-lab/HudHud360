using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;

namespace HudHud360.App.Studio;

public sealed partial class ComplexOperationsStudio
{
    private void Inspect()
    {
        _inspector.Children.Clear();
        if (Current is not { } op)
        {
            _inspector.Children.Add(Ui.Text("حدد عملية من المكتبة، أو أنشئ مسودة ثم اسحب عقدة وأضف المتغيرات واربط المسارات.", wrap: true)); return;
        }
        if (!Editable) _inspector.Children.Add(Ui.Text("للتعديل حوّل العملية إلى مسودة أو احفظ نسخة باسم جديد.", 12, muted: true, wrap: true));
        _inspector.Children.Add(Kit.Tools(Ui.Btn("العملية", () => SelectNodes([])), Ui.Btn("المتغيرات", Variables), Ui.Btn("الدوال", Functions)));
        var body = new StackPanel { IsEnabled = Editable };
        _inspector.Children.Add(body);
        if (Single is { } node) NodeFields(body, op, node);
        else if (_selected.Count > 1)
        {
            body.Children.Add(Ui.Text($"{_selected.Count} عقدة محددة", 15, true));
            body.Children.Add(Kit.Tools(Ui.Btn("تجميع", () => Group(true)), Ui.Btn("فك", () => Group(false)), Ui.Btn("نقاط التوقف", Breakpoints)));
            foreach (var n in op.Nodes.Where(n => _selected.Contains(n.Id))) body.Children.Add(Ui.Btn(n.ToString(), () => SelectNodes([n.Id])));
        }
        else OperationFields(body, op);
    }

    // Kit owns the undo snapshot; touch version metadata inside the same mutation.
    private Action<T> Setter<T>(ComplexOperation owner, Action<T> set) => value =>
    {
        if (!ReferenceEquals(Current, owner) || owner.Status != OperationStatus.Draft) return;
        set(value); Touch(owner);
    };

    private void OperationFields(StackPanel box, ComplexOperation op)
    {
        var rows = box.Children;
        void Text(string label, Func<string> get, Action<string> set, bool multi = false, bool ltr = false) => rows.Add(Kit.Row(label,
            Kit.Text(_w, label, get, Setter<string?>(op, v => set(v ?? "")), multi, ltr, Refresh)));
        rows.Add(Ui.Text("تعريف العملية", 15, true));
        Text("الاسم العربي", () => op.Name, v => op.Name = v);
        Text("الاسم الإنجليزي", () => op.EnglishName, v => op.EnglishName = v, ltr: true);
        Text("الوصف", () => op.Description, v => op.Description = v, multi: true);
        Text("الفئة / مجموعة العمليات", () => op.Category, v => op.Category = v);
        rows.Add(Kit.Check(_w, "مشتركة داخل النظام", () => op.Shared, Setter<bool>(op, v => op.Shared = v), Refresh));
        rows.Add(Ui.Text("المدخلات والمخرجات", 15, true));
        foreach (var v in op.Variables.Where(v => v.Scope is S.Input or S.Output or S.Field))
            rows.Add(Ui.Text($"{Scope(v.Scope)} • {v.Name} : {v.Type}{(v.Nullable ? "?" : "")}", 12, wrap: true));
        rows.Add(Ui.Btn("إدارة المتغيرات", Variables));
        rows.Add(Ui.Text("حدود التنفيذ", 15, true));
        Number(box, op, "أقصى خطوات (1–100000)", () => op.MaxSteps, v => op.MaxSteps = v, 1, 100000);
        Number(box, op, "أقصى صفوف (1–10000)", () => op.MaxRows, v => op.MaxRows = v, 1, 10000);
        Number(box, op, "المهلة بالمللي ثانية (1–600000)", () => op.TimeoutMs, v => op.TimeoutMs = v, 1, 600000);
        Expression(box, op, "مفتاح منع التكرار • مطلوب للكتابة", () => op.IdempotencyKey, v => op.IdempotencyKey = v);
        Text("الأدوار المسموحة • افصل بـ | أو اتركه فارغاً", () => op.AllowedRoles, v => op.AllowedRoles = v);
        rows.Add(Ui.Btn("اختيار دور إضافي", () =>
        {
            var role = Ui.Choose("صلاحيات العملية", "يظل التحقق من صلاحيات المستخدم والبيانات إلزامياً", _w.S.Sys.Users.Roles().Where(r => !r.Disabled), r => r.Name);
            if (role != null) Edit("صلاحيات العملية", o => o.AllowedRoles = string.Join('|', o.AllowedRoles.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(role.Name).Distinct(StringComparer.OrdinalIgnoreCase)));
        }));
        rows.Add(Ui.Text($"{op.OperationId}\nأنشأها {op.CreatedBy} • {op.CreatedAt.ToLocalTime():g}\nالتعديل {op.UpdatedAt.ToLocalTime():g}\nالتدقيق تلقائي للحفظ والاختبار والتنفيذ دون تسجيل قيم التصحيح.", 12, muted: true, wrap: true));
    }

    private void Number(StackPanel box, ComplexOperation op, string title, Func<int> get, Action<int> set, int min, int max) =>
        box.Children.Add(Kit.Row(title, Kit.Number(_w, title, () => get(), Setter<double?>(op, v => set((int)Math.Clamp(v ?? get(), min, max))), Refresh)));

    private void Expression(StackPanel box, ComplexOperation op, string title, Func<string> get, Action<string> set)
    {
        var tb = Kit.Text(_w, title, get, Setter<string?>(op, v => set(v ?? "")), multiline: true, ltr: true, after: Refresh);
        box.Children.Add(Kit.Row(title, tb));
        box.Children.Add(Ui.Btn("ƒx  بناء المعادلة والتحقق", () =>
        {
            if (Formula(get(), title) is { } value && value != get()) Edit(title, _ => set(value));
        }));
        box.Children.Add(Ui.Btn("منشئ مرئي للمعادلة", () =>
        {
            if (VisualFormulaBuilder(get(), title) is { } value && value != get()) Edit(title, _ => set(value));
        }, tooltip: "ابنِ المعادلة من حقل وعملية وقيمة مع معاينة فورية — دون كتابة صيغة تقنية"));
    }

    private static IEnumerable<string> Names(ComplexOperation op) => op.Variables.Select(v => v.Name)
        .Concat(op.Nodes.Select(n => n.Target)).Concat(op.Nodes.Where(n => n.Kind == K.Parallel).SelectMany(n =>
            n.Bindings.Keys.Concat(n.ParallelOperations.Keys.Where(key => n.AwaitBranch.Length == 0 || key.Equals(n.AwaitBranch, StringComparison.OrdinalIgnoreCase)))))
        .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase);

    private void NodeFields(StackPanel box, ComplexOperation op, OperationNode n)
    {
        var rows = box.Children;
        var k = n.Kind;
        void Text(string title, Func<string> get, Action<string> set, bool multi = false) => rows.Add(Kit.Row(title,
            Kit.Text(_w, title, get, Setter<string?>(op, s => set(s ?? "")), multi, after: Refresh)));
        void Pick(string title, IEnumerable<(string, string)> items, Func<string> get, Action<string> set)
        {
            var choices = items.Prepend(("", "— بدون —")).ToList();
            if (!choices.Any(x => x.Item1 == get())) choices.Add((get(), "⚠ " + get()));
            rows.Add(Kit.Row(title, Kit.Combo(_w, title, choices, get, Setter(op, set), () => { Refresh(); Inspect(); })));
        }
        rows.Add(Ui.Text($"{Label(k)} • {k}", 16, true, wrap: true));
        Text("اسم العقدة", () => n.Name, v => n.Name = v);
        Text("المجموعة (الأصل/الفرع)", () => n.Group, v => n.Group = v);
        rows.Add(Kit.Check(_w, "● نقطة توقف", () => n.Breakpoint, Setter<bool>(op, v => n.Breakpoint = v), Refresh));
        if (k is K.Read or K.Query or K.Rules or K.Create or K.Update or K.Delete or K.ExportExcel)
        {
            var choices = _w.Design.Tables.Select(t => (t.Id, "جدول • " + t.DisplayName));
            if (k == K.Query) choices = choices.Concat(_w.Design.Queries.Select(q => (q.Id, "استعلام • " + q.Name)));
            Pick(k == K.Query ? "الجدول أو الاستعلام" : k == K.ExportExcel ? "جدول التصدير إلى Excel" : "جدول النظام", choices, () => n.Reference, v => n.Reference = v);
            if (k == K.ExportExcel) rows.Add(Ui.Text("يُنشأ ملف .xlsx في مجلد Exports للنظام، ويُحفظ مساره الكامل في متغير النتيجة. في المعاينة لا يُكتب ملف.", 12, muted: true, wrap: true));
            if (k == K.Query) rows.Add(Ui.Btn("تصميم العلاقات والربط والتجميع", () => _w.Show<QueriesDesigner>()));
            if (k == K.Rules)
            {
                foreach (var r in _w.Design.Rules.Where(r => r.TableId == n.Reference && r.Enabled && r.Triggers.Contains(RuleTrigger.BeforeSave)).OrderBy(r => r.Priority))
                    rows.Add(Ui.Text($"{r.Priority} • {r.Name}", 12, wrap: true));
                rows.Add(Ui.Btn("إدارة قواعد ما قبل الحفظ", () => _w.Show<RulesDesigner>()));
            }
        }
        else if (k == K.Call)
            Pick("العملية الفرعية المنشورة", _w.Design.ComplexOperations.Where(c => c.OperationId != op.OperationId && c.Status == OperationStatus.Published)
                .Select(c => (c.OperationId, $"{c.Name} • v{c.Version}")), () => n.Reference, v => n.Reference = v);
        else if (k is K.Filter or K.Sort or K.Map or K.Merge or K.Group)
        {
            Pick(k == K.Merge ? "القائمة الثانية" : "القائمة المصدر", Names(op).Select(x => (x, x)), () => n.Reference, v => n.Reference = v);
            Text("اسم المصدر أو مسار متداخل", () => n.Reference, v => n.Reference = v);
        }
        if (k is K.Set or K.Return or K.Call or K.Query or K.Read or K.Rules or K.Create or K.Update or K.Delete or K.Map or K.Filter or K.Sort or K.Group or K.Merge or K.ExportExcel or K.CreateWord or K.CreatePresentation || IsLoop(k))
        {
            Text(IsLoop(k) ? "متغير العنصر / العدّاد" : "متغير النتيجة", () => n.Target, v => n.Target = v);
            Pick("اختيار متغير", op.Variables.Select(v => (v.Name, $"{v.Name} : {v.Type}")), () => n.Target, v => n.Target = v);
        }
        var expression = k switch
        {
            K.If or K.Validate or K.While or K.DoWhile => "شرط منطقي", K.Switch => "قيمة التفرع", K.Repeat => "عدد التكرارات", K.ForEach => "قائمة العناصر",
            K.Wait => "الانتظار بالمللي ثانية", K.Update or K.Delete => "معرّف السجل", K.Read => "معرّف السجل • فارغ لقراءة القائمة",
            K.Rules => "قاموس السجل (اختياري)", K.Filter => "شرط التصفية على [Item]", K.Group or K.Sort => "المفتاح على [Item]",
            K.Merge => "القائمة الأولى", K.Map => "تحويل [Item] عند عدم وجود روابط", K.Set or K.Return => "تعبير القيمة", _ => null
        };
        if (expression != null) Expression(box, op, expression, () => n.Expression, v => n.Expression = v);
        if (k == K.Parallel && n.Bindings.Count == 0) ParallelFields(box, op, n);
        if (k is K.Call or K.Map or K.Rules or K.Create or K.Update or K.CreateWord or K.CreatePresentation || k == K.Parallel && n.ParallelOperations.Count == 0)
        {
            rows.Add(Ui.Text(k == K.Parallel ? "تعبيرات متوازية" : "روابط القيم", 14, true));
            foreach (var (key, _) in n.Bindings)
            {
                Expression(box, op, key, () => n.Bindings[key], v => n.Bindings[key] = v);
                rows.Add(Ui.Btn("إزالة الربط", () => Edit("إزالة الربط", _ => n.Bindings.Remove(key))));
            }
            rows.Add(Ui.Btn(k == K.Parallel ? "＋ فرع تعبير" : "＋ ربط قيمة", () => AddBinding(op, n)));
        }
        rows.Add(Ui.Text("مسارات التنفيذ", 14, true));
        void Route(string title, Func<string> get, Action<string> set) => Pick(title,
            op.Nodes.Where(d => d.Kind != K.Start).Select(d => (d.Id, $"{d} • {Label(d.Kind)} • {d.Id[..Math.Min(d.Id.Length, 5)]}")), get, set);
        if (HasNext(k) || k == K.Switch && n.Optional) Route(NextLabel(k), () => n.Next, v => n.Next = v);
        if (IsLoop(k) || k is K.If or K.Switch) Route(OtherLabel(k), () => n.Alternate, v => n.Alternate = v);
        if (k == K.Switch)
        {
            foreach (var (key, _) in n.Cases)
            {
                Route("الحالة: " + key, () => n.Cases[key], v => n.Cases[key] = v);
                rows.Add(Kit.Tools(Ui.Btn("ربط بالرسم", () => { _canvas.Focus(); BeginLink(n.Id, "case", key); }),
                    Ui.Btn("حذف الحالة", () => Edit("حذف حالة", _ => n.Cases.Remove(key)))));
            }
            rows.Add(Ui.Btn("＋ حالة", () =>
            {
                var key = Kit.Ask("حالة", "قيمة المطابقة النصية");
                if (key != null && !n.Cases.ContainsKey(key)) Edit("إضافة حالة", _ => n.Cases.Add(key, ""));
            }));
        }
        if (Recoverable(k))
        {
            Route("عند الخطأ", () => n.OnError, v => n.OnError = v);
            rows.Add(Kit.Check(_w, "تخطي الخطأ القابل للمعالجة", () => n.Optional, Setter<bool>(op, v => n.Optional = v), () => { Refresh(); Inspect(); }));
            Number(box, op, "إعادة المحاولة (0–3)", () => n.Retries, v => n.Retries = v, 0, 3);
        }
        Number(box, op, "مهلة الخطوة بالمللي ثانية • 0 للتوريث", () => n.TimeoutMs, v => n.TimeoutMs = v, 0, 600000);
        Text("تعليق", () => n.Comment, v => n.Comment = v, true);
    }

    private void ParallelFields(StackPanel box, ComplexOperation op, OperationNode n)
    {
        var rows = box.Children;
        var branches = n.ParallelOperations;
        rows.Add(Ui.Text("عمليات حسابية متوازية", 14, true));
        rows.Add(Ui.Text("اختر عمليات منشورة بلا آثار جانبية. تُمرَّر المدخلات من متغيرات الأم بالاسم نفسه. لكل فرع قاموس نتائج مثل ‎[Tax.Result]‎.", 12, muted: true, wrap: true));
        if (branches.Count > 0)
        {
            var choices = branches.Keys.Select(key => (key, $"انتظار «{key}» فقط")).Prepend(("", "انتظار جميع الفروع"));
            var join = Kit.Combo(_w, "انتظار الفروع", choices,
                () => branches.Keys.FirstOrDefault(key => key.Equals(n.AwaitBranch, StringComparison.OrdinalIgnoreCase)) ?? n.AwaitBranch,
                Setter<string>(op, key => n.AwaitBranch = key), () => { Refresh(); Inspect(); });
            join.FlowDirection = FlowDirection.RightToLeft;
            rows.Add(Kit.Row("سياسة الانتظار", join));
            if (n.AwaitBranch.Length > 0) rows.Add(Ui.Text("تُحفظ نتيجة الفرع المحدد فقط ويُطلب إلغاء بقية الفروع عند انتهائه.", 12, muted: true, wrap: true));
        }
        foreach (var (key, id) in branches)
        {
            var child = _w.Design.ComplexOperations.FirstOrDefault(c => c.OperationId == id);
            rows.Add(Ui.Text($"الفرع «{key}»", 13, true, wrap: true));
            if (child == null || !ComplexOperationsEngine.IsParallelCandidate(child))
                rows.Add(Ui.Text("⚠ عملية غير متاحة: " + (child?.Name ?? id), 12, wrap: true));
            else
            {
                rows.Add(Ui.Text($"{child.Name} • v{child.Version}", 13, wrap: true));
                var inputs = child.Variables.Where(v => v.Scope is S.Input or S.Field).Select(v => $"{v.Name} : {v.Type}").ToList();
                if (inputs.Count > 0) rows.Add(Ui.Text("المدخلات: " + string.Join("، ", inputs), 12, muted: true, wrap: true));
            }
            rows.Add(Ui.Btn("إزالة الفرع", () => Edit("إزالة الفرع", _ =>
            {
                branches.Remove(key);
                if (key.Equals(n.AwaitBranch, StringComparison.OrdinalIgnoreCase)) n.AwaitBranch = "";
            })));
        }
        if (branches.Count >= 32) return;
        rows.Add(Ui.Btn("＋ فرع عملية منشورة", () =>
        {
            var candidates = _w.Design.ComplexOperations.Where(c => c.OperationId != op.OperationId && ComplexOperationsEngine.IsParallelCandidate(c)).ToList();
            if (candidates.Count == 0) { Ui.Info("انشر أولاً عملية حسابية دون قراءة أو كتابة أو انتظار أو استدعاء أو إعادة محاولة."); return; }
            var child = Ui.Choose("عملية متوازية", "العملية الحسابية المنشورة", candidates, c => $"{c.Name} • v{c.Version}");
            if (child == null) return;
            var name = Kit.Ask("فرع متوازٍ", "اسم متغير قاموس النتائج")?.Trim();
            if (string.IsNullOrEmpty(name) || !ReferenceEquals(Current, op)) return;
            if (name.Length > 128 || name.IndexOfAny(['.', '[', ']']) >= 0 || branches.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
            { Ui.Info("اسم متغير الفرع غير صالح أو مكرر."); return; }
            Edit("إضافة فرع متوازٍ", _ => branches.Add(name, child.OperationId));
        }));
    }

    private IEnumerable<FieldDef> Fields(TableDef table) => table.OrderedFields.Where(f => f.Type is not (FieldType.Secret or FieldType.Signature)
        && _w.S.User.FieldAccessFor(table.Id, f.Id) != FieldAccess.Hidden);

    private void AddBinding(ComplexOperation op, OperationNode n)
    {
        string? key;
        if (n.Kind == K.Call)
        {
            var child = _w.Design.ComplexOperations.FirstOrDefault(x => x.OperationId == n.Reference);
            if (child == null) { Ui.Info("اختر العملية الفرعية."); return; }
            key = Ui.Choose("معامل الاستدعاء", "المعامل", child.Variables.Where(v => v.Scope is S.Input or S.Field), v => $"{v.Name} : {v.Type}")?.Name;
        }
        else if (n.Kind is K.Map or K.Parallel) key = Kit.Ask("قيمة مشتقة", n.Kind == K.Map ? "اسم الحقل" : "اسم متغير النتيجة")?.Trim();
        else
        {
            var table = _w.Design.Table(n.Reference);
            if (table == null) { Ui.Info("حدد الجدول أولاً."); return; }
            key = Ui.Choose("ربط الحقل", "حقل الجدول", Fields(table).Where(f => n.Kind == K.Rules ||
                FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.AutoNumber or FieldType.Calculated) && !(n.Kind == K.Update && f.ReadOnly) &&
                _w.S.User.FieldAccessFor(table.Id, f.Id) == FieldAccess.Edit), f => $"{f.DisplayName} • {f.Name} • {f.Type}")?.Name;
        }
        if (string.IsNullOrWhiteSpace(key)) return;
        if (n.Bindings.Keys.Contains(key, StringComparer.OrdinalIgnoreCase)) { Ui.Info("الربط موجود؛ عدّل التعبير مباشرة."); return; }
        if (Formula("", "قيمة " + key) is { Length: > 0 } value && ReferenceEquals(op, Current)) Edit("ربط قيمة", _ => n.Bindings.Add(key, value));
    }

    private static string Scope(S s) => s switch
    {
        S.Input => "مدخل", S.Output => "مخرج", S.Local => "محلي", S.Group => "مجموعة", S.Temporary => "مؤقت", S.Shared => "مشترك", S.Field => "حقل", _ => s.ToString()
    };

    private void Variables()
    {
        if (Current is not { } op) { Ui.Info("اختر عملية أولاً."); return; }
        var dialog = new HhWindow("مكتبة المتغيرات والمعاملات • " + op.Name, 680, 520, true);
        var list = new ListBox();
        void Fill(int index)
        {
            list.Items.Clear();
            foreach (var v in op.Variables)
                list.Items.Add(Kit.Item($"{Scope(v.Scope)} • {v.Name} : {v.Type}{(v.Nullable ? "?" : "")}  {v.Group}\n{v.Default}", v));
            if (list.Items.Count > 0) list.SelectedIndex = Math.Clamp(index, 0, list.Items.Count - 1);
        }
        OperationVariable? Picked() => (list.SelectedItem as ListBoxItem)?.Tag as OperationVariable;
        void Modify(OperationVariable? old)
        {
            var v = old == null ? new OperationVariable() : Json.DeepClone(old);
            var dlg = new FormDialog("متغير العملية", 500);
            var name = dlg.Add("الاسم", new TextBox { Text = v.Name });
            var type = dlg.Add("النوع", new ComboBox { ItemsSource = Enum.GetValues<OperationType>(), SelectedItem = v.Type });
            var scope = dlg.Add("النطاق", new ComboBox { DisplayMemberPath = "Item2", ItemsSource = Enum.GetValues<S>().Select(s => Tuple.Create(s, Scope(s))).ToList(), SelectedIndex = (int)v.Scope });
            dlg.AddElement(Ui.Btn("ربط باسم حقل من جدول عند قراءة سجل", () =>
            {
                var table = Ui.Choose("ربط بحقل", "الجدول", _w.Design.Tables, t => t.DisplayName);
                if (table != null && Ui.Choose("ربط بحقل", "الحقل", Fields(table), f => $"{f.DisplayName} • {f.Type}") is { } field)
                { name.Text = field.Name; scope.SelectedIndex = (int)S.Field; }
            }));
            var nullable = new CheckBox { Content = "يسمح بقيمة فارغة (null)", IsChecked = v.Nullable }; dlg.AddElement(nullable);
            var group = dlg.Add("اسم المجموعة لنطاق المجموعة", new TextBox { Text = v.Group });
            var choices = dlg.Add("خيارات Enum • افصل بـ |", new TextBox { Text = v.Choices });
            var initial = dlg.Add("التعبير الافتراضي • النصوص بين علامتي اقتباس", new TextBox { Text = v.Default, FlowDirection = FlowDirection.LeftToRight });
            dlg.AddElement(Ui.Btn("ƒx  بناء القيمة الافتراضية", () => { if (Formula(initial.Text, "القيمة الافتراضية") is { } expr) initial.Text = expr; }));
            dlg.Validate = () =>
            {
                v.Name = name.Text.Trim(); v.Type = (OperationType)type.SelectedItem; v.Scope = ((Tuple<S,string>)scope.SelectedItem).Item1;
                v.Nullable = nullable.IsChecked == true; v.Default = initial.Text; v.Group = group.Text.Trim(); v.Choices = choices.Text;
                if (v.Name.Length is 0 or > 128 || v.Name.IndexOfAny(['.', '[', ']']) >= 0 || op.Variables.Any(x => x != old && x.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))) return "الاسم مفقود أو مكرر أو غير صالح.";
                if (v.Scope == S.Group && v.Group == "") return "حدد المجموعة.";
                if (v.Type == OperationType.Enum && string.IsNullOrWhiteSpace(v.Choices)) return "حدد الخيارات.";
                return FormulaError(v.Default);
            };
            if (dlg.ShowDialog() != true || !ReferenceEquals(Current, op)) return;
            var index = old == null ? op.Variables.Count : op.Variables.IndexOf(old);
            Edit("تعريف متغير", o => { if (old == null) o.Variables.Add(v); else o.Variables[index] = v; });
            Fill(index);
        }
        void Move(int direction)
        {
            if (Picked() is not { } v) return;
            int index = list.SelectedIndex + direction;
            if (index < 0 || index >= op.Variables.Count) return;
            Edit("ترتيب المتغيرات", o => Kit.Move(o.Variables, v, direction)); Fill(index);
        }
        var tools = Kit.Tools(Ui.Btn("＋ متغير", () => Modify(null)), Ui.Btn("تعديل", () => { if (Picked() is { } v) Modify(v); }),
            Ui.Btn("↑", () => Move(-1), tooltip: "للأعلى"), Ui.Btn("↓", () => Move(1), tooltip: "للأسفل"), Ui.Btn("حذف", () =>
            {
                if (Picked() is not { } v || !Ui.Confirm($"حذف «{v.Name}»؟ راجع المراجع في التعبيرات.", danger: true, yes: "حذف")) return;
                Edit("حذف متغير", o => o.Variables.Remove(v)); Fill(list.SelectedIndex);
            }));
        tools.IsEnabled = Editable;
        var top = Ui.Col(tools, Ui.Text("تُهيّأ القيم الافتراضية بالترتيب. بعد تغيير الأسماء راجع مراجعها في المعادلات.", 12, muted: true, wrap: true), Kit.FindIn(list, "المتغيرات"));
        DockPanel.SetDock(top, Dock.Top); dialog.Content = new DockPanel { Margin = new Thickness(12), Children = { top, list } };
        Fill(0); dialog.ShowDialog();
    }
}
