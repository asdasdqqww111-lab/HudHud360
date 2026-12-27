using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// القالب التعليمي الشامل «الأكاديمية الشاملة» (EduMaster) — نظام مدرسة ومكتبة مصمم **للتعليم**:
/// كل عنصر فيه (جدول، علاقة، قاعدة، استعلام، عملية، سير عمل، مخطط كتل، تقرير، شاشة، دور)
/// مكتوب ليُقرأ ويُفهم ويُجرَّب، مع شرح وظيفته في وصفه أو في تلميح الشاشة. يمرّن القالب كل
/// استوديوهات المنصة: البيانات والعلاقات، النماذج، الشاشات والتنقل والثيم، القواعد،
/// الاستعلامات، التقارير، لوحات المعلومات، سير العمل، استوديو الكتل، استوديو العمليات
/// المعقدة (عمليات إسقاط مربوطة بالاستعلامات + عملية مركّبة متعددة العقد تستدعي عملية أخرى)،
/// المستخدمون والصلاحيات، والرصيد المشتق (وحدة المكتبة). هيكل فقط — صفر بيانات تجريبية؛
/// جرّب بنفسك بإدخال بياناتك الأولى من الشاشات.
/// </summary>
public static class EduMasterTemplate
{
    public const string Id = "EduMaster";
    public const string Name = "الأكاديمية الشاملة — قالب تعليمي";
    public const string SystemName = "الأكاديمية الشاملة";

    private const string Teachers = "Teachers", Subjects = "Subjects", Classes = "Classes", Students = "Students",
        Attendance = "Attendance", Exams = "Exams", Fees = "Fees", Books = "Books", BookMovements = "BookMovements",
        Settings = "AcademySettings", OperationLog = "OperationLog";
    private const string Borrow = "استعارة", Deposit = "إيداع";

    private const TablePermission RO = TablePermission.View | TablePermission.Print | TablePermission.Export | TablePermission.Search | TablePermission.Filter;
    private const TablePermission RW = RO | TablePermission.Add | TablePermission.Edit | TablePermission.Attach;
    private const TablePermission RWD = RW | TablePermission.Delete;
    private const TablePermission Full = RWD | TablePermission.Archive | TablePermission.Restore | TablePermission.Import;

    private sealed class Ctx
    {
        public readonly SystemDesign D = new();
        public readonly Dictionary<string, TableDef> T = [];
        public readonly Dictionary<string, RelationDef> Rel = [];
        public readonly Dictionary<string, ComplexOperation> Ops = [];
        public readonly Dictionary<string, QueryDef> Q = [];
        public TableDef this[string name] => T[name];
        public FieldDef F(string table, string field) => T[table].Field(field) ?? throw new InvalidOperationException($"{table}.{field}");
    }

    public static TemplateResult Build()
    {
        var x = new Ctx();
        var d = x.D;
        d.Theme = new ThemeDef
        {
            Name = "الأكاديمية الشاملة", IsDark = false, Primary = "#2563EB", Accent = "#F59E0B",
            Background = "#F8FAFC", Surface = "#FFFFFF", Text = "#0F172A", MutedText = "#64748B",
            Border = "#CBD5E1", InputBackground = "#FFFFFF", InputBorder = "#CBD5E1"
        };
        d.CustomThemes.Add(new ThemeDef
        {
            Name = "تعليمي داكن", IsDark = true, Primary = "#2563EB", Accent = "#F59E0B",
            Background = "#0C0E12", Surface = "#16181D", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#20232A", InputBorder = "#454A55"
        });
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;      // إعدادات النظام (استوديو إعدادات النظام): مطالبة بسبب الحذف
        d.Settings.DateFormat = "yyyy/MM/dd";
        d.Settings.AutoBackupHours = 24;             // نسخ احتياطي تلقائي كل 24 ساعة
        d.Settings.BackupRetention = 5;
        d.Tasks = new TaskSettings                  // إعدادات المهام (تظهر في سير العمل والكتل والمهمات)
        {
            Statuses = ["جديدة", "قيد المتابعة", "بانتظار الاعتماد", "منجزة", "ملغاة"],
            Priorities = ["منخفضة", "متوسطة", "عالية", "عاجلة"],
            CompletedStatus = "منجزة"
        };
        // الرصيد المشتق لوحدة المكتبة: المتاح = مجموع أثر الحركات (إيداع +، استعارة −)، ولا يُخزّن أبدًا.
        d.DerivedStock = new DerivedStockDef
        {
            Enabled = true,
            MovementsTable = BookMovements, ItemsTable = Books, SettingsTable = Settings,
            ItemField = "BookID", TypeField = "Type", OutboundValue = Borrow,
            QuantityField = "Quantity", DateField = "MovementDate", AllowNegativeField = "AllowNegativeStock",
            ItemCodeField = "Code", ItemNameField = "Title", ItemTypeField = "Category", ItemUnitField = "Unit",
            SnapshotCodeField = "BookCodeSnapshot", SnapshotNameField = "BookTitleSnapshot",
            SnapshotTypeField = "BookCategorySnapshot", SnapshotUnitField = "BookUnitSnapshot",
            PreventHistoricalNegative = true
        };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        Operations(x);          // عمليات منشورة: إسقاطات للاستعلامات + عملية مركبة بزر
        Queries(x);
        Reports(x);
        var workflows = Workflows(x);
        var graphs = BlockGraphs(x);
        var screens = Screens(x, forms, workflows, graphs);
        Rules(x);
        Navigation(x, screens);
        return new TemplateResult { Design = d, Roles = Roles(x) };
    }

    // ================================================================== tables (استوديو البيانات)
    private static TableDef Table(Ctx x, string name, string display, string icon, string fields, string? description = null)
    {
        var t = DesignOps.AddTable(x.D, display, name, withNameField: false);
        t.Icon = icon; t.Description = description;
        FieldSpec.AddFields(x.D, t, fields);
        x.T[name] = t;
        return t;
    }

    private static void Tables(Ctx x)
    {
        Table(x, Teachers, "المعلمون", "👨‍🏫",
            "Code|رمز المعلم|auto(TCH)!;Name|اسم المعلم|text*;Specialty|التخصص|text;Phone|الهاتف|phone;Email|البريد الإلكتروني|email;" +
            "HireDate|تاريخ التعيين|date;MonthlySalary|الراتب الشهري|money;IsActive|نشط|bool;Rating|التقييم|rating;" +
            "Level|المستوى|formula(IF([Rating]>=4,\"خبير\",IF([Rating]>=3,\"متقدم\",IF([Rating]>0,\"مبتدئ\",\"جديد\"))));Photo|الصورة|image;Bio|نبذة|long;Notes|ملاحظات|long",
            "جدول المعلمين: لاحظ تنوّع أنواع الحقول — نصي وبريدي وهاتفي وتاريخ ومالي ومنطقي وتقييم بالنجوم وصورة. الرمز يُولَّد تلقائيًا (auto) وفريد (!). حقل «المستوى» صيغة (Formula) عرضية من التقييم: تُحسب عند العرض فقط ولا تُخزّن ولا تُستعلم — قارن بحقلي النسبة/التقدير في الاختبارات المحسوبين بالقواعد والمخزّنين.");
        Table(x, Subjects, "المواد الدراسية", "📚",
            "Name|اسم المادة|text*!;Code|رمز المادة|text;WeeklyHours|الحصص الأسبوعية|int;Stage|المرحلة|choice(ابتدائي/متوسط/ثانوي);Notes|ملاحظات|long",
            "المواد: الاسم فريد إجباري (النجمة * تعني مطلوبًا وعلامة ! تعني فريدًا في لغة مواصفات الحقول).");
        Table(x, Classes, "الفصول", "🏷",
            "Name|اسم الفصل|text*;Stage|المرحلة|choice(ابتدائي/متوسط/ثانوي);Room|رقم الغرفة|text;Capacity|السعة القصوى|int;" +
            "AcademicYear|العام الدراسي|text;Notes|ملاحظات|long",
            "الفصول: حقل «مشرف الفصل» (علاقة إلى المعلمين بحذف SetNull) يُضاف من استوديو العلاقات. السعة تُستخدم في عملية «حالة امتلاء الفصل».");
        Table(x, Students, "الطلاب", "🎓",
            "Number|رقم الطالب|auto(STD-)!;Name|اسم الطالب|text*;BirthDate|تاريخ الميلاد|date;Gender|الجنس|choice(ذكر/أنثى);" +
            "GuardianName|اسم ولي الأمر|text;GuardianPhone|هاتف ولي الأمر|phone;EnrollmentDate|تاريخ الالتحاق|date;IsActive|نشط|bool;" +
            "Photo|الصورة|image;Notes|ملاحظات|long",
            "الطلاب: حقلا «الفصل» وعلاقاته تُعرَّف في استوديو العلاقات. قاعدة «هاتف ولي الأمر إلزامي» تحمي هذا الحقل عند الحفظ. بطاقة الطالب في نموذجه تعرض جدولي الحضور والاختبارات كشبكات ابنة.");
        Table(x, Attendance, "سجل الحضور", "🗓",
            "AttendanceDate|التاريخ|date*;Status|الحالة|choice(حاضر/غائب/متأخر/مستأذن)*;LateMinutes|دقائق التأخير|int;Notes|ملاحظات|text",
            "الحضور اليومي: علاقة «الطالب» بحذف متسلسل (Cascade) — حذف الطالب يحذف سجلات حضوره. قواعد: التأخير بلا دقائق يُمنع، وحقل الدقائق يختفي من النموذج عند غير المتأخر.");
        Table(x, Exams, "نتائج الاختبارات", "📝",
            "ExamName|الاختبار|text*;ExamDate|تاريخ الاختبار|date;Score|الدرجة|dec*;" +
            "MaxScore|الدرجة العظمى|dec;Percentage|النسبة المئوية|dec;" +
            "GradeLetter|التقدير|text;" +
            "Notes|ملاحظات|text",
            "الاختبارات: النسبة والتقدير محسومان بقاعدتين (BeforeSave) ومخزّنان للقراءة فقط — صُمّما هكذا لأن صيغ الحقول (Formula) غير مخزنة فلا تُجمّع في الاستعلامات؛ قارن بحقل «Level» لدى المعلمين وهو صيغة عرض فقط لا يُستعلم. حقول الرسوم (NetFee/Remaining/Status) مثال ثالث على الحساب بالقواعد.");
        Table(x, Fees, "الرسوم والمدفوعات", "💳",
            "FeeType|نوع الرسم|choice(أقساط دراسية/مواصلات/أنشطة/كتب وأدوات/أخرى)*;Term|الفصل الدراسي|text;" +
            "Amount|المبلغ الإجمالي|money*;DiscountPct|نسبة الخصم %|dec;LateDays|أيام التأخير|int;PaidAmount|المبلغ المدفوع|money;" +
            "NetFee|الصافي بعد الخصم|money;Remaining|المتبقي|money;Status|حالة السداد|choice(غير مدفوع/جزئي/مدفوع);" +
            "PaymentDate|تاريخ آخر دفعة|date;HintText|توضيح|text;Notes|ملاحظات|long",
            "الرسوم: ثلاثة حقول محسوبة بالقواعد بالتتابع (الصافي ← المتبقي ← الحالة) — مثال كامل على قواعد BeforeSave ذات الأولويات، وسير عمل يشتعل عند اكتمال السداد.");
        Table(x, Books, "كتب المكتبة", "📖",
            "Code|رمز الكتاب|auto(BK-)!;Title|عنوان الكتاب|text*;Author|المؤلف|text;Category|التصنيف|choice(قصة/منهج/مرجع/مجلة/أخرى);" +
            "Unit|الوحدة|text;ShelfLocation|مكان الرف|text;MinCopies|الحد الأدنى للنسخ|dec;Notes|ملاحظات|long",
            "الكتب (وحدة المكتبة): الرصيد المتاح مشتق من الحركات — لا يوجد حقل «عدد النسخ» مخزّن. «الحد الأدنى للنسخ» يغذّي عملية تصنيف حالة الكتاب.");
        Table(x, BookMovements, "حركات المكتبة", "🔄",
            "MovementNumber|رقم الحركة|auto(LIB-)!;Type|نوع الحركة|choice(استعارة/إيداع)*;MovementDate|تاريخ الحركة|date*;DueDate|تاريخ الاسترداد المتوقع|date;" +
            "BookCodeSnapshot|رمز الكتاب|text;BookTitleSnapshot|عنوان الكتاب|text;BookCategorySnapshot|التصنيف|text;BookUnitSnapshot|الوحدة|text;" +
            "BorrowerName|المستعير|text;Quantity|الكمية|dec*;BalanceEffect|الأثر على الرصيد|dec;Notes|ملاحظات|long",
            "حركات المكتبة: إيداع (+) واستعارة (−). عند اختيار كتاب يختم الحارس لقطات بياناته على الحركة. سياسة السالب من الإعدادات تمنع استعارة أكثر من المتاح عبر الزمن.");
        Table(x, Settings, "إعدادات الأكاديمية", "🛠",
            "AcademyName|اسم الأكاديمية|text;ManagerName|مدير الأكاديمية|text;AcademicYear|العام الدراسي الحالي|text;" +
            "AllowNegativeStock|السماح برصيد مكتبة سالب|bool;PrintHeader|ترويسة الطباعة|text;PrintFooter|تذييل الطباعة|text;Notes|ملاحظات|long",
            "سجل إعدادات واحد نشط يقرؤه حارس الرصيد المشتق: «السماح برصيد مكتبة سالب» مفتاح حقيقي (افتراضيًا ممنوع).");
        Table(x, OperationLog, "سجل العمليات", "🛡",
            "Action|الإجراء|text*;TargetTable|الجدول|text;TargetRecord|السجل|text;Details|التفاصيل|long;" +
            "OldValues|القيم السابقة|long;NewValues|القيم الجديدة|long;PerformedBy|المُجري|text;PerformedAt|وقت التنفيذ|datetime",
            "سجل عمليات يدوي لأحداث الأكاديمية المهمة؛ السجل الرسمي الكامل في سجل تدقيق المنصة تلقائيًا.");
    }

    // ================================================================== relations (استوديو العلاقات)
    private static FieldDef Rel(Ctx x, string parent, string child, string fk, string display, ReferentialAction del = ReferentialAction.Restrict, bool required = false)
    {
        var rel = DesignOps.AddRelation(x.D, x[parent], x[child], RelationType.OneToMany, del, $"{x[parent]} ← {x[child]} ({display})");
        var f = x[child].Field(rel.ForeignKeyFieldId!)!;
        f.Name = fk; f.DisplayName = display; f.Required = required && del != ReferentialAction.SetNull;
        rel.Name = $"{child}_{fk}";
        x.Rel[$"{child}.{fk}"] = rel;
        return f;
    }

    private static void Relations(Ctx x)
    {
        Rel(x, Teachers, Classes, "TeacherID", "مشرف الفصل", ReferentialAction.SetNull);          // حذف المعلم يُفرغ الحقل
        Rel(x, Classes, Students, "ClassID", "الفصل", ReferentialAction.Restrict);               // لا حذف لفصل فيه طلاب
        Rel(x, Students, Attendance, "StudentID", "الطالب", ReferentialAction.Cascade, true);   // حذف الطالب يحذف حضوره
        Rel(x, Students, Exams, "StudentID", "الطالب", ReferentialAction.Cascade, true);        // ...وننائجه
        Rel(x, Subjects, Exams, "SubjectID", "المادة", ReferentialAction.Restrict, true);        // مادة مرتبطة بنتائج لا تُحذف
        Rel(x, Students, Fees, "StudentID", "الطالب", ReferentialAction.Restrict, true);        // لا حذف لطالب عليه رسوم
        Rel(x, Books, BookMovements, "BookID", "الكتاب", ReferentialAction.Restrict);
    }

    // ================================================================== field tuning
    private static void Order(TableDef t, params string[] names)
    {
        var i = 0;
        foreach (var n in names) if (t.Field(n) is { } f) f.Order = i++;
        foreach (var f in t.Fields.Where(f => !names.Contains(f.Name)).OrderBy(f => f.Order)) f.Order = i++;
    }
    private static void ReadOnly(TableDef t, params string[] names) { foreach (var n in names) t.Field(n)!.ReadOnly = true; }

    private static void Tune(Ctx x)
    {
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Decimal)) f.Settings.Decimals = null;

        x.F(Teachers, "Code").Settings.AutoNumberPadding = 4;
        x.F(Teachers, "IsActive").DefaultValue = "true";
        x.F(Students, "Number").Settings.AutoNumberPadding = 5;
        x.F(Students, "EnrollmentDate").DefaultValue = "=TODAY()";
        x.F(Students, "IsActive").DefaultValue = "true";
        x.F(Attendance, "AttendanceDate").DefaultValue = "=TODAY()";
        x.F(Exams, "MaxScore").DefaultValue = "100";
        x.F(Fees, "LateDays").DefaultValue = "0";
        x.F(Books, "Code").Settings.AutoNumberPadding = 5;
        x.F(Books, "Unit").DefaultValue = "نسخة";
        x.F(BookMovements, "MovementNumber").Settings.AutoNumberPadding = 6;
        x.F(BookMovements, "MovementDate").DefaultValue = "=TODAY()";
        x.F(Settings, "AllowNegativeStock").DefaultValue = "false"; // سياسة المكتبة الافتراضية: ممنوع السالب
        x.F(OperationLog, "PerformedAt").DefaultValue = "=NOW()";

        ReadOnly(x[Exams], "Percentage", "GradeLetter");              // حقول صيغة: لا تعديل يدوي
        ReadOnly(x[Fees], "NetFee", "Remaining", "Status");           // حقول قواعد: تُحسب عند الحفظ
        ReadOnly(x[Fees], "HintText");                                // حقل توضيحي تملؤه قاعدة FieldChange
        ReadOnly(x[BookMovements], "BalanceEffect", "MovementNumber");
        ReadOnly(x[Teachers], "Code"); ReadOnly(x[Students], "Number"); ReadOnly(x[Books], "Code");

        Order(x[Teachers], "Code", "Name", "Specialty", "Phone", "Email", "HireDate", "MonthlySalary", "IsActive", "Rating", "Level", "Photo", "Bio", "Notes");
        Order(x[Subjects], "Name", "Code", "WeeklyHours", "Stage", "Notes");
        Order(x[Classes], "Name", "Stage", "Room", "Capacity", "TeacherID", "AcademicYear", "Notes");
        Order(x[Students], "Number", "Name", "BirthDate", "Gender", "ClassID", "GuardianName", "GuardianPhone", "EnrollmentDate", "IsActive", "Photo", "Notes");
        Order(x[Attendance], "StudentID", "AttendanceDate", "Status", "LateMinutes", "Notes");
        Order(x[Exams], "StudentID", "SubjectID", "ExamName", "ExamDate", "Score", "MaxScore", "Percentage", "GradeLetter", "Notes");
        Order(x[Fees], "StudentID", "FeeType", "Term", "Amount", "DiscountPct", "LateDays", "PaidAmount", "NetFee", "Remaining", "Status", "PaymentDate", "HintText", "Notes");
        Order(x[Books], "Code", "Title", "Author", "Category", "Unit", "ShelfLocation", "MinCopies", "Notes");
        Order(x[BookMovements], "MovementNumber", "MovementDate", "Type", "BookID", "BookCodeSnapshot", "BookTitleSnapshot", "BookCategorySnapshot", "BookUnitSnapshot", "BorrowerName", "DueDate", "Quantity", "BalanceEffect", "Notes");
        Order(x[Settings], "AcademyName", "ManagerName", "AcademicYear", "AllowNegativeStock", "PrintHeader", "PrintFooter", "Notes");
        Order(x[OperationLog], "PerformedAt", "Action", "TargetTable", "TargetRecord", "PerformedBy", "Details", "OldValues", "NewValues");

        x[Teachers].DisplayFieldId = x.F(Teachers, "Name").Id;
        x[Subjects].DisplayFieldId = x.F(Subjects, "Name").Id;
        x[Classes].DisplayFieldId = x.F(Classes, "Name").Id;
        x[Students].DisplayFieldId = x.F(Students, "Name").Id;
        x[Attendance].DisplayFieldId = x.F(Attendance, "AttendanceDate").Id;
        x[Exams].DisplayFieldId = x.F(Exams, "ExamName").Id;
        x[Fees].DisplayFieldId = x.F(Fees, "FeeType").Id;
        x[Books].DisplayFieldId = x.F(Books, "Title").Id;
        x[BookMovements].DisplayFieldId = x.F(BookMovements, "MovementNumber").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "AcademyName").Id;
        x[OperationLog].DisplayFieldId = x.F(OperationLog, "Action").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Students].Indexes.Add(Ix(Students, false, "ClassID", "Name"));
        x[Attendance].Indexes.Add(Ix(Attendance, false, "StudentID", "AttendanceDate"));
        x[Exams].Indexes.Add(Ix(Exams, false, "SubjectID", "ExamDate"));
        x[Fees].Indexes.Add(Ix(Fees, false, "StudentID", "Status"));
        x[BookMovements].Indexes.Add(Ix(BookMovements, false, "BookID", "MovementDate"));
        x.F(Attendance, "AttendanceDate").Indexed = true;
    }

    // ================================================================== forms (استوديو النماذج)
    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private sealed record FormSet(FormDef Student, FormDef Class, FormDef Attendance, FormDef Exam, FormDef Fee,
        FormDef Borrow, FormDef Deposit, FormDef BookMovement, Dictionary<string, FormDef> ByTable);

    private static FormDef BookMovementForm(Ctx x, string name, string title, string? presetType)
    {
        var f = new FormDef { Name = name, Title = title, TableId = x[BookMovements].Id, Width = 680, AllowDrafts = false };
        var sec = new FormSection { Title = title, Columns = 2 };
        sec.Fields.Add(FF(x, BookMovements, "MovementNumber", "رقم الحركة", ro: true));
        if (presetType is null) sec.Fields.Add(FF(x, BookMovements, "Type", "نوع الحركة", required: true));
        else sec.Fields.Add(FF(x, BookMovements, "Type", "نوع الحركة", hidden: true, def: presetType, required: true));
        sec.Fields.Add(FF(x, BookMovements, "MovementDate", "تاريخ الحركة", required: true));
        sec.Fields.Add(FF(x, BookMovements, "DueDate", "الاسترداد المتوقع"));
        sec.Fields.Add(FF(x, BookMovements, "BookID", "الكتاب"));
        sec.Fields.Add(FF(x, BookMovements, "BookTitleSnapshot", "عنوان الكتاب"));
        sec.Fields.Add(FF(x, BookMovements, "BookCodeSnapshot", "رمز الكتاب"));
        sec.Fields.Add(FF(x, BookMovements, "BookCategorySnapshot", "التصنيف"));
        sec.Fields.Add(FF(x, BookMovements, "BorrowerName", "المستعير"));
        sec.Fields.Add(FF(x, BookMovements, "Quantity", "الكمية", required: true));
        sec.Fields.Add(FF(x, BookMovements, "BalanceEffect", "الأثر على الرصيد", ro: true));
        sec.Fields.Add(FF(x, BookMovements, "Notes", "ملاحظات", span: 2));
        f.Sections.Add(sec);
        x.D.Forms.Add(f);
        return f;
    }

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Teachers, Subjects, Books, Settings, OperationLog })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        byTable[Settings].AllowDrafts = false;
        byTable[OperationLog].AllowDrafts = false;

        // نموذج الفصل: بطاقته تعرض طلابه كشبكة ابنة (ChildRelationIds)
        var classForm = DesignOps.GenerateForm(x.D, x[Classes]);
        classForm.ChildRelationIds = [x.Rel[$"{Students}.ClassID"].Id];
        classForm.Width = 760;

        // نموذج الطالب: قسمان لتعليم تجميع الحقول في النموذج + شبكتا الحضور والنتائج ابنتين
        var studentForm = new FormDef { Name = "StudentForm", Title = "بطاقة طالب", TableId = x[Students].Id, Width = 800, AllowDrafts = false };
        var s1 = new FormSection { Title = "بيانات الطالب", Columns = 2 };
        s1.Fields.Add(FF(x, Students, "Number", "رقم الطالب", ro: true));
        s1.Fields.Add(FF(x, Students, "Name", "اسم الطالب", required: true));
        s1.Fields.Add(FF(x, Students, "BirthDate", "تاريخ الميلاد"));
        s1.Fields.Add(FF(x, Students, "Gender", "الجنس"));
        s1.Fields.Add(FF(x, Students, "ClassID", "الفصل"));
        s1.Fields.Add(FF(x, Students, "EnrollmentDate", "تاريخ الالتحاق"));
        s1.Fields.Add(FF(x, Students, "IsActive", "نشط"));
        s1.Fields.Add(FF(x, Students, "Photo", "الصورة"));
        var s2 = new FormSection { Title = "ولي الأمر والملاحظات", Columns = 2 };
        s2.Fields.Add(FF(x, Students, "GuardianName", "اسم ولي الأمر"));
        s2.Fields.Add(FF(x, Students, "GuardianPhone", "هاتف ولي الأمر"));
        s2.Fields.Add(FF(x, Students, "Notes", "ملاحظات", span: 2));
        studentForm.Sections.Add(s1); studentForm.Sections.Add(s2);
        studentForm.ChildRelationIds = [x.Rel[$"{Attendance}.StudentID"].Id, x.Rel[$"{Exams}.StudentID"].Id];
        x.D.Forms.Add(studentForm);

        FormDef Simple(string name, string title, string table, int width = 640)
        {
            var f = new FormDef { Name = name, Title = title, TableId = x[table].Id, Width = width, AllowDrafts = false };
            var sec = new FormSection { Title = title, Columns = 2 };
            foreach (var fld in x[table].Fields)
                sec.Fields.Add(FF(x, table, fld.Name));
            f.Sections.Add(sec);
            x.D.Forms.Add(f);
            return f;
        }
        var attForm = Simple("AttendanceForm", "تسجيل حضور", Attendance);
        var examForm = Simple("ExamForm", "تسجيل نتيجة اختبار", Exams, 680);
        var feeForm = Simple("FeeForm", "رسوم طالب", Fees, 680);

        return new FormSet(studentForm, classForm, attForm, examForm, feeForm,
            BookMovementForm(x, "BorrowForm", "استعارة كتاب", Borrow),
            BookMovementForm(x, "DepositForm", "إيداع كتاب", Deposit),
            BookMovementForm(x, "BookMovementForm", "حركة مكتبة", null),
            byTable);
    }

    // ================================================================== complex operations (استوديو العمليات المعقدة)
    private static void Operations(Ctx x)
    {
        ComplexOperation Make(string key, string name, string english, string description, string returnExpression, params (string Name, OperationType Type)[] inputs)
        {
            var start = new OperationNode { Kind = OperationKind.Start, Name = "بداية" };
            var ret = new OperationNode { Kind = OperationKind.Return, Name = "النتيجة", Expression = returnExpression };
            start.Next = ret.Id;
            var op = new ComplexOperation
            {
                Name = name, EnglishName = english, Description = description,
                Category = "تعليمي", Status = OperationStatus.Published, MaxRows = 10000, // حد المنصة: 1–10000
                Variables = inputs.Select(i => new OperationVariable { Name = i.Name, Type = i.Type, Scope = OperationScope.Input, Nullable = true }).ToList(), // تجميعات LEFT JOIN قد تكون NULL (صف بلا حركات)
                Nodes = [start, ret]
            };
            x.D.ComplexOperations.Add(op);
            x.Ops[key] = op;
            return op;
        }

        // عمليات إسقاط (Projection): تُحسب لكل صف استعلام بعد التجميع — تُربط كأعمدة عملية أو مرشحات
        Make("StudentPerformance", "تصنيف أداء الطالب", "StudentPerformance",
            "عملية إسقاط: تُستخدم كعمود عملية في استعلام «أداء الطلاب». مدخلاها من أعمدة الاستعلام المجمّعة (عدد الاختبارات ومتوسط النسبة) وناتجها نص التصنيف. COALESCE يحمي من القيم الفارغة (طالب بلا اختبارات).",
            "IF(COALESCE([ExamCount],0)=0,\"بدون نتائج\",IF(COALESCE([AvgPercentage],0)>=90,\"ممتاز\",IF(COALESCE([AvgPercentage],0)>=80,\"جيد جدًا\",IF(COALESCE([AvgPercentage],0)>=70,\"جيد\",IF(COALESCE([AvgPercentage],0)>=60,\"مقبول\",\"يحتاج دعم\")))))",
            ("ExamCount", OperationType.Decimal), ("AvgPercentage", OperationType.Decimal));

        Make("ClassFullness", "حالة امتلاء الفصل", "ClassFullness",
            "عملية إسقاط: عمود عملية في استعلام «امتلاء الفصول» — تقارن عدد طلاب الفصل بسعته (80% = قريب من الامتلاء).",
            "IF(COALESCE([Capacity],0)<=0,\"بدون سعة محددة\",IF(COALESCE([StudentCount],0)>=COALESCE([Capacity],0),\"ممتلئ\",IF(COALESCE([StudentCount],0)>=COALESCE([Capacity],0)*0.8,\"قريب من الامتلاء\",\"توجد أماكن\")))",
            ("StudentCount", OperationType.Decimal), ("Capacity", OperationType.Decimal));

        Make("BookStatus", "حالة الكتاب", "BookStatus",
            "عملية إسقاط: عمود عملية في استعلام «كشف المكتبة» — تصنف الرصيد المتاح المشتق من الحركات مقابل الحد الأدنى للنسخ.",
            "IF(COALESCE([Balance],0)<0,\"سالب — خطأ بيانات\",IF(COALESCE([Balance],0)=0,\"لا نسخ متاحة\",IF(COALESCE([Balance],0)<=COALESCE([MinCopies],0),\"منخفض\",\"متوفر\")))",
            ("Balance", OperationType.Decimal), ("MinCopies", OperationType.Decimal));

        Make("HasDue", "عليه مبلغ مستحق؟", "HasDue",
            "عملية إسقاط منطقية: مرشح استعلام «رسوم مستحقة» (FilterOperation) — تعيد صح/خطأ لكل صف رسوم.",
            "COALESCE([Remaining],0)>0",
            ("Remaining", OperationType.Decimal));

        Make("ChronicAbsence", "يحتاج متابعة غياب؟", "ChronicAbsence",
            "عملية إسقاط منطقية: مرشح استعلام «تكرار الغياب» — ثلاث غيبات فأكثر تعني حاجة للمتابعة.",
            "COALESCE([AbsentCount],0)>=3",
            ("AbsentCount", OperationType.Decimal));

        // عملية مساعدة تُستدعى من العملية المركبة أدناه (عقدة Call): تكتب ناتجها في متغير Shared
        // لأن عقدة الاستدعاء تُعيد قاموس مخرجات العملية المستدعاة كاملًا لا قيمة مفردة واحدة.
        var lfStart = new OperationNode { Kind = OperationKind.Start, Name = "بداية" };
        var lfSet = new OperationNode { Kind = OperationKind.Set, Name = "حساب الرسوم", Target = "FeeOut", Expression = "IF(COALESCE([LateDays],0)>14,ROUND(COALESCE([Net],0)*0.05,2),0)" };
        var lfRet = new OperationNode { Kind = OperationKind.Return, Name = "إنهاء" };
        lfStart.Next = lfSet.Id; lfSet.Next = lfRet.Id;
        var lateFee = new ComplexOperation
        {
            Name = "رسوم التأخير", EnglishName = "LateFee",
            Description = "عملية مساعدة: 5% من الصافي إذا تجاوز التأخير 14 يومًا وإلا صفر. تُستدعى من «فاتورة الرسوم النهائية» وتكتب ناتجها في متغير Shared (FeeOut) يقرؤه المستدعي بعد عودة الاستدعاء — النمط الرسمي لتمرير القيم بين العمليات.",
            Category = "تعليمي", Status = OperationStatus.Published, MaxRows = 10000,
            Variables =
            [
                new() { Name = "Net", Type = OperationType.Decimal, Scope = OperationScope.Input },
                new() { Name = "LateDays", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                new() { Name = "FeeOut", Type = OperationType.Decimal, Scope = OperationScope.Shared }
            ],
            Nodes = [lfStart, lfSet, lfRet]
        };
        x.D.ComplexOperations.Add(lateFee);
        x.Ops["LateFee"] = lateFee;

        // العملية المركبة الكاملة: Start ← Validate ← Set ← Call ← Set ← Return(متغير مخرج)
        var start = new OperationNode { Kind = OperationKind.Start, Name = "بداية" };
        var validate = new OperationNode { Kind = OperationKind.Validate, Name = "التحقق من المدخلات", Expression = "[Amount]>=0 AND [DiscountPct]>=0 AND [DiscountPct]<=100" };
        var setNet = new OperationNode { Kind = OperationKind.Set, Name = "الصافي بعد الخصم", Target = "Net", Expression = "[Amount]*(1-[DiscountPct]/100)" };
        var callFee = new OperationNode
        {
            Kind = OperationKind.Call, Name = "حساب رسوم التأخير", Reference = lateFee.OperationId, Target = "CallResult",
            Bindings = new Dictionary<string, string> { ["Net"] = "[Net]", ["LateDays"] = "[LateDays]" }
        };
        var setTotal = new OperationNode { Kind = OperationKind.Set, Name = "الإجمالي النهائي", Target = "Total", Expression = "[Net]+[FeeOut]" };
        var ret = new OperationNode { Kind = OperationKind.Return, Name = "إرجاع الإجمالي", Target = "Total" };
        start.Next = validate.Id; validate.Next = setNet.Id; setNet.Next = callFee.Id; callFee.Next = setTotal.Id; setTotal.Next = ret.Id;
        var invoice = new ComplexOperation
        {
            Name = "فاتورة الرسوم النهائية", EnglishName = "FinalInvoice",
            Description = "عملية مركبة متعددة العقد تشغّلها أزرار شاشة الرسوم: تتحقق من المدخلات (Validate)، تحسب الصافي (Set)، تستدعي عملية «رسوم التأخير» (Call) وتقرأ متغيرها المشترك FeeOut، ثم تجمع وتعيد متغير الإخراج Total. مدخلاتها تُملأ من حقول سجل الرسم عند التشغيل من الزر (Args).",
            Category = "تعليمي", Status = OperationStatus.Published, MaxRows = 10000,
            Variables =
            [
                new() { Name = "Amount", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                new() { Name = "DiscountPct", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                new() { Name = "LateDays", Type = OperationType.Decimal, Scope = OperationScope.Input, Nullable = true },
                new() { Name = "Net", Type = OperationType.Decimal, Scope = OperationScope.Local },
                new() { Name = "FeeOut", Type = OperationType.Decimal, Scope = OperationScope.Shared },
                new() { Name = "CallResult", Type = OperationType.Dictionary, Scope = OperationScope.Local }, // عقدة Call تُعيد قاموس المخرجات كاملًا
                new() { Name = "Total", Type = OperationType.Decimal, Scope = OperationScope.Output }
            ],
            Nodes = [start, validate, setNet, callFee, setTotal, ret]
        };
        x.D.ComplexOperations.Add(invoice);
        x.Ops["Invoice"] = invoice;
    }

    // ================================================================== queries (استوديو الاستعلامات)
    private static void Queries(Ctx x)
    {
        var students = x[Students]; var exams = x[Exams]; var att = x[Attendance]; var fees = x[Fees];
        var classes = x[Classes]; var books = x[Books]; var bookMv = x[BookMovements];
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Col(string alias, string field, string caption) => new() { Alias = alias, Field = field, Caption = caption };
        void Reg(QueryDef q) { x.D.Queries.Add(q); x.Q[q.Name] = q; }

        // 1) تفصيل النتائج: جدول أساسي + انضمامان (طالب ومادة) — تعليم الانضمامات المتعددة
        Reg(new QueryDef
        {
            Name = "نتائج الطلاب التفصيلية", TableId = exams.Id,
            Joins =
            [
                new QueryJoin { Alias = "st", TableId = students.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Exams}.StudentID"].ForeignKeyFieldId!, Kind = JoinKind.Left },
                new QueryJoin { Alias = "su", TableId = x[Subjects].Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Exams}.SubjectID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Col("t", "ExamDate", "التاريخ"), Col("t", "ExamName", "الاختبار"),
                Col("st", "Name", "الطالب"), Col("su", "Name", "المادة"),
                Col("t", "Score", "الدرجة"), Col("t", "MaxScore", "العظمى"),
                Col("t", "Percentage", "النسبة"), Col("t", "GradeLetter", "التقدير")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Score", Descending = true }],
            Limit = 5000
        });

        // 2) إحصاءات المواد: تجميعات Avg/Max/Min/Count مع GroupBy على المادة المنضمة
        Reg(new QueryDef
        {
            Name = "إحصاءات المواد", TableId = exams.Id,
            Joins =
            [
                new QueryJoin { Alias = "su", TableId = x[Subjects].Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Exams}.SubjectID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Grp("su", "Name", "المادة"), Grp("su", "Stage", "المرحلة"),
                new QueryColumn { Alias = "t", Field = "Score", Aggregate = QueryAggregate.Avg, Caption = "متوسط الدرجة" },
                new QueryColumn { Alias = "t", Field = "Score", Aggregate = QueryAggregate.Max, Caption = "أعلى درجة" },
                new QueryColumn { Alias = "t", Field = "Score", Aggregate = QueryAggregate.Min, Caption = "أدنى درجة" },
                new QueryColumn { Alias = "t", Field = "Score", Aggregate = QueryAggregate.Count, Caption = "عدد النتائج" }
            ],
            Sort = [new QuerySort { Alias = "su", Field = "Name" }],
            Limit = 5000
        });

        // 3) أداء الطلاب: عدّ ومتوسط لكل طالب + عمود عملية «تصنيف أداء الطالب»
        Reg(new QueryDef
        {
            Name = "أداء الطلاب", TableId = students.Id,
            Joins =
            [
                new QueryJoin { Alias = "e", TableId = exams.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Exams}.StudentID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Grp("t", "Number", "رقم الطالب"), Grp("t", "Name", "اسم الطالب"),
                new QueryColumn { Alias = "e", Field = "Score", Aggregate = QueryAggregate.Count, Caption = "عدد الاختبارات" },
                new QueryColumn { Alias = "e", Field = "Percentage", Aggregate = QueryAggregate.Avg, Caption = "متوسط النسبة" },
                new QueryColumn
                {
                    Caption = "تصنيف الأداء",
                    Operation = new OperationBinding
                    {
                        OperationId = x.Ops["StudentPerformance"].OperationId,
                        Inputs = { ["ExamCount"] = "e.Score", ["AvgPercentage"] = "e.Percentage" }
                    }
                }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Number" }],
            Limit = 5000
        });

        // 4) امتلاء الفصول: عدّ الطلاب لكل فصل + عمود عملية حالة الامتلاء
        Reg(new QueryDef
        {
            Name = "امتلاء الفصول", TableId = classes.Id,
            Joins =
            [
                new QueryJoin { Alias = "s", TableId = students.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Students}.ClassID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Grp("t", "Name", "الفصل"), Grp("t", "Stage", "المرحلة"), Grp("t", "Capacity", "السعة"),
                new QueryColumn { Alias = "s", Field = "Number", Aggregate = QueryAggregate.Count, Caption = "عدد الطلاب" },
                new QueryColumn
                {
                    Caption = "حالة الامتلاء",
                    Operation = new OperationBinding
                    {
                        OperationId = x.Ops["ClassFullness"].OperationId,
                        Inputs = { ["StudentCount"] = "s.Number", ["Capacity"] = "t.Capacity" }
                    }
                }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Name" }],
            Limit = 5000
        });

        // 5) سجل حضور الطلاب: تفصيل بسيط مرتب زمنيًا تنازليًا
        Reg(new QueryDef
        {
            Name = "سجل حضور الطلاب", TableId = att.Id,
            Joins =
            [
                new QueryJoin { Alias = "st", TableId = students.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Attendance}.StudentID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Col("t", "AttendanceDate", "التاريخ"), Col("st", "Name", "الطالب"),
                Col("t", "Status", "الحالة"), Col("t", "LateMinutes", "دقائق التأخير"), Col("t", "Notes", "ملاحظات")
            ],
            Sort =
            [
                new QuerySort { Alias = "t", Field = "AttendanceDate", Descending = true },
                new QuerySort { Alias = "st", Field = "Name" }
            ],
            Limit = 5000
        });

        // 6) تكرار الغياب: انضمام داخلي + مرشح حالة + مرشح عملية (3 غيبات فأكثر)
        Reg(new QueryDef
        {
            Name = "تكرار الغياب", TableId = att.Id,
            Joins =
            [
                new QueryJoin { Alias = "st", TableId = students.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Attendance}.StudentID"].ForeignKeyFieldId!, Kind = JoinKind.Inner }
            ],
            Filters = new Dictionary<string, ConditionNode> { ["t"] = ConditionNode.Compare("Status", CompareOp.Equals, "غائب") },
            FilterOperation = new OperationBinding
            {
                OperationId = x.Ops["ChronicAbsence"].OperationId,
                Inputs = { ["AbsentCount"] = "t.Status" }
            },
            Columns =
            [
                Grp("st", "Number", "رقم الطالب"), Grp("st", "Name", "اسم الطالب"),
                new QueryColumn { Alias = "t", Field = "Status", Aggregate = QueryAggregate.Count, Caption = "مرات الغياب" }
            ],
            Sort = [new QuerySort { Alias = "st", Field = "Number" }],
            Limit = 5000
        });

        // 7) إحصاء الحضور حسب الحالة: عدّ متميز (CountDistinct) للطلاب لكل حالة
        Reg(new QueryDef
        {
            Name = "إحصاء الحضور حسب الحالة", TableId = att.Id,
            Columns =
            [
                Grp("t", "Status", "الحالة"),
                new QueryColumn { Alias = "t", Field = "StudentID", Aggregate = QueryAggregate.CountDistinct, Caption = "عدد الطلاب" },
                new QueryColumn { Alias = "t", Field = "Status", Aggregate = QueryAggregate.Count, Caption = "عدد السجلات" }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Status" }],
            Limit = 5000
        });

        // 8) كشف المكتبة: الرصيد المتاح مشتق + عمود عملية حالة الكتاب
        Reg(new QueryDef
        {
            Name = "كشف المكتبة", TableId = books.Id,
            Joins =
            [
                new QueryJoin { Alias = "m", TableId = bookMv.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{BookMovements}.BookID"].ForeignKeyFieldId!, Kind = JoinKind.Left }
            ],
            Columns =
            [
                Grp("t", "Code", "رمز الكتاب"), Grp("t", "Title", "العنوان"), Grp("t", "Author", "المؤلف"),
                Grp("t", "Category", "التصنيف"), Grp("t", "MinCopies", "الحد الأدنى"),
                new QueryColumn { Alias = "m", Field = "BalanceEffect", Aggregate = QueryAggregate.Sum, Caption = "النسخ المتاحة" },
                new QueryColumn
                {
                    Caption = "حالة الكتاب",
                    Operation = new OperationBinding
                    {
                        OperationId = x.Ops["BookStatus"].OperationId,
                        Inputs = { ["Balance"] = "m.BalanceEffect", ["MinCopies"] = "t.MinCopies" }
                    }
                }
            ],
            Sort = [new QuerySort { Alias = "t", Field = "Code" }],
            Limit = 5000
        });

        // 9) رسوم مستحقة: مرشح عملية على صفوف الرسوم (المتبقي > 0)
        Reg(new QueryDef
        {
            Name = "رسوم مستحقة", TableId = fees.Id,
            FilterOperation = new OperationBinding
            {
                OperationId = x.Ops["HasDue"].OperationId,
                Inputs = { ["Remaining"] = "t.Remaining" }
            },
            Columns =
            [
                Col("t", "StudentID", "الطالب"), Col("t", "FeeType", "نوع الرسم"), Col("t", "Term", "الفصل"),
                Col("t", "NetFee", "الصافي"), Col("t", "PaidAmount", "المدفوع"), Col("t", "Remaining", "المتبقي"), Col("t", "Status", "الحالة")
            ],
            Sort = [new QuerySort { Alias = "t", Field = "StudentID" }],
            Limit = 5000
        });

        // 10) سجل حركات المكتبة: سجل زمني بسيط
        Reg(new QueryDef
        {
            Name = "سجل حركات المكتبة", TableId = bookMv.Id,
            Columns =
            [
                Col("t", "MovementNumber", "رقم الحركة"), Col("t", "MovementDate", "التاريخ"), Col("t", "Type", "النوع"),
                Col("t", "BookTitleSnapshot", "الكتاب"), Col("t", "BorrowerName", "المستعير"),
                Col("t", "Quantity", "الكمية"), Col("t", "BalanceEffect", "الأثر"), Col("t", "DueDate", "الاسترداد")
            ],
            Sort =
            [
                new QuerySort { Alias = "t", Field = "MovementDate" },
                new QuerySort { Alias = "t", Field = "MovementNumber" }
            ],
            Limit = 5000
        });
    }

    // ================================================================== reports (استوديو التقارير)
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, string? subtitle = null, params string[] totals)
        {
            var t = x[table];
            var r = new ReportDef
            {
                Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter, GroupBy = group, Landscape = landscape,
                Signatures = ["مسؤول الشؤون", "المراجع", "المعتمد"], RightToLeft = true
            };
            foreach (var c in columns.Split(','))
                r.Columns.Add(new ReportColumn { Path = c, Header = t.Field(c)?.DisplayName ?? c, Aggregate = totals.Contains(c) ? AggregateKind.Sum : AggregateKind.None });
            if (sort is not null) foreach (var p in sort.Split(',')) r.Sort.Add(new SortSpec { Path = p.TrimStart('-'), Descending = p.StartsWith('-') });
            x.D.Reports.Add(r);
        }
        R("RptStudents", "كشف الطلاب", Students, "Number,Name,Gender,GuardianName,GuardianPhone,IsActive", sort: "Name", landscape: true,
            subtitle: "قائمة الطلاب الكاملة. للتجميع حسب الفصول استخدم تقرير «قوائم الفصول».");
        R("RptClassList", "قوائم الفصول", Students, "Name,Gender,GuardianPhone", sort: "ClassID,Name", group: "ClassID",
            subtitle: "طلاب كل فصل تحت عنوانه — رتّب حسب «الفصل» ثم «الاسم».");
        R("RptAttendanceDaily", "الحضور اليومي", Attendance, "AttendanceDate,StudentID,Status,LateMinutes", sort: "AttendanceDate", group: "AttendanceDate", landscape: true, totals: "LateMinutes",
            subtitle: "حضور كل يوم مع مجموع دقائق التأخير. للغياب فقط استخدم تقرير «كشف الغياب».");
        R("RptAbsence", "كشف الغياب", Attendance, "AttendanceDate,StudentID,Notes", ConditionNode.Compare("Status", CompareOp.Equals, "غائب"), "AttendanceDate", landscape: true,
            subtitle: "كل سجلات الغياب (مرشح حالة = غائب).");
        R("RptExamResults", "نتائج الاختبارات", Exams, "ExamDate,ExamName,StudentID,Score,MaxScore,Percentage,GradeLetter", sort: "SubjectID,ExamDate", group: "SubjectID", landscape: true, totals: "Score",
            subtitle: "نتائج مجمّعة حسب المادة؛ النسبة والتقدير محسومان بالقواعد ويُخزّنان.");
        R("RptSubjectStats", "إحصاءات المواد", Exams, "SubjectID,Score,Percentage", sort: "SubjectID", group: "SubjectID", totals: "Score,Percentage",
            subtitle: "ملخص كل مادة: مجموع الدرجات والنسب. للمتوسطات والأعلى/الأدنى استخدم استعلام «إحصاءات المواد».");
        R("RptFeesDue", "الرسوم المستحقة", Fees, "StudentID,FeeType,Term,NetFee,PaidAmount,Remaining,Status", ConditionNode.Compare("Remaining", CompareOp.GreaterThan, "0"), "StudentID", landscape: true, totals: "NetFee,PaidAmount,Remaining",
            subtitle: "الرسوم التي لم تُسدّد بالكامل (المتبقي > 0) — الإجماليات تظهر في تذييل التقرير.");
        R("RptStudentStatement", "كشف حساب طالب", Fees, "FeeType,Term,Amount,DiscountPct,NetFee,PaidAmount,Remaining,Status", sort: "StudentID", group: "StudentID", landscape: true, totals: "Amount,NetFee,PaidAmount,Remaining",
            subtitle: "كشف حساب كل طالب مجمّعًا: الصافي بعد الخصم والمتبقي محسوبة بالقواعد.");
        R("RptLibraryStock", "جرد المكتبة", BookMovements, "BookTitleSnapshot,Type,Quantity,BalanceEffect", sort: "BookID,MovementDate", group: "BookID", landscape: true, totals: "BalanceEffect",
            subtitle: "إجمالي الأثر لكل كتاب = النسخ المتاحة على الرف (إيداع ناقص استعارة).");
        R("RptBookCard", "بطاقة حركة كتاب", BookMovements, "MovementDate,MovementNumber,Type,BorrowerName,Quantity,BalanceEffect,DueDate,Notes", sort: "BookID,MovementDate", group: "BookID", landscape: true, totals: "Quantity,BalanceEffect");
    }

    // ================================================================== workflows (استوديو سير العمل)
    private static Dictionary<string, WorkflowDef> Workflows(Ctx x)
    {
        var res = new Dictionary<string, WorkflowDef>();

        var paid = new WorkflowDef
        {
            Name = "إشعار إتمام السداد",
            Description = "يشتعل عند تغيّر حالة السداد إلى «مدفوع»: يرسل إشعارًا ويُنشئ مهمة أرشفة إيصال لدى المحاسب. مثال على مشغّل StatusChanged وخطوات متسلسلة (Notify ثم CreateTask).",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.StatusChanged, TableId = x[Fees].Id, FieldId = x.F(Fees, "Status").Id, Value = "مدفوع" }
        };
        paid.Steps.Add(new WorkflowStep
        {
            Name = "إشعار السداد", Type = WorkflowStepType.Notify,
            Params = new Dictionary<string, string> { ["Title"] = "اكتمل سداد الرسوم", ["Body"] = "الطالب {StudentID} — {FeeType}: تم سداد المبلغ بالكامل." }
        });
        paid.Steps.Add(new WorkflowStep
        {
            Name = "مهمة أرشفة الإيصال", Type = WorkflowStepType.CreateTask,
            Params = new Dictionary<string, string> { ["Title"] = "أرشفة إيصال سداد الطالب {StudentID}", ["RoleName"] = "محاسب", ["Priority"] = "متوسطة", ["DueDays"] = "3" }
        });
        x.D.Workflows.Add(paid); res["paid"] = paid;

        var absence = new WorkflowDef
        {
            Name = "متابعة الغياب",
            Description = "يشتعل عند إنشاء سجل حضور جديد بشرط أن تكون الحالة «غائب»: يُنشئ مهمة متابعة لدى مسؤول الشؤون ثم إشعارًا. مثال على مشغّل RecordCreated مع شرط (Condition) على المشغّل.",
            Trigger = new WorkflowTrigger
            {
                Type = WorkflowTriggerType.RecordCreated, TableId = x[Attendance].Id,
                Condition = ConditionNode.Compare("Status", CompareOp.Equals, "غائب")
            }
        };
        absence.Steps.Add(new WorkflowStep
        {
            Name = "مهمة المتابعة", Type = WorkflowStepType.CreateTask,
            Params = new Dictionary<string, string> { ["Title"] = "متابعة غياب الطالب {StudentID} بتاريخ {AttendanceDate}", ["RoleName"] = "مسؤول الشؤون", ["Priority"] = "عالية", ["DueDays"] = "1" }
        });
        absence.Steps.Add(new WorkflowStep
        {
            Name = "إشعار المتابعة", Type = WorkflowStepType.Notify,
            Params = new Dictionary<string, string> { ["Title"] = "بدأت متابعة غياب", ["Body"] = "أُنشئت مهمة متابعة للطالب {StudentID}." }
        });
        x.D.Workflows.Add(absence); res["absence"] = absence;

        var approval = new WorkflowDef
        {
            Name = "اعتماد فاتورة الرسوم",
            Description = "سير عمل يدوي (Manual) يُشغَّل من زر شاشة الرسوم: خطوة اعتماد (Approval) توقف التشغيل وتنشئ مهمة اعتماد لدى مدير الأكاديمية، وبعد الاعتماد يرسل إشعارًا. جرّبه من زر «طلب اعتماد الفاتورة».",
            Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.Manual }
        };
        approval.Steps.Add(new WorkflowStep
        {
            Name = "اعتماد المدير", Type = WorkflowStepType.Approval,
            Params = new Dictionary<string, string> { ["Roles"] = "مدير الأكاديمية", ["Title"] = "اعتماد فاتورة رسوم الطالب {StudentID}" }
        });
        approval.Steps.Add(new WorkflowStep
        {
            Name = "إشعار الاعتماد", Type = WorkflowStepType.Notify,
            Params = new Dictionary<string, string> { ["Title"] = "تم اعتماد الفاتورة", ["Body"] = "اعتمد مدير الأكاديمية فاتورة الطالب {StudentID}." }
        });
        x.D.Workflows.Add(approval); res["approval"] = approval;
        return res;
    }

    // ================================================================== block graphs (استوديو الكتل)
    private static Dictionary<string, BlockGraph> BlockGraphs(Ctx x)
    {
        var res = new Dictionary<string, BlockGraph>();

        // مخطط 1: بداية ← جلب الغياب ← لكل سجل (مهمة متابعة + تدقيق) ← إشعار الختام
        var g1 = new BlockGraph
        {
            Name = "مراجعة الغياب المتكرر",
            Description = "مخطط كتل تعليمي يُشغَّل من لوحة التحكم: يجلب كل سجلات الغياب، ولكل سجل يُنشئ مهمة متابعة لدى مسؤول الشؤون ويسجل حدث تدقيق، ثم يرسل إشعار ختام. لاحظ روابط القيم (list/item) مقابل روابط التدفق (next/body/done).",
            Nodes =
            [
                new BlockNode { Id = "s", BlockId = "auto.start", Title = "بداية المراجعة", X = 40, Y = 200 },
                new BlockNode { Id = "q", BlockId = "data.query", Title = "جلب سجلات الغياب", X = 300, Y = 60,
                    Props = new Dictionary<string, string> { ["table"] = x[Attendance].Id, ["field"] = "Status", ["operator"] = "Equals", ["value"] = "غائب", ["limit"] = "1000" } },
                new BlockNode { Id = "fe", BlockId = "auto.for_each", Title = "لكل سجل غياب", X = 560, Y = 200 },
                new BlockNode { Id = "tk", BlockId = "wf.task", Title = "مهمة متابعة الغياب", X = 820, Y = 120,
                    Props = new Dictionary<string, string> { ["title"] = "متابعة غياب مسجل", ["role"] = "مسؤول الشؤون", ["dueDays"] = "2" } },
                new BlockNode { Id = "au", BlockId = "action.audit", Title = "تسجيل المراجعة", X = 1080, Y = 120,
                    Props = new Dictionary<string, string> { ["operation"] = "مراجعة الغياب (مخطط كتل)" } },
                new BlockNode { Id = "nt", BlockId = "notify.send", Title = "إشعار الختام", X = 820, Y = 360,
                    Props = new Dictionary<string, string> { ["title"] = "اكتملت مراجعة الغياب", ["body"] = "تمت مراجعة سجلات الغياب وإنشاء مهام المتابعة." } }
            ],
            Links =
            [
                new BlockLink { FromNodeId = "s", FromPort = "next", ToNodeId = "fe", ToPort = "in" },
                new BlockLink { FromNodeId = "q", FromPort = "list", ToNodeId = "fe", ToPort = "list" },
                new BlockLink { FromNodeId = "fe", FromPort = "body", ToNodeId = "tk", ToPort = "in" },
                new BlockLink { FromNodeId = "fe", FromPort = "item", ToNodeId = "tk", ToPort = "record" },
                new BlockLink { FromNodeId = "tk", FromPort = "next", ToNodeId = "au", ToPort = "in" },
                new BlockLink { FromNodeId = "fe", FromPort = "done", ToNodeId = "nt", ToPort = "in" }
            ]
        };
        x.D.BlockGraphs.Add(g1); res["absenceReview"] = g1;

        // مخطط 2: بداية ← عدّ الطلاب ← تحويل إلى نص ← إشعار بعدد الطلاب (قيم فقط بلا تدفق بين منتجي القيم)
        var g2 = new BlockGraph
        {
            Name = "إشعار بعدد الطلاب",
            Description = "مخطط كتل مصغّر لتعليم روابط القيم: عدد الطلاب (data.count) يمر عبر محول نص (calc.to_text) إلى نص الإشعار (notify.send). يُشغَّل من لوحة التحكم.",
            Nodes =
            [
                new BlockNode { Id = "s", BlockId = "auto.start", Title = "بداية", X = 40, Y = 200 },
                new BlockNode { Id = "cnt", BlockId = "data.count", Title = "عدّ الطلاب", X = 300, Y = 100,
                    Props = new Dictionary<string, string> { ["table"] = x[Students].Id } },
                new BlockNode { Id = "tt", BlockId = "calc.to_text", Title = "تحويل لرقم إلى نص", X = 560, Y = 100 },
                new BlockNode { Id = "nt", BlockId = "notify.send", Title = "إرسال العدد", X = 820, Y = 200,
                    Props = new Dictionary<string, string> { ["title"] = "عدد الطلاب" } }
            ],
            Links =
            [
                new BlockLink { FromNodeId = "s", FromPort = "next", ToNodeId = "nt", ToPort = "in" },
                new BlockLink { FromNodeId = "cnt", FromPort = "count", ToNodeId = "tt", ToPort = "value" },
                new BlockLink { FromNodeId = "tt", FromPort = "out", ToNodeId = "nt", ToPort = "text" }
            ]
        };
        x.D.BlockGraphs.Add(g2); res["studentCount"] = g2;
        return res;
    }

    // ================================================================== rules (استوديو القواعد)
    private static void Rules(Ctx x)
    {
        // --- الرسوم: سلسلة حسابية بثلاث قواعد متتالية الأولويات (تعليم SetValue المتسلسل)
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب صافي الرسوم", Description = "BeforeSave: الصافي = المبلغ × (1 − الخصم/100) مقربًا لمنزلتين. الخصم الفارغ يُعامل كصفر عبر COALESCE.",
            TableId = x[Fees].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "NetFee").Id, Value = "=ROUND(Amount*(1-COALESCE(DiscountPct,0)/100),2)" }] }]
        });
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب المبلغ المتبقي", Description = "BeforeSave (بعد الصافي): المتبقي = الصافي − المدفوع.",
            TableId = x[Fees].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "Remaining").Id, Value = "=ROUND(COALESCE(NetFee,0)-COALESCE(PaidAmount,0),2)" }] }]
        });
        x.D.Rules.Add(new RuleDef
        {
            Name = "حالة السداد التلقائية", Description = "BeforeSave (بعد المتبقي): مدفوع إن لم يتبقَّ شيء، جزئي إن دُفع بعضه، غير مدفوع إن لم يُدفع شيء.",
            TableId = x[Fees].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 3,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "Status").Id, Value = "=IF(Remaining<=0,\"مدفوع\",IF(Remaining<NetFee,\"جزئي\",\"غير مدفوع\"))" }] }]
        });
        // --- توضيح تفاعلي عند تغيير نوع الرسم: فروع IF/ELSE متعددة على FieldChange
        x.D.Rules.Add(new RuleDef
        {
            Name = "توضيح نوع الرسم", Description = "FieldChange + FormLoad: تملأ حقل «توضيح» بنص يناسب نوع الرسم المختار (فروع متعددة).",
            TableId = x[Fees].Id, Triggers = [RuleTrigger.FormLoad, RuleTrigger.FieldChange], Priority = 1,
            Branches =
            [
                new RuleBranch { Condition = ConditionNode.Compare("FeeType", CompareOp.Equals, "مواصلات"), Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "HintText").Id, Value = "رسوم النقل تُدفع مقدّمًا مع بداية الفصل." }] },
                new RuleBranch { Condition = ConditionNode.Compare("FeeType", CompareOp.Equals, "أنشطة"), Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "HintText").Id, Value = "رسوم الأنشطة اختيارية وتُسدّد قبل الرحلات والفعاليات." }] },
                new RuleBranch { Condition = ConditionNode.Compare("FeeType", CompareOp.Equals, "أقساط دراسية"), Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "HintText").Id, Value = "الأقساط تُقسّط على دفعات الفصل؛ تابع «المتبقي» بعد كل دفعة." }] },
                new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Fees, "HintText").Id, Value = "اختر نوع الرسم لعرض التوضيح المناسب." }] }
            ]
        });

        // --- الاختبارات: النسبة والتقدير محسومان هنا ومخزّنان (للاستعلام والتجميع لاحقًا)
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب نسبة الاختبار", Description = "BeforeSave: النسبة = الدرجة/العظمى × 100 مقربة لمنزلة واحدة (0 إن كانت العظمى صفرًا). حقل مخزّن للقراءة فقط ليُستعلم ويُجمّع.",
            TableId = x[Exams].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Exams, "Percentage").Id, Value = "=IF(MaxScore>0,ROUND(Score/MaxScore*100,1),0)" }] }]
        });
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب تقدير الاختبار", Description = "BeforeSave: تقدير نصي من النسبة (ممتاز 90+ ... يحتاج دعم دون 60) — عتبات صريحة قابلة للتعديل من استوديو القواعد.",
            TableId = x[Exams].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Exams, "GradeLetter").Id, Value = "=IF(COALESCE(MaxScore,0)=0,\"—\",IF(Score/MaxScore>=0.9,\"ممتاز\",IF(Score/MaxScore>=0.8,\"جيد جدًا\",IF(Score/MaxScore>=0.7,\"جيد\",IF(Score/MaxScore>=0.6,\"مقبول\",\"يحتاج دعم\")))))" }] }]
        });

        // --- الحضور: منع التأخير بلا دقائق + إخفاء/إظهار حقل الدقائق في النموذج
        x.D.Rules.Add(new RuleDef
        {
            Name = "دقائق التأخير إلزامية عند التأخير", Description = "BeforeSave BlockSave: الحالة «متأخر» مع دقائق فارغة أو صفر تُرفض برسالة عربية.",
            TableId = x[Attendance].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.All(
                    ConditionNode.Compare("Status", CompareOp.Equals, "متأخر"),
                    ConditionNode.Any(
                        ConditionNode.Compare("LateMinutes", CompareOp.IsEmpty, null),
                        ConditionNode.Compare("LateMinutes", CompareOp.LessOrEqual, "0"))),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "عند تسجيل حالة «متأخر» يجب إدخال دقائق التأخير (أكبر من صفر)." }]
            }]
        });
        x.D.Rules.Add(new RuleDef
        {
            Name = "إظهار دقائق التأخير عند الحاجة", Description = "FormLoad/FieldChange: فرع «متأخر» يُظهر حقل الدقائق، والفرع الافتراضي (Else) يُخفيه — أمثلة على تأثيرَي Show/Hide.",
            TableId = x[Attendance].Id, Triggers = [RuleTrigger.FormLoad, RuleTrigger.FieldChange], Priority = 1,
            Branches =
            [
                new RuleBranch { Condition = ConditionNode.Compare("Status", CompareOp.Equals, "متأخر"), Effects = [new RuleEffect { Type = RuleEffectType.Show, Target = x.F(Attendance, "LateMinutes").Id }] },
                new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.Hide, Target = x.F(Attendance, "LateMinutes").Id }] }
            ]
        });

        // --- الطلاب: هاتف ولي الأمر إلزامي للنشطين فقط
        x.D.Rules.Add(new RuleDef
        {
            Name = "هاتف ولي الأمر إلزامي", Description = "BeforeSave BlockSave مشروط (نشط + هاتف فارغ): للطلاب غير النشطين (المؤرشفين) لا يُطلب الهاتف.",
            TableId = x[Students].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                // تعبير شرطي بدل مقارنة Equals على قيمة منطقية (مقارنة القواعد لا تساوي true النصية بقيمة منطقية)
                Condition = ConditionNode.Expr("IsActive AND LEN(GuardianPhone)=0"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "هاتف ولي الأمر مطلوب لكل طالب نشط. املأ الحقل أو عطّل «نشط» للطالب المؤرشف." }]
            }]
        });

        // --- الاختبارات: تنبيه تفوق (Notify) وتحذير غير مانع (ShowMessage)
        x.D.Rules.Add(new RuleDef
        {
            Name = "تنبيه التفوق", Description = "AfterSave Notify: نسبة 90% فأكثر تطلق إشعار تهنئة باسم الطالب ونسبته.",
            TableId = x[Exams].Id, Triggers = [RuleTrigger.AfterSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Compare("Percentage", CompareOp.GreaterOrEqual, "90"),
                Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = "🌟 تفوق! الطالب {StudentID} حقق {Percentage}% في {ExamName}." }]
            }]
        });
        x.D.Rules.Add(new RuleDef
        {
            Name = "تحذير تجاوز الدرجة العظمى", Description = "BeforeSave ShowMessage (غير مانع): تنبّه عند الدرجة أكبر من العظمى لكنها لا تمنع الحفظ — قارن مع BlockSave في قواعد الحضور والطلاب.",
            TableId = x[Exams].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Score>MaxScore"),
                Effects = [new RuleEffect { Type = RuleEffectType.ShowMessage, Message = "تنبيه: تحقق من الدرجة مقابل الدرجة العظمى." }]
            }]
        });

        // --- المكتبة: حساب الأثر على الرصيد (استعارة سالب، إيداع موجب)
        x.D.Rules.Add(new RuleDef
        {
            Name = "حساب أثر حركة المكتبة", Description = "BeforeSave: الأثر = ‎−الكمية للاستعارة و+الكمية للإيداع؛ حقل للقراءة فقط. حارس الرصيد المشتق يمنع السالب عبر الزمن.",
            TableId = x[BookMovements].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(BookMovements, "BalanceEffect").Id, Value = "=IF(Type=\"استعارة\",-Quantity,Quantity)" }] }]
        });
    }

    // ================================================================== screen helpers
    private static ComponentDef C(ComponentType type, string name, double x, double y, double w, double h, string? text = null) =>
        new() { Type = type, Name = name, X = x, Y = y, Width = w, Height = h, Text = text };
    private static ActionStep A(ActionType t, params (string K, string V)[] p) => new() { Type = t, Params = p.ToDictionary(v => v.K, v => v.V) };
    private static ComponentDef Btn(string name, double x, double y, double w, string text, params ActionStep[] steps)
    {
        var b = C(ComponentType.Button, name, x, y, w, 36, text);
        b.Events["Click"] = [.. steps];
        return b;
    }
    private static ComponentDef Title(string text)
    {
        var l = C(ComponentType.Label, "lblTitle", 20, 12, 1160, 40, text);
        l.Props[PropKeys.FontSize] = "22"; l.Props[PropKeys.FontWeight] = "Bold";
        return l;
    }
    private static ComponentDef Hint(string name, double y, string text, double h = 44)
    {
        var l = C(ComponentType.Label, name, 20, y, 1160, h, text);
        l.Props[PropKeys.FontSize] = "13";
        return l;
    }
    private static ComponentDef Grid(string name, TableDef t, FormDef? form, double x, double y, double w, double h, ConditionNode? filter = null, string? columns = null, bool readOnly = false)
    {
        var g = C(ComponentType.DataGrid, name, x, y, w, h);
        g.Props[PropKeys.TableId] = t.Id; g.Props[PropKeys.PageSize] = "50"; g.Props[PropKeys.ShowToolbar] = "compact";
        if (form is not null) { g.Props[PropKeys.FormId] = form.Id; g.Events["RowDoubleClick"] = [A(ActionType.OpenRecord, ("FormId", form.Id), ("TableId", t.Id))]; }
        if (filter is not null) g.Props[PropKeys.Filter] = Json.Serialize(filter, false);
        if (columns is not null) g.Props[PropKeys.Columns] = columns;
        if (readOnly) { g.Props[PropKeys.AllowAdd] = "false"; g.Props[PropKeys.AllowDelete] = "false"; }
        return g;
    }
    private static ComponentDef QueryGrid(string name, string title, QueryDef q, double x, double y, double w, double h)
    {
        var g = C(ComponentType.DataGrid, name, x, y, w, h, title);
        g.Props[PropKeys.QueryId] = q.Id;
        g.Props[PropKeys.PageSize] = "50";
        return g;
    }
    private static ComponentDef Kpi(string name, double kx, double ky, string text, TableDef t, AggregateKind agg, string? valueField, ConditionNode? filter, string icon)
    {
        var k = C(ComponentType.Kpi, name, kx, ky, 280, 110, text);
        k.Props[PropKeys.TableId] = t.Id; k.Props[PropKeys.Aggregate] = agg.ToString(); k.Props[PropKeys.Icon] = icon;
        if (valueField is not null) k.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id;
        if (filter is not null) k.Props[PropKeys.Filter] = Json.Serialize(filter, false);
        k.Props[PropKeys.Format] = "#,0.###";
        return k;
    }
    private static ComponentDef Chart(string name, double x, double y, double w, double h, string title, TableDef t, AggregateKind agg, string valueField, string groupField, string chartType)
    {
        var c = C(ComponentType.Chart, name, x, y, w, h, title);
        c.Props[PropKeys.TableId] = t.Id; c.Props[PropKeys.Aggregate] = agg.ToString();
        c.Props[PropKeys.ValueFieldId] = t.Field(valueField)!.Id; c.Props[PropKeys.GroupFieldId] = t.Field(groupField)!.Id;
        c.Props[PropKeys.ChartType] = chartType;
        return c;
    }
    private static ScreenDef Screen(Ctx x, string name, string title, string icon, ScreenKind kind = ScreenKind.Page)
    {
        var s = new ScreenDef { Name = name, Title = title, Icon = icon, Kind = kind };
        x.D.Screens.Add(s);
        return s;
    }
    private static void Z(ScreenDef s) { for (var i = 0; i < s.Components.Count; i++) s.Components[i].ZIndex = i; }

    // ================================================================== screens (استوديو الشاشات + لوحات المعلومات)
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms, Dictionary<string, WorkflowDef> workflows, Dictionary<string, BlockGraph> graphs)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["students"] = ListLike(x, Students, forms.Student, "StudentsScreen", "الطلاب", "🎓",
            "Number,Name,ClassID,Gender,GuardianPhone,EnrollmentDate,IsActive",
            "بطاقة الطالب (نقرة مزدوجة) مقسمة قسمين وتعرض شبكتي الحضور والنتائج ابنتين داخل النموذج. حذف الطالب متسلسل: يحذف حضوره ونتائجه معه (Cascade) لكنه ممنوع إن وُجدت له رسوم (Restrict).", 800);
        sc["classes"] = ListLike(x, Classes, forms.Class, "ClassesScreen", "الفصول", "🏷",
            "Name,Stage,Room,Capacity,TeacherID,AcademicYear",
            "بطاقة الفصل تعرض طلابه في شبكة ابنة. لمعرفة امتلاء كل فصل راجع استعلام «امتلاء الفصول» (عدّ الطلاب + عمود عملية حالة الامتلاء).", 800);
        sc["teachers"] = ListLike(x, Teachers, forms.ByTable[Teachers], "TeachersScreen", "المعلمون", "👨‍🏫",
            "Code,Name,Specialty,Phone,Email,MonthlySalary,IsActive,Rating",
            "شاشة مولّدة (GenerateListScreen) معدّلة بالأزرار والعناوين — نفس النمط المستخدم في بقية الشاشات القائمة.", 800);
        sc["attendance"] = TypedList(x, "AttendanceScreen", "سجل الحضور", "🗓", x[Attendance], forms.Attendance,
            "StudentID,AttendanceDate,Status,LateMinutes,Notes",
            "حقل «دقائق التأخير» يظهر في النموذج عند اختيار «متأخر» فقط (قاعدة Show/Hide) ويُمنع الحفظ بلا دقائق عند التأخير (قاعدة BlockSave). سير عمل «متابعة الغياب» يشتعل تلقائيًا عند تسجيل غائب.");
        sc["exams"] = TypedList(x, "ExamsScreen", "نتائج الاختبارات", "📝", x[Exams], forms.Exam,
            "StudentID,SubjectID,ExamName,ExamDate,Score,MaxScore,Percentage,GradeLetter",
            "النسبة والتقدير محسومان بقاعدتين عند الحفظ (حقول للقراءة فقط) ليُخزّنا ويُستعلما. نسبة 90% فأكثر ترسل إشعار تهنئة (قاعدة Notify)، والدرجة فوق العظمى تُنبّه برسالة غير مانعة (ShowMessage).");
        sc["fees"] = TypedList(x, "FeesScreen", "الرسوم والمدفوعات", "💳", x[Fees], forms.Fee,
            "StudentID,FeeType,Term,Amount,DiscountPct,LateDays,PaidAmount,NetFee,Remaining,Status",
            "الحقول «الصافي/المتبقي/الحالة» محسوبة بثلاث قواعد متتالية عند كل حفظ. جرّب زري «حساب الفاتورة النهائية» (عملية مركبة) و«طلب اعتماد الفاتورة» (سير عمل يدوي) في الشريط العلوي.");
        sc["books"] = ListLike(x, Books, forms.ByTable[Books], "BooksScreen", "كتب المكتبة", "📖",
            "Code,Title,Author,Category,ShelfLocation,MinCopies",
            "لا يوجد حقل «عدد النسخ» مخزّن هنا: المتاح على الرف مشتق من الحركات (إيداع ناقص استعارة) ويظهر في «كشف المكتبة».", 800);
        sc["borrow"] = TypedList(x, "BorrowScreen", "استعارة الكتب", "📤", x[BookMovements], forms.Borrow,
            "MovementNumber,MovementDate,BookTitleSnapshot,BorrowerName,Quantity,BalanceEffect,DueDate",
            "شاشة «استعارة» تعرض نوع استعارة فقط من سجل الحركات الواحد، ونموذجها يثبّت النوع (حقل مخفي بقيمة افتراضية) — نفس أسلوب شاشتي الوارد والصادر في قوالب المخازن.", Borrow);
        sc["deposit"] = TypedList(x, "DepositScreen", "إيداع الكتب", "📥", x[BookMovements], forms.Deposit,
            "MovementNumber,MovementDate,BookTitleSnapshot,Quantity,BalanceEffect,Notes",
            "شاشة «إيداع» تعرض نوع إيداع فقط. عند اختيار كتاب يختم الحارس لقطات بياناته على الحركة تلقائيًا.", Deposit);
        sc["library"] = LibraryDashboard(x, sc);
        sc["settings"] = SettingsScreen(x, forms.ByTable[Settings]);
        sc["dashboard"] = Dashboard(x, sc, workflows, graphs);
        return sc;
    }

    private static ScreenDef ListLike(Ctx x, string table, FormDef form, string name, string title, string icon, string columns, string hint, double height)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[table], form);
        s.Name = name; s.Title = title; s.Icon = icon;
        if (s.FindComponent("lblTitle") is { } l) l.Text = title;
        if (s.FindComponent("grid") is { } g) { g.Height = 590; g.Props[PropKeys.Columns] = columns; }
        s.Components.Add(Btn("btnHome", 1040, 16, 140, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        s.Components.Add(Hint("lblHint", 720, hint));
        s.Height = height;
        Z(s);
        return s;
    }

    private static ScreenDef TypedList(Ctx x, string name, string title, string icon, TableDef t, FormDef form, string columns, string hint, string? typeFilter = null)
    {
        var s = Screen(x, name, title, icon);
        var refresh = A(ActionType.Refresh, ("Target", "grid"));
        var search = C(ComponentType.SearchBox, "txtSearch", 460, 108, 360, 34);
        search.Props[PropKeys.TargetComponent] = "grid"; search.Props[PropKeys.Placeholder] = $"ابحث في {title}...";
        s.Components.AddRange([Title(title), search]);
        double bx = 20; const double by = 62;
        void Add(ComponentDef b) { b.X = bx; b.Y = by; bx += b.Width + 8; s.Components.Add(b); }
        Add(Btn("btnNew", 0, 0, 110, "＋ جديد", A(ActionType.Add, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnOpen", 0, 0, 90, "فتح", A(ActionType.OpenRecord, ("TableId", t.Id), ("FormId", form.Id)), refresh));
        Add(Btn("btnDelete", 0, 0, 110, "حذف", A(ActionType.Delete, ("TableId", t.Id)), refresh));
        Add(Btn("btnExport", 0, 0, 130, "تصدير Excel", A(ActionType.ExportXlsx, ("TableId", t.Id))));
        if (name == "FeesScreen")
        {
            Add(Btn("btnInvoice", 0, 0, 210, "🧾 حساب الفاتورة النهائية",
                A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Invoice"].OperationId),
                    ("Args", "Amount = Amount\nDiscountPct = DiscountPct\nLateDays = LateDays"), ("ShowResult", "true"), ("Refresh", "true"))));
            Add(Btn("btnApprove", 0, 0, 200, "✋ طلب اعتماد الفاتورة",
                // WorkflowId يُملأ بالمعرف الفعلي في Navigation(); هنا اسم سير العمل للقراءة
                A(ActionType.RunWorkflow, ("WorkflowId", "اعتماد فاتورة الرسوم"))));
        }
        if (name == "ExamsScreen")
            Add(Btn("btnPrint", 0, 0, 160, "🖨 طباعة النتائج", A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptExamResults").Id))));
        Add(Btn("btnHome", 0, 0, 130, "⌂ الرئيسية", A(ActionType.OpenScreen, ("ScreenId", x.D.HomeScreenId ?? ""))));
        var filter = typeFilter is null ? null : ConditionNode.Compare("Type", CompareOp.Equals, typeFilter);
        s.Components.Add(Grid("grid", t, form, 20, 154, 1160, 560, filter, columns));
        s.Components.Add(Hint("lblHint", 728, hint));
        s.Height = 810;
        Z(s);
        return s;
    }

    private static ScreenDef LibraryDashboard(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var s = Screen(x, "LibraryScreen", "لوحة المكتبة", "📚", ScreenKind.Dashboard);
        var books = x[Books]; var mv = x[BookMovements];
        s.Components.Add(Title("لوحة المكتبة"));
        s.Components.Add(Hint("lblHint", 58,
            "هذه الشاشة لوحة معلومات (Dashboard) ثانية في النظام — المنصة تدعم أكثر من لوحة. الأرقام أدناه مشتقة من حركات المكتبة: المتاح = مجموع الأثر (إيداع موجب واستعارة سالب)، وحارس الرصيد المشتق يمنع السالب عبر الزمن ما لم يُسمح به من الإعدادات."));
        ConditionNode Type(string v) => ConditionNode.Compare("Type", CompareOp.Equals, v);
        var kBooks = Kpi("kpiBooks", 20, 110, "عناوين الكتب", books, AggregateKind.Count, null, null, "📖");
        var kAvail = Kpi("kpiAvail", 310, 110, "نسخ متاحة (صافي الأثر)", mv, AggregateKind.Sum, "BalanceEffect", null, "✔");
        var kBorrow = Kpi("kpiBorrow", 600, 110, "عمليات الاستعارة", mv, AggregateKind.Count, null, Type(Borrow), "📤");
        var kDeposit = Kpi("kpiDeposit", 890, 110, "عمليات الإيداع", mv, AggregateKind.Count, null, Type(Deposit), "📥");
        foreach (var k in new[] { kBooks, kBorrow, kDeposit }) k.Props[PropKeys.Format] = "#,0";
        s.Components.AddRange([kBooks, kAvail, kBorrow, kDeposit]);
        s.Components.Add(QueryGrid("gridStock", "كشف المكتبة — المتاح وحالة كل كتاب", x.Q["كشف المكتبة"], 20, 240, 1160, 340));
        double bx = 20; const double by = 600;
        void Nav(string name, string text, string key, double w = 170)
        {
            var b = Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", sc[key].Id)));
            bx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoBorrow", "📤 تسجيل استعارة", "borrow");
        Nav("btnGoDeposit", "📥 تسجيل إيداع", "deposit");
        Nav("btnGoBooks", "📖 الكتب", "books");
        s.Height = 680;
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormDef form)
    {
        var s = DesignOps.GenerateListScreen(x.D, x[Settings], form);
        s.Title = "الإعدادات";
        if (s.FindComponent("lblTitle") is { } l) l.Text = "الإعدادات";
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة", A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        s.Components.Add(Btn("btnRefresh", 950, 16, 160, "⟳ تحديث البيانات", A(ActionType.Refresh, ("Target", "grid"))));
        s.Components.Add(Hint("lblHint", 730,
            "«السماح برصيد مكتبة سالب» إعداد حقيقي يقرؤه حارس الرصيد المشتق: عند إيقافه (الافتراضي) تُرفض أي استعارة تجعل رصيد كتاب سالبًا في أي نقطة زمنية، مع عرض الأرقام. فحص سلامة النظام الكامل متاح من مدير الأنظمة."));
        if (s.FindComponent("grid") is { } g) g.Props[PropKeys.Columns] = "AcademyName,ManagerName,AcademicYear,AllowNegativeStock,Notes";
        s.Height = 800;
        Z(s);
        return s;
    }

    private static ScreenDef Dashboard(Ctx x, Dictionary<string, ScreenDef> sc, Dictionary<string, WorkflowDef> workflows, Dictionary<string, BlockGraph> graphs)
    {
        var s = Screen(x, "EduMasterHome", "الرئيسية", "🎓", ScreenKind.Dashboard);
        s.Components.Add(Title("لوحة التحكم التعليمية"));
        s.Components.Add(Btn("btnPrint", 1010, 14, 170, "🖨 طباعة النتائج",
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptExamResults").Id))));
        s.Components.Add(Hint("lblHint", 58,
            "لوحة المعلومات (Dashboard) تجمع مؤشرات KPI ورسومًا وشبكات استعلامات حية. كل مؤشر هنا محسوب مباشرة من جداوله (عدّ/مجموع بشرط)، والشبكتان أسفله مربوطتان باستعلامين يصفّيان بالعمليات المنشورة. جرّب أيضًا زري مخططَي الكتل في الأسفل.",
            44));
        var todayAtt = new ConditionNode { Kind = ConditionKind.Comparison, Field = "AttendanceDate", Operator = CompareOp.Equals, RightKind = OperandKind.Today };
        var kStudents = Kpi("kpiStudents", 20, 110, "الطلاب النشطون", x[Students], AggregateKind.Count, null, ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "🎓");
        var kTeachers = Kpi("kpiTeachers", 310, 110, "المعلمون", x[Teachers], AggregateKind.Count, null, null, "👨‍🏫");
        var kExams = Kpi("kpiExams", 600, 110, "نتائج الاختبارات", x[Exams], AggregateKind.Count, null, null, "📝");
        var kDue = Kpi("kpiDue", 890, 110, "رسوم مستحقة قائمة", x[Fees], AggregateKind.Sum, "Remaining", ConditionNode.Compare("Remaining", CompareOp.GreaterThan, "0"), "💳");
        var kToday = Kpi("kpiToday", 20, 230, "حضور اليوم", x[Attendance], AggregateKind.Count, null, todayAtt, "🗓");
        var kBooks = Kpi("kpiBooks", 310, 230, "عناوين الكتب", x[Books], AggregateKind.Count, null, null, "📖");
        var kClasses = Kpi("kpiClasses", 600, 230, "الفصول", x[Classes], AggregateKind.Count, null, null, "🏷");
        var kAvg = Kpi("kpiAvg", 890, 230, "متوسط درجات الاختبارات", x[Exams], AggregateKind.Average, "Score", null, "📊");
        foreach (var k in new[] { kStudents, kTeachers, kExams, kToday, kBooks, kClasses }) k.Props[PropKeys.Format] = "#,0";
        foreach (var (kpi, key) in new[] { (kStudents, "students"), (kTeachers, "teachers"), (kExams, "exams"), (kDue, "fees"), (kToday, "attendance"), (kBooks, "books"), (kClasses, "classes") })
            kpi.Events["Click"] = [A(ActionType.OpenScreen, ("ScreenId", sc[key].Id))];
        s.Components.AddRange([kStudents, kTeachers, kExams, kDue, kToday, kBooks, kClasses, kAvg]);
        s.Components.Add(Chart("chartExams", 20, 360, 570, 300, "مجموع الدرجات حسب المادة", x[Exams], AggregateKind.Sum, "Score", "SubjectID", "Bar"));
        s.Components.Add(Chart("chartAtt", 610, 360, 570, 300, "الحضور حسب الحالة", x[Attendance], AggregateKind.Count, "Status", "Status", "Bar"));
        s.Components.Add(Hint("lblAlerts", 660, "قائمتا متابعة حيّتان من الاستعلامات (تُحسبان من البيانات الفعلية عند كل عرض):"));
        s.Components.Add(QueryGrid("gridChronic", "تكرار الغياب (3 فأكثر)", x.Q["تكرار الغياب"], 20, 716, 570, 170));
        s.Components.Add(QueryGrid("gridFeesDue", "رسوم مستحقة", x.Q["رسوم مستحقة"], 610, 716, 570, 170));
        double bx = 20; const double by = 900;
        void AddBtn(string name, string text, double w, params ActionStep[] steps)
        {
            var b = Btn(name, bx, by, w, text, steps);
            bx += w + 8; s.Components.Add(b);
        }
        AddBtn("btnGraph1", "🧩 مراجعة الغياب (مخطط كتل)", 230, A(ActionType.RunBlockGraph, ("GraphId", graphs["absenceReview"].Id)));
        AddBtn("btnGraph2", "🧩 إشعار بعدد الطلاب (مخطط كتل)", 250, A(ActionType.RunBlockGraph, ("GraphId", graphs["studentCount"].Id)));
        AddBtn("btnGoLibrary", "📚 لوحة المكتبة", 170, A(ActionType.OpenScreen, ("ScreenId", sc["library"].Id)));
        double nx = 20; const double ny = 960;
        void Nav(string name, string text, string key, double w = 150)
        {
            var b = Btn(name, nx, ny, w, text, A(ActionType.OpenScreen, ("ScreenId", sc[key].Id)));
            nx += w + 8; s.Components.Add(b);
        }
        Nav("btnGoStudents", "🎓 الطلاب", "students");
        Nav("btnGoAttendance", "🗓 الحضور", "attendance");
        Nav("btnGoExams", "📝 النتائج", "exams");
        Nav("btnGoFees", "💳 الرسوم", "fees");
        Nav("btnGoClasses", "🏷 الفصول", "classes");
        Nav("btnGoTeachers", "👨‍🏫 المعلمون", "teachers");
        Nav("btnGoSettings", "🛠 الإعدادات", "settings");
        s.Height = 1040;
        Z(s);
        return s;
    }

    // ================================================================== navigation (استوديو التنقل)
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        // أزرار «الرئيسية» في الشاشات أُنشئت قبل معرفة معرّف الشاشة الرئيسية؛ تُعاد إشارتها الآن
        foreach (var s in sc.Values)
            foreach (var c in s.Components)
                if (c.Name == "btnHome" && c.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps) step.Params["ScreenId"] = sc["dashboard"].Id;
        // زر اعتماد الفاتورة: استبدال اسم سير العمل بالمعرّف الفعلي
        foreach (var s in sc.Values)
            foreach (var c in s.Components)
                if (c.Name == "btnApprove" && c.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps)
                        if (step.Params.TryGetValue("WorkflowId", out var v) && v == "اعتماد فاتورة الرسوم")
                            step.Params["WorkflowId"] = d.Workflows.Single(w => w.Name == "اعتماد فاتورة الرسوم").Id;

        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "🎓");
        var stu = DesignOps.AddNav(d, "الطلاب والدراسة", NavTargetType.Group, null, "🎒");
        DesignOps.AddNav(d, "الطلاب", NavTargetType.Screen, sc["students"].Id, "🎓", stu);
        DesignOps.AddNav(d, "الحضور", NavTargetType.Screen, sc["attendance"].Id, "🗓", stu);
        DesignOps.AddNav(d, "نتائج الاختبارات", NavTargetType.Screen, sc["exams"].Id, "📝", stu);
        DesignOps.AddNav(d, "الرسوم", NavTargetType.Screen, sc["fees"].Id, "💳", stu);
        var adm = DesignOps.AddNav(d, "الإدارة", NavTargetType.Group, null, "🗂");
        DesignOps.AddNav(d, "الفصول", NavTargetType.Screen, sc["classes"].Id, "🏷", adm);
        DesignOps.AddNav(d, "المعلمون", NavTargetType.Screen, sc["teachers"].Id, "👨‍🏫", adm);
        DesignOps.AddNav(d, "لوحة المكتبة", NavTargetType.Screen, sc["library"].Id, "📚");
        DesignOps.AddNav(d, "الإعدادات", NavTargetType.Screen, sc["settings"].Id, "🛠");
        DesignOps.EnsureStandardNavigation(d); // «التقارير» + المهام والبحث الموحّد والإشعارات
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles (استوديو المستخدمون والصلاحيات)
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        var opKeys = x.Ops.Values.Select(o => "operation:" + o.OperationId).ToArray(); // صلاحية تشغيل كل عملية لكل دور (تشمل القراءة فقط للاستعلامات المرتبطة)
        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, params string[] keys) =>
            new() { Name = name, Description = description, System = sys, TablesByName = tables, Actions = keys.Concat(opKeys).ToDictionary(k => k, _ => true) };
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        var admin = All(Full);
        var affairs = All(RO);
        Set(affairs, RWD, Students, Attendance, Classes);
        Set(affairs, RW, Subjects, OperationLog);
        var teacher = All(RO);
        Set(teacher, RW, Exams, Attendance);
        Set(teacher, RWD, Exams);
        var accountant = All(RO);
        Set(accountant, RWD, Fees);
        Set(accountant, RW, Settings);
        var librarian = All(RO);
        Set(librarian, RW, Books);
        Set(librarian, RWD, BookMovements);
        var reader = All(RO);

        return
        [
            Role("مدير الأكاديمية", "صلاحيات كاملة داخل هذا النظام (بيانات ونسخ احتياطي وإدارة مستخدمين وتقارير)؛ الاستعادة الفعلية لدى مدير المنصة فقط، وليس مدير منصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                admin, "edu:invoice", "edu:block.review", "edu:workflow.approve"),
            Role("مسؤول الشؤون", "إدارة الطلاب والحضور والفصول والمواد وسجل العمليات؛ مهام متابعة الغياب تُسند إليه من سير العمل ومخطط الكتل.",
                SystemPermission.Run | SystemPermission.ManageTasks, affairs, "edu:block.review"),
            Role("معلم", "تسجيل وتعديل وحذف نتائج الاختبارات وتسجيل الحضور؛ عرض الطلاب والفصول والمواد فقط.",
                SystemPermission.Run, teacher),
            Role("محاسب", "إدارة الرسوم والمدفوعات وحذفها؛ مهام أرشفة إيصالات السداد تُسند إليه. عرض بقية البيانات فقط.",
                SystemPermission.Run | SystemPermission.ManageTasks, accountant, "edu:invoice", "edu:workflow.approve"),
            Role("أمين المكتبة", "إدارة الكتب وحركات الاستعارة والإيداع (بما فيها الحذف)؛ عرض الطلاب فقط لاختيار المستعير.",
                SystemPermission.Run, librarian),
            Role("قراءة فقط", "عرض وطباعة وتصدير كل شيء وتشغيل الاستعلامات والعمليات المرتبطة بها؛ دون أي تعديل.",
                SystemPermission.Run, reader),
        ];
    }
}
