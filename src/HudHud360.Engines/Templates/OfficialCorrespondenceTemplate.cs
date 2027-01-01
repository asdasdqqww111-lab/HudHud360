using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Importable template «مكتب المخاطبات الرسمية» (Product ID: OfficialCorrespondence) — an
/// official-correspondence office for HudHud360: multiple identity profiles (with uploaded
/// logo/signature/stamp images), runtime-defined document types and custom field definitions,
/// document templates with placeholders applied at save, drafts with no number, atomic
/// issuance assigning a unique number from per-scope/year counters and stamping immutable
/// snapshots (identity, template version, body, details lines, attachments list, custom
/// values), cancellation with reason (number never reused), correction by linked draft copy,
/// a issued-documents register, reports (issued / cancelled / draft preview), Word export of
/// the saved copy, and role-enforced operations. Structure only — no demo data is inserted.
/// </summary>
public static class OfficialCorrespondenceTemplate
{
    public const string Id = "OfficialCorrespondence";
    public const string Name = "مكتب المخاطبات الرسمية";
    public const string SystemName = "مكتب المخاطبات الرسمية";

    private const string Identities = "Identities", DocTypes = "DocumentTypes", DocTemplates = "DocumentTemplates",
        Documents = "Documents", DocDetails = "DocumentDetails", DocAttachments = "DocumentAttachments",
        FieldDefs = "FieldDefinitions", FieldValues = "DocumentFieldValues",
        Sequences = "NumberSequences", Settings = "OfficeSettings";

    private const string StDraft = "مسودة", StIssued = "صادرة", StCancelled = "ملغاة";
    private const string ScopeUnified = "موحد لكل الوثائق", ScopePerType = "مستقل لكل نوع";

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
            Name = "مكتب المخاطبات الرسمية", IsDark = true, Primary = "#1E3A5F", Accent = "#0F766E",
            Background = "#0B0F14", Surface = "#151B22", Text = "#F5F5F5", MutedText = "#A7A9AD",
            Border = "#454A55", InputBackground = "#1C242E", InputBorder = "#454A55"
        };
        d.Settings.RightToLeft = true;
        d.Settings.Language = "ar";
        d.Settings.RequireDeleteReason = true;
        d.Settings.DateFormat = "yyyy/MM/dd";
        d.Settings.AutoBackupHours = 24;
        d.Settings.BackupRetention = 5;
        d.Tasks = new TaskSettings
        {
            Statuses = ["جديدة", "قيد المتابعة", "منجزة", "ملغاة"],
            Priorities = ["منخفضة", "متوسطة", "عالية", "عاجلة"],
            CompletedStatus = "منجزة"
        };
        Tables(x);
        Relations(x);
        Tune(x);
        var forms = Forms(x);
        StockOperations(x);   // إصدار + إلغاء + نسخ كمسودة تصحيح + تصدير Word
        Queries(x);
        BrowseQueries(x);
        Reports(x);
        var screens = Screens(x, forms);
        Rules(x);
        Workflows(x);
        Navigation(x, screens);
        return new TemplateResult { Design = d, Roles = Roles(x) };
    }

    // ================================================================== tables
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
        Table(x, Identities, "ملفات الهوية", "🪪",
            "DisplayName|اسم ملف الهوية|text*!;FullName|الاسم الكامل|text;JobTitle|المسمى الوظيفي|text;GradeTitle|الدرجة الوظيفية|text;" +
            "Department|القسم أو الشعبة|text;Administration|الإدارة|text;Organization|المؤسسة أو الدائرة|text;EntityName|اسم الجهة|text;" +
            "EntityAddress|عنوان الجهة|text;City|المدينة|text;Phone|الهاتف|phone;Email|البريد الإلكتروني|email;EmployeeNo|الرقم الوظيفي|text;" +
            "ManagerName|اسم المسؤول المباشر|text;DirectorName|اسم المدير|text;" +
            "LogoImage|شعار المؤسسة (صورة مرفوعة)|image;SignatureImage|صورة التوقيع (مرفوعة)|image;StampImage|صورة الختم (مرفوعة)|image;" +
            "IsDefault|الهوية الافتراضية المقترحة|bool;IsActive|نشط|bool;Notes|بيانات إضافية|long;" +
            "CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|آخر تعديل|datetime",
            "ملفات هوية قابلة للتعدد (شخصية/مؤسسة/إدارة): بيانات المُرسِل التي تظهر في رأس الوثيقة وتذييلها، مع صور الشعار والتوقيع والختم التي يرفعها المستخدم بنفسه كمرفقات منصة (لا صور جاهزة ولا توقيع إلكتروني معتمد بذاته). «الهوية الافتراضية» تلميح واجهة لاختيار سريع. عند إصدار أي وثيقة تُختم لقطة من هذه البيانات والصور على النسخة الصادرة، فتعديل ملف الهوية لاحقًا لا يغيّر وثيقة سبق إصدارها. حذف ملف مستخدم في وثائق ممنوع بالعلاقات — عطّله بدلًا من حذفه.");

        Table(x, DocTypes, "أنواع الوثائق", "🗂",
            "Name|اسم النوع|text*!;Code|رمز النوع|text;TitleDefault|العنوان الافتراضي|text;Description|وصف النوع|long;" +
            "IsActive|نشط|bool;NumberingScope|سياسة الترقيم|choice(موحد لكل الوثائق/مستقل لكل نوع);" +
            "NumberPrefix|بادئة الرقم (تُكتب كما تظهر، مثال: م/)|text;NumberPadding|عدد خانات التسلسل|int;" +
            "ResetYearly|إعادة التسلسل كل سنة|bool;Notes|ملاحظات|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|آخر تعديل|datetime",
            "أنواع الوثائق تُعرَّف من الشاشة وقت التشغيل دون أي برمجة (مذكرة، طلبية، تعليمات، قرار، كتاب إحالة... أي اسم) مع سياسة ترقيمه: موحد لكل الوثائق أو مستقل لكل نوع، بادئة حرة (مثال «م/» فتكون الصورة «م/0001/2026»)، عدد خانات، وإعادة تسلسل سنوية. القالب الافتراضي اختياري. تعطيل النوع يمنع وثائق جديدة منه ولا يمس الصادرة سابقًا، وتعديل سياسة الترقيم لا يغيّر أرقامًا سبق إصدارها ولا يعيد استخدامها.");

        Table(x, DocTemplates, "قوالب الوثائق", "📑",
            "Name|اسم القالب|text*!;BodyTemplate|نص القالب|long;PaperSize|حجم الورق|choice(A4/A5/Letter);" +
            "Landscape|اتجاه أفقي|bool;HeaderText|رأس الوثيقة|text;FooterText|تذييل الوثيقة|text;" +
            "ShowLogo|إظهار الشعار افتراضيًا|bool;ShowSignature|إظهار التوقيع افتراضيًا|bool;ShowStamp|إظهار الختم افتراضيًا|bool;" +
            "Version|رقم إصدار القالب|int;IsActive|نشط|bool;Notes|ملاحظات|long;CreatedAt|تاريخ الإنشاء|datetime;UpdatedAt|آخر تعديل|datetime",
            "قوالب نصية قابلة للتعديل من الشاشة: نص فيه عناصر نائبة تُستبدل تلقائيًا عند الحفظ على مسودة فارغة النص اختير لها القالب — {الموضوع} {المخاطب} {المسؤول} {المرجع} {التاريخ} {المرسل} {المسمى} {الجهة} {الإدارة} {القسم} — مع إعدادات ورق افتراضية وإظهار/إخفاء الشعار والتوقيع والختم الافتراضية وإصدار مرقّم يدويًا. عند إصدار وثيقة يُختم اسم القالب وإصداره ولقطة النص نفسه، فتعديل القالب لاحقًا لا يغيّر نسخة صادرة.");

        Table(x, Documents, "الوثائق", "📄",
            "Status|حالة الوثيقة|choice(مسودة/صادرة/ملغاة);DocDate|تاريخ الوثيقة|date;Subject|الموضوع|text;" +
            "Addressee|الجهة الموجه إليها|text;AddresseePerson|اسم المسؤول المخاطب|text;ReferenceNo|المرجع|text;" +
            "Body|نص الوثيقة|long;IntroText|المقدمة|long;FindingsText|النتائج|long;RecommendationsText|التوصيات|long;" +
            "EffectiveDate|تاريخ بدء التنفيذ|date;ResponsibleParty|الجهة المسؤولة|text;RequestReason|الأسباب / مبررات الطلب|long;" +
            "ShowLogo|إظهار الشعار|bool;ShowSignature|إظهار التوقيع|bool;ShowStamp|إظهار الختم|bool;" +
            "Number|رقم الوثيقة|text;IssuedAt|تاريخ ووقت الإصدار|datetime;IssuedBy|أصدرها|text;IssueYear|سنة الإصدار|int;SequenceValue|قيمة التسلسل|int;" +
            "BodySnapshot|نص النسخة الصادرة (لقطة)|long;DetailsSnapshot|تفاصيل النسخة الصادرة (لقطة)|long;" +
            "AttachmentsSnapshot|المرفقات المعروضة (لقطة)|long;CustomFieldsSnapshot|الحقول المخصصة المنسوخة (لقطة)|long;" +
            "SenderNameSnapshot|اسم المُرسِل (لقطة)|text;SenderTitleSnapshot|مسمى المُرسِل (لقطة)|text;SenderOrgSnapshot|جهة المُرسِل (لقطة)|text;" +
            "SenderDeptSnapshot|قسم المُرسِل (لقطة)|text;IdentityNameSnapshot|ملف الهوية المستخدم (لقطة)|text;" +
            "LogoImageSnapshot|الشعار عند الإصدار (لقطة)|image;SignatureImageSnapshot|التوقيع عند الإصدار (لقطة)|image;StampImageSnapshot|الختم عند الإصدار (لقطة)|image;" +
            "ShowLogoSnapshot|أُظهر الشعار عند الإصدار|bool;ShowSignatureSnapshot|أُظهر التوقيع عند الإصدار|bool;ShowStampSnapshot|أُظهر الختم عند الإصدار|bool;" +
            "TemplateNameSnapshot|قالب الإصدار (لقطة)|text;TemplateVersionSnapshot|إصدار القالب (لقطة)|int;" +
            "CorrectsDocumentId|مرتبطة بالوثيقة رقم (سجل)|int;CancelReason|سبب الإلغاء|text;CancelledBy|ألغاها|text;CancelledAt|وقت الإلغاء|datetime;" +
            "Notes|ملاحظات|long;CreatedAt|أُنشئت|datetime;UpdatedAt|آخر تعديل|datetime",
            "بطاقة وثيقة موحدة لكل الأنواع: مسودة بلا رقم نهائي (تُحفظ ناقصة وتُستكمل لاحقًا)، وعند «إصدار الوثيقة» يُخصَّص رقم فريد من تسلسل النوع/السنة وتُختم لقطات كاملة (نص مدمج الأقسام، أسطر التفاصيل، قائمة المرفقات المعروضة، الحقول المخصصة، بيانات وصور الهوية، إصدار القالب) فلا تتغير النسخة الصادرة بتعديل لاحق على أي تعريف. الطباعة وإعادة الطباعة والتصدير للصادرة تقرأ اللقطات فقط. الإلغاء بسبب إلزامي ويبقي الرقم والحالة «ملغاة» في السجل. التصحيح = نسخ الوثيقة كمسودة مرتبطة بها ثم إصدارها برقم مستقل. حذف المسودات فقط ممكن؛ الصادرة والملغاة محميتان من الحذف.");
        // ملاحظة: لا DerivedStock هنا — الرقم يُمنح بعملية الإصدار الذرية من جدول التسلسلات لا برقم تلقائي.

        Table(x, DocDetails, "تفاصيل الوثيقة", "🧾",
            "LineNo|رقم السطر|int;ItemName|البند / الصنف|text;Description|الوصف / التفاصيل|long;" +
            "Quantity|الكمية|dec;Unit|الوحدة|text;UnitPrice|القيمة التقديرية|money;LineNotes|ملاحظات السطر|text",
            "سطور جدولية تابعة للوثيقة (جدول احتياجات الطلبية، بنود أي وثيقة): بند ووصف وكمية ووحدة وقيمة تقديرية اختيارية. عند الإصدار تُنسخ السطور نصيًا كاملًا في لقطة «تفاصيل النسخة الصادرة» فتظهر في المطبوع والتصدير كما اعتُمدت. الكمية لا تكون سالبة.");

        Table(x, DocAttachments, "مرفقات الوثيقة", "📎",
            "Title|اسم المرفق|text*;Description|الوصف|long;AttachedFile|الملف المرفق|file;" +
            "ShowInPrint|يظهر اسمه في المطبوع|bool;Notes|ملاحظات|long",
            "مرفقات الوثيقة: ملفات يرفعها المستخدم عبر مرفقات المنصة (تُحفظ في مجلد مرفقات النظام ببصمة SHA-256 وصلاحيات، وتشملها النسخ الاحتياطية وتصدير النظام). لكل مرفق اسم ووصف وخيار ظهور اسمه في مطبوع الوثيقة. عند الإصدار تُختم قائمة المرفقات المعروضة. الأنواع المحظورة أمنيًا (تنفيذيات...) مرفوضة من المنصة، والمحتوى لا يُنفَّذ. إدراج محتوى المرفق نفسه داخل المطبوع غير مدعوم — يظهر اسمه ووصفه فقط عند تفعيل «يظهر اسمه».");
        // العلاقات Restrict من Documents.

        Table(x, FieldDefs, "تعريفات الحقول المخصصة", "🏷",
            "FieldName|عنوان الحقل الظاهر|text*;FieldCode|الاسم التقني|text;FieldKind|نوع الحقل|choice(نص قصير/نص طويل/رقم/تاريخ/مبلغ مالي/اختيار من قائمة/نعم أو لا);" +
            "IsRequired|إلزامي عند الإصدار|bool;DefaultValue|القيمة الافتراضية المقترحة|text;SortOrder|ترتيب الظهور|int;" +
            "ShowInPrint|يظهر في المطبوع|bool;IsActive|نشط|bool",
            "تعريف حقول مخصصة لكل نوع وثيقة (تُعرَّف من الشاشة وقت التشغيل): عنوان ظاهر واسم تقني فريد لكل نوع ونوع وقيمة افتراضية مقترحة وخيار إلزامية عند الإصدار (يتحقق منه محرك الإصدار فعليًا) وخيار ظهور في المطبوع. قيم الحقول تُدخَل في تبويب «الحقول المخصصة» ببطاقة الوثيقة وتُنسخ عند الإصدار في لقطة مستقرة. حدود المنصة: النماذج ثابتة البنية فلا تظهر حقول مخصصة جديدة تلقائيًا داخل نموذج الوثيقة — تُدخَل قيمها بصفوف التبويب المخصص، والتحقق عند الإصدار لا عند حفظ المسودة. تعديل تعريف لا يفقد قيمًا سابقة: التعطيل يستبعد الحقل من اشتراطات الإصدار الجديدة فقط.");

        Table(x, FieldValues, "قيم الحقول المخصصة", "✏",
            "ValueText|القيمة|long",
            "قيمة حقل مخصص في وثيقة بعينها (صف لكل (وثيقة، تعريف)): تُحفظ القيمة نصيًا لكل الأنواع، ويتحقق محرك الإصدار من وجود القيم الإلزامية لنوع الوثيقة، ثم تُنسخ الظاهرة منها في المطبوع عند الإصدار. لا تُشتق أي قيمة من الاسم الظاهر — الربط بالمعرفات الداخلية للتعريف والوثيقة.");

        Table(x, Sequences, "تسلسلات أرقام الوثائق", "🔢",
            "ScopeKey|نطاق التسلسل|text;SeqYear|السنة|int;LastValue|آخر قيمة مستخدمة|int;Notes|ملاحظات|long",
            "عدادات الترقيم: مفتاح النطاق إما ALL (موحد) أو TYPE-{id} (مستقل لكل نوع) مضافًا إليه سنة الإصدار عند تفعيل إعادة التسلسل سنويًا (وإلا سنة 0 بلا إعادة). تُدار حصريًا بعملية الإصدار داخل معاملتها فلا تكرار ولا إعادة استخدام لرقم صادر أو ملغى؛ قد تظهر فجوات عند إصدارات فاشلة تُرفض قبل الترقيم (التحقق يسبق التخصيص) فلا يُعد بها توثيقًا. الظهور للقراءة هنا لشفافية النطاق لا للتحرير اليدوي.");

        Table(x, Settings, "إعدادات المكتب", "⚙",
            "SystemName|اسم النظام|text;DefaultPaperSize|حجم الورق الافتراضي|choice(A4/A5/Letter);" +
            "ReportFooterText|تذييل التقارير الافتراضي|text;Notes|ملاحظات|long",
            "إعدادات خفيفة للمكتب: اسم النظام وحجم الورق الافتراضي المقترح وتذييل تقارير عام. سياسات الترقيم لكل نوع في بطاقة النوع نفسه. النسخ الاحتياطي والاستعادة من شاشة الإعدادات بآليتي المنصة (تشملان قاعدة البيانات ومجلد المرفقات).");
    }

    private static FieldDef Rel(Ctx x, string parent, string child, string fk, string display, bool required = false, ReferentialAction del = ReferentialAction.Restrict)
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
        Rel(x, DocTypes, Documents, "TypeId", "نوع الوثيقة", required: true);
        Rel(x, DocTemplates, Documents, "TemplateId", "قالب الوثيقة");
        Rel(x, Identities, Documents, "IdentityId", "ملف الهوية", required: true);
        Rel(x, Documents, DocDetails, "DocumentId", "الوثيقة", required: true);
        Rel(x, Documents, DocAttachments, "DocumentId", "الوثيقة", required: true);
        Rel(x, Documents, FieldValues, "DocumentId", "الوثيقة", required: true);
        Rel(x, FieldDefs, FieldValues, "FieldDefinitionId", "الحقل المعرف", required: true);
        Rel(x, DocTypes, FieldDefs, "DocumentTypeId", "نوع الوثيقة", required: true);
        Rel(x, DocTypes, DocTemplates, "DocumentTypeId", "نوع الوثيقة (اختياري)");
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
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Decimal)) f.Settings.Decimals = 3;
        foreach (var t in x.T.Values)
            foreach (var f in t.Fields.Where(f => f.Type == FieldType.Boolean && f.Name is "IsActive" or "ShowInPrint")) f.DefaultValue = "true";

        void Def(string table, string field, string value) => x.F(table, field).DefaultValue = value;
        Def(Documents, "Status", StDraft);
        Def(Documents, "DocDate", "=TODAY()");
        Def(Documents, "CreatedAt", "=NOW()");
        Def(Documents, "UpdatedAt", "=NOW()");
        Def(DocTypes, "NumberingScope", ScopeUnified);
        Def(DocTypes, "NumberPadding", "4");
        Def(DocTemplates, "PaperSize", "A4");
        Def(DocTemplates, "Version", "1");
        Def(Settings, "DefaultPaperSize", "A4");
        foreach (var tn in new[] { Identities, DocTypes, DocTemplates })
        {
            Def(tn, "CreatedAt", "=NOW()");
            Def(tn, "UpdatedAt", "=NOW()");
        }
        x.F(DocDetails, "Quantity").Settings.Min = 0;
        x.F(DocTypes, "NumberPadding").Settings.Min = 1;

        // حدود المرفقات والصور على مستوى الحقل (تُفرضها خدمة المرفقات بالمنصة عند الرفع)
        string[] imgExt = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];
        foreach (var (tn, fn) in new[]
        {
            (Identities, "LogoImage"), (Identities, "SignatureImage"), (Identities, "StampImage"),
            (Documents, "LogoImageSnapshot"), (Documents, "SignatureImageSnapshot"), (Documents, "StampImageSnapshot")
        })
        {
            var f = x.F(tn, fn);
            f.Settings.AllowedExtensions = [.. imgExt];
            f.Settings.MaxFileSizeMb = 10;
        }
        var att = x.F(DocAttachments, "AttachedFile");
        att.Settings.AllowedExtensions = [".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".doc", ".docx", ".xls", ".xlsx", ".txt", ".zip"];
        att.Settings.MaxFileSizeMb = 25;

        // للقراءة على مستوى الجدول: الطوابع الزمنية فقط (تُختم بالقواعد) — بقية حقول النظام (الرقم/الحالة/اللقطات)
        // تُكتب بعمليات المنصة فلا تُقفل جدوليًا، وتُقفل على مستوى النموذج.
        foreach (var tn in new[] { Identities, DocTypes, DocTemplates, Documents })
            ReadOnly(x[tn], "CreatedAt", "UpdatedAt");

        Order(x[Identities], "DisplayName", "FullName", "JobTitle", "GradeTitle", "Department", "Administration", "Organization", "EntityName",
            "EntityAddress", "City", "Phone", "Email", "EmployeeNo", "ManagerName", "DirectorName",
            "LogoImage", "SignatureImage", "StampImage", "IsDefault", "IsActive", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[DocTypes], "Name", "Code", "TitleDefault", "Description", "IsActive", "NumberingScope", "NumberPrefix", "NumberPadding",
            "ResetYearly", "DefaultTemplateId", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[DocTemplates], "Name", "DocumentTypeId", "PaperSize", "Landscape", "HeaderText", "FooterText",
            "ShowLogo", "ShowSignature", "ShowStamp", "Version", "IsActive", "BodyTemplate", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[Documents], "TypeId", "TemplateId", "IdentityId", "Status", "DocDate", "Subject", "Addressee", "AddresseePerson", "ReferenceNo",
            "EffectiveDate", "ResponsibleParty", "RequestReason", "ShowLogo", "ShowSignature", "ShowStamp",
            "Body", "IntroText", "FindingsText", "RecommendationsText",
            "Number", "IssuedAt", "IssuedBy", "IssueYear", "SequenceValue",
            "BodySnapshot", "DetailsSnapshot", "AttachmentsSnapshot", "CustomFieldsSnapshot",
            "SenderNameSnapshot", "SenderTitleSnapshot", "SenderOrgSnapshot", "SenderDeptSnapshot", "IdentityNameSnapshot",
            "LogoImageSnapshot", "SignatureImageSnapshot", "StampImageSnapshot",
            "TemplateNameSnapshot", "TemplateVersionSnapshot", "CorrectsDocumentId",
            "CancelReason", "CancelledBy", "CancelledAt", "Notes", "CreatedAt", "UpdatedAt");
        Order(x[DocDetails], "DocumentId", "LineNo", "ItemName", "Description", "Quantity", "Unit", "UnitPrice", "LineNotes");
        Order(x[DocAttachments], "DocumentId", "Title", "Description", "AttachedFile", "ShowInPrint", "Notes");
        Order(x[FieldDefs], "DocumentTypeId", "FieldName", "FieldCode", "FieldKind", "IsRequired", "DefaultValue", "SortOrder", "ShowInPrint", "IsActive");
        Order(x[FieldValues], "DocumentId", "FieldDefinitionId", "ValueText");
        Order(x[Sequences], "ScopeKey", "SeqYear", "LastValue", "Notes");
        Order(x[Settings], "SystemName", "DefaultPaperSize", "ReportFooterText", "Notes");

        x[Identities].DisplayFieldId = x.F(Identities, "DisplayName").Id;
        x[DocTypes].DisplayFieldId = x.F(DocTypes, "Name").Id;
        x[DocTemplates].DisplayFieldId = x.F(DocTemplates, "Name").Id;
        x[Documents].DisplayFieldId = x.F(Documents, "Subject").Id;
        x[DocDetails].DisplayFieldId = x.F(DocDetails, "ItemName").Id;
        x[DocAttachments].DisplayFieldId = x.F(DocAttachments, "Title").Id;
        x[FieldDefs].DisplayFieldId = x.F(FieldDefs, "FieldName").Id;
        x[FieldValues].DisplayFieldId = x.F(FieldValues, "ValueText").Id;
        x[Sequences].DisplayFieldId = x.F(Sequences, "ScopeKey").Id;
        x[Settings].DisplayFieldId = x.F(Settings, "SystemName").Id;

        IndexDef Ix(string table, bool unique, params string[] fields) => new() { Name = string.Join("_", fields), Unique = unique, FieldIds = fields.Select(f => x.F(table, f).Id).ToList() };
        x[Documents].Indexes.Add(Ix(Documents, true, "Number"));           // رقم الوثيقة فريد (المسودات NULL فلا تتصادم)
        x[Documents].Indexes.Add(Ix(Documents, false, "Status", "IssuedAt"));
        x[Documents].Indexes.Add(Ix(Documents, false, "TypeId", "DocDate"));
        x[Sequences].Indexes.Add(Ix(Sequences, true, "ScopeKey", "SeqYear"));
        x[FieldDefs].Indexes.Add(Ix(FieldDefs, true, "DocumentTypeId", "FieldCode"));
        x[FieldValues].Indexes.Add(Ix(FieldValues, true, "DocumentId", "FieldDefinitionId"));
        x[DocDetails].Indexes.Add(Ix(DocDetails, false, "DocumentId", "LineNo"));
        x.F(Documents, "Number").Indexed = true;
    }

    // ================================================================== forms
    private sealed record FormSet(FormDef DocForm, Dictionary<string, FormDef> ByTable);

    private static FormFieldDef FF(Ctx x, string table, string field, string? label = null, bool ro = false, bool hidden = false, string? def = null, int span = 1, bool? required = null) =>
        new() { FieldId = x.F(table, field).Id, Label = label, ReadOnly = ro || x.F(table, field).ReadOnly, Hidden = hidden, DefaultValue = def, ColumnSpan = span, Required = required };

    private static FormSet Forms(Ctx x)
    {
        var byTable = new Dictionary<string, FormDef>();
        foreach (var name in new[] { Identities, DocTypes, DocTemplates, DocDetails, DocAttachments, FieldDefs, FieldValues, Sequences, Settings })
            byTable[name] = DesignOps.GenerateForm(x.D, x[name]);
        byTable[Sequences].AllowDrafts = false;
        var docForm = DocForm(x);
        return new FormSet(docForm, byTable);
    }

    /// <summary>بطاقة وثيقة موحدة: بيانات ونص وأقسام خاصة، مع تبويبات (تفاصيل/مرفقات/حقول مخصصة) ولقطات مقفلة للعرض.</summary>
    private static FormDef DocForm(Ctx x)
    {
        var f = new FormDef { Name = "DocumentForm", Title = "بطاقة وثيقة رسمية", TableId = x[Documents].Id, Width = 980, AllowDrafts = true };
        var s1 = new FormSection { Title = "بيانات الوثيقة والهوية والقالب", Columns = 2 };
        s1.Fields.Add(FF(x, Documents, "TypeId", "نوع الوثيقة", required: true));
        s1.Fields.Add(FF(x, Documents, "TemplateId", "القالب (يطبَّق نصه عند الحفظ على مسودة فارغة النص)"));
        s1.Fields.Add(FF(x, Documents, "IdentityId", "ملف الهوية المُرسِلة", required: true));
        s1.Fields.Add(FF(x, Documents, "DocDate", "تاريخ الوثيقة"));
        s1.Fields.Add(FF(x, Documents, "Subject", "الموضوع", span: 2));
        s1.Fields.Add(FF(x, Documents, "Addressee", "الجهة الموجه إليها"));
        s1.Fields.Add(FF(x, Documents, "AddresseePerson", "اسم المسؤول المخاطب"));
        s1.Fields.Add(FF(x, Documents, "ReferenceNo", "المرجع"));
        s1.Fields.Add(FF(x, Documents, "EffectiveDate", "تاريخ بدء التنفيذ (للتعليمات)"));
        s1.Fields.Add(FF(x, Documents, "ResponsibleParty", "الجهة المسؤولة عن التنفيذ"));
        s1.Fields.Add(FF(x, Documents, "ShowLogo", "إظهار الشعار في المطبوع"));
        s1.Fields.Add(FF(x, Documents, "ShowSignature", "إظهار توقيع المُرسِل في المطبوع"));
        s1.Fields.Add(FF(x, Documents, "ShowStamp", "إظهار الختم في المطبوع"));
        s1.Fields.Add(FF(x, Documents, "Status", "حالة الوثيقة", ro: true));
        s1.Fields.Add(FF(x, Documents, "Number", "رقم الوثيقة", ro: true));
        f.Sections.Add(s1);

        var s2 = new FormSection { Title = "نص الوثيقة", Columns = 1 };
        s2.Fields.Add(FF(x, Documents, "Body", "نص الوثيقة", span: 2));
        s2.Fields.Add(FF(x, Documents, "IntroText", "المقدمة (لأقسام التقارير — تدمج في النسخة الصادرة)", span: 2));
        s2.Fields.Add(FF(x, Documents, "FindingsText", "النتائج", span: 2));
        s2.Fields.Add(FF(x, Documents, "RecommendationsText", "التوصيات", span: 2));
        s2.Fields.Add(FF(x, Documents, "RequestReason", "الأسباب / مبررات الطلب (للطلبيات)", span: 2));
        s2.Fields.Add(FF(x, Documents, "Notes", "ملاحظات داخلية (لا تظهر في المطبوع)", span: 2));
        f.Sections.Add(s2);

        var s3 = new FormSection { Title = "النسخة الصادرة المحفوظة (لقطات وقت الإصدار — للاطلاع فقط)", Columns = 2 };
        s3.Fields.Add(FF(x, Documents, "IssuedAt", "أُصدرت في", ro: true));
        s3.Fields.Add(FF(x, Documents, "IssuedBy", "أصدرها", ro: true));
        s3.Fields.Add(FF(x, Documents, "TemplateNameSnapshot", "القالب المستخدم", ro: true));
        s3.Fields.Add(FF(x, Documents, "TemplateVersionSnapshot", "إصدار القالب", ro: true));
        s3.Fields.Add(FF(x, Documents, "IdentityNameSnapshot", "ملف الهوية (لقطة)", ro: true));
        s3.Fields.Add(FF(x, Documents, "SenderNameSnapshot", "المُرسِل (لقطة)", ro: true));
        s3.Fields.Add(FF(x, Documents, "SenderTitleSnapshot", "مسمى المُرسِل (لقطة)", ro: true));
        s3.Fields.Add(FF(x, Documents, "BodySnapshot", "النص الصادر المحفوظ", ro: true, span: 2));
        f.Sections.Add(s3);

        var s4 = new FormSection { Title = "الإلغاء والتصحيح", Columns = 2 };
        s4.Fields.Add(FF(x, Documents, "CancelReason", "سبب الإلغاء (يُكتب هنا قبل الضغط على «إلغاء الوثيقة» في شاشة الوثائق)", span: 2));
        s4.Fields.Add(FF(x, Documents, "CancelledBy", "ألغاها", ro: true));
        s4.Fields.Add(FF(x, Documents, "CancelledAt", "وقت الإلغاء", ro: true));
        s4.Fields.Add(FF(x, Documents, "CorrectsDocumentId", "نسخة عن الوثيقة (معرف داخلي)", ro: true));
        f.Sections.Add(s4);

        f.ChildRelationIds = [x.Rel[$"{DocDetails}.DocumentId"].Id, x.Rel[$"{DocAttachments}.DocumentId"].Id, x.Rel[$"{FieldValues}.DocumentId"].Id];
        x.D.Forms.Add(f);
        return f;
    }

    // ================================================================== operations
    private sealed class Ob
    {
        public readonly List<OperationNode> Nodes = [];
        public OperationNode N(K kind, string name, string expr = "", string target = "", string reference = "", Dictionary<string, string>? bindings = null)
        {
            var n = new OperationNode { Kind = kind, Name = name, Expression = expr, Target = target, Reference = reference, Bindings = bindings ?? [] };
            Nodes.Add(n); return n;
        }
        public OperationNode Start() => N(K.Start, "البداية");
        public OperationNode Ret(string expr) => N(K.Return, "إرجاع النتيجة", expr, "Result");
        public static void L(OperationNode from, OperationNode to) => from.Next = to.Id;
        public static void A(OperationNode from, OperationNode to) => from.Alternate = to.Id;
    }

    private static OperationVariable IV(string name, T type) => new() { Name = name, Type = type, Scope = S.Input };
    private static OperationVariable IVN(string name, T type) => new() { Name = name, Type = type, Scope = S.Input, Nullable = true };
    private static OperationVariable LV(string name, T type) => new() { Name = name, Type = type, Scope = S.Local };

    private static ComplexOperation NewOp(Ctx x, string key, string name, string english, string description, List<OperationVariable> variables, List<OperationNode> nodes, string roles = "", string? idem = null)
    {
        var op = new ComplexOperation
        {
            Name = name, EnglishName = english, Description = description, Category = "المخاطبات الرسمية",
            Status = OperationStatus.Published, MaxRows = 10000, MaxSteps = 100000, TimeoutMs = 60000,
            Variables = variables, Nodes = nodes, IdempotencyKey = idem ?? "", AllowedRoles = roles
        };
        x.D.ComplexOperations.Add(op);
        x.Ops[key] = op;
        return op;
    }

    private static void StockOperations(Ctx x)
    {
        IssueOp(x);
        CancelOp(x);
        CopyOp(x);
        ExportWordOp(x);
    }

    // ---------- إصدار وثيقة: ترقيم ذري + لقطات كاملة ----------
    private static void IssueOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocumentId", T.Integer),
            LV("Doc", T.Dictionary), LV("Typ", T.Dictionary), LV("Idn", T.Dictionary), LV("Tpl", T.Dictionary), LV("DefLookup", T.Dictionary),
            LV("SeqRow", T.Dictionary), LV("DefRow", T.Dictionary), LV("ValRow", T.Dictionary), LV("DetRow", T.Dictionary), LV("AttRow", T.Dictionary),
            LV("AllDefs", T.List), LV("AllVals", T.List), LV("AllSeqs", T.List), LV("AllDets", T.List), LV("AllAtts", T.List),
            LV("DefsOfType", T.List), LV("ValsOfDoc", T.List), LV("SeqMatches", T.List), LV("DetsOfDoc", T.List), LV("AttsOfDoc", T.List),
            LV("SeqFound", T.Integer), LV("SeqId", T.Integer), LV("NewVal", T.Integer), LV("MissReq", T.Integer), LV("FoundVal", T.Integer),
            LV("DocYear", T.Integer), LV("SeqYearKey", T.Integer), LV("DetCount", T.Integer), LV("AttCount", T.Integer), LV("CustCount", T.Integer),
            LV("TplVer", T.Integer),
            LV("ScopeKey", T.String), LV("PadFmt", T.String), LV("NumStr", T.String), LV("TplName", T.String),
            LV("BodySnap", T.String), LV("DetSnap", T.String), LV("AttSnap", T.String), LV("CustSnap", T.String)
        };

        var start = b.Start();
        var readDoc = b.N(K.Read, "قراءة الوثيقة", "[DocumentId]", "Doc", x[Documents].Id);
        var vStatus = b.N(K.Validate, "الوثيقة مسودة؟", "[Doc.Status] = \"مسودة\"");
        var vReq = b.N(K.Validate, "الموضوع والنص موجودان؟", "AND(LEN(TRIM(COALESCE([Doc.Subject],\"\")))>0,LEN(TRIM(COALESCE([Doc.Body],\"\")))>0)");
        var readTyp = b.N(K.Read, "قراءة نوع الوثيقة", "[Doc.TypeId]", "Typ", x[DocTypes].Id);
        var readIdn = b.N(K.Read, "قراءة ملف الهوية", "[Doc.IdentityId]", "Idn", x[Identities].Id);
        Ob.L(start, readDoc); Ob.L(readDoc, vStatus); Ob.L(vStatus, vReq); Ob.L(vReq, readTyp); Ob.L(readTyp, readIdn);

        // الحقول المخصصة الإلزامية لنوع الوثيقة يجب أن يكون لها قيم
        var readDefs = b.N(K.Read, "قراءة كل تعريفات الحقول", "", "AllDefs", x[FieldDefs].Id);
        var filtDefs = b.N(K.Filter, "تعريفات هذا النوع", "[Item.DocumentTypeId] = [Doc.TypeId]", "DefsOfType", "AllDefs");
        var readVals = b.N(K.Read, "قراءة كل قيم الحقول", "", "AllVals", x[FieldValues].Id);
        var filtVals = b.N(K.Filter, "قيم هذه الوثيقة", "[Item.DocumentId] = [DocumentId]", "ValsOfDoc", "AllVals");
        var setMiss = b.N(K.Set, "تصفير علامة النقص", "0", "MissReq");
        Ob.L(readIdn, readDefs); Ob.L(readDefs, filtDefs); Ob.L(filtDefs, readVals); Ob.L(readVals, filtVals); Ob.L(filtVals, setMiss);

        var loopDefs = b.N(K.ForEach, "فحص إلزامية كل تعريف", "[DefsOfType]", "DefRow");
        Ob.L(setMiss, loopDefs);
        var ifReq = b.N(K.If, "تعريف إلزامي؟", "[DefRow.IsRequired]");
        var setFound = b.N(K.Set, "تصفير علامة الوجود", "0", "FoundVal");
        var loopVals = b.N(K.ForEach, "البحث عن قيمة للتعريف", "[ValsOfDoc]", "ValRow");
        var ifMatch = b.N(K.If, "قيمة لهذا التعريف؟", "[ValRow.FieldDefinitionId] = [DefRow.id]");
        var setFound1 = b.N(K.Set, "تعليم الوجود", "1", "FoundVal");
        var ifMiss = b.N(K.If, "تعريف إلزامي بلا قيمة؟", "[FoundVal] = 0");
        var setMiss1 = b.N(K.Set, "تعليم النقص", "1", "MissReq");
        Ob.L(loopDefs, ifReq); Ob.A(ifReq, loopDefs); Ob.L(ifReq, setFound); Ob.L(setFound, loopVals);
        Ob.L(loopVals, ifMatch); Ob.L(ifMatch, setFound1); Ob.L(setFound1, loopVals); Ob.A(ifMatch, loopVals);
        Ob.A(loopVals, ifMiss); Ob.L(ifMiss, setMiss1); Ob.L(setMiss1, loopDefs); Ob.A(ifMiss, loopDefs);
        var vMiss = b.N(K.Validate, "كل الحقول الإلزامية مكتملة؟", "[MissReq] = 0");
        Ob.A(loopDefs, vMiss);

        // الترقيم: نطاق (موحد/نوع) × سنة (عند الإعادة السنوية) داخل نفس المعاملة
        var setYear = b.N(K.Set, "سنة الإصدار", "YEAR(TODAY())", "DocYear");
        var setScope = b.N(K.Set, "مفتاح النطاق", "IF([Typ.NumberingScope] = \"مستقل لكل نوع\",CONCAT(\"TYPE-\",TEXT([Doc.TypeId])),\"ALL\")", "ScopeKey");
        var setSeqYear = b.N(K.Set, "مفتاح السنة", "IF([Typ.ResetYearly],[DocYear],0)", "SeqYearKey");
        var readSeqs = b.N(K.Read, "قراءة كل التسلسلات", "", "AllSeqs", x[Sequences].Id);
        var filtSeqs = b.N(K.Filter, "تسلسل هذا النطاق والسنة", "AND([Item.ScopeKey] = [ScopeKey],[Item.SeqYear] = [SeqYearKey])", "SeqMatches", "AllSeqs");
        var setNewVal = b.N(K.Set, "القيمة الافتراضية الأولى", "1", "NewVal");
        var setSeqFound = b.N(K.Set, "تصفير علامة وجود التسلسل", "0", "SeqFound");
        Ob.L(vMiss, setYear); Ob.L(setYear, setScope); Ob.L(setScope, setSeqYear); Ob.L(setSeqYear, readSeqs);
        Ob.L(readSeqs, filtSeqs); Ob.L(filtSeqs, setNewVal); Ob.L(setNewVal, setSeqFound);

        var loopSeq = b.N(K.ForEach, "قراءة التسلسل القائم", "[SeqMatches]", "SeqRow");
        var setSeqHit = b.N(K.Set, "القيمة التالية", "[SeqRow.LastValue] + 1", "NewVal");
        var setSeqId = b.N(K.Set, "معرف صف التسلسل", "[SeqRow.id]", "SeqId");
        var setSeqFound1 = b.N(K.Set, "تعليم وجود التسلسل", "1", "SeqFound");
        Ob.L(setSeqFound, loopSeq); Ob.L(loopSeq, setSeqHit); Ob.L(setSeqHit, setSeqId); Ob.L(setSeqId, setSeqFound1); Ob.L(setSeqFound1, loopSeq);

        var ifSeq = b.N(K.If, "تسلسل قائم؟", "[SeqFound] = 1");
        var updSeq = b.N(K.Update, "تحديث العداد", "[SeqId]", "", x[Sequences].Id, new Dictionary<string, string> { ["LastValue"] = "[NewVal]" });
        var crtSeq = b.N(K.Create, "فتح تسلسل جديد", "", "", x[Sequences].Id, new Dictionary<string, string>
        {
            ["ScopeKey"] = "[ScopeKey]", ["SeqYear"] = "[SeqYearKey]", ["LastValue"] = "[NewVal]"
        });
        Ob.A(loopSeq, ifSeq); Ob.L(ifSeq, updSeq); Ob.A(ifSeq, crtSeq);
        var setPad = b.N(K.Set, "تنسيق الترقيم بالأصفار", "SWITCH([Typ.NumberPadding],3,\"000\",4,\"0000\",5,\"00000\",6,\"000000\",8,\"00000000\",\"0000\")", "PadFmt");
        var setNum = b.N(K.Set, "تركيب رقم الوثيقة", "CONCAT(COALESCE([Typ.NumberPrefix],\"\"),FORMAT([NewVal],[PadFmt]),\"/\",TEXT([DocYear]))", "NumStr");
        Ob.L(updSeq, setPad); Ob.L(crtSeq, setPad); Ob.L(setPad, setNum);

        // لقطة النص المدمج الأقسام
        var setBody = b.N(K.Set, "تجميع نص النسخة الصادرة",
            "CONCAT([Doc.Body],IF(ISEMPTY([Doc.IntroText]),\"\",CONCAT(\"\\n\\nالمقدمة:\\n\",[Doc.IntroText])),IF(ISEMPTY([Doc.FindingsText]),\"\",CONCAT(\"\\n\\nالنتائج:\\n\",[Doc.FindingsText])),IF(ISEMPTY([Doc.RecommendationsText]),\"\",CONCAT(\"\\n\\nالتوصيات:\\n\",[Doc.RecommendationsText])))", "BodySnap");
        Ob.L(setNum, setBody);

        // لقطة أسطر التفاصيل
        var readDets = b.N(K.Read, "قراءة كل التفاصيل", "", "AllDets", x[DocDetails].Id);
        var filtDets = b.N(K.Filter, "تفاصيل هذه الوثيقة", "[Item.DocumentId] = [DocumentId]", "DetsOfDoc", "AllDets");
        var setDet0 = b.N(K.Set, "تصفير لقطة التفاصيل", "\"\"", "DetSnap");
        var setDetC0 = b.N(K.Set, "تصفير عداد التفاصيل", "0", "DetCount");
        var loopDets = b.N(K.ForEach, "نسخ أسطر التفاصيل", "[DetsOfDoc]", "DetRow");
        var setDetLine = b.N(K.Set, "إضافة سطر", "CONCAT([DetSnap],[DetRow.ItemName],IF(ISEMPTY([DetRow.Description]),\"\",CONCAT(\" — \",[DetRow.Description])),\" | \",TEXT([DetRow.Quantity]),\" \",COALESCE([DetRow.Unit],\"\"),IF(ISEMPTY([DetRow.LineNotes]),\"\",CONCAT(\" — \",[DetRow.LineNotes])),\"\\n\")", "DetSnap");
        var setDetC1 = b.N(K.Set, "عدّ سطر", "[DetCount] + 1", "DetCount");
        var ifDet = b.N(K.If, "توجد تفاصيل؟", "[DetCount] > 0");
        var setDetHead = b.N(K.Set, "عنوان التفاصيل", "CONCAT(\"تفاصيل الوثيقة:\\n\",[DetSnap])", "DetSnap");
        Ob.L(setBody, readDets); Ob.L(readDets, filtDets); Ob.L(filtDets, setDet0); Ob.L(setDet0, setDetC0); Ob.L(setDetC0, loopDets);
        Ob.L(loopDets, setDetLine); Ob.L(setDetLine, setDetC1); Ob.L(setDetC1, loopDets);
        Ob.A(loopDets, ifDet); Ob.L(ifDet, setDetHead);

        // لقطة قائمة المرفقات المعروضة
        var readAtts = b.N(K.Read, "قراءة كل المرفقات", "", "AllAtts", x[DocAttachments].Id);
        var filtAtts = b.N(K.Filter, "المرفقات الظاهرة في المطبوع", "AND([Item.DocumentId] = [DocumentId],[Item.ShowInPrint])", "AttsOfDoc", "AllAtts");
        var setAtt0 = b.N(K.Set, "تصفير لقطة المرفقات", "\"\"", "AttSnap");
        var setAttC0 = b.N(K.Set, "تصفير عداد المرفقات", "0", "AttCount");
        var loopAtts = b.N(K.ForEach, "نسخ أسماء المرفقات", "[AttsOfDoc]", "AttRow");
        var setAttLine = b.N(K.Set, "إضافة اسم مرفق", "CONCAT([AttSnap],\"• \",[AttRow.Title],\"\\n\")", "AttSnap");
        var setAttC1 = b.N(K.Set, "عدّ مرفق", "[AttCount] + 1", "AttCount");
        var ifAtt = b.N(K.If, "توجد مرفقات معروضة؟", "[AttCount] > 0");
        var setAttHead = b.N(K.Set, "عنوان المرفقات", "CONCAT(\"المرفقات:\\n\",[AttSnap])", "AttSnap");
        Ob.L(setDetHead, readAtts); Ob.A(ifDet, readAtts);
        Ob.L(readAtts, filtAtts); Ob.L(filtAtts, setAtt0); Ob.L(setAtt0, setAttC0); Ob.L(setAttC0, loopAtts);
        Ob.L(loopAtts, setAttLine); Ob.L(setAttLine, setAttC1); Ob.L(setAttC1, loopAtts);
        Ob.A(loopAtts, ifAtt); Ob.L(ifAtt, setAttHead);

        // لقطة الحقول المخصصة الظاهرة
        var setCust0 = b.N(K.Set, "تصفير لقطة الحقول", "\"\"", "CustSnap");
        var setCustC0 = b.N(K.Set, "تصفير عداد الحقول", "0", "CustCount");
        var loopVals2 = b.N(K.ForEach, "نسخ قيم الحقول", "[ValsOfDoc]", "ValRow");
        var readDef = b.N(K.Read, "قراءة تعريف الحقل", "[ValRow.FieldDefinitionId]", "DefLookup", x[FieldDefs].Id);
        var ifShow = b.N(K.If, "حقل ظاهر في المطبوع؟", "[DefLookup.ShowInPrint]");
        var setCustLine = b.N(K.Set, "إضافة قيمة", "CONCAT([CustSnap],[DefLookup.FieldName],\": \",[ValRow.ValueText],\"\\n\")", "CustSnap");
        var setCustC1 = b.N(K.Set, "عدّ حقل", "[CustCount] + 1", "CustCount");
        var ifCust = b.N(K.If, "توجد حقول مخصصة ظاهرة؟", "[CustCount] > 0");
        var setCustHead = b.N(K.Set, "عنوان الحقول", "CONCAT(\"بيانات إضافية:\\n\",[CustSnap])", "CustSnap");
        Ob.L(setAttHead, setCust0); Ob.A(ifAtt, setCust0);
        Ob.L(setCust0, setCustC0); Ob.L(setCustC0, loopVals2); Ob.L(loopVals2, readDef); Ob.L(readDef, ifShow);
        Ob.L(ifShow, setCustLine); Ob.L(setCustLine, setCustC1); Ob.L(setCustC1, loopVals2); Ob.A(ifShow, loopVals2);
        Ob.A(loopVals2, ifCust); Ob.L(ifCust, setCustHead);

        // لقطة القالب (إن وُجد)
        var setTplName = b.N(K.Set, "تصفير اسم القالب", "\"\"", "TplName");
        var setTplVer = b.N(K.Set, "تصفير إصدار القالب", "0", "TplVer");
        var ifTpl = b.N(K.If, "وثيقة مرتبطة بقالب؟", "NOT(ISEMPTY([Doc.TemplateId]))");
        var readTpl = b.N(K.Read, "قراءة القالب", "[Doc.TemplateId]", "Tpl", x[DocTemplates].Id);
        var setTplName2 = b.N(K.Set, "اسم القالب", "[Tpl.Name]", "TplName");
        var setTplVer2 = b.N(K.Set, "إصدار القالب", "[Tpl.Version]", "TplVer");
        Ob.L(setCustHead, setTplName); Ob.A(ifCust, setTplName);
        Ob.L(setTplName, setTplVer); Ob.L(setTplVer, ifTpl);
        Ob.L(ifTpl, readTpl); Ob.L(readTpl, setTplName2); Ob.L(setTplName2, setTplVer2);

        var updDoc = b.N(K.Update, "إصدار الوثيقة وحفظ اللقطات", "[DocumentId]", "", x[Documents].Id, new Dictionary<string, string>
        {
            ["Status"] = "\"صادرة\"",
            ["Number"] = "[NumStr]",
            ["IssuedAt"] = "NOW()",
            ["IssuedBy"] = "USER()",
            ["IssueYear"] = "[DocYear]",
            ["SequenceValue"] = "[NewVal]",
            ["BodySnapshot"] = "[BodySnap]",
            ["DetailsSnapshot"] = "[DetSnap]",
            ["AttachmentsSnapshot"] = "[AttSnap]",
            ["CustomFieldsSnapshot"] = "[CustSnap]",
            ["SenderNameSnapshot"] = "[Idn.FullName]",
            ["SenderTitleSnapshot"] = "[Idn.JobTitle]",
            ["SenderOrgSnapshot"] = "[Idn.Organization]",
            ["SenderDeptSnapshot"] = "[Idn.Department]",
            ["IdentityNameSnapshot"] = "[Idn.DisplayName]",
            ["LogoImageSnapshot"] = "[Idn.LogoImage]",
            ["SignatureImageSnapshot"] = "[Idn.SignatureImage]",
            ["StampImageSnapshot"] = "[Idn.StampImage]",
            ["ShowLogoSnapshot"] = "[Doc.ShowLogo]",
            ["ShowSignatureSnapshot"] = "[Doc.ShowSignature]",
            ["ShowStampSnapshot"] = "[Doc.ShowStamp]",
            ["TemplateNameSnapshot"] = "[TplName]",
            ["TemplateVersionSnapshot"] = "[TplVer]"
        });
        var ret = b.Ret("[NumStr]");
        Ob.L(setTplVer2, updDoc); Ob.A(ifTpl, updDoc); Ob.L(updDoc, ret);

        NewOp(x, "Issue", "إصدار وثيقة", "IssueDocument",
            "إصدار مسودة نهائيًا في معاملة واحدة: يتحقق من الحالة والموضوع والنص والحقول المخصصة الإلزامية للنوع، ثم يخصّص رقمًا فريدًا من تسلسل النطاق (موحد ALL أو TYPE-{id}) والسنة، ويختم لقطات كاملة على النسخة الصادرة (نص مدمج الأقسام، أسطر التفاصيل، المرفقات المعروضة، الحقول المخصصة الظاهرة، بيانات وصور الهوية، اسم القالب وإصداره). المدخل DocumentId. الإصدار المكرر مرفوض (الحالة لم تعد مسودة) وبمفتاح عدم تكرار على المعرف.",
            vars, b.Nodes, roles: "مسؤول النظام|مدير النظام|محرر الوثائق|مسؤول الإصدار", idem: "[DocumentId]");
    }

    // ---------- إلغاء وثيقة صادرة بسبب ----------
    private static void CancelOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocumentId", T.Integer), IVN("CancelReason", T.String),
            LV("Doc", T.Dictionary)
        };
        var start = b.Start();
        var readDoc = b.N(K.Read, "قراءة الوثيقة", "[DocumentId]", "Doc", x[Documents].Id);
        var vStatus = b.N(K.Validate, "الوثيقة صادرة؟", "[Doc.Status] = \"صادرة\"");
        var vReason = b.N(K.Validate, "سبب الإلغاء مطلوب", "LEN(TRIM(COALESCE([CancelReason],COALESCE([Doc.CancelReason],\"\")))) > 0");
        var upd = b.N(K.Update, "إلغاء الوثيقة مع حفظ الرقم والتاريخ", "[DocumentId]", "", x[Documents].Id, new Dictionary<string, string>
        {
            ["Status"] = "\"ملغاة\"",
            ["CancelReason"] = "COALESCE([CancelReason],[Doc.CancelReason])",
            ["CancelledBy"] = "USER()",
            ["CancelledAt"] = "NOW()"
        });
        var ret = b.Ret("CONCAT(\"أُلغيت الوثيقة رقم \",COALESCE([Doc.Number],\"\"),\" وسُجِّل سبب الإلغاء\")");
        Ob.L(start, readDoc); Ob.L(readDoc, vStatus); Ob.L(vStatus, vReason); Ob.L(vReason, upd); Ob.L(upd, ret);

        NewOp(x, "Cancel", "إلغاء وثيقة", "CancelDocument",
            "إلغاء وثيقة صادرة بسبب إلزامي (من مدخل العملية أو حقل سبب الإلغاء في البطاقة) مع ختم المنفِّذ والوقت: تبقى الوثيقة ورقمها في السجل بحالة «ملغاة» ولا يُعاد استخدام رقمها أبدًا ولا تُحذف. المدخلان DocumentId وCancelReason (اختياري إن كُتب في البطاقة).",
            vars, b.Nodes, roles: "مسؤول النظام|مدير النظام|مسؤول الإصدار", idem: "[DocumentId]");
    }

    // ---------- نسخ وثيقة كمسودة جديدة (تصحيح/إعادة استخدام) ----------
    private static void CopyOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocumentId", T.Integer),
            LV("Src", T.Dictionary), LV("NewId", T.Integer),
            LV("DetRow", T.Dictionary), LV("AttRow", T.Dictionary), LV("ValRow", T.Dictionary),
            LV("AllDets", T.List), LV("AllAtts", T.List), LV("AllVals", T.List),
            LV("DetsOf", T.List), LV("AttsOf", T.List), LV("ValsOf", T.List)
        };
        var start = b.Start();
        var readSrc = b.N(K.Read, "قراءة الوثيقة الأصلية", "[DocumentId]", "Src", x[Documents].Id);
        var readDets = b.N(K.Read, "قراءة كل التفاصيل", "", "AllDets", x[DocDetails].Id);
        var filtDets = b.N(K.Filter, "تفاصيل الأصل", "[Item.DocumentId] = [DocumentId]", "DetsOf", "AllDets");
        var readAtts = b.N(K.Read, "قراءة كل المرفقات", "", "AllAtts", x[DocAttachments].Id);
        var filtAtts = b.N(K.Filter, "مرفقات الأصل", "[Item.DocumentId] = [DocumentId]", "AttsOf", "AllAtts");
        var readVals = b.N(K.Read, "قراءة كل القيم", "", "AllVals", x[FieldValues].Id);
        var filtVals = b.N(K.Filter, "قيم الأصل", "[Item.DocumentId] = [DocumentId]", "ValsOf", "AllVals");
        Ob.L(start, readSrc); Ob.L(readSrc, readDets); Ob.L(readDets, filtDets); Ob.L(filtDets, readAtts);
        Ob.L(readAtts, filtAtts); Ob.L(filtAtts, readVals); Ob.L(readVals, filtVals);

        var crtDoc = b.N(K.Create, "إنشاء المسودة الجديدة المرتبطة", "", "NewId", x[Documents].Id, new Dictionary<string, string>
        {
            ["TypeId"] = "[Src.TypeId]", ["TemplateId"] = "[Src.TemplateId]", ["IdentityId"] = "[Src.IdentityId]",
            ["Status"] = "\"مسودة\"", ["DocDate"] = "TODAY()",
            ["Subject"] = "[Src.Subject]", ["Addressee"] = "[Src.Addressee]", ["AddresseePerson"] = "[Src.AddresseePerson]",
            ["ReferenceNo"] = "[Src.ReferenceNo]", ["Body"] = "[Src.Body]",
            ["IntroText"] = "[Src.IntroText]", ["FindingsText"] = "[Src.FindingsText]", ["RecommendationsText"] = "[Src.RecommendationsText]",
            ["EffectiveDate"] = "[Src.EffectiveDate]", ["ResponsibleParty"] = "[Src.ResponsibleParty]", ["RequestReason"] = "[Src.RequestReason]",
            ["ShowLogo"] = "[Src.ShowLogo]", ["ShowSignature"] = "[Src.ShowSignature]", ["ShowStamp"] = "[Src.ShowStamp]",
            ["CorrectsDocumentId"] = "[DocumentId]", ["Notes"] = "[Src.Notes]"
        });
        Ob.L(filtVals, crtDoc);

        var loopDets = b.N(K.ForEach, "نسخ التفاصيل", "[DetsOf]", "DetRow");
        var crtDet = b.N(K.Create, "إنشاء سطر تفصيل", "", "", x[DocDetails].Id, new Dictionary<string, string>
        {
            ["DocumentId"] = "[NewId]", ["LineNo"] = "[DetRow.LineNo]", ["ItemName"] = "[DetRow.ItemName]",
            ["Description"] = "[DetRow.Description]", ["Quantity"] = "[DetRow.Quantity]", ["Unit"] = "[DetRow.Unit]",
            ["UnitPrice"] = "[DetRow.UnitPrice]", ["LineNotes"] = "[DetRow.LineNotes]"
        });
        var loopAtts = b.N(K.ForEach, "نسخ المرفقات", "[AttsOf]", "AttRow");
        var crtAtt = b.N(K.Create, "إنشاء سطر مرفق", "", "", x[DocAttachments].Id, new Dictionary<string, string>
        {
            ["DocumentId"] = "[NewId]", ["Title"] = "[AttRow.Title]", ["Description"] = "[AttRow.Description]",
            ["AttachedFile"] = "[AttRow.AttachedFile]", ["ShowInPrint"] = "[AttRow.ShowInPrint]", ["Notes"] = "[AttRow.Notes]"
        });
        var loopVals = b.N(K.ForEach, "نسخ قيم الحقول", "[ValsOf]", "ValRow");
        var crtVal = b.N(K.Create, "إنشاء قيمة حقل", "", "", x[FieldValues].Id, new Dictionary<string, string>
        {
            ["DocumentId"] = "[NewId]", ["FieldDefinitionId"] = "[ValRow.FieldDefinitionId]", ["ValueText"] = "[ValRow.ValueText]"
        });
        var ret = b.Ret("CONCAT(\"أُنشئت مسودة جديدة (سجل \",TEXT([NewId]),\") مرتبطة بالوثيقة الأصلية — بلا رقم نهائي\")");
        Ob.L(crtDoc, loopDets); Ob.L(loopDets, crtDet); Ob.L(crtDet, loopDets); Ob.A(loopDets, loopAtts);
        Ob.L(loopAtts, crtAtt); Ob.L(crtAtt, loopAtts); Ob.A(loopAtts, loopVals);
        Ob.L(loopVals, crtVal); Ob.L(crtVal, loopVals); Ob.A(loopVals, ret);

        NewOp(x, "Copy", "نسخ وثيقة كمسودة", "CopyDocumentAsDraft",
            "نسخ أي وثيقة (مسودة أو صادرة أو ملغاة) إلى مسودة جديدة مرتبطة بها (CorrectsDocumentId) مع تفاصيلها ومرفقاتها وقيم حقولها المخصصة، بتاريخ اليوم وبلا رقم نهائي وبلا لقطات — للتصحيح أو إعادة الاستخدام. الأصلية لا تتغير. المدخل DocumentId ويُرجَع معرف المسودة الجديدة في النص.",
            vars, b.Nodes, roles: "مسؤول النظام|مدير النظام|محرر الوثائق|مسؤول الإصدار", idem: "CONCAT([DocumentId],\"-\",TEXT(NOW(),\"yyyyMMddHHmmssffffff\"))");
    }

    // ---------- تصدير النسخة المحفوظة إلى Word (.docx) ----------
    private static void ExportWordOp(Ctx x)
    {
        var b = new Ob();
        var vars = new List<OperationVariable>
        {
            IV("DocumentId", T.Integer),
            LV("Doc", T.Dictionary), LV("Idn", T.Dictionary), LV("WordPath", T.String)
        };
        var start = b.Start();
        var readDoc = b.N(K.Read, "قراءة الوثيقة", "[DocumentId]", "Doc", x[Documents].Id);
        var readIdn = b.N(K.Read, "قراءة ملف الهوية", "[Doc.IdentityId]", "Idn", x[Identities].Id);
        const string senderName = "IF(NOT(ISEMPTY([Doc.SenderNameSnapshot])),[Doc.SenderNameSnapshot],COALESCE([Idn.FullName],\"\"))";
        var crtWord = b.N(K.CreateWord, "إنشاء ملف Word من النسخة المحفوظة", "", "WordPath", "", new Dictionary<string, string>
        {
            ["Title"] = "CONCAT(IF(ISEMPTY([Doc.Number]),\"مسودة\",CONCAT(\"وثيقة رقم \",[Doc.Number])),\" — \",COALESCE([Doc.Subject],\"\"))",
            ["Body"] =
                "CONCAT(IF([Doc.Status]=\"مسودة\",\"مسودة — غير صادرة\\n\",\"\")," +
                "\"الموضوع: \",COALESCE([Doc.Subject],\"\"),\"\\n\"," +
                "IF(ISEMPTY([Doc.Addressee]),\"\",CONCAT(\"إلى: \",[Doc.Addressee],\" \",COALESCE([Doc.AddresseePerson],\"\"),\"\\n\")),"+
                "IF(ISEMPTY([Doc.ReferenceNo]),\"\",CONCAT(\"المرجع: \",[Doc.ReferenceNo],\"\\n\")),"+
                "IF(ISEMPTY([Doc.DocDate]),\"\",CONCAT(\"التاريخ: \",TEXT([Doc.DocDate],\"yyyy/MM/dd\"),\"\\n\")),\"\\n\"," +
                "IF(NOT(ISEMPTY([Doc.BodySnapshot])),[Doc.BodySnapshot],CONCAT(COALESCE([Doc.Body],\"\"),IF(ISEMPTY([Doc.IntroText]),\"\",CONCAT(\"\\n\\nالمقدمة:\\n\",[Doc.IntroText])),IF(ISEMPTY([Doc.FindingsText]),\"\",CONCAT(\"\\n\\nالنتائج:\\n\",[Doc.FindingsText])),IF(ISEMPTY([Doc.RecommendationsText]),\"\",CONCAT(\"\\n\\nالتوصيات:\\n\",[Doc.RecommendationsText]))))," +
                "IF(ISEMPTY([Doc.DetailsSnapshot]),\"\",CONCAT(\"\\n\",[Doc.DetailsSnapshot]))," +
                "IF(ISEMPTY([Doc.CustomFieldsSnapshot]),\"\",CONCAT(\"\\n\",[Doc.CustomFieldsSnapshot]))," +
                "IF(ISEMPTY([Doc.AttachmentsSnapshot]),\"\",CONCAT(\"\\n\",[Doc.AttachmentsSnapshot]))," +
                "\"\\nالمُرسِل: \"," + senderName + "," +
                "IF(OR([Doc.ShowSignatureSnapshot],[Doc.ShowSignature]),CONCAT(\"\\nالتوقيع: \"," + senderName + "),\"\"))"
        });
        var ret = b.Ret("[WordPath]");
        Ob.L(start, readDoc); Ob.L(readDoc, readIdn); Ob.L(readIdn, crtWord); Ob.L(crtWord, ret);

        NewOp(x, "ExportWord", "تصدير الوثيقة إلى Word", "ExportDocumentWord",
            "تصدير النسخة المحفوظة من الوثيقة (لقطات الإصدار للصادرة، والمحتوى الحي للمسودة موسومًا «مسودة») إلى ملف Word حقيقي (.docx) في مجلد الصادرات: عنوان ورقم وموضوع ومخاطب ومرجع وتاريخ ونص مدمج وتفاصيل وحقول مخصصة ومرفقات معروضة وأسطر مُرسِل وتوقيع. لا يغيّر الوثيقة ولا رقمها. المدخل DocumentId ويُرجَع مسار الملف. حدود المنصة: ملف Word نصي الفقرات (لا يضمّن صور الشعار/التوقيع/الختم — تلك تُطبع عبر تقارير المنصة)، ونص يحتوي أقواسًا معقوفة {..} قد يسبب خطأ استبدال عناصر نائبة في المحرك.",
            vars, b.Nodes);
    }

    // ================================================================== queries
    private static void Queries(Ctx x)
    {
        var docs = x[Documents]; var types = x[DocTypes];
        QueryColumn Col(string alias, string field, string caption) => new() { Alias = alias, Field = field, Caption = caption };
        QueryColumn Grp(string alias, string field, string caption) => new() { Alias = alias, Field = field, GroupBy = true, Caption = caption };
        QueryColumn Agg(string alias, string field, QueryAggregate agg, string caption) => new() { Alias = alias, Field = field, Aggregate = agg, Caption = caption };
        QueryJoin TypeJoin() => new() { Alias = "ty", TableId = types.Id, FromAlias = "t", RelationFieldId = x.Rel[$"{Documents}.TypeId"].ForeignKeyFieldId!, Kind = JoinKind.Left };

        QueryDef Register(string name, string status, int limit, bool desc)
        {
            var q = new QueryDef
            {
                Name = name, TableId = docs.Id, Joins = [TypeJoin()],
                Columns =
                [
                    Col("t", "Number", "رقم الوثيقة"), Col("ty", "Name", "نوع الوثيقة"),
                    Col("t", "Subject", "الموضوع"), Col("t", "Addressee", "الجهة الموجه إليها"),
                    Col("t", "DocDate", "التاريخ"), Col("t", "IssuedAt", "أُصدرت في"),
                    Col("t", "IssuedBy", "أصدرها"), Col("t", "Status", "الحالة"),
                    Col("t", "CorrectsDocumentId", "نسخة عن (معرف)")
                ],
                Filters = new() { ["t"] = ConditionNode.Compare("Status", CompareOp.Equals, status) },
                Sort = [new QuerySort { Alias = "t", Field = desc ? "IssuedAt" : "DocDate", Descending = true }],
                Limit = limit
            };
            x.D.Queries.Add(q); x.Q[q.Name] = q;
            return q;
        }
        Register("سجل الوثائق الصادرة", StIssued, 1000, true);
        Register("أحدث الوثائق الصادرة", StIssued, 15, true);

        var drafts = new QueryDef
        {
            Name = "أحدث المسودات", TableId = docs.Id, Joins = [TypeJoin()],
            Columns =
            [
                Col("t", "Subject", "الموضوع"), Col("ty", "Name", "نوع الوثيقة"),
                Col("t", "DocDate", "التاريخ"), Col("t", "Addressee", "الجهة الموجه إليها"),
                Col("t", "UpdatedAt", "آخر تعديل")
            ],
            Filters = new() { ["t"] = ConditionNode.Compare("Status", CompareOp.Equals, StDraft) },
            Sort = [new QuerySort { Alias = "t", Field = "UpdatedAt", Descending = true }],
            Limit = 15
        };
        x.D.Queries.Add(drafts); x.Q[drafts.Name] = drafts;

        var byType = new QueryDef
        {
            Name = "الوثائق حسب النوع", TableId = docs.Id, Joins = [TypeJoin()],
            Columns =
            [
                Grp("ty", "Name", "نوع الوثيقة"),
                Grp("t", "Status", "الحالة"),
                Agg("t", "id", QueryAggregate.Count, "عدد الوثائق")
            ],
            Sort = [new QuerySort { Alias = "ty", Field = "Name" }],
            Limit = 1000
        };
        x.D.Queries.Add(byType); x.Q[byType.Name] = byType;
    }

    // ================================================================== reports
    private static void Reports(Ctx x)
    {
        void R(string name, string title, string table, string columns, ConditionNode? filter = null, string? sort = null, bool sortDesc = false, string? subtitle = null, string[]? signatures = null, bool landscape = false)
        {
            var t = x[table];
            var r = new ReportDef
            {
                Name = name, Title = title, Subtitle = subtitle, TableId = t.Id, Filter = filter, Landscape = landscape,
                Signatures = signatures is null ? new List<string> { "اعتماد المسؤول" } : [.. signatures], RightToLeft = true,
                ShowGrandTotals = false, ShowLogo = true, ShowPageNumbers = true, ShowPrintDate = true
            };
            if (sort is not null) r.Sort.Add(new SortSpec { Path = sort, Descending = sortDesc });
            foreach (var c in columns.Split(','))
            {
                var spec = c.Trim();
                var eq = spec.IndexOf('=');
                var path = eq >= 0 ? spec[..eq] : spec;
                var header = eq >= 0 ? spec[(eq + 1)..]
                    : path.Contains('.') ? path.Split('.')[1]
                    : t.Field(path)?.DisplayName ?? path;
                r.Columns.Add(new ReportColumn { Path = path, Header = header });
            }
            x.D.Reports.Add(r);
        }

        const string issuedCols = "Number,DocDate,Subject,Addressee,AddresseePerson,ReferenceNo,SenderNameSnapshot,SenderTitleSnapshot,SenderOrgSnapshot,BodySnapshot,DetailsSnapshot,CustomFieldsSnapshot,AttachmentsSnapshot,LogoImageSnapshot,SignatureImageSnapshot,StampImageSnapshot,IssuedBy,IssuedAt";
        R("RptDocumentIssued", "الوثيقة", Documents, issuedCols,
            ConditionNode.Compare("Status", CompareOp.Equals, StIssued), subtitle: "نسخة صادرة محفوظة — لقطات وقت الإصدار (لا تتغير بتعديل الهوية أو القالب أو النوع لاحقًا)",
            signatures: ["اعتماد المسؤول"]);
        R("RptDocumentCancelled", "الوثيقة", Documents, issuedCols + ",CancelReason,CancelledBy,CancelledAt",
            ConditionNode.Compare("Status", CompareOp.Equals, StCancelled), subtitle: "ملغاة — وثيقة ملغاة لا يُعتد بها (محفوظة برقمها وسبب إلغائها)",
            signatures: ["اعتماد المسؤول"]);
        R("RptDocumentDraft", "معاينة وثيقة", Documents,
            "TypeId.Name=نوع الوثيقة,Subject,Addressee,AddresseePerson,ReferenceNo,DocDate,Body,IntroText,FindingsText,RecommendationsText,DetailsSnapshot",
            ConditionNode.Compare("Status", CompareOp.Equals, StDraft), subtitle: "مسودة — غير صادرة وبلا رقم نهائي",
            signatures: []);
        R("RptRegister", "سجل الوثائق الصادرة", Documents,
            "Number,TypeId.Name=نوع الوثيقة,Subject,Addressee,DocDate,IssuedAt,IssuedBy,Status",
            ConditionNode.Compare("Status", CompareOp.Equals, StIssued), sort: "IssuedAt", sortDesc: true);
        R("RptByType", "الوثائق حسب النوع", Documents,
            "TypeId.Name=نوع الوثيقة,Number,Subject,DocDate,IssuedAt",
            ConditionNode.Compare("Status", CompareOp.Equals, StIssued), sort: "DocDate", sortDesc: true);
        R("RptCancelledList", "الوثائق الملغاة", Documents,
            "Number,Subject,CancelReason,CancelledBy,CancelledAt,IssuedAt,IssuedBy",
            ConditionNode.Compare("Status", CompareOp.Equals, StCancelled), sort: "CancelledAt", sortDesc: true);
        R("RptDrafts", "المسودات", Documents,
            "Subject,TypeId.Name=نوع الوثيقة,Addressee,DocDate,UpdatedAt",
            ConditionNode.Compare("Status", CompareOp.Equals, StDraft), sort: "UpdatedAt", sortDesc: true);
        R("RptSequences", "تسلسل أرقام الوثائق (نطاقات الترقيم)", Sequences, "ScopeKey,SeqYear,LastValue");
        R("RptCorrections", "التصحيحات والوثائق البديلة", Documents,
            "Number,Subject,Status,CorrectsDocumentId,IssuedAt,IssuedBy",
            ConditionNode.Compare("CorrectsDocumentId", CompareOp.GreaterThan, "0"), sort: "IssuedAt", sortDesc: true);
    }

    // ================================================================== rules
    private static void Rules(Ctx x)
    {
        // ختم آخر تعديل عند كل حفظ (للجداول ذات الحقل)
        foreach (var tn in new[] { Identities, DocTypes, DocTemplates, Documents })
        {
            x.D.Rules.Add(new RuleDef
            {
                Name = $"ختم آخر تعديل ({tn})", Description = "BeforeSave: يُختم «آخر تعديل» عند كل حفظ.",
                TableId = x[tn].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 10,
                Branches = [new RuleBranch { Condition = null, Effects = [new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(tn, "UpdatedAt").Id, Value = "=NOW()" }] }]
            });
        }

        // تطبيق القالب: عند اختيار قالب على مسودة فارغة النص تُملأ العناصر النائبة وتُنسخ مفاتيح الإظهار الافتراضية
        var tplBody =
            "REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LOOKUP(\"TemplateId\",\"BodyTemplate\")," +
            "\"{الموضوع}\",COALESCE(Subject,\"\")),\"{المخاطب}\",COALESCE(Addressee,\"\")),\"{المسؤول}\",COALESCE(AddresseePerson,\"\"))," +
            "\"{المرجع}\",COALESCE(ReferenceNo,\"\")),\"{التاريخ}\",IF(ISEMPTY(DocDate),\"\",TEXT(DocDate,\"yyyy/MM/dd\")))," +
            "\"{المرسل}\",COALESCE(LOOKUP(\"IdentityId\",\"FullName\"),\"\")),\"{المسمى}\",COALESCE(LOOKUP(\"IdentityId\",\"JobTitle\"),\"\"))," +
            "\"{الجهة}\",COALESCE(LOOKUP(\"IdentityId\",\"Organization\"),\"\")),\"{الإدارة}\",COALESCE(LOOKUP(\"IdentityId\",\"Administration\"),\"\"))," +
            "\"{القسم}\",COALESCE(LOOKUP(\"IdentityId\",\"Department\"),\"\"))";
        RuleEffect SetShow(string field, string tplField) => new()
        {
            Type = RuleEffectType.SetValue, Target = x.F(Documents, field).Id,
            Value = $"=IF(ISEMPTY(LOOKUP(\"TemplateId\",\"{tplField}\")),{field},LOOKUP(\"TemplateId\",\"{tplField}\"))"
        };
        x.D.Rules.Add(new RuleDef
        {
            Name = "تطبيق قالب الوثيقة على مسودة فارغة", Description = "BeforeSave: إن اختير قالب ونص الوثيقة فارغ يُملأ من نص القالب باستبدال العناصر النائبة {الموضوع} {المخاطب} {المسؤول} {المرجع} {التاريخ} {المرسل} {المسمى} {الجهة} {الإدارة} {القسم} بقيم البطاقة والهوية، وتُنسخ إعدادات إظهار الشعار/التوقيع/الختم الافتراضية من القالب. لا يمس نصًا مكتوبًا أصلًا.",
            TableId = x[Documents].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("AND(NOT(ISEMPTY(TemplateId)),ISEMPTY(Body))"),
                Effects =
                [
                    new RuleEffect { Type = RuleEffectType.SetValue, Target = x.F(Documents, "Body").Id, Value = "=" + tplBody },
                    SetShow("ShowLogo", "ShowLogo"), SetShow("ShowSignature", "ShowSignature"), SetShow("ShowStamp", "ShowStamp")
                ]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "سبب الإلغاء إلزامي", Description = "BeforeSave: لا حالة «ملغاة» بلا سبب إلغاء واضح.",
            TableId = x[Documents].Id, Triggers = [RuleTrigger.BeforeSave], Priority = 2,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("AND(Status=\"ملغاة\",ISEMPTY(CancelReason))"),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "إلغاء الوثيقة يحتاج سببًا واضحًا في حقل «سبب الإلغاء»." }]
            }]
        });

        x.D.Rules.Add(new RuleDef
        {
            Name = "حماية الوثائق الصادرة والملغاة من الحذف", Description = "BeforeDelete: تُحذف المسودات فقط؛ الصادرة والملغاة سجل تاريخي بأرقامها لا يُمحى.",
            TableId = x[Documents].Id, Triggers = [RuleTrigger.BeforeDelete], Priority = 1,
            Branches = [new RuleBranch
            {
                Condition = ConditionNode.Expr("Status<>\"مسودة\""),
                Effects = [new RuleEffect { Type = RuleEffectType.BlockSave, Message = "لا تُحذف الوثيقة الصادرة أو الملغاة — أبقِها في السجل (ألغِ الصادرة بسبب إن لزم)؛ الحذف للمسودات فقط." }]
            }]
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
    private static ComponentDef Hint(string name, double y, string text, double h = 48)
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
        k.Props[PropKeys.Format] = "#,0";
        return k;
    }
    private static ScreenDef Screen(Ctx x, string name, string title, string icon, ScreenKind kind = ScreenKind.Page)
    {
        var s = new ScreenDef { Name = name, Title = title, Icon = icon, Kind = kind };
        x.D.Screens.Add(s);
        return s;
    }
    private static void Z(ScreenDef s) { for (var i = 0; i < s.Components.Count; i++) s.Components[i].ZIndex = i; }

    // ================================================================== screens
    private static Dictionary<string, ScreenDef> Screens(Ctx x, FormSet forms)
    {
        var sc = new Dictionary<string, ScreenDef>();
        sc["dashboard"] = DashboardScreen(x, forms);
        sc["create"] = CreateDocumentScreen(x, forms);
        sc["documents"] = DocumentsScreen(x, forms);
        sc["types"] = TypesTemplatesScreen(x, forms);
        sc["identity"] = IdentityScreen(x, forms);
        sc["reports"] = ReportsScreen(x);
        sc["settings"] = SettingsScreen(x, forms);
        return sc;
    }

    private static ScreenDef DashboardScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "DashboardScreen", "الرئيسية", "📊");
        s.Components.Add(Title("مكتب المخاطبات الرسمية — مؤشرات حقيقية من سجل الوثائق"));
        double kx = 20;
        s.Components.Add(Kpi("kpiIssued", kx, 60, "إجمالي الوثائق الصادرة", x[Documents], AggregateKind.Count, null,
            ConditionNode.Compare("Status", CompareOp.Equals, StIssued), "📤")); kx += 292;
        s.Components.Add(Kpi("kpiToday", kx, 60, "صادرة اليوم", x[Documents], AggregateKind.Count, null,
            ConditionNode.Expr("AND(Status=\"صادرة\",IssuedAt>=TODAY())"), "🗓")); kx += 292;
        s.Components.Add(Kpi("kpiMonth", kx, 60, "صادرة هذا الشهر", x[Documents], AggregateKind.Count, null,
            ConditionNode.Expr("AND(Status=\"صادرة\",IssuedAt>=DATE(YEAR(TODAY()),MONTH(TODAY()),1))"), "📅")); kx += 292;
        s.Components.Add(Kpi("kpiDrafts", kx, 60, "المسودات الحالية", x[Documents], AggregateKind.Count, null,
            ConditionNode.Compare("Status", CompareOp.Equals, StDraft), "📝"));
        kx = 20;
        s.Components.Add(Kpi("kpiCancelled", kx, 186, "الوثائق الملغاة", x[Documents], AggregateKind.Count, null,
            ConditionNode.Compare("Status", CompareOp.Equals, StCancelled), "🚫")); kx += 292;
        s.Components.Add(Kpi("kpiTypes", kx, 186, "أنواع الوثائق النشطة", x[DocTypes], AggregateKind.Count, null,
            ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "🗂")); kx += 292;
        s.Components.Add(Kpi("kpiIdentities", kx, 186, "ملفات الهوية النشطة", x[Identities], AggregateKind.Count, null,
            ConditionNode.Compare("IsActive", CompareOp.Equals, "true"), "🪪")); kx += 292;
        s.Components.Add(Kpi("kpiAll", kx, 186, "إجمالي الوثائق (كل الحالات)", x[Documents], AggregateKind.Count, null, null, "🗄"));
        s.Components.Add(QueryGrid("gridLatestIssuedFull", "أحدث الوثائق الصادرة", x.Q["أحدث الوثائق الصادرة"], 20, 312, 570, 180));
        s.Components.Add(QueryGrid("gridLatestDrafts", "آخر المسودات المعدلة", x.Q["أحدث المسودات"], 610, 312, 570, 180));
        double bx = 20; const double by = 508;
        void Nav(string name, string text, string key, double w = 200)
        {
            s.Components.Add(Btn(name, bx, by, w, text, A(ActionType.OpenScreen, ("ScreenId", "__" + key))));
            bx += w + 8;
        }
        Nav("btnGoCreate", "➕ إنشاء وثيقة", "create", 180);
        Nav("btnGoDocs", "📄 الوثائق والمسودات", "documents", 220);
        Nav("btnGoTypes", "🗂 الأنواع والقوالب", "types", 220);
        Nav("btnGoIdentity", "🪪 الهوية والتوقيع", "identity", 220);
        Nav("btnGoReports", "📊 البحث والتقارير", "reports", 220);
        Nav("btnGoSettings", "⚙ الإعدادات", "settings", 180);
        s.Height = 570;
        Z(s);
        return s;
    }

    private static ScreenDef CreateDocumentScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "CreateDocumentScreen", "إنشاء وثيقة جديدة", "➕");
        s.Components.Add(Title("إنشاء وثيقة جديدة — نفس البطاقة لكل الأنواع"));
        s.Components.Add(Btn("btnNewDoc", 20, 58, 300, "＋ وثيقة جديدة (مسودة بلا رقم)",
            A(ActionType.OpenForm, ("FormId", forms.DocForm.Id), ("TableId", x[Documents].Id))));
        s.Components.Add(Hint("lblCreateSteps", 104,
            "الخطوات: ① اختر نوع الوثيقة (تُعرَّف الأنواع من «أنواع الوثائق والقوالب») ② اختر القالب — يُطبَّق نصه بالعناصر النائبة عند أول حفظ على مسودة فارغة النص ③ اختر ملف الهوية المُرسِلة ④ املأ البيانات والنص (المسودة تُحفظ ناقصة) ⑤ أضف التفاصيل والمرفقات وقيم الحقول المخصصة من تبويبات البطاقة ⑥ حدّد إظهار الشعار/التوقيع/الختم ⑦ احفظ مسودة أو عاينها من التقارير ⑧ من شاشة «الوثائق والمسودات» اضغط «إصدار الوثيقة المحددة». لا رقم نهائي قبل الإصدار أبدًا.", 64));
        s.Components.Add(Grid("gridTypes", x[DocTypes], forms.ByTable[DocTypes], 20, 180, 570, 190,
            columns: "Name,Code,TitleDefault,NumberingScope,NumberPrefix,NumberPadding,ResetYearly,IsActive"));
        s.Components.Add(Grid("gridTemplates", x[DocTemplates], forms.ByTable[DocTemplates], 610, 180, 570, 190,
            columns: "Name,DocumentTypeId,PaperSize,Landscape,Version,IsActive"));
        s.Components.Add(Grid("gridDrafts", x[Documents], forms.DocForm, 20, 386, 770, 200,
            ConditionNode.Compare("Status", CompareOp.Equals, StDraft), columns: "Subject,TypeId,DocDate,Addressee,UpdatedAt"));
        s.Components.Add(Grid("gridIdentities", x[Identities], forms.ByTable[Identities], 810, 386, 370, 200,
            columns: "DisplayName,FullName,JobTitle,Organization,IsActive"));
        s.Height = 620;
        Z(s);
        return s;
    }

    private static ScreenDef DocumentsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "DocumentsScreen", "الوثائق والمسودات", "📄");
        s.Components.Add(Title("الوثائق والمسودات — سجل الصادرة ومسودة العمل والإجراءات"));
        double bx = 20; const double by = 58;
        void ActBtn(string name, string text, double w, params ActionStep[] steps)
        {
            s.Components.Add(Btn(name, bx, by, w, text, steps));
            bx += w + 8;
        }
        ActBtn("btnIssue", "✅ إصدار الوثيقة المحددة", 240,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Issue"].OperationId),
                ("Args", "DocumentId=$recordId"), ("Refresh", "true"), ("ShowResult", "true")));
        ActBtn("btnCancel", "🚫 إلغاء الوثيقة المحددة", 230,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Cancel"].OperationId),
                ("Args", "DocumentId=$recordId\nCancelReason=[CancelReason]"), ("Refresh", "true"), ("ShowResult", "true")));
        ActBtn("btnCopy", "📋 نسخ المحددة كمسودة", 220,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["Copy"].OperationId),
                ("Args", "DocumentId=$recordId"), ("Refresh", "true"), ("ShowResult", "true")));
        ActBtn("btnWord", "📘 تصدير المحددة Word", 220,
            A(ActionType.RunComplexOperation, ("OperationId", x.Ops["ExportWord"].OperationId),
                ("Args", "DocumentId=$recordId"), ("Refresh", "true"), ("ShowResult", "true")));
        ActBtn("btnPrintIssued", "🖨 طباعة الصادرة", 190,
            A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == "RptDocumentIssued").Id)));
        s.Components.Add(Hint("lblDocs", 104,
            "حدّد الوثيقة في أي شبكة ثم اضغط الإجراء: الإصدار يخصص الرقم ويختم اللقطات في معاملة واحدة؛ الإلغاء يحتاج «سبب الإلغاء» مكتوبًا في بطاقة الوثيقة (أو يُمرَّر هنا) ويبقي الرقم والتاريخ؛ النسخ تنشئ مسودة مرتبطة بالأصل للتصحيح أو إعادة الاستخدام. لا تُلغى ولا تُصحَّح وثيقة صادرة بتحرير نصها — عدّل نسخة مسودة منها ثم أصدرها برقم مستقل (الأصل يبقى محفوظًا).", 64));
        s.Components.Add(QueryGrid("gridRegister", "سجل الوثائق الصادرة", x.Q["سجل الوثائق الصادرة"], 20, 180, 1160, 210));
        s.Components.Add(Grid("gridDrafts", x[Documents], forms.DocForm, 20, 406, 570, 200,
            ConditionNode.Compare("Status", CompareOp.Equals, StDraft), columns: "Subject,TypeId,DocDate,Addressee,ReferenceNo"));
        s.Components.Add(Grid("gridCancelled", x[Documents], forms.DocForm, 610, 406, 570, 200,
            ConditionNode.Compare("Status", CompareOp.Equals, StCancelled), columns: "Number,Subject,CancelledAt,CancelledBy,CancelReason"));
        s.Height = 640;
        Z(s);
        return s;
    }

    private static ScreenDef TypesTemplatesScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "TypesTemplatesScreen", "أنواع الوثائق والقوالب", "🗂");
        s.Components.Add(Title("أنواع الوثائق والقوالب والحقول المخصصة — تُعرَّف وقت التشغيل دون برمجة"));
        s.Components.Add(Hint("lblTypes", 58,
            "أضف نوعًا جديدًا (اسم ورمز اختياري وسياسة ترقيم وبادئة حرة مثل «م/» وعدد خانات وإعادة سنوية)، ثم عرّف حقوله المخصصة وحدد الإلزامي منها عند الإصدار والظاهر في المطبوع، ثم قوالب نصية بعناصر نائبة للأنواع الشائعة. تعديل النوع أو القالب أو الحقول لاحقًا لا يغيّر وثيقة سبق إصدارها (لقطاتها محفوظة) ولا يفقد قيم مسودات قائمة.", 64));
        s.Components.Add(Grid("gridTypes", x[DocTypes], forms.ByTable[DocTypes], 20, 132, 570, 240,
            columns: "Name,Code,TitleDefault,NumberingScope,NumberPrefix,NumberPadding,ResetYearly,IsActive"));
        s.Components.Add(Grid("gridTemplates", x[DocTemplates], forms.ByTable[DocTemplates], 610, 132, 570, 240,
            columns: "Name,DocumentTypeId,PaperSize,Landscape,Version,IsActive"));
        s.Components.Add(Grid("gridFieldDefs", x[FieldDefs], forms.ByTable[FieldDefs], 20, 388, 1160, 210,
            columns: "DocumentTypeId,FieldName,FieldCode,FieldKind,IsRequired,DefaultValue,SortOrder,ShowInPrint,IsActive"));
        s.Height = 630;
        Z(s);
        return s;
    }

    private static ScreenDef IdentityScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "IdentityScreen", "الهوية والتوقيع والختم", "🪪");
        s.Components.Add(Title("بيانات المستخدم والهوية الرسمية — ملفات هوية متعددة"));
        s.Components.Add(Hint("lblIdentity", 58,
            "أنشئ ملفات هوية (شخصية/مؤسسة/إدارة) وارفع من بطاقتها صور الشعار والتوقيع والختم التي تملكها (ملفات مرفقات منصة بصلاحيات وحجم ونوع محكومين — لا صور جاهزة). إظهار الشعار/التوقيع/الختم يُختار لكل وثيقة من بطاقتها، وتُختم الصور والبيانات الظاهرة عند الإصدار. تنبيه: صورة التوقيع أو الختم ليست توقيعًا إلكترونيًا معتمدًا ولا اعتمادًا مؤسسيًا بذاتها — صلاحيتها من إجراءات جهتك. «الهوية الافتراضية» تلميح اختيار فقط.", 76));
        s.Components.Add(Grid("gridIdentities", x[Identities], forms.ByTable[Identities], 20, 146, 1160, 330,
            columns: "DisplayName,FullName,JobTitle,Department,Administration,Organization,EntityName,IsDefault,IsActive"));
        s.Components.Add(Hint("lblIdentity2", 490,
            "حماية التاريخ: تعديل ملف الهوية (أو تعطيله) لا يغيّر أي وثيقة سبق إصدارها — لقطاتها محفوظة على الوثيقة نفسها. حذف ملف مستخدم في وثائق ممنوع؛ عطّله بدلًا من حذفه.", 36));
        s.Height = 560;
        Z(s);
        return s;
    }

    private static ScreenDef ReportsScreen(Ctx x)
    {
        var s = Screen(x, "ReportsScreen", "البحث والتقارير", "📊");
        s.Components.Add(Title("البحث والتقارير — من سجل الوثائق الحقيقي"));
        s.Components.Add(QueryGrid("gridRegister", "سجل الوثائق الصادرة (بحث شامل)", x.Q["سجل الوثائق الصادرة"], 20, 60, 1160, 230));
        s.Components.Add(QueryGrid("gridByType", "الوثائق حسب النوع والحالة", x.Q["الوثائق حسب النوع"], 20, 306, 570, 170));
        s.Components.Add(QueryGrid("gridDrafts", "أحدث المسودات", x.Q["أحدث المسودات"], 610, 306, 570, 170));
        double bx = 20; const double by = 492;
        void Prn(string name, string text, string report, double w, bool pdf = false)
        {
            var step = pdf
                ? A(ActionType.ExportPdf, ("ReportId", x.D.Reports.Single(r => r.Name == report).Id))
                : A(ActionType.Print, ("ReportId", x.D.Reports.Single(r => r.Name == report).Id));
            s.Components.Add(Btn(name, bx, by, w, text, step));
            bx += w + 8;
        }
        Prn("btnPrnDoc", "🖨 الوثيقة الصادرة", "RptDocumentIssued", 190);
        Prn("btnPrnDocX", "🖨 وثيقة ملغاة", "RptDocumentCancelled", 190);
        Prn("btnPrnDraft", "🖨 معاينة مسودة", "RptDocumentDraft", 190);
        Prn("btnPrnRegister", "🖨 سجل الصادرة", "RptRegister", 180);
        Prn("btnPrnTypes", "🖨 حسب النوع", "RptByType", 160);
        Prn("btnPrnCancelled", "🖨 الملغاة", "RptCancelledList", 160);
        bx = 20;
        Prn("btnPdfDoc", "📕 PDF الوثيقة الصادرة", "RptDocumentIssued", 230, pdf: true);
        Prn("btnPdfRegister", "📕 PDF سجل الصادرة", "RptRegister", 230, pdf: true);
        Prn("btnPrnSeq", "🖨 تسلسل الأرقام", "RptSequences", 200);
        Prn("btnPrnCorr", "🖨 التصحيحات والبدائل", "RptCorrections", 230);
        s.Components.Add(Hint("lblReports", 578,
            "معاينة المسودة قبل الإصدار: من شبكة المسودات في «الوثائق والمسودات» افتح البطاقة ثم اطبع تقرير «معاينة مسودة» (موسوم «مسودة — غير صادرة وبلا رقم»). إعادة طباعة الصادرة لا تنشئ وثيقة ولا تغيّر رقمها وتاريخها. البحث داخل نصوص الوثائق يتم بصندوق بحث الشبكات؛ لا بحث داخل محتوى الملفات المرفقة (تُبحث أسماؤها وأوصافها في تبويب المرفقات).", 52));
        s.Height = 660;
        Z(s);
        return s;
    }

    private static ScreenDef SettingsScreen(Ctx x, FormSet forms)
    {
        var s = Screen(x, "SettingsScreen", "الإعدادات والنسخ الاحتياطي", "⚙");
        s.Components.Add(Title("الإعدادات والنسخ الاحتياطي"));
        s.Components.Add(Btn("btnBackup", 640, 16, 140, "نسخ احتياطي", A(ActionType.Backup)));
        s.Components.Add(Btn("btnRestore", 790, 16, 150, "استعادة نسخة",
            A(ActionType.Confirm, ("Message", "ستستعيد نسخة احتياطية وتحل محل البيانات الحالية بعد إنشاء نسخة أمان تلقائية. متابعة؟")), A(ActionType.RestoreBackup)));
        s.Components.Add(Grid("gridSettings", x[Settings], forms.ByTable[Settings], 20, 60, 570, 200,
            columns: "SystemName,DefaultPaperSize,ReportFooterText,Notes"));
        s.Components.Add(Grid("gridSequences", x[Sequences], forms.ByTable[Sequences], 610, 60, 570, 200,
            columns: "ScopeKey,SeqYear,LastValue,Notes", readOnly: true));
        s.Components.Add(Hint("lblSettings", 276,
            "نطاق تفرد أرقام الوثائق: موحد (ALL) أو مستقل لكل نوع (TYPE-{id})، مقترنًا بالسنة عند تفعيل «إعادة التسلسل سنويًا» لكل نوع — يُرى ويُوثَّق من شبكة التسلسلات وتقرير «تسلسل الأرقام». لا تُحرَّر عدادات التسلسل يدويًا (واجهتها للقراءة) حتى لا تنكسر فرادة الأرقام. النسخ الاحتياطي التلقائي كل 24 ساعة من إعدادات النظام ويشمل قاعدة البيانات ومجلد المرفقات (صور الهوية ومرفقات الوثائق)؛ الاستعادة تنشئ نسخة أمان قبل الاستبدال وقد تفقد ما حُفظ بعد النسخة المستعادة — يُسجَّل ذلك في سجل التدقيق. تحديث القالب مستقبلًا: راجع دليل الترحيل قبل تطبيقه على بيانات حقيقية وخذ نسخة احتياطية أولًا.", 84));
        s.Height = 400;
        Z(s);
        return s;
    }

    // ================================================================== additional browse queries
    private static void BrowseQueries(Ctx x)
    {
        var docs = x[Documents];
        TemplateEnrichment.AddQuery(x.D, docs, "الوثائق الصادرة", "Number,Subject,DocDate,IssuedAt,IssuedBy,Addressee",
            ConditionNode.Compare("Status", CompareOp.Equals, StIssued), "-IssuedAt");
        TemplateEnrichment.AddQuery(x.D, docs, "الوثائق الملغاة", "Number,Subject,CancelReason,CancelledBy,CancelledAt",
            ConditionNode.Compare("Status", CompareOp.Equals, StCancelled), "-CancelledAt");
        TemplateEnrichment.AddGroupQuery(x.D, docs, "الوثائق حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الوثائق");
    }

    // ================================================================== workflows (notification only)
    private static void Workflows(Ctx x)
    {
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Documents], "Status", StIssued,
            "إشعار إصدار وثيقة", "صدرت الوثيقة {Number}: {Subject}");
        TemplateEnrichment.AddStatusWorkflow(x.D, x[Documents], "Status", StCancelled,
            "إشعار إلغاء وثيقة", "أُلغيت الوثيقة {Number}: {Subject}", "سبب الإلغاء: {CancelReason}");
    }

    // ================================================================== navigation
    private static void Navigation(Ctx x, Dictionary<string, ScreenDef> sc)
    {
        var d = x.D;
        d.HomeScreenId = sc["dashboard"].Id;
        foreach (var s in sc.Values)
            foreach (var comp in s.Components)
                if (comp.Events.TryGetValue("Click", out var steps))
                    foreach (var step in steps)
                        if (step.Params.TryGetValue("ScreenId", out var v) && v.StartsWith("__"))
                            step.Params["ScreenId"] = sc[v[2..]].Id;
        DesignOps.AddNav(d, "الرئيسية", NavTargetType.Screen, sc["dashboard"].Id, "📊");
        DesignOps.AddNav(d, "إنشاء وثيقة", NavTargetType.Screen, sc["create"].Id, "➕");
        DesignOps.AddNav(d, "الوثائق والمسودات", NavTargetType.Screen, sc["documents"].Id, "📄");
        DesignOps.AddNav(d, "أنواع الوثائق والقوالب", NavTargetType.Screen, sc["types"].Id, "🗂");
        DesignOps.AddNav(d, "الهوية والتوقيع والختم", NavTargetType.Screen, sc["identity"].Id, "🪪");
        DesignOps.AddNav(d, "البحث والتقارير", NavTargetType.Screen, sc["reports"].Id, "📊");
        DesignOps.AddNav(d, "الإعدادات والنسخ الاحتياطي", NavTargetType.Screen, sc["settings"].Id, "⚙");
        DesignOps.EnsureStandardNavigation(d); // «التقارير» group + tasks, unified search, notifications
        DesignOps.AddNav(d, "سجل التدقيق", NavTargetType.Audit, null, "🛡");
    }

    // ================================================================== roles
    private static List<RoleTemplate> Roles(Ctx x)
    {
        Dictionary<string, TablePermission> All(TablePermission p) => x.T.Keys.ToDictionary(k => k, _ => p);
        void Set(Dictionary<string, TablePermission> t, TablePermission p, params string[] names) { foreach (var n in names) t[n] = p; }

        RoleTemplate Role(string name, string description, SystemPermission sys, Dictionary<string, TablePermission> tables, string[] opKeys) =>
            new()
            {
                Name = name, Description = description, System = sys, TablesByName = tables,
                Actions = opKeys.Select(k => "operation:" + x.Ops[k].OperationId).ToDictionary(k => k, _ => true)
            };

        var manager = All(Full);
        var editor = All(RO);
        Set(editor, RWD, Documents, DocDetails, DocAttachments, FieldValues);
        Set(editor, RW, Sequences);
        var issuer = All(RO);
        Set(issuer, RWD, Documents, DocDetails, DocAttachments, FieldValues);
        Set(issuer, RW, Sequences);
        var reader = All(RO);

        return
        [
            Role("مدير النظام", "إدارة الأنواع والقوالب والحقول والإعدادات والصلاحيات والنسخ الاحتياطي داخل هذا النظام فقط؛ ليس مديراً للمنصة.",
                SystemPermission.Run | SystemPermission.ManageUsers | SystemPermission.Backup | SystemPermission.ViewAudit | SystemPermission.ExportAudit | SystemPermission.ManageTasks | SystemPermission.DesignReports | SystemPermission.ManageReports,
                manager, ["Issue", "Cancel", "Copy", "ExportWord"]),
            Role("محرر الوثائق", "إنشاء المسودات وتحريرها وإصدارها ونسخها وتصديرها، دون إلغاء أو إدارة أنواع وقوالب.",
                SystemPermission.Run | SystemPermission.ManageTasks, editor, ["Issue", "Copy", "ExportWord"]),
            Role("مسؤول الإصدار", "مراجعة الوثائق وإصدارها وإلغاؤها بسبب ونسخها للتصحيح وتصديرها، دون إدارة الأنواع والقوالب والإعدادات.",
                SystemPermission.Run | SystemPermission.ManageTasks, issuer, ["Issue", "Cancel", "Copy", "ExportWord"]),
            Role("قارئ", "عرض الوثائق والسجلات المصرَّح بها وتصديرها إلى Word دون أي تعديل أو إصدار أو إلغاء.",
                SystemPermission.Run, reader, ["ExportWord"]),
        ];
    }
}
