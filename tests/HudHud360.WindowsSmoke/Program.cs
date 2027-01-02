using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HudHud360.App.Infrastructure;
using HudHud360.App.Infrastructure.Layout;
using HudHud360.App.Studio;
using HudHud360.Data.Sqlite;
using HudHud360.Engines.Platform;
using Microsoft.Extensions.DependencyInjection;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive)
        {
            Console.Error.WriteLine("Requires an interactive Windows desktop and .NET 10 Desktop Runtime.");
            return 1;
        }

        // The dialog handler normally fails unexpected prompts immediately. Bound even a stuck dispatcher.
        using var watchdog = new Timer(_ =>
        {
            Console.Error.WriteLine("FAIL: WPF smoke timed out after 5 minutes.");
            Environment.Exit(124);
        }, null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);
        try
        {
            var temp = Directory.CreateTempSubdirectory("HudHud360-Wpf-");
            try { Run(temp.FullName); }
            finally { temp.Delete(recursive: true); }
            Console.WriteLine("PASS: Action picker text and contrast, Studio navigation, draft/graph editing, RTL/layout, themes, native production grid, HudHud UI Kit (styles/icons/gallery/form templates), workflow run-continuation and persisted reload.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex}");
            return 1;
        }
    }

    private static void BuildPortableHost(string temp)
    {
        // AppHost.Build otherwise uses the real user's LocalAppData. Redirect just its base-directory
        // lookup, checking both inputs BEFORE invoking Build, then restore normal assembly probing.
        const string key = "APP_CONTEXT_BASE_DIRECTORY";
        var original = AppContext.GetData(key);
        var folder = temp + Path.DirectorySeparatorChar;
        File.WriteAllText(Path.Combine(folder, "portable.flag"), "");
        try
        {
            AppContext.SetData(key, folder);
            Require(AppContext.BaseDirectory == folder && File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")),
                "Refusing to start outside the temporary portable installation.");
            AppHost.Build();
        }
        finally { AppContext.SetData(key, original); }
        Require(AppHost.IsPortable && AppHost.Paths.Root == PlatformPaths.DefaultPortableRoot(temp), "Wrong platform root");
    }

    private static void CheckBrandSwitch(ThemeService theme)
    {
        var full = Ui.BrandFull(168);
        var mark = Ui.BrandMark(42);
        var local = Ui.BrandMark(30);
        var host = new StackPanel { FlowDirection = FlowDirection.RightToLeft, Children = { full, mark, local } };
        var window = new HhWindow("Brand test", 280, 320) { Content = host, ShowInTaskbar = false };
        host.Width = 146;
        window.Show();
        theme.Apply(ThemeService.PlatformLight(), local.Resources);
        var lightMark = local.Source;
        var darkFull = full.Source;
        var darkMark = mark.Source;
        Require(darkFull != null && darkMark != null && lightMark != null && darkMark != lightMark,
            "Missing theme-specific artwork");
        foreach (bool dark in new[] { false, true })
        {
            theme.ApplyPlatform(dark);
            window.UpdateLayout();
            Require(full.Source != null && mark.Source != null && (full.Source == darkFull) == dark &&
                (mark.Source == darkMark) == dark && local.Source == lightMark, "Theme switch replaced the wrong image");
            Require(full.ActualWidth > 0 && full.ActualWidth <= 147 && full.ActualHeight > 0 &&
                Math.Abs(full.ActualWidth / full.ActualHeight - 1024d / 599) < .04, "Full logo clipped or stretched");
        }
        window.Close();
    }

    private static void Run(string temp)
    {
        // Do not run the product App.OnStartup: it builds a second host and shows the login shell.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/HudHud360;component/Themes/Platform.xaml", UriKind.Relative)
        });
        UiLanguage.Register();
        ThemeService.RegisterPopupThemeInheritance();
        BuildPortableHost(temp);
        using var provider = (IDisposable)AppHost.Services;
        var theme = AppHost.Services.GetRequiredService<ThemeService>();
        theme.ApplyPlatform(dark: true);
        bool completed = false;
        Exception? failure = null;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            try
            {
                TypographySmoke.TraceBindings();
                CheckBrandSwitch(theme);
                TypographySmoke.Probe(theme);
                WatchDialogs();
                var password = $"Smoke!9a{Guid.NewGuid():N}";
                AppHost.Session = AppHost.Platform.Security.SetupFirstAdmin("owner", "مالك الاختبار", password);
                var info = AppHost.Platform.CreateSystem(AppHost.S, new NewSystemRequest { Name = "نظام الاختبار" });
                GridSmoke.Run(info.SystemId, theme);
                UiKitSmoke.Run(info.SystemId, theme);
                string? id = null;
                ActionEditorSmoke.Run(theme);
                WithStudio(info.SystemId, studio => id = studio.CreateAndSave(theme));
                WithStudio(info.SystemId, studio => studio.CheckReopened(id!));
                AppHost.Platform.Security.Logout(AppHost.S);
                AppHost.Session = null;
                completed = true;
            }
            catch (Exception ex) { failure = ex; }
            finally { app.Shutdown(); }
        }));
        try
        {
            app.Run();
            if (failure != null) throw new InvalidOperationException("Studio scenario failed", failure);
            Require(completed, "WPF exited before tests completed");
        }
        finally
        {
            LayoutService.Flush();
            SystemSessions.CloseAll();
            SqliteDb.ReleaseAll();
        }
    }

    private static void WithStudio(string systemId, Action<StudioSmoke> test)
    {
        var session = SystemSessions.Acquire(systemId) ?? throw new InvalidOperationException("System open failed");
        StudioWindow window;
        try { window = new StudioWindow(session) { WindowState = WindowState.Normal, Width = 1440, Height = 900 }; }
        finally { SystemSessions.Release(session); } // StudioWindow.Attach holds its own reference until Closed.
        try
        {
            Application.Current.MainWindow = window;
            window.Show();
            Pump();
            test(new StudioSmoke(window));
            void Visit<T>() where T:class,IStudioSection
            {
                var section=window.Show<T>(); Pump();
                Require(Window.GetWindow(section.View)==window && section.View.IsVisible && section.View.ActualWidth>0,
                    $"Section not mounted: {typeof(T).Name}");
                TypographySmoke.Inspect(section.View, typeof(T).Name);
            }
            var theme = AppHost.Services.GetRequiredService<ThemeService>();
            foreach (var dark in new[] { true, false })
            foreach (var high in new[] { false, true })
            {
                theme.ApplyPlatform(dark, high);
                window.Width = high ? 1024 : 1440;
                Pump();
                Visit<DataDesigner>(); Visit<FormsDesigner>(); Visit<ScreenDesigner>(); Visit<NavigationDesigner>();
                Visit<ThemeDesigner>(); Visit<RulesDesigner>(); Visit<WorkflowsDesigner>(); Visit<BlockStudio>();
                Visit<ReportsDesigner>(); Visit<QueriesDesigner>(); Visit<DashboardsDesigner>(); Visit<SecurityDesigner>();
                Visit<RelationshipStudio>(); Visit<VersionsDesigner>(); Visit<SettingsDesigner>(); Visit<SmartBuilder>(); Visit<AuditViewerSection>();
                Visit<BlockDebugger>(); Visit<UnifiedDesignEnvironment>(); Visit<ComplexOperationsStudio>();
            }
            theme.ApplyPlatform(true); window.Width = 1440; Pump();
            TypographySmoke.Finish();
            ScreenToolsSmoke.Run(window);
            var workflow=new HudHud360.Domain.Logic.WorkflowDef{Name="تجربة المسارات",Enabled=false,Steps=[new(){Name="قرار",Type=HudHud360.Domain.Logic.WorkflowStepType.Condition},new(){Name="توقف",Type=HudHud360.Domain.Logic.WorkflowStepType.End}]};
            window.Change("تجربة المخطط",()=>window.Design.Workflows.Insert(0,workflow));
            var flows=window.Show<WorkflowsDesigner>();Pump();
            var selector=Find<ListBoxItem>(flows.View,"Test workflow",x=>Equals(x.Tag,workflow.Id));selector.IsSelected=true;Pump();
            var node=Find<Button>(flows.View,"Decision card",x=>System.Windows.Automation.AutomationProperties.GetName(x).EndsWith("قرار",StringComparison.Ordinal));
            node.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,node));Pump();
            Require(Visuals<System.Windows.Shapes.Polyline>(flows.View).Any(x=>x.Points.Count==4),"Missing workflow edge");
            window.Undo();Pump();
            window.Show<DataDesigner>(); Pump();
            Require(!window.IsDirty, "Scenario left unsaved changes");
        }
        finally
        {
            if (window.IsDirty) window.ReloadFromDisk("Discard failed test edits");
            window.Close();
        }
        Pump();
        Require(!SystemSessions.IsOpen(systemId), "Studio leaked the session; reopening would reuse in-memory state");
    }
}
