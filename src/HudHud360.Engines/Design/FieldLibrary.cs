using System.Globalization;
using HudHud360.Core.Common;
using HudHud360.Core.Localization;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

public sealed record FieldPreset(int Number,string Caption,string Code,int Category,string Tier,FieldType? Type,string Coverage,string Note)
{
    public bool Junction => Number is 226 or 239;
    public bool Self => Number is 227 or 228;
    public string Group => FieldLibrary.Categories[Category];
    public string Storage => Type is not { } t ? "—" : Junction ? "جدول ربط" : FieldTypeInfo.HasColumn(t) ? FieldTypeInfo.SqliteType(t) : "عند القراءة";
    public string Label => $"{Number}  ·  {Caption}    {Code}   —   {Coverage}";
}

public static partial class FieldLibrary
{
    public static FieldPreset? Find(int? number) => number is > 0 && number <= All.Count ? All[number.Value-1] : null;
    public static IEnumerable<FieldPreset> Search(string? term,string? tier=null,int category=0,bool availableOnly=true)
    {
        var keys=CaptionSearch.Key(term).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return All.Where(x=>(!availableOnly || x.Type!=null) && (tier==null || x.Tier==tier) && (category==0 || category==x.Category)
            && keys.All(k=>CaptionSearch.Matches($"{x.Caption} {x.Code} {x.Group} {x.Number}",k)));
    }

    // When a junction is requested the result is its table, not a fabricated scalar FK.
    public static (TableDef Table,FieldDef? Field) Insert(SystemDesign d,TableDef table,int number,string? title=null,TableDef? target=null,bool required=false)
    {
        var p=Find(number);
        if(p?.Type is not { } type || !d.Tables.Contains(table) || table.IsJunction)
            throw new HudHudException(ErrorCategory.Validation,"لا يمكن إضافة هذا القالب إلى الجدول.");
        var label=string.IsNullOrWhiteSpace(title)?p.Caption:title.Trim();
        FieldDef f;
        if(type==FieldType.Relation)
        {
            if(p.Self) target=table;
            if(target==null || !d.Tables.Contains(target) || target.IsJunction)
                throw new HudHudException(ErrorCategory.Validation,"اختر جدولاً مرتبطاً صالحاً.");
            var rel=DesignOps.AddRelation(d,target,table,p.Junction?RelationType.ManyToMany:number==224?RelationType.OneToOne:RelationType.OneToMany,
                number==237?ReferentialAction.Cascade:ReferentialAction.Restrict,label);
            if(p.Junction) return (d.Table(rel.JunctionTableId)!,null);
            f=table.Fields.Single(x=>x.Id==rel.ForeignKeyFieldId);
            f.DisplayName=label;f.Required=number==235 || (number!=234 && required);
        }
        else
        {
            var name=Identifiers.Suggest(p.Code,table.Fields.Select(x=>x.Name).Concat(SystemColumns.All),"Field");
            f=DesignOps.AddField(d,table,label,type,required,name);
        }
        var s=f.Settings;s.PresetNumber=number;f.Description=p.Caption+" / "+p.Code;
        if(type is FieldType.Secret) { f.HiddenInLists=true; s.ExcludeSearch=s.ExcludeFilter=s.DisableListSort=s.OmitDefaultReport=true; }
        if(type is FieldType.SingleChoice or FieldType.MultiChoice) s.Choices=Options(number).Split('|').ToList();
        if(type==FieldType.AutoNumber) { f.Unique=true; s.AutoNumberPadding=number==135?1:6; }
        if(type==FieldType.File) s.AllowedExtensions=number switch {
            199 or 219=>[".pdf"],200=>[".docx",".doc"],201=>[".xlsx",".xls"],202=>[".csv"],203=>[".txt"],
            204=>[".mp3",".wav",".ogg",".m4a"],205=>[".mp4",".webm",".mov"],206=>[".zip",".7z"],207=>[".png",".jpg"],
            208 or 209=>[".pdf",".jpg",".png",".tif",".tiff"],_=>[]};
        if(number is >=326 and <=350 && type==FieldType.Decimal){s.Decimals=4;s.Min=number is 336 or 342 or 350?null:0;}
        s.DisplayUnit=number switch {327 or 328=>"kg",329 or 330 or 331 or 334=>"m",332 or 664=>"m²",333=>"m³",335=>"km/h",336=>"°C",337=>"Pa",338=>"J",339=>"W",340=>"kg/m³",341=>"L/s",342=>"°",344=>"وحدة",379=>"h",_=>null};
        switch(number)
        {
            case 2:s.MaxLength=1024;break;
            case 4:s.MaxLength=4000;break;
            case 6:case 11:f.ReadOnly=true;break;
            case 7:f.Indexed=true;break;
            case 15:case 16:case 17:case 18:case 553:case 554:s.MaxLength=1_000_000;break;
            case 22:s.MaxLength=160;break;
            case 25:case 351:s.MaxLength=180;break;
            case 27:case 29:s.MaxLength=4096;s.DisableListSort=true;break;
            case 30:case 44:s.Decimals=null;break;
            case 31:s.Decimals=6;break;
            case 32:case 34:s.Min=0;break;
            case 33:case 35:s.Max=0;break;
            case 37:s.Min=0;s.Max=1;s.Decimals=6;break;
            case 38:case 132:case 485:case 508:s.Min=1;break;
            case 41:s.Decimals=4;break;
            case 42:s.Min=0;s.Max=100;break;
            case 57:s.MaxLength=3;break;
            case 59:s.Min=0;s.Decimals=8;break;
            case 70:s.Format="yyyy-MM-dd";break;
            case 76:case 81:s.Min=1;s.Max=9999;break;
            case 77:case 82:s.Min=1;s.Max=12;break;
            case 78:s.Min=1;s.Max=31;break;
            case 79:s.Min=1;s.Max=53;break;
            case 80:s.Min=1;s.Max=4;break;
            case 133:case 134:case 429:f.Unique=true;break;
            case 149:s.MaxLength=16;break;
            case 187:case 188:s.Min=number==187?-90:-180;s.Max=-s.Min;s.Decimals=7;break;
            case 213:case 375:case 396:case 437:case 438:case 439:case 509:case 599:case 600:case 601:case 602:case 664:case 677:case 678:s.Min=0;break;
            case 281:case 390:case 391:case 575:case 626:s.Min=0;s.Max=100;break;
            case 316:s.MinLength=4;s.MaxLength=12;break;
            case 347:s.Decimals=8;break;
            case 392:s.Min=0;s.Max=4;break;
            case 432:case 433:case 434:case 435:case 436:s.Decimals=3;break;
            case 571:s.Min=0;s.Max=10;break;
            case 574:s.RatingMax=10;break;
        }
        return (table,f);
    }
    private static string Options(int n)=>n switch {
        110 or 111 or 278 or 279 or 280 or 518 or 520 or 634 or 640=>"منخفض|متوسط|مرتفع|حرج",
        107 or 271 or 282 or 288 or 469 or 515 or 594 or 625=>"جديد|قيد التنفيذ|مكتمل|ملغى",
        115 or 431 or 524=>"قطعة|علبة|كرتون|كغ|لتر|متر",
        116=>"SAR|AED|EGP|YER|USD|EUR|KWD|QAR|OMR|BHD|IQD|JOD",
        117=>"السعودية|مصر|الإمارات|اليمن|العراق|الأردن|عمان|الكويت|قطر|البحرين",
        274 or 275 or 276 or 277=>"قيد المراجعة|مقبول|مرفوض",
        283=>"غير مدفوع|مدفوع جزئياً|مدفوع|مسترد",
        284=>"قيد التحضير|قيد الشحن|تم التسليم|مرتجع",
        285 or 505=>"جديد|مفهرس|مؤرشف|مستعار",
        287 or 377 or 395=>"حاضر|غائب|متأخر|بعذر",
        289 or 478 or 658=>"مسودة|ساري|موقوف|منتهي",
        290 or 394=>"نشط|موقوف|منقطع",
        309=>"محلي|قيد المزامنة|متزامن|تعارض",
        321 or 322 or 506=>"عام|داخلي|سري|سري للغاية",
        357=>"ذكر|أنثى|غير محدد",359=>"أعزب|متزوج|مطلق|أرمل",360=>"ابتدائي|متوسط|ثانوي|دبلوم|بكالوريوس|ماجستير|دكتوراه",
        376=>"سنوية|مرضية|طارئة|دون راتب",378=>"صباحي|مسائي|ليلي",386=>"الأول|الثاني|الصيفي",
        406=>"كشف|متابعة|طوارئ",412=>"انتظار|تحت الرعاية|خرج",445=>"وارد|صادر|تحويل|تسوية|مرتجع",
        455=>"متاح|قارب النفاد|نفد|محجوز",488 or 610=>"يعمل|متوقف|صيانة|مستبعد",494=>"وارد|صادر|داخلي",
        578=>"لا أوافق بشدة|لا أوافق|محايد|أوافق|أوافق بشدة",612=>"وقائية|تصحيحية|طارئة",
        624 or 628 or 639=>"مطابق|غير مطابق|مطابق جزئياً",653=>"مجدول|منعقد|مؤجل|ملغى",676=>"شاغر|مشغول|محجوز",
        689=>"منظورة|مؤجلة|محكوم فيها|مغلقة",_=>"خيار 1|خيار 2"};
}
