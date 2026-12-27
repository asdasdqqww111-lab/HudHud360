using System.Globalization;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Design;
using HudHud360.Engines.Operations;
using HudHud360.Engines.Platform;
using HudHud360.Engines.System;
using HudHud360.Engines.Tasks;
using HudHud360.Engines.Templates;
using HudHud360.Security;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for the educational template «الأكاديمية الشاملة» (EduMaster): every studio is
/// exercised on the platform's real engines — tables/relations (Restrict/SetNull/Cascade), forms with
/// sections and child grids, field formulas vs rule-computed fields, validation/notification/hide
/// rules, multi-join and aggregate queries, operation columns and filter operations, a multi-node
/// complex operation calling a helper, workflows (status/conditional/manual-approval), block graphs
/// (for_each + value links), derived-stock library balances, roles, and the package import cycle.
/// </summary>
public sealed class EduMasterTemplateTests : IDisposable
{
    private const string Teachers = "Teachers", Subjects = "Subjects", Classes = "Classes", Students = "Students",
        Attendance = "Attendance", Exams = "Exams", Fees = "Fees", Books = "Books", BookMovements = "BookMovements",
        Settings = "AcademySettings";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    private long? _settingsId;
    public void Dispose() => _env.Dispose();

    public EduMasterTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", EduMasterTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;

    private long Teacher(string name) => Save(Teachers, new() { ["Name"] = name, ["IsActive"] = true });
    private long Subject(string name) => Save(Subjects, new() { ["Name"] = name });
    private long Class(string name, int capacity = 30) => Save(Classes, new() { ["Name"] = name, ["Capacity"] = capacity });
    private long Student(string name, long? cls = null, bool active = true, string? phone = "0500000000")
    {
        var v = new Dictionary<string, object?> { ["Name"] = name, ["IsActive"] = active, ["Gender"] = "ذكر" };
        if (phone is not null) v["GuardianPhone"] = phone;
        if (cls is not null) v["ClassID"] = cls.Value;
        return Save(Students, v);
    }
    private long Exam(long student, long subject, double score, double max = 100, string name = "اختبار شهري") =>
        Save(Exams, new() { ["StudentID"] = student, ["SubjectID"] = subject, ["ExamName"] = name, ["ExamDate"] = "2026-02-01", ["Score"] = score, ["MaxScore"] = max });
    private long Fee(long student, double amount, double discount = 0, double paid = 0, UserSession? s = null) =>
        Save(Fees, new() { ["StudentID"] = student, ["FeeType"] = "أقساط دراسية", ["Amount"] = amount, ["DiscountPct"] = discount, ["PaidAmount"] = paid }, s);
    private long Att(long student, string status, int? late = null, string date = "2026-02-01")
    {
        var v = new Dictionary<string, object?> { ["StudentID"] = student, ["AttendanceDate"] = date, ["Status"] = status };
        if (late is not null) v["LateMinutes"] = late.Value;
        return Save(Attendance, v);
    }
    private long Book(string title, double minCopies = 1) =>
        Save(Books, new() { ["Title"] = title, ["Author"] = "مؤلف", ["Category"] = "قصة", ["Unit"] = "نسخة", ["MinCopies"] = minCopies });
    private long BookMv(string type, long book, double qty, string date = "2026-02-01") =>
        Save(BookMovements, new() { ["Type"] = type, ["BookID"] = book, ["MovementDate"] = date, ["Quantity"] = qty, ["BorrowerName"] = "طالب اختبار" });
    private string BookCode(long book) => Values.Text(Get(Books, book)["Code"]);
    private long SaveSettings(bool allowNegative)
    {
        _settingsId = Save(Settings, new() { ["AcademyName"] = "الأكاديمية", ["AllowNegativeStock"] = allowNegative }, id: _settingsId);
        return _settingsId.Value;
    }

    private List<object?[]> RunQuery(string name, UserSession? s = null) =>
        _sys.Queries.Run(s ?? _admin, _sys.Context.Design.Queries.Single(q => q.Name == name)).Rows;

    // ================================================================== E01 structure
    [Fact]
    public void E01_Structure_All_Studios_Present_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(EduMasterTemplate.Id)!;
        Assert.Equal(EduMasterTemplate.Name, tpl.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name))); // هيكل فقط

        var d = _sys.Context.Design;
        Assert.Equal(11, d.Tables.Count);
        Assert.Equal(7, d.Relations.Count);
        Assert.Contains(d.Relations, r => r.OnDelete == ReferentialAction.Cascade);   // طالب ← حضور/نتائج
        Assert.Contains(d.Relations, r => r.OnDelete == ReferentialAction.SetNull);   // معلم ← فصول
        Assert.Contains(d.Relations, r => r.OnDelete == ReferentialAction.Restrict);
        Assert.Equal(12, d.Screens.Count);
        Assert.Equal(2, d.Screens.Count(s => s.Kind == ScreenKind.Dashboard));            // الرئيسية + المكتبة
        Assert.Equal(10, d.Reports.Count);
        Assert.Equal(10, d.Queries.Count);
        Assert.Equal(12, d.Rules.Count); // 4 رسوم + 2 حضور + 1 طالب + 4 اختبارات (نسبة/تقدير/تفوق/تحذير) + 1 مكتبة
        Assert.Equal(3, d.Workflows.Count);                                                // سير العمل
        Assert.Equal(2, d.BlockGraphs.Count);                                              // استوديو الكتل
        Assert.Equal(7, d.ComplexOperations.Count);                                        // 6 إسقاط/مساعدة + 1 مركبة
        Assert.All(d.ComplexOperations, o => Assert.Equal(OperationStatus.Published, o.Status));
        Assert.True(d.DerivedStock?.Enabled == true);                                      // رصيد مشتق للمكتبة
        Assert.Equal(6, _sys.Users.Roles().Count(r => !r.BuiltIn));
        Assert.Equal("منجزة", d.Tasks.CompletedStatus);                                    // إعدادات المهام المخصصة
        Assert.True(d.Settings.RequireDeleteReason);
        Assert.Contains(d.CustomThemes, t => t.IsDark);                                    // ثيم إضافي قابل للتبديل
    }

    // ================================================================== E02–E05 rules & formulas
    [Fact]
    public void E02_Exam_Formula_Fields_Percentage_And_GradeLetter()
    {
        var st = Student("طالب الصيغ"); var su = Subject("الرياضيات");
        var e1 = Get(Exams, Exam(st, su, 85));
        Assert.Equal(85m, Convert.ToDecimal(e1["Percentage"] ?? 0m));
        Assert.Equal("جيد جدًا", Values.Text(e1["GradeLetter"]));
        var e2 = Get(Exams, Exam(st, su, 45));
        Assert.Equal("يحتاج دعم", Values.Text(e2["GradeLetter"]));
        var e3 = Get(Exams, Exam(st, su, 0, max: 0));
        Assert.Equal(0m, Convert.ToDecimal(e3["Percentage"] ?? 0m));
        Assert.Equal("—", Values.Text(e3["GradeLetter"]));
    }

    [Fact]
    public void E03_Fee_Rule_Chain_Net_Remaining_Status()
    {
        var st = Student("طالب الرسوم");
        var f = Get(Fees, Fee(st, 1000, discount: 10, paid: 300));
        Assert.Equal(900m, Convert.ToDecimal(f["NetFee"] ?? 0m));        // 1000 × 0.9
        Assert.Equal(600m, Convert.ToDecimal(f["Remaining"] ?? 0m));     // 900 − 300
        Assert.Equal("جزئي", Values.Text(f["Status"]));

        var f2 = Get(Fees, Fee(st, 500, discount: 0, paid: 500));
        Assert.Equal(0m, Convert.ToDecimal(f2["Remaining"] ?? 0m));
        Assert.Equal("مدفوع", Values.Text(f2["Status"]));

        var f3 = Get(Fees, Fee(st, 250));
        Assert.Equal("غير مدفوع", Values.Text(f3["Status"]));
    }

    [Fact]
    public void E04_Attendance_Rules_LateMinutes_Block_And_Hide()
    {
        var st = Student("طالب الحضور");
        Assert.ThrowsAny<HudHudException>(() => Att(st, "متأخر"));                 // بلا دقائق: ممنوع
        Assert.ThrowsAny<HudHudException>(() => Att(st, "متأخر", late: 0));        // صفر: ممنوع
        Assert.True(Att(st, "متأخر", late: 5) > 0);                                // بدقائق: مسموح
        Assert.True(Att(st, "حاضر") > 0);                                           // حاضر بلا دقائق: مسموح

        // قاعدة Show/Hide على النموذج
        var attT = T(Attendance);
        var lateId = attT.Field("LateMinutes")!.Id;
        var hidden = _sys.Rules.Evaluate(attT, new Dictionary<string, object?> { ["Status"] = "حاضر" }, RuleTrigger.FormLoad, _admin);
        Assert.True(hidden.IsHidden(lateId));
        var shown = _sys.Rules.Evaluate(attT, new Dictionary<string, object?> { ["Status"] = "متأخر" }, RuleTrigger.FieldChange, _admin);
        Assert.False(shown.IsHidden(lateId));
    }

    [Fact]
    public void E05_Guardian_Phone_Required_Only_For_Active_Students()
    {
        Assert.ThrowsAny<HudHudException>(() => Student("بلا هاتف", phone: null));          // نشط بلا هاتف ممنوع
        Assert.True(Student("مع هاتف") > 0);
        Assert.True(Student("مؤرشف", active: false, phone: null) > 0);                      // غير نشط: مسموح
    }

    // ================================================================== E06–E07 complex operations
    private async Task<string> OpText(string opName, params (string K, decimal V)[] inputs)
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.Name == opName);
        var json = "{" + string.Join(",", inputs.Select(i => $"\"{i.K}\":{i.V.ToString(CultureInfo.InvariantCulture)}")) + "}";
        var result = await _sys.Operations.RunAsync(_admin, op.OperationId, ComplexOperationsEngine.ParseInputs(json));
        return Values.Text(result.Outputs["Result"]);
    }

    [Fact]
    public async Task E06_Projection_Operations_Classify()
    {
        Assert.Equal("بدون نتائج", await OpText("تصنيف أداء الطالب", ("ExamCount", 0m), ("AvgPercentage", 0m)));
        Assert.Equal("ممتاز", await OpText("تصنيف أداء الطالب", ("ExamCount", 4m), ("AvgPercentage", 95m)));
        Assert.Equal("جيد جدًا", await OpText("تصنيف أداء الطالب", ("ExamCount", 4m), ("AvgPercentage", 85m)));
        Assert.Equal("جيد", await OpText("تصنيف أداء الطالب", ("ExamCount", 4m), ("AvgPercentage", 75m)));
        Assert.Equal("مقبول", await OpText("تصنيف أداء الطالب", ("ExamCount", 4m), ("AvgPercentage", 65m)));
        Assert.Equal("يحتاج دعم", await OpText("تصنيف أداء الطالب", ("ExamCount", 4m), ("AvgPercentage", 50m)));

        Assert.Equal("ممتلئ", await OpText("حالة امتلاء الفصل", ("StudentCount", 10m), ("Capacity", 10m)));
        Assert.Equal("قريب من الامتلاء", await OpText("حالة امتلاء الفصل", ("StudentCount", 9m), ("Capacity", 10m)));
        Assert.Equal("توجد أماكن", await OpText("حالة امتلاء الفصل", ("StudentCount", 5m), ("Capacity", 10m)));
        Assert.Equal("بدون سعة محددة", await OpText("حالة امتلاء الفصل", ("StudentCount", 0m), ("Capacity", 0m)));

        Assert.Equal("سالب — خطأ بيانات", await OpText("حالة الكتاب", ("Balance", -1m), ("MinCopies", 2m)));
        Assert.Equal("لا نسخ متاحة", await OpText("حالة الكتاب", ("Balance", 0m), ("MinCopies", 2m)));
        Assert.Equal("منخفض", await OpText("حالة الكتاب", ("Balance", 2m), ("MinCopies", 2m)));
        Assert.Equal("متوفر", await OpText("حالة الكتاب", ("Balance", 5m), ("MinCopies", 2m)));
    }

    [Fact]
    public async Task E07_Invoice_Operation_Validate_Set_Call_Return_And_Rejects_Bad_Input()
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.Name == "فاتورة الرسوم النهائية");
        async Task<decimal> Total(decimal amount, decimal discount, decimal late)
        {
            var json = "{\"Amount\":" + amount.ToString(CultureInfo.InvariantCulture)
                 + ",\"DiscountPct\":" + discount.ToString(CultureInfo.InvariantCulture)
                 + ",\"LateDays\":" + late.ToString(CultureInfo.InvariantCulture) + "}";
            var r = await _sys.Operations.RunAsync(_admin, op.OperationId, ComplexOperationsEngine.ParseInputs(json));
            return Convert.ToDecimal(r.Outputs["Total"]);
        }
        Assert.Equal(189m, await Total(200m, 10m, 20m));  // صافي 180 + رسوم تأخير 5% (9) = 189
        Assert.Equal(180m, await Total(200m, 10m, 5m));   // تأخير 5 أيام ≤ 14: بلا رسوم
        Assert.Equal(105m, await Total(100m, 0m, 30m));   // 100 + 5% = 105
        await Assert.ThrowsAnyAsync<HudHudException>(async () => await Total(100m, 150m, 0m)); // عقدة Validate ترفض الخصم فوق 100%
    }

    // ================================================================== E08 queries
    [Fact]
    public void E08_Queries_Aggregates_Joins_Operation_Columns_And_Filters()
    {
        var su = Subject("الرياضيات"); var su2 = Subject("العلوم");
        var clsFull = Class("فصل ممتلئ", capacity: 2);
        var clsFree = Class("فصل واسع", capacity: 10);
        var s1 = Student("طالب متفوق", clsFull); var s2 = Student("طالب عادي", clsFull); var s3 = Student("طالب بلا نتائج", clsFree);
        Exam(s1, su, 100); Exam(s1, su, 80);          // متوسط 90
        Exam(s2, su, 60); Exam(s2, su2, 70);

        // إحصاءات المواد: Avg/Max/Min/Count
        var stats = RunQuery("إحصاءات المواد").Single(r => Values.Text(r[0]) == "الرياضيات");
        Assert.Equal(80m, Convert.ToDecimal(stats[2] ?? 0m));   // Avg (100+80+60)/3
        Assert.Equal(100m, Convert.ToDecimal(stats[3] ?? 0m));  // Max
        Assert.Equal(60m, Convert.ToDecimal(stats[4] ?? 0m));   // Min
        Assert.Equal(3m, Convert.ToDecimal(stats[5] ?? 0m));    // Count

        // أداء الطلاب: عدّ + متوسط + عمود عملية التصنيف
        var perf = RunQuery("أداء الطلاب").ToDictionary(r => Values.Text(r[1]), r => r);
        Assert.Equal("ممتاز", Values.Text(perf["طالب متفوق"][4]));
        Assert.Equal("بدون نتائج", Values.Text(perf["طالب بلا نتائج"][4]));

        // امتلاء الفصول
        var full = RunQuery("امتلاء الفصول").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal("ممتلئ", Values.Text(full["فصل ممتلئ"][4]));
        Assert.Equal("توجد أماكن", Values.Text(full["فصل واسع"][4]));

        // تكرار الغياب: 3 غيبات لس1 و1 لغياب لس2 → يظهر الأول فقط
        Att(s1, "غائب", date: "2026-02-01"); Att(s1, "غائب", date: "2026-02-02"); Att(s1, "غائب", date: "2026-02-03");
        Att(s2, "غائب", date: "2026-02-01");
        var chronic = RunQuery("تكرار الغياب");
        var crow = Assert.Single(chronic);
        Assert.Equal("طالب متفوق", Values.Text(crow[1]));
        Assert.Equal(3m, Convert.ToDecimal(crow[2] ?? 0m));

        // إحصاء الحضور: CountDistinct للطلاب في حالة حاضر
        Att(s2, "حاضر", date: "2026-02-02"); Att(s3, "حاضر", date: "2026-02-02");
        var attStats = RunQuery("إحصاء الحضور حسب الحالة").ToDictionary(r => Values.Text(r[0]), r => r);
        Assert.Equal(2m, Convert.ToDecimal(attStats["حاضر"][1] ?? 0m));  // طالبان متميزان
        Assert.Equal(2m, Convert.ToDecimal(attStats["حاضر"][2] ?? 0m));  // سجلان

        // رسوم مستحقة: مرشح العملية يبقي المتبقي > 0 فقط
        Fee(s1, 100, paid: 40);
        Fee(s2, 100, paid: 100);
        var due = RunQuery("رسوم مستحقة");
        var drow = Assert.Single(due);
        Assert.Equal(60m, Convert.ToDecimal(drow[5] ?? 0m));
    }

    // ================================================================== E09 derived-stock library
    [Fact]
    public void E09_Library_Balance_Derived_And_Negative_Guard()
    {
        var b = Book("قصة المغامرات", minCopies: 1);
        BookMv("إيداع", b, 3, "2026-01-01");
        BookMv("استعارة", b, 2, "2026-01-02");
        var row = RunQuery("كشف المكتبة").Single(r => Values.Text(r[0]) == BookCode(b));
        Assert.Equal(1m, Convert.ToDecimal(row[5] ?? 0m));                 // 3 − 2
        Assert.Equal("منخفض", Values.Text(row[6]));                        // = الحد الأدنى

        // لقطات الكتاب خُتمت على الحركة عند الحفظ
        var mv = BookMv("استعارة", b, 1, "2026-01-03");
        Assert.Equal("قصة المغامرات", Values.Text(Get(BookMovements, mv)["BookTitleSnapshot"]));

        // استعارة أكثر من المتاح ممنوعة افتراضيًا
        Assert.ThrowsAny<HudHudException>(() => BookMv("استعارة", b, 5, "2026-01-04"));

        // تفعيل الإعداد يسمح بالسالب فعليًا
        SaveSettings(true);
        BookMv("استعارة", b, 5, "2026-01-04");
        var row2 = RunQuery("كشف المكتبة").Single(r => Values.Text(r[0]) == BookCode(b));
        Assert.Equal(-5m, Convert.ToDecimal(row2[5] ?? 0m));               // 3 − 2 − 1 − 5 = −5
        Assert.Equal("سالب — خطأ بيانات", Values.Text(row2[6]));
    }

    // ================================================================== E10 workflows
    [Fact]
    public async Task E10_Workflows_Status_Conditional_And_Manual_Approval()
    {
        var st = Student("طالب سير العمل");
        var fee = Fee(st, 100, paid: 0);
        Save(Fees, new() { ["PaidAmount"] = 100d }, id: fee); // الحالة تصبح مدفوعًا بالقاعدة عند التحديث
        Assert.Contains(_sys.Notifications.List(_admin), n => n.Title == "اكتمل سداد الرسوم");
        Assert.Contains(_sys.Tasks.List(_admin, TaskListFilter.All), t => (t.Title ?? "").Contains("أرشفة إيصال سداد"));

        var before = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => (t.Title ?? "").Contains("متابعة غياب الطالب"));
        Att(st, "غائب", date: "2026-02-05");
        Att(st, "حاضر", date: "2026-02-06");
        var after = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => (t.Title ?? "").Contains("متابعة غياب الطالب"));
        Assert.Equal(before + 1, after); // الغياب فقط يُنشئ مهمة

        // سير العمل اليدوي: اعتماد يوقف التشغيل (Waiting) وينشئ مهمة اعتماد
        var wf = _sys.Context.Design.Workflows.Single(w => w.Name == "اعتماد فاتورة الرسوم");
        var runId = await _sys.Workflows.StartManualAsync(wf, T(Fees), fee, _admin);
        Assert.NotNull(runId);
        Assert.Contains(_sys.Workflows.Runs(), r => r.Status == "Waiting");
        Assert.Contains(_sys.Tasks.List(_admin, TaskListFilter.All), t => (t.Title ?? "").Contains("اعتماد فاتورة رسوم الطالب"));
    }

    // ================================================================== E11 block graphs
    [Fact]
    public async Task E11_Block_Graphs_Validate_And_Run()
    {
        var g1 = _sys.Context.Design.BlockGraphs.Single(g => g.Name == "مراجعة الغياب المتكرر");
        var g2 = _sys.Context.Design.BlockGraphs.Single(g => g.Name == "إشعار بعدد الطلاب");
        Assert.DoesNotContain(_sys.Blocks.Validate(g1), i => i.IsError);
        Assert.DoesNotContain(_sys.Blocks.Validate(g2), i => i.IsError);

        var st = Student("طالب الكتل");
        Student("طالب الكتل ٢");
        Att(st, "غائب", date: "2026-02-07"); Att(st, "غائب", date: "2026-02-08"); Att(st, "حاضر", date: "2026-02-09");

        var tasksBefore = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => t.Title == "متابعة غياب مسجل");
        var r1 = await _sys.Blocks.RunAsync(g1, new BlockRunContext { Session = _admin });
        Assert.True(r1.Success, r1.Error);
        var tasksAfter = _sys.Tasks.List(_admin, TaskListFilter.All).Count(t => t.Title == "متابعة غياب مسجل");
        Assert.Equal(tasksBefore + 2, tasksAfter); // سجلّا غياب فقط (الحاضر مُستبعد بشرط data.query)

        var r2 = await _sys.Blocks.RunAsync(g2, new BlockRunContext { Session = _admin });
        Assert.True(r2.Success, r2.Error);
        Assert.Contains(_sys.Notifications.List(_admin), n => n.Title == "عدد الطلاب" && n.Body == "2");
    }

    // ================================================================== E12–E14 import, roles, persistence
    [Fact]
    public void E12_Package_Import_Full_Cycle()
    {
        var (path, sha) = EduMasterPackageBuilder.Build(Path.Combine(_env.Root, "edu.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "أكاديمية مستوردة", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(11, sys.Context.Design.Tables.Count);
            Assert.Equal(3, sys.Context.Design.Workflows.Count);
            Assert.Equal(2, sys.Context.Design.BlockGraphs.Count);
            Assert.Equal(7, sys.Context.Design.ComplexOperations.Count);
            Assert.True(sys.Context.Design.DerivedStock?.Enabled == true);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }

    [Fact]
    public void E13_Roles_Teacher_Exam_Only_Reader_Query_Only()
    {
        var teacherRole = _sys.Users.FindRole("معلم")!;
        var tname = "tc" + Math.Abs("معلم".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = tname, DisplayName = "معلم", RoleIds = [teacherRole.Id] }, "User@12345");
        var teacher = _sys.Login(tname, "User@12345");
        var st = Student("طالب الأدوار"); var su = Subject("الفيزياء");
        Assert.True(Exam(st, su, 90) > 0); // via admin first (fixture)
        Assert.True(Save(Exams, new() { ["StudentID"] = st, ["SubjectID"] = su, ["ExamName"] = "اختبار المعلم", ["Score"] = 70d }, teacher) > 0);
        Assert.ThrowsAny<HudHudException>(() => Fee(st, 10, s: teacher)); // المعلم لا يدير الرسوم

        var role = _sys.Users.FindRole("قراءة فقط")!;
        var rname = "ro" + Math.Abs("قراءة فقط".GetHashCode()) % 100000;
        _sys.Users.SaveUser(_admin, new UserAccount { UserName = rname, DisplayName = "قارئ", RoleIds = [role.Id] }, "User@12345");
        var reader = _sys.Login(rname, "User@12345");
        Assert.NotNull(RunQuery("أداء الطلاب", reader));                 // صلاحية العملية ممنوحة للقراءة فقط
        Assert.ThrowsAny<HudHudException>(() => Save(Students, new() { ["Name"] = "x", ["GuardianPhone"] = "1" }, reader));
    }

    [Fact]
    public void E14_Isolation_And_Persistence()
    {
        var (_, sys2, admin2) = _env.NewSystem("أكاديمية ثانية", EduMasterTemplate.Id);
        try
        {
            var b = Book("كتاب البقاء");
            BookMv("إيداع", b, 4, "2026-01-01");
            Assert.Equal(0, sys2.Records.Count(admin2, sys2.Context.Design.Table(Students)!));
            var sysId = _sys.Context.Info.SystemId;
            _env.Close(_sys);
            var (sys3, admin3) = _env.Open(sysId);
            try
            {
                var q = sys3.Context.Design.Queries.Single(x => x.Name == "كشف المكتبة");
                var row = Assert.Single(sys3.Queries.Run(admin3, q).Rows, r => Values.Text(r[1]) == "كتاب البقاء");
                Assert.Equal(4m, Convert.ToDecimal(row[5] ?? 0m)); // الرصيد أُعيد اشتقاقه بعد إعادة الفتح
            }
            finally { _env.Close(sys3); }
        }
        finally { _env.Close(sys2); }
    }

    [Fact]
    public void PackageExport_WhenRequested_Writes_Hh360File()
    {
        var dest = Environment.GetEnvironmentVariable("HH360_PACKAGE_OUT");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var (path, sha) = EduMasterPackageBuilder.Build(dest);
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);
        Assert.True(new FileInfo(path).Length > 0);
    }
}
