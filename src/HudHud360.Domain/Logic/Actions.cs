namespace HudHud360.Domain.Logic;

public enum ActionType
{
    // Data
    Add, Edit, Delete, Save, Search, Filter, Refresh, Duplicate, Archive, Restore, BulkUpdate, ChangeStatus, SetField, SetVariable,
    // Navigation
    OpenScreen, OpenForm, OpenRecord, OpenDialog, OpenTab, CloseScreen, NavigateBack,
    // Files
    AttachFile, OpenAttachment, ExportPdf, ExportXlsx, ExportCsv, Print, ImportData,
    // Operational
    Calculate, Validate, Confirm, ShowMessage, SendNotification, CreateTask, AssignUser, Approve, Reject, ReturnForCorrection,
    Backup, RestoreBackup, WriteAudit, RunWorkflow, RunBlockGraph,
    // Extensions (appended: stored designs keep their values)
    RunPluginFunction,
    // Warehouse module (1.5, appended)
    InventorySubmit, InventoryApprove, InventoryReject, InventoryPost, InventoryReverse, InventoryCancel, InventoryReopen,
    InventoryLoadCount, InventorySubmitCount, InventoryApproveCount, InventoryRejectCount, InventoryAdjustFromCount,
    InventoryItemCard, InventoryRebuild, InventoryIntegrityCheck,
    // HudHud Warehouse template (هدهد مخزن — atomic single-warehouse movements, appended)
    WarehouseInbound, WarehouseOutbound, WarehouseEditMovement, WarehouseCancel, WarehouseItemCard, WarehouseExportBalances,
    RunComplexOperation
}

/// <summary>One step of an ordered action sequence attached to a button, event, rule or workflow.</summary>
public sealed class ActionStep
{
    public string Id { get; set; } = Ids.New();
    public ActionType Type { get; set; }
    public Dictionary<string, string> Params { get; set; } = [];
    /// <summary>When true (default) a failure stops the remaining steps.</summary>
    public bool StopOnError { get; set; } = true;
    /// <summary>Optional safe expression; the step runs only when it evaluates to true.</summary>
    public string? Condition { get; set; }

    public string? P(string key) => Params.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public ActionStep Clone() => new() { Id = Ids.New(), Type = Type, Params = new(Params), StopOnError = StopOnError, Condition = Condition };
}

public static class ActionInfo
{
    public static readonly IReadOnlyDictionary<ActionType, string> ArabicNames = new Dictionary<ActionType, string>
    {
        [ActionType.Add] = "إضافة سجل", [ActionType.Edit] = "تعديل سجل", [ActionType.Delete] = "حذف سجل", [ActionType.Save] = "حفظ",
        [ActionType.Search] = "بحث", [ActionType.Filter] = "تصفية", [ActionType.Refresh] = "تحديث", [ActionType.Duplicate] = "تكرار سجل",
        [ActionType.Archive] = "أرشفة", [ActionType.Restore] = "استعادة من الأرشيف", [ActionType.BulkUpdate] = "تحديث جماعي",
        [ActionType.ChangeStatus] = "تغيير الحالة", [ActionType.SetField] = "تعيين قيمة حقل", [ActionType.SetVariable] = "تعيين متغير",
        [ActionType.OpenScreen] = "فتح شاشة", [ActionType.OpenForm] = "فتح نموذج", [ActionType.OpenRecord] = "فتح سجل",
        [ActionType.OpenDialog] = "فتح نافذة منبثقة", [ActionType.OpenTab] = "فتح تبويب", [ActionType.CloseScreen] = "إغلاق الشاشة",
        [ActionType.NavigateBack] = "رجوع", [ActionType.AttachFile] = "إرفاق ملف", [ActionType.OpenAttachment] = "فتح مرفق",
        [ActionType.ExportPdf] = "تصدير PDF", [ActionType.ExportXlsx] = "تصدير Excel", [ActionType.ExportCsv] = "تصدير CSV",
        [ActionType.Print] = "طباعة", [ActionType.ImportData] = "استيراد بيانات", [ActionType.Calculate] = "حساب",
        [ActionType.Validate] = "تحقق", [ActionType.Confirm] = "طلب تأكيد", [ActionType.ShowMessage] = "عرض رسالة",
        [ActionType.SendNotification] = "إرسال إشعار محلي", [ActionType.CreateTask] = "إنشاء مهمة", [ActionType.AssignUser] = "إسناد لمستخدم",
        [ActionType.Approve] = "اعتماد", [ActionType.Reject] = "رفض", [ActionType.ReturnForCorrection] = "إرجاع للتعديل",
        [ActionType.Backup] = "نسخ احتياطي", [ActionType.RestoreBackup] = "استعادة نسخة", [ActionType.WriteAudit] = "تسجيل حدث تدقيق",
        [ActionType.RunComplexOperation] = "تشغيل عملية معقدة",
        [ActionType.RunWorkflow] = "تشغيل سير عمل", [ActionType.RunBlockGraph] = "تشغيل مخطط كتل", [ActionType.RunPluginFunction] = "تشغيل دالة إضافة (معزولة)",
        [ActionType.InventorySubmit] = "مخزون: إرسال للاعتماد", [ActionType.InventoryApprove] = "مخزون: اعتماد المستند", [ActionType.InventoryReject] = "مخزون: رفض المستند",
        [ActionType.InventoryPost] = "مخزون: ترحيل المستند", [ActionType.InventoryReverse] = "مخزون: عكس المستند", [ActionType.InventoryCancel] = "مخزون: إلغاء المستند",
        [ActionType.InventoryReopen] = "مخزون: إعادة المرفوض لمسودة", [ActionType.InventoryLoadCount] = "مخزون: تحميل الرصيد الدفتري للجرد",
        [ActionType.InventorySubmitCount] = "مخزون: إرسال الجرد للاعتماد", [ActionType.InventoryApproveCount] = "مخزون: اعتماد الجرد", [ActionType.InventoryRejectCount] = "مخزون: رفض الجرد",
        [ActionType.InventoryAdjustFromCount] = "مخزون: إنشاء تسوية من الجرد", [ActionType.InventoryItemCard] = "مخزون: كرت الصنف",
        [ActionType.InventoryRebuild] = "مخزون: إعادة احتساب الأرصدة", [ActionType.InventoryIntegrityCheck] = "مخزون: فحص السلامة",
        [ActionType.WarehouseInbound] = "مخزن: حفظ حركة وارد", [ActionType.WarehouseOutbound] = "مخزن: حفظ حركة صادر",
        [ActionType.WarehouseEditMovement] = "مخزن: تعديل حركة", [ActionType.WarehouseCancel] = "مخزن: إلغاء حركة",
        [ActionType.WarehouseItemCard] = "مخزن: كرت الصنف وسجل حركاته",
        [ActionType.WarehouseExportBalances] = "مخزن: تصدير أرصدة المخزون",
    };
}
