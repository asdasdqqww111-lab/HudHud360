using System.Windows;
using HudHud360.App.Infrastructure;
using HudHud360.Core.Common;
using HudHud360.Domain.Data;

namespace HudHud360.App.Runtime;

/// <summary>
/// Developer pilot host (Phase 2 — see docs/Syncfusion-Pilot-Plan.md). Since the rollout,
/// <see cref="RecordGrid"/> itself is SfDataGrid-powered, so this window is now a thin host
/// that opens any table in the production grid for visual checks (admin-only menu entry).
/// </summary>
public sealed class SfDataGridPilotWindow : HhWindow, ISystemWindow
{
    public string SystemId { get; }

    public SfDataGridPilotWindow(SystemSession session, TableDef table)
        : base($"مختبر SfDataGrid — {table}", 1240, 720)
    {
        SystemId = session.SystemId;
        SystemSessions.Attach(session, this);
        var display = session.Sys.Context.Display;
        UiLanguage = display.Language;
        FlowDirection = display.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = $"مختبر SfDataGrid — {session.Sys.Context.Info.Name} / {table} — {Brand.Name}";
        AppHost.Services.GetService(typeof(ThemeService)).As<ThemeService>()?.Apply(session.Sys.Context.Design.Theme, Resources);
        Content = new RecordGrid(session, table, null, null, toolbar: true) { Margin = new Thickness(10) };
    }
}
