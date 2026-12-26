using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;

namespace HudHud360.App.Studio;

public sealed partial class ComplexOperationsStudio
{
    private const string OperationFilter = "تعريف عملية (*.json)|*.json";

    private void Export()
    {
        if (Current is not { } op) return;
        _w.S.User.Demand(SystemPermission.Design);
        if (!Ui.Confirm("يتضمن التصدير التعريف والتعبيرات والقيم الافتراضية دون بيانات السجلات. تحقق من عدم وجود أسرار واحتفظ بالملف في مكان آمن.", "تصدير تعريف", yes: "متابعة")) return;
        var path = Ui.SaveFile(OperationFilter, "operation.json");
        if (path == null) return;
        File.WriteAllText(path, Json.Serialize(op));
        _w.S.Sys.Audit.Write(_w.S.User, "تصدير تعريف عملية", newValues: new { op.OperationId, op.Version }, source: Id);
        _status.Text = "تم تصدير التعريف.";
    }

    private static ComplexOperation ReadDraft(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 8_000_000) throw new HudHudException(ErrorCategory.Validation, "يتجاوز التعريف 8 ميغابايت.");
        ComplexOperation? op;
        try
        {
            op = JsonSerializer.Deserialize<ComplexOperation>(input, new JsonSerializerOptions(Json.Options)
            {
                RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 16
            });
        }
        catch (JsonException) { throw new HudHudException(ErrorCategory.Validation, "ملف JSON تالف أو غير متوافق مع تعريف العملية."); }
        if (op == null || string.IsNullOrWhiteSpace(op.Name) || op.Nodes is null || op.Variables is null ||
            op.Nodes.Count is 0 or > 1000 || op.Variables.Count > 512 ||
            op.Variables.Any(v => v == null || !Enum.IsDefined(v.Type) || !Enum.IsDefined(v.Scope)) ||
            op.Nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id) || !Enum.IsDefined(n.Kind) || n.X is < 0 or > 500000 || n.Y is < 0 or > 500000 ||
                n.Cases is null || n.Bindings is null || n.ParallelOperations is null || n.AwaitBranch is null ||
                n.Cases.Count > 128 || n.Bindings.Count > 128 || n.Cases.Values.Any(v => v == null) || n.Bindings.Values.Any(v => v == null) ||
                n.ParallelOperations.Count > 32 || n.ParallelOperations.Count > 0 && (n.Kind != OperationKind.Parallel || n.Bindings.Count != 0) ||
                n.ParallelOperations.Any(p => string.IsNullOrWhiteSpace(p.Key) || string.IsNullOrWhiteSpace(p.Value)) ||
                n.ParallelOperations.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != n.ParallelOperations.Count ||
                n.AwaitBranch.Length != 0 && !n.ParallelOperations.Keys.Contains(n.AwaitBranch, StringComparer.OrdinalIgnoreCase)) ||
            op.Nodes.Select(n => n.Id).Distinct().Count() != op.Nodes.Count || op.Nodes.Sum(n => n.Cases.Count) > 5000)
            throw new HudHudException(ErrorCategory.Validation, "راجع بنية التعريف والعقد والمعرّفات وأحجام القوائم.");
        op.Status = OperationStatus.Draft;
        return op;
    }

    private void Import()
    {
        _w.S.User.Demand(SystemPermission.Design);
        var path = Ui.OpenFile(OperationFilter, "استيراد مسودة");
        if (path == null) return;
        var op = ReadDraft(path);
        var foreign = !string.IsNullOrWhiteSpace(op.SystemId) && op.SystemId != _w.SystemId;
        if (!Ui.Confirm($"{(foreign ? "هذا التعريف من نظام آخر. استورده فقط إن كنت مخوّلاً بنقله.\n" : "")}إنشاء مسودة مستقلة من «{op.Name}» ({op.Nodes.Count} عقدة) في النظام الحالي؟ راجع كل المراجع والصلاحيات قبل النشر.", "استيراد", danger: foreign, yes: "استيراد مسودة")) return;
        op.Nodes = CloneNodes(op.Nodes); op.Shared = false; op.Favorite = false;
        AddDraft(op);
        _w.S.Sys.Audit.Write(_w.S.User, "استيراد مسودة عملية", newValues: new { op.OperationId }, source: Id);
        _status.Text = "استُوردت مسودة غير منشورة. راجع الجداول والعمليات المرتبطة ثم تحقّق منها.";
    }

    private static string Differences(ComplexOperation old, ComplexOperation current)
    {
        using var a = JsonDocument.Parse(Json.Serialize(old, false));
        using var b = JsonDocument.Parse(Json.Serialize(current, false));
        var result = new StringBuilder();
        void Compare(string path, JsonElement left, JsonElement right)
        {
            if (left.ValueKind == JsonValueKind.Object && right.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in left.EnumerateObject().Concat(right.EnumerateObject()).Select(x => x.Name).Distinct())
                {
                    left.TryGetProperty(key, out var before); right.TryGetProperty(key, out var after);
                    Compare(path + "/" + key, before, after);
                }
            }
            else if (left.ValueKind == JsonValueKind.Array && right.ValueKind == JsonValueKind.Array)
            {
                var first = left.EnumerateArray().ToList(); var second = right.EnumerateArray().ToList();
                if (path == "/nodes")
                {
                    var x = first.ToDictionary(n => n.GetProperty("id").GetString()!);
                    var y = second.ToDictionary(n => n.GetProperty("id").GetString()!);
                    foreach (var key in x.Keys.Union(y.Keys)) Compare(path + "/" + key, x.GetValueOrDefault(key), y.GetValueOrDefault(key));
                }
                else for (var i = 0; i < Math.Max(first.Count, second.Count); i++) Compare(path + "/" + i, first.ElementAtOrDefault(i), second.ElementAtOrDefault(i));
            }
            else
            {
                var x = left.ValueKind == JsonValueKind.Undefined ? "—" : left.GetRawText();
                var y = right.ValueKind == JsonValueKind.Undefined ? "—" : right.GetRawText();
                if (x != y) result.AppendLine(path).AppendLine("− " + x).AppendLine("+ " + y).AppendLine();
            }
        }
        Compare("", a.RootElement, b.RootElement);
        return result.Length == 0 ? "لا توجد فروق." : result.ToString();
    }

    private void Versions()
    {
        if (Current is not { } op) return;
        _w.S.User.Demand(SystemPermission.Design);
        var service = _w.S.Sys.Versions;
        var window = new HhWindow("إصدارات العملية • " + op.Name, 850, 660, true);
        var versions = new ListBox { MaxHeight = 180 };
        foreach (var v in service.List()) versions.Items.Add(Kit.Item($"#{v.VersionNo} • {v.Name} • {v.CreatedAt} • {v.CreatedBy}", v.Id));
        var compare = new TextBox { IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.Wrap, Text = "اختر إصداراً محفوظاً لعرض الفروق." };
        ComplexOperation? snapshot = null;
        var restore = Ui.Btn("استعادة العملية كمسودة", () =>
        {
            if (snapshot == null || !ReferenceEquals(Current, op) || !Ui.Confirm("استبدال تعريف هذه العملية فقط بمسودة قابلة للتراجع؟ لن تُستعاد بقية عناصر النظام.", danger: true, yes: "استعادة المسودة")) return;
            _w.S.User.Demand(SystemPermission.Restore);
            var copy = Json.DeepClone(snapshot); copy.Status = OperationStatus.Draft; copy.SystemId = _w.SystemId;
            copy.Version = Math.Max(copy.Version, op.Version);
            _w.Change("استعادة مسودة عملية", () => { Touch(copy); _w.Design.ComplexOperations[_w.Design.ComplexOperations.IndexOf(op)] = copy; });
            window.DialogResult = true; Reload();
        });
        restore.IsEnabled = false;
        versions.SelectionChanged += (_, _) =>
        {
            snapshot = null; restore.IsEnabled = false; compare.Clear();
            if (versions.SelectedItem is not ListBoxItem { Tag: long id }) return;
            Ui.Run(() =>
            {
                snapshot = service.Load(id).ComplexOperations.SingleOrDefault(x => x.OperationId == op.OperationId);
                compare.Text = snapshot == null ? "لم تكن هذه العملية موجودة في ذلك الإصدار." : Differences(snapshot, op);
                restore.IsEnabled = snapshot != null && _w.S.User.Has(SystemPermission.Restore);
            });
        };
        var top = Ui.Col(Ui.Text("لقطات التصميم • المقارنة لهذه العملية فقط (− الإصدار المختار، + التصميم الحالي)", wrap: true), versions, restore);
        DockPanel.SetDock(top, Dock.Top); window.Content = new DockPanel { Margin = new Thickness(14), Children = { top, compare } };
        if (versions.Items.Count > 0) versions.SelectedIndex = 0;
        window.ShowDialog();
    }
}
