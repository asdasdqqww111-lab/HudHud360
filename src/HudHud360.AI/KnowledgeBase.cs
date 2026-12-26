namespace HudHud360.AI;

/// <summary>
/// KnowledgeBase (component 11) — the platform knowledge documents the AI reasons over.
/// Ships with curated Arabic knowledge about هدهد ٣٦٠ features, engines, permissions, etc.
/// Ingest is local; nothing leaves the machine.
/// </summary>
public sealed class KnowledgeBase
{
    private readonly List<KnowledgeDoc> _docs = [];

    public sealed record KnowledgeDoc(string Id, string Text, string Source, string Category);

    public KnowledgeBase()
    {
        SeedDefaults();
    }

    public IReadOnlyList<KnowledgeDoc> Documents => _docs;

    public void Add(string id, string text, string source, string category = "منصة")
    {
        _docs.Add(new KnowledgeDoc(id, text, source, category));
    }

    private void SeedDefaults()
    {
        Add("kb-about", "هدهد ٣٦٠ منصة محلية لإدارة الأنظمة الشاملة: تصميم الجداول والعلاقات، بناء الواجهات، أتمتة workflow، القواعد الشرطية، التقارير، الأرشفة، والأدوار والصلاحيات. تعمل بالكامل دون إنترنت.", "دليل المنصة");
        Add("kb-design", "محرر التصميم يتيح إنشاء أنظمة من الجداول والحقول والعلاقات، مع خمسة أنماط تنسيق: مطلق، شبكة، تكديس، إرساء، وتدفق. يوجد ٢١ قالباً جاهزاً.", "محرر التصميم");
        Add("kb-engines", "منصات هدهد ٣٦٠ تحتوي على محركات: التصميم، القواعد، workflow، السجلات، المهام، الجرد، المستندات، البحث، الأرشفة، والإجراءات.", "المحركات");
        Add("kb-permissions", "تحكم الأذونات على ثلاثة مستويات: صلاحيات النظام، صلاحيات الجدول، وصلاحيات الحقل، مع ثلاث قواعد نطاق للسجلات. هناك ١٠ صلاحيات نظام و ١٤ صلاحية جدول.", "الأمان");
        Add("kb-agent", "الوكيل المحلي (HudHud360Agent) يخدم الأتمتة المجدولة. لا يتصل بالشبكة مطلقاً ويعمل فقط بعد موافقة المستخدم في مدير النظام.", "الوكيل المحلي");
        Add("kb-ai", "ذكاء هدهد ٣٦٠ المحلي: يصمم الأنظمة من وصف طبيعي، يحلل البيانات، يجيب من معرفة المنصة، ويشغل أدوات النظام تحت أذونات المستخدم. يعمل على الجهاز دون اتصال خارجي.", "ذكاء هدهد ٣٦٠");
        Add("kb-templates", "القوالب الجاهزة تشمل مخازن، مبيعات، خدمة عملاء، تعليم، صحة، ومزيد. يمكن تعديلها أو استخدامها كنقطة بداية.", "القوالب");
        Add("kb-data", "البيانات مخزّنة محلياً في قاعدة SQLite. تدعم الاستعلام، التصدير إلى Excel و PDF، والربط بين السجلات.", "البيانات");
        Add("kb-reports", "محرك التقارير يولد تقارير من الجداول مع دعم المجموعات، المتوسطات، العدد، والتجميع. يمكن تصدير التقارير بصيغ متعددة.", "التقارير");
        Add("kb-workflow", "محرك workflow يدعم ١١ نوع محفز و ٨ خطوات، مع جدولة الأتمتة.", "أتمتة workflow");
        Add("kb-portable", "النسخة المحمولة تعمل من أي مجلد دون تثبيت وتحتفظ ببياناتها محلياً.", "النسخة المحمولة");
        Add("kb-offline", "كل وظائف هدهد ٣٦٠ وذكائه تعمل دون اتصال. لا يوجد تتبع أو تحليلات أو اتصال بأي خدمة خارجية.", "العمل المحلي");
    }
}

/// <summary>
/// AiMemoryStore (component 15) — bounded conversation memory, persisted locally per session.
/// </summary>
public sealed class AiMemoryStore
{
    private readonly List<AiMessage> _messages = [];
    private readonly int _maxTurns;

    public AiMemoryStore(AiConfiguration cfg) => _maxTurns = Math.Max(2, cfg.MemoryTurns) * 2;

    public IReadOnlyList<AiMessage> History => _messages.ToList();

    public void Add(AiMessage msg)
    {
        _messages.Add(msg);
        while (_messages.Count > _maxTurns) _messages.RemoveAt(0);
    }

    public void Clear() => _messages.Clear();
}
