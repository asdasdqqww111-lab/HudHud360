using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>
/// Engine-side dependency analysis for the Unified Design Environment: what depends on
/// each table / field / component, so the environment can show impact before a change and
/// flag broken references after one. Pure read model over the design — no writes.
/// </summary>
public static class DesignDependencyService
{
    public sealed record Dependency(string Kind, string Name);

    /// <summary>Everything in the design that references a given table.</summary>
    public static List<Dependency> TableDependencies(SystemDesign d, TableDef t)
    {
        var result = DesignOps.TableUsages(d, t).Concat(StudioData.SourceUses(d,t)).Select(u => Describe(u)).ToList();
        // fields of this table are also "dependencies" for the environment's drill-down
        foreach (var f in t.OrderedFields) result.Add(new("حقل", $"{f}"));
        foreach (var op in d.ComplexOperations.Where(o=>o.Nodes.Any(n=>n.Kind is OperationKind.Read or OperationKind.Query or OperationKind.Rules or OperationKind.Create or OperationKind.Update or OperationKind.Delete && d.Table(n.Reference)==t)))
            result.Add(new("عملية",op.Name));
        return result.DistinctBy(x => x.Name).ToList();
    }

    /// <summary>Everything that references a given field (forms, reports, rules, workflows, relations, screens).</summary>
    public static List<Dependency> FieldDependencies(SystemDesign d, TableDef t, FieldDef f)
        => DesignOps.FieldUsages(d, t, f).Concat(StudioData.SourceUses(d,t,f)).Select(Describe).DistinctBy(x => x.Name).ToList();

    /// <summary>
    /// Detects design components whose references no longer resolve (broken refs) — the
    /// Unified Environment reports these as warnings, never silently drops them.
    /// </summary>
    public static List<string> BrokenReferences(SystemDesign d)
    {
        var issues = new List<string>();
        foreach (var form in d.Forms)
            if (d.Table(form.TableId) is null) issues.Add($"النموذج «{form}» يشير إلى جدول غير موجود «{form.TableId}».");
        foreach (var rel in d.Relations)
            if (d.Table(rel.FromTableId) is null || d.Table(rel.ToTableId) is null)
                issues.Add($"العلاقة «{rel.DisplayName}» تشير إلى جدول غير موجود.");
        foreach (var t in d.Tables)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Relation))
                if (f.Settings.RelationTableId is not null && d.Table(f.Settings.RelationTableId) is null)
                    issues.Add($"الحقل «{f}» في «{t}» يشير إلى جدول غير موجود «{f.Settings.RelationTableId}».");
        if(!string.IsNullOrWhiteSpace(d.HomeScreenId) && d.Screen(d.HomeScreenId)==null)issues.Add("الشاشة الرئيسية غير موجودة.");
        foreach(var f in d.Forms)
            if(d.Table(f.TableId) is {} table)foreach(var item in f.AllFields.Where(x=>table.Field(x.FieldId)==null))issues.Add($"النموذج «{f}»: الحقل {item.FieldId} مفقود.");
        foreach(var rel in d.Relations)
        {
            if(rel.Type==RelationType.ManyToMany && d.Table(rel.JunctionTableId) is not {IsJunction:true})issues.Add($"العلاقة «{rel.DisplayName}»: جدول الوسيط مفقود.");
            if(rel.Type!=RelationType.ManyToMany && d.Table(rel.ToTableId) is {} child && child.Field(rel.ForeignKeyFieldId??"")?.Settings.RelationTableId!=rel.FromTableId)issues.Add($"العلاقة «{rel.DisplayName}»: المفتاح الأجنبي مفقود أو وجهته غير متطابقة.");
        }
        foreach(var wf in d.Workflows)
        {
            var ids=wf.Steps.Select(x=>x.Id).ToHashSet();
            if(ids.Count!=wf.Steps.Count)issues.Add($"سير العمل «{wf}»: معرّفات مكررة.");
            if(wf.Trigger.TableId is {Length:>0} id && d.Table(id)==null)issues.Add($"سير العمل «{wf}»: مصدر المشغل مفقود.");
            foreach(var e in wf.Steps.SelectMany(x=>Workflow.WorkflowRoutes.Out(wf,x)))if(e.To!=null && !ids.Contains(e.To))issues.Add($"سير العمل «{wf}»: وجهة {e.Caption} مفقودة ({e.To}).");
        }
        foreach(var rule in d.Rules)
        {
            if(d.Table(rule.TableId) is not {} t){issues.Add($"القاعدة «{rule.Name}»: جدول غير موجود.");continue;}
            foreach(var e in rule.Branches.SelectMany(x=>x.Effects).Where(x=>x.Type is RuleEffectType.SetRequired or RuleEffectType.SetValue))
                if(t.Field(e.Target??"")==null)issues.Add($"القاعدة «{rule.Name}»: الحقل {e.Target} غير موجود.");
        }
        foreach(var g in d.BlockGraphs)
        {
            var ids=g.Nodes.Select(n=>n.Id).ToHashSet();
            foreach(var link in g.Links.Where(l=>!ids.Contains(l.FromNodeId)||!ids.Contains(l.ToNodeId)))issues.Add($"الكتل «{g.Name}»: وصلة بلا طرف {link.Id}.");
        }
        foreach(var r in d.Reports.Where(x=>x.QueryId==null && d.Table(x.TableId)==null))issues.Add($"التقرير «{r}»: مصدر البيانات مفقود.");
        void Check(string? id, string name)
        {
            if (!d.ComplexOperations.Any(o=>o.OperationId==id && o.Status==OperationStatus.Published))
                issues.Add($"{name}: العملية المرتبطة مفقودة أو غير منشورة.");
        }
        void Actions(IEnumerable<ActionStep> actions,string owner)
        {
            foreach (var a in actions.Where(a=>a.Type==ActionType.RunComplexOperation)) Check(a.P("OperationId"),owner);
        }
        foreach(var nav in d.Navigation.SelectMany(x=>x.SelfAndDescendants()))
        {
            if(nav.TargetType switch { NavTargetType.Screen=>d.Screen(nav.TargetId)==null, NavTargetType.Report=>d.Report(nav.TargetId)==null,NavTargetType.Form=>d.Form(nav.TargetId)==null,_=>false })
                issues.Add($"التنقل «{nav.Title}»: الوجهة غير موجودة.");
        }
        foreach(var r in d.Reports.Where(x=>x.QueryId!=null))
            if(!d.Queries.Any(q=>q.Id==r.QueryId && q.TableId==r.TableId)) issues.Add($"التقرير «{r}»: الاستعلام مفقود أو تغيّر جدول المصدر.");
        foreach(var q in d.Queries)
            if(d.Table(q.TableId)==null || q.Joins.Any(j=>d.Table(j.TableId)==null)) issues.Add($"الاستعلام «{q.Name}»: جدول المصدر أو الربط مفقود.");
        foreach (var screen in d.Screens.Concat(d.SavedLayouts))
        {
            Actions(screen.OnLoad,screen.Name);
            foreach (var component in screen.AllComponents())
            {
                if(component.Prop(PropKeys.TableId) is {Length:>0} tid && d.Table(tid)==null)issues.Add($"{screen} / {component.Name}: جدول غير موجود.");
                if(component.Prop(PropKeys.FormId) is {Length:>0} fid && d.Form(fid)==null)issues.Add($"{screen} / {component.Name}: نموذج غير موجود.");
                if(component.Prop(PropKeys.QueryId) is {} qid && !d.Queries.Any(q=>q.Id==qid)) issues.Add($"{screen} / {component.Name}: استعلام غير موجود.");
                Actions(component.Events.Values.SelectMany(x=>x),screen.Name);
                if(component.KpiOperation is {} binding) Check(binding.OperationId,screen.Name);
            }
        }
        foreach (var form in d.Forms) Actions(form.AfterSave,form.ToString());
        foreach (var workflow in d.Workflows) Actions(workflow.Steps.SelectMany(s=>s.Actions),workflow.Name);
        foreach (var rule in d.Rules) Actions(rule.Branches.SelectMany(b=>b.Effects).SelectMany(e=>e.Actions),rule.Name);
        foreach (var report in d.Reports) foreach(var col in report.Columns) if(col.Operation is {} b) Check(b.OperationId,report.Name);
        foreach (var q in d.Queries)
        {
            if(q.FilterOperation is {} filter) Check(filter.OperationId,q.Name);
            foreach(var col in q.Columns) if(col.Operation is {} b) Check(b.OperationId,q.Name);
        }
        foreach (var t in d.Tables)
        {
            if (t.BeforeSaveValidation is {} validation) Check(validation.OperationId,t.Name);
            foreach (var f in t.Fields) if(f.BeforeSaveCalculation is {} b) Check(b.OperationId,t.Name+"."+f.Name);
        }
        foreach (var op in d.ComplexOperations.Where(o=>o.Status==OperationStatus.Published))
            foreach (var n in op.Nodes)
            {
                if(n.Kind==OperationKind.Call) Check(n.Reference,op.Name);
                if(n.Kind==OperationKind.Parallel)
                    foreach(var target in n.ParallelOperations.Values) Check(target,op.Name);
                if(n.Kind==OperationKind.Query && d.Queries.Any(q=>q.Id==n.Reference)) continue;
                if(n.Kind is OperationKind.Read or OperationKind.Query or OperationKind.Rules or OperationKind.Create or OperationKind.Update or OperationKind.Delete)
                {
                    var table=d.Table(n.Reference);
                    if(table==null) issues.Add($"العملية «{op.Name}» مرجع بيانات غير موجود: {n}.");
                    else if(n.Bindings.Keys.Any(key=>table.Field(key)==null)) issues.Add($"العملية «{op.Name}» تتضمن حقلاً غير موجود: {n}.");
                }
            }
        return issues.Distinct().ToList();
    }

    private static Dependency Describe(string usage)
    {
        var kind = usage.StartsWith("النموذج", StringComparison.Ordinal) ? "نموذج"
                 : usage.StartsWith("التقرير", StringComparison.Ordinal) ? "تقرير"
                 : usage.StartsWith("القاعدة", StringComparison.Ordinal) ? "قاعدة"
                 : usage.StartsWith("سير العمل", StringComparison.Ordinal) ? "سير عمل"
                 : usage.StartsWith("العلاقة", StringComparison.Ordinal) ? "علاقة"
                 : usage.StartsWith("الشاشة", StringComparison.Ordinal) ? "شاشة"
                 : usage.StartsWith("العنصر", StringComparison.Ordinal) ? "عنصر"
                 : "مكون";
        return new Dependency(kind, usage);
    }
}
