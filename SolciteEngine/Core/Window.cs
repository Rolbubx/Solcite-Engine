using System.Diagnostics;
using SolciteEngine.Editor;
using SolciteEngine.UI;
using SolciteEngine.Utils;
using SolciteEngine.Gui;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SolciteEngine.Core;

/// <summary>
/// Application window: owns the scene, camera, renderer and UI, and runs the update/render loop.
/// F1 toggles mouse capture, F3 shows the debug overlay, F5 reloads shaders. Hold right mouse to look around.
/// </summary>
public sealed partial class Window : GameWindow
{
    private readonly GLDebugger _glDebugger = new();
    private readonly int _maxFrames;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Command line "--screenshot file.png" (with "--frames N"): saves the last frame before closing.</summary>
    public string? ScreenshotPath { get; set; }

    /// <summary>Command line "--menu name": the editor opens that toolbar menu (projects, vcs, settings) on its first frame.</summary>
    public string? StartMenu { get; set; }

    /// <summary>Command line "--collab-host port [code]" or "--collab-join host:port code": the editor starts (or joins) a collaboration session at once.</summary>
    public string? CollabCommand { get; set; }

    /// <summary>The editor serves its MCP tools on this port (0 = not at all). Set by <c>--mcp</c>.</summary>
    public int McpPort { get; set; }

    /// <summary>Command line "--novsync": measure raw speed instead of the 60 fps cap.</summary>
    public bool UncappedFps { get; set; }
    private int _frameCount;
    private bool _skipNextMouseDelta;

    internal Gamepads Gamepads { get; } = new();
    private bool _lookHeld;
    private Vector2i _renderSize;
    private float _lastDelta = 1f / 60f;

    private static readonly Keys[] AllKeys = Enum.GetValues<Keys>().Where(k => k != Keys.Unknown).ToArray();

    /// <summary>The active scene: the one updated and drawn. Change it with <see cref="Scenes"/>.</summary>
    public Scene Scene { get; private set; } = new();

    /// <summary>The game's named scenes (see <see cref="SceneManager"/>).</summary>
    public SceneManager Scenes { get; }

    /// <summary>The API scripts use (time, input, finding and spawning objects).</summary>
    public Scripting.Game Game { get; }
    public Camera Camera { get; private set; } = null!;
    public Renderer Renderer { get; private set; } = null!;

    /// <summary>The Skia-based UI shared by the debug panels, the editor and the game's own UI.</summary>
    public UiHost Ui { get; private set; } = null!;

    /// <summary>The game's user interface (HUD, menus); scripts reach it as <c>Game.Ui</c>.</summary>
    public UI.UiCanvas GameUi { get; } = new();

    /// <summary>The part of the window the 3D scene is drawn in, in window points (all of it unless the editor docks panels around it).</summary>
    public UiRect Viewport { get; set; }

    /// <summary>True while the right mouse button is held to look around.</summary>
    public bool IsLooking => _lookHeld;

    public DebugUI DebugUI { get; private set; } = null!;
    internal DebugOverlay DebugOverlay { get; private set; } = null!;

    /// <summary>Turns the window into the map editor (set before Run; see IsEditor in Program.cs).</summary>
    public bool IsEditor { get; set; }

    /// <summary>The map editor, when <see cref="IsEditor"/> is on.</summary>
    public MapEditor? Editor { get; private set; }

#if !GAME
    /// <summary>Show the project launcher first (editor only); off, the editor opens <see cref="Project"/> (or the engine sandbox) straight away.</summary>
    public bool ShowLauncher { get; set; }

    /// <summary>A project the launcher creates under version control as soon as it shows (<c>--version-control</c>).</summary>
    public (string Location, string Name, ProjectKind Kind)? NewVersionedProject { get; set; }

    /// <summary>The project the editor has open (null until one is chosen).</summary>
    public ProjectPaths? Project { get; set; }

    /// <summary>Run the first-launch setup (driver and library checks, shader cache) before the editor opens, if it was not done yet.</summary>
    public bool RunSetup { get; set; }

    /// <summary>Run the setup even if it was done before (<c>--setup</c>).</summary>
    public bool ForceSetup { get; set; }

    /// <summary>Open the project's build window instead of the editor (<c>--build-helper</c>).</summary>
    public bool ShowBuildHelper { get; set; }

    /// <summary>The folder of the game the build window just built (<c>--built</c>): the editor shows it until it is dismissed.</summary>
    public string? BuiltGame { get; set; }

    private ProjectLauncher? _launcher;
    private BuildHelper? _buildHelper;
    private FirstRunSetup? _setup;
#endif

    /// <summary>Called once the GL context is ready; build the scene here.</summary>
    public Action<Window>? Initialize { get; set; }

    /// <summary>Called every update tick, before the scene updates.</summary>
    public Action<float>? OnFrameUpdate { get; set; }

    /// <summary>WASD/QE fly camera. Turn off when objects use WASD themselves (e.g. a player model).</summary>
    public bool FreeCamera { get; set; } = true;

    /// <summary>Stop updating the world (and reading input) while the window is not the active one.</summary>
    public bool PauseWhenUnfocused { get; set; } = true;

#if GAME
    // A finished game, whichever Main starts it: the log and the crash report begin before its window does.
    static Window() => CrashReport.Start();
#endif

    /// <param name="maxFrames">Closes automatically after this many frames (0 = run until closed).</param>
    public Window(string title, int width = 1280, int height = 720, int maxFrames = 0)
        : base(GameWindowSettings.Default, new NativeWindowSettings
        {
            ClientSize = new Vector2i(width, height),
            Title = title,
            API = ContextAPI.OpenGL,
            APIVersion = GraphicsApi.Version,
            Profile = ContextProfile.Core,
            Flags = ContextFlags.ForwardCompatible | DebugFlag(),
            // MSAA is done on our own render target, not the window's framebuffer.
            NumberOfSamples = 0,
            // OpenTK finds its loader by reflection, which trimming / Native AOT removes: load OpenGL ourselves.
            AutoLoadBindings = false,
        })
    {
        GL.LoadBindings(new GLFWBindingsContext());
        _defaultSize = new Vector2i(width, height);
        _maxFrames = maxFrames;
        Game = new Scripting.Game(this);
        Scenes = new SceneManager(this);
        Scene.Game = Game;
        CrashReport.Describe = () => $"Scene: {Scene.Name}";
    }

    private static ContextFlags DebugFlag()
    {
#if DEBUG
        return OperatingSystem.IsMacOS() ? ContextFlags.Default : ContextFlags.Debug; // macOS has no KHR_debug
#else
        return ContextFlags.Default;
#endif
    }

    protected override void OnLoad()
    {
        base.OnLoad();

#if DEBUG
        _glDebugger.Enable();
#endif
        Log.Info($"OpenGL {GL.GetString(StringName.Version)} | {GL.GetString(StringName.Renderer)}");

        VSync = UncappedFps || !StartWithVSync ? VSyncMode.Off : VSyncMode.On;
        ApplyDisplay();   // the build's full screen and resolution, before anything is drawn
        MountAssetPack();   // before anything loads an asset (the splash picture, the icon...)
        LoadWindowIcon();

        var fb = FramebufferSize;
        Renderer = new Renderer(Path.Combine(AppContext.BaseDirectory, "Shaders"), fb.X, fb.Y);
        Camera = new Camera(new Vector3(0, 3, 9), (float)fb.X / Math.Max(1, fb.Y));
        Camera.LookAt(new Vector3(0, 1, 0));

        Ui = new UiHost(this);
        DebugUI = new DebugUI(this);
        DebugOverlay = new DebugOverlay(this);
        GameUi.QuitRequested += Close;
        GameUi.RebindRequested += Game.Inputs.ShowMenu;
        InputBinding.PrintedKey = key => GLFW.GetKeyName(key, 0);
        Viewport = new UiRect(0f, 0f, ClientSize.X, ClientSize.Y);

        // The start-up screen (logo, like other engines) first; smoke tests with --frames skip it.
        if (_maxFrames == 0 && Splash.IsActive)
        {
            if (Splash.Mode == Scripting.SplashMode.Image) LoadSplashImage();
            _splash = Stopwatch.StartNew();
            _splashFirstFrame = true;
            return;
        }
        AfterSplash();
    }

    private void AfterSplash()
    {
#if !GAME
        if (IsEditor && RunSetup && (ForceSetup || !FirstRunSetup.IsUpToDate()))
        {
            _setup = new FirstRunSetup(this);   // then the launcher or the project (OpenEditorFlow)
            return;
        }
        OpenEditorFlow();
#else
        StartSession();
#endif
    }

    /// <summary>The game's start-up screen (<c>Game.SplashScreen</c> in scripts). The editor shows its own, blocking, one.</summary>
    public Scripting.SplashScreen Splash { get; } = new();
    private Stopwatch? _splash;
    private bool _splashFirstFrame;
    private SkiaSharp.SKImage? _splashImage;

    /// <summary>The editor builds the game (like the build window) as soon as it is open, then closes: <c>--build-game</c>.</summary>
    public bool BuildGameAndExit { get; set; }

    /// <summary>The debug window (F2), the debug overlay (F3), the shader reload (F5) and the debug views (F6). A game built for players (Deploy) turns them off.</summary>
    public bool DebugTools { get; set; } = true;

    /// <summary>Unpack the asset pack in the background while the game runs (Build window: "Unpack in the background").</summary>
    public bool PackPrefetch { get; set; } = true;

    /// <summary>Opens Assets.pak beside the executable, if the game was built with one: files are then unpacked when first asked for.</summary>
    private void MountAssetPack()
    {
        if (IsEditor) return;
        string file = Path.Combine(AppContext.BaseDirectory, AssetPack.FileName);
        if (!File.Exists(file)) return;

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = Path.Combine(string.IsNullOrEmpty(local) ? Path.GetTempPath() : local, "SolciteEngine", "pakcache");

        // The pack's cache is named after the exe. Not after its assembly: that is Game in every game the installed editor exports
        string name = Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { Length: > 0 } exe && exe != "dotnet" ? exe
            : System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "game";
        var pack = AssetPack.Open(file, root, name);
        if (pack == null) return;
        ModelCache.Pack = pack;
        Log.Info($"Asset pack: {pack.Count} files, {pack.TotalLength / 1048576.0:0.#} MB unpacked on demand into {pack.CacheFolder}.");
        if (PackPrefetch) pack.StartPrefetch();
    }

    /// <summary>The game's window icon (a png under Assets/Game), set by the generated game before <c>Run()</c>.</summary>
    public string IconPath { get; set; } = "";

    private void LoadWindowIcon()
    {
        if (IsEditor || IconPath.Length == 0) return;
        try
        {
            string file = ModelCache.ResolvePath(IconPath);
            if (!File.Exists(file)) return;
            using var image = SkiaSharp.SKImage.FromEncodedData(file);
            if (image == null) return;
            var pixels = new byte[image.Width * image.Height * 4];
            var info = new SkiaSharp.SKImageInfo(image.Width, image.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                if (image.ReadPixels(info, pin.AddrOfPinnedObject(), image.Width * 4, 0, 0))
                    Icon = new OpenTK.Windowing.Common.Input.WindowIcon(new OpenTK.Windowing.Common.Input.Image(image.Width, image.Height, pixels));
            }
            finally { pin.Free(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Window icon '{IconPath}' could not be read: {e.Message}");
        }
    }

    /// <summary>Reads the game's own splash picture; without a readable one the default splash is shown.</summary>
    private void LoadSplashImage()
    {
        try
        {
            string file = ModelCache.ResolvePath(Splash.ImagePath);
            if (File.Exists(file)) _splashImage = SkiaSharp.SKImage.FromEncodedData(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _splashImage = null;
        }
        if (_splashImage == null) Log.Warn($"Splash image '{Splash.ImagePath}' could not be read: showing the default splash.");
    }

    private void EndSplash()
    {
        _splash = null;
        _splashImage?.Dispose();
        _splashImage = null;
    }

#if !GAME
    /// <summary>Why the project's saved levels could not be opened (null: they were, or there are none). Save is refused meanwhile.</summary>
    internal string? LoadProblem { get; set; }

    /// <summary>After the setup: the project launcher, or straight to the project when one was given.</summary>
    private void OpenEditorFlow()
    {
        if (IsEditor && ShowLauncher)
        {
            _launcher = new ProjectLauncher(this);   // the editor starts once a project is chosen (StartSession)
            if (NewVersionedProject is var (location, name, kind)) _launcher.CreateVersioned(location, name, kind);
            else if (Project != null) _launcher.Ask(Project);   // --project, with something to ask first
            return;
        }
        if (IsEditor && ShowBuildHelper && (Project ??= ProjectPaths.Locate()) is { } project)
        {
            _buildHelper = new BuildHelper(this, project);
            return;
        }
        StartSession();
    }
#endif

    /// <summary>Builds the first scene and, in the editor, opens the project.</summary>
    private void StartSession()
    {
#if !GAME
        if (IsEditor)
        {
            Project ??= ProjectPaths.Locate();
            if (Project != null)
            {
                ModelCache.ProjectRoot = Project.Root;
                ModelCache.ProjectAssets = Project.Assets;
                ModelCache.ProjectGameAssets = Path.Combine(Project.GeneratedGame, "Assets");
                if (!Project.IsLegacy) ProjectKeys.Load(Project);
                RecentProjects.Add(Project);
                Project.StampEngineVersion(Utils.Updater.CurrentVersion.ToString());
                Title = $"SolciteEngine Editor - {Project.Name}";
                SolciteEngine.Player.Data.SaveData.GameName = Project.Name;   // the editor and the compiled game share their saves
            }
        }
#endif
        Initialize?.Invoke(this);
#if !GAME
        if (IsEditor)
        {
            Game.Inputs.LoadProject(Project?.InputFile);   // the project's own file, not the copy of the last Save
            Editor = new MapEditor(this, Project);
            if (McpPort > 0) Editor.StartMcp(McpPort);
            if (CollabCommand != null) Editor.StartCollabFromCommandLine(CollabCommand);
            Editor.RenderOverrides = RenderOverrides;
            if (RenderOnStart) { CloseAfterRender = true; Editor.RenderAnimation(); }
        }
#endif
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // unsaved files in the code editor: the first close only warns
        if (Editor != null && !Editor.ConfirmExit()) e.Cancel = true;
#if !GAME
        else if (_launcher != null && !_launcher.ConfirmExit()) e.Cancel = true;
        else if (Editor != null && Offline == null)
        {
            Renderer.Render(Scene, Camera);   // a fresh view without the UI, for the thumbnail
            SaveThumbnail();
        }
#endif
        base.OnClosing(e);
    }

    protected override void OnUnload()
    {
        base.OnUnload();
        EndSplash();
        ModelCache.Pack?.Dispose();
        ModelCache.Pack = null;
        AudioEngine.Shutdown();
        Gamepads.Dispose();
        Editor?.Dispose();
#if !GAME
        _buildHelper?.Dispose();
#endif
        DebugUI.Dispose();
        Ui.Dispose();
        GameUi.Dispose();
        Scene.Dispose();
        ModelCache.Clear();
        Renderer.Dispose();
    }

    protected override void OnResize(ResizeEventArgs e)
    {
        base.OnResize(e);
        if (Renderer == null) return;
        Viewport = new UiRect(0f, 0f, ClientSize.X, ClientSize.Y);
    }

    // Where a frame's time goes on the CPU, in milliseconds, smoothed (the Debug window shows them)
    internal float UpdateMs, InterfaceMs, SceneMs, PresentMs;

    private static float Smoothed(float previous, long since, long until) =>
        previous + ((float)System.Diagnostics.Stopwatch.GetElapsedTime(since, until).TotalMilliseconds - previous) * 0.05f;

    protected override void OnUpdateFrame(FrameEventArgs args)
    {
        base.OnUpdateFrame(args);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Offline != null) return;   // an offline render steps the world itself, one film frame at a time
        Gamepads.Poll(IsFocused);   // before the pause below, so that an unfocused game lets go of the triggers
        // An AI client usually has the focus while it drives the editor: its calls are still answered, and the world
        // runs while it plays input or waits for the game.
        if (PauseWhenUnfocused && !IsFocused && !Game.Simulated.Busy)
        {
#if !GAME
            Editor?.PumpMcp();
#endif
            return;
        }

        float dt = (float)args.Time;
        bool typing = Ui.WantTextInput;

        // Scripts' TimeScale slows down (or pauses) the world; the camera and the editor keep real time.
        float gameDt = dt * Game.TimeScale;

        _lastDelta = dt;
        Game.UnscaledDeltaTime = dt;
        Game.DeltaTime = gameDt;
        Game.Time += gameDt;
        Game.Frame++;
        Game.Simulated.Step(dt);
        Game.Inputs.Update(dt);

        // The D-pad and A work the game's menus (before the scripts, so a press the menus use stays theirs).
        if (!Game.Inputs.Resting && (Editor == null || (Editor.Playing && (!Editor.CodeMode || Game.Simulated.Gamepad != null))))
            GameUi.Navigate(Game.Gamepad, Viewport, Game.Paused);

        // A menu in the game UI asked for the mouse: let go of the captured cursor.
        if (GameUi.ShowCursor && CursorState == CursorState.Grabbed) CursorState = CursorState.Normal;

        // In the editor the camera only flies while the right mouse button is held, so WASD stays free for other uses.
        bool fly = (FreeCamera || Game.ViewDetached) && (Editor == null || _lookHeld);
        // while editing (not playing) the flight keeps speeding up as long as a key is held
        if (fly && !typing) Camera.Move(KeyboardState, dt, accelerate: Editor is { Playing: false });
        else Camera.StopAccelerating();

        if (CursorState == CursorState.Grabbed || _lookHeld)
        {
            if (_skipNextMouseDelta) _skipNextMouseDelta = false;
            else Camera.Look(MouseState.Delta.X, MouseState.Delta.Y);
        }
        if (CursorState == CursorState.Grabbed) Camera.Look(Game.Simulated.MouseDelta.X, Game.Simulated.MouseDelta.Y);

        // The controller flies the same free camera: sticks move and look, triggers go down and up.
        if ((FreeCamera || Game.ViewDetached) && Editor is not { CodeMode: true }) Camera.Fly(Game.Gamepad, dt);

        AudioEngine.SetListener(Camera.Position, Camera.Right, Camera.Up, dt);
        OnFrameUpdate?.Invoke(dt);
        foreach (var key in Game.Simulated.Pressed) DispatchKey(KeyAction.Down, key);
        foreach (var key in Game.Simulated.Released) DispatchKey(KeyAction.Up, key);
        if (!typing) DispatchHeldKeys(gameDt);
        Game.Tick(gameDt);
        Scene.Update(gameDt);
        Editor?.Update(dt);
        Scenes.ProcessPending();
        if (_displayDirty) ApplyDisplay();   // once, whatever the scripts changed this frame
        UpdateMs = Smoothed(UpdateMs, started, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    // ---- offline rendering (an Animation project's Render) -----------------------------------------------

    /// <summary>The render in progress, or null. While it runs the window draws its progress instead of the editor.</summary>
    public OfflineRender? Offline { get; private set; }

    /// <summary>Called when a render ends (finished, failed or cancelled), with the job; the editor restores the scene here.</summary>
    public Action<OfflineRender>? OfflineFinished { get; set; }

    /// <summary>Command line "--render": the editor starts the Animation project's render as soon as it is open.</summary>
    public bool RenderOnStart { get; set; }

#if !GAME
    /// <summary>Command-line overrides of the render settings.</summary>
    public RenderOverrides? RenderOverrides { get; set; }
#endif

    /// <summary>Closes the window once the render ends and exits with code 1 if it failed (<c>--render</c>).</summary>
    public bool CloseAfterRender { get; set; }

    /// <summary>Starts drawing the film described by <paramref name="settings"/>, one film frame per window frame.</summary>
    public OfflineRender StartOfflineRender(OfflineRenderSettings settings)
    {
        Offline?.Dispose();
        return Offline = new OfflineRender(this, settings);
    }

    /// <summary>Steps the world by a fixed <paramref name="dt"/> (what OnUpdateFrame does, without input or the editor).</summary>
    internal void AdvanceWorld(float dt)
    {
        float gameDt = dt * Game.TimeScale;
        _lastDelta = dt;
        Game.UnscaledDeltaTime = dt;
        Game.DeltaTime = gameDt;
        Game.Time += gameDt;
        Game.Frame++;
        Game.Tick(gameDt);
        Scene.Update(gameDt);
        Scenes.ProcessPending();
    }

    /// <summary>The next frame fits the renderer to the viewport again (after an offline render changed its size).</summary>
    internal void ResetRenderSize() => _renderSize = default;

    private void DrawOffline(float dt)
    {
        var job = Offline!;
        if (KeyboardState.IsKeyPressed(Keys.Escape)) job.Cancel();
        job.Step();

        var fb = FramebufferSize;
        if (job.Target is { } target && job.Frame > 0)
        {
            // Preview of the last finished frame, letterboxed into the window
            var (rw, rh) = job.RenderSize;
            float scale = MathF.Min((float)fb.X / rw, (float)fb.Y / rh);
            int w = Math.Max(1, (int)(rw * scale)), h = Math.Max(1, (int)(rh * scale));
            int x = (fb.X - w) / 2, y = (fb.Y - h) / 2;
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.Handle);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);
            GL.BlitFramebuffer(0, 0, rw, rh, x, y, x + w, y + h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        var g = Ui.Gui;
        float panelWidth = MathF.Min(560f, ClientSize.X - 24f), panelHeight = 132f;
        var rect = new UiRect((ClientSize.X - panelWidth) * 0.5f, ClientSize.Y - panelHeight - 18f, panelWidth, panelHeight);
        if (g.Begin("RenderProgress", rect, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            g.Spacing(4f);
            g.Heading(job.Finished ? "Render finished" : $"Rendering {Path.GetFileName(job.Settings.OutputFile)}");
            g.ProgressBar(job.TotalFrames == 0 ? 0f : (float)job.Frame / job.TotalFrames, $"frame {job.Frame} / {job.TotalFrames}");
            g.Spacing(2f);
            var (w2, h2) = job.RenderSize;
            g.TextDim($"{job.Settings.Width}x{job.Settings.Height} at {job.Settings.Fps} fps, {job.Settings.Samples} samples per frame" +
                      (job.Settings.SuperSampling > 1 ? $", drawn at {w2}x{h2}" : ""));
            g.TextDim($"elapsed {OfflineRender.FormatTime(job.Elapsed)}   remaining about {OfflineRender.FormatTime(job.Remaining)}");
            if (g.Button("Cancel (Esc)", 160f, ButtonStyle.Danger)) job.Cancel();
        }
        g.End();

        Ui.End();
        SwapBuffers();

        if (job.Finished)
        {
            Offline = null;
            try { OfflineFinished?.Invoke(job); }
            finally { job.Dispose(); }
            if (job.Error != null) Environment.ExitCode = 1;
            if (CloseAfterRender) Close();
        }
    }

    /// <summary>Makes <paramref name="scene"/> the active one (<see cref="SceneManager.Activate"/> applies its post-processing too).</summary>
    internal void SetScene(Scene scene)
    {
        Scene = scene;
        scene.Game = Game;
    }

    protected override void OnRenderFrame(FrameEventArgs args)
    {
        base.OnRenderFrame(args);
        TextureCompressor.UploadReady();
        float dt = (float)args.Time;

        var fb = FramebufferSize;
        Framebuffer.BindDefault(0, 0, fb.X, fb.Y);
        GL.ClearColor(0.055f, 0.06f, 0.075f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        Ui.Begin(dt);
        Viewport = new UiRect(0f, 0f, ClientSize.X, ClientSize.Y);
        if (_splash != null && (IsEditor || _splashFirstFrame))
        {
            // The editor waits here for the whole splash. The game shows one frame of it, then starts underneath it
            // (see below) so that scripts can end it with Game.SplashScreen.IsActive = false.
            double t = _splash.Elapsed.TotalSeconds;
            DrawSplash(t, 1f);
            Ui.End();
            SwapBuffers();
            if (IsEditor)
            {
                if (t >= Splash.Duration || !Splash.IsActive) { EndSplash(); AfterSplash(); }
            }
            else
            {
                _splashFirstFrame = false;
                AfterSplash();
            }
            return;
        }
#if !GAME
        if (_setup != null)
        {
            _setup.Draw();
            Ui.End();
            if (ScreenshotPath != null && _maxFrames > 0 && _frameCount + 1 >= _maxFrames) SaveScreenshot(ScreenshotPath);
            SwapBuffers();
            if (_maxFrames > 0 && ++_frameCount >= _maxFrames) Close();
            if (_setup.Finished)
            {
                _setup = null;
                OpenEditorFlow();
            }
            return;
        }
        if (_launcher != null)
        {
            _launcher.Draw(dt);
            Ui.End();
            if (ScreenshotPath != null && _maxFrames > 0 && _frameCount + 1 >= _maxFrames) SaveScreenshot(ScreenshotPath);
            SwapBuffers();
            if (_maxFrames > 0 && ++_frameCount >= _maxFrames) Close();
            if (_launcher.Chosen != null)
            {
                Project = _launcher.Chosen;
                if (_launcher.JoinCommand != null) CollabCommand = _launcher.JoinCommand;
                string? announcement = _launcher.Announcement;
                _launcher = null;
                StartSession();
                if (announcement != null) Editor?.Announce(announcement);
            }
            return;
        }
        if (_buildHelper != null)
        {
            _buildHelper.Draw();
            Ui.End();
            if (ScreenshotPath != null && _maxFrames > 0 && _frameCount + 1 >= _maxFrames) SaveScreenshot(ScreenshotPath);
            SwapBuffers();
            if (_maxFrames > 0 && ++_frameCount >= _maxFrames) Close();
            return;
        }
#endif
        if (Offline != null) { DrawOffline(dt); return; }
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Editor != null) Editor.Draw(dt);
        else DebugUI.Draw(dt);
        if (Editor == null || !Editor.CodeMode) DebugOverlay.Draw(dt);
        // A script in front of the 3D view covers it, so the game UI is not drawn (or clickable) over the code (issue #3).
        if (Editor == null || !Editor.CodeMode)
            GameUi.Draw(Ui.Gui, Viewport, interactive: Editor == null || Editor.Playing);
        if (_splash != null)
        {
            double t = _splash.Elapsed.TotalSeconds;
            if (!Splash.IsActive || t >= Splash.Duration) EndSplash();
            else DrawSplash(t, (float)Math.Clamp((Splash.Duration - t) / 0.4, 0, 1));   // fades out over its last 0.4 s
        }

        ApplyViewport();

        // Outlining a whole terrain mesh would cover the screen in lines, so the terrain is never outlined.
        var selected = DebugUI.Selected;
        Renderer.Highlight = selected != null && Scene.Terrains.All(t => t.Object != selected) ? selected : null;
        long built = System.Diagnostics.Stopwatch.GetTimestamp();
        Renderer.Render(Scene, Camera);
        long rendered = System.Diagnostics.Stopwatch.GetTimestamp();
        SceneMs = Smoothed(SceneMs, built, rendered);
        Renderer.ReportFrameTime(dt);
        if (_captures.Count > 0) TakeCaptures(ui: false);   // the 3D view alone, before the UI is drawn over it
#if !GAME
        if (ThumbnailRequested) SaveThumbnail();
#endif

        long interfaceAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Ui.End();
        // Building the windows (before the 3D view) plus drawing them (after it)
        float building = (float)System.Diagnostics.Stopwatch.GetElapsedTime(started, built).TotalMilliseconds;
        float drawing = (float)System.Diagnostics.Stopwatch.GetElapsedTime(interfaceAt).TotalMilliseconds;
        InterfaceMs += (building + drawing - InterfaceMs) * 0.05f;
        if (ScreenshotPath != null && _maxFrames > 0 && _frameCount + 1 >= _maxFrames) SaveScreenshot(ScreenshotPath);
        if (_captures.Count > 0)
        {
            TakeCaptures(ui: true);
            CountCaptureFrame();
        }
        long presenting = System.Diagnostics.Stopwatch.GetTimestamp();
        SwapBuffers();
        PresentMs = Smoothed(PresentMs, presenting, System.Diagnostics.Stopwatch.GetTimestamp());

#if DEBUG
        _glDebugger.Poll("frame");
#endif
        if (_maxFrames > 0 && ++_frameCount >= _maxFrames)
        {
            Log.Info($"Smoke test: {_frameCount} frames in {_clock.Elapsed.TotalSeconds:0.0} s = {_frameCount / _clock.Elapsed.TotalSeconds:0} fps average. Last frame: {Renderer.ObjectsDrawn} drawn, {Renderer.ObjectsCulled} off screen, {Renderer.ObjectsOccluded} hidden behind others ({Renderer.Occlusion.ObjectsTested} tested). Scene at {Renderer.RenderScale * 100f:0} % of the picture, {Renderer.ShadowCascadesDrawn} sun cascades drawn.");
            if (Renderer.TriangleReport is { } report) Log.Info($"Triangle rays: {string.Join(". ", report)}.");
            Close();
        }
    }

    private void DrawSplash(double t, float fade)
    {
        var g = Ui.Gui;
        if (_splashImage != null)
        {
            if (g.Begin("Splash", Viewport, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll)) g.DrawSplashImage(Viewport, _splashImage, fade);
            g.End();
            return;
        }
        string status = Splash.Status ?? (t < 1.0 ? "Loading engine..." : "Loading assets...");
        if (g.Begin("Splash", Viewport, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
            g.DrawSplash(Viewport, status, (float)Math.Clamp(t / Math.Max(0.01f, Splash.Duration), 0, 1), fade, (float)t);
        g.End();
    }

    /// <summary>Writes what is in the back buffer (the finished frame) to a PNG file.</summary>
    private void SaveScreenshot(string file)
    {
        var png = ReadPng(0, 0, FramebufferSize.X, FramebufferSize.Y, maxWidth: 0, out _, out _);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllBytes(file, png);
        Log.Info($"Screenshot saved to {Path.GetFullPath(file)}.");
    }

    /// <summary>
    /// A rectangle of the back buffer (GL coordinates: x, y from the bottom left) as PNG bytes, scaled down to at most
    /// <paramref name="maxWidth"/> pixels wide (0 = full size). <paramref name="outWidth"/>/<paramref name="outHeight"/> give the image's size.
    /// </summary>
    private static byte[] ReadPng(int x, int y, int width, int height, int maxWidth, out int outWidth, out int outHeight)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var pixels = new byte[width * height * 4];
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
        GL.ReadBuffer(ReadBufferMode.Back);
        GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
        GL.ReadPixels(x, y, width, height, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);

        using var bitmap = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
        var target = bitmap.GetPixelSpan();
        int row = width * 4;
        for (int r = 0; r < height; r++)   // GL rows go bottom-up
            pixels.AsSpan((height - 1 - r) * row, row).CopyTo(target.Slice(r * row, row));

        var image = bitmap;
        SkiaSharp.SKBitmap? scaled = null;
        if (maxWidth > 0 && width > maxWidth)
        {
            var info = new SkiaSharp.SKImageInfo(maxWidth, Math.Max(1, (int)MathF.Round(height * (maxWidth / (float)width))),
                SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
            scaled = bitmap.Resize(info, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            if (scaled != null) image = scaled;
        }
        try
        {
            outWidth = image.Width;
            outHeight = image.Height;
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally
        {
            scaled?.Dispose();
        }
    }

#if !GAME
    /// <summary>Set to write the project's thumbnail from the next frame's 3D view.</summary>
    internal bool ThumbnailRequested { get; set; }

    /// <summary>Writes the 3D view just rendered to the project's thumbnail (nothing for the engine sandbox).</summary>
    private void SaveThumbnail()
    {
        ThumbnailRequested = false;
        if (Project is not { IsEngineSandbox: false } project || _renderSize.X < 2 || _renderSize.Y < 2) return;
        try
        {
            var png = ReadPng(Renderer.OutputOffset.X, Renderer.OutputOffset.Y, _renderSize.X, _renderSize.Y, maxWidth: 480, out _, out _);
            Directory.CreateDirectory(Path.GetDirectoryName(project.ThumbnailFile)!);
            File.WriteAllBytes(project.ThumbnailFile, png);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not write the project thumbnail: {e.Message}");
        }
    }
#endif

    // ---- captures for the MCP screenshot tool --------------------------------------------------------

    /// <summary>A finished capture: the PNG and its size in pixels.</summary>
    internal readonly record struct Capture(byte[] Png, int Width, int Height);

    private sealed class CaptureRequest
    {
        public bool IncludeUi;
        public int FramesLeft;
        public int MaxWidth;
        public TaskCompletionSource<Capture> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<CaptureRequest> _captures = new();

    /// <summary>
    /// Captures a coming frame once <paramref name="afterFrames"/> more have been drawn (1 = the next one): only the 3D
    /// view (what the renderer drew, before any panel, gizmo hint or game UI is drawn over it), or with
    /// <paramref name="includeUi"/> the whole window as it is shown. Main thread only.
    /// </summary>
    internal Task<Capture> CaptureAsync(bool includeUi, int afterFrames, int maxWidth)
    {
        var request = new CaptureRequest { IncludeUi = includeUi, FramesLeft = Math.Max(1, afterFrames), MaxWidth = maxWidth };
        _captures.Add(request);
        return request.Done.Task;
    }

    /// <summary>Takes the captures due now: <paramref name="ui"/> false right after the 3D view is drawn, true once the UI is.</summary>
    private void TakeCaptures(bool ui)
    {
        for (int i = _captures.Count - 1; i >= 0; i--)
        {
            var request = _captures[i];
            if (request.IncludeUi != ui || request.FramesLeft > 1) continue;
            _captures.RemoveAt(i);
            try
            {
                var fb = FramebufferSize;
                byte[] png = ui
                    ? ReadPng(0, 0, fb.X, fb.Y, request.MaxWidth, out int w, out int h)
                    : ReadPng(Renderer.OutputOffset.X, Renderer.OutputOffset.Y, _renderSize.X, _renderSize.Y, request.MaxWidth, out w, out h);
                request.Done.TrySetResult(new Capture(png, w, h));
            }
            catch (Exception e)
            {
                request.Done.TrySetException(e);
            }
        }
    }

    /// <summary>One more frame drawn: the captures still waiting come a frame closer.</summary>
    private void CountCaptureFrame()
    {
        foreach (var request in _captures) request.FramesLeft--;
    }

    /// <summary>Makes the renderer draw into <see cref="Viewport"/> (a part of the window while the editor panels surround it).</summary>
    private void ApplyViewport()
    {
        var fb = FramebufferSize;
        float sx = fb.X / (float)Math.Max(1, ClientSize.X), sy = fb.Y / (float)Math.Max(1, ClientSize.Y);
        int w = Math.Max(1, (int)MathF.Round(Viewport.Width * sx));
        int h = Math.Max(1, (int)MathF.Round(Viewport.Height * sy));
        int x = (int)MathF.Round(Viewport.X * sx);
        int y = fb.Y - (int)MathF.Round(Viewport.Y * sy) - h;

        if (_renderSize.X != w || _renderSize.Y != h)
        {
            Renderer.Resize(w, h);
            _renderSize = new Vector2i(w, h);
        }
        Renderer.OutputOffset = new Vector2i(x, y);
        Camera.AspectRatio = (float)w / h;
    }

    protected override void OnKeyDown(KeyboardKeyEventArgs e)
    {
        base.OnKeyDown(e);
        Ui.Key(e.Key);
        if (e.IsRepeat || Ui.WantTextInput) return;

        switch (e.Key)
        {
            case Keys.Escape when IsEditor && Editor == null:   // project launcher: in a game, Escape belongs to the scripts
                Close();
                break;
            case Keys.F1:
                ToggleMouseCapture();
                break;
            case Keys.F2 when DebugTools:
                DebugUI.Visible = !DebugUI.Visible;
                break;
            case Keys.F3 when DebugTools:   // the [Solcite debug] overlay; with Shift, copy it
                if (e.Shift) DebugOverlay.Copy();
                else DebugOverlay.Cycle();
                break;
            case Keys.F5 when DebugTools:
                ReloadShaders();
                break;
            case Keys.F6 when DebugTools:   // next debug view, Shift+F6 the previous one
                int views = Enum.GetValues<DebugView>().Length;
                int step = e.Shift ? views - 1 : 1;
                do Renderer.View = (DebugView)(((int)Renderer.View + step) % views);
                while (Renderer.WhyNoView(Renderer.View) != null);
                Log.Info($"View: {Renderer.View}");
                break;
        }

        Editor?.OnKeyDown(e.Key);
        DispatchKey(KeyAction.Down, e.Key);
    }

    protected override void OnKeyUp(KeyboardKeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!Ui.WantTextInput) DispatchKey(KeyAction.Up, e.Key);
    }

    // ---- object key callbacks --------------------------------------------------------------------

    private void DispatchKey(KeyAction action, Keys key)
    {
        if (!Scene.HasKeyCallbacks(action)) return;
        Scene.DispatchKey(action, key, GetMouseWorldPosition(), Camera.Position, _lastDelta);
    }

    private void DispatchHeldKeys(float deltaTime)
    {
        if (!Scene.HasKeyCallbacks(KeyAction.Held)) return;

        var mouse = GetMouseWorldPosition();
        foreach (var key in AllKeys)
            if (KeyboardState.IsKeyDown(key) || Game.Simulated.IsDown(key))
                Scene.DispatchKey(KeyAction.Held, key, mouse, Camera.Position, deltaTime);
    }

    /// <summary>The mouse position inside <see cref="Viewport"/>, in points from its top-left corner.</summary>
    public Vector2 MouseInViewport => Game.Simulated.MousePosition ?? new(MousePosition.X - Viewport.X, MousePosition.Y - Viewport.Y);

    /// <summary>A world-space ray through the mouse cursor (through the viewport centre while the cursor is captured).</summary>
    public Ray GetMouseRay()
    {
        var size = new Vector2(Viewport.Width, Viewport.Height);
        var point = CursorState == CursorState.Grabbed ? size * 0.5f : MouseInViewport;
        return Camera.ScreenPointToRay(point, size);
    }

    /// <summary>
    /// The world point under the mouse cursor (the screen centre while the cursor is captured): where the cursor
    /// ray hits the scene, else where it crosses the ground plane (y = 0), else 100 units along the ray.
    /// </summary>
    public Vector3 GetMouseWorldPosition()
    {
        var ray = GetMouseRay();

        if (Scene.Raycast(ray.Origin, ray.Direction, out float distance) != null) return ray.GetPoint(distance);
        if (ray.Direction.Y < -1e-4f) return ray.GetPoint(-ray.Origin.Y / ray.Direction.Y);
        return ray.GetPoint(100f);
    }

    public void ReloadShaders()
    {
        Log.Info(Renderer.ReloadShaders() ? "All shaders reloaded." : "Some shaders failed to reload (see log).");
    }

    public void ToggleMouseCapture()
    {
        CursorState = CursorState == CursorState.Grabbed ? CursorState.Normal : CursorState.Grabbed;
        _skipNextMouseDelta = true;
    }

    // ---- mouse and text --------------------------------------------------------------------------

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Ui.Wheel(e.OffsetY);
        if (!Ui.Gui.IsPointOverUi(MousePosition)) Camera.Zoom(e.OffsetY);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        Ui.Text(e.AsString);
    }

    protected override void OnFileDrop(FileDropEventArgs e)
    {
        base.OnFileDrop(e);
        Editor?.OnFileDrop(e.FileNames);
#if !GAME
        _launcher?.OnFileDrop(e.FileNames);
        _buildHelper?.OnFileDrop(e.FileNames);
#endif
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Ui.MouseDown((int)e.Button);
        if (Ui.Gui.IsPointOverUi(MousePosition) || !Viewport.Contains(MousePosition)) return;

        if (e.Button == MouseButton.Right && CursorState != CursorState.Grabbed)
        {
            _lookHeld = true;
            _skipNextMouseDelta = true;
        }
        if (e.Button != MouseButton.Left || CursorState == CursorState.Grabbed) return;

        if (Editor != null)
        {
            Editor.OnMouseDown(e);
            return;
        }

        // Click-to-select while the debug window is open.
        if (!DebugUI.Visible) return;
        var ray = GetMouseRay();
        DebugUI.Selected = Scene.Raycast(ray.Origin, ray.Direction);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        Ui.MouseUp((int)e.Button);
        if (e.Button == MouseButton.Right) _lookHeld = false;
    }
}
