using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using HudHud360.Core.Expressions;
using HudHud360.Domain.Data;

namespace HudHud360.Core.Validation;

public static partial class FieldValues
{
    // Validate on the same path as manual entry, import preview and record actions.
    // The legacy [] sentinel means no choices. A structured text field must keep it as JSON.
    private static bool Empty(FieldDef f, object? value) => !(value is "[]" && f.Settings.PresetNumber!=null && f.Type is FieldType.LongText or FieldType.ShortText) && Values.IsEmpty(value);

    private static string? CheckPreset(FieldDef field, object value)
    {
        if(field.Settings.PresetNumber is not int n)return null;
        var text=Values.Text(value).Trim();
        bool Matches(string pattern)=>Regex.IsMatch(text,pattern,RegexOptions.NonBacktracking|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(200));
        bool Range(string fmt)
        {
            var pair=Values.NormalizeDigits(text).Split('/',StringSplitOptions.TrimEntries);
            return pair.Length==2 && DateTime.TryParseExact(pair[0],fmt,CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)
                && DateTime.TryParseExact(pair[1],fmt,CultureInfo.InvariantCulture,DateTimeStyles.None,out var end) && start<=end;
        }
        bool Address()=>!text.Contains('%') && IPAddress.TryParse(text,out var ip) && (ip.AddressFamily==AddressFamily.InterNetworkV6 ? n!=558 : n!=559 && ip.ToString()==text);
        try
        {
            var valid=n switch {
                18 or 554=>ValidXml(text),
                14 or 17 or >=531 and <=537 or >=541 and <=550 or 553 or >=562 and <=564 or 566 or 567 or 577 or 585 or 586 or >=718 and <=720 => ValidJson(n,text),
                27=>Matches(@"^[+-]?[0-9]+$"),29=>Matches(@"^[+-]?[0-9]+(?:\.[0-9]+)?$"),
                32 or 59=>Values.TryNumber(value,out var positive) && positive>0,
                33=>Values.TryNumber(value,out var negative) && negative<0,
                57=>Matches("^[A-Z]{3}$"),74=>Range("yyyy-MM-dd"),75=>Range("HH:mm"),
                134 or 555 or 556=>Guid.TryParseExact(text,"D",out _) && value.ToString()==text,
                166 or 167=>Uri.TryCreate(text,UriKind.Absolute,out var url) && url.Scheme is "http" or "https" && url.Host.Length>0,
                216 or 319 or 561=>text.Length is 32 or 40 or 56 or 64 or 96 or 128 && text.All(Uri.IsHexDigit),
                316=>text==value.ToString() && Matches(@"^[0-9٠-٩]{4,12}$"),
                557 or 558 or 559=>Address(),
                560=>Matches(@"^(?:[a-fA-F0-9]{2}:){5}[a-fA-F0-9]{2}$|^(?:[a-fA-F0-9]{2}-){5}[a-fA-F0-9]{2}$"),
                _=>true};
            if(valid)return null;
        }
        catch(Exception e) when(e is XmlException or JsonException or RegexMatchTimeoutException or ArgumentException) { }
        return field.Settings.ValidationMessage ?? $"«{field}»: القيمة لا تطابق صيغة القالب {n}.";
    }
    private static bool ValidXml(string text)
    {
        if(text.Length>1_000_000)return false;
        using var source=new StringReader(text);
        using var reader=XmlReader.Create(source,new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=1_000_000});
        while(reader.Read()) if(reader.Depth>64)return false;
        return true;
    }
    private static bool ValidJson(int n,string text)
    {
        if(text.Length>1_000_000)return false;
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=48});
        var root=doc.RootElement;
        if(n is 17 or 553 or 564)return true;
        if(n is 14 or 563 or 577 or 719 or 720)return root.ValueKind==JsonValueKind.Object && (n!=14 || root.EnumerateObject().All(p=>p.Value.ValueKind==JsonValueKind.String));
        if(root.ValueKind!=JsonValueKind.Array || n==567 && root.GetArrayLength()==0)return false;
        foreach(var x in root.EnumerateArray())
        {
            var ok=n switch {
                531 or 541 or 542=>x.ValueKind==JsonValueKind.String,
                532 or 567=>x.ValueKind==JsonValueKind.Number && x.TryGetDouble(out var v) && double.IsFinite(v),
                533=>x.ValueKind==JsonValueKind.String && DateOnly.TryParseExact(x.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _),
                534=>x.ValueKind is JsonValueKind.True or JsonValueKind.False,
                535=>x.ValueKind==JsonValueKind.Number && x.TryGetInt64(out var id) && id>0,
                536 or 537 or >=543 and <=549 or 566 or 586=>x.ValueKind==JsonValueKind.Object,
                _=>true};
            if(!ok)return false;
        }
        return true;
    }
}
