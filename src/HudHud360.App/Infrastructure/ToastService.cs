using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HudHud360.App.Infrastructure;

/// <summary>Semantic toast kinds (colour always paired with an icon + label, never colour alone).</summary>
public enum ToastKind { Success, Info, Warning, Error }

/// <summary>
/// Unified non-blocking notifications (Phase 2): bottom-left of the active window (the trailing visual
/// edge in RTL), at most 3 visible per window, thin progress bar for auto-dismiss (3.5s success/info,
/// 6s when an action such as Undo is attached, errors stay until dismissed). Hovering a toast pauses
/// its timer. Colours come exclusively from Hud.Txt.* design tokens, so contrast holds in every mode
/// including high contrast. Errors that demand acknowledgment still use modal Ui.Error — this service
/// is for confirmations and reversible actions, with optional Undo for soft-delete style operations.
/// </summary>
public static class Toasts
{
    private const int MaxVisible = 3;
    private static readonly TimeSpan PlainDuration = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan ActionDuration = TimeSpan.FromSeconds(6);

    private sealed class HostState
    {
        public readonly List<Popup> Visible = [];
        public readonly Dictionary<Popup, Action> Layouts = [];
        public readonly Queue<(ToastKind Kind, string Message, string? Title, Action? Undo, string? UndoText)> Pending = new();
        public bool Hooked;
        public void RelayoutAll() { foreach (var layout in Layouts.Values.ToList()) layout(); }
    }

    private static readonly ConditionalWeakTable<Window, HostState> Hosts = new();

    /// <summary>Shows a success confirmation (used for "تم الحفظ", "تم النسخ", exports...).</summary>
    public static void Success(string message, string? title = null) => Show(ToastKind.Success, message, title);

    /// <summary>Shows a neutral information toast.</summary>
    public static void Info(string message, string? title = null) => Show(ToastKind.Info, message, title);

    /// <summary>Shows a warning toast (auto-dismisses; use Ui.Error modal when acknowledgment is required).</summary>
    public static void Warning(string message, string? title = null) => Show(ToastKind.Warning, message, title);

    /// <summary>Shows a persistent error toast (stays until closed or clicked; pair with logging).</summary>
    public static void Error(string message, string? title = null) => Show(ToastKind.Error, message, title);

    /// <summary>Shows a toast with an Undo action (reversible operations: soft deletes, discards, moves).</summary>
    public static void WithUndo(string message, Action undo, string? title = null, string undoText = "تراجع")
        => Show(ToastKind.Success, message, title, undo, undoText);

    /// <summary>Core entry point. Resolves the active window; silently no-ops when none exists (headless/tests).</summary>
    public static void Show(ToastKind kind, string message, string? title = null, Action? undo = null, string? undoText = null)
    {
        var owner = Ui.ActiveWindow;
        if (owner is null) return;
        var host = Hosts.GetOrCreateValue(owner);
        if (!host.Hooked)
        {
            host.Hooked = true;
            owner.Closed += (_, _) => { foreach (var p in host.Visible.ToList()) p.IsOpen = false; host.Visible.Clear(); host.Layouts.Clear(); host.Pending.Clear(); };
            owner.SizeChanged += (_, _) => host.RelayoutAll();
        }
        if (owner.Dispatcher.CheckAccess()) Enqueue(owner, host, (kind, message, title, undo, undoText));
        else owner.Dispatcher.BeginInvoke(() => Enqueue(owner, host, (kind, message, title, undo, undoText)));
    }

    private static void Enqueue(Window owner, HostState host, (ToastKind Kind, string Message, string? Title, Action? Undo, string? UndoText) item)
    {
        if (host.Visible.Count >= MaxVisible) { host.Pending.Enqueue(item); return; }
        ShowNow(owner, host, item);
    }

    private static void ShowNow(Window owner, HostState host, (ToastKind Kind, string Message, string? Title, Action? Undo, string? UndoText) item)
    {
        var (kind, message, title, undo, undoText) = item;
        var (icon, brushKey, defaultTitle) = kind switch
        {
            ToastKind.Success => ("check", DesignTokens.Success, "تم"),
            ToastKind.Warning => ("alert-triangle", DesignTokens.Warning, "تنبيه"),
            ToastKind.Error => ("x", DesignTokens.Danger, "خطأ"),
            _ => ("info-circle", DesignTokens.Info, "معلومة")
        };

        var closeBtn = new Button { Content = "✕", ToolTip = "إغلاق التنبيه", Margin = new Thickness(0, -2, -4, 0) };
        if (Application.Current.TryFindResource("Hh.IconButton") is Style iconStyle) closeBtn.Style = iconStyle;
        var headRow = new StackPanel { Orientation = Orientation.Horizontal };
        headRow.Children.Add(UiKit.Icon(icon, 18, brushKey));
        var titleBlock = new TextBlock { Text = title ?? defaultTitle, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        headRow.Children.Add(titleBlock);
        var body = new StackPanel();
        body.Children.Add(headRow);
        var msg = Ui.Text(message, 13, wrap: true);
        msg.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(msg);

        Button? undoBtn = null;
        if (undo is not null)
        {
            undoBtn = Ui.Btn(undoText ?? "تراجع", () =>
            {
                try { undo(); } catch (Exception ex) { AppHost.Log("Toast").LogWarning(ex, "فشل تنفيذ تراجع الإشعار"); }
                Success("تم التراجع عن الإجراء.");
            }, DesignTokens.BtnSecondary);
            undoBtn.Padding = new Thickness(10, 3, 10, 3);
            undoBtn.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(undoBtn);
        }

        var row = new DockPanel();
        DockPanel.SetDock(closeBtn, Dock.Left);
        row.Children.Add(closeBtn);
        row.Children.Add(body);

        var barTrack = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 8, 0, 0) };
        barTrack.SetResourceReference(Border.BackgroundProperty, DesignTokens.BgElevated);
        var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        bar.SetResourceReference(Border.BackgroundProperty, brushKey);
        barTrack.Child = bar;

        var cardBody = new StackPanel();
        cardBody.Children.Add(row);
        if (kind != ToastKind.Error) cardBody.Children.Add(barTrack);
        var card = new Border { Child = cardBody, MinWidth = 260, MaxWidth = 380, Padding = new Thickness(12, 10, 12, 10) };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Hh.CardElevated");

        var popup = new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = card
        };
        host.Visible.Add(popup);

        var duration = kind == ToastKind.Error ? Timeout.InfiniteTimeSpan : undo is not null ? ActionDuration : PlainDuration;
        var elapsed = TimeSpan.Zero;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        void Layout()
        {
            var index = host.Visible.IndexOf(popup);
            if (index < 0) return;
            var h = card.ActualHeight > 0 ? card.ActualHeight : 90;
            popup.HorizontalOffset = 16; // bottom-left = trailing visual edge in RTL
            popup.VerticalOffset = Math.Max(0, owner.ActualHeight - (index + 1) * (h + 8) - 8);
        }
        host.Layouts[popup] = Layout;
        void Dismiss()
        {
            timer.Stop();
            popup.IsOpen = false;
            host.Visible.Remove(popup);
            host.Layouts.Remove(popup);
            host.RelayoutAll();
            if (host.Pending.Count > 0 && host.Visible.Count < MaxVisible)
                ShowNow(owner, host, host.Pending.Dequeue());
        }
        timer.Tick += (_, _) =>
        {
            elapsed += timer.Interval;
            var frac = duration == Timeout.InfiniteTimeSpan ? 1 : Math.Max(0, 1 - elapsed / duration);
            bar.Width = Math.Max(0, card.ActualWidth - 24) * frac;
            if (frac <= 0) Dismiss();
        };
        card.MouseEnter += (_, _) => timer.Stop();          // hover pauses the countdown
        card.MouseLeave += (_, _) => { if (popup.IsOpen) timer.Start(); };
        card.MouseLeftButtonDown += (_, e) => { if (kind == ToastKind.Error && e.OriginalSource != undoBtn) Dismiss(); };
        closeBtn.Click += (_, _) => Dismiss();
        popup.Closed += (_, _) => { timer.Stop(); if (host.Visible.Remove(popup)) { host.Layouts.Remove(popup); host.RelayoutAll(); } };
        card.Loaded += (_, _) =>
        {
            Layout();
            try { HudMotion.FadeIn(card, 180); } catch (Exception) { }
            if (!popup.IsOpen) popup.IsOpen = true;
            if (duration != Timeout.InfiniteTimeSpan) timer.Start();
            bar.Width = Math.Max(0, card.ActualWidth - 24);
        };
    }
}
