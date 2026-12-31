using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

/// <summary>Button wizard (§8/§9): creates a real Button component on a chosen screen wired to a real action (run operation, open screen, add/delete record, calculate, validate, export, message...) with an optional visual condition and follow-up message.</summary>
public sealed partial class ComplexOperationsStudio
{
    private void ButtonWizardDialog()
    {
        if (_w.Design.Screens.Count == 0)
        {
            Ui.Info("لا توجد شاشات في هذا النظام بعد. أنشئ شاشة أولًا من قسم «الشاشات» (أو من مرحلة «تصميم الواجهة» في معالج إنشاء عملية)، ثم عد لإضافة الزر عليها.");
            return;
        }
        var dlg = new HhWindow("زر جديد في شاشة • معالج الربط بإجراء", 760, 680, true);
        var screenCombo = new ComboBox();
        foreach (var s in _w.Design.Screens) screenCombo.Items.Add(new ComboBoxItem { Content = s.ToString(), Tag = s.Id });
        screenCombo.SelectedIndex = 0;
        AutomationProperties.SetName(screenCombo, "الشاشة المستهدفة");
        var buttonTextBox = new TextBox { MinHeight = 34 };
        var buttonNameBox = new TextBox { MinHeight = 34, FlowDirection = FlowDirection.LeftToRight };
        var actionCombo = new ComboBox();
        foreach (var (id, label) in OperationButtonBuilder.ActionChoices) actionCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        actionCombo.SelectedIndex = 0;
        AutomationProperties.SetName(actionCombo, "إجراء الزر");
        var paramsHost = new StackPanel();
        var errorText = Ui.Text("", 13, wrap: true);
        Kit.LiveStatus(errorText);

        ComboBox operationsCombo = new(), targetScreenCombo = new(), tableCombo = new();
        TextBox argsBox = new(), varNameBox = new(), valueExprBox = new(), messageBox = new();
        CheckBox showResultCheck = new();

        void RebuildParams()
        {
            paramsHost.Children.Clear();
            var choice = (string)((ComboBoxItem)actionCombo.SelectedItem).Tag!;
            switch (choice)
            {
                case "run-operation":
                {
                    operationsCombo = new ComboBox();
                    foreach (var op in _w.Design.ComplexOperations.Where(o => o.Status == OperationStatus.Published))
                        operationsCombo.Items.Add(new ComboBoxItem { Content = op.Name, Tag = op.OperationId });
                    operationsCombo.SelectedItem = operationsCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == Current?.OperationId)
                        ?? operationsCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
                    argsBox = new TextBox { AcceptsReturn = true, MinHeight = 70, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight };
                    showResultCheck = new CheckBox { Content = "اعرض نتيجة التنفيذ (المخرجات) للمستخدم", IsChecked = true };
                    paramsHost.Children.Add(Kit.Row("العملية المنشورة", operationsCombo, _w.Design.ComplexOperations.Any(o => o.Status == OperationStatus.Published) ? "الزر يشغّل النسخة المنشورة المحفوظة فقط." : "لا توجد عملية منشورة بعد — انشر عملية أولًا من زر «نشر»."));
                    paramsHost.Children.Add(Kit.Row("ربط المدخلات (كل سطر: الاسم = تعبير)", argsBox, "مثال: Amount = [Total] — الحقول من السجل الحالي متاحة بأسمائها."));
                    paramsHost.Children.Add(showResultCheck);
                    break;
                }
                case "open-screen":
                    targetScreenCombo = new ComboBox();
                    foreach (var s in _w.Design.Screens) targetScreenCombo.Items.Add(new ComboBoxItem { Content = s.ToString(), Tag = s.Id });
                    targetScreenCombo.SelectedIndex = 0;
                    paramsHost.Children.Add(Kit.Row("الشاشة المراد فتحها", targetScreenCombo));
                    break;
                case "add-record" or "edit-record" or "delete-record" or "search" or "validate" or "export-excel" or "print":
                    tableCombo = new ComboBox();
                    foreach (var t in _w.Design.Tables) tableCombo.Items.Add(TableItem(t));
                    tableCombo.SelectedItem = tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
                    paramsHost.Children.Add(Kit.Row("الجدول", tableCombo, choice == "delete-record" ? "سيُطلب تأكيد قبل الحذف دائمًا." : "الحقول والصلاحيات تُفرض عند التنفيذ من محرك الإجراءات."));
                    break;
                case "set-variable":
                    varNameBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
                    valueExprBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
                    paramsHost.Children.Add(Kit.Row("اسم المتغير", varNameBox));
                    paramsHost.Children.Add(Kit.Row("القيمة / المعادلة", valueExprBox, "مثال: [Price] * [Qty]"));
                    break;
                case "show-message":
                    messageBox = new TextBox { AcceptsReturn = true, MinHeight = 70, TextWrapping = TextWrapping.Wrap };
                    paramsHost.Children.Add(Kit.Row("الرسالة المعروضة", messageBox, "يمكن إدراج قيم الحقول مثل {Name}."));
                    break;
                case "close-screen":
                    paramsHost.Children.Add(Ui.Text("سيُغلق الزر الشاشة الحالية عند النقر (ضمن الشاشة نفسها).", Sz(13), muted: true));
                    break;
            }
        }
        actionCombo.SelectionChanged += (_, _) => RebuildParams();
        RebuildParams();

        var condCheck = new CheckBox { Content = "نفّذ الإجراء بشرط فقط" };
        var condFieldBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
        var condOpCombo = new ComboBox();
        foreach (var (opv, label) in ConditionNode.ArabicOps) condOpCombo.Items.Add(new ComboBoxItem { Content = label, Tag = opv });
        condOpCombo.SelectedIndex = 0;
        var condValueBox = new TextBox { MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
        var messageAfterBox = new TextBox { AcceptsReturn = true, MinHeight = 56, TextWrapping = TextWrapping.Wrap };

        var tools = Kit.Tools(
            Ui.Btn("إنشاء الزر في الشاشة", () =>
            {
                var choice = (string)((ComboBoxItem)actionCombo.SelectedItem).Tag!;
                var spec = new OperationButtonSpec
                {
                    ButtonName = buttonNameBox.Text.Trim(),
                    ButtonText = buttonTextBox.Text.Trim(),
                    ActionChoiceId = choice,
                    OperationId = (operationsCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                    OperationArgs = argsBox.Text,
                    ShowResult = showResultCheck.IsChecked == true,
                    TargetScreenId = (targetScreenCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                    TableId = (tableCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                    Field = varNameBox.Text,
                    ValueExpression = valueExprBox.Text,
                    Message = choice == "show-message" ? messageBox.Text : messageAfterBox.Text,
                    ConditionExpression = condCheck.IsChecked == true
                        ? ConditionExpression.ToExpression(ConditionNode.Compare(condFieldBox.Text.Trim(), (CompareOp)((ComboBoxItem)condOpCombo.SelectedItem).Tag!, condValueBox.Text))
                        : null
                };
                var errors = OperationButtonBuilder.Validate(spec);
                if (errors.Count > 0) { errorText.Text = string.Join(" ", errors); return; }
                if (string.IsNullOrWhiteSpace(spec.ButtonName)) spec.ButtonName = "ActionButton";
                var screenId = (screenCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                Ui.Run(() =>
                {
                    var screen = _w.Design.Screens.FirstOrDefault(s => s.Id == screenId) ?? _w.Design.Screens.First();
                    spec.Y = screen.Components.Count == 0 ? 40 : screen.Components.Max(c => c.Y + c.Height) + 24;
                    if (string.IsNullOrWhiteSpace(spec.ButtonName) || screen.AllComponents().Any(c => string.Equals(c.Name, spec.ButtonName, StringComparison.OrdinalIgnoreCase)))
                    {
                        int n = 2;
                        var baseName = string.IsNullOrWhiteSpace(spec.ButtonName) ? "ActionButton" : spec.ButtonName;
                        while (screen.AllComponents().Any(c => string.Equals(c.Name, $"{baseName}{n}", StringComparison.OrdinalIgnoreCase))) n++;
                        spec.ButtonName = $"{baseName}{n}";
                    }
                    var component = OperationButtonBuilder.BuildButton(spec);
                    _w.Change("إضافة زر من معالج الأزرار", () => screen.Components.Add(component));
                    _status.Text = $"أُضيف الزر «{component.Text}» إلى شاشة «{screen}» بإجراء حقيقي. عدّل تسلسل إجراءاته من خصائصه في قسم الشاشات، واحفظ تصميم النظام.";
                    dlg.DialogResult = true;
                }, "إنشاء الزر");
            }, "Hh.PrimaryButton"),
            Ui.Btn("فتح في مصمم الشاشات", () => { dlg.DialogResult = false; _w.ShowSection("الشاشات"); }, tooltip: "اسحب الزر وعدّل موقعه وألوانه وإجراءاته بصريًا"),
            Ui.Btn("إلغاء", () => dlg.DialogResult = false));
        var body = Ui.Col(
            Ui.Text("أضف زرًا حقيقيًا إلى شاشة واربطه بإجراء مفهوم. الزر يُنشأ داخل تعريف الشاشة مع تسلسل إجراءات النقر — لا إجراءات شكلية.", Sz(13.5), muted: true),
            Kit.Row("الشاشة", screenCombo),
            Kit.Row("نص الزر (المعروض)", buttonTextBox),
            Kit.Row("اسم الزر الداخلي (اختياري)", buttonNameBox, "يُستخدم في المراجع والأحداث. اتركه فارغًا لتوليد اسم آمن."),
            Kit.Row("الإجراء عند النقر", actionCombo),
            paramsHost,
            Kit.Row("شرط التنفيذ (اختياري)", Ui.Col(condCheck, condFieldBox, condOpCombo, condValueBox), "مثال: الحقل Total أكبر من 0 — عند عدم التحقق لا يحدث شيء."),
            Kit.Row("رسالة بعد التنفيذ الناجح (اختياري)", messageAfterBox),
            errorText,
            tools);
        body.Margin = new Thickness(14);
        dlg.Content = Kit.Scroll(body);
        dlg.ShowDialog();
    }
}
