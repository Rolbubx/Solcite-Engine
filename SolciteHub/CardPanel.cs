using Avalonia;
using Avalonia.Controls;

namespace SolciteHub;

/// <summary>Cards in as many equal columns as fit, at least <see cref="MinCardWidth"/> wide each.</summary>
public sealed class CardPanel : Panel
{
    private const double MinCardWidth = 240, Gap = 16;

    protected override Size MeasureOverride(Size available)
    {
        var (columns, width) = Columns(available.Width);
        double total = 0, row = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(width, double.PositiveInfinity));
            row = Math.Max(row, Children[i].DesiredSize.Height);
            if ((i + 1) % columns != 0 && i + 1 < Children.Count) continue;
            total += row + (total > 0 ? Gap : 0);
            row = 0;
        }
        return new Size(double.IsFinite(available.Width) ? available.Width : width, total);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, width) = Columns(final.Width);
        double top = 0;
        foreach (var row in Children.Chunk(columns))
        {
            double height = row.Max(c => c.DesiredSize.Height);
            for (int i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * (width + Gap), top, width, height));
            top += height + Gap;
        }
        return final;
    }

    private static (int Columns, double Width) Columns(double available)
    {
        if (!double.IsFinite(available)) return (1, MinCardWidth);
        int columns = Math.Max(1, (int)((available + Gap) / (MinCardWidth + Gap)));
        return (columns, Math.Max(0, (available - Gap * (columns - 1)) / columns));
    }
}
