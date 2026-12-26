using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Operations;
using HudHud360.Security;

namespace HudHud360.Engines.Actions;

public sealed partial class ActionEngine
{
    private async Task<(bool,string)> ExecuteOperationAsync(ActionStep step, ActionContext ctx)
    {
        var id = step.P("OperationId") ?? throw new HudHudException(ErrorCategory.Validation,"اختر العملية المنشورة.");
        var s = ctx.Session;
        s.DemandAction(UserSession.ActionKeys.Operation(id),"العملية المعقدة");
        var op = sys.Context.Design.ComplexOperations.FirstOrDefault(o=>o.OperationId==id && o.Status==OperationStatus.Published)
            ?? throw new HudHudException(ErrorCategory.NotFound,"العملية غير موجودة أو غير منشورة.");
        var scope = new Dictionary<string,object?>(ctx.Variables,StringComparer.OrdinalIgnoreCase)
        {
            ["$recordId"]=ctx.RecordId, ["$selectedCount"]=ctx.SelectedIds.Count
        };
        if(ctx.Table != null)
        {
            var table = sys.Records.Table(ctx.Table.Id);
            s.Demand(table.Id,TablePermission.View,table.ToString());
            if(ctx.RecordId is > 0 && sys.Records.Get(s,table,ctx.RecordId.Value) is null)
                throw s.Deny("السجل غير متاح للعملية.");
            foreach(var field in table.Fields)
            {
                if(!ComplexOperationsEngine.ProjectionField(field) || s.FieldAccessFor(table.Id,field.Id)==FieldAccess.Hidden) continue;
                if(ctx.Record.TryGetValue(field.Name,out var value))
                {
                    scope[field.Name]=value; scope[field.Id]=value;
                    if(!string.IsNullOrWhiteSpace(field.DisplayName)) scope.TryAdd(field.DisplayName,value);
                }
            }
        }
        var args=new Dictionary<string,object?>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in (step.P("Args")??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            int split=line.IndexOf('=');
            if(split<1) throw new HudHudException(ErrorCategory.Validation,"أدخل اسم المدخل = تعبير في كل سطر.");
            var expression = line[(split+1)..].Trim().TrimStart('=').Trim();
            if(!args.TryAdd(line[..split].Trim(),HudHudExpressionLanguage.Evaluate(expression,scope,s.UserName,s.RoleNames)))
                throw new HudHudException(ErrorCategory.Validation,"تكرر اسم مدخل العملية.");
        }
        foreach(var input in op.Variables.Where(v=>v.Scope is OperationScope.Input or OperationScope.Field))
            if(scope.TryGetValue(input.Name,out var value)) args.TryAdd(input.Name,value);
        var result = await sys.Operations.RunAsync(s,id,args).ConfigureAwait(false);
        var prefix = step.P("Variable") ?? "";
        foreach(var pair in result.Outputs) ctx.Variables[prefix+pair.Key]=pair.Value;
        if(ctx.Host!=null)
        {
            if(step.P("Refresh")=="true") await ctx.Host.RefreshAsync(null).ConfigureAwait(false);
            if(step.P("ShowResult")=="true") await ctx.Host.ShowMessageAsync(op.Name,Json.Serialize(result.Outputs)).ConfigureAwait(false);
        }
        return (true,$"تم تنفيذ {op.Name} — {result.Trace.Count} خطوة");
    }
}
