using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Templates;

namespace HudHud360.App.Manager;

/// <summary>
/// First-run onboarding (Phase 4 §7): shown once to a platform admin when the platform holds zero systems.
/// Three starter paths — start from a template, describe a system to the local AI assistant, or import an
/// existing backup package — plus a clear skip («تخطي») that opens the empty home. Fully local, no network.
/// (Templates ship as design starters without demo records — the existing catalog behavior.)
/// </summary>
public sealed class FirstRunWizard : HhWindow
{
    private PlatformService P => AppHost.Platform;

    public FirstRunWizard() : base("مرحباً بك في هدهد ٣٦٠ — ابدأ أول نظام", 860, 680, true)
    {
        var header = Ui.Text("لا توجد أنظمة بعد. اختر طريقة البداية:", 17, bold: true, wrap: true);
        header.Margin = new Thickness(16, 14, 16, 4);

        // Path 1: template
        var templateCard = new SettingsCard
        {
            HeaderTitle = "ابدأ بقالب جاهز",
            HeaderDescription = "قوالب محلية لأنظمة شائعة (تعليم، مخازن، إدارة...) — عدّلها بحرية في الاستوديو بعد الإنشاء.",
            IconKey = "layout-grid",
            Margin = new Thickness(16, 10, 16, 0)
        };
        templateCard.Body = Ui.Text("يفتح معالج إنشاء النظام مع قائمة القوالب المتاحة والاسم والوصف والشعار.", 12.5, muted: true, wrap: true);
        templateCard.Footer = Ui.Btn("اختيار قالب وإنشاء النظام", StartFromTemplate, "Hh.PrimaryButton", "فتح معالج إنشاء نظام من قالب");

        // Path 2: local AI
        var promptBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, Margin = new Thickness(0, 4, 0, 0) };
        Hint.SetText(promptBox, "مثال: نظام مخازن فيه أصناف وكميات وعملاء وفواتير بيع...");
        AutomationProperties.SetName(promptBox, "وصف النظام للمساعد الذكي المحلي");
        var aiCard = new SettingsCard
        {
            HeaderTitle = "أنشئ بالمساعد الذكي المحلي",
            HeaderDescription = "صِف النظام بكلماتك فيُنشأ فارغاً ويُفتح في استوديو المساعد الذكي (دون أي اتصال خارجي).",
            IconKey = "wand",
            Margin = new Thickness(16, 10, 16, 0)
        };
        var aiBody = new StackPanel();
        aiBody.Children.Add(Ui.Text("وصف النظام:", 12.5, muted: true));
        aiBody.Children.Add(promptBox);
        aiCard.Body = aiBody;
        aiCard.Footer = Ui.Btn("إنشاء وفتح المساعد الذكي", () => StartWithAi(promptBox.Text.Trim()), "Hh.PrimaryButton", "إنشاء نظام فارغ وفتحه في المساعد الذكي مع نسخ الوصف للحافظة");

        // Path 3: import package
        var importCard = new SettingsCard
        {
            HeaderTitle = "استورد نسخة موجودة",
            HeaderDescription = "لديك حزمة هدهد ٣٦٠ (.hh360) من جهاز أو نسخة احتياطية؟ استوردها كما هي.",
            IconKey = "upload",
            Margin = new Thickness(16, 10, 16, 0)
        };
        importCard.Body = Ui.Text("تُستورد الحزمة بنظام جديد مستقل — لن تصل إليه أي حسابات حتى تخصصها من «المستخدمون والصلاحيات».", 12.5, muted: true, wrap: true);
        importCard.Footer = Ui.Btn("اختيار ملف حزمة والاستيراد", StartFromImport, "Hh.PrimaryButton", "استيراد حزمة نظام هدهد ٣٦٠");

        var skip = Ui.Btn("تخطي — ابدأ بقائمة فارغة", () => DialogResult = false, tooltip: "إغلاق المعالج وفتح الشاشة الرئيسية الفارغة (يمكن إنشاء نظام في أي وقت)");
        AutomationProperties.SetName(skip, "تخطي معالج البداية");
        skip.HorizontalAlignment = HorizontalAlignment.Center;
        skip.Margin = new Thickness(0, 14, 0, 16);

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(templateCard);
        body.Children.Add(aiCard);
        body.Children.Add(importCard);
        body.Children.Add(skip);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void StartFromTemplate()
    {
        Ui.Run(() =>
        {
            var templates = BuildTemplateList();
            var dlg = new NewSystemDialog(templates, null);
            if (dlg.ShowDialog() != true || dlg.Request is null) return;
            var info = P.CreateSystem(AppHost.S, dlg.Request);
            if (dlg.LogoPath is not null) P.SetLogo(AppHost.S, info.SystemId, dlg.LogoPath);
            OpenStudioOffer(info.SystemId, info.Name);
            DialogResult = true;
        }, "إنشاء نظام من قالب");
    }

    private void StartWithAi(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) { Ui.Info("اكتب وصفاً قصيراً للنظام أولاً (مثال: «نظام مخازن فيه أصناف وفواتير»)."); return; }
        Ui.Run(() =>
        {
            var name = prompt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "نظام جديد";
            if (name.Length > 40) name = name[..40];
            var info = P.CreateSystem(AppHost.S, new NewSystemRequest { Name = name, Description = "أُنشئ عبر معالج البداية (المساعد الذكي المحلي)" });
            var session = SystemSessions.Acquire(info.SystemId);
            if (session is null) { DialogResult = true; return; }
            try
            {
                if (!session.User.Has(Domain.Security.SystemPermission.Design))
                {
                    Ui.Error("حسابك لا يملك صلاحية التصميم في هذا النظام.", "صلاحية غير كافية");
                    DialogResult = true;
                    return;
                }
                var studio = new Studio.StudioWindow(session);
                studio.Show();
                studio.ShowSection("المساعد الذكي");
                Clipboard.SetText(prompt);
                Ui.Info($"أُنشئ النظام «{info.Name}» وفُتح في الاستوديو. الصق وصفك في المساعد الذكي (Ctrl+V) — نُسخ إلى الحافظة — ثم طبّق المقترح.", "المساعد الذكي المحلي");
            }
            finally { SystemSessions.Release(session); }
            DialogResult = true;
        }, "إنشاء نظام عبر المساعد الذكي");
    }

    private void StartFromImport()
    {
        var file = Ui.OpenFile("حزمة هدهد ٣٦٠|*.hh360|كل الملفات|*.*", "استيراد حزمة نظام");
        if (file is null) return;
        Ui.Run(() =>
        {
            var m = P.InspectPackage(AppHost.S, file);
            var name = Ui.Prompt("استيراد حزمة", $"الحزمة: {m.Info.Name}\nأُنشئت: {m.CreatedAt}\n\nاسم النظام الجديد:", m.Info.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            string? pw = m.PortableKeyIncluded ? Ui.PromptPassword("كلمة مرور الحزمة", "أدخل كلمة مرور الحزمة لفك مفاتيح الحقول السرية:") : null;
            var info = P.ImportPackage(AppHost.S, file, name.Trim(), pw);
            Ui.Info($"تم استيراد النظام «{info.Name}» بنجاح.", "استيراد حزمة");
            DialogResult = true;
        }, "استيراد حزمة");
    }

    private void OpenStudioOffer(string systemId, string name)
    {
        if (!Ui.Confirm($"تم إنشاء النظام «{name}» بنجاح.\nهل تريد فتحه في الاستوديو للتصميم الآن؟", "تم الإنشاء", yes: "فتح الاستوديو", no: "لاحقاً")) return;
        var session = SystemSessions.Acquire(systemId);
        if (session is null) return;
        try { new Studio.StudioWindow(session).Show(); }
        finally { SystemSessions.Release(session); }
    }

    private List<TemplateItem> BuildTemplateList()
    {
        var list = new List<TemplateItem> { new("", "نظام فارغ", "ابدأ من الصفر وصمم كل شيء بنفسك.", "أساسي", "＋", false) };
        var hidden = P.HiddenTemplates(AppHost.S).ToHashSet();
        foreach (var t in TemplateCatalog.All)
            if (!hidden.Contains(t.Id)) list.Add(new TemplateItem(t.Id, t.Name, t.Description, t.Category, t.Icon, false));
        foreach (var t in P.CustomTemplates(AppHost.S)) list.Add(new TemplateItem("custom:" + t.Id, t.Name, t.Description ?? "", t.Category, "★", true));
        foreach (var t in P.PluginTemplates(AppHost.S))
            if (!hidden.Contains(t.Id)) list.Add(new TemplateItem(t.Id, t.Name, t.Description ?? "", t.Category, "🧩", false));
        return list;
    }
}
