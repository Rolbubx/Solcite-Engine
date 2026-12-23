using System.Diagnostics;
using OpenTK.Graphics.OpenGL4;
using SolciteEngine.Effects;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>What an offline render makes: the film's size, length and quality, and where it goes.</summary>
public sealed class OfflineRenderSettings
{
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 30;
    public int Frames { get; set; } = 240;

    /// <summary>Times every frame is drawn and averaged (temporal anti-aliasing, global illumination, clouds converge).</summary>
    public int Samples { get; set; } = 8;

    /// <summary>The render is made this many times larger than the film and shrunk (1 or 2, up to 4).</summary>
    public int SuperSampling { get; set; } = 1;

    public int Crf { get; set; } = 14;

    /// <summary>The .mp4 to write. Without an ffmpeg, a folder of PNG frames named after it is written instead.</summary>
    public string OutputFile { get; set; } = "render.mp4";

    /// <summary>When set, every <see cref="PreviewEvery"/>th finished frame is also saved here as a small JPEG (<c>frame_00012.jpg</c>), with <c>progress.json</c> beside it, to follow a long render from outside.</summary>
    public string? PreviewFolder { get; set; }

    public int PreviewEvery { get; set; } = 6;

    /// <summary>Clamps everything to values that work (even sizes for h264, sensible limits).</summary>
    public OfflineRenderSettings Normalized()
    {
        Width = Math.Clamp(Width, 16, 8192) & ~1;
        Height = Math.Clamp(Height, 16, 8192) & ~1;
        Fps = Math.Clamp(Fps, 1, 120);
        Frames = Math.Max(1, Frames);
        Samples = Math.Clamp(Samples, 1, 256);
        SuperSampling = Math.Clamp(SuperSampling, 1, 4);
        Crf = Math.Clamp(Crf, 0, 51);
        return this;
    }
}

/// <summary>Command-line overrides of a render's settings (<c>--render-size</c>, <c>--render-seconds</c>...); null = keep the script's value.</summary>
public sealed class RenderOverrides
{
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Fps { get; set; }
    public int? Samples { get; set; }
    public int? SuperSampling { get; set; }
    public float? Seconds { get; set; }

    /// <summary>Folder for JPEG previews and progress.json while rendering (<c>--render-preview</c>).</summary>
    public string? PreviewFolder { get; set; }

    public int? PreviewEvery { get; set; }

    public void Apply(OfflineRenderSettings settings)
    {
        if (Width is { } w) settings.Width = w;
        if (Height is { } h) settings.Height = h;
        if (Fps is { } fps) settings.Fps = fps;
        if (Samples is { } samples) settings.Samples = samples;
        if (SuperSampling is { } ss) settings.SuperSampling = ss;
        if (PreviewFolder != null) settings.PreviewFolder = PreviewFolder;
        if (PreviewEvery is { } every) settings.PreviewEvery = every;
    }
}

/// <summary>
/// A render in progress: the window hands it one frame of the film per window frame. For every film frame the world is
/// stepped by exactly 1/fps second (so what the scripts do does not depend on how slow the drawing is), then drawn
/// <see cref="OfflineRenderSettings.Samples"/> times at the film's resolution (or larger) with every quality setting
/// raised, read back and sent to ffmpeg. It takes its time on purpose.
/// </summary>
public sealed class OfflineRender : IDisposable
{
    private readonly Window _window;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Framebuffer? _target;
    private VideoEncoder? _encoder;
    private byte[] _pixels = Array.Empty<byte>();
    private string? _frameFolder;
    private readonly List<(PostEffect effect, string name, object? value)> _savedParameters = new();
    private int _savedQuality;
    private bool _savedAdaptive, _begun, _disposed;
    private int _renderWidth, _renderHeight;

    public OfflineRender(Window window, OfflineRenderSettings settings)
    {
        _window = window;
        Settings = settings.Normalized();
    }

    public OfflineRenderSettings Settings { get; }

    /// <summary>Frames finished so far.</summary>
    public int Frame { get; private set; }

    public int TotalFrames => Settings.Frames;

    public bool Finished { get; private set; }
    public bool Cancelled { get; private set; }

    /// <summary>Why the render failed (null when it did not).</summary>
    public string? Error { get; private set; }

    /// <summary>The file (or the folder of frames) that was written; set when the render finished well.</summary>
    public string? ResultPath { get; private set; }

    /// <summary>One line telling how it ended (shown in the editor).</summary>
    public string Summary { get; private set; } = "";

    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>Estimated time left, from the speed so far.</summary>
    public TimeSpan Remaining => Frame == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(_clock.Elapsed.TotalSeconds / Frame * (TotalFrames - Frame));

    /// <summary>The size the scene is really drawn at (the film's size times the super-sampling).</summary>
    public (int width, int height) RenderSize => (Settings.Width * Settings.SuperSampling, Settings.Height * Settings.SuperSampling);

    /// <summary>The finished frame, for a preview on screen (0 before the first one).</summary>
    public Framebuffer? Target => _target;

    public void Cancel() => Cancelled = true;

    // ---- one step ----------------------------------------------------------------------------------

    /// <summary>Makes one film frame (or finishes the job). Called by the window once per window frame.</summary>
    internal void Step()
    {
        if (Finished) return;
        try
        {
            if (!_begun && !Begin()) return;
            if (Cancelled) { End("Render cancelled."); return; }
            if (Frame >= TotalFrames) { Complete(); return; }

            _window.AdvanceWorld(1f / Settings.Fps);

            var camera = _window.Camera;
            camera.AspectRatio = (float)Settings.Width / Settings.Height;
            _window.Renderer.OutputOffset = default;
            for (int s = 0; s < Settings.Samples; s++) _window.Renderer.Render(_window.Scene, camera);

            if (!WriteFrame()) { Fail(_encoder != null ? $"ffmpeg stopped: {_encoder.Log.Trim()}" : "Could not write the frame."); return; }
            if (Settings.PreviewFolder != null && (Frame % Math.Max(1, Settings.PreviewEvery) == 0 || Frame == TotalFrames - 1)) SavePreview();
            Frame++;
            if (Frame % 10 == 0) Log.Info($"Render: frame {Frame}/{TotalFrames}, {FormatTime(_clock.Elapsed)} elapsed, about {FormatTime(Remaining)} left.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail(e.Message);
        }
    }

    private bool Begin()
    {
        _begun = true;
        var (rw, rh) = RenderSize;
        _renderWidth = rw;
        _renderHeight = rh;
        var renderer = _window.Renderer;

        _target = Framebuffer.CreateColor(rw, rh, 0, hdr: false, DepthMode.None);
        if (!_target.IsComplete) { Fail($"The graphics card cannot make a {rw}x{rh} render target. Lower the resolution or the super-sampling."); return false; }
        _pixels = new byte[rw * rh * 4];

        // Output: an mp4 through ffmpeg, or a folder of PNG frames when there is no ffmpeg.
        string? ffmpeg = VideoEncoder.FindFfmpeg();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(Settings.OutputFile))!);
        if (ffmpeg != null)
        {
            _encoder = VideoEncoder.Start(ffmpeg, rw, rh, Settings.Width, Settings.Height, Settings.Fps, Settings.Crf, Settings.OutputFile);
            if (_encoder == null) { Fail("ffmpeg could not be started."); return false; }
            Log.Info($"Render: {Settings.Frames} frames, {Settings.Width}x{Settings.Height} at {Settings.Fps} fps, {Settings.Samples} samples per frame{(Settings.SuperSampling > 1 ? $", drawn at {rw}x{rh}" : "")} -> {Settings.OutputFile}");
        }
        else
        {
            _frameFolder = Path.ChangeExtension(Path.GetFullPath(Settings.OutputFile), null) + "_frames";
            Directory.CreateDirectory(_frameFolder);
            Log.Warn($"ffmpeg not found (put it on the PATH, next to the editor, or set SOLCITE_FFMPEG): writing PNG frames to {_frameFolder} instead of an mp4.");
        }

        // Quality up for the render: no adaptive lowering, the best level, and denser rays for the screen-space effects.
        _savedQuality = renderer.Quality;
        _savedAdaptive = renderer.AdaptiveQuality;
        renderer.AdaptiveQuality = false;
        renderer.Quality = 0;
        Raise("Ssgi", "Rays", 16);
        Raise("Ssgi", "Steps", 16);
        Raise("Ssr", "Steps", 96);

        renderer.FillSaail = true;
        renderer.FillGeometry = true;
        renderer.Post.FinalTarget = _target;
        renderer.Resize(rw, rh);
        _window.Game.IsRendering = true;
        return true;
    }

    private void Raise(string effectName, string parameter, int value)
    {
        var effect = _window.Renderer.Post.Effects.FirstOrDefault(e => e.Name == effectName);
        if (effect == null) return;
        _savedParameters.Add((effect, parameter, effect.GetParameter(parameter)));
        effect.SetParameter(parameter, Math.Max(value, Convert.ToInt32(effect.GetParameter(parameter) ?? 0)));
    }

    /// <summary>Reads the frame just drawn and hands it to ffmpeg (or saves it as a PNG).</summary>
    private bool WriteFrame()
    {
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _target!.Handle);
        GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
        GL.ReadPixels(0, 0, _renderWidth, _renderHeight, PixelFormat.Rgba, PixelType.UnsignedByte, _pixels);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);

        if (_encoder != null) return _encoder.WriteFrame(_pixels);

        using var bitmap = new SkiaSharp.SKBitmap(_renderWidth, _renderHeight, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
        var target = bitmap.GetPixelSpan();
        int row = _renderWidth * 4;
        for (int y = 0; y < _renderHeight; y++)   // GL rows go bottom-up
            _pixels.AsSpan((_renderHeight - 1 - y) * row, row).CopyTo(target.Slice(y * row, row));
        SkiaSharp.SKBitmap output = bitmap;
        SkiaSharp.SKBitmap? resized = null;
        if (_renderWidth != Settings.Width || _renderHeight != Settings.Height)
            output = resized = bitmap.Resize(new SkiaSharp.SKImageInfo(Settings.Width, Settings.Height), SkiaSharp.SKFilterQuality.High);
        using (resized)
        {
            using var stream = File.Create(Path.Combine(_frameFolder!, $"frame_{Frame + 1:00000}.png"));
            output.Encode(stream, SkiaSharp.SKEncodedImageFormat.Png, 100);
        }
        return true;
    }

    /// <summary>Saves the frame in <see cref="_pixels"/> as a 640-wide JPEG and rewrites progress.json.</summary>
    private void SavePreview()
    {
        string folder = Settings.PreviewFolder!;
        Directory.CreateDirectory(folder);
        using var bitmap = new SkiaSharp.SKBitmap(_renderWidth, _renderHeight, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
        var target = bitmap.GetPixelSpan();
        int row = _renderWidth * 4;
        for (int y = 0; y < _renderHeight; y++)
            _pixels.AsSpan((_renderHeight - 1 - y) * row, row).CopyTo(target.Slice(y * row, row));
        int w = Math.Min(640, _renderWidth), h = Math.Max(1, _renderHeight * w / _renderWidth);
        using var small = bitmap.Resize(new SkiaSharp.SKImageInfo(w, h), SkiaSharp.SKFilterQuality.High);
        using (var stream = File.Create(Path.Combine(folder, $"frame_{Frame:00000}.jpg")))
            small.Encode(stream, SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllText(Path.Combine(folder, "progress.json"),
            $"{{\"frame\":{Frame + 1},\"total\":{TotalFrames},\"elapsedSeconds\":{_clock.Elapsed.TotalSeconds:0},\"remainingSeconds\":{Remaining.TotalSeconds:0},\"fps\":{Settings.Fps},\"width\":{Settings.Width},\"height\":{Settings.Height},\"samples\":{Settings.Samples}}}");
    }

    // ---- the end -------------------------------------------------------------------------------------

    private void Complete()
    {
        string took = Format(_clock.Elapsed);
        if (_encoder != null)
        {
            if (!_encoder.Finish()) { Fail($"ffmpeg did not finish the video. {_encoder.Log.Trim()}"); return; }
            ResultPath = Path.GetFullPath(Settings.OutputFile);
            End($"Rendered {Frame} frames in {took}: {ResultPath}");
        }
        else
        {
            ResultPath = _frameFolder;
            End($"Rendered {Frame} frames in {took} as PNG files in {_frameFolder} (install ffmpeg to get an mp4: ffmpeg -framerate {Settings.Fps} -i frame_%05d.png -c:v libx264 -pix_fmt yuv420p out.mp4).");
        }
    }

    private void Fail(string error)
    {
        Error = error;
        _encoder?.Abort();
        End("Render failed: " + error);
    }

    private void End(string summary)
    {
        Summary = summary;
        Finished = true;
        if (Cancelled && ResultPath == null) _encoder?.Abort();
        Restore();
        Log.Info(summary);
    }

    /// <summary>Puts the renderer back as the editor had it.</summary>
    private void Restore()
    {
        if (!_begun) return;
        var renderer = _window.Renderer;
        renderer.FillSaail = false;
        renderer.FillGeometry = false;
        renderer.Post.FinalTarget = null;
        renderer.Quality = _savedQuality;
        renderer.AdaptiveQuality = _savedAdaptive;
        foreach (var (effect, name, value) in _savedParameters) effect.SetParameter(name, value);
        _savedParameters.Clear();
        _window.Game.IsRendering = false;
        _window.ResetRenderSize();
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.TotalSeconds:0.#}s";

    public static string FormatTime(TimeSpan t) => Format(t);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!Finished) { Cancelled = true; _encoder?.Abort(); Restore(); }
        _encoder?.Dispose();
        _target?.Dispose();
        _target = null;
    }
}
