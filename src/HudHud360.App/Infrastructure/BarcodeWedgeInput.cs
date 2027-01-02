using System.Windows;
using System.Windows.Input;
using HudHud360.Engines.Inventory;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Feeds keyboard text input into a <see cref="BarcodeWedgeListener"/>: characters via PreviewTextInput and
/// the terminator via Enter. When a scanner-speed burst is confirmed, the callback receives the code; if it
/// returns true the Enter is marked handled so it does not also activate the focused control.
/// Human typing is never swallowed — detection only happens retroactively at the terminating Enter.
/// </summary>
public static class BarcodeWedgeInput
{
    public static void Attach(UIElement host, Func<string, bool> onScan)
    {
        var listener = new BarcodeWedgeListener();
        host.PreviewTextInput += (_, e) =>
        {
            var now = Environment.TickCount64;
            foreach (var ch in e.Text) listener.Feed(ch, now);
        };
        host.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var code = listener.Feed('\n', Environment.TickCount64);
            if (code is not null && onScan(code)) e.Handled = true;
        };
    }
}
