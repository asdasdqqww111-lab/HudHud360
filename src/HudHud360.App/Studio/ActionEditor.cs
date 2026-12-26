using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Ui;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;

namespace HudHud360.App.Studio;

/// <summary>Kinds of action parameters so the editor can offer pickers instead of raw ids.</summary>
public enum ParamKind { Text, Multiline, Expression, Table, Field, Form, Screen, Report, Workflow, Graph, Component, Bool, Choice, Role, User, Operation }

public sealed record ParamSpec(string Key, string Label, ParamKind Kind = ParamKind.Text, string? Help = null, string[]? Choices = null);

/// <summary>Catalog of the parameters each action type reads (mirrors ActionEngine).</summary>
public static class ActionParams
{
    private static readonly ParamSpec Table = new("TableId", "الجدول (فارغ = جدول السياق)", ParamKind.Table);
    private static readonly ParamSpec Field = new("Field", "الحقل", ParamKind.Field);
    private static readonly ParamSpec Value = new("Value", "القيمة", ParamKind.Expression, "قيمة ثابتة أو تعبير يبدأ بـ =");
    private static readonly ParamSpec RecordId = new("RecordId", "رقم السجل (فارغ = السجل الحالي)", ParamKind.Expression);
    private static readonly ParamSpec Target = new("Target", "العنصر المستهدف (فارغ = الكل)", ParamKind.Component);

    public static IReadOnlyList<ParamSpec> For(ActionType t) => t switch
    {
        ActionType.Add => [Table, new("FormId", "النموذج (اختياري)", ParamKind.Form), new("Values", "قيم السجل الجديد", ParamKind.Multiline, "مع النموذج تُعرض القيم قبل الحفظ، وبدونه تُستخدم عند الإضافة المباشرة.")],
        ActionType.Edit => [Table, RecordId, new("FormId", "النموذج (اختياري)", ParamKind.Form), new("Values", "قيم التعديل المباشر", ParamKind.Multiline, "تُستخدم فقط عند التعديل دون فتح نموذج.")],
        ActionType.Save => [],
        ActionType.Delete => [Table, RecordId, new("Confirm", "طلب تأكيد", ParamKind.Bool), new("Reason", "سبب الحذف", ParamKind.Text)],
        ActionType.Search => [Target, new("Text", "نص البحث", ParamKind.Expression)],
        ActionType.Filter => [Target, Field, new("Operator", "المقارنة", ParamKind.Choice, null, Enum.GetNames<CompareOp>()), Value,
            new("Conditions", "أو عدة شروط (JSON)", ParamKind.Multiline, "[{\"Field\":\"WarehouseID\",\"Operator\":\"Equals\",\"Value\":\"=[cmbWarehouse]\"}] — الشرط ذو القيمة الفارغة يُتجاهل")],
        ActionType.Refresh => [Target],
        ActionType.Duplicate or ActionType.Archive or ActionType.Restore => [Table, RecordId],
        ActionType.BulkUpdate => [Table, Field, Value],
        ActionType.SetField or ActionType.ChangeStatus or ActionType.AssignUser => [Table, RecordId, Field, Value],
        ActionType.SetVariable => [new("Name", "اسم المتغير"), Value],
        ActionType.OpenScreen or ActionType.OpenDialog or ActionType.OpenTab => [new("ScreenId", "الشاشة", ParamKind.Screen)],
        ActionType.OpenForm => [Table, new("FormId", "النموذج", ParamKind.Form), new("Mode", "الوضع", ParamKind.Choice, null, ["new", "edit"]), RecordId],
        ActionType.OpenRecord => [Table, RecordId, new("FormId", "النموذج", ParamKind.Form)],
        ActionType.AttachFile => [Table, RecordId, new("FieldId", "حقل ملف/صورة (اختياري)", ParamKind.Field)],
        ActionType.OpenAttachment => [new("AttachmentId", "رقم المرفق", ParamKind.Expression)],
        ActionType.ExportPdf or ActionType.ExportXlsx or ActionType.ExportCsv => [new("ReportId", "التقرير (فارغ = الجدول)", ParamKind.Report), Table, new("Path", "مسار الملف (فارغ = سؤال المستخدم)", ParamKind.Expression), new("OpenAfter", "فتح بعد التصدير", ParamKind.Bool)],
        ActionType.Print => [new("ReportId", "التقرير", ParamKind.Report)],
        ActionType.ImportData => [Table],
        ActionType.Calculate => [new("Expression", "التعبير", ParamKind.Expression), new("Variable", "حفظ في متغير"), new("Field", "أو حفظ في حقل", ParamKind.Field)],
        ActionType.Validate => [new("Expression", "شرط يجب أن يتحقق", ParamKind.Expression), new("Message", "رسالة الخطأ")],
        ActionType.Confirm => [new("Message", "رسالة التأكيد")],
        ActionType.ShowMessage => [new("Title", "العنوان"), new("Message", "الرسالة", ParamKind.Multiline, "يمكن إدراج قيم الحقول: {Name}"), new("Kind", "النوع", ParamKind.Choice, null, ["info", "error"])],
        ActionType.SendNotification => [new("Title", "العنوان"), new("Body", "النص", ParamKind.Multiline), new("UserName", "إلى مستخدم", ParamKind.User), new("RoleName", "أو إلى دور", ParamKind.Role), new("Category", "التصنيف"), new("Important", "مهم", ParamKind.Bool)],
        ActionType.CreateTask => [new("Title", "عنوان المهمة"), new("Description", "الوصف", ParamKind.Multiline), new("UserName", "إسناد لمستخدم", ParamKind.User), new("RoleName", "أو لدور", ParamKind.Role), new("Priority", "الأولوية"), new("DueDays", "الاستحقاق بعد (أيام)"), new("ApprovalRoles", "أدوار الاعتماد (مفصولة بفواصل)")],
        ActionType.Approve or ActionType.Reject or ActionType.ReturnForCorrection => [Table, RecordId, Field, Value, new("Comment", "ملاحظة")],
        ActionType.WriteAudit => [new("Operation", "العملية"), new("Details", "التفاصيل", ParamKind.Multiline)],
        ActionType.RunWorkflow => [new("WorkflowId", "سير العمل", ParamKind.Workflow)],
        ActionType.RunComplexOperation => [new("OperationId", "العملية المنشورة", ParamKind.Operation),
            new("Args", "ربط المدخلات: اسم = تعبير (سطر لكل مدخل)", ParamKind.Multiline, "Quantity = [Qty]\nUnitPrice = [Price]\nRequestId = TEXT([$recordId])"),
            new("Variable", "بادئة متغيرات المخرجات (اختياري)"), new("ShowResult", "عرض النتائج", ParamKind.Bool), new("Refresh", "تحديث الشاشة", ParamKind.Bool)],
        ActionType.RunBlockGraph => [new("GraphId", "مخطط الكتل", ParamKind.Graph)],
        ActionType.RunPluginFunction => [new("Plugin", "معرّف الإضافة"), new("Function", "اسم الدالة"),
            new("Args", "المعاملات", ParamKind.Multiline, "سطر لكل معامل: الاسم = قيمة أو تعبير يبدأ بـ =. تُرسل القيم فقط إلى عملية الإضافة المعزولة."),
            new("Variable", "حفظ الناتج في متغير"), new("Field", "أو حفظ في حقل", ParamKind.Field)],
        ActionType.InventorySubmit or ActionType.InventoryApprove or ActionType.InventoryPost or ActionType.InventoryReopen => [RecordId, new("Confirm", "طلب تأكيد", ParamKind.Bool)],
        ActionType.InventoryReject or ActionType.InventoryCancel or ActionType.InventoryReverse => [RecordId, new("Reason", "السبب (مطلوب)", ParamKind.Expression, "نص أو تعبير مثل =[txtReason]"), new("Confirm", "طلب تأكيد", ParamKind.Bool)],
        ActionType.InventoryLoadCount => [RecordId, new("OnlyWithMovements", "الأصناف ذات الحركة فقط", ParamKind.Bool)],
        ActionType.InventorySubmitCount or ActionType.InventoryApproveCount or ActionType.InventoryRejectCount or ActionType.InventoryAdjustFromCount => [RecordId],
        ActionType.InventoryItemCard => [new("ItemId", "الصنف (فارغ = المحدد)", ParamKind.Expression), new("WarehouseId", "المخزن (فارغ = الكل)", ParamKind.Expression),
            new("From", "من تاريخ", ParamKind.Expression), new("To", "إلى تاريخ", ParamKind.Expression), new("Format", "الصيغة", ParamKind.Choice, null, ["pdf", "xlsx", "csv"]),
            new("Path", "مسار الملف (فارغ = سؤال المستخدم)", ParamKind.Expression), new("OpenAfter", "فتح بعد التصدير", ParamKind.Bool)],
        ActionType.InventoryRebuild => [new("Apply", "تصحيح الفروق (لا = مقارنة فقط)", ParamKind.Bool)],
        _ => []
    };
}

/// <summary>Modal editor of an ordered action sequence (sequenced, each step may stop the chain on failure).</summary>
public sealed partial class ActionEditor : HhWindow
{
    private readonly List<ActionStep> _steps;
    private readonly SystemDesign _d;
    private readonly TableDef? _table;
    private readonly IEnumerable<string> _components;
    private readonly IReadOnlyList<string> _roles, _users;
    private readonly ListBox _list = new();
    private readonly StackPanel _props = new();

    private readonly TextBlock _status = Ui.Text("", 13, wrap: true);
    private ActionEditor(string title, List<ActionStep> steps, SystemDesign d, TableDef? table, IEnumerable<string> components, IReadOnlyList<string> roles, IReadOnlyList<string> users) : base(title, 1080, 720, true)
    {
        _steps = steps.Select(s => { var copy = s.Clone(); copy.Id = s.Id; return copy; }).ToList();
        _d = d; _table = table; _components = components; _roles = roles; _users = users;
        var left = new DockPanel();
        var tools = new WrapPanel();
        foreach (var (t, a) in new (string, Action)[] { ("＋ إجراء", Add), ("قوالب", Templates), ("نسخ", Dup), ("حذف", Remove), ("▲", () => Move(-1)), ("▼", () => Move(1)) })
        { var b = Ui.Btn(t, a, t == "＋ إجراء" ? "Hh.PrimaryButton" : null, t switch { "▲" => "نقل لأعلى", "▼" => "نقل لأسفل", "نسخ" => "تكرار الخطوة", _ => t }); b.Margin = new Thickness(0, 0, 4, 4); tools.Children.Add(b); }
        var head = new StackPanel { Children = { Ui.Text("تُنفذ الإجراءات بالترتيب، ويتوقف التسلسل عند فشل خطوة مُعلَّمة «إيقاف عند الخطأ».", 12, muted: true, wrap: true), tools } };
        DockPanel.SetDock(head, Dock.Top);
        left.Children.Add(head); left.Children.Add(_list);
        _list.SelectionChanged += (_, _) => BuildProps();
        var ok = Ui.Btn("موافق", () => { if (Review()) DialogResult = true; }, "Hh.PrimaryButton");
        var cancel = Ui.Btn("إلغاء", () => DialogResult = false);
        var buttons = Ui.Row(ok, Ui.Btn("فحص الخطوات", () => Review()), cancel);
        Kit.LiveStatus(_status);
        var bottom = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, Dock.Left);
        bottom.Children.Add(buttons); bottom.Children.Add(_status);
        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(Kit.ThreePane("actions", "الإجراءات", null, Kit.Panel(left), Kit.Panel(Kit.Scroll(_props)), null, 330));
        Content = root;
        Rebuild();
    }

    /// <summary>Edits a copy; returns the new list or null when cancelled.</summary>
    public static List<ActionStep>? Edit(StudioWindow w, string title, List<ActionStep> steps, TableDef? table, IEnumerable<string>? components = null)
    {
        var roles = w.S.Sys.Users.Roles().Select(r => r.Name).ToList();
        var users = w.S.Sys.Users.Users().Select(u => u.UserName).ToList();
        var ed = new ActionEditor(title, steps, w.Design, table, components ?? [], roles, users) { Owner = w };
        return ed.ShowDialog() == true ? ed._steps : null;
    }

    public static string Summary(List<ActionStep> steps) => steps.Count == 0 ? "لا توجد إجراءات" : string.Join(" ← ", steps.Select(s => ActionInfo.ArabicNames.GetValueOrDefault(s.Type, s.Type.ToString())));

    private ActionStep? Current => _list.SelectedItem is ListBoxItem { Tag: ActionStep s } ? s : null;

    private void Rebuild(ActionStep? select = null)
    {
        _list.Items.Clear();
        foreach (var s in _steps) _list.Items.Add(Kit.Item(Caption(s), s));
        _status.Text = $"عدد الخطوات: {_steps.Count} • الفحص لا ينفّذ الإجراءات.";
        Kit.Select(_list, o => o == select);
        if (_steps.Count == 0) BuildProps();
    }

    private string Describe(string key, string v) => key switch
    {
        "TableId" => _d.Table(v)?.ToString() ?? v,
        "Values" => "قيم مخصّصة",
        "ScreenId" => _d.Screen(v)?.ToString() ?? v,
        "FormId" => _d.Form(v)?.ToString() ?? v,
        "ReportId" => _d.Report(v)?.ToString() ?? v,
        "WorkflowId" => _d.Workflow(v)?.ToString() ?? v,
        _ => v
    };

    private void Add()
    {
        var groups = new[] {
            ("بيانات", new[] { ActionType.Add, ActionType.Edit, ActionType.Save, ActionType.Delete, ActionType.Duplicate, ActionType.Archive, ActionType.Restore, ActionType.SetField, ActionType.ChangeStatus, ActionType.BulkUpdate, ActionType.SetVariable, ActionType.Search, ActionType.Filter, ActionType.Refresh }),
            ("تنقل", new[] { ActionType.OpenScreen, ActionType.OpenDialog, ActionType.OpenTab, ActionType.OpenForm, ActionType.OpenRecord, ActionType.CloseScreen, ActionType.NavigateBack }),
            ("ملفات", new[] { ActionType.AttachFile, ActionType.OpenAttachment, ActionType.ExportPdf, ActionType.ExportXlsx, ActionType.ExportCsv, ActionType.Print, ActionType.ImportData }),
            ("تشغيلية", new[] { ActionType.Calculate, ActionType.Validate, ActionType.Confirm, ActionType.ShowMessage, ActionType.SendNotification, ActionType.CreateTask, ActionType.AssignUser, ActionType.Approve, ActionType.Reject, ActionType.ReturnForCorrection, ActionType.Backup, ActionType.RestoreBackup, ActionType.WriteAudit, ActionType.RunWorkflow, ActionType.RunComplexOperation, ActionType.RunBlockGraph, ActionType.RunPluginFunction }) }.ToList();
        // warehouse actions are offered only in systems that contain the native warehouse module (buttons bind only to valid actions)
        if (_d.Inventory?.Enabled == true)
            groups.Add(("مخزون", new[] { ActionType.InventorySubmit, ActionType.InventoryApprove, ActionType.InventoryReject, ActionType.InventoryPost, ActionType.InventoryReverse,
                ActionType.InventoryCancel, ActionType.InventoryReopen, ActionType.InventoryLoadCount, ActionType.InventorySubmitCount, ActionType.InventoryApproveCount,
                ActionType.InventoryRejectCount, ActionType.InventoryAdjustFromCount, ActionType.InventoryItemCard, ActionType.InventoryRebuild, ActionType.InventoryIntegrityCheck }));
        var items = groups.SelectMany(g => g.Item2.Select(t => new ActionPick(t, g.Item1, ActionInfo.ArabicNames.GetValueOrDefault(t, t.ToString())))).ToList();
        if (PickAction(items) is { } pick) Insert(new ActionStep { Type = pick.Type });
    }

    private sealed record ActionPick(ActionType Type, string Group, string Label);

    private void Remove() { if (Current is { } s) { _steps.Remove(s); Rebuild(); } }
    private void Move(int d) { if (Current is { } s) { Kit.Move(_steps, s, d); Rebuild(s); } }
    private void Dup() { if (Current is { } s) { var c = s.Clone(); _steps.Insert(_steps.IndexOf(s) + 1, c); Rebuild(c); } }

    private void BuildProps()
    {
        _props.Children.Clear();
        if (Current is not { } s) { _props.Children.Add(Ui.Text(_steps.Count == 0 ? "لا توجد إجراءات. اضغط «＋ إجراء»." : "اختر إجراءً لتعديل خصائصه.", 13, muted: true)); return; }
        _props.Children.Add(Ui.Text(ActionInfo.ArabicNames.GetValueOrDefault(s.Type, s.Type.ToString()), 16, bold: true));
        var table = s.P("TableId") is { } tid ? _d.Table(tid) : _table;
        if (Help(s.Type) is { } hint) _props.Children.Add(Ui.Text(hint, 13, muted: true, wrap: true));
        foreach (var p in ActionParams.For(s.Type))
        {
            if (s.Type == ActionType.OpenForm && p.Key == "RecordId" && s.P("Mode") != "edit") continue;
            if (s.Type == ActionType.Edit && p.Key == "Values" && s.P("FormId") != null && s.P("Values") == null) continue;
            _props.Children.Add(Kit.Row(p.Label, Editor(s, p, table), p.Help));
        }
        if (ActionParams.For(s.Type).Count == 0 && Help(s.Type) == null) _props.Children.Add(Ui.Text("لا يحتاج هذا الإجراء إلى إعدادات.", 12, muted: true));
        var cond = new TextBox { Text = s.Condition ?? "", FlowDirection = FlowDirection.LeftToRight };
        cond.TextChanged += (_, _) => { s.Condition = string.IsNullOrWhiteSpace(cond.Text) ? null : cond.Text.Trim(); Changed(s); };
        _props.Children.Add(Kit.Row("تنفيذ فقط إذا (تعبير اختياري)", cond, "مثال: [Status] = \"جديد\""));
        var stop = new CheckBox { Content = "إيقاف التسلسل عند فشل هذا الإجراء", IsChecked = s.StopOnError };
        stop.Click += (_, _) => { s.StopOnError = stop.IsChecked == true; Changed(s); };
        _props.Children.Add(stop);
    }

    private FrameworkElement Editor(ActionStep s, ParamSpec p, TableDef? table)
    {
        string? Get() => s.Params.TryGetValue(p.Key, out var v) ? v : null;
        void Set(string? v) { if (string.IsNullOrWhiteSpace(v)) s.Params.Remove(p.Key); else s.Params[p.Key] = v; Changed(s); }
        FrameworkElement Pick(IEnumerable<(string? Id, string Label)> items)
        {
            var current = Get();
            current = p.Kind switch
            {
                ParamKind.Table => _d.Table(current)?.Id ?? current,
                ParamKind.Form => _d.Form(current)?.Id ?? current,
                ParamKind.Field when current != null => table?.Field(current)?.Name ?? current,
                _ => current
            };
            var options = ActionDraft.Options(items, current, DefaultLabel(p, s, table));
            if (options.Count == 1 && p.Kind is ParamKind.Screen or ParamKind.Report or ParamKind.Workflow or ParamKind.Operation or ParamKind.Graph or ParamKind.Role or ParamKind.User)
                options[0] = new ActionOption(null, "لا توجد خيارات متاحة — الافتراضي");
            var cb = OptionsBox(options, current, p.Label);
            cb.SelectionChanged += (_, _) =>
            {
                if (cb.SelectedItem is not ActionOption choice || choice.Id == current) return;
                current = choice.Id;
                Set(current);
                if (p.Kind == ParamKind.Form && current != null && table == null && _d.Form(current) is { } form)
                    s.Params["TableId"] = form.TableId;
                if (p.Key is "TableId" or "FormId" or "Mode")
                {
                    BuildProps(); Changed(s);
                    if (ActionDraft.Check(s, _d, _table) is { } notice)
                    {
                        _status.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Warning");
                        _status.Text = notice;
                    }
                }
            };
            return Searchable(cb, options, p.Label);
        }
        switch (p.Kind)
        {
            case ParamKind.Table: return Pick(_d.Tables.Select(t => ((string?)t.Id, t.ToString())));
            case ParamKind.Field: return Pick((table?.OrderedFields ?? []).Where(f => p.Key != "FieldId" || f.Type is FieldType.File or FieldType.Image).Select(f => ((string?)f.Name, $"{f} · {FieldTypeInfo.ArabicNames.GetValueOrDefault(f.Type)}")));
            case ParamKind.Form: return Pick(ActionDraft.Forms(_d, table));
            case ParamKind.Screen: return Pick(_d.Screens.Select(x => ((string?)x.Id, x.ToString())));
            case ParamKind.Report: return Pick(_d.Reports.Select(x => ((string?)x.Id, x.ToString())));
            case ParamKind.Workflow: return Pick(_d.Workflows.Select(x => ((string?)x.Id, x.ToString())));
            case ParamKind.Operation: return Pick(_d.ComplexOperations.Where(o => o.Status == OperationStatus.Published).Select(o => ((string?)o.OperationId, o.Name)));
            case ParamKind.Graph: return Pick(_d.BlockGraphs.Select(x => ((string?)x.Id, x.ToString())));
            case ParamKind.Component: return Pick(_components.Select(x => ((string?)x, x)));
            case ParamKind.Role: return Pick(_roles.Select(x => ((string?)x, x)));
            case ParamKind.User: return Pick(_users.Select(x => ((string?)x, x)));
            case ParamKind.Choice: return Pick((p.Choices ?? []).Select(x => ((string?)x, x switch { "new" => "سجل جديد", "edit" => "تعديل السجل", "info" => "معلومات", "error" => "خطأ", _ => x })));
            case ParamKind.Bool:
                var confirm = p.Key == "Confirm" && s.Type is ActionType.Delete or ActionType.InventoryPost or ActionType.InventoryReverse;
                var cb = new CheckBox { IsChecked = confirm ? Get() != "false" : Get() is "true" or "True" or "1" };
                cb.Click += (_, _) => Set(cb.IsChecked == true ? "true" : confirm ? "false" : null);
                return cb;
            default:
                var tb = new TextBox { Text = Get() ?? "", AcceptsReturn = p.Kind == ParamKind.Multiline, MinHeight = p.Kind == ParamKind.Multiline ? 70 : 34, MaxHeight = p.Kind == ParamKind.Multiline ? 240 : double.PositiveInfinity, TextWrapping = TextWrapping.Wrap };
                if (p.Kind == ParamKind.Expression || p.Key == "Values") tb.FlowDirection = Get()?.StartsWith('=') == true || p.Key == "Values" ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
                tb.TextChanged += (_, _) => Set(tb.Text.Trim());
                if (p.Key == "Values") return ValuesEditor(tb, table);
                return tb;
        }
    }
}
