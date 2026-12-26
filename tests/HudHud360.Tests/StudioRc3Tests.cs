using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Reporting;
using HudHud360.Security;

namespace HudHud360.Tests;

public sealed class StudioRc3Tests
{
    [Fact]
    public void Diagnostics_detect_missing_query_widget_and_navigation_targets()
    {
        var d=new SystemDesign(); var t=DesignOps.AddTable(d,"المنتجات","Products");
        var s=new ScreenDef{Name="Main"};d.Screens.Add(s);var q=new QueryDef{TableId=t.Id,Name="نتائج",Columns=[new(){Field="Name"}]};
        s.Components.Add(new(){Type=ComponentType.DataGrid,Name="Results",Props={[PropKeys.QueryId]=q.Id}});
        d.Navigation.Add(new(){TargetType=NavTargetType.Screen,TargetId="missing",Title="الرئيسية"});
        d.Reports.Add(new(){TableId=t.Id,QueryId=q.Id,Name="Grouped"});
        Assert.Equal(3,DesignDependencyService.BrokenReferences(d).Count);
        d.Navigation[0].TargetId=s.Id; d.Queries.Add(q);Assert.Empty(DesignDependencyService.BrokenReferences(d));
        Assert.Contains(DesignDependencyService.FieldDependencies(d,t,t.Field("Name")!),dep=>dep.Name.Contains(q.Name));
    }
    [Fact]
    public void Copy_schema_remaps_indexes_and_retains_original_data()
    {
        using var env=new TestEnv(); var (_,sys,user)=env.NewSystem(); var t=TestEnv.AddCustomers(sys,user);
        sys.Records.Save(user,t,null,new Dictionary<string,object?>{{"Name","الأصل"}});
        var d=sys.Context.CloneDesign(); t=d.Table(t.Id)!; t.DisplayFieldId=t.Field("Name")!.Id;
        t.Indexes.Add(new(){Name="ix_balance",FieldIds=[t.Field("Balance")!.Id]});
        var copy=StudioData.CopyTable(d,t,"نسخة");
        Assert.NotEqual(t.Id,copy.Id); Assert.NotEqual(t.DisplayFieldId,copy.DisplayFieldId);
        Assert.Equal(copy.Field("Balance")!.Id,Assert.Single(copy.Indexes[0].FieldIds));
        Assert.Contains(copy.Name,StudioData.Dictionary(d)); sys.Context.SaveDesign(d,user);
        Assert.Single(sys.Records.List(user,new(){Table=sys.Context.Design.Table(t.Id)!}).Rows);
        Assert.Empty(sys.Records.List(user,new(){Table=sys.Context.Design.Table(copy.Id)!}).Rows);
    }
    [Fact]
    public void Manual_position_reserves_auto_layout_cell()
    {
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"ألف","First");t.DiagramX=24;t.DiagramY=24;
        DesignOps.AddTable(d,"باء","Second"); var cards=ErdLayout.Layout(Json.DeepClone(d));
        Assert.Equal(2,cards.Count);Assert.Single(cards,x=>x.X==24 && x.Y==24);
        Assert.True(Math.Abs(cards[0].X-cards[1].X)>=cards[0].Width || Math.Abs(cards[0].Y-cards[1].Y)>=cards[0].Height);
    }
    [Fact]
    public void Screen_layers_round_trip_without_drift_and_reject_locked_children()
    {
        var a=new ComponentDef{Name="First",X=75,Y=39};var b=new ComponentDef{Name="Second",X=15,Y=124,Locked=true};
        var s=new ScreenDef{Components=[a,b]}; Assert.Throws<HudHudException>(()=>StudioCanvas.Wrap(s,[a,b],"مرفوض"));
        b.Locked=false;var layer=StudioCanvas.Wrap(s,[a,b],"الأرقام");s=Json.DeepClone(s);
        var saved=s.FindComponent(layer.Id)!;Assert.True(saved.PropBool(PropKeys.Layer));saved.X+=10;StudioCanvas.Unwrap(s,saved);
        Assert.Equal(2,s.Components.Count);Assert.Equal(85,s.FindComponent(a.Id)!.X);Assert.Equal(124,s.FindComponent(b.Id)!.Y);
    }
    [Fact]
    public void Copy_card_preserves_internal_targets_without_reusing_ids()
    {
        var d=new SystemDesign(); var t=DesignOps.AddTable(d,"أسماء","Names");var s=new ScreenDef();
        var card=StudioCanvas.AddCard(d,s,3,"بحث",t);var clone=Json.DeepClone(card);StudioCanvas.Reidentify(s,[clone]);
        Assert.NotEqual(card.Id,clone.Id);Assert.NotEqual(card.Children[0].Name,clone.Children[0].Name);
        Assert.Equal(clone.Children[0].Name,clone.Children[1].Prop(PropKeys.TargetComponent));
        Assert.Equal(t.Id,clone.Children[0].Prop(PropKeys.TableId));
    }
    [Fact]
    public void Form_sync_is_idempotent_and_skips_secret_fields()
    {
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"أسماء","Names");DesignOps.AddField(d,t,"سري",FieldType.Secret,name:"Pin");
        var f=new FormDef{TableId=t.Id};Assert.True(StudioCanvas.Sync(f,t)>0); Assert.Equal(0,StudioCanvas.Sync(f,t));
        Assert.DoesNotContain(f.AllFields,x=>x.FieldId==t.Field("Pin")!.Id);
    }
    [Fact]
    public void Query_grid_report_navigation_and_rows_survive_real_reopen()
    {
        using var env=new TestEnv();var (info,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        sys.Records.Save(u,t,null,new Dictionary<string,object?>{{"Name","فهد"},{"Balance",77}});
        var d=sys.Context.CloneDesign();var q=new QueryDef{Name="الأرصدة",TableId=t.Id,Columns=[new(){Field="Balance",Aggregate=QueryAggregate.Sum,Caption="الإجمالي"}]};
        d.Queries.Add(q);var rep=new ReportDef{Title="تقرير",Name="BalanceReport",TableId=t.Id,QueryId=q.Id};d.Reports.Add(rep);
        var s=new ScreenDef{Kind=ScreenKind.Dashboard,Name="SummaryPage",Title="ملخص"}; d.Screens.Add(s);
        var grid=new ComponentDef{Name="Results",Type=ComponentType.DataGrid,Props={[PropKeys.QueryId]=q.Id}};s.Components.Add(grid);
        StudioCanvas.Wrap(s,[grid],"بيانات"); StudioCanvas.AddCard(d,s,4,"إدخال",d.Table(t.Id));
        d.Navigation.Add(new NavItem{TargetId=s.Id,OpenMode="dialog",Title="عرض"});
        Assert.Equal(2,StudioData.QueryUses(d,q).Count()); Assert.NotEmpty(StudioData.SourceUses(d,d.Table(t.Id)!,d.Table(t.Id)!.Field("Balance")));
        sys.Context.SaveDesign(d,u);env.Close(sys);var (opened,user)=env.Open(info.SystemId);var design=opened.Context.Design;
        Assert.Equal("dialog",design.Navigation.Single(n=>n.TargetId==s.Id).OpenMode);
        Assert.Equal(q.Id,design.Screen(s.Id)!.FindComponent(grid.Id)!.Prop(PropKeys.QueryId));
        Assert.Contains(design.Screen(s.Id)!.AllComponents(),c=>c.Type==ComponentType.Form && design.Form(c.Prop(PropKeys.FormId))!=null);
        var data=ReportDataBuilder.Build(opened,user,design.Report(rep.Id)!);Assert.Equal(77m,Convert.ToDecimal(Assert.Single(data.Groups[0].Raw)[0]));
        var file=Path.Combine(env.Root,"query.pdf");opened.Exporter!.ExportReport(user,rep.Id,"pdf",file);
        Assert.Equal("%PDF",System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(file),0,4));
    }
    [Fact]
    public void Query_pages_obey_limit_and_never_repeat_ties()
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        foreach(int i in Enumerable.Range(1,6))sys.Records.Save(u,t,null,new Dictionary<string,object?>{{"Name",$"عميل {i}"},{"Balance",5}});
        var q=new QueryDef{TableId=t.Id,Columns=[new(){Field="Name"}],Sort=[new(){Field="Balance"}],Limit=5};
        var a=sys.Queries.RunPage(u,q,0,3);var b=sys.Queries.RunPage(u,q,3,3);
        Assert.True(a.Truncated);Assert.True(b.Truncated);Assert.Equal(5,a.Rows.Concat(b.Rows).Select(x=>x[0]).Distinct().Count());
        Assert.Throws<HudHudException>(()=>sys.Queries.RunPage(u,q,5,1));Assert.Throws<HudHudException>(()=>sys.Queries.RunPage(u,q,-1,1));
    }
    [Fact]
    public void Having_uses_independent_bounds_and_rejects_ambiguous_output()
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        foreach(int i in new[]{1,4,9})sys.Records.Save(u,t,null,new Dictionary<string,object?>{{"Name",$"عميل {i}"},{"Balance",i}});
        var q=new QueryDef{TableId=t.Id,Columns=[new(){Field="Name"},new(){Field="Balance",Aggregate=QueryAggregate.Sum}],
            Having=ConditionNode.All(ConditionNode.Compare("Balance",CompareOp.GreaterThan,"2"),ConditionNode.Compare("Balance",CompareOp.LessThan,"8"))};
        var result=sys.Queries.Run(u,q);Assert.Equal(4m,Convert.ToDecimal(Assert.Single(result.Rows)[1]));
        q.Columns.Add(new(){Field="Balance",Aggregate=QueryAggregate.Avg});Assert.Throws<HudHudException>(()=>sys.Queries.Run(u,q));
    }
    [Fact]
    public void Report_refuses_partial_data_or_unapplied_filters()
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        foreach(var name in new[]{"أحمد","سلطان"})sys.Records.Save(u,t,null,new Dictionary<string,object?>{{"Name",name}});
        var d=sys.Context.CloneDesign();var q=new QueryDef{TableId=t.Id,Name="الأسماء",Limit=1,Columns=[new(){Field="Name"}]};d.Queries.Add(q);sys.Context.SaveDesign(d,u);
        var rep=new ReportDef{TableId=t.Id,QueryId=q.Id};Assert.Throws<HudHudException>(()=>ReportDataBuilder.Build(sys,u,rep));
        Assert.Throws<HudHudException>(()=>ReportDataBuilder.Build(sys,u,rep,ConditionNode.Compare("Name",CompareOp.Equals,"أحمد")));
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void Joined_report_checks_each_output_permission(bool export)
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);var d=sys.Context.CloneDesign();
        var o=DesignOps.AddTable(d,"الطلبات","Orders");var f=DesignOps.AddField(d,o,"عميل",FieldType.Relation,name:"Customer"); f.Settings.RelationTableId=t.Id;
        var q=new QueryDef{TableId=o.Id,Name="تجميعي",Joins=[new(){TableId=t.Id,Alias="cust",RelationFieldId=f.Id}],Columns=[new(){Alias="cust",Field="Name"}]};
        d.Queries.Add(q);sys.Context.SaveDesign(d,u);var rep=new ReportDef{TableId=o.Id,QueryId=q.Id};var role=new RoleDef();
        role.Permissions.Tables[o.Id]=new(){Permissions=TablePermission.All};role.Permissions.Tables[t.Id]=new(){Permissions=TablePermission.View|(export?TablePermission.Print:TablePermission.Export)};
        var viewer=new UserSession(new(){UserName="viewer"},[role]);Assert.Throws<PermissionDeniedException>(()=>ReportDataBuilder.Build(sys,viewer,rep,exporting:export));
        Assert.NotNull(ReportDataBuilder.Build(sys,viewer,rep,exporting:!export));
    }
    [Fact]
    public void Dry_run_identifies_errors_even_in_skipped_rule_branches()
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        var rule=new RuleDef{TableId=t.Id,Branches=[new(){Condition=ConditionNode.Compare("Name",CompareOp.Equals,"X"),Effects=[new(){Type=RuleEffectType.SetValue,Target="Balance",Value="=2+"}]},new(){Effects=[new(){Type=RuleEffectType.ShowMessage,Message="بديل"}]}]};
        var sample=new Dictionary<string,object?>{{"Name","Y"}};Assert.NotEmpty(sys.Rules.Test(rule,t,sample,u).Errors);
        rule.Branches[0].Effects[0].Value="=2+3";var result=sys.Rules.Test(rule,t,sample,u);Assert.Equal("بديل",Assert.Single(result.Messages));Assert.Contains(result.Trace,x=>x.Contains("لم يتحقق"));
    }
    [Fact]
    public void Workflow_dry_run_rejects_bad_links_and_stops_before_unmatched_trigger()
    {
        using var env=new TestEnv();var (_,sys,u)=env.NewSystem();var t=TestEnv.AddCustomers(sys,u);
        var step=new WorkflowStep{Name="تنفيذ",NextStepId="absent"};var wf=new WorkflowDef{Trigger=new(){TableId=t.Id},Steps=[step]};
        var values=new Dictionary<string,object?>{{"Name","سالم"}};Assert.Contains(sys.Workflows.Test(wf,t,values),x=>x.Contains("مفقودة"));
        step.NextStepId=step.Id;Assert.Contains(sys.Workflows.Test(wf,t,values),x=>x.Contains("حلقة"));
        wf.Trigger.Condition=ConditionNode.Compare("Name",CompareOp.Equals,"ندى");Assert.Contains("غير متحقق",Assert.Single(sys.Workflows.Test(wf,t,values)));
        Assert.Empty(sys.Workflows.Runs());
    }
    [Fact]
    public void Block_validation_warns_for_unreachable_flow_and_rejects_duplicate_ids()
    {
        using var env=new TestEnv();var (_,sys,_)=env.NewSystem();var node=new BlockNode{BlockId="notify.send"};var g=new BlockGraph{Nodes=[new(){BlockId="auto.start"},node]};
        Assert.Contains(sys.Blocks.Validate(g),x=>x.NodeId==node.Id && !x.IsError && x.Message.Contains("مسار"));
        node.Id=g.Nodes[0].Id;Assert.Contains(sys.Blocks.Validate(g),x=>x.IsError && x.Message.Contains("مكررة"));
    }
}
