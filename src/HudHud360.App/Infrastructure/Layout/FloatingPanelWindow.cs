using System.ComponentModel;
using System.Windows;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>
/// A detached panel. Owned by the host window (stays above it, minimises with it, never gets lost behind it).
/// Closing it docks the panel back - the same element instance moves, so no content or unsaved input is lost.
/// Position and size are persisted and pulled back on screen if a monitor disappears.
/// </summary>
public sealed class FloatingPanelWindow : HhWindow, ILayoutScope
{
    private readonly PanelHost _host;
    private readonly HhPanel _panel;
    private bool _noRedock;

    public string LayoutScope { get; }

    public FloatingPanelWindow(PanelHost host, HhPanel panel, string scope) : base(panel.Title, panel.State.FloatWidth, panel.State.FloatHeight)
    {
        _host = host; _panel = panel; LayoutScope = scope;
        var owner = Window.GetWindow(host);
        if (owner is not null && owner != this) { Owner = owner; FlowDirection = owner.FlowDirection; if (owner is HhWindow ho) UiLanguage = ho.UiLanguage; }
        ShowInTaskbar = false;
        MinWidth = LayoutRules.MinFloatSize; MinHeight = LayoutRules.MinFloatSize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = panel.State.FloatX; Top = panel.State.FloatY;
        Content = panel;
        LocationChanged += (_, _) => Track();
        SizeChanged += (_, _) => Track();
    }

    private void Track()
    {
        if (!IsLoaded || WindowState != WindowState.Normal) return;
        _panel.State.FloatX = Left; _panel.State.FloatY = Top; _panel.State.FloatWidth = ActualWidth; _panel.State.FloatHeight = ActualHeight;
        _host.FloatingMoved(_panel);
    }

    /// <summary>Closes the window without docking (layout switch/reset or the host already re-docked the panel).</summary>
    public void CloseWithoutRedock()
    {
        _noRedock = true;
        Content = null;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _noRedock) return;
        Content = null;
        _host.FloatingClosedByUser(_panel);
    }
}
