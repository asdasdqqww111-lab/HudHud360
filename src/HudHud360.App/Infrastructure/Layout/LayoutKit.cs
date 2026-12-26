using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HudHud360.Domain.Ui;

namespace HudHud360.App.Infrastructure.Layout;

/// <summary>Lightweight flexibility for navigation sidebars (no title bar - they are navigation, not panels): resizable with a splitter, collapsible, width persisted per scope.</summary>
public static class LayoutKit
{
    public const double CollapsedWidth = 0;

    /// <summary>
    /// Returns a grid [side | splitter | main] (side at the leading edge; RTL-aware through FlowDirection).
    /// Width is saved as "{key}/width", collapsed state as "{key}/collapsed". Ctrl+B toggles the side bar.
    /// </summary>
    public static Grid ResizableSide(FrameworkElement side, UIElement main, string key, double defaultWidth, double min = 140, double max = 520, bool sideAtStart = true)
    {
        var g = new Grid();
        var sideCol = new ColumnDefinition { Width = new GridLength(defaultWidth), MinWidth = min, MaxWidth = max };
        var splitCol = new ColumnDefinition { Width = new GridLength(PanelHost.SplitterWidth) };
        var mainCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 };
        int sideIdx = sideAtStart ? 0 : 2, mainIdx = sideAtStart ? 2 : 0;
        var cols = sideAtStart ? new[] { sideCol, splitCol, mainCol } : [mainCol, splitCol, sideCol];
        foreach (var c in cols) g.ColumnDefinitions.Add(c);
        var split = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, KeyboardIncrement = 16, Cursor = Cursors.SizeWE };
        System.Windows.Automation.AutomationProperties.SetName(split, "فاصل عرض القائمة الجانبية");
        Grid.SetColumn(side, sideIdx); Grid.SetColumn(split, 1); Grid.SetColumn(main, mainIdx);
        g.Children.Add(side); g.Children.Add(split); g.Children.Add(main);

        var scope = Core.Ui.LayoutStore.GlobalScope;
        var collapsed = false;
        void ApplyCollapsed()
        {
            side.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            split.Visibility = side.Visibility;
            sideCol.MinWidth = collapsed ? 0 : min;
            if (collapsed) sideCol.Width = new GridLength(CollapsedWidth);
            else sideCol.Width = new GridLength(Math.Clamp(LayoutService.Store.GetValue(scope, key + "/width") ?? defaultWidth, min, max));
            splitCol.Width = new GridLength(collapsed ? 0 : PanelHost.SplitterWidth);
        }
        void Persist()
        {
            if (collapsed || sideCol.ActualWidth < min) return;
            LayoutService.Store.SetValue(scope, key + "/width", Math.Round(sideCol.ActualWidth));
            LayoutService.MarkDirty(scope);
        }
        split.DragCompleted += (_, _) => Persist();
        split.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) Persist(); };
        split.MouseDoubleClick += (_, _) => { LayoutService.Store.SetValue(scope, key + "/width", defaultWidth); LayoutService.MarkDirty(scope); ApplyCollapsed(); };
        split.ToolTip = "اسحب لتغيير عرض القائمة • نقر مزدوج = العرض الافتراضي • Ctrl+B إخفاء/إظهار";
        g.Loaded += (_, _) =>
        {
            scope = LayoutService.ScopeOf(g);
            collapsed = (LayoutService.Store.GetValue(scope, key + "/collapsed") ?? 0) > 0;
            ApplyCollapsed();
        };
        g.SizeChanged += (_, e) =>
        {
            // never let the side bar squeeze the main area below its minimum (small windows / high DPI / zoom)
            if (!e.WidthChanged || collapsed) return;
            sideCol.MaxWidth = Math.Max(min, Math.Min(max, e.NewSize.Width - mainCol.MinWidth - PanelHost.SplitterWidth));
        };
        g.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.B || Keyboard.Modifiers != ModifierKeys.Control || e.OriginalSource is TextBox or RichTextBox or PasswordBox) return;
            collapsed = !collapsed;
            LayoutService.Store.SetValue(scope, key + "/collapsed", collapsed ? 1 : 0);
            LayoutService.MarkDirty(scope);
            ApplyCollapsed();
            e.Handled = true;
        };
        g.Tag = new Action(() => { collapsed = !collapsed; LayoutService.Store.SetValue(scope, key + "/collapsed", collapsed ? 1 : 0); LayoutService.MarkDirty(scope); ApplyCollapsed(); });
        return g;
    }

    /// <summary>Toggles a grid created by <see cref="ResizableSide"/> (for a visible ☰ button).</summary>
    public static void ToggleSide(Grid g) { if (g.Tag is Action a) a(); }
}
