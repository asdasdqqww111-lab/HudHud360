using HudHud360.Core.Localization;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HudHud360.App.Infrastructure;
using HudHud360.Data.Platform;
using HudHud360.Domain.Logic;
using HudHud360.Domain.Platform;
using HudHud360.Domain.Ui;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Templates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HudHud360.App.Manager;

public sealed partial class SystemCardViewModel(SystemInfo info, long? size = null) : ObservableObject
{
    public SystemInfo Info { get; } = info;
    public string Id => Info.SystemId;
    public string Name => Info.Name;
    public string Description => string.IsNullOrWhiteSpace(Info.Description) ? "بدون وصف" : Info.Description!;
    public Brush ColorBrush => ThemeService.Brush(Info.Color, Colors.Goldenrod);
    private readonly Lazy<ImageSource?> _logo = new(() => info.HasLogo ? Ui.LoadFile(Path.Combine(info.StoragePath, "logo.png")) : null);
    public ImageSource? Logo => _logo.Value;
    public string Glyph => string.IsNullOrWhiteSpace(Info.Icon) ? (Info.Name.Length > 0 ? Info.Name[..1] : "▦") : Info.Icon!;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Details))] private long? _bytes = size;
    private string SizeLabel => Bytes switch { null => "حساب الحجم…", < 0 => "الحجم غير متاح", long n => Ui.Size(n) };
    public string Details => $"الإصدار {Info.DesignVersion} • {SizeLabel} • أُنشئ {Info.CreatedAt.ToLocalTime():yyyy/MM/dd}";
    public string FavoriteLabel => Info.IsFavorite ? $"إزالة {Name} من المفضلة" : $"إضافة {Name} إلى المفضلة";
    public string LastOpened => Info.LastOpenedAt is { } d ? $"آخر فتح: {d.ToLocalTime():yyyy/MM/dd HH:mm}" : "لم يُفتح بعد";
    public string LastBackup => Info.LastBackupAt is { } d ? $"آخر نسخة: {d.ToLocalTime():yyyy/MM/dd HH:mm}" : "لا توجد نسخة احتياطية";
    public string Integrity => $"السلامة: {Info.IntegrityStatus}";
    public string FavoriteGlyph => Info.IsFavorite ? "★" : "☆";
}

public sealed record TemplateItem(string Id, string Name, string Description, string Category, string Icon, bool Custom);

/// <summary>Manager environment: systems registry, templates, block library, backups, plugins, notifications, events, settings.</summary>
public sealed partial class ManagerViewModel : ObservableObject
{
    private PlatformService P => AppHost.Platform;

    public ObservableCollection<SystemCardViewModel> Systems { get; } = [];
    public ObservableCollection<SystemCardViewModel> RecentSystems { get; } = [];
    public ObservableCollection<TemplateItem> Templates { get; } = [];
    public ObservableCollection<string> TemplateCategories { get; } = [];
    private readonly List<TemplateItem> _allTemplates = [];
    public ObservableCollection<BlockDefinition> LibraryBlocks { get; } = [];
    public ObservableCollection<BackupRecord> Backups { get; } = [];
    public ObservableCollection<PluginEntry> Plugins { get; } = [];
    public ObservableCollection<PlatformNotification> Notifications { get; } = [];
    public ObservableCollection<PlatformEvent> Events { get; } = [];

    [ObservableProperty] private int _section;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private string _status = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayMode)), NotifyPropertyChangedFor(nameof(DisplayModeNote)), NotifyPropertyChangedFor(nameof(LightTheme))] private bool _darkTheme = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayMode)), NotifyPropertyChangedFor(nameof(DisplayModeNote))] private bool _highContrast;
    [ObservableProperty] private int _unreadCount;
    [ObservableProperty] private TemplateItem? _selectedTemplate;
    [ObservableProperty] private string _templateSearch = "";
    [ObservableProperty] private string _selectedTemplateCategory = "الكل";
    [ObservableProperty] private int _hiddenTemplateCount;
    [ObservableProperty] private BackupRecord? _selectedBackup;
    /// <summary>Backup trust line (Phase 3): measured from the latest backup record of the current system.</summary>
    [ObservableProperty] private string _backupTrustText = "";
    [ObservableProperty] private string _backupTrustWarning = "";
    [ObservableProperty] private string _externalBackupFolderText = "";
    private string? _externalBackupFolder;
    [ObservableProperty] private BlockDefinition? _selectedBlock;
    [ObservableProperty] private PluginEntry? _selectedPlugin;

    public string DataRoot => AppHost.Paths.Root;

    /// <summary>User consent for the optional local agent; the agent stays idle while this is off.</summary>
    public bool AgentConsent
    {
        get => P.GetSetting(Engines.Platform.LocalAgent.ConsentKey) == "1";
        set
        {
            if (value && !Ui.Confirm("السماح للخدمة المحلية بتنفيذ النسخ الاحتياطي والمهام المجدولة لكل الأنظمة حتى عندما يكون البرنامج مغلقاً؟\n\nلا تتصل الخدمة بالإنترنت. يمكنك سحب الموافقة في أي وقت.", "الخدمة المحلية", yes: "أوافق"))
            { OnPropertyChanged(); return; }
            P.SetSetting(AppHost.S, Engines.Platform.LocalAgent.ConsentKey, value ? "1" : "0");
            P.LogEvent("Warning", "الخدمة المحلية", value ? "منح المستخدم الموافقة للخدمة المحلية" : "سحب المستخدم الموافقة من الخدمة المحلية", null);
            OnPropertyChanged(); OnPropertyChanged(nameof(AgentStatus));
        }
    }

    public string AgentStatus
    {
        get
        {
            var last = P.Jobs.Runs(50).FirstOrDefault(r => r.Owner.StartsWith("agent@", StringComparison.Ordinal));
            return last is null ? "لم تُسجَّل أي دورة للخدمة على هذا الجهاز (قد لا تكون مثبتة)." : $"آخر مهمة للخدمة: {last.Job} • {last.Status} • {DateTime.Parse(last.StartedAt).ToLocalTime():yyyy/MM/dd HH:mm}";
        }
    }

    [RelayCommand]
    private void ShowJobRuns()
    {
        var runs = P.Jobs.Runs(200);
        Ui.Info(runs.Count == 0 ? "لا توجد مهام مسجلة بعد." : string.Join("\n", runs.Select(r =>
            $"{DateTime.Parse(r.StartedAt).ToLocalTime():MM/dd HH:mm} • {(r.Owner.StartsWith("agent@", StringComparison.Ordinal) ? "الخدمة" : "التطبيق")} • {r.Job} • {r.Status} • {r.DurationMs}ms{(r.Message is null ? "" : " • " + r.Message)}")), "سجل تشغيل المهام");
    }
    public string Mode => AppHost.IsPortable ? "النسخة المحمولة (البيانات بجانب البرنامج)" : "النسخة المثبتة (البيانات في مجلد المستخدم)";
    public string Version => typeof(ManagerViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    public ManagerViewModel()
    {
        // Startup has already applied both preferences. Initializing the fields
        // directly avoids rewriting either setting when the manager is opened.
        // The saved appearance customization is the single source of truth when it exists;
        // the legacy platform settings only seed installs that never customized.
        AppearancePrefs? prefs = null;
        try { prefs = AppearanceStore.LoadIfExists(AppHost.Paths.Root); }
        catch (Exception ex) { AppHost.Log("Manager").LogWarning(ex, "تعذرت قراءة تخصيص المظهر المحفوظ عند فتح مدير المنصة"); }
        if (prefs is not null)
        {
            _darkTheme = prefs.IsDarkEffective;
            _highContrast = prefs.Mode == AppearanceMode.HighContrast;
        }
        else
        {
            _darkTheme = AppHost.Platform.GetSetting("theme") != "light";
            _highContrast = AppHost.Platform.GetSetting("highContrast") switch
            { "1" => true, "0" => false, _ => System.Windows.SystemParameters.HighContrast };
        }
    }

    private SystemCardViewModel[] _catalog = [];
    private readonly Queue<SystemCardViewModel> _pendingSizes = new();
    private bool _measuring;
    public int TotalSystems => _catalog.Length;
    public int FavoriteCount => _catalog.Count(c => c.Info.IsFavorite);
    public bool HasFilter => FavoritesOnly || !string.IsNullOrWhiteSpace(Search);
    [ObservableProperty] private bool _loading = true;

    partial void OnSearchChanged(string value) => FilterSystems();
    partial void OnFavoritesOnlyChanged(bool value) => FilterSystems();
    partial void OnSectionChanged(int value) => RefreshSection();
    partial void OnDarkThemeChanged(bool value) => ApplyAppearanceMode();

    partial void OnHighContrastChanged(bool value) => ApplyAppearanceMode();

    /// <summary>Current platform display mode (drives the segmented mode picker and its explanation when HighContrast wins).</summary>
    public ThemeMode DisplayMode => HighContrast ? ThemeMode.HighContrastDark : DarkTheme ? ThemeMode.Dark : ThemeMode.Light;

    /// <summary>Selects a display mode; HighContrast keeps its own toggle because it is a system accessibility mode, not a colour choice.</summary>
    public void SetDisplayMode(ThemeMode mode)
    {
        if (mode == ThemeMode.HighContrastDark) HighContrast = true;
        else { HighContrast = false; DarkTheme = mode == ThemeMode.Dark; }
    }

    /// <summary>Inverse of <see cref="DarkTheme"/> for the light radio option (never both off).</summary>
    public bool LightTheme { get => !DarkTheme; set { if (value) DarkTheme = false; } }

    /// <summary>Explanation shown next to the mode picker when HighContrast overrides the dark/light choice.</summary>
    public string DisplayModeNote => HighContrast
        ? "التباين العالي مفعّل من إعدادات Windows: يتجاوز اختيار الداكن/الفاتح ويُبقي وضوح النصوص أولوية قصوى."
        : "";

    /// <summary>
    /// The dark/light and high-contrast toggles change ONLY the display mode. AppearancePrefs.SwitchMode
    /// remembers the current mode's polarity tokens and restores the target mode's, so every saved
    /// customization (brand/status colours, fonts, sizes, spacing, radius, density) survives any sequence
    /// of toggles and the exact previous look returns when toggling back — a mode switch can never rewrite
    /// the user's saved colours to factory values. Storage problems fall back to re-reading the saved
    /// customization, and only then to the plain platform theme.
    /// </summary>
    private void ApplyAppearanceMode()
    {
        try
        {
            var prefs = AppearanceStore.LoadOrDefault(AppHost.Paths.Root);
            var mode = HighContrast ? AppearanceMode.HighContrast
                : DarkTheme ? AppearanceMode.Dark : AppearanceMode.Light;
            prefs.SwitchMode(mode);
            prefs.AddHistory($"وضع العرض من مدير المنصة: {mode}");
            AppearanceStore.Save(AppHost.Paths.Root, prefs);
            AppHost.Services.GetRequiredService<ThemeService>().ApplyAppearance(prefs);
        }
        catch (Exception ex)
        {
            AppHost.Log("Manager").LogWarning(ex, "تعذر تطبيق وضع المظهر — ستتم إعادة قراءة التخصيص المحفوظ");
            try
            {
                AppHost.Services.GetRequiredService<ThemeService>()
                    .ApplyAppearance(AppearanceStore.LoadOrDefault(AppHost.Paths.Root));
            }
            catch (Exception ex2)
            {
                AppHost.Log("Manager").LogWarning(ex2, "تعذرت إعادة قراءة تخصيص المظهر — سيُستخدم مظهر المنصة");
                AppHost.Services.GetRequiredService<ThemeService>().ApplyPlatform(DarkTheme, HighContrast);
            }
        }
        P.SetSetting(AppHost.S, "theme", DarkTheme ? "dark" : "light");
        P.SetSetting(AppHost.S, "highContrast", HighContrast ? "1" : "0");
    }

    [RelayCommand]
    private void OpenAppearance()
    {
        var window = new AppearanceWindow(AppHost.Paths.Root);
        window.Show();
    }

    public void RefreshAll()
    {
        RefreshSystems();
        RefreshSection();
        if (Section != 5) RefreshNotifications();
    }

    // The VM is a singleton. Never carry a previous administrator's results or selections across sign-in.
    internal void EndSession()
    {
        Loading = true;
        ClearSystems();
        Templates.Clear(); LibraryBlocks.Clear(); Backups.Clear(); Plugins.Clear(); Notifications.Clear(); Events.Clear();
        SelectedTemplate = null; SelectedBlock = null; SelectedBackup = null; SelectedPlugin = null;
        UnreadCount = 0;
        Search = ""; FavoritesOnly = false; Section = 0; Status = "";
    }

    private void ClearSystems()
    {
        _pendingSizes.Clear();
        _catalog = [];
        Systems.Clear(); RecentSystems.Clear();
        OnPropertyChanged(nameof(TotalSystems)); OnPropertyChanged(nameof(FavoriteCount));
    }

    [RelayCommand]
    private void ClearFilters() { Search = ""; FavoritesOnly = false; }

    private void FilterSystems()
    {
        OnPropertyChanged(nameof(HasFilter));
        Systems.Clear();
        if (Loading || !AppHost.IsAdmin) return;
        var query = CaptionSearch.Key(Search);
        foreach (var card in _catalog)
        {
            if (FavoritesOnly && !card.Info.IsFavorite) continue;
            if (query.Length != 0 && !CaptionSearch.Matches(card.Name, query)
                && !CaptionSearch.Matches(card.Info.Description, query)) continue;
            Systems.Add(card);
        }
        Status = Systems.Count > 0 ? $"النتائج: {Systems.Count} من {TotalSystems}" : HasFilter
            ? "لا توجد أنظمة تطابق البحث والتصفية." : "لا توجد أنظمة بعد. أنشئ نظاماً أو استورد حزمة للبدء.";
    }

    [RelayCommand]
    public void RefreshSystems() => ReloadSystems(remeasure: true);

    // Reuse only measurements, never authority or system metadata, when an action changes the registry.
    private void ReloadSystems(bool remeasure = false)
    {
        var previous = _catalog;
        ClearSystems();
        Loading = false;
        Status = "تعذّر تحميل الأنظمة. اضغط «تحديث» للمحاولة مجدداً.";
        Ui.Run(() =>
        {
            var session = AppHost.S;
            P.Security.DemandAdmin(session, "عرض الأنظمة");
            var sizes = previous.ToDictionary(c => c.Id, c => c.Bytes);
            var cards = P.Systems(session).Select(s => new SystemCardViewModel(s, remeasure ? null : sizes.GetValueOrDefault(s.SystemId))).ToArray();
            var recent = P.Recent(session, 6);
            _catalog = cards;
            OnPropertyChanged(nameof(TotalSystems)); OnPropertyChanged(nameof(FavoriteCount));
            foreach (var s in recent) RecentSystems.Add(new SystemCardViewModel(s));
            FilterSystems();
            foreach (var card in cards) if (card.Bytes is null) _pendingSizes.Enqueue(card);
            if (!_measuring) _ = Ui.RunAsync(MeasureSizesAsync, "حساب أحجام الأنظمة");
        }, "تحديث الأنظمة");
    }

    // One directory walk at a time, off the dispatcher. Refresh replaces the queue; an in-flight
    // result can only update its original card, never a replacement or a different session.
    private async Task MeasureSizesAsync()
    {
        _measuring = true;
        try
        {
            while (_pendingSizes.TryDequeue(out var card))
            {
                var session = AppHost.S;
                card.Bytes = await Task.Run(() =>
                {
                    try { return P.Size(session, card.Id); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Core.Common.HudHudException) { return -1L; }
                });
            }
        }
        finally { _measuring = false; }
    }

    [RelayCommand]
    private void RefreshSection()
    {
        Ui.Run(() =>
        {
            switch (Section)
            {
                case 1:
                    _allTemplates.Clear();
                    _allTemplates.Add(new TemplateItem("", "نظام فارغ", "ابدأ من الصفر وصمم كل شيء بنفسك.", "أساسي", "＋", false));
                    var hidden = P.HiddenTemplates(AppHost.S).ToHashSet();
                    HiddenTemplateCount = hidden.Count;
                    foreach (var t in TemplateCatalog.All)
                        if (!hidden.Contains(t.Id)) _allTemplates.Add(new TemplateItem(t.Id, t.Name, t.Description, t.Category, t.Icon, false));
                    foreach (var t in P.CustomTemplates(AppHost.S)) _allTemplates.Add(new TemplateItem("custom:" + t.Id, t.Name, t.Description ?? "", t.Category, "★", true));
                    foreach (var t in P.PluginTemplates(AppHost.S))
                        if (!hidden.Contains(t.Id)) _allTemplates.Add(new TemplateItem(t.Id, t.Name, t.Description ?? "", t.Category, "🧩", false));
                    var categories = _allTemplates.Select(t => t.Category).Distinct().ToList();
                    TemplateCategories.Clear();
                    TemplateCategories.Add("الكل");
                    foreach (var c in categories) if (c != "الكل") TemplateCategories.Add(c);
                    if (!TemplateCategories.Contains(SelectedTemplateCategory)) SelectedTemplateCategory = "الكل";
                    ApplyTemplateFilter();
                    break;
                case 2: LibraryBlocks.Clear(); foreach (var b in P.LibraryBlocks(AppHost.S)) LibraryBlocks.Add(b); break;
                case 3: Backups.Clear(); foreach (var b in P.Backups(AppHost.S)) Backups.Add(b); RefreshBackupTrust(); break;
                case 4: Plugins.Clear(); foreach (var p in P.Plugins(AppHost.S)) Plugins.Add(p); break;
                case 5: RefreshNotifications(); break;
                case 6: Events.Clear(); foreach (var e in P.Events(AppHost.S)) Events.Add(e); break;
                case 7: OnPropertyChanged(nameof(AgentConsent)); OnPropertyChanged(nameof(AgentStatus)); break;
            }
        }, "تحديث القسم");
    }

    partial void OnTemplateSearchChanged(string value) => ApplyTemplateFilter();

    partial void OnSelectedTemplateCategoryChanged(string value) => ApplyTemplateFilter();

    /// <summary>Rebuilds the visible template list from the full (hidden-aware) list by applying the
    /// current search text and category filter, keeping the current selection when it stays visible.</summary>
    private void ApplyTemplateFilter()
    {
        var keep = SelectedTemplate?.Id;
        Templates.Clear();
        foreach (var t in _allTemplates)
        {
            if (SelectedTemplateCategory != "الكل" && t.Category != SelectedTemplateCategory) continue;
            if (!string.IsNullOrWhiteSpace(TemplateSearch)
                && !t.Name.Contains(TemplateSearch, StringComparison.CurrentCultureIgnoreCase)
                && !t.Description.Contains(TemplateSearch, StringComparison.CurrentCultureIgnoreCase)
                && !t.Category.Contains(TemplateSearch, StringComparison.CurrentCultureIgnoreCase)) continue;
            Templates.Add(t);
        }
        SelectedTemplate = keep is null ? null : Templates.FirstOrDefault(t => t.Id == keep);
    }

    private void ClearTemplateFilter()
    {
        TemplateSearch = "";
        SelectedTemplateCategory = "الكل";
    }

    public void RefreshNotifications()
    {
        Notifications.Clear();
        foreach (var n in P.PlatformNotifications(AppHost.S)) Notifications.Add(n);
        UnreadCount = Notifications.Count(n => !n.IsRead);
    }

    // ---------------- systems ----------------
    [RelayCommand]
    private void NewSystem() => CreateFrom(null);

    [RelayCommand]
    private void CreateFromTemplate() { if (SelectedTemplate is { } t) CreateFrom(t); }

    private void CreateFrom(TemplateItem? preset)
    {
        var dlg = new NewSystemDialog(_allTemplates.Count > 0 ? _allTemplates : BuildTemplateList(), preset);
        if (dlg.ShowDialog() != true || dlg.Request is null) return;
        var req = dlg.Request;
        Ui.Run(() =>
        {
            var info = P.CreateSystem(AppHost.S, req);
            if (dlg.LogoPath is not null) P.SetLogo(AppHost.S, info.SystemId, dlg.LogoPath);
            ReloadSystems();
            Section = 0;
            if (Ui.Confirm($"تم إنشاء النظام «{info.Name}» بنجاح.\nهل تريد فتحه في الاستوديو للتصميم الآن؟", "تم الإنشاء", yes: "فتح الاستوديو", no: "لاحقاً"))
                OpenStudio(info.SystemId);
        }, "إنشاء نظام");
    }

    private IEnumerable<TemplateItem> BuildTemplateList()
    {
        var old = Section; Section = 1; RefreshSection(); Section = old;
        return Templates;
    }

    [RelayCommand] private void Run(SystemCardViewModel? s) { if (s is not null) OpenRuntime(s.Id); }
    [RelayCommand] private void Studio(SystemCardViewModel? s) { if (s is not null) OpenStudio(s.Id); }

    public void OpenRuntime(string id) => Ui.Run(() =>
    {
        var session = SystemSessions.Acquire(id);
        if (session is null) return;
        try { new Runtime.RuntimeWindow(session).Show(); }
        finally { SystemSessions.Release(session); }
        ReloadSystems();
    }, "فتح بيئة التشغيل");

    public void OpenStudio(string id) => Ui.Run(() =>
    {
        var session = SystemSessions.Acquire(id);
        if (session is null) return;
        try
        {
            if (!session.User.Has(Domain.Security.SystemPermission.Design)) { Ui.Error("حسابك لا يملك صلاحية التصميم في هذا النظام.", "صلاحية غير كافية"); return; }
            new Studio.StudioWindow(session).Show();
        }
        finally { SystemSessions.Release(session); }
        ReloadSystems();
    }, "فتح الاستوديو");

    [RelayCommand]
    private void ToggleFavorite(SystemCardViewModel? s)
    {
        if (s is null) return;
        Ui.Run(() => { P.SetFavorite(AppHost.S, s.Id, !s.Info.IsFavorite); ReloadSystems(); });
    }

    [RelayCommand]
    private void EditInfo(SystemCardViewModel? s)
    {
        if (s is null) return;
        var dlg = new FormDialog("خصائص النظام", 480);
        var name = dlg.Add("اسم النظام", new System.Windows.Controls.TextBox { Text = s.Info.Name });
        var desc = dlg.Add("الوصف", new System.Windows.Controls.TextBox { Text = s.Info.Description ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 });
        var color = dlg.Add("اللون المميز", new ColorPicker(s.Info.Color));
        var icon = dlg.Add("رمز (حرف أو إيموجي)", new System.Windows.Controls.TextBox { Text = s.Info.Icon ?? "", MaxLength = 4 });
        dlg.AddElement(Ui.Text($"معرف النظام الداخلي (ثابت ولا يتغير مع الاسم): {s.Id}", 11, muted: true, wrap: true));
        dlg.Validate = () => string.IsNullOrWhiteSpace(name.Text) ? "اسم النظام مطلوب." : null;
        if (dlg.ShowDialog() != true) return;
        Ui.Run(() => { P.UpdateInfo(AppHost.S, s.Id, name.Text.Trim(), desc.Text.Trim(), color.Value, string.IsNullOrWhiteSpace(icon.Text) ? null : icon.Text.Trim()); ReloadSystems(); }, "تعديل خصائص النظام");
    }

    [RelayCommand]
    private void SetLogo(SystemCardViewModel? s)
    {
        if (s is null) return;
        var file = Ui.OpenFile("الصور|*.png;*.jpg;*.jpeg;*.bmp", "اختيار شعار النظام");
        if (file is null) { if (s.Info.HasLogo && Ui.Confirm("هل تريد إزالة الشعار الحالي؟")) Ui.Run(() => { P.SetLogo(AppHost.S, s.Id, null); ReloadSystems(); }); return; }
        Ui.Run(() => { P.SetLogo(AppHost.S, s.Id, file); ReloadSystems(); }, "تعيين الشعار");
    }

    [RelayCommand]
    private void Copy(SystemCardViewModel? s)
    {
        if (s is null) return;
        var name = Ui.Prompt("نسخ النظام", "اسم النسخة الجديدة (تُنسخ البنية والبيانات والمرفقات):", s.Name + " - نسخة");
        if (string.IsNullOrWhiteSpace(name)) return;
        _ = RunBusy(() => P.CopySystem(AppHost.S, s.Id, name.Trim()), r => { ReloadSystems(); Ui.Info($"تم إنشاء النسخة «{r.Name}»."); }, "نسخ النظام");
    }

    [RelayCommand]
    private void Delete(SystemCardViewModel? s)
    {
        if (s is null) return;
        if (!SystemSessions.CloseWindowsOf(s.Id)) { Ui.Error("أغلق جميع نوافذ هذا النظام أولاً."); return; }
        var typed = Ui.Prompt("حذف النظام نهائياً", $"سيُحذف النظام «{s.Name}» بكل بياناته ومرفقاته.\nسيتم الاحتفاظ بنسخة أمان في مجلد النسخ الاحتياطية للمنصة.\n\nللتأكيد اكتب اسم النظام كما هو:");
        if (typed is null) return;
        Ui.Run(() =>
        {
            var safety = P.DeleteSystem(AppHost.S, s.Id, typed.Trim(), keepSafetyBackup: true);
            ReloadSystems();
            Ui.Info("تم حذف النظام." + (safety is not null ? $"\nنسخة الأمان: {safety}" : ""));
        }, "حذف النظام");
    }

    [RelayCommand]
    private void ExportPackage(SystemCardViewModel? s)
    {
        if (s is null) return;
        var withData = Ui.Confirm("هل تريد تضمين البيانات والمرفقات في الحزمة؟\n\n«نعم»: نقل النظام كاملاً.\n«التصميم فقط»: البنية والشاشات والقواعد بدون بيانات.", "تصدير حزمة", yes: "مع البيانات", no: "التصميم فقط");
        var path = Ui.SaveFile("حزمة هدهد ٣٦٠|*.hh360", $"{s.Name}.hh360", "تصدير حزمة النظام");
        if (path is null) return;
        string? pw = null;
        if (withData && Ui.Confirm("هل تريد حماية مفتاح تشفير الحقول السرية بكلمة مرور؟\n(بدونها لن تُنقل قيم الحقول السرية المشفرة إلى جهاز آخر)", "حماية المفاتيح", yes: "تعيين كلمة مرور", no: "تخطي"))
            pw = Ui.PromptPassword("كلمة مرور الحزمة", "كلمة المرور:", true, 6);
        _ = RunBusy(() => P.ExportPackage(AppHost.S, s.Id, path, withData, pw), r => Ui.Info($"تم تصدير الحزمة:\n{r}"), "تصدير حزمة");
    }

    [RelayCommand]
    private void ImportPackage()
    {
        var file = Ui.OpenFile("حزمة هدهد ٣٦٠|*.hh360|كل الملفات|*.*", "استيراد حزمة نظام");
        if (file is null) return;
        Ui.Run(() =>
        {
            var m = P.InspectPackage(AppHost.S, file);
            var name = Ui.Prompt("استيراد حزمة", $"الحزمة: {m.Info.Name}\nأُنشئت: {m.CreatedAt}\nتتضمن البيانات: {(m.IncludesData ? "نعم" : "لا")}\n\nاسم النظام الجديد:", m.Info.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            string? pw = m.PortableKeyIncluded ? Ui.PromptPassword("كلمة مرور الحزمة", "أدخل كلمة مرور الحزمة لفك مفاتيح الحقول السرية:") : null;
            var info = P.ImportPackage(AppHost.S, file, name.Trim(), pw);
            ReloadSystems();
            Ui.Info($"تم استيراد النظام «{info.Name}» بنجاح.\nلا يصل إليه أي مستخدم حتى تخصصه له من «المستخدمون والصلاحيات».");
        }, "استيراد حزمة");
    }

    /// <summary>Phase 4 §4.1: encrypt backups with a user password (AES-256-GCM v2). The password is never stored.</summary>
    [ObservableProperty] private bool _encryptBackups;

    [RelayCommand]
    private void BackupNow(SystemCardViewModel? s)
    {
        if (s is null) return;
        var encrypt = EncryptBackups
            ? Ui.Confirm("سيتم تشفير النسخة الاحتياطية كاملة بكلمة مرور (AES-256-GCM).\n\nتحذير: لا تُحفظ كلمة المرور في البرنامج — فقدانها يعني تعذّر استعادة هذه النسخة إطلاقاً. متابعة؟", "حماية النسخة بكلمة مرور", yes: "تشفير وحفظ", no: "إلغاء")
            : Ui.Confirm("هل تريد تشفير النسخة الاحتياطية بكلمة مرور؟", "نسخ احتياطي", yes: "تشفير", no: "بدون تشفير");
        string? pw = encrypt ? Ui.PromptPassword("كلمة مرور النسخة", "كلمة المرور (لن تُحفظ أبداً — احفظها في مكان آمن):", true, 6) : null;
        if (encrypt && pw is null) return;
        var note = Ui.Prompt("ملاحظة", "ملاحظة اختيارية على النسخة:", "");
        _ = RunBusy(() => P.Backup(AppHost.S, s.Id, "manual", pw, _externalBackupFolder, note: note), b => { RefreshSystems(); RefreshSection(); Ui.Info($"تم إنشاء النسخة الاحتياطية والتحقق منها ({b.VerifiedStatus}).\n{b.Path}"); }, "نسخ احتياطي");
    }

    [RelayCommand]
    private void RestoreSystem(SystemCardViewModel? s)
    {
        if (s is null) return;
        var file = Ui.OpenFile("نسخ هدهد ٣٦٠|*.zip;*.hhbak|كل الملفات|*.*", "اختيار نسخة احتياطية");
        if (file is null) return;
        DoRestore(s.Id, s.Name, file);
    }

    /// <summary>Restore requested from a Runtime window (the caller closes the system's windows first).</summary>
    public void RestoreFromFile(string systemId, string file)
    {
        var info = P.Systems(AppHost.S).FirstOrDefault(x => x.SystemId == systemId);
        if (info is null) return;
        Section = 3;
        Ui.Run(() => DoRestore(systemId, info.Name, file), "استعادة نسخة");
    }

    private void DoRestore(string systemId, string name, string file)
    {
        if (!SystemSessions.CloseWindowsOf(systemId)) { Ui.Error("أغلق جميع نوافذ هذا النظام أولاً."); return; }
        string? pw = null;
        if (IsEncrypted(file))
        {
            pw = Ui.PromptPassword("نسخة مشفرة", "أدخل كلمة مرور النسخة:");
            if (pw is null) return;
        }
        var v = P.VerifyBackup(AppHost.S, file, pw);
        if (!v.Ok) { Ui.Error("النسخة غير صالحة:\n" + string.Join("\n", v.Problems)); return; }
        if (!Ui.Confirm($"ستُستبدل بيانات وتصميم النظام «{name}» الحالية بمحتوى النسخة ({v.Manifest?.CreatedAt}).\nسيتم أخذ نسخة أمان تلقائية قبل الاستعادة.\n\nهل تريد المتابعة؟", "استعادة", danger: true, yes: "استعادة")) return;
        _ = RunBusy(() => P.Restore(AppHost.S, systemId, file, pw), safety =>
        {
            RefreshAll();
            var report = P.CheckIntegrity(AppHost.S, systemId);
            Ui.Info($"تمت الاستعادة بنجاح وتم فحص السلامة فوراً بعدها.\nنسخة الأمان السابقة: {safety}\nفحص ما بعد الاستعادة: {report.Status}", report.Ok ? "استعادة آمنة مكتملة" : "استعادة تمت — راجع السلامة");
        }, "استعادة");
    }

    [RelayCommand]
    private void CheckIntegrity(SystemCardViewModel? s)
    {
        if (s is null) return;
        _ = RunBusy(() => P.CheckIntegrity(AppHost.S, s.Id), r =>
        {
            ReloadSystems();
            var text = $"الحالة: {r.Status}\n\nالفحوص:\n{string.Join("\n", r.Checks.Select(c => "✓ " + c))}";
            if (!r.Ok) text += $"\n\nالمشكلات:\n{string.Join("\n", r.Problems.Select(p => "✗ " + p))}";
            if (r.Ok) Ui.Info(text, "فحص السلامة"); else Ui.Error(text, "فحص السلامة");
        }, "فحص السلامة");
    }

    [RelayCommand]
    private void PurgeRetired(SystemCardViewModel? s)
    {
        if (s is null) return;
        _ = RunBusy(() => P.RetiredItems(AppHost.S, s.Id), items =>
        {
            if (items.Count == 0) { Ui.Info("لا توجد جداول أو أعمدة متقاعدة تحتفظ ببيانات.", "تنظيف المتقاعدات"); return; }
            var preview = string.Join("\n", items.Take(20)) + (items.Count > 20 ? $"\n… و{items.Count - 20} عناصر أخرى" : "");
            if (!Ui.Confirm($"العناصر المتقاعدة الحالية ({items.Count}):\n{preview}\n\nسيتم حذف الجداول المتقاعدة نهائياً بعد أخذ نسخة أمان تلقائية. (الأعمدة المتقاعدة داخل الجداول القائمة لا تُحذف هنا؛ تُنظَّف عند إعادة بناء الجدول.)\n\nمتابعة؟", "تنظيف المتقاعدات", danger: true, yes: "حذف المتقاعدات")) return;
            _ = RunBusy(() => P.PurgeRetired(AppHost.S, s.Id), r => Ui.Info($"تم حذف {r.Count} جدول متقاعد.\nنسخة الأمان: {r.SafetyBackup}", "تنظيف المتقاعدات"), "حذف الجداول المتقاعدة");
        }, "فحص المتقاعدات");
    }

    [RelayCommand]
    private void OpenFolder(SystemCardViewModel? s)
    {
        if (s is null) return;
        Ui.Run(() =>
        {
            P.Security.DemandAdmin(AppHost.S, "فتح مجلد النظام");
            if (P.Systems(AppHost.S).FirstOrDefault(i => i.SystemId == s.Id) is { } current)
                Ui.OpenWithShell(current.StoragePath);
            else ReloadSystems();
        }, "فتح مجلد النظام");
    }

    [RelayCommand]
    private void SaveAsTemplate(SystemCardViewModel? s)
    {
        if (s is null) return;
        var session = SystemSessions.Acquire(s.Id);
        if (session is null) return;
        try
        {
            var name = Ui.Prompt("حفظ كقالب", "اسم القالب (يُحفظ التصميم فقط بدون أي بيانات):", s.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            Ui.Run(() => { P.SaveSystemAsTemplate(AppHost.S, session.Sys, session.User, name.Trim(), s.Info.Description); Ui.Info("تم حفظ القالب في «القوالب»."); }, "حفظ كقالب");
        }
        finally { SystemSessions.Release(session); }
    }

    // ---------------- templates / blocks / backups / plugins ----------------
    [RelayCommand]
    private void PreviewTemplate()
    {
        if (SelectedTemplate is not { } t) return;
        Ui.Run(() =>
        {
            SystemDesign? design = null;
            List<Domain.Security.RoleTemplate>? roles = null;
            if (t.Id != "") { var resolved = P.DesignForTemplate(AppHost.S, t.Id); design = resolved.Design; roles = resolved.Roles; }
            new TemplatePreviewDialog(t, design, roles).ShowDialog();
        }, "معاينة القالب");
    }

    [RelayCommand]
    private void EditTemplate()
    {
        if (SelectedTemplate is not { } t || t.Id == "") { Ui.Info("اختر قالباً لتحريره أولاً."); return; }
        if (t.Id.StartsWith("plugin:")) { Ui.Info("قوالب الإضافات للقراءة فقط هنا؛ انسخ القالب أولاً ثم حرّر النسخة."); return; }
        Ui.Run(() => OpenTemplateEditor(t), "تحرير القالب");
    }

    /// <summary>Opens a template for editing in the Studio: a throwaway draft system is created from the
    /// template, and when the Studio window closes the user decides whether the edits are saved back into
    /// the template; the draft system is then deleted either way. Built-in templates are never edited in
    /// place — an editable custom copy is materialized first and only the copy receives the edits.</summary>
    private void OpenTemplateEditor(TemplateItem t)
    {
        var materialized = !t.Custom;
        var customItemId = t.Id;
        var customKey = t.Custom ? t.Id["custom:".Length..] : null;
        if (materialized)
        {
            customKey = P.DuplicateTemplate(AppHost.S, t.Id, t.Name);
            customItemId = "custom:" + customKey;
            Ui.Info($"القالب الأساسي «{t.Name}» لا يُعدَّل في مكانه؛ أُنشئت نسخة خاصة قابلة للتعديل بنفس الاسم وفُتحت في الاستوديو.\nحفظ التعديلات عند الإغلاق سيُحدّث النسخة الخاصة فقط، وسيبقى القالب الأساسي كما هو.");
        }
        var draftName = UniqueDraftName(t.Name);
        var draft = P.CreateSystem(AppHost.S, new NewSystemRequest { Name = draftName, Description = $"مسودة تحرير القالب «{t.Name}» — تُحذف تلقائياً عند إغلاق الاستوديو", TemplateId = customItemId });
        try
        {
            var session = SystemSessions.Acquire(draft.SystemId);
            if (session is null) { P.DeleteSystem(AppHost.S, draft.SystemId, draftName, false); return; }
            if (!session.User.Has(Domain.Security.SystemPermission.Design))
            {
                SystemSessions.Release(session);
                P.DeleteSystem(AppHost.S, draft.SystemId, draftName, false);
                Ui.Error("حسابك لا يملك صلاحية التصميم في هذا النظام.", "صلاحية غير كافية");
                return;
            }
            var studio = new Studio.StudioWindow(session);
            studio.Closed += (_, _) =>
            {
                string? savedItemId = null;
                var discarded = false;
                try
                {
                    if (Ui.Confirm($"حفظ تعديلات القالب «{t.Name}»؟\n\nتأكد أنك ضغطت «حفظ» داخل الاستوديو قبل الإغلاق.\nاختر «حفظ في القالب» لتطبيق التعديلات على القالب، أو «تجاهل» لإبقاء القالب كما هو.\nفي الحالتين ستُحذف مسودة التحرير المؤقتة.", "حفظ تعديلات القالب", yes: "حفظ في القالب", no: "تجاهل"))
                    {
                        var reopened = SystemSessions.Acquire(draft.SystemId);
                        if (reopened is not null)
                        {
                            try
                            {
                                var newKey = P.SaveSystemAsTemplate(AppHost.S, reopened.Sys, reopened.User, t.Name, t.Description, t.Category);
                                if (customKey is not null) P.DeleteTemplate(AppHost.S, customKey);
                                savedItemId = "custom:" + newKey;
                            }
                            finally { SystemSessions.Release(reopened); }
                        }
                    }
                    else discarded = true;
                }
                catch (Exception ex) { Ui.Error(ex.Message, "حفظ القالب"); }
                finally
                {
                    try { P.DeleteSystem(AppHost.S, draft.SystemId, draftName, false); } catch (Exception ex) { AppHost.Log("Manager").LogWarning(ex, "تعذر تنظيف نظام مسودة تحرير القالب"); }
                    if (discarded && materialized && customKey is not null) { try { P.DeleteTemplate(AppHost.S, customKey); } catch (Exception ex) { AppHost.Log("Manager").LogWarning(ex, "تعذر حذف قالب مخصص بعد حفظ تعديلات القالب"); } }
                    ReloadSystems();
                    ClearTemplateFilter(); RefreshSection();
                    if (savedItemId is not null)
                    {
                        SelectedTemplate = Templates.FirstOrDefault(x => x.Id == savedItemId);
                        Ui.Info($"تم حفظ تعديلات القالب «{t.Name}» بنجاح.");
                    }
                }
            };
            studio.Show();
            SystemSessions.Release(session);
        }
        catch
        {
            try { P.DeleteSystem(AppHost.S, draft.SystemId, draftName, false); } catch (Exception ex) { AppHost.Log("Manager").LogWarning(ex, "تعذر تنظيف نظام مسودة تحرير القالب"); }
            throw;
        }
    }

    private string UniqueDraftName(string templateName)
    {
        var existing = P.Systems(AppHost.S).Select(s => s.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var candidate = $"✎ مسودة: {templateName}";
        for (var i = 2; existing.Contains(candidate); i++) candidate = $"✎ مسودة: {templateName} ({i})";
        return candidate;
    }

    [RelayCommand]
    private void DuplicateTemplate()
    {
        if (SelectedTemplate is not { } t || t.Id == "") { Ui.Info("اختر قالباً لنسخه أولاً."); return; }
        var name = Ui.Prompt("نسخ قالب", "اسم النسخة الجديدة:", t.Name + " (نسخة)");
        if (string.IsNullOrWhiteSpace(name)) return;
        Ui.Run(() =>
        {
            var newId = P.DuplicateTemplate(AppHost.S, t.Id, name.Trim());
            ClearTemplateFilter(); RefreshSection();
            SelectedTemplate = Templates.FirstOrDefault(x => x.Id == "custom:" + newId);
            Ui.Info("تم نسخ القالب بنجاح. النسخة مستقلة تماماً عن الأصل.");
        }, "نسخ القالب");
    }

    [RelayCommand]
    private void RenameTemplate()
    {
        if (SelectedTemplate is not { } t || t.Id == "") { Ui.Info("اختر قالباً لإعادة تسميته أولاً."); return; }
        if (t.Id.StartsWith("plugin:")) { Ui.Info("قوالب الإضافات لا يمكن إعادة تسميتها مباشرة؛ انسخ القالب أولاً ثم أعد تسمية النسخة."); return; }
        var name = Ui.Prompt("إعادة تسمية القالب", "الاسم الجديد:", t.Name);
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), t.Name, StringComparison.CurrentCultureIgnoreCase)) return;
        Ui.Run(() =>
        {
            var effective = P.RenameTemplate(AppHost.S, t.Id, name.Trim());
            ClearTemplateFilter(); RefreshSection();
            var itemId = t.Custom ? t.Id : "custom:" + effective;
            SelectedTemplate = Templates.FirstOrDefault(x => x.Id == itemId);
            Ui.Info(t.Custom
                ? "تمت إعادة تسمية القالب."
                : $"أُنشئت نسخة خاصة قابلة للتعديل باسم «{name.Trim()}»؛ القالب الأساسي بقي كما هو في قائمة القوالب ويمكنك حذفه نهائياً متى شئت.");
        }, "إعادة تسمية القالب");
    }

    [RelayCommand]
    private void ExportTemplate()
    {
        if (SelectedTemplate is not { } t || t.Id == "") { Ui.Info("اختر قالباً لتصديره أولاً."); return; }
        var f = Ui.SaveFile("حزمة قالب هدهد|*.hh360", t.Name + ".hh360", "تصدير قالب");
        if (f is null) return;
        Ui.Run(() => { P.ExportTemplate(AppHost.S, t.Id, f); Ui.Info($"تم تصدير القالب «{t.Name}» إلى:\n{f}"); }, "تصدير القالب");
    }

    [RelayCommand]
    private void ImportTemplate()
    {
        var f = Ui.OpenFile("حزمة هدهد|*.hh360", "استيراد قالب");
        if (f is null) return;
        Ui.Run(() =>
        {
            var id = P.ImportTemplate(AppHost.S, f);
            ClearTemplateFilter(); RefreshSection();
            SelectedTemplate = Templates.FirstOrDefault(x => x.Id == "custom:" + id);
            Ui.Info("تم استيراد القالب بنجاح. يمكنك الآن إنشاء نظام منه أو تعديله.");
        }, "استيراد قالب");
    }

    [RelayCommand]
    private void RestoreTemplates()
    {
        Ui.Run(() =>
        {
            var hidden = P.HiddenTemplates(AppHost.S);
            if (hidden.Count == 0) { Ui.Info("لا توجد قوالب أساسية محذوفة لاستعادتها."); return; }
            var names = hidden.Select(id => TemplateCatalog.Find(id)?.Name ?? id);
            if (!Ui.Confirm($"استعادة القوالب المحذوفة نهائياً التالية؟\n\n{string.Join("\n", names)}\n\nستعود إلى قائمة القوالب ويمكن استخدامها فوراً.", "استعادة القوالب", yes: "استعادة")) return;
            foreach (var id in hidden) P.RestoreBuiltInTemplate(AppHost.S, id);
            ClearTemplateFilter(); RefreshSection();
            Ui.Info("تمت استعادة القوالب المحذوفة بنجاح.");
        }, "استعادة القوالب");
    }

    [RelayCommand]
    private void DeleteTemplate()
    {
        if (SelectedTemplate is not { } t || t.Id == "") { Ui.Info("اختر قالباً لحذفه أولاً."); return; }
        var message = t.Custom
            ? $"حذف القالب الخاص «{t.Name}» نهائياً؟\n\nسيختفي من قائمة القوالب فوراً ولن يمكن استعادته.\nالأنظمة التي أُنشئت منه وبياناتها لن تتأثر إطلاقاً."
            : t.Id.StartsWith("plugin:")
                ? $"حذف قالب الإضافة «{t.Name}»؟\n\nسيُخفى نهائياً من القوالب ولن يعود بعد إعادة التشغيل أو التحديث، وتبقى الإضافة نفسها كما هي.\nالأنظمة التي أُنشئت منه لن تتأثر."
                : $"«{t.Name}» قالب أساسي مرفق مع البرنامج.\n\nحذفه نهائي: سيختفي من القوالب ولن يعود بعد إعادة التشغيل أو التحديث، حتى تستعيده صراحة من زر «استعادة الأساسي المحذوف».\nالأنظمة التي أُنشئت منه وبياناتك لن تتأثر إطلاقاً.\n\nمتابعة الحذف النهائي؟";
        if (!Ui.Confirm(message, "حذف قالب نهائي", danger: true, yes: "حذف نهائي")) return;
        Ui.Run(() =>
        {
            if (t.Custom) P.DeleteTemplate(AppHost.S, t.Id["custom:".Length..]);
            else P.DeleteTemplate(AppHost.S, t.Id);
            RefreshSection();
            Ui.Info($"تم حذف القالب «{t.Name}» نهائياً.");
        }, "حذف القالب");
    }

    [RelayCommand]
    private void ImportBlock()
    {
        var f = Ui.OpenFile("كتلة هدهد|*.hhblock;*.json", "استيراد كتلة");
        if (f is null) return;
        Ui.Run(() => { var b = P.ImportBlockFile(AppHost.S, f); RefreshSection(); Ui.Info($"تم استيراد الكتلة «{b.Name}»."); }, "استيراد كتلة");
    }

    [RelayCommand]
    private void ExportBlock()
    {
        if (SelectedBlock is not { } b) return;
        var f = Ui.SaveFile("كتلة هدهد|*.hhblock", b.Name + ".hhblock");
        if (f is null) return;
        Ui.Run(() => { P.ExportBlockFile(AppHost.S, b.BlockId, f); Ui.Info("تم التصدير."); });
    }

    [RelayCommand]
    private void DeleteBlock()
    {
        if (SelectedBlock is not { } b || !Ui.Confirm($"حذف الكتلة «{b.Name}» من المكتبة؟", danger: true, yes: "حذف")) return;
        Ui.Run(() => { P.DeleteBlock(AppHost.S, b.BlockId); RefreshSection(); });
    }

    [RelayCommand]
    private void VerifyBackup()
    {
        if (SelectedBackup is not { } b) return;
        string? pw = b.Encrypted || IsEncrypted(b.Path) ? Ui.PromptPassword("نسخة مشفرة", "كلمة مرور النسخة:") : null;
        if ((b.Encrypted || IsEncrypted(b.Path)) && pw is null) return;
        _ = RunBusy(() => P.VerifyBackup(AppHost.S, b.Path, pw), v =>
        {
            if (v.Ok) Ui.Info($"النسخة سليمة.\nالنظام: {v.Manifest?.SystemName}\nالتاريخ: {v.Manifest?.CreatedAt}");
            else Ui.Error("النسخة غير سليمة:\n" + string.Join("\n", v.Problems));
            RefreshSection();
        }, "تحقق من نسخة");
    }

    [RelayCommand]
    private void RestoreBackup()
    {
        if (SelectedBackup is not { } b) return;
        if (P.Systems(AppHost.S).FirstOrDefault(x => x.SystemId == b.SystemId) is { } s) DoRestore(s.SystemId, s.Name, b.Path);
        else RestoreAsNewFrom(b.Path, b.SystemName);
    }

    [RelayCommand]
    private void RestoreAsNew()
    {
        var selected = Section == 3 ? SelectedBackup : null;
        var file = selected?.Path ?? Ui.OpenFile("نسخ هدهد ٣٦٠|*.zip;*.hhbak|كل الملفات|*.*", "اختيار نسخة احتياطية");
        if (file is null) return;
        RestoreAsNewFrom(file, selected?.SystemName ?? Path.GetFileNameWithoutExtension(file));
    }

    private void RestoreAsNewFrom(string file, string suggested)
    {
        var name = Ui.Prompt("استعادة كنظام جديد", "اسم النظام الجديد:", suggested + " (مستعاد)");
        if (string.IsNullOrWhiteSpace(name)) return;
        string? pw = null;
        if (IsEncrypted(file)) { pw = Ui.PromptPassword("نسخة مشفرة", "كلمة مرور النسخة:"); if (pw is null) return; }
        _ = RunBusy(() => P.RestoreAsNew(AppHost.S, file, name.Trim(), pw), i => { RefreshAll(); Ui.Info($"تمت استعادة «{i.Name}» كنظام مستقل."); }, "استعادة كنظام جديد");
    }

    /// <summary>Phase 3 backup trust card data: last verified backup time/size/status for the selected
    /// system (or the most recent backup overall), with a quiet warning when older than 48 hours.</summary>
    private void RefreshBackupTrust()
    {
        var systemId = SelectedBackup?.SystemId;
        var last = Backups.Where(b => systemId is null || b.SystemId == systemId)
            .OrderByDescending(b => b.CreatedAt).FirstOrDefault()
            ?? Backups.OrderByDescending(b => b.CreatedAt).FirstOrDefault();
        if (last is null)
        {
            BackupTrustText = "آخر نسخة سليمة: لا توجد نسخ احتياطية بعد.";
            BackupTrustWarning = "⚠ لم تُؤخذ أي نسخة احتياطية بعد — خذ نسخة الآن لحماية بياناتك.";
            return;
        }
        var status = string.IsNullOrWhiteSpace(last.VerifiedStatus) ? "غير موثّقة بعد — اضغط «تحقق من النسخة»" : last.VerifiedStatus;
        BackupTrustText = $"آخر نسخة سليمة: {last.CreatedAt:yyyy/MM/dd HH:mm} · الحجم {Ui.Size(last.Size)} · حالة التحقق: {status}";
        BackupTrustWarning = DateTime.Now - last.CreatedAt > TimeSpan.FromHours(48)
            ? "⚠ مرّ أكثر من 48 ساعة دون نسخة احتياطية جديدة لهذا النظام."
            : "";
    }

    /// <summary>System targeted by the trust-card buttons: the selected backup's system, else the first system card.</summary>
    private SystemCardViewModel? TrustTargetCard() =>
        SelectedBackup is { } b ? Systems.FirstOrDefault(c => c.Id == b.SystemId) ?? Systems.FirstOrDefault() : Systems.FirstOrDefault();

    [RelayCommand]
    private void BackupNowForTrust()
    {
        var card = TrustTargetCard();
        if (card is null) { Ui.Error("اختر نظاماً من قسم «الأنظمة» أولاً ثم خذ نسخة احتياطية منه."); return; }
        BackupNow(card);
    }

    [RelayCommand]
    private void RestoreFromBackupFile()
    {
        var file = Ui.OpenFile("نسخ هدهد ٣٦٠|*.zip;*.hhbak|كل الملفات|*.*", "استعادة من نسخة احتياطية...");
        if (file is null) return;
        var card = TrustTargetCard();
        if (card is null) { Ui.Error("حدّد نظاماً من قسم «الأنظمة» أو نسخة من الجدول أولاً لمعرفة النظام المستهدف."); return; }
        DoRestore(card.Id, card.Name, file);
    }

    [RelayCommand]
    private void BackupToExternalFolder()
    {
        var folder = Ui.PickFolder("اختيار مجلد النسخ الخارجي (USB / قرص آخر)");
        if (folder is null) return;
        _externalBackupFolder = folder;
        ExternalBackupFolderText = $"مجلد النسخ الخارجي الحالي: {folder} — ستُحفظ النسخ الاحتياطية اليدوية التالية هناك.";
        var card = TrustTargetCard();
        if (card is null) { Ui.Info("تم حفظ مجلد النسخ الخارجي. اختر نظاماً لاحقاً واضغط «نسخ احتياطي الآن».", "مجلد النسخ الخارجي"); return; }
        BackupNow(card);
    }

    [RelayCommand] private void OpenBackupFolder() => Ui.OpenWithShell(SelectedBackup is { } b ? Path.GetDirectoryName(b.Path)! : AppHost.Paths.Backups);

    [RelayCommand]
    private void InstallPlugin()
    {
        var f = Ui.OpenFile("بيان إضافة|*.json;*.hhplugin", "تثبيت إضافة");
        if (f is null) return;
        Ui.Run(() =>
        {
            var p = P.InstallPlugin(AppHost.S, f);
            RefreshSection();
            Ui.Info($"تم تثبيت الإضافة «{p.Name}» ({p.Version}).\nالحالة: {p.SignatureStatus}" + (p.CodeSha256 is null ? "\nإضافة وصفية: لا يتم تحميل أي كود." : "\nتحتوي كوداً برمجياً وهو محظور الآن. للسماح به اختر «السماح بالكود معزولاً»."));
        }, "تثبيت إضافة");
    }

    [RelayCommand]
    private void TogglePluginCode()
    {
        if (SelectedPlugin is not { } p) return;
        if (p.CodeSha256 is null) { Ui.Info("هذه الإضافة وصفية ولا تحتوي على كود."); return; }
        var allow = p.CodeTrust != Data.Platform.PluginTrust.Isolated;
        if (allow && !Ui.Confirm($"السماح بتشغيل كود الإضافة «{p.Name}»؟\n\nسيعمل الكود في عملية منفصلة دون وصول إلى قواعد البيانات أو الجلسات، مع مهلة وحد للذاكرة، لكنه يعمل بصلاحيات مستخدم Windows الحالي على الملفات. اسمح فقط بإضافة من مصدر تثق به.\nبصمة SHA-256: {p.CodeSha256}", "كود إضافة", danger: true, yes: "السماح معزولاً")) return;
        Ui.Run(() => { if (!allow) P.PluginRuntime.Stop(p.Id); P.SetPluginCodeTrust(AppHost.S, p.Id, allow); RefreshSection(); });
    }

    [RelayCommand] private void TogglePlugin() { if (SelectedPlugin is { } p) Ui.Run(() => { P.SetPluginEnabled(AppHost.S, p.Id, !p.Enabled); RefreshSection(); }); }
    [RelayCommand]
    private void RemovePlugin()
    {
        if (SelectedPlugin is not { } p || !Ui.Confirm($"إزالة الإضافة «{p.Name}»؟", danger: true, yes: "إزالة")) return;
        Ui.Run(() => { P.RemovePlugin(AppHost.S, p.Id); RefreshSection(); });
    }

    [RelayCommand]
    private void MarkAllRead()
    {
        Ui.Run(() => { foreach (var n in Notifications.Where(n => !n.IsRead).ToList()) P.MarkPlatformNotification(AppHost.S, n.Id, true); RefreshNotifications(); });
    }

    [RelayCommand]
    private void ArchiveNotification(PlatformNotification? n) { if (n is not null) Ui.Run(() => { P.MarkPlatformNotification(AppHost.S, n.Id, true, archive: true); RefreshNotifications(); }); }

    [RelayCommand] private void OpenDataFolder() => Ui.OpenWithShell(AppHost.Paths.Root);
    [RelayCommand] private void OpenLogsFolder() => Ui.OpenWithShell(AppHost.Paths.Logs);

    /// <summary>Called by the Manager timer: automatic backups that are due.</summary>
    public async Task RunAutoBackupsAsync()
    {
        var session = AppHost.S;
        var done = await Task.Run(() =>
        {
            var owner = _appJobOwner;
            if (!P.Jobs.TryAcquire(Engines.Platform.LocalAgent.BackupJob, owner, TimeSpan.FromMinutes(30))) return []; // the local agent is backing up
            var started = DateTime.UtcNow;
            try
            {
                var r = P.RunDueAutoBackups(session);
                if (r.Count > 0) P.Jobs.LogRun(Engines.Platform.LocalAgent.BackupJob, null, owner, "نجاح", "نسخ: " + string.Join("، ", r), started);
                return r;
            }
            catch (Core.Common.HudHudException ex)
            {
                P.LogEvent("Error", "نسخ تلقائي", ex.Message, null);
                P.Jobs.LogRun(Engines.Platform.LocalAgent.BackupJob, null, owner, "فشل", ex.Message, started);
                return [];
            }
            finally { P.Jobs.Release(Engines.Platform.LocalAgent.BackupJob, owner); }
        });
        if (done.Count > 0 && ReferenceEquals(AppHost.Session, session)) { RefreshSystems(); RefreshNotifications(); Status = $"تم النسخ الاحتياطي التلقائي: {string.Join("، ", done)}"; }
    }
    private readonly string _appJobOwner = Engines.Platform.JobCoordinator.NewOwner("app");

    /// <summary>Plain backups are ZIP archives ("PK" signature); encrypted ones are AES-GCM blobs.</summary>
    private static bool IsEncrypted(string file)
    {
        using var f = File.OpenRead(file);
        Span<byte> sig = stackalloc byte[2];
        return f.Read(sig) < 2 || sig[0] != (byte)'P' || sig[1] != (byte)'K';
    }

    private static async Task RunBusy<T>(Func<T> work, Action<T> then, string context)
    {
        var session = AppHost.S;
        var r = await Ui.Busy(work, context);
        if (r is not null && ReferenceEquals(AppHost.Session, session)) Ui.Run(() => then(r), context);
    }
}

/// <summary>Platform display mode (Phase 2): the four first-class modes; Custom is reserved for saved appearance profiles.</summary>
public enum ThemeMode
{
    /// <summary>Dark charcoal/gold platform identity.</summary>
    Dark,
    /// <summary>Light platform identity.</summary>
    Light,
    /// <summary>Windows-style high-contrast dark palette.</summary>
    HighContrastDark,
    /// <summary>Warm low-blue palette derived from the light identity.</summary>
    EyeComfort,
    /// <summary>A user appearance profile (see AppearanceWindow) — not a platform toggle.</summary>
    Custom
}
