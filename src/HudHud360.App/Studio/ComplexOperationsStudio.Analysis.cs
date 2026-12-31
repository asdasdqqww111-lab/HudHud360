using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

/// <summary>Analyzer and explainer dialogs: Arabic diagnostics with fix hints and click-to-node navigation; a faithful narrative of the stored definition.</summary>
public sealed partial class ComplexOperationsStudio
{
    private void ShowAnalysisDialog()
    {
        if (Current is not { } op) { Ui.Info("اختر عملية أولًا من الصفحة الرئيسية أو القائمة."); return; }
        var issues = OperationAnalyzer.Analyze(op, _w.Design);
        var health = OperationAnalyzer.HealthOf(op, _w.Design);
        var dlg = new HhWindow($"تحليل «{op.Name}» • {OperationAnalyzer.HealthText(health)}", 880, 620, true);
        var list = new ListBox();
        AutomationProperties.SetName(list, "نتائج تحليل العملية");
        var hint = Ui.Text("انقر أي نتيجة للانتقال إلى العنصر في الوضع المتقدم. لن يغيّر التحليل أي منطق تلقائيًا — الإصلاح بيدك بعد التأكيد.", 13, wrap: true);
        Kit.LiveStatus(hint);
        foreach (var d in issues)
        {
            var icon = d.Severity switch { OperationDiagnosticSeverity.Error => "⛔ خطأ", OperationDiagnosticSeverity.Warning => "⚠ تحذير", _ => "ℹ معلومة" };
            list.Items.Add(Kit.Item($"{icon}: {d.Message}", d, d.FixHint ?? ""));
        }
        if (issues.Count == 0)
            list.Items.Add(new ListBoxItem { Content = "✓ لا توجد أخطاء أو تحذيرات. التعريف سليم من جهة التحليل الثابت.", IsEnabled = false });
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: OperationDiagnostic d })
            {
                hint.Text = d.Message + (string.IsNullOrWhiteSpace(d.FixHint) ? "" : $"\nطريقة الإصلاح: {d.FixHint}");
                if (!string.IsNullOrWhiteSpace(d.NodeId))
                {
                    SelectNodes([d.NodeId!]);
                }
            }
        };
        list.MouseDoubleClick += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: OperationDiagnostic { NodeId: { } nodeId } })
            {
                dlg.DialogResult = false;
                ShowAdvanced();
                SelectNodes([nodeId]);
                if (_cards.TryGetValue(nodeId, out var card)) card.BringIntoView();
            }
        };
        var summary = Ui.Text(
            $"الحالة: {OperationAnalyzer.HealthText(health)} — {issues.Count(i => i.Severity == OperationDiagnosticSeverity.Error)} خطأ، {issues.Count(i => i.Severity == OperationDiagnosticSeverity.Warning)} تحذير.\n" +
            "التحليل يفحص التعريف الحالي فقط (خطوات غير مرتبطة، وصلات مكسورة، جداول وحقول مفقودة، معادلات خاطئة، مسارات ناقصة) دون تشغيله أو تغييره.",
            Sz(13), wrap: true);
        var tools = Kit.Tools(
            Ui.Btn("الانتقال إلى العنصر (الوضع المتقدم)", () =>
            {
                if (list.SelectedItem is ListBoxItem { Tag: OperationDiagnostic { NodeId: { } nodeId } })
                {
                    dlg.DialogResult = false;
                    ShowAdvanced();
                    SelectNodes([nodeId]);
                    if (_cards.TryGetValue(nodeId, out var card)) card.BringIntoView();
                }
                else hint.Text = "اختر نتيجة مرتبطة بعنصر أولًا.";
            }, "Hh.PrimaryButton"),
            Ui.Btn("شرح العملية", () => ShowExplanationDialog()),
            Ui.Btn("إعادة التحليل", () => { dlg.DialogResult = false; ShowAnalysisDialog(); }),
            Ui.Btn("إغلاق", () => dlg.DialogResult = false));
        var body = Ui.Col(summary, list, hint, tools);
        body.Margin = new Thickness(14);
        dlg.Content = body;
        dlg.ShowDialog();
    }

    private void ShowExplanationDialog()
    {
        if (Current is not { } op) { Ui.Info("اختر عملية أولًا من الصفحة الرئيسية أو القائمة."); return; }
        var ex = OperationExplainer.Explain(op, _w.Design);
        var health = OperationAnalyzer.HealthText(OperationAnalyzer.HealthOf(op, _w.Design));
        var dlg = new HhWindow($"شرح عملية «{op.Name}»", 860, 640, true);
        var text = Ui.Text(ex.Narrative, Sz(13.5), wrap: true);
        var head = Ui.Text($"الهدف: {ex.Goal}\nالحالة: {ex.StatusText} • التحليل: {health} • آخر تعديل: {ex.LastModifiedText}", Sz(14), true, wrap: true);
        var facts = Ui.Text(
            $"المدخلات ({ex.Inputs.Count}): {(ex.Inputs.Count == 0 ? "لا شيء" : string.Join("، ", ex.Inputs))}\n" +
            $"المخرجات ({ex.Outputs.Count}): {(ex.Outputs.Count == 0 ? "لا شيء معلن" : string.Join("، ", ex.Outputs))}\n" +
            $"الجداول: {(ex.Tables.Count == 0 ? "لا شيء" : string.Join("، ", ex.Tables))} • الشروط: {ex.Conditions.Count} • المعادلات: {ex.Formulas.Count} • استدعاءات: {ex.Calls.Count}",
            Sz(13), muted: true, wrap: true);
        var hint2 = Ui.Text("", 13, muted: true, wrap: true);
        var copy = Ui.Btn("نسخ الشرح", () =>
        {
            try { System.Windows.Clipboard.SetText(ex.Narrative); hint2.Text = "نُسخ الشرح إلى الحافظة."; }
            catch (Exception) { hint2.Text = "تعذر النسخ إلى الحافظة في هذه الجلسة."; }
        });
        Kit.LiveStatus(hint2);
        var tools = Kit.Tools(copy, hint2, Ui.Btn("فتح في الوضع المبسط", () => { dlg.DialogResult = false; ShowSimple(); }), Ui.Btn("إغلاق", () => dlg.DialogResult = false));
        var body = Ui.Col(head, facts, Kit.Scroll(text), tools);
        body.Margin = new Thickness(14);
        dlg.Content = body;
        dlg.ShowDialog();
    }
}
