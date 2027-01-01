using System.IO.Compression;
using HudHud360.Core.Common;
using HudHud360.Core.Expressions;
using HudHud360.Data.Records;
using HudHud360.Data.Schema;
using HudHud360.Domain.Data;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Security;
using HudHud360.Engines.System;
using HudHud360.Engines.Templates;
using HudHud360.Reporting;
using Xunit;

namespace HudHud360.Tests;

/// <summary>
/// Acceptance tests for «مكتب المخاطبات الرسمية» (OfficialCorrespondence): runtime-defined
/// identity profiles with uploaded images and issue-time snapshots, runtime document types,
/// templates with placeholder autofill, drafts without numbers, atomic issuance with
/// scoped/yearly numbering counters, details/attachments/custom-fields snapshots, cancel
/// with reason (numbers never reused), correction by linked draft copy, issued-document
/// reports reading snapshots only, real Word export, role enforcement, and package import.
/// </summary>
public sealed class OfficialCorrespondenceTemplateTests : IDisposable
{
    private const string Identities = "Identities", DocTypes = "DocumentTypes", DocTemplates = "DocumentTemplates",
        Documents = "Documents", DocDetails = "DocumentDetails", DocAttachments = "DocumentAttachments",
        FieldDefs = "FieldDefinitions", FieldValues = "DocumentFieldValues",
        Sequences = "NumberSequences", Settings = "OfficeSettings";

    private readonly TestEnv _env = new();
    private readonly SystemServices _sys;
    private readonly UserSession _admin;
    public void Dispose() => _env.Dispose();

    public OfficialCorrespondenceTemplateTests()
    {
        (_, _sys, _admin) = _env.NewSystem("", OfficialCorrespondenceTemplate.Id);
    }

    // ------------------------------------------------------------------ helpers
    private TableDef T(string name) => _sys.Context.Design.Table(name)!;
    private long Save(string table, Dictionary<string, object?> v, UserSession? s = null, long? id = null) => _sys.Records.Save(s ?? _admin, T(table), id, v).Id;
    private long Count(string table, UserSession? s = null) => _sys.Records.Count(s ?? _admin, T(table));
    private Dictionary<string, object?> Get(string table, long id) => _sys.Context.Repository.Get(T(table), id)!;
    private List<Dictionary<string, object?>> All(string table, UserSession? s = null) =>
        _sys.Records.List(s ?? _admin, new RecordQuery { Table = T(table), Limit = 1000 }).Rows.ToList();

    private long Identity(string display, string fullName = "أحمد الموظف", string org = "جهة الاختبار", Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?> { ["DisplayName"] = display, ["FullName"] = fullName, ["Organization"] = org, ["IsActive"] = true };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Identities, v);
    }

    private long DocType(string name, string scope = "مستقل لكل نوع", string prefix = "م/", int padding = 3, bool resetYearly = true, Dictionary<string, object?>? extra = null)
    {
        var v = new Dictionary<string, object?>
        {
            ["Name"] = name, ["IsActive"] = true, ["NumberingScope"] = scope,
            ["NumberPrefix"] = prefix, ["NumberPadding"] = padding, ["ResetYearly"] = resetYearly
        };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(DocTypes, v);
    }

    private long Doc(long typeId, long identityId, string subject = "موضوع الاختبار", string body = "نص الوثيقة التجريبي",
        Dictionary<string, object?>? extra = null, UserSession? s = null)
    {
        var v = new Dictionary<string, object?>
        {
            ["TypeId"] = typeId, ["IdentityId"] = identityId, ["Subject"] = subject, ["Body"] = body, ["Status"] = "مسودة"
        };
        if (extra is not null) foreach (var kv in extra) v[kv.Key] = kv.Value;
        return Save(Documents, v, s);
    }

    private async Task<string> RunOp(string english, Dictionary<string, object?> args, UserSession? s = null)
    {
        var op = _sys.Context.Design.ComplexOperations.Single(o => o.EnglishName == english);
        var r = await _sys.Operations.RunAsync(s ?? _admin, op.OperationId, args);
        return Values.Text(r.Outputs["Result"]);
    }

    private Task<string> Issue(long docId, UserSession? s = null) => RunOp("IssueDocument", new() { ["DocumentId"] = docId }, s);

    private static int Year => DateTime.Today.Year;

    private string AddAttachmentFile(string fileName, byte[] bytes, string table, long recordId, string field)
    {
        var path = Path.Combine(_env.Root, fileName);
        File.WriteAllBytes(path, bytes);
        var info = _sys.Attachments.Add(_admin, path, T(table).Id, recordId, T(table).Field(field)!.Id);
        return info.Id;
    }
    private static readonly byte[] Png1x1 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8Xw8AAwMCAO+ip1sAAAAASUVORK5CYII=");

    private List<string> ReportCells(string reportName, ConditionNode? filter = null)
    {
        var def = _sys.Context.Design.Reports.Single(r => r.Name == reportName);
        var data = _sys.BuildReport(_admin, () => ReportDataBuilder.Build(_sys, _admin, def, filter));
        return data.Groups.SelectMany(g => g.Rows).SelectMany(r => r).ToList();
    }

    // ================================================================== OC01 structure
    [Fact]
    public void OC01_Template_Registered_System_Created_Empty_And_Design_Valid()
    {
        var tpl = TemplateCatalog.Find(OfficialCorrespondenceTemplate.Id)!;
        Assert.Equal(OfficialCorrespondenceTemplate.Name, tpl.Name);
        Assert.Equal(OfficialCorrespondenceTemplate.SystemName, _sys.Context.Info.Name);
        Assert.Empty(DesignValidator.Validate(_sys.Context.Design));
        Assert.All(_sys.Context.Design.Tables, t => Assert.Equal(0, Count(t.Name)));

        var d = _sys.Context.Design;
        Assert.Equal(10, d.Tables.Count);
        Assert.Equal(7, d.Screens.Count);
        Assert.Equal(9, d.Reports.Count);
        Assert.Equal(4, d.ComplexOperations.Count); // Issue + Cancel + Copy + ExportWord
        Assert.Equal(7, d.Queries.Count); // 4 original + 3 browse queries
        Assert.Equal(4, OfficialCorrespondenceTemplate.Build().Roles.Count);
        // previous templates stay untouched and independent
        Assert.NotNull(TemplateCatalog.Find(MakhzanNewTemplate.Id));
        Assert.NotNull(TemplateCatalog.Find(HusseinNewTemplate.Id));
        Assert.NotNull(TemplateCatalog.Find(SmartInventoryTemplate.Id));
    }

    // ================================================================== OC02 identity images + snapshot immutability (§29.1)
    [Fact]
    public async Task OC02_Identity_Images_Uploaded_And_Issued_Snapshot_Immutable()
    {
        var idn = Identity("هوية المدير", fullName: "مدير الإدارة", org: "جهة الاختبار الرسمية",
            extra: new() { ["JobTitle"] = "مدير عام", ["Department"] = "الإدارة العامة" });
        var logoId = AddAttachmentFile("logo1.png", Png1x1, Identities, idn, "LogoImage");
        var sigId = AddAttachmentFile("sig1.png", Png1x1, Identities, idn, "SignatureImage");
        Save(Identities, new() { ["LogoImage"] = logoId, ["SignatureImage"] = sigId }, id: idn);

        // the uploaded file truly persists as a managed attachment
        var info = _sys.Attachments.Get(logoId);
        Assert.NotNull(info);
        Assert.True(File.Exists(_sys.Attachments.FullPath(info!)));
        Assert.False(string.IsNullOrWhiteSpace(info!.Sha256));

        var type = DocType("كتاب رسمي");
        var doc = Doc(type, idn, extra: new() { ["ShowLogo"] = true, ["ShowSignature"] = true });
        await Issue(doc);
        var issued = Get(Documents, doc);
        Assert.Equal("مدير الإدارة", Values.Text(issued["SenderNameSnapshot"]));
        Assert.Equal("مدير عام", Values.Text(issued["SenderTitleSnapshot"]));
        Assert.Equal(logoId, Values.Text(issued["LogoImageSnapshot"]));
        Assert.Equal(sigId, Values.Text(issued["SignatureImageSnapshot"]));
        Assert.True(Convert.ToBoolean(issued["ShowLogoSnapshot"]));
        Assert.True(Convert.ToBoolean(issued["ShowSignatureSnapshot"]));

        // edit identity afterwards: name + replacement logo — issued snapshot must not move
        var logo2 = AddAttachmentFile("logo2.png", Png1x1, Identities, idn, "LogoImage");
        Save(Identities, new() { ["FullName"] = "مدير معيّن حديثًا", ["LogoImage"] = logo2 }, id: idn);
        var after = Get(Documents, doc);
        Assert.Equal("مدير الإدارة", Values.Text(after["SenderNameSnapshot"]));
        Assert.Equal(logoId, Values.Text(after["LogoImageSnapshot"]));
    }

    // ================================================================== OC03 runtime type + field definitions (§29.2)
    [Fact]
    public void OC03_Runtime_Document_Type_And_Custom_Field_Definitions()
    {
        var type = DocType("مذكرة إدارية", prefix: "ذ/", padding: 4);
        var req = Save(FieldDefs, new()
        {
            ["DocumentTypeId"] = type, ["FieldName"] = "رقم القيد الداخلي", ["FieldCode"] = "INTERNAL_NO",
            ["FieldKind"] = "نص قصير", ["IsRequired"] = true, ["ShowInPrint"] = true, ["IsActive"] = true
        });
        var opt = Save(FieldDefs, new()
        {
            ["DocumentTypeId"] = type, ["FieldName"] = "ملاحظة إضافية", ["FieldCode"] = "EXTRA_NOTE",
            ["FieldKind"] = "نص طويل", ["IsRequired"] = false, ["ShowInPrint"] = false, ["IsActive"] = true
        });
        Assert.Equal(type, Convert.ToInt64(Get(FieldDefs, req)["DocumentTypeId"]));
        Assert.Equal("INTERNAL_NO", Values.Text(Get(FieldDefs, req)["FieldCode"]));

        var idn = Identity("هوية الأمين");
        var doc = Doc(type, idn, subject: "مذكرة تجريبية");
        Save(FieldValues, new() { ["DocumentId"] = doc, ["FieldDefinitionId"] = req, ["ValueText"] = "قيد-77" });
        Save(FieldValues, new() { ["DocumentId"] = doc, ["FieldDefinitionId"] = opt, ["ValueText"] = "ملاحظة داخلية" });

        // editing the type afterwards does not disturb existing drafts
        Save(DocTypes, new() { ["NumberPrefix"] = "معدّلة/" }, id: type);
        var reopened = Get(Documents, doc);
        Assert.Equal(type, Convert.ToInt64(reopened["TypeId"]));
        Assert.Equal(2, All(FieldValues).Count);
    }

    // ================================================================== OC04 template autofill + version snapshot (§29.3)
    [Fact]
    public async Task OC04_Template_Placeholders_Autofill_And_Version_Snapshot()
    {
        var idn = Identity("هوية المرسل", fullName: "سارة المُرسِلة", org: "مؤسسة الاختبار");
        Save(Identities, new() { ["JobTitle"] = "رئيس قسم", ["Administration"] = "الإدارة", ["Department"] = "الشؤون الإدارية" }, id: idn);
        var type = DocType("تعميم");
        var tpl = Save(DocTemplates, new()
        {
            ["Name"] = "قالب التعميم الأساسي", ["DocumentTypeId"] = type,
            ["BodyTemplate"] = "إلى {المخاطب} — {المسؤول}\nالموضوع: {الموضوع}\nمن {المرسل} ({المسمى}) — {الجهة} / {الإدارة} / {القسم}\nالمرجع: {المرجع} — التاريخ: {التاريخ}",
            ["ShowSignature"] = true, ["ShowStamp"] = false, ["Version"] = 1, ["IsActive"] = true
        });

        var doc = Save(Documents, new Dictionary<string, object?>
        {
            ["TypeId"] = type, ["TemplateId"] = tpl, ["IdentityId"] = idn, ["Status"] = "مسودة",
            ["Subject"] = "تعميم ساعات العمل", ["Addressee"] = "جميع الإدارات", ["AddresseePerson"] = "مديرو الإدارات",
            ["ReferenceNo"] = "مرجع-5", ["DocDate"] = new DateTime(2026, 1, 15)
            // Body مقصودًا فارغًا ليُطبَّق القالب
        });
        var filled = Get(Documents, doc);
        var body = Values.Text(filled["Body"]);
        Assert.Contains("جميع الإدارات", body);
        Assert.Contains("مديرو الإدارات", body);
        Assert.Contains("تعميم ساعات العمل", body);
        Assert.Contains("سارة المُرسِلة", body);
        Assert.Contains("رئيس قسم", body);
        Assert.Contains("مؤسسة الاختبار", body);
        Assert.Contains("مرجع-5", body);
        Assert.True(body.Contains("2026/01/15") || body.Contains("2026-01-15"), $"date placeholder expected, got: {body}");
        Assert.DoesNotContain("{الموضوع}", body);
        Assert.True(Convert.ToBoolean(filled["ShowSignature"]));
        Assert.False(Convert.ToBoolean(filled["ShowStamp"]));

        await Issue(doc);
        Save(DocTemplates, new() { ["BodyTemplate"] = "نص معدّل لاحقًا", ["Version"] = 2 }, id: tpl);
        var after = Get(Documents, doc);
        Assert.Equal("قالب التعميم الأساسي", Values.Text(after["TemplateNameSnapshot"]));
        Assert.Equal(1, Convert.ToInt32(after["TemplateVersionSnapshot"]));
        Assert.Contains("تعميم ساعات العمل", Values.Text(after["BodySnapshot"]));
        Assert.DoesNotContain("نص معدّل لاحقًا", Values.Text(after["BodySnapshot"]));
    }

    // ================================================================== OC05 issue memo full cycle (§29.4)
    [Fact]
    public async Task OC05_Issue_Memo_Number_Status_Register_And_Persistence()
    {
        var idn = Identity("هوية الإصدار");
        var type = DocType("مذكرة إدارية");
        var doc = Doc(type, idn, subject: "طلب اعتماد إجازة", body: "يُطلب اعتماد إجازة الموظف المذكور.",
            extra: new() { ["Addressee"] = "إدارة الموارد البشرية", ["ReferenceNo"] = "طلب-1" });

        var draft = Get(Documents, doc);
        Assert.Equal("مسودة", Values.Text(draft["Status"]));
        Assert.True(string.IsNullOrWhiteSpace(Values.Text(draft["Number"]))); // لا رقم قبل الإصدار

        var number = await Issue(doc);
        Assert.Equal($"م/001/{Year}", number);
        var issued = Get(Documents, doc);
        Assert.Equal("صادرة", Values.Text(issued["Status"]));
        Assert.Equal(number, Values.Text(issued["Number"]));
        Assert.False(string.IsNullOrWhiteSpace(Values.Text(issued["IssuedAt"])));
        Assert.Equal(_admin.UserName, Values.Text(issued["IssuedBy"]));
        Assert.Contains("طلب اعتماد إجازة", Values.Text(issued["BodySnapshot"]));

        var register = _sys.Queries.Run(_admin, _sys.Context.Design.Queries.Single(q => q.Name == "سجل الوثائق الصادرة"));
        Assert.Contains(register.Rows, r => Values.Text(r[0]) == number);
    }

    // ================================================================== OC06 order details snapshot (§29.5)
    [Fact]
    public async Task OC06_Order_Details_And_Attachments_Snapshotted_Verbatim()
    {
        var idn = Identity("هوية الطلبية");
        var type = DocType("طلبية احتياج", prefix: "ط/", padding: 4);
        var doc = Doc(type, idn, subject: "طلبية احتياجات الربع الأول", body: "نطلب توفير الاحتياجات التالية:",
            extra: new() { ["RequestReason"] = "احتياج تشغيلي مجدول" });
        Save(DocDetails, new() { ["DocumentId"] = doc, ["LineNo"] = 1, ["ItemName"] = "ورق تصوير", ["Quantity"] = 10d, ["Unit"] = "رزمة" });
        Save(DocDetails, new() { ["DocumentId"] = doc, ["LineNo"] = 2, ["ItemName"] = "حبر طابعة", ["Description"] = "أزرق", ["Quantity"] = 3d, ["Unit"] = "علبة", ["LineNotes"] = "عاجل" });
        Save(DocAttachments, new() { ["DocumentId"] = doc, ["Title"] = "موافقة الإدارة المالية", ["ShowInPrint"] = true });
        Save(DocAttachments, new() { ["DocumentId"] = doc, ["Title"] = "مسودة داخلية", ["ShowInPrint"] = false });

        await Issue(doc);
        var issued = Get(Documents, doc);
        var details = Values.Text(issued["DetailsSnapshot"]);
        Assert.Contains("ورق تصوير", details);
        Assert.Contains("10", details);
        Assert.Contains("رزمة", details);
        Assert.Contains("حبر طابعة", details);
        Assert.Contains("علبة", details);
        Assert.Contains("عاجل", details);
        var atts = Values.Text(issued["AttachmentsSnapshot"]);
        Assert.Contains("موافقة الإدارة المالية", atts);
        Assert.DoesNotContain("مسودة داخلية", atts); // غير المعروض لا يُختم
    }

    // ================================================================== OC07 numbering scopes and no reuse (§29.6)
    [Fact]
    public async Task OC07_Numbering_PerType_And_Unified_Counters_No_Reuse()
    {
        var idn = Identity("هوية الترقيم");
        var memo = DocType("مذكرة", prefix: "م/", padding: 3);
        var order = DocType("طلبية", prefix: "ط/", padding: 4);
        var unified = DocType("كتاب عام", scope: "موحد لكل الوثائق", prefix: "", padding: 4, resetYearly: false);
        var unifiedCan = DocType("كتاب وارد", scope: "موحد لكل الوثائق", prefix: "", padding: 4, resetYearly: false);

        var d1 = Doc(memo, idn); var d2 = Doc(order, idn); var d3 = Doc(memo, idn);
        Assert.Equal($"م/001/{Year}", await Issue(d1));
        Assert.Equal($"ط/0001/{Year}", await Issue(d2));
        Assert.Equal($"م/002/{Year}", await Issue(d3));

        var u1 = Doc(unified, idn); var u2 = Doc(unifiedCan, idn);
        Assert.Equal($"0001/{Year}", await Issue(u1));
        Assert.Equal($"0002/{Year}", await Issue(u2)); // عداد موحد واحد عبر الأنواع

        // إلغاء لا يعيد استخدام الرقم أبدًا
        await RunOp("CancelDocument", new() { ["DocumentId"] = d1, ["CancelReason"] = "إلغاء اختبار الترقيم" });
        var d4 = Doc(memo, idn);
        Assert.Equal($"م/003/{Year}", await Issue(d4));

        var seqs = All(Sequences);
        Assert.Contains(seqs, r => Values.Text(r["ScopeKey"]) == $"TYPE-{memo}" && Convert.ToInt32(r["SeqYear"]) == Year && Convert.ToInt32(r["LastValue"]) == 3);
        Assert.Contains(seqs, r => Values.Text(r["ScopeKey"]) == "ALL" && Convert.ToInt32(r["SeqYear"]) == 0 && Convert.ToInt32(r["LastValue"]) == 2);
    }

    // ================================================================== OC08 drafts (§29.7)
    [Fact]
    public async Task OC08_Drafts_Incomplete_Save_Delete_And_Issued_Delete_Protection()
    {
        var idn = Identity("هوية المسودات");
        var type = DocType("تقرير");
        // مسودة ناقصة (بلا موضوع ولا نص) تُحفظ
        var draft = Save(Documents, new() { ["TypeId"] = type, ["IdentityId"] = idn, ["Status"] = "مسودة" });
        Assert.True(string.IsNullOrWhiteSpace(Values.Text(Get(Documents, draft)["Number"])));

        // حذف مسودة مسموح
        var deletable = Doc(type, idn, subject: "مسودة للحذف");
        _sys.Records.Delete(_admin, T(Documents), deletable, "حذف مسودة تجريبية");
        Assert.Equal(1, Count(Documents));

        // إكمال المسودة الناقصة وإصدارها
        Save(Documents, new() { ["Subject"] = "تقرير مكتمل", ["Body"] = "محتوى التقرير الكامل." }, id: draft);
        await Issue(draft);
        Assert.Equal("صادرة", Values.Text(Get(Documents, draft)["Status"]));

        // حذف الصادرة والملغاة ممنوع
        Assert.ThrowsAny<Exception>(() => _sys.Records.Delete(_admin, T(Documents), draft, "محاولة حذف صادرة"));
    }

    // ================================================================== OC09 correction and cancel (§29.8)
    [Fact]
    public async Task OC09_Correction_Copy_Linked_And_Cancel_With_Reason()
    {
        var idn = Identity("هوية التصحيح");
        var type = DocType("قرار");
        var original = Doc(type, idn, subject: "قرار أصلي", body: "نص القرار الأصلي.");
        Save(DocDetails, new() { ["DocumentId"] = original, ["LineNo"] = 1, ["ItemName"] = "بند أصلي", ["Quantity"] = 1d, ["Unit"] = "قطعة" });
        var number = await Issue(original);

        // النسخ كمسودة تصحيح مرتبطة
        var copyResult = await RunOp("CopyDocumentAsDraft", new() { ["DocumentId"] = original });
        Assert.Contains("مسودة", copyResult);
        var copy = All(Documents).Single(r => Convert.ToInt64(r["CorrectsDocumentId"] ?? 0) == original);
        var copyId = Convert.ToInt64(copy["id"]);
        Assert.Equal("مسودة", Values.Text(copy["Status"]));
        Assert.True(string.IsNullOrWhiteSpace(Values.Text(copy["Number"])));
        Assert.Equal(1, All(DocDetails).Count(r => Convert.ToInt64(r["DocumentId"]) == copyId));

        // تعديل النسخة وإصدارها برقم مستقل — الأصل كما هو
        Save(Documents, new() { ["Subject"] = "قرار مصحّح", ["Body"] = "نص القرار المصحّح." }, id: copyId);
        var copyNumber = await Issue(copyId);
        Assert.NotEqual(number, copyNumber);
        var origAfter = Get(Documents, original);
        Assert.Equal("صادرة", Values.Text(origAfter["Status"]));
        Assert.Equal("قرار أصلي", Values.Text(origAfter["Subject"]));

        // الإلغاء بسبب مع الاحتفاظ بالرقم
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("CancelDocument", new() { ["DocumentId"] = original }));
        await RunOp("CancelDocument", new() { ["DocumentId"] = original, ["CancelReason"] = "صدور قرار بديل برقم " + copyNumber });
        var cancelled = Get(Documents, original);
        Assert.Equal("ملغاة", Values.Text(cancelled["Status"]));
        Assert.Equal(number, Values.Text(cancelled["Number"]));
        Assert.Equal(_admin.UserName, Values.Text(cancelled["CancelledBy"]));
        Assert.Contains("بديل", Values.Text(cancelled["CancelReason"]));

        // لا إلغاء لمسودة، ولا إصدار مزدوج
        var draft2 = Doc(type, idn);
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("CancelDocument", new() { ["DocumentId"] = draft2, ["CancelReason"] = "x" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Issue(copyId));
    }

    // ================================================================== OC10 reports read snapshots (§29.9)
    [Fact]
    public async Task OC10_Reports_Print_Snapshots_Not_Live_Edits()
    {
        var idn = Identity("هوية التقارير");
        var type = DocType("إفادة");
        var doc = Doc(type, idn, subject: "إفادة عمل", body: "نشهد بأن المذكور على رأس عمله.");
        var number = await Issue(doc);

        // تعديل النص الحي بعد الإصدار — المطبوع يبقى من اللقطة
        Save(Documents, new() { ["Body"] = "نص معدّل لاحقًا لا يجب أن يظهر في النسخة الصادرة." }, id: doc);
        var cells = ReportCells("RptDocumentIssued", ConditionNode.Compare("Number", CompareOp.Equals, number));
        Assert.Contains(cells, c => c.Contains("نشهد بأن المذكور على رأس عمله"));
        Assert.DoesNotContain(cells, c => c.Contains("نص معدّل لاحقًا"));

        var def = _sys.Context.Design.Reports.Single(r => r.Name == "RptDocumentCancelled");
        var cancelledData = _sys.BuildReport(_admin, () => ReportDataBuilder.Build(_sys, _admin, def));
        Assert.Contains("ملغاة", cancelledData.Subtitle ?? "");
        var draftDef = _sys.Context.Design.Reports.Single(r => r.Name == "RptDocumentDraft");
        var draftData = _sys.BuildReport(_admin, () => ReportDataBuilder.Build(_sys, _admin, draftDef));
        Assert.Contains("مسودة", draftData.Subtitle ?? "");

        var registerCells = ReportCells("RptRegister");
        Assert.Contains(registerCells, c => c == number);
    }

    // ================================================================== OC11 attachments (§29.10)
    [Fact]
    public async Task OC11_Attachments_Persist_With_Issued_Document_And_Blocked_Types()
    {
        var idn = Identity("هوية المرفقات");
        var type = DocType("طلب صرف");
        var doc = Doc(type, idn, subject: "طلب صرف مستحقات");
        var attRow = Save(DocAttachments, new() { ["DocumentId"] = doc, ["Title"] = "كشف الاستحقاق", ["ShowInPrint"] = true });
        var pdfId = AddAttachmentFile("statement.pdf", System.Text.Encoding.UTF8.GetBytes("%PDF-1.4\nاختبار"), DocAttachments, attRow, "AttachedFile");
        Save(DocAttachments, new() { ["AttachedFile"] = pdfId }, id: attRow);

        await Issue(doc);
        var info = _sys.Attachments.Get(pdfId);
        Assert.NotNull(info);
        Assert.Equal("statement.pdf", info!.FileName);
        Assert.True(File.Exists(_sys.Attachments.FullPath(info)));
        Assert.Contains("كشف الاستحقاق", Values.Text(Get(Documents, doc)["AttachmentsSnapshot"]));

        // الأنواع التنفيذية المحظورة أمنيًا مرفوضة من خدمة المرفقات
        var exePath = Path.Combine(_env.Root, "evil.exe");
        File.WriteAllBytes(exePath, [1, 2, 3]);
        Assert.ThrowsAny<Exception>(() => _sys.Attachments.Add(_admin, exePath, T(DocAttachments).Id, attRow, T(DocAttachments).Field("AttachedFile")!.Id));
    }

    // ================================================================== OC12 atomicity & double issue (§29.11)
    [Fact]
    public async Task OC12_Failed_Issue_Leaves_No_Number_Or_Counter_Trace()
    {
        var idn = Identity("هوية الذرية");
        var type = DocType("إنذار إداري", prefix: "إ/", padding: 3);

        var incomplete = Save(Documents, new() { ["TypeId"] = type, ["IdentityId"] = idn, ["Status"] = "مسودة", ["Body"] = "بلا موضوع" });
        await Assert.ThrowsAnyAsync<Exception>(() => Issue(incomplete));
        var after = Get(Documents, incomplete);
        Assert.Equal("مسودة", Values.Text(after["Status"]));
        Assert.True(string.IsNullOrWhiteSpace(Values.Text(after["Number"])));
        Assert.Empty(All(Sequences)); // لم يُفتح تسلسل أصلًا عند فشل التحقق

        var good = Doc(type, idn, subject: "إنذار أول", body: "نص الإنذار.");
        Assert.Equal($"إ/001/{Year}", await Issue(good));
        await Assert.ThrowsAnyAsync<Exception>(() => Issue(good)); // منع الإصدار المكرر
        var seq = Assert.Single(All(Sequences));
        Assert.Equal(1, Convert.ToInt32(seq["LastValue"])); // العداد تقدّم مرة واحدة فقط
    }

    // ================================================================== OC13 custom fields enforcement
    [Fact]
    public async Task OC13_Required_Custom_Field_Enforced_At_Issue_And_Snapshotted()
    {
        var idn = Identity("هوية الحقول");
        var type = DocType("طلب موافقة");
        var req = Save(FieldDefs, new()
        {
            ["DocumentTypeId"] = type, ["FieldName"] = "جهة الاعتماد", ["FieldCode"] = "APPROVER",
            ["FieldKind"] = "نص قصير", ["IsRequired"] = true, ["ShowInPrint"] = true, ["IsActive"] = true
        });
        var doc = Doc(type, idn, subject: "طلب موافقة على شراء", body: "نطلب الموافقة على الشراء المرفق.");

        await Assert.ThrowsAnyAsync<Exception>(() => Issue(doc)); // حقل إلزامي بلا قيمة
        Assert.Equal("مسودة", Values.Text(Get(Documents, doc)["Status"]));

        Save(FieldValues, new() { ["DocumentId"] = doc, ["FieldDefinitionId"] = req, ["ValueText"] = "الإدارة المالية" });
        await Issue(doc);
        var snapshot = Values.Text(Get(Documents, doc)["CustomFieldsSnapshot"]);
        Assert.Contains("جهة الاعتماد", snapshot);
        Assert.Contains("الإدارة المالية", snapshot);

        // تعديل القيمة بعد الإصدار لا يغيّر اللقطة
        var valRow = Assert.Single(All(FieldValues));
        Save(FieldValues, new() { ["ValueText"] = "جهة أخرى" }, id: Convert.ToInt64(valRow["id"]));
        Assert.Contains("الإدارة المالية", Values.Text(Get(Documents, doc)["CustomFieldsSnapshot"]));
    }

    // ================================================================== OC14 Word export (§29.9)
    [Fact]
    public async Task OC14_Word_Export_Writes_Real_Docx_From_Saved_Copy()
    {
        var idn = Identity("هوية التصدير", fullName: "مُصدِّر الوثائق");
        var type = DocType("كتاب إحالة", prefix: "أ/", padding: 3);
        var doc = Doc(type, idn, subject: "كتاب إحالة الملف", body: "نحيل إليكم الملف المرفق للاعتماد.",
            extra: new() { ["Addressee"] = "إدارة الشؤون القانونية" });
        Save(DocDetails, new() { ["DocumentId"] = doc, ["LineNo"] = 1, ["ItemName"] = "ملف القضية ٤٢", ["Quantity"] = 1d, ["Unit"] = "ملف" });
        var number = await Issue(doc);

        var path = await RunOp("ExportDocumentWord", new() { ["DocumentId"] = doc });
        Assert.True(File.Exists(path), $"Expected exported docx at {path}");
        Assert.True(new FileInfo(path).Length > 0);
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("كتاب إحالة الملف", xml);
        Assert.Contains(number, xml);
        Assert.Contains("ملف القضية", xml);
        Assert.Contains("مُصدِّر الوثائق", xml);
    }

    // ================================================================== OC15 roles enforced (§24)
    [Fact]
    public async Task OC15_Roles_Enforced_In_Operations()
    {
        var idn = Identity("هوية الأدوار");
        var type = DocType("مذكرة صلاحيات");
        var doc = Doc(type, idn, subject: "وثيقة الصلاحيات", body: "نص للاختبار.");

        UserSession MakeUser(string roleName, string prefix)
        {
            var role = _sys.Users.FindRole(roleName)!;
            var name = prefix + Math.Abs(roleName.GetHashCode()) % 100000;
            _sys.Users.SaveUser(_admin, new UserAccount { UserName = name, DisplayName = roleName, RoleIds = [role.Id] }, "User@12345");
            return _sys.Login(name, "User@12345");
        }

        var editor = MakeUser("محرر الوثائق", "edoc");
        Assert.Equal($"م/001/{Year}", await Issue(doc, editor)); // المحرر يصدر
        await Assert.ThrowsAnyAsync<Exception>(() => RunOp("CancelDocument", new() { ["DocumentId"] = doc, ["CancelReason"] = "محاولة محرر" }, editor)); // لكن لا يلغي

        var issuer = MakeUser("مسؤول الإصدار", "idoc");
        await RunOp("CancelDocument", new() { ["DocumentId"] = doc, ["CancelReason"] = "إلغاء مسؤول الإصدار" }, issuer);
        Assert.Equal("ملغاة", Values.Text(Get(Documents, doc)["Status"]));

        var reader = MakeUser("قارئ", "rdoc");
        var draft = Doc(type, idn, subject: "مسودة القارئ", body: "نص.");
        await Assert.ThrowsAnyAsync<Exception>(() => Issue(draft, reader));
        Assert.ThrowsAny<Exception>(() => Doc(type, idn, subject: "محاولة قارئ", body: "x", s: reader));
        var wordPath = await RunOp("ExportDocumentWord", new() { ["DocumentId"] = doc }, reader); // القارئ يصدّر فقط
        Assert.True(File.Exists(wordPath));
    }

    // ================================================================== OC16 screens wiring + package import cycle
    [Fact]
    public void OC16_Screens_Wiring_And_Package_Import_Full_Cycle()
    {
        var d = _sys.Context.Design;
        foreach (var n in new[] { "DashboardScreen", "CreateDocumentScreen", "DocumentsScreen", "TypesTemplatesScreen", "IdentityScreen", "ReportsScreen", "SettingsScreen" })
            Assert.Contains(d.Screens, s => s.Name == n);

        var settingsScreen = d.Screens.Single(s => s.Name == "SettingsScreen");
        Assert.Contains(settingsScreen.FindComponent("btnBackup")!.Events["Click"], a => a.Type == ActionType.Backup);
        Assert.Contains(settingsScreen.FindComponent("btnRestore")!.Events["Click"], a => a.Type == ActionType.RestoreBackup);

        var docsScreen = d.Screens.Single(s => s.Name == "DocumentsScreen");
        Assert.Contains(docsScreen.FindComponent("btnIssue")!.Events["Click"], a => a.Type == ActionType.RunComplexOperation);
        Assert.Contains(docsScreen.FindComponent("btnCancel")!.Events["Click"], a => a.Type == ActionType.RunComplexOperation);
        Assert.Contains(docsScreen.FindComponent("btnWord")!.Events["Click"], a => a.Type == ActionType.RunComplexOperation);

        var reportsScreen = d.Screens.Single(s => s.Name == "ReportsScreen");
        Assert.Contains(reportsScreen.Components.SelectMany(c => c.Events.Values).SelectMany(e => e), a => a.Type == ActionType.ExportPdf);

        var reportNames = d.Reports.Select(r => r.Name).ToHashSet();
        foreach (var n in new[] { "RptDocumentIssued", "RptDocumentCancelled", "RptDocumentDraft", "RptRegister", "RptByType", "RptCancelledList", "RptDrafts", "RptSequences", "RptCorrections" })
            Assert.Contains(n, reportNames);

        var (path, sha) = OfficialCorrespondencePackageBuilder.Build(Path.Combine(_env.Root, "correspondence.hh360"));
        Assert.True(File.Exists(path));
        Assert.Equal(64, sha.Length);

        var info = _env.Platform.ImportPackageCore(path, newName: "مكتب المخاطبات المستورد", adminUser: "admin", adminPassword: TestEnv.AdminPassword);
        var (sys, admin) = _env.Open(info.SystemId);
        try
        {
            Assert.Empty(DesignValidator.Validate(sys.Context.Design));
            Assert.Equal(10, sys.Context.Design.Tables.Count);
            Assert.Equal(4, sys.Context.Design.ComplexOperations.Count);
            Assert.All(sys.Context.Design.Tables, t => Assert.Equal(0, sys.Records.Count(admin, t)));
        }
        finally { _env.Close(sys); }
    }
}
