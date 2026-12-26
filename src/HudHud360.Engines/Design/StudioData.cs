using HudHud360.Core.Common;
using HudHud360.Domain;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

public static class StudioData
{
    public static TableDef CopyTable(SystemDesign design, TableDef source, string title)
    {
        if (source.IsJunction || string.IsNullOrWhiteSpace(title)) throw new HudHudException(ErrorCategory.Validation,"اختر جدولاً عادياً وأدخل عنوان النسخة.");
        var copy = Json.DeepClone(source);
        copy.Name = Identifiers.Suggest(source.Name + "Copy",design.Tables.Select(t=>t.Name),"Table");
        copy.Id = Ids.New(); copy.DisplayName = title.Trim(); copy.DiagramX = copy.DiagramY = null;
        var ids = copy.Fields.ToDictionary(f=>f.Id,_=>Ids.New());
        foreach(var f in copy.Fields)
        {
            f.Id=ids[f.Id];
            // Preserve lookups to existing parent tables, never claim the original FK relation.
            f.Settings.RelationId=null;
        }
        if(copy.DisplayFieldId is {} display) copy.DisplayFieldId=ids.GetValueOrDefault(display,display);
        foreach(var ix in copy.Indexes)
        {
            ix.Id=Ids.New(); ix.Name=Identifiers.Suggest(copy.Name+"_"+ix.Name,design.Tables.SelectMany(t=>t.Indexes).Select(i=>i.Name),"ix");
            ix.FieldIds=ix.FieldIds.Select(id=>ids.GetValueOrDefault(id,id)).ToList();
        }
        design.Tables.Add(copy); return copy;
    }

    public static IEnumerable<string> QueryUses(SystemDesign design, QueryDef q)
    {
        foreach(var r in design.Reports.Where(r=>r.QueryId==q.Id)) yield return $"تقرير: {r}";
        foreach(var s in design.Screens.Concat(design.SavedLayouts).Where(s=>s.AllComponents().Any(c=>c.Prop(PropKeys.QueryId)==q.Id))) yield return $"شاشة أو قالب: {s}";
        foreach(var op in design.ComplexOperations.Where(o=>o.Nodes.Any(n=>n.Kind==OperationKind.Query && n.Reference==q.Id))) yield return $"عملية: {op.Name}";
    }

    public static IEnumerable<string> SourceUses(SystemDesign d, TableDef table, FieldDef? field=null)
    {
        foreach(var q in d.Queries)
        {
            var aliases=q.Joins.Where(j=>d.Table(j.TableId)==table).Select(j=>j.Alias).ToHashSet();
            if(d.Table(q.TableId)==table) aliases.Add("t");
            if(aliases.Count==0) continue;
            if(field==null || q.Joins.Any(j=>j.RelationFieldId==field.Id) || q.Columns.Any(c=>aliases.Contains(c.Alias) && table.Field(c.Field)==field)
                || q.Sort.Any(c=>aliases.Contains(c.Alias) && table.Field(c.Field)==field) || q.Filters.Any(x=>aliases.Contains(x.Key) && References(x.Value,table,field)))
                yield return $"استعلام: {q.Name}";
        }
        foreach(var op in d.ComplexOperations.Where(o=>o.Nodes.Any(n=>d.Table(n.Reference)==table && (field==null || n.Bindings.Keys.Any(k=>table.Field(k)==field))))) yield return $"عملية: {op.Name}";
        foreach(var s in d.Screens)
            if(s.OnLoad.Concat(s.AllComponents().SelectMany(c=>c.Events.Values.SelectMany(a=>a))).Any(a=>d.Table(a.P("TableId"))==table && (field==null || table.Field(a.P("Field")??a.P("FieldId")??"")==field))) yield return $"إجراء: {s}";
    }
    private static bool References(ConditionNode n, TableDef t, FieldDef f) => t.Field(n.Field??"")==f || (n.RightKind==OperandKind.Field && t.Field(n.Value??"")==f) || n.Children.Any(k=>References(k,t,f));

    public static string Dictionary(SystemDesign d)
    {
        var doc=new global::System.Text.StringBuilder("قاموس البيانات — هدهد ٣٦٠\n");
        foreach(var t in d.Tables)
        {
            doc.AppendLine($"\n{t} ({t.Name}) · {t.Fields.Count} حقل · المفتاح: id");
            foreach(var f in t.OrderedFields) doc.AppendLine($"  {f} ({f.Name}) — {FieldTypeInfo.ArabicNames[f.Type]}{(f.Required?" · مطلوب":"")}{(f.Unique?" · فريد":"")}{(f.Type==FieldType.Relation?" ← "+d.Table(f.Settings.RelationTableId):"")}");
            foreach(var i in t.Indexes) doc.AppendLine($"  فهرس {i.Name}: {string.Join("، ",i.FieldIds.Select(id=>t.Field(id)?.Name??id))}");
            doc.AppendLine("  الاستخدام: "+string.Join("، ", DesignOps.TableUsages(d,t).Concat(SourceUses(d,t)).Distinct()));
        }
        foreach(var r in d.Relations) doc.AppendLine($"{r.DisplayName}: {d.Table(r.FromTableId)} ← {d.Table(r.ToTableId)} · {r.Type} · {r.OnDelete}");
        return doc.ToString();
    }
}
