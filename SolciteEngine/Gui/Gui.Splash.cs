using SkiaSharp;

namespace SolciteEngine.Gui;

public sealed partial class Gui
{
    /// <summary>The game's own start-up picture: dark background, <paramref name="image"/> centred and as large as fits (never enlarged past its size on small windows' behalf, always kept in proportion).</summary>
    public void DrawSplashImage(UiRect area, SKImage image, float fade = 1f)
    {
        var canvas = Canvas;
        byte A(int v) => (byte)Math.Clamp((int)(v * fade), 0, 255);
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = new SKColor(0, 0, 0, A(255));
        canvas.DrawRect(area.ToSk(), _paint);

        float scale = MathF.Min(area.Width / image.Width, area.Height / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        var target = new SKRect(area.CenterX - w * 0.5f, area.CenterY - h * 0.5f, area.CenterX + w * 0.5f, area.CenterY + h * 0.5f);
        _paint.Color = new SKColor(255, 255, 255, A(255));
        canvas.DrawImage(image, target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), _paint);
    }

    /// <summary>
    /// Draws the SolciteEngine start-up screen over the whole <paramref name="area"/>: dark background, the three-facet logo
    /// (the top facet in dark yellow), the name, a status line and a thin progress bar. <paramref name="fade"/> is 0..1
    /// (1 = opaque). <paramref name="time"/> (seconds since the splash started) drives the animation: the facets slide in,
    /// two comets orbit the mark, a light sweeps across it, sparks rise and the bar glows; a negative value draws the static logo.
    /// </summary>
    public void DrawSplash(UiRect area, string status, float progress, float fade = 1f, float time = -1f)
    {
        var canvas = Canvas;
        byte A(float v) => (byte)Math.Clamp((int)(v * fade), 0, 255);
        SKColor Gold(float a) => new(214, 160, 20, A(a));
        SKColor White(float a) => new(244, 244, 240, A(a));
        static float Smooth(float u) { u = Math.Clamp(u, 0f, 1f); return u * u * (3f - 2f * u); }

        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = new SKColor(18, 18, 20, A(255));
        canvas.DrawRect(area.ToSk(), _paint);

        float s = MathF.Min(area.Width, area.Height) * 0.0021f;   // logo scale: the mark is 144 units tall
        float cx = area.CenterX, cy = area.CenterY - 46f * s - 10f;
        bool anim = time >= 0f;
        if (anim) cy += MathF.Sin(time * 2.2f) * 2.5f * s;   // gentle float

        // Soft dark yellow glow behind the mark, breathing slowly.
        float breathe = anim ? 0.5f + 0.5f * MathF.Sin(time * 2.6f) : 0.5f;
        float glowRadius = (150f + 14f * breathe) * s;
        using (var glow = SKShader.CreateRadialGradient(new SKPoint(cx, cy), glowRadius,
                   new[] { new SKColor(214, 160, 20, (byte)(46 + 26 * breathe)), new SKColor(214, 160, 20, 0) }, SKShaderTileMode.Clamp))
        {
            _paint.Shader = glow;
            _paint.Color = new SKColor(255, 255, 255, A(anim ? 255 * Smooth(time / 0.8f) : 255));
            canvas.DrawCircle(cx, cy, glowRadius, _paint);
            _paint.Shader = null;
        }

        // Two comets on tilted orbits; the far half is drawn before the mark and the near half after it.
        void Orbits(bool front)
        {
            if (!anim) return;
            float show = Smooth((time - 0.35f) / 0.6f);
            _paint.Style = SKPaintStyle.Stroke;
            _paint.StrokeCap = SKStrokeCap.Round;
            for (int k = 0; k < 2; k++)
            {
                float rx = (112f + 10f * k) * s, ry = (34f + 4f * k) * s;
                float head = time * (k == 0 ? 3.4f : -2.7f) + k * MathF.PI;
                float dir = k == 0 ? 1f : -1f;
                canvas.Save();
                canvas.RotateDegrees(k == 0 ? -18f : 20f, cx, cy);
                const int Segments = 36;
                for (int i = Segments - 1; i >= 0; i--)
                {
                    float a0 = head - dir * i * 0.065f, a1 = head - dir * (i + 1) * 0.065f;
                    if (MathF.Sin((a0 + a1) * 0.5f) >= 0f != front) continue;
                    float tail = 1f - i / (float)Segments;
                    _paint.StrokeWidth = (0.6f + 2.6f * tail) * s;
                    float alpha = 255f * tail * tail * show * (front ? 1f : 0.45f);
                    _paint.Color = k == 0 ? Gold(alpha) : White(alpha);
                    canvas.DrawLine(cx + rx * MathF.Cos(a0), cy + ry * MathF.Sin(a0), cx + rx * MathF.Cos(a1), cy + ry * MathF.Sin(a1), _paint);
                }
                if (MathF.Sin(head) >= 0f == front)
                {
                    _paint.Style = SKPaintStyle.Fill;
                    _paint.Color = White(255f * show * (front ? 1f : 0.5f));
                    canvas.DrawCircle(cx + rx * MathF.Cos(head), cy + ry * MathF.Sin(head), 2.6f * s, _paint);
                    _paint.Style = SKPaintStyle.Stroke;
                }
                canvas.Restore();
            }
            _paint.Style = SKPaintStyle.Fill;
            _paint.StrokeCap = SKStrokeCap.Butt;
        }

        SKPath Poly(float ox, float oy, params float[] p)
        {
            var path = new SKPath();
            path.MoveTo(cx + (p[0] + ox) * s, cy + (p[1] + oy) * s);
            for (int i = 2; i < p.Length; i += 2) path.LineTo(cx + (p[i] + ox) * s, cy + (p[i + 1] + oy) * s);
            path.Close();
            return path;
        }
        // Facet intro: u = 0..1 progress, slides in with a small overshoot (easeOutBack) and fades in.
        (float inv, float alpha) Intro(int i)
        {
            if (!anim) return (0f, 1f);
            float u = Math.Clamp((time - i * 0.18f) / 0.55f, 0f, 1f);
            float c1 = 1.70158f, c3 = c1 + 1f, q = u - 1f;
            float e = 1f + c3 * q * q * q + c1 * q * q;
            return (1f - e, Math.Clamp(u * 1.6f, 0f, 1f));
        }
        // Sparks rising around the mark (their places come from the index, so no state is kept).
        if (anim)
            for (int i = 0; i < 18; i++)
            {
                float seed = i * 0.6180339f % 1f;
                float life = (time * (0.35f + 0.25f * (i * 0.7548f % 1f)) + i * 0.5698f) % 1f;
                float x = cx + (seed - 0.5f) * 250f * s + MathF.Sin(time * 1.7f + i) * 5f * s;
                float y = cy + (105f - 200f * life) * s;
                float alpha = 190f * MathF.Sin(life * MathF.PI) * Smooth((time - 0.3f) / 0.5f);
                _paint.Color = i % 3 == 0 ? White(alpha) : Gold(alpha);
                canvas.DrawCircle(x, y, (0.9f + 1.4f * (1f - life)) * s, _paint);
            }

        Orbits(front: false);

        var (i0, a0) = Intro(0); var (i1, a1) = Intro(1); var (i2, a2) = Intro(2);
        float pulse = anim && time > 1.1f ? 0.5f + 0.5f * MathF.Sin((time - 1.1f) * 3.9f) : 0f;
        using (var top = Poly(0, -i0 * 42f, 0, -72, 62, -36, 0, -4, -62, -36))
        using (var left = Poly(i1 * 34f, 0, -66, -28, -4, 6, -4, 76, -66, 40))
        using (var right = Poly(-i2 * 34f, 0, 66, -28, 66, 40, 4, 76, 4, 6))
        {
            _paint.Color = new SKColor((byte)(214 + 26 * pulse), (byte)(160 + 34 * pulse), (byte)(20 + 36 * pulse), A(255 * a0));
            canvas.DrawPath(top, _paint);
            _paint.Color = White(235 * a1);
            canvas.DrawPath(left, _paint);
            _paint.Color = White(140 * a2);
            canvas.DrawPath(right, _paint);

            // A band of light crossing the mark now and then, kept inside the three facets.
            float sweep = anim && time > 0.8f ? (time - 0.8f) % 1.6f / 0.7f : 1f;
            if (sweep < 1f)
            {
                using var mark = new SKPath();
                mark.AddPath(top); mark.AddPath(left); mark.AddPath(right);
                float x = cx + (-150f + 300f * Smooth(sweep)) * s;
                using var shine = SKShader.CreateLinearGradient(new SKPoint(x - 34f * s, cy - 14f * s), new SKPoint(x + 34f * s, cy + 14f * s),
                    new[] { new SKColor(255, 250, 225, 0), new SKColor(255, 250, 225, 230), new SKColor(255, 250, 225, 0) }, SKShaderTileMode.Clamp);
                _paint.Shader = shine;
                _paint.Color = new SKColor(255, 255, 255, A(255));
                canvas.DrawPath(mark, _paint);
                _paint.Shader = null;
            }
        }

        Orbits(front: true);

        float textTop = cy + 92f * s;
        float name = anim ? Smooth((time - 0.45f) / 0.5f) : 1f;
        DrawText(canvas, "S O L C I T E", new UiRect(area.X, textTop + (1f - name) * 10f, area.Width, 40f), White(255 * name), TextAlign.Center, 30f, FontWeight.Bold);
        float sub = anim ? Smooth((time - 0.65f) / 0.5f) : 1f;
        DrawText(canvas, "E N G I N E", new UiRect(area.X, textTop + 34f + (1f - sub) * 8f, area.Width, 24f), Gold(255 * sub), TextAlign.Center, 14f, FontWeight.Medium);

        float barW = MathF.Min(360f, area.Width - 64f), barY = area.Bottom - 70f;
        var bar = new UiRect(area.CenterX - barW * 0.5f, barY, barW, 3f);
        _paint.Color = new SKColor(48, 46, 40, A(255));
        canvas.DrawRect(bar.ToSk(), _paint);
        float filled = bar.Width * Math.Clamp(progress, 0f, 1f);
        if (filled > 0f)
        {
            float tip = bar.X + filled;
            using var gradient = SKShader.CreateLinearGradient(new SKPoint(bar.X, barY), new SKPoint(tip, barY),
                new[] { new SKColor(150, 108, 8), new SKColor(214, 160, 20), new SKColor(255, 250, 230) }, new[] { 0f, 0.7f, 1f }, SKShaderTileMode.Clamp);
            _paint.Shader = gradient;
            _paint.Color = new SKColor(255, 255, 255, A(255));
            canvas.DrawRect(new UiRect(bar.X, bar.Y, filled, bar.Height).ToSk(), _paint);
            using var spark = SKShader.CreateRadialGradient(new SKPoint(tip, barY + 1.5f), 14f,
                new[] { new SKColor(255, 236, 170, 170), new SKColor(214, 160, 20, 0) }, SKShaderTileMode.Clamp);
            _paint.Shader = spark;
            canvas.DrawCircle(tip, barY + 1.5f, 14f, _paint);
            _paint.Shader = null;
        }
        DrawText(canvas, status, new UiRect(bar.X, barY + 10f, barW, 20f), new SKColor(150, 148, 138, A(255)), TextAlign.Center, 12f);
    }
}
