using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.App.Studio;

/// <summary>Office integration wizard (§10): adds a real Word/Excel/PowerPoint step to the current operation. Generation is local (no Microsoft Office needed); files land in the system Exports folder on real runs and are only validated in previews.</summary>
public sealed partial class ComplexOperationsStudio
{
    private void OfficeWizardDialog()
    {
        if (Current is not { } op) { Ui.Info("اختر عملية أولًا من الصفحة الرئيسية — ستُضاف خطوة المستند إليها."); return; }
        if (!Editable) { Ui.Info("العملية الحالية ليست مسودة قابلة للتعديل. حوّلها لمسودة من زر «تحويل لمسودة» أولًا."); return; }
        var dlg = new HhWindow("تكامل المستندات • خطوة Word / Excel / PowerPoint جديدة", 780, 680, true);
        var kindCombo = new ComboBox { Items = { "مستند Word (.docx)", "تصدير جدول إلى Excel (.xlsx)", "عرض PowerPoint (.pptx)" }, SelectedIndex = 0 };
        AutomationProperties.SetName(kindCombo, "نوع المستند");
        var nameBox = new TextBox { MinHeight = 32 };
        var targetBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
        var titleBox = new TextBox { MinHeight = 32 };
        var bodyBox = new TextBox { AcceptsReturn = true, MinHeight = 130, TextWrapping = TextWrapping.Wrap };
        var slidesBox = new TextBox { AcceptsReturn = true, MinHeight = 110, TextWrapping = TextWrapping.Wrap };
        var tableCombo = new ComboBox();
        foreach (var t in _w.Design.Tables) tableCombo.Items.Add(TableItem(t));
        tableCombo.SelectedItem = tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        var errorText = Ui.Text("", 13, wrap: true);
        Kit.LiveStatus(errorText);

        var variableChips = new WrapPanel();
        foreach (var varName in Names(op).Take(14))
        {
            var chip = Ui.Btn("{" + varName + "}", () => bodyBox.Text += $" {{{varName}}} ", tooltip: "إدراج موضع دمج في القالب");
            chip.Margin = new Thickness(2);
            variableChips.Children.Add(chip);
        }

        void RefreshKindHint()
        {
            var kind = kindCombo.SelectedIndex;
            nameBox.Text = kind switch { 0 => "إنشاء مستند Word", 1 => "تصدير Excel", _ => "إنشاء عرض PowerPoint" };
            targetBox.Text = kind switch { 0 => "WordFile", 1 => "ExcelFile", _ => "PresentationFile" };
        }
        kindCombo.SelectionChanged += (_, _) => RefreshKindHint();
        RefreshKindHint();

        var tools = Kit.Tools(
            Ui.Btn("إضافة الخطوة إلى العملية", () =>
            {
                var kindIndex = kindCombo.SelectedIndex;
                var node = new OperationNode
                {
                    Name = string.IsNullOrWhiteSpace(nameBox.Text) ? (kindIndex switch { 0 => "مستند Word", 1 => "تصدير Excel", _ => "عرض PowerPoint" }) : nameBox.Text.Trim(),
                    Target = string.IsNullOrWhiteSpace(targetBox.Text) ? (kindIndex switch { 0 => "WordFile", 1 => "ExcelFile", _ => "PresentationFile" }) : targetBox.Text.Trim(),
                    X = 42, Y = 400
                };
                switch (kindIndex)
                {
                    case 0:
                        if (string.IsNullOrWhiteSpace(bodyBox.Text)) { errorText.Text = "اكتب نص قالب المستند (يمكن أن يحتوي مواضع مثل {CustomerName})."; return; }
                        node.Kind = K.CreateWord;
                        node.Bindings["Title"] = ConditionExpression.Literal(string.IsNullOrWhiteSpace(titleBox.Text) ? node.Name : titleBox.Text.Trim());
                        node.Bindings["Body"] = ConditionExpression.Literal(bodyBox.Text);
                        break;
                    case 1:
                    {
                        var tableId = (tableCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                        if (string.IsNullOrWhiteSpace(tableId)) { errorText.Text = "اختر الجدول المراد تصديره إلى Excel."; return; }
                        node.Kind = K.ExportExcel;
                        node.Reference = tableId;
                        break;
                    }
                    default:
                    {
                        var slides = ParseSlides(slidesBox.Text);
                        if (slides.Count == 0) { errorText.Text = "أضف شريحة واحدة على الأقل بصيغة: العنوان | النقاط مفصولة بـ ؛"; return; }
                        node.Kind = K.CreatePresentation;
                        node.Bindings["Title"] = ConditionExpression.Literal(string.IsNullOrWhiteSpace(titleBox.Text) ? node.Name : titleBox.Text.Trim());
                        foreach (var (slideTitle, bullets) in slides) node.Bindings[slideTitle] = ConditionExpression.Literal(bullets);
                        break;
                    }
                }
                Edit("إضافة خطوة مستند", def =>
                {
                    var byId = def.Nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
                    var tail = def.Nodes.FirstOrDefault(n => n.Kind == K.Start);
                    var guard = 0;
                    while (tail is not null && !string.IsNullOrWhiteSpace(tail.Next) && byId.TryGetValue(tail.Next, out var next)
                        && next.Kind is not (K.End or K.Return or K.Stop) && guard++ < 1000)
                        tail = next;
                    node.Y = (tail?.Y ?? 40) + 170;
                    var oldNext = tail?.Next ?? "";
                    if (tail is not null) tail.Next = node.Id;
                    node.Next = oldNext;
                    def.Nodes.Add(node);
                });
                _status.Text = "أُضيفت خطوة المستند في نهاية السلسلة الرئيسية. اختبرها بالمعاينة الآمنة (تتحقق دون كتابة ملفات) ثم انشر العملية — عند التنفيذ الفعلي يُحفظ الملف في مجلد «Exports» بالنظام.";
                dlg.DialogResult = true;
            }, "Hh.PrimaryButton"),
            Ui.Btn("إلغاء", () => dlg.DialogResult = false));
        var body = Ui.Col(
            Ui.Text($"أضف خطوة مستند حقيقية إلى «{op.Name}». التوليد محلي بالكامل (دون برامج Office) ولا يعرض نجاحًا وهميًا: في المعاينة تُتحقق البيانات فقط، وعند التنفيذ الفعلي يُنشأ الملف فعليًا ويُحفظ مساره في متغير الهدف.", Sz(13.5), muted: true),
            Kit.Row("نوع المستند", kindCombo),
            Kit.Row("اسم الخطوة", nameBox),
            Kit.Row("متغير مسار الملف الناتج", targetBox),
            Kit.Row("العنوان", titleBox),
            Kit.Row("جدول Excel (لخيار Excel)", tableCombo),
            Kit.Row("نص قالب Word — المواضع {اسم} تُدمج من روابط القيم والمتغيرات", bodyBox),
            Ui.Row(Ui.Text("إدراج موضع:", Sz(13), muted: true), variableChips),
            Kit.Row("شرائح العرض — كل سطر: العنوان | النقاط مفصولة بـ ؛", slidesBox),
            errorText,
            tools);
        body.Margin = new Thickness(14);
        dlg.Content = Kit.Scroll(body);
        dlg.ShowDialog();
    }
}
