using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Workflow;

namespace HudHud360.App.Studio;

/// <summary>Helpers shared by logic designers: readable conditions, sample-record editor, test-before-enable gate.</summary>
public static class LogicKit
{
    public static string Describe(ConditionNode? n, TableDef? t)
    {
        if (n is null || n.IsEmptyGroup) return "دائماً";
        var text = n.Kind switch
        {
            ConditionKind.Expression => $"«{n.Expression}»",
            ConditionKind.Comparison => $"{t?.Field(n.Field ?? "")?.DisplayName ?? n.Field} {ConditionNode.ArabicOps.GetValueOrDefault(n.Operator, n.Operator.ToString())}" +
                (n.Operator is CompareOp.IsEmpty or CompareOp.IsNotEmpty ? "" : " " + n.RightKind switch
                {
                    OperandKind.Field => $"[{t?.Field(n.Value ?? "")?.DisplayName ?? n.Value}]", OperandKind.CurrentUser => "المستخدم الحالي", OperandKind.Today => "اليوم", OperandKind.Now => "الآن",
                    OperandKind.Expression => $"«{n.Value}»", _ => $"«{n.Value}»" + (n.Operator == CompareOp.Between ? $" و «{n.Value2}»" : "")
                }),
            _ => "(" + string.Join(n.Logic == LogicOp.And ? " و " : " أو ", n.Children.Select(c => Describe(c, t))) + ")"
        };
        return n.Negate ? "ليس " + text : text;
    }

    /// <summary>Editable sample record (field name → text) used to test rules/workflows without touching data.</summary>
    public static (FrameworkElement View, Func<Dictionary<string, object?>> Read) SampleEditor(TableDef t, Dictionary<string, string> state)
    {
        var sp = new StackPanel();
        var boxes = new List<(FieldDef F, TextBox Box)>();
        foreach (var f in t.OrderedFields.Where(f => FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Image or FieldType.File or FieldType.Signature)))
        {
            var tb = new TextBox { Text = state.GetValueOrDefault(f.Name, ""), ToolTip = FieldTypeInfo.ArabicNames[f.Type] };
            tb.TextChanged += (_, _) => state[f.Name] = tb.Text;
            sp.Children.Add(Kit.Row(f.DisplayName + (f.Type == FieldType.SingleChoice ? $" ({string.Join("/", f.Settings.Choices.Take(4))})" : ""), tb));
            boxes.Add((f, tb));
        }
        return (sp, () =>
        {
            var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (f, b) in boxes)
            {
                var v = b.Text.Trim();
                if (v.Length == 0) { d[f.Name] = null; continue; }
                d[f.Name] = FieldTypeInfo.IsNumeric(f.Type) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n
                    : f.Type == FieldType.Boolean ? v is "1" or "true" or "نعم" : v;
            }
            return d;
        });
    }

    /// <summary>Hashes of definitions that passed a test in this session. Enabling requires the current definition to be tested.</summary>
    private static readonly HashSet<string> Tested = [];
    public static string Hash(object def) => Engines.System.SystemContext.Sha256(Json.Serialize(def, false));
    public static void MarkTested(object def) => Tested.Add(Hash(def));
    public static bool IsTested(object def) => Tested.Contains(Hash(def));
}

// ============================================================================ Rules
/// <summary>Rules engine designer: conditions → effects (hide/show/enable/disable/set/required/message/block/notify/actions)
/// per trigger, with priority, and a mandatory test against a sample record before enabling.</summary>
public sealed class RulesDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _rules;
    private readonly StackPanel _editor = new();
    private readonly StackPanel _test = new();
    private readonly Dictionary<string, string> _sample = [];
    private string? _ruleId;
    public string Title => "القواعد"; public string Icon => "⚖";
    public FrameworkElement View { get; }

    public RulesDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("القواعد", ("＋ قاعدة", Add, "قاعدة جديدة"), ("⧉", Duplicate, "تكرار"), ("🗑", Delete, "حذف"));
        _rules = list;
        _rules.SelectionChanged += (_, _) => { if (_rules.SelectedItem is ListBoxItem { Tag: string id }) { _ruleId = id; Build(); } };
        View = Kit.ThreePane("rules", "القواعد", "الاختبار", Kit.Panel(panel), Kit.Panel(Kit.Scroll(_editor)), Kit.Panel(Kit.Scroll(_test)), 260, 360);
    }

    private RuleDef? Rule => _w.Design.Rules.FirstOrDefault(r => r.Id == _ruleId);
    private TableDef? Table => _w.Design.Table(Rule?.TableId);

    public void Reload()
    {
        _rules.Items.Clear();
        foreach (var r in _w.Design.Rules.OrderBy(r => _w.Design.Table(r.TableId)?.DisplayName).ThenBy(r => r.Priority))
            _rules.Items.Add(Kit.Item($"{(r.Enabled ? "🟢" : "⚪")} {r.Name}  ({_w.Design.Table(r.TableId)?.DisplayName ?? "⚠"})", r.Id));
        if (Rule is null) _ruleId = _w.Design.Rules.FirstOrDefault()?.Id;
        Kit.Select(_rules, o => (string?)o == _ruleId);
        if (_rules.Items.Count == 0) Build();
    }

    private void Add()
    {
        var t = Ui.Choose("قاعدة جديدة", "الجدول:", _w.Design.Tables.Where(x => !x.IsJunction).ToList(), x => x.DisplayName);
        if (t is null) return;
        var name = Kit.Ask("قاعدة جديدة", "اسم القاعدة:", "قاعدة جديدة");
        if (string.IsNullOrWhiteSpace(name)) return;
        var r = new RuleDef { Name = name.Trim(), TableId = t.Id, Enabled = false, Branches = [new RuleBranch { Condition = new ConditionNode() }] };
        _w.Change("قاعدة جديدة", () => _w.Design.Rules.Add(r));
        _ruleId = r.Id; Reload();
    }

    private void Duplicate()
    {
        if (Rule is not { } r) return;
        var c = Json.DeepClone(r); c.Id = Domain.Ids.New(); c.Name += " (نسخة)"; c.Enabled = false;
        _w.Change("تكرار قاعدة", () => _w.Design.Rules.Add(c));
        _ruleId = c.Id; Reload();
    }

    private void Delete()
    {
        if (Rule is not { } r || !Ui.Confirm($"حذف القاعدة «{r.Name}»؟", danger: true, yes: "حذف")) return;
        _w.Change("حذف قاعدة", () => _w.Design.Rules.Remove(r));
        _ruleId = null; Reload();
    }

    private static string TriggerName(RuleTrigger t) => t switch { RuleTrigger.FormLoad => "عند فتح النموذج", RuleTrigger.FieldChange => "عند تغيير حقل", RuleTrigger.BeforeSave => "قبل الحفظ", RuleTrigger.AfterSave => "بعد الحفظ", _ => "عند العرض" };
    public static string EffectName(RuleEffectType t) => t switch
    {
        RuleEffectType.Hide => "إخفاء", RuleEffectType.Show => "إظهار", RuleEffectType.Disable => "تعطيل", RuleEffectType.Enable => "تفعيل", RuleEffectType.SetValue => "تعيين قيمة",
        RuleEffectType.SetRequired => "جعله مطلوباً", RuleEffectType.ShowMessage => "عرض رسالة", RuleEffectType.BlockSave => "منع الحفظ", RuleEffectType.Notify => "إرسال إشعار", _ => "تنفيذ إجراءات"
    };

    private void Build()
    {
        _editor.Children.Clear();
        if (Rule is not { } r || Table is not { } t) { _editor.Children.Add(Ui.Text(_w.Design.Rules.Count == 0 ? "لا توجد قواعد. القواعد تتحكم بسلوك النماذج والحفظ دون برمجة." : "القاعدة مرتبطة بجدول محذوف.", 13, muted: true, wrap: true)); BuildTest(); return; }
        _editor.Children.Add(Ui.Text($"⚖ {r.Name}", 16, bold: true));
        _editor.Children.Add(Ui.Text($"الجدول: {t.DisplayName}", 12, muted: true));
        _editor.Children.Add(Kit.Row("الاسم", Kit.Text(_w, "اسم القاعدة", () => r.Name, v => r.Name = v ?? r.Name, after: Reload)));
        _editor.Children.Add(Kit.Row("الوصف", Kit.Text(_w, "وصف القاعدة", () => r.Description, v => r.Description = v, multiline: true)));
        _editor.Children.Add(Kit.Row("الأولوية (الأصغر أولاً)", Kit.Number(_w, "أولوية القاعدة", () => r.Priority, v => r.Priority = (int)(v ?? 0), Reload)));
        var enabled = new CheckBox { Content = "مفعّلة", IsChecked = r.Enabled, Margin = new Thickness(0, 4, 0, 4) };
        enabled.Click += (_, _) => Ui.Run(() =>
        {
            if (enabled.IsChecked == true && !LogicKit.IsTested(r))
            {
                enabled.IsChecked = false;
                Ui.Info("يجب اختبار القاعدة بعد آخر تعديل قبل تفعيلها.\nاستخدم لوحة «اختبار القاعدة» ثم فعّلها.", "اختبار قبل التفعيل");
                return;
            }
            _w.Change(enabled.IsChecked == true ? "تفعيل قاعدة" : "تعطيل قاعدة", () => r.Enabled = enabled.IsChecked == true);
            Reload();
        });
        _editor.Children.Add(enabled);
        var trig = new WrapPanel();
        foreach (var tr in Enum.GetValues<RuleTrigger>()) { var x = tr; trig.Children.Add(Kit.Check(_w, TriggerName(x), () => r.Triggers.Contains(x), v => { if (v) r.Triggers.Add(x); else r.Triggers.Remove(x); }, Build)); }
        _editor.Children.Add(Kit.Row("متى تُقيَّم", trig));

        _editor.Children.Add(Ui.Text("الفروع (إذا ... فإن ...)", 15, bold: true));
        _editor.Children.Add(Ui.Text("يُنفَّذ أول فرع يتحقق شرطه. فرع بلا شرط = «وإلا».", 11, muted: true));
        for (var i = 0; i < r.Branches.Count; i++)
        {
            var b = r.Branches[i]; var bi = i;
            var card = new StackPanel();
            card.Children.Add(Ui.Row(Ui.Text($"{(i == 0 ? "إذا" : b.Condition is null || b.Condition.IsEmptyGroup ? "وإلا" : "وإلا إذا")}: {LogicKit.Describe(b.Condition, t)}", 13, bold: true)));
            card.Children.Add(Ui.Row(
                Ui.Btn("✎ الشرط", () =>
                {
                    var res = Runtime.FilterDialog.Edit(_w.S, t, b.Condition);
                    if (!res.Accepted) return;
                    _w.Change("شرط القاعدة", () => r.Branches[bi].Condition = res.Filter);
                    Build();
                }),
                Ui.Btn("＋ أثر", () => AddEffect(r, bi, t)),
                Ui.Btn("🗑 الفرع", () => { if (r.Branches.Count > 1 || Ui.Confirm("حذف الفرع الوحيد؟")) { _w.Change("حذف فرع", () => r.Branches.RemoveAt(bi)); Build(); } }, "Hh.DangerButton")));
            foreach (var (e, ei) in b.Effects.Select((e, ei) => (e, ei)))
            {
                var desc = $"• {EffectName(e.Type)}" + (e.Target is not null ? $" ← {t.Field(e.Target)?.DisplayName ?? e.Target}" : "") + (e.Value is not null ? $" = «{e.Value}»" : "") + (e.Message is not null ? $" : {e.Message}" : "") + (e.Type == RuleEffectType.RunActions ? $" : {ActionEditor.Summary(e.Actions)}" : "");
                var row = Kit.Tools(Ui.Text(desc, 12.5, wrap: true), Ui.Btn("✎", () => EditEffect(r, bi, ei, t)), Ui.Btn("✕", () => { _w.Change("حذف أثر", () => r.Branches[bi].Effects.RemoveAt(ei)); Build(); }));
                card.Children.Add(row);
            }
            if (b.Effects.Count == 0) card.Children.Add(Ui.Text("لا توجد آثار.", 11, muted: true));
            _editor.Children.Add(Kit.Panel(card));
        }
        _editor.Children.Add(Ui.Btn("＋ فرع", () => { _w.Change("إضافة فرع", () => r.Branches.Add(new RuleBranch { Condition = new ConditionNode() })); Build(); }));
        BuildTest();
    }

    private void AddEffect(RuleDef r, int bi, TableDef t)
    {
        var type = Ui.Choose("أثر جديد", "النوع:", Enum.GetValues<RuleEffectType>().Select(x => new EffBox(x, EffectName(x))).ToList(), x => x.Label);
        if (type is null) return;
        _w.Change("إضافة أثر", () => r.Branches[bi].Effects.Add(new RuleEffect { Type = type.Type }));
        EditEffect(r, bi, r.Branches[bi].Effects.Count - 1, t);
    }

    private sealed record EffBox(RuleEffectType Type, string Label);

    private void EditEffect(RuleDef r, int bi, int ei, TableDef t)
    {
        var e = r.Branches[bi].Effects[ei];
        var d = new FormDialog(EffectName(e.Type), 480);
        ComboBox? target = null; TextBox? value = null, message = null;
        if (e.Type is RuleEffectType.Hide or RuleEffectType.Show or RuleEffectType.Disable or RuleEffectType.Enable or RuleEffectType.SetValue or RuleEffectType.SetRequired)
            target = d.Add("الحقل", new ComboBox { ItemsSource = t.OrderedFields.ToList(), DisplayMemberPath = nameof(FieldDef.DisplayName), SelectedItem = t.Field(e.Target ?? "") });
        if (e.Type == RuleEffectType.SetValue) value = d.Add("القيمة (ثابتة أو تعبير يبدأ بـ =)", new TextBox { Text = e.Value ?? "" });
        if (e.Type is RuleEffectType.ShowMessage or RuleEffectType.BlockSave or RuleEffectType.Notify) message = d.Add(e.Type == RuleEffectType.Notify ? "عنوان الإشعار" : "الرسالة (يمكن إدراج {اسم_الحقل})", new TextBox { Text = e.Message ?? "", AcceptsReturn = true, MinHeight = 60, TextWrapping = TextWrapping.Wrap });
        if (e.Type == RuleEffectType.Notify) value = d.Add("نص الإشعار", new TextBox { Text = e.Value ?? "" });
        if (e.Type == RuleEffectType.RunActions) d.Add("", Ui.Text("ستُفتح نافذة الإجراءات بعد الموافقة.", 12, muted: true));
        d.Validate = () =>
        {
            if (target is not null && target.SelectedItem is null) return "اختر الحقل.";
            if (value?.Text.StartsWith('=') == true && !Core.Expressions.ExpressionParser.TryParse(value.Text[1..], out _, out var err)) return "خطأ في التعبير: " + err;
            if (message is not null && string.IsNullOrWhiteSpace(message.Text)) return "الرسالة مطلوبة.";
            return null;
        };
        if (d.ShowDialog() != true) return;
        List<ActionStep>? actions = null;
        if (e.Type == RuleEffectType.RunActions) { actions = ActionEditor.Edit(_w, "إجراءات القاعدة", e.Actions, t); if (actions is null) return; }
        _w.Change("تعديل أثر", () =>
        {
            var x = r.Branches[bi].Effects[ei];
            if (target is not null) x.Target = ((FieldDef)target.SelectedItem!).Name;
            if (value is not null) x.Value = string.IsNullOrWhiteSpace(value.Text) ? null : value.Text;
            if (message is not null) x.Message = message.Text.Trim();
            if (actions is not null) x.Actions = actions;
        });
        Build();
    }

    private void BuildTest()
    {
        _test.Children.Clear();
        if (Rule is not { } r || Table is not { } t) return;
        _test.Children.Add(Ui.Text("🧪 اختبار القاعدة", 15, bold: true));
        _test.Children.Add(Ui.Text("أدخل قيماً تجريبية. لا تُكتب أي بيانات في قاعدة البيانات.", 11, muted: true, wrap: true));
        var (view, read) = LogicKit.SampleEditor(t, _sample);
        _test.Children.Add(view);
        var result = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, Margin = new Thickness(0, 6, 0, 0) };
        _test.Children.Add(Ui.Btn("▶ اختبار", () =>
        {
            var o = _w.S.Sys.Rules.Test(r, t, read(), _w.S.User);
            var lines = new List<string>();
            lines.AddRange(o.Trace.Select(x => "↳ " + x));
            foreach (var (k, v) in o.Visibility) lines.Add($"{(v ? "إظهار" : "إخفاء")}: {t.Field(k)?.DisplayName ?? k}");
            foreach (var (k, v) in o.Enabled) lines.Add($"{(v ? "تفعيل" : "تعطيل")}: {t.Field(k)?.DisplayName ?? k}");
            foreach (var k in o.Required) lines.Add($"مطلوب: {t.Field(k)?.DisplayName ?? k}");
            foreach (var (k, v) in o.SetValues) lines.Add($"تعيين {t.Field(k)?.DisplayName ?? k} = {Core.Expressions.Values.Text(v)}");
            lines.AddRange(o.Messages.Select(m => "رسالة: " + m));
            lines.AddRange(o.BlockSaveMessages.Select(m => "⛔ منع الحفظ: " + m));
            lines.AddRange(o.Notifications.Select(n => "🔔 إشعار: " + n.Title));
            if (o.Actions.Count > 0) lines.Add($"⚡ {o.Actions.Count} تسلسل إجراءات سيُنفذ (لا يُنفذ في الاختبار)");
            lines.AddRange(o.Errors.Select(x => "✖ خطأ: " + x));
            if (lines.Count == 0) lines.Add("لم يتحقق أي فرع؛ لا آثار.");
            result.Text = string.Join("\n", lines);
            if (o.Errors.Count == 0) { LogicKit.MarkTested(r); result.Text += "\n\n✔ نجح الاختبار. يمكنك الآن تفعيل القاعدة."; }
            else result.Text += "\n\n✖ أصلح الأخطاء قبل التفعيل.";
        }, "Hh.PrimaryButton"));
        _test.Children.Add(result);
    }
}

// ============================================================================ Workflows
/// <summary>Workflow designer: triggers, ordered steps with branches, delays, approvals, tasks, notifications, field updates,
/// retries; dry-run test before enabling; run monitor with pause/resume/cancel and per-run logs.</summary>
public sealed partial class WorkflowsDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _list;
    private readonly StackPanel _editor = new();
    private readonly StackPanel _side = new();
    private readonly Dictionary<string, string> _sample = [];
    private string? _wfId, _stepId;
    public string Title => "سير العمل"; public string Icon => "🔀";
    public FrameworkElement View { get; }

    public WorkflowsDesigner(StudioWindow w)
    {
        _w = w;
        var (panel, list) = Kit.ListWithTools("سير العمل", ("＋ جديد", Add, "سير عمل جديد"), ("⧉", Duplicate, "تكرار"), ("🗑", Delete, "حذف"), ("📜 السجل", ShowRuns, "عمليات التشغيل والسجلات"));
        _list = list;
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: string id }) { _wfId = id; _stepId = null; Build(); } };
        View = Kit.ThreePane("workflows", "سير العمل", "المحاكاة", Kit.Panel(panel), Kit.Panel(Kit.Scroll(_editor)), Kit.Panel(Kit.Scroll(_side)), 260, 380);
    }

    private WorkflowDef? Wf => _w.Design.Workflow(_wfId);
    private TableDef? Table => _w.Design.Table(Wf?.Trigger.TableId);
    private WorkflowStep? Step => Wf?.Steps.FirstOrDefault(s => s.Id == _stepId);

    public void Reload()
    {
        _list.Items.Clear();
        foreach (var wf in _w.Design.Workflows) _list.Items.Add(Kit.Item($"{(wf.Enabled ? "🟢" : "⚪")} {wf.Name}", wf.Id, TriggerName(wf.Trigger.Type)));
        if (Wf is null) _wfId = _w.Design.Workflows.FirstOrDefault()?.Id;
        Kit.Select(_list, o => (string?)o == _wfId);
        if (_list.Items.Count == 0) Build();
    }

    public static string TriggerName(WorkflowTriggerType t) => t switch
    {
        WorkflowTriggerType.RecordCreated => "عند إنشاء سجل", WorkflowTriggerType.RecordUpdated => "عند تعديل سجل", WorkflowTriggerType.RecordDeleted => "عند حذف سجل",
        WorkflowTriggerType.StatusChanged => "عند تغيّر حقل/حالة", WorkflowTriggerType.ConditionMet => "عند تحقق شرط", WorkflowTriggerType.DateReached => "عند حلول تاريخ",
        WorkflowTriggerType.Schedule => "جدولة دورية", WorkflowTriggerType.Manual => "تشغيل يدوي", WorkflowTriggerType.TaskCompleted => "عند إكمال مهمة",
        WorkflowTriggerType.AttachmentAdded => "عند إضافة مرفق", _ => "عند الاعتماد"
    };

    public static string StepName(WorkflowStepType t) => t switch
    {
        WorkflowStepType.Action => "إجراءات", WorkflowStepType.Condition => "شرط (تفرع)", WorkflowStepType.Delay => "انتظار", WorkflowStepType.Approval => "طلب اعتماد",
        WorkflowStepType.CreateTask => "إنشاء مهمة", WorkflowStepType.Notify => "إشعار", WorkflowStepType.SetField => "تعيين حقل", _ => "نهاية"
    };

    private void Add()
    {
        var name = Kit.Ask("سير عمل جديد", "الاسم:", "سير عمل جديد");
        if (string.IsNullOrWhiteSpace(name)) return;
        var wf = new WorkflowDef { Name = name.Trim(), Enabled = false, Trigger = new WorkflowTrigger { TableId = _w.Design.Tables.FirstOrDefault(t => !t.IsJunction)?.Id } };
        _w.Change("سير عمل جديد", () => _w.Design.Workflows.Add(wf));
        _wfId = wf.Id; Reload();
    }

    private void Duplicate()
    {
        if (Wf is not { } wf) return;
        var c = Json.DeepClone(wf); c.Id = Domain.Ids.New(); c.Name += " (نسخة)"; c.Enabled = false;
        var map = c.Steps.ToDictionary(s => s.Id, _ => Domain.Ids.New());
        foreach (var s in c.Steps)
        {
            s.Id = map[s.Id];
            s.NextStepId = s.NextStepId is { } n && map.TryGetValue(n, out var nn) ? nn : null;
            s.TrueStepId = s.TrueStepId is { } ts && map.TryGetValue(ts, out var tt) ? tt : null;
            s.FalseStepId = s.FalseStepId is { } fs && map.TryGetValue(fs, out var ff) ? ff : null;
        }
        _w.Change("تكرار سير عمل", () => _w.Design.Workflows.Add(c));
        _wfId = c.Id; Reload();
    }

    private void Delete()
    {
        if (Wf is not { } wf || !Ui.Confirm($"حذف سير العمل «{wf.Name}»؟\nسجلات التشغيل السابقة تبقى محفوظة.", danger: true, yes: "حذف")) return;
        _w.Change("حذف سير عمل", () => _w.Design.Workflows.Remove(wf));
        _wfId = null; Reload();
    }

    private void Build()
    {
        _editor.Children.Clear();
        if (Wf is not { } wf) { _editor.Children.Add(Ui.Text("لا يوجد سير عمل. سير العمل ينفذ خطوات تلقائياً عند حدوث أحداث.", 13, muted: true, wrap: true)); BuildSide(); return; }
        var tr = wf.Trigger;
        _editor.Children.Add(Ui.Text($"🔀 {wf.Name}", 16, bold: true));
        _editor.Children.Add(Kit.Row("الاسم", Kit.Text(_w, "اسم سير العمل", () => wf.Name, v => wf.Name = v ?? wf.Name, after: Reload)));
        _editor.Children.Add(Kit.Row("الوصف", Kit.Text(_w, "وصف سير العمل", () => wf.Description, v => wf.Description = v, multiline: true)));
        var enabled = new CheckBox { Content = "مفعّل", IsChecked = wf.Enabled, Margin = new Thickness(0, 4, 0, 4) };
        enabled.Click += (_, _) => Ui.Run(() =>
        {
            if (enabled.IsChecked == true && !LogicKit.IsTested(wf)) { enabled.IsChecked = false; Ui.Info("يجب تشغيل «اختبار جاف» بنجاح بعد آخر تعديل قبل التفعيل.", "اختبار قبل التفعيل"); return; }
            _w.Change(enabled.IsChecked == true ? "تفعيل سير عمل" : "تعطيل سير عمل", () => wf.Enabled = enabled.IsChecked == true);
            Reload();
        });
        _editor.Children.Add(enabled);

        var trig = new StackPanel();
        trig.Children.Add(Kit.Row("المشغّل", Kit.Combo(_w, "نوع المشغّل", Kit.EnumItems<WorkflowTriggerType>(TriggerName), () => tr.Type, v => tr.Type = v, Build)));
        if (tr.Type is not (WorkflowTriggerType.Schedule))
            trig.Children.Add(Kit.Row("الجدول", Kit.Combo(_w, "جدول المشغّل", Kit.Tables(_w, tr.Type is WorkflowTriggerType.Manual or WorkflowTriggerType.TaskCompleted or WorkflowTriggerType.Approved or WorkflowTriggerType.AttachmentAdded), () => tr.TableId, v => { tr.TableId = v; tr.FieldId = null; }, Build)));
        if (tr.Type is WorkflowTriggerType.StatusChanged or WorkflowTriggerType.DateReached)
            trig.Children.Add(Kit.Row(tr.Type == WorkflowTriggerType.DateReached ? "حقل التاريخ" : "الحقل المراقب", Kit.Combo(_w, "حقل المشغّل", Kit.Fields(Table, false, f => tr.Type != WorkflowTriggerType.DateReached || FieldTypeInfo.IsDate(f.Type)), () => tr.FieldId, v => tr.FieldId = v)));
        if (tr.Type == WorkflowTriggerType.StatusChanged)
            trig.Children.Add(Kit.Row("القيمة الجديدة (فارغ = أي تغيير)", Kit.Text(_w, "قيمة المشغّل", () => tr.Value, v => tr.Value = v)));
        if (tr.Type == WorkflowTriggerType.Schedule)
            trig.Children.Add(Kit.Row("كل (دقائق)", Kit.Number(_w, "فترة الجدولة", () => tr.IntervalMinutes, v => tr.IntervalMinutes = (int)Math.Clamp(v ?? 60, 1, 525600)), "يعمل فقط أثناء تشغيل التطبيق (لا توجد خدمة خلفية)."));
        if (tr.Type == WorkflowTriggerType.DateReached)
            trig.Children.Add(Kit.Row("إزاحة (دقائق، سالب = قبل التاريخ)", Kit.Number(_w, "إزاحة التاريخ", () => tr.OffsetMinutes, v => tr.OffsetMinutes = (int)(v ?? 0))));
        if (Table is { } tt)
            trig.Children.Add(Kit.Tools(Ui.Text("شرط إضافي: " + LogicKit.Describe(tr.Condition, tt), 12, wrap: true), Ui.Btn("✎", () =>
            {
                var r = Runtime.FilterDialog.Edit(_w.S, tt, tr.Condition);
                if (!r.Accepted) return;
                _w.Change("شرط المشغّل", () => wf.Trigger.Condition = r.Filter is { IsEmptyGroup: true } ? null : r.Filter);
                Build();
            })));
        trig.Children.Add(Kit.Row("منع التكرار خلال (ثوانٍ)", Kit.Number(_w, "منع التكرار", () => wf.PreventDuplicateSeconds, v => wf.PreventDuplicateSeconds = (int)Math.Clamp(v ?? 5, 0, 86400))));
        _editor.Children.Add(Kit.Panel(trig));

        _editor.Children.Add(Ui.Text("الخطوات", 15, bold: true));
        var tools = Kit.Tools(Ui.Btn("＋ خطوة", AddStep), Ui.Btn("▲", () => MoveStep(-1)), Ui.Btn("▼", () => MoveStep(1)), Ui.Btn("🗑", DeleteStep));
        _editor.Children.Add(tools);
        var steps = new ListBox { MinHeight = 140 };
        string NameOf(string? id) => id is null ? "نهاية" : wf.Steps.FirstOrDefault(s => s.Id == id)?.Name ?? "⚠";
        for (var i = 0; i < wf.Steps.Count; i++)
        {
            var s = wf.Steps[i];
            var flow = "   "+string.Join("   ",WorkflowRoutes.Out(wf,s).Select(r=>$"{r.Caption} ← {NameOf(r.To)}"));
            steps.Items.Add(Kit.Item($"{i + 1}. [{StepName(s.Type)}] {s.Name}{flow}" + (s.RetryCount > 0 ? $"  ↻{s.RetryCount}" : ""), s.Id));
        }
        Kit.Select(steps, o => (string?)o == _stepId);
        steps.SelectionChanged += (_, _) => { if (steps.SelectedItem is ListBoxItem { Tag: string id }) { _stepId = id; BuildStep(); } };
        if(wf.Steps.Count>0)_editor.Children.Add(Diagram(wf,steps));
        steps.MaxHeight=235;
        _editor.Children.Add(steps);
        _stepPanel.Children.Clear();
        _editor.Children.Add(_stepPanel);
        BuildStep();
        BuildSide();
    }

    private readonly StackPanel _stepPanel = new() { Margin = new Thickness(0, 8, 0, 0) };

    private void AddStep()
    {
        if (Wf is not { } wf) return;
        var type = Ui.Choose("خطوة جديدة", "النوع:", Enum.GetValues<WorkflowStepType>().Select(t => new StepBox(t, StepName(t))).ToList(), x => x.Label);
        if (type is null) return;
        var s = new WorkflowStep { Type = type.Type, Name = type.Label };
        if (s.Type == WorkflowStepType.Delay) s.Params["Hours"] = "1";
        _w.Change("إضافة خطوة", () => { var at = Step is { } cur ? wf.Steps.IndexOf(cur) + 1 : wf.Steps.Count; wf.Steps.Insert(at, s); });
        _stepId = s.Id; Build();
    }

    private sealed record StepBox(WorkflowStepType Type, string Label);

    private void MoveStep(int d) { if (Wf is { } wf && Step is { } s) { _w.Change("ترتيب الخطوات", () => Kit.Move(wf.Steps, s, d)); Build(); } }

    private void DeleteStep()
    {
        if (Wf is not { } wf || Step is not { } s) return;
        _w.Change("حذف خطوة", () =>
        {
            wf.Steps.Remove(s);
            foreach (var o in wf.Steps) { if (o.NextStepId == s.Id) o.NextStepId = null; if (o.TrueStepId == s.Id) o.TrueStepId = null; if (o.FalseStepId == s.Id) o.FalseStepId = null; }
        });
        _stepId = null; Build();
    }

    private void BuildStep()
    {
        _stepPanel.Children.Clear();
        if (Wf is not { } wf || Step is not { } s) return;
        var p = new StackPanel();
        p.Children.Add(Ui.Text($"الخطوة: {StepName(s.Type)}", 14, bold: true));
        p.Children.Add(Kit.Row("الاسم", Kit.Text(_w, "اسم الخطوة", () => s.Name, v => s.Name = v ?? s.Name, after: Build)));
        void Param(string key, string label, string? help = null, bool multi = false) =>
            p.Children.Add(Kit.Row(label, Kit.Text(_w, label, () => s.P(key), v => { if (v is null) s.Params.Remove(key); else s.Params[key] = v; }, multi), help));
        switch (s.Type)
        {
            case WorkflowStepType.Action:
                p.Children.Add(Ui.Btn($"⚡ {ActionEditor.Summary(s.Actions)}", () =>
                {
                    var r = ActionEditor.Edit(_w, "إجراءات الخطوة", s.Actions, Table);
                    if (r is null) return;
                    _w.Change("إجراءات الخطوة", () => s.Actions = r); Build();
                }));
                break;
            case WorkflowStepType.Condition:
                if (Table is { } t)
                    p.Children.Add(Kit.Tools(Ui.Text("الشرط: " + LogicKit.Describe(s.Condition, t), 12.5, wrap: true), Ui.Btn("✎", () =>
                    {
                        var r = Runtime.FilterDialog.Edit(_w.S, t, s.Condition);
                        if (!r.Accepted) return;
                        _w.Change("شرط الخطوة", () => s.Condition = r.Filter); Build();
                    })));
                else p.Children.Add(Ui.Text("حدد جدول المشغّل لتعريف الشرط.", 12, muted: true));
                p.Children.Add(Kit.Row("إذا تحقق ← انتقل إلى", Kit.Combo(_w, "فرع الصحيح", StepTargets(wf, s), () => s.TrueStepId, v => s.TrueStepId = v, Build)));
                p.Children.Add(Kit.Row("إذا لم يتحقق ← انتقل إلى", Kit.Combo(_w, "فرع الخطأ", StepTargets(wf, s,true), () => s.FalseStepId, v => s.FalseStepId = v, Build)));
                break;
            case WorkflowStepType.Delay:
                Param("Days", "أيام"); Param("Hours", "ساعات"); Param("Minutes", "دقائق", "الحد الأدنى دقيقة واحدة. الانتظار يُستأنف بعد إعادة تشغيل التطبيق.");
                break;
            case WorkflowStepType.Approval:
                Param("Title", "عنوان طلب الاعتماد"); Param("Description", "الوصف", multi: true);
                Param("Roles", "الأدوار المعتمِدة (مفصولة بفواصل)"); Param("Users", "أو مستخدمون (مفصولون بفواصل)"); Param("DueDays", "مهلة (أيام)");
                p.Children.Add(Kit.Row("عند الاعتماد",Kit.Combo(_w,"الموافقة",StepTargets(wf,s),()=>s.TrueStepId,v=>s.TrueStepId=v,Build)));
                p.Children.Add(Kit.Row("عند الرفض أو الإرجاع",Kit.Combo(_w,"الرفض",StepTargets(wf,s,true),()=>s.FalseStepId,v=>s.FalseStepId=v,Build)));
                break;
            case WorkflowStepType.CreateTask:
                Param("Title", "عنوان المهمة", "يمكن إدراج قيم الحقول: {Name}"); Param("Description", "الوصف", multi: true);
                Param("UserName", "إسناد لمستخدم"); Param("RoleName", "أو لدور"); Param("Priority", "الأولوية"); Param("DueDays", "الاستحقاق بعد (أيام)");
                break;
            case WorkflowStepType.Notify:
                Param("Title", "العنوان"); Param("Body", "النص", multi: true); Param("UserName", "إلى مستخدم (فارغ = منشئ السجل)"); Param("Category", "التصنيف");
                p.Children.Add(Kit.Check(_w, "إشعار مهم", () => s.P("Important") is "true", v => { if (v) s.Params["Important"] = "true"; else s.Params.Remove("Important"); }));
                break;
            case WorkflowStepType.SetField:
                p.Children.Add(Kit.Row("الحقل", Kit.Combo(_w, "حقل الخطوة", Kit.Fields(Table, false).Select(x => (Table?.Field(x.Item1 ?? "")?.Name, x.Item2)), () => s.P("Field"), v => { if (v is null) s.Params.Remove("Field"); else s.Params["Field"] = v; })));
                Param("Value", "القيمة", "ثابتة أو تعبير يبدأ بـ =");
                break;
        }
        if (s.Type is not (WorkflowStepType.Condition or WorkflowStepType.Approval or WorkflowStepType.End))
            p.Children.Add(Kit.Row("بعدها انتقل إلى", Kit.Combo(_w, "الخطوة التالية", StepTargets(wf, s), () => s.NextStepId, v => s.NextStepId = v, Build)));
        if (s.Type is WorkflowStepType.Action or WorkflowStepType.SetField or WorkflowStepType.Notify or WorkflowStepType.CreateTask)
            p.Children.Add(Kit.Row("عدد مرات إعادة المحاولة عند الفشل", Kit.Number(_w, "إعادة المحاولة", () => s.RetryCount, v => s.RetryCount = (int)Math.Clamp(v ?? 0, 0, 10), Build)));
        _stepPanel.Children.Add(Kit.Panel(p));
    }

    private static IEnumerable<(string?, string)> StepTargets(WorkflowDef wf, WorkflowStep self,bool negative=false)
    {
        yield return (null,negative?"— إنهاء المسار —":WorkflowRoutes.Branch(self) && self.NextStepId!=null?"افتراضي: "+(wf.Steps.FirstOrDefault(s=>s.Id==self.NextStepId)?.Name??"مفقود"):"— التالية بالترتيب —");
        foreach (var s in wf.Steps.Where(x => x != self)) yield return (s.Id, $"{wf.Steps.IndexOf(s) + 1}. {s.Name}");
    }

    private void BuildSide()
    {
        _side.Children.Clear();
        if (Wf is not { } wf) return;
        _side.Children.Add(Ui.Text("🧪 اختبار جاف", 15, bold: true));
        _side.Children.Add(Ui.Text("يحاكي مسار الخطوات على سجل تجريبي دون تنفيذ أي تغيير أو إرسال.", 11, muted: true, wrap: true));
        Func<Dictionary<string, object?>> read = () => [];
        if (Table is { } t) { var (v, r) = LogicKit.SampleEditor(t, _sample); _side.Children.Add(v); read = r; }
        var output = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, Margin = new Thickness(0, 6, 0, 0) };
        _side.Children.Add(Ui.Btn("▶ اختبار جاف", () =>
        {
            var lines = _w.S.Sys.Workflows.Test(wf, Table, read());
            var failed = lines.Any(l => l.StartsWith("⚠"));
            output.Text = string.Join("\n", lines) + (failed ? "\n\n✖ أصلح الأخطاء قبل التفعيل." : "\n\n✔ نجح الاختبار. يمكنك الآن تفعيل سير العمل.");
            if (!failed) LogicKit.MarkTested(wf);
        }, "Hh.PrimaryButton"));
        _side.Children.Add(output);
        if (wf.Trigger.Type == WorkflowTriggerType.Manual)
            _side.Children.Add(Ui.Btn("▶ تشغيل يدوي الآن (النسخة المحفوظة)", () =>
            {
                var saved = _w.S.Sys.Context.Design.Workflow(wf.Id);
                if (saved is null) { Ui.Info("احفظ التصميم أولاً."); return; }
                var id = _w.S.Sys.Workflows.StartManual(saved, _w.S.Sys.Context.Design.Table(saved.Trigger.TableId), null, _w.S.User);
                Ui.Info(id is null ? "لم يبدأ التشغيل (قد يكون معطلاً أو مكرراً)." : $"بدأ التشغيل رقم {id}. راجع «📜 السجل».");
            }));
    }

    private void ShowRuns()
    {
        var win = new HhWindow("عمليات تشغيل سير العمل", 1100, 640, true) { Owner = _w };
        var grid = HudHud360.App.Runtime.SfGrids.CreateReadOnly();
        grid.SelectionMode = Syncfusion.UI.Xaml.Grid.GridSelectionMode.Single;
        Syncfusion.UI.Xaml.Grid.GridTextColumn C(string h, string p, double wd) => new() { HeaderText = h, MappingName = p, Width = wd > 0 ? wd : 280, MinimumWidth = 60, AllowEditing = false };
        grid.Columns.Add(C("#", nameof(Engines.Workflow.WorkflowRun.Id), 60)); grid.Columns.Add(C("سير العمل", nameof(Engines.Workflow.WorkflowRun.WorkflowName), 160));
        grid.Columns.Add(C("المشغّل", nameof(Engines.Workflow.WorkflowRun.Trigger), 120)); grid.Columns.Add(C("السجل", nameof(Engines.Workflow.WorkflowRun.RecordId), 60));
        grid.Columns.Add(C("الحالة", nameof(Engines.Workflow.WorkflowRun.StatusText), 100)); grid.Columns.Add(C("استئناف في", nameof(Engines.Workflow.WorkflowRun.ResumeAt), 140));
        grid.Columns.Add(C("بدأ", nameof(Engines.Workflow.WorkflowRun.StartedAt), 140)); grid.Columns.Add(C("آخر تحديث", nameof(Engines.Workflow.WorkflowRun.UpdatedAt), 0));
        HudHud360.App.Runtime.SfGridAttach.Attach(grid, _w.S, "workflowruns.columns");
        var log = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var onlyThis = new CheckBox { Content = "سير العمل المحدد فقط", IsChecked = Wf is not null };
        void Load() => Ui.Run(() => grid.ItemsSource = _w.S.Sys.Workflows.Runs(onlyThis.IsChecked == true ? Wf?.Id : null), "تحميل عمليات التشغيل");
        grid.SelectionChanged += (_, _) => log.Text = grid.SelectedItem is Engines.Workflow.WorkflowRun r ? string.Join("\n", r.Entries.Select(e => $"{e.At}  {(e.Success ? "✔" : "✖")} {e.Step}: {e.Message}")) : "";
        Engines.Workflow.WorkflowRun? Sel() => grid.SelectedItem as Engines.Workflow.WorkflowRun;
        var bar = Ui.Row(onlyThis, Ui.Btn("⟳ تحديث", Load),
            Ui.Btn("⏸ إيقاف مؤقت", () => { if (Sel() is { } r) { _w.S.Sys.Workflows.Pause(_w.S.User, r.Id); Load(); } }),
            Ui.Btn("▶ استئناف", () => { if (Sel() is { } r) { _w.S.Sys.Workflows.Resume(_w.S.User, r.Id); Load(); } }),
            Ui.Btn("✖ إلغاء", () => { if (Sel() is { } r && Ui.Confirm($"إلغاء التشغيل رقم {r.Id}؟")) { _w.S.Sys.Workflows.Cancel(_w.S.User, r.Id); Load(); } }, "Hh.DangerButton"));
        onlyThis.Click += (_, _) => Load();
        bar.Margin = new Thickness(10);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(log, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(log); root.Children.Add(grid);
        win.Content = root;
        Load();
        win.ShowDialog();
    }
}
