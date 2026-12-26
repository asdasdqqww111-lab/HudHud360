using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Operations;

namespace HudHud360.App.Studio;

/// <summary>One binding dialog for row, query and aggregate sources. Persist only ids and output names.</summary>
internal static class ProjectionPicker
{
    public static IEnumerable<(string Key, string Label)> Fields(TableDef t) => t.OrderedFields
        .Where(ComplexOperationsEngine.ProjectionField).Select(f => (f.Id, $"{f.DisplayName} ({f.Name})"));

    public static FrameworkElement Editor(StudioWindow w, string title, OperationBinding? binding,
        IEnumerable<(string Key, string Label)> sources, Action<OperationBinding?> set, Action refresh,
        bool validation = false, bool removable = true)
    {
        var name = w.Design.ComplexOperations.FirstOrDefault(o => o.OperationId == binding?.OperationId)?.Name;
        void Apply(OperationBinding? value) { w.Change(title, () => set(value)); refresh(); }
        var tools = Kit.Tools(Ui.Btn(binding == null ? title : $"{title}: {name ?? "⚠"} ← {binding.Output}", () =>
        {
            if (Pick(w, title, sources, binding, validation) is { } selected) Apply(selected);
        }, tooltip: "ربط عملية حسابية منشورة وتعيين المدخلات والمخرج"));
        if (binding != null && removable) tools.Children.Add(Ui.Btn("✕", () => Apply(null), tooltip: "إزالة الربط"));
        return tools;
    }

    public static OperationBinding? Pick(StudioWindow w, string title, IEnumerable<(string Key, string Label)> sources,
        OperationBinding? current = null, bool validation = false)
    {
        var candidates = w.Design.ComplexOperations.Where(ComplexOperationsEngine.IsProjectionCandidate)
            .OrderByDescending(o => o.OperationId == current?.OperationId).ToList();
        if (candidates.Count == 0) { Ui.Info("انشر عملية حسابية أولاً دون قراءة أو كتابة أو استدعاءات أو انتظار أو محاولات إعادة."); return null; }
        var op = Ui.Choose(title, "العملية المنشورة:", candidates, o => $"{o.Name} • {o.Category} • v{o.Version}");
        if (op == null) return null;
        if (current?.OperationId != op.OperationId) current = null;
        var outputs = op.Variables.Where(v => v.Scope == OperationScope.Output).Select(v => v.Name)
            .Concat(op.Nodes.Where(n => n.Kind == OperationKind.Return).Select(n => string.IsNullOrWhiteSpace(n.Target) ? "Result" : n.Target))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (outputs.Count == 0 && !(validation && op.Nodes.Any(n => n.Kind == OperationKind.Validate)))
        { Ui.Info("أضف عقدة إرجاع أو متغير مخرج للعملية."); return null; }
        var d = new FormDialog(title + " — " + op.Name, 490);
        var options = sources.Select(p => new KeyValuePair<string, string>(p.Key, p.Label)).ToList();
        var inputs = new Dictionary<string, ComboBox>();
        foreach (var v in op.Variables.Where(v => v.Scope is OperationScope.Input or OperationScope.Field))
        {
            var key = current?.Inputs.GetValueOrDefault(v.Name);
            var index = options.FindIndex(x => x.Key == key);
            if (index < 0 && key == null) index = options.FindIndex(x => x.Key.Equals(v.Name, StringComparison.OrdinalIgnoreCase) ||
                x.Key.Equals("t." + v.Name, StringComparison.OrdinalIgnoreCase) || x.Value.EndsWith($"({v.Name})", StringComparison.OrdinalIgnoreCase));
            inputs[v.Name] = d.Add($"{v.Name} ({v.Type})", new ComboBox { ItemsSource = options, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = index });
        }
        var output = outputs.Count == 0 ? null : d.Add(validation ? "مخرج منطقي (صحيح للسماح بالحفظ)" : "مخرج العملية",
            new ComboBox { ItemsSource = outputs, SelectedIndex = Math.Max(0, outputs.FindIndex(o => o == current?.Output)) });
        d.Validate = () => op.Variables.Any(v => inputs.TryGetValue(v.Name, out var cb) && cb.SelectedItem == null &&
            (v.Scope == OperationScope.Field || !v.Nullable && string.IsNullOrWhiteSpace(v.Default))) ? "اربط كل المدخلات المطلوبة." : null;
        if (d.ShowDialog() != true) return null;
        var result = new OperationBinding { OperationId = op.OperationId, Output = output?.SelectedItem as string ?? "" };
        foreach (var (name, cb) in inputs) if (cb.SelectedValue is string key) result.Inputs[name] = key;
        return result;
    }

    public static FrameworkElement Kpi(StudioWindow w, Domain.Ui.ComponentDef c, Action refresh) =>
        Editor(w, "عملية المؤشر بعد التجميع", c.KpiOperation, [("Value", "قيمة التجميع"), ("Count", "عدد السجلات")], v => c.KpiOperation = v, refresh);
}
