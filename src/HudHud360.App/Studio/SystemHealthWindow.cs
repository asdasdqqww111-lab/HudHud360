using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.Engines.Runtime;
using HudHud360.Engines.System;

namespace HudHud360.App.Studio;

/// <summary>
/// Local-first Trust Center (Phase 3): friendly status cards with values measured on this device right now
/// (database integrity read-only, schema/relation health, attachments writability, free disk, Arabic font
/// glyph coverage, optional local service). Replaces the ambiguous «فحص المحركات» button. Diagnostic export
/// contains measurements only. «إصلاح آمن» runs only non-destructive Copilot fixes (missing indexes) through
/// the Preview-&amp;-Confirm card; the full engine diagnostics text remains available as a secondary view.
/// </summary>
public sealed class SystemHealthWindow : HhWindow
{
    private readonly StudioWindow _studio;
    private readonly StackPanel _cards = new();
    private SystemHealthService? _service;
    private List<HealthCard> _results = [];

    public SystemHealthWindow(StudioWindow studio) : base("مركز الثقة والسلامة — هدهد ٣٦٠", 860, 680, true)
    {
        _studio = studio;
        Owner = studio;
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(Ui.Title("مركز الثقة والسلامة"));
        body.Children.Add(Ui.Text("كل القيم أدناه مقاسة على هذا الجهاز الآن — فحوص محلية فقط، لا تغادر أي معلومة الجهاز. البطاقات: سليم / يحتاج انتباه / خطأ.", 13, wrap: true));

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(1)
        };
        badge.SetResourceReference(Border.BorderBrushProperty, "Hh.Primary");
        badge.Child = Ui.Text("🔒 يعمل محلياً 100% — لا تغادر بياناتك الجهاز", 12, bold: true);
        body.Children.Add(badge);

        _cards.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(_cards);

        var exportJson = Ui.Btn("⬇ تصدير تقرير تشخيص (JSON)", () => Export(json: true), tooltip: "قياسات فقط — بلا كلمات مرور أو أسرار أو قيم سجلات");
        var exportText = Ui.Btn("⬇ تصدير تقرير تشخيص (نصي)", () => Export(json: false), tooltip: "قياسات فقط — بلا كلمات مرور أو أسرار أو قيم سجلات");
        var safeRepair = Ui.Btn("🛠 إصلاح آمن", SafeRepair, "Hh.PrimaryButton", "إصلاحات غير مدمرة فقط (فهارس مفقودة) — مع معاينة وتأكيد قبل التطبيق");
        var engines = Ui.Btn("تشخيص المحركات (النصي الكامل)", ShowEngineDiagnostics, tooltip: "فحص القاعدة والعلاقات والمخطط والتدقيق والعمليات المحفوظة دون تعديلها");
        var refresh = Ui.Btn("↻ إعادة الفحص", Refresh);
        body.Children.Add(Ui.Row(safeRepair, exportJson, exportText, engines, refresh));
        body.Children.Add(Ui.Text("طباعة التقارير: القالبات الحالية (A4 و80مم وPDF) ترث اتجاهاً يمين-إلى-يسار وخطاً عربياً كامل التغطية؛ ملف تعريف الطباعة الموحّد موثّق كعقد في Reporting.IPrintTemplateProfile.", 12, muted: true, wrap: true));

        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Refresh();
    }

    private void Refresh()
    {
        var dbPath = _studio.S.Sys.Context.Db.Path;
        var storage = new SystemPaths(_studio.S.Sys.Context.Info.StoragePath).Attachments;
        var svc = SystemHealthService.ForSystem(() => _studio.Design, dbPath, storage, serviceStatus: null);
        _service = svc;
        _results = svc.Inspect();
        // Overlay the real glyph probe (ForSystem is UI-free) onto the fonts card.
        var fontsCard = _results.FirstOrDefault(c => c.Key == "fonts");
        if (fontsCard is not null)
        {
            var fp = FontProblemsProbe()();
            fontsCard.Status = fp.Count == 0 ? HealthStatus.Healthy : HealthStatus.Warning;
            fontsCard.DetailAr = fp.Count == 0
                ? "تغطية الحروف العربية والفواصل والأرقام العربية مكتملة في خط الواجهة الحالي (GlyphTypeface)."
                : "حروف ناقصة في خط الواجهة: " + string.Join("، ", fp.Take(8));
        }

        _cards.Children.Clear();
        foreach (var card in _results)
        {
            var token = card.Status switch { HealthStatus.Healthy => "Hh.Success", HealthStatus.Warning => "Hh.Warning", _ => "Hh.Danger" };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2),
                BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            chip.SetResourceReference(Border.BorderBrushProperty, token);
            var chipText = Ui.Text(card.StatusAr, 12, bold: true);
            chipText.SetResourceReference(TextBlock.ForegroundProperty, token);
            chip.Child = chipText;
            head.Children.Add(chip);
            head.Children.Add(Ui.Text(card.TitleAr, 15, bold: true));
            var inner = new StackPanel { Margin = new Thickness(4) };
            inner.Children.Add(head);
            var detail = Ui.Text(card.DetailAr, 13, wrap: true);
            detail.Margin = new Thickness(2, 4, 2, 2);
            inner.Children.Add(detail);
            if (card.ActionAr == "فتح استوديو العلاقات")
            {
                var go = Ui.Btn("فتح استوديو العلاقات", () =>
                {
                    _studio.ShowSection("استوديو العلاقات");
                    Close();
                });
                go.Margin = new Thickness(2, 2, 2, 2);
                inner.Children.Add(go);
            }
            var border = Ui.Card(inner, new Thickness(0, 0, 0, 8));
            border.SetResourceReference(Border.BorderBrushProperty, token);
            _cards.Children.Add(border);
        }
    }

    private static Func<IReadOnlyList<string>> FontProblemsProbe() => () =>
    {
        try
        {
            // Real measurement against the embedded full-coverage font file actually shipped with the app.
            var glyph = new GlyphTypeface(new Uri("pack://application:,,,/Themes/Fonts/NotoNaskhArabic-Regular.ttf"));
            return SystemHealthService.ArabicGlyphProbe(cp => glyph.CharacterMap.ContainsKey((ushort)cp), "Noto Naskh Arabic")();
        }
        catch (Exception ex)
        {
            return [$"تعذّر قياس تغطية الخط: {ex.Message}"];
        }
    };

    private void Export(bool json)
    {
        if (_service is null) return;
        var filter = json ? "تقرير JSON|*.json" : "تقرير نصي|*.txt";
        var name = json ? "hud360-health-report.json" : "hud360-health-report.txt";
        var file = Ui.SaveFile(filter, name, "تصدير تقرير التشخيص");
        if (file is null) return;
        System.IO.File.WriteAllText(file, _service.ExportReport(_results, DateTime.Now, json));
        Ui.Info($"حُفظ التقرير في:\n{file}\n\nيحتوي على قياسات محلية فقط — بلا كلمات مرور أو أسرار أو بيانات سجلات.", "تصدير التقرير");
    }

    private void SafeRepair()
    {
        Ui.Run(() =>
        {
            var proposal = _studio.Copilot.SuggestMissingIndexes();
            if (proposal.Changes.Count == 0)
            {
                Ui.Info("لا توجد إصلاحات آمنة ضرورية الآن — الفهارس مكتملة.", "إصلاح آمن");
                return;
            }
            if (_studio.ApplyCopilotProposal(proposal)) Refresh();
        }, "إصلاح آمن");
    }

    private void ShowEngineDiagnostics()
    {
        Ui.RunAsync(async () =>
        {
            var result = await _studio.S.Sys.Diagnostics.InspectAsync(_studio.S.User);
            Ui.Info(result.Summary(), "تشخيص المحركات والنظام المحفوظ");
        }, "فحص المحركات");
    }
}
