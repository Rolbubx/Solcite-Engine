using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Which OpenGL the engine runs on: 4.3 where the driver has it (compute shaders, storage buffers, indirect drawing), and
/// 4.1 everywhere else, such as macOS, which stops there. Anything that needs 4.3 must check <see cref="HasGL43"/> and
/// keep a way to do without. <c>--gl41</c> forces 4.1 with as few texture units as
/// a Mac has, to test that way on a computer that has more.
/// </summary>
public static class GraphicsApi
{
    private static readonly Version Preferred = new(4, 3), Fallback = new(4, 1);
    private static Version? _version;

    /// <summary>The OpenGL version windows ask for. The first use tries the driver, on the main thread.</summary>
    public static Version Version => _version ??= Choose();

    /// <summary>True if OpenGL 4.3 features may be used; false on the 4.1 fallback.</summary>
    public static bool HasGL43 => Version >= Preferred;

    private static bool Forced41 => Environment.GetCommandLineArgs().Contains("--gl41");

    private static int _textureUnits;

    /// <summary>How many textures a fragment shader can use (needs a current context).</summary>
    public static int TextureUnits
    {
        get
        {
            if (_textureUnits == 0) _textureUnits = Forced41 ? 16 : GL.GetInteger(GetPName.MaxTextureImageUnits);
            return _textureUnits;
        }
    }

    /// <summary>
    /// First line of the engine's own shaders. They can test <c>#if __VERSION__ &gt;= 430</c>, and must also compile as 410.
    /// </summary>
    internal static string EngineGlsl => HasGL43 ? "#version 430 core\n" : CustomGlsl;

    /// <summary>
    /// First line of shaders made by the user: always 410, so a game made on a computer with 4.3 also works on one without
    /// (and names that became keywords in 4.3, like <c>buffer</c> and <c>shared</c>, stay free).
    /// </summary>
    internal const string CustomGlsl = "#version 410 core\n";

    private static Version Choose()
    {
        if (OperatingSystem.IsMacOS()) return Fallback;
        if (Forced41)
        {
            Log.Info("OpenGL 4.1 forced (--gl41).");
            return Fallback;
        }
        if (CanCreate(Preferred)) return Preferred;
        Log.Info("The graphics driver has no OpenGL 4.3: using 4.1.");
        return Fallback;
    }

    /// <summary>Tries a context of that version on a small window that is never shown.</summary>
    private static unsafe bool CanCreate(Version version)
    {
        GLFWProvider.EnsureInitialized();

        // OpenTK's own callback throws, which must not happen through GLFW's native code when a failure is expected.
        GLFWCallbacks.ErrorCallback ignore = (_, _) => { };
        GLFWProvider.SetErrorCallback(ignore);
        try
        {
            GLFW.DefaultWindowHints();
            GLFW.WindowHint(WindowHintBool.Visible, false);
            GLFW.WindowHint(WindowHintClientApi.ClientApi, ClientApi.OpenGlApi);
            GLFW.WindowHint(WindowHintInt.ContextVersionMajor, version.Major);
            GLFW.WindowHint(WindowHintInt.ContextVersionMinor, version.Minor);
            GLFW.WindowHint(WindowHintOpenGlProfile.OpenGlProfile, OpenGlProfile.Core);
            GLFW.WindowHint(WindowHintBool.OpenGLForwardCompat, true);
            var window = GLFW.CreateWindow(16, 16, "", null, null);
            if (window == null) return false;
            GLFW.DestroyWindow(window);
            return true;
        }
        finally
        {
            GLFW.DefaultWindowHints();
            GLFWProvider.SetErrorCallback((code, description) => throw new GLFWException(description, code));
            GC.KeepAlive(ignore);
        }
    }
}
