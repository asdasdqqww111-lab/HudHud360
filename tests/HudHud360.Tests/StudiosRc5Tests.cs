using HudHud360.Core.Common;
using HudHud360.Core.Validation;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Engines.Workflow;
using HudHud360.Reporting;

namespace HudHud360.Tests;

public sealed class StudiosRc5Tests
{
    [Fact]
    public void Catalogue_has_stable_ordinals_and_excludes_unimplemented_behaviour()
    {
        Assert.Equal(Enumerable.Range(1,720),FieldLibrary.All.Select(p=>p.Number));
        Assert.Equal(714,FieldLibrary.All.Select(x=>x.Code).Distinct().Count());
        Assert.Equal(30,FieldLibrary.All.Select(x=>x.Group).Distinct().Count());
        Assert.Equal(3,FieldLibrary.All.Select(x=>x.Tier).Distinct().Count());
        Assert.Equal(653,FieldLibrary.Search("").Count());
        Assert.Equal(67,FieldLibrary.All.Count(x=>x.Type==null));
        Assert.Contains(FieldLibrary.Search("إسم"),x=>x.Number==25);
        Assert.Contains(FieldLibrary.Search("ipv٤"),x=>x.Number==558);
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"جدول","Example");
        foreach(var x in FieldLibrary.All.Where(x=>x.Type==null))Assert.Throws<HudHudException>(()=>FieldLibrary.Insert(d,t,x.Number));
        Assert.Single(t.Fields);
    }

    [Fact]
    public void Every_insertable_preset_compiles_to_a_real_design_and_reopens_in_sqlite()
    {
        using var env=new TestEnv();var(info,sys,user)=env.NewSystem();var d=sys.Context.CloneDesign();
        var source=DesignOps.AddTable(d,"الأساس","BaseItems");var tables=new List<string>();
        foreach(var group in FieldLibrary.Search("").GroupBy(x=>x.Category))
        {
            var t=DesignOps.AddTable(d,group.First().Group,"Sample"+group.Key);tables.Add(t.Id);
            foreach(var p in group)
            {
                var result=FieldLibrary.Insert(d,t,p.Number,target:source);
                if(p.Junction){Assert.True(result.Table.IsJunction);Assert.True(result.Table.Indexes.Single().Unique);continue;}
                var f=result.Field!;Assert.Equal(p.Type,f.Type);Assert.Equal(p.Number,f.Clone().Settings.PresetNumber);
                if(f.Type is FieldType.Formula or FieldType.Calculated)f.Settings.Expression="2+3";
                if(p.Number is 6 or 11)f.DefaultValue="ثابت";
            }
        }
        Assert.Empty(DesignValidator.Validate(d));sys.Context.SaveDesign(d,user);env.Close(sys);
        var (opened,_)=env.Open(info.SystemId);var actual=opened.Context.Design;
        Assert.Equal(651,actual.Tables.SelectMany(t=>t.Fields).Count(x=>x.Settings.PresetNumber!=null));
        Assert.Equal(2,actual.Tables.Count(x=>x.IsJunction));
        using var c=opened.Context.Db.Open();
        foreach(var id in tables)
        {
            var table=actual.Table(id)!;using var cmd=c.CreateCommand();cmd.CommandText=$"PRAGMA table_info({Identifiers.Q(table.Name)})";
            using var r=cmd.ExecuteReader();var columns=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            while(r.Read())columns[r.GetString(1)]=r.GetString(2);
            foreach(var f in table.Fields)if(FieldTypeInfo.HasColumn(f.Type))Assert.Equal(FieldTypeInfo.SqliteType(f.Type),columns[f.Name]);else Assert.False(columns.ContainsKey(f.Name));
        }
    }
    private static FieldDef Preset(int n)
    {
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"قيم","TestValues");return FieldLibrary.Insert(d,t,n).Field!;
    }
    [Theory]
    [InlineData(14,"{\"ar\":\"قيمة\"}","{\"ar\":123}")]
    [InlineData(17,"{\"city\":1}","{")]
    [InlineData(18,"<element/>","<!DOCTYPE a><a/>")]
    [InlineData(27,"10000000000000000000000000000000000000000","3.1")]
    [InlineData(29,"123456789012345678901234567890.123456","1e2")]
    [InlineData(32,"1","0")]
    [InlineData(33,"-1","0")]
    [InlineData(37,"0.41","1.1")]
    [InlineData(57,"YER","US1")]
    [InlineData(59,"0.001","0")]
    [InlineData(74,"2024-02-29 / 2024-03-01","2023-02-29 / 2024-03-01")]
    [InlineData(75,"12:01 / 12:55","13:00 / 12:55")]
    [InlineData(77,"١٢","13")]
    [InlineData(80,"4","0")]
    [InlineData(134,"177bec30-97f1-4805-8409-55d626b20390","123")]
    [InlineData(167,"https://example.org","mailto:mail@example.org")]
    [InlineData(187,"-90","90.1")]
    [InlineData(188,"180","-180.1")]
    [InlineData(316,"0045","abcd")]
    [InlineData(327,"5","-1")]
    [InlineData(392,"3.21","4.1")]
    [InlineData(531,"[\"ع\"]","[1]")]
    [InlineData(532,"[1,2.5]","[\"2\"]")]
    [InlineData(533,"[\"2024-02-29\"]","[\"2025-02-29\"]")]
    [InlineData(534,"[true,false]","[1]")]
    [InlineData(535,"[1,4]","[0]")]
    [InlineData(544,"[{\"price\":12}]","[2]")]
    [InlineData(554,"<root/>","<root>")]
    [InlineData(558,"10.0.1.4","10.4")]
    [InlineData(559,"::1","127.0.0.1")]
    [InlineData(560,"A2:03:45:67:89:BA","A2:03:45:67:89-BB")]
    [InlineData(563,"{}","[]")]
    [InlineData(567,"[1.2,-4]","[]")]
    [InlineData(574,"10","11")]
    [InlineData(575,"100","101")]
    [InlineData(720,"{\"k\":4}","42")]
    public void Preset_validation_checks_values(int n,string accepted,string rejected)
    {
        var f=Preset(n);bool Valid(string input){var value=FieldValues.Normalize(f,input,out var err);return err==null && !FieldValues.Validate(f,value).Any();}
        Assert.True(Valid(accepted));Assert.False(Valid(rejected));
    }
    [Fact]
    public void Saved_field_constraints_survive_reopen_and_stale_editors()
    {
        using var env=new TestEnv();var(info,sys,user)=env.NewSystem();var d=sys.Context.CloneDesign();
        var t=DesignOps.AddTable(d,"أجهزة","Devices");var ip=FieldLibrary.Insert(d,t,558).Field!;var docs=FieldLibrary.Insert(d,t,553).Field!;
        var precise=FieldLibrary.Insert(d,t,29).Field!;var mass=FieldLibrary.Insert(d,t,327).Field!;
        ip.Settings.ExcludeSearch=true;ip.Settings.DisableListSort=true;ip.Settings.HideInForms=true;ip.Settings.OmitDefaultReport=true;ip.Settings.ExcludeFilter=true;
        Assert.DoesNotContain(DesignOps.GenerateForm(d,t).AllFields,x=>x.FieldId==ip.Id);
        Assert.DoesNotContain(ReportDataBuilder.DefaultColumns(t),c=>c.Path==ip.Name);
        sys.Context.SaveDesign(d,user);env.Close(sys);
        var(opened,u)=env.Open(info.SystemId);t=opened.Context.Design.Table(t.Id)!;
        Assert.True(t.Field(ip.Id)!.Clone().Settings.ExcludeFilter);Assert.True(t.Field(ip.Id)!.Settings.DisableListSort);
        var values=new Dictionary<string,object?>{{"Name","مكتب"},{ip.Name,"10.2.4.8"},{docs.Name,"{\"count\":4}"},{precise.Name,"12345678901234567890.000000001"},{mass.Name,4.5}};
        long id=opened.Records.Save(u,t,null,values).Id;
        Assert.Empty(opened.Records.List(u,new(){Table=t,SearchText="10.2.4.8"}).Rows);
        Assert.Single(opened.Records.List(u,new(){Table=t,SearchText="مكتب"}).Rows);
        var stale=Json.DeepClone(t);stale.Field(ip.Id)!.Settings.PresetNumber=null;
        Assert.Throws<ValidationFailedException>(()=>opened.Records.Save(u,stale,id,new Dictionary<string,object?>{{ip.Name,"x"}}));
        Assert.Throws<ValidationFailedException>(()=>opened.Records.Save(u,t,id,new Dictionary<string,object?>{{docs.Name,"["}}));
        var stored=opened.Records.Get(u,t,id)!;Assert.Equal(values[ip.Name],stored[ip.Name]);Assert.Equal(values[precise.Name],stored[precise.Name]);Assert.EndsWith(" kg",FieldValues.Display(mass,stored[mass.Name]));
    }
    [Fact]
    public void Empty_json_array_roundtrips_without_changing_legacy_empty_choices()
    {
        var field=Preset(532);field.Required=true;
        var value=FieldValues.Normalize(field,"[]",out var error);
        Assert.Null(error);Assert.Equal("[]",value);Assert.Empty(FieldValues.Validate(field,value));Assert.Equal("[]",FieldValues.Display(field,value));
        Assert.Null(FieldValues.Normalize(Preset(100),"[]",out _));
    }
    [Fact]
    public void Attachment_and_selection_constraints_are_configured()
    {
        Assert.Equal([".pdf"],Preset(199).Settings.AllowedExtensions);Assert.Contains(".xlsx",Preset(201).Settings.AllowedExtensions);
        var status=Preset(283);Assert.Contains("مدفوع",status.Settings.Choices);Assert.Null(FieldValues.Normalize(status,"غير معروف",out var err));Assert.NotNull(err);
        Assert.Null(FieldValues.Normalize(Preset(100),"[",out err));Assert.NotNull(err);
    }
    [Fact]
    public void Layer_transfer_preserves_offsets_and_rejects_self_or_locked_nodes()
    {
        var s=new ScreenDef{Layout=LayoutMode.Absolute};var a=new ComponentDef{X=80,Y=65};var b=new ComponentDef{X=25,Y=10};s.Components.AddRange([a,b]);
        var layer=StudioCanvas.Wrap(s,[a],"أ");b.Locked=true;Assert.Throws<HudHudException>(()=>StudioCanvas.MoveToLayer(s,layer,[b]));b.Locked=false;
        Assert.Throws<HudHudException>(()=>StudioCanvas.MoveToLayer(s,layer,[layer]));StudioCanvas.MoveToLayer(s,layer,[b]);Assert.Equal(80,a.X+layer.X);
        StudioCanvas.Unwrap(s,layer);Assert.Equal(65,a.Y);Assert.Equal(25,b.X);Assert.Equal(10,b.Y);
    }
    [Theory]
    [InlineData(WorkflowStepType.Approval)]
    [InlineData(WorkflowStepType.Condition)]
    public void Graph_decisions_match_the_engine_and_negative_defaults_to_stop(WorkflowStepType kind)
    {
        var a=new WorkflowStep{Type=kind};var b=new WorkflowStep{Type=WorkflowStepType.End};var c=new WorkflowStep{Type=WorkflowStepType.Notify};var wf=new WorkflowDef{Steps=[a,b,c]};
        Assert.Null(WorkflowRoutes.Resolve(wf,a,false));Assert.Equal(b.Id,WorkflowRoutes.Resolve(wf,a));Assert.DoesNotContain(c.Id,WorkflowRoutes.Reachable(wf));
        a.FalseStepId=c.Id;c.NextStepId=a.Id;Assert.Equal(3,WorkflowRoutes.Reachable(wf).Count);Assert.Equal(c.Id,WorkflowRoutes.Out(wf,a).Single(x=>x.Decision==false).To);
        a.NextStepId=c.Id;Assert.Equal(c.Id,WorkflowRoutes.Resolve(wf,a));a.TrueStepId=b.Id;Assert.Equal(b.Id,WorkflowRoutes.Resolve(wf,a));
        Assert.Empty(WorkflowRoutes.Out(wf,b));a.FalseStepId="missing";Assert.Single(DesignDependencyService.BrokenReferences(new(){Workflows=[wf]}));
    }
    [Fact]
    public void Design_scan_finds_deleted_form_fields_and_disconnected_rule_targets()
    {
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"إدارة","Departments");DesignOps.GenerateForm(d,t);
        d.Rules.Add(new(){TableId=t.Id,Branches=[new(){Effects=[new(){Type=RuleEffectType.SetRequired,Target="Name"}]}]});
        Assert.Empty(DesignDependencyService.BrokenReferences(d));t.Fields.Clear();Assert.Equal(2,DesignDependencyService.BrokenReferences(d).Count);
    }
}
