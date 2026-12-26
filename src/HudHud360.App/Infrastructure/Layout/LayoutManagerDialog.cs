using System.Windows;
using System.Windows.Controls;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>Named layouts of one scope: save current as, switch, copy, rename, delete (with confirmation), import/export, reset.</summary>
public static class LayoutManagerDialog
{
    public static void Show(string scope)
    {
        var store = LayoutService.Store;
        var w = new HhWindow("التخطيطات المحفوظة", 560, 520, dialog: true);
        var list = new ListBox { MinHeight = 220 };
        var active = Ui.Text("", 13, muted: true, wrap: true);
        void Reload(string? select = null)
        {
            list.Items.Clear();
            foreach (var n in store.Names(scope)) list.Items.Add(n);
            list.SelectedItem = select ?? store.ActiveName(scope);
            active.Text = $"التخطيط النشط: «{store.ActiveName(scope)}». تُحفظ تغييرات اللوحات تلقائياً. التخطيطات تخص الواجهة فقط ولا تمس بيانات الأنظمة.";
        }
        string? Selected() => list.SelectedItem as string;
        void Act(Action a, bool replaced = false) => Ui.Run(() => { a(); LayoutService.MarkDirty(scope); if (replaced) LayoutService.RaiseReplaced(scope); LayoutService.Flush(); Reload(Selected()); }, "التخطيطات");

        var saveAs = Ui.Btn("💾 حفظ الحالي باسم…", () => Act(() =>
        {
            var name = Ui.Prompt("حفظ التخطيط", "اسم التخطيط:", store.ActiveName(scope));
            if (name is null) return;
            var exists = store.Names(scope).Contains(name.Trim());
            if (exists && !Ui.Confirm($"يوجد تخطيط باسم «{name.Trim()}». استبداله بالتخطيط الحالي؟", "استبدال")) return;
            store.SaveAs(scope, name, overwrite: exists);
        }), "Hh.PrimaryButton");
        var use = Ui.Btn("✔ تطبيق", () => { if (Selected() is { } n) Act(() => store.Switch(scope, n), replaced: true); }, tooltip: "التبديل إلى التخطيط المحدد");
        var copy = Ui.Btn("⧉ نسخ", () => { if (Selected() is { } n && Ui.Prompt("نسخ التخطيط", "اسم النسخة:", n + " - نسخة") is { } to) Act(() => store.Copy(scope, n, to)); });
        var rename = Ui.Btn("✎ إعادة تسمية", () => { if (Selected() is { } n && Ui.Prompt("إعادة تسمية", "الاسم الجديد:", n) is { } to) Act(() => store.Rename(scope, n, to)); });
        var delete = Ui.Btn("⚠ حذف", () => { if (Selected() is { } n && Ui.Confirm($"حذف التخطيط المحفوظ «{n}»؟ لا يتأثر التخطيط المعروض حالياً ولا أي بيانات.", "حذف تخطيط", danger: true, yes: "حذف")) Act(() => store.Delete(scope, n)); }, "Hh.DangerButton");
        var export = Ui.Btn("⬆ تصدير", () =>
        {
            var path = Ui.SaveFile("تخطيط هدهد (*.hhlayout.json)|*.hhlayout.json", (Selected() ?? "layout") + ".hhlayout.json");
            if (path is not null) Act(() => store.Export(scope, Selected(), path));
        }, tooltip: "تصدير التخطيط المحدد (أو الحالي) إلى ملف");
        var import = Ui.Btn("⬇ استيراد", () =>
        {
            var path = Ui.OpenFile("تخطيط هدهد (*.hhlayout.json;*.json)|*.hhlayout.json;*.json");
            if (path is not null) Act(() => { var n = store.Import(scope, path); Ui.Info($"استُورد التخطيط باسم «{n}». اختر «تطبيق» لاستخدامه."); });
        });
        var reset = Ui.Btn("⟲ إعادة تعيين الكل", () =>
        {
            if (Ui.Confirm("إعادة كل لوحات هذه النافذة إلى الوضع الافتراضي؟ التخطيطات المحفوظة تبقى كما هي.", "إعادة تعيين")) Act(() => store.ResetAll(scope), replaced: true);
        });
        list.MouseDoubleClick += (_, _) => { if (Selected() is { } n) Act(() => store.Switch(scope, n), replaced: true); };

        var tools = new WrapPanel();
        foreach (var b in new[] { saveAs, use, copy, rename, delete, export, import, reset }) tools.Children.Add(b);
        var close = Ui.Btn("إغلاق", () => w.Close());
        close.HorizontalAlignment = HorizontalAlignment.Left;
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(active, Dock.Top); DockPanel.SetDock(tools, Dock.Bottom); DockPanel.SetDock(close, Dock.Bottom);
        active.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(active); root.Children.Add(close); root.Children.Add(tools); root.Children.Add(list);
        w.Content = root;
        Reload();
        w.ShowDialog();
    }
}
