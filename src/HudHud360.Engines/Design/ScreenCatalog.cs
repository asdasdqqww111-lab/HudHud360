using HudHud360.Core.Localization;
using HudHud360.Domain.Ui;
using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Design;

public sealed record ScreenTool(string Id,string Title,string Group,ComponentType Type,string Icon,string Description,
    string DataType,string Engine,bool Advanced=false,Action<ComponentDef>? Configure=null,int? CardIndex=null,ActionType? Command=null)
{
    public string SearchKey {get;}=CaptionSearch.Key($"{Title} {Group} {Id} {Type} {Description} {Engine}");
    public bool Matches(string text)=>CaptionSearch.Key(text).Split(' ',StringSplitOptions.RemoveEmptyEntries).All(p=>SearchKey.Contains(p,StringComparison.OrdinalIgnoreCase));
    public void Apply(ComponentDef c)
    {
        if(c.Type!=Type)throw new ArgumentException(nameof(c));
        c.Props["ToolId"]=Id; Configure?.Invoke(c);
    }
}

/// <summary>Single catalog for search, drag payloads, commands and property defaults; persisted screens only need native components.</summary>
public static class ScreenCatalog
{
    public static readonly string[] CardIds=["Info","Count","Grid","SearchResults","NewForm","Latest","Actions","Details","Print","RefreshCount","Attachments","Dashboard","Notice","Custom","Navigate","Sum","Average","MonthCompare","Goal","Donut","Columns","Timeline","Query","User","Alerts","Today","Invoice","ReportExport","Collapsible","Progress","Feedback","MinMax","Image","Calendar","Kanban","FilterGrid","EditRecord","DateRange","NumericOverview","DiscountTax","RecordFinder","FocusSession","ScheduleHistory","AccountInbox","DistributionGrid","StatusOverview"];
    public static readonly IReadOnlyList<ScreenTool> All=Build();
    public static readonly IReadOnlyDictionary<string,ScreenTool> ById=All.ToDictionary(x=>x.Id);
    public static string[] Recent(IEnumerable<(string Id,double Rank)> values)=>values.Where(x=>x.Rank>0 && ById.ContainsKey(x.Id)).OrderByDescending(x=>x.Rank).Select(x=>x.Id).Distinct().Take(12).ToArray();
    private static List<ScreenTool> Build()
    {
        var list=new List<ScreenTool>();
        void Add(ComponentType type,string group,string icon,string description,string data="عرض",string engine="ScreenView",bool advanced=false,Action<ComponentDef>? init=null,string? id=null,string? title=null)=>
            list.Add(new(id??type.ToString(),title??ComponentInfo.ArabicNames[type],group,type,icon,description,data,engine,advanced,init));
        const string basic="الأساسية",input="الإدخال",data="البيانات",layout="التخطيط",clock="الوقت والتاريخ",chart="الرسوم والمؤشرات",files="الملفات والوسائط",actions="الأزرار والإجراءات",calc="الحسابات";
        Add(ComponentType.Label,basic,"T","نص ثابت أو تعبير يبدأ بعلامة =","نص");
        void Text(string id,string title,string icon,int size,string? bg=null,string? fg=null)=>Add(ComponentType.Label,basic,icon,"تسمية قابلة للتحرير والربط بتعبير","نص",id:id,title:title,init:c=>{
            c.Text=title;c.Width=300;c.Height=size+28;c.Props[PropKeys.FontSize]=size.ToString();c.Props[PropKeys.FontWeight]="Bold";
            if(bg!=null){c.Props[PropKeys.Background]=bg;c.Props[PropKeys.Foreground]=fg!;c.Props[PropKeys.Padding]="8";c.Props[PropKeys.Icon]=icon;c.Props[PropKeys.CornerRadius]="8";}
        });
        Text("Heading","عنوان رئيسي","H1",28);Text("Subheading","عنوان فرعي","H2",20);
        Text("Success","رسالة نجاح","✓",14,"#DCFCE7","#14532D");Text("Warning","رسالة تحذير","!",14,"#FEF3C7","#78350F");
        Text("Error","رسالة خطأ","×",14,"#FFE4E6","#881337");Text("InfoBanner","تنويه","i",14,"#DBEAFE","#1E3A8A");
        Add(ComponentType.Button,basic,"▣","اربط حدث النقر بمحرك الإجراءات","إجراء","ActionEngine");
        Add(ComponentType.Image,files,"▧","صورة محلية أو مسار بتعبير","صورة");
        Add(ComponentType.Card,layout,"▢","حاوية فارغة بعنوان وتنسيق وطي اختياري","مكونات");
        Add(ComponentType.Panel,layout,"▤","لوحة ذات حدود وحشوة","مكونات");
        foreach(var (mode,title,icon) in new[]{(LayoutMode.Absolute,"حاوية حرة","▢"),(LayoutMode.Stack,"تكديس عمودي","☰"),(LayoutMode.Wrap,"التفاف تلقائي","↵"),(LayoutMode.Grid,"شبكة بعمودين","▦"),(LayoutMode.Dock,"حاوية إرساء","⊞")})
            Add(ComponentType.Container,layout,icon,"ترتيب العناصر الداخلية وفق التخطيط المختار","مكونات",id:mode+"Container",title:title,init:c=>{c.Layout=mode;if(mode==LayoutMode.Grid)c.Props[PropKeys.GridColumns]="*,*";});
        Add(ComponentType.TabControl,layout,"▥","حاوية تبويبات قابلة للتسمية","مكونات");
        Add(ComponentType.Navigation,layout,"☰","يعرض وجهات النظام المتاحة","تنقل","RuntimeWindow");
        Add(ComponentType.Notification,basic,"◎","إشعارات المستخدم الحالي","إشعارات","NotificationService");
        Add(ComponentType.Profile,basic,"◉","اسم المستخدم وحسابه وأدواره الفعلية","جلسة","UserSession");
        Add(ComponentType.TextBox,input,"Ab","نص قصير أو قيمة أولية","نص");
        Add(ComponentType.TextBox,input,"¶","نص طويل مع عداد كلمات وأحرف","نص",id:"CountedText",title:"نص متعدد الأسطر بعدّاد",init:c=>{c.Props["Multiline"]="true";c.Props["Counter"]="true";c.Width=320;c.Height=118;});
        Add(ComponentType.RichTextBox,input,"B","تحرير نص غني","نص");Add(ComponentType.NumberBox,input,"№","قيمة رقمية لاستخدامها في المعادلات","رقم");
        Add(ComponentType.ComboBox,input,"⌕","تصفية فورية لاختيارات القائمة من قيم ثابتة أو جدول","قيمة","ScreenView / RecordService",false,c=>{c.Height=82;c.Props["Searchable"]="true";},"SearchableComboBox","قائمة منسدلة قابلة للبحث");
        Add(ComponentType.ComboBox,input,"▾","اختيار مفرد من قيم ثابتة أو جدول","قيمة");Add(ComponentType.MultiSelect,input,"☷","قائمة متعددة الاختيار","قائمة");
        Add(ComponentType.RadioButton,input,"◉","اختيار واحد من مجموعة","قيمة");Add(ComponentType.CheckBox,input,"☑","قيمة منطقية","منطقي");Add(ComponentType.ToggleSwitch,input,"◒","تبديل الحالة","منطقي");
        Add(ComponentType.SearchBox,data,"⌕","بحث في شبكة مرتبطة","نص","RecordService");
        Add(ComponentType.Slider,input,"━●","تحديد قيمة بين حدين بخطوة ثابتة","رقم","WidgetMath",init:c=>c.Props[PropKeys.Value]="50");
        Add(ComponentType.Rating,input,"★","من نجمة إلى خمس؛ انقر النجمة المحددة للتصفير","عدد صحيح","WidgetMath");
        Add(ComponentType.Stepper,input,"±","رفع أو خفض قيمة ضمن النطاق مع إدخال يدوي","رقم","WidgetMath");
        Add(ComponentType.ColorInput,input,"◩","اختيار لون وحفظ رمزه في متغير الشاشة","HEX","ColorPicker",init:c=>c.Props[PropKeys.Value]="#2563EB");
        Add(ComponentType.TextViewer,files,"≡","قراءة نص أو سجل والبحث داخله","نص","ScreenView",true);
        Add(ComponentType.TextViewer,files,"{}","تنسيق JSON محلياً كنص دون تنفيذ","JSON","System.Text.Json",true,c=>c.Props["JsonView"]="true","JsonViewer","عارض JSON");
        Add(ComponentType.FilePicker,files,"↥","اختيار مسار ملف","مسار");Add(ComponentType.Signature,files,"✎","التقاط توقيع لسجل","صورة","AttachmentService",true);
        Add(ComponentType.QrCode,files,"⌗","توليد رمز ثنائي الأبعاد من قيمة","نص","CodeImage");Add(ComponentType.Barcode,files,"║","تحويل قيمة إلى باركود","نص","CodeImage");
        Add(ComponentType.DatePicker,clock,"▦","اختيار تاريخ","تاريخ");Add(ComponentType.TimePicker,clock,"◷","وقت بصيغة HH:mm","وقت");
        Add(ComponentType.DateRange,clock,"↔","بداية ونهاية والفارق بالأيام","تاريخان","ScreenView");
        foreach(var (mode,title) in new[]{("Time","ساعة رقمية"),("Date","تاريخ اليوم"),("DateTime","التاريخ والوقت"),("Week","اليوم ورقم الأسبوع")})
            Add(ComponentType.Clock,clock,"◷","محدّث تلقائياً حسب توقيت الجهاز","وقت","WidgetMath",id:"Clock"+mode,title:title,init:c=>c.Props["ClockMode"]=mode);
        Add(ComponentType.Timer,clock,"◴","بدء وإيقاف واستئناف وتصفير","ثوانٍ","Stopwatch");
        Add(ComponentType.Timer,clock,"◵","ينفّذ حدث الانتهاء عند الصفر","ثوانٍ","Stopwatch",false,c=>{c.Props["Countdown"]="true";c.Props["Seconds"]="60";},"Countdown","عد تنازلي");
        foreach(var minutes in new[]{5,15,25,45})Add(ComponentType.Timer,clock,"◴",$"جلسة {minutes} دقيقة مع حدث انتهاء قابل للربط","ثوانٍ","Stopwatch",false,c=>{c.Props["Countdown"]="true";c.Props["Seconds"]=(minutes*60).ToString(global::System.Globalization.CultureInfo.InvariantCulture);},"Session"+minutes,$"مؤقت جلسة {minutes} دقيقة");
        foreach(var mode in WidgetMath.Calculations) Add(ComponentType.Calculator,calc,"±","عملية على قيمتين؛ الناتج متاح باسم العنصر","رقم","WidgetMath",true,c=>c.Props["Calculation"]=mode.Key,"Calc"+mode.Key,"حاسبة: "+mode.Label);
        foreach(var (type,icon,help,adv) in new[]{(ComponentType.DataGrid,"▦","سجلات أو نتائج استعلام للقراءة",false),(ComponentType.ListView,"☰","عرض السجلات واختيار سجل",false),(ComponentType.TreeView,"⑂","سجلات ذات علاقة أصل وفرع",true),(ComponentType.Form,"▤","إنشاء سجل أو تحريره",false),(ComponentType.RecordDetails,"▥","حقول السجل المحدد",false),(ComponentType.FilterPanel,"⏷","تطبيق شروط على عنصر بيانات",false),(ComponentType.AttachmentGallery,"▧","ملفات السجل المحدد",false),(ComponentType.Kanban,"▥","تنظيم السجلات حسب حالة",true),(ComponentType.Calendar,"▦","تقويم مرتبط بحقل تاريخ",true),(ComponentType.Timeline,"⋮","تسلسل السجلات حسب التاريخ",true),(ComponentType.Gantt,"▰","عرض مدد بين تاريخين",true)})
            Add(type,type==ComponentType.AttachmentGallery?files:data,icon,help,"سجلات","RecordService",adv);
        Add(ComponentType.Kpi,chart,"№","إحصاء أو مقارنة فترات","تجميع","RecordService.Kpi");
        Add(ComponentType.ProgressBar,chart,"▰","نسبة خطية مرتبطة بقيمة أو تعبير","رقم");
        Add(ComponentType.Gauge,chart,"◔","مؤشر حلقي لقيمة أو مجموع أو عدد من جدول","رقم","WidgetMath / RecordService.Kpi",init:c=>c.Props[PropKeys.Value]="65");
        foreach(var (kind,title,icon) in new[]{("Bar","أعمدة","▥"),("HorizontalBar","أشرطة أفقية","☰"),("Line","خطي","⌁"),("Area","مساحي","◢"),("Pie","دائري","◕"),("Donut","حلقي","◎"),("Funnel","قمعي","▽"),("Table","جدول تجميع","▦")})
            Add(ComponentType.Chart,chart,icon,"تجميع حسب حقل في جدول بيانات","تجميع","ChartControl / RecordService",kind is "Table" or "Funnel",c=>{c.Props[PropKeys.ChartType]=kind;c.Props[PropKeys.Aggregate]="Count";},"Chart"+kind,"رسم "+title);
        foreach(var sh in WidgetMath.Shapes) Add(ComponentType.Shape,"الأشكال",sh.Icon,"يمكن تغيير اللون والحد والدوران وربط حدث النقر","رسم متجهي","WidgetVisual",false,c=>{
            c.Props["ShapeKind"]=sh.Key;c.Props["StrokeWidth"]=sh.Open?"3":"1.5";
            if(sh.Key=="Vertical"){c.Width=18;c.Height=185;}else if(sh.Key=="Divider"){c.Width=220;c.Height=18;}
            else if(sh.Key is "Oval" or "Star" or "Plus" or "Hexagon" or "Heart")c.Width=c.Height;
        },"Shape"+sh.Key,sh.Title);
        foreach(var (command,title,icon) in new[]{(ActionType.Refresh,"تحديث الشاشة","↻"),(ActionType.OpenScreen,"فتح شاشة","→"),(ActionType.OpenDialog,"فتح حوار","▢"),(ActionType.OpenTab,"فتح تبويب","⊞"),(ActionType.Print,"طباعة تقرير","▤"),(ActionType.ExportPdf,"تصدير PDF","↓"),(ActionType.ExportXlsx,"تصدير Excel","↓"),(ActionType.ExportCsv,"تصدير CSV","↓")})
            list.Add(new("Button"+command,"زر "+title,actions,ComponentType.Button,icon,"إجراء جاهز قابل للتعديل من الأحداث","إجراء","ActionEngine",false,c=>{c.Text=title;c.Width=180;c.Props[PropKeys.Icon]=icon;},Command:command));
        for(int i=0;i<StudioCanvas.Cards.Length;i++)
        {
            if(i==13) continue; // the empty card is already a native tool
            var help=StudioCanvas.NeedsField(i)?"اختر جدولاً وحقلاً متوافقاً":StudioCanvas.NeedsTable(i)?"قالب مرتبط بجدول سجلات":i switch {8 or 27=>"اختر تقريراً",14=>"اختر شاشة",22=>"اختر استعلاماً محفوظاً",_=>"عناصر داخلية قابلة للتحرير"};
            list.Add(new("Card"+CardIds[i],"بطاقة "+StudioCanvas.Cards[i],"البطاقات",ComponentType.Card,"▣",help,"مكونات","StudioCanvas / ScreenView",i is 18 or 22 or 27 or 34 or 36,CardIndex:i));
        }
        return list;
    }
}
