using HudHud360.Core.Common;
using HudHud360.Core.Ui;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using HudHud360.Security;

namespace HudHud360.Tests;

public sealed class ScreenRc4Tests
{
    [Fact]
    public void Catalog_has_unique_ids_and_every_native_type()
    {
        Assert.Equal(ScreenCatalog.All.Count,ScreenCatalog.ById.Count);
        Assert.Equal(StudioCanvas.Cards.Length,ScreenCatalog.CardIds.Length);
        Assert.Equal(StudioCanvas.Cards.Length-1,ScreenCatalog.All.Count(x=>x.CardIndex!=null));
        foreach(var t in Enum.GetValues<ComponentType>()){
            Assert.True(ComponentInfo.ArabicNames.ContainsKey(t));Assert.Contains(ScreenCatalog.All,item=>item.Type==t);
            var (w,h)=ComponentInfo.DefaultSize(t);Assert.True(w>0&&h>0);
        }
        foreach(var tool in ScreenCatalog.All){
            Assert.True(Identifiers.IsValid(tool.Id),tool.Id);Assert.False(string.IsNullOrWhiteSpace(tool.Title));
            var c=new ComponentDef{Type=tool.Type};tool.Apply(c);var again=Json.DeepClone(c);Assert.Equal(tool.Id,again.Prop("ToolId"));
            Assert.Equal(tool.Type,again.Type);Assert.True(tool.Matches(tool.Id.ToLowerInvariant()));
        }
    }
    [Theory]
    [InlineData("نَجْمَة","ShapeStar")][InlineData("اسـهم",null)][InlineData("الشكل الخماسي",null)][InlineData("ضريبة","CalcTax")]
    [InlineData("shape star","ShapeStar")][InlineData("بطاقة استعلام","CardQuery")][InlineData("بحث قائمة","SearchableComboBox")]
    public void Arabic_and_technical_search(string search,string? id)
    {
        var result=ScreenCatalog.All.Where(x=>x.Matches(search)).ToList();if(id==null)Assert.Empty(result);else Assert.Contains(result,x=>x.Id==id);
    }
    [Fact]
    public void Recent_order_and_favorite_preferences_survive_layout_reload()
    {
        using var env=new TestEnv();var folder=Path.Combine(env.Root,"Layout");var store=new LayoutStore(folder);
        var list=ScreenCatalog.All.Take(20).Select((x,i)=>(x.Id,Rank:(double)i)).ToArray();
        var recent=ScreenCatalog.Recent([..list,("stale",40),(list[^1].Id,21)]);Assert.Equal(12,recent.Length);Assert.Equal(list[^1].Id,recent[0]);Assert.Equal(12,recent.Distinct().Count());
        store.SetValue("studio-demo","studio.screens/test/favorite/ShapeStar",1);store.Save("studio-demo");
        Assert.Equal(1,new LayoutStore(folder).GetValue("studio-demo","studio.screens/test/favorite/ShapeStar"));
    }
    [Fact]
    public void Shape_presets_are_distinct_and_persist_orientation_and_style()
    {
        Assert.Equal(30,WidgetMath.Shapes.Count);Assert.Equal(30,WidgetMath.Shapes.Select(s=>s.Path).Distinct().Count());
        foreach(var sh in WidgetMath.Shapes){var def=new ComponentDef{Type=ComponentType.Shape};ScreenCatalog.ById["Shape"+sh.Key].Apply(def);
            def.Props["Angle"]="45";def.Props["Stroke"]="#445566";def.Props["Dashed"]="true";var clone=Json.DeepClone(def);
            Assert.Equal(sh.Key,WidgetMath.Shape(clone).Key);Assert.True(clone.PropBool("Dashed"));Assert.Equal(45,WidgetMath.Finite(clone,"Angle",0,-360,360));}
        var unknown=new ComponentDef{Props={["ShapeKind"]="unknown"}};Assert.Equal("Rectangle",WidgetMath.Shape(unknown).Key);
    }
    [Theory]
    [InlineData("Sum",200,10,210)][InlineData("Difference",200,10,190)][InlineData("Product",200,10,2000)][InlineData("Divide",200,10,20)]
    [InlineData("Tax",200,15,230)][InlineData("Discount",200,15,170)][InlineData("Percent",200,15,30)]
    public void Arithmetic(string mode,int x,int y,int expected)=>Assert.Equal((decimal)expected,WidgetMath.Calculate(mode,x,y));
    [Fact]
    public void Invalid_arithmetic_returns_no_value()
    {
        Assert.Null(WidgetMath.Calculate("Tax",10,-1));Assert.Null(WidgetMath.Calculate("Discount",10,101));Assert.Null(WidgetMath.Calculate("Divide",10,0));
        Assert.Null(WidgetMath.Calculate("Product",decimal.MaxValue,2));Assert.Null(WidgetMath.Calculate("unknown",1,1));
    }
    [Fact]
    public void Meter_and_slider_guard_nonfinite_and_out_of_range_inputs()
    {
        var c=new ComponentDef{Props={["Step"]="Infinity",[PropKeys.Minimum]="-5",[PropKeys.Maximum]="5"}};
        Assert.Equal((-5d,5d,1d),WidgetMath.Limits(c));Assert.Equal(.5,WidgetMath.Fraction(0,-5,5));
        Assert.Equal(0,WidgetMath.Fraction(-8,-5,5));Assert.Equal(1,WidgetMath.Fraction(8,-5,5));
        c.Props[PropKeys.Maximum]="-5";Assert.Throws<HudHudException>(()=>WidgetMath.Limits(c));
    }
    [Fact]
    public void Dates_and_duration_do_not_wrap_after_one_day()
    {
        Assert.Equal("25:01:01",WidgetMath.TimeText(90061));Assert.Equal("00:00:00",WidgetMath.TimeText(0));
        Assert.Equal("2026-12-20",WidgetMath.FormatClock(new DateTime(2026,12,20),"Date"));
    }
    [Fact]
    public void All_card_types_and_tools_round_trip_through_stored_system()
    {
        using var env=new TestEnv();var (info,sys,admin)=env.NewSystem();TestEnv.AddCustomers(sys,admin);
        var design=sys.Context.CloneDesign();var t=design.Table("Customers")!;DesignOps.AddField(design,t,"تاريخ",FieldType.Date,name:"DueDate");
        var rep=DesignOps.GenerateReport(design,t);var q=new QueryDef{TableId=t.Id,Name="رصيد",Columns=[new(){Field="Balance"}]};design.Queries.Add(q);
        var screen=new ScreenDef{Name="ToolGallery",Title="مكتبة"};design.Screens.Add(screen);
        for(int i=0;i<StudioCanvas.Cards.Length;i++){
            var destination=i switch {8 or 27=>rep.Id,14=>screen.Id,22=>q.Id,_=>null};
            var field=StudioCanvas.NeedsField(i)?t.OrderedFields.First(f=>StudioCanvas.AcceptField(i,f)):null;
            var card=StudioCanvas.AddCard(design,screen,i,StudioCanvas.Cards[i],StudioCanvas.NeedsTable(i)?t:null,destination,field,250);
            if(i!=13)Assert.NotEmpty(card.Children);
        }
        foreach(var tool in ScreenCatalog.All.Where(tool=>tool.CardIndex==null && tool.Command==null)){
            var c=new ComponentDef{Name="demo"+tool.Id,Type=tool.Type};tool.Apply(c);screen.Components.Add(c);
        }
        var ids=screen.AllComponents().Select(x=>x.Id).ToArray();Assert.Equal(ids.Length,ids.Distinct().Count());
        Assert.Equal(ids.Length,screen.AllComponents().Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        sys.Context.SaveDesign(design,admin);env.Close(sys);var (opened,_)=env.Open(info.SystemId);var loaded=opened.Context.Design.Screen(screen.Id)!;
        Assert.Equal(ids,loaded.AllComponents().Select(x=>x.Id));Assert.Equal(30,loaded.AllComponents().Count(c=>c.Type==ComponentType.Shape));
        Assert.Equal(q.Id,loaded.Components[22].Children[0].Prop(PropKeys.QueryId));
        Assert.Equal(3,loaded.Components[27].Children.Count);
        foreach(var c in loaded.AllComponents()){
            foreach(var key in new[]{PropKeys.SourceComponent,PropKeys.TargetComponent})if(c.Prop(key) is {} link)Assert.NotNull(loaded.FindComponent(link));
        }
    }
    [Fact]
    public void Rejected_templates_never_leave_a_partial_card()
    {
        var d=new SystemDesign();var t=DesignOps.AddTable(d,"أسماء","Contacts");var screen=new ScreenDef();
        Assert.Throws<HudHudException>(()=>StudioCanvas.AddCard(d,screen,18,"الهدف",t,field:t.Field("Name")));
        Assert.Throws<HudHudException>(()=>StudioCanvas.AddCard(d,screen,22,"الاستعلام",destination:"missing"));
        Assert.Throws<HudHudException>(()=>StudioCanvas.AddCard(d,screen,34,"الحالة",t,field:t.Field("Name")));
        Assert.Empty(screen.Components);
    }
    [Fact]
    public void Pasted_progress_card_links_to_its_own_slider()
    {
        var s=new ScreenDef();var card=StudioCanvas.AddCard(new(),s,29,"تقدم");var copy=Json.DeepClone(card);StudioCanvas.Reidentify(s,[copy]);
        Assert.Equal(copy.Children[0].Name,copy.Children[1].Prop(PropKeys.SourceComponent));Assert.NotEqual(card.Children[0].Name,copy.Children[0].Name);
    }
    [Fact]
    public void Goal_card_uses_scoped_Kpi_and_denies_hidden_amount()
    {
        using var env=new TestEnv();var (_,sys,user)=env.NewSystem();var t=TestEnv.AddCustomers(sys,user);var balance=t.Field("Balance")!;
        sys.Records.Save(user,t,null,new Dictionary<string,object?>{{"Name","أ"},{"Balance",50}});
        var c=StudioCanvas.AddCard(sys.Context.Design,new(),18,"هدف",t,field:balance,goal:200).Children.Single();
        var fld=t.Field(c.Prop(PropKeys.ValueFieldId)!)!;var kind=Enum.Parse<AggregateKind>(c.Prop(PropKeys.Aggregate)!);
        decimal Value(UserSession who)=>sys.Records.Kpi(who,t,kind,fld.Name,null,null);
        Assert.Equal(.25,WidgetMath.Fraction((double)Value(user),0,c.PropDouble(PropKeys.Maximum,0)));
        var role=new RoleDef();role.Permissions.Tables[t.Id]=new(){Permissions=TablePermission.View,Fields={[balance.Id]=FieldAccess.Hidden}};
        var limited=new UserSession(new(){UserName="limited"},[role]);Assert.Throws<PermissionDeniedException>(()=>Value(limited));
    }
}
