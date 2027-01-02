using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Data;
using System.IO;
using System.Windows.Automation;
using System.Windows.Media;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Ui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Manager;

/// <summary>
/// «تخصيص المظهر والواجهة» — a native platform screen opened from the Settings screen (Manager → الإعدادات → المظهر).
/// It edits an <see cref="AppearancePrefs"/> draft (colour/type/spacing/motion/background tokens), previews it live
/// in the sample panel, applies it to the running UI through <see cref="ThemeService.ApplyAppearance"/>, and saves
/// it as data-only JSON under the platform root (never inside a system database). Built-in themes cannot be
/// deleted; user themes live in the Themes folder. All changes are local — no network, no accounts, no code execution.
/// </summary>
public sealed class AppearanceWindow : HhWindow
{
    private readonly string _root;
    private readonly ThemeService _themeService;
    private AppearancePrefs _saved;
    private AppearancePrefs _draft;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private DateTime _lastPush = DateTime.MinValue;
    private bool _refreshing;
    private bool _allowClose;
    private AppearanceMode? _previewOverride;

    private readonly ListBox _sections = new();
    private readonly ContentControl _host = new();
    private readonly ColumnDefinition _sidebarColumn = new() { Width = new GridLength(244) };
    private readonly ColumnDefinition _previewColumn = new() { Width = new GridLength(340) }; // live preview scales a 640x520 design box into this column (never clipped)
    private readonly Grid _previewGrid = new();
    private readonly ContentControl _previewHost = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 2, 8, 2) };
    private readonly TextBlock _contrastWarnings = new() { Margin = new Thickness(0, 6, 0, 0) };
    private double _previewZoom = 1;
    private readonly Dictionary<string, UIElement> _sectionCache = [];
    private readonly List<Action<AppearancePrefs>> _refreshers = [];
    private Button? _undoButton;
    private Button? _redoButton;
    private TextBlock? _dirtyCaption;
    private TextBlock? _modeCaption;
    private TextBox? _sectionSearch;
    private Button? _sidebarToggle;
    private TextBlock? _sidebarCaption;
    private Button? _previewShowButton;
    private TextBlock? _zoomValue;
    private string _baseTitle = "";
    // Phase 2: simple mode (presets + density/font/shadows) vs advanced sections
    private Border? _sidebarBorder;
    private UIElement? _advancedView;
    private UIElement? _simplePanel;
    private bool _simpleMode = true;
    private Button? _simpleModeBtn;
    private Button? _advancedModeBtn;
    private readonly List<(ThemePreset Preset, Border Card)> _presetCards = [];

    private sealed record SectionDef(string Id, string Icon, string Title, Func<UIElement> Build);

    // ------------------------------------------------------------------ construction

    public AppearanceWindow(string root)
        : base("تخصيص المظهر والواجهة — " + Brand.Name, 1340, 840)
    {
        _root = root;
        _themeService = AppHost.Services.GetRequiredService<ThemeService>();
        var issues = new List<string>();
        _saved = AppearanceStore.LoadOrDefault(root, issues);
        _draft = _saved.Clone();
        Ui.Muted(_status);
        _status.TextWrapping = TextWrapping.Wrap;
        _contrastWarnings.TextWrapping = TextWrapping.Wrap;
        _contrastWarnings.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Warning");
        AutomationProperties.SetName(_status, "حالة تخصيص المظهر");
        _baseTitle = Title;

        var root2 = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root2.Children.Add(header);
        var body = new Grid();
        body.ColumnDefinitions.Add(_sidebarColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(_previewColumn);
        _sidebarColumn.MinWidth = 0;
        var sidebarBorder = new Border { Child = BuildSidebar() };
        _sidebarBorder = sidebarBorder;
        sidebarBorder.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        sidebarBorder.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        sidebarBorder.BorderThickness = new Thickness(0, 0, 1, 0);
        Grid.SetColumn(sidebarBorder, 0);
        var center = new DockPanel();
        _status.Margin = new Thickness(0);
        var statusBar = new Border { Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(0, 1, 0, 0), Child = _status };
        statusBar.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        DockPanel.SetDock(statusBar, Dock.Bottom);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Content = _host;
        center.Children.Add(statusBar);
        center.Children.Add(scroll);
        Grid.SetColumn(center, 1);
        Grid.SetColumn(BuildPreviewColumn(), 2);
        body.Children.Add(sidebarBorder);
        body.Children.Add(center);
        body.Children.Add(_previewGrid);
        root2.Children.Add(body);
        Content = root2;

        foreach (var s in SectionDefs())
        {
            var iconCell = new TextBlock { Text = s.Icon, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var titleCell = new TextBlock { Text = s.Title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Grid();
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            cell.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(titleCell, 1);
            cell.Children.Add(iconCell);
            cell.Children.Add(titleCell);
            var item = new ListBoxItem
            {
                Content = cell,
                Tag = s,
                Padding = new Thickness(10, 7, 10, 7)
            };
            AutomationProperties.SetName(item, s.Title);
            _sections.Items.Add(item);
        }
        _sections.SelectedIndex = 0;
        MinWidth = 900; MinHeight = 560;
        RefreshAllControls();
        RefreshPreview();
        SetSimpleMode(true); // Phase 2: simple mode is the default landing
        Closing += OnClosing;
        PreviewKeyDown += OnWindowKeyDown;
    }

    private UIElement BuildHeader()
    {
        var title = Ui.Text("🎨 تخصيص المظهر والواجهة", 20, true);
        var modeCaption = Ui.Text("", 12, muted: true);
        _modeCaption = modeCaption;
        var dirtyCaption = Ui.Text("● توجد تغييرات غير محفوظة", 12, true);
        _dirtyCaption = dirtyCaption;
        dirtyCaption.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Warning");
        dirtyCaption.Visibility = Visibility.Collapsed;
        dirtyCaption.VerticalAlignment = VerticalAlignment.Center;
        dirtyCaption.Margin = new Thickness(12, 0, 0, 0);
        AutomationProperties.SetName(dirtyCaption, "حالة حفظ التخصيص");
        var headRow = new DockPanel { Margin = new Thickness(14, 10, 14, 2) };
        DockPanel.SetDock(dirtyCaption, Dock.Right);
        headRow.Children.Add(dirtyCaption);
        var titleStack = new StackPanel();
        titleStack.Children.Add(title);
        titleStack.Children.Add(modeCaption);
        headRow.Children.Add(titleStack);
        var desc = Ui.Text("غيّر ألوان المنصة وخطوطها وبطاقاتها وأزرارها وجداولها وتخطيطها — تُطبَّق التغييرات فورًا على جميع نوافذ المنصة وتُحفظ محليًا على جهازك دون اتصال بالإنترنت.", 13, muted: true);
        desc.Margin = new Thickness(14, 2, 14, 2);

        var bar = new WrapPanel { Margin = new Thickness(10, 2, 10, 10) };
        Button Add(string text, Action click, string? style = null, string? tip = null)
        {
            var b = Ui.Btn(text, click, style, tip);
            bar.Children.Add(b);
            return b;
        }
        static Border Sep()
        {
            var sep = new Border { Width = 1, Margin = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Stretch, SnapsToDevicePixels = true };
            sep.SetResourceReference(Border.BackgroundProperty, "Hh.Border");
            return sep;
        }
        // primary actions
        Add("💾 حفظ", Save, "Hh.PrimaryButton", "حفظ التخصيص الحالي بصورة دائمة على هذا الجهاز (Ctrl+S)");
        Add("▶ تطبيق", ApplyDraftOnly, null, "تطبيق التخصيص على واجهات المنصة الحالية دون حفظ");
        Add("👁 معاينة", () => { RefreshPreview(); SetStatus("حُدّثت المعاينة الحية بالخصائص الحالية."); }, null, "تحديث لوحة المعاينة");
        bar.Children.Add(Sep());
        // history
        _undoButton = Add("↶ تراجع", Undo, null, "التراجع عن آخر تعديل (Ctrl+Z)");
        _redoButton = Add("↷ إعادة", Redo, null, "إعادة التعديل الذي تم التراجع عنه (Ctrl+Y)");
        bar.Children.Add(Sep());
        // Overflow: secondary actions live under one "المزيد" menu so the toolbar never wraps chaotically.
        var moreItems = new List<(string Text, Action Click, string Tip)>();
        void More(string text, Action click, string tip) => moreItems.Add((text, click, tip));
        More("حفظ كسمة", SaveAsTheme, "حفظ التخصيص الحالي كسمة مخصصة مستقلة");
        More("تصدير", ExportCurrent, "تصدير إعدادات المظهر إلى ملف");
        More("استيراد", ImportIntoDraft, "استيراد إعدادات مظهر من ملف متوافق");
        More("استعادة الافتراضيات", ResetDraft, "إعادة التخصيص الحالي إلى قيم المنصة الأصلية (دون حفظ)");
        More("رجوع إلى الإعدادات", CancelAndClose, "العودة إلى شاشة الإعدادات");
        var moreMenu = new ContextMenu();
        foreach (var (text, click, tip) in moreItems)
        {
            var mi = new MenuItem { Header = text, ToolTip = tip };
            mi.Click += (_, _) => click();
            moreMenu.Items.Add(mi);
        }
        var moreBtn = new Button { Content = "المزيد ▾", ToolTip = "إجراءات إضافية" };
        moreBtn.Click += (_, _) => { moreMenu.PlacementTarget = moreBtn; moreMenu.Placement = PlacementMode.Bottom; moreMenu.IsOpen = true; };
        bar.Children.Add(moreBtn);
        Add("✖ إلغاء التغييرات", CancelAndClose, "Hud.Btn.Danger", "إلغاء التغييرات غير المحفوظة وإغلاق الشاشة");

        // Phase 2 segmented switch: وضع مبسط (default) | تخصيص متقدم
        _simpleModeBtn = Ui.Btn("وضع مبسط", () => SetSimpleMode(true), "Hud.Btn.Primary", "مظاهر جاهزة وكثافة وحجم خط — دون غوص في الأقسام");
        _advancedModeBtn = Ui.Btn("تخصيص متقدم", () => SetSimpleMode(false), "Hud.Btn.Secondary", "كل أقسام التخصيص التفصيلية (١٤ قسمًا)");
        var modeRow = Ui.Row(Ui.Text("وضع التخصيص:", 13, true), _simpleModeBtn, _advancedModeBtn);
        modeRow.Margin = new Thickness(14, 2, 14, 0);
        AutomationProperties.SetName(_simpleModeBtn, "وضع التخصيص المبسط");
        AutomationProperties.SetName(_advancedModeBtn, "وضع التخصيص المتقدم");

        var dock = new DockPanel();
        DockPanel.SetDock(headRow, Dock.Top);
        DockPanel.SetDock(desc, Dock.Top);
        DockPanel.SetDock(modeRow, Dock.Top);
        dock.Children.Add(headRow);
        dock.Children.Add(desc);
        dock.Children.Add(modeRow);
        dock.Children.Add(bar);
        var border = new Border { Child = dock };
        border.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        border.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        border.BorderThickness = new Thickness(0, 0, 0, 1);
        return border;
    }

    private UIElement BuildSidebar()
    {
        var dock = new DockPanel();
        var toggle = Ui.Btn("☰ إخفاء الأقسام", ToggleSidebar, null, "إخفاء قائمة أقسام التخصيص");
        _sidebarToggle = toggle;
        toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        toggle.Margin = new Thickness(8, 8, 8, 2);
        DockPanel.SetDock(toggle, Dock.Top);
        var search = new TextBox { Margin = new Thickness(8, 6, 8, 2) };
        _sectionSearch = search;
        Hint.SetText(search, "🔍 بحث في الأقسام…");
        AutomationProperties.SetName(search, "بحث في أقسام التخصيص");
        DockPanel.SetDock(search, Dock.Top);
        var caption = Ui.Text("أقسام التخصيص", 12, true, muted: true);
        _sidebarCaption = caption;
        caption.Margin = new Thickness(12, 6, 12, 2);
        DockPanel.SetDock(caption, Dock.Top);
        _sections.SelectionChanged += (_, _) =>
        {
            if (_sections.SelectedItem is not ListBoxItem { Tag: SectionDef sec }) return;
            if (sec.Id == "themes")
            {
                _sectionCache.Remove(sec.Id); // themes list is rebuilt every time (files may have changed)
            }
            if (!_sectionCache.TryGetValue(sec.Id, out var view))
            {
                try { view = sec.Build(); _sectionCache[sec.Id] = view; }
                catch (Exception ex)
                {
                    AppHost.Log("Appearance").LogError(ex, "تعذر بناء قسم تخصيص المظهر «{Section}»", sec.Title);
                    view = Ui.Text($"تعذر تحميل قسم «{sec.Title}»:\n{ex.Message}\nأعد فتح الشاشة للمحاولة مرة أخرى.", 13, wrap: true);
                    SetStatus($"تعذر تحميل قسم «{sec.Title}»: {ex.Message}");
                }
            }
            _advancedView = view;
            if (!_simpleMode) _host.Content = view;
            RefreshAllControls();
        };
        dock.Children.Add(toggle);
        dock.Children.Add(search);
        dock.Children.Add(caption);
        dock.Children.Add(_sections);
        search.TextChanged += (_, _) => FilterSections(search.Text);
        return dock;
    }

    private void FilterSections(string term)
    {
        var key = HudHud360.Core.Localization.CaptionSearch.Key(term);
        foreach (ListBoxItem item in _sections.Items)
            item.Visibility = item.Tag is SectionDef sec && HudHud360.Core.Localization.CaptionSearch.Matches(sec.Title, key)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement BuildPreviewColumn()
    {
        var showButton = Ui.Btn("👁", TogglePreview, null, "إظهار لوحة المعاينة الحية");
        _previewShowButton = showButton;
        showButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        showButton.Margin = new Thickness(4);
        showButton.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(showButton, "إظهار المعاينة الحية");
        _previewGrid.Children.Add(showButton);

        var caption = Ui.Text("المعاينة الحية", 14, true);
        caption.Margin = new Thickness(10, 10, 10, 0);
        var modes = Ui.Row(
            Ui.Btn("داكن", () => { _previewOverride = AppearanceMode.Dark; RefreshPreview(); }, null, "معاينة الوضع الداكن مؤقتًا دون تغيير إعداداتك"),
            Ui.Btn("فاتح", () => { _previewOverride = AppearanceMode.Light; RefreshPreview(); }, null, "معاينة الوضع الفاتح مؤقتًا دون تغيير إعداداتك"),
            Ui.Btn("وضعي الحالي", () => { _previewOverride = null; RefreshPreview(); }, null, "إلغاء المعاينة المؤقتة والعودة إلى خصائصك"));
        modes.Margin = new Thickness(10, 4, 10, 2);
        var zoomValue = Ui.Text("100%", 12, muted: true);
        _zoomValue = zoomValue;
        zoomValue.MinWidth = 44;
        var zoom = Ui.Row(Ui.Text("تكبير المعاينة:", 13, muted: true),
            new Slider { Minimum = 0.6, Maximum = 1.5, Value = 1, Width = 130, TickFrequency = 0.1, IsSnapToTickEnabled = true, ToolTip = "تكبير أو تصغير لوحة المعاينة" },
            zoomValue);
        if (zoom.Children[1] is Slider zoomSlider)
        {
            zoomSlider.ValueChanged += (_, _) =>
            {
                _previewZoom = zoomSlider.Value;
                if (_zoomValue is not null) _zoomValue.Text = $"{zoomSlider.Value * 100:0}%";
                RefreshPreview();
            };
        }
        zoom.Margin = new Thickness(10, 2, 10, 6);
        var hide = Ui.Btn("👁 إخفاء المعاينة", TogglePreview, null, "إخفاء لوحة المعاينة الحية");
        hide.HorizontalAlignment = HorizontalAlignment.Stretch;
        hide.Margin = new Thickness(10, 0, 10, 8);

        var dock = new DockPanel();
        DockPanel.SetDock(caption, Dock.Top);
        DockPanel.SetDock(modes, Dock.Top);
        DockPanel.SetDock(zoom, Dock.Top);
        DockPanel.SetDock(hide, Dock.Bottom);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(Control.BackgroundProperty, "Hh.Bg");
        scroll.Content = _previewHost;
        dock.Children.Add(caption);
        dock.Children.Add(modes);
        dock.Children.Add(zoom);
        dock.Children.Add(hide);
        dock.Children.Add(scroll);
        var border = new Border { Child = dock };
        border.SetResourceReference(Border.BackgroundProperty, "Hh.Surface");
        border.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        border.BorderThickness = new Thickness(1, 0, 0, 0);
        _previewGrid.Children.Add(border);
        _previewGrid.Tag = border;
        return _previewGrid;
    }

    // ------------------------------------------------------------------ simple mode (Phase 2)

    private void SetSimpleMode(bool simple)
    {
        _simpleMode = simple;
        if (_sidebarBorder is not null) _sidebarBorder.Visibility = simple ? Visibility.Collapsed : Visibility.Visible;
        _sidebarColumn.Width = simple ? GridLength.Auto : new GridLength(244); // collapsed sidebar sizes to zero
        if (simple) _host.Content = _simplePanel ??= BuildSimplePanel();
        else if (_advancedView is not null) _host.Content = _advancedView;
        UpdateModeSwitch();
        RefreshAllControls();
    }

    private void UpdateModeSwitch()
    {
        void Style(Button? b, bool active)
        {
            if (b is null) return;
            var key = active ? "Hud.Btn.Primary" : "Hud.Btn.Secondary";
            if (Application.Current?.TryFindResource(key) is Style st) b.Style = st;
        }
        Style(_simpleModeBtn, _simpleMode);
        Style(_advancedModeBtn, !_simpleMode);
    }

    private void ApplyPreset(ThemePreset preset)
    {
        Changed(() =>
        {
            var density = _draft.Density; var scale = _draft.TextScale; var shadows = _draft.Shadows;
            var fresh = AppearancePrefs.ForMode(preset.Mode);
            fresh.Primary = preset.Def.Primary; fresh.Accent = preset.Def.Accent;
            fresh.Background = preset.Def.Background; fresh.Surface = preset.Def.Surface;
            fresh.Text = preset.Def.Text; fresh.MutedText = preset.Def.MutedText; fresh.Border = preset.Def.Border;
            fresh.Name = preset.Name;
            fresh.Density = density; fresh.TextScale = scale; fresh.Shadows = shadows;
            _draft = fresh;
        });
        RefreshAllControls();
        SetStatus($"طُبّق مظهر «{preset.Name}» على المعاينة. احفظ لاعتماده بعد إعادة التشغيل.");
    }

    private static bool ColEq(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool MatchesPreset(AppearancePrefs d, ThemePreset p) =>
        ColEq(d.Primary, p.Def.Primary) && ColEq(d.Background, p.Def.Background) && ColEq(d.Surface, p.Def.Surface)
        && ColEq(d.Text, p.Def.Text) && ColEq(d.MutedText, p.Def.MutedText);

    private void UpdatePresetCards()
    {
        foreach (var (preset, card) in _presetCards)
        {
            var active = MatchesPreset(_draft, preset);
            card.BorderThickness = new Thickness(active ? 2.5 : 1);
            card.SetResourceReference(Border.BorderBrushProperty, active ? "Hh.Primary" : "Hh.Border");
            card.Tag = active ? "active" : null;
            AutomationProperties.SetName(card, preset.Name + (active ? " (مُطبَّق حاليًا)" : ""));
        }
    }

    private static Brush HexBrush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch (Exception) { return Brushes.Gray; }
    }

    private UIElement BuildSimplePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        panel.Children.Add(Ui.Text("اختر مظهرًا جاهزًا", 17, true));
        var sub = Ui.Text("خمسة مظاهر مصنعية مضبوطة التباين — يصلح كل منها للنص الأساسي والثانوي في كل الخلفيات. انقر أي بطاقة لتطبيقها فورًا على المعاينة.", 13, muted: true);
        sub.Margin = new Thickness(0, 2, 0, 10);
        panel.Children.Add(sub);

        var cards = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
        foreach (var preset in ThemePresets.All)
        {
            var sample = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
            sample.Background = HexBrush(preset.Def.Surface);
            sample.BorderBrush = HexBrush(preset.Def.Border);
            sample.BorderThickness = new Thickness(1);
            var sampleText = new TextBlock { TextWrapping = TextWrapping.Wrap };
            sampleText.Foreground = HexBrush(preset.Def.Text);
            sampleText.Inlines.Add(new System.Windows.Documents.Run("معاينة نصية ١٢٣ ") { FontWeight = FontWeights.SemiBold });
            var mutedRun = new System.Windows.Documents.Run("نص ثانوي هادئ");
            mutedRun.Foreground = HexBrush(preset.Def.MutedText);
            sampleText.Inlines.Add(mutedRun);
            sample.Child = sampleText;

            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var hex in new[] { preset.Def.Background, preset.Def.Surface, preset.Def.Primary })
            {
                var sw = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), Background = HexBrush(hex) };
                sw.BorderBrush = HexBrush(preset.Def.Border);
                sw.BorderThickness = new Thickness(1);
                swatches.Children.Add(sw);
            }

            var body = new StackPanel();
            body.Children.Add(Ui.Text(preset.Name, 15, true));
            var d = Ui.Text(preset.Description, 12, muted: true);
            d.Margin = new Thickness(0, 2, 0, 0);
            body.Children.Add(d);
            body.Children.Add(swatches);
            body.Children.Add(sample);

            var card = new Border { Child = body, Width = 248, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(12) };
            card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.Card");
            card.Cursor = System.Windows.Input.Cursors.Hand;
            var captured = preset;
            card.MouseLeftButtonDown += (_, _) => ApplyPreset(captured);
            AutomationProperties.SetName(card, "مظهر " + preset.Name);
            _presetCards.Add((preset, card));
            cards.Children.Add(card);
        }
        panel.Children.Add(cards);
        _refreshers.Add(_ => UpdatePresetCards());

        panel.Children.Add(Ui.Text("كثافة الواجهة", 15, true));
        var densityRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 12) };
        var densityButtons = new Dictionary<UiDensity, RadioButton>();
        foreach (var (value, label) in new[] { (UiDensity.Comfortable, "مريح"), (UiDensity.Standard, "قياسي"), (UiDensity.Compact, "مضغوط") })
        {
            var rb = new RadioButton { Content = label, GroupName = "simple-density", Margin = new Thickness(0, 0, 18, 0), Padding = new Thickness(4, 2, 4, 2) };
            var capturedValue = value;
            rb.Checked += (_, _) => { if (!_refreshing) Changed(() => _draft.Density = capturedValue); };
            densityButtons[capturedValue] = rb;
            densityRow.Children.Add(rb);
        }
        _refreshers.Add(draft => { if (densityButtons.TryGetValue(draft.Density, out var rb)) rb.IsChecked = true; });
        panel.Children.Add(densityRow);

        panel.Children.Add(Ui.Text("حجم خط الواجهة", 15, true));
        var scaleBox = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 6, 0, 12), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "مقياس خط الواجهة بالنسبة للحجم الافتراضي" };
        var scales = new[] { (0.9, "90%"), (1.0, "100%"), (1.1, "110%"), (1.25, "125%") };
        foreach (var (v, label) in scales) scaleBox.Items.Add(new ComboBoxItem { Content = label, Tag = v });
        scaleBox.SelectionChanged += (_, _) =>
        {
            if (_refreshing || scaleBox.SelectedItem is not ComboBoxItem { Tag: double v }) return;
            Changed(() => _draft.TextScale = v);
        };
        _refreshers.Add(draft =>
        {
            foreach (ComboBoxItem item in scaleBox.Items)
                if (item.Tag is double v && Math.Abs(v - draft.TextScale) < 0.01) { scaleBox.SelectedItem = item; return; }
        });
        AutomationProperties.SetName(scaleBox, "حجم خط الواجهة");
        panel.Children.Add(scaleBox);

        var shadowsBox = new CheckBox { Content = "إظهار ظلال البطاقات والنوافذ", Margin = new Thickness(0, 0, 0, 12) };
        shadowsBox.Checked += (_, _) => { if (!_refreshing) Changed(() => _draft.Shadows = true); };
        shadowsBox.Unchecked += (_, _) => { if (!_refreshing) Changed(() => _draft.Shadows = false); };
        _refreshers.Add(draft => shadowsBox.IsChecked = draft.Shadows);
        panel.Children.Add(shadowsBox);

        var reset = Ui.Btn("استعادة الافتراضي", () => { ResetDraft(); RefreshAllControls(); }, "Hud.Btn.Secondary", "العودة إلى هوية المنصة الافتراضية (فحمي ذهبي) دون حفظ");
        panel.Children.Add(reset);
        var hint = Ui.Text("للتعديلات الدقيقة (ألوان كل عنصر، الخطوط، الجداول، الخلفيات...) استخدم «تخصيص متقدم» من الأعلى.", 12, muted: true);
        hint.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(hint);
        return panel;
    }

    // ------------------------------------------------------------------ state helpers

    /// <summary>Ctrl+S saves; Ctrl+Z/Ctrl+Y undo/redo (left to text boxes while typing in them).</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.S) { Save(); e.Handled = true; }
        else if (e.OriginalSource is not TextBox)
        {
            if (e.Key == Key.Z) { Undo(); e.Handled = true; }
            else if (e.Key == Key.Y) { Redo(); e.Handled = true; }
        }
    }

    /// <summary>Keeps the header honest: undo/redo availability, the unsaved-changes marker,
    /// the current-mode caption and the window-title dot.</summary>
    private void RefreshHeaderState()
    {
        if (_undoButton is not null) _undoButton.IsEnabled = _undo.Count > 0;
        if (_redoButton is not null) _redoButton.IsEnabled = _redo.Count > 0;
        var dirty = IsDirty();
        if (_dirtyCaption is not null) _dirtyCaption.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        if (_modeCaption is not null) _modeCaption.Text = "الوضع الحالي: " + ModeName(_draft.Mode);
        if (_baseTitle.Length > 0) Title = _baseTitle + (dirty ? " •" : "");
    }

    private void SetStatus(string text) => _status.Text = text;

    private bool IsDirty() => _draft.ToJson() != _saved.ToJson();

    private void PushHistory()
    {
        // coalesce rapid slider drags into one undo step
        if (DateTime.UtcNow - _lastPush < TimeSpan.FromMilliseconds(700) && _undo.Count > 0) return;
        _undo.Push(_draft.ToJson());
        _redo.Clear();
        _lastPush = DateTime.UtcNow;
    }

    /// <summary>Colour-token edits also switch the draft to Custom mode so the edited shades stay authoritative
    /// (ManagerViewModel toggles / SwitchMode additionally remember polarity per mode, so either way a toggle
    /// can never discard them).</summary>
    private void ChangedColor(Action mutate) => Changed(() => { mutate(); _draft.Mode = AppearanceMode.Custom; });

    /// <summary>Every edit flows through here: snapshot for undo, mutate, then live-refresh controls + preview.</summary>
    private void Changed(Action mutate)
    {
        if (_refreshing) return;
        PushHistory();
        mutate();
        RefreshPreview();
        RefreshHeaderState();
    }

    private void RefreshAllControls()
    {
        _refreshing = true;
        try { foreach (var refresh in _refreshers) refresh(_draft); }
        finally { _refreshing = false; }
        RefreshHeaderState();
    }

    private void ApplyDraftOnly()
    {
        try
        {
            _themeService.ApplyAppearance(_draft);
            SetStatus("طُبّق التخصيص الحالي على واجهات المنصة المفتوحة (لم يُحفظ بعد — استخدم «حفظ» للاحتفاظ به بعد إعادة التشغيل).");
        }
        catch (Exception ex)
        {
            AppHost.Log("Appearance").LogWarning(ex, "تعذر تطبيق تخصيص المظهر");
            Ui.Error("تعذر تطبيق التخصيص على الواجهة الحالية:\n" + ex.Message, "تخصيص المظهر");
        }
    }

    private void Save()
    {
        _draft.AddHistory("حفظ تخصيص المظهر");
        AppearanceStore.Save(_root, _draft);
        _saved = _draft.Clone();
        ApplyDraftOnly();
        SyncLegacySettings();
        RefreshHeaderState();
        SetStatus("تم حفظ تخصيص المظهر على هذا الجهاز. سيُستعاد تلقائيًا عند تشغيل " + Brand.Name + ".");
        Ui.Info("تم حفظ تخصيص المظهر بنجاح. سيُستعاد تلقائيًا عند كل تشغيل للمنصة.", "تخصيص المظهر");
    }

    private void SyncLegacySettings()
    {
        try
        {
            AppHost.Platform.SetSetting(AppHost.S, "theme", _draft.IsDarkEffective ? "dark" : "light");
            AppHost.Platform.SetSetting(AppHost.S, "highContrast", _draft.Mode == AppearanceMode.HighContrast ? "1" : "0");
        }
        catch (Exception ex) { AppHost.Log("Appearance").LogWarning(ex, "تعذرت مزامنة إعداد الوضع الداكن/الفاتح"); }
    }

    private void Undo()
    {
        if (_undo.Count == 0) { SetStatus("لا يوجد تعديل للتراجع عنه."); return; }
        _redo.Push(_draft.ToJson());
        _draft = AppearanceJson.Deserialize(_undo.Pop());
        RefreshAllControls();
        RefreshPreview();
        SetStatus("تم التراجع عن آخر تعديل.");
    }

    private void Redo()
    {
        if (_redo.Count == 0) { SetStatus("لا يوجد تعديل لإعادته."); return; }
        _undo.Push(_draft.ToJson());
        _draft = AppearanceJson.Deserialize(_redo.Pop());
        RefreshAllControls();
        RefreshPreview();
        SetStatus("أُعيد التعديل الذي تم التراجع عنه.");
    }

    private void ResetDraft()
    {
        PushHistory();
        _draft = AppearancePrefs.ForMode(AppearanceMode.Dark);
        if (_draft.Name is not "مظهر مخصص") _draft.Name = "مظهر مخصص";
        RefreshAllControls();
        RefreshPreview();
        SetStatus("أُعيد التخصيص الحالي إلى افتراضيات المنصة (هوية فحمي/ذهبي). احفظ إن أردت اعتماده.");
    }

    private void CancelAndClose()
    {
        if (IsDirty()
            && !Ui.Confirm("توجد تغييرات غير محفوظة في تخصيص المظهر. إلغاؤها سيعيد المظهر المحفوظ الحالي إلى الواجهات الحالية. هل تريد إغلاق الشاشة وإلغاء التغييرات؟", "تخصيص المظهر", yes: "إلغاء التغييرات وإغلاق", no: "البقاء في الشاشة"))
            return;
        _allowClose = true;
        try { _themeService.ApplyAppearance(_saved); } catch (Exception ex) { AppHost.Log("Appearance").LogWarning(ex, "تعذرت استعادة المظهر المحفوظ عند الإلغاء"); }
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose || !IsDirty()) return;
        var answer = MessageBox.Show(this, "توجد تغييرات غير محفوظة في تخصيص المظهر.\n\nنعم = حفظ التغييرات ثم الإغلاق\nلا = إغلاق دون حفظ (تتم استعادة المظهر المحفوظ)\nإلغاء = البقاء في الشاشة", "تخصيص المظهر", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
        if (answer == MessageBoxResult.Yes)
        {
            _draft.AddHistory("حفظ تخصيص المظهر");
            AppearanceStore.Save(_root, _draft);
            _saved = _draft.Clone();
            SyncLegacySettings();
        }
        else
        {
            try { _themeService.ApplyAppearance(_saved); } catch (Exception ex) { AppHost.Log("Appearance").LogWarning(ex, "تعذرت استعادة المظهر المحفوظ عند الإغلاق"); }
        }
        _allowClose = true;
    }

    private void ToggleSidebar()
    {
        var collapse = _sidebarColumn.Width.Value >= 200;
        _sidebarColumn.Width = new GridLength(collapse ? 44 : 244);
        _sections.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        if (_sectionSearch is not null) _sectionSearch.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        if (_sidebarCaption is not null) _sidebarCaption.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        if (_sidebarToggle is not null)
        {
            _sidebarToggle.Content = collapse ? "☰" : "☰ إخفاء الأقسام";
            _sidebarToggle.ToolTip = collapse ? "إظهار أقسام التخصيص" : "إخفاء قائمة أقسام التخصيص";
        }
    }

    private void TogglePreview()
    {
        var collapse = _previewColumn.Width.Value >= 200;
        _previewColumn.Width = new GridLength(collapse ? 44 : 340);
        if (_previewGrid.Tag is UIElement border) border.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        if (_previewShowButton is not null) _previewShowButton.Visibility = collapse ? Visibility.Visible : Visibility.Collapsed;
        if (!collapse) RefreshPreview();
    }

    private void SetMode(AppearanceMode mode)
    {
        Changed(() =>
        {
            // Same rule as the platform toggles: switching mode remembers this mode's polarity tokens and
            // restores the target mode's (factory polarity only on first visit); identity customizations
            // (brand/status colours, fonts, sizes…) always carry over.
            _draft.SwitchMode(mode);
            if (_draft.BackgroundKind == AppearanceBackgroundKind.Image) _draft.BackgroundKind = AppearanceBackgroundKind.Color;
        });
        RefreshAllControls();
        SetStatus($"الوضع الحالي: {ModeName(mode)}.");
    }

    private static string ModeName(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Dark => "الداكن",
        AppearanceMode.Light => "الفاتح",
        AppearanceMode.HighContrast => "عالي التباين",
        AppearanceMode.Calm => "المريح للعين",
        _ => "المخصص"
    };

    // ------------------------------------------------------------------ sections

    private List<SectionDef> SectionDefs() =>
    [
        new("general", "🌐", "المظهر العام", BuildGeneral),
        new("colors", "🎨", "السمات والألوان", BuildColors),
        new("backgrounds", "🖼", "الخلفيات", BuildBackgrounds),
        new("fonts", "🔤", "الخطوط والنصوص", BuildFonts),
        new("cards", "🪪", "البطاقات", BuildCards),
        new("buttons", "🔘", "الأزرار", BuildButtons),
        new("fields", "⌨", "حقول البيانات", BuildFields),
        new("tables", "▦", "الجداول", BuildTables),
        new("icons", "✨", "الأيقونات", BuildIcons),
        new("navigation", "🧭", "القوائم والتنقل", BuildNavigation),
        new("windows", "🪟", "النوافذ", BuildWindows),
        new("layout", "📐", "التخطيط والمسافات", BuildLayout),
        new("motion", "🎞", "الحركة والانتقالات", BuildMotion),
        new("accessibility", "♿", "إمكانية القراءة والوصول", BuildAccessibility),
        new("themes", "🎭", "إدارة السمات المحفوظة", BuildThemes),
        new("restore", "⟲", "استعادة الإعدادات", BuildRestore),
    ];

    private ScrollViewer SectionScroll(StackPanel content)
    {
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Content = content;
        return scroll;
    }

    /// <summary>Fixed-width row label so controls start in one aligned column across every row type.</summary>
    private static TextBlock RowLabel(string label)
    {
        var t = Ui.Text(label + ":", 13, true);
        // Shared column for every colour row (spec: all colour-row labels share one size, MinWidth 230).
        Grid.SetColumn(t, 0);
        t.Width = 230;
        t.MinWidth = 230;
        return t;
    }

    private static StackPanel Section(string title, string description, params UIElement[] children)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 10, 16, 16) };
        panel.Children.Add(Ui.Text(title, 19, true));
        var desc = Ui.Text(description, 13, muted: true);
        desc.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(desc);
        var divider = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 4), SnapsToDevicePixels = true };
        divider.SetResourceReference(Border.BackgroundProperty, "Hh.Border");
        panel.Children.Add(divider);
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static Border Group(string title, params UIElement[] children)
    {
        var inner = new StackPanel { Margin = new Thickness(10, 6, 10, 10) };
        inner.Children.Add(Ui.Text(title, 15, true));
        foreach (var child in children) inner.Children.Add(child);
        var border = Ui.Card(inner);
        border.Margin = new Thickness(0, 8, 0, 0);
        return border;
    }

    private UIElement BuildGeneral() => SectionScroll(Section("المظهر العام",
        "اختر وضع المنصة ولونها الرئيسي. ينطبق الوضع على جميع الواجهات: النوافذ الرئيسية والحوارات والقوائم المنسدلة والحقول والجداول والاستوديوهات.",
        Group("الوضع الأساسي",
            WrapRadios(
                ("dark", "🌙 الوضع الداكن (فحمي/ذهبي)", AppearanceMode.Dark),
                ("light", "☀ الوضع الفاتح", AppearanceMode.Light),
                ("custom", "🎛 الوضع المخصص", AppearanceMode.Custom),
                ("hc", "◐ عالي التباين", AppearanceMode.HighContrast),
                ("calm", "🍃 المريح للعين", AppearanceMode.Calm)),
            Ui.Row(Ui.Btn("⇄ تبديل فوري داكن/فاتح", ToggleDarkLight, null, "التبديل الفوري بين الوضع الداكن والفاتح (يُحفظ بالضغط على حفظ)"))),
        Group("الألوان الرئيسية",
            TokenRow("اللون الرئيسي للمنصة", p => p.Primary, (p, v) => p.Primary = v, () => AppearancePrefs.ForMode(_draft.Mode).Primary),
            TokenRow("لون التمييز", p => p.Accent, (p, v) => p.Accent = v, () => AppearancePrefs.ForMode(_draft.Mode).Accent),
            TokenRow("لون الخلفية العامة", p => p.Background, (p, v) => p.Background = v, () => AppearancePrefs.ForMode(_draft.Mode).Background),
            TokenRow("لون خلفية مناطق العمل (الأسطح والبطاقات)", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface)),
        Group("الوضع الافتراضي عند التشغيل",
            Ui.Text("يُحفظ الوضع المختار هنا (زر «حفظ» في الأعلى) وسيُستعاد تلقائيًا عند كل تشغيل. مفاتيح «الوضع الداكن/تباين عالٍ» في شاشة الإعدادات تزامن هذا الوضع نفسه.", 13, muted: true),
            ComboRow("كثافة الواجهة الافتراضية",
                ["مريحة", "قياسية", "مضغوطة"],
                p => p.Density switch { UiDensity.Comfortable => "مريحة", UiDensity.Compact => "مضغوطة", _ => "قياسية" },
                (p, v) => p.Density = v switch { "مريحة" => UiDensity.Comfortable, "مضغوطة" => UiDensity.Compact, _ => UiDensity.Standard }),
            CheckRow("الظلال", "إظهار ظلال البطاقات والأزرار والنوافذ الأمامية", p => p.Shadows, (p, v) => p.Shadows = v))));

    private void ToggleDarkLight()
    {
        var target = _draft.IsDarkEffective ? AppearanceMode.Light : AppearanceMode.Dark;
        SetMode(target);
    }

    private WrapPanel WrapRadios(params (string Id, string Label, AppearanceMode Mode)[] modes)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (id, label, mode) in modes)
        {
            var radio = new RadioButton
            {
                Content = label,
                GroupName = "AppearanceMode",
                Margin = new Thickness(0, 2, 14, 2),
                Tag = mode,
                ToolTip = $"تفعيل «{label}» — يُحفظ بالضغط على حفظ"
            };
            radio.Checked += (_, _) => { if (!_refreshing && radio.IsChecked == true) SetMode(mode); };
            wrap.Children.Add(radio);
            _refreshers.Add(p => radio.IsChecked = p.Mode == mode);
        }
        return wrap;
    }

    private UIElement BuildColors() => SectionScroll(Section("السمات والألوان",
        "تحكّم كامل في ألوان الواجهة. كل لون: انقر المربع لفتح منتقي الألوان، أو اكتب HEX أو RGBs — تُتحقق القيم قبل تطبيقها، ولا يمكن لأي لون أن يجعل النص غير مقروء (تُصحّح الألوان تلقائيًا لمعيار WCAG 2.2 عند التطبيق).",
        Group("ألوان الواجهة الرئيسية",
            TokenRow("اللون الرئيسي (Primary)", p => p.Primary, (p, v) => p.Primary = v, () => AppearancePrefs.ForMode(_draft.Mode).Primary),
            TokenRow("اللون الثانوي وتمييز التركيز (Accent)", p => p.Accent, (p, v) => p.Accent = v, () => AppearancePrefs.ForMode(_draft.Mode).Accent),
            TokenRow("الخلفية العامة", p => p.Background, (p, v) => p.Background = v, () => AppearancePrefs.ForMode(_draft.Mode).Background),
            TokenRow("خلفية مناطق العمل والنوافذ (الأسطح)", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface),
            TokenRow("خلفية الشريط الجانبي والقوائم", p => p.FocusBackground ?? p.Surface, (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) || string.Equals(v, AppearancePrefs.ForMode(_draft.Mode).Surface, StringComparison.OrdinalIgnoreCase) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground),
            TokenRow("الحدود العامة", p => p.Border, (p, v) => p.Border = v, () => AppearancePrefs.ForMode(_draft.Mode).Border)),
        Group("ألوان النصوص",
            TokenRow("النص الأساسي", p => p.Text, (p, v) => p.Text = v, () => AppearancePrefs.ForMode(_draft.Mode).Text),
            TokenRow("النص الثانوي/التوضيحي", p => p.MutedText, (p, v) => p.MutedText = v, () => AppearancePrefs.ForMode(_draft.Mode).MutedText),
            TokenRow("نص العنصر المحدد", p => p.SelectionText ?? "", (p, v) => p.SelectionText = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).SelectionText),
            TokenRow("النص المعطّل", p => p.DisabledText ?? "", (p, v) => p.DisabledText = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).DisabledText)),
        Group("ألوان الحقول",
            TokenRow("خلفية الحقل", p => p.InputBackground ?? "", (p, v) => p.InputBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).InputBackground),
            TokenRow("حدود الحقل", p => p.InputBorder ?? "", (p, v) => p.InputBorder = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).InputBorder),
            TokenRow("لون التركيز (عند التمرير/التركيز)", p => p.FocusBackground ?? "", (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground)),
        Group("ألوان الجداول والتحديد",
            TokenRow("خلفية الصف المحدد", p => p.SelectionBackground ?? "", (p, v) => p.SelectionBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).SelectionBackground),
            TokenRow("خلفية العناصر المعطّلة", p => p.DisabledBackground ?? "", (p, v) => p.DisabledBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).DisabledBackground)),
        Group("ألوان الحالات (تُستخدم في المعاينة وتُشتق في الواجهات بتصحيح تباين آلي)",
            TokenRow("النجاح", p => p.Success, (p, v) => p.Success = v, () => "#4CC38A"),
            TokenRow("التحذير", p => p.Warning, (p, v) => p.Warning = v, () => "#FFC14D"),
            TokenRow("الخطأ/الخطر", p => p.Danger, (p, v) => p.Danger = v, () => "#FF6B6B"),
            TokenRow("المعلومات", p => p.Info, (p, v) => p.Info = v, () => "#6CB4FF"))));

    private UIElement BuildBackgrounds() => SectionScroll(Section("الخلفيات",
        "اختر خلفية المنصة: لون موحّد، أو تدرج بلونين واتجاه، أو صورة محلية من جهازك. تُتحقق الصور (النوع والحجم حتى 10MB) وتُعامل الملفات المفقودة بأمان — تعود الخلفية تلقائيًا إلى اللون الموحّد دون تعطيل الواجهة.",
        Group("نوع الخلفية",
            WrapRadiosBg(),
            TokenRow("لون بداية التدرج", p => p.BgStart, (p, v) => p.BgStart = v, () => AppearancePrefs.ForMode(_draft.Mode).BgStart),
            TokenRow("لون نهاية التدرج", p => p.BgEnd, (p, v) => p.BgEnd = v, () => AppearancePrefs.ForMode(_draft.Mode).BgEnd),
            ComboRow("اتجاه التدرج", ["قطري", "أفقي", "عمودي"],
                p => p.BgDirection switch { AppearanceGradientDirection.LeftToRight => "أفقي", AppearanceGradientDirection.TopToBottom => "عمودي", _ => "قطري" },
                (p, v) => p.BgDirection = v switch { "أفقي" => AppearanceGradientDirection.LeftToRight, "عمودي" => AppearanceGradientDirection.TopToBottom, _ => AppearanceGradientDirection.Diagonal })),
        Group("صورة خلفية محلية",
            Ui.Text("اختر صورة (PNG أو JPG أو BMP، حتى 10MB). تُحفظ مسارات الصورة محليًا فقط وتُستخدم كخلفية للنوافذ خلف الأسطح — لا تعيق التفاعل أبدًا.", 13, muted: true),
            ImagePickerRow(),
            ComboRow("ملاءمة الصورة", ["ملء الأبعاد", "احتواء كامل", "تكرار الحجم الأصلي", "بدون تمديد"],
                p => p.BgStretch switch { "Fill" => "ملء الأبعاد", "Uniform" => "احتواء كامل", "None" => "بدون تمديد", _ => "ملء الأبعاد" },
                (p, v) => p.BgStretch = v switch { "احتواء كامل" => "Uniform", "بدون تمديد" => "None", _ => "UniformToFill" }),
            SliderRow("عتامة الخلفية (وضوح النصوص محفوظ دائمًا لأن الأسطح فوقها معتمة)", 0.15, 1, 0.05, p => p.BgOpacity, (p, v) => p.BgOpacity = v, v => $"{v:0%}"),
            Ui.Row(
                Ui.Btn("🗑 إزالة الخلفية", () => Changed(() => { _draft.BackgroundKind = AppearanceBackgroundKind.Color; _draft.BgImagePath = null; }), null, "إزالة صورة/تدرج الخلفية والعودة إلى اللون الموحّد"),
                Ui.Btn("⟲ استعادة الخلفية الافتراضية", () => Changed(() => { var b = AppearancePrefs.ForMode(_draft.Mode); _draft.BackgroundKind = b.BackgroundKind; _draft.BgStart = b.BgStart; _draft.BgEnd = b.BgEnd; _draft.BgImagePath = null; _draft.BgOpacity = 1; }), null, "إعادة خلفية الوضع الحالي إلى قيمها الأصلية")))));

    private WrapPanel WrapRadiosBg()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        foreach (var (label, kind) in new[] { ("لون موحّد", AppearanceBackgroundKind.Color), ("تدرج لوني", AppearanceBackgroundKind.Gradient), ("صورة محلية", AppearanceBackgroundKind.Image) })
        {
            var k = kind;
            var radio = new RadioButton { Content = label, GroupName = "AppearanceBg", Margin = new Thickness(0, 2, 14, 2) };
            radio.Checked += (_, _) => { if (!_refreshing && radio.IsChecked == true) Changed(() => _draft.BackgroundKind = k); };
            wrap.Children.Add(radio);
            _refreshers.Add(p => radio.IsChecked = p.BackgroundKind == k);
        }
        return wrap;
    }

    private UIElement ImagePickerRow()
    {
        var path = new TextBox { IsReadOnly = true, MinWidth = 320, ToolTip = "مسار صورة الخلفية المحفوظ على هذا الجهاز" };
        AutomationProperties.SetName(path, "مسار صورة الخلفية");
        _refreshers.Add(p => path.Text = p.BgImagePath ?? "(لا توجد صورة مختارة)");
        var pick = Ui.Btn("اختر صورة…", () =>
        {
            var file = Ui.OpenFile("صور|*.png;*.jpg;*.jpeg;*.bmp|كل الملفات|*.*", "اختيار صورة الخلفية");
            if (file is null) return;
            var problem = AppearanceValidator.ImageProblem(file);
            if (problem is not null) { Ui.Error($"لا يمكن استخدام هذه الصورة: {problem}", "الخلفيات"); return; }
            Changed(() => { _draft.BgImagePath = file; _draft.BackgroundKind = AppearanceBackgroundKind.Image; });
            SetStatus("اختيرت صورة الخلفية: " + file);
        }, null, "اختيار صورة خلفية من ملفات الجهاز");
        var clear = Ui.Btn("مسح", () => Changed(() => _draft.BgImagePath = null), null, "إزالة صورة الخلفية");
        return Ui.Row(pick, path, clear);
    }

    private UIElement BuildFonts()
    {
        var fonts = new List<string> { "Segoe UI" };
        try
        {
            fonts.AddRange(Fonts.SystemFontFamilies.Select(f => f.Source).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase));
        }
        catch (Exception ex) { AppHost.Log("Appearance").LogWarning(ex, "تعذر تعداد خطوط النظام"); }
        var fontCombo = new ComboBox { MinWidth = 260, ToolTip = "خط واجهة المنصة (الخطوط غير المتوفرة تُستبدل تلقائيًا)" };
        foreach (var f in fonts) fontCombo.Items.Add(f);
        AutomationProperties.SetName(fontCombo, "نوع الخط");
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (_refreshing || fontCombo.SelectedItem is not string face) return;
            Changed(() => _draft.FontFamily = face);
        };
        _refreshers.Add(p =>
        {
            if (!fonts.Contains(p.FontFamily, StringComparer.OrdinalIgnoreCase)) fontCombo.Items.Add(p.FontFamily);
            fontCombo.SelectedItem = fonts.Contains(p.FontFamily, StringComparer.OrdinalIgnoreCase)
                ? fonts.First(f => string.Equals(f, p.FontFamily, StringComparison.OrdinalIgnoreCase)) : p.FontFamily;
        });
        return SectionScroll(Section("الخطوط والنصوص",
            "تحكّم في خط المنصة وحجمه. تُدعم الخطوط العربية المتوفرة على جهازك مع RTL كامل ومنع قصّ النصوص العربية، وتُستبدل الخطوط غير المتوفرة بخط بديل من ويندوز دون تعطيل المنصة.",
            Group("الخط وحجمه",
                Ui.Row(Ui.Text("نوع الخط:", 14, true), fontCombo),
                SliderRow("حجم خط الواجهة الأساسي", 10, 24, 0.5, p => p.FontSize, (p, v) => p.FontSize = v, v => $"{v:0.#}"),
                SliderRow("مقياس النصوص (إمكانية قراءة)", 0.85, 1.6, 0.05, p => p.TextScale, (p, v) => p.TextScale = v, v => $"{v:0%}"),
                ComboRow("وزن الخط (يظهر في المعاينة الحية)", ["عادي", "شبه عريض", "عريض"],
                    p => p.FontWeight switch { "SemiBold" => "شبه عريض", "Bold" => "عريض", _ => "عادي" },
                    (p, v) => p.FontWeight = v switch { "شبه عريض" => "SemiBold", "عريض" => "Bold", _ => "Normal" })),
            Group("نصوص المعاينة",
                Ui.Text("تُعاين العناوين والنصوص والأزرار والجداول والبطاقات والتنبيهات بالخط والحجم المختارين في لوحة المعاينة الحية على اليسار. اتجاه النص عربي RTL افتراضيًا مع محاذاة صحيحة للنصوص المختلطة.", 13, muted: true))));
    }

    private UIElement BuildCards() => SectionScroll(Section("البطاقات",
        "مظهر بطاقات المنصة كلها: بطاقات الإعدادات والإحصائيات والقوائم والاستوديوهات والتنقل والمعلومات والاختصارات. اللون والزوايا والمسافات والظلال هنا تنطبق على جميع البطاقات مباشرة.",
        Group("ألوان البطاقة وحدودها",
            TokenRow("خلفية البطاقة", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface),
            TokenRow("حدود البطاقة", p => p.Border, (p, v) => p.Border = v, () => AppearancePrefs.ForMode(_draft.Mode).Border),
            TokenRow("عنوان البطاقة ومحتواها (النص الأساسي)", p => p.Text, (p, v) => p.Text = v, () => AppearancePrefs.ForMode(_draft.Mode).Text),
            TokenRow("خلفية البطاقة عند التحويم/التركيز", p => p.FocusBackground ?? "", (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground)),
        Group("أبعاد البطاقة",
            SliderRow("انحناء الزوايا", 0, 24, 0.5, p => p.CornerRadius, (p, v) => p.CornerRadius = v, v => $"{v:0.#}"),
            SliderRow("المسافات الداخلية للبطاقة (هامش داخلي)", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"),
            CheckRow("ظلال البطاقات", "إظهار ظلال البطاقات حول الحواف", p => p.Shadows, (p, v) => p.Shadows = v),
            Ui.Text("حجم البطاقة وعرضها وارتفاعها يتبعان محتواها وتخطيط الشاشة تلقائيًا — لا تسمح المنصة أبدًا بقصّ محتوى بطاقة بسبب التخصيص.", 13, muted: true))));

    private UIElement BuildButtons() => SectionScroll(Section("الأزرار",
        "مظهر أزرار المنصة: الأساسي والثانوي والحفظ والإضافة والتعديل والحذف والإلغاء والطباعة والتصدير والاستيراد والرجوع والإغلاق — كلها تتبع اللون الرئيسي ولون التمييز هنا. لا يتغير سلوك أي زر أبدًا، فقط شكله.",
        Group("ألوان الأزرار",
            TokenRow("الزر الأساسي والحفظ والإضافة (الرئيسي)", p => p.Primary, (p, v) => p.Primary = v, () => AppearancePrefs.ForMode(_draft.Mode).Primary),
            TokenRow("الزر الثانوي والتمييز", p => p.Accent, (p, v) => p.Accent = v, () => AppearancePrefs.ForMode(_draft.Mode).Accent),
            TokenRow("زر الحذف والخطر", p => p.Danger, (p, v) => p.Danger = v, () => "#FF6B6B"),
            TokenRow("الزر عند التحويم/التركيز", p => p.FocusBackground ?? "", (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground),
            TokenRow("الزر المعطّل (خلفية)", p => p.DisabledBackground ?? "", (p, v) => p.DisabledBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).DisabledBackground)),
        Group("أبعاد الأزرار",
            SliderRow("انحناء زوايا الأزرار والبطاقات", 0, 24, 0.5, p => p.CornerRadius, (p, v) => p.CornerRadius = v, v => $"{v:0.#}"),
            SliderRow("حجم نص الأزرار (حجم خط الواجهة)", 10, 24, 0.5, p => p.FontSize, (p, v) => p.FontSize = v, v => $"{v:0.#}"),
            SliderRow("المسافات الداخلية للأزرار", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"),
            Ui.Text("ارتفاع الأزرار وعرضها يتبعان حجم النص والمسافات تلقائيًا (أزرار صغيرة وكبيرة وأيقونة فقط كلها متناسقة). لون النص فوق الزر الأساسي يُختار تلقائيًا للتباين الآمن.", 13, muted: true))));

    private UIElement BuildFields() => SectionScroll(Section("حقول البيانات",
        "مظهر حقول الإدخال كلها: النصوص والاختيارات والتواريخ والبحث وكلمات المرور والمتعددة الأسطر والعرض فقط. سلوكيات التحقق والتنقل والنسخ واللصق لا تتأثر أبدًا بالتخصيص الشكلي.",
        Group("ألوان الحقول",
            TokenRow("خلفية الحقل", p => p.InputBackground ?? "", (p, v) => p.InputBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).InputBackground),
            TokenRow("نص الحقل", p => p.Text, (p, v) => p.Text = v, () => AppearancePrefs.ForMode(_draft.Mode).Text),
            TokenRow("حدود الحقل", p => p.InputBorder ?? "", (p, v) => p.InputBorder = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).InputBorder),
            TokenRow("لون التركيز عند الكتابة", p => p.FocusBackground ?? "", (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground),
            TokenRow("خلفية الحقل المعطّل/للعرض فقط", p => p.DisabledBackground ?? "", (p, v) => p.DisabledBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).DisabledBackground)),
        Group("أبعاد الحقول",
            SliderRow("انحناء زوايا الحقول", 0, 24, 0.5, p => p.CornerRadius, (p, v) => p.CornerRadius = v, v => $"{v:0.#}"),
            SliderRow("ارتفاع الحقول عبر حجم الخط", 10, 24, 0.5, p => p.FontSize, (p, v) => p.FontSize = v, v => $"{v:0.#}"),
            SliderRow("المسافات الداخلية للحقول", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"))));

    private UIElement BuildTables() => SectionScroll(Section("الجداول",
        "مظهر جداول البيانات وكثافة عرضها. التخصيص لا يقص البيانات ولا يخفي الأعمدة ولا يعطّل الفرز أو البحث أو التحديد أو التمرير أو التحرير المسموح.",
        Group("ألوان الجدول والتحديد",
            TokenRow("خلفية الصف المحدد", p => p.SelectionBackground ?? "", (p, v) => p.SelectionBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).SelectionBackground),
            TokenRow("نص الصف المحدد", p => p.SelectionText ?? "", (p, v) => p.SelectionText = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).SelectionText),
            TokenRow("خلفية الجدول (الأسطح)", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface),
            TokenRow("حدود الجدول وفواصله", p => p.Border, (p, v) => p.Border = v, () => AppearancePrefs.ForMode(_draft.Mode).Border)),
        Group("كثافة عرض البيانات",
            ComboRow("كثافة الصفوف", ["مريحة", "قياسية", "مضغوطة"],
                p => p.Density switch { UiDensity.Comfortable => "مريحة", UiDensity.Compact => "مضغوطة", _ => "قياسية" },
                (p, v) => p.Density = v switch { "مريحة" => UiDensity.Comfortable, "مضغوطة" => UiDensity.Compact, _ => UiDensity.Standard }),
            SliderRow("حجم نص الخلايا (حجم خط الواجهة)", 10, 24, 0.5, p => p.FontSize, (p, v) => p.FontSize = v, v => $"{v:0.#}"),
            SliderRow("المسافات داخل الخلايا", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"),
            Ui.Text("ارتفاع الرأس والصفوف يتبع حجم الخط والكثافة تلقائيًا، مع حد أدنى آمن يمنع قصّ النصوص العربية.", 13, muted: true))));

    private UIElement BuildIcons() => SectionScroll(Section("الأيقونات",
        "حجم أيقونات المنصة (القوائم والأزرار والبطاقات والتنقل والنوافذ) بمقياس واحد آمن. مكتبة الأيقونات الحالية محفوظة كما هي — يُغيّر هذا القسم الحجم فقط، ولا يُستبدل أي رمز.",
        Group("حجم الأيقونات",
            SliderRow("مقياس حجم الأيقونات", 0.7, 1.8, 0.05, p => p.IconScale, (p, v) => p.IconScale = v, v => $"{v:0%}"),
            Ui.Text("تظهر الأيقونات في المعاينة الحية بالمقياس المختار. تُحفظ القيمة وتُطبَّق على مظهر المنصة، مع حدود آمنة تمنع اختفاء الأيقونات أو فيضها.", 13, muted: true))));

    private UIElement BuildNavigation() => SectionScroll(Section("القوائم والتنقل",
        "مظهر الشريط الجانبي والقوائم المنسدلة وأشرطة التنقل في كل نوافذ المنصة. عرض الشريط هنا يُحفظ كقيمة افتراضية، ويمكن تعديل عرضه بالسحب في كل شاشة على حدة كما هو حاليًا.",
        Group("ألوان التنقل",
            TokenRow("خلفية الشريط الجانبي والقوائم", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface),
            TokenRow("نص عناصر التنقل", p => p.Text, (p, v) => p.Text = v, () => AppearancePrefs.ForMode(_draft.Mode).Text),
            TokenRow("العنصر المحدد (خلفية)", p => p.SelectionBackground ?? "", (p, v) => p.SelectionBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).SelectionBackground),
            TokenRow("العنصر عند التحويم", p => p.FocusBackground ?? "", (p, v) => p.FocusBackground = string.IsNullOrWhiteSpace(v) ? null : v, () => AppearancePrefs.ForMode(_draft.Mode).FocusBackground),
            TokenRow("حدود القوائم", p => p.Border, (p, v) => p.Border = v, () => AppearancePrefs.ForMode(_draft.Mode).Border)),
        Group("أبعاد التنقل",
            SliderRow("عرض الشريط الجانبي الافتراضي", 180, 420, 4, p => p.SidebarWidth, (p, v) => p.SidebarWidth = v, v => $"{v:0}"),
            SliderRow("حجم نص القوائم (حجم خط الواجهة)", 10, 24, 0.5, p => p.FontSize, (p, v) => p.FontSize = v, v => $"{v:0.#}"),
            SliderRow("المسافات بين عناصر القوائم", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"),
            Ui.Text("يمكن إخفاء الشريط الجانبي من زر ☰ في كل شاشة (كما هو حاليًا) — هذه القيم لا تمنع ذلك أبدًا.", 13, muted: true))));

    private UIElement BuildWindows() => SectionScroll(Section("النوافذ",
        "مظهر نوافذ المنصة وحواراتها: خلفية النافذة وشريط العنوان والحدود والظلال. كل النوافذ متوافقة مع الوضعين الداكن والفاتح ومع التباين العالي.",
        Group("ألوان النوافذ",
            TokenRow("خلفية النافذة", p => p.Background, (p, v) => p.Background = v, () => AppearancePrefs.ForMode(_draft.Mode).Background),
            TokenRow("خلفية الحوارات ومناطق العمل", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface),
            TokenRow("نص عنوان النافذة", p => p.Text, (p, v) => p.Text = v, () => AppearancePrefs.ForMode(_draft.Mode).Text),
            TokenRow("حدود النوافذ", p => p.Border, (p, v) => p.Border = v, () => AppearancePrefs.ForMode(_draft.Mode).Border),
            TokenRow("خلفية رسائل التأكيد والتنبيه", p => p.Surface, (p, v) => p.Surface = v, () => AppearancePrefs.ForMode(_draft.Mode).Surface)),
        Group("شكل النوافذ",
            SliderRow("انحناء زوايا النوافذ والبطاقات", 0, 24, 0.5, p => p.CornerRadius, (p, v) => p.CornerRadius = v, v => $"{v:0.#}"),
            CheckRow("ظلال النوافذ", "إظهار ظل النوافذ والحوارات المنبثقة", p => p.Shadows, (p, v) => p.Shadows = v),
            Ui.Text("شريط عنوان الويندوز القياسي (تصغير/تكبير/إغلاق) يتبع لون النظام واحترامًا لاتجاه RTL لا يتغير موضعه الوظيفي.", 13, muted: true))));

    private UIElement BuildLayout() => SectionScroll(Section("التخطيط والمسافات",
        "مسافات المنصة كلها: بين البطاقات والحقول والأزرار والأقسام، وداخل العناصر وحولها. القيم محدودة بنطاقات آمنة تمنع التداخل والقص على شاشات Windows المختلفة.",
        Group("المسافات والزوايا",
            SliderRow("مسافة البطاقات والفجوات الأساسية", 4, 20, 0.5, p => p.Spacing, (p, v) => p.Spacing = v, v => $"{v:0.#}"),
            SliderRow("انحناء الزوايا العام", 0, 24, 0.5, p => p.CornerRadius, (p, v) => p.CornerRadius = v, v => $"{v:0.#}"),
            ComboRow("كثافة الواجهة العامة", ["مريحة", "قياسية", "مضغوطة"],
                p => p.Density switch { UiDensity.Comfortable => "مريحة", UiDensity.Compact => "مضغوطة", _ => "قياسية" },
                (p, v) => p.Density = v switch { "مريحة" => UiDensity.Comfortable, "مضغوطة" => UiDensity.Compact, _ => UiDensity.Standard }),
            SliderRow("عرض الشريط الجانبي", 180, 420, 4, p => p.SidebarWidth, (p, v) => p.SidebarWidth = v, v => $"{v:0}"))));

    private UIElement BuildMotion() => SectionScroll(Section("الحركة والانتقالات",
        "تحكّم في الحركة البصرية للمنصة. التعطيل يوقف المؤثرات غير الضرورية فعليًا (تأثيرات التحويم والانتقالات)، واحترام «تقليل الحركة» متاح هنا. الحركة لا تؤخر أي عملية ولا تعيق التفاعل أبدًا.",
        Group("الحركة",
            CheckRow("تفعيل الحركة والانتقالات", "انتقالات فتح النوافذ والقوائم وتأثيرات التحويم والضغط", p => p.Motion, (p, v) => p.Motion = v),
            CheckRow("تقليل الحركة (Reduce Motion)", "إيقاف المؤثرات حتى لو كانت الحركة مفعّلة", p => p.ReduceMotion, (p, v) => p.ReduceMotion = v),
            SliderRow("سرعة الانتقال", 0.25, 3, 0.25, p => p.MotionSpeed, (p, v) => p.MotionSpeed = v, v => $"{v:0.##}×"))));

    private UIElement BuildAccessibility()
    {
        var stack = Section("إمكانية القراءة والوصول",
            "وضوح القراءة أولًا: تكبير النصوص، التباين العالي، تقليل الحركة، وتمييز حالات النجاح والخطأ. يراقب النظام التباين بين النص والخلفية ويحذّرك ويقترح إصلاحًا آمنًا دون منع المعاينة.",
            Group("وضوح النصوص",
                SliderRow("مقياس النصوص", 0.85, 1.6, 0.05, p => p.TextScale, (p, v) => p.TextScale = v, v => $"{v:0%}"),
                Ui.Btn("◐ تفعيل الوضع عالي التباين", () => SetMode(AppearanceMode.HighContrast), null, "التبديل إلى الوضع عالي التباين"),
                CheckRow("تقليل الحركة", "تقليل المؤثرات للراحة البصرية", p => p.ReduceMotion, (p, v) => p.ReduceMotion = v),
                Ui.Text("التنقل بلوحة المفاتيح (Tab/Shift+Tab/Enter/Escape) مدعوم في المنصة كلها كما هو، وتبقى حدود الحقول والتركيز واضحة في كل الأوضاع.", 13, muted: true)),
            Group("التحقق من التباين (WCAG 2.2 AA)",
                _contrastWarnings,
                Ui.Row(Ui.Btn("🛡 إصلاح التباين الآمن", FixContrast, "Hh.PrimaryButton", "تحريك ألوان النصوص إلى أقرب درجات تحقق 4.5:1 مع الحفاظ على هويتها قدر الإمكان"))));
        return SectionScroll(stack);
    }

    private void FixContrast()
    {
        ChangedColor(() => AppearanceValidator.EnsureSafeContrast(_draft));
        RefreshAllControls();
        SetStatus("أُصلح تباين ألوان النصوص إلى أقرب درجات آمنة (≥4.5:1). راجع المعاينة ثم احفظ إن أردت اعتمادها.");
    }

    private UIElement BuildThemes()
    {
        var panel = new StackPanel { Margin = new Thickness(16, 10, 16, 16) };
        panel.Children.Add(Ui.Text("إدارة السمات المحفوظة", 18, true));
        panel.Children.Add(Ui.Text("سمات جاهزة من المنصة وسماتك الخاصة. السمات الجاهزة محمية من الحذف ويمكنك دائمًا إعادتها بتطبيقها مجددًا. السمات ملفات إعدادات مظهر فقط — لا تحتوي كودًا ولا بيانات.", 13, muted: true));
        panel.Children.Add(Ui.Text("السمات الجاهزة", 15, true));
        foreach (var preset in AppearanceThemes.Builtin)
            panel.Children.Add(ThemeRow(preset.Name, preset.Prefs, canDelete: false, isBuiltin: true));
        panel.Children.Add(Ui.Text("سماتي المخصصة", 15, true));
        var customNames = AppearanceStore.ListCustomThemeNames(_root);
        if (customNames.Count == 0)
            panel.Children.Add(Ui.Text("لا توجد سمات مخصصة بعد. استخدم «حفظ كسمة» في الأعلى لحفظ تخصيصك الحالي هنا.", 13, muted: true));
        foreach (var name in customNames)
        {
            var prefs = AppearanceStore.LoadCustomTheme(_root, name);
            if (prefs is not null) panel.Children.Add(ThemeRow(name, prefs, canDelete: true, isBuiltin: false));
        }
        panel.Children.Add(Ui.Row(
            Ui.Btn("💾 حفظ التخصيص الحالي كسمة جديدة", SaveAsTheme, "Hh.PrimaryButton", "حفظ نسخة مستقلة من تخصيصك الحالي باسم تختاره"),
            Ui.Btn("📥 استيراد سمة من ملف", ImportIntoDraft, null, "استيراد ملف سمة متوافق (.hh-theme.json)")));
        _sectionCache.Remove("themes");
        return SectionScroll(panel);
    }

    private UIElement ThemeRow(string name, AppearancePrefs prefs, bool canDelete, bool isBuiltin)
    {
        var title = Ui.Text(name, 14, true);
        var desc = Ui.Text(isBuiltin ? "سمة منصة جاهزة — محمية من الحذف" : "سمة مخصصة محفوظة على هذا الجهاز", 12, muted: true);
        var texts = new StackPanel();
        texts.Children.Add(title);
        texts.Children.Add(desc);
        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.Btn("معاينة", () =>
        {
            PushHistory();
            _draft = prefs.Clone();
            _draft.ActiveTheme = name;
            RefreshAllControls();
            RefreshPreview();
            SetStatus($"تُعاين سمة «{name}» في اللوحة الحية (لم تُطبَّق على المنصة بعد).");
        }, null, "تحميل السمة في المعاينة الحية فقط"));
        buttons.Children.Add(Ui.Btn("تطبيق", () =>
        {
            PushHistory();
            _draft = prefs.Clone();
            _draft.ActiveTheme = name;
            RefreshAllControls();
            RefreshPreview();
            ApplyDraftOnly();
            SetStatus($"طُبّقت سمة «{name}» على الواجهات الحالية. اضغط «حفظ» في الأعلى لاعتمادها بصورة دائمة.");
        }, null, "تطبيق السمة على واجهات المنصة الحالية"));
        buttons.Children.Add(Ui.Btn("نسخ كسمة مخصصة", () =>
        {
            var copyName = Ui.Prompt("نسخ سمة", "اسم النسخة المخصصة:", name + " - نسخة");
            if (string.IsNullOrWhiteSpace(copyName)) return;
            AppearanceStore.SaveCustomTheme(_root, prefs, copyName.Trim());
            _sectionCache.Remove("themes");
            _host.Content = BuildThemes();
            Ui.Info($"تم حفظ نسخة مخصصة من السمة باسم «{copyName.Trim()}».", "نسخ سمة");
        }, null, "حفظ نسخة مخصصة قابلة للتعديل والحذف من هذه السمة"));
        buttons.Children.Add(Ui.Btn("تصدير", () =>
        {
            var file = Ui.SaveFile("سمة هدهد|*.hh-theme.json", name + ".hh-theme.json", "تصدير السمة");
            if (file is null) return;
            File.WriteAllText(file, AppearanceStore.ExportJson(prefs));
            Ui.Info($"تم تصدير السمة «{name}» إلى:\n{file}", "تصدير السمة");
        }, null, "تصدير هذه السمة إلى ملف"));
        if (canDelete)
        {
            buttons.Children.Add(Ui.Btn("حذف", () =>
            {
                if (!Ui.Confirm($"حذف السمة المخصصة «{name}»? لا يمكن التراجع عن الحذف.", "حذف سمة", danger: true, yes: "حذف")) return;
                AppearanceStore.DeleteCustomTheme(_root, name);
                _sectionCache.Remove("themes");
                _host.Content = BuildThemes();
                SetStatus($"حُذفت السمة المخصصة «{name}».");
            }, null, "حذف هذه السمة المخصصة (السمات الجاهزة لا تُحذف)"));
        }
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(buttons, Dock.Left);
        row.Children.Add(buttons);
        row.Children.Add(texts);
        var border = Ui.Card(row);
        border.Margin = new Thickness(0, 4, 0, 0);
        return border;
    }

    private void SaveAsTheme()
    {
        var name = Ui.Prompt("حفظ كسمة", "اسم السمة الجديدة:", "سمتي");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var path = AppearanceStore.SaveCustomTheme(_root, _draft, name.Trim());
            _draft.ActiveTheme = name.Trim();
            SetStatus($"حُفظت السمة «{name.Trim()}» في {path}");
            Ui.Info($"تم حفظ السمة «{name.Trim()}» بنجاح.", "حفظ سمة");
            _sectionCache.Remove("themes");
        }
        catch (Exception ex) { Ui.Error("تعذر حفظ السمة:\n" + ex.Message, "حفظ سمة"); }
    }

    private void ExportCurrent()
    {
        var file = Ui.SaveFile("تخصيص مظهر هدهد|*.hh-theme.json", (_draft.ActiveTheme ?? "hudhud-appearance") + ".hh-theme.json", "تصدير إعدادات المظهر");
        if (file is null) return;
        try
        {
            File.WriteAllText(file, AppearanceStore.ExportJson(_draft));
            Toasts.Success($"تم تصدير إعدادات المظهر إلى:\n{file}", "تصدير");
        }
        catch (Exception ex) { Ui.Error("تعذر التصدير:\n" + ex.Message, "تصدير"); }
    }

    private void ImportIntoDraft()
    {
        var file = Ui.OpenFile("سمة/تخصيص هدهد|*.hh-theme.json;*.json|كل الملفات|*.*", "استيراد إعدادات المظهر");
        if (file is null) return;
        try
        {
            var prefs = AppearanceStore.ImportJson(File.ReadAllText(file));
            PushHistory();
            _draft = prefs;
            RefreshAllControls();
            RefreshPreview();
            SetStatus("استُوردت إعدادات المظهر في المعاينة الحية. طبّق ثم احفظ لاعتمادها.");
            Ui.Info("تم استيراد إعدادات المظهر بنجاح. راجع المعاينة ثم اضغط «تطبيق» و«حفظ».", "استيراد");
        }
        catch (Exception ex) { Ui.Error("تعذر استيراد الملف. تأكد أنه ملف سمة " + Brand.Name + " سليم:\n" + ex.Message, "استيراد"); }
    }

    private UIElement BuildRestore()
    {
        var history = new ListBox { MinHeight = 120, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetName(history, "سجل تغييرات المظهر");
        _refreshers.Add(p =>
        {
            history.Items.Clear();
            foreach (var entry in p.History.AsEnumerable().Reverse())
                history.Items.Add($"{entry.At} — {entry.Text}");
            if (history.Items.Count == 0) history.Items.Add("(لا توجد أحداث مسجلة بعد في هذه الجلسة)");
        });
        return SectionScroll(Section("استعادة الإعدادات",
            "إعادة المنصة إلى مظهرها الأصلي، وحذف تخصيصك المحفوظ، وتصدير/استيراد إعدادات المظهر، وسجل التغييرات المحلي. لا يؤثر أيٌّ من هذا على بيانات أي نظام.",
            Group("الاستعادة",
                Ui.Row(
                    Ui.Btn("⟲ إعادة التخصيص إلى الافتراضي", ResetDraft, "Hh.PrimaryButton", "إعادة مسودة التخصيص إلى افتراضيات المنصة"),
                    Ui.Btn("🗑 حذف التخصيص المحفوظ نهائيًا", DeleteSavedCustomization, null, "حذف ملف التخصيص المحفوظ والعودة لافتراضيات المنصة عند التشغيل التالي")),
                Ui.Text($"ملف التخصيص المحفوظ: {AppearanceStore.PrefsPath(_root)}", 12, muted: true),
                Ui.Text($"مجلد السمات المخصصة: {AppearanceStore.ThemesFolder(_root)}", 12, muted: true)),
            Group("نقل الإعدادات",
                Ui.Row(
                    Ui.Btn("📤 تصدير إعدادات المظهر", ExportCurrent, null, "تصدير ملف تخصيص متوافق"),
                    Ui.Btn("📥 استيراد إعدادات المظهر", ImportIntoDraft, null, "استيراد ملف تخصيص متوافق والتحقق منه")),
                Ui.Text("الملفات المستوردة تُقرأ كبيانات فقط (بدون أي كود تنفيذي) وبحدود حجم وأمان صارمة؛ القيم غير الصالحة تُراجع أو تُلغى بأمان.", 13, muted: true)),
            Group("سجل التغييرات المحلي (للمظهر فقط — ليس سجل تدقيق العمليات)", history)));
    }

    private void DeleteSavedCustomization()
    {
        if (!Ui.Confirm("حذف تخصيص المظهر المحفوظ نهائيًا؟ سيعود مظهر المنصة إلى الافتراضي (فحمي/ذهبي داكن) ولن تُحذف أي سمات مخصصة مسجلة في مجلد السمات.", "استعادة الإعدادات", danger: true, yes: "حذف نهائي")) return;
        AppearanceStore.DeleteSaved(_root);
        _draft = AppearancePrefs.ForMode(AppearanceMode.Dark);
        _saved = _draft.Clone();
        RefreshAllControls();
        RefreshPreview();
        ApplyDraftOnly();
        SetStatus("حُذف التخصيص المحفوظ. المنصة الآن بالمظهر الافتراضي.");
    }

    // ------------------------------------------------------------------ control factories

    private UIElement TokenRow(string label, Func<AppearancePrefs, string> get, Action<AppearancePrefs, string> set, Func<string?> fallback)
    {
        var hex = new TextBox { Width = 92, FlowDirection = FlowDirection.LeftToRight, ToolTip = "قيمة اللون بصيغة HEX مثل #F5A623" };
        AutomationProperties.SetName(hex, label + " (HEX)");
        var rgb = new TextBox { Width = 104, FlowDirection = FlowDirection.LeftToRight, ToolTip = "قيمة اللون بصيغة R,G,B مثل 245,166,35" };
        AutomationProperties.SetName(rgb, label + " (RGB)");
        var swatch = new Border { Width = 34, Height = 26, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Margin = new Thickness(2, 0, 2, 0) };
        swatch.SetResourceReference(Border.BorderBrushProperty, "Hh.Border");
        swatch.ToolTip = "انقر لفتح منتقي الألوان";
        var swatchButton = new Button { Content = swatch, Padding = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "فتح منتقي الألوان" };
        AutomationProperties.SetName(swatchButton, "فتح منتقي الألوان: " + label);
        swatchButton.Click += (_, _) =>
        {
            var picked = ColorPicker.Pick(get(_draft), "اختيار لون — " + label);
            if (picked is not null) ChangedColor(() => set(_draft, picked));
        };
        hex.LostFocus += (_, _) =>
        {
            if (_refreshing) return;
            if (Rgb.TryParse(hex.Text, out var c)) ChangedColor(() => set(_draft, c.Hex));
            else { RefreshAllControls(); SetStatus($"قيمة اللون «{label}» غير صالحة ({hex.Text}) — أُبقي القيمة الحالية السليمة."); }
        };
        rgb.LostFocus += (_, _) =>
        {
            if (_refreshing) return;
            var parts = rgb.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts.All(p => byte.TryParse(p, out _)))
            {
                var c = new Rgb(byte.Parse(parts[0]), byte.Parse(parts[1]), byte.Parse(parts[2]));
                ChangedColor(() => set(_draft, c.Hex));
            }
            else { RefreshAllControls(); SetStatus($"صيغة RGB لـ«{label}» غير صحيحة — استخدم الشكل 245,166,35."); }
        };
        // Phase 4: live WCAG 2.1 contrast badge + one-click fix (best ratio vs theme Surface/Text poles).
        var badge = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 66 };
        AutomationProperties.SetName(badge, "تباين WCAG للون " + label);
        var fixBtn = Ui.Btn("إصلاح التباين", () => { }, null, "ضبط اللون تلقائياً ليحقق تباين WCAG AA كحد أدنى (4.5:1) مقابل الخلفية المناسبة");
        fixBtn.Padding = new Thickness(6, 2, 6, 2);
        fixBtn.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(fixBtn, "إصلاح تباين اللون " + label);
        fixBtn.Click += (_, _) => { if (fixBtn.Tag is string f) ChangedColor(() => set(_draft, f)); };
        var copy = Ui.Btn("نسخ", () => { Clipboard.SetText(get(_draft)); Toasts.Success($"نُسخ لون «{label}»: {get(_draft)}"); SetStatus($"نُسخ لون «{label}»: {get(_draft)}"); }, null, "نسخ قيمة اللون الحالية");
        copy.Padding = new Thickness(6, 2, 6, 2);
        var reset = Ui.Btn("افتراضي", () =>
        {
            var value = fallback();
            ChangedColor(() => set(_draft, value ?? ""));
        }, null, "إعادة هذا اللون إلى قيمته الافتراضية في الوضع الحالي");
        reset.Padding = new Thickness(6, 2, 6, 2);
        AutomationProperties.SetName(copy, "نسخ لون " + label);
        AutomationProperties.SetName(reset, "إعادة لون " + label + " للافتراضي");
        var row = Ui.Row(RowLabel(label), swatchButton, hex, rgb, badge, fixBtn, copy, reset);
        row.Margin = new Thickness(0, 4, 0, 4);
        _refreshers.Add(p =>
        {
            var value = get(p);
            hex.Text = value;
            swatch.Background = ThemeService.TryBrush(string.IsNullOrWhiteSpace(value) ? null : value) ?? System.Windows.Media.Brushes.Gray;
            if (Rgb.TryParse(value, out var c)) rgb.Text = $"{c.R},{c.G},{c.B}";
            else rgb.Text = "";
            var hexOf = new Func<System.Windows.Media.Color, string>(col => $"#{col.R:X2}{col.G:X2}{col.B:X2}");
            var surf = (Application.Current?.TryFindResource("Hh.Surface") as SolidColorBrush)?.Color;
            var pole = (Application.Current?.TryFindResource("Hh.Text") as SolidColorBrush)?.Color;
            if (surf is { } sc && pole is { } tc && WcagContrast.Parse(value) is not null)
            {
                var rSurf = WcagContrast.Ratio(value, hexOf(sc));
                var rPole = WcagContrast.Ratio(value, hexOf(tc));
                var best = Math.Max(rSurf, rPole);
                var grade = WcagContrast.Grade(best);
                badge.Text = grade switch { WcagGrade.Aaa => $"AAA {best:0.0} ✓", WcagGrade.Aa => $"AA {best:0.0} ✓", _ => $"ضعيف {best:0.0} ✗" };
                badge.SetResourceReference(TextBlock.ForegroundProperty, grade == WcagGrade.Fail ? "Hh.Danger" : "Hh.Success");
                badge.ToolTip = $"تباين WCAG 2.1: {WcagContrast.GradeLabelAr(best)} — النسبة {best:0.00}:1 مقابل {(rSurf >= rPole ? hexOf(sc) : hexOf(tc))}";
                fixBtn.Visibility = grade == WcagGrade.Fail ? Visibility.Visible : Visibility.Collapsed;
                if (grade == WcagGrade.Fail) fixBtn.Tag = WcagContrast.SuggestFix(value, hexOf(rSurf >= rPole ? sc : tc));
            }
            else { badge.Text = ""; fixBtn.Visibility = Visibility.Collapsed; }
        });
        return row;
    }

    private UIElement SliderRow(string label, double min, double max, double step, Func<AppearancePrefs, double> get,
        Action<AppearancePrefs, double> set, Func<double, string> format)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 4,
            TickFrequency = step, IsSnapToTickEnabled = true, Width = 220,
            ToolTip = label, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(slider, label);
        var value = Ui.Text("", 13, muted: true);
        value.MinWidth = 52;
        slider.ValueChanged += (_, _) =>
        {
            if (_refreshing) return;
            var v = slider.Value;
            Changed(() => set(_draft, v));
            value.Text = format(v);
        };
        _refreshers.Add(p =>
        {
            var v = Math.Clamp(get(p), min, max);
            slider.Value = v;
            value.Text = format(v);
        });
        var row = Ui.Row(RowLabel(label), slider, value);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    private UIElement ComboRow(string label, string[] items, Func<AppearancePrefs, string> get, Action<AppearancePrefs, string> set)
    {
        var combo = new ComboBox { MinWidth = 190, ToolTip = label };
        foreach (var item in items) combo.Items.Add(item);
        AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) =>
        {
            if (_refreshing || combo.SelectedItem is not string value) return;
            Changed(() => set(_draft, value));
        };
        _refreshers.Add(p => combo.SelectedItem = get(p));
        var row = Ui.Row(RowLabel(label), combo);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    private UIElement CheckRow(string label, string description, Func<AppearancePrefs, bool> get, Action<AppearancePrefs, bool> set)
    {
        var check = new CheckBox { Content = label, Margin = new Thickness(0, 4, 0, 2), ToolTip = description };
        AutomationProperties.SetName(check, label);
        check.Checked += (_, _) => { if (!_refreshing) Changed(() => set(_draft, true)); };
        check.Unchecked += (_, _) => { if (!_refreshing) Changed(() => set(_draft, false)); };
        _refreshers.Add(p => check.IsChecked = get(p));
        var panel = new StackPanel();
        panel.Children.Add(check);
        panel.Children.Add(Ui.Text(description, 12, muted: true));
        return panel;
    }

    // ------------------------------------------------------------------ live preview

    public sealed class PreviewRow
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public string Value { get; set; } = "";
    }

    private static SolidColorBrush Brush(Rgb c, double opacity = 1)
    {
        var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private void RefreshPreview()
    {
        try
        {
            var effective = _draft;
            if (_previewOverride is { } overrideMode)
            {
                effective = _draft.Clone();
                effective.SwitchMode(overrideMode); // preview exactly what the mode toggle would produce
            }
            var def = effective.ToThemeDef();
            var palette = ThemePalette.From(def);
            var font = Ui.InterfaceFont(def.FontFamily);
            var weight = effective.FontWeight switch { "SemiBold" => FontWeights.SemiBold, "Bold" => FontWeights.Bold, _ => FontWeights.Normal };
            var body = def.FontSize;
            var radius = def.CornerRadius;
            var spacing = Math.Clamp(effective.Spacing * AppearancePrefs.DensityFactor(effective.Density), 4, 20);
            var iconSize = 16 * Math.Clamp(effective.IconScale, 0.7, 1.8);

            TextBlock Txt(string text, double size, Rgb color, bool bold = false) => new()
            {
                Text = text,
                FontSize = Math.Max(Ui.MinFontSize, size),
                FontFamily = font,
                FontWeight = bold ? FontWeights.SemiBold : weight,
                Foreground = Brush(color),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Button SampleButton(string text, Brush bg, Rgb fg)
            {
                var b = new Button
                {
                    Content = text,
                    Background = bg,
                    Foreground = Brush(fg),
                    BorderBrush = Brush(palette.Border),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(spacing + 4, 6, spacing + 4, 6),
                    FontFamily = font,
                    FontSize = body,
                    FontWeight = weight,
                    Margin = new Thickness(0, 0, 6, 0),
                    MinHeight = def.FontSize * 1.55 + 12
                };
                return b;
            }

            var root = new StackPanel { Margin = new Thickness(10) };
            // window chrome
            var chrome = new Border
            {
                Background = Brush(palette.Surface2),
                CornerRadius = new CornerRadius(radius, radius, 0, 0),
                Padding = new Thickness(10, 5, 10, 5),
                Child = Txt("🪟 نافذة رئيسية — " + Brand.Name, body * 1.05, palette.Text, true)
            };
            root.Children.Add(chrome);
            var mainGrid = new Grid();
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(effective.SidebarWidth * 0.72, 110, 300)) });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var sidebar = new StackPanel { Background = Brush(palette.Surface), Margin = new Thickness(0) };
            sidebar.Children.Add(Txt("🧭 التنقل", body * 1.1, palette.PrimaryText, true));
            foreach (var (icon, labelText, selected) in new[]
            {
                ("🏠", "الرئيسية", true), ("📦", "الأنظمة", false), ("📄", "التقارير", false),
                ("🎨", "تخصيص المظهر", false), ("⚙", "الإعدادات", false)
            })
            {
                var item = new Border
                {
                    Background = selected ? Brush(palette.SelectionBg) : Brushes.Transparent,
                    CornerRadius = new CornerRadius(radius * 0.6),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(4, 2, 4, 2),
                    Child = Txt($"{icon} {labelText}", Math.Max(Ui.MinFontSize, body * 0.95 * effective.IconScale), selected ? palette.SelectionText : palette.Text)
                };
                if (icon == "🎨") item.Child = Txt($"{icon} {labelText}", Math.Max(Ui.MinFontSize, iconSize), selected ? palette.SelectionText : palette.Text);
                sidebar.Children.Add(item);
            }
            Grid.SetColumn(sidebar, 0);
            mainGrid.Children.Add(sidebar);

            var content = new StackPanel { Margin = new Thickness(8, 6, 8, 8) };
            var stat = new Border
            {
                Background = Brush(palette.Surface),
                BorderBrush = Brush(palette.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius * 1.25),
                Padding = new Thickness(spacing + 6),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel
                {
                    Children =
                    {
                        Txt("بطاقة إحصائية", body * 1.1, palette.Muted, true),
                        Txt("1,248", body * 1.8, palette.PrimaryText, true)
                    }
                }
            };
            content.Children.Add(stat);
            content.Children.Add(Txt("بطاقة إعدادات وأزرار", body * 1.15, palette.Text, true));
            var dangerRgb = Contrast.Ensure(Rgb.Parse(effective.Danger, Rgb.Black), Contrast.Large, palette.Surface);
            var successRgb = Contrast.Ensure(Rgb.Parse(effective.Success, Rgb.Black), Contrast.Large, palette.Surface);
            var buttons = Ui.Row(
                SampleButton("حفظ", Brush(palette.Primary), palette.OnPrimary),
                SampleButton("إضافة", Brush(palette.Surface2), palette.Text),
                SampleButton("حذف", Brush(dangerRgb), Rgb.White),
                SampleButton("نجاح", Brush(successRgb), Rgb.White));
            content.Children.Add(buttons);
            var textBox = new TextBox
            {
                Text = "حقل نصي للتجربة…",
                Background = Brush(palette.Input),
                Foreground = Brush(palette.Text),
                BorderBrush = Brush(palette.InputBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(spacing + 1, 5, spacing + 1, 5),
                FontFamily = font,
                FontSize = body,
                FontWeight = weight,
                Margin = new Thickness(0, 8, 0, 6),
                MinHeight = def.FontSize * 1.55 + 12
            };
            content.Children.Add(textBox);
            var combo = new ComboBox
            {
                Background = Brush(palette.Input),
                Foreground = Brush(palette.Text),
                BorderBrush = Brush(palette.InputBorder),
                FontFamily = font,
                FontSize = body,
                Margin = new Thickness(0, 0, 0, 8),
                MinHeight = def.FontSize * 1.55 + 12
            };
            combo.Items.Add("اختيار افتراضي");
            combo.Items.Add("خيار ثانٍ");
            combo.SelectedIndex = 0;
            content.Children.Add(combo);
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                Background = Brush(palette.Surface),
                Foreground = Brush(palette.Text),
                BorderBrush = Brush(palette.Border),
                BorderThickness = new Thickness(1),
                RowHeight = Math.Max(24, body * 1.65 * AppearancePrefs.DensityFactor(effective.Density)),
                ColumnHeaderHeight = Math.Max(26, body * 1.8 * AppearancePrefs.DensityFactor(effective.Density)),
                FontFamily = font,
                FontSize = body,
                FontWeight = weight,
                Margin = new Thickness(0, 0, 0, 8)
            };
            grid.Columns.Add(new DataGridTextColumn { Header = "الاسم", Binding = new Binding(nameof(PreviewRow.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "الحالة", Binding = new Binding(nameof(PreviewRow.Status)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "القيمة", Binding = new Binding(nameof(PreviewRow.Value)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.ItemsSource = new List<PreviewRow>
            {
                new() { Name = "صنف أ", Status = "نشط", Value = "120" },
                new() { Name = "صنف ب", Status = "موقوف", Value = "45" },
                new() { Name = "صنف ج", Status = "نشط", Value = "7" }
            };
            content.Children.Add(grid);
            foreach (var (label, rgb) in new[]
            {
                ("✔ تم حفظ التغييرات بنجاح", successRgb),
                ("⚠ تنبيه: راجع القيم قبل الحفظ", Contrast.Ensure(Rgb.Parse(effective.Warning, Rgb.Black), Contrast.Large, palette.Surface)),
                ("✖ حدث خطأ — حاول مجددًا", dangerRgb),
                ("ℹ معلومة: التخصيص محلي على جهازك", Contrast.Ensure(Rgb.Parse(effective.Info, Rgb.Black), Contrast.Large, palette.Surface))
            })
            {
                var alert = new Border
                {
                    Background = Brush(rgb, 0.92),
                    CornerRadius = new CornerRadius(radius * 0.75),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 5),
                    Child = Txt(label, body * 0.95, Contrast.Ratio(Rgb.White, rgb) >= Contrast.Ratio(Rgb.Black, rgb) ? Rgb.White : Rgb.Black)
                };
                content.Children.Add(alert);
            }
            var motionText = effective.Motion && !effective.ReduceMotion
                ? $"الحركة مفعّلة ({effective.MotionSpeed:0.##}×) — تأثيرات التحويم تعمل في المنصة"
                : "الحركة معطّلة/مقلّلة — المؤثرات غير الضرورية متوقفة فعليًا";
            content.Children.Add(Txt("🎞 " + motionText, body * 0.9, palette.Muted));
            Grid.SetColumn(content, 1);
            mainGrid.Children.Add(content);
            root.Children.Add(mainGrid);

            var outer = new Border
            {
                Background = AppearanceBackgrounds.BrushFor(effective) ?? Brush(palette.Bg),
                BorderBrush = Brush(palette.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius * 1.25),
                Margin = new Thickness(8),
                Child = root
            };
            // Fixed 640x520 design box scaled by the zoom factor — the ScrollViewer around it grows instead
            // of clipping text when the preview rectangle is smaller than the content.
            outer.Width = 640; outer.Height = 520;
            if (Math.Abs(_previewZoom - 1) > 0.001)
                outer.LayoutTransform = new ScaleTransform(_previewZoom, _previewZoom);
            _previewHost.Content = outer;

            var warnings = AppearanceValidator.ContrastWarnings(_draft);
            _contrastWarnings.Text = warnings.Count == 0
                ? "✔ التباين الحالي يحقق معيار WCAG 2.2 AA (≥4.5:1) في التركيبات الأساسية."
                : "⚠ " + string.Join("\n", warnings);
        }
        catch (Exception ex)
        {
            AppHost.Log("Appearance").LogWarning(ex, "تعذّر تحديث معاينة المظهر");
            _previewHost.Content = Ui.Text("تعذّر عرض المعاينة الحية مؤقتًا — التخصيص نفسه سليم ومحفوظ.", 13, muted: true);
        }
    }
}
