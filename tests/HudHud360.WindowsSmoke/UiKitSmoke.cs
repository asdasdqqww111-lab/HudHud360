using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.App.Manager;
using HudHud360.App.Runtime;
using HudHud360.Domain.Data;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Design;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

/// <summary>
/// Windows smoke for the HudHud UI Kit: every new style key resolves, all 47 Tabler icons render as
/// geometry, the composed Split/Dropdown/Segmented controls behave, the production UI Gallery builds,
/// motion decisions are correct, and a real RecordFormPanel applies the Wizard template (auto steps →
/// TabControl) plus the per-user template override preference.
/// </summary>
internal static class UiKitSmoke
{
    public static void Run(string systemId, ThemeService theme)
    {
        // --- styles -------------------------------------------------------
        string[] styleKeys =
        [
            "Hh.SecondaryButton", "Hh.TextButton", "Hh.SuccessButton", "Hh.WarningButton", "Hh.ToolbarButton",
            "Hh.DropdownButton", "Hh.SplitButton", "Hh.FabButton", "Hh.SegmentButton",
            "Hud.Btn.Primary", "Hud.Btn.Secondary", "Hud.Btn.Ghost", "Hud.Btn.Danger", "Hud.Btn.DangerGhost", "Hh.ToggleChip",
            "Hh.CardElevated", "Hh.CardAccent", "Hh.CardHover", "Hh.StatCard", "Hh.Chip", "Hh.Badge", "Hh.SliderThumb"
        ];
        foreach (var key in styleKeys)
            Require(Application.Current.TryFindResource(key) is Style, $"UI Kit style '{key}' is missing.");

        // --- icons --------------------------------------------------------
        Require(UiKit.IconNames.Length == 54, $"Expected 54 Tabler icons, found {UiKit.IconNames.Length}.");
        foreach (var name in UiKit.IconNames)
        {
            var icon = UiKit.Icon(name, 20);
            Require(icon.Data is Geometry && icon.Data.Bounds.Width > 0 && icon.Data.Bounds.Height > 0, $"Icon '{name}' did not render geometry.");
        }

        // --- buttons ------------------------------------------------------
        var clicked = 0;
        var primary = UiKit.CreateButton("أساسي", UiButtonVariant.Primary, () => clicked++, icon: "check");
        Require(ReferenceEquals(primary.Style, Application.Current.FindResource("Hud.Btn.Primary")), "Primary variant style mismatch.");
        var fab = UiKit.CreateButton("+", UiButtonVariant.Fab, () => clicked++);
        Pump();
        Require(fab.Width == 48 && fab.Height == 48, "FAB must be 48x48 from its style.");
        var loading = UiKit.CreateButton("تحميل", UiButtonVariant.Secondary, () => { });
        var original = loading.Content;
        UiKit.SetLoading(loading, true);
        Require(!loading.IsEnabled && loading.Content is ProgressBar, "Loading state must disable + show progress.");
        UiKit.SetLoading(loading, false);
        Require(loading.IsEnabled && ReferenceEquals(loading.Content, original), "Loading off must restore content/enabled.");

        var split = UiKit.SplitButton("حفظ", () => clicked++, [("حفظ كمسودة", () => clicked++, "device-floppy")]);
        Require(split is StackPanel { Children.Count: 2 }, "SplitButton must compose main + chevron parts.");
        var dropdown = UiKit.DropdownButton("إجراءات", [("بحث", () => clicked++, "search")]);
        Require(dropdown.Content is StackPanel, "DropdownButton must compose label + chevron.");

        var selected = -1;
        var segments = UiKit.Segmented(["أ", "ب", "ج"], 0, i => selected = i);
        var toggles = segments.Children.Cast<ToggleButton>().ToList();
        toggles[1].IsChecked = true;
        toggles[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggles[1]));
        Require(selected == 1 && toggles[1].IsChecked == true && toggles[0].IsChecked == false,
            "Segmented choice must be exclusive and report the new index.");

        // --- gallery ------------------------------------------------------
        var gallery = UiGallery.Build();
        Require(gallery is ScrollViewer, "UI Gallery must build a scrollable page of real components.");

        // --- motion -------------------------------------------------------
        Require(HudMotion.ShouldAnimate(true, 1, 160), "Motion on + speed 1 must animate.");
        Require(!HudMotion.ShouldAnimate(false, 1, 160), "Motion off must not animate.");
        Require(!HudMotion.ShouldAnimate(true, 0, 160), "Speed 0 must not animate.");
        HudMotion.FadeIn(new Border()); // no-throw headless

        // --- slider template (white-background regression) + Arabic glyph sample ---
        var sliderStyle = Application.Current.FindResource(typeof(Slider)) as Style;
        Require(sliderStyle is not null && sliderStyle.Setters.OfType<System.Windows.Setter>().Any(s => s.Property == Control.TemplateProperty && s.Value is ControlTemplate),
            "Slider must carry the custom UI Kit template (no default light template).");
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 40 };
        var sample = new TextBlock { Text = "١٢٣٫٤٥ ٪ ١٬٢٥٠ = 6.50$" };
        sample.Measure(new Size(500, 100));
        Require(sample.DesiredSize.Width > 0, "Arabic-Indic sample text must measure with the interface font chain.");

        // --- form templates on a real panel -------------------------------
        var session = SystemSessions.Acquire(systemId) ?? throw new InvalidOperationException("Smoke system open failed");
        try
        {
            var d = session.Sys.Context.CloneDesign();
            var t = DesignOps.AddTable(d, "منتجات المعرض", "GalleryItems", withNameField: false);
            DesignOps.AddField(d, t, "الاسم", FieldType.ShortText, name: "Name");
            DesignOps.AddField(d, t, "الكمية", FieldType.Integer, name: "Qty");
            DesignOps.AddField(d, t, "السعر", FieldType.Money, name: "Price");
            DesignOps.Scaffold(d, t);
            session.Sys.Context.SaveDesign(d, session.User);

            var form = new FormDef
            {
                TableId = t.Id,
                Name = "نموذج المعرض",
                LayoutTemplate = FormLayoutTemplate.Wizard,
                Sections =
                [
                    new FormSection { Title = "البيانات الأساسية", Columns = 2, Fields = [new FormFieldDef { FieldId = t.Field("Name")!.Id }] },
                    new FormSection { Title = "الكميات والأسعار", Columns = 2, Fields = [new FormFieldDef { FieldId = t.Field("Qty")!.Id }, new FormFieldDef { FieldId = t.Field("Price")!.Id }] }
                ]
            };
            var panel = new RecordFormPanel(session, t, null, form, null, null, embedded: false, preview: true);
            Require(panel.EffectiveTemplate() == FormLayoutTemplate.Wizard, "Designer Wizard template must be effective.");
            Require(Visuals<TabControl>(panel).Any(), "Wizard template must render sections as step tabs.");

            panel.ApplyTemplate(FormLayoutTemplate.CompactEntry);
            Require(panel.EffectiveTemplate() == FormLayoutTemplate.CompactEntry, "Per-user template override must persist + apply.");
            Require(!Visuals<TabControl>(panel).Any(), "CompactEntry must not render wizard tabs.");

            panel.ApplyTemplate(FormLayoutTemplate.Classic);
            Require(panel.EffectiveTemplate() == FormLayoutTemplate.Classic, "Template override must switch back to Classic.");

            // Tabs: one free-navigation tab per section, no GroupBox chrome.
            var tabsForm = new FormDef
            {
                TableId = t.Id, Name = "تبويبات",
                LayoutTemplate = FormLayoutTemplate.Tabs,
                Sections =
                [
                    new FormSection { Title = "الأساسي", Columns = 2, Fields = [new FormFieldDef { FieldId = t.Field("Name")!.Id }] },
                    new FormSection { Title = "المالي", Columns = 2, Fields = [new FormFieldDef { FieldId = t.Field("Price")!.Id }] }
                ]
            };
            var tabsPanel = new RecordFormPanel(session, t, null, tabsForm, null, null, embedded: false, preview: true);
            var sectionTabs = Visuals<TabControl>(tabsPanel).FirstOrDefault();
            Require(sectionTabs is not null && sectionTabs.Items.Count == 2, "Tabs template must render one tab per section.");
            Require(!Visuals<GroupBox>(tabsPanel).Any(), "Tabs template must not wrap sections in GroupBoxes.");

            // Dense + Document build against the same real table.
            foreach (var templateName in new[] { FormLayoutTemplate.Dense, FormLayoutTemplate.Document })
            {
                var f2 = new FormDef { TableId = t.Id, Name = "x", LayoutTemplate = templateName, Sections = tabsForm.Sections };
                var p2 = new RecordFormPanel(session, t, null, f2, null, null, embedded: false, preview: true);
                Require(p2.EffectiveTemplate() == templateName, $"{templateName} template must be effective.");
            }

            // Finance: live summary strip totals the entered Money field (10.50 from defaults).
            var financeForm = new FormDef { TableId = t.Id, Name = "مالي", LayoutTemplate = FormLayoutTemplate.Finance, Sections = tabsForm.Sections };
            var financePanel = new RecordFormPanel(session, t, null, financeForm,
                new Dictionary<string, object?> { ["Price"] = 10.5m }, null, embedded: false, preview: true);
            var summary = Visuals<TextBlock>(financePanel).FirstOrDefault(x => AutomationProperties.GetName(x) == "finance-summary");
            Require(summary is not null && summary.Text.Contains("10.50"),
                $"Finance summary must total the Money default (got '{summary?.Text}').");
        }
        finally
        {
            SystemSessions.Release(session);
        }
    }
}
