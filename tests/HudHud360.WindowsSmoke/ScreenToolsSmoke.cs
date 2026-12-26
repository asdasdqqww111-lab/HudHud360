using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using HudHud360.App.Studio;
using HudHud360.App.Controls;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;
internal static class ScreenToolsSmoke
{
    public static void Run(StudioWindow window)
    {
        var designer=window.Show<ScreenDesigner>();Pump();
        foreach(var shape in WidgetMath.Shapes)
        {
            var view=WidgetVisual.Shape(new ComponentDef{Type=ComponentType.Shape,Props={["ShapeKind"]=shape.Key}},out _);
            view.Measure(new Size(140,110));view.Arrange(new Rect(0,0,140,110));
            Require(view.ActualWidth>0 && view.ActualHeight>0,"Vector layout: "+shape.Key);
        }
        var screen=new ScreenDef{Name="SmokeTools",Title="فحص المكتبة"};
        window.Change("مكتبة مؤقتة",()=>window.Design.Screens.Add(screen));designer.Open(screen.Id);Pump();
        var search=Named<TextBox>(designer.View,"بحث في مكتبة الشاشات");
        foreach(var id in new[]{"ShapeStar","Slider","CalcTax","Gauge"})
        {
            search.Text=id;Pump();var button=Find<Button>(designer.View,id,x=>AutomationProperties.GetAutomationId(x)=="ScreenTool."+id);
            button.BringIntoView();Pump();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
            Require(screen.Components.Last().Prop("ToolId")==id,"Unexpected inserted tool: "+id);
        }
        search.Clear();var stored=screen.Components.Count;window.Undo();Pump();
        Require(window.Design.Screen(screen.Id)!.Components.Count==stored-1,"Tool undo did not restore expected component count");
        window.Redo();Pump();Require(window.Design.Screen(screen.Id)!.Components.Count==stored,"Tool redo failed");
        for(int i=0;i<=stored;i++)window.Undo();Pump();Require(!window.IsDirty,"Temporary gallery survived undo");
    }
}
