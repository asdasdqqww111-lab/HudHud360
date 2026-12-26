using HudHud360.Data.Records;
using System.Text.Json;
using HudHud360.AI;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Security;
using HudHud360.Engines;
using HudHud360.Engines.Records;

namespace HudHud360.AI;

/// <summary>Real, system-scoped adapter for AI data tools. Every read/write goes through the existing services and UserSession.</summary>
public sealed class SystemAiToolBackend(SystemServices sys, UserSession user) : IAiToolBackend
{
    private bool Visible(TableDef table, FieldDef field) => field.Type != FieldType.Secret && user.FieldAccessFor(table.Id, field.Id) != FieldAccess.Hidden;

    public string ListTables() => JsonSerializer.Serialize(sys.Context.Design.Tables
        .Where(t => !t.IsJunction && user.Can(t.Id, TablePermission.View))
        .Select(t => new { id = t.Id, name = t.Name, displayName = t.DisplayName }));

    public string GetTableInfo(string table)
    {
        var t = Resolve(table);
        DemandView(t);
        return JsonSerializer.Serialize(new
        {
            id = t.Id, name = t.Name, displayName = t.DisplayName,
            fields = t.OrderedFields.Where(f => Visible(t, f)).Select(f => new { id = f.Id, name = f.Name, displayName = f.DisplayName, type = f.Type.ToString() })
        });
    }

    public string QueryRecords(string table, string? filter)
    {
        var t = Resolve(table);
        DemandView(t);
        var rows = sys.Records.List(user, new RecordQuery
        {
            Table = t,
            SearchText = string.IsNullOrWhiteSpace(filter) ? null : filter,
            IncludeLookups = false,
            Limit = 100
        }).Rows;
        return JsonSerializer.Serialize(new { table = t.Name, count = rows.Count, records = rows.Select(row => t.OrderedFields.Where(f => Visible(t, f)).ToDictionary(f => f.Name, f => row.GetValueOrDefault(f.Name))) });
    }

    public string CreateRecord(string table, JsonElement values)
    {
        var t = Resolve(table);
        DemandView(t);
        if (!user.Can(t.Id, TablePermission.Add))
            throw new InvalidOperationException($"لا تملك صلاحية إضافة سجل إلى «{t}».");
        var input = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in values.EnumerateObject())
        {
            var field = t.Field(property.Name);
            if (field is null || !Visible(t, field) || !input.TryAdd(field.Name, ToObject(property.Value)))
                throw new InvalidOperationException("حقل مكرر أو غير متاح");
        }

        // Save performs validation, field access, rules, audit and the durable commit.
        var saved = sys.Records.Save(user, t, null, input,
            new SaveOptions { Source = "مساعد الذكاء الاصطناعي" });
        var readBack = sys.Records.Get(user, t, saved.Id)
            ?? throw new InvalidOperationException("تم الحفظ لكن تعذر قراءة السجل المثبت؛ أُغلق التنفيذ.");
        return JsonSerializer.Serialize(new { table = t.Name, recordId = saved.Id, created = saved.Created, verified = readBack.Count > 0 });
    }

    private TableDef Resolve(string value) =>
        sys.Context.Design.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.DisplayName, value, StringComparison.CurrentCultureIgnoreCase))
        ?? throw new InvalidOperationException($"الجدول «{value}» غير موجود.");

    private void DemandView(TableDef table)
    {
        if (!user.Can(table.Id, TablePermission.View))
            throw new InvalidOperationException($"لا تملك صلاحية عرض «{table}».");
    }

    private static object? ToObject(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var i) => i,
        JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
        JsonValueKind.Array => value.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => ToObject(p.Value)),
        _ => value.GetRawText()
    };
}
