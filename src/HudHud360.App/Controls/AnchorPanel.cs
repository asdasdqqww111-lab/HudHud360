using System.Windows;
using System.Windows.Controls;

namespace HudHud360.App.Controls;

/// <summary>Absolute-position panel used for "Absolute" layouts (designer coordinates).
/// Children whose right/bottom edge touches the design edge (within <see cref="EdgeTolerance"/>) stretch with the
/// available space, so pixel-designed screens still adapt to larger windows. Never shrinks below the design size.</summary>
public sealed class AnchorPanel : Panel
{
    public const double EdgeTolerance = 48;
    public static readonly DependencyProperty BoundsProperty = DependencyProperty.RegisterAttached("Bounds", typeof(Rect), typeof(AnchorPanel),
        new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static void SetBounds(UIElement e, Rect r) => e.SetValue(BoundsProperty, r);
    public static Rect GetBounds(UIElement e) => (Rect)e.GetValue(BoundsProperty);

    /// <summary>Per-child stretch mode: null/"" = automatic (edge-touching), "None", "Horizontal", "Vertical", "Both".</summary>
    public static readonly DependencyProperty AnchorProperty = DependencyProperty.RegisterAttached("Anchor", typeof(string), typeof(AnchorPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static void SetAnchor(UIElement e, string? v) => e.SetValue(AnchorProperty, v);
    public static string? GetAnchor(UIElement e) => (string?)e.GetValue(AnchorProperty);

    public Size DesignSize { get; set; } = new(1200, 760);
    public bool Responsive { get; set; } = true;
    /// <summary>Viewport size supplied by the hosting ScrollViewer (its children get infinite space otherwise).</summary>
    public Size Viewport { get => _viewport; set { _viewport = value; InvalidateMeasure(); } }
    private Size _viewport = Size.Empty;

    private Size Effective(Size available)
    {
        double w = DesignSize.Width, h = DesignSize.Height;
        var vw = !_viewport.IsEmpty ? _viewport.Width : available.Width;
        var vh = !_viewport.IsEmpty ? _viewport.Height : available.Height;
        if (Responsive && !double.IsInfinity(vw) && vw > w) w = vw;
        if (Responsive && !double.IsInfinity(vh) && vh > h) h = vh;
        return new Size(w, h);
    }

    private Rect Place(UIElement child, Size eff)
    {
        var b = GetBounds(child);
        if (b.IsEmpty) return new Rect(0, 0, child.DesiredSize.Width, child.DesiredSize.Height);
        var w = b.Width; var h = b.Height;
        var anchor = GetAnchor(child);
        bool horiz, vert;
        switch (anchor)
        {
            case "None": horiz = vert = false; break;
            case "Horizontal": horiz = true; vert = false; break;
            case "Vertical": horiz = false; vert = true; break;
            case "Both": horiz = vert = true; break;
            default: horiz = b.Right >= DesignSize.Width - EdgeTolerance; vert = b.Bottom >= DesignSize.Height - EdgeTolerance && b.Height >= 120; break;
        }
        if (Responsive && horiz) w = Math.Max(b.Width, eff.Width - b.X - Math.Max(0, DesignSize.Width - b.Right));
        if (Responsive && vert) h = Math.Max(b.Height, eff.Height - b.Y - Math.Max(0, DesignSize.Height - b.Bottom));
        return new Rect(b.X, b.Y, Math.Max(0, w), Math.Max(0, h));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var eff = Effective(availableSize);
        double maxR = 0, maxB = 0;
        foreach (UIElement c in InternalChildren)
        {
            var r = Place(c, eff);
            c.Measure(r.Size);
            maxR = Math.Max(maxR, r.Right); maxB = Math.Max(maxB, r.Bottom);
        }
        return new Size(Math.Max(eff.Width, maxR), Math.Max(eff.Height, maxB));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var eff = Effective(finalSize);
        foreach (UIElement c in InternalChildren) c.Arrange(Place(c, eff));
        return finalSize;
    }
}
