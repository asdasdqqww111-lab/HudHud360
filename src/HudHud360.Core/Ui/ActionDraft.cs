using System.Text.Json;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;

namespace HudHud360.Core.Ui;

// Use properties, not ValueTuple fields: WPF resolves properties for DisplayMemberPath and TextSearch.
public sealed record ActionOption(string? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Pure editing helpers. Nothing here writes records or executes an action.</summary>
public static class ActionDraft
{
    public static List<ActionOption> Options(IEnumerable<(string? Id, string Label)> source,
        string? current, string fallback)
    {
        var items = new List<ActionOption> { new(null, fallback) };
        foreach (var (id, label) in source)
            if (!string.IsNullOrWhiteSpace(id)) items.Add(new(id, string.IsNullOrWhiteSpace(label) ? id : label));
        if (!string.IsNullOrWhiteSpace(current) && !items.Any(x => x.Id == current))
            items.Add(new(current, $"خيار سابق غير متاح — {current}"));
        return items;
    }

    public static IEnumerable<(string? Id, string Label)> Forms(SystemDesign design, TableDef? table) =>
        design.Forms.Where(f => table is null || f.TableId == table.Id)
            .Select(f => ((string?)f.Id, table is null ? $"{f} — {design.Table(f.TableId)?.ToString() ?? f.TableId}" : f.ToString()));

    public static bool Writable(FieldDef f) => !f.ReadOnly && f.Type is not
        (FieldType.AutoNumber or FieldType.Formula or FieldType.Calculated or FieldType.Secret);

    public static string? ReadValues(string? raw, out Dictionary<string, string> values)
    {
        values = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return "استخدم كائن JSON لأسماء الحقول وقيمها.";
            foreach (var pair in doc.RootElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(pair.Name)) return "اسم الحقل مطلوب.";
                if (pair.Value.ValueKind != JsonValueKind.String) return $"ضع قيمة «{pair.Name}» بين علامتي اقتباس.";
                if (!values.TryAdd(pair.Name, pair.Value.GetString()!)) return $"الحقل «{pair.Name}» مكرر.";
            }
            return null;
        }
        catch (JsonException e) { return $"صيغة JSON غير صحيحة قرب السطر {(e.LineNumber ?? 0) + 1}."; }
    }

    public static string? Check(ActionStep step, SystemDesign design, TableDef? context)
    {
        if (step.Condition is { Length: > 0 } cond && !ExpressionParser.TryParse(cond, out _, out var error))
            return "شرط التنفيذ: " + error;
        var table = step.P("TableId") is { } id ? design.Table(id) : context;
        if (step.P("TableId") != null && table is null) return "الجدول السابق غير موجود. اختر جدولاً آخر.";
        if (step.P("FormId") is { } fid)
        {
            var form = design.Form(fid);
            if (form == null || design.Table(form.TableId) == null) return "النموذج أو جدوله غير موجود.";
            if (table != null && form.TableId != table.Id) return "النموذج لا ينتمي للجدول المحدد. اختر نموذجاً آخر أو أعده للافتراضي.";
        }
        if (step.Type is ActionType.OpenForm or ActionType.OpenRecord && step.P("FormId") == null && table != null && !Forms(design, table).Any())
            return "لا يوجد نموذج لهذا الجدول. أنشئ نموذجاً أولاً أو اختر جدولاً آخر.";
        if (step.Type is ActionType.Add or ActionType.Edit && step.P("Values") is { } raw)
        {
            if (ReadValues(raw, out var values) is { } issue) return issue;
            foreach (var (field, value) in values)
            {
                if (table != null && table.Field(field) == null) return $"حقل القيم «{field}» غير موجود في {table}.";
                if (value.StartsWith('=') && !ExpressionParser.TryParse(value[1..], out _, out var why)) return $"قيمة «{field}»: {why}";
            }
        }
        if (step.Type is ActionType.SetField or ActionType.ChangeStatus or ActionType.AssignUser or ActionType.BulkUpdate or ActionType.AttachFile)
        {
            var key = step.Type == ActionType.AttachFile ? "FieldId" : "Field";
            if (step.P(key) is { } field && table != null && table.Field(field) == null) return $"الحقل «{field}» لا ينتمي للجدول المحدد.";
            if (key == "Field" && step.P(key) == null && step.P("Values") == null) return "اختر الحقل المستهدف.";
        }
        return step.Type switch
        {
            ActionType.OpenTab or ActionType.OpenDialog or ActionType.OpenScreen when design.Screen(step.P("ScreenId")) == null => "اختر الشاشة المستهدفة.",
            ActionType.Print when design.Report(step.P("ReportId")) == null => "اختر تقرير الطباعة.",
            ActionType.RunWorkflow when design.Workflow(step.P("WorkflowId")) == null => "اختر سير العمل.",
            ActionType.RunBlockGraph when design.BlockGraph(step.P("GraphId")) == null => "اختر مخطط الكتل.",
            ActionType.RunComplexOperation when !design.ComplexOperations.Any(op => op.OperationId == step.P("OperationId") && op.Status == OperationStatus.Published) => "اختر عملية منشورة.",
            ActionType.Calculate when step.P("Expression") == null => "أدخل معادلة الحساب.",
            _ => null
        };
    }
}
