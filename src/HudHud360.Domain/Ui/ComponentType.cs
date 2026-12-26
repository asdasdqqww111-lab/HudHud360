namespace HudHud360.Domain.Ui;

public enum ComponentType
{
    Label, TextBox, RichTextBox, NumberBox, DatePicker, TimePicker, ComboBox, MultiSelect, CheckBox, RadioButton,
    ToggleSwitch, Button, DataGrid, ListView, TreeView, Image, FilePicker, SearchBox, FilterPanel, TabControl,
    Chart, ProgressBar, Card, Panel, Container, Navigation, Signature, QrCode, Barcode, Calendar, Timeline, Kanban,
    Gantt, Kpi, Notification, AttachmentGallery, RecordDetails, Form,
    Shape, Slider, Rating, Stepper, ColorInput, Gauge, Clock, Timer, Calculator, Profile, TextViewer, DateRange
}

public enum LayoutMode { Absolute, Grid, Stack, Dock, Wrap }

public static class ComponentInfo
{
    public static readonly IReadOnlyDictionary<ComponentType, string> ArabicNames = new Dictionary<ComponentType, string>
    {
        [ComponentType.Label] = "نص ثابت", [ComponentType.TextBox] = "مربع نص", [ComponentType.RichTextBox] = "نص منسق",
        [ComponentType.NumberBox] = "حقل رقمي", [ComponentType.DatePicker] = "منتقي تاريخ", [ComponentType.TimePicker] = "منتقي وقت",
        [ComponentType.ComboBox] = "قائمة منسدلة", [ComponentType.MultiSelect] = "اختيار متعدد", [ComponentType.CheckBox] = "مربع اختيار",
        [ComponentType.RadioButton] = "زر خيار", [ComponentType.ToggleSwitch] = "مفتاح تبديل", [ComponentType.Button] = "زر",
        [ComponentType.DataGrid] = "جدول بيانات", [ComponentType.ListView] = "قائمة عرض", [ComponentType.TreeView] = "شجرة",
        [ComponentType.Image] = "صورة", [ComponentType.FilePicker] = "منتقي ملف", [ComponentType.SearchBox] = "مربع بحث",
        [ComponentType.FilterPanel] = "لوحة تصفية", [ComponentType.TabControl] = "تبويبات", [ComponentType.Chart] = "رسم بياني",
        [ComponentType.ProgressBar] = "شريط تقدم", [ComponentType.Card] = "بطاقة", [ComponentType.Panel] = "لوحة",
        [ComponentType.Container] = "حاوية", [ComponentType.Navigation] = "قائمة تنقل", [ComponentType.Signature] = "توقيع",
        [ComponentType.QrCode] = "رمز QR", [ComponentType.Barcode] = "باركود", [ComponentType.Calendar] = "تقويم",
        [ComponentType.Timeline] = "خط زمني", [ComponentType.Kanban] = "لوحة كانبان", [ComponentType.Gantt] = "مخطط جانت",
        [ComponentType.Kpi] = "مؤشر أداء", [ComponentType.Notification] = "إشعارات", [ComponentType.AttachmentGallery] = "معرض المرفقات",
        [ComponentType.Shape]="شكل هندسي", [ComponentType.Slider]="شريط تمرير رقمي", [ComponentType.Rating]="تقييم بالنجوم",
        [ComponentType.Stepper]="رقم بزيادة ونقصان", [ComponentType.ColorInput]="منتقي الألوان", [ComponentType.Gauge]="مقياس إنجاز",
        [ComponentType.Clock]="ساعة رقمية", [ComponentType.Timer]="ساعة إيقاف", [ComponentType.Calculator]="حاسبة",
        [ComponentType.Profile]="ملف المستخدم الحالي", [ComponentType.TextViewer]="عارض نص قابل للبحث", [ComponentType.DateRange]="نطاق تاريخين",
        [ComponentType.RecordDetails] = "تفاصيل السجل", [ComponentType.Form] = "نموذج",
    };

    public static bool IsContainer(ComponentType t) => t is ComponentType.Card or ComponentType.Panel or ComponentType.Container or ComponentType.TabControl;

    public static (double W, double H) DefaultSize(ComponentType t) => t switch
    {
        ComponentType.Label => (160, 32), ComponentType.Button => (130, 38), ComponentType.CheckBox or ComponentType.RadioButton or ComponentType.ToggleSwitch => (160, 30),
        ComponentType.TextBox or ComponentType.NumberBox or ComponentType.DatePicker or ComponentType.TimePicker or ComponentType.ComboBox or ComponentType.SearchBox => (220, 34),
        ComponentType.DataGrid or ComponentType.Kanban or ComponentType.Gantt or ComponentType.Calendar => (640, 340),
        ComponentType.Chart => (420, 280), ComponentType.Kpi => (220, 110), ComponentType.ProgressBar => (240, 22),
        ComponentType.QrCode => (140, 140), ComponentType.Barcode => (240, 90), ComponentType.Signature => (320, 160),
        ComponentType.Form or ComponentType.RecordDetails => (420, 360), ComponentType.Card or ComponentType.Panel or ComponentType.Container or ComponentType.TabControl => (420, 260),
        ComponentType.Shape => (160,112), ComponentType.Stepper or ComponentType.Slider or ComponentType.Rating or ComponentType.ColorInput => (250,48),
        ComponentType.Gauge => (230,168), ComponentType.Clock => (250,70), ComponentType.Timer => (310,110), ComponentType.Calculator => (340,170),
        ComponentType.TextViewer => (400,250), ComponentType.Profile => (320,108), ComponentType.DateRange => (355,72),
        _ => (300, 200)
    };
}
