namespace HudHud360.Engines.Design;

/// <summary>
/// Pure smart-alignment logic (no WPF) so it can be unit-tested: snaps a moving/resizing rectangle's edges to nearby
/// element edges, canvas edges and centres, and reports the guide lines to draw. Coordinates are the same logical
/// X/Y/Width/Height the canvas uses.
/// </summary>
public static class SmartAlign
{
    public const double Threshold = 6;

    /// <summary>Snaps the rectangle (x,y,w,h) in place to nearby candidates. Returns the guide lines to render.</summary>
    public static List<(double X, double Y, bool Horz)> Snap(double x, double y, double w, double h,
        IEnumerable<(double X, double Y, double W, double H)> others, double canvasW, double canvasH)
    {
        var guides = new List<(double, double, bool)>();
        var xs = new List<double> { 0, canvasW, canvasW / 2 };
        var ys = new List<double> { 0, canvasH, canvasH / 2 };
        foreach (var o in others)
        {
            xs.Add(o.X); xs.Add(o.X + o.W); xs.Add(o.X + o.W / 2);
            ys.Add(o.Y); ys.Add(o.Y + o.H); ys.Add(o.Y + o.H / 2);
        }
        SnapTo(xs, ref x, 0, guides, vert: false);
        SnapTo(xs, ref x, w, guides, vert: false, rightEdge: true);
        SnapTo(ys, ref y, 0, guides, vert: true);
        SnapTo(ys, ref y, h, guides, vert: true, rightEdge: true);
        return guides;
    }

    private static void SnapTo(List<double> candidates, ref double origin, double size, List<(double, double, bool)> guides, bool vert, bool rightEdge = false)
    {
        var edge = rightEdge ? origin + size : origin;
        double best = edge, bestDist = Threshold + 1;
        foreach (var c in candidates)
        {
            var d = Math.Abs(c - edge);
            if (d < bestDist) { bestDist = d; best = c; }
        }
        if (bestDist <= Threshold)
        {
            origin = rightEdge ? best - size : best;
            guides.Add(vert ? (0, best, true) : (best, 0, false));
        }
    }
}
