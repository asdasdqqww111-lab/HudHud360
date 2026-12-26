using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Engines.System;
using HudHud360.Security;

namespace HudHud360.Engines.Records;

/// <summary>
/// General Lookup / auto-fill engine: resolves a field value from the record referenced by a relation
/// field on the current record. This is a platform capability (not template-specific) used by calculated
/// fields, rules and block expressions via the <c>LOOKUP</c> expression function. The provider only reads
/// committed related records through the repository; it never executes arbitrary code or SQL from designs.
/// </summary>
public sealed class LookupEngine(SystemContext ctx)
{
    /// <summary>
    /// Returns the value of <paramref name="targetField"/> from the record referenced by the relation
    /// field <paramref name="relationFieldName"/> on <paramref name="table"/>. Returns null when the
    /// relation is empty, the related record does not exist, or the target field cannot be resolved.
    /// </summary>
    public object? Lookup(UserSession? s, TableDef table, string relationFieldName, object? relId, string targetField)
    {
        if (relId is null || Values.IsEmpty(relId)) return null;
        var relField = table.Fields.FirstOrDefault(f =>
            (f.Id == relationFieldName || string.Equals(f.Name, relationFieldName, StringComparison.OrdinalIgnoreCase)
             || string.Equals(f.DisplayName, relationFieldName, StringComparison.CurrentCultureIgnoreCase))
            && f.Type == FieldType.Relation)
            ?? throw new HudHudException(ErrorCategory.Validation, $"الحقل «{relationFieldName}» ليس حقلاً علاقة في «{table}».");

        var related = ctx.Design.Table(relField.Settings.RelationTableId)
            ?? throw new HudHudException(ErrorCategory.NotFound, $"جدول العلاقة «{relField}» غير موجود.");

        var id = Convert.ToInt64(Values.Text(relId), global::System.Globalization.CultureInfo.InvariantCulture);
        var row = ctx.Repository.Get(related, id);
        if (row is null) return null;

        var tf = related.Fields.FirstOrDefault(f =>
            f.Id == targetField || string.Equals(f.Name, targetField, StringComparison.OrdinalIgnoreCase)
            || string.Equals(f.DisplayName, targetField, StringComparison.CurrentCultureIgnoreCase));
        if (tf is null)
        {
            if (SystemColumns.All.Contains(targetField, StringComparer.OrdinalIgnoreCase)) return row.TryGetValue(targetField, out var sv) ? sv : null;
            return null;
        }
        return row.TryGetValue(tf.Name, out var v) ? v : null;
    }

    /// <summary>Builds the scope lookup delegate bound to a table and session, for use in a RecordScope.</summary>
    public Func<string, object?, string, object?> Provider(TableDef table, UserSession? s) =>
        (relationField, relId, targetField) => Lookup(s, table, relationField, relId, targetField);
}
