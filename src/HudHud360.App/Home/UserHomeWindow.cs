using HudHud360.Core.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.Domain.Platform;
using HudHud360.Engines.System;
using HudHud360.Core.Common;

namespace HudHud360.App.Home;

/// <summary>Only systems assigned to this account. No administrative controls, even hidden ones.</summary>
public sealed class UserHomeWindow : HhWindow
{
    private readonly WrapPanel _systems = new();
    private readonly StackPanel _recent = new();
    private readonly StackPanel _notes = new();
    private readonly TextBox _search = new() { Padding = new Thickness(10, 7, 10, 7) };
    private readonly TextBlock _status = Ui.Text("جارٍ تحميل أنظمتك…", 13, muted: true, wrap: true);
    private readonly TextBlock _empty = Ui.Text("", 15, true, wrap: true);
    private readonly Border _placeholder;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _accessBoundary = new();
    private bool _ready, _refreshing, _loadedCards;

    public UserHomeWindow() : base($"{Brand.Name} — أنظمتي", 1180, 760)
    {
        MinWidth = 510;
        MinHeight = 390;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var me = AppHost.S;
        var welcome = Ui.Text($"مرحباً، {me.DisplayName}", 13, muted: true);
        welcome.TextWrapping = TextWrapping.Wrap;
        welcome.ToolTip = me.DisplayName;
        var header = new DockPanel { Margin = new Thickness(18, 12, 18, 10) };
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children =
        {
            Ui.Btn("🧠  ذكاء هدهد ٣٦٠", OpenAi, "Hh.PrimaryButton"),
            Ui.Btn("⎋ تسجيل الخروج", () => PlatformShell.SignOut(), "Hh.GhostButton")
        }};
        DockPanel.SetDock(actions, Dock.Right);
        var logo = Ui.BrandMark(42);
        logo.Margin = new Thickness(0, 0, 10, 0);
        header.Children.Add(actions);
        header.Children.Add(logo);
        welcome.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(welcome);

        Hint.SetText(_search, "ابحث بالاسم أو الوصف…");
        AutomationProperties.SetName(_search, "البحث في أنظمتي بالاسم أو الوصف");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var reset = Ui.Btn("مسح", _search.Clear, "Hh.GhostButton");
        reset.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(reset, "مسح البحث");
        _search.TextChanged += (_, _) =>
        {
            reset.Visibility = _search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _debounce.Stop();
            _debounce.Start();
        };
        _debounce.Tick += (_, _) => { _debounce.Stop(); FilterCards(); _scroll.ScrollToTop(); };
        _accessBoundary.Tick += (_, _) => { _accessBoundary.Stop(); Refresh(); };
        var tools = new DockPanel();
        var refresh = Ui.Btn("⟳  تحديث", Refresh);
        DockPanel.SetDock(refresh, Dock.Right);
        DockPanel.SetDock(reset, Dock.Right);
        tools.Children.Add(refresh);
        tools.Children.Add(reset);
        tools.Children.Add(_search);
        var section = new DockPanel { Margin = new Thickness(2, 0, 2, 5) };
        var title = Ui.Text("أنظمتي", 21, true);
        title.Margin = new Thickness(0, 0, 16, 0);
        section.Children.Add(title);
        section.Children.Add(_status);
        var toolbar = Ui.Col(section, tools);
        toolbar.Margin = new Thickness(18, 6, 18, 6);

        var skeleton = new Border { Height = 16, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 8, 0, 8) };
        skeleton.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
        _placeholder = Ui.Card(Ui.Col(_empty, skeleton));
        _placeholder.Padding = new Thickness(18, 24, 18, 24);
        var main = Ui.Col(_placeholder, _systems);
        _systems.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            foreach (Border card in _systems.Children) card.Width = TileWidth(e.NewSize.Width);
        };

        var acc = AppHost.Platform.Security.Me(me);
        var side = Ui.Col(
            Ui.Card(Ui.Col(Heading("حسابي"),
                Ui.Text($"اسم المستخدم: {acc.UserName}", 13, wrap: true),
                Ui.Text($"الاسم: {acc.DisplayName}", 13, wrap: true),
                Ui.Text(acc.LastLoginAt is { } l ? $"آخر دخول: {l.ToLocalTime():yyyy/MM/dd HH:mm}" : "", 12, muted: true, wrap: true),
                Ui.Btn("🔑 تغيير كلمة المرور", ChangePassword, "Hh.GhostButton"))),
            Ui.Card(Ui.Col(Heading("آخر الأنظمة المفتوحة"), _recent)),
            Ui.Card(Ui.Col(Heading("الإشعارات"), _notes)));
        var body = new Grid { Margin = new Thickness(14, 0, 14, 14) };
        body.ColumnDefinitions.Add(new ColumnDefinition());
        var rail = new ColumnDefinition();
        body.ColumnDefinitions.Add(rail);
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(main);
        body.Children.Add(side);
        void ArrangeColumns()
        {
            var narrow = ActualWidth < 900;
            rail.Width = new GridLength(narrow ? 0 : 300);
            Grid.SetColumn(side, narrow ? 0 : 1);
            Grid.SetRow(side, narrow ? 1 : 0);
            actions.MaxWidth = ActualWidth < 620 ? 168 : 380;
        }
        SizeChanged += (_, _) => ArrangeColumns();
        ArrangeColumns();
        _scroll.Content = body;
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(toolbar);
        root.Children.Add(_scroll);
        Content = root;
        Loaded += async (_, _) =>
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (!IsLoaded) return;
            skeleton.Visibility = Visibility.Collapsed;
            _ready = true;
            AppHost.Platform.Security.AccessChanged += AccessChanged;
            Refresh();
        };
        Activated += (_, _) => { if (_ready) Refresh(); };
        Closed += (_, _) =>
        {
            _ready = false;
            _debounce.Stop(); _accessBoundary.Stop();
            AppHost.Platform.Security.AccessChanged -= AccessChanged;
        };
    }

    // Set card widths, not WrapPanel.ItemWidth: collapsed search results must take zero space.
    private static double TileWidth(double width) => width < 14 ? 300 : Math.Floor((width - 1) / Math.Max(1, Math.Floor(width / 307))) - 12;

    private static TextBlock Heading(string text)
    {
        var heading = Ui.Text(text, 16, true, wrap: true);
        heading.Margin = new Thickness(0, 0, 0, 8);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Hh.PrimaryText");
        return heading;
    }

    private void AccessChanged(Engines.Security.AccessChange change)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_ready && AppHost.Session?.AccountId == change.AccountId) Refresh();
        });
    }

    private void ClearCards()
    {
        _loadedCards = false;
        _systems.Children.Clear(); _recent.Children.Clear(); _notes.Children.Clear();
        _placeholder.Visibility = Visibility.Visible;
    }

    // Re-read assignments on activation, access changes, validity boundaries and explicit refresh.
    // Clear before reading so a failed permission check never leaves the old results on screen.
    private void Refresh()
    {
        if (!_ready || _refreshing) return;
        _refreshing = true;
        _debounce.Stop(); _accessBoundary.Stop();
        ClearCards();
        try
        {
            Ui.Run(() =>
            {
                var s = AppHost.S;
                var platform = AppHost.Platform;
                var mine = platform.Security.AssignmentsOf(s, s.AccountId).ToDictionary(a => a.SystemId);
                var list = platform.Systems(s);
                var recent = platform.Recent(s, 6);
                var notes = platform.PlatformNotifications(s).Take(20).ToList();
                var now = DateTime.UtcNow;
                var next = mine.Values.SelectMany(a => new[] { a.ValidFrom, a.ValidTo })
                    .Where(d => d.HasValue && d.Value.ToUniversalTime() > now).Min();
                if (next is { } boundary)
                {
                    _accessBoundary.Interval = TimeSpan.FromMilliseconds(Math.Min(int.MaxValue, (boundary.ToUniversalTime() - now).TotalMilliseconds + 100));
                    _accessBoundary.Start();
                }
                foreach (var info in list) _systems.Children.Add(SystemCard(info, mine.GetValueOrDefault(info.SystemId)));
                var visible = list.Select(i => i.SystemId).ToHashSet();
                foreach (var info in recent.Where(i => visible.Contains(i.SystemId)))
                {
                    var b = Ui.Btn("▸ " + info.Name, () => OpenSystem(info.SystemId), "Hh.GhostButton", info.Name);
                    b.Content = new TextBlock { Text = "▸ " + info.Name, TextWrapping = TextWrapping.Wrap };
                    AutomationProperties.SetName(b, "فتح " + info.Name);
                    _recent.Children.Add(b);
                }
                if (_recent.Children.Count == 0) _recent.Children.Add(Ui.Text("لم تفتح أي نظام بعد.", 13, muted: true));
                foreach (var n in notes)
                {
                    var item = Ui.Col(Ui.Text(n.Title, 14, bold: !n.IsRead, wrap: true),
                        Ui.Text($"{(n.IsRead ? "مقروء" : "غير مقروء")} • {n.At:yyyy/MM/dd HH:mm}", 12, muted: true, wrap: true),
                        Ui.Text(n.Body ?? "", 13, muted: true, wrap: true));
                    item.Margin = new Thickness(0, 0, 0, 12);
                    _notes.Children.Add(item);
                }
                if (_notes.Children.Count == 0) _notes.Children.Add(Ui.Text("لا توجد إشعارات.", 13, muted: true));
                _loadedCards = true;
                FilterCards();
            }, "تحديث أنظمتي");
        }
        finally
        {
            if (!_loadedCards)
            {
                ClearCards();
                _status.Text = "تعذّر تحديث الأنظمة.";
                _empty.Text = "اضغط «تحديث» لإعادة المحاولة.";
            }
            _refreshing = false;
        }
    }

    // Search only changes visibility; no directory scans, logo decoding, or service calls while typing.
    private void FilterCards()
    {
        if (!_loadedCards) return;
        var query = CaptionSearch.Key(_search.Text);
        var count = 0;
        foreach (Border card in _systems.Children)
        {
            if (card.Tag is not SystemInfo info) continue;
            var match = query.Length == 0 || CaptionSearch.Matches(info.Name, query)
                || CaptionSearch.Matches(info.Description, query);
            card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) count++;
        }
        _status.Text = $"النتائج: {count} من {_systems.Children.Count}";
        _empty.Text = _systems.Children.Count == 0
            ? "لا توجد أنظمة مخصصة لحسابك حالياً. تواصل مع مدير المنصة لمنحك الوصول."
            : "لا توجد نتائج مطابقة. جرّب اسماً آخر أو امسح البحث.";
        _placeholder.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border SystemCard(SystemInfo info, Domain.Security.SystemAssignment? assignment)
    {
        var logo = Ui.LoadFile(new SystemPaths(info.StoragePath).Logo);
        var symbol = string.IsNullOrWhiteSpace(info.Icon) ? (info.Name.Length > 0 ? info.Name[..1] : "▦") : info.Icon;
        var icon = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 0),
            BorderThickness = new Thickness(2), BorderBrush = ThemeService.Brush(info.Color, Colors.Goldenrod),
            Child = logo is not null ? new Image { Source = logo, Stretch = Stretch.Uniform } :
                new TextBlock { Text = symbol, FontSize = 21, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        icon.SetResourceReference(Border.BackgroundProperty, "Hh.Surface2");
        var status = assignment?.ValidTo is { } to ? $"متاح حتى {to.ToLocalTime():yyyy/MM/dd}" : "متاح";
        var heading = new DockPanel();
        heading.Children.Add(icon);
        heading.Children.Add(Ui.Col(Ui.Text(info.Name, 16, true, wrap: true), Ui.Text(status, 13, muted: true, wrap: true)));
        var open = Ui.Btn("فتح", () => OpenSystem(info.SystemId), "Hh.PrimaryButton");
        AutomationProperties.SetName(open, "فتح " + info.Name);
        open.Margin = new Thickness(0, 10, 0, 0);
        var description = Ui.Text(string.IsNullOrWhiteSpace(info.Description) ? "بدون وصف" : info.Description!, 13, muted: true, wrap: true);
        description.Margin = new Thickness(0, 10, 0, 0);
        description.TextWrapping = TextWrapping.Wrap;
        description.MinHeight = 42;
        description.ToolTip = info.Description;
        var card = Ui.Card(Ui.Col(heading, description, open), new Thickness(6));
        card.Width = TileWidth(_systems.ActualWidth);
        card.Tag = info;
        card.MouseLeftButtonUp += (_, e) => { if (e.ClickCount == 2) OpenSystem(info.SystemId); };
        AutomationProperties.SetName(card, $"{info.Name}، {status}");
        return card;
    }

    private void OpenSystem(string systemId) => Ui.Run(() =>
    {
        // Acquire may reuse an open session. Never authorize a launch from a search snapshot.
        if (!AppHost.Platform.Systems(AppHost.S).Any(i => i.SystemId == systemId))
        {
            Refresh();
            Ui.Error("لم يعد هذا النظام متاحاً لحسابك.");
            return;
        }
        var session = SystemSessions.Acquire(systemId);
        if (session is null) { Refresh(); return; }
        try { new Runtime.RuntimeWindow(session).Show(); }
        finally { SystemSessions.Release(session); }
        Refresh();
    }, "فتح نظام");

    private void ChangePassword()
    {
        var d = new FormDialog("تغيير كلمة المرور", 460);
        var cur = d.Add("كلمة المرور الحالية", new PasswordBox());
        var p1 = d.Add("كلمة المرور الجديدة", new PasswordBox());
        var p2 = d.Add("تأكيد كلمة المرور", new PasswordBox());
        var policy = AppHost.Platform.Security.Policy;
        d.Validate = () => p1.Password != p2.Password ? "كلمتا المرور غير متطابقتين." : global::HudHud360.Security.PasswordHasher.CheckPolicy(p1.Password, policy.MinPasswordLength, policy.PasswordStrength, AppHost.S.UserName).FirstOrDefault();
        if (d.ShowDialog() != true) return;
        Ui.Run(() => { AppHost.Platform.Security.ChangeOwnPassword(AppHost.S, cur.Password, p1.Password); Ui.Info("تم تغيير كلمة المرور."); }, "تغيير كلمة المرور");
    }

    private void OpenAi()
    {
        var existing = System.Windows.Application.Current.Windows.OfType<Ai.AiAssistantWindow>().FirstOrDefault();
        if (existing is not null) { existing.Activate(); return; }
        Ui.Run(() => new Ai.AiAssistantWindow(systemId: "") { Owner = this }.Show(), "ذكاء هدهد ٣٦٠");
    }
}
