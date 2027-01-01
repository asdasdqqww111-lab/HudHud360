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
        // ---- enrichment wrappers (shared with the custom templates via TemplateEnrichment) ----
        public QueryDef Qry(TableDef t, string name, string columns, ConditionNode? filter = null, string? sort = null, bool distinct = false, string? description = null) =>
            TemplateEnrichment.AddQuery(D, t, name, columns, filter, sort, distinct, description);
        public QueryDef QryGroup(TableDef t, string name, string groupField, string? aggField, QueryAggregate agg, string aggCaption, ConditionNode? filter = null, bool descending = false) =>
            TemplateEnrichment.AddGroupQuery(D, t, name, groupField, aggField, agg, aggCaption, filter, descending);
        public void Rpt(TableDef t, string name, string title, string columns, ConditionNode? filter = null, string? sort = null, string? group = null, bool landscape = false, params string[] totals) =>
            TemplateEnrichment.AddReport(D, t, name, title, columns, filter, sort, group, landscape, totals);
        public void DateWf(TableDef t, string field, int offsetMinutes, string name, string title, string? body = null) =>
            TemplateEnrichment.AddDateWorkflow(D, t, field, offsetMinutes, name, title, body);
        public void CreatedWf(TableDef t, string name, string title, string? body = null) =>
            TemplateEnrichment.AddCreatedWorkflow(D, t, name, title, body);
        public void Manager(string name, params TableDef[] tables) =>
            TemplateEnrichment.AddManagerRole(Roles, name, tables);
        public void Viewer(string name, params TableDef[] tables) =>
            TemplateEnrichment.AddViewerRole(Roles, name, tables);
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
            b.Manager("مدير النظام", cls, teacher, student, subject, att, exam);
            b.Viewer("مراقب", cls, teacher, student, subject, att, exam);
            b.Rule(exam, "منع درجة أكبر من الدرجة العظمى", ConditionNode.All(ConditionNode.Compare("MaxScore", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[Score] > [MaxScore]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الدرجة لا يمكن أن تتجاوز الدرجة العظمى." });
            b.Rule(exam, "منع الدرجة السالبة", ConditionNode.Compare("Score", CompareOp.LessThan, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الدرجة لا يمكن أن تكون سالبة." });
            b.NotifyRule(att, "تنبيه الغياب", ConditionNode.Compare("Status", CompareOp.Equals, "غائب"), "تنبيه غياب: الطالب {StudentsId} بتاريخ {AttendanceDate}");
            b.Qry(student, "كشف الطلاب", "Number,Name,Gender,GuardianPhone,ClassesId", sort: "Name");
            b.Qry(att, "سجل الحضور والغياب", "AttendanceDate,Status,StudentsId,Notes", sort: "-AttendanceDate");
            b.Qry(att, "الغياب المسجل", "AttendanceDate,StudentsId,Notes", ConditionNode.Compare("Status", CompareOp.Equals, "غائب"), "-AttendanceDate");
            b.Qry(exam, "نتائج الاختبارات", "ExamName,Score,MaxScore,StudentsId,SubjectsId", sort: "-Score");
            b.QryGroup(att, "الحضور حسب الحالة", "Status", null, QueryAggregate.Count, "عدد السجلات");
            b.QryGroup(exam, "متوسط الدرجة حسب الاختبار", "ExamName", "Score", QueryAggregate.Average, "متوسط الدرجة");
            b.Rpt(exam, "RptResultsSummary", "ملخص النتائج حسب الاختبار", "ExamName,Score,MaxScore,Percentage,StudentsId,SubjectsId", null, "-Percentage", "ExamName", true, "Score", "MaxScore");
            b.StatusWorkflow(att, "Status", "غائب", "متابعة الغياب", "تسجيل غياب: الطالب {StudentsId} بتاريخ {AttendanceDate}");
            b.CreatedWf(exam, "إشعار نتيجة جديدة", "سُجلت نتيجة «{ExamName}» للطالب {StudentsId}");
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
            b.R(col, dep); b.R(dep, stu); b.R(dep, course); b.R(stu, enr, del: ReferentialAction.Cascade); b.Manager("مدير النظام", col, dep, stu, course, enr);
            b.Role("مسجل الطلاب", SystemPermission.Run | SystemPermission.ManageTasks, (stu, Edit), (enr, Edit), (course, ViewOnly), (dep, ViewOnly), (col, ViewOnly));
            b.Viewer("مشاهد", col, dep, stu, course, enr);
            b.Rule(stu, "منع مستوى سالب", ConditionNode.Compare("Level", CompareOp.LessThan, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "المستوى الدراسي لا يمكن أن يكون سالباً." });
            b.Rule(course, "منع ساعات معتمدة غير موجبة", ConditionNode.Compare("Credits", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الساعات المعتمدة يجب أن تكون أكبر من الصفر." });
            b.NotifyRule(enr, "تنبيه الرسوب", ConditionNode.Compare("Grade", CompareOp.Equals, "F"), "تنبيه: تقدير منخفض (F) للطالب {StudentsId} في المقرر {CoursesId}");
            b.Qry(stu, "كشف الطلاب الجامعيين", "StudentNo,Name,Email,Level,GPA,DepartmentsId", sort: "Name");
            b.Qry(stu, "الطلاب المتفوقون", "StudentNo,Name,Level,GPA,DepartmentsId", ConditionNode.Compare("GPA", CompareOp.GreaterOrEqual, "3"), "-GPA");
            b.Qry(enr, "تسجيلات الطلاب", "Semester,Year,Grade,StudentsId,CoursesId", sort: "Year");
            b.Qry(course, "دليل المقررات", "Code,Name,Credits,DepartmentsId", sort: "Code");
            b.QryGroup(enr, "التسجيلات حسب التقدير", "Grade", null, QueryAggregate.Count, "عدد التسجيلات");
            b.QryGroup(stu, "متوسط المعدل حسب المستوى", "Level", "GPA", QueryAggregate.Average, "متوسط المعدل");
            b.Rpt(enr, "RptEnrollmentsByGrade", "التسجيلات حسب التقدير", "Grade,Semester,Year,StudentsId,CoursesId", null, "Year", "Grade", true);
            b.CreatedWf(enr, "إشعار تسجيل جديد", "سُجل طالب جديد: {StudentsId} في المقرر {CoursesId}");
            b.StatusWorkflow(enr, "Grade", "F", "متابعة حالات الرسوب", "تنبيه رسوب: الطالب {StudentsId} في المقرر {CoursesId}");
            b.R(course, enr);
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
            b.Manager("مدير النظام", dep, emp, leave, eval);
            b.Viewer("قراءة فقط", dep, emp, leave, eval);
            b.NotifyRule(leave, "إشعار اعتماد إجازة", ConditionNode.Compare("Status", CompareOp.Equals, "معتمدة"), "اعتُمدت إجازة {Type} من {FromDate} إلى {ToDate}");
            b.NotifyRule(emp, "تنبيه انتهاء الخدمة", ConditionNode.Compare("Status", CompareOp.Equals, "منتهية خدمته"), "انتهت خدمة الموظف {Name}");
            b.Qry(emp, "الموظفون على رأس العمل", "EmployeeNo,Name,JobTitle,DepartmentsId,Phone,HireDate", ConditionNode.Compare("Status", CompareOp.Equals, "على رأس العمل"), "Name");
            b.Qry(leave, "طلبات إجازة بانتظار الاعتماد", "Type,FromDate,ToDate,Days,EmployeesId", ConditionNode.Compare("Status", CompareOp.Equals, "مقدمة"), "FromDate");
            b.Qry(leave, "سجل الإجازات", "Type,FromDate,ToDate,Days,Status,EmployeesId", sort: "-FromDate");
            b.Qry(eval, "تقييمات الموظفين", "Period,Rating,EmployeesId,Notes", sort: "Period");
            b.QryGroup(leave, "الإجازات حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الطلبات");
            b.QryGroup(leave, "أيام الإجازة حسب النوع", "Type", "Days", QueryAggregate.Sum, "إجمالي الأيام");
            b.Rpt(leave, "RptLeavesSummary", "ملخص الإجازات حسب الحالة", "Status,Type,FromDate,ToDate,Days,EmployeesId", null, "FromDate", "Status", true, "Days");
            b.CreatedWf(eval, "إشعار تقييم جديد", "سُجل تقييم جديد للموظف {EmployeesId} عن فترة {Period}");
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
                
            b.Manager("مدير النظام", br, dept, staff, docs);
            b.Role("مسؤول الوثائق", SystemPermission.Run | SystemPermission.ManageTasks, (docs, Edit), (dept, ViewOnly), (staff, ViewOnly), (br, ViewOnly));
            b.Viewer("مشاهد", br, dept, staff, docs);
            b.Rule(docs, "منع انتهاء قبل الإصدار", ConditionNode.All(ConditionNode.Compare("ExpiryDate", CompareOp.IsNotEmpty, null), ConditionNode.Compare("IssueDate", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[ExpiryDate] < [IssueDate]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ انتهاء الوثيقة يجب أن يكون بعد تاريخ إصدارها." });
            b.NotifyRule(docs, "تنبيه وثيقة بسجل انتهاء", ConditionNode.Compare("ExpiryDate", CompareOp.IsNotEmpty, null), "وثيقة «{Title}» تنتهي بتاريخ {ExpiryDate}");
            b.Qry(staff, "كشف الموظفين", "Name,JobTitle,Email,Phone,DepartmentsId", sort: "Name");
            b.Qry(docs, "الوثائق الرسمية", "Title,Type,IssueDate,ExpiryDate,BranchesId", sort: "ExpiryDate");
            b.Qry(dept, "الإدارات", "Name,BranchesId", sort: "Name");
            b.QryGroup(docs, "الوثائق حسب النوع", "Type", null, QueryAggregate.Count, "عدد الوثائق");
            b.Rpt(docs, "RptExpiringDocuments", "الوثائق حسب الفرع", "BranchesId,Title,Type,IssueDate,ExpiryDate", null, "ExpiryDate", "BranchesId", true);
            b.CreatedWf(docs, "إشعار وثيقة جديدة", "أُضيفت وثيقة رسمية جديدة: {Title}");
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
            b.Manager("مدير المنشأة", pat, doc, appt, visit);
            b.Viewer("مراجع", pat, doc, appt, visit);
            b.Rule(visit, "منع رسوم سالبة", ConditionNode.Compare("Fee", CompareOp.LessThan, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "رسوم الزيارة لا يمكن أن تكون سالبة." });
            b.Rule(visit, "التشخيص مطلوب عند كتابة الوصفة", ConditionNode.Compare("Prescription", CompareOp.IsNotEmpty, null), new RuleEffect { Type = RuleEffectType.SetRequired, Target = visit.Field("Diagnosis")!.Id });
            b.NotifyRule(appt, "تنبيه عدم الحضور", ConditionNode.Compare("Status", CompareOp.Equals, "لم يحضر"), "لم يحضر المريض {PatientsId} في موعد {AppointmentAt}");
            b.Qry(pat, "كشف المرضى", "FileNo,Name,BirthDate,Gender,Phone,BloodType", sort: "Name");
            b.Qry(appt, "المواعيد المحجوزة", "AppointmentAt,Status,PatientsId,DoctorsId,Notes", ConditionNode.Compare("Status", CompareOp.Equals, "محجوز"), "AppointmentAt");
            b.Qry(visit, "الزيارات والوصفات", "VisitDate,Complaint,Diagnosis,Prescription,Fee,PatientsId,DoctorsId", sort: "-VisitDate");
            b.QryGroup(appt, "المواعيد حسب الحالة", "Status", null, QueryAggregate.Count, "عدد المواعيد");
            b.QryGroup(visit, "إيرادات الزيارات حسب الطبيب", "DoctorsId", "Fee", QueryAggregate.Sum, "إجمالي الرسوم");
            b.Rpt(visit, "RptVisitsByDoctor", "الزيارات حسب الطبيب", "DoctorsId,VisitDate,Diagnosis,Fee,PatientsId", null, "-VisitDate", "DoctorsId", true, "Fee");
            b.StatusWorkflow(appt, "Status", "حضر", "تنبيه حضور مريض", "حضر المريض {PatientsId} في موعد {AppointmentAt}");
            b.CreatedWf(visit, "إشعار زيارة جديدة", "سُجلت زيارة للمريض {PatientsId} بتاريخ {VisitDate}");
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
            b.Manager("مدير المشاريع", proj, member, task, cost);
            b.Role("عضو فريق", SystemPermission.Run | SystemPermission.ManageTasks, (task, Edit), (cost, Edit), (member, Edit), (proj, ViewOnly));
            b.Viewer("عميل / مشاهد", proj, task);
            b.Rule(proj, "منع نهاية قبل البداية", ConditionNode.All(ConditionNode.Compare("EndDate", CompareOp.IsNotEmpty, null), ConditionNode.Compare("StartDate", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[EndDate] < [StartDate]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ نهاية المشروع يجب أن يكون بعد تاريخ البدء." });
            b.Rule(task, "منع استحقاق قبل البداية", ConditionNode.All(ConditionNode.Compare("DueDate", CompareOp.IsNotEmpty, null), ConditionNode.Compare("StartDate", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[DueDate] < [StartDate]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ استحقاق المهمة يجب أن يكون بعد تاريخ البداية." });
            b.Rule(task, "تاريخ الاستحقاق مطلوب للمهمة العالية", ConditionNode.Compare("Priority", CompareOp.Equals, "عالية"), new RuleEffect { Type = RuleEffectType.SetRequired, Target = task.Field("DueDate")!.Id });
            b.NotifyRule(task, "تنبيه مهمة عالية الأولوية", ConditionNode.Compare("Priority", CompareOp.Equals, "عالية"), "مهمة عالية الأولوية: {Title}");
            b.Qry(proj, "كشف المشاريع", "Code,Name,Client,StartDate,EndDate,Budget,Status,Progress", sort: "Name");
            b.Qry(task, "مهام المشاريع", "Title,StartDate,DueDate,Priority,Status,ProjectsId,MembersId", sort: "DueDate");
            b.Qry(task, "مهام قيد التنفيذ", "Title,DueDate,Priority,ProjectsId,MembersId", ConditionNode.Compare("Status", CompareOp.Equals, "قيد التنفيذ"), "DueDate");
            b.Qry(cost, "تكاليف المشاريع", "Item,Amount,CostDate,ProjectsId", sort: "-CostDate");
            b.QryGroup(task, "المهام حسب الحالة", "Status", null, QueryAggregate.Count, "عدد المهام");
            b.QryGroup(cost, "تكاليف المشاريع حسب المشروع", "ProjectsId", "Amount", QueryAggregate.Sum, "إجمالي التكلفة");
            b.Rpt(cost, "RptProjectCosts", "تكاليف المشاريع حسب المشروع", "ProjectsId,Item,Amount,CostDate", null, "-CostDate", "ProjectsId", true, "Amount");
            b.StatusWorkflow(task, "Status", "مكتملة", "تنبيه اكتمال مهمة", "اكتملت مهمة «{Title}» في المشروع {ProjectsId}");
            b.DateWf(task, "DueDate", -1440, "تذكير باقتراب استحقاق", "تستحق غداً مهمة «{Title}» في المشروع {ProjectsId}");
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
            b.Manager("مدير البلاغات", cat, c);
            b.Role("موظف استقبال", SystemPermission.Run | SystemPermission.ManageTasks, (c, Edit), (cat, ViewOnly));
            b.Viewer("مشاهد", cat, c);
            b.NotifyRule(c, "تنبيه حل البلاغ", ConditionNode.Compare("Status", CompareOp.Equals, "محلول"), "حُلّ البلاغ {Number}: {Title}");
            b.Qry(c, "كشف البلاغات", "Number,Title,Priority,Status,ReporterName,ReporterPhone,ComplaintTypesId", sort: "-Number");
            b.Qry(c, "بلاغات جديدة", "Number,Title,Priority,ReporterName,ReporterPhone,ComplaintTypesId", ConditionNode.Compare("Status", CompareOp.Equals, "جديد"), "-Number");
            b.Qry(c, "بلاغات عاجلة", "Number,Title,Status,ReporterName,ReporterPhone", ConditionNode.Compare("Priority", CompareOp.Equals, "عاجلة"), "-Number");
            b.QryGroup(c, "البلاغات حسب الحالة", "Status", null, QueryAggregate.Count, "عدد البلاغات");
            b.QryGroup(c, "البلاغات حسب الأولوية", "Priority", null, QueryAggregate.Count, "عدد البلاغات");
            b.Rpt(c, "RptComplaintsByStatus", "البلاغات حسب الحالة", "Status,Number,Title,Priority,ReporterName", null, "-Number", "Status", true);
            b.CreatedWf(c, "إشعار بلاغ جديد", "وصل بلاغ جديد {Number}: {Title}");
            return b.Done("لوحة البلاغات");
        } },
        new() { Id = "archive", Name = "الأرشفة الإلكترونية", Category = "وثائق", Icon = "🗄", Color = "#6D4C41", Description = "تصنيف الوثائق وحفظها وفهرستها والبحث فيها.", Build = () =>
        {
            var b = new B();
            var cls = b.T("DocumentClasses", "تصنيفات الوثائق", "🗂", "Name|التصنيف|text*!;RetentionYears|مدة الحفظ (سنوات)|int");
            var docs = b.T("Documents", "الوثائق", "📄", "Number|رقم الأرشفة|auto(ARC-);Title|العنوان|text*;DocDate|تاريخ الوثيقة|date;Keywords|كلمات مفتاحية|text;Confidentiality|السرية|choice(عام/داخلي/سري/سري جداً);File|الملف|file;Barcode|الباركود|barcode;Summary|الملخص|long");
            
            b.Manager("مدير الأرشفة", cls, docs);
            b.Role("أمين أرشفة", SystemPermission.Run | SystemPermission.ManageTasks, (docs, Edit), (cls, ViewOnly));
            b.Viewer("باحث", cls, docs);
            b.NotifyRule(docs, "تنبيه وثيقة سرية جداً", ConditionNode.Compare("Confidentiality", CompareOp.Equals, "سري جداً"), "وثيقة سرية جداً: {Title}");
            b.Rule(docs, "الملف مطلوب للوثيقة السرية جداً", ConditionNode.Compare("Confidentiality", CompareOp.Equals, "سري جداً"), new RuleEffect { Type = RuleEffectType.SetRequired, Target = docs.Field("File")!.Id });
            b.Qry(docs, "فهرس الوثائق", "Number,Title,DocDate,Confidentiality,Keywords,DocumentClassesId", sort: "-DocDate");
            b.Qry(docs, "وثائق سرية", "Number,Title,DocDate,Confidentiality,DocumentClassesId", ConditionNode.Any(ConditionNode.Compare("Confidentiality", CompareOp.Equals, "سري"), ConditionNode.Compare("Confidentiality", CompareOp.Equals, "سري جداً")), "-DocDate");
            b.Qry(cls, "تصنيفات الوثائق", "Name,RetentionYears", sort: "Name");
            b.QryGroup(docs, "الوثائق حسب السرية", "Confidentiality", null, QueryAggregate.Count, "عدد الوثائق");
            b.QryGroup(docs, "الوثائق حسب التصنيف", "DocumentClassesId", null, QueryAggregate.Count, "عدد الوثائق");
            b.Rpt(docs, "RptDocumentsByClass", "الوثائق حسب التصنيف", "DocumentClassesId,Number,Title,DocDate,Confidentiality", null, "-DocDate", "DocumentClassesId", true);
            b.CreatedWf(docs, "إشعار أرشفة جديدة", "أُرشفت وثيقة جديدة {Number}: {Title}");
            b.R(cls, docs);
            return b.Done();
        } },
        new() { Id = "correspondence", Name = "إدارة المراسلات", Category = "وثائق", Icon = "✉", Color = "#5E35B1", Description = "الصادر والوارد والجهات والإحالات ومتابعة الردود.", Build = () =>
        {
            var b = new B();
            var party = b.T("Parties", "الجهات", "🏛", "Name|اسم الجهة|text*!;Type|النوع|choice(حكومية/خاصة/أفراد);Contact|جهة الاتصال|text;Email|البريد|email");
            var inc = b.T("Incoming", "الوارد", "📥", "Number|رقم الوارد|auto(IN-);Subject|الموضوع|text*;ReceivedDate|تاريخ الورود|date*;Priority|الأهمية|choice(عادي/مهم/عاجل);Status|الحالة|choice(جديد/محال/تم الرد/محفوظ);File|المرفق|file");
            var outg = b.T("Outgoing", "الصادر", "📤", "Number|رقم الصادر|auto(OUT-);Subject|الموضوع|text*;SentDate|تاريخ الإرسال|date*;File|المرفق|file;Signature|التوقيع|sign");
            b.R(party, inc); b.R(party, outg); 
            b.Manager("مدير المراسلات", party, inc, outg);
            b.Role("أمين مراسلات", SystemPermission.Run | SystemPermission.ManageTasks, (inc, Edit), (outg, Edit), (party, ViewOnly));
            b.Viewer("مشاهد", party, inc, outg);
            b.NotifyRule(inc, "تنبيه وارد عاجل", ConditionNode.Compare("Priority", CompareOp.Equals, "عاجل"), "وارد عاجل {Number}: {Subject}");
            b.Rule(outg, "التوقيع مطلوب عند الإرسال", ConditionNode.Compare("SentDate", CompareOp.IsNotEmpty, null), new RuleEffect { Type = RuleEffectType.SetRequired, Target = outg.Field("Signature")!.Id });
            b.Qry(inc, "سجل الوارد", "Number,Subject,ReceivedDate,Priority,Status,PartiesId", sort: "-ReceivedDate");
            b.Qry(outg, "سجل الصادر", "Number,Subject,SentDate,PartiesId", sort: "-SentDate");
            b.Qry(inc, "وارد جديد لم يُحال", "Number,Subject,ReceivedDate,Priority,PartiesId", ConditionNode.Compare("Status", CompareOp.Equals, "جديد"), "-ReceivedDate");
            b.Qry(inc, "وارد عاجل", "Number,Subject,ReceivedDate,Status,PartiesId", ConditionNode.Compare("Priority", CompareOp.Equals, "عاجل"), "-ReceivedDate");
            b.QryGroup(inc, "الوارد حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الرسائل");
            b.Rpt(inc, "RptIncomingByParty", "الوارد حسب الجهة", "PartiesId,Number,Subject,ReceivedDate,Priority,Status", null, "-ReceivedDate", "PartiesId", true);
            b.StatusWorkflow(inc, "Status", "تم الرد", "تنبيه الرد على وارد", "تم الرد على الرسالة الواردة {Number}: {Subject}");
            b.R(inc, outg, del: ReferentialAction.SetNull);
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
            b.R(prop, unit, del: ReferentialAction.Cascade); b.R(unit, con); b.R(ten, con); 
            b.Manager("مدير العقارات", prop, unit, ten, con, pay);
            b.Role("مسؤول تأجير", SystemPermission.Run | SystemPermission.ManageTasks, (unit, Edit), (ten, Edit), (con, Edit), (pay, Edit), (prop, ViewOnly));
            b.Viewer("مشاهد", prop, unit, con);
            b.Rule(con, "منع نهاية عقد قبل بدايته", ConditionNode.Expr("[EndDate] < [StartDate]"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ نهاية العقد يجب أن يكون بعد تاريخ البداية." });
            b.Rule(pay, "منع دفعة غير موجبة", ConditionNode.Compare("Amount", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "مبلغ الدفعة يجب أن يكون أكبر من الصفر." });
            b.Qry(prop, "كشف العقارات", "Name,Type,Address", sort: "Name");
            b.Qry(unit, "الوحدات", "UnitNo,Area,Rooms,Status,MonthlyRent,PropertiesId", sort: "UnitNo");
            b.Qry(unit, "وحدات شاغرة", "UnitNo,Area,Rooms,MonthlyRent,PropertiesId", ConditionNode.Compare("Status", CompareOp.Equals, "شاغرة"), "UnitNo");
            b.Qry(con, "العقود", "Number,StartDate,EndDate,Rent,UnitsId,TenantsId", sort: "StartDate");
            b.Qry(pay, "الدفعات والتحصيل", "Amount,PayDate,Method,LeasesId", sort: "-PayDate");
            b.QryGroup(pay, "التحصيل حسب طريقة الدفع", "Method", "Amount", QueryAggregate.Sum, "إجمالي المحصّل");
            b.QryGroup(unit, "الوحدات حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الوحدات");
            b.Rpt(pay, "RptPaymentsByLease", "الدفعات حسب العقد", "LeasesId,PayDate,Method,Amount", null, "-PayDate", "LeasesId", true, "Amount");
            b.DateWf(con, "EndDate", -30 * 1440, "تنبيه اقتراب انتهاء عقد", "ينتهي بعد شهر العقد {Number} بتاريخ {EndDate}");
            b.StatusWorkflow(unit, "Status", "مؤجرة", "تنبيه تأجير وحدة", "أُجّرت الوحدة {UnitNo} في العقار {PropertiesId}");
            b.R(con, pay, del: ReferentialAction.Cascade);
            return b.Done();
        } },
        new() { Id = "library", Name = "إدارة المكتبات", Category = "تعليم", Icon = "📚", Color = "#8E24AA", Description = "الكتب والمؤلفون والأعضاء والإعارة والإرجاع.", Build = () =>
        {
            var b = new B();
            var author = b.T("Authors", "المؤلفون", "✍", "Name|اسم المؤلف|text*;Country|البلد|text");
            var book = b.T("Books", "الكتب", "📕", "Title|العنوان|text*;ISBN|ردمك|barcode!;Publisher|الناشر|text;Year|سنة النشر|int;Copies|عدد النسخ|int;Shelf|الرف|text;Cover|الغلاف|image");
            var member = b.T("Members", "الأعضاء", "🪪", "MemberNo|رقم العضوية|auto(M-);Name|الاسم|text*;Phone|الهاتف|phone;Email|البريد|email");
            var loan = b.T("Loans", "الإعارات", "🔄", "LoanDate|تاريخ الإعارة|date*;DueDate|تاريخ الاستحقاق|date*;ReturnDate|تاريخ الإرجاع|date;Status|الحالة|choice(معار/مُرجع/متأخر)");
            b.R(author, book, RelationType.ManyToMany); b.R(book, loan); 
            b.Manager("مدير المكتبة", author, book, member, loan);
            b.Role("أمين مكتبة", SystemPermission.Run | SystemPermission.ManageTasks, (book, Edit), (loan, Edit), (member, Edit), (author, ViewOnly));
            b.Viewer("عضو مكتبة", author, book);
            b.Rule(loan, "منع إرجاع قبل الإعارة", ConditionNode.All(ConditionNode.Compare("ReturnDate", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[ReturnDate] < [LoanDate]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ الإرجاع يجب أن يكون بعد تاريخ الإعارة." });
            b.Rule(loan, "تاريخ الإرجاع مطلوب عند الإرجاع", ConditionNode.Compare("Status", CompareOp.Equals, "مُرجع"), new RuleEffect { Type = RuleEffectType.SetRequired, Target = loan.Field("ReturnDate")!.Id });
            b.NotifyRule(loan, "تنبيه إعارة متأخرة", ConditionNode.Compare("Status", CompareOp.Equals, "متأخر"), "إعارة متأخرة: الكتاب {BooksId} للعضو {MembersId}");
            b.Qry(book, "فهرس الكتب", "Title,ISBN,Publisher,Year,Copies,Shelf", sort: "Title");
            b.Qry(loan, "سجل الإعارات", "LoanDate,DueDate,ReturnDate,Status,BooksId,MembersId", sort: "-LoanDate");
            b.Qry(loan, "إعارات متأخرة", "LoanDate,DueDate,BooksId,MembersId", ConditionNode.Compare("Status", CompareOp.Equals, "متأخر"), "DueDate");
            b.Qry(loan, "إعارات جارية", "LoanDate,DueDate,BooksId,MembersId", ConditionNode.Compare("Status", CompareOp.Equals, "معار"), "DueDate");
            b.Qry(member, "أعضاء المكتبة", "MemberNo,Name,Phone,Email", sort: "Name");
            b.QryGroup(loan, "الإعارات حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الإعارات");
            b.Rpt(loan, "RptLoansByBook", "الإعارات حسب الكتاب", "BooksId,LoanDate,DueDate,ReturnDate,Status,MembersId", null, "-LoanDate", "BooksId", true);
            b.DateWf(loan, "DueDate", -1440, "تذكير بموعد إرجاع", "موعد إرجاع الكتاب {BooksId} غداً (العضو {MembersId})");
            b.StatusWorkflow(loan, "Status", "مُرجع", "تنبيه إرجاع كتاب", "أُرجع الكتاب {BooksId} من العضو {MembersId}");
            b.R(member, loan);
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
            b.Manager("مدير المبيعات", cust, prod, inv, line);
            b.Viewer("قراءة فقط", cust, prod, inv, line);
            b.Rule(inv, "منع خصم أكبر من الإجمالي", ConditionNode.All(ConditionNode.Compare("Discount", CompareOp.IsNotEmpty, null), ConditionNode.Compare("Total", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[Discount] > [Total]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "الخصم لا يمكن أن يتجاوز إجمالي الفاتورة." });
            b.Rule(line, "منع كمية غير موجبة", ConditionNode.Compare("Quantity", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "كمية البند يجب أن تكون أكبر من الصفر." });
            b.NotifyRule(inv, "تنبيه تحصيل فاتورة", ConditionNode.Compare("Status", CompareOp.Equals, "مدفوعة"), "حُصّلت الفاتورة {Number}");
            b.Qry(cust, "كشف العملاء", "Name,Phone,Email,City", sort: "Name");
            b.Qry(inv, "الفواتير", "Number,InvoiceDate,Status,Discount,Total,CustomersId", sort: "-InvoiceDate");
            b.Qry(inv, "فواتير مسودة", "Number,InvoiceDate,Discount,Total,CustomersId", ConditionNode.Compare("Status", CompareOp.Equals, "مسودة"), "-InvoiceDate");
            b.Qry(line, "بنود الفواتير", "Quantity,UnitPrice,LineTotal,InvoicesId,ProductsId", sort: "InvoicesId");
            b.QryGroup(line, "مبيعات المنتجات", "ProductsId", "LineTotal", QueryAggregate.Sum, "إجمالي المبيعات");
            b.QryGroup(inv, "قيمة الفواتير حسب الحالة", "Status", "Total", QueryAggregate.Sum, "إجمالي القيمة");
            b.Rpt(inv, "RptSalesByCustomer", "المبيعات حسب العميل", "CustomersId,Number,InvoiceDate,Status,Total", null, "-InvoiceDate", "CustomersId", true, "Total");
            b.StatusWorkflow(inv, "Status", "مدفوعة", "تنبيه تحصيل", "حُصّلت الفاتورة {Number} للعميل {CustomersId}");
            b.CreatedWf(inv, "إشعار فاتورة جديدة", "أُنشئت الفاتورة {Number} للعميل {CustomersId}");
            return b.Done("لوحة المبيعات");
        } },
        new() { Id = "purchases", Name = "إدارة المشتريات", Category = "تجارة", Icon = "🛒", Color = "#00ACC1", Description = "الموردون وطلبات الشراء وأوامر الشراء والاستلام مع الاعتماد.", Build = () =>
        {
            var b = new B();
            var sup = b.T("Suppliers", "الموردون", "🚚", "Name|اسم المورد|text*;Phone|الهاتف|phone;Email|البريد|email;Rating|التقييم|rating");
            var req = b.T("PurchaseRequests", "طلبات الشراء", "📝", "Number|رقم الطلب|auto(PR-);Item|الصنف المطلوب|text*;Quantity|الكمية|int*;EstimatedCost|التكلفة التقديرية|money;Status|الحالة|choice(مسودة/مقدم/معتمد/مرفوض)*;Justification|المبرر|long");
            var po = b.T("PurchaseOrders", "أوامر الشراء", "📑", "Number|رقم الأمر|auto(PO-);OrderDate|التاريخ|date*;Amount|المبلغ|money*;Status|الحالة|choice(مصدر/مستلم جزئياً/مستلم/ملغى)");
            b.R(sup, po); b.R(req, po, del: ReferentialAction.SetNull);
            
            b.Manager("مدير المشتريات", sup, req, po);
            b.Role("موظف مشتريات", SystemPermission.Run | SystemPermission.ManageTasks, (sup, Edit), (req, Edit), (po, Edit));
            b.Viewer("مشاهد", sup, req, po);
            b.Rule(req, "منع كمية غير موجبة", ConditionNode.Compare("Quantity", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "كمية الطلب يجب أن تكون أكبر من الصفر." });
            b.Rule(po, "منع مبلغ غير موجب", ConditionNode.Compare("Amount", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "مبلغ أمر الشراء يجب أن يكون أكبر من الصفر." });
            b.NotifyRule(req, "تنبيه اعتماد طلب شراء", ConditionNode.Compare("Status", CompareOp.Equals, "معتمد"), "اعتُمد طلب الشراء {Number} ({Item})");
            b.Qry(sup, "الموردون", "Name,Phone,Email,Rating", sort: "Name");
            b.Qry(req, "طلبات الشراء", "Number,Item,Quantity,EstimatedCost,Status", sort: "Status");
            b.Qry(req, "طلبات بانتظار الاعتماد", "Number,Item,Quantity,EstimatedCost", ConditionNode.Compare("Status", CompareOp.Equals, "مقدم"), "Number");
            b.Qry(po, "أوامر الشراء", "Number,OrderDate,Amount,Status,SuppliersId,PurchaseRequestsId", sort: "-OrderDate");
            b.QryGroup(po, "أوامر الشراء حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الأوامر");
            b.QryGroup(req, "التكلفة التقديرية حسب الحالة", "Status", "EstimatedCost", QueryAggregate.Sum, "إجمالي التكلفة التقديرية");
            b.Rpt(po, "RptOrdersBySupplier", "أوامر الشراء حسب المورد", "SuppliersId,Number,OrderDate,Amount,Status", null, "-OrderDate", "SuppliersId", true, "Amount");
            b.StatusWorkflow(po, "Status", "مستلم", "تنبيه استلام أمر شراء", "استُلم أمر الشراء {Number} من المورد {SuppliersId}");
            b.StatusWorkflow(req, "Status", "مقدم", "اعتماد طلبات الشراء", "طلب شراء بحاجة للاعتماد: {Item}", "مسؤول النظام");
            return b.Done();
        } },
        new() { Id = "assets", Name = "إدارة الأصول", Category = "عمليات", Icon = "🖥", Color = "#039BE5", Description = "الأصول وتصنيفاتها ومواقعها والعهد والإهلاك.", Build = () =>
        {
            var b = new B();
            var cat = b.T("AssetCategories", "تصنيفات الأصول", "🗂", "Name|التصنيف|text*!;UsefulLifeYears|العمر الإنتاجي (سنوات)|int");
            var asset = b.T("Assets", "الأصول", "🖥", "Tag|رقم الأصل|auto(AST-);Name|اسم الأصل|text*;SerialNo|الرقم التسلسلي|barcode;PurchaseDate|تاريخ الشراء|date;Cost|التكلفة|money;Location|الموقع|text;Status|الحالة|choice(في الخدمة/صيانة/مستبعد);Photo|الصورة|image;QR|رمز QR|qr");
            var custody = b.T("Custodies", "العهد", "🤝", "Holder|المستلم|text*;FromDate|من تاريخ|date*;ToDate|إلى تاريخ|date;Signature|توقيع المستلم|sign");
            b.R(cat, asset); 
            b.Manager("مدير الأصول", cat, asset, custody);
            b.Role("أمين عهدة", SystemPermission.Run | SystemPermission.ManageTasks, (asset, Edit), (custody, Edit), (cat, ViewOnly));
            b.Viewer("مشاهد", cat, asset, custody);
            b.Rule(custody, "منع نهاية عهدة قبل بدايتها", ConditionNode.All(ConditionNode.Compare("ToDate", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[ToDate] < [FromDate]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "تاريخ نهاية العهدة يجب أن يكون بعد تاريخ استلامها." });
            b.NotifyRule(asset, "تنبيه أصل في الصيانة", ConditionNode.Compare("Status", CompareOp.Equals, "صيانة"), "أصل في الصيانة: {Name} ({Tag})");
            b.Qry(asset, "سجل الأصول", "Tag,Name,SerialNo,PurchaseDate,Cost,Location,Status,AssetCategoriesId", sort: "Tag");
            b.Qry(asset, "أصول في الخدمة", "Tag,Name,Location,Cost,AssetCategoriesId", ConditionNode.Compare("Status", CompareOp.Equals, "في الخدمة"), "Name");
            b.Qry(custody, "العهد المسلمة", "Holder,FromDate,ToDate,AssetsId", sort: "FromDate");
            b.QryGroup(asset, "الأصول حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الأصول");
            b.QryGroup(asset, "قيمة الأصول حسب التصنيف", "AssetCategoriesId", "Cost", QueryAggregate.Sum, "إجمالي التكلفة");
            b.Rpt(asset, "RptAssetsByCategory", "الأصول حسب التصنيف", "AssetCategoriesId,Tag,Name,Status,Cost,Location", null, "Tag", "AssetCategoriesId", true, "Cost");
            b.StatusWorkflow(asset, "Status", "مستبعد", "تنبيه استبعاد أصل", "استُبعد الأصل {Name} ({Tag})");
            b.DateWf(custody, "ToDate", -7 * 1440, "تذكير بإعادة عهدة", "موعد إعادة العهدة الخاصة بـ{Holder} خلال أسبوع");
            b.R(asset, custody, del: ReferentialAction.Cascade);
            return b.Done();
        } },
        new() { Id = "maintenance", Name = "إدارة الصيانة", Category = "عمليات", Icon = "🛠", Color = "#FDD835", Description = "طلبات الصيانة والفنيون وأوامر العمل والقطع والصيانة الوقائية.", Build = () =>
        {
            var b = new B();
            var tech = b.T("Technicians", "الفنيون", "🧑‍🔧", "Name|الاسم|text*;Specialty|التخصص|choice(كهرباء/سباكة/تكييف/ميكانيكا/عام);Phone|الهاتف|phone");
            var req = b.T("MaintenanceRequests", "طلبات الصيانة", "🛠", "Number|رقم الطلب|auto(MR-);Title|العنوان|text*;Location|الموقع|text;Priority|الأولوية|choice(منخفضة/متوسطة/عالية/طارئة);Status|الحالة|choice(جديد/مُسند/قيد التنفيذ/منجز)*;RequestedAt|تاريخ الطلب|datetime;Photo|صورة|image");
            var wo = b.T("WorkOrders", "أوامر العمل", "📋", "Description|وصف العمل|long*;StartAt|البدء|datetime;EndAt|الانتهاء|datetime;LaborHours|ساعات العمل|dec;Cost|التكلفة|money");
            b.R(req, wo, del: ReferentialAction.Cascade); b.R(tech, wo);
            
            b.Manager("مدير الصيانة", tech, req, wo);
            b.Role("فني صيانة", SystemPermission.Run | SystemPermission.ManageTasks, (req, Edit), (wo, Edit), (tech, ViewOnly));
            b.Viewer("مشاهد", tech, req, wo);
            b.Rule(wo, "منع انتهاء قبل البدء", ConditionNode.All(ConditionNode.Compare("EndAt", CompareOp.IsNotEmpty, null), ConditionNode.Compare("StartAt", CompareOp.IsNotEmpty, null), ConditionNode.Expr("[EndAt] < [StartAt]")), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "وقت انتهاء أمر العمل يجب أن يكون بعد وقت البدء." });
            b.NotifyRule(req, "تنبيه اكتمال طلب صيانة", ConditionNode.Compare("Status", CompareOp.Equals, "منجز"), "اكتمل طلب الصيانة {Number}: {Title}");
            b.Qry(req, "طلبات الصيانة", "Number,Title,Location,Priority,Status,RequestedAt", sort: "-RequestedAt");
            b.Qry(req, "طلبات جديدة", "Number,Title,Location,Priority,RequestedAt", ConditionNode.Compare("Status", CompareOp.Equals, "جديد"), "-RequestedAt");
            b.Qry(req, "طلبات طارئة", "Number,Title,Location,Status,RequestedAt", ConditionNode.Compare("Priority", CompareOp.Equals, "طارئة"), "-RequestedAt");
            b.Qry(tech, "الفنيون", "Name,Specialty,Phone", sort: "Name");
            b.Qry(wo, "أوامر العمل", "Description,StartAt,EndAt,LaborHours,Cost,MaintenanceRequestsId,TechniciansId", sort: "StartAt");
            b.QryGroup(req, "الطلبات حسب الحالة", "Status", null, QueryAggregate.Count, "عدد الطلبات");
            b.QryGroup(wo, "تكاليف أعمال الفنيين", "TechniciansId", "Cost", QueryAggregate.Sum, "إجمالي التكلفة");
            b.Rpt(wo, "RptWorkByTechnician", "أوامر العمل حسب الفني", "TechniciansId,Description,StartAt,LaborHours,Cost", null, "StartAt", "TechniciansId", true, "Cost", "LaborHours");
            b.StatusWorkflow(req, "Status", "منجز", "تنبيه اكتمال صيانة", "اكتمل طلب الصيانة {Number}: {Title}");
            b.CreatedWf(req, "إشعار طلب صيانة جديد", "وصل طلب صيانة جديد {Number}: {Title}");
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
            
            b.Manager("مدير الجمعية", mem, sub, ben, aid, vol);
            b.Role("موظف شؤون الأعضاء", SystemPermission.Run | SystemPermission.ManageTasks, (mem, Edit), (sub, Edit), (ben, Edit), (aid, Edit), (vol, ViewOnly));
            b.Viewer("مشاهد", mem, ben, aid, vol);
            b.Rule(sub, "منع اشتراك غير موجب", ConditionNode.Compare("Amount", CompareOp.LessOrEqual, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "مبلغ الاشتراك يجب أن يكون أكبر من الصفر." });
            b.Rule(aid, "منع مساعدة سالبة", ConditionNode.Compare("Amount", CompareOp.LessThan, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "قيمة المساعدة لا يمكن أن تكون سالبة." });
            b.NotifyRule(aid, "تنبيه مساعدة مالية", ConditionNode.Compare("Type", CompareOp.Equals, "مالية"), "سُجلت مساعدة مالية بقيمة {Amount} بتاريخ {AidDate}");
            b.Qry(mem, "الأعضاء", "MemberNo,Name,JoinDate,Type,Phone", sort: "Name");
            b.Qry(sub, "الاشتراكات", "Year,Amount,PaidDate,MembersId", sort: "-Year");
            b.Qry(ben, "المستفيدون", "Name,FamilySize,Phone,Address", sort: "Name");
            b.Qry(aid, "المساعدات المقدمة", "Type,Amount,AidDate,BeneficiariesId", sort: "-AidDate");
            b.Qry(vol, "المتطوعون", "Name,Skills,Phone", sort: "Name");
            b.QryGroup(aid, "المساعدات حسب النوع", "Type", "Amount", QueryAggregate.Sum, "إجمالي القيمة");
            b.QryGroup(sub, "الاشتراكات حسب السنة", "Year", "Amount", QueryAggregate.Sum, "إجمالي الاشتراكات");
            b.Rpt(sub, "RptSubscriptionsByMember", "الاشتراكات حسب العضو", "MembersId,Year,Amount,PaidDate", null, "-Year", "MembersId", true, "Amount");
            b.CreatedWf(aid, "إشعار مساعدة جديدة", "سُجلت مساعدة {Type} بقيمة {Amount}");
            b.CreatedWf(sub, "إشعار اشتراك جديد", "سُجل اشتراك جديد للعضو {MembersId} عن سنة {Year}");
            _ = vol;
            return b.Done();
        } },
        new() { Id = "crm", Name = "إدارة العملاء والعلاقات", Category = "أعمال", Icon = "🤝", Color = "#1E88E5", Description = "العملاء وجهات الاتصال والفرص البيعية والمتابعات.", Build = () =>
        {
            var b = new B();
            var acc = b.T("Accounts", "العملاء", "🏢", "Name|اسم العميل|text*;Industry|القطاع|text;Phone|الهاتف|phone;Website|الموقع|url;Rating|التصنيف|rating");
            var contact = b.T("Contacts", "جهات الاتصال", "📇", "Name|الاسم|text*;JobTitle|المسمى|text;Email|البريد|email;Phone|الهاتف|phone");
            var opp = b.T("Opportunities", "الفرص", "💡", "Title|عنوان الفرصة|text*;Value|القيمة المتوقعة|money;Stage|المرحلة|choice(اكتشاف/عرض سعر/تفاوض/مربوحة/خاسرة)*;CloseDate|تاريخ الإغلاق المتوقع|date;Probability|الاحتمالية|pct");
            var act = b.T("Activities", "المتابعات", "📞", "Type|النوع|choice(اتصال/اجتماع/بريد/زيارة)*;ActivityAt|الموعد|datetime*;Summary|الملخص|long");
            b.R(acc, contact, del: ReferentialAction.Cascade); b.R(acc, opp, del: ReferentialAction.Cascade); b.R(opp, act, del: ReferentialAction.Cascade);
            b.Manager("مدير علاقات العملاء", acc, contact, opp, act);
            b.Role("مندوب علاقات", SystemPermission.Run | SystemPermission.ManageTasks, (contact, Edit), (opp, Edit), (act, Edit), (acc, ViewOnly));
            b.Viewer("مشاهد", acc, opp);
            b.Rule(opp, "منع قيمة سالبة", ConditionNode.Compare("Value", CompareOp.LessThan, "0"), new RuleEffect { Type = RuleEffectType.BlockSave, Message = "قيمة الفرصة لا يمكن أن تكون سالبة." });
            b.Rule(act, "الملخص مطلوب للاجتماعات", ConditionNode.Compare("Type", CompareOp.Equals, "اجتماع"), new RuleEffect { Type = RuleEffectType.SetRequired, Target = act.Field("Summary")!.Id });
            b.NotifyRule(opp, "تنبيه فرصة مربوحة", ConditionNode.Compare("Stage", CompareOp.Equals, "مربوحة"), "فرصة مربوحة: {Title} بقيمة {Value}");
            b.Qry(acc, "عملاء الشركة", "Name,Industry,Phone,Website,Rating", sort: "Name");
            b.Qry(contact, "جهات الاتصال", "Name,JobTitle,Email,Phone,AccountsId", sort: "Name");
            b.Qry(opp, "الفرص البيعية", "Title,Value,Stage,CloseDate,Probability,AccountsId", sort: "CloseDate");
            b.Qry(opp, "فرص مربوحة", "Title,Value,CloseDate,AccountsId", ConditionNode.Compare("Stage", CompareOp.Equals, "مربوحة"), "-Value");
            b.Qry(act, "المتابعات", "Type,ActivityAt,Summary,OpportunitiesId", sort: "-ActivityAt");
            b.QryGroup(opp, "قيمة الفرص حسب المرحلة", "Stage", "Value", QueryAggregate.Sum, "إجمالي القيمة المتوقعة");
            b.Rpt(opp, "RptPipeline", "خط الفرص حسب المرحلة", "Stage,Title,Value,Probability,CloseDate,AccountsId", null, "CloseDate", "Stage", true, "Value");
            b.StatusWorkflow(opp, "Stage", "مربوحة", "تنبيه فرصة مربوحة", "أُغلقت الفرصة «{Title}» كمربوحة بقيمة {Value}");
            b.DateWf(opp, "CloseDate", -7 * 1440, "تذكير بموعد إغلاق فرصة", "موعد إغلاق الفرصة «{Title}» خلال أسبوع");
            return b.Done("لوحة العملاء");
        } },
        new() { Id = "tasks", Name = "إدارة المهام", Category = "إنتاجية", Icon = "✅", Color = "#9CCC65", Description = "قوائم المهام والتصنيفات والأولويات والمتابعة.", Build = () =>
        {
            var b = new B();
            var list = b.T("TaskLists", "القوائم", "🗒", "Name|اسم القائمة|text*!;Color|اللون|color");
            var t = b.T("Tasks", "المهام", "✅", "Title|المهمة|text*;Details|التفاصيل|long;DueDate|تاريخ الاستحقاق|date;Priority|الأولوية|choice(منخفضة/متوسطة/عالية);Status|الحالة|choice(جديدة/قيد التنفيذ/مكتملة)*;Tags|الوسوم|multi(عمل/شخصي/عاجل/متابعة);Estimate|المدة المقدرة|duration");
            b.R(list, t, del: ReferentialAction.Cascade);
            b.Manager("مدير المهام", list, t);
            b.Role("مستخدم مهام", SystemPermission.Run | SystemPermission.ManageTasks, (list, Edit), (t, Edit));
            b.Viewer("مشاهد", list, t);
            b.NotifyRule(t, "تنبيه مهمة عالية الأولوية", ConditionNode.Compare("Priority", CompareOp.Equals, "عالية"), "مهمة عالية الأولوية: {Title}");
            b.Rule(t, "تاريخ الاستحقاق مطلوب للمهمة العالية", ConditionNode.Compare("Priority", CompareOp.Equals, "عالية"), new RuleEffect { Type = RuleEffectType.SetRequired, Target = t.Field("DueDate")!.Id });
            b.Qry(t, "المهام", "Title,DueDate,Priority,Status,Tags,TaskListsId", sort: "DueDate");
            b.Qry(t, "مهام جديدة", "Title,DueDate,Priority,Tags,TaskListsId", ConditionNode.Compare("Status", CompareOp.Equals, "جديدة"), "DueDate");
            b.Qry(t, "مهام عالية الأولوية", "Title,DueDate,Status,Tags,TaskListsId", ConditionNode.Compare("Priority", CompareOp.Equals, "عالية"), "DueDate");
            b.Qry(list, "قوائم المهام", "Name,Color", sort: "Name");
            b.QryGroup(t, "المهام حسب الحالة", "Status", null, QueryAggregate.Count, "عدد المهام");
            b.QryGroup(t, "المهام حسب الأولوية", "Priority", null, QueryAggregate.Count, "عدد المهام");
            b.Rpt(t, "RptTasksByList", "المهام حسب القائمة", "TaskListsId,Title,DueDate,Priority,Status", null, "DueDate", "TaskListsId", true);
            b.StatusWorkflow(t, "Status", "مكتملة", "تنبيه اكتمال مهمة", "اكتملت المهمة: {Title}");
            b.DateWf(t, "DueDate", -1440, "تذكير باستحقاق مهمة", "تستحق غداً المهمة: {Title}");
            return b.Done("لوحة المهام");
        } },
    ];

    public static TemplateInfo? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}
