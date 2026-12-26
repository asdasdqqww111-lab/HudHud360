using System.IO;
using System.Windows;
using HudHud360.Core.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Infrastructure;

/// <summary>Centralized error handling: every UI error goes through here to be logged and shown in Arabic.</summary>
public static class ErrorHandler
{
    public static void Handle(Exception ex, string? context = null)
    {
        if (ex is AggregateException { InnerExceptions.Count: 1 } agg) ex = agg.InnerExceptions[0];
        var (title, message, log) = ex switch
        {
            ValidationFailedException v => ("تحقق من البيانات", string.Join("\n", v.Errors.Select(e => "• " + e.Message)), false),
            HudHudException { Category: ErrorCategory.Permission } h => ("صلاحية غير كافية", h.Message, true),
            HudHudException { Category: ErrorCategory.Validation or ErrorCategory.Conflict or ErrorCategory.NotFound or ErrorCategory.Expression } h => ("تنبيه", h.Message, false),
            HudHudException h => ("خطأ", h.Message, true),
            SqliteException s when s.SqliteErrorCode == 5 => ("قاعدة البيانات مشغولة", "قاعدة البيانات مستخدمة حالياً من عملية أخرى. أعد المحاولة بعد لحظات.", true),
            SqliteException s => ("خطأ في قاعدة البيانات", "حدث خطأ في قاعدة البيانات: " + s.Message, true),
            HudHud360.Office.Sheets.SheetProtectedException or HudHud360.Office.Sheets.CellValidationException => ("تنبيه", ex.Message, false),
            InvalidDataException => ("ملف غير صالح", ex.Message, false),
            ArgumentException or InvalidOperationException when ex.Source == "HudHud360.Office" => ("تنبيه", ex.Message, false),
            UnauthorizedAccessException => ("تعذر الوصول", "لا توجد صلاحية للوصول إلى الملف أو المجلد المطلوب.", true),
            IOException io => ("خطأ في الملفات", "تعذرت عملية الملف: " + io.Message, true),
            OperationCanceledException => ("أُلغيت العملية", "تم إلغاء العملية.", false),
            _ => ("خطأ غير متوقع", "حدث خطأ غير متوقع وتم تسجيله في سجل التطبيق.\n" + ex.Message, true)
        };
        if (log && AppHost.Services is not null) AppHost.Log("UI").LogError(ex, "{Context}", context ?? "UI");
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.Invoke(() => Ui.Error(message, title));
        else Ui.Error(message, title);
    }
}
