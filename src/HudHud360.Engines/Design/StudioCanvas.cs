using HudHud360.Core.Common;
using HudHud360.Domain;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;

namespace HudHud360.Engines.Design;

/// <summary>Design-time operations that compile down to native, persisted components.</summary>
public static class StudioCanvas
{
    public static readonly string[] StyleKeys=[PropKeys.Background,PropKeys.Foreground,PropKeys.BorderColor,PropKeys.BorderThickness,PropKeys.Shadow,PropKeys.CornerRadius,PropKeys.FontFamily,PropKeys.FontSize,PropKeys.FontWeight,PropKeys.TextAlign,PropKeys.Padding,PropKeys.Margin,PropKeys.HoverBackground,"Fill","Stroke","StrokeWidth","Dashed","ShapeOpacity"];
    public static readonly string[] Cards=["معلومات","مؤشر عدد السجلات","جدول بيانات","بحث ونتائج","نموذج إدخال","قائمة سجلات","إجراءات السجلات","تفاصيل السجل","تقرير وطباعة","ملخص وحالة","مرفقات السجل","لوحة بيانات","تنبيه نصي","مخصصة","فتح شاشة",
        "مجموع مالي","متوسط القيم","مقارنة بالشهر السابق","هدف وإنجاز","توزيع حلقي","مقارنة بالأعمدة","نشاط زمني","استعلام محفوظ","ملف المستخدم","مركز التنبيهات","ساعة وتاريخ","حاسبة فاتورة","تصدير التقرير","سجل قابل للطي","تقدم تفاعلي","تقييم وملاحظات","ملخص حدود القيم","صورة ووصف","تقويم المواعيد","كانبان الحالة","لوحة تصفية ونتائج","تعديل السجل المحدد","نطاق زمني","ملخص رقمي شامل","احتساب الخصم والضريبة","بحث وبطاقة السجل","جلسة عمل محددة","مواعيد وسجل زمني","ملف المستخدم والتنبيهات","لوحة توزيع وسجلات","قائمة حالات تفاعلية"];
    static string Unique(ScreenDef s,string prefix) => Identifiers.Suggest(prefix,s.AllComponents().Select(x=>x.Name),"Control");
    public static int Sync(FormDef form,TableDef table)
    {
        if(form.TableId!=table.Id) throw new HudHudException(ErrorCategory.Validation,"الجدول لا يتبع النموذج.");
        var existing=form.AllFields.Select(f=>f.FieldId).ToHashSet();
        var section=new FormSection{Title="حقول إضافية", Columns=2};
        foreach(var f in table.OrderedFields.Where(f=>!existing.Contains(f.Id) && !f.Settings.HideInForms && f.Type is not (FieldType.Secret or FieldType.AutoNumber)))
            section.Fields.Add(new(){FieldId=f.Id, ReadOnly=f.ReadOnly || f.Type is FieldType.Calculated or FieldType.Formula, ColumnSpan=f.Type is FieldType.LongText or FieldType.RichText ? 2 : 1});
        if(section.Fields.Count>0) form.Sections.Add(section);
        return section.Fields.Count;
    }
    public static ComponentDef Wrap(ScreenDef s,IReadOnlyList<ComponentDef> children,string title)
    {
        if(s.Layout!=LayoutMode.Absolute || children.Any(c=>c.Locked || !s.Components.Contains(c)))
            throw new HudHudException(ErrorCategory.Validation,"اختر عناصر غير مقفلة من المستوى الأول في تخطيط حر.");
        var x=children.Count==0?16:children.Min(c=>c.X); var y=children.Count==0?16:children.Min(c=>c.Y);
        var layer=new ComponentDef{Type=ComponentType.Container,Name=Unique(s,"Layer"),Text=title, X=x,Y=y,Layout=LayoutMode.Absolute,
            Width=children.Count==0?420:children.Max(c=>c.X+c.Width)-x, Height=children.Count==0?260:children.Max(c=>c.Y+c.Height)-y,
            ZIndex=children.Count==0?s.Components.Select(c=>c.ZIndex).DefaultIfEmpty().Max()+1:children.Max(c=>c.ZIndex),Props={ [PropKeys.Layer]="true" }};
        foreach(var c in children.OrderBy(c=>c.ZIndex).ToList()) { s.Components.Remove(c); c.X-=x; c.Y-=y; layer.Children.Add(c); }
        s.Components.Add(layer); return layer;
    }
    public static void MoveToLayer(ScreenDef s,ComponentDef layer,IReadOnlyList<ComponentDef> items)
    {
        if(s.Layout!=LayoutMode.Absolute || !s.Components.Contains(layer) || !layer.PropBool(PropKeys.Layer) || layer.Layout!=LayoutMode.Absolute || layer.Locked || items.Count==0 || items.Distinct().Count()!=items.Count || items.Any(x=>x==layer || x.Locked || !s.Components.Contains(x)))
            throw new HudHudException(ErrorCategory.Validation,"اختر عناصر حرة غير مقفلة وطبقة مختلفة في جذر الشاشة.");
        var x=Math.Min(layer.X,items.Min(c=>c.X));var y=Math.Min(layer.Y,items.Min(c=>c.Y));
        var right=Math.Max(layer.X+layer.Width,items.Max(c=>c.X+c.Width));var bottom=Math.Max(layer.Y+layer.Height,items.Max(c=>c.Y+c.Height));
        foreach(var child in layer.Children){child.X+=layer.X-x;child.Y+=layer.Y-y;}
        var z=layer.Children.Select(c=>c.ZIndex).DefaultIfEmpty().Max();
        foreach(var c in items.OrderBy(c=>c.ZIndex).ToList()){s.Components.Remove(c);c.X-=x;c.Y-=y;c.ZIndex=++z;layer.Children.Add(c);}
        layer.X=x;layer.Y=y;layer.Width=right-x;layer.Height=bottom-y;
    }
    public static void Unwrap(ScreenDef s,ComponentDef layer)
    {
        if(!layer.PropBool(PropKeys.Layer)||layer.Locked||layer.Layout!=LayoutMode.Absolute||s.Layout!=LayoutMode.Absolute||!s.Components.Contains(layer))
            throw new HudHudException(ErrorCategory.Validation,"حدد طبقة حرة غير مقفلة من المستوى الأول.");
        var ordered=s.Components.OrderBy(c=>c.ZIndex).ToList(); var at=ordered.IndexOf(layer); ordered.RemoveAt(at);
        foreach(var c in layer.Children.OrderBy(c=>c.ZIndex)) { c.X+=layer.X; c.Y+=layer.Y; c.Visible &= layer.Visible; ordered.Insert(at++,c); }
        for(int i=0;i<ordered.Count;i++) ordered[i].ZIndex=i;
        s.Components=ordered;
    }
    public static void Reidentify(ScreenDef screen,List<ComponentDef> pasted)
    {
        var names=screen.AllComponents().Select(c=>c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var groups=new Dictionary<string,string>();
        var nodes=pasted.SelectMany(c=>c.SelfAndDescendants()).ToArray();
        foreach(var c in nodes)
        {
            var name=Identifiers.Suggest(c.Name+"Copy",names,"Control"); names.Add(name); map[c.Name]=name; c.Name=name;
            var id=Ids.New(); map[c.Id]=id;c.Id=id;
            if(c.GroupId is {} gid) { groups.TryAdd(gid,Ids.New()); c.GroupId=groups[gid]; }
        }
        foreach(var c in nodes)
        {
            foreach(var key in new[]{PropKeys.TargetComponent,PropKeys.SourceComponent})
                if(c.Prop(key) is {} target && map.TryGetValue(target,out var next)) c.Props[key]=next;
            foreach(var a in c.Events.Values.SelectMany(x=>x))
            {
                a.Id=Ids.New();
                if(a.P("Target") is {} target && map.TryGetValue(target,out var next)) a.Params["Target"]=next;
            }
        }
    }
    public static bool NeedsTable(int k)=>k is >=1 and <=7 or >=9 and <=11 or >=15 and <=21 or 28 or 31 or >=33 and <=36 or 38 or 40 or 42 or 44 or 45;
    public static bool NeedsField(int k)=>k is 15 or 16 or 18 or 19 or 20 or 21 or 31 or 33 or 34 or 38 or 42 or 44 or 45;
    public static bool AcceptField(int k,FieldDef f)=>FieldTypeInfo.HasColumn(f.Type) && f.Type is not (FieldType.Secret or FieldType.File or FieldType.Image or FieldType.Signature) && (k switch {
        15 or 16 or 18 or 31 or 38=>FieldTypeInfo.IsNumeric(f.Type),21 or 33 or 42=>FieldTypeInfo.IsDate(f.Type),34 or 45=>f.Type==FieldType.SingleChoice,_=>true});
    public static ComponentDef AddCard(SystemDesign d,ScreenDef s,int kind,string title,TableDef? t=null,string? destination=null, FieldDef? field=null,double goal=100)
    {
        if(kind<0 || kind>=Cards.Length || (NeedsTable(kind) && (t==null||!d.Tables.Contains(t))) || (kind is 8 or 27 && d.Report(destination)==null) || (kind==14 && d.Screen(destination)==null)
            || (kind==22 && !d.Queries.Any(q=>q.Id==destination)) || (NeedsField(kind) && (field==null || t?.Field(field.Id)!=field || !AcceptField(kind,field))) || (kind==18 && (!double.IsFinite(goal)||goal<=0||goal>1e12)))
            throw new HudHudException(ErrorCategory.Validation,"حدد مصدراً صالحاً للبطاقة.");
        var card = new ComponentDef{Type=ComponentType.Card,Name=Unique(s,"Card"),Text=title,Layout=LayoutMode.Absolute,X=16,Y=s.Components.Select(o=>o.Y+o.Height).DefaultIfEmpty().Max()+16,
            Width=Math.Clamp(s.Width-32,280,680),Height=170, Props={ [PropKeys.Shadow]="true",[PropKeys.CornerRadius]="10" }};
        var width=card.Width-36;
        var taken=s.AllComponents().Select(c=>c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ComponentDef Child(ComponentType type,double y,double h,string? text=null)
        {
            var name=Identifiers.Suggest(card.Name+type,taken,"Item"); taken.Add(name);
            var c=new ComponentDef{Type=type,Name=name,X=4,Y=y,Width=width,Height=h,Text=text};
            if(t!=null) c.Props[PropKeys.TableId]=t.Id;
            card.Height=Math.Max(card.Height,y+h+72);card.Children.Add(c); return c;
        }
        ComponentDef Count() { var k=Child(ComponentType.Kpi,0,108,$"عدد {t}"); k.Props[PropKeys.Aggregate]="Count"; return k; }
        var form=t==null?null:d.Forms.FirstOrDefault(f=>f.TableId==t.Id);
        ComponentDef Numeric(double y,string caption,string op)
        {
            var k=Child(ComponentType.Kpi,y,112,caption+" · "+field!.DisplayName);k.Props[PropKeys.ValueFieldId]=field.Id;k.Props[PropKeys.Aggregate]=op;return k;
        }
        switch(kind)
        {
            case 15: Numeric(0,"الإجمالي","Sum");break;
            case 16: Numeric(0,"المتوسط","Average");break;
            case 17: var period=Count();period.Props[PropKeys.ComparePrevious]="true";period.Props[PropKeys.Period]="month";break;
            case 18: var gauge=Child(ComponentType.Gauge,0,190,field!.DisplayName);gauge.Props[PropKeys.ValueFieldId]=field.Id;gauge.Props[PropKeys.Aggregate]="Sum";gauge.Props[PropKeys.Maximum]=goal.ToString(global::System.Globalization.CultureInfo.InvariantCulture);break;
            case 19: case 20: var chart=Child(ComponentType.Chart,0,265,field!.DisplayName); chart.Props[PropKeys.ChartType]=kind==19?"Donut":"Bar";chart.Props[PropKeys.GroupFieldId]=field.Id;chart.Props[PropKeys.Aggregate]="Count";break;
            case 21: case 33: Child(kind==21?ComponentType.Timeline:ComponentType.Calendar,0,360).Props[PropKeys.DateFieldId]=field!.Id;break;
            case 22: Child(ComponentType.DataGrid,0,300,d.Queries.Single(q=>q.Id==destination).Name).Props[PropKeys.QueryId]=destination!;break;
            case 23: Child(ComponentType.Profile,0,115);break;
            case 24: Child(ComponentType.Notification,0,290);break;
            case 25: Child(ComponentType.Clock,0,68);Child(ComponentType.Clock,76,52).Props["ClockMode"]="Date";break;
            case 26: Child(ComponentType.Calculator,0,182).Props["Calculation"]="Tax";break;
            case 27:
                int row=0;foreach(var (action,caption) in new[]{(ActionType.ExportPdf,"PDF"),(ActionType.ExportXlsx,"Excel"),(ActionType.ExportCsv,"CSV")})
                    Child(ComponentType.Button,row++*48,40,caption).Events["Click"]=[new(){Type=action,Params={["ReportId"]=destination!}}];break;
            case 28: card.Props["Collapsible"]="true";Child(ComponentType.ListView,0,250);break;
            case 29: var slider=Child(ComponentType.Slider,0,52);slider.Props[PropKeys.Value]="50";var meter=Child(ComponentType.Gauge,60,146);meter.Props[PropKeys.SourceComponent]=slider.Name;break;
            case 30: Child(ComponentType.Rating,0,52);var notes=Child(ComponentType.TextBox,60,100);notes.Props["Multiline"]="true";notes.Props["Counter"]="true";break;
            case 31: Numeric(0,"الأدنى","Min");Numeric(120,"الأعلى","Max");break;
            case 32: Child(ComponentType.Image,0,210); Child(ComponentType.Label,220,56,"وصف الصورة");break;
            case 34: Child(ComponentType.Kanban,0,360).Props[PropKeys.StatusFieldId]=field!.Id;break;
            case 35: var filters=Child(ComponentType.FilterPanel,0,60);filters.Props[PropKeys.TargetComponent]=Child(ComponentType.DataGrid,68,265).Name;break;
            case 36: var picker=Child(ComponentType.DataGrid,0,200);var edit=Child(ComponentType.Form,210,380);edit.Props[PropKeys.SourceComponent]=picker.Name;if(form!=null)edit.Props[PropKeys.FormId]=form.Id;break;
            case 38: Numeric(0,"المجموع","Sum");Numeric(120,"المتوسط","Average");Numeric(240,"الأدنى","Min");Numeric(360,"الأعلى","Max");break;
            case 39: Child(ComponentType.Calculator,0,180).Props["Calculation"]="Discount";Child(ComponentType.Calculator,194,180).Props["Calculation"]="Tax";break;
            case 40: var match=Child(ComponentType.DataGrid,54,230);Child(ComponentType.SearchBox,0,44).Props[PropKeys.TargetComponent]=match.Name;Child(ComponentType.RecordDetails,298,230).Props[PropKeys.SourceComponent]=match.Name;break;
            case 41: Child(ComponentType.Clock,0,66);var watch=Child(ComponentType.Timer,76,130);watch.Props["Countdown"]="true";watch.Props["Seconds"]="1500";break;
            case 42: Child(ComponentType.Calendar,0,340).Props[PropKeys.DateFieldId]=field!.Id;Child(ComponentType.Timeline,356,250).Props[PropKeys.DateFieldId]=field.Id;break;
            case 43: Child(ComponentType.Profile,0,116);Child(ComponentType.Notification,128,285);break;
            case 44: var dist=Child(ComponentType.Chart,0,254,field!.DisplayName);dist.Props[PropKeys.ChartType]="Donut";dist.Props[PropKeys.GroupFieldId]=field.Id;dist.Props[PropKeys.Aggregate]="Count";Child(ComponentType.DataGrid,268,262);break;
            case 45: Count();Child(ComponentType.Kanban,118,350).Props[PropKeys.StatusFieldId]=field!.Id;break;
            case 37: Child(ComponentType.DateRange,0,86);break;
            case 0: Child(ComponentType.Label,0,80,"أدخل وصف البطاقة من لوحة الخصائص"); break;
            case 1: Count(); break;
            case 4:
                var formBox=Child(ComponentType.Form,0,400); if(form!=null) formBox.Props[PropKeys.FormId]=form.Id; break;
            case 5: Child(ComponentType.ListView,0,240); break;
            case 8: Child(ComponentType.Button,0,42,"طباعة التقرير").Events["Click"]=[new(){Type=ActionType.Print,Params={ ["ReportId"]=destination! }}]; break;
            case 9: Count(); Child(ComponentType.Button,118,38,"تحديث المؤشر").Events["Click"]=[new(){Type=ActionType.Refresh,Params={ ["Target"]=card.Children[0].Name }}]; break;
            case 12: Child(ComponentType.Label,0,68,"اكتب نص التنبيه هنا").Props[PropKeys.FontWeight]="Bold"; break;
            case 13: break;
            case 14: Child(ComponentType.Button,0,42,d.Screen(destination)!.ToString()).Events["Click"]=[new(){Type=ActionType.OpenScreen,Params={ ["ScreenId"]=destination! }}]; break;
            default:
                if(kind==11)Count();
                var grid=Child(ComponentType.DataGrid,kind==11?116:kind is 3 or 6?50:0,230);
                grid.Props[PropKeys.ShowToolbar]="compact";
                if(form!=null) grid.Props[PropKeys.FormId]=form.Id;
                if(kind==3) Child(ComponentType.SearchBox,0,38).Props[PropKeys.TargetComponent]=grid.Name;
                if(kind==6)
                {
                    var refresh=Child(ComponentType.Button,0,38,"تحديث السجلات");
                    refresh.Events["Click"]=[new(){Type=ActionType.Refresh,Params={ ["Target"]=grid.Name }}];
                }
                if(kind is 7 or 10) Child(kind==7?ComponentType.RecordDetails:ComponentType.AttachmentGallery,240,180).Props[PropKeys.SourceComponent]=grid.Name;
                break;
        }
        s.Components.Add(card); s.Height=Math.Max(s.Height,card.Y+card.Height+16); return card;
    }
}
