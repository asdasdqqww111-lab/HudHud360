using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.Platform;

namespace HudHud360.App.Manager;

/// <summary>Create a system: name, description, color, logo and template. Access is granted afterwards in the Security Centre (1.3): no per-system password.</summary>
public sealed class NewSystemDialog : HhWindow
{
    public NewSystemRequest? Request { get; private set; }
    public string? LogoPath { get; private set; }

    public NewSystemDialog(IEnumerable<TemplateItem> templates, TemplateItem? preset) : base("إنشاء نظام جديد", 820, 640, true)
    {
        MinWidth = 620; MinHeight = 410;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var name = new TextBox { Padding = new Thickness(9, 6, 9, 6) };
        Hint.SetText(name, "أدخل اسم النظام…");
        System.Windows.Automation.AutomationProperties.SetName(name, "اسم النظام، مطلوب");
        var desc = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
        var color = new ColorPicker("#F5A623");
        System.Windows.Automation.AutomationProperties.SetName(desc, "الوصف");
        var logoLabel = Ui.Text("بدون شعار", 12, muted: true, wrap: true);
        var logoBtn = Ui.Btn("اختيار شعار…", () => { LogoPath = Ui.OpenFile("الصور|*.png;*.jpg;*.jpeg;*.bmp"); logoLabel.Text = LogoPath ?? "بدون شعار"; });
        var list = new ListBox();
        System.Windows.Automation.AutomationProperties.SetName(list, "قالب النظام");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        foreach (var t in templates)
        {
            var item = new ListBoxItem
            {
                Tag = t, Padding = new Thickness(6),
                Content = new StackPanel { Children = { Ui.Text($"{t.Icon}  {t.Name}", 14, true, wrap: true), Ui.Text(t.Category, 12, muted: true, wrap: true), Ui.Muted(new TextBlock { Text = t.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12, MaxWidth = 330 }) } }
            };
            list.Items.Add(item);
            if (preset is not null ? t.Id == preset.Id : t.Id == "") list.SelectedItem = item;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: TemplateItem t } && t.Id != "" && (string.IsNullOrWhiteSpace(name.Text) || templates.Any(x => x.Name == name.Text))) name.Text = t.Name;
        };
        if (preset is { Id: not "" }) name.Text = preset.Name;

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(error, System.Windows.Automation.AutomationLiveSetting.Polite);
        error.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Danger");

        var left = new StackPanel
        {
            Margin = new Thickness(0, 0, 16, 0),
            Children =
            {
                Ui.Text("بيانات النظام", 15, true),
                Ui.Text("اسم النظام *", 13, muted: true), name,
                Ui.Text("الوصف", 13, muted: true), desc,
                Ui.Text("اللون", 13, muted: true), color,
                Ui.Text("الشعار", 13, muted: true), logoBtn, logoLabel,
                new Separator(),
                Ui.Text("الوصول إلى النظام", 15, true),
                Ui.Text("لا يُنشأ حساب أو كلمة مرور خاصة بالنظام. بعد الإنشاء خصّصه للمستخدمين وأدوارهم من «🛡 المستخدمون والصلاحيات». مدير المنصة يصل إليه دائماً.", 12, muted: true, wrap: true)
            }
        };
        var right = new DockPanel();
        var hdr = Ui.Text("القالب (بدون بيانات تجريبية)", 15, true, wrap: true);
        DockPanel.SetDock(hdr, Dock.Top);
        right.Children.Add(hdr); right.Children.Add(list);

        var grid = new Grid { Margin = new Thickness(18) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        grid.Children.Add(new ScrollViewer { Content = left }); grid.Children.Add(right);

        var ok = Ui.Btn("إنشاء النظام", () =>
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(name.Text)) problems.Add("اسم النظام مطلوب.");
            if (problems.Count > 0) { error.Text = string.Join("\n", problems); name.Focus(); return; }
            var t = (list.SelectedItem as ListBoxItem)?.Tag as TemplateItem;
            Request = new NewSystemRequest
            {
                Name = name.Text.Trim(), Description = string.IsNullOrWhiteSpace(desc.Text) ? null : desc.Text.Trim(), Color = color.Value,
                TemplateId = string.IsNullOrEmpty(t?.Id) ? null : t!.Id
            };
            DialogResult = true;
        }, "Hh.PrimaryButton");
        ok.IsDefault = true;
        var cancel = Ui.Btn("إلغاء", () => DialogResult = false); cancel.IsCancel = true;
        var buttons = new WrapPanel { Margin = new Thickness(16, 0, 16, 14), Children = { ok, cancel, error } };
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons); dock.Children.Add(grid);
        Content = dock;
        Loaded += (_, _) => { if (list.SelectedItem is { } item) list.ScrollIntoView(item); name.Focus(); };
    }
}
