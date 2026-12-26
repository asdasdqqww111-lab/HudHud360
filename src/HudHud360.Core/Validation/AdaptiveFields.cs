namespace HudHud360.Core.Validation;

/// <summary>Pure layout policy; preserves designer order and requested spans, including full-width editors.</summary>
public static class AdaptiveFields
{
    public static int Columns(int requested, double width) => Math.Clamp((int)(Math.Max(0, width) / 240), 1, Math.Clamp(requested, 1, 4));

    public static IEnumerable<(int Row, int Column, int Span)> Arrange(int columns, IEnumerable<int> spans)
    {
        columns = Math.Clamp(columns, 1, 4);
        int row = 0, col = 0;
        foreach (var original in spans)
        {
            var span = Math.Clamp(original, 1, columns);
            if (col + span > columns) { row++; col = 0; }
            yield return (row, col, span);
            col += span;
        }
    }
}
