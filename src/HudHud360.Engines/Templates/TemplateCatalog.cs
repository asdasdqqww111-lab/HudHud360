using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Security;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

public sealed class TemplateInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public string Icon { get; init; } = "▦";
    public string Color { get; init; } = "#C9A227";
    /// <summary>Name proposed for systems created from this template when the user leaves the name empty.</summary>
    public string? DefaultSystemName { get; init; }
    public Func<TemplateResult> Build { get; init; } = () => new TemplateResult();
}

/// <summary>Design + role templates produced by a template. No records are ever inserted.</summary>
public sealed class TemplateResult
{
    public SystemDesign Design { get; init; } = new();
    public List<RoleTemplate> Roles { get; init; } = [];
}

/// <summary>Built-in, fully editable starter templates. They create structure only – never demo data.</summary>
public static class TemplateCatalog
{
    private sealed class B
    {
        public readonly SystemDesign D = new();
        public readonly List<RoleTemplate> Roles = [];
        public TableDef T(string name, string display, string icon, string fields)
        {
            var t = DesignOps.AddTable(D, display, name, withNameField: false);
            t.Icon = icon;
            FieldSpec.AddFields(D, t, fields);
            t.DisplayFieldId = t.Fields.FirstOrDefault(f => f.Type is FieldType.ShortText)?.Id ?? t.Fields.FirstOrDefault()?.Id;
            return t;
        }
        public RelationDef R(TableDef parent, TableDef child, RelationType type = RelationType.OneToMany, ReferentialAction del = ReferentialAction.Restrict) =>
            DesignOps.AddRelation(D, parent, child, type, del);
        public void Role(string name, SystemPermission sys, params (TableDef T, TablePermission P)[] perms) =>
            Roles.Add(new RoleTemplate { Name = name, System = sys, TablesByName = perms.ToDictionary(p => p.T.Name, p => p.P) });
        public void Rule(TableDef t, string name, ConditionNode cond, params RuleEffect[] effects) =>
            D.Rules.Add(new RuleDef { Name = name, TableId = t.Id, Branches = [new RuleBranch { Condition = cond, Effects = [.. effects] }] });
        public void NotifyRule(TableDef t, string name, ConditionNode cond, string message) =>
            D.Rules.Add(new RuleDef { Name = name, TableId = t.Id, Triggers = [RuleTrigger.AfterSave], Branches = [new RuleBranch { Condition = cond, Effects = [new RuleEffect { Type = RuleEffectType.Notify, Message = message }] }] });
        public void StatusWorkflow(TableDef t, string field, string value, string name, string notifyTitle, string? approvalRole = null)
        {
            var f = t.Field(field)!;
            var wf = new WorkflowDef { Name = name, Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.StatusChanged, TableId = t.Id, FieldId = f.Id, Value = value } };
            if (approvalRole is not null) wf.Steps.Add(new WorkflowStep { Name = "اعتماد", Type = WorkflowStepType.Approval, Params = { ["Roles"] = approvalRole, ["Title"] = notifyTitle } });
            wf.Steps.Add(new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = notifyTitle } });
            D.Workflows.Add(wf);
        }
        public TemplateResult Done(string dashboardTitle = "لوحة المعلومات")
        {
            foreach (var t in D.Tables.Where(t => !t.IsJunction).ToList()) DesignOps.Scaffold(D, t);
            foreach (var t in D.Tables.Where(t => t.IsJunction).ToList()) DesignOps.Scaffold(D, t);
            DesignOps.GenerateDashboard(D, D.Tables, dashboardTitle);
            DesignOps.EnsureStandardNavigation(D);
            return new TemplateResult { Design = D, Roles = Roles };
        }
    }

    private static RuleEffect Notify(string m) => new() { Type = RuleEffectType.Notify, Message = m };
    private const TablePermission ViewOnly = TablePermission.View | TablePermission.Print | TablePermission.Export;
    private const TablePermission Edit = TablePermission.View | TablePermission.Add | TablePermission.Edit | TablePermission.Print | TablePermission.Export;

    public static readonly IReadOnlyList<TemplateInfo> All =
    [
        new() { Id = WarehouseTemplate.Id, Name = WarehouseTemplate.Name, DefaultSystemName = WarehouseTemplate.SystemName, Category = "تجارة", Icon = "🏭", Color = "#F5A623",
            Description = "نظام مخازن متكامل: أصناف بوحدات ومعاملات تحويل، مخازن غير محدودة، وارد وصادر وتحويل وتسوية بدورة اعتماد وترحيل، محرك أرصدة مركزي من الحركات، جرد، كرت صنف برصيد تراكمي، تنبيهات، تقارير وصلاحيات دقيقة. هيكل فقط بلا بيانات تجريبية.",
            Build = WarehouseTemplate.Build },
        new() { Id = HudHudWarehouseTemplate.Id, Name = HudHudWarehouseTemplate.Name, DefaultSystemName = HudHudWarehouseTemplate.SystemName, Category = "تجارة", Icon = "📦", Color = "#F5A623",
            Description = "هدهد مخزن: نظام مخزن أحادي ذكي. حركات وارد/صادر بحفظ مباشر (لا دورة اعتماد)، رصيد مخزون مخزّن يُحدّث ذرياً مع كل حركة (السالب مسموح)، لوحات تحكم وإدارة أصناف وتفاصيل صنف وسجل حركات، جرد مقارن، تقارير وطباعات عربية RTL، نسخ احتياطي، صلاحيات دقيقة. هيكل فقط بلا بيانات تجريبية.",
            Build = HudHudWarehouseTemplate.Build },
        new() { Id = InventoryManagementTemplate.Id, Name = InventoryManagementTemplate.Name, DefaultSystemName = InventoryManagementTemplate.SystemName,
            Category = "تجارة", Icon = "📦", Color = "#F5A623",
            Description = "نظام إدارة مخزون احترافي: أصناف بتصنيفات ووحدات، سجل حركات شامل للوارد والصادر، رصيد مشتق من الحركات عبر استعلامات SQL، تقارير واستعلامات وبحث وإعدادات ونسخ احتياطي واستعادة، صلاحيات دقيقة. هيكل فقط بلا بيانات تجريبية.",
            Build = InventoryManagementTemplate.Build },
        // HH-011: this legacy id used to build a second lightweight inventory schema. It now delegates
        // to the canonical InventoryManagementTemplate (the same builder as the row above) so there is
        // exactly one inventory design to maintain; existing systems keep their copied design untouched.
        new() { Id = "inventory", Name = "إدارة المخزون", Category = "تجارة", Icon = "📦", Color = "#C9A227", Description = "قالب إدارة المخزون الكامل: أصناف وحركات وأرصدة وتقارير (نفس القالب الاحترافي أعلاه).", Build = InventoryManagementTemplate.Build },
        new() { Id = NewWarehouseTemplate.Id, Name = NewWarehouseTemplate.Name, DefaultSystemName = NewWarehouseTemplate.SystemName,
            Category = "تجارة", Icon = "📦", Color = "#F5A623",
            Description = "مخزن جديد: مخزن واحد محلي بالكامل — إدارة أصناف، حركات وارد وصادر، رصيد مشتق من الحركات (لا يُخزّن)، منع رصيد سالب بإعداد حقيقي، تقارير وبطاقة صنف وبحث موحّد وإعدادات. هيكل فقط بلا بيانات تجريبية.",
            Build = NewWarehouseTemplate.Build },
        new() { Id = EduMasterTemplate.Id, Name = EduMasterTemplate.Name, DefaultSystemName = EduMasterTemplate.SystemName,
            Category = "تعليم", Icon = "🎓", Color = "#2563EB",
            Description = "الأكاديمية الشاملة — قالب تعليمي يمرّن كل استوديوهات المنصة على نظام مدرسة ومكتبة: جداول وعلاقات متنوعة، قواعد (حساب/منع/إشعار/إخفاء)، استعلامات بانضمامات وتجميعات وعمليات إسقاط، عمليات معقدة متعددة العقد، سير عمل واعتماد، مخططات كتل، تقارير ولوحات معلومات، رصيد مشتق للمكتبة، وستة أدوار — مع شرح وظيفة كل عنصر في وصفه. هيكل فقط بلا بيانات تجريبية.",
            Build = EduMasterTemplate.Build },
        new() { Id = SmartInventoryTemplate.Id, Name = SmartInventoryTemplate.Name, DefaultSystemName = SmartInventoryTemplate.SystemName,
            Category = "تجارة", Icon = "🤖", Color = "#0B6E4F",
            Description = "نظام هدهد الذكي لإدارة المخزون: أصناف بباركود وموقع وتكلفة ومورد افتراضي، حركات وارد وصادر وتسويات معتمدة بأسباب موثّقة، رصيد مشتق دائمًا (وارد − صادر + صافي التسويات) بلا تخزين يدوي، منع رصيد سالب بإعداد حقيقي، لقطات صنف وتاريخ تسجيل تلقائيان، تنبيهات انخفاض مصنّفة وكشف تكرار (أسماء/باركودات)، فحص تنبيهات بمخطط كتل ومراجعة تسويات بسير عمل، 21 استعلامًا و18 تقريرًا ولوحة تحكم ذكية. هيكل فقط بلا بيانات تجريبية.",
            Build = SmartInventoryTemplate.Build },
        new() { Id = HusseinWarehouseTemplate.Id, Name = HusseinWarehouseTemplate.Name, DefaultSystemName = HusseinWarehouseTemplate.SystemName,
            Category = "تجارة", Icon = "🏭", Color = "#B45309",
            Description = "مخزن حسين: نظام إدارة مخزون احترافي لمخزن واحد — أصناف تُعرَّف مرة واحدة مع منع تكرار مركب (اسم+نوع+وحدة)، وبطاقة حركة موحدة واحدة للوارد والصادر تتكيف مع نوع الحركة، وحالة حركة (نشطة/ملغاة) تُستبعد من الحسابات مع بقاء السجل التاريخي، ورصيد مشتق دائمًا (وارد − صادر)، ومنع رصيد سالب بإعداد حقيقي، وكشف مخزون بستة أعمدة دقيقة، ولوحة تحكم بثماني مؤشرات، و10 تقارير وبحث موحد ونسخ احتياطي واستعادة. هيكل فقط بلا بيانات تجريبية.",
            Build = HusseinWarehouseTemplate.Build },
        new() { Id = HusseinNewTemplate.Id, Name = HusseinNewTemplate.Name, DefaultSystemName = HusseinNewTemplate.SystemName,
            Category = "تجارة", Icon = "🧾", Color = "#0F766E",
            Description = "نظام حسين الجديد: نظام إدارة مخزون إداري لمخزن واحد بهيكلية مستندات حقيقية — رؤوس وتفاصيل (وارد/صادر/رصيد افتتاحي/تسوية جرد)، اعتماد وإلغاء بحركات عكسية في معاملات ذرية عبر عمليات منشورة، دفتر حركات موقع مصدر وحيد للرصيد، ترقيم IN/OUT/OPEN/ADJ-YYYY-NNNN عند الاعتماد، أصناف بكود فريد ومعرّف داخلي مستقل حتى مع تشابه الأسماء، جرد بالتقاط موقّت وتسويات مفحوصة، سياسة سالب من الإعدادات، وسندات صرف رسمية. هيكل فقط بلا بيانات تجريبية.",
            Build = HusseinNewTemplate.Build },
        new() { Id = MakhzanNewTemplate.Id, Name = MakhzanNewTemplate.Name, DefaultSystemName = MakhzanNewTemplate.SystemName,
            Category = "تجارة", Icon = "📦", Color = "#1D4ED8",
            Description = "مخزن نيو: نظام مخزون إداري لمخزن واحد ببطاقة حركة موحدة للوارد والصادر تتكيف مع النوع، ورصيد مشتق دائمًا بحارس المنصة وسياسة سالب من الإعدادات، وأصناف برقم فريد ومنع تطابق كامل مع استقلال المتشابهات، ورصيد افتتاحي وتسويات جرد مصنفة، وكشف مخزون يتصدّره الاسم مقترنًا برقمه ثم النوع والوحدة وإجمالي الوارد والصادر والكمية المتبقية، وتصحيح موثق بإلغاء ونسخ مرتبط، وسند صرف رسمي. هيكل فقط بلا بيانات تجريبية.",
            Build = MakhzanNewTemplate.Build },
        new() { Id = OfficialCorrespondenceTemplate.Id, Name = OfficialCorrespondenceTemplate.Name, DefaultSystemName = OfficialCorrespondenceTemplate.SystemName,
            Category = "إدارة مكتبية", Icon = "📄", Color = "#1E3A5F",
            Description = "مكتب المخاطبات الرسمية: إنشاء وإصدار وحفظ وطباعة الوثائق الرسمية — هويات متعددة بصور شعار وتوقيع وختم، أنواع وثائق وحقول مخصصة وقوالب تُعرَّف وقت التشغيل، مسودات بلا رقم وإصدار ذري مرقّم بلقطات محفوظة، سجل صادر وإلغاء مسبب وتصحيح مرتبط، مرفقات وتقارير وWord/PDF ونسخ احتياطي. هيكل فقط بلا بيانات تجريبية.",
            Build = OfficialCorrespondenceTemplate.Build },
        // HH-011: this legacy id used to build a fourth, overlapping lightweight warehouse schema.
        // It now delegates to the canonical engine-backed warehouse template so there is exactly one
        // warehouse design to maintain; existing systems keep their own copied design untouched.
        new() { Id = "warehouses", Name = "إدارة المستودعات", Category = "تجارة", Icon = "🏬", Color = "#8D6E63", Description = "قالب المستودعات الكامل المدعوم بمحرك المخزون (نفس قالب «هدهد — إدارة المخازن»).", Build = WarehouseTemplate.Build },
        new() { Id = "school", Name = "إدارة المدارس", Category = "تعليم", Icon = "🏫", Color = "#43A047", Description = "الطلاب والمعلمون والفصول والمواد والحضور والاختبارات.", Build = () =>
        {
            var b = new B();
            var cls = b.T("Classes", "الفصول", "🏷", "Name|اسم الفصل|text*!;Grade|الصف|choice(الأول/الثاني/الثالث/الرابع/الخامس/السادس/السابع/الثامن/التاسع/العاشر/الحادي عشر/الثاني عشر);Year|العام الدراسي|text");
            var teacher = b.T("Teachers", "المعلمون", "👨‍🏫", "Name|اسم المعلم|text*;Specialty|التخصص|text;Phone|الهاتف|phone;Email|البريد|email;HireDate|تاريخ التعيين|date");
            var student = b.T("Students", "الطلاب", "🎓", "Number|رقم الطالب|auto(STD-);Name|اسم الطالب|text*;BirthDate|تاريخ الميلاد|date;Gender|الجنس|choice(ذكر/أنثى);GuardianPhone|هاتف ولي الأمر|phone;Photo|الصورة|image;Address|العنوان|long");
            var subject = b.T("Subjects", "المواد", "📚", "Name|اسم المادة|text*!;Hours|عدد الحصص|int");
            var att = b.T("Attendance", "الحضور والغياب", "🗓", "AttendanceDate|التاريخ|date*;Status|الحالة|choice(حاضر/غائب/متأخر/مستأذن)*;Notes|ملاحظات|text");
            var exam = b.T("ExamResults", "نتائج الاختبارات", "📝", "ExamName|الاختبار|text*;Score|الدرجة|dec*;MaxScore|الدرجة العظمى|dec;Percentage|النسبة|formula(IF([MaxScore] > 0, ROUND([Score] / [MaxScore] * 100, 1), 0))");
            b.R(cls, student); b.R(teacher, cls, del: ReferentialAction.SetNull); b.R(student, att, del: ReferentialAction.Cascade); b.R(student, exam, del: ReferentialAction.Cascade); b.R(subject, exam); b.R(teacher, subject, del: ReferentialAction.SetNull);
            b.Role("معلم", SystemPermission.Run, (att, Edit), (exam, Edit), (student, ViewOnly), (cls, ViewOnly), (subject, ViewOnly));
            return b.Done("لوحة المدرسة");
        } },
        new() { Id = "university", Name = "إدارة الجامعات", Category = "تعليم", Icon = "🎓", Color = "#3949AB", Description = "الكليات والأقسام والبرامج والطلاب والمقررات والتسجيل.", Build = () =>
        {
            var b = new B();
            var col = b.T("Colleges", "الكليات", "🏛", "Name|اسم الكلية|text*!;Dean|العميد|text");
            var dep = b.T("Departments", "الأقسام", "🏢", "Name|اسم القسم|text*;Head|رئيس القسم|text");
            var stu = b.T("Students", "الطلاب", "🎓", "StudentNo|الرقم الجامعي|text*!;Name|الاسم|text*;Email|البريد|email;Phone|الهاتف|phone;Level|المستوى|int;GPA|المعدل التراكمي|dec");
            var course = b.T("Courses", "المقررات", "📘", "Code|رمز المقرر|text*!;Name|اسم المقرر|text*;Credits|الساعات المعتمدة|int*");
            var enr = b.T("Enrollments", "التسجيل", "🧾", "Semester|الفصل|choice(الأول/الثاني/الصيفي)*;Year|العام|text*;Grade|الدرجة|choice(A+/A/B+/B/C+/C/D+/D/F)");
            b.R(col, dep); b.R(dep, stu); b.R(dep, course); b.R(stu, enr, del: ReferentialAction.Cascade); b.R(course, enr);
            return b.Done();
        } },
        new() { Id = "hr", Name = "إدارة الموظفين", Category = "موارد بشرية", Icon = "👥", Color = "#00897B", Description = "الموظفون والأقسام والإجازات والحضور والتقييم مع اعتماد الإجازات.", Build = () =>
        {
            var b = new B();
            var dep = b.T("Departments", "الأقسام", "🏢", "Name|اسم القسم|text*!;Manager|المدير|text");
            var emp = b.T("Employees", "الموظفون", "👤", "EmployeeNo|الرقم الوظيفي|auto(EMP-);Name|الاسم|text*;JobTitle|المسمى الوظيفي|text;Phone|الهاتف|phone;Email|البريد|email;HireDate|تاريخ التعيين|date;Salary|الراتب|secret;Status|الحالة|choice(على رأس العمل/إجازة/منتهية خدمته);Photo|الصورة|image");
            var leave = b.T("Leaves", "الإجازات", "🏖", "Type|نوع الإجازة|choice(سنوية/مرضية/اضطرارية/بدون راتب)*;FromDate|من تاريخ|date*;ToDate|إلى تاريخ|date*;Days|عدد الأيام|calc(DATEDIFF([FromDate], [ToDate]) + 1);Status|الحالة|choice(مقدمة/معتمدة/مرفوضة);Reason|السبب|long");
            var eval = b.T("Evaluations", "التقييمات", "⭐", "Period|الفترة|text*;Rating|التقييم|rating;Notes|ملاحظات|long");
            b.R(dep, emp, del: ReferentialAction.SetNull); b.R(emp, leave, del: ReferentialAction.Cascade); b.R(emp, eval, del: ReferentialAction.Cascade);
            b.Rule(leave, "منع تاريخ نهاية قبل البداية", ConditionNode.Expr("[ToDate] < [FromDate]"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ نهاية الإجازة يجب أن يكون بعد تاريخ البداية." });
            b.StatusWorkflow(leave, "Status", "مقدمة", "اعتماد الإجازات", "طلب إجازة جديد", "مسؤول الموارد البشرية");
            b.Role("مسؤول الموارد البشرية", SystemPermission.Run | SystemPermission.ManageTasks, (emp, TablePermission.All), (leave, TablePermission.All), (dep, TablePermission.All), (eval, TablePermission.All));
            return b.Done("لوحة الموارد البشرية");
        } },
        new() { Id = "company", Name = "إدارة الشركات", Category = "أعمال", Icon = "🏢", Color = "#546E7A", Description = "الفروع والإدارات والموظفون والعقود والوثائق الرسمية.", Build = () =>
        {
            var b = new B();
            var br = b.T("Branches", "الفروع", "📍", "Name|اسم الفرع|text*!;City|المدينة|text;Location|الموقع|geo;Phone|الهاتف|phone");
            var dept = b.T("Departments", "الإدارات", "🏢", "Name|اسم الإدارة|text*");
            var staff = b.T("Staff", "الموظفون", "👤", "Name|الاسم|text*;JobTitle|الوظيفة|text;Email|البريد|email;Phone|الهاتف|phone");
            var docs = b.T("OfficialDocuments", "الوثائق الرسمية", "📜", "Title|عنوان الوثيقة|text*;Type|النوع|choice(سجل تجاري/ترخيص/شهادة/عقد/أخرى);IssueDate|تاريخ الإصدار|date;ExpiryDate|تاريخ الانتهاء|date;File|الملف|file");
            b.R(br, dept); b.R(dept, staff, del: ReferentialAction.SetNull); b.R(br, docs, del: ReferentialAction.SetNull);
            b.D.Workflows.Add(new WorkflowDef { Name = "تنبيه انتهاء الوثائق", Trigger = new WorkflowTrigger { Type = WorkflowTriggerType.DateReached, TableId = docs.Id, FieldId = docs.Field("ExpiryDate")!.Id, OffsetMinutes = -30 * 1440 },
                Steps = [new WorkflowStep { Name = "إشعار", Type = WorkflowStepType.Notify, Params = { ["Title"] = "اقتراب انتهاء الوثيقة {Title}", ["Important"] = "true" } }] });
            return b.Done();
        } },
        new() { Id = "hospital", Name = "إدارة المستشفيات والعيادات", Category = "صحة", Icon = "🏥", Color = "#E53935", Description = "المرضى والأطباء والمواعيد والزيارات والوصفات والفواتير.", Build = () =>
        {
            var b = new B();
            var pat = b.T("Patients", "المرضى", "🧑‍⚕️", "FileNo|رقم الملف|auto(P-);Name|اسم المريض|text*;BirthDate|تاريخ الميلاد|date;Gender|الجنس|choice(ذكر/أنثى);Phone|الهاتف|phone;BloodType|فصيلة الدم|choice(A+/A-/B+/B-/AB+/AB-/O+/O-);Allergies|الحساسية|long;NationalId|رقم الهوية|secret");
            var doc = b.T("Doctors", "الأطباء", "👨‍⚕️", "Name|اسم الطبيب|text*;Specialty|التخصص|text*;Phone|الهاتف|phone");
            var appt = b.T("Appointments", "المواعيد", "📅", "AppointmentAt|موعد الزيارة|datetime*;Status|الحالة|choice(محجوز/حضر/ألغي/لم يحضر);Notes|ملاحظات|text");
            var visit = b.T("Visits", "الزيارات", "🩺", "VisitDate|التاريخ|date*;Complaint|الشكوى|long;Diagnosis|التشخيص|long;Prescription|الوصفة|long;Fee|الرسوم|money");
            b.R(pat, appt, del: ReferentialAction.Cascade); b.R(doc, appt); b.R(pat, visit, del: ReferentialAction.Cascade); b.R(doc, visit);
            b.Role("طبيب", SystemPermission.Run, (pat, Edit), (visit, Edit), (appt, Edit), (doc, ViewOnly));
            b.Role("استقبال", SystemPermission.Run, (pat, Edit), (appt, Edit), (doc, ViewOnly));
            return b.Done("لوحة العيادة");
        } },
        new() { Id = "projects", Name = "إدارة المشاريع", Category = "أعمال", Icon = "📐", Color = "#FB8C00", Description = "المشاريع والمراحل والمهام وأعضاء الفريق والتكاليف.", Build = () =>
        {
            var b = new B();
            var proj = b.T("Projects", "المشاريع", "📐", "Code|رمز المشروع|auto(PRJ-);Name|اسم المشروع|text*;Client|العميل|text;StartDate|تاريخ البدء|date;EndDate|تاريخ الانتهاء|date;Budget|الميزانية|money;Status|الحالة|choice(تخطيط/قيد التنفيذ/متوقف/مكتمل);Progress|نسبة الإنجاز|pct");
            var member = b.T("Members", "أعضاء الفريق", "👥", "Name|الاسم|text*;Role|الدور|text;Email|البريد|email");
            var task = b.T("ProjectTasks", "مهام المشروع", "☑", "Title|عنوان المهمة|text*;StartDate|البداية|date;DueDate|الاستحقاق|date;Priority|الأولوية|choice(منخفضة/متوسطة/عالية);Status|الحالة|choice(جديدة/قيد التنفيذ/مكتملة)");
            var cost = b.T("Costs", "التكاليف", "💰", "Item|البند|text*;Amount|المبلغ|money*;CostDate|التاريخ|date");
            b.R(proj, task, del: ReferentialAction.Cascade); b.R(member, task, del: ReferentialAction.SetNull); b.R(proj, cost, del: ReferentialAction.Cascade);
            return b.Done("لوحة المشاريع");
        } },
        new() { Id = "complaints", Name = "إدارة البلاغات والشكاوى", Category = "خدمات", Icon = "📣", Color = "#D81B60", Description = "استقبال البلاغات وتصنيفها وإسنادها ومتابعة حلها.", Build = () =>
        {
            var b = new B();
            var cat = b.T("ComplaintTypes", "أنواع البلاغات", "🏷", "Name|النوع|text*!;SlaDays|مدة المعالجة (أيام)|int");
            var c = b.T("Complaints", "البلاغات", "📣", "Number|رقم البلاغ|auto(C-);Title|العنوان|text*;Details|التفاصيل|long*;ReporterName|اسم المُبلّغ|text;ReporterPhone|هاتف المُبلّغ|phone;Priority|الأولوية|choice(منخفضة/متوسطة/عالية/عاجلة);Status|الحالة|choice(جديد/قيد المعالجة/محلول/مغلق)*;Location|الموقع|geo;Attachment|مرفق|file;Resolution|الحل|long");
            b.R(cat, c);
            b.Rule(c, "إخفاء الحل للبلاغ الجديد", ConditionNode.Compare("Status", CompareOp.Equals, "جديد"), new RuleEffect { Type = RuleEffectType.Hide, Target = c.Field("Resolution")!.Id });
            b.Rule(c, "إلزام الحل عند الإغلاق", ConditionNode.Any(ConditionNode.Compare("Status", CompareOp.Equals, "محلول"), ConditionNode.Compare("Status", CompareOp.Equals, "مغلق")), new RuleEffect { Type = RuleEffectType.SetRequired, Target = c.Field("Resolution")!.Id });
            b.NotifyRule(c, "تنبيه البلاغات العاجلة", ConditionNode.Compare("Priority", CompareOp.Equals, "عاجلة"), "بلاغ عاجل: {Title}");
            return b.Done("لوحة البلاغات");
        } },
        new() { Id = "archive", Name = "الأرشفة الإلكترونية", Category = "وثائق", Icon = "🗄", Color = "#6D4C41", Description = "تصنيف الوثائق وحفظها وفهرستها والبحث فيها.", Build = () =>
        {
            var b = new B();
            var cls = b.T("DocumentClasses", "تصنيفات الوثائق", "🗂", "Name|التصنيف|text*!;RetentionYears|مدة الحفظ (سنوات)|int");
            var docs = b.T("Documents", "الوثائق", "📄", "Number|رقم الأرشفة|auto(ARC-);Title|العنوان|text*;DocDate|تاريخ الوثيقة|date;Keywords|كلمات مفتاحية|text;Confidentiality|السرية|choice(عام/داخلي/سري/سري جداً);File|الملف|file;Barcode|الباركود|barcode;Summary|الملخص|long");
            b.R(cls, docs);
            return b.Done();
        } },
        new() { Id = "correspondence", Name = "إدارة المراسلات", Category = "وثائق", Icon = "✉", Color = "#5E35B1", Description = "الصادر والوارد والجهات والإحالات ومتابعة الردود.", Build = () =>
        {
            var b = new B();
            var party = b.T("Parties", "الجهات", "🏛", "Name|اسم الجهة|text*!;Type|النوع|choice(حكومية/خاصة/أفراد);Contact|جهة الاتصال|text;Email|البريد|email");
            var inc = b.T("Incoming", "الوارد", "📥", "Number|رقم الوارد|auto(IN-);Subject|الموضوع|text*;ReceivedDate|تاريخ الورود|date*;Priority|الأهمية|choice(عادي/مهم/عاجل);Status|الحالة|choice(جديد/محال/تم الرد/محفوظ);File|المرفق|file");
            var outg = b.T("Outgoing", "الصادر", "📤", "Number|رقم الصادر|auto(OUT-);Subject|الموضوع|text*;SentDate|تاريخ الإرسال|date*;File|المرفق|file;Signature|التوقيع|sign");
            b.R(party, inc); b.R(party, outg); b.R(inc, outg, del: ReferentialAction.SetNull);
            return b.Done();
        } },
        new() { Id = "realestate", Name = "إدارة العقارات والأملاك", Category = "عقارات", Icon = "🏘", Color = "#7CB342", Description = "العقارات والوحدات والمستأجرون والعقود والدفعات.", Build = () =>
        {
            var b = new B();
            var prop = b.T("Properties", "العقارات", "🏘", "Name|اسم العقار|text*;Type|النوع|choice(عمارة/فيلا/أرض/محل/مستودع);Address|العنوان|long;Location|الموقع|geo;Photo|الصورة|image");
            var unit = b.T("Units", "الوحدات", "🚪", "UnitNo|رقم الوحدة|text*;Area|المساحة م²|dec;Rooms|عدد الغرف|int;Status|الحالة|choice(شاغرة/مؤجرة/صيانة);MonthlyRent|الإيجار الشهري|money");
            var ten = b.T("Tenants", "المستأجرون", "🧑", "Name|الاسم|text*;Phone|الهاتف|phone*;NationalId|رقم الهوية|secret;Email|البريد|email");
            var con = b.T("Leases", "العقود", "📃", "Number|رقم العقد|auto(L-);StartDate|البداية|date*;EndDate|النهاية|date*;Rent|قيمة الإيجار|money*;File|نسخة العقد|file");
            var pay = b.T("Payments", "الدفعات", "💵", "Amount|المبلغ|money*;PayDate|تاريخ الدفع|date*;Method|الطريقة|choice(نقداً/تحويل/شيك)");
            b.R(prop, unit, del: ReferentialAction.Cascade); b.R(unit, con); b.R(ten, con); b.R(con, pay, del: ReferentialAction.Cascade);
            return b.Done();
        } },
        new() { Id = "library", Name = "إدارة المكتبات", Category = "تعليم", Icon = "📚", Color = "#8E24AA", Description = "الكتب والمؤلفون والأعضاء والإعارة والإرجاع.", Build = () =>
        {
            var b = new B();
            var author = b.T("Authors", "المؤلفون", "✍", "Name|اسم المؤلف|text*;Country|البلد|text");
            var book = b.T("Books", "الكتب", "📕", "Title|العنوان|text*;ISBN|ردمك|barcode!;Publisher|الناشر|text;Year|سنة النشر|int;Copies|عدد النسخ|int;Shelf|الرف|text;Cover|الغلاف|image");
            var member = b.T("Members", "الأعضاء", "🪪", "MemberNo|رقم العضوية|auto(M-);Name|الاسم|text*;Phone|الهاتف|phone;Email|البريد|email");
            var loan = b.T("Loans", "الإعارات", "🔄", "LoanDate|تاريخ الإعارة|date*;DueDate|تاريخ الاستحقاق|date*;ReturnDate|تاريخ الإرجاع|date;Status|الحالة|choice(معار/مُرجع/متأخر)");
            b.R(author, book, RelationType.ManyToMany); b.R(book, loan); b.R(member, loan);
            return b.Done();
        } },
        new() { Id = "sales", Name = "إدارة المبيعات", Category = "تجارة", Icon = "🧾", Color = "#F4511E", Description = "العملاء والمنتجات والفواتير وبنودها والتحصيل.", Build = () =>
        {
            var b = new B();
            var cust = b.T("Customers", "العملاء", "🧑‍💼", "Name|اسم العميل|text*;Phone|الهاتف|phone;Email|البريد|email;City|المدينة|text");
            var prod = b.T("Products", "المنتجات", "📦", "Name|اسم المنتج|text*;Barcode|الباركود|barcode!;Price|السعر|money*");
            var inv = b.T("Invoices", "الفواتير", "🧾", "Number|رقم الفاتورة|auto(INV-);InvoiceDate|التاريخ|date*;Status|الحالة|choice(مسودة/مصدرة/مدفوعة/ملغاة);Discount|الخصم|money;Total|الإجمالي|money;Notes|ملاحظات|long");
            var line = b.T("InvoiceLines", "بنود الفواتير", "≡", "Quantity|الكمية|dec*;UnitPrice|سعر الوحدة|money*;LineTotal|الإجمالي|calc([Quantity] * [UnitPrice])");
            b.R(cust, inv); b.R(inv, line, del: ReferentialAction.Cascade); b.R(prod, line);
            b.Role("مندوب مبيعات", SystemPermission.Run, (cust, Edit), (inv, Edit), (line, Edit), (prod, ViewOnly));
            return b.Done("لوحة المبيعات");
        } },
        new() { Id = "purchases", Name = "إدارة المشتريات", Category = "تجارة", Icon = "🛒", Color = "#00ACC1", Description = "الموردون وطلبات الشراء وأوامر الشراء والاستلام مع الاعتماد.", Build = () =>
        {
            var b = new B();
            var sup = b.T("Suppliers", "الموردون", "🚚", "Name|اسم المورد|text*;Phone|الهاتف|phone;Email|البريد|email;Rating|التقييم|rating");
            var req = b.T("PurchaseRequests", "طلبات الشراء", "📝", "Number|رقم الطلب|auto(PR-);Item|الصنف المطلوب|text*;Quantity|الكمية|int*;EstimatedCost|التكلفة التقديرية|money;Status|الحالة|choice(مسودة/مقدم/معتمد/مرفوض)*;Justification|المبرر|long");
            var po = b.T("PurchaseOrders", "أوامر الشراء", "📑", "Number|رقم الأمر|auto(PO-);OrderDate|التاريخ|date*;Amount|المبلغ|money*;Status|الحالة|choice(مصدر/مستلم جزئياً/مستلم/ملغى)");
            b.R(sup, po); b.R(req, po, del: ReferentialAction.SetNull);
            b.StatusWorkflow(req, "Status", "مقدم", "اعتماد طلبات الشراء", "طلب شراء بحاجة للاعتماد: {Item}", "مسؤول النظام");
            return b.Done();
        } },
        new() { Id = "assets", Name = "إدارة الأصول", Category = "عمليات", Icon = "🖥", Color = "#039BE5", Description = "الأصول وتصنيفاتها ومواقعها والعهد والإهلاك.", Build = () =>
        {
            var b = new B();
            var cat = b.T("AssetCategories", "تصنيفات الأصول", "🗂", "Name|التصنيف|text*!;UsefulLifeYears|العمر الإنتاجي (سنوات)|int");
            var asset = b.T("Assets", "الأصول", "🖥", "Tag|رقم الأصل|auto(AST-);Name|اسم الأصل|text*;SerialNo|الرقم التسلسلي|barcode;PurchaseDate|تاريخ الشراء|date;Cost|التكلفة|money;Location|الموقع|text;Status|الحالة|choice(في الخدمة/صيانة/مستبعد);Photo|الصورة|image;QR|رمز QR|qr");
            var custody = b.T("Custodies", "العهد", "🤝", "Holder|المستلم|text*;FromDate|من تاريخ|date*;ToDate|إلى تاريخ|date;Signature|توقيع المستلم|sign");
            b.R(cat, asset); b.R(asset, custody, del: ReferentialAction.Cascade);
            return b.Done();
        } },
        new() { Id = "maintenance", Name = "إدارة الصيانة", Category = "عمليات", Icon = "🛠", Color = "#FDD835", Description = "طلبات الصيانة والفنيون وأوامر العمل والقطع والصيانة الوقائية.", Build = () =>
        {
            var b = new B();
            var tech = b.T("Technicians", "الفنيون", "🧑‍🔧", "Name|الاسم|text*;Specialty|التخصص|choice(كهرباء/سباكة/تكييف/ميكانيكا/عام);Phone|الهاتف|phone");
            var req = b.T("MaintenanceRequests", "طلبات الصيانة", "🛠", "Number|رقم الطلب|auto(MR-);Title|العنوان|text*;Location|الموقع|text;Priority|الأولوية|choice(منخفضة/متوسطة/عالية/طارئة);Status|الحالة|choice(جديد/مُسند/قيد التنفيذ/منجز)*;RequestedAt|تاريخ الطلب|datetime;Photo|صورة|image");
            var wo = b.T("WorkOrders", "أوامر العمل", "📋", "Description|وصف العمل|long*;StartAt|البدء|datetime;EndAt|الانتهاء|datetime;LaborHours|ساعات العمل|dec;Cost|التكلفة|money");
            b.R(req, wo, del: ReferentialAction.Cascade); b.R(tech, wo);
            b.NotifyRule(req, "تنبيه الطلبات الطارئة", ConditionNode.Compare("Priority", CompareOp.Equals, "طارئة"), "طلب صيانة طارئ: {Title}");
            return b.Done();
        } },
        new() { Id = "association", Name = "إدارة الجمعيات والمنظمات", Category = "مجتمع", Icon = "🤲", Color = "#26A69A", Description = "الأعضاء والاشتراكات والمستفيدون والمساعدات والمتطوعون.", Build = () =>
        {
            var b = new B();
            var mem = b.T("Members", "الأعضاء", "🪪", "MemberNo|رقم العضوية|auto(M-);Name|الاسم|text*;Phone|الهاتف|phone;JoinDate|تاريخ الانضمام|date;Type|نوع العضوية|choice(عامل/منتسب/فخري)");
            var sub = b.T("Subscriptions", "الاشتراكات", "💳", "Year|السنة|int*;Amount|المبلغ|money*;PaidDate|تاريخ السداد|date");
            var ben = b.T("Beneficiaries", "المستفيدون", "🧑‍🤝‍🧑", "Name|الاسم|text*;FamilySize|عدد أفراد الأسرة|int;Phone|الهاتف|phone;Address|العنوان|long;NationalId|رقم الهوية|secret");
            var aid = b.T("Aids", "المساعدات", "🎁", "Type|نوع المساعدة|choice(غذائية/مالية/صحية/تعليمية)*;Amount|القيمة|money;AidDate|التاريخ|date*");
            var vol = b.T("Volunteers", "المتطوعون", "🙋", "Name|الاسم|text*;Skills|المهارات|multi(تنظيم/تصوير/تدريس/طبي/تقني);Phone|الهاتف|phone");
            b.R(mem, sub, del: ReferentialAction.Cascade); b.R(ben, aid, del: ReferentialAction.Cascade);
            _ = vol;
            return b.Done();
        } },
        new() { Id = "crm", Name = "إدارة العملاء والعلاقات", Category = "أعمال", Icon = "🤝", Color = "#1E88E5", Description = "العملاء وجهات الاتصال والفرص البيعية والمتابعات.", Build = () =>
        {
            var b = new B();
            var acc = b.T("Accounts", "العملاء", "🏢", "Name|اسم العميل|text*;Industry|القطاع|text;Phone|الهاتف|phone;Website|الموقع|url;Rating|التصنيف|rating");
            var contact = b.T("Contacts", "جهات الاتصال", "📇", "Name|الاسم|text*;JobTitle|المسمى|text;Email|البريد|email;Phone|الهاتف|phone");
            var opp = b.T("Opportunities", "الفرص", "💡", "Title|عنوان الفرصة|text*;Value|القيمة المتوقعة|money;Stage|المرحلة|choice(اكتشاف/عرض سعر/تفاوض/مكسوبة/خاسرة)*;CloseDate|تاريخ الإغلاق المتوقع|date;Probability|الاحتمالية|pct");
            var act = b.T("Activities", "المتابعات", "📞", "Type|النوع|choice(اتصال/اجتماع/بريد/زيارة)*;ActivityAt|الموعد|datetime*;Summary|الملخص|long");
            b.R(acc, contact, del: ReferentialAction.Cascade); b.R(acc, opp, del: ReferentialAction.Cascade); b.R(opp, act, del: ReferentialAction.Cascade);
            return b.Done("لوحة العملاء");
        } },
        new() { Id = "tasks", Name = "إدارة المهام", Category = "إنتاجية", Icon = "✅", Color = "#9CCC65", Description = "قوائم المهام والتصنيفات والأولويات والمتابعة.", Build = () =>
        {
            var b = new B();
            var list = b.T("TaskLists", "القوائم", "🗒", "Name|اسم القائمة|text*!;Color|اللون|color");
            var t = b.T("Tasks", "المهام", "✅", "Title|المهمة|text*;Details|التفاصيل|long;DueDate|تاريخ الاستحقاق|date;Priority|الأولوية|choice(منخفضة/متوسطة/عالية);Status|الحالة|choice(جديدة/قيد التنفيذ/مكتملة)*;Tags|الوسوم|multi(عمل/شخصي/عاجل/متابعة);Estimate|المدة المقدرة|duration");
            b.R(list, t, del: ReferentialAction.Cascade);
            return b.Done("لوحة المهام");
        } },
    ];

    public static TemplateInfo? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}
