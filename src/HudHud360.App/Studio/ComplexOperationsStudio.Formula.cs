using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;

namespace HudHud360.App.Studio;

public sealed partial class ComplexOperationsStudio
{
    private static string? FormulaError(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;
        try { HudHudExpressionLanguage.Check(expression); return null; }
        catch (HudHudException ex) { return ex.UserMessage; }
    }

    private void Functions() => Formula("", "مكتبة الدوال • جرّب الصياغة وانسخها إلى المحرر", scratch: true);

    private static TreeViewItem Syntax(ExprNode node)
    {
        var item = new TreeViewItem { IsExpanded = true };
        switch (node)
        {
            case CallNode call:
                item.Header = call.Name + "(…)";
                foreach (var argument in call.Args) item.Items.Add(Syntax(argument));
                break;
            case UnaryNode unary: item.Header = unary.Op; item.Items.Add(Syntax(unary.Operand)); break;
            case BinaryNode binary: item.Header = binary.Op; item.Items.Add(Syntax(binary.Left)); item.Items.Add(Syntax(binary.Right)); break;
            case VariableNode variable: item.Header = $"[{variable.Name}]"; break;
            case LiteralNode literal: item.Header = Json.Serialize(literal.Value, false); break;
        }
        return item;
    }

    private string? Formula(string value, string title, bool scratch = false)
    {
        var dlg = new HhWindow("محرر المعادلات • " + title, 880, 690, true);
        var input = new TextBox { Text = value, Height = 100, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            FlowDirection = FlowDirection.LeftToRight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        input.CaretIndex = value.Length;
        var report = Ui.Text("", 13, wrap: true); Kit.LiveStatus(report);
        var functions = new ListBox { MaxHeight = 225 };
        foreach (var (name, help) in ExpressionFunctions.All) functions.Items.Add(Kit.Item(name + "  •  " + help, name, help));
        var tree = new TreeView { MaxHeight = 230, FlowDirection = FlowDirection.LeftToRight };
        void Insert(string token, bool wrap = false)
        {
            int pos = input.SelectionStart;
            var text = wrap ? token + "(" + input.SelectedText + ")" : token;
            input.SelectedText = text; input.Select(pos + text.Length - (wrap ? 1 : 0), 0); input.Focus();
        }
        void Function()
        {
            if (functions.SelectedItem is ListBoxItem { Tag: string name }) Insert(name, true);
            else report.Text = "اختر دالة من القائمة أولاً";
        }
        functions.MouseDoubleClick += (_, _) => Function();
        var keys = new WrapPanel { FlowDirection = FlowDirection.LeftToRight };
        foreach (var symbol in new[] { "( )", ",", "+", "-", "*", "/", "%", "^", "=", "!=", ">", "<", ">=", "<=", "&", "AND", "OR", "TRUE", "FALSE", "NULL" })
        {
            var b = Ui.Btn(symbol, () => { if (symbol == "( )") Insert("", true); else Insert(" " + symbol + " "); });
            b.Margin = new Thickness(2); b.Padding = new Thickness(8, 3, 8, 3); keys.Children.Add(b);
        }
        var names = (Current == null ? Enumerable.Empty<string>() : Names(Current)).Concat(["Item", "Index", "Error"]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var variables = Kit.Tools(Ui.Btn("متغير", () =>
        {
            if (Ui.Choose("مرجع متغير", "اختر متغيراً متاحاً في نطاق العقدة", names) is { } name) Insert($"[{name}]");
        }), Ui.Btn("حقل من سجل", () =>
        {
            var root = Ui.Choose("مصدر السجل", "متغير نتيجة القراءة أو Item ضمن التحويل", names);
            if (root == null) return;
            var t = Ui.Choose("مصدر الحقل", "الجدول", _w.Design.Tables, t => t.DisplayName);
            if (t == null) return;
            var fields = Fields(t).Select(f => f.Name).Prepend(Domain.Data.SystemColumns.Id);
            if (Ui.Choose("مرجع حقل", "اسم الحقل", fields) is { } key) Insert($"[{root}.{key}]");
        }), Ui.Btn("إدراج الدالة", Function), Ui.Btn("نص", () =>
        {
            if (Kit.Ask("قيمة نصية", "النص") is { } text) Insert("\"" + text.Replace("\"", "\"\"") + "\"");
        }));
        bool Check()
        {
            tree.Items.Clear();
            if (string.IsNullOrWhiteSpace(input.Text)) { report.Text = "أدخل تعبيراً أو امسح القيمة الاختيارية."; return false; }
            try
            {
                tree.Items.Add(Syntax(HudHudExpressionLanguage.Check(input.Text)));
                report.Text = "✓ صياغة صحيحة. استخدم تحقق العملية لمطابقة المتغيرات والأنواع."; return true;
            }
            catch (HudHudException ex) { report.Text = ex.UserMessage; return false; }
        }
        input.TextChanged += (_, _) => { tree.Items.Clear(); report.Text = ""; };
        var columns = new Grid(); columns.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) }); columns.ColumnDefinitions.Add(new());
        var preview = Kit.Row("شجرة التعبير بعد التحقق", tree); Grid.SetColumn(preview, 1);
        columns.Children.Add(Ui.Col(Kit.FindIn(functions, "الدوال"), functions)); columns.Children.Add(preview);
        var tools = Kit.Tools(Ui.Btn("تحقق", () => Check()), Ui.Btn("تراجع", () => input.Undo()), Ui.Btn("مسح", input.Clear),
            Ui.Btn(scratch ? "تحديد للنسخ" : "اعتماد", () =>
            {
                if (scratch) { input.Focus(); input.SelectAll(); }
                else if (string.IsNullOrWhiteSpace(input.Text) || Check()) dlg.DialogResult = true;
            }, "Hh.PrimaryButton"), Ui.Btn("إغلاق", () => dlg.DialogResult = false));
        var body = Ui.Col(Kit.Row("HudHud Expression Language • حدّد جزءاً من المعادلة لإحاطته بدالة أو قوسين", input), keys, variables, columns, report, tools);
        body.Margin = new Thickness(15); dlg.Content = Kit.Scroll(body);
        if (value.Length > 0) Check();
        return dlg.ShowDialog() == true ? input.Text.Trim() : null;
    }
}
