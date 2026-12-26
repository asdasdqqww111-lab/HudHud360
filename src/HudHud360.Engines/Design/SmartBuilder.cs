using System.Text.RegularExpressions;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

/// <summary>A proposed table from a text description.</summary>
public sealed class ProposedTable
{
    public string Name { get; set; } = "";
    public bool Exists { get; set; }
    public List<ProposedField> Fields { get; set; } = [];
}

public sealed class ProposedField
{
    public string Name { get; set; } = "";
    public FieldType Type { get; set; } = FieldType.ShortText;
    public bool Required { get; set; }
    public List<string> Choices { get; set; } = [];
    /// <summary>Why this type was chosen (shown to the user before approval).</summary>
    public string Reason { get; set; } = "";
}

public sealed class ProposedRelation
{
    public string Parent { get; set; } = "";
    public string Child { get; set; } = "";
    public RelationType Type { get; set; } = RelationType.OneToMany;
}

public sealed class SmartProposal
{
    public List<ProposedTable> Tables { get; } = [];
    public List<ProposedRelation> Relations { get; } = [];
    public List<string> Notes { get; } = [];
    public bool IsEmpty => Tables.Count == 0 && Relations.Count == 0;
}

/// <summary>
/// Offline smart builder. It is a deterministic, rule-based Arabic parser, NOT a language model: it understands
/// a small set of documented sentence patterns and infers field types from keywords. Nothing is applied until the
/// user reviews and approves the proposal, and it never needs the internet.
/// Patterns (one per line or sentence):
///   «جدول العملاء: الاسم، الهاتف، البريد، تاريخ الميلاد»   or   «العملاء فيه الاسم و الهاتف»
///   «الحالة (جديد/قيد التنفيذ/مكتمل)» → single choice;  «الاسم*» or «الاسم مطلوب» → required
///   «كل عميل له عدة طلبات» / «العميل لديه طلبات» / «الطلبات مرتبطة بالعملاء» → one-to-many relation
///   «الطلاب والمواد علاقة متعدد لمتعدد» → many-to-many
/// </summary>
public static class SmartBuilder
{
    private static readonly (string[] Keys, FieldType Type)[] TypeHints =
    [
        (["بريد", "ايميل", "إيميل", "email"], FieldType.Email),
        (["هاتف", "جوال", "موبايل", "تلفون", "واتس"], FieldType.Phone),
        (["رابط", "موقع إلكتروني", "موقع الكتروني", "url"], FieldType.Url),
        (["تاريخ ووقت", "موعد"], FieldType.DateTime),
        (["تاريخ", "ميلاد", "يوم"], FieldType.Date),
        (["وقت", "ساعة"], FieldType.Time),
        (["مدة"], FieldType.Duration),
        (["سعر", "مبلغ", "راتب", "تكلفة", "إجمالي", "اجمالي", "رصيد", "قيمة", "أجر", "اجر", "خصم", "دفعة", "رسوم", "ثمن"], FieldType.Money),
        (["نسبة", "%"], FieldType.Percent),
        (["كمية", "عدد", "عمر", "مخزون", "ترتيب"], FieldType.Integer),
        (["وزن", "طول", "عرض", "مساحة", "درجة", "معدل"], FieldType.Decimal),
        (["صورة", "شعار", "صور"], FieldType.Image),
        (["ملف", "مرفق", "مستند", "وثيقة"], FieldType.File),
        (["ملاحظات", "وصف", "تفاصيل", "عنوان السكن", "العنوان", "شرح", "سبب"], FieldType.LongText),
        (["نشط", "مفعل", "مفعّل", "مدفوع", "متاح", "مكتمل؟", "هل "], FieldType.Boolean),
        (["تقييم"], FieldType.Rating),
        (["لون"], FieldType.Color),
        (["إحداثيات", "الموقع الجغرافي", "موقع جغرافي"], FieldType.GeoLocation),
        (["توقيع"], FieldType.Signature),
        (["باركود"], FieldType.Barcode),
        (["رقم تسلسلي", "رقم الفاتورة", "رقم الطلب", "مسلسل"], FieldType.AutoNumber),
        (["كلمة مرور", "كلمة السر", "رمز سري"], FieldType.Secret),
    ];

    private static readonly Regex TableHeader = new(@"^\s*(?:جدول|قائمة|سجل)?\s*(?<t>[^:：]+?)\s*(?:[:：]|\s(?:فيه|فيها|يحتوي على|تحتوي على|يتضمن|تتضمن|بحقول|حقوله|حقولها|له حقول|لها حقول)\s)\s*(?<f>.+)$", RegexOptions.Compiled);
    private static readonly Regex HasMany = new(@"^\s*(?:كل\s+)?(?<p>\S+(?:\s\S+)?)\s+(?:له|لها|لديه|لديها|يملك|تملك|يحتوي على|تحتوي على)\s+(?<q>عدة|عدد من|مجموعة|أكثر من)?\s*(?<c>\S+(?:\s\S+)?)\s*$", RegexOptions.Compiled);
    private static readonly Regex BelongsTo = new(@"^\s*(?<c>\S+(?:\s\S+)?)\s+(?:مرتبط|مرتبطة|تابع|تابعة|ينتمي|تنتمي)\s+(?:ب|بـ|إلى|الى|ل|لـ)\s*(?<p>\S+(?:\s\S+)?)\s*$", RegexOptions.Compiled);
    private static readonly Regex ManyMany = new(@"^\s*(?<a>\S+)\s+و\s*(?<b>\S+)\s+(?:علاقة\s+)?متعدد\s+(?:ل|إلى|الى)\s*متعدد\s*$", RegexOptions.Compiled);
    private static readonly Regex Choices = new(@"[\(（](?<c>[^\)）]+)[\)）]", RegexOptions.Compiled);

    public static SmartProposal Propose(string text, SystemDesign current)
    {
        var p = new SmartProposal();
        if (string.IsNullOrWhiteSpace(text)) { p.Notes.Add("اكتب وصفاً للنظام."); return p; }
        var sentences = Regex.Split(text.Replace('\r', '\n'), @"\n|\.(?=\s|$)|؛|;").Select(s => s.Trim(' ', '-', '•', '*', '\t')).Where(s => s.Length > 0);
        foreach (var raw in sentences)
        {
            var s = Regex.Replace(raw, @"\s+", " ");
            Match m;
            if ((m = ManyMany.Match(s)).Success) { AddRelation(p, current, m.Groups["a"].Value, m.Groups["b"].Value, RelationType.ManyToMany); continue; }
            if ((m = BelongsTo.Match(s)).Success) { AddRelation(p, current, m.Groups["p"].Value, m.Groups["c"].Value, RelationType.OneToMany); continue; }
            if ((m = HasMany.Match(s)).Success && (m.Groups["q"].Success || Resolve(p, current, m.Groups["c"].Value) is not null))
            { AddRelation(p, current, m.Groups["p"].Value, m.Groups["c"].Value, RelationType.OneToMany); continue; }
            if ((m = TableHeader.Match(s)).Success)
            {
                var t = Table(p, current, m.Groups["t"].Value);
                foreach (var f in SplitFields(m.Groups["f"].Value))
                {
                    var pf = ParseField(f);
                    if (pf is null) continue;
                    if (!t.Exists && Same(pf.Name, "الاسم")) { if (pf.Required) t.Fields[0].Required = true; continue; }
                    if (t.Fields.Any(x => Same(x.Name, pf.Name)) || (t.Exists && current.Tables.First(x => Same(x.DisplayName, t.Name)).Fields.Any(x => Same(x.DisplayName, pf.Name)))) { p.Notes.Add($"الحقل «{pf.Name}» مكرر في «{t.Name}» وتم تجاهله."); continue; }
                    t.Fields.Add(pf);
                }
                continue;
            }
            p.Notes.Add($"لم أفهم: «{raw}» — استخدم الصيغ الموضحة في المساعدة.");
        }
        foreach (var t in p.Tables.Where(t => !t.Exists && t.Fields.Count == 0)) p.Notes.Add($"الجدول «{t.Name}» بلا حقول: سيُنشأ بحقل «الاسم» فقط.");
        return p;
    }

    private static IEnumerable<string> SplitFields(string s) =>
        Regex.Split(s, @"[،,]|\sو(?=\s|ال)(?![^\(（]*[\)）])").Select(x => x.Trim()).Where(x => x.Length > 0);

    /// <summary>Arabic-tolerant comparison: ignores the article, hamza forms and ta marbuta.</summary>
    internal static string Norm(string s)
    {
        s = s.Trim().Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي').Replace("ـ", "");
        if (s.StartsWith("ال") && s.Length > 3) s = s[2..];
        return s;
    }

    private static bool Same(string a, string b) => Norm(a) == Norm(b);

    /// <summary>Loose match between singular/plural forms for relations («عميل» ↔ «العملاء»): prefix match on normalized stems.</summary>
    private static bool Loose(string a, string b)
    {
        var x = Norm(a); var y = Norm(b);
        if (x == y) return true;
        static string Stem(string v) => v.EndsWith("ات") && v.Length > 4 ? v[..^2] : v.EndsWith("ون") || v.EndsWith("ين") ? v[..^2] : v;
        x = Stem(x); y = Stem(y);
        if (x == y || (x.Length >= 3 && y.StartsWith(x)) || (y.Length >= 3 && x.StartsWith(y))) return true;
        // broken plurals (عميل/عملاء، طالب/طلاب): same consonant skeleton without long vowels
        static string Skel(string v) => new(v.Where(c => c is not ('ا' or 'و' or 'ي' or 'ء' or 'ئ' or 'ؤ')).ToArray());
        return Skel(x).Length >= 2 && Skel(x) == Skel(y);
    }

    private static ProposedTable Table(SmartProposal p, SystemDesign d, string name)
    {
        name = name.Trim();
        var existing = p.Tables.FirstOrDefault(t => Same(t.Name, name));
        if (existing is not null) return existing;
        var inDesign = d.Tables.FirstOrDefault(t => Same(t.DisplayName, name));
        var t = new ProposedTable { Name = inDesign?.DisplayName ?? name, Exists = inDesign is not null };
        if (!t.Exists) t.Fields.Add(new ProposedField { Name = "الاسم", Type = FieldType.ShortText, Required = true, Reason = "حقل العرض الافتراضي" });
        p.Tables.Add(t);
        return t;
    }

    private static string? Resolve(SmartProposal p, SystemDesign d, string name) =>
        p.Tables.FirstOrDefault(t => Same(t.Name, name))?.Name ?? d.Tables.FirstOrDefault(t => Same(t.DisplayName, name))?.DisplayName
        ?? p.Tables.FirstOrDefault(t => Loose(t.Name, name))?.Name ?? d.Tables.FirstOrDefault(t => Loose(t.DisplayName, name))?.DisplayName;

    private static void AddRelation(SmartProposal p, SystemDesign d, string parent, string child, RelationType type)
    {
        var a = Resolve(p, d, parent) ?? Table(p, d, parent).Name;
        var b = Resolve(p, d, child) ?? Table(p, d, child).Name;
        if (a == b) { p.Notes.Add($"علاقة «{a}» بنفسه غير مدعومة في المساعد؛ أضفها من مصمم البيانات."); return; }
        if (p.Relations.Any(r => r.Parent == a && r.Child == b)) return;
        p.Relations.Add(new ProposedRelation { Parent = a, Child = b, Type = type });
    }

    public static ProposedField? ParseField(string raw)
    {
        var s = raw.Trim();
        var f = new ProposedField();
        var cm = Choices.Match(s);
        if (cm.Success)
        {
            f.Choices = cm.Groups["c"].Value.Split(['/', '|', '،', ',', '-'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            s = Choices.Replace(s, "").Trim();
        }
        if (s.EndsWith('*')) { f.Required = true; s = s.TrimEnd('*').Trim(); }
        foreach (var w in new[] { " مطلوب", " إلزامي", " الزامي", " اجباري", " إجباري" })
            if (s.EndsWith(w)) { f.Required = true; s = s[..^w.Length].Trim(); }
        if (s.Length == 0 || s.Length > 60) return null;
        f.Name = s;
        if (f.Choices.Count > 0)
        {
            f.Type = s.Contains("وسوم") || s.Contains("مهارات") || s.Contains("اهتمامات") ? FieldType.MultiChoice : FieldType.SingleChoice;
            f.Reason = $"قائمة اختيارات ({f.Choices.Count})";
            return f;
        }
        var low = " " + s.ToLowerInvariant();
        foreach (var (keys, type) in TypeHints)
        {
            var k = keys.FirstOrDefault(k => low.Contains(k, StringComparison.OrdinalIgnoreCase));
            if (k is null) continue;
            f.Type = type; f.Reason = $"الكلمة «{k.Trim()}»";
            return f;
        }
        if (low.Contains("رقم")) { f.Type = FieldType.ShortText; f.Reason = "رقم تعريفي (نص يحافظ على الأصفار)"; return f; }
        if (low.Contains("حالة") || low.Contains("نوع") || low.Contains("تصنيف") || low.Contains("فئة")) { f.Type = FieldType.SingleChoice; f.Reason = "حقل حالة/تصنيف — أضف الاختيارات بعد الإنشاء"; return f; }
        f.Reason = "افتراضي";
        return f;
    }

    /// <summary>Applies an approved proposal to the design (in memory). Returns a summary of what was created.</summary>
    public static List<string> Apply(SmartProposal p, SystemDesign d, bool scaffoldUi)
    {
        var done = new List<string>();
        var created = new List<TableDef>();
        foreach (var pt in p.Tables)
        {
            var t = d.Tables.FirstOrDefault(x => Same(x.DisplayName, pt.Name));
            if (t is null) { t = DesignOps.AddTable(d, pt.Name, withNameField: false); created.Add(t); done.Add("جدول: " + t.DisplayName); }
            foreach (var pf in pt.Fields)
            {
                if (t.Fields.Any(x => Same(x.DisplayName, pf.Name))) continue;
                var f = DesignOps.AddField(d, t, pf.Name, pf.Type, pf.Required, choices: pf.Choices.Count > 0 ? pf.Choices : null);
                if (t.DisplayFieldId is null && pf.Type == FieldType.ShortText) t.DisplayFieldId = f.Id;
                done.Add($"حقل: {t.DisplayName} › {f.DisplayName} ({FieldTypeInfo.ArabicNames[f.Type]})");
            }
            if (t.Fields.Count == 0) { var f = DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, true, "Name"); t.DisplayFieldId = f.Id; }
        }
        foreach (var r in p.Relations)
        {
            var a = d.Tables.FirstOrDefault(x => Same(x.DisplayName, r.Parent)) ?? throw new HudHudException(ErrorCategory.Validation, $"الجدول «{r.Parent}» غير موجود.");
            var b = d.Tables.FirstOrDefault(x => Same(x.DisplayName, r.Child)) ?? throw new HudHudException(ErrorCategory.Validation, $"الجدول «{r.Child}» غير موجود.");
            if (d.Relations.Any(x => x.FromTableId == a.Id && x.ToTableId == b.Id)) continue;
            DesignOps.AddRelation(d, a, b, r.Type);
            done.Add($"علاقة: {a.DisplayName} ← {b.DisplayName} ({(r.Type == RelationType.ManyToMany ? "متعدد لمتعدد" : "واحد لمتعدد")})");
        }
        if (scaffoldUi)
        {
            foreach (var t in created) { DesignOps.Scaffold(d, t); done.Add($"نموذج وشاشة وتقرير: {t.DisplayName}"); }
            DesignOps.EnsureStandardNavigation(d);
        }
        return done;
    }
}
