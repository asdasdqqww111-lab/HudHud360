using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.App.Infrastructure.Layout;
using HudHud360.App.Controls;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

public sealed partial class ScreenDesigner
{
    private Action<string> _showGroup=null!;
    private Action _syncLibrary=null!;
    private string ShelfKey(string name)=>"studio.screens/"+_w.S.User.User.Id+"/"+name+"/";
    private double Shelf(string name,string id)=>LayoutService.Store.GetValue(_w.LayoutScope,ShelfKey(name)+id)??0;
    private void SaveShelf(string name,string id,double value)
    {
        LayoutService.Store.SetValue(_w.LayoutScope,ShelfKey(name)+id,value);LayoutService.MarkDirty(_w.LayoutScope);
    }
    private void InsertTool(ScreenTool tool,Point? at,int? explicitCard=null)
    {
        if(Screen is not {} screen){Ui.Info("أنشئ شاشة أولاً.");return;}
        var inserted=(explicitCard??tool.CardIndex) is {} index?InsertCardTemplate(screen,index,at,tool):AddComponent(tool,at);
        if(!inserted)return;
        SaveShelf("recent",tool.Id,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _syncLibrary();_info.Text="أضيف: "+tool.Title;
    }
    private bool PrepareBindings(ScreenTool tool,ComponentDef c)
    {
        if(tool.Command is {} action)
        {
            var step=new ActionStep{Type=action};
            if(action is ActionType.OpenScreen or ActionType.OpenTab or ActionType.OpenDialog)
            {
                if(Ui.Choose(tool.Title,"الوجهة:",_w.Design.Screens) is not {} screen)return false;
                step.Params["ScreenId"]=screen.Id;
            }
            else if(action!=ActionType.Refresh)
            {
                if(_w.Design.Reports.Count==0){Ui.Info("أنشئ تقريراً أولاً.");return false;}
                if(Ui.Choose(tool.Title,"التقرير:",_w.Design.Reports) is not {} report)return false;
                step.Params["ReportId"]=report.Id;
            }
            c.Events["Click"]=[step];
        }
        if(c.Type==ComponentType.Chart)
        {
            var tables=_w.Design.Tables.Where(t=>!t.IsJunction && t.Fields.Any(f=>StudioCanvas.AcceptField(19,f))).ToList();
            if(tables.Count==0){Ui.Info("أنشئ جدولاً بحقل تجميع أولاً.");return false;}
            if(Ui.Choose(tool.Title,"جدول البيانات:",tables) is not {} table || Ui.Choose(tool.Title,"التجميع حسب:",table.OrderedFields.Where(f=>StudioCanvas.AcceptField(19,f)),x=>x.DisplayName) is not {} group)return false;
            c.Props[PropKeys.TableId]=table.Id;c.Props[PropKeys.GroupFieldId]=group.Id;c.Text=group.DisplayName;
        }
        return true;
    }
    private FrameworkElement WidgetPreview(ComponentDef c)
    {
        var icon=c.Type switch {
            ComponentType.Rating=>"★ ★ ★ ☆ ☆",ComponentType.Slider=>"━━━●────",ComponentType.Stepper=>"−     "+(c.Prop(PropKeys.Value)??"0")+"     +",
            ComponentType.Clock=>WidgetMath.FormatClock(DateTime.Now,c.Prop("ClockMode")),ComponentType.Timer=>WidgetMath.TimeText(c.PropBool("Countdown")?(int)WidgetMath.Finite(c,"Seconds",60,1,604800):0),
            ComponentType.Calculator=>"A   ·   B   =   "+(WidgetMath.Calculations.FirstOrDefault(x=>x.Key==c.Prop("Calculation")).Label??""),
            ComponentType.DateRange=>"▦    من      ⟷      إلى    ▦",ComponentType.Profile=>_w.S.User.User.DisplayName+"   @"+_w.S.User.UserName,
            ComponentType.TextViewer=>c.PropBool("JsonView")?"{ JSON }   ⌕":"≡   بحث في النص",
            ComponentType.ColorInput=>c.Prop(PropKeys.Value)??"#2563EB",_=>c.Name};
        var label=Ui.Text(icon,16,true,wrap:true);label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Center;
        if(c.Type==ComponentType.ColorInput && ThemeService.TryBrush(icon) is {} b){label.Foreground=ThemeService.OnColor(b);return new Border{Child=label,Background=b,CornerRadius=new CornerRadius(5)};}
        return label;
    }
    private static FrameworkElement Thumb(ScreenTool tool)
    {
        var c=new ComponentDef{Type=tool.Type};tool.Apply(c);
        if(tool.Type==ComponentType.Shape)return WidgetVisual.Shape(c,out _);
        if(tool.Type==ComponentType.Chart){var plot=new ChartControl{Kind=ChartControl.Parse(c.Prop(PropKeys.ChartType)),Width=240,Height=150};plot.SetData([new("A",2),new("B",6),new("C",4)]);return new Viewbox{Child=plot};}
        if(tool.Type==ComponentType.Gauge){var view=WidgetVisual.Gauge(c,out var draw);draw(.65,"65");return new Viewbox{Child=view};}
        if(tool.CardIndex is {} k)
        {
            string symbol=k switch {1 or 9 or 15 or 16 or 17 or 31=>"123",8 or 27=>"PDF",3=>"⌕",4 or 36=>"▤",10=>"↥",14=>"→",18 or 19=>"◔",11 or 20=>"▥",21 or 33 or 37=>"▦",22=>"Q",23=>"◉",24=>"◎",25=>"◷",26=>"±",28=>"⌄",29=>"━●",30=>"★★",32=>"▧",34=>"▥",35=>"⏷",_=>"≡"};
            var glyph=Ui.Text(symbol,10,true);glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.VerticalAlignment=VerticalAlignment.Center;
            var card=new Border{BorderThickness=new Thickness(1,4,1,1),CornerRadius=new CornerRadius(3),Child=glyph};card.SetResourceReference(Border.BorderBrushProperty,"Hh.Accent");return card;
        }
        var icon=Ui.Text(tool.Icon,16,true);icon.HorizontalAlignment=HorizontalAlignment.Center;icon.VerticalAlignment=VerticalAlignment.Center;
        var block=new Border{Child=icon,CornerRadius=new CornerRadius(4)};
        if(ThemeService.TryBrush(c.Prop(PropKeys.Background)) is {} fill){block.Background=fill;icon.Foreground=ThemeService.OnColor(fill);}
        else block.SetResourceReference(Border.BackgroundProperty,"Hh.Surface2");return block;
    }
    private FrameworkElement BuildToolbox()
    {
        const string all="كل الفئات",fav="المفضلة",recent="الأخيرة",advanced="متقدم";
        var root=new DockPanel();var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var filter=new TextBox{ToolTip="الاسم العربي أو التقني أو المحرك"};Hint.SetText(filter,"ابحث عن أداة أو شكل…");AutomationProperties.SetName(filter,"بحث في مكتبة الشاشات");
        var groups=new ComboBox{Margin=new Thickness(0,4,0,4),ItemsSource=new[]{all,fav,recent,advanced}.Concat(ScreenCatalog.All.Select(t=>t.Group).Distinct()).ToList(),SelectedIndex=0};
        AutomationProperties.SetName(groups,"فئة الأدوات");
        var hint=Ui.Text("",11,muted:true,wrap:true);Kit.LiveStatus(hint);head.Children.Add(filter);head.Children.Add(groups);head.Children.Add(hint);
        var stack=new StackPanel();var scroll=Kit.Scroll(stack);root.Children.Add(scroll);
        var rowCache=new Dictionary<string,FrameworkElement>();var stars=new Dictionary<string,Button>();
        FrameworkElement Row(ScreenTool tool)
        {
            if(rowCache.TryGetValue(tool.Id,out var cached))return cached;
            var events=(tool.Type==ComponentType.Timer && tool.Id!="Countdown" ? Array.Empty<string>() : EventsFor(tool.Type).Select(v=>v.Label).ToArray());var label=Ui.Text(tool.Title,12,wrap:true);var inner=new DockPanel();
            var thumb=new Border{Width=33,Height=26,Margin=new Thickness(0,1,5,1),Child=Thumb(tool),IsHitTestVisible=false};
            inner.Children.Add(thumb);inner.Children.Add(new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={label,Ui.Text(tool.Id,10,muted:true)}});
            var button=new Button{Padding=new Thickness(3),Content=inner,HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=$"{tool.Title} · {tool.Id}\n{tool.Description}\n{tool.Group} · {tool.DataType} · {tool.Engine}\n{(events.Length>0?string.Join("، ",events):"خصائص العرض والربط")}"};
            AutomationProperties.SetName(button,tool.Title);AutomationProperties.SetAutomationId(button,"ScreenTool."+tool.Id);
            var pin=new Button{Width=28,Padding=new Thickness(1),FontSize=16,ToolTip="تثبيت أو إلغاء تثبيت في المفضلة"};stars[tool.Id]=pin;
            AutomationProperties.SetName(pin,"مفضلة: "+tool.Title);
            pin.Click+=(_,_)=>{SaveShelf("favorite",tool.Id,Shelf("favorite",tool.Id)>0?0:1);_syncLibrary();};
            Point? down=null;button.Click+=(_,_)=>Ui.Run(()=>InsertTool(tool,null),tool.Title);
            button.PreviewMouseLeftButtonDown+=(_,e)=>down=e.GetPosition(button);
            button.PreviewMouseLeftButtonUp+=(_,_)=>down=null;
            button.PreviewMouseMove+=(_,e)=>{
                if(down is not {} point || e.LeftButton!=MouseButtonState.Pressed || (e.GetPosition(button)-point).Length<6)return;
                down=null;button.ReleaseMouseCapture();DragDrop.DoDragDrop(button,new DataObject("hh-component",tool.Id),DragDropEffects.Copy);
            };
            var row=new DockPanel{Margin=new Thickness(0,2,0,0)};DockPanel.SetDock(pin,Dock.Left);row.Children.Add(pin);row.Children.Add(button);return rowCache[tool.Id]=row;
        }
        void Refresh(bool reset)
        {
            string group=groups.SelectedItem as string??all;
            var search=!string.IsNullOrWhiteSpace(filter.Text);
            IEnumerable<ScreenTool> matches=ScreenCatalog.All.Where(x=>x.Matches(filter.Text));
            matches=group switch {fav=>matches.Where(x=>Shelf("favorite",x.Id)>0),recent=>ScreenCatalog.Recent(ScreenCatalog.All.Select(x=>(x.Id,Shelf("recent",x.Id)))).Select(id=>ScreenCatalog.ById[id]).Where(x=>x.Matches(filter.Text)),advanced=>matches.Where(x=>x.Advanced),all=>matches,_=>matches.Where(x=>x.Group==group)};
            var tools=matches.ToList();stack.Children.Clear();
            if(!search && group==all)tools=tools.OrderBy(t=>t.Advanced).ThenBy(t=>t.Group switch {"الأساسية"=>0,"الأشكال"=>1,"البطاقات"=>2,_=>3}).ToList();
            foreach(var part in tools.GroupBy(t=>group==recent?recent:group==all&&t.Advanced&&!search?advanced:t.Group))
            {
                var body=new StackPanel();
                void Populate(){if(body.Children.Count>0)return;foreach(var tool in part){var row=Row(tool);if(row.Parent is Panel previous)previous.Children.Remove(row);stars[tool.Id].Content=Shelf("favorite",tool.Id)>0?"★":"☆";body.Children.Add(row);}}
                var section=new Expander{Header=$"{part.Key}  ·  {part.Count()}",Content=body,Margin=new Thickness(0,4,0,2)};
                section.Expanded+=(_,_)=>Populate();stack.Children.Add(section);
                if(search || group!=all || part.Key=="الأساسية"){Populate();section.IsExpanded=true;}
            }
            hint.Text=tools.Count==0?"لا توجد أدوات مطابقة.":$"{tools.Count} أداة · انقر أو اسحب للّوحة";
            if(reset)scroll.ScrollToTop();
        }
        _syncLibrary=()=>{
            if(groups.SelectedItem is fav or recent)Refresh(false);
            else foreach(var (id,pin) in stars)pin.Content=Shelf("favorite",id)>0?"★":"☆";
        };
        _showGroup=group=>{filter.Clear();groups.SelectedItem=group;scroll.ScrollToTop();};
        filter.TextChanged+=(_,_)=>Refresh(true);groups.SelectionChanged+=(_,_)=>Refresh(true);
        filter.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){filter.Clear();e.Handled=true;}};
        Refresh(true);return root;
    }
}
