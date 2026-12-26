using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Workflow;

public sealed record Route(string From,string? To,bool? Decision,string Caption);
public static class WorkflowRoutes
{
    public static bool Branch(WorkflowStep step)=>step.Type is WorkflowStepType.Condition or WorkflowStepType.Approval;
    public static string? Resolve(WorkflowDef flow,WorkflowStep step,bool yes=true)
    {
        if(step.Type==WorkflowStepType.End)return null;
        if(Branch(step))
        {
            if(!yes)return step.FalseStepId;
            if(step.TrueStepId!=null)return step.TrueStepId;
        }
        if(step.NextStepId!=null)return step.NextStepId;
        var i=flow.Steps.IndexOf(step);
        return i>=0 && i+1<flow.Steps.Count?flow.Steps[i+1].Id:null;
    }
    public static IEnumerable<Route> Out(WorkflowDef flow,WorkflowStep step)
    {
        if(step.Type==WorkflowStepType.End)yield break;
        if(Branch(step))
        {
            yield return new(step.Id,Resolve(flow,step),true,step.Type==WorkflowStepType.Condition?"نعم":"اعتماد");
            yield return new(step.Id,Resolve(flow,step,false),false,step.Type==WorkflowStepType.Condition?"لا":"رفض / إرجاع");
        }
        else yield return new(step.Id,Resolve(flow,step),null,"التالي");
    }
    public static HashSet<string> Reachable(WorkflowDef flow)
    {
        var visited=new HashSet<string>();
        if(flow.Steps.Count==0)return visited;
        var index=flow.Steps.ToLookup(s=>s.Id);var queue=new Queue<WorkflowStep>();queue.Enqueue(flow.Steps[0]);
        while(queue.TryDequeue(out var node))
        {
            if(!visited.Add(node.Id))continue;
            foreach(var r in Out(flow,node))if(r.To is {} id && index[id].FirstOrDefault() is {} to)queue.Enqueue(to);
        }
        return visited;
    }
}
