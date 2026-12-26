using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.App.Controls;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Ui;
using HudHud360.Domain.Logic;
using HudHud360.Engines.Design;

namespace HudHud360.App.Runtime;

public sealed partial class ScreenView
{
    private FrameworkElement CreateWidget(ComponentDef c)
    {
        var key=VarName(c);
        void Changed(object? v){SetVariable(key,v);Fire(c,"Changed");}
        switch(c.Type)
        {
            case ComponentType.Shape:
                var shape=WidgetVisual.Shape(c,out var caption);
                if(c.Text?.StartsWith('=')==true)_bindings.Add(()=>caption.Text=Values.Text(Eval(c.Text)));
                return shape;
            case ComponentType.Gauge:return GaugeWidget(c);
            case ComponentType.Rating:
            {
                var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                var n=Values.TryNumber(Eval(c.Prop(PropKeys.Value)),out var value)?(int)Math.Clamp(value,0m,5m):0;
                Variables[key]=n;
                void Refresh(){for(var i=0;i<row.Children.Count;i++)((Button)row.Children[i]).Content=i<n?"★":"☆";}
                for(int i=1;i<=5;i++)
                {
                    int rating=i;var button=new Button{FontSize=20,Padding=new Thickness(4,0,4,0),MinWidth=30,ToolTip=$"{rating} / 5"};
                    System.Windows.Automation.AutomationProperties.SetName(button,$"{rating} / 5");
                    button.Click+=(_,_)=>{n=n==rating?0:rating;Refresh();Changed(n);}; row.Children.Add(button);
                }
                Refresh(); return row;
            }
            case ComponentType.Slider:case ComponentType.Stepper:
            {
                var (lo,hi,step)=WidgetMath.Limits(c);
                var n=Values.TryNumber(Eval(c.Prop(PropKeys.Value)),out var v)?Math.Clamp((double)v,lo,hi):lo;
                var panel=new DockPanel{VerticalAlignment=VerticalAlignment.Center,FlowDirection=FlowDirection.LeftToRight};
                Variables[key]=(decimal)n;
                if(c.Type==ComponentType.Slider)
                {
                    var label=Ui.Text(n.ToString("0.######",CultureInfo.InvariantCulture));label.MinWidth=46;label.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(label,Dock.Right);panel.Children.Add(label);
                    var slider=new Slider{Minimum=lo,Maximum=hi,Value=n,TickFrequency=step,SmallChange=step,LargeChange=step,IsSnapToTickEnabled=true,Margin=new Thickness(4)};
                    slider.ValueChanged+=(_,_)=>{n=slider.Value;label.Text=n.ToString("0.######",CultureInfo.InvariantCulture);Changed((decimal)n);};panel.Children.Add(slider);
                }
                else
                {
                    var box=new TextBox{TextAlignment=TextAlignment.Center};
                    void Set(double x){var last=n;n=Math.Clamp(x,lo,hi);box.Text=n.ToString("G15",CultureInfo.InvariantCulture);if(n!=last)Changed((decimal)n);}
                    void Commit()=>Set(Values.TryNumber(box.Text,out var number)?(double)number:n);
                    var less=Ui.Btn("−",()=>Set(n-step));var more=Ui.Btn("+",()=>Set(n+step));DockPanel.SetDock(more,Dock.Right);
                    panel.Children.Add(less);panel.Children.Add(more);panel.Children.Add(box);Set(n);
                    box.LostKeyboardFocus+=(_,_)=>Commit();box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Commit();e.Handled=true;}};
                }
                return panel;
            }
            case ComponentType.ColorInput:
            {
                var initial=Values.Text(Eval(c.Prop(PropKeys.Value)));var color=ThemeService.TryBrush(initial)!=null?initial:"#2563EB";
                var swatch=new Border{Width=26,Height=20,CornerRadius=new CornerRadius(4)};var code=Ui.Text("");code.Margin=new Thickness(6,0,6,0);
                var button=new Button{Content=Ui.Row(swatch,code)};void Paint(){swatch.Background=ThemeService.TryBrush(color);code.Text=color;}
                Paint();Variables[key]=color;button.Click+=(_,_)=>{if(Manager.ColorPicker.Pick(color) is {} next && next!=color){color=next;Paint();Changed(color);}};return button;
            }
            case ComponentType.Profile:
            {
                var p=new StackPanel{Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center};p.Children.Add(Ui.Text(_s.User.User.DisplayName,18,true));
                p.Children.Add(Ui.Text("@"+_s.User.UserName,13,muted:true));p.Children.Add(Ui.Text(string.Join(" · ",_s.User.RoleNames),12,wrap:true));return p;
            }
            case ComponentType.Clock:
            {
                var text=Ui.Text("",24,true);text.VerticalAlignment=VerticalAlignment.Center;text.TextAlignment=TextAlignment.Center;
                void Update(){text.Text=WidgetMath.FormatClock(DateTime.Now,c.Prop("ClockMode"));}
                var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};timer.Tick+=(_,_)=>Update();Update();
                text.Loaded+=(_,_)=>{Update();timer.Start();};text.Unloaded+=(_,_)=>timer.Stop();return text;
            }
            case ComponentType.Timer:return TimerWidget(c);
            case ComponentType.Calculator:
            {
                var mode=c.Prop("Calculation")??"Sum";var p=new StackPanel{Margin=new Thickness(6)};
                p.Children.Add(Ui.Text(WidgetMath.Calculations.FirstOrDefault(x=>x.Key==mode).Label??mode,14,true));
                var row=new Grid{FlowDirection=FlowDirection.LeftToRight};row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new());
                var a=new TextBox{Text=Values.Text(Eval(c.Prop(PropKeys.Value)??"0")),ToolTip="A",Margin=new Thickness(3)};
                var b=new TextBox{Text=Values.Text(Eval(c.Prop("Operand")??"0")),ToolTip=mode is "Tax" or "Discount" or "Percent"?"%":"B",Margin=new Thickness(3)};
                Grid.SetColumn(b,1);row.Children.Add(a);row.Children.Add(b);p.Children.Add(row);
                var result=Ui.Text("",21,true);p.Children.Add(result);
                void Update(bool fire){decimal? total=Values.TryNumber(a.Text,out var x)&&Values.TryNumber(b.Text,out var y)?WidgetMath.Calculate(mode,x,y):null;
                    result.Text=total?.ToString("#,0.######",CultureInfo.CurrentCulture)??"—";Variables[key]=total;if(fire){Evaluate();if(total!=null)Fire(c,"Changed");}}
                Update(false);a.TextChanged+=(_,_)=>Update(true);b.TextChanged+=(_,_)=>Update(true);return p;
            }
            case ComponentType.DateRange:
            {
                var row=new Grid{FlowDirection=FlowDirection.LeftToRight};row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new());
                var start=new DatePicker{Margin=new Thickness(3),SelectedDate=DateTime.Today};var end=new DatePicker{Margin=new Thickness(3),SelectedDate=DateTime.Today};
                Grid.SetColumn(end,1);row.Children.Add(start);row.Children.Add(end);
                var p=new StackPanel();p.Children.Add(row);var label=Ui.Text("",12);p.Children.Add(label);
                void Update(bool fire){var left=start.SelectedDate;var right=end.SelectedDate;
                    Variables[key+"_Start"]=left?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);Variables[key+"_End"]=right?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                    var days=left.HasValue&&right.HasValue&&right>=left?(int?)(right.Value-left.Value).Days:null;
                    label.Text=days.HasValue?$"{days} يوم":"تحقق من تاريخ البداية والنهاية";Variables[key]=days;
                    if(fire){Evaluate();if(days!=null)Fire(c,"Changed");}}
                Update(false);start.SelectedDateChanged+=(_,_)=>Update(true);end.SelectedDateChanged+=(_,_)=>Update(true);return p;
            }
            case ComponentType.TextViewer:
            {
                var view=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                var term=new TextBox{MinWidth=80};var msg=Ui.Text("",11);var bar=new DockPanel();
                void Find(){var str=term.Text;if(str.Length==0){msg.Text="";view.Select(0,0);return;}
                    int pos=view.Text.IndexOf(str,Math.Min(view.Text.Length,view.SelectionStart+view.SelectionLength),StringComparison.OrdinalIgnoreCase);
                    if(pos<0)pos=view.Text.IndexOf(str,StringComparison.OrdinalIgnoreCase);
                    msg.Text=pos<0?"—":(pos+1).ToString();if(pos>=0){view.Focus();view.Select(pos,str.Length);int line=view.GetLineIndexFromCharacterIndex(pos);if(line>=0)view.ScrollToLine(line);}}
                var find=Ui.Btn("بحث",Find);DockPanel.SetDock(find,Dock.Left);bar.Children.Add(find);bar.Children.Add(msg);bar.Children.Add(term);
                term.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Find();e.Handled=true;}};
                var panel=new DockPanel();DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);panel.Children.Add(view);
                string? last=null;void Update(){var raw=Values.Text(Eval(c.Prop(PropKeys.Value)));if(last==raw)return;last=raw;
                    if(c.PropBool("JsonView")){view.FlowDirection=FlowDirection.LeftToRight;try{using var doc=System.Text.Json.JsonDocument.Parse(raw);raw=System.Text.Json.JsonSerializer.Serialize(doc.RootElement,new System.Text.Json.JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});}catch(System.Text.Json.JsonException){raw="JSON غير صالح"+"\n"+raw;}}
                    view.Text=raw;msg.Text="";}
                Update();_bindings.Add(Update);return panel;
            }
            default:throw Invalid(c.Type.ToString());
        }
    }
    private FrameworkElement TimerWidget(ComponentDef c)
    {
        var remaining=c.PropBool("Countdown");var max=(int)WidgetMath.Finite(c,"Seconds",60,1,604800);
        var watch=new System.Diagnostics.Stopwatch();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        var text=Ui.Text("",24,true);text.HorizontalAlignment=HorizontalAlignment.Center;text.FlowDirection=FlowDirection.LeftToRight;
        var toggle=new Button{Content="بدء",MinWidth=84};bool ended=false;int last=-1;
        void Tick(bool initial=false){int elapsed=(int)watch.Elapsed.TotalSeconds;int n=remaining?Math.Max(0,max-elapsed):elapsed;
            if(n==last)return;last=n;text.Text=WidgetMath.TimeText(n);Variables[VarName(c)]=n;if(!initial)Evaluate();
            if(remaining && n==0 && !ended){ended=true;watch.Stop();timer.Stop();toggle.Content="بدء";Fire(c,"Elapsed");}}
        void Reset(){timer.Stop();watch.Reset();ended=false;toggle.Content="بدء";Tick();}
        toggle.Click+=(_,_)=>{if(watch.IsRunning){watch.Stop();timer.Stop();toggle.Content="استئناف";Tick();}
            else{if(ended)Reset();watch.Start();timer.Start();toggle.Content="إيقاف مؤقت";}};
        timer.Tick+=(_,_)=>Tick();var row=Ui.Row(toggle,Ui.Btn("تصفير",Reset));row.HorizontalAlignment=HorizontalAlignment.Center;
        var panel=new StackPanel{Children={text,row}};panel.Unloaded+=(_,_)=>{timer.Stop();if(watch.IsRunning){watch.Stop();toggle.Content="استئناف";}};Tick(true);return panel;
    }
    private FrameworkElement GaugeWidget(ComponentDef c)
    {
        var (lo,hi,_)=WidgetMath.Limits(c);var visual=WidgetVisual.Gauge(c,out var update);
        void Paint(double v)=>update(WidgetMath.Fraction(v,lo,hi),$"{v:#,0.##} / {hi:#,0.##}");
        if(c.Prop(PropKeys.TableId)!=null)
        {
            var table=RequireTable(c);var field=c.Prop(PropKeys.ValueFieldId) is {} id?table.Field(id):null;
            if(Agg(c)!=AggregateKind.Count && (field==null || !Domain.Data.FieldTypeInfo.IsNumeric(field.Type)))throw Invalid("حدد حقلًا رقميًا للمؤشر.");
            ConditionNode? filter=null;Task Load(){update(0,"");Ui.Run(()=>Paint((double)_s.Sys.Records.Kpi(_s.User,table,Agg(c),field?.Name,Combine(c,filter),null)),"تحميل المؤشر");return Task.CompletedTask;}
            Register(c,table.Id,Load,(f,_)=>{filter=f;Load();});Load();
        }
        else _bindings.Add(()=>{
            var value=c.Prop(PropKeys.SourceComponent) is {} source?Variables.GetValueOrDefault(Def.FindComponent(source) is {} target?VarName(target):source):Eval(c.Prop(PropKeys.Value));
            if(Values.TryNumber(value,out var n))Paint((double)n);else update(0,"");});
        return visual;
    }
}
