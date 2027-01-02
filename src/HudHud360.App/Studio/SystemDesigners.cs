using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;
using SB = HudHud360.Engines.Design.SmartBuilder;

namespace HudHud360.App.Studio;

// ============================================================================ Security
/// <summary>Users, roles and permissions (system, table, record scope, field, screen and report level), login log and audit log.
/// Users/roles live in the system database: changes here are saved immediately (not part of design undo/redo)
/// and are enforced by the service layer, not only hidden in the UI.</summary>
public sealed class SecurityDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly TabControl _tabs = new();
    private readonly ListBox _users = new();
    private readonly ListBox _roles = new();
    private readonly StackPanel _roleEditor = new();
    private readonly ContentControl _loginLog = new(), _audit = new();
    private RoleDef? _editing; private bool _roleDirty;
    public string Title => "المستخدمون والصلاحيات"; public string Icon => "users";
    public FrameworkElement View { get; }

    public SecurityDesigner(StudioWindow w)
    {
        _w = w;
        var note = Ui.Text("ⓘ تُحفظ تغييرات المستخدمين والأدوار فوراً في قاعدة بيانات النظام وتُسجل في سجل التدقيق. الصلاحيات تُفرض في طبقة الخدمات. تنبيه أمني: مسؤول الجهاز (Windows) يستطيع تجاوز صلاحيات التطبيق بالوصول المباشر للملفات.", 11.5, muted: true, wrap: true);
        note.Margin = new Thickness(0, 0, 0, 6);

        // users tab
        var ut = Ui.Row(Ui.Btn("＋ مستخدم", () => EditUser(null), "Hh.PrimaryButton"), Ui.Btn("✎ تعديل", () => { if (SelUser() is { } u) EditUser(u); }),
            Ui.Btn("الصلاحيات الفعلية",PreviewRights,tooltip:"حساب صلاحيات الأدوار النشطة دون تسجيل دخول أو تغيير بيانات"),
            Ui.Btn("⏻ تفعيل/تعطيل", ToggleUser), Ui.Btn("🔑 إعادة تعيين كلمة المرور", ResetPassword), Ui.Btn("🗑 حذف", DeleteUser));
        _users.MouseDoubleClick += (_, _) => { if (SelUser() is { } u) Ui.Run(() => EditUser(u)); };
        var udp = new DockPanel(); DockPanel.SetDock(ut, Dock.Top); udp.Children.Add(ut); udp.Children.Add(_users);
        _tabs.Items.Add(new TabItem { Header = "👤 المستخدمون", Content = udp });

        // roles tab
        var (rp, rl) = Kit.ListWithTools("الأدوار", ("＋", NewRole, "دور جديد"), ("⧉", CopyRole, "نسخ الدور"), ("🗑", DeleteRole, "حذف الدور"));
        _roles.ItemsSource = null;
        rl.SelectionChanged += (_, _) =>
        {
            if (rl.SelectedItem is not ListBoxItem { Tag: string id } || id == _editing?.Id) return;
            if (_roleDirty && !Ui.Confirm("توجد تعديلات غير محفوظة على الدور الحالي. تجاهلها؟")) { Kit.Select(rl, o => (string?)o == _editing?.Id); return; }
            LoadRole(id);
        };
        _rolesList = rl;
        _tabs.Items.Add(new TabItem { Header = "🛡 الأدوار والصلاحيات", Content = Kit.ThreePane("security.roles", "الأدوار", null, Kit.Panel(rp), Kit.Panel(Kit.Scroll(_roleEditor)), null, 220) });
        _tabs.Items.Add(new TabItem { Header = "🕑 سجل الدخول", Content = _loginLog });
        _tabs.Items.Add(new TabItem { Header = "📜 سجل التدقيق", Content = _audit });
        _tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == _tabs) Ui.Run(LoadLazyTab); };
        var dp = new DockPanel(); DockPanel.SetDock(note, Dock.Top); dp.Children.Add(note); dp.Children.Add(_tabs);
        View = Kit.Panel(dp);
    }

    private ListBox _rolesList;
    private Engines.Security.UserService U => _w.S.Sys.Users;

    public void Reload()
    {
        var roles = U.Roles();
        _users.Items.Clear();
        foreach (var u in U.Users().OrderBy(x => x.UserName))
        {
            var rn = string.Join("، ", u.RoleIds.Select(id => roles.FirstOrDefault(r => r.Id == id)?.Name ?? "?"));
            var state = !u.IsActive ? "⛔ معطّل" : u.LockedUntil > DateTime.UtcNow ? "🔒 مقفل مؤقتاً" : "✅ نشط";
            _users.Items.Add(Kit.Item($"{u.DisplayName}  ({u.UserName})  •  {rn}  •  {state}  •  آخر دخول: {(u.LastLoginAt is { } l ? l.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "—")}", u.Id));
        }
        _rolesList.Items.Clear();
        foreach (var r in roles) _rolesList.Items.Add(Kit.Item((r.Permissions.IsAdministrator ? "👑 " : "🛡 ") + r.Name + (r.BuiltIn ? " (مدمج)" : ""), r.Id, r.Description));
        if (_editing is not null && roles.All(r => r.Id != _editing.Id)) { _editing = null; _roleDirty = false; }
        if (_editing is null && roles.Count > 0) LoadRole(roles[0].Id);
        else if (_editing is not null && !_roleDirty) LoadRole(_editing.Id);
        Kit.Select(_rolesList, o => (string?)o == _editing?.Id);
        LoadLazyTab();
    }

    private void LoadLazyTab()
    {
        if (_tabs.SelectedIndex == 2)
        {
            var list = new ListBox();
            foreach (var (at, user, ok, reason) in U.LoginLog(_w.S.User, 500)) list.Items.Add($"{(ok ? "✅" : "❌")} {at}  •  {user ?? "?"}{(reason is null ? "" : "  •  " + reason)}");
            _loginLog.Content = list;
        }
        else if (_tabs.SelectedIndex == 3 && _audit.Content is null) _audit.Content = new Runtime.AuditView(_w.S);
    }

    private void PreviewRights()
    {
        _w.S.User.Demand(SystemPermission.ManageUsers);
        if(SelUser() is not {} u) { Ui.Info("حدد مستخدماً أولاً.");return; }
        var roles=U.Roles().Where(r=>!r.Disabled && u.RoleIds.Contains(r.Id)).ToList();
        var actor=new HudHud360.Security.UserSession(u,roles);
        var lines=new List<string>{"محاكاة أدوار النظام المحفوظة فقط، دون امتيازات حساب المنصة أو قراءة سجلات المستخدم.","الأدوار: "+string.Join("، ",actor.RoleNames)};
        if(!u.IsActive || u.LockedUntil>DateTime.UtcNow) lines.Add("تنبيه: الحساب معطّل أو مقفل حالياً.");
        lines.Add(actor.Has(SystemPermission.Run)?"تشغيل: مسموح":"تشغيل: ممنوع");
        var design=_w.S.Sys.Context.Design;
        foreach(var t in design.Tables)
        {
            var grants=new List<string>();
            foreach(var (p,name) in new[]{(TablePermission.View,"عرض"),(TablePermission.Add,"إضافة"),(TablePermission.Edit,"تعديل"),(TablePermission.Delete,"حذف"),(TablePermission.Print,"طباعة"),(TablePermission.Export,"تصدير"),(TablePermission.Import,"استيراد")})
                if(actor.Can(t.Id,p)) grants.Add(name);
            lines.Add($"{t}: "+(grants.Count==0?"لا منح أساسية":string.Join("، ",grants)));
            if(!actor.Can(t.Id,TablePermission.View)) continue;
            var hidden=t.Fields.Count(f=>actor.FieldAccessFor(t.Id,f.Id)==FieldAccess.Hidden);
            var scope=actor.IsAdmin?RecordScope.All:actor.Effective.Tables[t.Id].Scope;
            lines.Add($"    النطاق: {scope switch {RecordScope.All=>"الكل", RecordScope.Own=>"سجلاته فقط",_=>"حسب سمة المستخدم"}} · الحقول المخفية: {hidden}");
        }
        lines.Add("قيود الشاشات والتقارير (تُفحص صلاحيات المصدر عند التنفيذ):");
        lines.AddRange(design.Screens.Select(x=>$"{x}: {(actor.CanSeeScreen(x.Id)?"ظاهر":"مخفي")}"));
        lines.AddRange(design.Reports.Select(x=>$"{x}: {(actor.CanRunReport(x.Id)?"مسموح":"ممنوع")}"));
        new HhWindow("محاكاة — "+u.DisplayName,680,550,true){Owner=_w,Content=new TextBox{Text=string.Join("\n",lines),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(12)}}.ShowDialog();
    }
    private UserAccount? SelUser() => _users.SelectedItem is ListBoxItem { Tag: string id } ? U.FindUser(id) : null;

    private void EditUser(UserAccount? existing)
    {
        var u = existing is null ? new UserAccount() : Json.DeepClone(existing);
        var d = new FormDialog(existing is null ? "مستخدم جديد" : "تعديل مستخدم", 520);
        var name = d.Add("اسم الدخول", new TextBox { Text = u.UserName, FlowDirection = FlowDirection.LeftToRight });
        var disp = d.Add("الاسم الظاهر", new TextBox { Text = u.DisplayName });
        var mail = d.Add("البريد (اختياري)", new TextBox { Text = u.Email ?? "", FlowDirection = FlowDirection.LeftToRight });
        PasswordBox? pw = null, pw2 = null;
        if (existing is null) { pw = d.Add("كلمة المرور", new PasswordBox()); pw2 = d.Add("تأكيد كلمة المرور", new PasswordBox()); }
        var active = d.Add("", new CheckBox { Content = "نشط", IsChecked = u.IsActive });
        var must = d.Add("", new CheckBox { Content = "يجب تغيير كلمة المرور عند الدخول التالي", IsChecked = u.MustChangePassword || existing is null });
        var roles = new StackPanel();
        foreach (var r in U.Roles()) roles.Children.Add(new CheckBox { Content = r.Name, Tag = r.Id, IsChecked = u.RoleIds.Contains(r.Id), Margin = new Thickness(0, 2, 0, 2) });
        d.Add("الأدوار", roles);
        var attrs = d.Add("سمات المستخدم (سطر لكل سمة: الاسم=القيمة)", new TextBox { Text = string.Join("\n", u.Attributes.Select(kv => $"{kv.Key}={kv.Value}")), AcceptsReturn = true, MinHeight = 70, MaxHeight = 220, ToolTip = "تُستخدم لتقييد السجلات حسب سمة، مثل: الفرع=صنعاء" });
        var min = _w.Design.Settings.MinPasswordLength;
        var strength = _w.Design.Settings.PasswordStrength ?? new Domain.Security.PasswordStrength();
        d.Validate = () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) return "اسم الدخول مطلوب.";
            if (pw is not null) { var violation = global::HudHud360.Security.PasswordHasher.CheckPolicy(pw.Password, min, strength, name.Text.Trim()).FirstOrDefault(); if (violation is not null) return violation; }
            if (pw is not null && pw.Password != pw2!.Password) return "كلمتا المرور غير متطابقتين.";
            if (!roles.Children.OfType<CheckBox>().Any(c => c.IsChecked == true)) return "اختر دوراً واحداً على الأقل.";
            foreach (var line in attrs.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (!line.Contains('=')) return $"صيغة السمة غير صحيحة: {line}";
            return null;
        };
        if (d.ShowDialog() != true) return;
        u.UserName = name.Text.Trim(); u.DisplayName = string.IsNullOrWhiteSpace(disp.Text) ? u.UserName : disp.Text.Trim();
        u.Email = string.IsNullOrWhiteSpace(mail.Text) ? null : mail.Text.Trim();
        u.IsActive = active.IsChecked == true; u.MustChangePassword = must.IsChecked == true;
        u.RoleIds = roles.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        u.Attributes = attrs.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('=', 2)).Where(p => p[0].Trim().Length > 0).GroupBy(p => p[0].Trim()).ToDictionary(g => g.Key, g => g.Last()[1].Trim());
        U.SaveUser(_w.S.User, u, pw?.Password);
        Reload();
    }

    private void ToggleUser()
    {
        if (SelUser() is not { } u) return;
        if (u.Id == _w.S.User.User.Id && u.IsActive) { Ui.Info("لا يمكنك تعطيل حسابك الحالي."); return; }
        U.SetActive(_w.S.User, u.Id, !u.IsActive); Reload();
    }

    private void ResetPassword()
    {
        if (SelUser() is not { } u) return;
        var p = Ui.PromptPassword("إعادة تعيين كلمة المرور", $"كلمة المرور الجديدة لـ {u.UserName}:", confirm: true, minLength: _w.Design.Settings.MinPasswordLength);
        if (p is null) return;
        U.ResetPassword(_w.S.User, u.Id, p, mustChange: true);
        Ui.Info("تم تعيين كلمة المرور. سيُطلب من المستخدم تغييرها عند الدخول.");
    }

    private void DeleteUser()
    {
        if (SelUser() is not { } u) return;
        if (u.Id == _w.S.User.User.Id) { Ui.Info("لا يمكنك حذف حسابك الحالي."); return; }
        if (!Ui.Confirm($"حذف المستخدم «{u.UserName}» نهائياً؟ سجلاته في التدقيق تبقى محفوظة. (يمكن تعطيله بدلاً من الحذف)", danger: true, yes: "حذف")) return;
        U.DeleteUser(_w.S.User, u.Id); Reload();
    }

    // ---------------------------------------------------------------- roles
    private void NewRole()
    {
        var n = Kit.Ask("دور جديد", "اسم الدور:");
        if (string.IsNullOrWhiteSpace(n)) return;
        var r = new RoleDef { Name = n.Trim() };
        U.SaveRole(_w.S.User, r);
        _editing = null; _roleDirty = false; LoadRole(r.Id); Reload();
    }

    private void CopyRole()
    {
        if (_editing is null) return;
        var c = U.CopyRole(_w.S.User, _editing.Id);
        _roleDirty = false; LoadRole(c.Id); Reload();
    }

    private void DeleteRole()
    {
        if (_editing is not { } r) return;
        var users = U.Users().Count(u => u.RoleIds.Contains(r.Id));
        if (!Ui.Confirm($"حذف الدور «{r.Name}»؟" + (users > 0 ? $"\nمسند إلى {users} مستخدم وسيُزال منهم." : ""), danger: true, yes: "حذف")) return;
        U.DeleteRole(_w.S.User, r.Id);
        _editing = null; _roleDirty = false; Reload();
    }

    private static readonly (TablePermission P, string Name)[] TablePerms =
    [
        (TablePermission.View, "عرض"), (TablePermission.Search, "بحث"), (TablePermission.Filter, "تصفية"), (TablePermission.Add, "إضافة"),
        (TablePermission.Edit, "تعديل"), (TablePermission.Delete, "حذف"), (TablePermission.Approve, "اعتماد"), (TablePermission.Reject, "رفض"),
        (TablePermission.Print, "طباعة"), (TablePermission.Export, "تصدير"), (TablePermission.Import, "استيراد"), (TablePermission.Archive, "أرشفة"),
        (TablePermission.Restore, "استرجاع"), (TablePermission.Attach, "مرفقات")
    ];

    private static readonly (SystemPermission P, string Name)[] SystemPerms =
    [
        // Design (Studio) and Restore are reserved to platform administrators (1.3): no role can grant them, so they are not offered here
        (SystemPermission.Run, "تشغيل النظام"), (SystemPermission.ManageUsers, "إدارة مستخدمي النظام وأدواره (مدير تشغيلي)"),
        (SystemPermission.Backup, "النسخ الاحتياطي"), (SystemPermission.ViewAudit, "عرض سجل التدقيق"),
        (SystemPermission.ExportAudit, "تصدير سجل التدقيق"), (SystemPermission.ManageTasks, "إدارة المهام"),
        (SystemPermission.DesignReports, "تصميم تقارير شخصية"), (SystemPermission.ManageReports, "إدارة تصاميم التقارير على مستوى النظام")
    ];

    private void LoadRole(string id)
    {
        _editing = U.FindRole(id) is { } r ? Json.DeepClone(r) : null;
        _roleDirty = false;
        BuildRoleEditor();
    }

    private void Dirty() { _roleDirty = true; _saveRoleBtn!.Content = "💾 حفظ الدور •"; }
    private Button? _saveRoleBtn;

    private void BuildRoleEditor()
    {
        _roleEditor.Children.Clear();
        if (_editing is not { } r) return;
        var p = r.Permissions;
        _saveRoleBtn = Ui.Btn("💾 حفظ الدور", () => { U.SaveRole(_w.S.User, r); _roleDirty = false; Reload(); Ui.Info("تم حفظ الدور. تسري الصلاحيات عند الدخول التالي للمستخدمين."); }, "Hh.PrimaryButton");
        _roleEditor.Children.Add(Ui.Row(Ui.Text("🛡 " + r.Name, 16, bold: true), _saveRoleBtn, Ui.Btn("↺ تجاهل التعديلات", () => LoadRole(r.Id))));
        var name = new TextBox { Text = r.Name, IsEnabled = !r.BuiltIn }; name.TextChanged += (_, _) => { r.Name = name.Text.Trim(); Dirty(); };
        var desc = new TextBox { Text = r.Description ?? "" }; desc.TextChanged += (_, _) => { r.Description = desc.Text; Dirty(); };
        _roleEditor.Children.Add(Kit.Row("الاسم", name)); _roleEditor.Children.Add(Kit.Row("الوصف", desc));
        var admin = new CheckBox { Content = "👑 مسؤول (كل الصلاحيات)", IsChecked = p.IsAdministrator, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6) };
        admin.Click += (_, _) => { p.IsAdministrator = admin.IsChecked == true; Dirty(); BuildRoleEditor(); Dirty(); };
        _roleEditor.Children.Add(admin);
        if (p.IsAdministrator) { _roleEditor.Children.Add(Ui.Text("المسؤول يملك كل الصلاحيات على كل الجداول والشاشات والتقارير.", 12.5, muted: true)); return; }

        _roleEditor.Children.Add(Ui.Text("صلاحيات النظام", 14, bold: true));
        var sys = new WrapPanel();
        foreach (var (sp, sn) in SystemPerms)
        {
            var cb = new CheckBox { Content = sn, IsChecked = p.System.HasFlag(sp), Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { p.System = cb.IsChecked == true ? p.System | sp : p.System & ~sp; Dirty(); };
            sys.Children.Add(cb);
        }
        _roleEditor.Children.Add(sys);
        _roleEditor.Children.Add(Ui.Text("التصميم والاستعادة وبناء الأنظمة حكر على مدير المنصة ولا يمنحها أي دور. لا يمكن لأي دور أن يتجاوز صلاحيات من يعدّله.", 11, muted: true, wrap: true));

        _roleEditor.Children.Add(Ui.Text("صلاحيات الجداول", 14, bold: true));
        _roleEditor.Children.Add(Ui.Text("الجداول المحفوظة فقط تظهر هنا (احفظ التصميم بعد إضافة جدول).", 11, muted: true));
        var g = new Grid { FlowDirection = FlowDirection.RightToLeft };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        foreach (var _ in TablePerms) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        for (var i = 0; i < TablePerms.Length; i++) { var h = Ui.Text(TablePerms[i].Name, 11, bold: true); h.Margin = new Thickness(4, 0, 4, 4); Grid.SetColumn(h, i + 1); g.Children.Add(h); }
        var row = 1;
        foreach (var t in _w.S.Sys.Context.Design.Tables.Where(x => !x.IsJunction))
        {
            g.RowDefinitions.Add(new RowDefinition());
            var ta = p.Tables.TryGetValue(t.Id, out var x) ? x : null;
            var lbl = Ui.Text(t.DisplayName, 12.5); Grid.SetRow(lbl, row); g.Children.Add(lbl);
            for (var i = 0; i < TablePerms.Length; i++)
            {
                var perm = TablePerms[i].P; var tid = t.Id;
                var cb = new CheckBox { IsChecked = ta is not null && ta.Permissions.HasFlag(perm), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 3, 4, 3) };
                cb.Click += (_, _) =>
                {
                    var acc = p.Tables.TryGetValue(tid, out var a) ? a : p.Tables[tid] = new TableAccess();
                    // granting any right implies View; granting View offers search/filter too (each can still be removed separately)
                    acc.Permissions = cb.IsChecked == true
                        ? acc.Permissions | perm | TablePermission.View | (perm == TablePermission.View ? TablePermission.Search | TablePermission.Filter : 0)
                        : acc.Permissions & ~perm;
                    if (perm == TablePermission.View && cb.IsChecked != true) acc.Permissions = TablePermission.None;
                    Dirty(); BuildRoleEditor(); Dirty();
                };
                Grid.SetRow(cb, row); Grid.SetColumn(cb, i + 1); g.Children.Add(cb);
            }
            var tt = t;
            var more = Ui.Btn("⋯", () => EditTableAccess(r, tt), tooltip: "نطاق السجلات وصلاحيات الحقول");
            more.Padding = new Thickness(6, 0, 6, 0);
            Grid.SetRow(more, row); Grid.SetColumn(more, TablePerms.Length + 1); g.Children.Add(more);
            row++;
        }
        _roleEditor.Children.Add(new ScrollViewer { Content = g, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        _roleEditor.Children.Add(Ui.Row(
            Ui.Btn("الكل: عرض فقط", () => { foreach (var t in _w.S.Sys.Context.Design.Tables) Access(p, t.Id).Permissions = TablePermission.View | TablePermission.Search | TablePermission.Filter | TablePermission.Print; Dirty(); BuildRoleEditor(); Dirty(); }),
            Ui.Btn("الكل: كامل", () => { foreach (var t in _w.S.Sys.Context.Design.Tables) Access(p, t.Id).Permissions = TablePermission.All; Dirty(); BuildRoleEditor(); Dirty(); }),
            Ui.Btn("الكل: بلا صلاحية", () => { foreach (var a in p.Tables.Values) a.Permissions = TablePermission.None; Dirty(); BuildRoleEditor(); Dirty(); })));

        _roleEditor.Children.Add(Ui.Text("الشاشات والتقارير المسموحة", 14, bold: true));
        var vis = new WrapPanel();
        foreach (var s in _w.S.Sys.Context.Design.Screens)
        {
            var id = s.Id;
            var cb = new CheckBox { Content = "🖥 " + s, IsChecked = !p.Screens.TryGetValue(id, out var v) || v, Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { if (cb.IsChecked == true) p.Screens.Remove(id); else p.Screens[id] = false; Dirty(); };
            vis.Children.Add(cb);
        }
        foreach (var rep in _w.S.Sys.Context.Design.Reports)
        {
            var id = rep.Id;
            var cb = new CheckBox { Content = "📄 " + rep, IsChecked = !p.Reports.TryGetValue(id, out var v) || v, Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { if (cb.IsChecked == true) p.Reports.Remove(id); else p.Reports[id] = false; Dirty(); };
            vis.Children.Add(cb);
        }
        _roleEditor.Children.Add(vis);

        // actions: deny-list enforced by the action/workflow/block engines (service layer), not only by hiding buttons
        _roleEditor.Children.Add(Ui.Text("الإجراءات المسموحة", 14, bold: true));
        _roleEditor.Children.Add(Ui.Text("إلغاء التحديد يمنع التنفيذ فعلياً في محرك الإجراءات حتى لو استُدعي من مكان آخر، ويُسجَّل أي رفض في سجل التدقيق.", 11, muted: true, wrap: true));
        CheckBox Deny(string key, string label)
        {
            var cb = new CheckBox { Content = label, IsChecked = !p.Actions.TryGetValue(key, out var v) || v, Margin = new Thickness(0, 2, 16, 2) };
            cb.Click += (_, _) => { if (cb.IsChecked == true) p.Actions.Remove(key); else p.Actions[key] = false; Dirty(); };
            return cb;
        }
        var types = new WrapPanel();
        foreach (var (at, an) in Domain.Logic.ActionInfo.ArabicNames.OrderBy(x => x.Value)) types.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.Type(at), an));
        _roleEditor.Children.Add(new Expander { Header = $"أنواع الإجراءات ({types.Children.Count})", Content = types });
        var d = _w.S.Sys.Context.Design;
        var buttons = new StackPanel();
        foreach (var scr in d.Screens)
            foreach (var c in scr.AllComponents().Where(c => c.Events.Count > 0))
                buttons.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.Component(scr.Id, c.Name), $"🖥 {scr} › {(string.IsNullOrWhiteSpace(c.Text) ? c.Name : c.Text)}"));
        if (buttons.Children.Count > 0) _roleEditor.Children.Add(new Expander { Header = $"الأزرار والعناصر التفاعلية ({buttons.Children.Count})", Content = buttons });
        var auto = new WrapPanel();
        foreach (var wf in d.Workflows) auto.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.Workflow(wf.Id), "⚙ تشغيل يدوي: " + wf.Name));
        foreach (var operation in d.ComplexOperations) auto.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.Operation(operation.OperationId), "عملية: " + operation.Name));
        foreach (var bg in d.BlockGraphs) auto.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.Graph(bg.Id), "🧩 مخطط: " + bg.Name));
        if (auto.Children.Count > 0) _roleEditor.Children.Add(new Expander { Header = $"سير العمل ومخططات الكتل ({auto.Children.Count})", Content = auto });
        var office = new WrapPanel();
        office.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.OfficeView, "🗂 عرض الجداول والمستندات"));
        office.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.OfficeEdit, "✎ إنشاء وتعديل وحذف الجداول والمستندات"));
        office.Children.Add(Deny(HudHud360.Security.UserSession.ActionKeys.QueryRun, "🔗 تشغيل الاستعلامات متعددة الجداول"));
        _roleEditor.Children.Add(new Expander { Header = "المستندات والاستعلامات (3)", Content = office });
    }

    private static TableAccess Access(PermissionSet p, string tableId) => p.Tables.TryGetValue(tableId, out var a) ? a : p.Tables[tableId] = new TableAccess();

    private void EditTableAccess(RoleDef r, TableDef t)
    {
        var acc = Json.DeepClone(Access(r.Permissions, t.Id));
        var d = new FormDialog($"صلاحيات «{t.DisplayName}» للدور «{r.Name}»", 560);
        var scope = d.Add("نطاق السجلات", new ComboBox
        {
            ItemsSource = new[] { (RecordScope.All, "كل السجلات"), (RecordScope.Own, "السجلات التي أنشأها فقط"), (RecordScope.FieldMatchesUserAttribute, "حقل يطابق سمة المستخدم") }.Select(x => new KeyValuePair<RecordScope, string>(x.Item1, x.Item2)).ToList(),
            DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = acc.Scope
        });
        var sf = d.Add("الحقل", new ComboBox { ItemsSource = t.OrderedFields, DisplayMemberPath = nameof(FieldDef.DisplayName), SelectedItem = t.OrderedFields.FirstOrDefault(f => f.Id == acc.ScopeFieldId) });
        var attr = d.Add("سمة المستخدم", new TextBox { Text = acc.ScopeUserAttribute ?? "", ToolTip = "مثال: الفرع — تُعرَّف قيمتها لكل مستخدم في نافذة المستخدم" });
        void Sync() { var on = scope.SelectedValue is RecordScope.FieldMatchesUserAttribute; sf.IsEnabled = attr.IsEnabled = on; }
        scope.SelectionChanged += (_, _) => Sync(); Sync();
        var fields = new StackPanel();
        var combos = new Dictionary<string, ComboBox>();
        foreach (var f in t.OrderedFields)
        {
            var cb = new ComboBox { Width = 140, ItemsSource = new[] { (FieldAccess.Edit, "تعديل"), (FieldAccess.ReadOnly, "قراءة فقط"), (FieldAccess.Hidden, "مخفي") }.Select(x => new KeyValuePair<FieldAccess, string>(x.Item1, x.Item2)).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = acc.Fields.GetValueOrDefault(f.Id, FieldAccess.Edit) };
            combos[f.Id] = cb;
            fields.Children.Add(Ui.Labeled(f.DisplayName, cb, 200));
        }
        d.Add("صلاحيات الحقول", new ScrollViewer { Content = fields, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        d.Validate = () => scope.SelectedValue is RecordScope.FieldMatchesUserAttribute && (sf.SelectedItem is null || string.IsNullOrWhiteSpace(attr.Text)) ? "اختر الحقل واكتب اسم السمة." : null;
        if (d.ShowDialog() != true) return;
        acc.Scope = (RecordScope)scope.SelectedValue!;
        acc.ScopeFieldId = acc.Scope == RecordScope.FieldMatchesUserAttribute ? ((FieldDef)sf.SelectedItem!).Id : null;
        acc.ScopeUserAttribute = acc.Scope == RecordScope.FieldMatchesUserAttribute ? attr.Text.Trim() : null;
        acc.Fields = combos.Where(kv => kv.Value.SelectedValue is FieldAccess fa && fa != FieldAccess.Edit).ToDictionary(kv => kv.Key, kv => (FieldAccess)kv.Value.SelectedValue!);
        r.Permissions.Tables[t.Id] = acc;
        Dirty();
    }
}

// ============================================================================ Versions
/// <summary>Design versions (structure only — data is never part of a version): create, compare, preview and restore.</summary>
public sealed class VersionsDesigner : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended };
    private readonly StackPanel _detail = new();
    private readonly Border _sandboxBanner;
    private Engines.Platform.SandboxRun? _sandboxRun;
    public string Title => "الإصدارات"; public string Icon => "clock";
    public FrameworkElement View { get; }

    public VersionsDesigner(StudioWindow w)
    {
        _w = w;
        var tools = new WrapPanel();
        foreach (var b in new[] {
            Ui.Btn("🧩 الكتل", () => _w.Show<BlockStudio>(), tooltip: "فتح استوديو الكتل"),
            Ui.Btn("＋ إنشاء إصدار", Create, "Hh.PrimaryButton", "حفظ لقطة من التصميم المحفوظ حالياً"),
            Ui.Btn("⇄ مقارنة بالحالي", CompareWithCurrent, tooltip: "الفروق بين الإصدار المحدد والتصميم المحفوظ"),
            Ui.Btn("⇄ مقارنة إصدارين", CompareTwo, tooltip: "حدد إصدارين (Ctrl+نقر)"),
            Ui.Btn("↺ استعادة", Restore, tooltip: "معاينة ثم استعادة التصميم (لا تُحذف أي بيانات)"),
            Ui.Btn("تجربة في بيئة معزولة", StartSandbox, tooltip: "ينشئ نسخة معزولة محلية من التصميم الحالي وقاعدة البيانات (للقراءة) للتجربة دون أي كتابة في النظام الحقيقي"),
            Ui.Btn("🗑 حذف", Delete) }) { b.Margin = new Thickness(0, 0, 4, 4); tools.Children.Add(b); }
        System.Windows.Automation.AutomationProperties.SetName(_list, "إصدارات تصميم النظام");
        _list.SelectionChanged += (_, _) => ShowDetail();
        var left = new DockPanel(); DockPanel.SetDock(tools, Dock.Top);
        left.Children.Add(tools); left.Children.Add(_list);
        _sandboxBanner = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        _sandboxBanner.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
        _sandboxBanner.SetResourceReference(Border.BorderBrushProperty, "Hh.Warning");
        var bannerRow = new DockPanel();
        var closeSandbox = Ui.Btn("إغلاق التجربة", CloseSandbox, tooltip: "حذف مجلد التجربة المعزولة والعودة للوضع الطبيعي");
        DockPanel.SetDock(closeSandbox, Dock.Left);
        bannerRow.Children.Add(closeSandbox);
        bannerRow.Children.Add(Ui.Text("بيئة تجربة معزولة — أي تعديل هنا لا يُحفظ في النظام الحقيقي.", 13, bold: true, wrap: true));
        _sandboxBanner.Child = bannerRow;
        var rightPane = new DockPanel();
        DockPanel.SetDock(_sandboxBanner, Dock.Top);
        rightPane.Children.Add(_sandboxBanner);
        rightPane.Children.Add(Kit.Panel(Kit.Scroll(_detail)));
        View = Kit.ThreePane("versions", null, "تفاصيل الإصدار", null, Kit.Panel(left), rightPane, 0, 420);
    }

    private Engines.Versioning.VersionService V => _w.S.Sys.Versions;

    public void Reload()
    {
        _list.Items.Clear();
        foreach (var v in V.List()) _list.Items.Add(Kit.Item($"#{v.VersionNo}  {v.Name}  •  {v.KindName}  •  {v.CreatedAt}  •  {v.CreatedBy}", v.Id, v.Notes));
        ShowDetail();
    }

    private List<long> Selected() => _list.SelectedItems.OfType<ListBoxItem>().Select(i => (long)i.Tag).ToList();

    private void ShowDetail()
    {
        _detail.Children.Clear();
        var sel = Selected();
        if (sel.Count != 1) { _detail.Children.Add(Ui.Text("الإصدار لقطة من بنية النظام (الجداول والشاشات والمنطق) دون البيانات. يُنشأ إصدار تلقائياً عند كل حفظ من الاستوديو، وقبل أي استعادة.", 13, muted: true, wrap: true)); return; }
        var v = V.List().First(x => x.Id == sel[0]);
        _detail.Children.Add(Ui.Text($"#{v.VersionNo} {v.Name}", 16, bold: true));
        _detail.Children.Add(Ui.Text($"النوع: {v.KindName}\nالتاريخ: {v.CreatedAt}\nبواسطة: {v.CreatedBy}\nالبصمة: {v.Sha256[..Math.Min(16, v.Sha256.Length)]}…", 12.5, wrap: true));
        if (!string.IsNullOrWhiteSpace(v.Notes)) _detail.Children.Add(Ui.Text(v.Notes, 12.5, muted: true, wrap: true));
        var d = V.Load(v.Id);
        _detail.Children.Add(Ui.Text($"{d.Tables.Count} جدول • {d.Tables.Sum(t => t.Fields.Count)} حقل • {d.Screens.Count} شاشة • {d.Forms.Count} نموذج • {d.Reports.Count} تقرير • {d.Rules.Count} قاعدة • {d.Workflows.Count} سير عمل", 12, muted: true, wrap: true));
    }

    /// <summary>Phase 4: isolated trial run — draft design + read-only copy of the production database
    /// under %LocalAppData%\HudHud360\Sandbox; zero writes to the real system. The warning banner stays
    /// visible until the trial is closed (cleanup refuses any folder outside the sandbox root).</summary>
    private void StartSandbox()
    {
        Ui.Run(() =>
        {
            var svc = new Engines.Platform.SandboxService();
            var draftJson = Json.Serialize(_w.Design, false);
            var run = svc.Create(_w.SystemId, _w.S.Sys.Context.Info.Name, draftJson, _w.S.Sys.Context.Paths.Database, 0);
            _sandboxRun = run;
            _sandboxBanner.Visibility = Visibility.Visible;
            Ui.Info($"تم إنشاء بيئة تجربة معزولة في:\n{run.Folder}\n\nالتصميم الحالي وقاعدة بيانات للقراءة فقط جاهزان للتجربة. لا يُكتب أي شيء في النظام الحقيقي.", "تجربة في بيئة معزولة");
        }, "إنشاء بيئة تجربة معزولة");
    }

    private void CloseSandbox()
    {
        if (_sandboxRun is null) { _sandboxBanner.Visibility = Visibility.Collapsed; return; }
        Ui.Run(() =>
        {
            new Engines.Platform.SandboxService().Cleanup(_sandboxRun.Folder);
            _sandboxRun = null;
            _sandboxBanner.Visibility = Visibility.Collapsed;
            Ui.Info("تم إغلاق بيئة التجربة وحذف مجلدها المعزول.", "إغلاق التجربة");
        }, "إغلاق بيئة التجربة");
    }

    private void Create()
    {
        if (_w.IsDirty && !Ui.Confirm("الإصدار يحفظ التصميم المحفوظ فقط، والتعديلات الحالية غير المحفوظة لن تدخل فيه. متابعة؟")) return;
        var d = new FormDialog("إنشاء إصدار", 460);
        var n = d.Add("الاسم", new TextBox { Text = $"إصدار {DateTime.Now:yyyy-MM-dd HH:mm}" });
        var notes = d.Add("ملاحظات", new TextBox { AcceptsReturn = true, MinHeight = 70, MaxHeight = 220 });
        d.Validate = () => string.IsNullOrWhiteSpace(n.Text) ? "الاسم مطلوب." : null;
        if (d.ShowDialog() != true) return;
        V.Create(_w.S.User, n.Text.Trim(), string.IsNullOrWhiteSpace(notes.Text) ? null : notes.Text.Trim());
        Reload();
    }

    private static void ShowChanges(string title, List<Engines.Versioning.DesignChange> changes)
    {
        if (changes.Count == 0) { Ui.Info("لا توجد فروق.", title); return; }
        var w = new HhWindow(title, 760, 560, true);
        var list = new ListBox();
        foreach (var g in changes.GroupBy(c => c.Area))
        {
            list.Items.Add(new ListBoxItem { Content = g.Key, FontWeight = FontWeights.Bold, IsEnabled = false });
            foreach (var c in g) list.Items.Add($"   {(c.Kind switch { "added" or "إضافة" => "＋", "removed" or "حذف" => "－", _ => "✎" })} {c.Description}");
        }
        w.Content = new DockPanel { Margin = new Thickness(12), Children = { list } };
        w.ShowDialog();
    }

    private void CompareWithCurrent()
    {
        if (Selected() is not [var id]) { Ui.Info("حدد إصداراً واحداً."); return; }
        ShowChanges("الفروق: الإصدار ← الحالي المحفوظ", Engines.Versioning.VersionService.Compare(V.Load(id), _w.S.Sys.Context.CloneDesign()));
    }

    private void CompareTwo()
    {
        if (Selected() is not [var a, var b]) { Ui.Info("حدد إصدارين بالضغط على Ctrl."); return; }
        var (older, newer) = a < b ? (a, b) : (b, a);
        ShowChanges("الفروق بين الإصدارين", Engines.Versioning.VersionService.Compare(V.Load(older), V.Load(newer)));
    }

    private void Restore()
    {
        if (Selected() is not [var id]) { Ui.Info("حدد إصداراً واحداً."); return; }
        if (_w.IsDirty && !Ui.Confirm("سيتم تجاهل التعديلات غير المحفوظة في الاستوديو. متابعة؟", danger: true)) return;
        var plan = V.PreviewRestore(id);
        if (!plan.CanApply) { Ui.Error("لا يمكن استعادة هذا الإصدار:\n" + string.Join("\n", plan.Errors)); return; }
        var changes = Engines.Versioning.VersionService.Compare(_w.S.Sys.Context.CloneDesign(), V.Load(id));
        if (!Ui.Confirm($"استعادة الإصدار ستغير {changes.Count} عنصراً في التصميم.\n{plan.Summary}\n\nالبيانات لا تُحذف: الحقول/الجداول غير الموجودة في الإصدار تُحال للتقاعد وتبقى بياناتها. سيُنشأ إصدار أمان من التصميم الحالي أولاً.", "استعادة إصدار", yes: "متابعة")) return;
        if (plan.HasChanges && !_w.ConfirmPlan(plan)) return;
        if (plan.RequiresBackup) AppHost.Platform.Backup(AppHost.S, _w.SystemId, "pre-migration", note: "تلقائي قبل استعادة إصدار تصميم");
        V.Restore(_w.S.User, id, plan);
        _w.ReloadFromDisk("تمت استعادة الإصدار");
        Reload();
    }

    private void Delete()
    {
        var sel = Selected();
        if (sel.Count == 0 || !Ui.Confirm($"حذف {sel.Count} إصدار؟ لا يؤثر ذلك على البيانات أو التصميم الحالي.", danger: true, yes: "حذف")) return;
        foreach (var id in sel) V.Delete(_w.S.User, id);
        Reload();
    }
}

// ============================================================================ Settings
/// <summary>System settings that are actually enforced by the engines (attachments, backup schedule, password and lockout policy, deletion reason).</summary>
public sealed class SettingsDesigner(StudioWindow w) : IStudioSection
{
    private readonly StackPanel _body = new() { MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Right };
    public string Title => "إعدادات النظام"; public string Icon => "settings";
    public FrameworkElement View => _view ??= Kit.Panel(Kit.Scroll(_body));
    private FrameworkElement? _view;

    public void Reload()
    {
        _body.Children.Clear();
        var s = w.Design.Settings;
        var info = w.S.Sys.Context.Info;
        _body.Children.Add(Ui.Title("إعدادات النظام"));
        var idRow = new WrapPanel();
        var idBox = new TextBox { Text = info.SystemId, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"), MinWidth = 300, ToolTip = "معرّف النظام (GUID)" };
        AutomationProperties.SetName(idBox, "معرّف النظام");
        var copyId = Ui.Btn("نسخ", () => { Clipboard.SetText(info.SystemId); Toasts.Success("نُسخ المعرّف إلى الحافظة.", "نسخ"); }, tooltip: "نسخ المعرّف");
        idRow.Children.Add(Ui.Text($"النظام: {info.Name} | المعرّف: ", 12, muted: true, wrap: true));
        idRow.Children.Add(idBox);
        idRow.Children.Add(copyId);
        _body.Children.Add(idRow);
        _body.Children.Add(Ui.Text("الاسم والوصف والشعار واللون تُعدَّل من مدير الأنظمة. لغة الاستوديو ومدير الأنظمة: العربية.", 12, muted: true, wrap: true));
        _body.Children.Add(Ui.Text("تُطبَّق هذه الإعدادات بعد «حفظ وتطبيق».", 12, muted: true));

        _body.Children.Add(Ui.Text("🌐 اللغة والتنسيق (بيئة التشغيل والتقارير)", 15, bold: true));
        _body.Children.Add(Kit.Row("لغة واجهة التشغيل", Kit.Combo(w, "لغة الواجهة", Core.Localization.Loc.Languages.Select(l => (l.Code, l.Name)), () => s.Language, v =>
            { s.Language = v; s.RightToLeft = v != Core.Localization.Loc.English; }, Reload),
            "تُترجم نصوص بيئة التشغيل الثابتة (الأزرار والقوائم والرسائل). أسماء الجداول والحقول والشاشات تظهر كما كتبتها في التصميم. الاستوديو ومدير الأنظمة بالعربية."));
        _body.Children.Add(Kit.Check(w, "اتجاه الواجهة من اليمين لليسار", () => s.RightToLeft, v => s.RightToLeft = v));
        _body.Children.Add(Kit.Row("صيغة التاريخ", Kit.Combo(w, "صيغة التاريخ", Core.Validation.DisplayOptions.DateFormats.Select(f => (f.Value, f.Label)), () => s.DateFormat, v => s.DateFormat = v),
            "الافتراضي لحقول التاريخ في الجداول والتقارير؛ صيغة الحقل الخاصة (إن حُددت) لها الأولوية."));
        _body.Children.Add(Kit.Row("تنسيق الأرقام", Kit.Combo(w, "تنسيق الأرقام", Core.Validation.DisplayOptions.NumberCultures.Select(c => (c.Value, c.Label)), () => s.NumberCulture, v => s.NumberCulture = v),
            "فواصل الآلاف والكسور للمبالغ والأرقام العشرية في العرض والتقارير. القيم المخزنة لا تتغير."));

        _body.Children.Add(Ui.Text("📎 المرفقات", 15, bold: true));
        _body.Children.Add(Kit.Row("الامتدادات المسموحة", Kit.Text(w, "الامتدادات المسموحة", () => string.Join(" ", s.AllowedExtensions), v =>
            s.AllowedExtensions = (v ?? "").Split([',', '،', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => (x.StartsWith('.') ? x : "." + x).ToLowerInvariant()).Distinct().ToList(), ltr: true),
            "مثال: .pdf .png .docx .zip .mp3 .mp4 — مفصولة بمسافات أو فواصل. يمكن تخصيصها لكل حقل من مصمم البيانات. الملفات التنفيذية (exe, bat...) مرفوضة دائماً."));
        _body.Children.Add(Kit.Row("الحجم الأقصى للملف (MB)", Kit.Number(w, "الحجم الأقصى", () => s.MaxAttachmentMb, v => s.MaxAttachmentMb = Math.Clamp(v ?? 100, 1, 4096))));

        _body.Children.Add(Ui.Text("💾 النسخ الاحتياطي التلقائي", 15, bold: true));
        _body.Children.Add(Kit.Row("كل (ساعات)", Kit.Number(w, "فترة النسخ التلقائي", () => s.AutoBackupHours, v => s.AutoBackupHours = (int)Math.Clamp(v ?? 0, 0, 24 * 30)),
            "0 = معطّل. يعمل أثناء تشغيل البرنامج، أو عبر الخدمة المحلية الاختيارية إن ثُبتت ووافقت عليها في مدير الأنظمة ← الإعدادات."));
        _body.Children.Add(Kit.Row("عدد النسخ المحتفظ بها", Kit.Number(w, "عدد النسخ", () => s.BackupRetention, v => s.BackupRetention = (int)Math.Clamp(v ?? 10, 1, 1000)), "تُحذف أقدم النسخ التلقائية فقط عند تجاوز العدد."));
        var folder = Kit.Text(w, "مجلد النسخ", () => s.BackupFolder, v => s.BackupFolder = string.IsNullOrWhiteSpace(v) ? null : v.Trim(), ltr: true);
        var browse = Ui.Btn("📁", () => { if (Ui.PickFolder("مجلد النسخ الاحتياطي") is { } f) { w.Change("مجلد النسخ", () => s.BackupFolder = f); Reload(); } });
        var fr = new DockPanel(); DockPanel.SetDock(browse, Dock.Left); fr.Children.Add(browse); fr.Children.Add(folder);
        _body.Children.Add(Kit.Row("مجلد إضافي للنسخ (اختياري)", fr, "فارغ = مجلد Backups داخل النظام. يُفضل قرص آخر أو ذاكرة خارجية."));

        _body.Children.Add(Ui.Text("🔐 كلمات المرور والدخول", 15, bold: true));
        s.PasswordStrength ??= new Domain.Security.PasswordStrength();
        _body.Children.Add(Kit.Row("الحد الأدنى لطول كلمة المرور", Kit.Number(w, "طول كلمة المرور", () => s.MinPasswordLength, v => s.MinPasswordLength = (int)Math.Clamp(v ?? 8, 6, 128))));
        _body.Children.Add(Kit.Check(w, "اشتراط حرف كبير (A–Z) في كلمة المرور", () => s.PasswordStrength.RequireUppercase, v => s.PasswordStrength.RequireUppercase = v));
        _body.Children.Add(Kit.Check(w, "اشتراط حرف صغير (a–z) في كلمة المرور", () => s.PasswordStrength.RequireLowercase, v => s.PasswordStrength.RequireLowercase = v));
        _body.Children.Add(Kit.Check(w, "اشتراط رقم في كلمة المرور", () => s.PasswordStrength.RequireDigit, v => s.PasswordStrength.RequireDigit = v));
        _body.Children.Add(Kit.Check(w, "اشتراط رمز (!@#$…) في كلمة المرور", () => s.PasswordStrength.RequireSymbol, v => s.PasswordStrength.RequireSymbol = v));
        _body.Children.Add(Kit.Row("منع إعادة آخر كلمات مرور (العدد المحفوظ)", Kit.Number(w, "عدد كلمات المرور المحفوظة", () => s.PasswordStrength.HistoryCount, v => s.PasswordStrength.HistoryCount = (int)Math.Clamp(v ?? 5, 0, 24)), "0 = تعطيل سجل منع الإعادة."));
        _body.Children.Add(Kit.Row("قفل الحساب بعد محاولات فاشلة", Kit.Number(w, "عدد المحاولات", () => s.LockoutThreshold, v => s.LockoutThreshold = (int)Math.Clamp(v ?? 5, 0, 100)), "0 = بدون قفل."));
        _body.Children.Add(Kit.Row("مدة القفل (دقائق)", Kit.Number(w, "مدة القفل", () => s.LockoutMinutes, v => s.LockoutMinutes = (int)Math.Clamp(v ?? 15, 1, 24 * 60))));
        _body.Children.Add(Kit.Row("الخروج التلقائي بعد عدم النشاط (دقائق، 0 = معطّل)", Kit.Number(w, "الخروج التلقائي", () => s.IdleLogoutMinutes, v => s.IdleLogoutMinutes = (int)Math.Clamp(v ?? 30, 0, 24 * 60))));
        _body.Children.Add(Kit.Row("قفل الشاشة التلقائي عند الخمول (دقائق، 0 = معطّل)", Kit.Number(w, "قفل الخمول", () => s.IdleLockMinutes, v => s.IdleLockMinutes = (int)Math.Clamp(v ?? 0, 0, 24 * 60)), "القيم المقترحة 5 / 15 / 30. القفل يُبقي النوافذ والمسودات مفتوحة ويطلب كلمة المرور للعودة — دون تسجيل خروج."));
        _body.Children.Add(Kit.Check(w, "وضع المطور (إظهار تصحيح الكتل والبيئة الموحدة في القائمة الجانبية)", () => s.DeveloperMode, v => s.DeveloperMode = v));

        _body.Children.Add(Ui.Text("🗂 السجلات", 15, bold: true));
        _body.Children.Add(Kit.Check(w, "طلب سبب عند حذف أي سجل (يُحفظ في سجل التدقيق)", () => s.RequireDeleteReason, v => s.RequireDeleteReason = v));

        _body.Children.Add(Ui.Text("🛡 حدود الأمان (للشفافية)", 15, bold: true));
        _body.Children.Add(Ui.Text("• الأسرار وكلمات مرور المستخدمين تُخزن مُجزأة/مشفرة (DPAPI) لكن مسؤول الجهاز يستطيع الوصول لملفات قاعدة البيانات مباشرة.\n• سجل التدقيق يمنع التعديل من التطبيق ويكشف العبث عبر سلسلة بصمات، لكنه ليس غير قابل للتغيير بشكل مطلق.\n• الإضافات (DLL) تعمل بصلاحيات البرنامج نفسها؛ ثبّت فقط ما تثق به.", 12, muted: true, wrap: true));
        _body.Children.Add(Ui.Btn("🔎 التحقق من سلامة سجل التدقيق", () =>
        {
            var r = w.S.Sys.Audit.VerifyChain();
            Ui.Info(r.Intact ? $"سلسلة سجل التدقيق سليمة ({r.Count} قيد)." : $"⚠ تم اكتشاف عبث أو خلل في سجل التدقيق عند القيد {r.BrokenAt}.", "سلامة سجل التدقيق");
        }));
    }
}

// ============================================================================ Smart builder
/// <summary>Offline smart builder UI: rule-based Arabic description → proposal → user review → apply. Never required, never online.</summary>
public sealed class SmartBuilder : IStudioSection
{
    private readonly StudioWindow _w;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14 };
    private readonly StackPanel _preview = new();
    private readonly CheckBox _scaffold = new() { Content = "إنشاء نماذج وشاشات وتقارير وقائمة تنقل للجداول الجديدة", IsChecked = true, Margin = new Thickness(0, 6, 0, 6) };
    private SmartProposal? _proposal;
    public string Title => "المساعد الذكي"; public string Icon => "wand";
    public FrameworkElement View { get; }

    public SmartBuilder(StudioWindow w)
    {
        _w = w;
        _input.Text = "";
        var left = new StackPanel();
        left.Children.Add(Ui.Title("✨ المساعد الذكي"));
        left.Children.Add(Ui.Text("صف نظامك بجمل بسيطة، وسيقترح المساعد الجداول والحقول والعلاقات. لن يُطبق شيء قبل موافقتك. المساعد يعمل بقواعد لغوية (وليس نموذج ذكاء اصطناعي)، فراجع اقتراحاته قبل اعتمادها.", 12.5, muted: true, wrap: true));
        left.Children.Add(_input);
        left.Children.Add(Ui.Row(Ui.Btn("🔍 تحليل واقتراح", Analyze, "Hh.PrimaryButton"), Ui.Btn("📋 مثال", () => _input.Text = Example), Ui.Btn("مسح", () => { _input.Clear(); _proposal = null; BuildPreview(); })));
        left.Children.Add(new Expander
        {
            Header = "الصيغ المفهومة", Margin = new Thickness(0, 8, 0, 0),
            Content = Ui.Text("• جدول العملاء: الاسم، الهاتف، البريد، تاريخ الميلاد\n• المنتجات فيها الاسم و السعر و الكمية\n• الحالة (جديد/قيد التنفيذ/مكتمل) ← قائمة اختيارات\n• الاسم* أو «الاسم مطلوب» ← حقل إلزامي\n• كل عميل له عدة طلبات ← علاقة واحد لمتعدد\n• الطلبات مرتبطة بالعملاء ← علاقة واحد لمتعدد\n• الطلاب و المواد متعدد لمتعدد\nيُستنتج نوع الحقل من كلمات مثل: تاريخ، سعر، كمية، هاتف، بريد، صورة، ملف، ملاحظات، نسبة، نشط...", 12, wrap: true)
        });
        View = Kit.ThreePane("smartbuilder", null, "المعاينة", null, Kit.Panel(Kit.Scroll(left)), Kit.Panel(Kit.Scroll(_preview)), 0, 460);
    }

    private const string Example = """
        جدول العملاء: الاسم*، رقم الهاتف، البريد الإلكتروني، العنوان، الرصيد
        المنتجات: الاسم*، السعر، الكمية، الصورة، نشط
        الطلبات: رقم الطلب، تاريخ الطلب، الحالة (جديد/قيد التجهيز/مسلّم/ملغي)، الإجمالي، ملاحظات
        كل عميل له عدة طلبات
        """;

    public void Reload() { if (_proposal is not null) Analyze(); else BuildPreview(); }

    private void Analyze()
    {
        _proposal = SB.Propose(_input.Text, _w.Design);
        BuildPreview();
    }

    private void BuildPreview()
    {
        _preview.Children.Clear();
        _preview.Children.Add(Ui.Text("المعاينة", 16, bold: true));
        if (_proposal is null) { _preview.Children.Add(Ui.Text("اكتب وصفاً ثم اضغط «تحليل واقتراح».", 13, muted: true)); return; }
        var p = _proposal;
        foreach (var t in p.Tables)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Text((t.Exists ? "▦ (موجود) " : "▦ جديد: ") + t.Name, 14, bold: true));
            foreach (var f in t.Fields.ToList())
            {
                var types = new ComboBox { Width = 130, ItemsSource = FieldTypeInfo.ArabicNames.Where(kv => kv.Key is not (FieldType.Relation or FieldType.Calculated or FieldType.Formula)).ToList(), DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = f.Type };
                var ff = f;
                types.SelectionChanged += (_, _) => { if (types.SelectedValue is FieldType ft) ff.Type = ft; };
                var req = new CheckBox { Content = "إلزامي", IsChecked = f.Required, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
                req.Click += (_, _) => ff.Required = req.IsChecked == true;
                var tt = t;
                var del = Ui.Btn("✕", () => { tt.Fields.Remove(ff); BuildPreview(); }, tooltip: "استبعاد الحقل");
                del.Padding = new Thickness(6, 0, 6, 0);
                var label = Ui.Text($"{f.Name}" + (f.Choices.Count > 0 ? $"  [{string.Join("/", f.Choices)}]" : ""), 12.5);
                label.Width = 170; label.TextWrapping = TextWrapping.Wrap; label.ToolTip = "السبب: " + f.Reason;
                sp.Children.Add(Ui.Row(label, types, req, del));
            }
            var t2 = t;
            sp.Children.Add(Ui.Btn("استبعاد الجدول", () => { p.Tables.Remove(t2); p.Relations.RemoveAll(r => r.Parent == t2.Name || r.Child == t2.Name); BuildPreview(); }));
            _preview.Children.Add(Ui.Card(sp, new Thickness(0, 4, 0, 4)));
        }
        foreach (var r in p.Relations.ToList())
        {
            var rr = r;
            _preview.Children.Add(Ui.Row(Ui.Text($"🔗 {r.Parent} ← {r.Child} ({(r.Type == RelationType.ManyToMany ? "متعدد لمتعدد" : "واحد لمتعدد")})", 13), Ui.Btn("✕", () => { p.Relations.Remove(rr); BuildPreview(); })));
        }
        if (p.Notes.Count > 0)
        {
            var n = Ui.Text("ملاحظات:\n• " + string.Join("\n• ", p.Notes), 12, wrap: true);
            n.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
            _preview.Children.Add(n);
        }
        if (p.IsEmpty) return;
        _preview.Children.Add(_scaffold);
        _preview.Children.Add(Ui.Btn("✔ موافقة وتطبيق على التصميم", Apply, "Hh.PrimaryButton"));
    }

    private void Apply()
    {
        if (_proposal is not { IsEmpty: false } p) return;
        List<string> done = [];
        _w.Change("المساعد الذكي", () => done = SB.Apply(p, _w.Design, _scaffold.IsChecked == true));
        _proposal = null; BuildPreview();
        Ui.Info("تمت إضافة:\n• " + string.Join("\n• ", done.Take(40)) + (done.Count > 40 ? $"\n… و{done.Count - 40} أخرى" : "") + "\n\nراجع النتيجة في مصمم البيانات ثم اضغط «حفظ وتطبيق» لإنشائها في قاعدة البيانات، أو «تراجع» للإلغاء.", "المساعد الذكي");
    }
}
