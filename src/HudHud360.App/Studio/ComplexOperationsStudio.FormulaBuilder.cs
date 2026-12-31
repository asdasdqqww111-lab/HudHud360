using System.Windows;
using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.App.Studio;

/// <summary>Visual formula builder: field + operation + value (+ optional extra condition) → safe expression, with live preview on sample defaults and full syntax checking. Advanced text editing stays available via the existing ƒx editor.</summary>
public sealed partial class ComplexOperationsStudio
{
    private string? VisualFormulaBuilder(string current, string title)
    {
        var dlg = new HhWindow("منشئ المعادلات المرئي • " + title, 780, 660, true);
        var op = Current;
        var names = op is null ? new List<string>() : Names(op).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static ComboBox EditableCombo(IEnumerable<string> items, string text = "")
        {
            var combo = new ComboBox { IsEditable = true, Text = text };
            foreach (var item in items) combo.Items.Add(item);
            return combo;
        }

        var fieldCombo = EditableCombo(names);
        AutomationProperties.SetName(fieldCombo, "حقل أو متغير المعادلة");
        var valueFieldCombo = EditableCombo(names);
        var valueBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
        var value2Box = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
        var valueIsField = new CheckBox { Content = "القيمة من حقل/متغير آخر", ToolTip = "عند التحديد تُستخدم القيمة كمرجع [حقل] لا كنص حرفي" };
        var opCombo = new ComboBox();
        var opChoices = new (string Label, string Token)[]
        {
            ("＋ جمع", "+"), ("− طرح", "-"), ("× ضرب", "*"), ("÷ قسمة", "/"), ("٪ باقي القسمة", "%"), ("^ أس", "^"),
            ("يساوي =", "="), ("لا يساوي ≠", "!="), ("أكبر من >", ">"), ("أصغر من <", "<"),
            ("أكبر من أو يساوي ≥", ">="), ("أصغر من أو يساوي ≤", "<="),
            ("يحتوي على", "CONTAINS"), ("يبدأ بـ", "STARTSWITH"), ("ينتهي بـ", "ENDSWITH"),
            ("فارغ", "ISEMPTY"), ("غير فارغ", "ISNOTEMPTY"), ("بين قيمتين", "BETWEEN"), ("ضمن قائمة", "IN")
        };
        foreach (var (label, _) in opChoices) opCombo.Items.Add(label);
        opCombo.SelectedIndex = 2;
        AutomationProperties.SetName(opCombo, "عملية المعادلة");

        var extraCheck = new CheckBox { Content = "أضف شرطًا إضافيًا لهذه المعادلة/الشرط" };
        var logicCombo = new ComboBox { Items = { "AND (وكلاهما)", "OR (أحدهما على الأقل)" }, SelectedIndex = 0 };
        var field2Combo = EditableCombo(names);
        var op2Combo = new ComboBox();
        var compareChoices = new (string Label, CompareOp Op)[]
        {
            ("يساوي", CompareOp.Equals), ("لا يساوي", CompareOp.NotEquals), ("أكبر من", CompareOp.GreaterThan),
            ("أكبر من أو يساوي", CompareOp.GreaterOrEqual), ("أصغر من", CompareOp.LessThan), ("أصغر من أو يساوي", CompareOp.LessOrEqual),
            ("يحتوي على", CompareOp.Contains), ("فارغ", CompareOp.IsEmpty), ("غير فارغ", CompareOp.IsNotEmpty)
        };
        foreach (var (label, _) in compareChoices) op2Combo.Items.Add(label);
        op2Combo.SelectedIndex = 0;
        var value2CondBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };

        var resultBox = new TextBox
        {
            Text = current, AcceptsReturn = false, MinHeight = 40, TextWrapping = TextWrapping.Wrap,
            FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI")
        };
        AutomationProperties.SetName(resultBox, "المعادلة الناتجة");
        var preview = Ui.Text("", 13, wrap: true);
        Kit.LiveStatus(preview);

        string Left() => ConditionExpression.FieldRef(fieldCombo.Text ?? "");
        string Right(string text, bool isField) => isField ? ConditionExpression.FieldRef(text) : ConditionExpression.Literal(text);

        string BuildExpression()
        {
            if (string.IsNullOrWhiteSpace(fieldCombo.Text)) return "";
            var token = opChoices[opCombo.SelectedIndex].Token;
            var left = Left();
            var right = Right(valueIsField.IsChecked == true ? valueFieldCombo.Text : valueBox.Text, valueIsField.IsChecked == true);
            var expr = token switch
            {
                "CONTAINS" or "STARTSWITH" or "ENDSWITH" => $"{token}({left}, {right})",
                "ISEMPTY" or "ISNOTEMPTY" => $"{token}({left})",
                "BETWEEN" => $"BETWEEN({left}, {ConditionExpression.Literal(valueBox.Text)}, {ConditionExpression.Literal(value2Box.Text)})",
                "IN" => "IN(" + left + InSuffix(valueBox.Text) + ")",
                _ => $"{left} {token} {right}"
            };
            if (extraCheck.IsChecked == true && !string.IsNullOrWhiteSpace(field2Combo.Text))
            {
                var op2 = compareChoices[op2Combo.SelectedIndex].Op;
                var needsValue = op2 is not (CompareOp.IsEmpty or CompareOp.IsNotEmpty);
                var cond = ConditionExpression.ToExpression(ConditionNode.Compare(
                    (field2Combo.Text ?? "").Trim('[' , ']'), op2, needsValue ? value2CondBox.Text : null));
                if (!string.IsNullOrWhiteSpace(cond))
                    expr = $"{(logicCombo.SelectedIndex == 1 ? "OR" : "AND")}({expr}, {cond})";
            }
            return expr;
        }

        static string InSuffix(string text)
        {
            var parts = text.Split([',', '\n', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? "" : ", " + string.Join(", ", parts.Select(ConditionExpression.Literal));
        }

        void UpdatePreview()
        {
            var expr = resultBox.Text.Trim();
            if (expr.Length == 0) { preview.Text = "اختر حقلًا وعملية وقيمة لبناء المعادلة."; return; }
            var scope = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (op is not null)
                foreach (var v in op.Variables.Where(v => !string.IsNullOrWhiteSpace(v.Default)))
                {
                    try { scope[v.Name] = HudHudExpressionLanguage.Evaluate(v.Default, new Dictionary<string, object?>()); }
                    catch (Exception) { /* default is an expression needing runtime values — preview just skips it */ }
                }
            try
            {
                var value = HudHudExpressionLanguage.Evaluate(expr, scope);
                preview.Text = scope.Count > 0
                    ? $"✓ صياغة صحيحة. معاينة بالقيم الافتراضية: {Json.Serialize(value, false)}"
                    : "✓ صياغة صحيحة. (لا قيم افتراضية للمعاينة العددية هنا — ستُحسب عند التنفيذ.)";
            }
            catch (HudHudException ex) { preview.Text = "✗ " + ex.UserMessage; }
            catch (Exception) { preview.Text = "✗ تعذر تقييم المعادلة بالقيم الحالية. تحقق من الأسماء والقيم."; }
        }

        void Rebuild()
        {
            var built = BuildExpression();
            if (built.Length > 0) resultBox.Text = built;
            UpdatePreview();
        }

        foreach (var control in new Control[] { fieldCombo, opCombo, valueBox, value2Box, valueFieldCombo, field2Combo, op2Combo, value2CondBox })
        {
            if (control is ComboBox combo) combo.SelectionChanged += (_, _) => Rebuild();
            if (control is TextBox box) box.TextChanged += (_, _) => Rebuild();
        }
        valueIsField.Click += (_, _) => { valueFieldCombo.IsEnabled = valueIsField.IsChecked == true; valueBox.IsEnabled = valueIsField.IsChecked != true; Rebuild(); };
        valueFieldCombo.IsEnabled = false;
        DependencyPropertyDescriptor.FromProperty(ComboBox.TextProperty, typeof(ComboBox))?.AddValueChanged(valueFieldCombo, (_, _) => { if (valueIsField.IsChecked == true) Rebuild(); });
        extraCheck.Click += (_, _) => Rebuild();
        logicCombo.SelectionChanged += (_, _) => Rebuild();
        resultBox.TextChanged += (_, _) => UpdatePreview();

        static Dictionary<string, Type>? SchemaOf(ComplexOperation? operation)
        {
            if (operation is null) return null;
            var schema = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in operation.Variables)
                schema[v.Name] = v.Type switch
                {
                    T.Decimal => typeof(decimal), T.Integer => typeof(long), T.Double => typeof(double),
                    T.String => typeof(string), T.Boolean => typeof(bool),
                    T.Date or T.DateTime => typeof(DateTime), T.Guid => typeof(Guid), _ => typeof(object)
                };
            foreach (var n in operation.Nodes)
                if (!string.IsNullOrWhiteSpace(n.Target)) schema.TryAdd(n.Target, typeof(object));
            schema.TryAdd("Error", typeof(string));
            return schema;
        }

        var body = Ui.Col(
            Ui.Text("ابنِ المعادلة بصريًا: اختر الحقل والعملية والقيمة — تُبنى الصيغة الصحيحة تلقائيًا، مع معاينة فورية. يمكنك تعديل الصيغة يدويًا في الحقل بالأسفل.", Sz(13), wrap: true),
            Kit.Row("1) الحقل / المتغير", fieldCombo),
            Kit.Row("2) العملية", opCombo),
            Kit.Row("3) القيمة", Ui.Col(valueBox, valueIsField, valueFieldCombo), "رقم أو TRUE/FALSE أو نص (سيُقتبس آمنًا) — وللقائمة افصل بفاصلة، ولـ«بين» اكتب الحد الثاني بالأسفل."),
            Kit.Row("الحد الثاني (لعملية «بين» فقط)", value2Box),
            Kit.Row("شرط إضافي (اختياري)", Ui.Col(extraCheck, Kit.Row("الربط", logicCombo, "AND تعني تحقق الكل، OR تعني تحقق أحدهما"), field2Combo, op2Combo, value2CondBox)),
            Kit.Row("المعادلة الناتجة", resultBox),
            preview,
            Kit.Tools(
                Ui.Btn("اعتماد المعادلة", () =>
                {
                    var expr = resultBox.Text.Trim();
                    if (expr.Length == 0) { preview.Text = "المعادلة فارغة."; return; }
                    try
                    {
                        HudHudExpressionLanguage.Check(expr, SchemaOf(op));
                        dlg.DialogResult = true;
                    }
                    catch (HudHudException ex) { preview.Text = "✗ " + ex.UserMessage; }
                }, "Hh.PrimaryButton"),
                Ui.Btn("المحرر المتقدم ƒx", () =>
                {
                    if (Formula(resultBox.Text.Trim(), title) is { } edited) resultBox.Text = edited;
                }, tooltip: "محرر المعادلات النصي الكامل مع شجرة التعبير والدوال"),
                Ui.Btn("إلغاء", () => dlg.DialogResult = false)));
        body.Margin = new Thickness(14);
        dlg.Content = Kit.Scroll(body);
        UpdatePreview();
        return dlg.ShowDialog() == true ? resultBox.Text.Trim() : null;
    }
}
