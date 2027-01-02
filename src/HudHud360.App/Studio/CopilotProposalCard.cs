using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>
/// Preview-&amp;-Confirm card for a local Copilot proposal (Phase 3). Shows every proposed change with a
/// risk badge and a checkbox (destructive items start unticked); nothing is applied until the user clicks
/// «تطبيق المحدد». Applying runs only the ticked items; any failure rolls the whole batch back inside
/// <see cref="CopilotProposal.ApplySelectedAsync"/> and the card stays open with the reason. The permanent
/// privacy badge states that everything runs on this device.
/// </summary>
public static class CopilotProposalCard
{
    public static bool Show(Window? owner, CopilotProposal proposal)
    {
        var w = new HhWindow($"اقتراح المساعد المحلي — {proposal.Title}", 680, 560, true);
        if (owner is not null && owner.IsVisible) w.Owner = owner;
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Title(proposal.Title));
        body.Children.Add(Ui.Text(proposal.Summary, 13, wrap: true));

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(1)
        };
        badge.SetResourceReference(Border.BorderBrushProperty, "Hh.Primary");
        badge.Child = Ui.Text($"🔒 {CopilotProposal.PrivacyBadgeAr}", 12, bold: true);
        body.Children.Add(badge);
        body.Children.Add(Ui.Text("راجِع كل تغيير، ألغِ ما لا تريده، ثم اضغط «تطبيق المحدد». التغييرات الخطرة غير محددة افتراضياً.", 12, muted: true, wrap: true));

        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        var checks = new List<(CopilotChangeItem Item, CheckBox Box)>();
        foreach (var item in proposal.Changes)
        {
            var riskToken = item.Risk switch
            {
                CopilotRisk.Safe => "Hh.Success",
                CopilotRisk.Standard => "Hh.Warning",
                _ => "Hh.Danger"
            };
            var riskLabel = item.Risk switch
            {
                CopilotRisk.Safe => "آمن",
                CopilotRisk.Standard => "قياسي",
                CopilotRisk.Sensitive => "حساس",
                _ => "مدمّر"
            };
            var riskBadge = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2),
                BorderThickness = new Thickness(1), Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            riskBadge.SetResourceReference(Border.BorderBrushProperty, riskToken);
            var riskText = Ui.Text(riskLabel, 12, bold: true);
            riskText.SetResourceReference(TextBlock.ForegroundProperty, riskToken);
            riskBadge.Child = riskText;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 2, 0) };
            var box = new CheckBox
            {
                IsChecked = item.IsSelectedByDefault && item.Risk != CopilotRisk.Destructive,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            };
            AutomationProperties.SetName(box, item.TitleAr);
            row.Children.Add(box);
            row.Children.Add(Ui.Text(item.TitleAr, 13, bold: true));
            row.Children.Add(riskBadge);
            list.Children.Add(row);
            if (!string.IsNullOrWhiteSpace(item.DetailAr))
            {
                var detail = Ui.Text(item.DetailAr, 12, muted: true, wrap: true);
                detail.Margin = new Thickness(30, 0, 2, 2);
                list.Children.Add(detail);
            }
            checks.Add((item, box));
        }
        if (proposal.Changes.Count == 0)
            list.Children.Add(Ui.Text("لا توجد تغييرات مقترحة حالياً.", 13, muted: true, wrap: true));
        body.Children.Add(list);

        var applyBtn = Ui.Btn("✔ تطبيق المحدد", () => { }, "Hh.PrimaryButton", "تطبيق التغييرات المحددة فقط — مع تراجع تلقائي عند أي فشل");
        var cancelBtn = Ui.Btn("إلغاء", () => w.DialogResult = false);
        applyBtn.Click += async (_, _) =>
        {
            var selected = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Item.Id).ToList();
            if (selected.Count == 0)
            {
                Ui.Error("حدّد تغييراً واحداً على الأقل أو ألغِ الاقتراح.", "لا شيء محدد");
                return;
            }
            applyBtn.IsEnabled = false; cancelBtn.IsEnabled = false;
            try
            {
                await proposal.ApplySelectedAsync(selected);
                w.DialogResult = true;
            }
            catch (Exception ex)
            {
                Ui.Error(ex.Message, "تعذّر التطبيق — تم التراجع");
                applyBtn.IsEnabled = true; cancelBtn.IsEnabled = true;
            }
        };
        body.Children.Add(Ui.Row(applyBtn, cancelBtn));
        body.Children.Add(Ui.Text("بعد التطبيق يمكنك التراجع بنفس خطوة التراجع العادية (Ctrl+Z) في الاستوديو.", 12, muted: true, wrap: true));

        w.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.ShowDialog();
        return w.DialogResult == true;
    }
}
