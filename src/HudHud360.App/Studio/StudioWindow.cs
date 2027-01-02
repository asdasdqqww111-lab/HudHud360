using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Data.Schema;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Studio;

/// <summary>A Studio section (data designer, screen designer, rules...). Sections never hold object references across
/// <see cref="Reload"/>: after undo/redo/save the design object is replaced and sections re-resolve by id.</summary>
public interface IStudioSection
{
    string Title { get; }
    string Icon { get; }
    FrameworkElement View { get; }
    void Reload();
}

/// <summary>The visual designer of one system. Edits a working copy of the design with whole-design undo/redo
/// snapshots; "Save" shows the database migration plan, takes an automatic backup when existing data is affected,
/// applies the migration atomically and records a design version. Data is never dropped silently.</summary>
public sealed class StudioWindow : HhWindow, ISystemWindow, Infrastructure.Layout.ILayoutScope
{
    public SystemSession S { get; }
    public SystemDesign Design { get; private set; }
    public string SystemId => S.SystemId;
    /// <summary>Studio panel layouts are stored per system ({Root}/Layouts/studio-{id}.layout.json).</summary>
    public string LayoutScope => "studio-" + SystemId;
    /// <summary>Named, bounded undo/redo history (Phase 3): whole-design snapshot actions with Arabic
    /// descriptions, 400ms drag-merge, 50 steps per designer scope. Replaces the raw JSON stacks.</summary>
    public UndoRedoService UndoRedo { get; } = new();
    private string _activeScope = "الاستوديو";
    private readonly StudioWorkspaceService _workspace = new();
    private readonly WrapPanel _tabStrip = new();
    private string _savedJson;
    private DateTime? _lastPublishTime;
    private readonly ListBox _nav = new();
    private readonly TextBox _filter = new();
    private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly Button _undoBtn, _redoBtn, _saveBtn, _undoMenuBtn, _unpublishedBtn, _schemaHealthBtn;
    private readonly TextBlock _lastPublishText;
    // Descriptors are cheap: create a designer only when it is first selected, then keep its editing state.
    private sealed record Section(string Title, string Icon, Type Designer, Func<IStudioSection> Create)
    {
        private IStudioSection? _value;
        internal IStudioSection Value => _value ??= Create();
        internal string Key { get; } = Kit.SearchKey(Title);
    }
    private readonly List<Section> _sections = [];
    // Phase 4 grouped sidebar state (StudioNavModel): gold active bars + group headers + items by section.
    private Button _aiBtn = null!;
    private readonly Dictionary<ListBoxItem, Border> _navBars = [];
    private readonly Dictionary<Section, ListBoxItem> _navItems = [];
    private readonly Dictionary<Section, ListBoxItem> _navHeaderOf = [];
    private readonly Dictionary<string, ListBoxItem> _navHeaders = [];
    /// <summary>Raised after undo/redo/save replaced the design; sections reload.</summary>
    public event Action? DesignReplaced;

    public StudioWindow(SystemSession session) : base(session.Sys.Context.Info.Name, 1440, 900)
    {
        S = session;
        session.User.Demand(SystemPermission.Design);
        SystemSessions.Attach(session, this);
        WindowState = WindowState.Maximized;
        Design = session.Sys.Context.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        Title = $"الاستوديو — {session.Sys.Context.Info.Name} — {Brand.Name}";

        _saveBtn = Ui.Btn("حفظ وتطبيق", Save, "Hh.PrimaryButton", "حفظ التصميم وتطبيق التغييرات على قاعدة البيانات (Ctrl+S)");
        _undoBtn = Ui.Btn("تراجع", Undo, tooltip: "التراجع (Ctrl+Z)");
        _undoMenuBtn = Ui.Btn("▾", ShowUndoHistory, tooltip: "سجل خطوات التراجع — آخر 10 خطوات للقفز المباشر إلى أي نقطة");
        _redoBtn = Ui.Btn("إعادة", Redo, tooltip: "إعادة التقديم (Ctrl+Y)");
        var run = Ui.Btn("▶ تشغيل", OpenRuntime, tooltip: "فتح بيئة التشغيل (التصميم المحفوظ)");
        Grid? body = null;
        var navToggle = Ui.Btn("", () => { if (body is not null) Infrastructure.Layout.LayoutKit.ToggleSide(body); }, tooltip: "إخفاء/إظهار قائمة الأقسام (Ctrl+B)");
        navToggle.Content = new HudIcon { IconKey = "menu-2", IconSize = 18 };
        var layouts = Ui.Btn("التخطيطات", () => Infrastructure.Layout.LayoutManagerDialog.Show(LayoutScope), tooltip: "حفظ تخطيطات اللوحات وتبديلها واستيرادها وتصديرها وإعادة تعيينها");
        AutomationProperties.SetName(navToggle, "إظهار أو إخفاء الأقسام");
        Kit.LiveStatus(_status);
        var history=new List<ListBoxItem>(); int cursor=-1; bool traveling=false;
        var back=Ui.Btn("رجوع",()=>Travel(-1),tooltip:"الاستوديو السابق · Alt + Left");
        var forward=Ui.Btn("تقدم",()=>Travel(1),tooltip:"الاستوديو التالي · Alt + Right");
        void Travel(int delta)
        {
            var next=cursor+delta;if(next<0 || next>=history.Count)return;
            traveling=true;
            try{_filter.Clear();cursor=next;_nav.SelectedItem=history[next];_nav.ScrollIntoView(history[next]);}
            finally{traveling=false;}
        }
        var diagnose = Ui.Btn("مركز الثقة", () => new SystemHealthWindow(this).ShowDialog(), "Hh.SecondaryButton", "مركز الثقة والسلامة: فحوص محلية بقيم حقيقية — قاعدة البيانات والعلاقات والتخزين والخطوط، دون أي اتصال خارجي");
        var bar = Kit.Tools(navToggle,back,forward, _saveBtn, _undoBtn, _undoMenuBtn, _redoBtn, run, layouts, diagnose, _status);
        bar.Margin = new Thickness(10, 8, 10, 8);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        barBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        // Phase 4: sections registered in StudioNavModel order; Icon is now a vector icon key (HudIcon).
        _sections.AddRange([
            new Section("البيانات", "database", typeof(DataDesigner), () => new DataDesigner(this)),
            new Section("استوديو العلاقات", "layout-grid", typeof(RelationshipStudio), () => new RelationshipStudio(this)),
            new Section("الاستعلامات", "search", typeof(QueriesDesigner), () => new QueriesDesigner(this)),
            new Section("الشاشات", "layout-dashboard", typeof(ScreenDesigner), () => new ScreenDesigner(this)),
            new Section("لوحات المعلومات", "chart-bar", typeof(DashboardsDesigner), () => new DashboardsDesigner(this)),
            new Section("النماذج", "forms", typeof(FormsDesigner), () => new FormsDesigner(this)),
            new Section("التقارير", "file-text", typeof(ReportsDesigner), () => new ReportsDesigner(this)),
            new Section("التنقل", "menu-2", typeof(NavigationDesigner), () => new NavigationDesigner(this)),
            new Section("الثيم والهوية", "palette", typeof(ThemeDesigner), () => new ThemeDesigner(this)),
            new Section("القواعد", "pencil", typeof(RulesDesigner), () => new RulesDesigner(this)),
            new Section("سير العمل", "activity", typeof(WorkflowsDesigner), () => new WorkflowsDesigner(this)),
            new Section("استوديو الكتل", "puzzle", typeof(BlockStudio), () => new BlockStudio(this)),
            new Section(ComplexOperationsStudio.Caption, "external-link", typeof(ComplexOperationsStudio), () => new ComplexOperationsStudio(this)),
            new Section("المستخدمون والصلاحيات", "users", typeof(SecurityDesigner), () => new SecurityDesigner(this)),
            new Section("الإصدارات", "clock", typeof(VersionsDesigner), () => new VersionsDesigner(this)),
            new Section(StudioNavModel.AuditRouteId, "list", typeof(AuditViewerSection), () => new AuditViewerSection(this)),
            new Section("إعدادات النظام", "settings", typeof(SettingsDesigner), () => new SettingsDesigner(this)),
            new Section("تصحيح الكتل", "alert-triangle", typeof(BlockDebugger), () => new BlockDebugger(this)),
            new Section("البيئة الموحدة", "eye", typeof(UnifiedDesignEnvironment), () => new UnifiedDesignEnvironment(this)),
            new Section(StudioNavModel.AiRouteId, "wand", typeof(SmartBuilder), () => new SmartBuilder(this))
        ]);
        AutomationProperties.SetName(_nav, "أقسام الاستوديو");
        foreach (var group in StudioNavModel.Groups)
        {
            var header = new ListBoxItem { IsEnabled = false, Tag = "__group__" + group.Id, Padding = new Thickness(10, 9, 10, 3), Content = Ui.Text(group.TitleAr, 12.5, bold: true, muted: true) };
            AutomationProperties.SetName(header, group.TitleAr);
            _nav.Items.Add(header);
            _navHeaders[group.Id] = header;
            foreach (var route in group.Routes)
            {
                var sec = _sections.First(x => x.Designer.Name == route.DesignerName);
                var item = BuildNavItem(sec, route);
                _nav.Items.Add(item);
                _navItems[sec] = item;
                _navHeaderOf[sec] = header;
            }
        }
        // AI assistant pinned as a distinct gold button above the groups (Phase 4).
        var aiIcon = new HudIcon { IconKey = "wand", IconSize = 18, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        aiIcon.SetResourceReference(Control.ForegroundProperty, "Hh.OnPrimary");
        var aiText = new TextBlock { Text = "ذكاء هدهد ٣٦٠", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        aiText.SetResourceReference(TextBlock.ForegroundProperty, "Hh.OnPrimary");
        _aiBtn = Ui.Btn("ذكاء هدهد ٣٦٠", () => ShowSection(StudioNavModel.AiRouteId), "Hh.PrimaryButton", "المساعد الذكي المحلي — بناء الأنظمة بالوصف النصي دون اتصال خارجي");
        _aiBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { aiIcon, aiText } };
        _aiBtn.Margin = new Thickness(10, 4, 10, 8);
        _aiBtn.Padding = new Thickness(10, 8, 10, 8);
        var current = Ui.Text("", 16, true, wrap: true);
        current.Margin = new Thickness(14, 6, 14, 6);
        current.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedItem is not ListBoxItem { Tag: Section sec } active) return;
            if(!traveling && (cursor<0 || history[cursor]!=active))
            {
                history.RemoveRange(cursor+1,history.Count-1-cursor);history.Add(active);
                if(history.Count>80)history.RemoveAt(0);cursor=history.Count-1;
            }
            back.IsEnabled=cursor>0;forward.IsEnabled=cursor+1<history.Count;
            foreach (var (navItem, bar) in _navBars) bar.Visibility = ReferenceEquals(navItem, _nav.SelectedItem) ? Visibility.Visible : Visibility.Collapsed;
            current.Text = $"{sec.Title}   /   {S.Sys.Context.Info.Name}";
            _host.Content = Ui.Text("تعذر عرض القسم. اختر قسماً آخر ثم أعد المحاولة.", muted: true, wrap: true);
            Ui.Run(() => { S.Sys.LoadStudio(S.User,sec.Value.Reload); _host.Content = sec.Value.View; }, "تحميل القسم");
            _activeScope = sec.Title;
            Ui.Run(() => OpenOrActivateSectionTab(sec), "فتح تبويب القسم");
        };
        var sidebar = new DockPanel { FlowDirection = FlowDirection.RightToLeft };
        _filter.SetResourceReference(StyleProperty, "Hh.StudioSearch");
        Hint.SetText(_filter, "بحث الأقسام…");
        _filter.ToolTip = "Ctrl+K للبحث، Enter للفتح، Esc للمسح";
        AutomationProperties.SetName(_filter, "بحث في أقسام الاستوديو");
        AutomationProperties.SetAcceleratorKey(_filter, "Ctrl+K");
        var matches = new TextBlock { Margin = new Thickness(8, 0, 8, 6), Visibility = Visibility.Collapsed };
        Kit.LiveStatus(matches);
        _filter.TextChanged += (_, _) =>
        {
            var key = Kit.SearchKey(_filter.Text);
            ApplyNavVisibility();
            int count = _navItems.Values.Count(i => i.Visibility == Visibility.Visible);
            matches.Visibility = key.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            matches.Text = count == 0 ? "لا توجد أقسام مطابقة" : $"الأقسام المطابقة: {count}";
            if (count > 0) _nav.ScrollIntoView(_nav.Items.OfType<ListBoxItem>().First(i => i.Visibility == Visibility.Visible && i.Tag is Section));
        };
        _filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _filter.Clear(); e.Handled = true; }
            else if (e.Key is Key.Enter or Key.Down && _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible && i.Tag is Section) is { } first)
            {
                _nav.SelectedItem = first;
                _nav.ScrollIntoView(first);
                first.Focus(); e.Handled = true;
            }
        };
        DockPanel.SetDock(_filter, Dock.Top); DockPanel.SetDock(matches, Dock.Top); DockPanel.SetDock(_aiBtn, Dock.Top);
        sidebar.Children.Add(_filter); sidebar.Children.Add(matches); sidebar.Children.Add(_aiBtn); sidebar.Children.Add(_nav);
        var navBorder = new Border { Child = sidebar, BorderThickness = new Thickness(1, 0, 1, 0) };
        navBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        navBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        // Phase 3: persistent Design Mode status bar (gold badge, unpublished count -> Diff preview,
        // last successful publish time, schema error/warning counts -> Relationship Studio).
        var designBadge = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(10, 4, 2, 4), Child = new TextBlock { Text = "وضع التصميم", FontSize = 12, FontWeight = FontWeights.Bold } };
        designBadge.SetResourceReference(Border.BackgroundProperty, "Hh.Primary");
        ((TextBlock)designBadge.Child).SetResourceReference(TextBlock.ForegroundProperty, "Hh.OnPrimary");
        AutomationProperties.SetName(designBadge, "وضع التصميم");
        _unpublishedBtn = Ui.Btn("", ShowDiffPreview, tooltip: "معاينة فروق التصميم الحالي عن آخر نسخة منشورة");
        _lastPublishText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        Kit.LiveStatus(_lastPublishText);
        _schemaHealthBtn = Ui.Btn("", () => ShowSection("استوديو العلاقات"), tooltip: "فتح استوديو العلاقات لعرض تفاصيل صحة المخطط");
        var statusBar = Kit.Tools(designBadge, _unpublishedBtn, _lastPublishText, _schemaHealthBtn);
        var statusBarBorder = new Border { Child = statusBar, BorderThickness = new Thickness(0, 1, 0, 0) };
        statusBarBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        statusBarBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        _tabStrip.SetResourceReference(Panel.BackgroundProperty, "Hh.Surface");
        _tabStrip.Margin = new Thickness(8, 4, 8, 4);

        var root = new DockPanel();
        DockPanel.SetDock(barBorder, Dock.Top);
        DockPanel.SetDock(statusBarBorder, Dock.Bottom);
        var work = new DockPanel();
        DockPanel.SetDock(current, Dock.Top);
        DockPanel.SetDock(_tabStrip, Dock.Top);
        work.Children.Add(current); work.Children.Add(_tabStrip); work.Children.Add(_host);
        body = Infrastructure.Layout.LayoutKit.ResizableSide(navBorder, work, "studio/nav", 228, 160, 420);
        root.Children.Add(barBorder); root.Children.Add(statusBarBorder); root.Children.Add(body);
        Content = root;
        _workspace.CloseRequested += OnStudioDocumentCloseRequested;
        DesignReplaced += ApplyNavVisibility;
        _workspace.TabsChanged += RefreshTabStrip;
        ApplyNavVisibility();
        if (_nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is Section) is { } firstNav) _nav.SelectedItem = firstNav;
        UpdateState();

        PreviewKeyDown += (_, e) =>
        {
            if(Keyboard.Modifiers==ModifierKeys.Alt && e.SystemKey is Key.Left or Key.Right && e.OriginalSource is not (TextBox or RichTextBox or PasswordBox))
            {Travel(e.SystemKey==Key.Left?-1:1);e.Handled=true;return;}
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Tab) { CycleTab(-1); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Tab) { CycleTab(1); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.W) { CloseActiveTab(); e.Handled = true; return; }
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z) { Ui.Run(Redo); e.Handled = true; return; }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.K)
            {
                OpenCommandPalette(); e.Handled = true; return;
            }
            if (e.OriginalSource is TextBox or RichTextBox or PasswordBox) return;
            if (e.Key == Key.Z) { Ui.Run(Undo); e.Handled = true; }
            else if (e.Key == Key.Y) { Ui.Run(Redo); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
            // Inspector text is committed on focus loss, before the save snapshot.
            if (Keyboard.FocusedElement is TextBox) _saveBtn.Focus();
            Ui.Run(Save, "حفظ التصميم"); e.Handled = true;
        };
        Closing += (_, e) =>
        {
            if (!IsDirty) return;
            var choice = Ui.Choose("تغييرات غير محفوظة", "يوجد تعديلات على التصميم لم تُحفظ. ماذا تريد؟", ["حفظ وتطبيق ثم إغلاق", "إغلاق دون حفظ", "إلغاء"], x => x);
            if (choice == "حفظ وتطبيق ثم إغلاق") { Ui.Run(Save, "حفظ التصميم"); if (IsDirty) e.Cancel = true; }
            else if (choice != "إغلاق دون حفظ") e.Cancel = true;
        };
        AppHost.Log("Studio").LogInformation("فتح الاستوديو للنظام {Id} بواسطة {User}", SystemId, session.User.UserName);
    }

    public bool IsDirty => Json.Serialize(Design, false) != _savedJson;

    /// <summary>Applies a design change as one undoable step.</summary>
    public void Change(string description, Action mutate)
    {
        var before = Json.Serialize(Design, false);
        try { mutate(); }
        catch
        {
            // Never retain half of a failed multi-element design command.
            if (Json.Serialize(Design, false) != before) Replace(before);
            throw;
        }
        if (Json.Serialize(Design, false) == before) return;
        PushSnapshot(before, Json.Serialize(Design, false), description);
        _status.Text = "آخر تعديل: " + description;
        UpdateState();
    }

    /// <summary>Activates a studio section by its exact title (cross-section navigation, e.g. the query studio sends the user to the data designer). Returns false when no such section exists.</summary>
    public bool ShowSection(string title)
    {
        foreach (ListBoxItem item in _nav.Items)
            if (item.Tag is Section sec && sec.Title == title)
            {
                if (item.Visibility == Visibility.Collapsed)
                {
                    item.Visibility = Visibility.Visible;
                    if (_navHeaderOf.TryGetValue(sec, out var header)) header.Visibility = Visibility.Visible;
                }
                _nav.SelectedItem = item;
                return true;
            }
        return false;
    }

    private static StudioNavRoute? StudioNavRouteOf(Section sec) => StudioNavModel.AllRoutes.FirstOrDefault(r => r.DesignerName == sec.Designer.Name);

    private ListBoxItem BuildNavItem(Section sec, StudioNavRoute route)
    {
        var gold = new Border { Width = 3, Visibility = Visibility.Collapsed };
        gold.SetResourceReference(Border.BackgroundProperty, "Hh.Primary");
        var icon = new HudIcon { IconKey = sec.Icon, IconSize = 18, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Control.ForegroundProperty, "Hh.Muted");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Ui.Text(sec.Title, 13.5));
        if (!string.IsNullOrWhiteSpace(route.SubtitleAr)) texts.Children.Add(Ui.Text(route.SubtitleAr, 11.5, muted: true));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(gold, 0); Grid.SetColumn(icon, 1); Grid.SetColumn(texts, 2);
        grid.Children.Add(gold); grid.Children.Add(icon); grid.Children.Add(texts);
        var item = new ListBoxItem { Content = grid, Tag = sec, Padding = new Thickness(0, 6, 8, 6) };
        AutomationProperties.SetName(item, sec.Title);
        _navBars[item] = gold;
        return item;
    }

    /// <summary>Phase 4: applies the search text and Developer-Mode gating to the grouped sidebar.
    /// Developer-only sections stay hidden (and their header too) unless Developer Mode is on;
    /// because route ids are untouched, Ctrl+K / ShowSection still reach every section.</summary>
    private void ApplyNavVisibility()
    {
        var key = Kit.SearchKey(_filter.Text);
        var devMode = Design.Settings.DeveloperMode;
        var selectedSec = (_nav.SelectedItem as ListBoxItem)?.Tag as Section;
        var visibleGroups = new HashSet<string>();
        foreach (var (sec, item) in _navItems)
        {
            var route = StudioNavRouteOf(sec);
            var group = route is null ? null : StudioNavModel.GroupOf(route.RouteId);
            var searchOk = key.Length == 0
                || sec.Key.Contains(key, StringComparison.OrdinalIgnoreCase)
                || sec.Designer.Name.Contains(key, StringComparison.OrdinalIgnoreCase)
                || (route?.SubtitleAr is { } sub && Kit.SearchKey(sub).Contains(key, StringComparison.OrdinalIgnoreCase));
            var devOk = group is not { DeveloperOnly: true } || devMode || ReferenceEquals(sec, selectedSec);
            var show = searchOk && devOk;
            item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && group is not null) visibleGroups.Add(group.Id);
        }
        foreach (var (gid, header) in _navHeaders)
            header.Visibility = visibleGroups.Contains(gid) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Records the current state as an undo point before an interactive edit (drag/resize/typing); call <see cref="Commit"/> afterwards.</summary>
    public string BeginEdit() => Json.Serialize(Design, false);

    public void Commit(string snapshot, string description)
    {
        if (Json.Serialize(Design, false) == snapshot) return;
        PushSnapshot(snapshot, Json.Serialize(Design, false), description);
        _status.Text = "آخر تعديل: " + description;
        UpdateState();
    }

    /// <summary>Records a named, mergeable undo step (Phase 3 UndoRedoService, scope = active designer).</summary>
    private void PushSnapshot(string beforeJson, string afterJson, string description) =>
        UndoRedo.Push(new SnapshotAction(description, beforeJson, afterJson, _activeScope, DateTime.Now, Replace));

    /// <summary>One named whole-design snapshot step: Execute re-applies the after-state, Undo restores the
    /// before-state. Consecutive same-description steps in one scope within 400ms coalesce (drag moves).</summary>
    private sealed class SnapshotAction : IUndoableAction
    {
        private readonly string _before, _after;
        private readonly Action<string> _apply;
        public SnapshotAction(string description, string before, string after, string scope, DateTime timestamp, Action<string> apply)
        {
            DescriptionAr = description; _before = before; _after = after; Scope = scope; Timestamp = timestamp; _apply = apply;
        }
        public string DescriptionAr { get; }
        public DateTime Timestamp { get; }
        public string Scope { get; }
        public void Execute() => _apply(_after);
        public void Undo() => _apply(_before);
        public bool CanMergeWith(IUndoableAction other) => other is SnapshotAction o && o.Scope == Scope && o.DescriptionAr == DescriptionAr;
        public IUndoableAction? TryMergeWith(IUndoableAction next) =>
            next is SnapshotAction o && CanMergeWith(o) ? new SnapshotAction(DescriptionAr, _before, o._after, Scope, o.Timestamp, _apply) : null;
    }

    private void Replace(string json)
    {
        Design = Json.Deserialize<SystemDesign>(json);
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
    }

    public void Undo()
    {
        var next = UndoRedo.PeekUndoLatest();
        if (next is null) return;
        if (UndoRedo.UndoLatest()) _status.Text = "تم التراجع عن: " + next.DescriptionAr;
        UpdateState();
    }

    public void Redo()
    {
        var next = UndoRedo.PeekRedoLatest();
        if (next is null) return;
        if (UndoRedo.RedoLatest()) _status.Text = "تمت الإعادة: " + next.DescriptionAr;
        UpdateState();
    }

    public void UpdateState()
    {
        var canUndo = UndoRedo.CanUndoAny;
        var canRedo = UndoRedo.CanRedoAny;
        _undoBtn.IsEnabled = canUndo;
        _redoBtn.IsEnabled = canRedo;
        _undoMenuBtn.IsEnabled = canUndo;
        _undoBtn.ToolTip = canUndo ? $"تراجع عن: {UndoRedo.PeekUndoLatest()?.DescriptionAr} (Ctrl+Z)" : "لا يوجد ما يمكن التراجع عنه (Ctrl+Z)";
        _redoBtn.ToolTip = canRedo ? $"إعادة: {UndoRedo.PeekRedoLatest()?.DescriptionAr} (Ctrl+Y)" : "لا يوجد ما يمكن إعادته (Ctrl+Y)";
        var dirty = IsDirty;
        _saveBtn.Content = dirty ? "حفظ وتطبيق •" : "حفظ وتطبيق";
        {
            try
            {
                var diff = SchemaDiffService.Compare(Json.Deserialize<SystemDesign>(_savedJson), Design);
                _unpublishedBtn.Content = diff.HasChanges ? $"● تغييرات غير منشورة: {diff.Changes.Count}" : "لا تغييرات غير منشورة";
                var issues = RelationValidator.Validate(Design);
                var errs = issues.Count(i => i.Level == RelationValidator.IssueLevel.Error);
                var warns = issues.Count(i => i.Level == RelationValidator.IssueLevel.Warning);
                _schemaHealthBtn.Content = $"المخطط والعلاقات: {errs} خطأ • {warns} تحذير";
            }
            catch { /* the status bar must never break editing */ }
            _lastPublishText.Text = _lastPublishTime is { } t
                ? $"آخر نشر ناجح: {t:yyyy/MM/dd HH:mm}"
                : "آخر نشر ناجح: لم يُنشر شيء في هذه الجلسة بعد";
        }
        RefreshTabStrip();
        if (!dirty && _status.Text.Length == 0) _status.Text = "كل التغييرات محفوظة";
    }

    /// <summary>Shows the migration plan, backs up when existing data changes, applies atomically, records a version.</summary>
    public void Save()
    {
        if (!IsDirty) { _status.Text = "لا توجد تغييرات لحفظها."; return; }
        var ctx = S.Sys.Context;
        var plan = ctx.Schema.Plan(Design);
        if (!plan.CanApply) { Ui.Error("لا يمكن تطبيق التصميم:\n\n" + string.Join("\n", plan.Errors), "أخطاء في التصميم"); return; }
        var publishDiff = SchemaDiffService.Compare(Json.Deserialize<SystemDesign>(_savedJson), Design);
        if (publishDiff.HasChanges && !publishDiff.AllCosmetic && !PublishDiffDialog.Show(this, publishDiff)) return;
        if (plan.HasChanges && !ConfirmPlan(plan)) return;
        if (plan.RequiresBackup)
        {
            var b = AppHost.Platform.Backup(AppHost.S, SystemId, "pre-migration", note: "تلقائي قبل تعديل بنية البيانات من الاستوديو");
            _status.Text = "تم أخذ نسخة أمان: " + System.IO.Path.GetFileName(b.Path);
        }
        ctx.SaveDesign(Design, S.User, applySchema: true, approvedPlan: plan);
        S.Sys.Versions.Create(S.User, $"حفظ من الاستوديو {DateTime.Now:yyyy-MM-dd HH:mm}", plan.HasChanges ? plan.Summary : "تعديلات على الواجهة/المنطق", "auto");
        S.Sys.Audit.Write(S.User, "حفظ التصميم", newValues: new { Changes = plan.Steps.Count, plan.Summary }, source: "الاستوديو");
        Design = ctx.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        _lastPublishTime = DateTime.Now;
        _status.Text = $"تم الحفظ والتطبيق ({DateTime.Now:HH:mm})";
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
        ReloadRuntimeWindows();
    }

    /// <summary>Discards the in-memory design (and undo history) and reloads the saved design, e.g. after a version restore.</summary>
    public void ReloadFromDisk(string status)
    {
        Design = S.Sys.Context.CloneDesign();
        _savedJson = Json.Serialize(Design, false);
        UndoRedo.Clear();
        _status.Text = status;
        DesignReplaced?.Invoke();
        if (_nav.SelectedItem is ListBoxItem { Tag: Section sec }) sec.Value.Reload();
        UpdateState();
        ReloadRuntimeWindows();
    }

    public bool ConfirmPlan(MigrationPlan plan)
    {
        var w = new HhWindow("مراجعة تغييرات قاعدة البيانات", 760, 560, true);
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Title("سيتم تطبيق التغييرات التالية على بنية قاعدة البيانات"));
        body.Children.Add(Ui.Text(plan.Summary, 13, wrap: true));
        if (plan.Warnings.Count > 0)
        {
            var warn = Ui.Text("تنبيه: " + string.Join("\nتنبيه: ", plan.Warnings), 13, wrap: true);
            warn.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
            body.Children.Add(warn);
        }
        if (plan.RequiresBackup) body.Children.Add(Ui.Text("بعض التغييرات تمس بيانات موجودة؛ ستُؤخذ نسخة احتياطية تلقائياً قبل التطبيق. لا يتم حذف أي عمود فعلياً، بل يُعاد تسميته ويُحتفظ ببياناته.", 12, muted: true, wrap: true));
        var sql = new TextBox { Text = plan.SqlPreview, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FlowDirection = FlowDirection.LeftToRight, Height = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(new Expander { Header = "عرض أوامر SQL المولدة (للمراجعة فقط)", Content = sql });
        var ok = false;
        body.Children.Add(Ui.Row(Ui.Btn("تطبيق", () => { ok = true; w.DialogResult = true; }, "Hh.PrimaryButton"), Ui.Btn("إلغاء", () => w.DialogResult = false)));
        w.Content = new ScrollViewer { Content = body };
        w.ShowDialog();
        return ok;
    }

    private CopilotService? _copilot;

    /// <summary>Local Copilot over the live design (schema metadata only — never record data, fully on-device).</summary>
    public CopilotService Copilot => _copilot ??= CopilotService.ForDesigner(() => Design);

    /// <summary>Shows a Copilot proposal card (Preview &amp; Confirm). On confirm the applied changes become
    /// ONE named undo step in this studio, so Ctrl+Z reverts the whole proposal batch.</summary>
    public bool ApplyCopilotProposal(CopilotProposal proposal)
    {
        var snapshot = BeginEdit();
        if (!CopilotProposalCard.Show(this, proposal)) return false;
        Commit(snapshot, "اقتراح المساعد: " + proposal.Title);
        return true;
    }

    /// <summary>Status-bar entry point: preview of unpublished changes vs the last published snapshot.</summary>
    private void ShowDiffPreview()
    {
        var diff = SchemaDiffService.Compare(Json.Deserialize<SystemDesign>(_savedJson), Design);
        if (!diff.HasChanges)
        {
            Ui.Info("لا توجد تغييرات غير منشورة — التصميم الحالي مطابق لآخر نسخة منشورة.", "معاينة الفروق");
            return;
        }
        PublishDiffDialog.Show(this, diff, previewOnly: true);
    }

    /// <summary>▾ history menu: the last 10 named undo steps; clicking jumps straight to that point.</summary>
    private void ShowUndoHistory()
    {
        var menu = new ContextMenu { PlacementTarget = _undoMenuBtn };
        var items = UndoRedo.RecentHistory(10);
        if (items.Count == 0) menu.Items.Add(new MenuItem { Header = "لا خطوات تراجع بعد", IsEnabled = false });
        foreach (var step in items)
        {
            var captured = step;
            var item = new MenuItem { Header = $"{step.DescriptionAr} — {step.Timestamp:HH:mm:ss}" };
            item.Click += (_, _) =>
            {
                UndoRedo.UndoTo(captured.Scope, captured);
                _status.Text = "تم التراجع إلى: " + captured.DescriptionAr;
                UpdateState();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Adapter presenting one studio section as a workspace tab (Phase 3 multi-tab workspace).
    /// Dirty state is design-wide because sections share one design document — the close prompt says so.</summary>
    private sealed class SectionDocument(StudioWindow owner, Section section) : IStudioDocument
    {
        public Section SectionRef => section;
        public string TabId => "studio:" + section.Designer.Name;
        public string Title => section.Title;
        public string IconKey => section.Icon;
        public string DocumentType => "studio-section";
        public string EntityKey => TabId;
        public bool IsDirty => owner.IsDirty;
        public bool CanClose => true;
        public Task<bool> SaveAsync() { owner.Save(); return Task.FromResult(!owner.IsDirty); }
        public void Discard() => owner.ReloadFromDisk("تم تجاهل التغييرات غير المحفوظة (إغلاق تبويب)");
        public void Focus()
        {
            if (!ReferenceEquals(owner._host.Content, section.Value.View)) owner._host.Content = section.Value.View;
            owner._activeScope = section.Title;
            owner.RefreshTabStrip();
        }
    }

    private IStudioDocument OpenOrActivateSectionTab(Section sec) =>
        _workspace.OpenOrActivate(() => new SectionDocument(this, sec), "studio:" + sec.Designer.Name);

    private void SyncNavToSection(Section sec)
    {
        foreach (ListBoxItem item in _nav.Items)
            if (ReferenceEquals(item.Tag, sec)) { _nav.SelectedItem = item; _nav.ScrollIntoView(item); return; }
    }

    private void CycleTab(int delta)
    {
        var doc = delta > 0 ? _workspace.MoveNext() : _workspace.MovePrevious();
        if (doc is SectionDocument sd) SyncNavToSection(sd.SectionRef);
    }

    private void CloseActiveTab()
    {
        if (_workspace.ActiveTab is { } doc) TryCloseStudioDocument(doc);
    }

    private void TryCloseStudioDocument(IStudioDocument doc)
    {
        if (_workspace.TryClose(doc)) AfterStudioTabsClosed();
    }

    private void AfterStudioTabsClosed()
    {
        if (_workspace.ActiveTab is SectionDocument sd) SyncNavToSection(sd.SectionRef);
        else
        {
            _host.Content = Ui.Text("لا توجد تبويبات مفتوحة — اختر قسماً من القائمة الجانبية.", muted: true, wrap: true);
            RefreshTabStrip();
        }
    }

    /// <summary>Dirty-close contract: حفظ | تجاهل | إلغاء. «تجاهل» discards ALL unpublished design changes
    /// (honest because sections share one design), never silently.</summary>
    private void OnStudioDocumentCloseRequested(IStudioDocument doc)
    {
        var choice = Ui.Choose("تغييرات غير محفوظة",
            $"التصميم به تغييرات غير محفوظة (تبويب «{doc.Title}»).\nملاحظة: تغييرات الاستوديو مشتركة بين التبويبات لأنها تصميم واحد — «تجاهل» سيلغي كل التغييرات غير المحفوظة وليس هذا التبويب فقط.",
            ["حفظ وتطبيق ثم إغلاق التبويب", "تجاهل كل التغييرات غير المحفوظة وإغلاق التبويب", "إلغاء — إبقاء التبويب مفتوحاً"], x => x);
        if (choice is null) return;
        if (choice.StartsWith("حفظ"))
        {
            Save();
            if (!IsDirty) TryCloseStudioDocument(doc);
        }
        else if (choice.StartsWith("تجاهل"))
        {
            if (_workspace.CloseConfirmed(doc)) AfterStudioTabsClosed();
        }
    }

    private ContextMenu BuildStudioTabMenu(IStudioDocument doc)
    {
        var menu = new ContextMenu();
        var closeItem = new MenuItem { Header = "إغلاق التبويب (Ctrl+W)" };
        closeItem.Click += (_, _) => TryCloseStudioDocument(doc);
        var othersItem = new MenuItem { Header = "إغلاق التبويبات الأخرى" };
        othersItem.Click += (_, _) => { _workspace.CloseOthers(doc); AfterStudioTabsClosed(); };
        var allItem = new MenuItem { Header = "إغلاق كل التبويبات غير المثبتة" };
        allItem.Click += (_, _) => { _workspace.CloseAll(); AfterStudioTabsClosed(); };
        var pinItem = new MenuItem { Header = _workspace.IsPinned(doc) ? "إلغاء تثبيت التبويب" : "تثبيت التبويب" };
        pinItem.Click += (_, _) => { _workspace.SetPinned(doc, !_workspace.IsPinned(doc)); RefreshTabStrip(); };
        menu.Items.Add(closeItem);
        menu.Items.Add(othersItem);
        menu.Items.Add(allItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(pinItem);
        return menu;
    }

    /// <summary>Rebuilds the tab chips from the workspace (active highlight, gold ● dirty dot, pin, close ✕).
    /// Section views are singletons, so each designer's own scroll/selection state survives tab switches.</summary>
    private void RefreshTabStrip()
    {
        _tabStrip.Children.Clear();
        if (_workspace.OpenTabs.Count == 0)
        {
            _tabStrip.Children.Add(Ui.Text("لا توجد تبويبات مفتوحة — اختر قسماً من القائمة الجانبية.", 12, muted: true, wrap: true));
            return;
        }
        foreach (var doc in _workspace.OpenTabs)
        {
            if (doc is not SectionDocument sd) continue;
            var sec = sd.SectionRef;
            var active = ReferenceEquals(_workspace.ActiveTab, doc);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var tabIcon = new HudIcon { IconKey = sec.Icon, IconSize = 14, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            tabIcon.SetResourceReference(Control.ForegroundProperty, "Hh.Muted");
            panel.Children.Add(tabIcon);
            panel.Children.Add(new TextBlock { Text = sec.Title, FontSize = 12, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            if (doc.IsDirty)
            {
                var dot = new TextBlock { Text = "●", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Primary"); // gold dirty dot
                AutomationProperties.SetName(dot, "تغييرات غير محفوظة");
                panel.Children.Add(dot);
            }
            if (_workspace.IsPinned(doc))
            {
                var pinIcon = new HudIcon { IconKey = "star", IconSize = 12, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
                pinIcon.SetResourceReference(Control.ForegroundProperty, "Hh.Primary");
                panel.Children.Add(pinIcon);
            }
            var close = Ui.Btn("", () => TryCloseStudioDocument(doc), tooltip: "إغلاق التبويب (Ctrl+W)");
            close.Content = new HudIcon { IconKey = "x", IconSize = 13 };
            close.Padding = new Thickness(4, 0, 4, 0);
            panel.Children.Add(close);
            var chip = new Border
            {
                Child = panel, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 6, 3), Margin = new Thickness(0, 0, 6, 4),
                Tag = doc, VerticalAlignment = VerticalAlignment.Center
            };
            chip.SetResourceReference(Border.BorderBrushProperty, active ? "Hh.Primary" : "Hh.Border");
            if (active) chip.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
            AutomationProperties.SetName(chip, sec.Title);
            chip.MouseLeftButtonDown += (_, e) => { if (e.ChangedButton == MouseButton.Left) SyncNavToSection(sec); };
            chip.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; TryCloseStudioDocument(doc); } };
            chip.ContextMenu = BuildStudioTabMenu(doc);
            _tabStrip.Children.Add(chip);
        }
    }

    private void ReloadRuntimeWindows()
    {
        var open = Application.Current.Windows.OfType<Runtime.RuntimeWindow>().Where(w => w.SystemId == SystemId).ToList();
        if (open.Count == 0) return;
        if (!Ui.Confirm("بيئة التشغيل مفتوحة لهذا النظام. إعادة تحميلها لتظهر التغييرات؟", "تحديث بيئة التشغيل", yes: "إعادة التحميل", no: "لاحقاً")) return;
        foreach (var w in open)
        {
            var fresh = new Runtime.RuntimeWindow(S);
            fresh.Show();
            w.Close();
        }
    }

    private void OpenRuntime()
    {
        if (IsDirty && Ui.Confirm("يوجد تغييرات غير محفوظة. حفظها وتطبيقها قبل التشغيل؟", "تشغيل", yes: "حفظ ثم تشغيل", no: "تشغيل المحفوظ"))
        {
            Save();
            if (IsDirty) return;
        }
        var existing = Application.Current.Windows.OfType<Runtime.RuntimeWindow>().FirstOrDefault(w => w.SystemId == SystemId);
        if (existing is not null) { existing.Activate(); return; }
        new Runtime.RuntimeWindow(S).Show();
    }

    /// <summary>Ctrl+K Command Palette (studio flavour): every section + quick actions, keyboard-first.</summary>
    private void OpenCommandPalette()
    {
        var items = new List<CommandPalette.CommandPaletteItem>();
        foreach (var sec in _sections)
        {
            var section = sec;
            items.Add(new CommandPalette.CommandPaletteItem(
                $"studio:{section.Designer.Name}", section.Title, "قسم الاستوديو",
                CommandPalette.PaletteCategories.Studio, null, null, 50,
                _ =>
                {
                    var target = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, section));
                    if (target is not null) { _nav.SelectedItem = target; _nav.ScrollIntoView(target); }
                    return Task.CompletedTask;
                }));
        }
        items.Add(new CommandPalette.CommandPaletteItem("studio:appearance", "فتح تخصيص المظهر والواجهة", "الألوان والخطوط والكثافة والمعاينة الحية",
            CommandPalette.PaletteCategories.Actions, null, "palette", 50,
            _ => { Ui.Run(() => new Manager.AppearanceWindow(AppHost.Paths.Root) { Owner = this }.Show()); return Task.CompletedTask; }));
        items.Add(new CommandPalette.CommandPaletteItem("studio:ai", "فتح المساعد الذكي", "بناء الأنظمة بالوصف النصي",
            CommandPalette.PaletteCategories.Actions, null, "wand", 50,
            _ =>
            {
                var target = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is Section sec && sec.Designer == typeof(SmartBuilder));
                if (target is not null) { _nav.SelectedItem = target; _nav.ScrollIntoView(target); }
                return Task.CompletedTask;
            }));
        var palette = new CommandPalette.CommandPaletteWindow(
        [
            new CommandPalette.StaticPaletteProvider(CommandPalette.PaletteCategories.Studio, 0, items)
        ]) { Owner = this };
        if (palette.ShowDialog() == true && palette.Chosen is { } chosen)
        {
            CommandPalette.CommandPaletteRecent.Record(chosen.Id, chosen.Title, chosen.Category);
            Ui.Run(() => _ = chosen.ExecuteAsync(default), "لوحة الأوامر");
        }
    }

    /// <summary>Navigates to a section by type (e.g. "edit this form" from the data designer).</summary>
    public T Show<T>() where T : class, IStudioSection
    {
        var item = _nav.Items.OfType<ListBoxItem>().First(i => i.Tag is Section sec && sec.Designer == typeof(T));
        _filter.Clear();
        _nav.SelectedItem = item;
        _nav.ScrollIntoView(item);
        return (T)((Section)item.Tag).Value;
    }
}
