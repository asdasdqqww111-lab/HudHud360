using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.App.CommandPalette;
using HudHud360.App.Ai;
using HudHud360.Core.Localization;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Records;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using HudHud360.Core.Common;

namespace HudHud360.App.Runtime;

/// <summary>The run experience of one system: navigation, screens, forms, tasks, notifications, search and reports.
/// Implements <see cref="IActionHost"/> so designed actions can drive the UI. Design mode is offered only to users with the Design permission.</summary>
public sealed class RuntimeWindow : HhWindow, ISystemWindow, IActionHost, Infrastructure.Layout.ILayoutScope
{
    private readonly SystemSession _s;
    private readonly TabControl _tabs = new();
    private readonly ContentControl _single = new();
    private readonly Stack<FrameworkElement> _back = new();
    /// <summary>Real activation history of tabs (tabs mode): "back" returns to the previously viewed tab, not the tab on its left.</summary>
    private readonly List<TabItem> _tabHistory = [];
    private TabItem? _lastTab;
    private bool _navigatingBack;
    private readonly TextBlock _breadcrumb = new() { Margin = new Thickness(12, 6, 12, 2), FontSize = 12 };
    private readonly Button _bell = new() { ToolTip = "الإشعارات", Padding = new Thickness(10, 2, 10, 2) };
    private readonly TextBox _globalSearch = new() { Width = 260, ToolTip = "بحث شامل (Ctrl+K) — انقر للوحة الأوامر، أو اكتب ثم Enter للبحث في السجلات (Ctrl+F للتركيز)", VerticalContentAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _changeDebounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _closing;
    private readonly HashSet<string> _changedTables = [];
    private readonly Stack<HhWindow> _dialogs = new();
    private bool UseTabs => _s.Sys.Context.Design.NavigationSettings.UseTabs;
    public string SystemId => _s.SystemId;
    public string LayoutScope => "runtime-" + SystemId;

    public RuntimeWindow(SystemSession session) : base(session.Sys.Context.Info.Name, 1360, 860)
    {
        _s = session;
        SystemSessions.Attach(session, this);
        WindowState = WindowState.Maximized;
        var display = session.Sys.Context.Display;
        UiLanguage = display.Language;
        FlowDirection = display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = $"{session.Sys.Context.Info.Name} — {Brand.Name} — {session.User.User.DisplayName}";
        AppHost.Services.GetService(typeof(ThemeService)).As<ThemeService>()?.Apply(session.Sys.Context.Design.Theme, Resources);
        Content = BuildShell();
        OpenHome();

        _s.Sys.Records.RecordChanged += OnRecordChanged;
        _s.Sys.Notifications.Changed += OnNotificationsChanged;
        _changeDebounce.Tick += async (_, _) => await FlushChanges();
        // Unsubscribe in Closing (after the unsaved-changes confirmation), NOT in Closed:
        // SystemSessions.Attach subscribed its Closed->Release handler first, so on close the
        // system engine is disposed BEFORE this window's Closed handlers run — touching
        // _s.Sys.* there threw ObjectDisposedException ('HudHudCoreEngine') on every exit.
        Closing += (_, e) =>
        {
            var dirty = AllScreens().Select(v => v.CurrentForm).OfType<RecordFormPanel>().Any(f => f.IsDirty)
                        || AllPages().OfType<ReportStudio.ReportStudioPage>().Any(p => p.HasUnsavedDesign);
            if (dirty && !Ui.Confirm("توجد نماذج بها تغييرات غير محفوظة. إغلاق بيئة التشغيل؟", "تغييرات غير محفوظة", yes: "إغلاق", no: "إلغاء")) { e.Cancel = true; return; }
            _closing = true;
            _s.Sys.Records.RecordChanged -= OnRecordChanged;
            _s.Sys.Notifications.Changed -= OnNotificationsChanged;
            _changeDebounce.Stop();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _globalSearch.Focus(); _globalSearch.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { OpenCommandPalette(); e.Handled = true; }
            else if (e.Key == Key.F5 && CurrentPage is not ReportStudio.ReportStudioPage) { _ = RefreshAsync(null); e.Handled = true; }
            else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control && UseTabs && _tabs.SelectedItem is TabItem ti) { CloseTab(ti); e.Handled = true; }
        };
        UpdateBell();
        AppHost.Log("Runtime").LogInformation("فتح بيئة التشغيل للنظام {Id}", session.SystemId);
    }

    private void OpenAi()
    {
        var existing = Application.Current.Windows.OfType<AiAssistantWindow>()
            .FirstOrDefault(w => w.Tag as string == SystemId);
        if (existing is not null) { existing.Activate(); return; }
        var window = new AiAssistantWindow(SystemId) { Owner = this, Tag = SystemId };
        window.Show();
    }


    private FrameworkElement BuildShell()
    {
        var design = _s.Sys.Context.Design;
        var info = _s.Sys.Context.Info;
        // ---- header
        var logo = Ui.LoadFile(_s.Sys.Context.Paths.Logo) is { } customLogo
            ? new Image { Width = 30, Height = 30, Source = customLogo, Stretch = Stretch.Uniform }
            : Ui.BrandMark(30);
        logo.Margin = new Thickness(0, 0, 8, 0);
        var name = Ui.Text(info.Name, 17, bold: true); name.MaxWidth = 240; name.TextWrapping = TextWrapping.Wrap; name.ToolTip = info.Name; name.VerticalAlignment = VerticalAlignment.Center;
        var brand = Ui.Row(logo, name);
        var searchBox = new Grid { Children = { _globalSearch } };
        Hint.SetText(_globalSearch, "🔍 بحث شامل…"); // click opens the Command Palette; Enter runs the records search below
        _globalSearch.KeyDown += (_, e) => { if (e.Key == Key.Enter && _globalSearch.Text.Trim().Length > 0) { OpenPage("search:" + _globalSearch.Text.Trim(), $"بحث: {_globalSearch.Text.Trim()}", new GlobalSearchView(_s, _globalSearch.Text.Trim(), this)); } };
        _globalSearch.PreviewMouseDown += (_, e) => { OpenCommandPalette(); e.Handled = true; };
        _bell.Click += (_, _) => OpenPage("notifications", "الإشعارات", NewNotificationsView());
        var tasks = Ui.Btn("☑ المهام", () => OpenPage("tasks", "المهام والموافقات", new TasksView(_s)));
        var user = new Button { Content = $"👤 {_s.User.User.DisplayName} ▾", Padding = new Thickness(10, 2, 10, 2) };
        user.Click += (_, _) => { user.ContextMenu = UserMenu(); user.ContextMenu.PlacementTarget = user; user.ContextMenu.IsOpen = true; };
        var tools = Ui.Row(Ui.Btn("بحث شامل", OpenCommandPalette, "Hh.GhostButton", "لوحة الأوامر: بحث في الشاشات والأوامر والسجلات (Ctrl+K)"), tasks);
        if (_s.User.CanRunAction(global::HudHud360.Security.UserSession.ActionKeys.OfficeView))
            tools.Children.Add(Ui.Btn("🗂 المستندات", () => OpenPage("office", "الجداول والمستندات", new Office.OfficeFilesView(_s)), tooltip: "جداول البيانات والمستندات النصية لهذا النظام"));
        if (_s.User.CanRunAction(global::HudHud360.Security.UserSession.ActionKeys.QueryRun) && _s.Sys.Context.Design.Queries.Count > 0)
            tools.Children.Add(Ui.Btn("🔗 الاستعلامات", () => OpenPage("queries", "الاستعلامات", new Office.QueriesView(_s)), tooltip: "تشغيل الاستعلامات متعددة الجداول"));
        if (global::HudHud360.Reporting.Layout.ReportLibrary.CanDesignPersonal(_s.User)
            || _s.Sys.Context.Design.Tables.Any(t => _s.User.Can(t.Id, TablePermission.Print) || _s.User.Can(t.Id, TablePermission.Export)))
            tools.Children.Add(Ui.Btn("📑 التقارير", OpenReportLibrary, tooltip: "مكتبة التقارير: التصاميم والقوالب والمعاينة والطباعة"));
        if (_s.User.Has(SystemPermission.ManageUsers) && _s.User.PlatformAccountId is not null)
            tools.Children.Add(Ui.Btn("👥 مستخدمو النظام", () => OpenPage("system-users", "مستخدمو النظام", new Security.SystemUsersView(_s)), tooltip: "أدوار مستخدمي هذا النظام وصلاحياتهم"));
        if (_s.User.Has(SystemPermission.Design))
        {
            var designBtn = Ui.Btn("✎ وضع التصميم", OpenDesigner, "Hh.PrimaryButton", "فتح الاستوديو لتعديل تصميم هذا النظام");
            tools.Children.Add(designBtn);
        }
        tools.Children.Add(Ui.Btn("🧠 الذكاء", OpenAi, "Hh.GhostButton", "طلب عمليات منظمة من النظام تحت الصلاحيات والموافقة"));
        var header = new StackPanel { Margin = new Thickness(12, 8, 12, 6) };
        var line = new DockPanel();
        var account = Ui.Row(_bell, user);
        DockPanel.SetDock(brand, Dock.Left); DockPanel.SetDock(account, Dock.Right);
        line.Children.Add(brand); line.Children.Add(account);
        _globalSearch.Width = double.NaN;
        searchBox.MaxWidth = 520; searchBox.Margin = new Thickness(12, 0, 12, 0);
        line.Children.Add(searchBox);
        header.Children.Add(line); header.Children.Add(tools);
        var headerBorder = new Border { Child = header, BorderThickness = new Thickness(0, 0, 0, 1) };
        headerBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");

        // ---- navigation
        var nav = BuildNavigation(design.Navigation.Count > 0 ? design.Navigation : AutoNavigation());
        var settings = design.NavigationSettings;

        // ---- content
        var contentDock = new DockPanel();
        _breadcrumb.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Muted");
        _breadcrumb.Visibility = settings.ShowBreadcrumbs ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(_breadcrumb, Dock.Top);
        contentDock.Children.Add(_breadcrumb);
        {
            // both modes: back follows the real history (pages in single mode, previously viewed tabs in tabs mode)
            var back = Ui.Btn("→ رجوع", () => _ = NavigateBackAsync(), tooltip: "رجوع إلى الصفحة السابقة فعلياً (Alt+←)");
            back.HorizontalAlignment = HorizontalAlignment.Right; back.Margin = new Thickness(12, 2, 12, 2);
            DockPanel.SetDock(back, Dock.Top);
            contentDock.Children.Add(back);
        }
        contentDock.Children.Add(UseTabs ? _tabs : _single);
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != _tabs) return;
            if (!_navigatingBack && _lastTab is not null && _lastTab != _tabs.SelectedItem && _tabs.Items.Contains(_lastTab))
            {
                _tabHistory.Remove(_lastTab); _tabHistory.Add(_lastTab);
                if (_tabHistory.Count > 50) _tabHistory.RemoveAt(0);
            }
            _lastTab = _tabs.SelectedItem as TabItem;
            UpdateBreadcrumb();
        };
        PreviewKeyDown += (_, e) =>
        {
            // Alt+Left / mouse "back" key = back in the real navigation history (never while typing in a text box)
            var alt = e.Key == Key.System && e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt;
            if ((alt || e.Key == Key.BrowserBack) && e.OriginalSource is not TextBox) { _ = NavigateBackAsync(); e.Handled = true; }
        };

        var root = new DockPanel();
        DockPanel.SetDock(headerBorder, Dock.Top);
        root.Children.Add(headerBorder);
        var navBorder = new Border { Child = nav, BorderThickness = settings.Position == NavPosition.Top ? new Thickness(0, 0, 0, 1) : new Thickness(1, 0, 1, 0) };
        navBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        navBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        if (settings.Position == NavPosition.Top)
        {
            DockPanel.SetDock(navBorder, Dock.Top);
            root.Children.Add(navBorder);
            root.Children.Add(contentDock);
            return root;
        }
        // side bar: resizable (splitter), collapsible (Ctrl+B), width remembered per system; the designer's width is the default.
        // "Right" in the designer means the leading edge in RTL (= start), trailing edge in LTR.
        var sideAtStart = (settings.Position == NavPosition.Right) == (FlowDirection == FlowDirection.RightToLeft);
        root.Children.Add(Infrastructure.Layout.LayoutKit.ResizableSide(navBorder, contentDock, "runtime/nav", Math.Clamp(settings.SidebarWidth, 160, 420), 140, 480, sideAtStart));
        return root;
    }

    private ContextMenu UserMenu()
    {
        var m = new ContextMenu { FlowDirection = this.FlowDirection };
        MenuItem Item(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => Ui.Run(a, h); return mi; }
        m.Items.Add(Item("تغيير كلمة المرور", ChangePassword));
        if (_s.User.Has(SystemPermission.Backup)) m.Items.Add(Item("نسخة احتياطية الآن", () => _ = RunBackupAsync()));
        if (_s.User.Has(SystemPermission.ViewAudit)) m.Items.Add(Item("سجل التدقيق", () => OpenPage("audit", "سجل التدقيق", new AuditView(_s))));
        m.Items.Add(Item("تحديث كل البيانات (F5)", () => _ = RefreshAsync(null)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("تسجيل الخروج وإغلاق النظام", () =>
        {
            if (!Ui.Confirm("سيتم إغلاق جميع نوافذ هذا النظام. متابعة؟")) return;
            SystemSessions.CloseWindowsOf(SystemId);
        }));
        return m;
    }

    private void ChangePassword()
    {
        var d = new FormDialog("تغيير كلمة المرور", 460);
        var cur = d.Add("كلمة المرور الحالية", new PasswordBox());
        var p1 = d.Add("كلمة المرور الجديدة", new PasswordBox());
        var p2 = d.Add("تأكيد كلمة المرور", new PasswordBox());
        // platform accounts (1.3) change their one platform password; legacy local accounts change the system password
        var platform = _s.User.PlatformAccountId is not null;
        var platformPolicy = platform ? AppHost.Platform.Security.Policy : null;
        var min = platformPolicy?.MinPasswordLength ?? _s.Sys.Context.Design.Settings.MinPasswordLength;
        var strength = platformPolicy?.PasswordStrength ?? _s.Sys.Context.Design.Settings.PasswordStrength;
        d.Validate = () => p1.Password != p2.Password ? "كلمتا المرور غير متطابقتين." : global::HudHud360.Security.PasswordHasher.CheckPolicy(p1.Password, min, strength, _s.User.UserName).FirstOrDefault();
        if (d.ShowDialog() != true) return;
        if (platform) AppHost.Platform.Security.ChangeOwnPassword(AppHost.S, cur.Password, p1.Password);
        else _s.Sys.Users.ChangeOwnPassword(_s.User, cur.Password, p1.Password);
        Ui.Info("تم تغيير كلمة المرور.");
    }

    private void OpenDesigner()
    {
        _s.User.Demand(SystemPermission.Design);
        var existing = Application.Current.Windows.OfType<Studio.StudioWindow>().FirstOrDefault(w => w.SystemId == SystemId);
        if (existing is not null) { existing.Activate(); return; }
        new Studio.StudioWindow(_s).Show();
    }

    // ================================================================== navigation
    private List<NavItem> AutoNavigation()
    {
        var d = _s.Sys.Context.Design;
        var items = d.Screens.Where(s => s.Kind != ScreenKind.Dialog).Select(s => new NavItem { Title = s.ToString(), Icon = s.Icon, TargetType = NavTargetType.Screen, TargetId = s.Id }).ToList();
        if (d.Reports.Count > 0) items.Add(new NavItem { Title = "التقارير", Icon = "📄", TargetType = NavTargetType.Group, Children = d.Reports.Select(r => new NavItem { Title = r.ToString(), Icon = "📄", TargetType = NavTargetType.Report, TargetId = r.Id }).ToList() });
        return items;
    }

    private bool Allowed(NavItem n)
    {
        if (n.Hidden) return false;
        switch (n.TargetType)
        {
            case NavTargetType.Screen: return n.TargetId is not null && _s.User.CanSeeScreen(n.TargetId) && _s.Sys.Context.Design.Screen(n.TargetId) is not null;
            case NavTargetType.Report:
                var r = _s.Sys.Context.Design.Report(n.TargetId);
                return r is not null && _s.User.CanRunReport(r.Id) && _s.User.Can(r.TableId, TablePermission.View);
            case NavTargetType.Form:
                var f = _s.Sys.Context.Design.Form(n.TargetId);
                return f is not null && _s.User.Can(f.TableId, TablePermission.Add);
            case NavTargetType.Audit: return _s.User.Has(SystemPermission.ViewAudit);
            case NavTargetType.Group: return n.Children.Any(Allowed);
            default: return true;
        }
    }

    // ================================================================== command palette (Ctrl+K)
    private void OpenCommandPalette()
    {
        var palette = new CommandPaletteWindow(
        [
            new NavPaletteProvider(this),
            new ActionsPaletteProvider(this),
            new RecordsPaletteProvider(this)
        ]) { Owner = this };
        if (palette.ShowDialog() == true && palette.Chosen is { } item)
        {
            CommandPaletteRecent.Record(item.Id, item.Title, item.Category);
            _ = ExecutePaletteAsync(item);
        }
    }

    private async Task ExecutePaletteAsync(CommandPaletteItem item)
    {
        try { await item.ExecuteAsync(default); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppHost.Log("Palette").LogError(ex, "فشل تنفيذ أمر لوحة الأوامر");
            Ui.Error($"تعذر تنفيذ «{item.Title}»:\n{ex.Message}", "لوحة الأوامر");
        }
    }

    /// <summary>Navigation provider: every runtime page from the design's navigation tree (permission-filtered).</summary>
    private sealed class NavPaletteProvider(RuntimeWindow host) : ICommandPaletteProvider
    {
        public string Category => PaletteCategories.Screens;
        public int Priority => 0;

        public Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string normalizedQuery, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var design = host._s.Sys.Context.Design;
            var items = new List<CommandPaletteItem>();
            void Collect(IEnumerable<NavItem> nodes, string prefix)
            {
                foreach (var n in nodes.Where(host.Allowed))
                {
                    if (n.TargetType == NavTargetType.Group) { Collect(n.Children, prefix + n.Title + " / "); continue; }
                    var nav = n;
                    items.Add(new CommandPaletteItem(
                        $"nav:{nav.TargetType}:{nav.TargetId}:{prefix}{nav.Title}",
                        $"{prefix}{nav.Title}",
                        nav.TargetType.ToString(),
                        PaletteCategories.Screens,
                        null, null, 50,
                        _ => { Ui.Run(() => host.Navigate(nav)); return Task.CompletedTask; }));
                }
            }
            Collect(design.Navigation.Count == 0 ? host.AutoNavigation() : design.Navigation, "");
            if (string.IsNullOrWhiteSpace(normalizedQuery))
                return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(items.Take(200).ToList());
            var scored = ArabicSearchNormalizer.TopMatches(items, i => i.Title, normalizedQuery, 8)
                .Select(t => t.Item with { Score = t.Score }).ToList();
            return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(scored);
        }
    }

    /// <summary>Quick actions: new records, backup, appearance, theme toggle, AI, settings, help.</summary>
    private sealed class ActionsPaletteProvider(RuntimeWindow host) : ICommandPaletteProvider
    {
        public string Category => PaletteCategories.Actions;
        public int Priority => 1;

        public Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string normalizedQuery, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var items = BuildItems();
            if (string.IsNullOrWhiteSpace(normalizedQuery))
                return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(items);
            var scored = ArabicSearchNormalizer.TopMatches(items, i => i.Title, normalizedQuery, 8)
                .Select(t => t.Item with { Score = t.Score }).ToList();
            return Task.FromResult<IReadOnlyList<CommandPaletteItem>>(scored);
        }

        private List<CommandPaletteItem> BuildItems()
        {
            var items = new List<CommandPaletteItem>();
            var design = host._s.Sys.Context.Design;
            foreach (var t in design.Tables.Where(t => !t.IsJunction))
            {
                if (!host._s.User.Can(t.Id, TablePermission.Add)) continue;
                var table = t;
                items.Add(new CommandPaletteItem($"new:{table.Id}", $"سجل جديد — {table.DisplayName}", "إنشاء سجل جديد",
                    PaletteCategories.Actions, null, "plus", 50,
                    _ => { Ui.Run(() => RecordFormWindow.Open(host._s, table, null, null)); return Task.CompletedTask; }));
                // Warehoused documents: surface the "سند وارد جديد" shortcut when the template defines it.
                var docType = table.OrderedFields.FirstOrDefault(f => f.Type == FieldType.SingleChoice
                    && f.Settings.Choices.Any(c => c.Contains("وارد")));
                if (docType is not null)
                    items.Add(new CommandPaletteItem($"new-ward:{table.Id}", $"سند وارد جديد — {table.DisplayName}", "إنشاء سند وارد جديد",
                        PaletteCategories.Actions, null, "plus", 55,
                        _ => { Ui.Run(() => RecordFormWindow.Open(host._s, table, null, null)); return Task.CompletedTask; }));
            }
            items.Add(new CommandPaletteItem("action:backup", "نسخ احتياطي الآن", "نسخة احتياطية يدوية مع تحقق",
                PaletteCategories.Actions, null, "database", 50,
                _ => { host.BackupNowFromPalette(); return Task.CompletedTask; }));
            items.Add(new CommandPaletteItem("action:appearance", "فتح تخصيص المظهر والواجهة", "الألوان والخطوط والكثافة والمعاينة الحية",
                PaletteCategories.Actions, null, "palette", 50,
                _ => { Ui.Run(() => new Manager.AppearanceWindow(AppHost.Paths.Root) { Owner = host }.Show()); return Task.CompletedTask; }));
            items.Add(new CommandPaletteItem("action:toggle-theme", "تبديل الوضع الداكن/الفاتح", "يُحفظ اختيارك الحالي ويُبدَّل الوضع",
                PaletteCategories.Actions, null, "eye", 50,
                _ => { host.ToggleThemeFromPalette(); return Task.CompletedTask; }));
            items.Add(new CommandPaletteItem("action:ai", "فتح ذكاء هدهد ٣٦٠", "المحرك المحلي: تصميم وتحليل وإجابات من معرفة المنصة",
                PaletteCategories.Actions, null, "wand", 50,
                _ => { host.OpenAi(); return Task.CompletedTask; }));
            if (host._s.User.Has(SystemPermission.Design))
            {
                items.Add(new CommandPaletteItem("action:settings", "فتح إعدادات النظام", "الاستوديو ← إعدادات النظام",
                    PaletteCategories.Actions, null, "settings", 50,
                    _ => { host.OpenDesigner(); host.ShowStudioSection<Studio.SettingsDesigner>(); return Task.CompletedTask; }));
                items.Add(new CommandPaletteItem("action:help", "فتح مركز المساعدة", "استوديو العمليات المعقدة ← مركز المساعدة",
                    PaletteCategories.Actions, null, "info-circle", 50,
                    _ => { host.OpenDesigner(); host.ShowStudioSection<Studio.ComplexOperationsStudio>(); return Task.CompletedTask; }));
            }
            return items;
        }
    }

    /// <summary>Recent records provider: async global search hits (max 8), cancelled per keystroke by the window.</summary>
    private sealed class RecordsPaletteProvider(RuntimeWindow host) : ICommandPaletteProvider
    {
        public string Category => PaletteCategories.RecentRecords;
        public int Priority => 2;

        public async Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string normalizedQuery, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(normalizedQuery)) return [];
            try
            {
                var hits = await host._s.Sys.Search.GlobalAsync(host._s.User, normalizedQuery, ct);
                ct.ThrowIfCancellationRequested();
                return hits.Take(8).Select(hit => new CommandPaletteItem(
                    $"rec:{hit.Kind}:{hit.TableId}:{hit.RecordId}",
                    hit.Title,
                    hit.Snippet ?? hit.Source,
                    PaletteCategories.RecentRecords,
                    null, "search", 45,
                    _ =>
                    {
                        Ui.Run(() =>
                        {
                            if (hit.TableId is { } tid && hit.RecordId is { } rid
                                && host._s.Sys.Context.Design.Table(tid) is { } table)
                                RecordFormWindow.Open(host._s, table, rid, null);
                            else
                                host.OpenPage("search:" + normalizedQuery, $"بحث: {normalizedQuery}", new GlobalSearchView(host._s, normalizedQuery, host));
                        });
                        return Task.CompletedTask;
                    })).ToList();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppHost.Log("Palette").LogWarning(ex, "تعذر بحث السجلات في لوحة الأوامر");
                return [];
            }
        }
    }

    private void BackupNowFromPalette()
    {
        Ui.Run(() =>
        {
            var encrypt = Ui.Confirm("هل تريد تشفير النسخة الاحتياطية بكلمة مرور؟", "نسخ احتياطي", yes: "تشفير", no: "بدون تشفير");
            var pw = encrypt ? Ui.PromptPassword("كلمة مرور النسخة", "كلمة المرور:", true, 6) : null;
            if (encrypt && pw is null) return;
            var note = Ui.Prompt("ملاحظة", "ملاحظة اختيارية على النسخة:", "");
            var backup = AppHost.Platform.Backup(AppHost.S, SystemId, "manual", pw, note: note);
            Toasts.Success($"تم إنشاء النسخة الاحتياطية والتحقق منها ({backup.VerifiedStatus}).", "نسخ احتياطي");
        }, "نسخ احتياطي الآن");
    }

    private void ToggleThemeFromPalette()
    {
        Ui.Run(() =>
        {
            var prefs = AppearanceStore.LoadOrDefault(AppHost.Paths.Root);
            var toDark = !prefs.IsDarkEffective;
            prefs.SwitchMode(toDark ? AppearanceMode.Dark : AppearanceMode.Light);
            prefs.AddHistory($"تبديل الوضع من لوحة الأوامر: {(toDark ? "داكن" : "فاتح")}");
            AppearanceStore.Save(AppHost.Paths.Root, prefs);
            AppHost.Services.GetRequiredService<ThemeService>().ApplyAppearance(prefs);
            Toasts.Info(toDark ? "تم التبديل إلى الوضع الداكن." : "تم التبديل إلى الوضع الفاتح.", "المظهر");
        }, "تبديل الوضع");
    }

    private void ShowStudioSection<T>() where T : class, Studio.IStudioSection
    {
        try
        {
            Application.Current?.Windows.OfType<Studio.StudioWindow>()
                .FirstOrDefault(w => w.SystemId == SystemId)?.Show<T>();
        }
        catch (Exception) { /* section unavailable in this design: studio still opened */ }
    }

    private FrameworkElement BuildNavigation(List<NavItem> items)
    {
        var top = _s.Sys.Context.Design.NavigationSettings.Position == NavPosition.Top;
        var panel = new StackPanel { Orientation = top ? Orientation.Horizontal : Orientation.Vertical, Margin = new Thickness(6) };
        Button Btn(NavItem n, int depth)
        {
            var b = new Button { Content = $"{n.Icon ?? "•"}  {n.Title}", HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(depth * 12, 2, 0, 2), Padding = new Thickness(10, 6, 10, 6), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            b.ToolTip = n.Title;
            b.SetResourceReference(ForegroundProperty, "Hh.Text");
            b.Click += (_, _) => Navigate(n);
            return b;
        }
        MenuItem MenuNode(NavItem node)
        {
            var item = new MenuItem { Header = $"{node.Icon} {node.Title}" };
            if (node.TargetType == NavTargetType.Group)
                foreach (var sub in node.Children.Where(Allowed)) item.Items.Add(MenuNode(sub));
            else item.Click += (_, _) => Navigate(node);
            return item;
        }
        Expander SideGroup(NavItem node, int depth)
        {
            var inner = new StackPanel();
            foreach (var child in node.Children.Where(Allowed)) inner.Children.Add(child.TargetType == NavTargetType.Group ? SideGroup(child, depth + 1) : Btn(child, depth + 1));
            return new Expander { Header = $"{node.Icon} {node.Title}", IsExpanded = depth == 0, Content = inner, Margin = new Thickness(0, 4, 0, 4) };
        }
        foreach (var n in items.Where(Allowed))
        {
            if (n.TargetType == NavTargetType.Group)
            {
                if (top)
                {
                    var mb = new Button { Content = $"{n.Icon} {n.Title} ▾", Margin = new Thickness(2), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
                    mb.SetResourceReference(ForegroundProperty, "Hh.Text");
                    var menu = new ContextMenu { FlowDirection = this.FlowDirection };
                    foreach (var c in n.Children.Where(Allowed)) menu.Items.Add(MenuNode(c));
                    mb.Click += (_, _) => { menu.PlacementTarget = mb; menu.IsOpen = true; };
                    panel.Children.Add(mb);
                    continue;
                }
                panel.Children.Add(SideGroup(n, 0));
            }
            else panel.Children.Add(Btn(n, 0));
        }
        if (!top)
        {
            var sep = new Border { Height = 1, Margin = new Thickness(4, 10, 4, 10) }; sep.SetResourceReference(Border.BackgroundProperty, "Hh.Border");
            panel.Children.Add(sep);
            panel.Children.Add(Btn(new NavItem { Title = "المهام والموافقات", Icon = "☑", TargetType = NavTargetType.Tasks }, 0));
            panel.Children.Add(Btn(new NavItem { Title = "الإشعارات", Icon = "🔔", TargetType = NavTargetType.Notifications }, 0));
            if (_s.User.Has(SystemPermission.ViewAudit)) panel.Children.Add(Btn(new NavItem { Title = "سجل التدقيق", Icon = "🛡", TargetType = NavTargetType.Audit }, 0));
        }
        if (panel.Children.Count == 0) panel.Children.Add(Ui.Text("لا توجد عناصر تنقل متاحة لحسابك.", 12, muted: true, wrap: true));
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = top ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = top ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto };
    }

    public void Navigate(NavItem n) => Ui.Run(() =>
    {
        var d = _s.Sys.Context.Design;
        switch (n.TargetType)
        {
            case NavTargetType.Screen:
                var screen = d.Screen(n.TargetId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "الشاشة غير موجودة.");
                if (!_s.User.CanSeeScreen(screen.Id)) throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Permission, "ليست لديك صلاحية فتح هذه الشاشة.");
                if(n.OpenMode is "tab" or "dialog" || screen.Kind==ScreenKind.Dialog)
                    _ = OpenScreenAsync(screen.Id,n.OpenMode=="dialog",n.OpenMode=="tab",new ActionContext {Session=_s.User,Host=this});
                else OpenPage("screen:" + screen.Id, screen.ToString(), new ScreenView(_s, screen, this), n.Title);
                break;
            case NavTargetType.Report:
                var r = d.Report(n.TargetId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "التقرير غير موجود.");
                OpenReport(r, null, "report:" + r.Id);
                break;
            case NavTargetType.Form:
                var f = d.Form(n.TargetId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "النموذج غير موجود.");
                var t = d.Table(f.TableId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "جدول النموذج غير موجود.");
                if (RecordFormWindow.Open(_s, t, null, f, null, this) is not null) _ = RefreshTableEverywhere(t.Id);
                break;
            case NavTargetType.Tasks: OpenPage("tasks", "المهام والموافقات", new TasksView(_s)); break;
            case NavTargetType.Notifications: OpenPage("notifications", "الإشعارات", NewNotificationsView()); break;
            case NavTargetType.Search: _globalSearch.Focus(); break;
            case NavTargetType.Audit: OpenPage("audit", "سجل التدقيق", new AuditView(_s)); break;
        }
    }, "فتح الصفحة");

    private NotificationsView NewNotificationsView()
    {
        var v = new NotificationsView(_s);
        v.OpenRecord += (tid, rid) => { if (_s.Sys.Context.Design.Table(tid) is { } t) RecordFormWindow.Open(_s, t, rid, null, null, this); };
        return v;
    }

    private void OpenHome()
    {
        var d = _s.Sys.Context.Design;
        var home = d.Screen(d.HomeScreenId) is { } h && _s.User.CanSeeScreen(h.Id) ? h
            : d.Navigation.SelectMany(n => n.SelfAndDescendants()).Where(n => n.TargetType == NavTargetType.Screen && Allowed(n)).Select(n => d.Screen(n.TargetId)).FirstOrDefault()
            ?? d.Screens.FirstOrDefault(s => s.Kind != ScreenKind.Dialog && _s.User.CanSeeScreen(s.Id));
        if (home is not null) { Ui.Run(() => OpenPage("screen:" + home.Id, home.ToString(), new ScreenView(_s, home, this)), "فتح الشاشة الرئيسية"); return; }
        var welcome = new StackPanel { Margin = new Thickness(40), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Center };
        welcome.Children.Add(Ui.Title($"مرحباً بك في {_s.Sys.Context.Info.Name}"));
        welcome.Children.Add(Ui.Text(d.Tables.Count == 0
            ? "هذا النظام فارغ: لا توجد جداول أو شاشات بعد. افتح وضع التصميم لإضافة الجداول وإنشاء الشاشات والنماذج."
            : "لا توجد شاشات متاحة لحسابك. اطلب من مدير النظام منحك صلاحية، أو افتح وضع التصميم لإنشاء شاشة.", 14, wrap: true));
        if (_s.User.Has(SystemPermission.Design)) welcome.Children.Add(Ui.Btn("✎ فتح وضع التصميم", OpenDesigner, "Hh.PrimaryButton"));
        OpenPage("welcome", "البداية", welcome);
    }

    // ================================================================== pages
    private void OpenPage(string key, string title, FrameworkElement content, string? navTitle = null)
    {
        content.Tag = new PageInfo(key, title);
        if (UseTabs)
        {
            var existing = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Content as FrameworkElement)?.Tag is PageInfo p && p.Key == key);
            if (existing is not null && !key.StartsWith("search:", StringComparison.Ordinal)) { _tabs.SelectedItem = existing; return; }
            if (existing is not null) _tabs.Items.Remove(existing);
            var close = new Button { Content = "✕", Padding = new Thickness(4, 0, 4, 0), MinHeight = 18, Margin = new Thickness(6, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 12, ToolTip = "إغلاق (Ctrl+W)" };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }, close } };
            var tab = new TabItem { Header = head, Content = content };
            close.Click += (_, _) => CloseTab(tab);
            head.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); };
            _tabs.Items.Add(tab);
            _tabs.SelectedItem = tab;
        }
        else
        {
            if (_single.Content is FrameworkElement cur) _back.Push(cur);
            _single.Content = content;
        }
        UpdateBreadcrumb(navTitle);
    }

    private void CloseTab(TabItem tab)
    {
        if (tab.Content is ScreenView { CurrentForm.IsDirty: true } && !Ui.Confirm("توجد تغييرات غير محفوظة في هذه الصفحة. إغلاقها؟")) return;
        if (tab.Content is ReportStudio.ReportStudioPage rp && !rp.ConfirmClose()) return;
        _tabs.Items.Remove(tab);
    }

    private sealed record PageInfo(string Key, string Title);

    private FrameworkElement? CurrentPage => UseTabs ? (_tabs.SelectedItem as TabItem)?.Content as FrameworkElement : _single.Content as FrameworkElement;

    private ScreenView? ActiveScreen => _dialogs.Count > 0 && _dialogs.Peek().Content is ScreenView dv ? dv : CurrentPage as ScreenView;

    private IEnumerable<ScreenView> AllScreens()
    {
        foreach (var t in _tabs.Items.OfType<TabItem>()) if (t.Content is ScreenView v) yield return v;
        if (_single.Content is ScreenView sv) yield return sv;
        foreach (var d in _dialogs) if (d.Content is ScreenView dv) yield return dv;
    }

    private void UpdateBreadcrumb(string? navTitle = null)
    {
        var page = CurrentPage?.Tag as PageInfo;
        _breadcrumb.Text = $"{_s.Sys.Context.Info.Name}  ›  {page?.Title ?? ""}";
    }

    // ================================================================== live refresh
    private void OnRecordChanged(RecordEvent e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lock (_changedTables) _changedTables.Add(e.Table.Id);
            _changeDebounce.Stop(); _changeDebounce.Start();
        });
    }

    private async Task FlushChanges()
    {
        if (_closing) return; // window is going away: never touch the system while it is released
        _changeDebounce.Stop();
        string[] tables;
        lock (_changedTables) { tables = [.. _changedTables]; _changedTables.Clear(); }
        foreach (var t in tables) await RefreshTableEverywhere(t);
    }

    private async Task RefreshTableEverywhere(string tableId)
    {
        foreach (var v in AllScreens().ToList()) await v.RefreshTableAsync(tableId);
    }

    private void OnNotificationsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateBell);

    private void UpdateBell()
    {
        if (_closing) return;
        int n;
        try { n = _s.Sys.Notifications.UnreadCount(_s.User); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { AppHost.Log("Runtime").LogWarning(ex, "تعذر قراءة عدد الإشعارات"); return; }
        _bell.Content = n > 0 ? $"🔔 {n}" : "🔔";
        _bell.FontWeight = n > 0 ? FontWeights.Bold : FontWeights.Normal;
    }

    // ================================================================== IActionHost (may be called from a worker thread)
    private Task OnUi(Action a) => Dispatcher.CheckAccess() ? Run(a) : Dispatcher.InvokeAsync(a).Task;
    private Task<T> OnUi<T>(Func<T> f) => Dispatcher.CheckAccess() ? Task.FromResult(f()) : Dispatcher.InvokeAsync(f).Task;
    private static Task Run(Action a) { a(); return Task.CompletedTask; }

    public Task ShowMessageAsync(string title, string message, bool isError = false) => OnUi(() => { if (isError) Ui.Error(message, title); else Ui.Info(message, title); });

    public Task<bool> ConfirmAsync(string message) => OnUi(() => Ui.Confirm(message));

    public Task OpenScreenAsync(string screenId, bool asDialog, bool newTab, ActionContext ctx)
    {
        if (_closing) return Task.CompletedTask; // discarded navigation after close: no-op, not an exception
        return OnUi(() =>
    {
        var screen = _s.Sys.Context.Design.Screen(screenId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "الشاشة غير موجودة.");
        if (!_s.User.CanSeeScreen(screen.Id)) throw _s.User.Deny("ليست لديك صلاحية فتح هذه الشاشة.");
        if (asDialog || screen.Kind == ScreenKind.Dialog)
        {
            var w = new HhWindow(screen.ToString(), Math.Clamp(screen.Width + 40, 420, 1600), Math.Clamp(screen.Height + 60, 300, 1000), true);
            ThemeOf(w);
            w.Content = new ScreenView(_s, screen, this, ctx);
            _dialogs.Push(w);
            try { w.ShowDialog(); }
            finally { _dialogs.Pop(); }
            return;
        }
        var key = "screen:" + screen.Id + (newTab || ctx.RecordId is not null ? ":" + Guid.NewGuid().ToString("N")[..6] : "");
        OpenPage(key, screen.ToString() + (ctx.RecordId is { } rid ? $" #{rid}" : ""), new ScreenView(_s, screen, this, ctx));
    });
    }

    private void ThemeOf(HhWindow w) => AppHost.Services.GetService(typeof(ThemeService)).As<ThemeService>()?.Apply(_s.Sys.Context.Design.Theme, w.Resources);

    public Task<long?> OpenFormAsync(string formId, long? recordId, ActionContext ctx)
    {
        if (_closing) return Task.FromResult<long?>(null); // null == cancelled, the host-safe answer during close
        return OnUi(() =>
    {
        var f = _s.Sys.Context.Design.Form(formId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "النموذج غير موجود.");
        var t = _s.Sys.Context.Design.Table(f.TableId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "جدول النموذج غير موجود.");
        var defaults = ctx.Variables.TryGetValue("Defaults", out var d) && d is IDictionary<string, object?> dd ? dd : null;
        return RecordFormWindow.Open(_s, t, recordId, f, defaults, this);
    });
    }

    public Task CloseScreenAsync() => OnUi(() =>
    {
        if (_dialogs.Count > 0) { _dialogs.Peek().Close(); return; }
        if (UseTabs) { if (_tabs.SelectedItem is TabItem ti) _tabs.Items.Remove(ti); }
        else if (_back.Count > 0) { _single.Content = _back.Pop(); UpdateBreadcrumb(); }
    });

    public Task NavigateBackAsync()
    {
        if (_closing) return Task.CompletedTask;
        return OnUi(() =>
    {
        if (_dialogs.Count > 0) { _dialogs.Peek().Close(); return; }
        if (!UseTabs && _back.Count > 0) { _single.Content = _back.Pop(); UpdateBreadcrumb(); }
        else if (UseTabs)
        {
            _tabHistory.RemoveAll(t => !_tabs.Items.Contains(t) || t == _tabs.SelectedItem);
            if (_tabHistory.Count == 0) return;
            var prev = _tabHistory[^1];
            _tabHistory.RemoveAt(_tabHistory.Count - 1);
            _navigatingBack = true;
            try { _tabs.SelectedItem = prev; }
            finally { _navigatingBack = false; }
        }
    });
    }

    public async Task RefreshAsync(string? componentName)
    {
        if (_closing) return; // discarded refresh triggers after close must not touch a released system
        var tasks = await OnUi(() => (ActiveScreen is { } v ? v.RefreshAsync(componentName) : Task.CompletedTask));
        await tasks;
        await OnUi(UpdateBell);
    }

    public Task ApplyFilterAsync(string? componentName, ConditionNode? filter, string? searchText) => OnUi(() => ActiveScreen?.ApplyFilter(componentName, filter ?? new ConditionNode(), searchText));

    public Task<bool> SaveCurrentFormAsync() => OnUi(() =>
    {
        var form = ActiveScreen?.CurrentForm ?? Application.Current.Windows.OfType<RecordFormWindow>().FirstOrDefault(w => w.IsActive)?.Content as RecordFormPanel;
        if (form is null) throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Validation, "لا يوجد نموذج مفتوح في هذه الشاشة لحفظه.");
        form.Save();
        return true;
    });

    public Task<string?> PickOpenFileAsync(string title, string filter) => OnUi(() => Ui.OpenFile(string.IsNullOrWhiteSpace(filter) ? "كل الملفات|*.*" : filter, title));

    public Task<string?> PickSaveFileAsync(string title, string defaultName, string filter) => OnUi(() => Ui.SaveFile(string.IsNullOrWhiteSpace(filter) ? "كل الملفات|*.*" : filter, defaultName, title));

    public Task OpenFileAsync(string path) => OnUi(() => Ui.OpenWithShell(path));

    public Task PrintReportAsync(string reportId, ConditionNode? filter) => OnUi(() =>
    {
        var r = _s.Sys.Context.Design.Report(reportId) ?? throw new Core.Common.HudHudException(Core.Common.ErrorCategory.NotFound, "التقرير غير موجود.");
        OpenReport(r, filter, "report:" + r.Id + (filter is null ? "" : ":f"));
    });

    // ================================================================== reports (advanced engine with classic fallback)
    private ReportStudio.ReportServices? _reportServices;
    private ReportStudio.ReportServices Reports => _reportServices ??= new ReportStudio.ReportServices(_s);

    /// <summary>
    /// Opens a report: if a layout design exists for it (system default or the user's own default) the advanced preview is used
    /// (preview = PDF = print). Otherwise the classic ReportView opens unchanged, with an option to convert it.
    /// </summary>
    private void OpenReport(ReportDef r, ConditionNode? filter, string key)
    {
        if (!_s.User.CanRunReport(r.Id)) throw new Core.Common.HudHudException(Core.Common.ErrorCategory.Permission, "ليست لديك صلاحية تشغيل هذا التقرير.");
        if (ReportStudio.ReportStudioPage.DesignFor(Reports, r) is { } doc)
        {
            OpenPage(key, r.ToString(), new ReportStudio.ReportStudioPage(Reports, doc, extraFilter: filter));
            return;
        }
        var view = new ReportView(_s, r, filter);
        if (r.QueryId is null && global::HudHud360.Reporting.Layout.ReportLibrary.CanDesignPersonal(_s.User))
            view.OpenAdvanced = () =>
            {
                if (ReportStudio.ReportStudioPage.Migrate(Reports, r) is not { } migrated) return;
                if (UseTabs && _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Content as FrameworkElement)?.Tag is PageInfo p && p.Key == key) is { } old) _tabs.Items.Remove(old);
                OpenPage(key, r.ToString(), new ReportStudio.ReportStudioPage(Reports, migrated, openDesigner: true, extraFilter: filter));
            };
        OpenPage(key, r.ToString(), view);
    }

    private void OpenReportLibrary() => Ui.Run(() =>
        OpenPage("report-library", "مكتبة التقارير", new ReportStudio.ReportLibraryView(Reports, (k, t, c) => OpenPage(k, t, c))), "مكتبة التقارير");

    private IEnumerable<FrameworkElement> AllPages() =>
        UseTabs ? _tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<FrameworkElement>() : _single.Content is FrameworkElement f ? [f] : [];

    public Task OpenImportAsync(TableDef table) => OnUi(() => { if (ImportWizard.Run(_s, table)) _ = RefreshTableEverywhere(table.Id); });

    public async Task<string?> RunBackupAsync()
    {
        if (_closing) return null; // never start a backup while the window/system is going away
        _s.User.Demand(SystemPermission.Backup);
        var note = await OnUi(() => Ui.Prompt("نسخة احتياطية", "ملاحظة (اختياري):") ?? "");
        var rec = await Ui.Busy(() => AppHost.Platform.Backup(AppHost.S, SystemId, "manual", null, null, string.IsNullOrWhiteSpace(note) ? $"من بيئة التشغيل بواسطة {_s.User.UserName}" : note), "إنشاء نسخة احتياطية");
        if (rec is null) return null;
        await OnUi(() => Ui.Info($"تم إنشاء النسخة الاحتياطية والتحقق منها:\n{rec.Path}", "نسخة احتياطية"));
        return rec.Path;
    }

    public Task RunRestoreAsync() => OnUi(() =>
    {
        _s.User.Demand(SystemPermission.Restore);
        if (!Ui.Confirm("الاستعادة تستبدل بيانات النظام الحالية وتتطلب إغلاق جميع نوافذه.\nسيتم أخذ نسخة أمان تلقائية قبل الاستعادة.\n\nإغلاق النظام والانتقال إلى الاستعادة؟", "استعادة نسخة", danger: true, yes: "متابعة")) return;
        var file = Ui.OpenFile("نسخ هدهد ٣٦٠|*.zip;*.hhbak|كل الملفات|*.*", "اختيار نسخة احتياطية");
        if (file is null) return;
        var id = SystemId;
        if (AppHost.Services.GetService(typeof(Manager.ManagerViewModel)) is not Manager.ManagerViewModel vm)
        { Ui.Error("تعذر الوصول إلى مدير الأنظمة لتنفيذ الاستعادة. نفذها من نافذة مدير الأنظمة."); return; }
        Dispatcher.BeginInvoke(() => vm.RestoreFromFile(id, file));
        SystemSessions.CloseWindowsOf(id);
    });
}

internal static class ObjectExtensions
{
    public static T? As<T>(this object? o) where T : class => o as T;
}
