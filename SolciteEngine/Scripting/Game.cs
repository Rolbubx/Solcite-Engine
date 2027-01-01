using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Utils;
using OpenTK.Mathematics;
using CursorState = OpenTK.Windowing.Common.CursorState;

namespace SolciteEngine.Scripting;

/// <summary>The small API scripts use to talk to the game: time, input, finding and spawning objects, timers, weather.</summary>
public sealed class Game : IInputReader
{
    private readonly Window _window;
    private int _mouseFrame = -1, _mouseHitFrame = -1;
    private Vector3 _mouseWorld;
    private RaycastHit? _mouseHit;
    private readonly List<GameTimer> _timers = new();
    private readonly List<GameTimer> _newTimers = new();
    private readonly List<PointLight> _addedLights = new();
    private bool? _freeCameraBefore;
    private float _timeScale = 1f;

    internal Game(Window window)
    {
        _window = window;
        Inputs = new InputActions(this, this);
    }

    public Scene Scene => _window.Scene;
    public Camera Camera => _window.Camera;

    /// <summary>
    /// The start-up screen: <c>Game.SplashScreen.IsActive = false</c> removes it at once, <c>Game.SplashScreen.Duration = 0.5f</c>
    /// shortens it. Best set in a script's OnStart; the splash is already visible by then, so it disappears on the
    /// first frame.
    /// </summary>
    public SplashScreen SplashScreen => _window.Splash;

    // ---- scenes ----------------------------------------------------------------------------------

    /// <summary>The name of the scene being played.</summary>
    [SolExport]
    public string SceneName => _window.Scene.Name;

    /// <summary>The names of the game's scenes (made in the editor's Hierarchy), the first one being where the game starts.</summary>
    public IReadOnlyList<string> SceneNames => _window.Scenes.Names;

    /// <summary>
    /// Switches to another scene at the end of the frame, like Unity's SceneManager.LoadScene: the current scene (its
    /// objects, scripts, sounds) is thrown away and a fresh copy of the new one starts, with its own post-processing.
    /// </summary>
    /// <example>
    /// <code>
    /// Game.LoadScene("Level2");   // at the end of this frame
    /// </code>
    /// </example>
    [SolExport]
    public void LoadScene(string name) => _window.Scenes.LoadScene(name);

    /// <summary>
    /// The post-processing of the scene being played, including its screen shaders:
    /// <c>Game.Volume.AddScreenShader("PS1")</c>, <c>Game.Volume.GetScreenShader("CRT")?.Set("Curvature", 0.2f)</c>.
    /// </summary>
    public PostProfile Volume => _window.Scene.Volume;

    /// <summary>
    /// A post-processing effect as it runs right now, to change it live:
    /// <c>Game.GetEffect&lt;ColorCorrectionEffect&gt;()!.Brightness = 0.2f</c>. Null if the pipeline has no such effect.
    /// Loading a scene sets every effect back to that scene's Volume.
    /// </summary>
    public T? GetEffect<T>() where T : PostEffect => _window.Renderer.Post.Get<T>();

    /// <summary>The real-time indirect light as it runs right now: <c>Game.Saail.Enabled = true</c>.</summary>
    public SaailSettings Saail => _window.Renderer.Post.Saail;

    /// <summary>Starts the current scene again from the beginning.</summary>
    [SolExport]
    public void ReloadScene() => _window.Scenes.LoadScene(_window.Scene.Name);

    /// <summary>The game's user interface (HUD, menus): find elements by name and change their text, value or visibility.</summary>
    public UI.UiCanvas Ui => _window.GameUi;

    // ---- time ------------------------------------------------------------------------------------

    /// <summary>Game seconds since the window opened (they follow <see cref="TimeScale"/>).</summary>
    [SolExport]
    public float Time { get; internal set; }

    /// <summary>Game seconds the last frame took (real seconds times <see cref="TimeScale"/>).</summary>
    [SolExport]
    public float DeltaTime { get; internal set; }

    /// <summary>True while the editor's Render of an Animation project is running (the world then steps by exactly 1/fps per frame).</summary>
    public bool IsRendering { get; internal set; }

    /// <summary>Real seconds the last frame took, ignoring <see cref="TimeScale"/> (for menus while the game is paused).</summary>
    [SolExport]
    public float UnscaledDeltaTime { get; internal set; }

    /// <summary>
    /// How fast the game runs: 1 = normal, 0.5 = slow motion, 0 = paused (scripts still get OnUpdate, with a delta of 0).
    /// Reset to 1 when the editor stops playing.
    /// </summary>
    [SolExport]
    public float TimeScale
    {
        get => _timeScale;
        set => _timeScale = Math.Max(0f, value);
    }

    /// <summary>True while <see cref="TimeScale"/> is 0. Setting it pauses the game or resumes it at normal speed.</summary>
    [SolExport]
    public bool Paused
    {
        get => _timeScale == 0f;
        set => _timeScale = value ? 0f : 1f;
    }

    internal int Frame { get; set; }

    // ---- input -----------------------------------------------------------------------------------

    /// <summary>
    /// Something the player can do, by name, whatever key or button does it: <c>Game.Input("Jump").WasPressed</c>,
    /// <c>Game.Input("Move").Vector</c>. The actions are in the editor's Input window, and the player can rebind them.
    /// </summary>
    public InputAction Input(string action) => Inputs.Get(action);

    /// <summary>Every input action, to add some from code, rebind them, or open the controls menu: <c>Game.Inputs.ShowMenu()</c>.</summary>
    public InputActions Inputs { get; }

    /// <summary>True while the input action is held. The same as <c>Input(action).IsDown</c>, like the four after it.</summary>
    [SolExport]
    public bool IsActionDown(string action) => Input(action).IsDown;

    /// <summary>True only on the frame the input action went down.</summary>
    [SolExport]
    public bool WasActionPressed(string action) => Input(action).WasPressed;

    /// <summary>True only on the frame the input action was released.</summary>
    [SolExport]
    public bool WasActionReleased(string action) => Input(action).WasReleased;

    /// <summary>The input action as a number: 0 to 1, or -1 to 1 for an axis.</summary>
    [SolExport]
    public float ActionValue(string action) => Input(action).Value;

    /// <summary>The direction of an input action such as Move: X to the right, Y up.</summary>
    [SolExport]
    public Vector2 ActionVector(string action) => Input(action).Vector;

    internal float ViewHeight => _window.Viewport.Height;

    /// <summary>
    /// The controller in use (the last one touched). It is never null: with nothing plugged in it just rests.
    /// </summary>
    public Gamepad Gamepad => Simulated.Gamepad ?? _window.Gamepads.Current;

    /// <summary>The controller of one player, 0 to 3, for games played together on one screen.</summary>
    public Gamepad GetGamepad(int player) => (player == 0 ? Simulated.Gamepad : null) ?? _window.Gamepads[player];

    [SolExport]
    public bool IsButtonDown(GamepadButton button) => Gamepad.IsDown(button);

    /// <summary>True only on the frame the controller button went down.</summary>
    [SolExport]
    public bool WasButtonPressed(GamepadButton button) => Gamepad.WasPressed(button);

    /// <summary>True only on the frame the controller button was released.</summary>
    [SolExport]
    public bool WasButtonReleased(GamepadButton button) => Gamepad.WasReleased(button);

    [SolExport]
    public bool IsKeyDown(Keys key) => _window.KeyboardState.IsKeyDown(key) || Simulated.IsDown(key);

    /// <summary>True only on the frame the key went down.</summary>
    [SolExport]
    public bool WasKeyPressed(Keys key) => _window.KeyboardState.IsKeyPressed(key) || Simulated.WasPressed(key);

    /// <summary>True only on the frame the key was released.</summary>
    [SolExport]
    public bool WasKeyReleased(Keys key) => _window.KeyboardState.IsKeyReleased(key) || Simulated.WasReleased(key);

    [SolExport]
    public bool IsMouseDown(MouseButton button) => _window.MouseState.IsButtonDown(button) || Simulated.IsDown(button);

    /// <summary>True only on the frame the mouse button went down (a click).</summary>
    [SolExport]
    public bool WasMousePressed(MouseButton button) => _window.MouseState.IsButtonPressed(button) || Simulated.WasPressed(button);

    /// <summary>True only on the frame the mouse button was released.</summary>
    [SolExport]
    public bool WasMouseReleased(MouseButton button) => _window.MouseState.IsButtonReleased(button) || Simulated.WasReleased(button);

    /// <summary>The cursor in the game view, in points from its top-left corner.</summary>
    [SolExport]
    public Vector2 MousePosition => _window.MouseInViewport;

    /// <summary>How far the mouse moved since the last frame, in points.</summary>
    [SolExport]
    public Vector2 MouseDelta => _window.MouseState.Delta + Simulated.MouseDelta;

    /// <summary>Mouse wheel movement this frame (positive = wheel pushed away from you).</summary>
    [SolExport]
    public float MouseScroll => _window.MouseState.ScrollDelta.Y + Simulated.Scroll;

    /// <summary>Input played by a tool (the MCP send_input), seen by scripts as if the player did it.</summary>
    internal SimulatedInput Simulated { get; } = new();

    /// <summary>True when the cursor is over a UI panel or button, so a click there is probably not meant for the world.</summary>
    [SolExport]
    public bool IsMouseOverUi => _window.Ui.Gui.IsPointOverUi(_window.MousePosition);

    /// <summary>
    /// Captures the cursor (hidden and locked, like F1): moving the mouse turns the camera and the mouse world
    /// position is the screen centre. Set it back to false to release the cursor. Released when the editor stops playing.
    /// </summary>
    [SolExport]
    public bool CursorLocked
    {
        get => _window.CursorState == CursorState.Grabbed;
        set
        {
            if (value != CursorLocked) _window.ToggleMouseCapture();
        }
    }

    // ---- display ---------------------------------------------------------------------------------

    /// <summary>
    /// True when the game covers the whole screen. In the editor the value is kept but the editor's window does not
    /// change: try it in the built game.
    /// </summary>
    /// <example>
    /// <code>
    /// if (Game.WasKeyPressed(Keys.F11)) Game.Fullscreen = !Game.Fullscreen;
    /// </code>
    /// </example>
    public bool Fullscreen
    {
        get => _window.Fullscreen;
        set => _window.Fullscreen = value;
    }

    /// <summary>
    /// The size of the game's picture, in a window or in full screen. In full screen the screen takes the closest mode
    /// it has. Built game only, like <see cref="Fullscreen"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// Game.SetResolution(1920, 1080);
    /// </code>
    /// </example>
    public void SetResolution(int width, int height) => _window.SetResolution(width, height);

    /// <summary>The width of the game's picture, in pixels.</summary>
    public int ResolutionWidth => _window.Resolution.X;

    /// <summary>The height of the game's picture, in pixels.</summary>
    public int ResolutionHeight => _window.Resolution.Y;

    /// <summary>The sizes the player's screen can show, smallest first: what a resolution menu lists.</summary>
    public IReadOnlyList<Vector2i> ScreenResolutions => _window.ScreenResolutions;

    /// <summary>
    /// True: each frame waits for the screen (no tearing). False: as many frames as the computer can draw. Restored
    /// when the editor stops playing.
    /// </summary>
    public bool VSync
    {
        get => _window.VSyncOn;
        set => _window.VSyncOn = value;
    }

    /// <summary>
    /// True (the default) lets WASD/QE fly the camera. Set it to false when your scripts use those keys or move the
    /// camera themselves. Restored when the editor stops playing.
    /// </summary>
    [SolExport]
    public bool FreeCamera
    {
        get => _window.FreeCamera;
        set
        {
            _freeCameraBefore ??= _window.FreeCamera;
            _window.FreeCamera = value;
        }
    }

    /// <summary>
    /// True while the editor's user flies around freely during Play ("Free view" in the toolbar): camera scripts
    /// should leave the camera alone. Always false in the built game.
    /// </summary>
    public bool ViewDetached { get; internal set; }

    /// <summary>The world point under the mouse cursor (scene hit, else the ground plane). Cached per frame.</summary>
    [SolExport]
    public Vector3 MouseWorldPosition
    {
        get
        {
            if (_mouseFrame != Frame)
            {
                _mouseWorld = _window.GetMouseWorldPosition();
                _mouseFrame = Frame;
            }
            return _mouseWorld;
        }
    }

    /// <summary>The object under the mouse cursor and the point where the cursor touches it (null over empty sky). Cached per frame.</summary>
    public RaycastHit? MouseHit
    {
        get
        {
            if (_mouseHitFrame != Frame)
            {
                var ray = _window.GetMouseRay();
                _mouseHit = Raycast(ray.Origin, ray.Direction);
                _mouseHitFrame = Frame;
            }
            return _mouseHit;
        }
    }

    // ---- scene helpers ---------------------------------------------------------------------------

    /// <summary>Plays a sound file once and forgets about it. <paramref name="at"/> makes it a 3D sound.</summary>
    public Sound? PlaySound(string file, float volume = 1f, Vector3? at = null, float pitch = 1f) => Sound.PlayOnce(file, volume, at, pitch);

    /// <summary>A sound placed in the scene, by name.</summary>
    public Sound? FindSound(string name) => Scene.FindSound(name);

    // ---- weather and light -----------------------------------------------------------------------

    /// <summary>The rain of the scene (null = dry). Change its settings while the game runs.</summary>
    public Rain? Rain
    {
        get => Scene.Rain;
        set => Scene.Rain = value;
    }

    /// <summary>
    /// Makes it rain: the sky closes over, fog thickens, the ground gets wet and forms puddles.
    /// <paramref name="seconds"/> is how long it lasts before it eases off and the sun comes back (0 = until <see cref="StopRain"/>).
    /// </summary>
    public Rain StartRain(float intensity = 0.7f, float seconds = 90f)
    {
        var rain = Scene.Rain ??= new Rain();
        rain.Enabled = true;
        rain.Intensity = intensity;
        rain.Duration = seconds;
        rain.Restart();
        return rain;
    }

    /// <summary>Lets the rain ease off now (the sky clears and the ground dries by itself).</summary>
    public void StopRain()
    {
        if (Scene.Rain is { } rain && rain.Amount > 0f)
        {
            rain.Duration = rain.Elapsed + rain.FadeTime;   // its normal ending, starting now
            rain.Pause = 0f;
        }
    }

    /// <summary>The sun and the time of day (null if the scene has no sun).</summary>
    public Sun? Sun => Scene.Sun;

    /// <summary>Moves the sun to a time of day, 0-24 hours (14.5 = half past two).</summary>
    public void SetTimeOfDay(float hours)
    {
        if (Scene.Sun is { } sun) sun.TimeOfDay = hours;
    }

    /// <summary>The water under (x, z) of <paramref name="position"/>, or null: ask it for <c>GetHeightAt</c>, or <c>Splash</c> it.</summary>
    public Water? WaterAt(Vector3 position) => Scene.WaterAt(position);

    /// <summary>
    /// The volume of flowing water with water under <paramref name="position"/>, or null: ask it for its depth or current,
    /// <c>Push</c> it, or add a <c>FluidSource</c> to its <c>Sources</c>.
    /// </summary>
    public FluidVolume? FluidAt(Vector3 position) => Scene.FluidAt(position);

    /// <summary>
    /// Pours water that flows (1 = a cubic metre, 0.01 = a bucket) onto the ground under <paramref name="position"/>. The scene
    /// needs a <see cref="FluidVolume"/> there. Returns how much was added: all of it, or 0 outside every volume.
    /// </summary>
    public float AddWater(Vector3 position, float cubicMetres, float radius = 0.5f)
    {
        foreach (var fluid in Scene.Fluids)
            if (fluid.AddWater(position, cubicMetres, radius) is > 0f and var added) return added;
        return 0f;
    }

    /// <summary>Takes water that flows away from around <paramref name="position"/>. Returns how much there was to take (m³).</summary>
    public float RemoveWater(Vector3 position, float cubicMetres, float radius = 0.5f)
    {
        float removed = 0f;
        foreach (var fluid in Scene.Fluids) removed += fluid.RemoveWater(position, cubicMetres - removed, radius);
        return removed;
    }

    /// <summary>
    /// The height of the water's surface over or under <paramref name="position"/>, of a sea (waves included) or of water that
    /// flows. False if there is no water there.
    /// </summary>
    public bool TryGetWaterSurface(Vector3 position, out float height) => Scene.TryGetWater(position, out height, out _);

    /// <summary>
    /// How many metres <paramref name="position"/> is under water, 0 if it is not. At the feet of a character it is how deep
    /// they stand in it; at the eyes, above 0 means they are under.
    /// </summary>
    public float WaterDepth(Vector3 position) =>
        Scene.TryGetWater(position, out float surface, out _) ? MathF.Max(surface - position.Y, 0f) : 0f;

    /// <summary>The current at <paramref name="position"/> in m/s (always level; zero in a sea, on dry land, and above or below the water).</summary>
    public Vector3 WaterFlow(Vector3 position) =>
        Scene.TryGetWater(position, out float surface, out var flow) && surface >= position.Y ? new Vector3(flow.X, 0f, flow.Y) : Vector3.Zero;

    /// <summary>Sends rings across the water at <paramref name="position"/> (nothing happens if there is no water there).</summary>
    public void Splash(Vector3 position, float strength = 1f)
    {
        if (Scene.WaterAt(position) is { } water) water.Splash(new Vector3(position.X, water.Level, position.Z), strength);
        Scene.FluidAt(position)?.Splash(position, strength);
    }

    /// <summary>Base fog density per metre (0 = clear air, 0.002 = light haze, 0.01 = thick fog).</summary>
    public float Fog
    {
        get => Scene.Fog;
        set => Scene.Fog = value;
    }

    /// <summary>
    /// Adds a point light (a lamp, a fire, a muzzle flash). There can be as many as you want.
    /// Lights added here are removed when the editor stops playing.
    /// </summary>
    public PointLight AddLight(Vector3 position, Color4? color = null, float intensity = 1f, float range = 15f)
    {
        var light = new PointLight(position, color, intensity, range) { Name = "Script light" };
        Scene.AddLight(light);
        _addedLights.Add(light);
        return light;
    }

    public void RemoveLight(PointLight light)
    {
        Scene.PointLights.Remove(light);
        _addedLights.Remove(light);
    }

    // ---- finding, spawning and queries -----------------------------------------------------------

    [SolExport]
    public GameObject? Find(string name) => Scene.Find(name);

    [SolExport]
    public List<GameObject> FindByTag(string tag) => Scene.FindByTag(tag);

    /// <summary>The scene's navigation mesh (see <see cref="NavMeshSurface"/>), or null if none was baked.</summary>
    public NavMesh? NavMesh => Scene.NavMesh;

    /// <summary>The shortest walkable path between two points on the navigation mesh (a failed path if there is no mesh).</summary>
    public NavPath FindPath(Vector3 from, Vector3 to) => Scene.NavMesh?.FindPath(from, to) ?? NavPath.None;

    /// <summary>Height of the first solid surface straight below (x, z), or <paramref name="fallback"/> if there is none.</summary>
    [SolExport]
    public float GroundHeight(float x, float z, float fallback = 0f)
    {
        var hit = Scene.Raycast(new Vector3(x, 10000f, z), -Vector3.UnitY, out float distance);
        return hit == null ? fallback : 10000f - distance;
    }

    /// <summary>The closest object along a ray, within <paramref name="maxDistance"/> (null if nothing is hit).</summary>
    public RaycastHit? Raycast(Vector3 origin, Vector3 direction, float maxDistance = float.MaxValue)
    {
        var obj = Scene.Raycast(origin, direction, out float distance);
        if (obj == null || distance > maxDistance) return null;
        return new RaycastHit(obj, new Ray(origin, direction).GetPoint(distance), distance);
    }

    /// <summary>Solid objects near a point (bounding boxes only, so cheap enough to call every frame).</summary>
    [SolExport]
    public List<GameObject> OverlapSphere(Vector3 center, float radius) => Scene.OverlapSphere(center, radius);

    /// <summary>
    /// Casts a ray through the physics world (what <see cref="Rigidbody"/> bodies and every solid object collide with):
    /// the closest hit with its surface normal, or null. <paramref name="ignore"/> skips one object, usually the shooter.
    /// Triggers are never hit.
    /// </summary>
    public Core.Physics.PhysicsHit? PhysicsRaycast(Vector3 origin, Vector3 direction, float maxDistance = 1000f, GameObject? ignore = null) =>
        Scene.PhysicsRaycast(origin, direction, maxDistance, out var hit, ignore) ? hit : null;

    /// <summary>Sweeps a sphere of <paramref name="radius"/> along <paramref name="direction"/> through the physics world; null if it travels <paramref name="maxDistance"/> freely.</summary>
    public Core.Physics.PhysicsHit? PhysicsSphereCast(Vector3 origin, float radius, Vector3 direction, float maxDistance = 1000f, GameObject? ignore = null) =>
        Scene.PhysicsSphereCast(origin, radius, direction, maxDistance, out var hit, ignore) ? hit : null;

    /// <summary>Every solid object that a sphere overlaps, tested against the real collider shapes (see <see cref="OverlapSphere"/> for the cheap bounding-box version).</summary>
    [SolExport]
    public List<GameObject> PhysicsOverlapSphere(Vector3 center, float radius, GameObject? ignore = null) =>
        Scene.PhysicsOverlapSphere(center, radius, ignore);

    /// <summary>Creates a primitive ("cube", "sphere", "cylinder", "cone", "capsule", "torus") and adds it to the scene.</summary>
    /// <example>
    /// <code>
    /// var ball = Game.Spawn("sphere", new Vector3(0f, 5f, 0f), new Color4(1f, 0.3f, 0.2f, 1f));
    /// ball.Position += Vector3.UnitX;   // then move it like any other object
    /// </code>
    /// </example>
    public GameObject Spawn(string primitive, Vector3 position, Color4? color = null)
    {
        Mesh mesh = primitive.ToLowerInvariant() switch
        {
            "sphere" => Primitives.Sphere(),
            "cylinder" => Primitives.Cylinder(),
            "cone" => Primitives.Cone(),
            "capsule" => Primitives.Capsule(),
            "torus" => Primitives.Torus(),
            _ => Primitives.Cube(),
        };
        var obj = new GameObject(mesh, position) { Name = primitive, Color = color ?? Color4.White };
        Scene.Add(obj);
        return obj;
    }

    /// <summary>Loads a model file (cached, so spawning the same file many times is cheap) and adds it to the scene. Null if it cannot be loaded.</summary>
    [SolExport]
    public GameObject? SpawnModel(string file, Vector3 position)
    {
        var model = Model.TryLoad(file);
        if (model == null) return null;
        var obj = new GameObject(model, position) { Name = Path.GetFileNameWithoutExtension(file) };
        Scene.Add(obj);
        return obj;
    }

    /// <summary>
    /// Adds a copy of a prefab (Prefabs/&lt;name&gt;.prefab, saved in the editor with "Save as prefab") to the scene at
    /// <paramref name="position"/>, with its children and scripts. Null (and a warning) if there is no such prefab.
    /// </summary>
    [SolExport]
    public GameObject? SpawnPrefab(string name, Vector3 position) => Prefab.Spawn(Scene, name, position);

    /// <summary>Adds a copy of <paramref name="original"/> (with its scripts and their settings) to the scene at <paramref name="position"/>.</summary>
    [SolExport]
    public GameObject Instantiate(GameObject original, Vector3 position)
    {
        var copy = original.Clone();
        copy.Position = position;
        Scene.Add(copy);
        return copy;
    }

    public void Destroy(GameObject obj) => obj.Destroy();

    /// <summary>Destroys the object <paramref name="seconds"/> from now (if it still exists then).</summary>
    public void Destroy(GameObject obj, float seconds) => After(seconds, () =>
    {
        if (!obj.IsDestroyed) obj.Destroy();
    });

    // ---- timers ----------------------------------------------------------------------------------

    /// <summary>Runs <paramref name="action"/> once, <paramref name="seconds"/> from now. Keep the timer to cancel it.</summary>
    public GameTimer After(float seconds, Action action) => AddTimer(new GameTimer(seconds, false, action));

    /// <summary>Runs <paramref name="action"/> every <paramref name="seconds"/> until the timer is cancelled.</summary>
    public GameTimer Every(float seconds, Action action) => AddTimer(new GameTimer(seconds, true, action));

    private GameTimer AddTimer(GameTimer timer)
    {
        _newTimers.Add(timer); // joins on the next tick, so starting a timer from a timer is safe
        return timer;
    }

    // ---- random ----------------------------------------------------------------------------------

    /// <summary>A random number from <paramref name="min"/> to <paramref name="max"/>.</summary>
    public float Random(float min, float max) => min + (float)System.Random.Shared.NextDouble() * (max - min);

    /// <summary>A random whole number from <paramref name="min"/> up to, but not including, <paramref name="max"/>.</summary>
    public int Random(int min, int max) => System.Random.Shared.Next(min, max);

    /// <summary>True with the given probability (0.25 = one time in four).</summary>
    [SolExport]
    public bool Chance(float probability) => System.Random.Shared.NextDouble() < probability;

    /// <summary>A random point within <paramref name="radius"/> of <paramref name="center"/> on the horizontal plane (same height as the centre).</summary>
    [SolExport]
    public Vector3 RandomPointAround(Vector3 center, float radius)
    {
        float angle = Random(0f, MathF.Tau);
        float distance = radius * MathF.Sqrt((float)System.Random.Shared.NextDouble()); // uniform over the disc
        return center + new Vector3(MathF.Cos(angle) * distance, 0f, MathF.Sin(angle) * distance);
    }

    public void Log(string message) => Utils.Log.Info($"[script] {message}");

    // ---- plumbing --------------------------------------------------------------------------------

    /// <summary>Advances the timers (only while the scene simulates).</summary>
    internal void Tick(float deltaTime)
    {
        if (!Scene.Simulate) return;
        _timers.AddRange(_newTimers);
        _newTimers.Clear();
        _timers.RemoveAll(t => !t.Tick(deltaTime));
    }

    /// <summary>Forgets what belonged to the old scene (timers, lights added by scripts) when another scene is loaded.</summary>
    internal void ResetForNewScene()
    {
        _timers.Clear();
        _newTimers.Clear();
        _addedLights.Clear();
        Inputs.HideMenu();
        _window.Gamepads.Silence();
    }

    /// <summary>Undoes what scripts changed through this API, when the editor stops playing.</summary>
    internal void Reset()
    {
        _timers.Clear();
        _newTimers.Clear();
        _timeScale = 1f;
        foreach (var light in _addedLights) Scene.PointLights.Remove(light);
        _addedLights.Clear();
        if (_freeCameraBefore is { } free) _window.FreeCamera = free;
        _freeCameraBefore = null;
        Inputs.Reset();
        CursorLocked = false;
        _window.ResetDisplay();
        _window.Gamepads.Silence();
    }
}

/// <summary>What is held at once by <see cref="SimulatedInput"/>. Sticks have X to the right and Y up, triggers go from 0 to 1.</summary>
internal sealed record InputFrame
{
    public IReadOnlyCollection<Keys> Keys { get; init; } = Array.Empty<Keys>();
    public IReadOnlyCollection<MouseButton> MouseButtons { get; init; } = Array.Empty<MouseButton>();
    public Vector2? MousePosition { get; init; }
    /// <summary>Total movement, spread over the whole duration.</summary>
    public Vector2 MouseMove { get; init; }
    public float Scroll { get; init; }
    public bool UsesGamepad { get; init; }
    public IReadOnlyCollection<GamepadButton> Buttons { get; init; } = Array.Empty<GamepadButton>();
    public Vector2 LeftStick { get; init; }
    public Vector2 RightStick { get; init; }
    public float LeftTrigger { get; init; }
    public float RightTrigger { get; init; }
}

/// <summary>
/// Keyboard, mouse and controller input played by a tool, next to the real one. It is held for a time and then released by
/// itself, so nothing can stay stuck. <see cref="Step"/> is called once per frame, before the scripts run.
/// </summary>
internal sealed class SimulatedInput
{
    private static readonly InputFrame None = new();

    private sealed class Wait
    {
        public float SecondsLeft;
        public int FramesAfter = 2;   // the last held frame, then the one that shows the release
        public required Action Done;
    }

    private readonly Gamepad _pad = new(0);
    private readonly List<Wait> _waits = new();
    private InputFrame _requested = None, _now = None, _before = None;
    private float _duration, _secondsLeft;
    private bool _holding;

    /// <summary>Something is held, being released, or waited for: the world must keep running.</summary>
    public bool Busy => _holding || _waits.Count > 0 || _now != None || _before != None;

    public Vector2 MouseDelta { get; private set; }
    public float Scroll { get; private set; }
    public Vector2? MousePosition => _now.MousePosition;

    /// <summary>The simulated controller while it is in use (including the frame of its release), else null.</summary>
    public Gamepad? Gamepad => _now.UsesGamepad || _before.UsesGamepad ? _pad : null;

    public IEnumerable<Keys> Held => _now.Keys;
    public IEnumerable<Keys> Pressed => _now.Keys.Where(k => !_before.Keys.Contains(k));
    public IEnumerable<Keys> Released => _before.Keys.Where(k => !_now.Keys.Contains(k));

    public bool IsDown(Keys key) => _now.Keys.Contains(key);
    public bool WasPressed(Keys key) => IsDown(key) && !_before.Keys.Contains(key);
    public bool WasReleased(Keys key) => !IsDown(key) && _before.Keys.Contains(key);

    public bool IsDown(MouseButton button) => _now.MouseButtons.Contains(button);
    public bool WasPressed(MouseButton button) => IsDown(button) && !_before.MouseButtons.Contains(button);
    public bool WasReleased(MouseButton button) => !IsDown(button) && _before.MouseButtons.Contains(button);

    /// <summary>Holds <paramref name="input"/> from the next frame for <paramref name="seconds"/> (at least one frame).</summary>
    public void Hold(InputFrame input, float seconds)
    {
        _requested = input;
        _duration = _secondsLeft = Math.Max(seconds, 0.001f);
        _holding = true;
    }

    /// <summary>Calls <paramref name="done"/> from <see cref="Step"/> once <paramref name="seconds"/> have gone by.</summary>
    public void After(float seconds, Action done) => _waits.Add(new Wait { SecondsLeft = seconds, Done = done });

    public void Step(float deltaTime)
    {
        _before = _now;
        MouseDelta = Vector2.Zero;
        Scroll = 0f;

        if (_holding && _secondsLeft > 0f)
        {
            _now = _requested;
            MouseDelta = _now.MouseMove * (MathF.Min(deltaTime, _secondsLeft) / _duration);
            if (_secondsLeft == _duration) Scroll = _now.Scroll;   // a notch of the wheel happens once
            _secondsLeft -= deltaTime;
        }
        else
        {
            _now = None;
            _holding = false;
        }
        ReadPad();

        for (int i = 0; i < _waits.Count; i++)
        {
            var wait = _waits[i];
            if (wait.SecondsLeft > 0f) wait.SecondsLeft -= deltaTime;
            else if (--wait.FramesAfter <= 0)
            {
                _waits.RemoveAt(i--);
                wait.Done();
            }
        }
    }

    /// <summary>Releases everything at once and ends every wait (the game stops).</summary>
    public void Clear()
    {
        _now = _before = _requested = None;
        _holding = false;
        MouseDelta = Vector2.Zero;
        Scroll = 0f;
        _pad.Disconnect();
        var waits = _waits.ToArray();
        _waits.Clear();
        foreach (var wait in waits) wait.Done();
    }

    private void ReadPad()
    {
        if (Gamepad == null) return;
        Span<byte> buttons = stackalloc byte[15];
        foreach (var button in _now.Buttons)
            if ((int)button < buttons.Length) buttons[(int)button] = 1;

        // Read expects raw axes: Y down, triggers at -1 when at rest
        float Trigger(float pull, GamepadButton button) => (_now.Buttons.Contains(button) ? 1f : pull) * 2f - 1f;
        Span<float> axes = stackalloc float[]
        {
            _now.LeftStick.X, -_now.LeftStick.Y, _now.RightStick.X, -_now.RightStick.Y,
            Trigger(_now.LeftTrigger, GamepadButton.LeftTrigger), Trigger(_now.RightTrigger, GamepadButton.RightTrigger),
        };
        _pad.Read("Simulated controller", buttons, axes);
    }
}
