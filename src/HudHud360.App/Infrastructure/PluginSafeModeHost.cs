using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HudHud360.Core.Common;
using HudHud360.Domain.Platform;
using HudHud360.Engines.Platform;
using HudHud360.Engines.Security;

namespace HudHud360.App.Infrastructure;

/// <summary>
/// Plugin Safe Mode host wiring (Phase 4 §7): at each admin sign-in the boot tracker records which
/// plugins were enabled; if the previous two boots ended uncleanly (crash/killed), this boot enters
/// Safe Mode: the suspected plugins (enabled at the last failed boot) are identified — including any
/// whose manifest version range rejects this host — and can be disabled in one click. System data is
/// never touched. A clean exit (<see cref="RecordCleanShutdown"/>) resets the failure counter.
/// </summary>
public static class PluginSafeModeHost
{
    private static PluginSafeModeTracker? _tracker;

    private static PluginSafeModeTracker Tracker =>
        _tracker ??= new PluginSafeModeTracker(System.IO.Path.Combine(AppHost.Paths.Root, "plugins-safemode.json"));

    /// <summary>Called after an admin signs in, before the home window. Returns after the user decides.</summary>
    public static void CheckAtStartup(PlatformSession session)
    {
        var tracker = Tracker;
        var suspectsBefore = tracker.SuspectedPluginIds.ToList();
        var plugins = AppHost.Platform.Plugins(session);
        var enabledIds = plugins.Where(p => p.Enabled).Select(p => p.Id).ToList();
        if (!tracker.BeginBoot(enabledIds)) return;

        var lines = new List<string> { "رُصد فشل إقلاع متتالٍ مرتين — دخل البرنامج «الوضع الآمن» للإضافات.", "", "الإضافات المشتبهة (كانت مفعّلة عند آخر إقلاع فاشل):" };
        var suspectEntries = plugins.Where(p => suspectsBefore.Contains(p.Id)).ToList();
        if (suspectEntries.Count == 0) lines.Add("• (لم تُحفظ قائمة — راجع الإضافات المفعّلة يدوياً)");
        foreach (var entry in suspectEntries)
        {
            var compat = "";
            try
            {
                var manifest = Json.Deserialize<PluginManifest>(entry.ManifestJson);
                if (manifest is not null) compat = " — " + PluginCompatibility.Explain(manifest, PlatformService.AppVersion);
            }
            catch (Exception) { /* manifest unreadable: name/version still shown */ }
            lines.Add($"• {entry.Name} (v{entry.Version}){compat}");
        }
        lines.Add("");
        lines.Add("يمكنك تعطيل الإضافات المشتبهة الآن (تبقى بياناتها سليمة ويمكن إعادة تفعيلها من الإدارة) ثم المتابعة بأمان.");

        var win = new HhWindow("الوضع الآمن للإضافات", 620, 460, true);
        var root = new DockPanel { Margin = new Thickness(16) };
        var text = Ui.Text(string.Join("\n", lines), 13, wrap: true);
        DockPanel.SetDock(text, Dock.Top);
        root.Children.Add(text);
        var disable = Ui.Btn("تعطيل المشتبهة والمتابعة", () =>
        {
            foreach (var entry in suspectEntries)
            {
                try { AppHost.Platform.SetPluginEnabled(session, entry.Id, false); } catch (Exception) { }
            }
            tracker.AcknowledgeSafeMode();
            win.DialogResult = true;
        }, "Hh.PrimaryButton", "تعطيل الإضافات المشتبهة ثم إكمال الدخول بالوضع الآمن");
        var keep = Ui.Btn("المتابعة دون تعطيل", () => { tracker.AcknowledgeSafeMode(); win.DialogResult = true; }, tooltip: "تجاهل الوضع الآمن هذه المرة (سيُعاد تفعيل المراقبة عند الإقلاع التالي)");
        AutomationProperties.SetName(disable, "تعطيل الإضافات المشتبهة والمتابعة");
        AutomationProperties.SetName(keep, "المتابعة دون تعطيل");
        var buttons = Ui.Row(disable, keep);
        buttons.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
    }

    /// <summary>Clean process exit: clears the consecutive-unclean-boot counter.</summary>
    public static void RecordCleanShutdown()
    {
        try { _tracker?.RecordCleanShutdown(); } catch (Exception) { }
    }
}
