using HudHud360.Core.Common;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.Actions;
using HudHud360.Engines.Design;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Versioning;
using HudHud360.Security;

namespace HudHud360.Tests;

public sealed class OperationIntegrationTests
{
    [Fact]
    public async Task Library_executes_every_template_on_an_isolated_system()
    {
        using var env = new TestEnv();
        var (_, sys, admin) = env.NewSystem();
        var customers = TestEnv.AddCustomers(sys,admin);
        var d=sys.Context.CloneDesign();
        var vendors=DesignOps.AddTable(d,"الموردون","Vendors");
        sys.Context.SaveDesign(d,admin);
        var a=sys.Records.Save(admin,customers,null,new Dictionary<string,object?>{{"Name","old"}}).Id;
        var b=sys.Records.Save(admin,vendors,null,new Dictionary<string,object?>{{"Name","old"}}).Id;
        var library=OperationTemplates.Create();
        Assert.Equal(18,library.Count);
        Assert.Empty(library.Select(o=>o.OperationId).Intersect(OperationTemplates.Create().Select(o=>o.OperationId)));
        Assert.All(library,op=>Assert.Equal(OperationStatus.Draft,op.Status));
        var multi=library[9];
        Assert.Throws<HudHudException>(()=>sys.Operations.Validate(multi));
        var writes=multi.Nodes.Where(n=>n.Kind==OperationKind.Update).ToList();
        writes[0].Reference=customers.Id;writes[0].Bindings=new(){["Name"]="[FirstValue]"};
        writes[1].Reference=vendors.Id;writes[1].Bindings=new(){["Name"]="[SecondValue]"};
        async Task<object?> Run(int i,params object?[] values)
        {
            var op=Json.DeepClone(library[i]);
            var args=op.Variables.Zip(values,(v,x)=>(v.Name,x)).ToDictionary(p=>p.Name,p=>p.x);
            return (await sys.Operations.PreviewAsync(admin,op,args)).Outputs["Result"];
        }
        Assert.Equal(207m,await Run(0,2m,100m,10m,15m));
        Assert.Equal(105m,await Run(1,100,10,5));
        Assert.Equal(207m,await Run(2,200,10,15));
        Assert.Equal(9m,await Run(3,5,7,3));
        Assert.Equal(3m,await Run(4,10,7));
        Assert.Equal(15m,await Run(5,(object)new int[]{10,20}));
        Assert.Equal(true,await Run(6,"user@example.org"));
        Assert.Equal(true,await Run(7,4,1,5));
        Assert.Equal(false,await Run(8,new Dictionary<string,object?>{{"Amount",3}},new Dictionary<string,object?>{{"Amount",4}}));
        Assert.Equal(true,await Run(9,"req-1",a,"changed",b,"changed"));
        Assert.Equal("old",sys.Records.Get(admin,customers,a)!["Name"]);
        Assert.Equal("old",sys.Records.Get(admin,vendors,b)!["Name"]);
        Assert.Equal(new object?[]{6m,8m},Assert.IsType<List<object?>>(await Run(10,new[]{2,3,4},3,2)));
        Assert.Equal(50m,await Run(11,25,50));
        Assert.Equal(70m,await Run(12,100,20,10));
        Assert.Equal(4m,await Run(13,8,2,7));
        Assert.Equal(7m,await Run(13,8,0,7));
        Assert.Equal(new DateTime(2028,2,29),await Run(14,"2028-02-28",1));
        Assert.Equal(2m,await Run(15,"2028-02-28","2028-03-01"));
        Assert.Equal(50m,await Run(16,10,10,5,6));
        Assert.Equal(15m,await Run(17,35,20));
    }

    [Fact]
    public async Task Action_maps_parameters_and_carries_outputs_without_exposing_protected_fields()
    {
        using var env=new TestEnv();var (_,sys,admin)=env.NewSystem();
        var t=TestEnv.AddCustomers(sys,admin);
        var op=OperationTemplates.Create()[0]; op.Status=OperationStatus.Published;
        var d=sys.Context.CloneDesign();d.ComplexOperations.Add(op);sys.Context.SaveDesign(d,admin);
        var action=new ActionStep{Type=ActionType.RunComplexOperation,Params=new(){["OperationId"]=op.OperationId,["Args"]="Quantity = [Q]\nUnitPrice = [Balance]",["Variable"]="Sale"}};
        var context=new ActionContext{Session=admin,Table=t,Record=new(){["Balance"]=5m,["Pin"]="sensitive"}, Variables=new(){["Q"]=3}};
        var r=await sys.Actions.ExecuteAsync([action,new(){Type=ActionType.Validate,Params=new(){["Expression"]="[SaleResult] = 15"}}],context);
        Assert.True(r.Success,r.Error);Assert.Equal(15m,context.Variables["SaleResult"]);
        action.Params["Args"]="Quantity=2\nUnitPrice=LEN([Pin])";
        Assert.False((await sys.Actions.ExecuteAsync([action],context)).Success);
        var role=new RoleDef{Permissions=new PermissionSet{System=SystemPermission.Run}};
        role.Permissions.Actions[UserSession.ActionKeys.Operation(op.OperationId)]=false;
        var user=new UserSession(new UserAccount(),[role]);action.StopOnError=false;
        var denied=await sys.Actions.ExecuteAsync([action],new(){Session=user});
        Assert.False(denied.Success);Assert.True(denied.PermissionDenied);
    }

    [Fact]
    public void Workflow_carries_results_and_retains_actor_rights_and_design_health()
    {
        using var env=new TestEnv();var (_,sys,admin)=env.NewSystem();
        var op=OperationTemplates.Create()[17]; op.Status=OperationStatus.Published;
        var wf=new WorkflowDef{Name="تحقق",Trigger=new(){Type=WorkflowTriggerType.Manual},Steps=[
            new(){Type=WorkflowStepType.Action,Actions=[new(){Type=ActionType.RunComplexOperation,Params=new(){["OperationId"]=op.OperationId,["Args"]="Amount=30\nPaid=12"}}]},
            new(){Type=WorkflowStepType.Action,Actions=[new(){Type=ActionType.Validate,Params=new(){["Expression"]="[Result]=18"}}]}]};
        var d=sys.Context.CloneDesign();d.Workflows.Add(wf);Assert.NotEmpty(DesignDependencyService.BrokenReferences(d));
        d.ComplexOperations.Add(op);Assert.Empty(DesignDependencyService.BrokenReferences(d));
        Assert.Contains(VersionService.Compare(sys.Context.Design,d),v=>v.Area=="العمليات المعقدة");
        sys.Context.SaveDesign(d,admin);
        string Run(UserSession actor)=>sys.Workflows.GetRun(sys.Workflows.StartManual(wf,null,null,actor)!.Value)!.Status;
        Assert.Equal("Completed",Run(admin));
        var role=new RoleDef{Permissions=new PermissionSet{System=SystemPermission.Run}};
        role.Permissions.Actions[UserSession.ActionKeys.Operation(op.OperationId)]=false;
        Assert.Equal("Failed",Run(new UserSession(new UserAccount(),[role])));
    }
}
