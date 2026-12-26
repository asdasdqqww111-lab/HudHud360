using HudHud360.Domain.Ui;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using System.Globalization;

namespace HudHud360.Engines.Design;

// Only designer-defined, normalized paths can be used. No XAML or markup is loaded from a design.
public sealed record ShapeSpec(string Key,string Title,string Icon,string Path,bool Open=false);
public static class WidgetMath
{
    public static readonly IReadOnlyList<ShapeSpec> Shapes=[
        new("Rectangle","مستطيل","▭","M0 0H100V100H0Z"),
        new("Rounded","مستطيل مستدير","▢","M14 0H86Q100 0 100 14V86Q100 100 86 100H14Q0 100 0 86V14Q0 0 14 0Z"),
        new("Oval","دائرة أو شكل بيضاوي","◯","M50 0A50 50 0 1 1 50 100A50 50 0 1 1 50 0Z"),
        new("Triangle","مثلث","△","M50 0L100 100H0Z"),new("RightTriangle","مثلث قائم","◿","M0 0V100H100Z"),
        new("Decision","معيّن قرار","◇","M50 0L100 50 50 100 0 50Z"),
        new("Pentagon","خماسي","⬠","M50 0L100 38 81 100 19 100 0 38Z"),
        new("Hexagon","سداسي","⬡","M24 0H76L100 50 76 100H24L0 50Z"),
        new("Octagon","ثماني","⯃","M30 0H70L100 30V70L70 100H30L0 70V30Z"),
        new("Data","متوازي أضلاع للبيانات","▱","M24 0H100L76 100H0Z"),
        new("Trapezoid","شبه منحرف","⏢","M20 0H80L100 100H0Z"),
        new("Star","نجمة","★","M50 0L62 36 100 36 69 59 81 100 50 75 19 100 31 59 0 36 38 36Z"),
        new("Heart","قلب","♡","M50 100C-50 35 20 -30 50 17C80 -30 150 35 50 100Z"),
        new("Plus","علامة جمع","+","M34 0H66V34H100V66H66V100H34V66H0V34H34Z"),
        new("ArrowRight","سهم يمين","→","M0 30H58V0L100 50 58 100V70H0Z"),
        new("ArrowLeft","سهم يسار","←","M100 30H42V0L0 50 42 100V70H100Z"),
        new("ArrowUp","سهم أعلى","↑","M30 100V42H0L50 0 100 42H70V100Z"),
        new("ArrowDown","سهم أسفل","↓","M30 0V58H0L50 100 100 58H70V0Z"),
        new("DoubleArrow","سهم مزدوج","↔","M0 50L25 0V30H75V0L100 50 75 100V70H25V100Z"),
        new("Chevron","سهم مرحلة","❯","M0 0H66L100 50 66 100H0L34 50Z"),
        new("Ribbon","شريط عنوان","⚑","M0 0H100L84 50 100 100H0L16 50Z"),
        new("Bubble","فقاعة تعليق","▣","M0 0H100V77H45L20 100V77H0Z"),
        new("Document","مستند","▤","M0 0H78L100 22V100H0ZM78 0V22H100"),
        new("Database","أسطوانة قاعدة بيانات","▥","M0 15C0 -5 100 -5 100 15V85C100 105 0 105 0 85ZM0 15C0 35 100 35 100 15"),
        new("Terminal","بداية أو نهاية","⬭","M25 0H75C108 0 108 100 75 100H25C-8 100 -8 0 25 0Z"),
        new("Divider","فاصل أفقي","─","M0 50H100",true),new("Vertical","فاصل عمودي","│","M50 0V100",true),
        new("Diagonal","خط مائل","╱","M0 100L100 0",true),new("Connector","موصل بزاوية","↳","M0 0H50V100H100",true),
        new("Check","علامة صح","✓","M0 55L32 100 100 0",true)
    ];
    public static ShapeSpec Shape(ComponentDef c)=>Shapes.FirstOrDefault(v=>v.Key==c.Prop("ShapeKind"))??Shapes[0];
    public static double Finite(ComponentDef c,string key,double fallback,double min,double max)
    {
        var n=c.PropDouble(key,fallback);return double.IsFinite(n)?Math.Clamp(n,min,max):fallback;
    }
    public static (double Min,double Max,double Step) Limits(ComponentDef c)
    {
        var lo=Finite(c,PropKeys.Minimum,0,-1e12,1e12);var hi=Finite(c,PropKeys.Maximum,100,-1e12,1e12);
        if(hi<=lo)throw new HudHudException(ErrorCategory.Validation,"يجب أن يكون الحد الأعلى أكبر من الأدنى.");
        return (lo,hi,Math.Min(hi-lo,Finite(c,"Step",1,0.000001,1e12)));
    }
    public static double Fraction(double value,double lo,double hi)=>hi>lo && double.IsFinite(value)?Math.Clamp((value-lo)/(hi-lo),0,1):0;
    public static readonly (string Key,string Label)[] Calculations=[("Sum","جمع"),("Difference","فرق"),("Product","ضرب"),("Divide","قسمة"),("Percent","نسبة من مبلغ"),("Tax","الإجمالي بعد الضريبة"),("Discount","الصافي بعد الخصم")];
    public static decimal? Calculate(string? mode,decimal a,decimal b)
    {
        try{return mode switch {"Sum"=>a+b,"Difference"=>a-b,"Product"=>a*b,"Divide" when b!=0=>a/b,"Percent"=>a*b/100m,"Tax" when b>=0=>a+a*b/100m,"Discount" when b is >=0 and <=100=>a-a*b/100m,_=>(decimal?)null};}
        catch(OverflowException){return null;}
    }
    public static string FormatClock(DateTime at,string? mode)=>mode switch {"Date"=>at.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"Week"=>at.ToString("dddd",CultureInfo.GetCultureInfo("ar"))+" · "+ISOWeek.GetWeekOfYear(at),"DateTime"=>at.ToString("yyyy-MM-dd  HH:mm:ss",CultureInfo.InvariantCulture),_=>at.ToString("HH:mm:ss",CultureInfo.InvariantCulture)};
    public static string TimeText(int seconds)=>$"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}";
}
