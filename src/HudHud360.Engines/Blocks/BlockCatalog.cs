using HudHud360.Domain.Logic;

namespace HudHud360.Engines.Blocks;

/// <summary>Built-in block definitions (15 categories). BlockIds are stable and versioned.</summary>
public static class BlockCatalog
{
    private static PortDef In(string name, string label, PortType t, bool req = false) => new() { Name = name, Label = label, Type = t, Direction = PortDirection.Input, Required = req };
    private static PortDef Out(string name, string label, PortType t) => new() { Name = name, Label = label, Type = t, Direction = PortDirection.Output };
    private static BlockPropertyDef Prop(string name, string label, string editor = "text", bool req = false, string? def = null, params string[] choices) =>
        new() { Name = name, Label = label, Editor = editor, Required = req, Default = def, Choices = [.. choices] };
    private static PortDef FlowIn => In("in", "تنفيذ", PortType.Flow);
    private static PortDef FlowOut => Out("next", "التالي", PortType.Flow);

    private static BlockDefinition B(string id, string name, BlockCategory cat, string icon, string desc, PortDef[] ports, params BlockPropertyDef[] props) =>
        new() { BlockId = id, Name = name, Category = cat, Icon = icon, Description = desc, Ports = [.. ports], Properties = [.. props] };

    public static readonly IReadOnlyList<BlockDefinition> All =
    [
        // Automation / triggers
        B("auto.start", "بداية يدوية", BlockCategory.Automation, "▶", "نقطة بداية التنفيذ عند تشغيل المخطط من زر أو يدوياً.", [Out("next", "ابدأ", PortType.Flow), Out("record", "السجل الحالي", PortType.Record)]),
        B("auto.on_record", "عند حدث على سجل", BlockCategory.Automation, "⚡", "يبدأ التنفيذ تلقائياً عند إضافة أو تعديل أو حذف سجل في جدول.", [Out("next", "ابدأ", PortType.Flow), Out("record", "السجل", PortType.Record)],
            Prop("table", "الجدول", "table", true), Prop("event", "الحدث", "choice", true, "created", "created", "updated", "deleted")),
        B("auto.for_each", "لكل سجل", BlockCategory.Automation, "🔁", "يكرر التنفيذ لكل سجل في قائمة.", [FlowIn, In("list", "القائمة", PortType.RecordList, true), Out("body", "لكل عنصر", PortType.Flow), Out("item", "العنصر", PortType.Record), Out("done", "بعد الانتهاء", PortType.Flow)]),
        // Data
        B("data.query", "جلب سجلات", BlockCategory.Data, "🗃", "يجلب سجلات من جدول مع شرط اختياري.", [Out("list", "السجلات", PortType.RecordList), Out("count", "العدد", PortType.Number)],
            Prop("table", "الجدول", "table", true), Prop("field", "حقل الشرط", "field"), Prop("operator", "العامل", "choice", false, "Equals", "Equals", "NotEquals", "GreaterThan", "LessThan", "Contains", "IsEmpty", "IsNotEmpty"), Prop("value", "القيمة"), Prop("limit", "الحد الأقصى", "number", false, "1000")),
        B("data.get", "جلب سجل برقم", BlockCategory.Data, "📄", "يجلب سجلاً واحداً برقمه.", [In("id", "رقم السجل", PortType.Number, true), Out("record", "السجل", PortType.Record)], Prop("table", "الجدول", "table", true)),
        B("data.create", "إنشاء سجل", BlockCategory.Data, "➕", "ينشئ سجلاً جديداً. القيم بصيغة: الحقل=القيمة أو الحقل==معادلة (سطر لكل حقل).", [FlowIn, In("a", "قيمة a", PortType.Any), In("b", "قيمة b", PortType.Any), FlowOut, Out("id", "رقم السجل", PortType.Number)],
            Prop("table", "الجدول", "table", true), Prop("values", "القيم", "multiline", true)),
        B("data.update", "تعديل سجل", BlockCategory.Data, "✎", "يعدل حقلاً في سجل.", [FlowIn, In("record", "السجل", PortType.Record, true), In("value", "القيمة", PortType.Any), FlowOut], Prop("field", "الحقل", "field", true), Prop("value", "قيمة/معادلة (إن لم يُوصل منفذ القيمة)")),
        B("data.delete", "حذف سجل", BlockCategory.Data, "🗑", "يحذف سجلاً (مع فحص العلاقات).", [FlowIn, In("record", "السجل", PortType.Record, true), FlowOut]),
        B("data.count", "عدد السجلات", BlockCategory.Data, "#", "يحسب عدد السجلات في جدول.", [Out("count", "العدد", PortType.Number)], Prop("table", "الجدول", "table", true), Prop("field", "حقل الشرط", "field"), Prop("value", "يساوي")),
        B("data.field", "قيمة حقل", BlockCategory.Data, "🔎", "يستخرج قيمة حقل من سجل.", [In("record", "السجل", PortType.Record, true), Out("value", "القيمة", PortType.Any), Out("text", "كنص", PortType.Text)], Prop("field", "الحقل", "field", true)),
        // Calculation
        B("calc.number", "رقم ثابت", BlockCategory.Calculation, "1", "قيمة رقمية ثابتة.", [Out("out", "الرقم", PortType.Number)], Prop("value", "القيمة", "number", true, "0")),
        B("calc.text", "نص ثابت", BlockCategory.Calculation, "T", "قيمة نصية ثابتة.", [Out("out", "النص", PortType.Text)], Prop("value", "النص", "text", true)),
        B("calc.bool", "منطقي ثابت", BlockCategory.Calculation, "◐", "صح أو خطأ.", [Out("out", "القيمة", PortType.Boolean)], Prop("value", "القيمة", "bool", true, "true")),
        B("calc.today", "تاريخ اليوم", BlockCategory.Calculation, "📅", "تاريخ اليوم.", [Out("out", "التاريخ", PortType.Date)]),
        B("calc.math", "عملية حسابية", BlockCategory.Calculation, "∑", "يجري عملية على رقمين.", [In("a", "أ", PortType.Number, true), In("b", "ب", PortType.Number, true), Out("out", "الناتج", PortType.Number)], Prop("op", "العملية", "choice", true, "+", "+", "-", "*", "/", "%", "max", "min")),
        B("calc.concat", "دمج نصوص", BlockCategory.Calculation, "⧉", "يدمج نصين.", [In("a", "أ", PortType.Text), In("b", "ب", PortType.Text), Out("out", "النص", PortType.Text)], Prop("separator", "الفاصل")),
        B("calc.to_text", "تحويل إلى نص", BlockCategory.Calculation, "→T", "يحول أي قيمة إلى نص.", [In("value", "القيمة", PortType.Any, true), Out("out", "النص", PortType.Text)]),
        B("calc.to_number", "تحويل إلى رقم", BlockCategory.Calculation, "→1", "يحول نصاً إلى رقم (يفشل إذا لم يكن رقماً صالحاً).", [In("value", "القيمة", PortType.Any, true), Out("out", "الرقم", PortType.Number)]),
        B("calc.expression", "معادلة", BlockCategory.Calculation, "ƒ", "معادلة آمنة تستخدم a و b و c.", [In("a", "a", PortType.Any), In("b", "b", PortType.Any), In("c", "c", PortType.Any), Out("out", "الناتج", PortType.Any)], Prop("expression", "المعادلة", "expression", true)),
        // Condition
        B("cond.if", "إذا", BlockCategory.Condition, "◇", "يتفرع التنفيذ حسب شرط.", [FlowIn, In("condition", "الشرط", PortType.Boolean, true), Out("then", "صح", PortType.Flow), Out("else", "خطأ", PortType.Flow)]),
        B("cond.compare", "مقارنة", BlockCategory.Condition, "⋚", "يقارن قيمتين.", [In("a", "أ", PortType.Any, true), In("b", "ب", PortType.Any), Out("out", "النتيجة", PortType.Boolean)], Prop("op", "العامل", "choice", true, "=", "=", "!=", ">", "<", ">=", "<=", "contains", "empty"), Prop("value", "قيمة ب (إن لم يوصل)")),
        B("cond.and", "و", BlockCategory.Condition, "∧", "صح إذا تحقق الشرطان.", [In("a", "أ", PortType.Boolean, true), In("b", "ب", PortType.Boolean, true), Out("out", "النتيجة", PortType.Boolean)]),
        B("cond.or", "أو", BlockCategory.Condition, "∨", "صح إذا تحقق أحد الشرطين.", [In("a", "أ", PortType.Boolean, true), In("b", "ب", PortType.Boolean, true), Out("out", "النتيجة", PortType.Boolean)]),
        B("cond.not", "ليس", BlockCategory.Condition, "¬", "يعكس الشرط.", [In("a", "الشرط", PortType.Boolean, true), Out("out", "النتيجة", PortType.Boolean)]),
        // Validation
        B("valid.not_empty", "غير فارغ", BlockCategory.Validation, "✓", "يتحقق أن القيمة غير فارغة.", [In("value", "القيمة", PortType.Any, true), Out("out", "صالح", PortType.Boolean)]),
        B("valid.regex", "مطابقة نمط", BlockCategory.Validation, "※", "يتحقق من مطابقة النص لنمط.", [In("value", "النص", PortType.Text, true), Out("out", "صالح", PortType.Boolean)], Prop("pattern", "النمط", "text", true)),
        B("valid.assert", "تأكيد صحة", BlockCategory.Validation, "⛔", "يوقف التنفيذ برسالة إذا لم يتحقق الشرط.", [FlowIn, In("condition", "الشرط", PortType.Boolean, true), FlowOut], Prop("message", "رسالة الخطأ", "text", true)),
        // Notification / Action
        B("notify.send", "إرسال إشعار", BlockCategory.Notification, "🔔", "يرسل إشعاراً محلياً.", [FlowIn, In("text", "النص", PortType.Text), FlowOut], Prop("title", "العنوان", "text", true), Prop("body", "النص"), Prop("important", "مهم", "bool")),
        B("action.message", "عرض رسالة", BlockCategory.Action, "💬", "يعرض رسالة للمستخدم.", [FlowIn, In("text", "النص", PortType.Text), FlowOut], Prop("title", "العنوان", "text", false, "رسالة"), Prop("message", "الرسالة")),
        B("action.audit", "تسجيل حدث تدقيق", BlockCategory.Action, "📝", "يكتب حدثاً في سجل التدقيق.", [FlowIn, In("text", "التفاصيل", PortType.Text), FlowOut], Prop("operation", "العملية", "text", true)),
        // Workflow
        B("wf.run", "تشغيل سير عمل", BlockCategory.Workflow, "⚙", "يشغل سير عمل على سجل.", [FlowIn, In("record", "السجل", PortType.Record), FlowOut], Prop("workflow", "سير العمل", "workflow", true)),
        B("wf.task", "إنشاء مهمة", BlockCategory.Workflow, "☑", "ينشئ مهمة مرتبطة بالسجل.", [FlowIn, In("record", "السجل", PortType.Record), FlowOut], Prop("title", "العنوان", "text", true), Prop("role", "الدور المسؤول", "role"), Prop("dueDays", "خلال (أيام)", "number")),
        // Report / Chart / File
        B("report.export", "تصدير تقرير", BlockCategory.Report, "📑", "يصدّر تقريراً إلى ملف في مجلد التصدير.", [FlowIn, FlowOut, Out("path", "مسار الملف", PortType.Text)], Prop("report", "التقرير", "report", true), Prop("format", "الصيغة", "choice", true, "pdf", "pdf", "xlsx", "csv")),
        B("chart.aggregate", "تجميع قيم", BlockCategory.Chart, "📊", "يحسب مجموعاً/متوسطاً/عدداً لحقل.", [Out("out", "الناتج", PortType.Number)], Prop("table", "الجدول", "table", true), Prop("aggregate", "التجميع", "choice", true, "Count", "Count", "Sum", "Average", "Min", "Max"), Prop("field", "الحقل", "field")),
        B("file.export_table", "تصدير جدول", BlockCategory.File, "💾", "يصدر بيانات جدول إلى ملف.", [FlowIn, FlowOut, Out("path", "مسار الملف", PortType.Text)], Prop("table", "الجدول", "table", true), Prop("format", "الصيغة", "choice", true, "csv", "csv", "xlsx", "pdf")),
        // Security
        B("sec.user", "المستخدم الحالي", BlockCategory.Security, "👤", "اسم المستخدم الحالي.", [Out("out", "الاسم", PortType.Text)]),
        B("sec.has_role", "يملك دوراً", BlockCategory.Security, "🛡", "صح إذا كان المستخدم يملك الدور.", [Out("out", "النتيجة", PortType.Boolean)], Prop("role", "الدور", "role", true)),
        // Navigation / Screen / Form (runtime)
        B("nav.open_screen", "فتح شاشة", BlockCategory.Navigation, "🧭", "يفتح شاشة في واجهة التشغيل.", [FlowIn, FlowOut], Prop("screen", "الشاشة", "screen", true)),
        // Build (design-time) blocks – applied to the system design
        B("build.table", "بناء جدول", BlockCategory.Data, "▦", "ينشئ جدولاً بحقوله عند «تطبيق على النظام». الحقول: سطر لكل حقل بصيغة الاسم:النوع (أضف * للمطلوب).", [Out("table", "الجدول", PortType.Table)],
            Prop("name", "اسم الجدول", "text", true), Prop("fields", "الحقول", "multiline", true, "الاسم:نص قصير*")),
        B("build.relation", "بناء علاقة", BlockCategory.Data, "⟷", "يربط جدولين بعلاقة.", [In("parent", "الجدول الأب", PortType.Table, true), In("child", "الجدول الفرعي", PortType.Table, true)], Prop("type", "النوع", "choice", true, "OneToMany", "OneToMany", "OneToOne", "ManyToMany")),
        B("build.form", "بناء نموذج", BlockCategory.Form, "🧾", "ينشئ نموذج إدخال للجدول.", [In("table", "الجدول", PortType.Table, true)], Prop("presentation", "طريقة العرض", "choice", false, "Dialog", "Dialog", "SidePanel", "Page")),
        B("build.screen", "بناء شاشة", BlockCategory.Screen, "🖥", "ينشئ شاشة عرض للجدول ويضيفها للقائمة.", [In("table", "الجدول", PortType.Table, true)]),
        B("build.report", "بناء تقرير", BlockCategory.Report, "📰", "ينشئ تقريراً للجدول.", [In("table", "الجدول", PortType.Table, true)]),
        B("build.dashboard", "بناء لوحة معلومات", BlockCategory.Chart, "📈", "ينشئ لوحة معلومات للجداول الموصولة.", [In("table", "الجدول", PortType.Table, true)]),
        B("build.role", "بناء دور", BlockCategory.Security, "🔐", "ينشئ دوراً بصلاحيات على الجدول.", [In("table", "الجدول", PortType.Table, true)], Prop("name", "اسم الدور", "text", true), Prop("permissions", "الصلاحيات", "choice", true, "view", "view", "edit", "full")),
        // Transactions / atomic multi-step
        B("txn.run", "معاملة ذرية", BlockCategory.Composite, "🔒", "يُ包裹 كل عمليات المخطط الداخلي (إنشاء/تعديل/حذف) في معاملة واحدة ذرية: إما تُحفظ كلها معاً أو تُرجَع كلها.", [FlowIn, FlowOut]),
    ];

    public static BlockDefinition? Find(string id, IEnumerable<BlockDefinition>? extra = null) =>
        extra?.FirstOrDefault(b => b.BlockId == id) ?? All.FirstOrDefault(b => b.BlockId == id);

    public static string CategoryName(BlockCategory c) => c switch
    {
        BlockCategory.Data => "البيانات", BlockCategory.Screen => "الشاشات", BlockCategory.Form => "النماذج", BlockCategory.Action => "الإجراءات",
        BlockCategory.Condition => "الشروط", BlockCategory.Workflow => "سير العمل", BlockCategory.Report => "التقارير", BlockCategory.Chart => "الرسوم والتحليلات",
        BlockCategory.Security => "الأمان", BlockCategory.Navigation => "التنقل", BlockCategory.File => "الملفات", BlockCategory.Automation => "الأتمتة",
        BlockCategory.Notification => "الإشعارات", BlockCategory.Calculation => "الحسابات", BlockCategory.Validation => "التحقق", BlockCategory.Composite => "كتل مركبة", _ => c.ToString()
    };

    /// <summary>Port type compatibility. Strict: e.g. Text cannot feed Number without a conversion block.</summary>
    public static bool Compatible(PortType from, PortType to)
    {
        if (from == PortType.Flow || to == PortType.Flow) return from == to;
        if (from == to) return true;
        if (to == PortType.Any) return true;
        if (from == PortType.Any) return to is not PortType.Table;
        return false;
    }

    public static string PortTypeName(PortType t) => t switch
    {
        PortType.Flow => "تدفق", PortType.Any => "أي قيمة", PortType.Text => "نص", PortType.Number => "رقم", PortType.Boolean => "منطقي",
        PortType.Date => "تاريخ", PortType.Record => "سجل", PortType.RecordList => "قائمة سجلات", PortType.Table => "جدول", _ => t.ToString()
    };
}
