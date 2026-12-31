using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;
using K = HudHud360.Domain.Logic.OperationKind;

namespace HudHud360.App.Studio;

/// <summary>Quick isolated test panel (simple mode): per-variable sample inputs, safe preview (all writes roll back, no files written), step-by-step results with Arabic guidance.</summary>
public sealed partial class ComplexOperationsStudio
{
    private readonly WrapPanel _testInputsHost = new();
    private readonly Dictionary<string, TextBox> _testBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ListBox _testResults = new() { MinHeight = 90 };
    private readonly TextBlock _testOutput = Ui.Text("", 13, wrap: true);
    private readonly TextBlock _testStatus = Ui.Text("املأ المدخلات ثم شغّل المعاينة الآمنة. المعاينة تنفّذ الخطوات فعليًا لكنها تتراجع عن أي كتابة في الجداول ولا تكتب ملفات.", 13, muted: true, wrap: true);
    private string? _testOpId;

    private FrameworkElement BuildTestPanel()
    {
        AutomationProperties.SetName(_testResults, "نتائج اختبار العملية");
        Kit.LiveStatus(_testStatus);
        var head = Ui.Row(
            Ui.Text("اختبار سريع (معاينة آمنة ومعزولة)", Sz(15), true),
            Ui.Btn("▶ تشغيل المعاينة", RunQuickTest, "Hh.PrimaryButton", "تنفيذ مع التراجع عن كل الكتابات — لا ملفات ولا تعديل بيانات"),
            Ui.Btn("المصحح المتقدم خطوة بخطوة", () => { if (Current is not null) Debug(DebugMode.Test); else Ui.Info("اختر عملية أولًا من الصفحة الرئيسية."); }, tooltip: "نقاط توقف وتنقل خطوة بخطوة ولقطات متغيرات"));
        var panel = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_testStatus, Dock.Top);
        DockPanel.SetDock(_testOutput, Dock.Bottom);
        panel.Children.Add(head);
        panel.Children.Add(_testStatus);
        panel.Children.Add(_testOutput);
        panel.Children.Add(Kit.Scroll(_testInputsHost));
        DockPanel.SetDock(_testResults, Dock.Bottom);
        panel.Children.Add(_testResults);
        var scroll = Kit.Scroll(panel);
        scroll.MaxHeight = 330;
        return scroll;
    }

    private void RefreshTestPanel()
    {
        var op = Current;
        var keepTexts = _testBoxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text, StringComparer.OrdinalIgnoreCase);
        _testBoxes.Clear();
        _testInputsHost.Children.Clear();
        _testResults.Items.Clear();
        if (op is null || op.OperationId != _testOpId) _testOutput.Text = "";
        _testOpId = op?.OperationId;
        if (op is null)
        {
            _testInputsHost.Children.Add(Ui.Text("لا توجد عملية مفتوحة للاختبار.", Sz(13), muted: true));
            return;
        }
        var vars = op.Variables.Where(v => v.Scope is OperationScope.Input or OperationScope.Field).ToList();
        if (vars.Count == 0)
        {
            _testInputsHost.Children.Add(Ui.Text("هذه العملية بلا مدخلات معلنة — ستُشغَّل بقيمها الافتراضية إن وجدت.", Sz(13), muted: true));
        }
        foreach (var v in vars)
        {
            var box = new TextBox
            {
                Width = 170, MinHeight = 30,
                Text = keepTexts.TryGetValue(v.Name, out var kept) ? kept : v.Default ?? "",
                ToolTip = $"{v.Name} : {v.Type}{(v.Nullable ? " (اختياري)" : "")}{(string.IsNullOrWhiteSpace(v.Default) ? "" : $" — الافتراضي: {v.Default}")} • اكتب قيمة حرفية (رقم، \"نص\"، TRUE) أو اترك الافتراضي",
                FlowDirection = FlowDirection.LeftToRight
            };
            AutomationProperties.SetName(box, $"مدخل الاختبار {v.Name}");
            _testBoxes[v.Name] = box;
            var cell = Ui.Col(Ui.Text($"{v.Name} ({v.Type})", Sz(12), muted: true), box);
            cell.Margin = new Thickness(4, 2, 4, 2);
            _testInputsHost.Children.Add(cell);
        }
    }

    private static object? EvalLiteral(string text)
    {
        try { return HudHudExpressionLanguage.Evaluate(text, new Dictionary<string, object?>()); }
        catch (Exception) { return null; }
    }

    private void RunQuickTest()
    {
        if (Current is not { } op) { Ui.Info("اختر عملية أولًا من الصفحة الرئيسية."); return; }
        if (op.Status == OperationStatus.Archived) { Ui.Info("عملية مؤرشفة لا يمكن اختبارها."); return; }
        _ = Ui.RunAsync(async () =>
        {
            var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in op.Variables.Where(v => v.Scope is OperationScope.Input or OperationScope.Field))
            {
                var text = _testBoxes.TryGetValue(v.Name, out var box) ? box.Text.Trim() : "";
                if (text.Length == 0)
                {
                    if (!string.IsNullOrWhiteSpace(v.Default) && EvalLiteral(v.Default) is { } dv) args[v.Name] = dv;
                    continue;
                }
                args[v.Name] = EvalLiteral(text) ?? text;
            }
            _testStatus.Text = "جارٍ تشغيل المعاينة الآمنة…";
            var snapshot = Json.DeepClone(op);
            _recent[op.OperationId] = DateTime.UtcNow;
            try
            {
                var result = await _w.S.Sys.Operations.PreviewAsync(_w.S.User, snapshot, args);
                _failed.Remove(op.OperationId);
                _testResults.Items.Clear();
                for (int i = 0; i < result.Trace.Count; i++)
                {
                    var f = result.Trace[i];
                    _testResults.Items.Add(Kit.Item($"✓ {i + 1}. {f.Name} — {f.DurationMs:0.###} مللي ثانية", f.NodeId, "خطوة ناجحة في المعاينة"));
                }
                var visited = result.Trace.Select(f => f.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var n in op.Nodes.Where(n => n.Kind != K.Comment && !visited.Contains(n.Id)))
                    _testResults.Items.Add(Kit.Item($"○ لم يُنفّذ في هذا المسار: {n} ({n.Kind})", n.Id, "قد يكون على مسار بديل لم تفعّله مدخلات الاختبار"));
                _testOutput.Text = "المخرجات:\n" + Json.Serialize(result.Outputs);
                _testStatus.Text = $"✓ نجحت المعاينة ({result.Trace.Count} خطوة) وتراجعت كل الكتابات. راجع المخرجات بالأسفل.";
                RefreshHomeSafe();
            }
            catch (HudHudException ex)
            {
                _failed.Add(op.OperationId);
                _testStatus.Text = "✗ فشلت المعاينة: " + ex.UserMessage;
                _testResults.Items.Clear();
                var issues = OperationAnalyzer.Analyze(op, _w.Design)
                    .Where(i => i.Severity == OperationDiagnosticSeverity.Error).Take(4).ToList();
                _testOutput.Text = issues.Count == 0
                    ? "لا توجد أخطاء تحليل معروفة — جرّب قيم مدخلات أخرى أو افتح المصحح المتقدم لتحديد الخطوة بالضبط. راجع أيضًا رسائل التحقق من «تحليل العملية»."
                    : "تلميحات إصلاح من التحليل:\n" + string.Join("\n", issues.Select(i => $"• {i.Message}" + (string.IsNullOrWhiteSpace(i.FixHint) ? "" : $" — {i.FixHint}")));
                RefreshHomeSafe();
            }
        }, "اختبار العملية");
    }
}
