using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Operations;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.App.Studio;

/// <summary>Seven-stage guided wizard (§3): define → inputs → screen → logic → outputs → test → approve. Navigation never loses answers because every stage reads/writes the same spec object.</summary>
public sealed partial class ComplexOperationsStudio
{
    private static string WizardTypeLabel(T type) => type switch
    {
        T.Decimal => "رقم عشري", T.Integer => "عدد صحيح", T.Double => "رقم", T.String => "نص", T.Boolean => "صح/خطأ",
        T.Date => "تاريخ", T.DateTime => "تاريخ ووقت", T.TimeSpan => "مدة", T.Guid => "معرّف", T.Enum => "قائمة خيارات",
        T.Object => "كائن", T.List => "قائمة", T.Dictionary => "سجل", T.DataTable => "جدول بيانات", _ => type.ToString()
    };

    private static string WizardStepLabel(WizardStepKind kind) => kind switch
    {
        WizardStepKind.Compute => "حساب (معادلة ← متغير)",
        WizardStepKind.ValidateStep => "تحقق (يفشل إن لم يتحقق الشرط)",
        WizardStepKind.Condition => "شرط (مسار نعم / لا)",
        WizardStepKind.ReadTable => "قراءة جدول أو سجلات",
        WizardStepKind.SaveRecord => "حفظ سجل في جدول",
        WizardStepKind.ExportExcel => "تصدير جدول إلى Excel",
        WizardStepKind.Word => "إنشاء مستند Word",
        WizardStepKind.Presentation => "إنشاء عرض PowerPoint",
        _ => kind.ToString()
    };

    private static string WizardOutputLabel(WizardOutputKind output) => output switch
    {
        WizardOutputKind.ReturnValue => "إرجاع قيمة (نتيجة العملية)",
        WizardOutputKind.EndOnly => "إنهاء دون إرجاع (آثار جانبية فقط: حفظ/تصدير)",
        WizardOutputKind.ExportExcel => "تصدير جدول إلى Excel",
        WizardOutputKind.WordDocument => "إصدار مستند Word",
        WizardOutputKind.Presentation => "إصدار عرض PowerPoint",
        _ => output.ToString()
    };

    private ComboBoxItem TableItem(TableDef table) => new() { Content = table.DisplayName, Tag = table.Id, ToolTip = table.Name };

    private void OpenWizard()
    {
        var spec = new OperationWizardSpec();
        var dlg = new HhWindow("معالج إنشاء عملية جديدة • سبع مراحل واضحة", 960, 700, true);
        var host = new ContentControl();
        var railButtons = new Button[OperationWizard.StageCount];
        var stageError = Ui.Text("", 13, wrap: true);
        Kit.LiveStatus(stageError);
        int currentStage = 1;
        Action? readCurrent = null;

        void RefreshRail()
        {
            for (int i = 0; i < railButtons.Length; i++)
            {
                int stage = i + 1;
                var valid = OperationWizard.ValidateStage(spec, stage).Count == 0;
                railButtons[i].Content = $"{(valid ? "✓ " : "")}{stage}. {OperationWizard.StageTitle(stage)}";
                if (b_IsCurrent(railButtons[i], stage)) railButtons[i].SetResourceReference(FrameworkElement.StyleProperty, "Hh.PrimaryButton");
                else railButtons[i].ClearValue(FrameworkElement.StyleProperty); // Style=null would expose the light default template (see Home.cs)
            }
        }
        bool b_IsCurrent(Button b, int stage) => stage == currentStage;

        (FrameworkElement Body, Action? Read) BuildStage(int stage) => stage switch
        {
            1 => Stage1(spec),
            2 => Stage2(spec),
            3 => Stage3(spec),
            4 => Stage4(spec),
            5 => Stage5(spec),
            6 => Stage6(spec, stageError),
            _ => Stage7(spec, stageError)
        };

        void Show(int stage)
        {
            readCurrent?.Invoke();
            currentStage = stage;
            var (body, read) = BuildStage(stage);
            readCurrent = read;
            host.Content = body;
            stageError.Text = "";
            RefreshRail();
        }

        bool GuardStage(int stage)
        {
            var errors = OperationWizard.ValidateStage(spec, stage);
            if (errors.Count > 0)
            {
                stageError.Text = "لإكمال هذه المرحلة: " + string.Join(" ", errors);
                return false;
            }
            return true;
        }

        var rail = new StackPanel { Margin = new Thickness(6) };
        for (int i = 0; i < railButtons.Length; i++)
        {
            int stage = i + 1;
            var b = Ui.Btn("", () => Show(stage), tooltip: "انتقل بحرية بين المراحل — إجاباتك محفوظة في المعالج");
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(2);
            railButtons[i] = b;
            rail.Children.Add(b);
        }
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(215) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var railBorder = Kit.Panel(rail);
        grid.Children.Add(railBorder);
        Grid.SetColumn(host, 1);
        grid.Children.Add(host);

        var prevBtn = Ui.Btn("السابق", () => { if (currentStage > 1) Show(currentStage - 1); });
        var nextBtn = Ui.Btn("التالي", () =>
        {
            readCurrent?.Invoke();
            if (!GuardStage(currentStage)) { RefreshRail(); return; }
            if (currentStage < OperationWizard.StageCount) Show(currentStage + 1);
        }, "Hh.PrimaryButton");
        var bottom = Kit.Tools(
            prevBtn,
            nextBtn,
            Ui.Btn("إلغاء", () => dlg.DialogResult = false),
            Ui.Btn("حفظ كمسودة", () => FinishWizard(spec, false, () => dlg.DialogResult = true)),
            Ui.Btn("حفظ ونشر", () => FinishWizard(spec, true, () => dlg.DialogResult = true), "Hh.PrimaryButton", "يحفظ تصميم النظام كاملًا ويجعل العملية قابلة للتنفيذ والأزرار"));
        var dock = new DockPanel { Margin = new Thickness(10) };
        var bottomDock = new DockPanel();
        DockPanel.SetDock(stageError, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottomDock.Children.Add(stageError);
        bottomDock.Children.Add(bottom);
        DockPanel.SetDock(bottomDock, Dock.Bottom);
        dock.Children.Add(bottomDock);
        dock.Children.Add(grid);
        dlg.Content = dock;
        AutomationProperties.SetName(dlg, "معالج إنشاء عملية جديدة");
        // Stage builders need to register their readback; Show() invoked above reads through readCurrent.
        Show(1);
        dlg.ShowDialog();
    }

    private (FrameworkElement Body, Action? Read) Stage1(OperationWizardSpec spec)
    {
        var nameBox = new TextBox { Text = spec.Name, MinHeight = 34 };
        var descBox = new TextBox { Text = spec.Description, AcceptsReturn = true, MinHeight = 90, TextWrapping = TextWrapping.Wrap };
        var categoryBox = new TextBox { Text = spec.Category, MinHeight = 34 };
        AutomationProperties.SetName(nameBox, "اسم العملية");
        var body = Ui.Col(
            Ui.Text("المرحلة الأولى: تعريف العملية", Sz(18), true),
            Ui.Text("ما اسم العملية وما هدفها؟ الاسم والهدف سيظهران في الشرح والقوائم ويساعدانك أنت وفريقك على فهمها لاحقًا.", Sz(13.5), muted: true),
            Kit.Row("اسم العملية *", nameBox),
            Kit.Row("الهدف / الوصف", descBox, "جملة أو جملتان تصفان ماذا تفعل العملية ومتى تُستخدم — تظهر حرفيًا في «شرح العملية»."),
            Kit.Row("الفئة", categoryBox, "مثل: مالي، مخزون، تحقق — لتنظيم القوائم."),
            Ui.Text("النظام: «" + _w.S.Sys.Context.Info.Name + "» (تُحفظ العملية داخله فقط). نوع العملية: تسلسل خطوات مرئي على لوحة التدفق.", Sz(13), muted: true));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), () => { spec.Name = nameBox.Text; spec.Description = descBox.Text; spec.Category = categoryBox.Text; });
    }

    private (FrameworkElement Body, Action? Read) Stage2(OperationWizardSpec spec)
    {
        var list = new ListBox { MinHeight = 220 };
        AutomationProperties.SetName(list, "مدخلات العملية");
        void Fill()
        {
            var sel = (list.SelectedItem as ListBoxItem)?.Tag as WizardInputSpec;
            list.Items.Clear();
            foreach (var input in spec.Inputs)
            {
                var item = Kit.Item($"{input.Name} • {WizardTypeLabel(input.Type)} • {(input.Required ? "مطلوب" : "اختياري")}{(string.IsNullOrWhiteSpace(input.Default) ? "" : $" • افتراضي: {input.Default}")}{(input.Type == T.Enum ? $" • [{input.Choices}]" : "")}",
                    input, string.IsNullOrWhiteSpace(input.Description) ? null : input.Description);
                list.Items.Add(item);
                if (ReferenceEquals(sel, input)) list.SelectedItem = item;
            }
            if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content = "لا مدخلات بعد — أضف ما تحتاجه العملية من بيانات.", IsEnabled = false });
        }
        WizardInputSpec? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as WizardInputSpec;
        var tools = Kit.Tools(
            Ui.Btn("＋ إضافة مدخل", () => { if (EditWizardInput(spec, null) is { } input) { spec.Inputs.Add(input); Fill(); } }, "Hh.PrimaryButton"),
            Ui.Btn("تعديل", () => { if (Selected() is { } current && EditWizardInput(spec, current) is { } edited) { spec.Inputs[spec.Inputs.IndexOf(current)] = edited; Fill(); } }),
            Ui.Btn("حذف", () => { if (Selected() is { } current) { spec.Inputs.Remove(current); Fill(); } }));
        Fill();
        var body = Ui.Col(
            Ui.Text("المرحلة الثانية: تحديد المدخلات", Sz(18), true),
            Ui.Text("ما البيانات التي يحتاجها المستخدم/الزر لتشغيل العملية؟ كل مدخل له اسم ونوع وافتراضي اختياري. تُمرَّر القيم كمعلمات آمنة لا كنصوص في المعادلات.", Sz(13.5), muted: true),
            tools, list,
            Ui.Text("مثال: مدخل Amount رقمي مطلوب، ومدخل Note نصي اختياري بقيمة افتراضية \"بدون ملاحظات\". الأسماء تُستخدم في المعادلات هكذا: [Amount].", Sz(13), muted: true));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), null);
    }

    private WizardInputSpec? EditWizardInput(OperationWizardSpec spec, WizardInputSpec? existing)
    {
        var dlg = new FormDialog(existing is null ? "إضافة مدخل" : "تعديل المدخل", 540);
        var nameBox = dlg.Add("اسم المدخل (بدون مسافات طرفية أو . أو [ ])", new TextBox { Text = existing?.Name ?? "" });
        var typeCombo = new ComboBox();
        foreach (var t in Enum.GetValues<T>()) typeCombo.Items.Add(new ComboBoxItem { Content = WizardTypeLabel(t), Tag = t });
        typeCombo.SelectedItem = typeCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (T)i.Tag! == (existing?.Type ?? T.Decimal)) ?? typeCombo.Items[0];
        dlg.Add("نوع البيانات", typeCombo);
        var requiredBox = new CheckBox { Content = "قيمة مطلوبة (بلا قيمة = خطأ عند التشغيل)", IsChecked = existing?.Required ?? true };
        dlg.AddElement(requiredBox);
        var defaultBox = dlg.Add("قيمة افتراضية (تعبير: رقم أو \"نص\" أو TRUE — اترك فارغًا لبدون افتراضي)", new TextBox { Text = existing?.Default ?? "", FlowDirection = FlowDirection.LeftToRight });
        var choicesBox = dlg.Add("خيارات القائمة (لنوع «قائمة خيارات» فقط، مفصولة بـ |)", new TextBox { Text = existing?.Choices ?? "", FlowDirection = FlowDirection.LeftToRight });
        var descBox = dlg.Add("وصف المدخل (اختياري، للتوثيق)", new TextBox { Text = existing?.Description ?? "" });
        dlg.Validate = () =>
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0 || name.Trim() != name || name.IndexOfAny(['.', '[', ']']) >= 0) return "اسم غير صالح: بلا مسافات في الطرفين وبلا . أو [ ].";
            if (spec.Inputs.Any(i => !ReferenceEquals(i, existing) && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))) return "يوجد مدخل آخر بنفس الاسم.";
            return null;
        };
        if (dlg.ShowDialog() != true) return null;
        return new WizardInputSpec
        {
            Name = nameBox.Text.Trim(),
            Type = (T)((ComboBoxItem)typeCombo.SelectedItem).Tag!,
            Required = requiredBox.IsChecked == true,
            Default = defaultBox.Text.Trim(),
            Choices = choicesBox.Text.Trim(),
            Description = descBox.Text.Trim()
        };
    }

    private (FrameworkElement Body, Action? Read) Stage3(OperationWizardSpec spec)
    {
        var noneRadio = new RadioButton { Content = "بدون شاشة (عملية خلفية تُستدعى من أزرار/عمليات أخرى)", IsChecked = !spec.CreateScreen && string.IsNullOrWhiteSpace(spec.ExistingScreenId), GroupName = "wz-screen" };
        var existingRadio = new RadioButton { Content = "شاشة موجودة في هذا النظام", IsChecked = !string.IsNullOrWhiteSpace(spec.ExistingScreenId), GroupName = "wz-screen" };
        var newRadio = new RadioButton { Content = "إنشاء شاشة جديدة (فارغة — صمّمها لاحقًا في قسم الشاشات)", IsChecked = spec.CreateScreen, GroupName = "wz-screen" };
        var screenCombo = new ComboBox();
        foreach (var s in _w.Design.Screens) screenCombo.Items.Add(new ComboBoxItem { Content = s.ToString(), Tag = s.Id });
        screenCombo.SelectedItem = screenCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == spec.ExistingScreenId) ?? screenCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        var newNameBox = new TextBox { Text = spec.ScreenName, MinHeight = 34 };
        var buttonCheck = new CheckBox { Content = "أضف زر «تشغيل العملية» في الشاشة المختارة", IsChecked = spec.CreateButton, ToolTip = "زر حقيقي بإجراء تشغيل هذه العملية — يعمل بعد نشرها" };
        var buttonTextBox = new TextBox { Text = spec.ButtonText, MinHeight = 34 };
        var showResultCheck = new CheckBox { Content = "اعرض نتيجة التشغيل للمستخدم", IsChecked = spec.ButtonShowResult };
        var body = Ui.Col(
            Ui.Text("المرحلة الثالثة: تصميم الواجهة", Sz(18), true),
            Ui.Text("اختر أين ستظهر العملية للمستخدم. الشاشة والزر يُنشآن فعليًا عند إنهاء المعالج (حفظ المسودة)، حتى تتمكن من التراجع بحرية الآن. البطاقات والحقول تُضاف بعدها في قسم «الشاشات».", Sz(13.5), muted: true),
            noneRadio, existingRadio, screenCombo, newRadio,
            Kit.Row("اسم الشاشة الجديدة", newNameBox),
            buttonCheck,
            Kit.Row("نص الزر", buttonTextBox),
            showResultCheck,
            Ui.Text("تلميح: يمكنك فتح قسم «الشاشات» من الصفحة الرئيسية في أي وقت لإضافة البطاقات والحقول والأزرار الإضافية وسحبها بصريًا.", Sz(13), muted: true));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), () =>
        {
            spec.CreateScreen = newRadio.IsChecked == true;
            spec.ScreenName = newNameBox.Text;
            spec.ExistingScreenId = existingRadio.IsChecked == true ? (screenCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "" : "";
            spec.CreateButton = buttonCheck.IsChecked == true && (spec.CreateScreen || !string.IsNullOrWhiteSpace(spec.ExistingScreenId));
            spec.ButtonText = buttonTextBox.Text;
            spec.ButtonShowResult = showResultCheck.IsChecked == true;
        });
    }

    private (FrameworkElement Body, Action? Read) Stage4(OperationWizardSpec spec)
    {
        var list = new ListBox { MinHeight = 210 };
        AutomationProperties.SetName(list, "خطوات منطق العملية");
        void Fill()
        {
            var sel = (list.SelectedItem as ListBoxItem)?.Tag as WizardLogicStep;
            list.Items.Clear();
            for (int i = 0; i < spec.Logic.Count; i++)
            {
                var step = spec.Logic[i];
                var item = Kit.Item($"{i + 1}. {step.Name} — {WizardStepLabel(step.Kind)}{StepHint(step)}", step, StepHint(step));
                list.Items.Add(item);
                if (ReferenceEquals(sel, step)) list.SelectedItem = item;
            }
            if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content = "لا خطوات منطق بعد — أضف حسابًا أو شرطًا أو قراءة أو حفظًا.", IsEnabled = false });
        }
        string StepHint(WizardLogicStep step)
        {
            var table = string.IsNullOrWhiteSpace(step.TableId) ? "" : _w.Design.Table(step.TableId)?.DisplayName ?? step.TableId;
            return step.Kind switch
            {
                WizardStepKind.Compute => $" ← [{step.TargetVariable}]",
                WizardStepKind.SaveRecord => $" → {table} : {step.Field}",
                WizardStepKind.ReadTable or WizardStepKind.ExportExcel => $" ← {table}",
                WizardStepKind.Word => " (قالب Word)",
                WizardStepKind.Presentation => $" ({step.Slides.Count} شرائح)",
                _ => ""
            };
        }
        WizardLogicStep? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as WizardLogicStep;
        var tools = Kit.Tools(
            Ui.Btn("＋ إضافة خطوة", () => { if (EditWizardStep(null) is { } step) { spec.Logic.Add(step); Fill(); } }, "Hh.PrimaryButton"),
            Ui.Btn("تعديل", () => { if (Selected() is { } current && EditWizardStep(current) is { } edited) { spec.Logic[spec.Logic.IndexOf(current)] = edited; Fill(); } }),
            Ui.Btn("حذف", () => { if (Selected() is { } current) { spec.Logic.Remove(current); Fill(); } }),
            Ui.Btn("لأعلى", () => { if (Selected() is { } current) { Kit.Move(spec.Logic, current, -1); Fill(); list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, current)); } }),
            Ui.Btn("لأسفل", () => { if (Selected() is { } current) { Kit.Move(spec.Logic, current, 1); Fill(); list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, current)); } }));
        Fill();
        var body = Ui.Col(
            Ui.Text("المرحلة الرابعة: بناء المنطق", Sz(18), true),
            Ui.Text("رتّب الخطوات كما ستُنفَّذ: حسابات ومعادلات، تحقق، شروط لها مساران، قراءة جداول، حفظ سجلات، أو إصدار مستندات. الترتيب هنا هو ترتيب التنفيذ.", Sz(13.5), muted: true),
            tools, list,
            Ui.Text("بعد الحفظ يمكنك إعادة ترتيب الخطوات وربطها بصريًا على لوحة التدفق في «الوضع المتقدم» (فروع وحلقات واستدعاءات).", Sz(13), muted: true));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), null);
    }

    private WizardLogicStep? EditWizardStep(WizardLogicStep? existing)
    {
        var dlg = new HhWindow(existing is null ? "إضافة خطوة منطق" : "تعديل الخطوة", 740, 640, true);
        var kindCombo = new ComboBox();
        foreach (var k in Enum.GetValues<WizardStepKind>()) kindCombo.Items.Add(new ComboBoxItem { Content = WizardStepLabel(k), Tag = k });
        kindCombo.SelectedItem = kindCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (WizardStepKind)i.Tag! == (existing?.Kind ?? WizardStepKind.Compute)) ?? kindCombo.Items[0];
        var fieldsHost = new StackPanel();
        WizardLogicStep? result = null;
        TextBox nameBox = new(), exprBox = new(), fieldBox = new(), valueBox = new(), value2Box = new(), targetBox = new(), wordTitleBox = new(), wordBodyBox = new(), slidesBox = new(), altBox = new();
        ComboBox tableCombo = new(), opCombo = new();

        void RebuildFields()
        {
            fieldsHost.Children.Clear();
            var kind = (WizardStepKind)((ComboBoxItem)kindCombo.SelectedItem).Tag!;
            nameBox = new TextBox { Text = existing?.Name ?? "", MinHeight = 32 };
            exprBox = new TextBox { Text = existing?.Expression ?? "", AcceptsReturn = true, MinHeight = 64, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight };
            fieldBox = new TextBox { Text = existing?.Field ?? "", MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
            valueBox = new TextBox { Text = existing?.Value ?? "", MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
            value2Box = new TextBox { Text = existing?.Value2 ?? "", MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
            targetBox = new TextBox { Text = existing?.TargetVariable ?? "", MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
            altBox = new TextBox { Text = existing?.AlternateExpression ?? "", MinHeight = 32, FlowDirection = FlowDirection.LeftToRight };
            wordTitleBox = new TextBox { Text = existing?.WordTitle ?? "", MinHeight = 32 };
            wordBodyBox = new TextBox { Text = existing?.WordTemplate ?? "", AcceptsReturn = true, MinHeight = 110, TextWrapping = TextWrapping.Wrap };
            slidesBox = new TextBox { Text = existing is null ? "" : string.Join("\n", existing.Slides.Select(s => $"{s.Title} | {s.Bullets.Replace("\n", "؛ ")}")), AcceptsReturn = true, MinHeight = 100, TextWrapping = TextWrapping.Wrap };
            tableCombo = new ComboBox();
            foreach (var t in _w.Design.Tables) tableCombo.Items.Add(TableItem(t));
            tableCombo.SelectedItem = tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == existing?.TableId) ?? tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
            opCombo = new ComboBox();
            foreach (var (opv, label) in ConditionNode.ArabicOps) opCombo.Items.Add(new ComboBoxItem { Content = label, Tag = opv });
            opCombo.SelectedItem = opCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (CompareOp)i.Tag! == (existing?.Operator ?? CompareOp.Equals)) ?? opCombo.Items[0];

            fieldsHost.Children.Add(Kit.Row("اسم الخطوة (يظهر في الشرح والتحليل)", nameBox));
            switch (kind)
            {
                case WizardStepKind.Compute:
                    fieldsHost.Children.Add(Kit.Row("المعادلة", exprBox, "مثال: [Quantity] * [UnitPrice] — الأسماء بين قوسين. جرّب لاحقًا «منشئ معادلة مرئي» من الشريط العلوي."));
                    fieldsHost.Children.Add(Kit.Row("تُحفظ النتيجة في متغير", targetBox, "اتركه فارغًا ليُولَّد اسم تلقائي."));
                    break;
                case WizardStepKind.ValidateStep:
                case WizardStepKind.Condition:
                    fieldsHost.Children.Add(Ui.Text("اكتب تعبيرًا مباشرة، أو املأ الحقل والمقارنة والقيمة لبنائه مرئيًا:", Sz(13), muted: true));
                    fieldsHost.Children.Add(Kit.Row("التعبير (اختياري إن بنيته بالأسفل)", exprBox));
                    fieldsHost.Children.Add(Kit.Row("الحقل", fieldBox));
                    fieldsHost.Children.Add(Kit.Row("المقارنة", opCombo));
                    fieldsHost.Children.Add(Kit.Row("القيمة", valueBox));
                    fieldsHost.Children.Add(Kit.Row("القيمة الثانية (لـ«بين»)", value2Box));
                    if (kind == WizardStepKind.Condition)
                    {
                        fieldsHost.Children.Add(Kit.Row("قيمة مسار «لا» (تعبير الإرجاع عند عدم تحقق الشرط)", altBox, "اتركه فارغًا ليرجع false. مثال: \"مرفوض\" أو 0."));
                    }
                    break;
                case WizardStepKind.ReadTable:
                    fieldsHost.Children.Add(Kit.Row("الجدول", tableCombo));
                    fieldsHost.Children.Add(Kit.Row("تعبير تحديد السجل (اتركه فارغًا لكل السجلات)", exprBox, "لقراءة سجل واحد اكتب معرّفه مثل [RecordId] أو ثابتًا."));
                    fieldsHost.Children.Add(Kit.Row("تُحفظ النتيجة في متغير", targetBox));
                    break;
                case WizardStepKind.SaveRecord:
                    fieldsHost.Children.Add(Kit.Row("الجدول", tableCombo));
                    fieldsHost.Children.Add(Kit.Row("الحقل", fieldBox, "اسم الحقل كما في الجدول — يتحقق المعالج من وجوده وقابليته للكتابة عند البناء."));
                    fieldsHost.Children.Add(Kit.Row("القيمة / المعادلة", valueBox, "مثال: [Title] أو \"طلب جديد\". أضف خطوة حفظ أخرى لكل حقل إضافي."));
                    break;
                case WizardStepKind.ExportExcel:
                    fieldsHost.Children.Add(Kit.Row("الجدول", tableCombo));
                    fieldsHost.Children.Add(Kit.Row("متغير مسار الملف الناتج", targetBox));
                    break;
                case WizardStepKind.Word:
                    fieldsHost.Children.Add(Kit.Row("عنوان المستند", wordTitleBox));
                    fieldsHost.Children.Add(Kit.Row("نص القالب (مواضع {المتغير} تُدمج)", wordBodyBox, "مثال سطر: أهلًا {CustomerName} — قيمة {Total}."));
                    fieldsHost.Children.Add(Kit.Row("متغير مسار الملف الناتج", targetBox));
                    break;
                case WizardStepKind.Presentation:
                    fieldsHost.Children.Add(Kit.Row("عنوان العرض", wordTitleBox));
                    fieldsHost.Children.Add(Kit.Row("الشرائح: كل سطر «العنوان | النقاط مفصولة بـ ؛»", slidesBox));
                    fieldsHost.Children.Add(Kit.Row("متغير مسار الملف الناتج", targetBox));
                    break;
            }
        }

        kindCombo.SelectionChanged += (_, _) => RebuildFields();
        RebuildFields();
        var errorText = Ui.Text("", 13, wrap: true);
        Kit.LiveStatus(errorText);
        var tools = Kit.Tools(
            Ui.Btn("اعتماد الخطوة", () =>
            {
                var kind = (WizardStepKind)((ComboBoxItem)kindCombo.SelectedItem).Tag!;
                var step = new WizardLogicStep
                {
                    Kind = kind,
                    Name = nameBox.Text.Trim(),
                    Expression = exprBox.Text,
                    Field = fieldBox.Text,
                    Operator = (CompareOp)((ComboBoxItem)opCombo.SelectedItem).Tag!,
                    Value = valueBox.Text,
                    AlternateExpression = altBox.Text,
                    Value2 = value2Box.Text,
                    TargetVariable = targetBox.Text,
                    TableId = (tableCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "",
                    WordTitle = wordTitleBox.Text,
                    WordTemplate = wordBodyBox.Text,
                    Slides = ParseSlides(slidesBox.Text)
                };
                var errors = OperationWizard.ValidateStage(new OperationWizardSpec { Logic = [step] }, 4);
                if (errors.Count > 0) { errorText.Text = string.Join(" ", errors); return; }
                result = step;
                dlg.DialogResult = true;
            }, "Hh.PrimaryButton"),
            Ui.Btn("إلغاء", () => dlg.DialogResult = false));
        var body = Ui.Col(
            Ui.Text("اختر نوع الخطوة ثم املأ حقولها. يُتحقق منها بنفس قواعد المعالج قبل الاعتماد.", Sz(13.5), muted: true),
            Kit.Row("نوع الخطوة", kindCombo),
            fieldsHost, errorText, tools);
        body.Margin = new Thickness(14);
        dlg.Content = Kit.Scroll(body);
        return dlg.ShowDialog() == true ? result : null;
    }

    private static List<(string Title, string Bullets)> ParseSlides(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
            {
                var cut = line.IndexOf('|');
                return cut < 0
                    ? (Title: line.Trim(), Bullets: "")
                    : (Title: line[..cut].Trim(), Bullets: line[(cut + 1)..].Trim().Replace("؛", "\n").Replace(";", "\n"));
            }).Where(s => !string.IsNullOrWhiteSpace(s.Title)).ToList();

    private (FrameworkElement Body, Action? Read) Stage5(OperationWizardSpec spec)
    {
        var outputCombo = new ComboBox();
        foreach (var o in Enum.GetValues<WizardOutputKind>()) outputCombo.Items.Add(new ComboBoxItem { Content = WizardOutputLabel(o), Tag = o });
        outputCombo.SelectedItem = outputCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (WizardOutputKind)i.Tag! == spec.Output) ?? outputCombo.Items[0];
        var exprBox = new TextBox { Text = spec.OutputExpression, MinHeight = 36, FlowDirection = FlowDirection.LeftToRight };
        var tableCombo = new ComboBox();
        foreach (var t in _w.Design.Tables) tableCombo.Items.Add(TableItem(t));
        tableCombo.SelectedItem = tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == spec.OutputTableId) ?? tableCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        var wordTitleBox = new TextBox { Text = spec.WordTitle, MinHeight = 32 };
        var wordTemplateBox = new TextBox { Text = spec.WordTemplate, AcceptsReturn = true, MinHeight = 110, TextWrapping = TextWrapping.Wrap };
        var presTitleBox = new TextBox { Text = spec.PresentationTitle, MinHeight = 32 };
        var slidesBox = new TextBox { Text = string.Join("\n", spec.Slides.Select(s => $"{s.Title} | {s.Bullets.Replace("\n", "؛ ")}")), AcceptsReturn = true, MinHeight = 100, TextWrapping = TextWrapping.Wrap };
        var body = Ui.Col(
            Ui.Text("المرحلة الخامسة: تحديد المخرجات", Sz(18), true),
            Ui.Text("ماذا يجب أن ينتج عن العملية عند انتهائها؟ تُترجم هذه الإجابة إلى خطوات حقيقية في آخر التسلسل.", Sz(13.5), muted: true),
            Kit.Row("المخرج الرئيسي", outputCombo),
            Kit.Row("تعبير قيمة الإرجاع (لخيار «إرجاع قيمة»)", exprBox, "مثال: [Total] — اتركه فارغًا ليرجع آخر متغير محسوب."),
            Kit.Row("جدول Excel (لخيار التصدير)", tableCombo),
            Kit.Row("عنوان مستند Word", wordTitleBox),
            Kit.Row("نص قالب Word (مواضع {المتغير})", wordTemplateBox),
            Kit.Row("عنوان العرض التقديمي", presTitleBox),
            Kit.Row("شرائح العرض: كل سطر «العنوان | النقاط بـ ؛»", slidesBox));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), () =>
        {
            spec.Output = (WizardOutputKind)((ComboBoxItem)outputCombo.SelectedItem).Tag!;
            spec.OutputExpression = exprBox.Text;
            spec.OutputTableId = (tableCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            spec.WordTitle = wordTitleBox.Text;
            spec.WordTemplate = wordTemplateBox.Text;
            spec.PresentationTitle = presTitleBox.Text;
            spec.Slides = ParseSlides(slidesBox.Text);
        });
    }

    private (FrameworkElement Body, Action? Read) Stage6(OperationWizardSpec spec, TextBlock stageError)
    {
        var resultBox = Ui.Text("اضغط «ابنِ وجرّب الآن» لبناء العملية من إجاباتك وتشغيل معاينة آمنة عليها بقيم عينة مشتقة من افتراضيات المدخلات. الكتابات تُتراجع والملفات لا تُكتب في المعاينة.", Sz(13.5), wrap: true);
        var testBtn = Ui.Btn("ابنِ وجرّب الآن (معاينة آمنة)", () => _ = Ui.RunAsync(async () =>
        {
            resultBox.Text = "جارٍ البناء والاختبار…";
            try
            {
                var op = OperationWizard.Build(spec, _w.Design);
                var issues = OperationAnalyzer.Analyze(op, _w.Design);
                var errors = issues.Where(i => i.Severity == OperationDiagnosticSeverity.Error).ToList();
                var args = SampleArgs(spec);
                var result = await _w.S.Sys.Operations.PreviewAsync(_w.S.User, op, ComplexOperationsEngine.ParseInputs(args));
                resultBox.Text = $"✓ نجحت المعاينة: {result.Trace.Count} خطوة.\nالمخرجات: {Json.Serialize(result.Outputs)}" +
                    (errors.Count == 0 ? "\nالتحليل: لا أخطاء." : "\nتنبيهات تحليل رغم نجاح المعاينة:\n" + string.Join("\n", errors.Select(e => "• " + e.Message)));
            }
            catch (HudHudException ex)
            {
                var issues = Array.Empty<OperationDiagnostic>();
                try { issues = OperationAnalyzer.Analyze(OperationWizard.Build(spec, _w.Design), _w.Design).Where(i => i.Severity == OperationDiagnosticSeverity.Error).ToArray(); }
                catch (Exception) { /* build itself failed — message above is enough */ }
                resultBox.Text = "✗ " + ex.UserMessage + (issues.Length == 0 ? "" : "\n" + string.Join("\n", issues.Select(e => "• " + e.Message + (string.IsNullOrWhiteSpace(e.FixHint) ? "" : $" — {e.FixHint}"))));
            }
        }, "اختبار المعالج"), "Hh.PrimaryButton");
        var body = Ui.Col(
            Ui.Text("المرحلة السادسة: الاختبار", Sz(18), true),
            Ui.Text("المعاينة هنا معزولة: تنفّذ الخطوات فعليًا لكنها تتراجع عن أي كتابة جداول ولا تنشئ ملفات. جرّب قيمًا حدودية بعد الحفظ من «اختبار سريع» أو المصحّح.", Sz(13.5), muted: true),
            testBtn, resultBox);
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), null);
    }

    private static string SampleArgs(OperationWizardSpec spec)
    {
        var parts = new List<string>();
        foreach (var input in spec.Inputs)
        {
            object? value = null;
            if (!string.IsNullOrWhiteSpace(input.Default))
            {
                try { value = HudHudExpressionLanguage.Evaluate(input.Default, new Dictionary<string, object?>()); } catch (Exception) { value = null; }
            }
            value ??= input.Type switch
            {
                T.String => "عينة",
                T.Boolean => true,
                T.Date => new DateTime(2026, 1, 1),
                T.DateTime => DateTime.Now,
                T.Enum => (input.Choices ?? "").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "عينة",
                T.List => new List<object?>(),
                T.Dictionary => new Dictionary<string, object?>(),
                _ => 1m
            };
            parts.Add($"{Json.Serialize(input.Name, false)}:{Json.Serialize(value, false)}");
        }
        return "{" + string.Join(",", parts) + "}";
    }

    private (FrameworkElement Body, Action? Read) Stage7(OperationWizardSpec spec, TextBlock stageError)
    {
        var summary = Ui.Text("", Sz(13.5), wrap: true);
        void Fill()
        {
            try
            {
                var op = OperationWizard.Build(spec, _w.Design);
                var ex = OperationExplainer.Explain(op, _w.Design);
                var errors = ex.Issues.Count(i => i.Severity == OperationDiagnosticSeverity.Error);
                summary.Text =
                    $"العملية: «{op.Name}» ({op.Category})\nالهدف: {(string.IsNullOrWhiteSpace(op.Description) ? "—" : op.Description)}\n" +
                    $"المدخلات: {(ex.Inputs.Count == 0 ? "لا شيء" : string.Join("، ", ex.Inputs))}\n" +
                    $"الخطوات: {op.Nodes.Count} • الجداول: {(ex.Tables.Count == 0 ? "لا شيء" : string.Join("، ", ex.Tables))}\n" +
                    $"الشاشة: {(spec.CreateScreen ? $"جديدة «{spec.ScreenName}»" : string.IsNullOrWhiteSpace(spec.ExistingScreenId) ? "بدون شاشة" : "موجودة مختارة")}{(spec.CreateButton ? $" + زر «{spec.ButtonText}»" : "")}\n" +
                    $"التحليل: {(errors == 0 ? "لا أخطاء" : $"{errors} خطأ — راجع المراحل السابقة")}\n\n" +
                    "«حفظ كمسودة» يضيف العملية للتصميم دون نشرها. «حفظ ونشر» يحفظ تصميم النظام كاملًا ويجعلها قابلة للتشغيل والأزرار. يمكنك العودة وتعديلها في أي وقت من الصفحة الرئيسية.";
            }
            catch (HudHudException ex)
            {
                summary.Text = "لا يمكن البناء بعد: " + ex.UserMessage + "\nارجع للمراحل السابقة لتصحيح الإجابات.";
            }
        }
        Fill();
        var body = Ui.Col(Ui.Text("المرحلة السابعة: الاعتماد", Sz(18), true), summary, Ui.Btn("تحديث الملخص", () => Fill()));
        body.Margin = new Thickness(12);
        return (Kit.Scroll(body), null);
    }

    private void FinishWizard(OperationWizardSpec spec, bool publish, Action close)
    {
        Ui.Run(() =>
        {
            var errors = OperationWizard.ValidateSpec(spec);
            if (errors.Count > 0) { Ui.Info("أكمل إجابات المعالج أولًا:\n" + string.Join("\n", errors)); return; }
            ComplexOperation op;
            try { op = OperationWizard.Build(spec, _w.Design); }
            catch (HudHudException ex) { Ui.Info("لا يمكن بناء العملية: " + ex.UserMessage); return; }
            if (publish)
            {
                try { _w.S.Sys.Operations.Validate(op); }
                catch (HudHudException ex) { Ui.Info("لا يمكن النشر بعد:\n" + ex.UserMessage + "\nراجع التحليل في «تحليل العملية» بعد الحفظ كمسودة."); return; }
            }
            AddDraft(op);
            ScreenDef? targetScreen = null;
            if (spec.CreateScreen && !string.IsNullOrWhiteSpace(spec.ScreenName))
            {
                var baseName = spec.ScreenName.Trim();
                var unique = baseName;
                int n = 2;
                while (_w.Design.Screens.Any(s => string.Equals(s.Name, unique, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Title, unique, StringComparison.OrdinalIgnoreCase)))
                    unique = $"{baseName} {n++}";
                _w.Change("إضافة شاشة من معالج العمليات", () =>
                {
                    targetScreen = new ScreenDef { Name = unique, Title = baseName, Width = 1200, Height = 760 };
                    _w.Design.Screens.Add(targetScreen);
                });
            }
            else if (!string.IsNullOrWhiteSpace(spec.ExistingScreenId))
            {
                targetScreen = _w.Design.Screen(spec.ExistingScreenId) ?? _w.Design.Screens.FirstOrDefault(s => s.Id == spec.ExistingScreenId);
            }
            if (spec.CreateButton && targetScreen is not null)
            {
                var buttonSpec = new OperationButtonSpec
                {
                    ButtonName = "Run_" + op.OperationId[..8],
                    ButtonText = string.IsNullOrWhiteSpace(spec.ButtonText) ? "تشغيل العملية" : spec.ButtonText.Trim(),
                    ActionChoiceId = "run-operation",
                    OperationId = op.OperationId,
                    ShowResult = spec.ButtonShowResult,
                    X = 40,
                    Y = (targetScreen.Components.Count == 0 ? 40 : targetScreen.Components.Max(c => c.Y + c.Height) + 24)
                };
                var component = OperationButtonBuilder.BuildButton(buttonSpec);
                var screen = targetScreen;
                _w.Change("إضافة زر تشغيل العملية للشاشة", () => screen.Components.Add(component));
            }
            if (publish)
            {
                _w.Change("نشر العملية من المعالج", () =>
                {
                    var current = _w.Design.ComplexOperations.First(o => o.OperationId == op.OperationId);
                    current.Status = OperationStatus.Published;
                    Touch(current);
                });
                _w.Save();
            }
            close();
            ShowSimple();
            _status.Text = publish
                ? $"نُشرت «{op.Name}» وحُفظ تصميم النظام. جرّبها من «اختبار سريع» أو اربطها بزر من «زر جديد في شاشة»."
                : $"حُفظت «{op.Name}» كمسودة. راجعها في الوضع المبسط أو المتقدم، حلّلها، اختبرها، ثم انشرها.";
            SavePrefs();
        }, "إنهاء المعالج");
    }
}
