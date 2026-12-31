using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using K = HudHud360.Domain.Logic.OperationKind;
using S = HudHud360.Domain.Logic.OperationScope;

namespace HudHud360.Engines.Operations;

public sealed record OperationHelpTopic(string Id, string Title, string Body, string Example, string CommonMistakes, string ToolHint);

/// <summary>Built-in, offline help content for the complex operations studio. Content describes only tools that actually exist in the product.</summary>
public static class OperationHelp
{
    public static IReadOnlyList<OperationHelpTopic> All { get; } =
    [
        new("welcome", "ما وظيفة الاستوديو؟",
            "استوديو العمليات المعقدة يبني عمليات تسلسلية من خطوات مترابطة: بداية، حسابات ومعادلات، شروط، قراءة جداول وحفظ سجلات، واستدعاء عمليات أخرى، ثم إرجاع نتيجة أو إصدار مستند. كل عملية تُصمَّم بصريًا على لوحة التدفق، تُختبر بمعاينة آمنة تتراجع عن الكتابات، ثم تُنشر لتعمل داخل النظام.",
            "مثال: عملية «خصم الفاتورة» تأخذ الكمية والسعر، تحسب الإجمالي، تتحقق من صحة القيم، ثم ترجع النتيجة.",
            "محاولة تشغيل مسودة غير منشورة من الشاشات — التنفيذ الفعلي للنسخ المنشورة فقط.",
            "الوضع المبسط في أعلى الاستوديو، أو معالج «إنشاء عملية جديدة»."),
        new("start", "كيف أبدأ؟",
            "من الصفحة الرئيسية اضغط «إنشاء عملية جديدة» ليفتح المعالج من سبع مراحل، أو ابدأ من قالب جاهز من زر «القوالب»، أو أنشئ عملية فارغة بزر «＋ جديدة» ثم أضف الخطوات على لوحة التدفق.",
            "جرّب: إنشاء عملية جديدة ← اكتب الاسم والهدف ← أضف مدخلًا رقميًا ← أضف خطوة حساب ← اختبر ← احفظ كمسودة.",
            "القفز للنشر قبل الاختبار. جرّب دائمًا بالمعاينة أولًا.",
            "الصفحة الرئيسية ← «إنشاء عملية جديدة»."),
        new("create-op", "كيف أنشئ عملية؟",
            "المعالج يرشدك: 1) الاسم والهدف والفئة، 2) المدخلات (البيانات التي تحتاجها العملية)، 3) الشاشة المرتبطة (اختياري)، 4) خطوات المنطق بالترتيب، 5) المخرجات، 6) الاختبار بالمعاينة، 7) الحفظ كمسودة أو النشر. يمكنك الرجوع لأي مرحلة دون فقدان ما كتبته.",
            "عملية «أصغر قيمة»: مدخلان رقميان Min وMax ثم خطوة تحقق ثم إرجاع Min.",
            "إضافة خطوات كتابة (حفظ سجل) دون مفتاح منع تكرار — حدده في إعدادات العملية.",
            "معالج إنشاء العمليات (المراحل السبع)."),
        new("add-screen", "كيف أضيف شاشة؟",
            "الشاشات تُصمَّم في قسم «الشاشات» من الاستوديو. من هنا يمكنك اختيار شاشة موجودة أو إنشاء شاشة جديدة بالاسم من مرحلة «تصميم الواجهة» في المعالج، ثم تنتقل لقسم الشاشات لإضافة البطاقات والحقول والأزرار عليها.",
            "أنشئ شاشة «شاشة العمليات» وضع عليها جدولًا وزر تشغيل.",
            "تسمية شاشتين بنفس الاسم — يصعب التمييز بينهما عند الربط.",
            "قسم «الشاشات» (🖥) في شريط الاستوديو."),
        new("add-card", "كيف أضيف بطاقة؟",
            "البطاقة لوحة تجميع على الشاشة (عنوان وحقول وأزرار). في قسم الشاشات اسحب «بطاقة» من مكتبة العناصر إلى الشاشة، ثم أضف الحقول والأزرار داخلها، وغيّر حجمها وموضعها من لوحة الخصائص.",
            "بطاقة «بيانات الفاتورة» تحتوي حقول الكمية والسعر وزر «احسب».",
            "نسيان تعيين مصدر بيانات البطاقة إن كانت تعرض جدولًا.",
            "قسم «الشاشات» ← مكتبة العناصر ← بطاقة."),
        new("add-button", "كيف أضيف زرًا؟",
            "من زر «زر جديد في شاشة» هنا يفتح معالج زر يحدد: الشاشة، نص الزر، الإجراء الذي ينفذه (تشغيل هذه العملية أو فتح شاشة أو إضافة سجل...)، شروط التنفيذ، والرسالة بعد التنفيذ. أو من قسم الشاشات: اسحب عنصر «زر» ثم عيّن إجراءاته من الخصائص.",
            "زر «احسب الخصم» ينفّذ: تشغيل عملية منشورة، ثم عرض رسالة بالنتيجة.",
            "زر بلا إجراء — لن يحدث شيء عند النقر. حدد إجراءً واحدًا على الأقل.",
            "زر «زر جديد في شاشة» أو قسم «الشاشات» ← خصائص الزر ← الإجراءات."),
        new("link-button", "كيف أربط الزر بإجراء؟",
            "حدّد الزر في مصمم الشاشات، من لوحة الخصائص افتح «إجراءات النقر»، اختر نوع الإجراء من القائمة المفهومة (تشغيل عملية معقدة، فتح شاشة، إضافة سجل، بحث، عرض رسالة...) واملأ حقوله بالمنتقيات. لتشغيل عملية: اختر العملية المنشورة واربط مدخلاتها بتعابير مثل = [الحقل] أو أسماء الحقول من السجل الحالي. يمكنك إضافة شرط تنفيذ لكل خطوة ورسالة تظهر بعد نجاحها.",
            "إجراء: تشغيل عملية «حفظ طلب» مع Args مثل RequestId = [Name]، ثم عرض رسالة «تم الحفظ».",
            "اختيار عملية مسودة — الإجراء يشترط عملية منشورة. انشر العملية أولًا.",
            "خصائص الزر ← إجراءات النقر ← تشغيل عملية معقدة."),
        new("formula", "كيف أكتب معادلة؟",
            "المعادلات تُكتب بلغة تعابير آمنة: أسماء المتغيرات بين قوسين مثل [السعر]، العمليات + − * / % ^، المقارنات = != > < >= <=، ودوال جاهزة مثل ROUND وSUM وIF وBETWEEN وCONTAINS. لا تُنفَّذ أي كتابة برمجية حرة. منشئ المعادلات المرئي يبني التعبير من حقول وعملية وقيمة دون كتابة الصيغة يدويًا، مع معاينة فورية للنتيجة واكتشاف الأخطاء.",
            "[الكمية] * [السعر] ثم ROUND(الناتج, 2). أو بالمنشئ المرئي: الحقل=الكمية، العملية=×، القيمة=[السعر].",
            "نسيان الأقواس حول أسماء المتغيرات، أو استخدام اسم غير معرّف في العملية.",
            "زر «ƒx بناء المعادلة» في خصائص الخطوة، أو «منشئ معادلة مرئي» في الأعلى."),
        new("condition", "كيف أضيف شرطًا؟",
            "عقدة «شرط» (If) تقيّم تعبيرًا منطقيًا: عند الصحة تتبع مسار «نعم» وإلا مسار «لا». يمكنك بناؤها مرئيًا: حقل + عملية مقارنة (يساوي، أكبر من، يحتوي على، فارغ...) + قيمة، مع دمج شروط بـ AND/OR. عقدة «حالات» (Switch) تفرّع لأكثر من مسارين بحسب القيمة.",
            "إذا كان [المبلغ] > 1000 فمسار الموافقة، وإلا مسار الإحالة للمراجعة.",
            "ربط مسار واحد فقط وترك الآخر فارغًا — المحرك يرفض التدفق الناقص. اربط المسارين دائمًا.",
            "لوحة التدفق ← أضف عقدة «شرط» ثم اسحب الوصلات."),
        new("link-table", "كيف أربط جدولًا؟",
            "خطوات البيانات تشير لجداول هذا النظام بالاسم: «قراءة» تجلب سجلات (كل السجلات إن ترك التعبير فارغًا، أو سجلًا واحدًا بتعبير المعرّف)، «استعلام» ينفّذ استعلامًا محفوظًا، «إنشاء سجل» و«تحديث سجل» تكتبان عبر روابط حقل ← معادلة. الحقول غير القابلة للكتابة (تلقائي/محسوب/للقراءة فقط في التحديث) يرفضها المحقق. عمليات الكتابة تشترط مفتاح منع تكرار.",
            "قراءة جدول «المنتجات» في متغير Rows، ثم تصفية وحفظ في جدول «الطلبات».",
            "استخدام اسم جدول من نظام آخر — غير موجود هنا وسيظهر تنبيه في التحليل.",
            "خصائص الخطوة ← الجدول/الاستعلام، ومنشئ الروابط حقل←معادلة."),
        new("export-doc", "كيف أصدر مستندًا؟",
            "خطوات المكتب حقيقية وتعمل محليًا دون برامج خارجية: «تصدير Excel» يصدّر جدولًا كاملًا إلى ملف xlsx في مجلد الصادرات، «مستند Word» يبني ملف docx من نص قالب فيه مواضع {اسم_متغير} تُدمج من روابط القيم والمتغيرات، و«عرض PowerPoint» يبني pptx من شرائح (العنوان ← النقاط). الناتج يُحفظ في متغير الهدف (مسار الملف). في المعاينة تُتحقق الخطوات دون كتابة أي ملف.",
            "قالب Word: «فاتورة {CustomerName} بقيمة {Total}» مع رابطي CustomerName وTotal.",
            "موضع {غير_معرّف} في القالب — اربطه في روابط القيم أو أضف متغيرًا بنفس الاسم.",
            "معالج «تكامل المستندات» أو مرحلة المخرجات في المعالج."),
        new("test-op", "كيف أختبر العملية؟",
            "وضع «اختبار سريع» وزر «اختبار» في الأعلى يشغّلان معاينة آمنة: تُنفَّذ الخطوات بالفعل لكن أي كتابة في الجداول تُتراجع، ولا تُكتب ملفات. املأ المدخلات (أو استخدم الافتراضي)، شاهد نتيجة كل خطوة والمخرجات، أو افتح «تصحيح» للتنقل خطوة خطوة مع نقاط توقف.",
            "اختبر بمدخلات حدودية: مدخل صفري، نص فارغ، قيمة كبيرة.",
            "اختبار مسودة معدّلة لم تُحفظ بعد للتنفيذ الفعلي — الفعلي يشترط تطابق النسخة المنشورة المحفوظة.",
            "زر «اختبار» أو لوحة الاختبار السريع."),
        new("fix-errors", "كيف أصلح الأخطاء؟",
            "لوحة «تحليل العملية» تفحص التعريف دون تشغيله وتعرض بالعربية: الخطوات غير المرتبطة، الوصلات المكسورة، الجداول والحقول غير الموجودة، المعادلات الخاطئة صياغة، المسارات الناقصة. انقر أي نتيجة لينتقل الاستوديو للعنصر مباشرة. الإصلاح دائمًا بيدك — لا يغيّر المحلل المنطق تلقائيًا.",
            "«الحقل X غير موجود في جدول Y» ← اختر حقلًا موجودًا من منتقي الحقول.",
            "تجاهل التحذيرات ثم النشر — قد تنجح المعاينة ويفشل التنفيذ الحقيقي.",
            "زر «تحليل العملية» أعلى الاستوديو."),
        new("develop-existing", "كيف أطور عملية موجودة؟",
            "افتح العملية من القائمة الرئيسية (المسودات قابلة للتعديل). أضف خطوات من لوحة التدفق أو عدّل خصائص خطوة قائمة، ثم أعد الاختبار والتحليل، واحفظ. لنسخة منفصلة استخدم «حفظ باسم». التعديل على عملية منشورة يحوّلها لمسودة عند الحفظ في سير العمل الحالي للاستوديو — راجع الحالة قبل النشر من جديد.",
            "أضف خطوة تحقق جديدة بعد خطوة القراءة واربطها في السلسلة.",
            "تعديل عملية يعتمد عليها زر في شاشة دون إعادة نشرها — الزر سيشغّل النسخة المنشورة القديمة.",
            "القائمة الرئيسية ← افتح العملية ← لوحة التدفق والخصائص."),
        new("variables", "المدخلات والمخرجات والمتغيرات",
            "المتغيرات هي بيانات العملية: مدخل (يأتي من المشغّل أو الزر)، مخرج (نتيجة معلنة)، محلي (داخلي)، أو حقل (من سجل الشاشة). لكل متغير اسم ونوع وقيمة افتراضية اختيارية. خطوات النتيجة تعلن متغيراتها تلقائيًا، لكن الأفضل إعلان المدخلات والمخرجات صراحة من زر «المتغيرات».",
            "مدخل Amount من نوع رقم عشري مطلوب، ومخرج Result.",
            "متغيران بنفس الاسم أو اسم فيه [ ] — يرفضهما المحقق.",
            "زر «المتغيرات» في شريط الأدوات."),
        new("call", "استدعاء عملية فرعية",
            "عقدة «استدعاء عملية» تشغّل عملية منشورة أخرى داخل عمليتك: اربط مدخلاتها المطلوبة بمعادلات، ونتيجتها تصل لمتغير الهدف. الفروع المتوازية (Parallel) تحسب عدة عمليات منشورة بلا آثار جانبية معًا. الاستدعاء الدائري ممنوع ويرفضه المحلل والمحرك.",
            "عملية «فاتورة» تستدعي «حساب الضريبة» المنشورة.",
            "استدعاء عملية مسودة — انشر الفرعية أولًا.",
            "لوحة التدفق ← عقدة «استدعاء عملية»، خصائصها: العملية + الروابط."),
        new("modes", "الوضع المبسط والوضع المتقدم",
            "الوضع المبسط يعرض الصفحة الرئيسية والخطوات مرتبة كقائمة إرشادية مع التحليل والاختبار والشرح والمساعدة — مناسب لبدء العمل اليومي. الوضع المتقدم يعرض لوحة التدفق الكاملة (سحب وربط وتجميع وتكبير) ولوحة الخصائص والمصحح. الانتقال بينهما لا يفقد العملية أو التعديلات لأنهما يعرضان نفس التعريف.",
            "ابدأ مبسطًا من المعالج، وانتقل للمتقدم عند الحاجة للربط الدقيق أو الحلقات.",
            "لا يوجد — التبديل آمن دائمًا.",
            "شريط الأعلى: «الوضع المبسط | الوضع المتقدم»."),
        new("flow", "محرر التدفق المرئي",
            "لوحة التدفق تعرض الخطوات كبطاقات مترابطة بالأسهم: أسهم خضراء للمسار البديل (لا/خروج)، حمراء لمسار الخطأ، وعناوين للحالات. أضف خطوة بالزر أو السحب، اسحب البطاقات للترتيب المكاني، اختر منفذًا ثم انقر الهدف للربط، Ctrl للنقر المتعدد، العجلة مع Ctrl للتكبير، F9 لنقاط التوقف، وزر «ترتيب» لترتيب البطاقات حسب مسارات التنفيذ. التراجع/الإعادة من الأعلى (Ctrl+Z/Y) عبر سجل تصميم النظام.",
            "اسحب منفذ «نعم» من عقدة شرط إلى خطوة الحفظ.",
            "ترك خطوة عائمة غير مرتبطة — ستظهر في التحليل كتحذير.",
            "الوضع المتقدم ← اللوحة المركزية."),
        new("publish", "النشر والاعتماد",
            "النشر يجعل العملية قابلة للتنفيذ الفعلي والأزرار والاستدعاءات. قبل النشر يعرض الاستوديو تأكيدًا ويحفظ تصميم النظام. التنفيذ الفعلي يشترط أيضًا صلاحية «تشغيل» وإجراء العملية للمستخدم. إلغاء النشر (تحويل لمسودة) يوقف الاستدعاءات بعد الحفظ — للاحتفاظ بنسختين استخدم «حفظ باسم».",
            "انشر بعد نجاح المعاينة والتحليل بلا أخطاء.",
            "نشر عملية كتابة دون مفتاح منع تكرار — يرفضها المحرك.",
            "زر «نشر» في الأعلى."),
    ];

    public static OperationHelpTopic? Get(string id) => All.FirstOrDefault(t => t.Id == id);

    public static IReadOnlyList<OperationHelpTopic> Search(string? term)
    {
        if (string.IsNullOrWhiteSpace(term)) return All;
        var key = term.Trim();
        return All.Where(t => t.Title.Contains(key, StringComparison.OrdinalIgnoreCase)
            || t.Body.Contains(key, StringComparison.OrdinalIgnoreCase)
            || t.Example.Contains(key, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Contextual topics for a selected flow node kind.</summary>
    public static IReadOnlyList<OperationHelpTopic> ForNode(OperationKind kind)
    {
        var ids = kind switch
        {
            K.Set => new[] { "formula", "variables" },
            K.If or K.Switch => new[] { "condition", "flow" },
            K.Validate => new[] { "condition", "test-op" },
            K.Read or K.Query or K.Create or K.Update or K.Delete or K.Filter or K.Sort or K.Group or K.Merge or K.Map or K.Rules => new[] { "link-table" },
            K.ExportExcel or K.CreateWord or K.CreatePresentation => new[] { "export-doc" },
            K.Call or K.Parallel => new[] { "call" },
            K.Start or K.End or K.Return or K.Stop or K.Break or K.Continue => new[] { "flow" },
            K.Repeat or K.ForEach or K.While or K.DoWhile => new[] { "flow", "condition" },
            K.Begin or K.Commit or K.Rollback => new[] { "link-table", "publish" },
            K.Wait => new[] { "test-op" },
            K.Comment => new[] { "flow" },
            _ => new[] { "flow" }
        };
        return ids.Select(Get).OfType<OperationHelpTopic>().ToList();
    }

    /// <summary>Contextual topics for a UI action type (buttons, screens).</summary>
    public static IReadOnlyList<OperationHelpTopic> ForAction(ActionType type)
    {
        var ids = type switch
        {
        ActionType.RunComplexOperation => new[] { "link-button", "publish" },
        ActionType.OpenScreen or ActionType.OpenDialog or ActionType.OpenTab or ActionType.OpenForm => new[] { "add-screen", "link-button" },
        ActionType.Add or ActionType.Edit or ActionType.Delete or ActionType.Save => new[] { "link-table", "link-button" },
        ActionType.Calculate or ActionType.SetVariable or ActionType.SetField => new[] { "formula" },
        ActionType.Validate => new[] { "condition", "test-op" },
        ActionType.ExportPdf or ActionType.ExportXlsx or ActionType.ExportCsv or ActionType.Print => new[] { "export-doc" },
        ActionType.ShowMessage => new[] { "link-button" },
            _ => new[] { "link-button" }
        };
        return ids.Select(Get).OfType<OperationHelpTopic>().ToList();
    }
}

public sealed record OperationLessonStep(string Title, string Instruction, string CheckId, string ApplyKind);

public sealed class OperationLesson
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Goal { get; init; }
    public required IReadOnlyList<OperationLessonStep> Steps { get; init; }
}

/// <summary>Interactive, safe lessons. They operate on an isolated in-memory draft — never on the user's real system data or saved designs — until the learner explicitly saves the lesson draft.</summary>
public static class OperationLessons
{
    public static IReadOnlyList<OperationLesson> All { get; } =
    [
        new()
        {
            Id = "first-operation", Title = "درس 1: أول عملية — حساب وإرجاع", Goal = "أنشئ عملية تحسب قيمة وترجعها، وتحقق منها بالمحلل.",
            Steps =
            [
                new("مسودة الدرس جاهزة", "ابدأ: مسودة الدرس تحتوي عقدتي «بداية» و«نهاية». هذا هو هيكل كل عملية.", "has-start-end", ""),
                new("أضف خطوة حساب", "نفّذ الخطوة التالية لإضافة عقدة «تعيين / معادلة» بين البداية والنهاية.", "has-set", "set"),
                new("اكتب معادلة", "المعادلة داخل خطوة الحساب: [Quantity] * [UnitPrice]. نفّذ لإضافتها ومسودة الدرس جاهزة بمدخلين.", "formula-valid", "formula"),
                new("أرجع النتيجة", "أضف عقدة «إرجاع» ترجع [Total] بدل النهاية الصامتة.", "has-return", "return"),
                new("تحقق بالمحلل", "اضغط «تحقق» للتأكد أن التعريف سليم تمامًا (بدون أخطاء).", "analyzer-clean", ""),
            ]
        },
        new()
        {
            Id = "inputs-variables", Title = "درس 2: المدخلات والمخرجات", Goal = "أعلن مدخلات العملية ومخرجها واستخدمها في المعادلة.",
            Steps =
            [
                new("أضف مدخلًا", "نفّذ لإضافة مدخل رقمي مطلوب اسمه Amount.", "has-input", "input"),
                new("استخدم المدخل", "نفّذ لإضافة معادلة تستخدم المدخل: [Amount] * 1.15.", "uses-input", "formula"),
                new("أضف مخرجًا معلنًا", "نفّذ لإعلان مخرج باسم Result وإرجاعه.", "has-output", "output"),
                new("تحقق بالمحلل", "اضغط «تحقق» — يجب أن يكون التعريف سليمًا.", "analyzer-clean", ""),
            ]
        },
        new()
        {
            Id = "condition-branch", Title = "درس 3: شرط ومساران", Goal = "ابنِ شرطًا له مسار «نعم» ومسار «لا» مرتبطين بالكامل.",
            Steps =
            [
                new("مدخل الشرط", "نفّذ لإضافة مدخل Amount ومعادلة تحقق.", "has-input", "input"),
                new("أضف عقدة شرط", "نفّذ لإضافة عقدة «شرط»: [Amount] > 1000.", "has-if", "if"),
                new("اربط المسارين", "نفّذ لربط «نعم» بخطوة إرجاع و«لا» بخطوة نهاية.", "if-wired", "wire"),
                new("تحقق بالمحلل", "اضغط «تحقق» — لا خطوات غير مرتبطة ولا مسارات ناقصة.", "analyzer-clean", ""),
            ]
        },
        new()
        {
            Id = "test-and-publish", Title = "درس 4: اختبار ثم اعتماد", Goal = "افهم دورة: بناء ← تحليل ← معاينة آمنة ← (اختياري) حفظ كمسودة حقيقية.",
            Steps =
            [
                new("ابنِ العملية", "نفّذ لإضافة مدخل ومعادلة وإرجاع.", "uses-input", "formula"),
                new("حلّل أولًا", "اضغط «تحقق» — التعريف سليم يعني أن المعاينة ستعمل.", "analyzer-clean", ""),
                new("جرّب المعاينة", "المعاينة (في لوحة الاختبار) تشغّل الخطوات وتتراجع عن الكتابات. اضغط «تنفيذ تجريبي» هنا لتسجيل التجربة.", "tested", "test"),
                new("احفظ كمسودة", "عند اكتمال الدرس يمكنك حفظ مسودة الدرس كعملية حقيقية من زر أسفل الدرس — أو حذفها لاحقًا من القائمة الرئيسية.", "analyzer-clean", ""),
            ]
        },
    ];

    public static OperationLesson? Get(string id) => All.FirstOrDefault(l => l.Id == id);

    /// <summary>Fresh isolated draft for a lesson (Start+End only, never saved to any design).</summary>
    public static ComplexOperation NewDraft(string title) => new()
    {
        Name = title,
        Description = "مسودة تعليمية معزولة من دروس الاستوديو — لا تمس بيانات حقيقية.",
        Status = OperationStatus.Draft,
        Category = "تعليمي",
        Nodes =
        [
            new() { Kind = K.Start, Name = "البداية", Y = 40 },
            new() { Kind = K.End, Name = "النهاية", Y = 220 }
        ]
    };
}

public static class LessonChecks
{
    public static bool IsSatisfied(string checkId, ComplexOperation draft, SystemDesign? design, bool tested = false)
    {
        var nodes = draft.Nodes ?? [];
        bool StartEnd() => nodes.Any(n => n.Kind == K.Start) && nodes.Any(n => n.Kind is K.End or K.Return);
        return checkId switch
        {
            "has-start-end" => StartEnd(),
            "has-set" => nodes.Any(n => n.Kind == K.Set),
            "has-return" => nodes.Any(n => n.Kind == K.Return),
            "has-if" => nodes.Any(n => n.Kind == K.If),
            "if-wired" => nodes.Any(n => n.Kind == K.If && !string.IsNullOrWhiteSpace(n.Next) && !string.IsNullOrWhiteSpace(n.Alternate)),
            "has-input" => (draft.Variables ?? []).Any(v => v.Scope is S.Input or S.Field),
            "uses-input" => UsesInput(draft),
            "has-output" => (draft.Variables ?? []).Any(v => v.Scope == S.Output) || nodes.Any(n => n.Kind == K.Return),
            "formula-valid" => nodes.Where(n => n.Kind == K.Set).All(n => !string.IsNullOrWhiteSpace(n.Expression))
                && !OperationAnalyzer.Analyze(draft, design).Any(i => i.Code == "bad-expression"),
            "analyzer-clean" => OperationAnalyzer.Analyze(draft, design).All(i => i.Severity != OperationDiagnosticSeverity.Error),
            "tested" => tested,
            _ => false
        };
    }

    private static bool UsesInput(ComplexOperation draft)
    {
        var inputs = (draft.Variables ?? []).Where(v => v.Scope is S.Input or S.Field).Select(v => v.Name).ToList();
        if (inputs.Count == 0) return false;
        var texts = (draft.Nodes ?? []).SelectMany(n => new[] { n.Expression }.Concat((n.Bindings?.Values ?? Enumerable.Empty<string>())));
        return texts.Any(t => !string.IsNullOrWhiteSpace(t) && inputs.Any(i => t!.Contains($"[{i}]", StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>Stateful lesson runner over an in-memory draft. Guided edits only ever touch the lesson draft.</summary>
public sealed class LessonRunner
{
    public LessonRunner(OperationLesson lesson) { Lesson = lesson; Draft = OperationLessons.NewDraft(lesson.Title); }
    public OperationLesson Lesson { get; }
    public ComplexOperation Draft { get; private set; }
    public int StepIndex { get; private set; }
    public bool Tested { get; private set; }
    public bool Finished => StepIndex >= Lesson.Steps.Count;
    public OperationLessonStep? CurrentStep => Finished ? null : Lesson.Steps[StepIndex];

    public void Restart()
    {
        Draft = OperationLessons.NewDraft(Lesson.Title);
        StepIndex = 0; Tested = false;
    }

    /// <summary>Applies the guided edit for the current step to the lesson draft (never to a saved design).</summary>
    public bool ApplyCurrent()
    {
        var step = CurrentStep;
        if (step is null) return false;
        switch (step.ApplyKind)
        {
            case "set": InsertBeforeEnd(new OperationNode { Kind = K.Set, Name = "حساب القيمة", Expression = "[Quantity] * [UnitPrice]", Target = "Total" }); return true;
            case "formula":
            {
                EnsureInput("Quantity"); EnsureInput("UnitPrice");
                var set = (Draft.Nodes ?? []).FirstOrDefault(n => n.Kind == K.Set);
                if (set is null) InsertBeforeEnd(new OperationNode { Kind = K.Set, Name = "حساب القيمة", Expression = "[Quantity] * [UnitPrice]", Target = "Total" });
                else { set.Expression = "[Quantity] * [UnitPrice]"; if (string.IsNullOrWhiteSpace(set.Target)) set.Target = "Total"; }
                return true;
            }
            case "return":
            {
                var ret = new OperationNode { Kind = K.Return, Name = "إرجاع النتيجة", Expression = "[Total]", Target = "Result" };
                InsertBeforeEnd(ret);
                return true;
            }
            case "input": EnsureInput("Amount"); return true;
            case "output":
            {
                Draft.Variables ??= [];
                if (!Draft.Variables.Any(v => v.Scope == S.Output))
                    Draft.Variables.Add(new OperationVariable { Name = "Result", Type = OperationType.Decimal, Scope = S.Output });
                if (!(Draft.Nodes ?? []).Any(n => n.Kind == K.Return))
                    InsertBeforeEnd(new OperationNode { Kind = K.Return, Name = "إرجاع النتيجة", Expression = "[Amount] * 1.15", Target = "Result" });
                return true;
            }
            case "if":
            {
                EnsureInput("Amount");
                var ifNode = new OperationNode { Kind = K.If, Name = "شرط المبلغ", Expression = "[Amount] > 1000" };
                InsertBeforeEnd(ifNode);
                return true;
            }
            case "wire":
            {
                var ifNode = (Draft.Nodes ?? []).FirstOrDefault(n => n.Kind == K.If);
                if (ifNode is null) return false;
                var yes = new OperationNode { Kind = K.Return, Name = "مسار الموافقة", Expression = "\"مقبول\"", Target = "Result" };
                var no = (Draft.Nodes ?? []).FirstOrDefault(n => n.Kind == K.End) ?? new OperationNode { Kind = K.End, Name = "النهاية" };
                Draft.Nodes ??= [];
                if (!Draft.Nodes.Contains(yes)) Draft.Nodes.Add(yes);
                if (!Draft.Nodes.Contains(no)) Draft.Nodes.Add(no);
                ifNode.Next = yes.Id; ifNode.Alternate = no.Id;
                Layout();
                return true;
            }
            case "test": Tested = true; return true;
            default: return false;
        }
    }

    public bool IsCurrentSatisfied(SystemDesign? design) =>
        CurrentStep is { } step && LessonChecks.IsSatisfied(step.CheckId, Draft, design, Tested);

    public bool Advance(SystemDesign? design, bool force = false)
    {
        if (Finished) return false;
        if (!force && !IsCurrentSatisfied(design)) return false;
        StepIndex++;
        return true;
    }

    public bool Skip()
    {
        if (Finished) return false;
        StepIndex++;
        return true;
    }

    public void Back() { if (StepIndex > 0) StepIndex--; }

    private void EnsureInput(string name)
    {
        Draft.Variables ??= [];
        if (!(Draft.Variables?.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) ?? false))
            Draft.Variables.Add(new OperationVariable { Name = name, Scope = S.Input });
    }

    private void InsertBeforeEnd(OperationNode node)
    {
        Draft.Nodes ??= [];
        var end = Draft.Nodes.FirstOrDefault(n => n.Kind == K.End);
        var start = Draft.Nodes.FirstOrDefault(n => n.Kind == K.Start);
        node.Y = end is not null ? Math.Max(24, end.Y - 170) : 120;
        if (end is not null && end.Y - node.Y < 170) end.Y = node.Y + 170;
        Draft.Nodes.Add(node);
        // Keep the main chain linked: Start → … → new → End (only rewires Next before End).
        var pred = Draft.Nodes.Where(n => n.Id != node.Id && n.Kind is not (K.End or K.Return or K.Stop))
            .OrderByDescending(n => n.Y).FirstOrDefault();
        if (pred is not null)
        {
            if (end is not null) node.Next = end.Id;
            pred.Next = node.Id;
        }
        else if (start is not null) { start.Next = node.Id; if (end is not null) node.Next = end.Id; }
        Layout();
    }

    private void Layout()
    {
        int i = 0;
        foreach (var n in Draft.Nodes ?? []) { if (n.Kind is K.Start or K.End or K.Set or K.Return or K.If) n.Y = 40 + (i++) * 170; }
    }
}
