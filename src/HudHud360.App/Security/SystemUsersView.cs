using System.Windows;
using Syncfusion.UI.Xaml.Grid;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;

namespace HudHud360.App.Security;

/// <summary>
/// "System users" page for an operational manager (a role with ManageUsers inside one system, 1.3).
/// He sees only the accounts assigned to THIS system, can change their roles or pause/resume their access, and edit roles
/// within his own rights. He cannot create platform accounts, assign other systems, or touch design / restore rights:
/// every call is re-checked by the platform security service (delegation + WithinRights).
/// </summary>
public sealed class SystemUsersView : UserControl
{
    private readonly SystemSession _s;
    private readonly SfDataGrid _users = HudHud360.App.Runtime.SfGrids.CreateReadOnly();

    private sealed record Row(PlatformAccount A, SystemAssignment X, string Roles)
    {
        public string UserName => A.UserName;
        public string DisplayName => A.DisplayName;
        public string Status => !A.IsActive ? "حساب معطل" : X.StatusText(DateTime.UtcNow);
        public string LastOpened => X.LastOpenedAt?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "—";
    }

    public SystemUsersView(SystemSession session)
    {
        _s = session;
        foreach (var (h, p, w) in new[] { ("اسم المستخدم", "UserName", 160.0), ("الاسم", "DisplayName", 200.0), ("الأدوار", "Roles", 320.0), ("الحالة", "Status", 150.0), ("آخر فتح", "LastOpened", 140.0) })
            _users.Columns.Add(new GridTextColumn { HeaderText = h, MappingName = p, Width = w, MinimumWidth = 60, AllowEditing = false });
        _users.SelectionMode = GridSelectionMode.Single;
        HudHud360.App.Runtime.SfGridAttach.Attach(_users, session, "systemusers.columns");
        _users.MouseDoubleClick += (_, _) => ChangeRoles();
        var bar = Ui.Row(Ui.Btn("✎ تغيير الأدوار", ChangeRoles, "Hh.PrimaryButton"), Ui.Btn("⏸ إيقاف/استئناف الوصول", ToggleAccess), Ui.Btn("⟳ تحديث", Refresh));
        bar.Margin = new Thickness(0, 0, 0, 8);
        var note = Ui.Text("يظهر هنا مستخدمو هذا النظام فقط. إنشاء الحسابات وتخصيص الأنظمة من صلاحيات مدير المنصة.", 11, muted: true, wrap: true);
        note.Margin = new Thickness(0, 0, 0, 6);
        var usersPage = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(note, Dock.Top); DockPanel.SetDock(bar, Dock.Top);
        usersPage.Children.Add(note); usersPage.Children.Add(bar); usersPage.Children.Add(_users);

        var tabs = new TabControl { Margin = new Thickness(8) };
        tabs.Items.Add(new TabItem { Header = "👥 المستخدمون", Content = usersPage });
        tabs.Items.Add(new TabItem { Header = "🛡 الأدوار والصلاحيات", Content = new RoleMatrixEditor(session) });
        Content = tabs;
        Loaded += (_, _) => Refresh();
    }

    private string SystemId => _s.SystemId;

    private void Refresh() => Ui.Run(() =>
    {
        var roles = AppHost.Platform.Security.SystemRoles(AppHost.S, SystemId).ToDictionary(r => r.Id);
        _users.ItemsSource = AppHost.Platform.Security.AssignmentsForSystem(AppHost.S, SystemId)
            .Where(t => !t.Account.IsPlatformAdmin)
            .Select(t => new Row(t.Account, t.Assignment, string.Join("، ", t.Assignment.RoleIds.Select(id => roles.TryGetValue(id, out var r) ? r.ToString() : "؟"))))
            .ToList();
    }, "تحميل مستخدمي النظام");

    private void ChangeRoles()
    {
        if (_users.SelectedItem is not Row row) return;
        List<RoleDef> roles = [];
        Ui.Run(() => roles = AppHost.Platform.Security.SystemRoles(AppHost.S, SystemId), "تحميل الأدوار");
        var d = new FormDialog($"أدوار «{row.UserName}» في هذا النظام", 460);
        var list = new StackPanel();
        foreach (var r in roles.Where(r => !r.Permissions.IsAdministrator || row.X.RoleIds.Contains(r.Id)))
            list.Children.Add(new CheckBox { Content = r.ToString(), Tag = r.Id, IsChecked = row.X.RoleIds.Contains(r.Id), Margin = new Thickness(0, 2, 0, 2) });
        d.Add("الأدوار", new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        d.Validate = () => list.Children.OfType<CheckBox>().Any(c => c.IsChecked == true) ? null : "اختر دوراً واحداً على الأقل.";
        if (d.ShowDialog() != true) return;
        var ids = list.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        Ui.Run(() => { AppHost.Platform.Security.SetSystemRoles(AppHost.S, SystemId, row.A.Id, ids); Refresh(); }, "تغيير الأدوار");
    }

    private void ToggleAccess()
    {
        if (_users.SelectedItem is not Row row) return;
        if (row.X.IsActive && !Ui.Confirm($"إيقاف وصول «{row.UserName}» إلى هذا النظام؟ تُغلق جلسته فيه فوراً.", danger: true, yes: "إيقاف")) return;
        Ui.Run(() => { AppHost.Platform.Security.SetSystemAccess(AppHost.S, SystemId, row.A.Id, !row.X.IsActive); Refresh(); }, "إيقاف/استئناف الوصول");
    }
}
