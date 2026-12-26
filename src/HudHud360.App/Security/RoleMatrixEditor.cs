using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Security;
using HudHud360.Security;

namespace HudHud360.App.Security;

/// <summary>
/// Permission matrix of one system (1.3): roles × (system rights, table rights, record scope, field access, screens, reports).
/// Used by the platform administrator (Security Centre) and by an operational system manager (Runtime → system users).
/// The editor offers only what the editing session may grant; the final check is <c>UserService.SaveRole</c>
/// ("no role above its creator", platform-reserved rights, built-in roles), so a crafted role is refused there too.
/// </summary>
public sealed class RoleMatrixEditor : DockPanel
{
    private readonly SystemSession _s;
    private readonly ListBox _roles = new() { MinWidth = 220 };
    private readonly StackPanel _editor = new() { Margin = new Thickness(14, 0, 0, 0) };
    private readonly TextBlock _usersOfRole = Ui.Text("", 12, muted: true, wrap: true);
    private RoleDef? _role;
    private bool _dirty;

    internal static readonly (TablePermission P, string Name)[] TableRights =
    [
        (TablePermission.View, "عرض"), (TablePermission.Search, "بحث"), (TablePermission.Filter, "تصفية"), (TablePermission.Add, "إضافة"),
        (TablePermission.Edit, "تعديل"), (TablePermission.Delete, "حذف"), (TablePermission.Approve, "اعتماد"), (TablePermission.Reject, "رفض"),
        (TablePermission.Print, "طباعة"), (TablePermission.Export, "تصدير"), (TablePermission.Import, "استيراد"), (TablePermission.Archive, "أرشفة"),
        (TablePermission.Restore, "استرجاع"), (TablePermission.Attach, "مرفقات")
    ];

    /// <summary>Design and Restore are platform-reserved: never offered for a role.</summary>
    internal static readonly (SystemPermission P, string Name)[] SystemRights =
    [
        (SystemPermission.Run, "تشغيل النظام"), (SystemPermission.ManageUsers, "إدارة مستخدمي النظام وأدواره (مدير تشغيلي)"),
        (SystemPermission.Backup, "النسخ الاحتياطي لهذا النظام"), (SystemPermission.ViewAudit, "عرض سجل التدقيق"),
        (SystemPermission.ExportAudit, "تصدير سجل التدقيق"), (SystemPermission.ManageTasks, "إدارة المهام"),
        (SystemPermission.DesignReports, "تصميم تقارير شخصية"), (SystemPermission.ManageReports, "إدارة تصاميم التقارير على مستوى النظام")
    ];

    public RoleMatrixEditor(SystemSession s)
    {
        _s = s;
        var left = new DockPanel { Width = 250 };
        var bar = Ui.Row(Ui.Btn("＋ دور", NewRole), Ui.Btn("⧉ نسخ", CopyRole), Ui.Btn("⏻ تعطيل/تفعيل", ToggleRole), Ui.Btn("🗑", DeleteRole, "Hh.DangerButton", "حذف الدور"));
        bar.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(bar, Dock.Top);
        left.Children.Add(bar);
        left.Children.Add(_roles);
        _roles.SelectionChanged += (_, _) =>
        {
            if (_roles.SelectedItem is not RoleDef r || r.Id == _role?.Id) return;
            if (_dirty && !Ui.Confirm("توجد تعديلات غير محفوظة على الدور الحالي. تجاهلها؟")) { _roles.SelectedItem = _role; return; }
            Load(r.Id);
        };
        DockPanel.SetDock(left, Dock.Left);
        Children.Add(left);
        Children.Add(new ScrollViewer { Content = _editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Reload();
    }

    private UserSession U => _s.User;

    public void Reload() => Ui.Run(() =>
    {
        var keep = _role?.Id;
        _roles.ItemsSource = _s.Sys.Users.Roles();
        if (keep is not null) _roles.SelectedItem = ((List<RoleDef>)_roles.ItemsSource).FirstOrDefault(r => r.Id == keep);
        if (_role is null) Build();
    }, "تحميل الأدوار");

    private void Load(string id)
    {
        _role = _s.Sys.Users.FindRole(id) is { } r ? Json.DeepClone(r) : null;
        _dirty = false;
        Build();
    }

    private void Dirty() => _dirty = true;

    private void NewRole() => Ui.Run(() =>
    {
        var n = Ui.Prompt("دور جديد", "اسم الدور:");
        if (string.IsNullOrWhiteSpace(n)) return;
        var r = new RoleDef { Name = n.Trim(), Permissions = { FormatVersion = PermissionSet.CurrentFormat } };
        _s.Sys.Users.SaveRole(U, r);
        _role = null; Reload(); Load(r.Id);
    }, "دور جديد");

    private void CopyRole() => Ui.Run(() =>
    {
        if (_role is null) return;
        var c = _s.Sys.Users.CopyRole(U, _role.Id);
        Reload(); Load(c.Id);
    }, "نسخ دور");

    private void ToggleRole() => Ui.Run(() =>
    {
        if (_role is null) return;
        var r = _s.Sys.Users.FindRole(_role.Id)!;
        r.Disabled = !r.Disabled;
        _s.Sys.Users.SaveRole(U, r);
        Reload(); Load(r.Id);
        Ui.Info(r.Disabled ? "تم تعطيل الدور: لا يمنح أي صلاحية حتى يُفعَّل (يسري فوراً عند الدخول التالي للنظام)." : "تم تفعيل الدور.");
    }, "تعطيل دور");

    private void DeleteRole() => Ui.Run(() =>
    {
        if (_role is null) return;
        if (!Ui.Confirm($"حذف الدور «{_role.Name}»؟", danger: true, yes: "حذف")) return;
        _s.Sys.Users.DeleteRole(U, _role.Id);
        _role = null; _dirty = false; Reload(); Build();
    }, "حذف دور");

    private void Build()
    {
        _editor.Children.Clear();
        if (_role is not { } r) { _editor.Children.Add(Ui.Text("اختر دوراً لعرض صلاحياته وتعديلها.", 13, muted: true)); return; }
        var p = r.Permissions;
        var save = Ui.Btn("💾 حفظ الدور", () => Ui.Run(() =>
        {
            _s.Sys.Users.SaveRole(U, r);
            _dirty = false; Reload();
            Ui.Info("تم حفظ الدور. تُطبَّق الصلاحيات الجديدة على المستخدمين عند فتحهم النظام التالي (والجلسات المفتوحة تتحدث خلال 30 ثانية).");
        }, "حفظ دور"), "Hh.PrimaryButton");
        _editor.Children.Add(Ui.Row(Ui.Text("🛡 " + r, 16, true), save, Ui.Btn("↺ تجاهل", () => Load(r.Id))));
        if (r.BuiltIn && !U.IsPlatformAdmin) _editor.Children.Add(Ui.Text("دور أساسي: يعدّله مدير المنصة فقط.", 12, muted: true));

        var name = new TextBox { Text = r.Name, IsReadOnly = r.BuiltIn }; name.TextChanged += (_, _) => { r.Name = name.Text.Trim(); Dirty(); };
        var desc = new TextBox { Text = r.Description ?? "" }; desc.TextChanged += (_, _) => { r.Description = desc.Text; Dirty(); };
        _editor.Children.Add(Ui.Labeled("الاسم", name)); _editor.Children.Add(Ui.Labeled("الوصف", desc));

        _usersOfRole.Text = UsersOf(r);
        _editor.Children.Add(_usersOfRole);

        if (U.IsPlatformAdmin || U.IsAdmin)
        {
            var admin = new CheckBox { Content = "👑 مسؤول هذا النظام (كل صلاحيات النظام عدا التصميم والاستعادة)", IsChecked = p.IsAdministrator, Margin = new Thickness(0, 8, 0, 4) };
            admin.Click += (_, _) => { p.IsAdministrator = admin.IsChecked == true; Dirty(); Build(); _dirty = true; };
            _editor.Children.Add(admin);
            if (p.IsAdministrator) return;
        }

        _editor.Children.Add(Ui.Text("صلاحيات النظام", 14, true));
        var sys = new WrapPanel();
        foreach (var (sp, sn) in SystemRights)
        {
            var cb = new CheckBox { Content = sn, IsChecked = p.System.HasFlag(sp), Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { p.System = cb.IsChecked == true ? p.System | sp : p.System & ~sp; Dirty(); };
            sys.Children.Add(cb);
        }
        _editor.Children.Add(sys);
        _editor.Children.Add(Ui.Text("التصميم والاستعادة وبناء الأنظمة حكر على مدير المنصة ولا يمنحها أي دور. لا يمكنك منح صلاحية لا تملكها.", 11, muted: true, wrap: true));

        _editor.Children.Add(Ui.Text("صلاحيات الجداول", 14, true));
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        foreach (var _ in TableRights) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        for (var i = 0; i < TableRights.Length; i++) { var h = Ui.Text(TableRights[i].Name, 11, true); h.Margin = new Thickness(4, 0, 4, 4); Grid.SetColumn(h, i + 1); g.Children.Add(h); }
        var scopeHead = Ui.Text("نطاق السجلات", 11, true); Grid.SetColumn(scopeHead, TableRights.Length + 1); g.Children.Add(scopeHead);
        var row = 1;
        foreach (var t in _s.Sys.Context.Design.Tables.Where(x => !x.IsJunction))
        {
            g.RowDefinitions.Add(new RowDefinition());
            var ta = p.Tables.TryGetValue(t.Id, out var x) ? x : null;
            var lbl = Ui.Text(t.DisplayName, 12.5); Grid.SetRow(lbl, row); g.Children.Add(lbl);
            for (var i = 0; i < TableRights.Length; i++)
            {
                var perm = TableRights[i].P; var tid = t.Id;
                var cb = new CheckBox { IsChecked = ta is not null && ta.Permissions.HasFlag(perm), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 3, 4, 3) };
                System.Windows.Automation.AutomationProperties.SetName(cb, $"{t.DisplayName}: {TableRights[i].Name}");
                cb.Click += (_, _) =>
                {
                    var acc = Access(p, tid);
                    acc.Permissions = cb.IsChecked == true
                        ? acc.Permissions | perm | TablePermission.View | (perm == TablePermission.View ? TablePermission.Search | TablePermission.Filter : 0)
                        : perm == TablePermission.View ? TablePermission.None : acc.Permissions & ~perm;
                    Dirty(); Build(); _dirty = true;
                };
                Grid.SetRow(cb, row); Grid.SetColumn(cb, i + 1); g.Children.Add(cb);
            }
            var scope = new ComboBox { ItemsSource = new[] { "كل السجلات", "سجلاته فقط" }, SelectedIndex = ta?.Scope == RecordScope.Own ? 1 : 0, MinWidth = 110, Margin = new Thickness(6, 2, 0, 2) };
            var tid2 = t.Id;
            scope.SelectionChanged += (_, _) => { Access(p, tid2).Scope = scope.SelectedIndex == 1 ? RecordScope.Own : RecordScope.All; Dirty(); };
            Grid.SetRow(scope, row); Grid.SetColumn(scope, TableRights.Length + 1); g.Children.Add(scope);
            var tt = t;
            var fields = Ui.Btn("الحقول…", () => EditFields(p, tt), tooltip: "إخفاء الحقول أو جعلها للقراءة فقط");
            Grid.SetRow(fields, row); Grid.SetColumn(fields, TableRights.Length + 2); g.Children.Add(fields);
            row++;
        }
        _editor.Children.Add(new ScrollViewer { Content = g, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });

        _editor.Children.Add(Ui.Text("الشاشات والتقارير المسموحة", 14, true));
        var vis = new WrapPanel();
        foreach (var sc in _s.Sys.Context.Design.Screens)
        {
            var id = sc.Id;
            var cb = new CheckBox { Content = "🖥 " + sc, IsChecked = !p.Screens.TryGetValue(id, out var v) || v, Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { if (cb.IsChecked == true) p.Screens.Remove(id); else p.Screens[id] = false; Dirty(); };
            vis.Children.Add(cb);
        }
        foreach (var rp in _s.Sys.Context.Design.Reports)
        {
            var id = rp.Id;
            var cb = new CheckBox { Content = "📊 " + rp.Title, IsChecked = !p.Reports.TryGetValue(id, out var v) || v, Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { if (cb.IsChecked == true) p.Reports.Remove(id); else p.Reports[id] = false; Dirty(); };
            vis.Children.Add(cb);
        }
        _editor.Children.Add(vis);
    }

    private static TableAccess Access(PermissionSet p, string tableId) =>
        p.Tables.TryGetValue(tableId, out var a) ? a : p.Tables[tableId] = new TableAccess();

    private void EditFields(PermissionSet p, TableDef t)
    {
        var acc = Access(p, t.Id);
        var d = new FormDialog($"صلاحيات حقول «{t.DisplayName}»", 520);
        var combos = new List<(FieldDef F, ComboBox C)>();
        foreach (var f in t.OrderedFields)
        {
            var c = new ComboBox { ItemsSource = new[] { "تعديل", "قراءة فقط", "مخفي" }, SelectedIndex = acc.Fields.TryGetValue(f.Id, out var fa) ? (int)fa : 0 };
            d.Add(f.DisplayName, c);
            combos.Add((f, c));
        }
        if (d.ShowDialog() != true) return;
        foreach (var (f, c) in combos)
            if (c.SelectedIndex <= 0) acc.Fields.Remove(f.Id); else acc.Fields[f.Id] = (FieldAccess)c.SelectedIndex;
        Dirty(); Build(); _dirty = true;
    }

    /// <summary>Who currently holds the role in this system (platform assignments and legacy local accounts).</summary>
    private string UsersOf(RoleDef r)
    {
        try
        {
            var names = new List<string>();
            if (AppHost.Session is { } me)
                names.AddRange(AppHost.Platform.Security.AssignmentsForSystem(me, _s.SystemId).Where(x => x.Assignment.RoleIds.Contains(r.Id)).Select(x => x.Account.UserName));
            names.AddRange(_s.Sys.Users.Users().Where(u => !Engines.Security.UserService.IsPlatformProfile(u) && u.RoleIds.Contains(r.Id)).Select(u => u.UserName + " (محلي)"));
            return names.Count == 0 ? "لا يحمل هذا الدور أي مستخدم." : $"يحمله ({names.Count}): " + string.Join("، ", names.Distinct());
        }
        catch (HudHudException ex) when (ex.Category is ErrorCategory.Permission or ErrorCategory.Security) { return ""; }
    }
}
