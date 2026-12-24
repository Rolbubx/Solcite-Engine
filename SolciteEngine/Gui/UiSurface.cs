using System.Runtime.InteropServices;
using SolciteEngine.Core;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using SkiaSharp;

namespace SolciteEngine.Gui;

/// <summary>
/// Where the UI is drawn. Skia renders on the CPU into a pixel buffer (anti-aliased shapes and real font text), the
/// buffer is uploaded to a texture and composited over the finished frame with alpha blending. Doing it this way keeps
/// Skia completely separate from the engine's OpenGL state. The picture is kept from one frame to the next: only the
/// parts of it that changed are drawn and uploaded again (<see cref="Gui.Render"/> finds them).
/// </summary>
public sealed class UiSurface : IDisposable
{
    private readonly Shader _shader;
    private readonly Mesh _quad = Primitives.Quad();
    private SKSurface? _surface;
    private IntPtr _pixels;
    private int _texture;
    private bool _blank = true;   // nothing drawn yet at this size
    private bool _disposed;

    public UiSurface(string shaderDirectory)
    {
        _shader = new Shader(Path.Combine(shaderDirectory, "post.vert"), Path.Combine(shaderDirectory, "ui.frag"));
    }

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>The canvas to draw the UI on (valid after <see cref="Begin"/>).</summary>
    public SKCanvas Canvas => _surface?.Canvas ?? throw new InvalidOperationException("Call Begin first.");

    public Shader Shader => _shader;

    /// <summary>
    /// Starts a frame at the given pixel size. False when the buffers are new (the first frame, another size) and all of
    /// the UI has to be drawn; true when they still hold the last frame.
    /// </summary>
    public bool Begin(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (_surface == null || width != Width || height != Height) Recreate(width, height);
        bool kept = !_blank;
        _blank = false;
        return kept;
    }

    private void Recreate(int width, int height)
    {
        _surface?.Dispose();
        if (_pixels != IntPtr.Zero) Marshal.FreeHGlobal(_pixels);
        if (_texture != 0) GL.DeleteTexture(_texture);

        Width = width;
        Height = height;
        _blank = true;
        _pixels = Marshal.AllocHGlobal(width * height * 4);

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(info, _pixels, width * 4)
                   ?? throw new InvalidOperationException("Skia could not create the UI surface.");

        _texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _texture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    /// <summary>Uploads the areas that were drawn again and blends the UI over the whole default framebuffer.</summary>
    public void Present(IReadOnlyList<SKRectI> changed)
    {
        if (_surface == null) return;
        _surface.Canvas.Flush();

        if (changed.Count > 0)
        {
            GL.BindTexture(TextureTarget.Texture2D, _texture);
            GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
            GL.PixelStore(PixelStoreParameter.UnpackRowLength, Width);
            foreach (var r in changed)
                GL.TexSubImage2D(TextureTarget.Texture2D, 0, r.Left, r.Top, r.Width, r.Height, PixelFormat.Rgba, PixelType.UnsignedByte,
                    _pixels + (r.Top * Width + r.Left) * 4);
            GL.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Viewport(0, 0, Width, Height);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.ScissorTest);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha); // premultiplied alpha
        GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);

        _shader.Use();
        _shader.SetInt("uUi", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _texture);
        _quad.Draw();

        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _surface?.Dispose();
        if (_pixels != IntPtr.Zero) Marshal.FreeHGlobal(_pixels);
        if (_texture != 0) GL.DeleteTexture(_texture);
        _quad.Dispose();
        _shader.Dispose();
    }
}

/// <summary>
/// Records the drawing of one window as a Skia picture, and notes what each command draws and where. Comparing the notes
/// with those of the last frame shown tells which parts of the screen changed. Everything the UI draws goes through here.
/// </summary>
public sealed class UiRecorder : IDisposable
{
    /// <summary>One drawing command: a hash of all that decides its pixels, and an area that holds them.</summary>
    private readonly record struct Command(ulong Hash, SKRect Bounds);

    private readonly record struct State(ulong Hash, SKRect Clip, bool Turned);

    private const float ShadowReach = 3f * ShadowBlur;

    /// <summary>The blur of window shadows, the only one the UI uses.</summary>
    internal const float ShadowBlur = 9f;

    private static ulong _unique;

    private readonly Stack<State> _states = new();
    private List<Command> _commands = new(), _shown = new();
    private State _state;
    private SKPictureRecorder? _recorder;
    private SKCanvas? _canvas;
    private SKPicture? _picture;
    private ulong _effectKey;

    /// <summary>Starts a new recording; what was recorded and never shown is dropped.</summary>
    public void Begin(SKRect area)
    {
        DisposeRecording();
        _recorder = new SKPictureRecorder();
        _canvas = _recorder.BeginRecording(area);
        _commands.Clear();
        _states.Clear();
        _state = new State(0, area, false);
        _effectKey = 0;
    }

    public void End()
    {
        _picture = _recorder!.EndRecording();
        _canvas = null;
    }

    internal void Play(SKCanvas target)
    {
        if (_picture != null) target.DrawPicture(_picture);
    }

    /// <summary>
    /// Adds to <paramref name="changed"/> where this recording differs from the one shown last, and makes it the one shown.
    /// Outside those areas both draw the same commands in the same order, so the pixels are the same.
    /// </summary>
    internal void ShowChanges(UiChanges changed)
    {
        int before = _shown.Count, now = _commands.Count;
        if (before == now)
        {
            for (int i = 0; i < now; i++)
            {
                if (_shown[i].Hash == _commands[i].Hash) continue;
                changed.Add(_shown[i].Bounds);
                changed.Add(_commands[i].Bounds);
            }
        }
        else
        {
            int start = 0, end = 0, shared = Math.Min(before, now);
            while (start < shared && _shown[start].Hash == _commands[start].Hash) start++;
            while (end < shared - start && _shown[before - 1 - end].Hash == _commands[now - 1 - end].Hash) end++;
            for (int i = start; i < before - end; i++) changed.Add(_shown[i].Bounds);
            for (int i = start; i < now - end; i++) changed.Add(_commands[i].Bounds);
        }
        (_shown, _commands) = (_commands, _shown);
    }

    /// <summary>The window is not drawn any more: all it showed has to go.</summary>
    internal void Hide(UiChanges changed)
    {
        foreach (var command in _shown) changed.Add(command.Bounds);
        _shown.Clear();
    }

    /// <summary>Releases the picture once it has been played.</summary>
    internal void DisposeRecording()
    {
        _picture?.Dispose();
        _recorder?.Dispose();
        (_picture, _recorder, _canvas) = (null, null, null);
    }

    public void Dispose() => DisposeRecording();

    // ---- state -----------------------------------------------------------------------------------

    public void Save()
    {
        _states.Push(_state);
        _canvas!.Save();
    }

    public void Restore()
    {
        _canvas!.Restore();
        if (_states.Count > 0) _state = _states.Pop();
    }

    public void ClipRect(SKRect rect)
    {
        _canvas!.ClipRect(rect);
        Clip(Mix(Mix(_state.Hash, 1), rect), rect);
    }

    public void ClipRoundRect(SKRect rect, float radius)
    {
        using var round = new SKRoundRect(rect, radius, radius);
        _canvas!.ClipRoundRect(round, SKClipOperation.Intersect, true);
        Clip(Mix(Mix(Mix(_state.Hash, 2), rect), radius), rect);
    }

    private void Clip(ulong hash, SKRect rect)
    {
        var clip = _state.Clip;
        if (!_state.Turned)
        {
            rect.Inflate(1f, 1f);   // smooth edges
            if (!clip.IntersectsWith(rect)) clip = SKRect.Empty;
            else clip.Intersect(rect);
        }
        _state = _state with { Hash = hash, Clip = clip };
    }

    public void RotateDegrees(float degrees, float x, float y)
    {
        _canvas!.RotateDegrees(degrees, x, y);
        _state = _state with { Hash = Mix(Mix(Mix(Mix(_state.Hash, 3), degrees), x), y), Turned = true };
    }

    /// <summary>
    /// Stands for the shader or filter of the next command's paint, whose contents cannot be read back: a hash of what it was
    /// made from, with <see cref="Key"/>. Without one the command counts as changed every frame.
    /// </summary>
    public void DescribeEffect(ulong key) => _effectKey = key;

    /// <summary>A key for <see cref="DescribeEffect"/>.</summary>
    public static ulong Key(SKRect area, params float[] values)
    {
        ulong hash = Mix(4, area);
        foreach (float value in values) hash = Mix(hash, value);
        return hash;
    }

    // ---- drawing ---------------------------------------------------------------------------------

    public void DrawRect(SKRect rect, SKPaint paint)
    {
        _canvas!.DrawRect(rect, paint);
        Note(Mix(10, rect), rect, paint);
    }

    public void DrawRect(float left, float top, float width, float height, SKPaint paint) =>
        DrawRect(new SKRect(left, top, left + width, top + height), paint);

    public void DrawRoundRect(SKRect rect, float rx, float ry, SKPaint paint)
    {
        _canvas!.DrawRoundRect(rect, rx, ry, paint);
        Note(Mix(Mix(Mix(11, rect), rx), ry), rect, paint);
    }

    public void DrawOval(SKRect rect, SKPaint paint)
    {
        _canvas!.DrawOval(rect, paint);
        Note(Mix(12, rect), rect, paint);
    }

    public void DrawCircle(float x, float y, float radius, SKPaint paint)
    {
        _canvas!.DrawCircle(x, y, radius, paint);
        var rect = new SKRect(x - radius, y - radius, x + radius, y + radius);
        Note(Mix(Mix(13, rect), radius), rect, paint);
    }

    public void DrawCircle(SKPoint center, float radius, SKPaint paint) => DrawCircle(center.X, center.Y, radius, paint);

    public void DrawLine(float x0, float y0, float x1, float y1, SKPaint paint)
    {
        _canvas!.DrawLine(x0, y0, x1, y1, paint);
        Note(Mix(14, new SKRect(x0, y0, x1, y1)), new SKRect(MathF.Min(x0, x1), MathF.Min(y0, y1), MathF.Max(x0, x1), MathF.Max(y0, y1)), paint);
    }

    public void DrawLine(SKPoint a, SKPoint b, SKPaint paint) => DrawLine(a.X, a.Y, b.X, b.Y, paint);

    public void DrawPath(SKPath path, SKPaint paint)
    {
        _canvas!.DrawPath(path, paint);
        ulong hash = Mix(Mix(15, (ulong)path.FillType), (ulong)path.VerbCount << 8 | (uint)path.SegmentMasks);
        foreach (var p in path.Points) hash = Mix(Mix(hash, p.X), p.Y);
        Note(hash, path.Bounds, paint);   // the bounds of all the points, those that steer curves too
    }

    public void DrawImage(SKImage image, SKRect target, SKSamplingOptions sampling, SKPaint paint)
    {
        _canvas!.DrawImage(image, target, sampling, paint);
        Note(Mix(Mix(Mix(16, target), image.UniqueId), (ulong)sampling.GetHashCode()), target, paint);
    }

    /// <summary>One line of text from (<paramref name="x"/>, <paramref name="baseline"/>), <paramref name="width"/> long.</summary>
    public void DrawText(string text, float x, float baseline, float width, SKFont font, SKPaint paint)
    {
        _canvas!.DrawText(text, x, baseline, SKTextAlign.Left, font, paint);
        ulong hash = Mix(Mix(Mix(17, x), baseline), (ulong)font.Handle);   // fonts are kept as long as the UI
        foreach (char c in text) hash = Mix(hash, c);
        float size = font.Size;   // room for letters that lean out of their place, and for accents
        Note(hash, new SKRect(x - size, baseline - size * 1.5f, x + width + size, baseline + size), paint);
    }

    private void Note(ulong hash, SKRect bounds, SKPaint paint)
    {
        hash = Mix(Mix(hash, _state.Hash), (ulong)(uint)paint.Color);
        hash = Mix(hash, (ulong)paint.Style << 8 | (ulong)paint.StrokeCap << 4 | (ulong)paint.StrokeJoin << 1 | (paint.IsAntialias ? 1ul : 0ul));

        float reach = 1.5f;   // smooth edges
        if (paint.Style != SKPaintStyle.Fill)
        {
            hash = Mix(hash, paint.StrokeWidth);
            reach += paint.StrokeWidth * 2f;   // a mitred corner sticks out at most 4 half widths
        }
        bool blurred = paint.MaskFilter != null;
        if (blurred) reach += ShadowReach;
        if (blurred || paint.Shader != null || paint.ColorFilter != null) hash = Mix(hash, _effectKey != 0 ? _effectKey : ++_unique);
        _effectKey = 0;

        var clip = _state.Clip;
        if (!_state.Turned)
        {
            bounds.Inflate(reach, reach);
            // (IntersectsWith is false for empty areas) nothing of it shows, but it keeps its place in the order
            if (!clip.IntersectsWith(bounds)) clip = SKRect.Empty;
            else clip.Intersect(bounds);
        }
        _commands.Add(new Command(hash, clip));
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        hash = (hash ^ value) * 0x9E3779B97F4A7C15ul;
        return hash ^ hash >> 32;
    }

    private static ulong Mix(ulong hash, float value) => Mix(hash, (ulong)BitConverter.SingleToUInt32Bits(value));

    private static ulong Mix(ulong hash, SKRect r) => Mix(Mix(Mix(Mix(hash, r.Left), r.Top), r.Right), r.Bottom);
}

/// <summary>The parts of the UI's picture to draw again, in pixels: a few rectangles that never overlap.</summary>
internal sealed class UiChanges
{
    private const int Most = 12;
    private readonly List<SKRectI> _areas = new();
    private float _scaleX = 1f, _scaleY = 1f;
    private SKRectI _all;

    public IReadOnlyList<SKRectI> Areas => _areas;

    public void Reset(int width, int height, float scaleX, float scaleY)
    {
        _areas.Clear();
        _all = new SKRectI(0, 0, width, height);
        (_scaleX, _scaleY) = (scaleX, scaleY);
    }

    public void AddAll()
    {
        _areas.Clear();
        _areas.Add(_all);
    }

    /// <summary>Adds an area in UI points.</summary>
    public void Add(SKRect r)
    {
        if (r.Width <= 0f || r.Height <= 0f) return;
        var area = new SKRectI(
            Math.Max(_all.Left, (int)MathF.Floor(r.Left * _scaleX)), Math.Max(_all.Top, (int)MathF.Floor(r.Top * _scaleY)),
            Math.Min(_all.Right, (int)MathF.Ceiling(r.Right * _scaleX)), Math.Min(_all.Bottom, (int)MathF.Ceiling(r.Bottom * _scaleY)));
        if (area.Width <= 0 || area.Height <= 0) return;

        // Joined with every area it overlaps, or that costs little more together than apart
        for (int i = 0; i < _areas.Count; i++)
        {
            var other = _areas[i];
            var both = Union(area, other);
            if (!Overlap(area, other) && Size(both) > (Size(area) + Size(other)) * 5 / 4) continue;
            area = both;
            _areas.RemoveAt(i);
            i = -1;   // it grew: look at the others again
        }
        if (_areas.Count < Most)
        {
            _areas.Add(area);
            return;
        }

        // Too many: with the one that grows least
        int best = 0;
        long least = long.MaxValue;
        for (int i = 0; i < _areas.Count; i++)
        {
            long growth = Size(Union(area, _areas[i])) - Size(_areas[i]);
            if (growth < least) (best, least) = (i, growth);
        }
        var joined = Union(area, _areas[best]);
        _areas.RemoveAt(best);
        for (int i = 0; i < _areas.Count; i++)
        {
            if (!Overlap(joined, _areas[i])) continue;
            joined = Union(joined, _areas[i]);
            _areas.RemoveAt(i);
            i = -1;
        }
        _areas.Add(joined);
    }

    private static long Size(SKRectI r) => (long)r.Width * r.Height;

    private static bool Overlap(SKRectI a, SKRectI b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static SKRectI Union(SKRectI a, SKRectI b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
}
