using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Operations;

public enum WizardStepKind { Compute, ValidateStep, Condition, ReadTable, SaveRecord, ExportExcel, Word, Presentation }
public enum WizardOutputKind { ReturnValue, EndOnly, ExportExcel, WordDocument, Presentation }

public sealed class WizardInputSpec
{
    public string Name { get; set; } = "";
    public OperationType Type { get; set; } = T.Decimal;
    public bool Required { get; set; } = true;
    public string Default { get; set; } = ""; // expression
    public string Choices { get; set; } = ""; // Enum only: members separated by |
    public string Description { get; set; } = "";
}

public sealed class WizardLogicStep
{
    public WizardStepKind Kind { get; set; } = WizardStepKind.Compute;
    public string Name { get; set; } = "";
    /// <summary>Raw expression (compute/validate/condition/read-as-id). When empty for validate/condition, built from Field/Operator/Value.</summary>
    public string Expression { get; set; } = "";
    /// <summary>Result variable for compute/read/office steps. Auto-generated when empty.</summary>
    public string TargetVariable { get; set; } = "";
    public string TableId { get; set; } = "";
    public string Field { get; set; } = "";
    public string Value { get; set; } = "";      // save value expression / comparison value / alternate return value
    public string Value2 { get; set; } = "";     // between upper bound
    /// <summary>Condition steps only: expression returned on the false branch (default "false").</summary>
    public string AlternateExpression { get; set; } = "";
    public CompareOp Operator { get; set; } = CompareOp.Equals;
    public string WordTemplate { get; set; } = "";
    public string WordTitle { get; set; } = "";
    public List<(string Title, string Bullets)> Slides { get; set; } = [];
}

public sealed class OperationWizardSpec
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "عام";
    public List<WizardInputSpec> Inputs { get; set; } = [];
    public List<WizardLogicStep> Logic { get; set; } = [];
    public WizardOutputKind Output { get; set; } = WizardOutputKind.ReturnValue;
    public string OutputExpression { get; set; } = "";
    public string OutputTableId { get; set; } = "";
    public string WordTemplate { get; set; } = "";
    public string WordTitle { get; set; } = "";
    public string PresentationTitle { get; set; } = "";
    public List<(string Title, string Bullets)> Slides { get; set; } = [];
    // Stage 3 (screen) data — consumed by the studio UI, not by Build.
    public bool CreateScreen { get; set; }
    public string ScreenName { get; set; } = "";
    public string ExistingScreenId { get; set; } = "";
    public bool CreateButton { get; set; }
    public string ButtonText { get; set; } = "";
    public bool ButtonShowResult { get; set; } = true;
}

/// <summary>Guided builder: turns the 7-stage wizard answers into a real, engine-valid operation definition. No logic is invented beyond what the user specified; outputs are the literal steps chosen.</summary>
public static class OperationWizard
{
    public const int StageCount = 7;
    private static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
    private static bool ValidName(string? key) => !Blank(key) && key!.Length <= 128 && key.Trim() == key && key.IndexOfAny(['.', '[', ']']) < 0;

    public static string StageTitle(int stage) => stage switch
    {
        1 => "تعريف العملية", 2 => "المدخلات", 3 => "تصميم الواجهة", 4 => "بناء المنطق",
        5 => "المخرجات", 6 => "الاختبار", 7 => "الاعتماد والحفظ", _ => ""
    };

    /// <summary>Arabic validation errors for one wizard stage (empty when the stage is complete enough to proceed).</summary>
    public static IReadOnlyList<string> ValidateStage(OperationWizardSpec spec, int stage)
    {
        var errors = new List<string>();
        switch (stage)
        {
            case 1:
                if (Blank(spec.Name)) errors.Add("اكتب اسم العملية.");
                break;
            case 2:
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var input in spec.Inputs)
                {
                    if (!ValidName(input.Name)) { errors.Add($"اسم مدخل غير صالح: «{input.Name}». استخدم اسمًا بلا . أو [ ] وبلا مسافات في الطرفين."); continue; }
                    if (!seen.Add(input.Name)) errors.Add($"المدخل «{input.Name}» مكرر.");
                if (input.Type == T.Enum && (input.Choices ?? "").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Length == 0)
                    errors.Add($"المدخل «{input.Name}» من نوع قائمة بلا خيارات. اكتب الخيارات مفصولة بـ |.");
                }
                break;
            }
            case 3:
                if (spec.CreateScreen && Blank(spec.ScreenName)) errors.Add("اكتب اسم الشاشة الجديدة أو اختر «بدون شاشة».");
                break;
            case 4:
                foreach (var step in spec.Logic) errors.AddRange(ValidateStep(step));
                break;
            case 5:
                switch (spec.Output)
                {
                    case WizardOutputKind.ExportExcel when Blank(spec.OutputTableId):
                        errors.Add("اختر الجدول المراد تصديره إلى Excel."); break;
                    case WizardOutputKind.WordDocument when Blank(spec.WordTemplate):
                        errors.Add("اكتب نص قالب مستند Word (يمكن استخدام {اسم_متغير} للدمج)."); break;
                    case WizardOutputKind.Presentation when spec.Slides.Count == 0:
                        errors.Add("أضف شريحة واحدة على الأقل للعرض التقديمي."); break;
                }
                break;
        }
        return errors;
    }

    private static IEnumerable<string> ValidateStep(WizardLogicStep step)
    {
        var label = Blank(step.Name) ? step.Kind.ToString() : step.Name;
        switch (step.Kind)
        {
            case WizardStepKind.Compute:
                if (Blank(step.Expression)) yield return $"خطوة الحساب «{label}» تحتاج معادلة.";
                break;
            case WizardStepKind.ValidateStep:
            case WizardStepKind.Condition:
                if (Blank(step.Expression) && Blank(step.Field)) yield return $"خطوة «{label}» تحتاج تعبيرًا أو حقلًا ومقارنة.";
                break;
            case WizardStepKind.ReadTable:
                if (Blank(step.TableId)) yield return $"خطوة القراءة «{label}» تحتاج جدولًا.";
                break;
            case WizardStepKind.SaveRecord:
                if (Blank(step.TableId)) yield return $"خطوة الحفظ «{label}» تحتاج جدولًا.";
                if (Blank(step.Field)) yield return $"خطوة الحفظ «{label}» تحتاج حقلًا.";
                if (Blank(step.Value)) yield return $"خطوة الحفظ «{label}» تحتاج قيمة/معادلة للحقل.";
                break;
            case WizardStepKind.ExportExcel:
                if (Blank(step.TableId)) yield return $"خطوة تصدير Excel «{label}» تحتاج جدولًا.";
                break;
            case WizardStepKind.Word:
                if (Blank(step.WordTemplate)) yield return $"خطوة Word «{label}» تحتاج نص القالب.";
                break;
            case WizardStepKind.Presentation:
                if (step.Slides.Count == 0) yield return $"خطوة PowerPoint «{label}» تحتاج شريحة واحدة على الأقل.";
                break;
        }
        if (!Blank(step.TargetVariable) && !ValidName(step.TargetVariable))
            yield return $"اسم متغير النتيجة في «{label}» غير صالح.";
    }

    public static IReadOnlyList<string> ValidateSpec(OperationWizardSpec spec)
    {
        var all = new List<string>();
        for (int stage = 1; stage <= 5; stage++) all.AddRange(ValidateStage(spec, stage));
        return all;
    }

    private static string EffectiveExpression(WizardLogicStep step)
    {
        if (!Blank(step.Expression)) return step.Expression.Trim();
        if (!Blank(step.Field))
        {
            var node = ConditionNode.Compare(step.Field, step.Operator, step.Value, Blank(step.Value2) ? null : step.Value2);
            return ConditionExpression.ToExpression(node) ?? "";
        }
        return "";
    }

    /// <summary>Builds the draft operation. Throws HudHudException with an Arabic message when a referenced table/field does not exist in the supplied design.</summary>
    public static ComplexOperation Build(OperationWizardSpec spec, SystemDesign? design = null)
    {
        var errors = ValidateSpec(spec);
        if (errors.Count > 0) throw new HudHudException(ErrorCategory.Validation, errors[0]);

        var variables = new List<OperationVariable>();
        foreach (var input in spec.Inputs)
            variables.Add(new OperationVariable
            {
                Name = input.Name.Trim(), Type = input.Type, Scope = S.Input,
                Nullable = !input.Required, Default = (input.Default ?? "").Trim(),
                Choices = input.Type == T.Enum ? (input.Choices ?? "").Trim() : ""
            });

        var nodes = new List<OperationNode>();
        int y = 40;
        OperationNode Add(K kind, string name, string expression = "", string target = "", string reference = "")
        {
            var node = new OperationNode
            {
                Kind = kind, Name = name, Expression = expression, Target = target, Reference = reference,
                X = 42, Y = y
            };
            y += 160;
            nodes.Add(node);
            return node;
        }

        var start = Add(K.Start, "البداية");
        OperationNode? previous = start;
        string lastTarget = "";
        bool writes = false;

        void Chain(OperationNode node)
        {
            if (previous is not null && previous.Kind is not (K.End or K.Return or K.Stop)) previous.Next = node.Id;
            previous = node;
        }

        int index = 0;
        foreach (var step in spec.Logic)
        {
            index++;
            var name = Blank(step.Name) ? DefaultStepName(step.Kind, index) : step.Name.Trim();
            switch (step.Kind)
            {
                case WizardStepKind.Compute:
                {
                    var target = Blank(step.TargetVariable) ? $"Result{index}" : step.TargetVariable.Trim();
                    Chain(Add(K.Set, name, (step.Expression ?? "").Trim(), target));
                    lastTarget = target;
                    break;
                }
                case WizardStepKind.ValidateStep:
                    Chain(Add(K.Validate, name, EffectiveExpression(step)));
                    break;
                case WizardStepKind.Condition:
                {
                    var expr = EffectiveExpression(step);
                    var ifNode = Add(K.If, name, expr);
                    Chain(ifNode);
                    // False branch: a dedicated return so the choice is explicit in the flow, never hidden.
                    var alt = new OperationNode
                    {
                        Kind = K.Return, Name = $"بدون تحقق «{name}»",
                        Expression = Blank(step.AlternateExpression) ? "false" : step.AlternateExpression.Trim(),
                        X = 360, Y = ifNode.Y
                    };
                    nodes.Add(alt);
                    ifNode.Alternate = alt.Id;
                    break;
                }
                case WizardStepKind.ReadTable:
                {
                    var table = RequireTable(design, step.TableId, name);
                    var target = Blank(step.TargetVariable) ? $"Rows{index}" : step.TargetVariable.Trim();
                    Chain(Add(K.Read, name, (step.Expression ?? "").Trim(), target, table.Id));
                    lastTarget = target;
                    break;
                }
                case WizardStepKind.SaveRecord:
                {
                    var table = RequireTable(design, step.TableId, name);
                    RequireWritableField(table, step.Field, name);
                    var node = Add(K.Create, name, "", "", table.Id);
                    node.Bindings[(step.Field ?? "").Trim()] = (step.Value ?? "").Trim();
                    Chain(node);
                    writes = true;
                    break;
                }
                case WizardStepKind.ExportExcel:
                {
                    var table = RequireTable(design, step.TableId, name);
                    var target = Blank(step.TargetVariable) ? $"ExcelFile{index}" : step.TargetVariable.Trim();
                    Chain(Add(K.ExportExcel, name, "", target, table.Id));
                    lastTarget = target;
                    break;
                }
                case WizardStepKind.Word:
                {
                    var target = Blank(step.TargetVariable) ? $"WordFile{index}" : step.TargetVariable.Trim();
                    var node = Add(K.CreateWord, name, "", target);
                    node.Bindings["Title"] = ConditionExpression.Literal(Blank(step.WordTitle) ? name : step.WordTitle.Trim());
                    node.Bindings["Body"] = ConditionExpression.Literal(step.WordTemplate);
                    Chain(node);
                    lastTarget = target;
                    break;
                }
                case WizardStepKind.Presentation:
                {
                    var target = Blank(step.TargetVariable) ? $"PresentationFile{index}" : step.TargetVariable.Trim();
                    var node = Add(K.CreatePresentation, name, "", target);
                    node.Bindings["Title"] = ConditionExpression.Literal(Blank(step.WordTitle) ? name : step.WordTitle.Trim());
                    foreach (var (title, bullets) in step.Slides) node.Bindings[title] = ConditionExpression.Literal(bullets);
                    Chain(node);
                    lastTarget = target;
                    break;
                }
            }
        }

        switch (spec.Output)
        {
            case WizardOutputKind.ReturnValue:
            {
                var expr = !Blank(spec.OutputExpression) ? spec.OutputExpression.Trim()
                    : !Blank(lastTarget) ? $"[{lastTarget}]" : "true";
                Chain(Add(K.Return, "إرجاع النتيجة", expr, "Result"));
                break;
            }
            case WizardOutputKind.EndOnly:
                Chain(Add(K.End, "النهاية"));
                break;
            case WizardOutputKind.ExportExcel:
            {
                var table = RequireTable(design, spec.OutputTableId, "تصدير Excel");
                var node = Add(K.ExportExcel, "تصدير Excel", "", "ExcelFile", table.Id);
                Chain(node);
                Chain(Add(K.Return, "إرجاع مسار الملف", "[ExcelFile]", "Result"));
                break;
            }
            case WizardOutputKind.WordDocument:
            {
                var node = Add(K.CreateWord, "إنشاء مستند Word", "", "WordFile");
                node.Bindings["Title"] = ConditionExpression.Literal(Blank(spec.WordTitle) ? spec.Name : spec.WordTitle.Trim());
                node.Bindings["Body"] = ConditionExpression.Literal(spec.WordTemplate);
                Chain(node);
                Chain(Add(K.Return, "إرجاع مسار الملف", "[WordFile]", "Result"));
                break;
            }
            case WizardOutputKind.Presentation:
            {
                var node = Add(K.CreatePresentation, "إنشاء عرض PowerPoint", "", "PresentationFile");
                node.Bindings["Title"] = ConditionExpression.Literal(Blank(spec.PresentationTitle) ? spec.Name : spec.PresentationTitle.Trim());
                foreach (var (title, bullets) in spec.Slides) node.Bindings[title] = ConditionExpression.Literal(bullets);
                Chain(node);
                Chain(Add(K.Return, "إرجاع مسار الملف", "[PresentationFile]", "Result"));
                break;
            }
        }

        var op = new ComplexOperation
        {
            Name = spec.Name.Trim(),
            Description = spec.Description?.Trim() ?? "",
            Category = Blank(spec.Category) ? "عام" : spec.Category.Trim(),
            Status = OperationStatus.Draft,
            Variables = variables,
            Nodes = nodes
        };
        if (writes)
        {
            var keySource = variables.FirstOrDefault(v => v.Type == T.String)?.Name ?? variables.FirstOrDefault()?.Name;
            if (keySource is null)
            {
                variables.Insert(0, new OperationVariable { Name = "OpKey", Type = T.String, Scope = S.Local, Default = "\"wizard\"" });
                keySource = "OpKey";
            }
            op.IdempotencyKey = $"[{keySource}]";
        }
        return op;
    }

    private static string DefaultStepName(WizardStepKind kind, int index) => kind switch
    {
        WizardStepKind.Compute => $"حساب {index}",
        WizardStepKind.ValidateStep => $"تحقق {index}",
        WizardStepKind.Condition => $"شرط {index}",
        WizardStepKind.ReadTable => $"قراءة بيانات {index}",
        WizardStepKind.SaveRecord => $"حفظ سجل {index}",
        WizardStepKind.ExportExcel => $"تصدير Excel {index}",
        WizardStepKind.Word => $"مستند Word {index}",
        WizardStepKind.Presentation => $"عرض PowerPoint {index}",
        _ => $"خطوة {index}"
    };

    private static HudHud360.Domain.Data.TableDef RequireTable(SystemDesign? design, string? tableId, string stepName)
    {
        if (design is null) throw new HudHudException(ErrorCategory.Validation, $"خطوة «{stepName}»: حدد الجدول من القائمة.");
        var table = design.Table(tableId ?? "");
        return table ?? throw new HudHudException(ErrorCategory.Validation, $"خطوة «{stepName}»: الجدول «{tableId}» غير موجود في هذا النظام.");
    }

    private static void RequireWritableField(HudHud360.Domain.Data.TableDef table, string? field, string stepName)
    {
        var f = table.Field(field ?? "") ?? throw new HudHudException(ErrorCategory.Validation,
            $"خطوة «{stepName}»: الحقل «{field}» غير موجود في جدول «{table.DisplayName}».");
        if (!HudHud360.Domain.Data.FieldTypeInfo.HasColumn(f.Type) || f.Type is HudHud360.Domain.Data.FieldType.AutoNumber or HudHud360.Domain.Data.FieldType.Calculated)
            throw new HudHudException(ErrorCategory.Validation, $"خطوة «{stepName}»: الحقل «{field}» غير قابل للكتابة.");
    }
}
