using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.App.Studio;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

internal static class ActionEditorSmoke
{
    public static void Run(ThemeService theme)
    {
        var customers = new TableDef { Name = "Customers", DisplayName = "العملاء" };
        var invoices = new TableDef { Name = "Invoices", DisplayName = "الفواتير" };
        var design = new SystemDesign { Tables = [customers, invoices], Forms = [
            new() { Title = "بطاقة العميل", TableId = customers.Id }, new() { Title = "فاتورة بيع", TableId = invoices.Id }] };
        var original = new ActionStep { Type = ActionType.Add };
        var constructor = typeof(ActionEditor).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
        var editor = (ActionEditor)constructor.Invoke(["فحص محرر الإجراءات", new List<ActionStep>{ original }, design, null,
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()]);
        Application.Current.MainWindow = editor;
        try
        {
            editor.Show(); Pump();
            foreach (var dark in new[] { true, false })
            {
                theme.ApplyPlatform(dark); Pump();
                var table = Named<ComboBox>(editor, "الجدول (فارغ = جدول السياق)");
                CheckPopup(table, "العملاء", "الفواتير");
                table.SelectedIndex = dark ? 1 : 2; Pump();
                var form = Named<ComboBox>(editor, "النموذج (اختياري)");
                Require(form.Items.Count == 2, "Form list was not scoped to its table");
                CheckPopup(form, dark ? "بطاقة العميل" : "فاتورة بيع");
            }
            Require(original.Params.Count == 0, "Editor leaked changes to the original action");
        }
        finally { editor.Close(); theme.ApplyPlatform(true); }
    }

    private static Rgb ColorOf(Brush brush) => brush is SolidColorBrush { Color: { A: 255 } c } ? new Rgb(c.R,c.G,c.B) : throw new InvalidOperationException("Expected opaque dropdown brush");
    private static void CheckPopup(ComboBox picker, params string[] expected)
    {
        picker.IsDropDownOpen = true; Pump();
        var labels = new List<string>();
        for (int i = 0; i < picker.Items.Count; i++)
        {
            var item = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(i);
            var text = Visuals<TextBlock>(item).First(x => x.IsVisible && !string.IsNullOrWhiteSpace(x.Text));
            var border = (Border)item.Template.FindName("bd", item);
            Require(Contrast.Ratio(ColorOf(text.Foreground), ColorOf(border.Background)) >= 4.5, "Low contrast: " + text.Text);
            labels.Add(text.Text);
        }
        foreach (var label in expected) Require(labels.Contains(label), "Missing label: " + label);
        picker.IsDropDownOpen = false; Pump();
    }
}
