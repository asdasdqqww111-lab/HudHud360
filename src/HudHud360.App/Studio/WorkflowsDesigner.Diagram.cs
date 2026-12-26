using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Shapes;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Workflow;

namespace HudHud360.App.Studio;

public sealed partial class WorkflowsDesigner
{
    private double _flowScale=1;
    private bool _mapOpen=true;
    private FrameworkElement Diagram(WorkflowDef wf,ListBox steps)
    {
        var host=new StackPanel();
        var section=new Expander{Header="مخطط التنفيذ · اختر بطاقة لتحريرها أو مساراً لتغيير وجهته",Content=host,IsExpanded=_mapOpen};
        section.Expanded+=(_,_)=>_mapOpen=true;section.Collapsed+=(_,_)=>_mapOpen=false;
        var seen=WorkflowRoutes.Reachable(wf);
        // Measure the labels before placing any arrows. Both ends, scrolling
        // and selection use the same offsets even for multi-line Arabic names.
        var captions = wf.Steps.Select((step,index) =>
        {
            var heading = Ui.Text($"{index+1} · {StepName(step.Type)}" + (seen.Contains(step.Id) ? "" : " · غير متصلة"),12,muted:true);
            var body = Ui.Col(heading,Ui.Text(step.Name,13,true));
            body.FlowDirection = FlowDirection.RightToLeft;
            body.Width = 220;
            body.SetResourceReference(TextElement.FontFamilyProperty,"Hh.Font");
            body.Measure(new Size(220,double.PositiveInfinity));
            return body;
        }).ToArray();
        var cardHeights = captions.Select(x=>Math.Max(60,Math.Ceiling(x.DesiredSize.Height)+20)).ToArray();
        var tops = new double[captions.Length + 1];
        tops[0] = 12;
        var paths = wf.Steps.Select(s => WorkflowRoutes.Out(wf,s).ToArray()).ToArray();
        var linkHeights = paths.Select(edges => edges.Select(edge =>
        {
            var caption = Ui.Text($"{edge.Caption} ← مفقود",14);
            caption.SetResourceReference(TextBlock.FontFamilyProperty,"Hh.Font");
            caption.Measure(new Size(112,double.PositiveInfinity));
            return Math.Max(36, Math.Ceiling(caption.DesiredSize.Height)+12);
        }).DefaultIfEmpty(36).Max()).ToArray();
        for(int i=0;i<captions.Length;i++) tops[i+1]=tops[i]+cardHeights[i]+linkHeights[i]+28;
        var canvas=new Canvas{FlowDirection=FlowDirection.LeftToRight,Width=528,Height=tops[^1]+10,Background=Brushes.Transparent};
        var scroller=new ScrollViewer{Content=canvas,Height=Math.Min(395,canvas.Height+30),HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FlowDirection=FlowDirection.LeftToRight};
        var scale=Ui.Text("",12,true);
        void Zoom(double z){_flowScale=Math.Clamp(z,.45,1.6);canvas.LayoutTransform=new ScaleTransform(_flowScale,_flowScale);scale.Text=$"{_flowScale:P0}";}
        Zoom(_flowScale);
        host.Children.Add(Kit.Tools(Ui.Btn("−",()=>Zoom(_flowScale-.1)),scale,Ui.Btn("+",()=>Zoom(_flowScale+.1)),Ui.Btn("ملاءمة العرض",()=>Zoom((scroller.ViewportWidth-14)/canvas.Width)),Ui.Btn("البداية",scroller.ScrollToTop),Ui.Text($"{seen.Count} من {wf.Steps.Count} قابلة للوصول",12)));
        host.Children.Add(scroller);
        void Put(UIElement item,double x,double y){Canvas.SetLeft(item,x);Canvas.SetTop(item,y);canvas.Children.Add(item);}
        void FocusStep(int i){steps.SelectedIndex=i;steps.ScrollIntoView(steps.SelectedItem);_stepPanel.BringIntoView();}
        var rows=wf.Steps.Select((s,i)=>(s.Id,i)).GroupBy(x=>x.Id).ToDictionary(g=>g.Key,g=>g.First().i);
        var buttons=new List<Button>();
        for(int i=0;i<wf.Steps.Count;i++)
        {
            var row=i;var s=wf.Steps[i];double y=tops[i];
            double linkTop=y+cardHeights[i]+7, linkMid=linkTop+linkHeights[i]/2;
            foreach(var edge in paths[i])
            {
                var left=edge.Decision==false;
                Brush stroke=left?Brushes.IndianRed:edge.Decision==true?Brushes.SeaGreen:Brushes.SteelBlue;
                var valid=rows.TryGetValue(edge.To??"",out var to);
                if(valid)
                {
                    double x=left?138:390,lane=left?15+row%6*7:513-row%6*7,top=tops[to]+16+(left?10:0),a=left?-1:1;
                    var line=new Polyline{Stroke=stroke,StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round,IsHitTestVisible=false,Points=[new(x,linkMid),new(lane,linkMid),new(lane,top),new(x,top)]};
                    if(to<=row)line.StrokeDashArray=[4,3];
                    Put(line,0,0);Put(new Polygon{Fill=stroke,IsHitTestVisible=false,Points=[new(x,top),new(x+9*a,top-5),new(x+9*a,top+5)]},0,0);
                }
                var dest=valid?$"{to+1}":edge.To==null?"نهاية":"مفقود";
                var link=Ui.Btn($"{edge.Caption} ← {dest}",()=>EditRoute(wf,s,edge),tooltip:"تغيير وجهة المسار");
                link.Width=124;link.Height=linkHeights[i];link.Margin=new Thickness(0);link.Padding=new Thickness(2);link.FlowDirection=FlowDirection.RightToLeft;
                link.BorderBrush=stroke;link.BorderThickness=new Thickness(0,0,0,3);Put(link,left?138:266,linkTop);
            }
            var accent=s.Type switch{WorkflowStepType.Condition=>Brushes.DarkGoldenrod,WorkflowStepType.Approval=>Brushes.MediumPurple,WorkflowStepType.End=>Brushes.SlateGray,WorkflowStepType.Delay=>Brushes.DarkOrange,WorkflowStepType.Notify=>Brushes.Teal,_=>Brushes.SteelBlue};
            var card=Ui.Btn("",()=>FocusStep(row),tooltip:s.Name);card.Width=252;card.Height=cardHeights[i];card.Margin=new Thickness(0);card.Padding=new Thickness(4);card.FlowDirection=FlowDirection.RightToLeft;
            card.BorderBrush=accent;card.BorderThickness=new Thickness(1,1,6,1);
            card.Content=captions[i];
            System.Windows.Automation.AutomationProperties.SetName(card,$"{row+1} {StepName(s.Type)} {s.Name}");
            buttons.Add(card);Put(card,138,y);
        }
        void Highlight()
        {
            for(var k=0;k<buttons.Count;k++)buttons[k].BorderThickness=k==steps.SelectedIndex?new Thickness(3,3,9,3):new Thickness(1,1,6,1);
            if(steps.SelectedIndex>=0 && steps.SelectedIndex<captions.Length)scroller.ScrollToVerticalOffset(Math.Max(0,tops[steps.SelectedIndex]-60)*_flowScale);
        }
        steps.SelectionChanged+=(_,_)=>Highlight();scroller.Loaded+=(_,_)=>Highlight();return section;
    }
    private void EditRoute(WorkflowDef wf,WorkflowStep s,Route edge)
    {
        var dialog=new FormDialog($"{s.Name} · {edge.Caption}");
        var choices=StepTargets(wf,s,edge.Decision==false).Select(x=>new KeyValuePair<string?,string>(x.Item1,x.Item2)).ToList();
        var box=dialog.Add("الوجهة",new ComboBox{ItemsSource=choices,DisplayMemberPath="Value"});
        var current=edge.Decision switch{true=>s.TrueStepId,false=>s.FalseStepId,_=>s.NextStepId};
        box.SelectedIndex=Math.Max(0,choices.FindIndex(x=>x.Key==current));
        if(dialog.ShowDialog()!=true || box.SelectedIndex<0)return;
        var dest=choices[box.SelectedIndex].Key;
        _w.Change("توصيل خطوة",()=>{if(edge.Decision==true)s.TrueStepId=dest;else if(edge.Decision==false)s.FalseStepId=dest;else s.NextStepId=dest;});
        _stepId=s.Id;Build();
    }
}
