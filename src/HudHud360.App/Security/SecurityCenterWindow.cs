using System.Windows;
using Syncfusion.UI.Xaml.Grid;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Security;

namespace HudHud360.App.Security;

/// <summary>
/// Security Centre of the platform administrator (1.3): accounts, system assignments, permission matrix per system,
/// active sessions, the tamper-evident security log and the authentication policy. Every button calls a service that
/// re-checks the administrator (and asks for the password again for sensitive changes).
/// </summary>
public sealed class SecurityCenterWindow : HhWindow
{
    private PlatformSecurityService Sec => AppHost.Platform.Security;
    private static PlatformSession S => AppHost.S;

    // accounts
    private readonly SfDataGrid _accounts = Grid();
    private readonly TextBox _accSearch = new() { MinWidth = 220 };
    private readonly ComboBox _accFilter = new() { ItemsSource = new[] { "الكل", "النشطون", "المعطلون", "مدراء المنصة" }, SelectedIndex = 0, MinWidth = 130 };
    // assignments
    private readonly ListBox _assignUsers = new() { MinWidth = 220 };
    private readonly SfDataGrid _assignments = Grid();
    private readonly ComboBox _bySystem = new() { MinWidth = 240, DisplayMemberPath = "Name" };
    private readonly SfDataGrid _systemUsers = Grid();
    // roles
    private readonly ComboBox _roleSystem = new() { MinWidth = 260, DisplayMemberPath = "Name" };
    private readonly ContentControl _roleHost = new();
    // sessions / log / policy
    private readonly SfDataGrid _sessions = Grid();
    private readonly SfDataGrid _log = Grid();
    private readonly TextBox _logSearch = new() { MinWidth = 240 };
    private readonly ComboBox _logResult = new() { ItemsSource = new[] { "كل النتائج", "نجاح", "فشل", "مرفوض" }, SelectedIndex = 0, MinWidth = 120 };
    private readonly TextBlock _chain = Ui.Text("", 12, muted: true);
    private SystemSession? _roleSession;

    public SecurityCenterWindow() : base("مركز الأمان — المستخدمون والصلاحيات", 1280, 820)
    {
        AppHost.Platform.Security.DemandAdmin(AppHost.S, "فتح مركز الأمان");
        var tabs = new TabControl { Margin = new Thickness(16) };
        tabs.Items.Add(new TabItem { Header = "👤 المستخدمون", Content = AccountsTab() });
        tabs.Items.Add(new TabItem { Header = "🔗 تخصيص الأنظمة", Content = AssignmentsTab() });
        tabs.Items.Add(new TabItem { Header = "🛡 الأدوار والصلاحيات", Content = RolesTab() });
        tabs.Items.Add(new TabItem { Header = "🖥 الجلسات النشطة", Content = SessionsTab() });
        tabs.Items.Add(new TabItem { Header = "📜 سجل الأمان", Content = LogTab() });
        tabs.Items.Add(new TabItem { Header = "⚙ سياسة الدخول", Content = PolicyTab() });
        Content = tabs;
        Loaded += (_, _) => { RefreshAccounts(); RefreshAssignUsers(); RefreshSystems(); RefreshSessions(); RefreshLog(); };
        Closed += (_, _) => { if (_roleSession is not null) SystemSessions.Release(_roleSession); };
    }

    private static SfDataGrid Grid()
    {
        var g = HudHud360.App.Runtime.SfGrids.CreateReadOnly();
        g.SelectionMode = GridSelectionMode.Single;
        g.MinHeight = 200;
        return g;
    }

    private static void Col(SfDataGrid g, string header, string path, double width = 140) =>
        g.Columns.Add(new GridTextColumn { HeaderText = header, MappingName = path, Width = width, MinimumWidth = 60, AllowEditing = false });

    private static DockPanel Page(UIElement top, UIElement body)
    {
        var d = new DockPanel { Margin = new Thickness(6) };
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top); d.Children.Add(body);
        return d;
    }

    // ================================================================== accounts

    private sealed record AccountRow(PlatformAccount A, int Sessions)
    {
        public string UserName => A.UserName;
        public string DisplayName => A.DisplayName;
        public string Kind => A.IsPlatformAdmin ? "مدير منصة" : "مستخدم";
        public string Status => !A.IsActive ? "معطل" : A.LockedUntil is { } l && l > DateTime.UtcNow ? "مقفل مؤقتاً" : A.MustChangePassword ? "نشط (يغيّر كلمة المرور)" : "نشط";
        public string LastLogin => A.LastLoginAt is { } t ? t.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "—";
        public string Email => A.Email ?? "";
    }

    private UIElement AccountsTab()
    {
        Hint.SetText(_accSearch, "بحث بالاسم أو البريد…");
        Ui.Debounce(_accSearch, RefreshAccounts);
        _accFilter.SelectionChanged += (_, _) => RefreshAccounts();
        Col(_accounts, "اسم المستخدم", "UserName", 150); Col(_accounts, "الاسم", "DisplayName", 180); Col(_accounts, "النوع", "Kind", 100);
        Col(_accounts, "الحالة", "Status", 170); Col(_accounts, "آخر دخول", "LastLogin", 140); Col(_accounts, "جلسات نشطة", "Sessions", 90); Col(_accounts, "البريد", "Email", 200);
        _accounts.MouseDoubleClick += (_, _) => EditAccount();
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var b in new[]
        {
            Ui.Btn("＋ مستخدم جديد", NewAccount, "Hh.PrimaryButton"), Ui.Btn("✎ تعديل", EditAccount), Ui.Btn("⏻ تفعيل/تعطيل", ToggleAccount),
            Ui.Btn("🔑 إعادة تعيين كلمة المرور", ResetPassword), Ui.Btn("⎋ إنهاء كل الجلسات", EndSessions), Ui.Btn("📜 سجل النشاط", ShowActivity)
        }) bar.Children.Add(b);
        bar.Children.Add(_accSearch); bar.Children.Add(_accFilter);
        return Page(bar, _accounts);
    }

    private PlatformAccount? SelAccount() => (_accounts.SelectedItem as AccountRow)?.A;

    private void RefreshAccounts() => Ui.Run(() =>
    {
        var active = Sec.Sessions(S).GroupBy(x => x.AccountId).ToDictionary(g => g.Key, g => g.Count());
        var q = Sec.Accounts(S, string.IsNullOrWhiteSpace(_accSearch.Text) ? null : _accSearch.Text.Trim()).AsEnumerable();
        q = _accFilter.SelectedIndex switch { 1 => q.Where(a => a.IsActive), 2 => q.Where(a => !a.IsActive), 3 => q.Where(a => a.IsPlatformAdmin), _ => q };
        _accounts.ItemsSource = q.Select(a => new AccountRow(a, active.GetValueOrDefault(a.Id))).ToList();
    }, "تحميل المستخدمين");

    private (bool Ok, PlatformAccount A, string? Password, bool MustChange) AccountDialog(PlatformAccount? existing)
    {
        var a = existing ?? new PlatformAccount();
        var d = new FormDialog(existing is null ? "مستخدم جديد" : $"تعديل «{a.UserName}»", 520);
        var user = d.Add("اسم المستخدم", new TextBox { Text = a.UserName });
        var disp = d.Add("الاسم الظاهر", new TextBox { Text = a.DisplayName });
        var mail = d.Add("البريد (اختياري)", new TextBox { Text = a.Email ?? "" });
        var admin = d.Add("الدور في المنصة", new ComboBox { ItemsSource = new[] { "مستخدم أنظمة", "مدير منصة (كل الصلاحيات)" }, SelectedIndex = a.IsPlatformAdmin ? 1 : 0 });
        var attrs = d.Add("سمات (مفتاح=قيمة لكل سطر)", new TextBox { Text = string.Join("\n", a.Attributes.Select(kv => $"{kv.Key}={kv.Value}")), AcceptsReturn = true, Height = 70 });
        PasswordBox? pw = null, pw2 = null; CheckBox? must = null;
        if (existing is null)
        {
            pw = d.Add("كلمة مرور مؤقتة", new PasswordBox());
            pw2 = d.Add("تأكيدها", new PasswordBox());
            must = d.Add("", new CheckBox { Content = "يجب تغييرها عند أول دخول", IsChecked = true });
        }
        var min = Sec.Policy.MinPasswordLength;
        var strength = Sec.Policy.PasswordStrength;
        d.Validate = () => string.IsNullOrWhiteSpace(user.Text) ? "اسم المستخدم مطلوب."
            : pw is not null && pw.Password != pw2!.Password ? "كلمتا المرور غير متطابقتين."
            : pw is not null ? global::HudHud360.Security.PasswordHasher.CheckPolicy(pw.Password, min, strength, user.Text.Trim()).FirstOrDefault() : null;
        if (d.ShowDialog() != true) return (false, a, null, false);
        var r = existing is null ? new PlatformAccount() : HudHud360.Core.Common.Json.DeepClone(existing);
        r.UserName = user.Text.Trim(); r.DisplayName = disp.Text.Trim(); r.Email = string.IsNullOrWhiteSpace(mail.Text) ? null : mail.Text.Trim();
        r.IsPlatformAdmin = admin.SelectedIndex == 1;
        r.Attributes = attrs.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('=', 2)).Where(p => p.Length == 2 && p[0].Trim().Length > 0).GroupBy(p => p[0].Trim()).ToDictionary(g => g.Key, g => g.Last()[1].Trim());
        return (true, r, pw?.Password, must?.IsChecked == true);
    }

    private void NewAccount()
    {
        var (ok, a, pw, must) = AccountDialog(null);
        if (!ok) return;
        Ui.Run(() =>
        {
            Sec.CreateAccount(S, a, pw!, must);
            RefreshAccounts(); RefreshAssignUsers();
            Ui.Info(a.IsPlatformAdmin ? "تم إنشاء حساب مدير منصة." : "تم إنشاء المستخدم. لا يرى أي نظام حتى تخصصه له من «تخصيص الأنظمة».");
        }, "إنشاء مستخدم");
    }

    private void EditAccount()
    {
        if (SelAccount() is not { } cur) return;
        var (ok, a, _, _) = AccountDialog(cur);
        if (!ok) return;
        Ui.Run(() => { Sec.UpdateAccount(S, a); RefreshAccounts(); RefreshAssignUsers(); }, "تعديل مستخدم");
    }

    private void ToggleAccount()
    {
        if (SelAccount() is not { } a) return;
        if (a.IsActive && !Ui.Confirm($"تعطيل «{a.UserName}»؟ تُغلق جلساته فوراً ويبقى سجله محفوظاً.", danger: true, yes: "تعطيل")) return;
        Ui.Run(() => { Sec.SetActive(S, a.Id, !a.IsActive); RefreshAccounts(); RefreshSessions(); }, "تفعيل/تعطيل مستخدم");
    }

    private void ResetPassword()
    {
        if (SelAccount() is not { } a) return;
        var p = Ui.PromptPassword("إعادة تعيين كلمة المرور", $"كلمة مرور مؤقتة لـ {a.UserName} (يُطلب تغييرها عند الدخول):", true, Sec.Policy.MinPasswordLength);
        if (p is null) return;
        Ui.Run(() => { Sec.ResetPassword(S, a.Id, p, mustChange: true); RefreshAccounts(); Ui.Info("تم التعيين وأُنهيت جلسات المستخدم."); }, "إعادة تعيين كلمة المرور");
    }

    private void EndSessions()
    {
        if (SelAccount() is not { } a) return;
        if (!Ui.Confirm($"إنهاء كل جلسات «{a.UserName}» الآن؟ تُغلق نوافذه المفتوحة وتفقد كل صلاحياتها فوراً.", yes: "إنهاء")) return;
        Ui.Run(() => { Sec.EndSessions(S, a.Id); RefreshAccounts(); RefreshSessions(); }, "إنهاء الجلسات");
    }

    private void ShowActivity()
    {
        if (SelAccount() is not { } a) return;
        Ui.Run(() =>
        {
            var rows = Sec.SecurityLog(S, accountId: a.Id, limit: 300);
            var w = new HhWindow($"سجل نشاط «{a.UserName}»", 900, 560);
            var g = Grid(); LogColumns(g); g.ItemsSource = rows; g.Margin = new Thickness(12);
            w.Content = g; w.Owner = this; w.Show();
        }, "سجل النشاط");
    }

    // ================================================================== assignments

    private sealed record AssignmentRow(SystemAssignment X, string SystemName, string Roles)
    {
        public string From => X.ValidFrom?.ToLocalTime().ToString("yyyy/MM/dd") ?? "—";
        public string To => X.ValidTo?.ToLocalTime().ToString("yyyy/MM/dd") ?? "—";
        public string Status => X.StatusText(DateTime.UtcNow);
        public string LastOpened => X.LastOpenedAt?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "—";
    }

    private sealed record SystemUserRow(PlatformAccount A, SystemAssignment X, string Roles)
    {
        public string UserName => A.UserName;
        public string DisplayName => A.DisplayName;
        public string Status => !A.IsActive ? "حساب معطل" : X.StatusText(DateTime.UtcNow);
    }

    private UIElement AssignmentsTab()
    {
        _assignUsers.DisplayMemberPath = "UserName";
        _assignUsers.SelectionChanged += (_, _) => RefreshAssignments();
        Col(_assignments, "النظام", "SystemName", 200); Col(_assignments, "الأدوار", "Roles", 260); Col(_assignments, "من", "From", 100);
        Col(_assignments, "إلى", "To", 100); Col(_assignments, "الحالة", "Status", 140); Col(_assignments, "آخر فتح", "LastOpened", 140);
        _assignments.MouseDoubleClick += (_, _) => EditAssignment();
        var bar = Ui.Row(Ui.Btn("＋ تخصيص نظام", NewAssignment, "Hh.PrimaryButton"), Ui.Btn("✎ تعديل الأدوار والمدة", EditAssignment),
            Ui.Btn("⏸ سحب/إعادة الوصول", ToggleAssignment), Ui.Btn("🗑 حذف التخصيص", RemoveAssignment, "Hh.DangerButton"));
        bar.Margin = new Thickness(0, 0, 0, 8);
        var right = Page(bar, _assignments);
        var perUser = new DockPanel();
        var users = Page(Ui.Text("المستخدمون", 14, true), _assignUsers); users.Width = 240;
        DockPanel.SetDock(users, Dock.Left);
        perUser.Children.Add(users); perUser.Children.Add(right);

        _bySystem.SelectionChanged += (_, _) => RefreshSystemUsers();
        Col(_systemUsers, "اسم المستخدم", "UserName", 160); Col(_systemUsers, "الاسم", "DisplayName", 200); Col(_systemUsers, "الأدوار", "Roles", 300); Col(_systemUsers, "الحالة", "Status", 160);
        var perSystem = Page(Ui.Row(Ui.Text("مستخدمو النظام:", 13, true), _bySystem), _systemUsers);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "حسب المستخدم", Content = perUser });
        tabs.Items.Add(new TabItem { Header = "حسب النظام", Content = perSystem });
        return tabs;
    }

    private PlatformAccount? AssignUser() => _assignUsers.SelectedItem as PlatformAccount;

    private void RefreshAssignUsers() => Ui.Run(() =>
    {
        var keep = AssignUser()?.Id;
        var list = Sec.Accounts(S).Where(a => !a.IsPlatformAdmin).ToList();
        _assignUsers.ItemsSource = list;
        _assignUsers.SelectedItem = list.FirstOrDefault(a => a.Id == keep) ?? list.FirstOrDefault();
    }, "تحميل المستخدمين");

    private void RefreshSystems() => Ui.Run(() =>
    {
        var systems = AppHost.Platform.Systems(S);
        _bySystem.ItemsSource = systems; _roleSystem.ItemsSource = systems;
        if (systems.Count > 0) { _bySystem.SelectedIndex = 0; }
    }, "تحميل الأنظمة");

    private string RoleNames(string systemId, IEnumerable<string> ids)
    {
        var roles = Sec.SystemRoles(S, systemId).ToDictionary(r => r.Id);
        return string.Join("، ", ids.Select(id => roles.TryGetValue(id, out var r) ? r.ToString() : "؟"));
    }

    private void RefreshAssignments() => Ui.Run(() =>
    {
        if (AssignUser() is not { } a) { _assignments.ItemsSource = null; return; }
        var systems = AppHost.Platform.Systems(S).ToDictionary(x => x.SystemId);
        _assignments.ItemsSource = Sec.AssignmentsOf(S, a.Id)
            .Select(x => new AssignmentRow(x, systems.TryGetValue(x.SystemId, out var si) ? si.Name : "(نظام محذوف)", systems.ContainsKey(x.SystemId) ? RoleNames(x.SystemId, x.RoleIds) : ""))
            .ToList();
    }, "تحميل التخصيصات");

    private void RefreshSystemUsers() => Ui.Run(() =>
    {
        if (_bySystem.SelectedItem is not SystemInfo si) { _systemUsers.ItemsSource = null; return; }
        _systemUsers.ItemsSource = Sec.AssignmentsForSystem(S, si.SystemId).Select(t => new SystemUserRow(t.Account, t.Assignment, RoleNames(si.SystemId, t.Assignment.RoleIds))).ToList();
    }, "تحميل مستخدمي النظام");

    /// <summary>System + roles inside it + optional validity window. Roles are read from the chosen system's own database.</summary>
    private void AssignmentDialog(PlatformAccount a, SystemAssignment? existing)
    {
        var systems = AppHost.Platform.Systems(S);
        if (systems.Count == 0) { Ui.Info("لا توجد أنظمة بعد."); return; }
        var d = new FormDialog(existing is null ? $"تخصيص نظام لـ «{a.UserName}»" : "تعديل التخصيص", 540);
        var sys = d.Add("النظام", new ComboBox { ItemsSource = systems, DisplayMemberPath = "Name", IsEnabled = existing is null });
        var roles = new StackPanel();
        d.Add("الأدوار داخل النظام", new ScrollViewer { Content = roles, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var from = d.Add("يبدأ في (اختياري)", new DatePicker { SelectedDate = existing?.ValidFrom?.ToLocalTime() });
        var to = d.Add("ينتهي في (اختياري)", new DatePicker { SelectedDate = existing?.ValidTo?.ToLocalTime() });
        void LoadRoles()
        {
            roles.Children.Clear();
            if (sys.SelectedItem is not SystemInfo si) return;
            foreach (var r in Sec.SystemRoles(S, si.SystemId))
                roles.Children.Add(new CheckBox { Content = r.ToString() + (r.Permissions.IsAdministrator ? " 👑" : ""), Tag = r.Id, IsChecked = existing?.RoleIds.Contains(r.Id) == true, Margin = new Thickness(0, 2, 0, 2) });
        }
        sys.SelectionChanged += (_, _) => Ui.Run(LoadRoles, "تحميل الأدوار");
        sys.SelectedItem = existing is null ? systems[0] : systems.FirstOrDefault(x => x.SystemId == existing.SystemId);
        d.Validate = () => roles.Children.OfType<CheckBox>().Any(c => c.IsChecked == true) ? null : "اختر دوراً واحداً على الأقل.";
        if (d.ShowDialog() != true || sys.SelectedItem is not SystemInfo chosen) return;
        var ids = roles.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        Ui.Run(() =>
        {
            Sec.Assign(S, a.Id, chosen.SystemId, ids, from.SelectedDate, to.SelectedDate?.Date.AddDays(1).AddSeconds(-1), existing?.LinkedSystemUserId);
            RefreshAssignments(); RefreshSystemUsers();
        }, "تخصيص نظام");
    }

    private void NewAssignment() { if (AssignUser() is { } a) AssignmentDialog(a, null); }
    private void EditAssignment() { if (AssignUser() is { } a && _assignments.SelectedItem is AssignmentRow r) AssignmentDialog(a, r.X); }

    private void ToggleAssignment()
    {
        if (_assignments.SelectedItem is not AssignmentRow r) return;
        Ui.Run(() => { Sec.SetAssignmentActive(S, r.X.Id, !r.X.IsActive); RefreshAssignments(); RefreshSystemUsers(); }, "سحب الوصول");
    }

    private void RemoveAssignment()
    {
        if (_assignments.SelectedItem is not AssignmentRow r) return;
        if (!Ui.Confirm($"حذف تخصيص «{r.SystemName}»؟ يفقد المستخدم الوصول فوراً (يبقى في السجل).", danger: true, yes: "حذف")) return;
        Ui.Run(() => { Sec.RemoveAssignment(S, r.X.Id); RefreshAssignments(); RefreshSystemUsers(); }, "حذف تخصيص");
    }

    // ================================================================== roles

    private UIElement RolesTab()
    {
        var open = Ui.Btn("فتح مصفوفة الصلاحيات", OpenRoles, "Hh.PrimaryButton");
        var top = Ui.Col(Ui.Row(Ui.Text("النظام:", 13, true), _roleSystem, open),
            Ui.Text("الأدوار والصلاحيات محفوظة داخل كل نظام. لا يُمنح أي حق ضمنياً، ولا يمكن لأي دور أن يتجاوز صلاحيات من يعدّله.", 12, muted: true, wrap: true));
        top.Margin = new Thickness(0, 0, 0, 10);
        _roleHost.Content = Ui.Text("اختر نظاماً ثم «فتح مصفوفة الصلاحيات».", 13, muted: true);
        return Page(top, _roleHost);
    }

    private void OpenRoles()
    {
        if (_roleSystem.SelectedItem is not SystemInfo si) return;
        Ui.Run(() =>
        {
            if (_roleSession is not null) { SystemSessions.Release(_roleSession); _roleSession = null; }
            _roleSession = SystemSessions.Acquire(si.SystemId);
            if (_roleSession is null) return;
            _roleHost.Content = new RoleMatrixEditor(_roleSession);
        }, "فتح الأدوار");
    }

    // ================================================================== sessions

    private UIElement SessionsTab()
    {
        Col(_sessions, "المستخدم", "UserName", 160); Col(_sessions, "الجهاز", "Machine", 160); Col(_sessions, "بدأت", "StartedAt", 170); Col(_sessions, "آخر نشاط", "LastSeenAt", 170); Col(_sessions, "المعرف", "Id", 110);
        var bar = Ui.Row(Ui.Btn("⟳ تحديث", RefreshSessions), Ui.Btn("⎋ إنهاء جلسات هذا المستخدم", () =>
        {
            if (_sessions.SelectedItem is not PlatformSessionRecord r) return;
            Ui.Run(() => { Sec.EndSessions(S, r.AccountId); RefreshSessions(); RefreshAccounts(); }, "إنهاء الجلسات");
        }, "Hh.DangerButton"));
        bar.Margin = new Thickness(0, 0, 0, 8);
        return Page(bar, _sessions);
    }

    private void RefreshSessions() => Ui.Run(() => _sessions.ItemsSource = Sec.Sessions(S), "تحميل الجلسات");

    // ================================================================== security log

    private static void LogColumns(SfDataGrid g)
    {
        Col(g, "الوقت (UTC)", "At", 170); Col(g, "المستخدم", "UserName", 120); Col(g, "العملية", "Action", 220); Col(g, "النظام", "SystemId", 110);
        Col(g, "الهدف", "Target", 140); Col(g, "النتيجة", "Result", 80); Col(g, "التفاصيل", "Details", 360);
    }

    private UIElement LogTab()
    {
        LogColumns(_log);
        Hint.SetText(_logSearch, "بحث في العملية أو المستخدم أو التفاصيل…");
        Ui.Debounce(_logSearch, RefreshLog);
        _logResult.SelectionChanged += (_, _) => RefreshLog();
        var bar = Ui.Row(_logSearch, _logResult, Ui.Btn("⟳", RefreshLog, tooltip: "تحديث"), Ui.Btn("🔒 فحص سلامة السجل", () => Ui.Run(() =>
        {
            var v = Sec.VerifySecurityLog(S);
            _chain.Text = v.Intact ? $"✔ السجل سليم ({v.Count} قيد) — سلسلة البصمات متصلة." : $"✘ السجل معدّل يدوياً عند القيد رقم {v.BrokenAt}.";
        }, "فحص السجل")), _chain);
        bar.Margin = new Thickness(0, 0, 0, 8);
        return Page(Ui.Col(bar, Ui.Text("السجل للإضافة فقط ومحمي بسلسلة بصمات SHA-256: أي تعديل يدوي على الملف يظهر عند الفحص (من يملك صلاحيات المسؤول على الجهاز يستطيع حذف الملف كله).", 11, muted: true, wrap: true)), _log);
    }

    private void RefreshLog() => Ui.Run(() =>
    {
        var result = _logResult.SelectedIndex > 0 ? (string)_logResult.SelectedItem : null;
        _log.ItemsSource = Sec.SecurityLog(S, string.IsNullOrWhiteSpace(_logSearch.Text) ? null : _logSearch.Text.Trim(), result: result, limit: 2000);
    }, "تحميل سجل الأمان");

    // ================================================================== policy

    private UIElement PolicyTab()
    {
        var p = Sec.Policy;
        var min = new TextBox { Text = p.MinPasswordLength.ToString() };
        var thr = new TextBox { Text = p.LockoutThreshold.ToString() };
        var lockM = new TextBox { Text = p.LockoutMinutes.ToString() };
        var idle = new TextBox { Text = p.IdleMinutes.ToString() };
        var reauth = new TextBox { Text = p.ReauthMinutes.ToString() };
        var up = new CheckBox { Content = "حرف كبير (A–Z)", IsChecked = p.PasswordStrength.RequireUppercase };
        var low = new CheckBox { Content = "حرف صغير (a–z)", IsChecked = p.PasswordStrength.RequireLowercase };
        var dig = new CheckBox { Content = "رقم (0–9)", IsChecked = p.PasswordStrength.RequireDigit };
        var sym = new CheckBox { Content = "رمز (!@#$…)", IsChecked = p.PasswordStrength.RequireSymbol };
        var hist = new TextBox { Text = p.PasswordStrength.HistoryCount.ToString() };
        static int N(TextBox t, int fallback) => int.TryParse(t.Text.Trim(), out var v) ? v : fallback;
        var save = Ui.Btn("💾 حفظ السياسة", () => Ui.Run(() =>
        {
            Sec.SetPolicy(S, new PlatformSecurityPolicy
            {
                MinPasswordLength = N(min, p.MinPasswordLength), LockoutThreshold = N(thr, p.LockoutThreshold), LockoutMinutes = N(lockM, p.LockoutMinutes),
                IdleMinutes = N(idle, p.IdleMinutes), ReauthMinutes = N(reauth, p.ReauthMinutes),
                PasswordStrength = new PasswordStrength
                {
                    RequireUppercase = up.IsChecked == true, RequireLowercase = low.IsChecked == true,
                    RequireDigit = dig.IsChecked == true, RequireSymbol = sym.IsChecked == true,
                    HistoryCount = N(hist, p.PasswordStrength.HistoryCount)
                }
            });
            Ui.Info("تم حفظ سياسة الدخول.");
        }, "حفظ سياسة الأمان"), "Hh.PrimaryButton");
        return new StackPanel
        {
            Margin = new Thickness(10), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                Ui.Labeled("الحد الأدنى لطول كلمة المرور (8–128)", min, 300), Ui.Labeled("عدد المحاولات الفاشلة قبل القفل (3–20)", thr, 300),
                Ui.Labeled("مدة القفل بالدقائق", lockM, 300), Ui.Labeled("إنهاء الجلسة بعد عدم النشاط (دقائق، 0 = أبداً)", idle, 300),
                Ui.Labeled("صلاحية تأكيد الهوية للعمليات الحساسة (دقائق)", reauth, 300), save,
                Ui.Text("كلمات المرور تُخزَّن مجزأة بـ PBKDF2-SHA256 مع ملح لكل مستخدم ولا تُسجَّل أبداً. لا يوجد حساب افتراضي ولا كلمة مرور افتراضية.", 11, muted: true, wrap: true)
            }
        };
    }
}
