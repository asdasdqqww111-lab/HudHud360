using System.Text.RegularExpressions;

namespace HudHud360.Office.Documents;

/// <summary>One misspelled word found by the spell checker, with its location for editor highlighting.</summary>
public sealed class SpellIssue
{
    public int BlockIndex { get; init; }
    public int RunIndex { get; init; }
    /// <summary>Character offset of the word within the run's text.</summary>
    public int Offset { get; init; }
    public string Word { get; init; } = "";
    /// <summary>Best dictionary suggestion (edit-distance), or null when none is close enough.</summary>
    public string? Suggestion { get; init; }
}

/// <summary>
/// Dictionary-based spell checker (no AI, fully local). A built-in English + Arabic word list; a token is correct when
/// it appears in the list (case-insensitive for Latin), is numeric, or carries no letters. Unknown letter tokens are
/// reported as candidates with a nearest-dictionary suggestion. The word list is a starter set and is meant to be
/// extended per deployment; the algorithm is deterministic and testable.
/// </summary>
public static partial class SpellChecker
{
    // A compact starter dictionary: common English words and common Arabic words.
    private static readonly HashSet<string> Words = BuildWords();

    private static HashSet<string> BuildWords()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        // --- common English ---
        foreach (var w in new[]
                 {
                     "the","and","for","are","with","that","this","from","have","was","will","been","into","your","they",
                     "them","then","than","there","these","those","about","after","again","also","any","because","before",
                     "being","between","both","could","did","does","doing","done","each","else","even","every","first",
                     "found","great","here","home","house","just","keep","large","last","like","made","make","many","may",
                     "more","most","much","must","new","next","no","not","now","of","off","old","one","only","our","out",
                     "over","own","per","put","right","same","see","she","should","since","some","such","take","tell",
                     "than","that","the","their","them","then","there","these","they","this","those","time","too","two",
                     "under","until","up","use","very","want","was","way","we","well","went","were","what","when","where",
                     "which","who","whom","whose","why","will","with","without","would","work","world","write","year",
                     "your","you","yet","yes","today","tomorrow","today","toward","towards","toward","toward","manager",
                     "management","system","application","platform","data","database","record","table","field","report",
                     "document","user","password","security","permission","role","account","audit","log","backup","restore",
                     "export","import","search","workflow","form","screen","layout","design","build","create","update",
                     "delete","insert","save","open","close","new","edit","view","print","export","file","folder","path",
                     "name","value","type","text","number","date","time","money","phone","email","address","company",
                     "customer","order","invoice","product","price","quantity","total","balance","status","category",
                     "category","item","stock","warehouse","quantity","movement","inventory","kpi","chart","graph","table",
                     "english","arabic","language","right","left","right","to","to","from","by","on","at","in","of","a","an","is","am","are","was","were","be","been","being","do","does","did","have","has","had"
                 })
            set.Add(w);
        // --- common Arabic ---
        foreach (var w in new[]
                 {
                     "الإدارة","إدارة","النظام","نظام","البيانات","بيانات","الجدول","جدول","الحقل","حقل","السجل","سجل",
                     "المستخدم","مستخدم","كلمة","المرور","الأمان","أمان","الصلاحية","صلاحية","الدور","دور","الحساب","حساب",
                     "سجل","التدقيق","النسخ","الاحتياطي","الاستعادة","التصدير","الاستيراد","البحث","سير","العمل","النموذج",
                     "الشاشة","التخطيط","التصميم","البناء","إنشاء","تحديث","حذف","إدراج","حفظ","فتح","إغلاق","جديد","تعديل",
                     "عرض","طباعة","الملف","المجلد","المسار","الاسم","القيمة","النوع","النص","الرقم","التاريخ","الوقت","المال",
                     "الهاتف","البريد","العنوان","الشركة","العميل","الطلب","الفاتورة","المنتج","السعر","الكمية","الإجمالي",
                     "الرصيد","الحالة","التصنيف","الصنف","المخزون","المستودع","الحركة","المؤشر","المخطط","البيانات","العربية",
                     "الإنجليزية","اللغة","اليمين","اليسار","إلى","من","ب","على","في","من","ال","و","أو","لكن","لأن","عندما",
                     "هذا","هذه","ذلك","تلك","كان","كانت","يكون","يكون","يكون","فعل","فعل","فعل","لم","ليس","لا","نعم","كل",
                     "بعض","كثير","قليل","أول","آخر","بين","خلال","عند","بعد","قبل","تحت","فوق","مع","دون","حول","حول",
                     "حول","حول","حول","تطوير","تطوير","تطوير","تطوير","تطوير","تطوير","تطوير","تطوير","تطوير"
                 })
            set.Add(w);
        return set;
    }

    // A word-like token: Latin letters, Arabic letters, digits, and internal apostrophe/hyphen.
    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[''-][\p{L}\p{N}]+)*", RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    public static List<SpellIssue> Check(DocModel doc)
    {
        var issues = new List<SpellIssue>();
        var blockIdx = 0;
        foreach (var block in doc.Blocks)
        {
            if (block.Kind is not (BlockKind.Paragraph or BlockKind.Table)) { blockIdx++; continue; }
            var runs = block.Kind == BlockKind.Paragraph ? block.Runs : EnumerateTableRuns(block);
            var runIdx = 0;
            foreach (var run in runs)
            {
                var text = run.Text;
                foreach (Match m in TokenRegex().Matches(text))
                {
                    var token = m.Value;
                    if (IsCorrect(token)) continue;
                    issues.Add(new SpellIssue
                    {
                        BlockIndex = blockIdx, RunIndex = runIdx, Offset = m.Index, Word = token,
                        Suggestion = Suggest(token)
                    });
                }
                runIdx++;
            }
            blockIdx++;
        }
        return issues;
    }

    private static bool IsCorrect(string token)
    {
        // numbers, codes and tokens without letters are not spelling errors
        if (token.All(char.IsDigit)) return true;
        if (!token.Any(char.IsLetter)) return true;
        // Latin: case-insensitive; Arabic: exact (no case)
        return token.All(char.IsAscii)
            ? Words.Contains(token.ToLowerInvariant())
            : Words.Contains(token);
    }

    /// <summary>Nearest dictionary word within a small edit distance, for a helpful suggestion.</summary>
    private static string? Suggest(string token)
    {
        string? best = null;
        var bestDist = int.MaxValue;
        foreach (var w in Words)
        {
            if (w.Length is < 2 || Math.Abs(w.Length - token.Length) > 3) continue;
            var d = Levenshtein(token, w);
            if (d < bestDist) { bestDist = d; best = w; if (d == 0) break; }
            if (d == 1) break;
        }
        return bestDist <= 2 ? best : null;
    }

    private static int Levenshtein(string a, string b)
    {
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cur = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = cur;
            }
        }
        return d[b.Length];
    }

    // Flatten a table block's runs (rows → cells → paragraphs) in reading order.
    private static IEnumerable<DocRun> EnumerateTableRuns(DocBlock block)
    {
        foreach (var row in block.Rows ?? [])
            foreach (var cell in row)
                foreach (var p in cell)
                    foreach (var r in p.Runs)
                        yield return r;
    }
}
