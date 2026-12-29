using SkiaSharp;
using SolciteEngine.Core;
using SolciteEngine.Editor.Export;
using SolciteEngine.Gui;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Editor;

/// <summary>
/// The build window (<c>--build-helper</c>): every setting of a build, and the build itself. The editor saves, starts it and
/// closes; it opens the editor again once the game is built. It works on the saved game, so no scene is loaded here.
/// </summary>
public sealed class BuildHelper : IDisposable
{
    private const float FooterHeight = 112f;

    private static readonly string[] KindNames = { "Deploy (for players)", "Debug (for testing)" };
    private static readonly string[] KindHelp =
    {
        "No debug tools: F2 (debug window), F5 (reload shaders) and F6 (debug views) do nothing in the game.",
        "Keeps F2 (debug window), F5 (reload shaders) and F6 (debug views). Errors give line numbers, and scripts can use #if DEBUG. Built in a folder of its own, ending in -debug.",
    };
    private static readonly string[] CompilationNames = { "ReadyToRun (trimmed single file)", "Native AOT (machine code)", "Standard (.NET required)" };
    private static readonly string[] PlayerCompilationNames = { "ReadyToRun (ready-made player)", "Native AOT (machine code, downloads the engine)", "Standard (needs the engine's source code)" };
    private static readonly string[] CompilationHelp =
    {
        "A trimmed, precompiled single-file exe. Runs without .NET installed. The IL stays inside, so it can be decompiled.",
        "Real machine code: fastest start, and nothing to decompile into C#. Publishing needs the C++ build tools (Windows: Desktop development with C++; Linux: clang, zlib1g-dev).",
        "Plain .NET assemblies: small and easy to debug, but the player needs the .NET 8 runtime and the code is easy to decompile.",
    };
    private static readonly string[] PackingNames = { "Loose files (no pack)", "Compressed pack, fast", "Compressed pack, smallest" };
    private static readonly string[] PackingHelp =
    {
        "Every model, texture and sound is a file of its own in Assets/Game. Simple, but big, and a lot of files.",
        "One Assets.pak with every asset compressed on its own. The game unpacks a file the first time it needs it (a model with its textures at once), so the start is quick and the download small.",
        "The same pack with stronger compression: a smaller download for a slower build. The work is skipped when no asset changed.",
    };
    private static readonly string[] SplashNames = { "SolciteEngine splash", "My picture (png / jpg)", "None" };

    private readonly Window _window;
    private readonly ProjectPaths _project;
    private readonly BuildSettings _settings;
    private readonly GameBuilder _builder = new();
    private readonly Preview _splashPreview = new(), _iconPreview = new();
    private UiRect _splashBox, _iconBox;   // where the pictures are drawn: an image dropped there goes to that setting
    private Task<IReadOnlyList<string>>? _preparing;   // writes the settings into the generated game, before the build
    private bool _cancelled;
    private int _tab;   // 0: the settings, 1: what the build prints
    private string _message = "";
    private bool _isError;

    public BuildHelper(Window window, ProjectPaths project)
    {
        _window = window;
        _project = project;
        _settings = BuildSettings.Load(project);
        _window.Title = $"Build {project.Name} - SolciteEngine";
    }

    private bool Busy => _preparing != null || _builder.IsRunning;

    public void Draw()
    {
        Advance();

        var g = _window.Ui.Gui;
        var size = _window.Viewport;
        if (g.Begin("BuildSettings", new UiRect(0f, 0f, size.Width, size.Height - FooterHeight), WindowFlags.Fixed | WindowFlags.Panel))
        {
            g.Heading($"Build {_project.Name}");
            if (Busy) _tab = 1;   // the settings are in use
            _tab = g.TabBar("buildtabs", new[] { "Settings", "Output" }, _tab, new[] { IconKind.Gear, IconKind.Text });
            if (_tab == 0) DrawSettings(g);
            else DrawOutput(g);
        }
        g.End();

        if (g.Begin("BuildFooter", new UiRect(0f, size.Height - FooterHeight, size.Width, FooterHeight), WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
            DrawFooter(g);
        g.End();
    }

    // ---- the build ------------------------------------------------------------------------------

    private void StartBuild()
    {
        _settings.Save(_project);
        if (GameBuilder.Refusal(_builder.HasSources, _settings.Compilation) is { } refusal)
        {
            End(refusal, error: true);
            return;
        }
        _cancelled = false;
        _message = "";
        _preparing = Task.Run(() => GameExporter.ApplyBuildSettings(_project));   // a pack can take a while
    }

    private void Cancel()
    {
        _cancelled = true;
        _builder.Cancel();
    }

    /// <summary>Goes on to the next step once the running one has ended.</summary>
    private void Advance()
    {
        if (_preparing is { IsCompleted: true } prepared)
        {
            _preparing = null;
            if (prepared.IsFaulted) End($"Could not prepare the game: {prepared.Exception!.InnerException!.Message}", error: true);
            else if (_cancelled) End("Build cancelled.");
            else
            {
                foreach (var warning in prepared.Result) Log.Warn(warning);
                if (prepared.Result.Count > 0) (_message, _isError) = (string.Join(" ", prepared.Result), true);
                if (_builder.Build(_project, _settings) is { } error) End(error, error: true);
                else _building = true;
            }
        }
        if (!_building || _builder.IsRunning) return;

        _building = false;
        switch (_builder.State)
        {
            case BuildState.Succeeded:
                Log.Info($"Game built in {_builder.Elapsed.TotalSeconds:0} s: {_builder.OutputFolder}");
                End($"Done in {_builder.Elapsed.TotalSeconds:0} s: {_builder.OutputFolder}");
                OpenEditor("--built", _builder.OutputFolder);
                break;
            case BuildState.Cancelled:
                End("Build cancelled.");
                break;
            default:
                foreach (var line in _builder.LastLines(30)) Log.Warn(line);
                End($"Build failed. {_builder.Hint}", error: true);
                break;
        }
    }

    private bool _building;

    private void End(string message, bool error = false) => (_message, _isError) = (message, error);

    private void OpenEditor(params string[] options)
    {
        if (EditorProcess.Start(EditorProcess.Open(_project).Concat(options).ToArray()) is { } error)
            End($"{_message} Could not open the editor: {error}".Trim(), error: true);
        else _window.Close();
    }

    // ---- drawing --------------------------------------------------------------------------------

    private void DrawFooter(Gui.Gui g)
    {
        if (Busy)
        {
            g.TextWrapped(_preparing != null ? "Preparing the game..." : $"Building for {_settings.TargetPlatform()}... {_builder.Elapsed.TotalSeconds:0} s");
            g.TextWrapped("The editor opens again when the build is finished.", dim: true);
            if (g.Button(_cancelled ? "Cancelling..." : "Cancel", 160f, ButtonStyle.Danger)) Cancel();
            return;
        }

        if (_message.Length > 0) g.TextStatus(_message, _isError);
        else g.TextWrapped("The editor opens again when the build is finished.", dim: true);
        g.Spacing(4f);
        if (g.Button("Build game", 160f, ButtonStyle.Primary)) StartBuild();
        g.SameLine();
        if (g.Button("Back to the editor", 160f)) OpenEditor();
    }

    private void DrawOutput(Gui.Gui g)
    {
        var lines = _builder.LastLines(_builder.IsRunning ? 9 : 60);   // running: what fits, so the newest is in view
        if (_builder.State == BuildState.Failed && lines.Where(l => l.Contains("error ")).Distinct().ToArray() is { Length: > 0 } errors) lines = errors;
        if (lines.Length == 0) g.TextDim(_preparing != null ? "Writing the settings and packing the assets..." : "Nothing yet: press Build game.");
        foreach (var line in lines) g.TextWrapped(line.Trim(), dim: true);
    }

    /// <summary>Every setting of the build. A new one goes in <see cref="BuildSettings"/>, and gets its section here.</summary>
    private void DrawSettings(Gui.Gui g)
    {
        bool changed = false;
        DrawKind(g, ref changed);
        DrawPlatform(g, ref changed);
        DrawAssets(g, ref changed);
        DrawExecutable(g, ref changed);
        DrawDisplay(g, ref changed);
        DrawSplashScreen(g, ref changed);
        if (changed) _settings.Save(_project);
    }

    private void DrawKind(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Build type");
        int kind = (int)_settings.Kind;
        if (g.Combo("Build type", ref kind, KindNames))
        {
            _settings.Kind = (BuildKind)kind;
            _settings.Optimize = null;   // what is usual for this type
            changed = true;
        }
        g.TextWrapped(KindHelp[(int)_settings.Kind], dim: true);

        bool optimize = _settings.IsOptimized;
        if (g.Checkbox("Optimize the code", ref optimize))
        {
            _settings.Optimize = optimize;
            changed = true;
        }
        g.TextWrapped(_builder.HasSources
            ? "On: the fastest game, for a longer build. Off: a quick build, but a slower start and slower scripts."
            : "On: faster scripts. Off: easier to debug. The engine itself is always optimized.", dim: true);
    }

    private void DrawPlatform(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Platform");
        string current = _settings.TargetPlatform();
        int platform = Math.Max(0, Array.FindIndex(GameBuilder.Platforms, p => p.Rid == current));
        if (g.Combo("Platform", ref platform, GameBuilder.Platforms.Select(p => p.Name).ToArray()))
        {
            _settings.Platform = GameBuilder.Platforms[platform].Rid;
            changed = true;
        }

        if (!_builder.HasSources)
            g.TextWrapped("The game is made from a ready-made player. The first build for a platform downloads its player (about 50 MB). macOS needs the engine's source code.", dim: true);
        int type = (int)_settings.Compilation;
        if (g.Combo("Compilation type", ref type, _builder.HasSources ? CompilationNames : PlayerCompilationNames))
        {
            _settings.Compilation = (CompilationType)type;
            changed = true;
            _message = "";   // a refusal of the earlier choice no longer holds
        }
        if (GameBuilder.Refusal(_builder.HasSources, _settings.Compilation) is { } refusal)
        {
            g.TextStatus(refusal, true);
            return;
        }
        if (!_builder.HasSources && _settings.Compilation == CompilationType.NativeAot)
        {
            if (NativeAotExporter.Refusal(_settings.TargetPlatform()) is { } wrongSystem) g.TextStatus(wrongSystem, true);
            g.TextWrapped(CompilationHelp[(int)CompilationType.NativeAot], dim: true);
            g.TextWrapped("Every build downloads the engine's source code and the compiler (several hundred MB, and the .NET SDK if this computer has none), then deletes them. It takes several minutes.", dim: true);
            return;
        }
        if (!_builder.HasSources)
        {
            g.TextWrapped("The game runs without .NET installed: the engine in the player is already compiled, and .NET compiles your scripts when the game starts.", dim: true);
            return;
        }
        g.TextWrapped(_settings.Compilation == CompilationType.ReadyToRun && !_settings.IsOptimized
            ? "A single-file exe that runs without .NET installed. Not optimized, so it is neither trimmed nor precompiled."
            : CompilationHelp[(int)_settings.Compilation], dim: true);
    }

    private void DrawAssets(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Assets");
        int packing = (int)_settings.Packing;
        if (g.Combo("Assets", ref packing, PackingNames))
        {
            _settings.Packing = (AssetPacking)packing;
            changed = true;
        }
        g.TextWrapped(PackingHelp[(int)_settings.Packing], dim: true);
        if (_settings.Packing == AssetPacking.Loose) return;

        bool prefetch = _settings.PackPrefetch;
        if (g.Checkbox("Unpack in the background", ref prefetch))
        {
            _settings.PackPrefetch = prefetch;
            changed = true;
        }
        g.TextWrapped("While the game runs, spare threads unpack the rest of the pack so later loads find the files ready. Unpacked files are kept in a cache folder, so the next start is instant.", dim: true);
    }

    private void DrawExecutable(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Executable");
        string exe = _settings.ExeName;
        if (g.InputText("Name", ref exe, BuildSettings.DefaultExeName))
        {
            _settings.ExeName = exe;
            changed = true;
        }
        g.TextWrapped($"The game is published as {_settings.ExecutableName()}.exe (no extension on Linux). Its window is called \"{_settings.WindowTitle(_project.Name)}\".", dim: true);

        string icon = _settings.Icon;
        if (g.InputText("Icon", ref icon, "drop a .png / .jpg / .ico here"))
        {
            _settings.Icon = icon;
            changed = true;
        }
        DrawPicture(g, _iconPreview, _settings.ResolveIcon(_project), 72f, out _iconBox);
        g.TextWrapped("The Windows exe's icon and the game window's icon. Drop a picture onto the frame above (square, 256 x 256 or more is best).", dim: true);
    }

    private static readonly (int Width, int Height)[] Sizes = { (0, 0), (1280, 720), (1366, 768), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160) };

    private void DrawDisplay(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Display");
        bool fullscreen = _settings.Fullscreen;
        if (g.Checkbox("Start in full screen", ref fullscreen))
        {
            _settings.Fullscreen = fullscreen;
            changed = true;
        }

        // A size typed into build.json that is not in the list stays, shown as its own entry
        var sizes = Sizes.ToList();
        var current = (_settings.Width, _settings.Height);
        if (!sizes.Contains(current)) sizes.Add(current);
        var names = sizes.Select(s => s.Width > 0 && s.Height > 0 ? $"{s.Width} x {s.Height}"
            : fullscreen ? "The screen's own" : "1280 x 720 (default)").ToArray();
        int size = sizes.IndexOf(current);
        if (g.Combo("Resolution", ref size, names))
        {
            (_settings.Width, _settings.Height) = sizes[size];
            changed = true;
        }

        bool vsync = _settings.VSync;
        if (g.Checkbox("VSync", ref vsync))
        {
            _settings.VSync = vsync;
            changed = true;
        }
        g.TextWrapped("How the game starts. A script can change them: Game.Fullscreen, Game.SetResolution(width, height), Game.VSync.", dim: true);
    }

    private void DrawSplashScreen(Gui.Gui g, ref bool changed)
    {
        g.SeparatorText("Splash screen");
        int splash = (int)_settings.Splash;
        if (g.Combo("Splash screen", ref splash, SplashNames))
        {
            _settings.Splash = (SplashMode)splash;
            changed = true;
        }
        if (_settings.Splash == SplashMode.Image)
        {
            string image = _settings.SplashImage;
            if (g.InputText("Picture", ref image, "drop a .png / .jpg here"))
            {
                _settings.SplashImage = image;
                changed = true;
            }
            DrawPicture(g, _splashPreview, _settings.ResolveSplashImage(_project), 120f, out _splashBox);
            g.TextWrapped("Drop a png or jpg onto the frame above to use it. It is copied into the project's Splash folder.", dim: true);
        }
        else if (_settings.Splash == SplashMode.None)
            g.TextWrapped("The game starts straight away. A script can also end the default splash early with Game.SplashScreen.IsActive = false.", dim: true);
        else
            g.TextWrapped("The engine's logo, a status line and a progress bar (2 seconds).", dim: true);
    }

    /// <summary>A picture of the settings, reloaded when its file changes.</summary>
    private sealed class Preview : IDisposable
    {
        private string _path = "";
        public SKImage? Image { get; private set; }

        public void Show(string? file)
        {
            if ((file ?? "") == _path) return;
            Dispose();
            _path = file ?? "";
            try { if (file != null) Image = SKImage.FromEncodedData(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Image = null; }
        }

        public void Dispose()
        {
            Image?.Dispose();
            Image = null;
        }
    }

    private static void DrawPicture(Gui.Gui g, Preview preview, string? file, float height, out UiRect box)
    {
        preview.Show(file);
        box = g.Reserve(0f, height);
        if (preview.Image is not { } image)
        {
            g.ImageRect(box, null, SKColors.White, g.Theme.Rounding);
            return;
        }
        float scale = MathF.Min(box.Width / image.Width, box.Height / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        g.ImageRect(new UiRect(box.CenterX - w * 0.5f, box.CenterY - h * 0.5f, w, h), image, SKColors.White, g.Theme.Rounding);
    }

    // ---- dropped pictures -----------------------------------------------------------------------

    /// <summary>
    /// An image dropped onto the icon's frame becomes the icon, anywhere else it becomes the splash picture. It is copied into
    /// the project (assets/Icon or assets/Splash).
    /// </summary>
    public void OnFileDrop(string[] files)
    {
        if (Busy || _tab != 0) return;
        foreach (var file in files)
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            bool toIcon = Inside(_iconBox, _window.MousePosition);
            if (!(extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" || (extension == ".ico" && toIcon)))
            {
                End("Drop a picture: a .png or a .jpg.", error: true);
                continue;
            }
            UsePicture(file, toIcon);
        }
    }

    private void UsePicture(string file, bool toIcon)
    {
        string category = toIcon ? "Icon" : "Splash";
        try
        {
            string folder = Path.Combine(_project.Assets, category);
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, Path.GetFileName(file));
            if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(file, target, overwrite: true);
            string relative = category + "/" + Path.GetFileName(file);
            if (toIcon) _settings.Icon = relative;
            else (_settings.Splash, _settings.SplashImage) = (SplashMode.Image, relative);
            _settings.Save(_project);
            End($"{(toIcon ? "Icon" : "Splash picture")} set to {Path.GetFileName(file)}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            End($"Could not copy the picture: {e.Message}", error: true);
        }
    }

    private static bool Inside(UiRect r, Vector2 p) => p.X >= r.X && p.X <= r.Right && p.Y >= r.Y && p.Y <= r.Bottom;

    /// <summary>The window closes: a build does not go on without it.</summary>
    public void Dispose()
    {
        _builder.Cancel();
        _builder.Wait(TimeSpan.FromSeconds(30));
        _splashPreview.Dispose();
        _iconPreview.Dispose();
    }
}
