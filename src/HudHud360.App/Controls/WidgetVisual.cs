using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Controls;

/// <summary>Vector primitives shared by designer, palette and runtime. Geometry is taken from a fixed catalog, not user markup.</summary>
public static class WidgetVisual
{
    public static Grid Shape(ComponentDef c, out TextBlock caption)
    {
        var spec=WidgetMath.Shape(c);
        var host=new Grid{Background=Brushes.Transparent,ClipToBounds=true};
        var stroke=WidgetMath.Finite(c,"StrokeWidth",2,0,24);
        var path=new System.Windows.Shapes.Path{Data=Geometry.Parse(spec.Path),StrokeThickness=spec.Open?Math.Max(0.5,stroke):stroke,
            Stretch=Stretch.Fill,StrokeLineJoin=PenLineJoin.Round, StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            FlowDirection=FlowDirection.LeftToRight, Opacity=WidgetMath.Finite(c,"ShapeOpacity",100,0,100)/100};
        if(spec.Key=="Divider"){path.VerticalAlignment=VerticalAlignment.Center;path.Height=path.StrokeThickness+1;}
        if(spec.Key=="Vertical"){path.HorizontalAlignment=HorizontalAlignment.Center;path.Width=path.StrokeThickness+1;}
        if(!spec.Open)path.Fill=ThemeService.Brush(c.Prop("Fill"),Color.FromRgb(36,91,170));
        path.Stroke=ThemeService.Brush(c.Prop("Stroke"),Color.FromRgb(62,143,225));
        if(c.PropBool("Dashed"))path.StrokeDashArray=new DoubleCollection{4,3};
        var angle=WidgetMath.Finite(c,"Angle",0,-360,360);
        if(angle!=0) path.LayoutTransform=new RotateTransform(angle);
        host.Children.Add(path);
        caption=Ui.Text(c.Text??"",WidgetMath.Finite(c,PropKeys.FontSize,14,6,96),c.Prop(PropKeys.FontWeight)=="Bold",wrap:true);
        caption.TextAlignment=TextAlignment.Center;caption.VerticalAlignment=VerticalAlignment.Center;
        if(ThemeService.TryBrush(c.Prop(PropKeys.Foreground)) is {} fg)caption.Foreground=fg;
        else if(path.Fill!=null)caption.Foreground=ThemeService.OnColor(path.Fill);
        host.Children.Add(caption);return host;
    }
    public static FrameworkElement Gauge(ComponentDef c,out Action<double,string> update)
    {
        var g=new Grid{Width=144,Height=144,FlowDirection=FlowDirection.LeftToRight};
        var ring=new Ellipse{Margin=new Thickness(9),StrokeThickness=12};ring.SetResourceReference(ShapeElement(),"Hh.Border");g.Children.Add(ring);
        var progress=new System.Windows.Shapes.Path{StrokeThickness=12,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        if(ThemeService.TryBrush(c.Prop("Fill")) is {} brush)progress.Stroke=brush;else progress.SetResourceReference(ShapeElement(),"Hh.Primary");
        g.Children.Add(progress);
        var percent=Ui.Text("",23,true);percent.VerticalAlignment=VerticalAlignment.Center;percent.HorizontalAlignment=HorizontalAlignment.Center;g.Children.Add(percent);
        var title=Ui.Text(c.Text??"",12,wrap:true);title.TextAlignment=TextAlignment.Center;
        var detail=Ui.Text("",11,muted:true);detail.TextAlignment=TextAlignment.Center;
        var dock=new DockPanel{Background=Brushes.Transparent};DockPanel.SetDock(title,Dock.Top);DockPanel.SetDock(detail,Dock.Bottom);
        dock.Children.Add(title);dock.Children.Add(detail);dock.Children.Add(new Viewbox{Child=g,Stretch=Stretch.Uniform});
        update=(fraction,label)=>{
            var f=Math.Clamp(fraction,0,1);percent.Text=string.IsNullOrEmpty(label)?"—":$"{f*100:0.#}%";detail.Text=label;
            if(f<=0){progress.Data=null;return;}
            if(f>=1){progress.Data=new EllipseGeometry(new Point(72,72),57,57);return;}
            var arc=new StreamGeometry();using(var pen=arc.Open()){
                pen.BeginFigure(new Point(72,15),false,false);
                var rad=f*2*Math.PI;pen.ArcTo(new Point(72+57*Math.Sin(rad),72-57*Math.Cos(rad)),new Size(57,57),0,f>0.5,SweepDirection.Clockwise,true,false);
            }arc.Freeze();progress.Data=arc;
        };
        return dock;
        static DependencyProperty ShapeElement()=>System.Windows.Shapes.Shape.StrokeProperty;
    }
}
