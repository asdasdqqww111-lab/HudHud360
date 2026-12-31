using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Operations;

/// <summary>Answers of the "new button" wizard. Every field maps to a real ActionStep parameter the runtime actually reads (see ActionParams catalog / ActionEngine).</summary>
public sealed class OperationButtonSpec
{
    public string ButtonName { get; set; } = "";
    public string ButtonText { get; set; } = "";
    /// <summary>run-operation | open-screen | close-screen | add-record | edit-record | delete-record | search | set-variable | validate | show-message | export-excel | print</summary>
    public string ActionChoiceId { get; set; } = "run-operation";
    public string? OperationId { get; set; }
    public string? OperationArgs { get; set; } // lines: InputName = expression
    public bool ShowResult { get; set; } = true;
    public string? TargetScreenId { get; set; }
    public string? TableId { get; set; }
    public string? Field { get; set; }
    public string? ValueExpression { get; set; }
    public string? ConditionExpression { get; set; }
    public string? Message { get; set; }
    public double X { get; set; } = 40;
    public double Y { get; set; } = 120;
}

public static class OperationButtonBuilder
{
    public static readonly IReadOnlyList<(string Id, string Label)> ActionChoices =
    [
        ("run-operation", "تشغيل عملية معقدة"),
        ("open-screen", "فتح شاشة"),
        ("close-screen", "إغلاق الشاشة"),
        ("add-record", "إضافة سجل"),
        ("edit-record", "تعديل سجل"),
        ("delete-record", "حذف سجل (بتأكيد)"),
        ("search", "بحث / تصفية"),
        ("set-variable", "تنفيذ معادلة وتعيين متغير"),
        ("validate", "التحقق من البيانات"),
        ("show-message", "عرض رسالة"),
        ("export-excel", "تصدير Excel"),
        ("print", "طباعة"),
    ];

    /// <summary>Builds the Click action sequence for the chosen understandable action (+ optional follow-up message).</summary>
    public static List<ActionStep> BuildActions(OperationButtonSpec spec)
    {
        var steps = new List<ActionStep>();
        var main = spec.ActionChoiceId switch
        {
            "open-screen" => new ActionStep { Type = ActionType.OpenScreen, Params = P(("ScreenId", spec.TargetScreenId)) },
            "close-screen" => new ActionStep { Type = ActionType.CloseScreen },
            "add-record" => new ActionStep { Type = ActionType.Add, Params = P(("TableId", spec.TableId)) },
            "edit-record" => new ActionStep { Type = ActionType.Edit, Params = P(("TableId", spec.TableId)) },
            "delete-record" => new ActionStep { Type = ActionType.Delete, Params = P(("TableId", spec.TableId), ("Confirm", "true")) },
            "search" => new ActionStep { Type = ActionType.Search, Params = P(("TableId", spec.TableId)) },
            "set-variable" => new ActionStep { Type = ActionType.SetVariable, Params = P(("Name", spec.Field), ("Value", spec.ValueExpression)) },
            "validate" => new ActionStep { Type = ActionType.Validate, Params = P(("TableId", spec.TableId)) },
            "show-message" => new ActionStep { Type = ActionType.ShowMessage, Params = P(("Message", string.IsNullOrWhiteSpace(spec.Message) ? spec.ButtonText : spec.Message), ("Kind", "info")) },
            "export-excel" => new ActionStep { Type = ActionType.ExportXlsx, Params = P(("TableId", spec.TableId)) },
            "print" => new ActionStep { Type = ActionType.Print, Params = P(("TableId", spec.TableId)) },
            _ => RunOperation(spec)
        };
        if (!string.IsNullOrWhiteSpace(spec.ConditionExpression)) main.Condition = spec.ConditionExpression.Trim();
        steps.Add(main);
        if (!string.IsNullOrWhiteSpace(spec.Message) && spec.ActionChoiceId != "show-message")
            steps.Add(new ActionStep { Type = ActionType.ShowMessage, Params = P(("Title", spec.ButtonText), ("Message", spec.Message), ("Kind", "info")) });
        return steps;
    }

    private static ActionStep RunOperation(OperationButtonSpec spec)
    {
        var step = new ActionStep { Type = ActionType.RunComplexOperation };
        if (!string.IsNullOrWhiteSpace(spec.OperationId)) step.Params["OperationId"] = spec.OperationId!;
        if (!string.IsNullOrWhiteSpace(spec.OperationArgs)) step.Params["Args"] = spec.OperationArgs!;
        if (spec.ShowResult) step.Params["ShowResult"] = "true";
        step.Params["Refresh"] = "true";
        return step;
    }

    private static Dictionary<string, string> P(params (string Key, string? Value)[] pairs)
    {
        var dict = new Dictionary<string, string>();
        foreach (var (key, value) in pairs)
            if (!string.IsNullOrWhiteSpace(value)) dict[key] = value!;
        return dict;
    }

    /// <summary>Creates a real Button component ready to add to a screen (Click sequence per the spec).</summary>
    public static ComponentDef BuildButton(OperationButtonSpec spec)
    {
        var component = new ComponentDef
        {
            Type = ComponentType.Button,
            Name = string.IsNullOrWhiteSpace(spec.ButtonName) ? "Button1" : spec.ButtonName.Trim(),
            Text = string.IsNullOrWhiteSpace(spec.ButtonText) ? spec.ButtonName : spec.ButtonText.Trim(),
            X = spec.X, Y = spec.Y, Width = 190, Height = 44
        };
        component.Events["Click"] = BuildActions(spec);
        return component;
    }

    /// <summary>Arabic validation errors for the button wizard answers.</summary>
    public static IReadOnlyList<string> Validate(OperationButtonSpec spec)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(spec.ButtonText) && string.IsNullOrWhiteSpace(spec.ButtonName)) errors.Add("اكتب نص الزر.");
        switch (spec.ActionChoiceId)
        {
            case "run-operation" when string.IsNullOrWhiteSpace(spec.OperationId):
                errors.Add("اختر العملية المنشورة التي سينفّذها الزر."); break;
            case "open-screen" when string.IsNullOrWhiteSpace(spec.TargetScreenId):
                errors.Add("اختر الشاشة المراد فتحها."); break;
            case "set-variable":
                if (string.IsNullOrWhiteSpace(spec.Field)) errors.Add("حدد اسم المتغير.");
                if (string.IsNullOrWhiteSpace(spec.ValueExpression)) errors.Add("اكتب قيمة/معادلة المتغير.");
                break;
        }
        return errors;
    }
}
