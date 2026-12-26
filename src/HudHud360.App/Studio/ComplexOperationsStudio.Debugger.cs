using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

public sealed partial class ComplexOperationsStudio
{
    private enum DebugMode { Test, Step, Execute }

    private void Debug(DebugMode mode)
    {
        if (Current is not { } op || op.Status == OperationStatus.Archived) return;
        if (mode == DebugMode.Execute && !MatchesPublished(op))
        {
            Ui.Info("احفظ التصميم أولاً. يجب أن يطابق التعريف النسخة المنشورة المحفوظة تماماً."); return;
        }
        _recent[op.OperationId] = DateTime.UtcNow;
        var debugger = new DebuggerWindow(this, Json.DeepClone(op), mode);
        debugger.ShowDialog(); ListOperations();
    }

    private bool MatchesPublished(ComplexOperation op) => !_w.IsDirty && op.Status == OperationStatus.Published &&
        _w.S.Sys.Context.Design.ComplexOperations.SingleOrDefault(x => x.OperationId == op.OperationId) is { } saved &&
        Json.Serialize(saved, false) == Json.Serialize(op, false);

    /// <summary>Modal, per-run presentation state only. The engine owns variables, permissions, transactions and timing.</summary>
    private sealed class DebuggerWindow : HhWindow
    {
        private readonly ComplexOperationsStudio _studio;
        private readonly ComplexOperation _op;
        private readonly DebugMode _mode;
        private readonly TextBox _inputs = JsonBox(false), _values = JsonBox(true), _output = JsonBox(true);
        private readonly TextBlock _message = Ui.Text("", 13, true, wrap: true);
        private readonly ListBox _trace = new(), _coverage = new();
        private readonly TabControl _details = new();
        private readonly Button _preview, _step, _resume, _cancel, _execute, _form;
        private readonly HashSet<string> _visited = [];
        private readonly ConcurrentDictionary<string, byte> _breakpoints = new();
        private readonly ConcurrentQueue<OperationFrame> _pending = new();
        private readonly DispatcherTimer _pump = new() { Interval = TimeSpan.FromMilliseconds(125) };
        private CancellationTokenSource? _stop;
        private TaskCompletionSource? _gate;
        private volatile bool _singleStep;
        private bool _closeAfterStop, _stopOnBreakpoints;
        private int _previewVersion = -1;
        private string? _previewText;
        private int _count;
        private StudioWindow Host => _studio._w;

        private sealed record Entry(int Number, OperationFrame Frame, bool Timed)
        {
            public override string ToString() => $"{Number} • {Frame.Name}" + (Timed ? $" • {Frame.DurationMs:0.###} ms" : "");
        }

        private static TextBox JsonBox(bool readOnly) => new()
        {
            IsReadOnly = readOnly, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FlowDirection = FlowDirection.LeftToRight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        public DebuggerWindow(ComplexOperationsStudio studio, ComplexOperation op, DebugMode mode)
            : base("مصحح العمليات | Operations Debugger • " + op.Name, 1060, 775, true)
        {
            _studio = studio; _op = op; _mode = mode;
            foreach (var n in op.Nodes.Concat(Host.S.Sys.Context.Design.ComplexOperations.Where(o => o.OperationId != op.OperationId)
                .SelectMany(o => o.Nodes)).Where(n => n.Breakpoint)) _breakpoints.TryAdd(n.Id, 0);
            _inputs.Text = "{}"; _inputs.Height = 100;
            _form = Ui.Btn("تعبئة المدخلات", InputsForm);
            _preview = Ui.Btn("▶ اختبار كامل / إعادة", () => Start(false, false), "Hh.PrimaryButton");
            _step = Ui.Btn("خطوة", () => { if (_stop == null) Start(false, true); else Continue(true); });
            _resume = Ui.Btn("استئناف", () => Continue(false));
            _cancel = Ui.Btn("إيقاف", () => _stop?.Cancel());
            _execute = Ui.Btn("تنفيذ فعلي بعد المعاينة", ConfirmRun, "Hh.DangerButton");
            if (mode != DebugMode.Execute) _execute.Visibility = Visibility.Collapsed;
            _inputs.TextChanged += (_, _) => { _previewText = null; Controls(); };
            _pump.Tick += (_, _) => Drain();
            Kit.LiveStatus(_message);
            var fields = op.Variables.Where(v => v.Scope is OperationScope.Input or OperationScope.Field).ToList();
            var label = "المدخلات (JSON) • " + string.Join("، ", fields.Select(v => $"{v.Name}: {v.Type}{(v.Nullable ? "?" : "")}"));
            var guide = Ui.Text($"{op.Name}  •  v{op.Version}  •  مهلة {op.TimeoutMs} مللي ثانية تشمل التوقف. المعاينة تتراجع عن كل الكتابات. لقطات القيم مختصرة وقبل كل خطوة.", 12, muted: true, wrap: true);
            var header = Ui.Col(guide, Kit.Row(label, _inputs), Kit.Tools(_form, _preview, _step, _resume, _cancel, _execute), _message);
            var top = Kit.Scroll(header); top.MaxHeight = 320;
            DockPanel.SetDock(top, Dock.Top);
            AutomationProperties.SetName(_trace, "مسار التنفيذ وتوقيت الخطوات");
            _trace.SelectionChanged += (_, _) =>
            {
                if (_trace.SelectedItem is not Entry step) return;
                _values.Text = step.Timed && step.Frame.Variables.Count == 0
                    ? "لا توجد لقطة متغيرات لهذه الخطوة. تُسجّل القيم في المعاينة فقط وضمن حدود اللقطات."
                    : Json.Serialize(step.Frame.Variables);
                _details.SelectedIndex = 0;
            };
            _details.Items.Add(new TabItem { Header = "المتغيرات", Content = _values });
            _details.Items.Add(new TabItem { Header = "المخرجات", Content = _output });
            var toggle = Ui.Btn("تبديل نقطة توقف للجلسة", () =>
            {
                int index = _coverage.SelectedIndex;
                if (index < 0) { _message.Text = "اختر عقدة من التغطية أولاً."; return; }
                var id = op.Nodes[index].Id;
                if (!_breakpoints.TryRemove(id, out _)) _breakpoints.TryAdd(id, 0);
                Coverage();
            }, tooltip: "تؤثر في وضع التصحيح دون تغيير التعريف");
            DockPanel.SetDock(toggle, Dock.Top);
            _details.Items.Add(new TabItem { Header = "تغطية العقد", Content = new DockPanel { Children = { toggle, _coverage } } });
            var panels = new Grid(); panels.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) }); panels.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
            var traceLabel = Ui.Text("مسار التنفيذ • اختر خطوة لفحص القيم", 13, true, wrap: true);
            DockPanel.SetDock(traceLabel, Dock.Top);
            panels.Children.Add(new DockPanel { Margin = new Thickness(6), Children = { traceLabel, _trace } });
            Grid.SetColumn(_details, 1); panels.Children.Add(_details);
            Content = new DockPanel { Margin = new Thickness(14), Children = { top, panels } };
            _message.Text = mode == DebugMode.Execute ? "اختبر المدخلات وراجع النتائج؛ لا يمكن التنفيذ دون تأكيد مستقل." : "ابدأ بخطوة للتوقف قبل أول عقدة أو اختبر المسار كاملاً.";
            Controls(); Coverage();
            Closing += (_, e) =>
            {
                if (_stop == null) return;
                e.Cancel = true; _closeAfterStop = true; _stop.Cancel();
            };
            Closed += (_, _) => _pump.Stop();
            Loaded += (_, _) =>
            {
                if (fields.Any(v => v.Scope == OperationScope.Input && !v.Nullable && string.IsNullOrWhiteSpace(v.Default)))
                { _message.Text = "أدخل قيم المعاملات المطلوبة أولاً، ثم اختر خطوة أو اختباراً كاملاً."; return; }
                Start(false, mode == DebugMode.Step);
            };
        }

        private void InputsForm()
        {
            var fields = _op.Variables.Where(v => v.Scope is OperationScope.Input or OperationScope.Field).ToList();
            if (fields.Count == 0) { Ui.Info("لا توجد مدخلات معلنة لهذه العملية."); return; }
            var args = ComplexOperationsEngine.ParseInputs(_inputs.Text);
            var dlg = new FormDialog("قيم بديلة للمعاينة", 560);
            dlg.AddElement(Ui.Text("أدخل قيمة JSON لكل معامل. استخدم علامات اقتباس للنصوص والتواريخ، واترك الحقل فارغاً لاستخدام الافتراضي.", wrap: true));
            var boxes = fields.Select(v => (v.Name, Input: dlg.Add($"{v.Name} : {v.Type}  {v.Choices}", new TextBox
            { FlowDirection = FlowDirection.LeftToRight, Text = args.TryGetValue(v.Name, out var x) ? Json.Serialize(x, false) : "" }))).ToList();
            string Text() => "{" + string.Join(",\n", boxes.Where(x => !string.IsNullOrWhiteSpace(x.Input.Text)).Select(x => Json.Serialize(x.Name) + ":" + x.Input.Text)) + "}";
            dlg.Validate = () =>
            {
                try { ComplexOperationsEngine.ParseInputs(Text()); return null; }
                catch (HudHudException ex) { return ex.UserMessage; }
            };
            if (dlg.ShowDialog() == true) _inputs.Text = Text();
        }

        private void Controls()
        {
            bool idle = _stop == null;
            _inputs.IsReadOnly = !idle;
            _preview.IsEnabled = _form.IsEnabled = idle;
            _cancel.IsEnabled = !idle; _step.IsEnabled = idle || _gate != null; _resume.IsEnabled = _gate != null;
            _execute.IsEnabled = idle && _mode == DebugMode.Execute && _previewText != null;
        }

        private void Coverage()
        {
            int selected = _coverage.SelectedIndex;
            _coverage.ItemsSource = _op.Nodes.Select(n => $"{(_visited.Contains(n.Id) ? "✓ تم المرور" : "○ لم يُنفذ")} • {n}{(_breakpoints.ContainsKey(n.Id) ? " • نقطة توقف" : "")}").ToArray();
            _coverage.SelectedIndex = selected;
        }

        private void Drain()
        {
            Entry? latest = null;
            while (_pending.TryDequeue(out var frame))
            {
                _visited.Add(frame.NodeId); latest = new Entry(++_count, frame, false);
                _trace.Items.Add(latest);
            }
            if (latest == null) return;
            _trace.SelectedItem = latest; _trace.ScrollIntoView(latest);
            _message.Text = $"معاينة • {_count} • {latest.Frame.Name}";
        }

        private async Task Before(OperationFrame frame, CancellationToken ct)
        {
            _pending.Enqueue(frame);
            if (!_singleStep && !(_stopOnBreakpoints && _breakpoints.ContainsKey(frame.NodeId))) return;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                Drain(); Coverage(); _gate = gate; Controls();
                _message.Text = $"متوقف قبل «{frame.Name}» • اختر خطوة أو استئناف";
            }, DispatcherPriority.Normal, ct);
            await gate.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        private void Continue(bool single)
        {
            _singleStep = single; var gate = _gate; _gate = null;
            Controls(); gate?.TrySetResult();
        }

        private bool CanExecute() => _mode == DebugMode.Execute && _previewText == _inputs.Text &&
            Host.S.Sys.Context.DesignVersion == _previewVersion && _studio.MatchesPublished(_op);

        private void ConfirmRun()
        {
            if (!CanExecute()) { Ui.Info("تغيّر التصميم أو المدخلات. أعد المعاينة أولاً."); return; }
            Host.S.User.Demand(SystemPermission.Run);
            if (!Ui.Confirm($"تنفيذ «{_op.Name}» v{_op.Version} فعلياً في «{Host.S.Sys.Context.Info.Name}» بنفس المدخلات؟\nقد يؤدي إلى إضافة أو تعديل أو حذف سجلات. المعاينة ليست ضماناً لثبات البيانات.", "تأكيد التنفيذ الفعلي", danger: true, yes: "تنفيذ فعلي")) return;
            if (CanExecute()) Start(true, false);
        }

        private void Start(bool real, bool step)
        {
            if (_stop != null || real && !CanExecute()) return;
            _ = Ui.RunAsync(() => Run(real, step), "مصحح العمليات");
        }

        private async Task Run(bool real, bool step)
        {
            using var stop = new CancellationTokenSource();
            _stop = stop; _previewText = null; _singleStep = step; _stopOnBreakpoints = step || _mode == DebugMode.Step;
            _visited.Clear(); _trace.ItemsSource = null; _trace.Items.Clear(); _pending.Clear(); _values.Clear(); _output.Clear(); _count = 0;
            Controls(); Coverage(); _details.SelectedIndex = 0;
            var text = _inputs.Text; int version = Host.S.Sys.Context.DesignVersion;
            _message.Text = real ? "تنفيذ فعلي…" : "معاينة مع التراجع…";
            try
            {
                var args = ComplexOperationsEngine.ParseInputs(text);
                var engine = Host.S.Sys.Operations; var user = Host.S.User; var context = Host.S.Sys.Context;
                if (!real) _pump.Start();
                var result = await Task.Run(() =>
                {
                    if (real && context.DesignVersion != _previewVersion)
                        throw new HudHudException(ErrorCategory.Conflict, "تغيّر التصميم. أعد المعاينة قبل التنفيذ.");
                    return real ? engine.RunAsync(user, _op.OperationId, args, stop.Token)
                        : engine.PreviewAsync(user, _op, args, Before, stop.Token);
                });
                _pump.Stop(); _pending.Clear(); _visited.UnionWith(result.Trace.Select(f => f.NodeId));
                _trace.Items.Clear();
                _trace.ItemsSource = result.Trace.Select((f, i) => new Entry(i + 1, f, true)).ToArray();
                _output.Text = Json.Serialize(result.Outputs); _details.SelectedIndex = 1;
                _studio._failed.Remove(_op.OperationId);
                if (!real && _mode == DebugMode.Execute && version == Host.S.Sys.Context.DesignVersion)
                { _previewText = text; _previewVersion = version; }
                _message.Text = $"{(real ? "تم التنفيذ الفعلي" : "نجحت المعاينة وتراجعت الكتابات")} • {result.Trace.Count} خطوة • اختر خطوة لعرض تفاصيلها";
            }
            catch (OperationCanceledException) { _message.Text = "تم إلغاء التنفيذ."; }
            catch (HudHudException ex) { _studio._failed.Add(_op.OperationId); Drain(); _message.Text = ex.UserMessage; }
            finally
            {
                _pump.Stop(); _gate = null; _stop = null; Coverage(); Controls();
                if (_closeAfterStop) Close();
            }
        }
    }
}
