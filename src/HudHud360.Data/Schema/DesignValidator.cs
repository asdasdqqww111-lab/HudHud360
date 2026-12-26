using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Data.Schema;

/// <summary>Validates a system design before it is applied to the database.</summary>
public static class DesignValidator
{
    public static List<string> Validate(SystemDesign design)
    {
        var errors = new List<string>();
        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tableIds = new HashSet<string>();
        foreach (var t in design.Tables)
        {
            var title = t.ToString();
            if (!Identifiers.IsValid(t.Name)) errors.Add($"الاسم الداخلي للجدول «{title}» غير صالح: «{t.Name}».");
            if (!tableNames.Add(t.Name)) errors.Add($"اسم الجدول «{t.Name}» مكرر.");
            if (!tableIds.Add(t.Id)) errors.Add($"معرف الجدول «{title}» مكرر.");
            if (string.IsNullOrWhiteSpace(t.DisplayName)) errors.Add($"الجدول «{t.Name}» بلا اسم ظاهر.");
            var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fieldIds = new HashSet<string>();
            foreach (var f in t.Fields)
            {
                var ft = $"«{title}.{f}»";
                if (!Identifiers.IsValid(f.Name)) errors.Add($"الاسم الداخلي للحقل {ft} غير صالح: «{f.Name}».");
                if (!fieldNames.Add(f.Name)) errors.Add($"اسم الحقل «{f.Name}» مكرر في الجدول «{title}».");
                if (!fieldIds.Add(f.Id)) errors.Add($"معرف الحقل {ft} مكرر.");
                if (f.Name.EndsWith("__display", StringComparison.OrdinalIgnoreCase)) errors.Add($"لا يجوز أن ينتهي اسم الحقل {ft} بـ __display.");
                switch (f.Type)
                {
                    case FieldType.SingleChoice or FieldType.MultiChoice when f.Settings.Choices.Count == 0:
                        errors.Add($"الحقل {ft} من نوع قائمة ويحتاج إلى خيار واحد على الأقل."); break;
                    case FieldType.Relation when design.Table(f.Settings.RelationTableId) is null:
                        errors.Add($"حقل العلاقة {ft} يشير إلى جدول غير موجود."); break;
                    case FieldType.Calculated or FieldType.Formula when string.IsNullOrWhiteSpace(f.Settings.Expression):
                        errors.Add($"الحقل {ft} يحتاج إلى معادلة."); break;
                }
                if (f.Type is FieldType.Calculated or FieldType.Formula && !string.IsNullOrWhiteSpace(f.Settings.Expression)
                    && !ExpressionParser.TryParse(f.Settings.Expression, out _, out var err)) errors.Add($"معادلة الحقل {ft}: {err}");
                if (!string.IsNullOrWhiteSpace(f.Settings.ValidationExpression) && !ExpressionParser.TryParse(f.Settings.ValidationExpression, out _, out var verr))
                    errors.Add($"معادلة التحقق للحقل {ft}: {verr}");
                if (f.Unique && !FieldTypeInfo.HasColumn(f.Type)) errors.Add($"لا يمكن جعل الحقل {ft} فريداً لأنه لا يُخزّن.");
                if(f.Settings.MinLength is < 0 || f.Settings.MaxLength is < 0 || f.Settings.MinLength > f.Settings.MaxLength) errors.Add($"حدود الطول للحقل {ft} غير صالحة.");
                if(f.Settings.PresetNumber is 6 or 11 && f.ReadOnly && string.IsNullOrWhiteSpace(f.DefaultValue)) errors.Add($"حدّد قيمة افتراضية للحقل المقروء فقط {ft}.");
                if(f.Settings.HideInForms && f.Required && string.IsNullOrWhiteSpace(f.DefaultValue) && f.BeforeSaveCalculation==null && f.Type is not (FieldType.AutoNumber or FieldType.Calculated or FieldType.Formula)) errors.Add($"الحقل المطلوب {ft} مخفي في النماذج وبلا قيمة افتراضية.");
                if (f.Settings.Min is { } mn && f.Settings.Max is { } mx && mn > mx) errors.Add($"الحد الأدنى للحقل {ft} أكبر من الحد الأقصى.");
                if (!string.IsNullOrWhiteSpace(f.Settings.RegexPattern))
                {
                    try { _ = new System.Text.RegularExpressions.Regex(f.Settings.RegexPattern); }
                    catch (ArgumentException) { errors.Add($"نمط التحقق للحقل {ft} غير صالح."); }
                }
            }
            foreach (var ix in t.Indexes)
            {
                if (ix.FieldIds.Count == 0) errors.Add($"فهرس بلا حقول في الجدول «{title}».");
                foreach (var fid in ix.FieldIds)
                    if (t.Field(fid) is not { } xf || !FieldTypeInfo.HasColumn(xf.Type)) errors.Add($"فهرس في الجدول «{title}» يشير إلى حقل غير صالح.");
            }
        }
        foreach (var r in design.Relations)
        {
            if (design.Table(r.FromTableId) is null || design.Table(r.ToTableId) is null)
                errors.Add($"العلاقة «{r.DisplayName}» تشير إلى جدول غير موجود.");
            if (r.Type != RelationType.ManyToMany && (r.ForeignKeyFieldId is null || design.Table(r.ToTableId)?.Field(r.ForeignKeyFieldId) is null))
                errors.Add($"العلاقة «{r.DisplayName}» بلا حقل مفتاح مرجعي صالح.");
            if (r.Type == RelationType.ManyToMany && design.Table(r.JunctionTableId) is null)
                errors.Add($"العلاقة متعددة-لمتعدد «{r.DisplayName}» بلا جدول وسيط.");
        }
        if (design.Inventory?.Enabled == true) errors.AddRange(ValidateInventory(design));
        return errors;
    }

    /// <summary>
    /// The warehouse engine depends on fixed internal names. Display names, order, layout, extra fields and extra tables are free;
    /// removing, renaming or retyping a field the engine uses is refused (the data and the balance engine would diverge).
    /// </summary>
    public static List<string> ValidateInventory(SystemDesign design)
    {
        var errors = new List<string>();
        foreach (var (tableName, fields) in InventorySchema.Required)
        {
            var t = design.Table(tableName);
            if (t is null) { errors.Add($"وحدة المخازن تحتاج الجدول «{tableName}»؛ لا يمكن حذفه أو تغيير اسمه الداخلي."); continue; }
            foreach (var (fieldName, type) in fields)
            {
                var f = t.Fields.FirstOrDefault(x => string.Equals(x.Name, fieldName, StringComparison.OrdinalIgnoreCase));
                if (f is null) errors.Add($"وحدة المخازن تحتاج الحقل «{fieldName}» في الجدول «{t}»؛ لا يمكن حذفه أو تغيير اسمه الداخلي.");
                else if (f.Type != type) errors.Add($"لا يمكن تغيير نوع الحقل «{f}» في الجدول «{t}» لأن محرك المخزون يعتمد عليه.");
            }
        }
        return errors;
    }
}
