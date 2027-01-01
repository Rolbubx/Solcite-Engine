using SolciteEngine.Core;
using SolciteEngine.Effects;
using SolciteEngine.UI;
using SolciteEngine.Utils;
using OpenTK.Mathematics;

// ---- Mode ---------------------------------------------------------------------------------------------------
// true : open the map editor. Drop .fbx / .gltf / .glb / .obj files onto the window, drag shapes out of the Assets
//        window, move objects with the gizmo, attach C# scripts (Scripts/*.cs, compiled live), sculpt and paint the
//        terrain, press Play to try it, and press Save to write the game into Generated/GeneratedGame/ (several
//        files; models, textures and sounds are shipped with it).
// false: run the game. With "--generated" it builds the game the editor wrote (GameGenerator.Build, including the
//        game UI designed in the editor); otherwise it starts from an empty scene (sun, sky and a ground).
//        "--editor --generated" opens the generated game in the editor to keep working on it.
// The editor opens the last compiled map; the Game build always runs the compiled map.
// The build configuration picks the default: "Editor" opens the editor, "Game" runs the game (Debug/Release: below).
#if EDITOR
bool IsEditor = true;
#elif GAME
bool IsEditor = false;
#else
bool IsEditor = false;
#endif

// Optional command line: "--frames N" closes the window after N frames (smoke tests), "--editor" / "--game"
// override IsEditor, "--debug" turns on the temporary DebugFlag.On (the editor keeps it in its settings instead).
// "--camera x,y,z,tx,ty,tz" fixes the view (from x,y,z towards tx,ty,tz) and "--screenshot file.png" saves the last
// frame of a "--frames" run, e.g. to compare a shader change before and after. "--scene Name" starts the compiled
// game (--generated) in that scene instead of the first one. "--gl41" runs on OpenGL 4.1 even where 4.3 is available
// (read by GraphicsApi). "--saail [low|medium|high]" turns on the real-time indirect light, "--asail" does so
// in its Advanced mode, "--saail-fill" does all its probes in the first frame, and "--view Name" starts in a debug view
// (DebugView).
int maxFrames = 0, extraLights = 0, testMeshes = 0, denseMeshes = 0;
bool sea = false, depthPrepass = false, saailFill = false;
SaailQuality? saail = null;
bool asail = false;
var view = DebugView.Final;
float? shadowSoftness = null, renderScale = null;
bool noVsync = false, dry = false, noSplash = false, buildGame = false, buildHelper = false;
var offList = new List<string>();
string? playSound = null;
bool noSky = false, noShadow = false, noReflect = false, generated = false, testRoom = false;
#if GAME
generated = true;   // the shipped game is the one the editor compiled (an empty scene is only a fallback)
#endif
int mcpPort = 0;   // --mcp [port]: the editor serves its MCP tools on this port (0 = off)
string? startMenu = null, screenshot = null, startScene = null, projectFolder = null, collab = null, builtGame = null;
string? newProjectLocation = null, newProjectName = null;
bool animationProject = false, renderOnStart = false, versionControl = false;
var renderOverrides = new SolciteEngine.Core.RenderOverrides();
bool sandbox = false, forceLauncher = false, forceSetup = false, update = false, checkUpdate = false;
float[]? cameraView = null;
var argv = Environment.GetCommandLineArgs();
for (int i = 1; i < argv.Length; i++)
{
    if (argv[i] == "--frames" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int n)) maxFrames = n;
    if (argv[i] == "--novsync") noVsync = true;
    if (argv[i] == "--nosplash") noSplash = true;
    if (argv[i] == "--build-helper") buildHelper = true;   // the editor: open the project's build window instead (the Build button does)
    if (argv[i] == "--built" && i + 1 < argv.Length) builtGame = argv[i + 1];   // the editor: say that the game is in this folder (the build window does)
    if (argv[i] == "--build-game") buildGame = true;   // the editor: do what the Build window's Build button does, then close (exit code 1 on failure)   // start without the start-up screen
    if (argv[i] == "--dry") dry = true;   // no rain, to compare speed
    if (argv[i] == "--playsound" && i + 1 < argv.Length) playSound = argv[i + 1];   // smoke-test the sound system
    if (argv[i] == "--off" && i + 1 < argv.Length) offList.Add(argv[i + 1]);   // switch a post effect off by name, to compare speed
    if (argv[i] == "--testroom") testRoom = true;   // a closed cubic room (red/green/blue/white walls, two balls, a white light) for lighting tests
    if (argv[i] == "--lights" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int lc)) extraLights = lc;   // stress test: N coloured lamps over the ground (every 8th a spot with a shadow)
    if (argv[i] == "--meshes" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int mc)) testMeshes = mc;   // speed test: N round shapes over the ground (see "--view TriangleScene")
    if (argv[i] == "--dense" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int dc)) denseMeshes = dc;   // speed test for SAOS: N shapes of 320,000 triangles ("--off Software" and "--off Streaming" to compare)
    if (argv[i] == "--prepass") depthPrepass = true;   // always a depth prepass ("--off Prepass": never), to compare speed
    if (argv[i] == "--sea") sea = true;   // a sea instead of the ground, to look at the waves
    if (argv[i] == "--asail") asail = true;
    if (argv[i] is "--saail" or "--asail")
        saail = i + 1 < argv.Length && Enum.TryParse(argv[i + 1], ignoreCase: true, out SaailQuality quality) ? quality : SaailQuality.Medium;
    if (argv[i] == "--saail-fill") saailFill = true;
    if (argv[i] == "--view" && i + 1 < argv.Length && !Enum.TryParse(argv[i + 1], ignoreCase: true, out view))
        Log.Warn($"Unknown view '{argv[i + 1]}'. Views: {string.Join(", ", Enum.GetNames<DebugView>())}.");
    if (argv[i] == "--nosky") noSky = true;
    if (argv[i] == "--noreflect") noReflect = true;
    if (argv[i] == "--noshadow") noShadow = true;
    if (argv[i] == "--renderscale" && i + 1 < argv.Length) renderScale = ParseFloats(argv[i + 1])[0];   // keep the scene at this scale (0.25 .. 1), scaled up by TAA ("--off DynamicResolution": always full size)
    if (argv[i] == "--shadow-softness" && i + 1 < argv.Length) shadowSoftness = ParseFloats(argv[i + 1])[0];   // width of the sun shadows' edges, in metres
    if (argv[i] == "--generated") generated = true;
    if (argv[i] == "--editor") IsEditor = true;
    if (argv[i] == "--game") IsEditor = false;
    if (argv[i] == "--debug") DebugFlag.On = true;
    if (argv[i] == "--screenshot" && i + 1 < argv.Length) screenshot = argv[i + 1];   // with --frames: save the last frame
    if (argv[i] == "--camera" && i + 1 < argv.Length) cameraView = ParseFloats(argv[i + 1]);   // "x,y,z,targetX,targetY,targetZ"
    if (argv[i] == "--scene" && i + 1 < argv.Length) startScene = argv[i + 1];   // with --generated: start in this scene
    if (argv[i] == "--project" && i + 1 < argv.Length) projectFolder = argv[i + 1];   // the editor: open this project folder
    if (argv[i] == "--menu" && i + 1 < argv.Length)   // the editor: open a toolbar menu at start (works with --screenshot)
    {
        startMenu = argv[i + 1].Trim().TrimStart('-').ToLowerInvariant();
        if (!new[] { "projects", "vcs", "collab", "join", "settings", "mcp", "build", "view", "packages", "input", "agents", "files" }.Contains(startMenu)) { Log.Warn($"Unknown menu '{startMenu}'. Menus: projects, vcs, collab, join, settings, mcp, build, view, packages, input, agents, files."); startMenu = null; }
    }
    if (argv[i] == "--mcp")   // the editor: MCP server on http://127.0.0.1:<port>/mcp (default 8765)
        mcpPort = i + 1 < argv.Length && int.TryParse(argv[i + 1], out int port) ? port : 8765;
    if (argv[i] == "--collab-host")   // the editor: host a collaboration session at once: --collab-host [port [code]]
        collab = "host " + string.Join(' ', argv.Skip(i + 1).TakeWhile(a => !a.StartsWith("--")).Take(3));
    if (argv[i] == "--collab-join" && i + 3 < argv.Length)   // the editor: join one at once: --collab-join host[:port]|auto id passkey
        collab = $"join {argv[i + 1]} {argv[i + 2]} {argv[i + 3]}";
    if (argv[i] == "--launcher") forceLauncher = true;   // show the project launcher even with --frames (screenshot tests)
    if (argv[i] == "--setup") forceSetup = true;   // the editor: run the first-launch setup again (checks, shader cache)
    if (argv[i] == "--update") update = true;   // check GitHub for a newer release, install it and restart
    if (argv[i] == "--check-update") checkUpdate = true;   // only report whether a newer release exists
    if (argv[i] == "--new-project" && i + 2 < argv.Length) { newProjectLocation = argv[i + 1]; newProjectName = argv[i + 2]; }   // the editor: create a project (in <location>) and open it
    if (argv[i] == "--version-control") versionControl = true;   // with --new-project: git, Git LFS and a new private GitHub repository (the launcher shows how it goes)
    if (argv[i] == "--animation") animationProject = true;   // with --new-project: an Animation project (one script, Sequenceur.cs, and a Render button)
    if (argv[i] == "--render") renderOnStart = true;   // the editor: render the Animation project to renders/*.mp4 as soon as it is open, then close
    if (argv[i] == "--render-size" && i + 1 < argv.Length && argv[i + 1].Split('x') is { Length: 2 } wh && int.TryParse(wh[0], out int rw) && int.TryParse(wh[1], out int rh)) { renderOverrides.Width = rw; renderOverrides.Height = rh; }
    if (argv[i] == "--render-fps" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int rfps)) renderOverrides.Fps = rfps;
    if (argv[i] == "--render-seconds" && i + 1 < argv.Length && float.TryParse(argv[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rsec)) renderOverrides.Seconds = rsec;
    if (argv[i] == "--render-samples" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int rsamp)) renderOverrides.Samples = rsamp;
    if (argv[i] == "--render-preview" && i + 1 < argv.Length) renderOverrides.PreviewFolder = argv[i + 1];   // JPEG previews + progress.json while rendering
    if (argv[i] == "--render-preview-every" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int rpe)) renderOverrides.PreviewEvery = rpe;
    if (argv[i] == "--render-supersampling" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out int rss)) renderOverrides.SuperSampling = rss;
    if (argv[i] == "--sandbox") sandbox = true;   // the editor: open the engine's own folder, without the project launcher
}
if (IsEditor) OwnConsole.Close();
if (checkUpdate)
{
    var found = Updater.CheckAsync().GetAwaiter().GetResult();
    Log.Info(found == null ? $"SolciteEngine {Updater.CurrentVersion} is up to date." : $"New version available: {found.Tag} (running {Updater.CurrentVersion}).");
    return 0;
}
if (update && Updater.CheckAndInstall()) return 0;   // the updater script swaps the files and relaunches once we exit

// The editor opens the map saved by the last Save.
if (IsEditor) generated = true;
#if !GAME
SolciteEngine.Editor.ProjectPaths? chosenProject = null;
if (IsEditor && newProjectLocation != null && newProjectName != null && !versionControl)
{
    var created = SolciteEngine.Editor.ProjectPaths.Create(newProjectLocation, newProjectName,
        animationProject ? SolciteEngine.Editor.ProjectKind.Animation : SolciteEngine.Editor.ProjectKind.Game, out string createError);
    if (created == null) { Log.Warn($"Cannot create the project: {createError}"); return 1; }
    projectFolder = created.Root;
}
// The editor asks which project to open (or create) first, unless a project or smoke-test option says otherwise.
// With version control the launcher creates the project: it takes network time, and a failure has to be seen.
bool createVersioned = IsEditor && versionControl && newProjectLocation != null && newProjectName != null;
bool showLauncher = createVersioned || (IsEditor && projectFolder == null && !sandbox && (maxFrames == 0 || forceLauncher));
if (IsEditor && projectFolder != null)
{
    chosenProject = SolciteEngine.Editor.ProjectPaths.Open(projectFolder, out string projectError);
    if (chosenProject == null) { Log.Warn($"Cannot open the project: {projectError}"); showLauncher = true; }
    // A project to convert, or without its key: the launcher asks first. Not in runs that nobody watches, or for a build
    else if (maxFrames == 0 && !renderOnStart && !buildHelper && !buildGame && builtGame == null && mcpPort == 0)
        showLauncher = SolciteEngine.Editor.ProjectLauncher.HasQuestion(chosenProject);
}
#endif


using var window = new Window(IsEditor ? "SolciteEngine Editor" : "SolciteEngine", buildHelper ? 860 : 1280, 720, maxFrames) { IsEditor = IsEditor, UncappedFps = noVsync, ScreenshotPath = screenshot, StartMenu = startMenu, McpPort = mcpPort, CollabCommand = collab };
#if !GAME
window.ShowLauncher = showLauncher;
if (createVersioned)
    window.NewVersionedProject = (newProjectLocation!, newProjectName!, animationProject ? SolciteEngine.Editor.ProjectKind.Animation : SolciteEngine.Editor.ProjectKind.Game);
window.RenderOnStart = renderOnStart;
window.RenderOverrides = renderOverrides;
window.RunSetup = IsEditor && (maxFrames == 0 || forceSetup);   // smoke tests skip it unless --setup is given
window.ForceSetup = forceSetup;
window.Project = chosenProject;
window.ShowBuildHelper = buildHelper;
window.BuiltGame = builtGame;
#endif
if (noSplash || buildHelper) window.Splash.IsActive = false;
window.BuildGameAndExit = buildGame && IsEditor;
window.Initialize = w =>
{
    GamePostProcessing.Setup(w, IsEditor);
    w.Renderer.View = view;
    w.Renderer.FillSaail = saailFill;
    w.Renderer.FillGeometry = screenshot != null;
    if (saail is { } wantedSaail) (w.Renderer.Post.Saail.Enabled, w.Renderer.Post.Saail.Quality) = (true, wantedSaail);
    if (asail) w.Renderer.Post.Saail.Mode = SaailMode.Advanced;

    // "--camera": a fixed view for screenshots; camera scripts leave the camera alone, as in the editor's free view.
    if (cameraView is { Length: 6 } c)
    {
        w.Game.ViewDetached = true;
        w.Camera.Position = new Vector3(c[0], c[1], c[2]);
        w.Camera.LookAt(new Vector3(c[3], c[4], c[5]));
    }

#if !GAME
    // A project of its own: its saved game, or a fresh empty scene for a new project.
    if (IsEditor && w.Project is { IsEngineSandbox: false } project)
    {
        if (!SolciteEngine.Editor.ProjectLoader.TryBuild(w, project))
        {
            BuildNewProjectScene(w);
            if (project.IsAnimation) AddAnimationProps(w);
        }
        return;
    }
#endif

    // "--generated": the game the editor wrote with Save (Generated/GeneratedGame) instead of the empty scene.
#if EDITOR
    // The Editor build has no game inside: the sandbox's saved game is compiled in memory like any project's.
    if (generated && w.Project != null && SolciteEngine.Editor.ProjectLoader.TryBuild(w, w.Project))
    {
        if (startScene != null) w.Scenes.LoadNow(startScene);
        return;
    }
#endif

    // Nothing compiled yet: start from an empty scene (sun, sky and a ground).
    if (testRoom) BuildTestRoom(w, setCamera: cameraView == null);
    else BuildNewProjectScene(w);
    if (sea) w.Scene.Add(new Water(0f, 0.5f, 0f, 60f, 60f) { ReachHorizon = true });
    if (extraLights > 0) AddTestLights(w, extraLights, setCamera: cameraView == null);
    if (denseMeshes > 0) AddDenseMeshes(w, denseMeshes, setCamera: cameraView == null);
    if (testMeshes > 0) AddTestMeshes(w, testMeshes, setCamera: cameraView == null);
    if (dry) w.Scene.Rain = null;
    if (playSound != null) Sound.PlayOnce(playSound, 0.5f);
    foreach (var name in offList) foreach (var e in w.Renderer.Post.Effects) if (e.Name == name) e.Enabled = false;
    if (offList.Contains("Software")) w.Renderer.SoftwareRaster = false;
    if (offList.Contains("Streaming")) w.Renderer.GeometryStreaming = false;
    if (depthPrepass) w.Renderer.DepthPrepass = DepthPrepassMode.On;
    if (offList.Contains("Prepass")) w.Renderer.DepthPrepass = DepthPrepassMode.Off;
    if (noReflect) { w.Renderer.ReflectionsEnabled = false; foreach (var water in w.Scene.Waters) water.ReflectionEnabled = false; }
    if (noSky) w.Renderer.SkyboxEnabled = false;
    if (shadowSoftness is { } softness && w.Scene.Sun is { } softSun) softSun.ShadowSoftness = softness;
    if (noShadow) w.Renderer.ShadowsEnabled = false;
    if (renderScale is { } fixedScale)
    {
        w.Renderer.FillGeometry = false;   // full-size screenshots otherwise
        (w.Renderer.Resolution.MinScale, w.Renderer.Resolution.MaxScale) = (fixedScale, fixedScale);
    }
    if (offList.Contains("DynamicResolution")) w.Renderer.Resolution.Enabled = false;
    if (offList.Contains("Staggering")) w.Renderer.StaggeredShadows = false;
};
window.Run();
return Environment.ExitCode;   // 0, or 1 when --build-game failed

static float[] ParseFloats(string text) =>
    text.Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

// ---- A new project's scene: sun, sky and a ground to build on ---------------------------------------------------------
static void BuildNewProjectScene(Window window)
{
    var scene = window.Scene;
    scene.Name = "Main";
    scene.Sun = new Sun { TimeOfDay = 14f, Latitude = 45f, Declination = 20f, Intensity = 2.2f };
    scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer() });
    var ground = new GameObject(Primitives.Plane(60f, 60f, 1), 0, 0, 0) { Name = "Ground", CastShadow = false };
    ground.SetTexture(ModelCache.Register("procedural:floor", Texture.Checkerboard(512, 16, (200, 200, 200), (120, 125, 120))));
    ground.Material.SpecularStrength = 0.1f;
    scene.Add(ground);
    window.Camera.Position = new Vector3(0f, 3f, 9f);
    window.Camera.LookAt(new Vector3(0f, 1f, 0f));
}

// ---- "--lights N": N lamps spread over the ground, at night, with crates to throw shadows ------------------------------
static void AddTestLights(Window window, int count, bool setCamera)
{
    var scene = window.Scene;
    scene.Sun = null;
    scene.Skybox = null;
    scene.AmbientIntensity = 0.02f;
    var random = new Random(1);
    float Spread() => (random.NextSingle() - 0.5f) * 58f;
    for (int i = 0; i < 60; i++) scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(Spread(), 0.5f, Spread())) { Name = $"Crate {i}" });
    for (int i = 0; i < count; i++)
    {
        var hue = Color4.FromHsv(new Vector4(random.NextSingle(), 0.8f, 1f, 1f));
        var position = new Vector3(Spread(), 1.2f, Spread());
        if (i % 8 == 7)
        {
            var aim = new Vector3(0.4f, -1f, 0.2f);
            scene.AddLight(new SpotLight(position + Vector3.UnitY * 3f, aim) { Name = $"Spot {i}", Color = hue, Intensity = 12f, Range = 9f, CastShadow = true });
            scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(position.X, 0.5f, position.Z) + aim * new Vector3(3.7f, 0f, 3.7f)) { Name = $"Lit crate {i}" });
        }
        else scene.AddLight(new PointLight(position, hue, 2f, 4f) { Name = $"Lamp {i}" });
    }
    if (!setCamera) return;
    window.Camera.Position = new Vector3(0f, 14f, 30f);
    window.Camera.LookAt(Vector3.Zero);
}

// ---- "--meshes N": N round shapes of 3,000 to 6,000 triangles over the ground, always the same ones -----------------
static void AddDenseMeshes(Window window, int count, bool setCamera)
{
    var random = new Random(1);
    Mesh? mesh = null;
    int side = (int)MathF.Ceiling(MathF.Sqrt(count));
    for (int i = 0; i < count; i++)
    {
        // Four copies of each, so that there is something to stream as well as something to draw together
        if (i % 4 == 0)
        {
            mesh = Primitives.Torus(0.9f + random.NextSingle() * 0.3f, 0.4f, 800, 200);
            mesh.GenerateLods();
        }
        window.Scene.Add(new GameObject(mesh!, new Vector3((i % side - (side - 1) * 0.5f) * 3.4f, 1.5f, i / side * -3.4f))
        {
            Name = $"Dense {i}", EulerAngles = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 360f,
        });
    }
    if (!setCamera) return;
    window.Camera.Position = new Vector3(0f, 3f, 5f);
    window.Camera.LookAt(new Vector3(0f, 1f, -4f));
}

static void AddTestMeshes(Window window, int count, bool setCamera)
{
    var random = new Random(1);
    float Spread() => (random.NextSingle() - 0.5f) * 58f;
    for (int i = 0; i < count; i++)
    {
        var position = new Vector3(Spread(), 0.4f + random.NextSingle() * 3f, Spread());
        // No two alike: shapes that share a mesh would fit in the GPU's caches, as those of a real scene do not
        float size = 0.5f + random.NextSingle() * 0.2f;
        var mesh = i % 2 == 0 ? Primitives.Torus(size, 0.2f, 100, 30) : Primitives.Sphere(size, 56);
        window.Scene.Add(new GameObject(mesh, position)
        {
            Name = $"Shape {i}", UniformScale = 0.5f + random.NextSingle() * 1.5f,
            EulerAngles = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 360f,
        });
    }
    if (!setCamera) return;
    window.Camera.Position = new Vector3(0f, 6f, 24f);
    window.Camera.LookAt(Vector3.Zero);
}

// ---- The test room: a closed 6 m cube (red / green / blue / white walls), a red and a green ball, one white light ----------
// For every lighting test (global illumination, shadows, reflections...): the only light is inside the room, so what the
// walls and balls show is bounced light. Start it with "--testroom"; "--camera" still overrides the view.
static void BuildTestRoom(Window window, bool setCamera)
{
    const float half = 3f, wall = 0.2f, height = 6f;
    var scene = window.Scene;
    scene.Name = "TestRoom";
    scene.Sun = null;                 // a closed room: no sun, no sky, almost no ambient
    scene.Skybox = null;
    scene.AmbientIntensity = 0.01f;

    GameObject Box(string name, Vector3 centre, Vector3 size, Color4 colour)
    {
        var box = new GameObject(Primitives.Cube(1f), centre) { Name = name, Scale = size };
        box.Material.Color = colour;
        box.Material.SpecularStrength = 0.05f;
        box.Material.Roughness = 1f;
        box.Material.Metallic = 0f;
        scene.Add(box);
        return box;
    }

    var white = new Color4(0.8f, 0.8f, 0.8f, 1f);
    float outer = half * 2f + wall * 2f;
    Box("Floor", new Vector3(0, -wall / 2, 0), new Vector3(outer, wall, outer), white);
    Box("Ceiling", new Vector3(0, height + wall / 2, 0), new Vector3(outer, wall, outer), white);
    Box("Wall White (front)", new Vector3(0, height / 2, half + wall / 2), new Vector3(outer, height, wall), white);
    Box("Wall Blue (back)", new Vector3(0, height / 2, -half - wall / 2), new Vector3(outer, height, wall), new Color4(0.1f, 0.2f, 0.85f, 1f));
    Box("Wall Red (left)", new Vector3(-half - wall / 2, height / 2, 0), new Vector3(wall, height, outer), new Color4(0.85f, 0.1f, 0.1f, 1f));
    Box("Wall Green (right)", new Vector3(half + wall / 2, height / 2, 0), new Vector3(wall, height, outer), new Color4(0.1f, 0.75f, 0.15f, 1f));

    GameObject Ball(string name, Vector3 centre, Color4 colour)
    {
        var ball = new GameObject(Primitives.Sphere(0.8f, 48), centre) { Name = name };
        ball.Material.Color = colour;
        ball.Material.SpecularStrength = 0.3f;
        ball.Material.Roughness = 0.5f;
        ball.Material.Metallic = 0f;
        scene.Add(ball);
        return ball;
    }

    Ball("Ball Red", new Vector3(-1.3f, 0.8f, -1.2f), new Color4(0.9f, 0.1f, 0.1f, 1f));
    Ball("Ball Green", new Vector3(1.1f, 0.8f, -0.1f), new Color4(0.1f, 0.85f, 0.15f, 1f));

    scene.AddLight(new PointLight(new Vector3(0f, height - 0.4f, 0f), Color4.White, intensity: 14f, range: 14f) { Name = "Room Light" });

    if (setCamera)
    {
        window.Camera.Fov = 85f;
        window.Camera.Position = new Vector3(0f, 3f, half - 0.1f);
        window.Camera.LookAt(new Vector3(0f, 2.8f, -half));
    }
}

// ---- An Animation project's first scene: the new-project scene with something to film ---------------------------------
static void AddAnimationProps(Window window)
{
    var scene = window.Scene;
    GameObject Prop(string name, Mesh mesh, Vector3 position, Color4 colour, float roughness)
    {
        var prop = new GameObject(mesh, position) { Name = name };
        prop.Material.Color = colour;
        prop.Material.Roughness = roughness;
        prop.Material.Metallic = 0f;
        scene.Add(prop);
        return prop;
    }
    Prop("Ball", Primitives.Sphere(1f, 48), new Vector3(-1.6f, 1f, 0f), new Color4(0.85f, 0.12f, 0.1f, 1f), 0.35f);
    Prop("Crate", Primitives.Cube(1.6f), new Vector3(1.6f, 0.8f, 0.4f), new Color4(0.15f, 0.45f, 0.85f, 1f), 0.6f);
    Prop("Ring", Primitives.Torus(0.9f, 0.25f), new Vector3(0f, 0.3f, -2.2f), new Color4(0.9f, 0.75f, 0.2f, 1f), 0.25f);
}
