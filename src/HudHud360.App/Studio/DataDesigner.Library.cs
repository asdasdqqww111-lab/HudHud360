using System.Windows;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Data;
using HudHud360.Engines.Design;

namespace HudHud360.App.Studio;

public sealed partial class DataDesigner
{
    private void Library()
    {
        if(Table is not { IsJunction:false } t){Ui.Info("اختر جدول بيانات عادياً أولاً.");return;}
        var d=new FormDialog("مكتبة الحقول — "+t.DisplayName,740,"إضافة إلى الجدول");
        var search=d.Add("بحث بالعربية أو بالمعرف التقني أو الرقم",new TextBox());
        var tier=new ComboBox{ItemsSource=new[]{"كل المستويات","أساسية","متقدمة","متخصصة"},SelectedIndex=0,MinWidth=150};
        var category=new ComboBox{ItemsSource=FieldLibrary.Categories.Select((s,i)=>i==0?"كل الفئات":s).ToArray(),SelectedIndex=0,MinWidth=260};
        var all=new CheckBox{Content="عرض غير المتاح",VerticalAlignment=VerticalAlignment.Center};
        d.AddElement(Kit.Tools(tier,category,all));
        var count=Ui.Text("",12,muted:true);Kit.LiveStatus(count);d.AddElement(count);
        var list=new ListBox{Height=220,DisplayMemberPath=nameof(FieldPreset.Label)};d.AddElement(list);
        var details=Ui.Text("",13,wrap:true);d.AddElement(Kit.Panel(details));
        var title=d.Add("الاسم الظاهر (اختياري)",new TextBox());
        var req=new CheckBox{Content="حقل مطلوب"};d.AddElement(req);
        var target=new ComboBox{ItemsSource=_w.Design.Tables.Where(x=>!x.IsJunction).ToList()};
        var parent=Kit.Row("الجدول المرتبط",target);d.AddElement(parent);
        void Update()
        {
            var p=list.SelectedItem as FieldPreset;
            details.Text=p==null?"لا توجد نتائج":$"{p.Group}  /  {p.Tier}  ·  {p.Type}  ·  {p.Storage}\n{p.Note}"+(p.Number==237?"\nتحذير: الحذف المتتالي يشمل السجلات التابعة.":"");
            parent.Visibility=p?.Type==FieldType.Relation && !p.Self?Visibility.Visible:Visibility.Collapsed;
            req.IsEnabled=p is {Junction:false} && p.Number is not (234 or 235) && p.Type is not (FieldType.Formula or FieldType.Calculated or FieldType.AutoNumber);
            req.IsChecked=p?.Number==235;
            d.OkButton.IsEnabled=p?.Type!=null;
        }
        void Refresh()
        {
            var rows=FieldLibrary.Search(search.Text,tier.SelectedIndex>0?tier.SelectedItem as string:null,category.SelectedIndex,all.IsChecked!=true).ToList();
            count.Text=$"{rows.Count} نتيجة  ·  {rows.Count(x=>x.Type!=null)} متاحة للإضافة";
            list.ItemsSource=rows;list.SelectedIndex=rows.Count>0?0:-1;Update();
        }
        search.TextChanged+=(_,_)=>Refresh();tier.SelectionChanged+=(_,_)=>Refresh();category.SelectionChanged+=(_,_)=>Refresh();all.Click+=(_,_)=>Refresh();
        list.SelectionChanged+=(_,_)=>Update();Refresh();
        d.Validate=()=>list.SelectedItem is not FieldPreset {Type:not null} p?"اختر قالباً متاحاً.":p.Type==FieldType.Relation && !p.Self && target.SelectedItem==null?"حدّد الجدول المرتبط.":null;
        if(d.ShowDialog()!=true || list.SelectedItem is not FieldPreset choice)return;
        if(choice.Number==237 && !Ui.Confirm("الحذف المتتالي قد يحذف السجلات التابعة عند حذف الأصل. إنشاء هذه العلاقة؟",danger:true,yes:"إنشاء"))return;
        (TableDef Table,FieldDef? Field) created=(t,null);
        _w.Change("إضافة "+choice.Caption,()=>created=FieldLibrary.Insert(_w.Design,t,choice.Number,title.Text,target.SelectedItem as TableDef,req.IsChecked==true));
        if(created.Field==null){Open(created.Table.Id);return;}
        _fieldId=created.Field.Id;BuildTable();_fields.ScrollIntoView(_fields.SelectedItem);
    }

    private void FieldUsage(FieldDef f)
    {
        var s=f.Settings;
        var panel=new StackPanel();
        if(FieldLibrary.Find(s.PresetNumber) is {} preset)
            panel.Children.Add(Ui.Text($"{preset.Number} · {preset.Code} · {preset.Group}\n{preset.Note}",12,wrap:true));
        var storage=FieldTypeInfo.HasColumn(f.Type)?FieldTypeInfo.SqliteType(f.Type):"عند القراءة";
        panel.Children.Add(Ui.Text($"{storage} · المفتاح الأساسي للنظام: id · مفتاح أجنبي: "+(f.Type==FieldType.Relation?"نعم":"لا"),12,wrap:true));
        panel.Children.Add(Kit.Row("الوصف",Kit.Text(_w,"وصف",()=>f.Description,v=>f.Description=v,multiline:true)));
        panel.Children.Add(Kit.Check(_w,"عرض في نماذج السجلات",()=>!s.HideInForms,v=>s.HideInForms=!v));
        if(f.Type is not (FieldType.Secret or FieldType.Signature))
        {
            if(FieldTypeInfo.HasColumn(f.Type))panel.Children.Add(Kit.Check(_w,"تضمين في بحث السجلات",()=>!s.ExcludeSearch,v=>s.ExcludeSearch=!v));
            if(f.Type!=FieldType.RichText)panel.Children.Add(Kit.Check(_w,"إتاحة في محرر الفلاتر",()=>!s.ExcludeFilter,v=>s.ExcludeFilter=!v));
            if(f.Type is not (FieldType.Image or FieldType.File or FieldType.RichText or FieldType.LongText))panel.Children.Add(Kit.Check(_w,"تضمين في التقارير المولّدة",()=>!s.OmitDefaultReport,v=>s.OmitDefaultReport=!v));
        }
        panel.Children.Add(Kit.Check(_w,"فرز عمود شبكة السجلات",()=>!s.DisableListSort,v=>s.DisableListSort=!v));
        panel.Children.Add(Ui.Text("خيارات العرض لا تغيّر صلاحيات الوصول أو التقارير المحفوظة.",11,muted:true,wrap:true));
        panel.Children.Add(Ui.Btn("إدارة صلاحيات الحقول",()=>_w.Show<SecurityDesigner>()));
        _inspector.Children.Add(new Expander{Header="القالب والاستخدام والصلاحيات",Content=panel,IsExpanded=s.PresetNumber!=null});
    }
}
