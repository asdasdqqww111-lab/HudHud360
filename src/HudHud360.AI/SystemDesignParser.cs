using System.Text.Json;
using System.Text.RegularExpressions;

namespace HudHud360.AI;

/// <summary>
/// SystemDesignParser — deterministic extraction of a system specification (tables, fields,
/// relations) from an Arabic natural-language description. This is the no-model core of the
/// AiSystemGenerator; it runs the moment the product launches, no download required.
/// </summary>
public static partial class SystemDesignParser
{
    public sealed class ProposedTable
    {
        public string Name { get; set; } = "";
        public List<ProposedField> Fields { get; set; } = [];
    }
    public sealed class ProposedField
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "نص";
        public bool Required { get; set; }
        public List<string> Choices { get; set; } = [];
    }
    public sealed class ProposedRelation
    {
        public string Parent { get; set; } = "";
        public string Child { get; set; } = "";
        public string Type { get; set; } = "واحد-لـعدة";
    }
    public sealed class Proposal
    {
        public List<ProposedTable> Tables { get; } = [];
        public List<ProposedRelation> Relations { get; } = [];
        public List<string> Notes { get; } = [];
    }

    // Type hints (Arabic keywords → field type)
    private static readonly (string[] Keys, string Type)[] TypeHints =
    [
        (["بريد", "ايميل", "إيميل", "email"], "بريد إلكتروني"),
        (["هاتف", "جوال", "موبايل", "تلفون", "واتس"], "هاتف"),
        (["رابط", "موقع إلكتروني", "موقع الكتروني", "url"], "رابط"),
        (["تاريخ ووقت", "موعد"], "تاريخ ووقت"),
        (["تاريخ", "ميلاد", "يوم"], "تاريخ"),
        (["وقت", "ساعة"], "وقت"),
        (["مبلغ", "سعر", "تكلفة", "رصيد", "مالي"], "رقم"),
        (["عدد", "كمية", "رصيد", "الكمية"], "رقم"),
        (["نسبة", "مئوية", "نسبة مئوية"], "نسبة"),
        (["وصف", "ملاحظات", "تعليق"], "نص طويل"),
        (["مرفق", "ملف", "صورة", "وثيقة"], "مرفق"),
        (["حالة", "نوع", "تصنيف", "مرحلة"], "قائمة اختيار"),
        (["جنس", "نوع جنس"], "قائمة اختيار"),
    ];

    public static Proposal Parse(string text, AiContext ctx)
    {
        var prop = new Proposal();
        if (string.IsNullOrWhiteSpace(text)) return prop;

        // Each line or sentence is a table definition.
        var lines = Regex.Split(text, @"[\r\n]+|(؟)|(؟)|(؛)");
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var m = TableDefRegex().Match(line);
            if (m.Success)
            {
                var tableName = m.Groups[1].Value.Trim();
                var fieldsPart = m.Groups[2].Value;
                AddTable(prop, tableName, fieldsPart);
                continue;
            }

            // "العملاء فيه الاسم و الهاتف" pattern
            var m2 = TableInlineRegex().Match(line);
            if (m2.Success)
            {
                var tableName = m2.Groups[1].Value.Trim();
                var fieldsPart = m2.Groups[2].Value;
                AddTable(prop, tableName, fieldsPart);
                continue;
            }

            // Relations
            var rel = RelationRegex().Match(line);
            if (rel.Success)
            {
                prop.Relations.Add(new ProposedRelation
                {
                    Parent = rel.Groups[1].Value.Trim(),
                    Child = rel.Groups[2].Value.Trim(),
                    Type = rel.Groups[3].Success ? rel.Groups[3].Value.Trim() : "واحد-لـعدة"
                });
                continue;
            }

            // Choices: «الحالة (جديد/قيد التنفيذ/مكتمل)»
            var ch = ChoiceRegex().Match(line);
            if (ch.Success)
            {
                var tbl = FindOrCreate(prop, CurrentTableHint(prop));
                if (tbl != null)
                    AddField(tbl, ch.Groups[1].Value.Trim(), "قائمة اختيار", required: false, SplitChoices(ch.Groups[2].Value));
                continue;
            }

            prop.Notes.Add(line);
        }
        return prop;
    }

    private static string? CurrentTableHint(Proposal p) => p.Tables.Count > 0 ? p.Tables[^1].Name : null;

    private static void AddTable(Proposal prop, string tableName, string fieldsPart)
    {
        if (string.IsNullOrWhiteSpace(tableName)) return;
        var table = FindOrCreate(prop, tableName);
        if (table is null) return;
        AddFieldsTo(table, fieldsPart);
    }

    private static ProposedTable? FindOrCreate(Proposal prop, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var existing = prop.Tables.FirstOrDefault(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        var t = new ProposedTable { Name = name };
        prop.Tables.Add(t);
        return t;
    }

    private static void AddFieldsTo(ProposedTable table, string fieldsPart)
    {
        // Split fields on ، , و or whitespace, respecting parentheses
        foreach (var fieldRaw in SplitFields(fieldsPart))
        {
            var field = fieldRaw.Trim();
            if (field.Length == 0) continue;
            AddField(table, field, "نص", required: false, choices: []);
        }
    }

    private static void AddField(ProposedTable table, string fieldRaw, string type, bool required, List<string> choices)
    {
        var fieldName = fieldRaw;
        // required marker «الاسم*» or «الاسم مطلوب»
        if (fieldRaw.EndsWith("*")) { fieldName = fieldRaw[..^1].Trim(); required = true; }
        else if (fieldRaw.Contains(" مطلوب")) { fieldName = fieldRaw.Replace(" مطلوب", "").Trim(); required = true; }

        if (fieldName.Length == 0) return;

        var resolvedType = ResolveType(fieldName);
        var f = new ProposedField
        {
            Name = fieldName,
            Type = resolvedType,
            Required = required,
            Choices = choices
        };
        if (choices.Count > 0) f.Type = "قائمة اختيار";
        table.Fields.Add(f);
    }

    private static string ResolveType(string fieldName)
    {
        foreach (var (keys, type) in TypeHints)
            foreach (var k in keys)
                if (fieldName.Contains(k, StringComparison.OrdinalIgnoreCase))
                    return type;
        return "نص";
    }

    private static IEnumerable<string> SplitFields(string s)
    {
        var parts = new List<string>();
        var depth = 0; var sb = new System.Text.StringBuilder();
        foreach (var ch in s)
        {
            if (ch == '(') { depth++; sb.Append(ch); continue; }
            if (ch == ')') { depth = Math.Max(0, depth - 1); sb.Append(ch); continue; }
            if (depth == 0 && (ch is '،' or ',' or 'و'))
            {
                if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    private static List<string> SplitChoices(string s)
    {
        return s.Split(new[] { '/', '|', '،', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();
    }

    [GeneratedRegex(@"(?:جدول|صنف|صنف|جدول)\s*[:：]\s*(.+)")] private static partial Regex TableDefRegex();
    [GeneratedRegex(@"(.+?)\s+(?:فيه|لديه|تحتوي|تتضمن)\s+(.+)")] private static partial Regex TableInlineRegex();
    [GeneratedRegex(@"(.+?)\s+(?:له|لها|مرتبطة ب|علاقة)\s+(.+?)(?:\s+علاقة\s+(\S+))?")] private static partial Regex RelationRegex();
    [GeneratedRegex(@"(.+?)\s*[:：]\s*\(([^)]*)\)")] private static partial Regex ChoiceRegex();
}
