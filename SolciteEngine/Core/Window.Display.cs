using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Monitor = OpenTK.Windowing.GraphicsLibraryFramework.Monitor;

namespace SolciteEngine.Core;

/// <summary>Full screen, resolution and VSync of the game's window. The editor's own window is never changed by them.</summary>
public sealed partial class Window
{
    private Vector2i _defaultSize, _windowedPosition;
    private Vector2i? _resolution;          // null: the default size in a window, the desktop's in full screen
    private bool _fullscreen, _inFullscreen, _displayDirty;
    private bool? _vsyncBeforeScripts;

    /// <summary>The build's "VSync" setting: whether frames wait for the screen when the game starts.</summary>
    public bool StartWithVSync { get; set; } = true;

    /// <summary>The game covers the whole screen. Applied at the end of the frame (built game only).</summary>
    public bool Fullscreen
    {
        get => _fullscreen;
        set
        {
            if (value == _fullscreen) return;
            _fullscreen = value;
            _displayDirty = true;
        }
    }

    /// <summary>
    /// The size of the picture: the window's, or the screen mode in full screen. Set it with <see cref="SetResolution"/>.
    /// </summary>
    public Vector2i Resolution => (IsEditor || _displayDirty) && _resolution is { } wanted ? wanted : ClientSize;

    /// <summary>Asks for a size. In full screen the screen takes the closest mode it has.</summary>
    public void SetResolution(int width, int height)
    {
        _resolution = new Vector2i(Math.Clamp(width, 320, 16384), Math.Clamp(height, 200, 16384));
        _displayDirty = true;
    }

    /// <summary>The sizes the screen the window is on can show in full screen, smallest first.</summary>
    public IReadOnlyList<Vector2i> ScreenResolutions => Monitors.GetMonitorFromWindow(this).SupportedVideoModes
        .Select(mode => new Vector2i(mode.Width, mode.Height))
        .Distinct().OrderBy(size => size.X).ThenBy(size => size.Y).ToArray();

    internal bool VSyncOn
    {
        get => VSync != VSyncMode.Off;
        set
        {
            _vsyncBeforeScripts ??= VSyncOn;
            VSync = value ? VSyncMode.On : VSyncMode.Off;
        }
    }

    /// <summary>Forgets what scripts asked for, when the editor stops playing.</summary>
    internal void ResetDisplay()
    {
        _fullscreen = false;
        _resolution = null;
        _displayDirty = false;
        if (_vsyncBeforeScripts is { } vsync) VSync = vsync ? VSyncMode.On : VSyncMode.Off;
        _vsyncBeforeScripts = null;
    }

    private unsafe void ApplyDisplay()
    {
        _displayDirty = false;
        if (IsEditor) return;
        if (!_fullscreen && !_inFullscreen && _resolution == null) return;   // nothing was asked for

        var monitor = Monitors.GetMonitorFromWindow(this);
        var screen = monitor.Handle.ToUnsafePtr<Monitor>();
        if (_fullscreen)
        {
            if (!_inFullscreen) TryPlace(() => _windowedPosition = Location);
            // Entering with no size asked for: the mode the desktop is in now
            var desktop = GLFW.GetVideoMode(screen);
            var size = _resolution ?? new Vector2i(desktop->Width, desktop->Height);
            GLFW.SetWindowMonitor(WindowPtr, screen, 0, 0, size.X, size.Y, GLFW.DontCare);
        }
        else
        {
            var size = _resolution ?? _defaultSize;
            if (_inFullscreen)
                GLFW.SetWindowMonitor(WindowPtr, null, _windowedPosition.X, _windowedPosition.Y, size.X, size.Y, GLFW.DontCare);
            else
                ClientSize = size;
            // Centred on its screen, the title bar kept in reach when the window is as big as the screen
            var area = monitor.ClientArea;
            TryPlace(() => Location = new Vector2i(area.Min.X + Math.Max(0, (area.Size.X - size.X) / 2),
                area.Min.Y + Math.Max(32, (area.Size.Y - size.Y) / 2)));
        }
        _inFullscreen = _fullscreen;
        VSync = VSync;   // some drivers forget the swap interval on a mode change
        _skipNextMouseDelta = true;
    }

    // Wayland does not let a window know or choose where it is
    private static void TryPlace(Action place)
    {
        try { place(); }
        catch (GLFWException) { }
    }
}
