using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Design;

namespace HudHud360.Engines.Templates;

/// <summary>
/// Compact field specification used by templates, build blocks and the AI builder.
/// Format per field: InternalName|Display Name|type[*][!]   (* = required, ! = unique)
/// type: text long rich int dec money pct date time datetime bool choice(a/b) multi(a/b) email phone url auto(PFX)
///       image file calc(expr) formula(expr) qr barcode sign rating color geo duration secret
/// Arabic short form (build blocks): الاسم:نص قصير*
/// </summary>
public static class FieldSpec
{
    private static readonly Dictionary<string, FieldType> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = FieldType.ShortText, ["long"] = FieldType.LongText, ["rich"] = FieldType.RichText, ["int"] = FieldType.Integer,
        ["dec"] = FieldType.Decimal, ["money"] = FieldType.Money, ["pct"] = FieldType.Percent, ["date"] = FieldType.Date, ["time"] = FieldType.Time,
        ["datetime"] = FieldType.DateTime, ["bool"] = FieldType.Boolean, ["choice"] = FieldType.SingleChoice, ["multi"] = FieldType.MultiChoice,
        ["email"] = FieldType.Email, ["phone"] = FieldType.Phone, ["url"] = FieldType.Url, ["auto"] = FieldType.AutoNumber, ["image"] = FieldType.Image,
        ["file"] = FieldType.File, ["calc"] = FieldType.Calculated, ["formula"] = FieldType.Formula, ["qr"] = FieldType.QrCode, ["barcode"] = FieldType.Barcode,
        ["sign"] = FieldType.Signature, ["rating"] = FieldType.Rating, ["color"] = FieldType.Color, ["geo"] = FieldType.GeoLocation,
        ["duration"] = FieldType.Duration, ["secret"] = FieldType.Secret,
        // Arabic shortcuts
        ["نص"] = FieldType.ShortText, ["رقم"] = FieldType.Integer, ["عدد"] = FieldType.Integer, ["مبلغ"] = FieldType.Money, ["تاريخ"] = FieldType.Date,
        ["قائمة"] = FieldType.SingleChoice, ["بريد"] = FieldType.Email, ["هاتف"] = FieldType.Phone, ["صورة"] = FieldType.Image, ["ملف"] = FieldType.File, ["منطقي"] = FieldType.Boolean,
    };

    public static FieldType ParseType(string word, out string? arg)
    {
        arg = null;
        word = word.Trim();
        var p = word.IndexOf('(');
        if (p > 0 && word.EndsWith(')')) { arg = word[(p + 1)..^1]; word = word[..p].Trim(); }
        if (Keywords.TryGetValue(word, out var t)) return t;
        var ar = FieldTypeInfo.ArabicNames.FirstOrDefault(kv => kv.Value == word);
        if (ar.Value is not null) return ar.Key;
        throw new HudHudException(ErrorCategory.Validation, $"نوع حقل غير معروف «{word}».");
    }

    /// <summary>Adds the fields described by <paramref name="spec"/> (separated by ';' or new lines) to the table.</summary>
    public static void AddFields(SystemDesign d, TableDef t, string spec)
    {
        foreach (var raw in spec.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string? internalName; string display; string typeWord;
            var parts = raw.Split('|');
            if (parts.Length >= 3) { internalName = parts[0].Trim(); display = parts[1].Trim(); typeWord = parts[2].Trim(); }
            else
            {
                var colon = raw.LastIndexOf(':');
                if (colon <= 0) { internalName = null; display = raw.TrimEnd('*', '!'); typeWord = "text" + new string(raw.Where(c => c is '*' or '!').ToArray()); }
                else { internalName = null; display = raw[..colon].Trim(); typeWord = raw[(colon + 1)..].Trim(); }
            }
            // Flags (* required, ! unique) live outside the parenthesised argument; formulas may contain '*' and '!='.
            var open = typeWord.IndexOf('(');
            var close = typeWord.LastIndexOf(')');
            var head = open >= 0 ? typeWord[..open] : typeWord;
            var tail = open >= 0 && close > open ? typeWord[(close + 1)..] : "";
            var flags = head + tail;
            var required = flags.Contains('*'); var unique = flags.Contains('!');
            head = head.Replace("*", "").Replace("!", "");
            typeWord = open >= 0 && close > open ? head + typeWord[open..(close + 1)] : head;
            var type = ParseType(typeWord, out var arg);
            var f = DesignOps.AddField(d, t, display, type, required, internalName);
            f.Unique = unique;
            switch (type)
            {
                case FieldType.SingleChoice or FieldType.MultiChoice when arg is not null:
                    f.Settings.Choices = arg.Split(['/', '،', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(); break;
                case FieldType.AutoNumber: f.Settings.AutoNumberPrefix = arg ?? ""; break;
                case FieldType.Calculated or FieldType.Formula: f.Settings.Expression = arg; break;
                case FieldType.Money: f.Settings.CurrencySymbol = arg; break;
            }
        }
    }
}
