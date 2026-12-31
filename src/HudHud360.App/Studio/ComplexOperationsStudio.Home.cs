using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

/// <summary>Shell of the reworked studio: home dashboard, simple guided mode, advanced flow editor host, mode switching and prefs/autosave.</summary>
public sealed partial class ComplexOperationsStudio
{
    private OperationStudioPreferences _prefs = new();
    private FrameworkElement? _editorRoot;
    private FrameworkElement? _homeView;
    private FrameworkElement? _simpleView;
    private readonly ContentControl _shellHost = new();
    private string _viewMode = "home";
    private bool _homeBuilt;
    private bool _simpleBuilt;
    private bool _refreshingSimple;
    private readonly TextBox _homeSearch = new();
    private readonly Dictionary<string, ListBox> _homeLists = new();
    private readonly TextBlock _homeHint = Ui.Text("", 14, wrap: true);
    private readonly TextBlock _homeSummary = Ui.Text("", 13, muted: true, wrap: true);
    private readonly ListBox _simpleSteps = new();
    private readonly ListBox _simpleIssues = new();
    private readonly TextBlock _simpleIssueHint = Ui.Text("", 13, wrap: true);
    private readonly TextBlock _simpleSummary = Ui.Text("", 13, wrap: true);
    private readonly TextBlock _simpleHelp = Ui.Text("", 13, muted: true, wrap: true);
    private Button? _modeHomeBtn, _modeSimpleBtn, _modeAdvancedBtn, _continueBtn, _autoSaveBtn;
    private DispatcherTimer? _autoTimer;
    private int _dirtyTicks;
    private int _timerTick;

    private string PrefsRoot => _w.S.Sys.Context.Paths.Root;

    private double Sz(double size) => Math.Max(12, size * _prefs.FontScale);

    private void InitShell()
    {
        _prefs = OperationStudioPreferences.Load(PrefsRoot);
        _modeHomeBtn = Ui.Btn("🏠 الرئيسية", ShowHome, tooltip: "صفحة الاستوديو الرئيسية: عملياتك وخطوتك التالية");
        _modeSimpleBtn = Ui.Btn("الوضع المبسط", ShowSimple, tooltip: "خطوات مرتبة وتحليل واختبار وشرح ومساعدة — دون تعقيد اللوحة");
        _modeAdvancedBtn = Ui.Btn("الوضع المتقدم", ShowAdvanced, tooltip: "لوحة التدفق الكاملة والخصائص والمصحح");
        var bar = Kit.Tools(
            _modeHomeBtn, _modeSimpleBtn, _modeAdvancedBtn,
            Ui.Btn("＋ إنشاء عملية (معالج)", OpenWizard, "Hh.PrimaryButton", "معالج من سبع مراحل يبني عملية حقيقية خطوة بخطوة"),
            Ui.Btn("تحليل العملية", ShowAnalysisDialog, tooltip: "فحص شامل: خطوات غير مرتبطة، مراجع مكسورة، جداول وحقول، معادلات"),
            Ui.Btn("شرح العملية", ShowExplanationDialog, tooltip: "ملخص أمين لمنطق العملية كما هو معرّف الآن"),
            Ui.Btn("اختبار سريع", () => { ShowSimple(); }, tooltip: "معاينة آمنة في الوضع المبسط — الكتابات تُتراجع والملفات لا تُكتب"),
            Ui.Btn("منشئ معادلة مرئي", () => VisualFormulaBuilder("", "معادلة جديدة"), tooltip: "ابنِ معادلة من حقل وعملية وقيمة دون كتابة صيغة تقنية"),
            Ui.Btn("زر جديد في شاشة", ButtonWizardDialog, tooltip: "أنشئ زرًا حقيقيًا على شاشة واربطه بإجراء (تشغيل عملية/فتح شاشة/حفظ...)"),
            Ui.Btn("تكامل المستندات", OfficeWizardDialog, tooltip: "أضف خطوة Word أو Excel أو PowerPoint حقيقية للعملية الحالية"),
            Ui.Btn("؟ المساعدة", ContextHelpForSelection, tooltip: "مركز المساعدة والمساعدة السياقية للعنصر المحدد"),
            Ui.Btn("🎓 الدروس", LessonsDialog, tooltip: "دروس تفاعلية على مسودة معزولة وآمنة"),
            _autoSaveBtn = Ui.Btn(_prefs.AutoSave ? "حفظ تلقائي: يعمل" : "حفظ تلقائي: متوقف", ToggleAutoSave, tooltip: "حفظ تصميم النظام تلقائيًا بعد التعديل بثوانٍ"),
            Ui.Btn("خط −", () => ChangeFontScale(-0.1), tooltip: "تصغير خط الواجهات المبسطة"),
            Ui.Btn("خط ＋", () => ChangeFontScale(0.1), tooltip: "تكبير خط الواجهات المبسطة"));
        AutomationProperties.SetName(bar, "شريط أوضاع الاستوديو وأدواته");
        var shell = new DockPanel { FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(4) };
        var barHost = new Border { Child = bar, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2) };
        barHost.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        DockPanel.SetDock(barHost, Dock.Top);
        shell.Children.Add(barHost);
        shell.Children.Add(_shellHost);
        AutomationProperties.SetName(_shellHost, "محتوى الاستوديو");
        View = shell;
        _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _autoTimer.Tick += (_, _) => AutoTick();
        _autoTimer.Start();
        if (_prefs.AdvancedMode) ShowAdvanced(); else ShowHome();
    }

    private void ToggleAutoSave()
    {
        _prefs.AutoSave = !_prefs.AutoSave;
        SavePrefs();
        if (_autoSaveBtn is not null) _autoSaveBtn.Content = _prefs.AutoSave ? "حفظ تلقائي: يعمل" : "حفظ تلقائي: متوقف";
        _status.Text = _prefs.AutoSave ? "الحفظ التلقائي يعمل: يُحفظ تصميم النظام بعد ثوانٍ من أي تعديل." : "الحفظ التلقائي متوقف. احفظ يدويًا بزر «حفظ» أو Ctrl+S.";
    }

    private void ChangeFontScale(double delta)
    {
        _prefs.FontScale = Math.Clamp(_prefs.FontScale + delta, 0.85, 1.4);
        SavePrefs();
        _homeBuilt = false; _simpleBuilt = false;
        Ui.Run(_viewMode switch { "simple" => (Action)ShowSimple, "advanced" => ShowAdvanced, _ => ShowHome });
    }

    private void SavePrefs()
    {
        if (Current is { } op) _prefs.LastOperationId = op.OperationId;
        _prefs.Save(PrefsRoot);
    }

    private void AutoTick()
    {
        _timerTick++;
        if (_prefs.AutoSave && _w.IsDirty)
        {
            if (++_dirtyTicks >= 2)
            {
                _dirtyTicks = 0;
                Ui.Run(() => _w.Save(), "حفظ تلقائي");
                _status.Text = "تم الحفظ التلقائي لتصميم النظام.";
            }
        }
        else _dirtyTicks = 0;
        if (_viewMode == "home" && _timerTick % 3 == 0) RefreshHomeSafe();
    }

    private void MarkModeButtons()
    {
        void Set(Button? b, bool active)
        {
            if (b is null) return;
            if (active) b.SetResourceReference(FrameworkElement.StyleProperty, "Hh.PrimaryButton");
            else b.ClearValue(FrameworkElement.StyleProperty); // NOT Style=null: that blocks the implicit themed button style (light Aero chrome under pale text)
        }
        Set(_modeHomeBtn, _viewMode == "home");
        Set(_modeSimpleBtn, _viewMode == "simple");
        Set(_modeAdvancedBtn, _viewMode == "advanced");
    }

    private void ShowHome()
    {
        _viewMode = "home";
        _homeView ??= BuildHomeView();
        _homeBuilt = true;
        _shellHost.Content = _homeView;
        MarkModeButtons();
        _prefs.AdvancedMode = false;
        SavePrefs();
        RefreshHomeSafe();
    }

    private void ShowSimple()
    {
        _viewMode = "simple";
        _simpleView ??= BuildSimpleView();
        _simpleBuilt = true;
        _shellHost.Content = _simpleView;
        MarkModeButtons();
        _prefs.AdvancedMode = false;
        RefreshSimplePanelsSafe();
        SavePrefs();
    }

    private void ShowAdvanced()
    {
        _viewMode = "advanced";
        if (_editorRoot is not null) _shellHost.Content = _editorRoot;
        MarkModeButtons();
        _prefs.AdvancedMode = true;
        SavePrefs();
    }

    private FrameworkElement BuildHomeView()
    {
        var title = Ui.Text("استوديو العمليات المعقدة", Sz(21), true, wrap: true);
        title.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        var intro = Ui.Text("ابنِ عمليات من خطوات مترابطة: مدخلات ← حسابات وشروط ← حفظ أو إصدار مستند ← نتيجة. كل عملية تُختبر بمعاينة آمنة قبل النشر، دون حاجة لمعرفة البرمجة.", Sz(14), wrap: true);
        var actions = Kit.Tools(
            Ui.Btn("＋ إنشاء عملية جديدة", OpenWizard, "Hh.PrimaryButton", "معالج إرشادي من سبع مراحل"),
            _continueBtn = Ui.Btn("متابعة آخر عملية", ContinueLast, tooltip: "افتح آخر عملية عدّلتها"),
            Ui.Btn("البدء من قالب", Templates, tooltip: "قوالب جاهزة قابلة للتعديل"),
            Ui.Btn("🎓 مركز التعلم والدروس", LessonsDialog, tooltip: "تعلّم بالممارسة على مسودة معزولة"),
            Ui.Btn("؟ مركز المساعدة", () => HelpDialog(null), tooltip: "شرح كل أداة وأسئلتك الشائعة"));
        Hint.SetText(_homeSearch, "🔍 بحث في العمليات بالاسم أو الوصف أو الفئة…");
        AutomationProperties.SetName(_homeSearch, "بحث في عمليات الصفحة الرئيسية");
        Ui.Debounce(_homeSearch, RefreshHomeSafe, 160);
        Kit.LiveStatus(_homeHint);

        var listsGrid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        listsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        string[] keys = ["saved", "fix", "incomplete", "fav"];
        string[] captions = ["العمليات المحفوظة", "تحتاج إلى إصلاح", "غير مكتملة", "المفضلة"];
        for (int i = 0; i < keys.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var list = new ListBox { MinHeight = 130 };
            AutomationProperties.SetName(list, captions[i]);
            _homeLists[keys[i]] = list;
            list.SelectionChanged += (_, _) => UpdateHomeSummary();
            list.MouseDoubleClick += (_, _) => OpenHomeSelection();
            list.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { OpenHomeSelection(); e.Handled = true; }
            };
            var head = Ui.Text(captions[i], Sz(15), true);
            var panel = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            panel.Children.Add(head);
            panel.Children.Add(list);
            var bordered = Kit.Panel(panel);
            Grid.SetColumn(bordered, col); Grid.SetRow(bordered, row);
            listsGrid.Children.Add(bordered);
        }

        var openRow = Kit.Tools(
            Ui.Btn("فتح العملية المحددة", OpenHomeSelection, "Hh.PrimaryButton"),
            Ui.Btn("تحليلها", ShowAnalysisDialog),
            Ui.Btn("شرحها", ShowExplanationDialog));
        var sectionsRow = Kit.Tools(
            Ui.Text("أقسام الاستوديو:", Sz(14), true),
            Ui.Btn("🖥 الشاشات والبطاقات والأزرار", () => GoSection("الشاشات"), tooltip: "تصميم الشاشات والبطاقات والأزرار والإجراءات"),
            Ui.Btn("🗄 البيانات والجداول", () => GoSection("البيانات"), tooltip: "الجداول والحقول والعلاقات"),
            Ui.Btn("🔗 الاستعلامات", () => GoSection("الاستعلامات"), tooltip: "استوديو الاستعلامات وجداول النتائج"),
            Ui.Btn("⚖ القواعد", () => GoSection("القواعد"), tooltip: "قواعد الأعمال والشروط"),
            Ui.Btn("🧩 الكتل", () => GoSection("استوديو الكتل"), tooltip: "مخططات الكتل"),
            Ui.Btn("📄 التقارير", () => GoSection("التقارير"), tooltip: "التقارير والرؤوس والتذييلات"),
            Ui.Btn("🔀 سير العمل", () => GoSection("سير العمل"), tooltip: "أتمتة العمليات المجدولة والمحفزة"));

        var body = Ui.Col(title, intro, _homeHint, actions, _homeSearch, listsGrid, openRow, _homeSummary, sectionsRow);
        body.Margin = new Thickness(12, 8, 12, 8);
        return Kit.Scroll(body);
    }

    private void GoSection(string title)
    {
        if (!_w.ShowSection(title)) Ui.Info($"لم يُعثر على قسم «{title}» في هذا الاستوديو.");
    }

    private void ContinueLast()
    {
        var id = Current?.OperationId ?? _prefs.LastOperationId;
        var op = id is null ? null : _w.Design.ComplexOperations.FirstOrDefault(o => o.OperationId == id);
        if (op is null) { Ui.Info("لا توجد عملية سابقة لمتابعتها بعد. أنشئ عملية جديدة للبدء."); return; }
        Open(op.OperationId);
        ShowSimple();
    }

    private void OpenHomeSelection()
    {
        var id = SelectedHomeId();
        if (id is null) { Ui.Info("اختر عملية من القوائم أولًا."); return; }
        Open(id);
        ShowSimple();
    }

    private string? SelectedHomeId()
    {
        foreach (var list in _homeLists.Values)
            if (list.SelectedItem is ListBoxItem { Tag: string id }) return id;
        return null;
    }

    private void UpdateHomeSummary()
    {
        var id = SelectedHomeId();
        var op = id is null ? null : _w.Design.ComplexOperations.FirstOrDefault(o => o.OperationId == id);
        if (op is null) { _homeSummary.Text = ""; return; }
        var ex = OperationExplainer.Explain(op, _w.Design);
        var health = OperationAnalyzer.HealthText(OperationAnalyzer.HealthOf(op, _w.Design));
        _homeSummary.Text = $"«{op.Name}» — {ex.StatusText} — الحالة: {health}\n{ex.Goal}\nالخطوات: {op.Nodes.Count} • المدخلات: {ex.Inputs.Count} • الجداول: {(ex.Tables.Count == 0 ? "لا شيء" : string.Join("، ", ex.Tables))}";
    }

    private void RefreshHomeSafe()
    {
        if (!_homeBuilt || _homeView is null) return;
        Ui.Run(RefreshHomeLists);
    }

    private void RefreshHomeLists()
    {
        var term = Kit.SearchKey(_homeSearch.Text);
        var design = _w.Design;
        var ops = design.ComplexOperations
            .Where(o => Kit.SearchKey($"{o.Name} {o.EnglishName} {o.Category} {o.Description}").Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.UpdatedAt).ToList();
        var health = ops.ToDictionary(o => o.OperationId, o => OperationAnalyzer.HealthOf(o, design));

        void Fill(string key, IEnumerable<ComplexOperation> items, string emptyText)
        {
            if (!_homeLists.TryGetValue(key, out var list)) return;
            var keep = (list.SelectedItem as ListBoxItem)?.Tag as string;
            list.Items.Clear();
            foreach (var op in items)
            {
                var item = Kit.Item($"{(op.Favorite ? "★ " : "")}{op.Name}\n{Status(op.Status)} • {op.Category} • {OperationAnalyzer.HealthText(health[op.OperationId])} • {op.UpdatedAt.ToLocalTime():g}", op.OperationId,
                    $"{op.Description}\n{op.Nodes.Count} خطوة");
                list.Items.Add(item);
                if (keep == op.OperationId || Current?.OperationId == op.OperationId && keep is null) list.SelectedItem = item;
            }
            if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content = emptyText, IsEnabled = false });
        }

        Fill("saved", ops.Where(o => o.Status != OperationStatus.Archived), "لا توجد عمليات محفوظة بعد — أنشئ أول عملية.");
        Fill("fix", ops.Where(o => health[o.OperationId] == OperationHealth.NeedsFix), "لا شيء يحتاج إصلاحًا. أحسنت!");
        Fill("incomplete", ops.Where(o => health[o.OperationId] == OperationHealth.Incomplete), "لا توجد عمليات غير مكتملة.");
        Fill("fav", ops.Where(o => o.Favorite), "لا توجد عمليات مفضلة — ضع نجمة على عملية لتثبيتها هنا.");

        _continueBtn!.IsEnabled = Current is not null || !string.IsNullOrWhiteSpace(_prefs.LastOperationId);
        _homeHint.Text =
            ops.Count == 0 ? "الخطوة التالية: أنشئ عمليتك الأولى من الزر بالأسفل («إنشاء عملية جديدة») أو ابدأ من قالب جاهز." :
            ops.Any(o => health[o.OperationId] == OperationHealth.NeedsFix) ? "الخطوة التالية: افتح العمليات التي «تحتاج إلى إصلاح» وشغّل «تحليل العملية» لإصلاحها خطوة بخطوة." :
            ops.Any(o => health[o.OperationId] == OperationHealth.Incomplete) ? "الخطوة التالية: أكمل عملياتك «غير المكتملة» — التحليل يوضح الناقص بالضبط (مسار ناقص أو خطوة غير مرتبطة)." :
            "كل عملياتك سليمة التحليل. يمكنك إنشاء عملية جديدة أو تطوير عملية قائمة من القوائم بالأسفل.";
        UpdateHomeSummary();
        ListOperations();
    }

    private FrameworkElement BuildSimpleView()
    {
        var stepsHead = Ui.Row(Ui.Text("خطوات العملية بالترتيب", Sz(15), true), Ui.Btn("الوضع المتقدم (لوحة التدفق)", ShowAdvanced, tooltip: "حرّك الخطوات واربطها بصريًا على اللوحة"));
        AutomationProperties.SetName(_simpleSteps, "خطوات العملية مرتبة");
        _simpleSteps.SelectionChanged += (_, _) =>
        {
            if (_refreshingSimple) return;
            if (_simpleSteps.SelectedItem is ListBoxItem { Tag: string id } && !string.IsNullOrWhiteSpace(id))
            {
                SelectNodes([id]);
            }
        };
        var stepsPanel = new DockPanel();
        DockPanel.SetDock(stepsHead, Dock.Top);
        stepsPanel.Children.Add(stepsHead);
        stepsPanel.Children.Add(_simpleSteps);

        var issueHead = Ui.Row(Ui.Text("تحليل العملية", Sz(15), true), Ui.Btn("إعادة التحليل", () => RefreshSimplePanelsSafe()));
        AutomationProperties.SetName(_simpleIssues, "نتائج تحليل العملية");
        _simpleIssues.SelectionChanged += (_, _) =>
        {
            if (_simpleIssues.SelectedItem is ListBoxItem { Tag: OperationDiagnostic d })
            {
                _simpleIssueHint.Text = d.Message + (string.IsNullOrWhiteSpace(d.FixHint) ? "" : $"\nالإصلاح: {d.FixHint}");
                if (!string.IsNullOrWhiteSpace(d.NodeId)) SelectNodes([d.NodeId!]);
            }
        };
        _simpleIssues.MouseDoubleClick += (_, _) => ShowAdvanced();
        var issuesPanel = new DockPanel();
        DockPanel.SetDock(_simpleIssueHint, Dock.Bottom);
        DockPanel.SetDock(issueHead, Dock.Top);
        issuesPanel.Children.Add(_simpleIssueHint);
        issuesPanel.Children.Add(issueHead);
        issuesPanel.Children.Add(_simpleIssues);

        var mid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var stepsCard = Kit.Panel(stepsPanel); Grid.SetColumn(stepsCard, 0); mid.Children.Add(stepsCard);
        var issuesCard = Kit.Panel(issuesPanel); Grid.SetColumn(issuesCard, 1); mid.Children.Add(issuesCard);

        var testPanel = BuildTestPanel();
        var testCard = Kit.Panel(testPanel);
        testCard.MaxHeight = 330;

        var helpHead = Ui.Row(Ui.Text("مساعدة العنصر المحدد", Sz(15), true), Ui.Btn("كل المساعدة والدروس", () => HelpDialog(null)));
        var helpPanel = new DockPanel();
        DockPanel.SetDock(helpHead, Dock.Top);
        helpPanel.Children.Add(helpHead);
        DockPanel.SetDock(helpPanel, Dock.Bottom);
        helpPanel.Children.Add(Kit.Scroll(_simpleHelp));
        _simpleHelp.MaxHeight = 150;

        var root = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
        var summaryScroll = Kit.Scroll(_simpleSummary); summaryScroll.MaxHeight = 120;
        DockPanel.SetDock(summaryScroll, Dock.Top);
        DockPanel.SetDock(testCard, Dock.Bottom);
        DockPanel.SetDock(helpPanel, Dock.Bottom);
        root.Children.Add(summaryScroll);
        root.Children.Add(testCard);
        root.Children.Add(helpPanel);
        root.Children.Add(mid);
        return root;
    }

    private void RefreshSimplePanelsSafe()
    {
        if (!_simpleBuilt || _simpleView is null || _refreshingSimple) return;
        _refreshingSimple = true;
        try { RefreshSimplePanels(); }
        finally { _refreshingSimple = false; }
    }

    private void RefreshSimplePanels()
    {
        var op = Current;
        _simpleSteps.Items.Clear();
        _simpleIssues.Items.Clear();
        if (op is null)
        {
            _simpleSummary.Text = "اختر عملية من الصفحة الرئيسية أو أنشئ عملية جديدة للبدء.";
            _simpleIssueHint.Text = "";
            _simpleHelp.Text = OperationHelp.Get("start")!.Body;
            RefreshTestPanel();
            return;
        }
        var ex = OperationExplainer.Explain(op, _w.Design);
        _simpleSummary.Text = $"«{op.Name}» — {ex.StatusText} — آخر تعديل {ex.LastModifiedText}\n{ex.Goal}";
        for (int i = 0; i < ex.Steps.Count; i++)
            _simpleSteps.Items.Add(Kit.Item(ex.Steps[i], ex.StepNodeIds.ElementAtOrDefault(i) ?? "", ex.Steps[i]));
        foreach (var d in ex.Issues)
        {
            var icon = d.Severity switch { OperationDiagnosticSeverity.Error => "⛔", OperationDiagnosticSeverity.Warning => "⚠", _ => "ℹ" };
            _simpleIssues.Items.Add(Kit.Item($"{icon} {d.Message}", d, d.FixHint ?? ""));
        }
        if (ex.Issues.Count == 0)
            _simpleIssues.Items.Add(new ListBoxItem { Content = "✓ لا توجد أخطاء أو تحذيرات في التحليل.", IsEnabled = false });
        _simpleIssueHint.Text = ex.Issues.Count == 0 ? "التحليل نظيف. تابع بالتطوير أو الاختبار." : "انقر أي نتيجة للانتقال إلى العنصر. الإصلاح دائمًا بيدك — لا يغيّر التحليل المنطق تلقائيًا.";
        var topics = Single is { } node ? OperationHelp.ForNode(node.Kind) : OperationHelp.Search("ابدأ");
        _simpleHelp.Text = string.Join("\n\n", topics.Take(2).Select(t => $"{t.Title}\n{t.Body}\nمثال: {t.Example}"));
        RefreshTestPanel();
    }
}
