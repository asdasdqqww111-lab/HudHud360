using HudHud360.Domain.Data;
using HudHud360.Domain.Platform;

namespace HudHud360.Engines.Design;

/// <summary>
/// Computes a deterministic, readable layout for an ERD canvas: tables are placed on a
/// grid, parent (one) tables first so relation edges read top-to-bottom. The layout is a
/// pure projection; optional manual coordinates are stored with the table definition.
/// </summary>
public static class ErdLayout
{
    public sealed record TablePosition(TableDef Table, double X, double Y, double Width, double Height);

    private const double CardW = 230;
    private const double CardH = 78;
    private const double GapX = 40;
    private const double GapY = 40;

    public static List<TablePosition> Layout(SystemDesign d)
    {
        var tables = d.Tables.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var positions = new Dictionary<string, TablePosition>(StringComparer.Ordinal);
        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, tables.Count) * 1.6)));

        // order: tables that are relation targets (the "one" side) first
        var oneSide = tables.Where(t => d.Relations.Any(r => r.FromTableId == t.Id)).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var rest = tables.Except(oneSide).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var ordered = oneSide.Concat(rest).ToList();

        foreach (var t in ordered)
            if (t.DiagramX is >= 0 and <= 50000 && t.DiagramY is >= 0 and <= 50000)
                positions[t.Id] = new(t, t.DiagramX.Value, t.DiagramY.Value, CardW, CardH);
        var cell = 0;
        foreach (var t in ordered.Where(t => !positions.ContainsKey(t.Id)))
        {
            double x,y;
            do
            {
                x = cell % cols * (CardW + GapX) + 24;
                y = cell / cols * (CardH + GapY) + 24;
                cell++;
            } while (positions.Values.Any(p => Math.Abs(x-p.X) < CardW && Math.Abs(y-p.Y) < CardH));
            positions[t.Id] = new(t, x, y, CardW, CardH);
        }
        return ordered.Select(t => positions[t.Id]).ToList();
    }

    /// <summary>
    /// Anchor points on a table card for a relation edge (from-card right-middle, to-card left-middle).
    /// Returns null when either end is missing.
    /// </summary>
    public static ((double X, double Y) From, (double X, double Y) To)? Edge(RelationDef rel, IReadOnlyDictionary<string, TablePosition> pos)
    {
        if (!pos.TryGetValue(rel.FromTableId, out var from) || !pos.TryGetValue(rel.ToTableId, out var to)) return null;
        var dx = to.X - from.X; var dy = to.Y - from.Y;
        if (Math.Abs(dy) * from.Width > Math.Abs(dx) * from.Height)
            return ((from.X + from.Width/2, from.Y + (dy > 0 ? from.Height : 0)), (to.X + to.Width/2, to.Y + (dy > 0 ? 0 : to.Height)));
        return ((from.X + (dx > 0 ? from.Width : 0), from.Y + from.Height / 2), (to.X + (dx > 0 ? 0 : to.Width), to.Y + to.Height / 2));
    }

    /// <summary>
    /// The orthogonal (elbow) route for a relation edge: exit the from-card, run horizontally to a mid
    /// channel halfway to the target, then turn once vertically/horizontally into the target card.
    /// Self-relations loop out of the card's right edge and back into the same card — always readable.
    /// </summary>
    public static List<(double X, double Y)> Route(RelationDef rel, IReadOnlyDictionary<string, TablePosition> pos)
    {
        if (!pos.TryGetValue(rel.FromTableId, out var from) || !pos.TryGetValue(rel.ToTableId, out var to)) return [];
        if (rel.FromTableId == rel.ToTableId)
        {
            var rx = from.X + from.Width + 26;
            var ry = from.Y + from.Height / 2;
            return [(from.X + from.Width, ry), (rx, ry), (rx, from.Y + from.Height * 0.75), (from.X + from.Width, from.Y + from.Height * 0.75)];
        }
        var exitRight = to.X >= from.X + from.Width;
        var exitX = exitRight ? from.X + from.Width : from.X;
        var exitY = from.Y + from.Height / 2;
        var entryX = exitRight ? to.X : to.X + to.Width;
        var entryY = to.Y + to.Height / 2;
        var midX = (exitX + entryX) / 2;
        var sameRow = Math.Abs(exitY - entryY) < 0.5;
        return sameRow
            ? [(exitX, exitY), (entryX, entryY)]
            : [(exitX, exitY), (midX, exitY), (midX, entryY), (entryX, entryY)];
    }
}
