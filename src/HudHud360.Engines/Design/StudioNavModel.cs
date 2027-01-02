namespace HudHud360.Engines.Design;

/// <summary>One navigable studio route (Phase 4 sidebar regrouping). <see cref="RouteId"/> is the stable identity
/// (<c>ShowSection(title)</c> resolves by <see cref="Title"/> for the pre-Phase-4 sections, so RouteId = Title there);
/// <see cref="DesignerName"/> is the internal type name shown only in Developer Mode.</summary>
public sealed record StudioNavRoute(string RouteId, string Title, string DesignerName, string? SubtitleAr, string IconKey);

/// <summary>A collapsible sidebar group. Developer group is hidden unless Developer Mode is on.</summary>
public sealed record StudioNavGroup(string Id, string TitleAr, bool DeveloperOnly, IReadOnlyList<StudioNavRoute> Routes);

/// <summary>
/// Phase 4 studio navigation taxonomy: the flat 19-item list regrouped into 4 logical groups + a hidden
/// developer group, with the AI assistant pinned outside the groups. Every pre-Phase-4 route is preserved
/// exactly once (backward compatible — no navigation path is removed), plus the new audit-log route.
/// The UI (StudioWindow) renders this model; the contract is unit-tested here.
/// </summary>
public static class StudioNavModel
{
    public const string AiRouteId = "المساعد الذكي";
    public const string AuditRouteId = "سجل التدقيق";

    public static readonly StudioNavRoute AiRoute = new(AiRouteId, "المساعد الذكي", "SmartBuilder", "بناء الأنظمة بالوصف النصي — محلياً", "sparkles");

    public static readonly IReadOnlyList<StudioNavGroup> Groups =
    [
        new("data", "البيانات", false,
        [
            new("البيانات", "البيانات", "DataDesigner", "الجداول والحقول والفهارس", "database"),
            new("استوديو العلاقات", "استوديو العلاقات", "RelationshipStudio", "مخطط ERD وصحة العلاقات", "schema"),
            new("الاستعلامات", "الاستعلامات", "QueriesDesigner", "استعلامات قراءة مخصصة", "search"),
        ]),
        new("ui", "الواجهات والمخرجات", false,
        [
            new("الشاشات", "الشاشات", "ScreenDesigner", "شاشات التشغيل التفاعلية", "layout-dashboard"),
            new("لوحات المعلومات", "لوحات المعلومات", "DashboardsDesigner", "مؤشرات ورسوم متابعة", "chart-bar"),
            new("النماذج", "النماذج", "FormsDesigner", "نماذج الإدخال والتحقق", "file-text"),
            new("التقارير", "التقارير", "ReportsDesigner", "تقارير وطباعة", "printer"),
            new("التنقل", "التنقل", "NavigationDesigner", "القوائم والصفحات", "menu-2"),
            new("الثيم والهوية", "الثيم والهوية", "ThemeDesigner", "الألوان والخطوط والشعار", "palette"),
        ]),
        new("logic", "المنطق والأتمتة", false,
        [
            new("القواعد", "القواعد", "RulesDesigner", "قواعد حقول وسجلات وتنبيهات فورية", "sliders"),
            new("سير العمل", "سير العمل", "WorkflowsDesigner", "تسلسل مهام واعتمادات بين المستخدمين عبر الزمن", "workflow"),
            new("استوديو الكتل", "استوديو الكتل", "BlockStudio", "كتل منطق قابلة لإعادة الاستخدام داخل العمليات", "puzzle"),
            new("استوديو العمليات المعقدة", "استوديو العمليات المعقدة", "ComplexOperationsStudio", "عمليات منشورة متعددة الخطوات تُشغَّل بزر واحد", "git-branch"),
        ]),
        new("admin", "الإدارة والنشر", false,
        [
            new("المستخدمون والصلاحيات", "المستخدمون والصلاحيات", "SecurityDesigner", "الحسابات والأدوار والأمان", "users"),
            new("الإصدارات", "الإصدارات", "VersionsDesigner", "لقطات التصميم المرقمة والاسترجاع", "clock"),
            new(AuditRouteId, "سجل التدقيق", "AuditViewerSection", "من فعل ماذا ومتى — مع الفروق والتحقق", "list-checks"),
            new("إعدادات النظام", "إعدادات النظام", "SettingsDesigner", "النسخ والخمول والتخزين", "settings"),
        ]),
        new("developer", "أدوات المطور", true,
        [
            new("تصحيح الكتل", "تصحيح الكتل", "BlockDebugger", "تتبع تنفيذ الكتل خطوة بخطوة", "bug"),
            new("البيئة الموحدة", "البيئة الموحدة", "UnifiedDesignEnvironment", "عرض موحد للكيانات الداخلية", "eye"),
        ]),
    ];

    /// <summary>Every route reachable from the sidebar (grouped routes + pinned AI), title-keyed.</summary>
    public static IReadOnlyList<StudioNavRoute> AllRoutes =>
        Groups.SelectMany(g => g.Routes).Append(AiRoute).ToList();

    public static StudioNavRoute? Find(string routeId) =>
        AllRoutes.FirstOrDefault(r => string.Equals(r.RouteId, routeId, StringComparison.Ordinal));

    public static StudioNavGroup? GroupOf(string routeId) =>
        Groups.FirstOrDefault(g => g.Routes.Any(r => string.Equals(r.RouteId, routeId, StringComparison.Ordinal)));
}
