using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using Syncfusion.UI.Xaml.Grid;
using HudHud360.Domain.Security;
using HudHud360.Engines.Tasks;

namespace HudHud360.App.Runtime;

/// <summary>Task & approvals center: my tasks, pending, overdue, created by me, all.</summary>
public sealed class TasksView : DockPanel
{
    private readonly SystemSession _s;
    private readonly SfDataGrid _grid = SfGrids.CreateReadOnly();
    private readonly ComboBox _filter = new() { Width = 180 };
    private readonly TextBox _search = new() { Width = 200, ToolTip = "بحث في المهام" };

    public TasksView(SystemSession s)
    {
        _s = s;
        AddColumns(_grid);
        SfGridAttach.Attach(_grid, s, "tasks.columns");
        foreach (var (k, n) in new[] { (TaskListFilter.Mine, "مهامي المفتوحة"), (TaskListFilter.Pending, "المعلقة"), (TaskListFilter.Overdue, "المتأخرة"), (TaskListFilter.CreatedByMe, "أنشأتها أنا"), (TaskListFilter.All, "الكل") })
            _filter.Items.Add(new ComboBoxItem { Content = n, Tag = k });
        _filter.SelectedIndex = 0;
        _filter.SelectionChanged += (_, _) => Reload(); Ui.Debounce(_search, Reload);
        var newBtn = Ui.Btn("＋ مهمة جديدة", () => { if (TaskDialog.Create(_s, null, null)) Reload(); }, "Hh.PrimaryButton");
        newBtn.IsEnabled = s.User.Has(SystemPermission.ManageTasks);
        var bar = Ui.Row(newBtn, Ui.Btn("فتح", Open), Ui.Btn("⟳", Reload, tooltip: "تحديث"), _filter, _search);
        bar.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar); Children.Add(_grid);
        _grid.MouseDoubleClick += (_, _) => Open();
        Reload();
    }

    public static void AddColumns(SfDataGrid g)
    {
        GridTextColumn C(string h, string path, double w) => new() { HeaderText = h, MappingName = path, Width = w > 0 ? w : 280, MinimumWidth = 60, AllowEditing = false };
        g.Columns.Add(C("#", nameof(TaskItem.Id), 50));
        g.Columns.Add(C("العنوان", nameof(TaskItem.Title), 0));
        g.Columns.Add(C("النوع", nameof(TaskItem.Kind), 70));
        g.Columns.Add(C("الحالة", nameof(TaskItem.Status), 110));
        g.Columns.Add(C("الأولوية", nameof(TaskItem.Priority), 80));
        g.Columns.Add(C("الاستحقاق", nameof(TaskItem.DueAt), 140));
        g.Columns.Add(C("أنشأها", nameof(TaskItem.CreatedBy), 100));
        g.Columns.Add(new GridCheckBoxColumn { HeaderText = "متأخرة", MappingName = nameof(TaskItem.IsOverdue), Width = 60, AllowEditing = false });
        g.Columns.Add(C("النتيجة", nameof(TaskItem.Outcome), 90));
    }

    public void Reload() => Ui.Run(() =>
        _grid.ItemsSource = _s.Sys.Tasks.List(_s.User, (TaskListFilter)((ComboBoxItem)_filter.SelectedItem).Tag, string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text));

    private void Open() { if (_grid.SelectedItem is TaskItem t) { TaskDialog.Show(_s, t.Id); Reload(); } }
}

public static class TaskDialog
{
    public static bool Create(SystemSession s, string? tableId, long? recordId)
    {
        s.User.Demand(SystemPermission.ManageTasks);
        var users = s.Sys.Users.Users().Where(u => u.IsActive).ToList();
        var roles = s.Sys.Users.Roles();
        var assignees = new List<KeyValuePair<string, string>> { new("", "— بدون —") };
        assignees.AddRange(users.Select(u => new KeyValuePair<string, string>("u:" + u.Id, "👤 " + u.DisplayName)));
        assignees.AddRange(roles.Select(r => new KeyValuePair<string, string>("r:" + r.Id, "👥 دور: " + r.Name)));
        var d = new FormDialog("مهمة جديدة", 560);
        var title = d.Add("العنوان", new TextBox());
        var desc = d.Add("الوصف", new TextBox { AcceptsReturn = true, Height = 70, TextWrapping = TextWrapping.Wrap });
        var who = d.Add("الإسناد إلى", new ComboBox { ItemsSource = assignees, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 });
        var pr = d.Add("الأولوية", new ComboBox { ItemsSource = s.Sys.Context.Design.Tasks.Priorities, SelectedIndex = 1 });
        var due = d.Add("تاريخ الاستحقاق", new DatePicker());
        var approval = d.Add("طلب اعتماد", new CheckBox { Content = "مهمة اعتماد متعددة المستويات" });
        var levelsBox = d.Add("مستويات الاعتماد", new TextBox { IsEnabled = false, ToolTip = "سطر لكل مستوى بالصيغة: عنوان المستوى = اسم المستخدم أو الدور", AcceptsReturn = true, Height = 70 });
        approval.Checked += (_, _) => levelsBox.IsEnabled = true; approval.Unchecked += (_, _) => levelsBox.IsEnabled = false;
        List<ApprovalLevel>? levels = null;
        d.Validate = () =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) return "العنوان مطلوب.";
            if (approval.IsChecked != true) return null;
            levels = [];
            foreach (var line in levelsBox.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                var target = parts.Length == 2 ? parts[1] : parts[0];
                var u = s.Sys.Users.FindUser(target); var r = u is null ? s.Sys.Users.FindRole(target) : null;
                if (u is null && r is null) return $"لا يوجد مستخدم أو دور باسم «{target}».";
                levels.Add(new ApprovalLevel { Title = parts.Length == 2 ? parts[0] : $"المستوى {levels.Count + 1}", UserId = u?.Id, RoleId = r?.Id });
            }
            return levels.Count == 0 ? "أضف مستوى اعتماد واحداً على الأقل." : null;
        };
        if (d.ShowDialog() != true) return false;
        var sel = who.SelectedValue as string ?? "";
        var t = new TaskItem
        {
            Title = title.Text.Trim(), Description = desc.Text, Priority = pr.SelectedItem as string,
            AssigneeUserId = sel.StartsWith("u:") ? sel[2..] : null, AssigneeRoleId = sel.StartsWith("r:") ? sel[2..] : null,
            DueAt = due.SelectedDate?.ToString("yyyy-MM-dd 23:59:59"), TableId = tableId, RecordId = recordId
        };
        var ok = false;
        Ui.Run(() => { s.Sys.Tasks.Create(s.User, t, approval.IsChecked == true ? levels : null); ok = true; }, "إنشاء مهمة");
        return ok;
    }

    public static void Show(SystemSession s, long id)
    {
        var t = s.Sys.Tasks.Get(id);
        if (t is null) { Ui.Error("المهمة غير موجودة."); return; }
        var w = new HhWindow($"مهمة #{t.Id}: {t.Title}", 720, 600, true);
        var info = new StackPanel { Margin = new Thickness(14) };
        info.Children.Add(Ui.Title(t.Title));
        string Who(string? uid, string? rid) => uid is not null ? s.Sys.Users.FindUser(uid)?.DisplayName ?? uid : rid is not null ? "دور: " + (s.Sys.Users.FindRole(rid)?.Name ?? rid) : "—";
        info.Children.Add(Ui.Text($"الحالة: {t.Status}   •   الأولوية: {t.Priority ?? "—"}   •   الاستحقاق: {t.DueAt ?? "—"}{(t.IsOverdue ? " (متأخرة)" : "")}", 13));
        info.Children.Add(Ui.Text($"المسؤول الحالي: {Who(t.AssigneeUserId, t.AssigneeRoleId)}   •   أنشأها: {t.CreatedBy} في {t.CreatedAt}", 12, muted: true));
        if (t.Levels.Count > 0) info.Children.Add(Ui.Text("مستويات الاعتماد: " + string.Join(" ← ", t.Levels.Select((l, i) => (i == t.CurrentLevel && t.CompletedAt is null ? "▶ " : i < t.CurrentLevel || t.Outcome is not null ? "✔ " : "") + l.Title)), 12));
        if (!string.IsNullOrWhiteSpace(t.Description)) info.Children.Add(Ui.Card(Ui.Text(t.Description!, 13, wrap: true)));
        if (t.TableId is not null && t.RecordId is { } rid && s.Sys.Context.Design.Table(t.TableId) is { } table)
            info.Children.Add(Ui.Btn($"↗ فتح السجل المرتبط ({table.DisplayName} #{rid})", () => Ui.Run(() => RecordFormWindow.Open(s, table, rid, null))));
        var events = new ListBox { Height = 170 };
        foreach (var e in s.Sys.Tasks.Events(id)) events.Items.Add($"{e.At} — {e.UserName}: {e.Kind}{(string.IsNullOrWhiteSpace(e.Text) ? "" : " — " + e.Text)}");
        info.Children.Add(Ui.Text("السجل:", 12, bold: true)); info.Children.Add(events);
        var note = new TextBox { ToolTip = "تعليق / ملاحظة" };
        info.Children.Add(Ui.Labeled("ملاحظة", note));
        void Do(Action a) => Ui.Run(() => { a(); w.DialogResult = true; }, "تحديث المهمة");
        var actions = new WrapPanel();
        if (t.CompletedAt is null)
        {
            if (t.Kind == "approval")
            {
                actions.Children.Add(Ui.Btn("✔ اعتماد", () => Do(() => s.Sys.Tasks.Approve(s.User, id, note.Text)), "Hh.PrimaryButton"));
                actions.Children.Add(Ui.Btn("✖ رفض", () => { if (string.IsNullOrWhiteSpace(note.Text)) { Ui.Error("اكتب سبب الرفض في خانة الملاحظة."); return; } Do(() => s.Sys.Tasks.Reject(s.User, id, note.Text)); }, "Hh.DangerButton"));
                actions.Children.Add(Ui.Btn("↩ إعادة للتصحيح", () => Do(() => s.Sys.Tasks.ReturnForCorrection(s.User, id, note.Text))));
            }
            else
            {
                actions.Children.Add(Ui.Btn("✔ إكمال", () => Do(() => s.Sys.Tasks.Complete(s.User, id, note.Text)), "Hh.PrimaryButton"));
                var status = new ComboBox { ItemsSource = s.Sys.Context.Design.Tasks.Statuses, SelectedItem = t.Status, Width = 150 };
                actions.Children.Add(status);
                actions.Children.Add(Ui.Btn("تغيير الحالة", () => { if (status.SelectedItem is string st) Do(() => s.Sys.Tasks.ChangeStatus(s.User, id, st)); }));
            }
            actions.Children.Add(Ui.Btn("💬 تعليق", () => { if (!string.IsNullOrWhiteSpace(note.Text)) Do(() => s.Sys.Tasks.Comment(s.User, id, note.Text)); }));
            if (s.User.Has(SystemPermission.ManageTasks))
            {
                actions.Children.Add(Ui.Btn("إعادة إسناد…", () =>
                {
                    var users = s.Sys.Users.Users().Where(u => u.IsActive).ToList();
                    var u = Ui.Choose("إعادة إسناد", "اختر المستخدم:", users, x => $"{x.DisplayName} ({x.UserName})");
                    if (u is not null) Do(() => s.Sys.Tasks.Reassign(s.User, id, u.Id, null, note.Text));
                }));
                actions.Children.Add(Ui.Btn("إلغاء المهمة", () => { if (Ui.Confirm("إلغاء هذه المهمة؟", danger: true, yes: "إلغاء المهمة", no: "تراجع")) Do(() => s.Sys.Tasks.Cancel(s.User, id, note.Text)); }));
            }
        }
        actions.Children.Add(Ui.Btn("إغلاق", () => w.DialogResult = false));
        info.Children.Add(actions);
        w.Content = new ScrollViewer { Content = info };
        w.ShowDialog();
    }
}

/// <summary>Per-user local notification center for the running system.</summary>
public sealed class NotificationsView : DockPanel
{
    private readonly SystemSession _s;
    private readonly ListBox _list = new();
    private readonly ComboBox _cat = new() { Width = 170 };
    private readonly CheckBox _unread = new() { Content = "غير المقروءة فقط" };
    public event Action<string, long>? OpenRecord;

    public NotificationsView(SystemSession s)
    {
        _s = s;
        _cat.Items.Add("كل الفئات");
        foreach (var c in Engines.Notifications.NotificationCategories.All) _cat.Items.Add(c);
        _cat.SelectedIndex = 0;
        _cat.SelectionChanged += (_, _) => Reload(); _unread.Checked += (_, _) => Reload(); _unread.Unchecked += (_, _) => Reload();
        var bar = Ui.Row(Ui.Btn("تحديد الكل كمقروء", () => Ui.Run(() => { _s.Sys.Notifications.MarkAllRead(_s.User); Reload(); })),
            Ui.Btn("أرشفة المحدد", () => Ui.Run(() => { if (_list.SelectedItem is ListBoxItem { Tag: Engines.Notifications.NotificationItem n }) { _s.Sys.Notifications.Archive(_s.User, n.Id); Reload(); } })),
            Ui.Btn("⟳", Reload), _cat, _unread);
        bar.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar); Children.Add(_list);
        _list.MouseDoubleClick += (_, _) => Ui.Run(() =>
        {
            if (_list.SelectedItem is not ListBoxItem { Tag: Engines.Notifications.NotificationItem n }) return;
            _s.Sys.Notifications.MarkRead(_s.User, n.Id);
            if (n.TableId is not null && n.RecordId is { } rid) OpenRecord?.Invoke(n.TableId, rid);
            Reload();
        });
        Reload();
    }

    public void Reload() => Ui.Run(() =>
    {
        _list.Items.Clear();
        var cat = _cat.SelectedIndex > 0 ? _cat.SelectedItem as string : null;
        foreach (var n in _s.Sys.Notifications.List(_s.User, unreadOnly: _unread.IsChecked == true, category: cat))
        {
            var head = Ui.Text($"{(n.IsRead ? "" : "● ")}{(n.Important ? "❗ " : "")}{n.Title}", 13, bold: !n.IsRead);
            var meta = Ui.Text($"{n.Category} • {n.At}", 11, muted: true);
            var panel = new StackPanel { Margin = new Thickness(2, 4, 2, 4), Children = { head, meta } };
            if (!string.IsNullOrWhiteSpace(n.Body)) panel.Children.Add(Ui.Text(n.Body!, 12, wrap: true));
            _list.Items.Add(new ListBoxItem { Content = panel, Tag = n });
        }
        if (_list.Items.Count == 0) _list.Items.Add(new ListBoxItem { Content = Ui.Text("لا توجد إشعارات.", 13, muted: true), IsEnabled = false });
    });
}
