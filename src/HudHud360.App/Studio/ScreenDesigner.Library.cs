using HudHud360.App.Infrastructure;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

public sealed partial class ScreenDesigner
{
    private Dictionary<string,string>? _style;
    private bool IsLocked(ComponentDef item)
    {
        for(ComponentDef? p=item;p!=null;p=ParentOf(p)) if(p.Locked) return true;
        return false;
    }
    private void CopyStyle()
    {
        if(Single is not {} item) { _info.Text="حدد عنصراً واحداً لنسخ التنسيق";return; }
        _style=item.Props.Where(x=>StudioCanvas.StyleKeys.Contains(x.Key)).ToDictionary();
        _info.Text="تم نسخ تنسيق "+item.Name;
    }
    private void PasteStyle()
    {
        var targets=Selected.Where(x=>!IsLocked(x)).ToList();
        if(_style==null||targets.Count==0) { _info.Text="انسخ تنسيقاً ثم حدد عناصر غير مقفلة";return; }
        _w.Change("لصق التنسيق",()=>{foreach(var c in targets) { foreach(var key in StudioCanvas.StyleKeys) c.Props.Remove(key); foreach(var pair in _style)c.Props[pair.Key]=pair.Value; }}); RenderAll();
    }
    private void MakeLayer()
    {
        if(Screen is not {} s) { Ui.Info("أنشئ شاشة أولاً."); return; }
        var name=Kit.Ask("طبقة جديدة","عنوان الطبقة:","طبقة "+(1+s.Components.Count(c=>c.PropBool(PropKeys.Layer))));
        if(string.IsNullOrWhiteSpace(name)) return;
        var selected=Selected; ComponentDef? layer=null;
        _w.Change("إنشاء طبقة",()=>layer=StudioCanvas.Wrap(s,selected,name.Trim()));
        _sel.Clear();_sel.Add(layer!.Id);RenderAll();
    }
    private void RenameLayer()
    {
        if(Single is not {} c || !c.PropBool(PropKeys.Layer)) { _info.Text="حدد طبقة أولاً"; return; }
        var name=Kit.Ask("إعادة التسمية","عنوان الطبقة:",c.Text);
        if(string.IsNullOrWhiteSpace(name)) return;
        _w.Change("عنوان الطبقة",()=>c.Text=name.Trim());RenderAll();
    }
    private void UnwrapLayer()
    {
        if(Screen is not {} s || Single is not {} c) { _info.Text="حدد طبقة أولاً"; return; }
        _w.Change("فك طبقة",()=>StudioCanvas.Unwrap(s,c)); _sel.Clear(); RenderAll();
    }
    private void InsertCard()
    {
        if(Screen is not {} s) { Ui.Info("أنشئ شاشة أولاً."); return; }
        var choice=Ui.Choose("مكتبة البطاقات","اختر بنية قابلة للتحرير",StudioCanvas.Cards);
        if(choice==null) return;
        int kind=Array.IndexOf(StudioCanvas.Cards,choice);
        var tool=ScreenCatalog.All.FirstOrDefault(x=>x.CardIndex==kind)??ScreenCatalog.ById["Card"];
        InsertTool(tool,null,kind);
    }
    private bool InsertCardTemplate(ScreenDef s,int kind,System.Windows.Point? at,ScreenTool tool)
    {
        Domain.Data.TableDef? table=null;Domain.Data.FieldDef? field=null; string? destination=null;
        if(StudioCanvas.NeedsTable(kind))
        {
            var tables=_w.Design.Tables.Where(t=>!t.IsJunction && (!StudioCanvas.NeedsField(kind)||t.Fields.Any(f=>StudioCanvas.AcceptField(kind,f)))).ToList();
            if(tables.Count==0) { Ui.Info(kind switch {21 or 33=>"أضف حقل تاريخ إلى جدول أولاً.",34=>"أضف حقل اختيار واحد للحالة أولاً.",15 or 16 or 18 or 31=>"أضف حقلًا رقميًا إلى جدول أولاً.",_=>"أنشئ جدولاً بحقل متوافق أولاً."}); return false; }
            table=Ui.Choose("مصدر البيانات","الجدول:",tables); if(table==null)return false;
            if(StudioCanvas.NeedsField(kind)){
                field=Ui.Choose("ربط البطاقة","الحقل:",table.OrderedFields.Where(f=>StudioCanvas.AcceptField(kind,f)),f=>f.DisplayName);
                if(field==null)return false;
            }
        }
        if(kind is 8 or 27) { if(_w.Design.Reports.Count==0){Ui.Info("أنشئ تقريراً أولاً.");return false;} destination=Ui.Choose("التقرير","التقرير:",_w.Design.Reports)?.Id; if(destination==null)return false; }
        if(kind==14) { destination=Ui.Choose("وجهة البطاقة","الشاشة:",_w.Design.Screens)?.Id; if(destination==null)return false; }
        if(kind==22) { if(_w.Design.Queries.Count==0){Ui.Info("أنشئ استعلاماً أولاً.");return false;}destination=Ui.Choose("الاستعلام","المصدر:",_w.Design.Queries,q=>q.Name)?.Id; if(destination==null)return false; }
        double goal=100;
        if(kind==18){var raw=Kit.Ask("الهدف","القيمة المستهدفة:","100");if(raw==null)return false;if(!Core.Expressions.Values.TryNumber(raw,out var v)|| v<=0 || v>1000000000000m){Ui.Info("اختر هدفاً موجباً لا يتجاوز تريليوناً.");return false;}goal=(double)v;}
        var title=Kit.Ask("بطاقة جديدة","عنوان البطاقة:",StudioCanvas.Cards[kind]); if(string.IsNullOrWhiteSpace(title))return false;
        ComponentDef? card=null;
        _w.Change("إدراج بطاقة",()=>{
            var oldHeight=s.Height;
            card=StudioCanvas.AddCard(_w.Design,s,kind,title.Trim(),table,destination,field,goal);card.Props["ToolId"]=tool.Id;
            card.ZIndex=s.Components.Max(x=>x.ZIndex)+1;
            if(at is {} point && s.Layout==LayoutMode.Absolute){card.X=Math.Max(0,Snap(point.X-10));card.Y=Math.Max(0,Snap(point.Y-10));s.Height=Math.Max(oldHeight,card.Y+card.Height+16);s.Width=Math.Max(s.Width,card.X+card.Width+12);}
        });
        _sel.Clear(); _sel.Add(card!.Id); RenderAll();
        if(_visuals.TryGetValue(card.Id,out var element)) element.BringIntoView();
        return true;
    }
}
