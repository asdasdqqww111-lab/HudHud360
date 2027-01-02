using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;

namespace HudHud360.App.Manager;

/// <summary>
/// HudHud UI Gallery (Manager tab): every control shown here is the real production component from the
/// HudHud UI Kit — buttons actually count clicks, the split/dropdown buttons open real menus, the toast
/// really pops, the segmented control really switches, inputs really edit, and the icon grid renders the
/// shipped Tabler geometry set. Nothing in this page is a picture or a mock-up.
/// </summary>
public static class UiGallery
{
    public static FrameworkElement Build()
    {
        var page = new StackPanel { Margin = new Thickness(4, 0, 4, 16) };
        page.Children.Add(Ui.Title("معرض مكونات HudHud UI Kit"));
        page.Children.Add(Ui.Text("كل عنصر هنا مكون إنتاجي حقيقي من حزمة التصميم — جرّب الأزرار والقوائم والبطاقات والحقول والأيقونات والتنبيهات والحركة. التبديل بين الوضع الليلي والنهاري وعالي التباين ينعكس هنا فورًا بنفس رموز الثيم.", 13, muted: true));
        page.Children.Add(ButtonsSection());
        page.Children.Add(CardsSection());
        page.Children.Add(InputsSection());
        page.Children.Add(IconsSection());
        page.Children.Add(ColorsSection());
        page.Children.Add(ScrollSection());
        page.Children.Add(MotionSection());
        page.Children.Add(TemplatesSection());
        return new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private static Border Section(string title, string icon, UIElement content) =>
        UiKit.SectionCard(title, content, icon, "Hh.CardElevated");

    private static FrameworkElement ButtonsSection()
    {
        var clicks = Ui.Text("نقرات الأزرار: 0", 13, muted: true);
        var count = 0;
        void Bump(UiButtonVariant v)
        {
            count++;
            clicks.Text = $"نقرات الأزرار: {count} (آخر نوع: {v})";
        }
        var rows = new StackPanel();
        rows.Children.Add(Ui.Row(
            UiKit.CreateButton("أساسي", UiButtonVariant.Primary, () => Bump(UiButtonVariant.Primary), icon: "check"),
            UiKit.CreateButton("ثانوي", UiButtonVariant.Secondary, () => Bump(UiButtonVariant.Secondary)),
            UiKit.CreateButton("شبحي", UiButtonVariant.Ghost, () => Bump(UiButtonVariant.Ghost)),
            UiKit.CreateButton("نصي", UiButtonVariant.Text, () => Bump(UiButtonVariant.Text))));
        rows.Children.Add(Ui.Row(
            UiKit.CreateButton("✓ نجاح", UiButtonVariant.Success, () => Bump(UiButtonVariant.Success)),
            UiKit.CreateButton("! تحذير", UiButtonVariant.Warning, () => Bump(UiButtonVariant.Warning)),
            UiKit.CreateButton("🗑 خطر", UiButtonVariant.Danger, () => Bump(UiButtonVariant.Danger)),
            UiKit.CreateButton("أداة", UiButtonVariant.Toolbar, () => Bump(UiButtonVariant.Toolbar), icon: "settings")));
        var disabled = UiKit.CreateButton("معطّل", UiButtonVariant.Primary, () => { });
        disabled.IsEnabled = false;
        var loading = UiKit.CreateButton("تحميل تجريبي", UiButtonVariant.Secondary, () => { });
        loading.Click += async (_, _) =>
        {
            UiKit.SetLoading(loading, true);
            await System.Threading.Tasks.Task.Delay(1400);
            UiKit.SetLoading(loading, false);
            Bump(UiButtonVariant.Secondary);
        };
        rows.Children.Add(Ui.Row(disabled, loading, clicks));
        var smart = new StackPanel { Orientation = Orientation.Horizontal };
        smart.Children.Add(UiKit.SplitButton("حفظ", () => Bump(UiButtonVariant.Split),
        [
            ("حفظ كمسودة", () => Bump(UiButtonVariant.Split), "device-floppy"),
            ("حفظ وجديد", () => Bump(UiButtonVariant.Split), "plus"),
            ("حفظ وطباعة", () => Bump(UiButtonVariant.Split), "printer")
        ]));
        smart.Children.Add(UiKit.DropdownButton("إجراءات إضافية",
        [
            ("بحث", () => Bump(UiButtonVariant.Dropdown), "search"),
            ("تصدير", () => Bump(UiButtonVariant.Dropdown), "download"),
            ("حذف المحدد", () => Bump(UiButtonVariant.Danger), "trash")
        ], tooltip: "قائمة منسدلة حقيقية"));
        var fab = UiKit.CreateButton("+", UiButtonVariant.Fab, () => Bump(UiButtonVariant.Fab), tooltip: "زر عائم لإجراء رئيسي واحد");
        var fabHost = new Border { Height = 64, Margin = new Thickness(0, 6, 0, 0) };
        fab.HorizontalAlignment = HorizontalAlignment.Left;
        fab.VerticalAlignment = VerticalAlignment.Center;
        fabHost.Child = fab;
        rows.Children.Add(smart);
        rows.Children.Add(fabHost);
        var segmentLabel = Ui.Text("المقطع المختار: الأول", 13, muted: true);
        var segments = UiKit.Segmented(["الأول", "الثاني", "الثالث"], 0, i => segmentLabel.Text = $"المقطع المختار: {new[] { "الأول", "الثاني", "الثالث" }[i]}");
        rows.Children.Add(segments);
        rows.Children.Add(segmentLabel);
        return Section("الأزرار والمقاطع", "layout-grid", rows);
    }

    private static FrameworkElement CardsSection()
    {
        var stats = new WrapPanel();
        stats.Children.Add(UiKit.StatCard("سجلات اليوم", "128", "database", "آخر تحديث الآن"));
        stats.Children.Add(UiKit.StatCard("المستخدمون", "42", "users"));
        var alerts = UiKit.StatCard("تنبيهات", "3", "bell", "تحتاج مراجعة");
        stats.Children.Add(alerts);
        var body = new StackPanel();
        body.Children.Add(stats);
        var detail = new StackPanel();
        detail.Children.Add(Ui.Text("بطاقة قسم بعنوان وأيقونة ومحتوى حقيقي. تُستخدم لبناء لوحات المعلومات والصفحات.", 13));
        detail.Children.Add(UiKit.ProgressRow("نسبة اكتمال الإدخال اليوم", 72));
        detail.Children.Add(UiKit.ProgressRow("جارٍ المزامنة…"));
        var head = new DockPanel();
        var badge = UiKit.Badge("جديد");
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge);
        head.Children.Add(UiKit.Chip("وسم: لوحة معلومات"));
        detail.Children.Add(head);
        body.Children.Add(UiKit.SectionCard("بطاقة قسم", detail, "layout-dashboard"));
        var accent = new Border { Child = Ui.Text("بطاقة بحافة مميزة ذهبية (CardAccent) — مرّر فوقها في النوع Hover لترى التفاعل.", 13) };
        accent.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardHover");
        body.Children.Add(accent);
        var expander = new Expander { Header = "بطاقة قابلة للتوسيع والطي (Expander حقيقي)" };
        expander.Content = Ui.Text("المحتوى هنا يظهر عند توسيع البطاقة ويختفي عند طيها — بنفس نمط Expander المستخدم في كل الاستوديوهات.", 13);
        body.Children.Add(expander);
        return Section("البطاقات ولوحات المؤشرات", "chart-bar", body);
    }

    private static FrameworkElement InputsSection()
    {
        var body = new StackPanel();
        var nameBox = new TextBox { MinHeight = 36 };
        Hint.SetText(nameBox, "اكتب اسمًا…");
        System.Windows.Automation.AutomationProperties.SetName(nameBox, "حقل نصي تجريبي في المعرض");
        var echo = Ui.Text("عدد الأحرف: 0", 13, muted: true);
        nameBox.TextChanged += (_, _) => echo.Text = $"عدد الأحرف: {nameBox.Text.Length}";
        body.Children.Add(Ui.Labeled("حقل نصي", nameBox));
        body.Children.Add(echo);
        var combo = new ComboBox { MinHeight = 36 };
        combo.Items.Add("الخيار الأول");
        combo.Items.Add("الخيار الثاني");
        combo.Items.Add("الخيار الثالث");
        combo.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(combo, "قائمة اختيار تجريبية في المعرض");
        body.Children.Add(Ui.Labeled("قائمة اختيار", combo));
        var tog = new CheckBox { Content = "مفتاح تبديل (Toggle)", Style = (Style)Application.Current.FindResource("Hh.Toggle") };
        body.Children.Add(tog);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 40, Margin = new Thickness(0, 6, 0, 0) };
        var sliderEcho = Ui.Text("قيمة المنزلق: 40", 13, muted: true);
        slider.ValueChanged += (_, e) => sliderEcho.Text = $"قيمة المنزلق: {e.NewValue:0}";
        body.Children.Add(Ui.Labeled("منزلق", slider));
        body.Children.Add(sliderEcho);
        body.Children.Add(Ui.Labeled("تاريخ", new DatePicker { MinHeight = 36 }));
        return Section("حقول الإدخال", "forms", body);
    }

    private static FrameworkElement IconsSection()
    {
        var grid = new WrapPanel();
        foreach (var name in UiKit.IconNames)
        {
            var cell = new StackPanel { Width = 86, Margin = new Thickness(2, 4, 2, 4), HorizontalAlignment = HorizontalAlignment.Center };
            var icon = UiKit.Icon(name, 24);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var caption = Ui.Text(name, 12, muted: true, wrap: false);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            cell.Children.Add(icon);
            cell.Children.Add(caption);
            var tip = new ToolTip { Content = name };
            ToolTipService.SetToolTip(cell, tip);
            grid.Children.Add(cell);
        }
        var body = new StackPanel();
        body.Children.Add(Ui.Text("أيقونات Tabler (رخصة MIT) كرسومات هندسية قابلة للتلوين من الثيم — تُستخدم في الأزرار والبطاقات والتنقل.", 13, muted: true));
        body.Children.Add(grid);
        return Section("الأيقونات", "palette", body);
    }

    private static FrameworkElement ColorsSection()
    {
        var grid = new WrapPanel();
        string[] keys = ["Hh.Bg", "Hh.Surface", "Hh.Surface2", "Hh.Input", "Hh.Primary", "Hh.Accent", "Hh.Text", "Hh.Muted", "Hh.Border", "Hh.Success", "Hh.Warning", "Hh.Danger", "Hh.Info", "Hh.Selection"];
        foreach (var key in keys)
        {
            var cell = new StackPanel { Margin = new Thickness(3) };
            var swatch = new Border { Width = 72, Height = 38, CornerRadius = new CornerRadius(6) };
            swatch.SetResourceReference(Border.BackgroundProperty, key);
            swatch.SetResourceReference(Border.BorderBrushProperty, "Hh.InputBorder");
            swatch.BorderThickness = new Thickness(1);
            cell.Children.Add(swatch);
            cell.Children.Add(Ui.Text(key, 12, muted: true, wrap: false));
            grid.Children.Add(cell);
        }
        var body = new StackPanel();
        body.Children.Add(Ui.Text("رموز الثيم الحية: كل مربع يقرأ لونه من مورد الثيم الحالي، فيتغير فورًا مع الداكن/الفاتح/عالي التباين ومع أي تخصيص محفوظ. الهوية المعتمدة: أسود فحمي وذهبي وأبيض ورمادي.", 13, muted: true));
        body.Children.Add(grid);
        return Section("الألوان والرموز", "palette", body);
    }

    private static FrameworkElement ScrollSection()
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text("قائمة افتراضية (Virtualizing) بـ 200 عنصرًا — مرّر بالعجلة أو بلوحة المفاتيح (أسهم/صفحة). وبجوارها تمرير متداخل: مرّر داخل الصندوق الداخلي ثم حوله.", 13, muted: true));
        var list = new ListBox { Height = 150, Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 1; i <= 200; i++) list.Items.Add($"عنصر القائمة رقم {i}");
        System.Windows.Automation.AutomationProperties.SetName(list, "قائمة تمرير تجريبية في المعرض");
        var inner = new StackPanel();
        for (var i = 1; i <= 40; i++) inner.Children.Add(Ui.Text($"سطر داخلي {i}", 13));
        var innerScroll = new ScrollViewer { Content = inner, Height = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var outerScroll = new ScrollViewer { Content = innerScroll, Height = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 0) };
        body.Children.Add(list);
        body.Children.Add(Ui.Text("تمرّير متداخل (داخلي/خارجي):", 13, muted: true));
        body.Children.Add(outerScroll);
        return Section("القوائم والتمرير", "list", body);
    }

    private static FrameworkElement MotionSection()
    {
        var body = new StackPanel();
        var target = UiKit.Chip("هدف الحركة — اضغط «تشغيل الحركة»");
        var row = Ui.Row(
            UiKit.CreateButton("تنبيه عائم (Toast)", UiButtonVariant.Primary, () =>
            {
                if (Window.GetWindow(body) is { } owner)
                    UiKit.Toast(owner, "تنبيه تجريبي", "هذه رسالة Toast حقيقية من حزمة UI Kit تختفي تلقائيًا.", "bell");
            }, icon: "bell"),
            UiKit.CreateButton("تشغيل الحركة", UiButtonVariant.Secondary, () =>
            {
                HudMotion.SlideUp(target, 220);
            }, icon: "refresh"),
            UiKit.CreateButton("حفظ", UiButtonVariant.Success, () =>
            {
                if (Window.GetWindow(body) is { } owner)
                    UiKit.Toast(owner, "تم الحفظ", "تم تنفيذ الحفظ بنجاح.", "check", "Hh.Success");
            }, icon: "device-floppy"));
        body.Children.Add(row);
        var demo = new Border { Child = target, Margin = new Thickness(0, 8, 0, 0) };
        demo.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Card");
        body.Children.Add(demo);
        body.Children.Add(Ui.Text("الحركة تحترم إعداد «تعطيل الحركة» وتقليل الحركة في شاشة تخصيص المظهر، وتُعطَّل فورًا عند إيقافها.", 13, muted: true));
        return Section("الحركة والتنبيهات", "star", body);
    }

    private static FrameworkElement TemplatesSection()
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text("قوالب إدخال البيانات الجاهزة في Runtime (تُضبط من مصمم النماذج «قالب العرض»، ويستطيع المستخدم تبديلها من نافذة الإدخال مع حفظ اختياره لكل جدول):", 13, muted: true));
        var names = new[]
        {
            ("كلاسيكي احترافي", "أقسام GroupBox مرتبة بأعمدة — الافتراضي الآمن لكل الجداول."),
            ("بطاقات حديثة", "كل قسم بطاقة مرتفعة بظل خفيف وحواف أوسع."),
            ("معالج متعدد الخطوات", "كل قسم خطوة في معالج؛ أو خطوات النموذج الصريحة من المصمم."),
            ("مدمج", "عمود واحد وكثافة Compact للنموذج السريع الطول."),
            ("إدخال سريع", "عمود واحد مع نقل التركيز فورًا لأول حقل للكتابة المباشرة."),
            ("تبويبات الأقسام", "كل قسم تبويب مستقل بتنقل حر بين الأقسام."),
            ("بيانات كثيفة", "أعمدة كثيرة بتسميات جانبية inline لجداول البيانات الكبيرة."),
            ("سجلات ووثائق", "عمود قراءة متمركز بعرض 800 وعناوين بخط ذهبي للسجلات والخطابات."),
            ("عمليات مالية وحسابية", "أقسام كلاسيكية مع شريط ملخص مالي حي يجمع المبالغ المدخلة فورًا.")
        };
        foreach (var (name, desc) in names)
        {
            body.Children.Add(Ui.Row(UiKit.Badge("قالب"), Ui.Text($"{name} — {desc}", 13)));
        }
        body.Children.Add(Ui.Text("أساليب العرض النافذة/اللوحة الجانبية/الصفحة تُضبط من «طريقة العرض» في مصمم النماذج، والإدخال داخل الجدول يتم عبر محرر الشبكة القابل للتحرير في نتائج الاستعلام.", 13, muted: true));
        return Section("قوالب الإدخال", "forms", body);
    }
}
