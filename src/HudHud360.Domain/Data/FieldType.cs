namespace HudHud360.Domain.Data;

/// <summary>All supported field types (30). Names are stable and persisted in JSON.</summary>
public enum FieldType
{
    ShortText, LongText, RichText, Integer, Decimal, Money, Percent, Date, Time, DateTime,
    Boolean, SingleChoice, MultiChoice, Email, Phone, Url, AutoNumber, Image, File, Relation,
    Calculated, Formula, QrCode, Barcode, Signature, Rating, Color, GeoLocation, Duration, Secret
}

public static class FieldTypeInfo
{
    public static readonly IReadOnlyDictionary<FieldType, string> ArabicNames = new Dictionary<FieldType, string>
    {
        [FieldType.ShortText] = "نص قصير", [FieldType.LongText] = "نص طويل", [FieldType.RichText] = "نص منسق",
        [FieldType.Integer] = "عدد صحيح", [FieldType.Decimal] = "عدد عشري", [FieldType.Money] = "مبلغ مالي",
        [FieldType.Percent] = "نسبة مئوية", [FieldType.Date] = "تاريخ", [FieldType.Time] = "وقت",
        [FieldType.DateTime] = "تاريخ ووقت", [FieldType.Boolean] = "نعم/لا", [FieldType.SingleChoice] = "قائمة اختيار واحدة",
        [FieldType.MultiChoice] = "قائمة اختيار متعددة", [FieldType.Email] = "بريد إلكتروني", [FieldType.Phone] = "رقم هاتف",
        [FieldType.Url] = "رابط إلكتروني", [FieldType.AutoNumber] = "رقم تلقائي", [FieldType.Image] = "صورة",
        [FieldType.File] = "ملف مرفق", [FieldType.Relation] = "علاقة بجدول آخر", [FieldType.Calculated] = "حقل محسوب",
        [FieldType.Formula] = "معادلة", [FieldType.QrCode] = "رمز QR", [FieldType.Barcode] = "باركود",
        [FieldType.Signature] = "توقيع مرسوم", [FieldType.Rating] = "تقييم", [FieldType.Color] = "لون",
        [FieldType.GeoLocation] = "موقع جغرافي", [FieldType.Duration] = "مدة زمنية", [FieldType.Secret] = "قيمة سرية",
    };

    /// <summary>Formula fields are evaluated at read time and have no physical column.</summary>
    public static bool HasColumn(FieldType t) => t != FieldType.Formula;

    public static string SqliteType(FieldType t) => t switch
    {
        FieldType.Integer or FieldType.Boolean or FieldType.Relation or FieldType.Rating or FieldType.Duration => "INTEGER",
        FieldType.Decimal or FieldType.Money or FieldType.Percent => "REAL",
        _ => "TEXT"
    };

    public static bool IsNumeric(FieldType t) => t is FieldType.Integer or FieldType.Decimal or FieldType.Money
        or FieldType.Percent or FieldType.Rating or FieldType.Duration;

    public static bool IsTextual(FieldType t) => t is FieldType.ShortText or FieldType.LongText or FieldType.RichText
        or FieldType.Email or FieldType.Phone or FieldType.Url or FieldType.SingleChoice or FieldType.MultiChoice
        or FieldType.AutoNumber or FieldType.Barcode or FieldType.QrCode;

    public static bool IsDate(FieldType t) => t is FieldType.Date or FieldType.DateTime;

    /// <summary>Types whose values may be searched with LIKE in global search.</summary>
    public static bool IsSearchable(FieldType t) => IsTextual(t);
}
