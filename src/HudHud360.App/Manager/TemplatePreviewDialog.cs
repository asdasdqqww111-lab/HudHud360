using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Platform;

namespace HudHud360.App.Manager;

/// <summary>Read-only preview of a template: what kind it is, its structure (tables and fields, screens,
/// forms, rules, workflows, reports, queries, navigation) and its roles — all read from the real template
/// definition resolved by the platform service, before the user commits to creating a system from it.</summary>
public sealed class TemplatePreviewDialog : HhWindow
{
    public TemplatePreviewDialog(TemplateItem t, SystemDesign? design, List<RoleTemplate>? roles)
        : base($"معاينة القالب «{t.Name}»", 760, 640, true)
    {
        MinWidth = 560; MinHeight = 420;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        var kind = t.Id == "" ? "نظام فارغ — نقطة بداية بلا أي جداول"
            : t.Custom ? "قالب خاص — محفوظ في قاعدة بيانات المنصة ويمكن تعديله وحذفه"
            : t.Id.StartsWith("plugin:") ? "قالب إضافة — يأتي من إضافة مثبّتة ولا يمكن تعديله في مكانه (انسخه أولاً)"
            : "قالب أساسي مرفق مع البرنامج — يمكن نسخه وتعديل النسخة، وحذفه نهائياً من زر الحذف";

        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Text(t.Icon + "  " + t.Name, 18, true));
        body.Children.Add(Ui.Text(kind, 13, muted: true));
        body.Children.Add(Ui.Text("التصنيف: " + t.Category, 13));
        if (!string.IsNullOrWhiteSpace(t.Description)) body.Children.Add(Ui.Text(t.Description, 13));

        if (design is null)
        {
            body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10) });
            body.Children.Add(Ui.Text("لا يحتوي هذا العنصر على تصميم؛ عند إنشاء نظام منه ستبدأ من الصفر وتصمم كل شيء بنفسك في الاستوديو.", 13, muted: true));
        }
        else
        {
            body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10) });
            body.Children.Add(Ui.Text("محتوى التصميم", 15, true));
            body.Children.Add(Ui.Text(
                $"الجداول: {design.Tables.Count}  •  العلاقات: {design.Relations.Count}  •  الشاشات: {design.Screens.Count}  •  النماذج: {design.Forms.Count}\n" +
                $"القواعد: {design.Rules.Count}  •  سير العمل: {design.Workflows.Count}  •  التقارير: {design.Reports.Count}  •  الاستعلامات: {design.Queries.Count}  •  عناصر التنقل: {design.Navigation.Count}",
                13));

            if (design.Tables.Count > 0)
            {
                body.Children.Add(Ui.Text("الجداول والحقول", 15, true));
                foreach (var table in design.Tables)
                {
                    var label = string.IsNullOrWhiteSpace(table.DisplayName) ? table.Name : table.DisplayName;
                    var fields = string.Join("، ", table.Fields.Select(f => f.Name));
                    body.Children.Add(Ui.Text($"{label}  ({table.Fields.Count} حقل)", 13, true));
                    if (fields.Length > 0) body.Children.Add(Ui.Text(fields, 12, muted: true));
                }
            }

            if (roles is { Count: > 0 })
            {
                body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10) });
                body.Children.Add(Ui.Text($"الأدوار المشمولة ({roles.Count})", 15, true));
                body.Children.Add(Ui.Text(string.Join("، ", roles.Select(r => r.Name)), 13));
            }

            body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 10) });
            body.Children.Add(Ui.Text("المعاينة للقراءة فقط. لإنشاء نظام مستقل من هذا القالب استخدم «إنشاء نظام من القالب المحدد»، ولتعديل القالب نفسه استخدم «تعديل».", 12, muted: true));
        }

        var close = Ui.Btn("إغلاق", () => Close());
        var layout = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        close.Margin = new Thickness(16, 8, 16, 12);
        layout.Children.Add(close);
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }
}
