using System.Diagnostics;
using System.Runtime.InteropServices;
using SolciteEngine.Core;
using SolciteEngine.Gui;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SkiaSharp;

namespace SolciteEngine.Utils;

/// <summary>The window a player sees after a crash: what happened, and the report to send to the game's developer.</summary>
internal sealed class CrashReportWindow : GameWindow
{
    private readonly string _report, _game, _text, _error;
    private readonly int _maxFrames;
    private readonly string? _screenshot;
    private UiHost _ui = null!;
    private SKImage? _icon;
    private bool _copied;
    private int _frames;

    /// <param name="maxFrames">Closes after this many frames and saves <paramref name="screenshot"/> (tests).</param>
    public CrashReportWindow(string report, string game, int maxFrames = 0, string? screenshot = null)
        : base(GameWindowSettings.Default, new NativeWindowSettings
        {
            ClientSize = new Vector2i(640, 440),
            Title = "Solcite Crash Report",
            API = ContextAPI.OpenGL,
            APIVersion = GraphicsApi.Version,
            Profile = ContextProfile.Core,
            Flags = ContextFlags.ForwardCompatible,
            AutoLoadBindings = false,
        })
    {
        GL.LoadBindings(new GLFWBindingsContext());
        (_report, _game, _maxFrames, _screenshot) = (report, game, maxFrames, screenshot);
        _text = File.Exists(report) ? File.ReadAllText(report) : "The report could not be read.";
        _error = ErrorLine(_text);
        UpdateFrequency = 30;
    }

    /// <summary>The first line of the report's error, the one that says what went wrong.</summary>
    internal static string ErrorLine(string report)
    {
        var lines = report.ReplaceLineEndings("\n").Split('\n');
        int at = Array.IndexOf(lines, "---- Error ----");
        string line = at >= 0 && at + 1 < lines.Length ? lines[at + 1] : "";
        return line.Length > 220 ? line[..220] + "..." : line;
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        VSync = VSyncMode.On;
        _ui = new UiHost(this);
        using var stream = typeof(CrashReportWindow).Assembly.GetManifestResourceStream("SolciteEngine.crash-report.png");
        if (stream == null) return;
        _icon = SKImage.FromEncodedData(stream);
        using var bitmap = SKBitmap.FromImage(_icon);
        using var rgba = bitmap.Copy(SKColorType.Rgba8888);
        var pixels = new byte[rgba.Width * rgba.Height * 4];
        Marshal.Copy(rgba.GetPixels(), pixels, 0, pixels.Length);
        Icon = new WindowIcon(new OpenTK.Windowing.Common.Input.Image(rgba.Width, rgba.Height, pixels));
    }

    protected override void OnRenderFrame(FrameEventArgs args)
    {
        base.OnRenderFrame(args);
        var fb = FramebufferSize;
        GL.Viewport(0, 0, fb.X, fb.Y);
        GL.ClearColor(0.07f, 0.07f, 0.08f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _ui.Begin((float)args.Time);
        var g = _ui.Gui;
        float width = MathF.Max(200f, ClientSize.X - 32f);
        if (g.Begin("CrashReport", new UiRect(16f, 16f, width, ClientSize.Y - 32f), WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            if (_icon != null) g.DrawPicture(new UiRect(16f + (width - 112f) * 0.5f, 28f, 112f, 112f), _icon);
            g.Dummy(1f, 132f);
            g.Heading($"{_game} crashed");
            g.Spacing(6f);
            g.TextWrapped("A report was saved on this computer. Nothing is sent automatically: copy it, or open its folder, and send it to the game's developer.");
            g.Spacing(8f);
            if (_error.Length > 0) g.TextWrapped(_error, dim: true);
            g.Spacing(12f);
            if (g.Button(_copied ? "Copied" : "Copy report", 160f))
            {
                ClipboardString = _text;
                _copied = true;
            }
            g.SameLine();
            if (g.Button("Open folder", 160f)) OpenFolder();
            g.SameLine();
            if (g.Button("Close", 160f)) Close();
        }
        g.End();
        _ui.End();

        if (_maxFrames > 0 && ++_frames >= _maxFrames)
        {
            if (_screenshot != null) SaveScreenshot(_screenshot);
            Close();
        }
        SwapBuffers();
    }

    private void OpenFolder()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_report)!) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Could not open the folder of {_report}: {e.Message}");
        }
    }

    private void SaveScreenshot(string file)
    {
        int w = FramebufferSize.X, h = FramebufferSize.Y;
        var pixels = new byte[w * h * 4];
        GL.ReadPixels(0, 0, w, h, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        using var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (int row = 0; row < h; row++) pixels.AsSpan((h - 1 - row) * w * 4, w * 4).CopyTo(bitmap.GetPixelSpan()[(row * w * 4)..]);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(file, data.ToArray());
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        _ui.MouseDown((int)e.Button);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        _ui.MouseUp((int)e.Button);
    }

    protected override void OnKeyDown(KeyboardKeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Keys.Escape) Close();
    }

    protected override void OnUnload()
    {
        base.OnUnload();
        _icon?.Dispose();
        _ui.Dispose();
    }
}
