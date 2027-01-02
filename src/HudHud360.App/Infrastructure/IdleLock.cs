using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HudHud360.Core.Common;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Idle auto-lock (Phase 4): when the machine has been idle for the system's configured
/// <c>IdleLockMinutes</c> (0 = off), a password overlay locks the app WITHOUT closing any window —
/// open forms, drafts and navigation state all survive; unlocking re-verifies the signed-in user's
/// password (<c>Users.VerifyPassword</c>, audited) and resumes exactly where the user left off.
/// Coexists with the engine idle-logout (<c>IdleLogoutMinutes</c>): locking is reversible, logout is not.
/// Idle time comes from Win32 <c>GetLastInputInfo</c> (keyboard/mouse), polled on the UI thread.
/// </summary>
public sealed class IdleLockService
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _overlayOpen;

    public void Start()
    {
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_overlayOpen) return;
        try
        {
            foreach (var session in SystemSessions.ActiveSessions())
            {
                var minutes = session.Sys.Context.Design.Settings.IdleLockMinutes;
                if (minutes <= 0) continue;
                if (GetIdleMilliseconds() < minutes * 60_000L) continue;
                Lock(session);
                return; // one lock at a time; after unlocking, idle resets naturally
            }
        }
        catch (Exception) { /* idle-lock must never crash the app; next tick retries */ }
    }

    private void Lock(SystemSession session)
    {
        _overlayOpen = true;
        try
        {
            // Closing the overlay any way other than a successful unlock re-locks immediately.
            while (!new IdleLockWindow(session).ShowDialogSafe())
            {
            }
        }
        finally { _overlayOpen = false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint CbSize;
        public uint DwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    /// <summary>Milliseconds since the last keyboard/mouse input (TickCount arithmetic is wrap-safe).</summary>
    internal static long GetIdleMilliseconds()
    {
        var info = new LastInputInfo { CbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked(Environment.TickCount - (int)info.DwTime);
    }
}

/// <summary>Password overlay shown by the idle lock. Returns success only after a verified unlock.</summary>
public sealed class IdleLockWindow : HhWindow
{
    private readonly SystemSession _session;
    private readonly PasswordBox _password = new();
    private readonly TextBlock _error;

    public IdleLockWindow(SystemSession session) : base("جلسة مقفلة", 440, 340, true)
    {
        _session = session;
        var icon = new HudIcon { IconKey = "lock", IconSize = 24, HorizontalAlignment = HorizontalAlignment.Center };
        icon.SetResourceReference(Control.ForegroundProperty, "Hh.Primary");
        var title = Ui.Text("الجلسة مقفلة تلقائياً", 18, bold: true);
        title.TextAlignment = TextAlignment.Center;
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var who = Ui.Text($"المستخدم: {session.User.UserName}", 13, muted: true);
        who.TextAlignment = TextAlignment.Center;
        who.HorizontalAlignment = HorizontalAlignment.Center;
        var note = Ui.Text("كل النوافذ المفتوحة ومسودات الإدخال محفوظة كما هي.\nأدخل كلمة المرور للمتابعة بأمان.", 12.5, muted: true, wrap: true);
        note.TextAlignment = TextAlignment.Center;
        note.HorizontalAlignment = HorizontalAlignment.Center;
        _password.Margin = new Thickness(40, 6, 40, 2);
        AutomationProperties.SetName(_password, "كلمة المرور لفتح القفل");
        _error = Ui.Text("", 12.5);
        _error.Visibility = Visibility.Collapsed;
        _error.TextAlignment = TextAlignment.Center;
        _error.SetResourceReference(TextBlock.ForegroundProperty, "Hh.Danger");
        var unlock = Ui.Btn("فتح القفل", TryUnlock, "Hh.PrimaryButton");
        unlock.HorizontalAlignment = HorizontalAlignment.Center;
        unlock.MinWidth = 150;
        AutomationProperties.SetName(unlock, "فتح قفل الجلسة");
        _password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; TryUnlock(); } };
        var stack = new StackPanel { Margin = new Thickness(18), VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(title);
        stack.Children.Add(who);
        stack.Children.Add(note);
        stack.Children.Add(_password);
        stack.Children.Add(_error);
        stack.Children.Add(unlock);
        Content = stack;
        Loaded += (_, _) => _password.Focus();
    }

    /// <summary>True only when the overlay ended with a verified password (DialogResult semantics without the property pitfalls).</summary>
    internal bool ShowDialogSafe() => ShowDialog() == true;

    private void TryUnlock()
    {
        bool ok = false;
        var pwd = _password.Password;
        try
        {
            // App sessions are platform-issued profiles whose system-side hash is a sentinel by design;
            // the real credential is the platform account password (Reauthenticate also enforces lockout).
            if (AppHost.Session is { } platformSession)
            {
                try { AppHost.Platform.Security.Reauthenticate(platformSession, pwd); ok = true; }
                catch (HudHudException) { ok = false; }
            }
            if (!ok) ok = _session.Sys.Users.VerifyPassword(_session.User, pwd);
        }
        catch (Exception) { ok = false; }
        if (ok)
        {
            DialogResult = true;
            return;
        }
        _error.Text = "كلمة المرور غير صحيحة — حاول مرة أخرى.";
        _error.Visibility = Visibility.Visible;
        _password.Clear();
        _password.Focus();
    }
}
