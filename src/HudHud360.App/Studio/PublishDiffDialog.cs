using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

/// <summary>
/// Publish-diff preview (Phase 3): compares the working design with the last published snapshot and lists
/// additions (Success brush), modifications (Warning brush) and deletions/sensitive changes (Danger brush
/// with an explicit warning). Shown before «حفظ وتطبيق»; the caller may skip this dialog only when every
/// change is cosmetic — never when dangerous changes or deletions exist.
/// </summary>
public static class PublishDiffDialog
{
    /// <returns>true when the user confirms publishing (always false in preview-only mode).</returns>
    public static bool Show(Window? owner, SchemaDiff diff, bool previewOnly = false)
    {
        var w = new HhWindow(previewOnly ? "معاينة فروق التصميم" : "فروق التصميم قبل النشر", 760, 600, true);
        if (owner is not null && owner.IsVisible) w.Owner = owner;
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Title(previewOnly ? "فروق التصميم عن آخر نسخة منشورة" : "راجِع فروق التصميم قبل النشر"));
        body.Children.Add(Ui.Text(
            $"إضافات: {diff.AddedCount}  •  تعديلات: {diff.ModifiedCount}  •  حذوفات: {diff.DeletedCount}",
            13, bold: true, wrap: true));

        if (diff.HasDangerous)
        {
            var warnBorder = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(1.5)
            };
            warnBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Danger");
            warnBorder.Child = Ui.Text("⚠ تنبيه صريح: توجد تغييرات حساسة أو حذوفات قد تؤثر على بيانات موجودة. لن يُطبَّق أي شيء إلا بتأكيدك الصريح على هذا الحوار.", 13, bold: true, wrap: true);
            body.Children.Add(warnBorder);
        }
        else if (diff.AllCosmetic)
        {
            body.Children.Add(Ui.Text("كل التغييرات وصفية (أسماء عرض ووصف) — لا تمس بنية البيانات.", 12, muted: true, wrap: true));
        }

        void Group(string header, string token, string glyph, IEnumerable<SchemaChange> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            var h = Ui.Text(header, 14, bold: true, wrap: true);
            h.Margin = new Thickness(0, 12, 0, 4);
            h.SetResourceReference(TextBlock.ForegroundProperty, token);
            body.Children.Add(h);
            foreach (var c in list)
            {
                var tb = Ui.Text($"{glyph} {c.MessageAr}", 13, wrap: true);
                tb.Margin = new Thickness(6, 1, 6, 1);
                tb.SetResourceReference(TextBlock.ForegroundProperty, token);
                body.Children.Add(tb);
            }
        }

        Group("إضافات", "Hh.Success", "＋", diff.Changes.Where(c => c.Kind == SchemaChangeKind.Added));
        Group("تعديلات حساسة تحتاج انتباهاً", "Hh.Danger", "⚠", diff.Changes.Where(c => c.Kind == SchemaChangeKind.Modified && c.Risk is SchemaChangeRisk.Sensitive or SchemaChangeRisk.Destructive));
        Group("تعديلات", "Hh.Warning", "✎", diff.Changes.Where(c => c.Kind == SchemaChangeKind.Modified && c.Risk is not (SchemaChangeRisk.Sensitive or SchemaChangeRisk.Destructive)));
        Group("حذوفات", "Hh.Danger", "✕", diff.Changes.Where(c => c.Kind == SchemaChangeKind.Deleted));
        if (!diff.HasChanges)
            body.Children.Add(Ui.Text("لا توجد فروق عن آخر نسخة منشورة.", 13, muted: true, wrap: true));

        if (previewOnly)
        {
            body.Children.Add(Ui.Row(Ui.Btn("إغلاق", () => w.DialogResult = false)));
        }
        else
        {
            body.Children.Add(Ui.Row(
                Ui.Btn("✔ حفظ وتطبيق", () => w.DialogResult = true, "Hh.PrimaryButton", "النشر بعد التأكيد الصريح بعد مراجعة الفروق أعلاه"),
                Ui.Btn("إلغاء — عدم النشر الآن", () => w.DialogResult = false)));
        }

        w.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.ShowDialog();
        return !previewOnly && w.DialogResult == true;
    }
}
