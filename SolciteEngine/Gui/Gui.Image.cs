using SkiaSharp;

namespace SolciteEngine.Gui;

public sealed partial class Gui
{
    /// <summary>Draws <paramref name="image"/> stretched over <paramref name="area"/>, over whatever is there (its transparency is kept).</summary>
    internal void DrawPicture(UiRect area, SKImage image)
    {
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = SKColors.White;
        Canvas.DrawImage(image, area.ToSk(), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), _paint);
    }
}
