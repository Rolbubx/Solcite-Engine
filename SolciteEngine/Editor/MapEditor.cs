using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.UI;
using SolciteEngine.Utils;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;

namespace SolciteEngine.Editor;

public enum EditorTool
{
    /// <summary>Click objects to select them.</summary>
    Select,

    /// <summary>Select, and drag the arrows to move the selected object.</summary>
    Move,

    /// <summary>Select, and drag the rings to rotate the selected object.</summary>
    Rotate,

    /// <summary>Select, and drag the cubes to scale the selected object.</summary>
    Scale,

    /// <summary>Sculpt and paint the terrain with a brush.</summary>
    Terrain,
}

/// <summary>
/// The in-game map editor (enabled with <c>IsEditor</c> in Program.cs): docked panels around a 3D viewport. Drop model
/// files onto the window, drag shapes, prefabs and scripts out of the Project panel, move/rotate/scale objects and lights with gizmos, edit
/// the lighting and post-processing, design the game's UI, attach C# scripts (edited in Visual Studio Code or any other
/// editor), sculpt terrain, press Play to try it and Save to write the whole game to the project's <c>generated-game/</c> folder.
/// </summary>
public sealed partial class MapEditor : IDisposable
{
    private readonly Window _window;
    private readonly TransformGizmo _gizmo;
    private readonly LightMarkers _markers;
    private readonly BrushRing _ring;
    private readonly ColliderOutline _colliderOutline;
    private readonly List<(string text, bool error)> _output = new();
    private readonly Dictionary<GameObject, (Vector3 position, Quaternion rotation, Vector3 scale, bool enabled, bool visible)> _snapshot = new();
    private readonly HashSet<GameObject> _existedAtPlay = new();

    private bool _scrollOutput;
    private bool _recompilePending;

    // Pressing on an object starts a pending drag that becomes real once the mouse moves a few pixels.
    private bool _freeDragPending;
    private Ray _pressRay;
    private Vector2 _pressMouse;

    // A rectangle drawn around the selected water (a unit square, scaled to the water's size).
    private readonly GameObject _waterOutline;

    private static GameObject CreateWaterOutline()
    {
        var corners = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(-0.5f, 0f, 0.5f) };
        var vertices = corners.Select(c => new Vertex(c, Vector3.UnitY, Vector2.Zero)).ToArray();
        var mesh = new Mesh(vertices, new uint[] { 0, 1, 1, 2, 2, 3, 3, 0 }, OpenTK.Graphics.OpenGL4.PrimitiveType.Lines);
        return new GameObject(mesh, Vector3.Zero)
        {
            Name = "Water outline",
            Color = new Color4(0.35f, 0.85f, 1f, 1f),
            Unlit = true,
            CastShadow = false,
            ReceiveShadow = false,
            Collision = CollisionMode.None,
            EditorOnly = true,
            Overlay = true,
            Visible = false,
        };
    }

    // The editor's own view, put back when Play stops (the game camera moves the camera while playing).
    private (Vector3 position, float yaw, float pitch, float fov) _editorView;

    public MapEditor(Window window, ProjectPaths? project)
    {
        _window = window;
        Paths = project;
        // Shaders written in the editor live in the project (Shaders/Custom) and are found before the copies in the build output
        if (Paths != null) window.Renderer.Custom.AddDirectory(Paths.CustomShaders, first: true);
        if (Paths != null) AssetDatabase.Sync(Paths);
        Settings = EditorSettings.Load(Paths);
        Scripts = new ScriptWorkspace(Paths) { SceneFolder = () => "S_" + Export.SceneWriter.Identifier(Scene.Name) };
        Prefabs = new PrefabLibrary(Paths, Scripts);

        _gizmo = new TransformGizmo(Scene);
        _waterOutline = CreateWaterOutline();
        Scene.Add(_waterOutline);
        _markers = new LightMarkers(Scene);
        _ring = new BrushRing(Scene);
        _colliderOutline = new ColliderOutline(Scene);
        Scene.Simulate = false; // edit first, press Play to run scripts
        InitScenes();
        ApplySnapSettings();

        if (Paths == null)
            Say("No project is open: scripts and the map cannot be saved.", error: true);
        else
        {
            CompileScripts(announceSuccess: false);
            EnsureSequencer();
            if (_window.LoadProblem != null) SayLoadProblem();
            else if (File.Exists(Paths.GeneratedGameFile) && !File.Exists(Paths.SceneList))
                Say("This project's levels are in the older format (C# code). Press Save to turn them into scene files; the old version goes to the backups folder.");
            else if (!Paths.IsLegacy)
                Say("This project's scenes are encrypted with a key kept on this computer, not in the project. Keep a copy of it: scene menu > Copy the project key.");
        }

        Say("Editor ready. Drop .fbx/.gltf/.glb/.obj files onto the window, or drag shapes from the Project panel (bottom). The Hierarchy lists everything in the scene.");
    }

    public ProjectPaths? Paths { get; }
    public ScriptWorkspace Scripts { get; }
    public PrefabLibrary Prefabs { get; }
    public EditorSettings Settings { get; }
    public EditorTool Tool { get; set; } = EditorTool.Select;
    public GizmoSpace Space { get; set; } = GizmoSpace.World;
    public bool Playing { get; private set; }

    private Scene Scene => _window.Scene;
    private Gui.Gui G => _window.Ui.Gui;

    // ---- selection: one thing at a time, whatever its kind (object, light, water, sound, Volume, environment) ----

    private GameObject? Selected
    {
        get => _window.DebugUI.Selected;
        set
        {
            if (value != null) ClearSelection();
            _window.DebugUI.Selected = value;
        }
    }

    /// <summary>The point or spot light picked in the viewport (shown in the inspector, movable with the gizmo).</summary>
    private Light? SelectedLight { get; set; }

    /// <summary>The scene's Volume (post-processing settings) is shown in the inspector.</summary>
    private bool VolumeSelected { get; set; }

    /// <summary>The scene's environment (sun, sky, clouds, rain, fog, ambient light) is shown in the inspector.</summary>
    private bool EnvironmentSelected { get; set; }

    /// <summary>The body of water picked in the viewport or the Hierarchy (Inspector, move and scale gizmos).</summary>
    private Water? SelectedWater { get; set; }

    /// <summary>The sound picked in the Hierarchy.</summary>
    private Sound? SelectedSound { get; set; }

    /// <summary>The scene's grass is shown in the inspector.</summary>
    private bool GrassSelected { get; set; }

    private void SelectGrass()
    {
        ClearSelection();
        GrassSelected = true;
        _rightTab = RightInspector;
    }

    private void ClearSelection()
    {
        _window.DebugUI.Selected = null;
        SelectedLight = null;
        VolumeSelected = false;
        EnvironmentSelected = false;
        SelectedWater = null;
        SelectFluid(null);
        SelectedSound = null;
        GrassSelected = false;
        SelectedUi = null;
    }

    private void SelectVolume()
    {
        ClearSelection();
        VolumeSelected = true;
        _rightTab = RightInspector;
    }

    private void SelectEnvironment()
    {
        ClearSelection();
        EnvironmentSelected = true;
        _rightTab = RightInspector;
    }

    private void SelectSound(Sound sound)
    {
        ClearSelection();
        SelectedSound = sound;
        _rightTab = RightInspector;
    }

    private void SelectLight(Light? light)
    {
        if (light != null) ClearSelection();
        SelectedLight = light;
    }

    private void SelectWater(Water? water)
    {
        if (water != null)
        {
            ClearSelection();
            _rightTab = RightInspector;
        }
        SelectedWater = water;
    }

    /// <summary>The closest water surface the ray crosses inside its rectangle, and how far along the ray.</summary>
    private Water? PickWater(Ray ray, out float distance)
    {
        Water? best = null;
        distance = float.MaxValue;
        if (MathF.Abs(ray.Direction.Y) < 1e-5f) return null;
        foreach (var water in Scene.Waters)
        {
            float t = (water.Level - ray.Origin.Y) / ray.Direction.Y;
            if (t <= 0f || t >= distance) continue;
            var p = ray.GetPoint(t);
            if (water.ReachHorizon ||
                (MathF.Abs(p.X - water.Position.X) <= water.Width * 0.5f && MathF.Abs(p.Z - water.Position.Z) <= water.Depth * 0.5f))
            {
                best = water;
                distance = t;
            }
        }
        return best;
    }

    private void ApplySnapSettings()
    {
        _gizmo.SnapEnabled = Settings.SnapEnabled;
        _gizmo.MoveSnap = Settings.MoveSnap;
        _gizmo.RotateSnap = Settings.RotateSnap;
        _gizmo.ScaleSnap = Settings.ScaleSnap;
    }

    private GizmoMode? ActiveGizmoMode => Tool switch
    {
        EditorTool.Move => GizmoMode.Move,
        EditorTool.Rotate => GizmoMode.Rotate,
        EditorTool.Scale => GizmoMode.Scale,
        _ => null,
    };

    private GizmoTarget? CurrentTarget()
    {
        if (Playing || UiMode) return null;
        if (SelectedWater != null) return GizmoTarget.For(SelectedWater);
        if (SelectedSource != null) return GizmoTarget.For(SelectedSource);
        if (SelectedFluid != null) return FluidBoxTarget();
        return SelectedLight switch
        {
            PointLight p => GizmoTarget.For(p),
            SpotLight s => GizmoTarget.For(s),
            ReflectionProbe r => GizmoTarget.For(r),
            IrradianceVolume v => GizmoTarget.For(v),
            _ => Selected is { IsDestroyed: false } obj ? GizmoTarget.For(obj) : null,
        };
    }

    // ---- messages --------------------------------------------------------------------------------

    /// <summary>A line in the console, for what happened before the editor opened.</summary>
    internal void Announce(string text) => Say(text);

    private void Say(string text, bool error = false)
    {
        _output.Add((text, error));
        _capture?.Add((error ? "ERROR: " : "") + text);
        if (_output.Count > 200) _output.RemoveAt(0);
        _scrollOutput = true;
        if (error) Log.Warn(text); else Log.Info(text);
    }

    // ---- input -----------------------------------------------------------------------------------

    /// <summary>Left click in the viewport (not over a panel).</summary>
    public void OnMouseDown(MouseButtonEventArgs e)
    {
        MarkEdited();
        if (e.Button != MouseButton.Left || Playing) return;

        if (UiMode)
        {
            BeginUiDrag();
            return;
        }
        if (Tool == EditorTool.Terrain) return; // strokes are handled in Update

        var ray = _window.GetMouseRay();
        var target = CurrentTarget();
        if (ActiveGizmoMode != null && target != null && _gizmo.TryBeginDrag(ray, target)) return;

        if (_markers.Pick(ray, _window.Camera) is { } light)
        {
            SelectLight(light);
            return;
        }
        if (PickSource(ray))
        {
            BeginFreeDragOf(ray);
            return;
        }

        if (_editingColliders)
        {
            PickCollisionShape(ray);   // only the collision shapes can be picked and dragged here
            return;
        }

        var hit = Scene.Raycast(ray.Origin, ray.Direction, out float hitDistance);
        if (PickWater(ray, out float waterDistance) is { } water && (hit == null || waterDistance < hitDistance))
        {
            SelectWater(water);
            BeginFreeDragOf(ray);
            return;
        }
        if (PickFluid(ray, hit == null ? float.MaxValue : hitDistance) is { } fluid)
        {
            SelectFluid(fluid);   // dragging it would move the edges of the volume, not the water: use the gizmo for that
            return;
        }

        if (hit != null)
        {
            Selected = hit;
            // Press on an object and drag to slide it around (Select and Move tools); a plain click only selects it.
            if (Tool is EditorTool.Select or EditorTool.Move && !Scene.Terrains.Any(t => t.Object == hit))
            {
                _pressRay = ray;
                _pressMouse = _window.MousePosition;
                _freeDragPending = true;
            }
        }
        else
        {
            Selected = null;
            SelectLight(null);
            SelectWater(null);
            SelectFluid(null);
        }
    }

    /// <summary>Pressed on something that was just selected: dragging slides it around (Select and Move tools).</summary>
    private void BeginFreeDragOf(Ray ray)
    {
        if (Tool is not (EditorTool.Select or EditorTool.Move)) return;
        _pressRay = ray;
        _pressMouse = _window.MousePosition;
        _freeDragPending = true;
    }

    public void OnKeyDown(Keys key)
    {
        if (_inputWait != null) return;   // the Input window is waiting for this key
        var keyboard = _window.KeyboardState;
        bool ctrl = keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl) ||
                    keyboard.IsKeyDown(Keys.LeftSuper) || keyboard.IsKeyDown(Keys.RightSuper);
        bool shift = keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);

        // Keys.Z and Keys.Y are places on a US keyboard: the letter printed on the key decides
        string letter = OpenTK.Windowing.GraphicsLibraryFramework.GLFW.GetKeyName(key, OpenTK.Windowing.GraphicsLibraryFramework.GLFW.GetKeyScancode(key))?.ToUpperInvariant() ?? key.ToString();
        if (CodeMode)
        {
            // the scene is behind the file: only Ctrl+S, which saves the file in front
            if (ctrl && letter == "S" && _activeDocument != null) SaveDocument(_activeDocument);
            return;
        }
        if (ctrl && letter == "Z")
        {
            if (shift) Redo();
            else Undo();
            return;
        }
        if (ctrl && letter == "Y")
        {
            Redo();
            return;
        }
        if (ctrl && letter == "S")
        {
            Compile();
            return;
        }
        MarkEdited();

        switch (key)
        {
            case Keys.Delete:
                DeleteSelection();
                return;
            case Keys.Escape:
                ClearSelection();
                return;
            case Keys.D when ctrl:
                DuplicateSelection();
                return;
            case Keys.F:
                FocusSelection();
                return;
        }

        if (_window.IsLooking || ctrl) return; // WASD belongs to the fly camera
        switch (key)
        {
            case Keys.Q: Tool = EditorTool.Select; break;
            case Keys.W: Tool = EditorTool.Move; break;
            case Keys.E: Tool = EditorTool.Rotate; break;
            case Keys.R: Tool = EditorTool.Scale; break;
            case Keys.T: Tool = EditorTool.Terrain; break;
        }
    }

    private void DeleteSelection()
    {
        if (UiMode && SelectedUi != null)
        {
            Say($"Deleted UI element '{SelectedUi.Name}'.");
            _window.GameUi.Remove(SelectedUi);
            SelectedUi = null;
        }
        else if (SelectedWater is { } water)
        {
            Scene.Remove(water);
            DisposeDeleted(water);
            Say($"Deleted '{water.Name}'.");
            SelectWater(null);
        }
        else if (SelectedSource is { } source)
        {
            SelectedFluid!.Sources.Remove(source);
            Say("Deleted the source.");
            SelectedSource = null;
        }
        else if (SelectedFluid is { } fluid)
        {
            Scene.Remove(fluid);
            Say($"Deleted '{fluid.Name}'.");
            SelectFluid(null);
        }
        else if (GrassSelected && Scene.Grass is { } grass)
        {
            grass.Clear();
            GrassSelected = false;
            Say("Removed all the grass.");
        }
        else if (SelectedSound is { } sound)
        {
            Scene.Remove(sound);
            Say($"Deleted '{sound.Name}'.");
            SelectedSound = null;
        }
        else if (SelectedLight is PointLight point)
        {
            Scene.PointLights.Remove(point);
            Say($"Deleted '{point.Name}'.");
            SelectLight(null);
        }
        else if (SelectedLight is ReflectionProbe probe)
        {
            Scene.ReflectionProbes.Remove(probe);
            DisposeDeleted(probe);
            Say($"Deleted '{probe.Name}'.");
            SelectLight(null);
        }
        else if (SelectedLight is IrradianceVolume volume)
        {
            Scene.IrradianceVolumes.Remove(volume);
            DisposeDeleted(volume);
            Say($"Deleted '{volume.Name}'.");
            SelectLight(null);
        }
        else if (SelectedLight is SpotLight spot)
        {
            Scene.SpotLights.Remove(spot);
            Say($"Deleted '{spot.Name}'.");
            SelectLight(null);
        }
        else if (Selected is { EditorOnly: false } obj && !Scene.Terrains.Any(t => t.Object == obj))
        {
            Say($"Deleted '{obj.Name}'.");
            DeleteFromScene(obj);
            Selected = null;
        }
    }

    private void DuplicateSelection()
    {
        if (Selected is not { EditorOnly: false } obj || Scene.Terrains.Any(t => t.Object == obj)) return;

        var clone = obj.Clone();
        clone.Translate(1f, 0f, 0f);
        if (obj.Parent != null) obj.Parent.AddChild(clone);
        else Scene.Add(clone);
        Selected = clone;
        Say($"Duplicated '{obj.Name}'.");
    }

    /// <summary>Moves the camera so the selected object or light fills the view.</summary>
    private void FocusSelection()
    {
        Vector3 center;
        float radius;
        if (SelectedWater != null)
        {
            center = SelectedWater.Position;
            radius = MathF.Max(SelectedWater.Width, SelectedWater.Depth) * 0.5f;
        }
        else if (SelectedSource != null)
        {
            center = SelectedSource.Position;
            radius = MathF.Max(SelectedSource.Radius, 1f);
        }
        else if (SelectedFluid is { } fluid)
        {
            var middle = fluid.Position with { Y = fluid.Position.Y + 200f };
            center = fluid.Position with { Y = fluid.TryGetSurface(middle, out float surface) ? surface : FluidGround(fluid.Position.X, fluid.Position.Z) ?? fluid.Position.Y };
            radius = MathF.Max(fluid.Width, fluid.Depth) * 0.5f;
        }
        else if (SelectedLight != null)
        {
            center = LightMarkers.PositionOf(SelectedLight);
            radius = 1f;
        }
        else if (Selected is { } obj)
        {
            center = obj.Bounds.Center;
            radius = MathF.Max(obj.BoundingSphere.Radius, 0.5f);
        }
        else return;

        var camera = _window.Camera;
        camera.Position = center - camera.Front * MathF.Max(radius * 2.8f, 3f);
    }

    /// <summary>Model files dropped onto the window from the file manager.</summary>
    public void OnFileDrop(string[] files)
    {
        if (DropIntoProject(files)) return;   // let go over the Project panel: into the folder shown

        MarkEdited();
        var at = _window.GetMouseWorldPosition();
        int offset = 0;
        foreach (var file in files)
        {
            if (PackageImporter.IsPackageFile(file))
            {
                AskToInstallPackage(file);
                continue;
            }

            if (DropTerrainTexture(file)) continue;

            if (AudioClip.IsAudioFile(file))
            {
                ImportSound(file, at);
                continue;
            }

            if (!ModelImporter.IsModelFile(file))
            {
                Say($"'{Path.GetFileName(file)}' is not a model, sound or package file (fbx, gltf, glb, obj, dae... wav, ogg, mp3, SolcitePackage_*.zip).", error: true);
                continue;
            }

            var obj = ModelImporter.Import(Scene, file, at + new Vector3(offset * 2f, 0f, 0f), out var message, Paths);
            Say(message, error: obj == null);
            if (obj != null) Selected = obj;
            offset++;
        }
    }

    /// <summary>A dropped SolcitePackage_*.zip: the Packages window opens and asks before anything is installed.</summary>
    private void AskToInstallPackage(string file)
    {
        if (Paths == null || Playing)
        {
            Say(Playing ? "Stop playing to install a package." : "No project is open: open or create a project before importing a package.", error: true);
            return;
        }

        var (package, message) = PackageImporter.Read(file);
        if (package == null)
        {
            Say(message, error: true);
            return;
        }
        if (message.Length > 0) Say(message);
        _packagesOpen = true;
        RefreshPackages();
        _packageToInstall = package;
    }

    /// <summary>Copies a dropped sound file into the project's Sounds folder and places a <see cref="Sound"/> for it in the scene.</summary>
    private void ImportSound(string file, Vector3 at)
    {
        string fileName = Path.GetFileName(file);
        // A sound that is already in the project stays where it is, whatever its folder
        string? inProject = Paths?.ToProjectRelative(file) is { } known && known.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ? known : null;
        string relative = inProject ?? "Assets/Sounds/" + fileName;
        try
        {
            // Into the project (kept) and the build output (so it plays right now, before the next build)
            foreach (var folder in new[] { Paths?.Sounds, Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds") })
            {
                if (folder == null || inProject != null) continue;
                string target = Path.Combine(folder, fileName);
                if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not copy '{fileName}': {e.Message}", error: true);
            return;
        }

        string baseName = Path.GetFileNameWithoutExtension(fileName), name = baseName;
        for (int i = 2; Scene.FindSound(name) != null; i++) name = $"{baseName} {i}";
        var sound = new Sound(relative) { Name = name, Position = at };
        Scene.Add(sound);
        SelectSound(sound);
        Say($"Added sound '{name}' ({sound.Length:0.0} s): it is in the Hierarchy, and Play in the Inspector previews it.");
    }

    // ---- per-frame -------------------------------------------------------------------------------

    public void Update(float deltaTime)
    {
        PumpMcp();
        TickCollab(deltaTime);
        TickMaterials();
        TickHistory();
        TickAutoSave(deltaTime);
        TickInputWindow();

        bool captured = _window.CursorState == CursorState.Grabbed;
        bool leftDown = _window.MouseState.IsButtonDown(MouseButton.Left);
        bool overUi = G.IsPointOverUi(_window.MousePosition) || !_window.Viewport.Contains(_window.MousePosition);

        // The selected water: forget it if it left the scene, outline it otherwise.
        if (SelectedWater != null && !Scene.Waters.Contains(SelectedWater)) SelectedWater = null;
        _waterOutline.Visible = SelectedWater is { ReachHorizon: false } && !Playing;
        if (SelectedWater is { } water)
        {
            _waterOutline.Position = water.Position + new Vector3(0f, 0.02f, 0f);
            _waterOutline.Scale = new Vector3(water.Width, 1f, water.Depth);
        }

        // The selected object's collider, so you see what the physics sees
        _colliderOutline.Show(Selected);
        if (SelectedLight is IrradianceVolume selectedVolume && !Playing)
        {
            selectedVolume.GetBox(out var boxMin, out var boxMax);
            _colliderOutline.ShowBox(boxMin, boxMax, selectedVolume.Color);
        }
        UpdateFluids(leftDown);

        // Gizmo (its handles only show for the move/rotate/scale tools, but the object can be dragged with any of them)
        var mode = ActiveGizmoMode;
        var target = CurrentTarget();
        _gizmo.Update(_window.Camera, mode != null ? target : null, mode ?? GizmoMode.Move, Space);

        if (_freeDragPending)
        {
            if (!leftDown || target == null || captured) _freeDragPending = false;
            else if ((_window.MousePosition - _pressMouse).LengthSquared > 16f) // 4 px: a click is not a drag
            {
                _freeDragPending = false;
                var keyboard = _window.KeyboardState;
                bool vertical = keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);
                _gizmo.BeginFreeDrag(_pressRay, target, vertical);
            }
        }

        if (target != null && !captured && (mode != null || _gizmo.IsDragging))
        {
            var ray = _window.GetMouseRay();
            if (_gizmo.IsDragging)
            {
                if (leftDown) _gizmo.Drag(ray, target); else _gizmo.EndDrag();
            }
            else if (!overUi)
            {
                _gizmo.Hover(ray, target);
            }
        }
        else if (_gizmo.IsDragging)
        {
            _gizmo.EndDrag();
        }
        _markers.Update(_window.Camera, !Playing, SelectedLight);

        UpdateUiDrag(leftDown);

        // Terrain brush
        if (Tool == EditorTool.Terrain && !Playing && !captured) HandleTerrain(deltaTime, overUi, leftDown);
        else
        {
            _ring.Hide();
            if (_stroking) EndStroke();
        }
    }

    // ---- play / stop -----------------------------------------------------------------------------

    public void Play()
    {
        if (Playing) return;
        // what is typed in the code editor is what runs
        bool edited = _documents.Any(d => d.Buffer.IsModified && !d.IsShader);
        if (!SaveDocuments()) return;
        if (edited && Settings.AutoCompile && !CompileScripts(announceSuccess: true)) return;
        if (_activeDocument != null) Show(null);   // the Agents tab stays: the agent is often the one who plays
        LeaveColliderEditing();
        CommitHistory();
        if ((_autoSave.Edited || HasUnsavedFiles) && CanAutoSave()) AutoSave();   // a C script can take the editor down with it
        _snapshot.Clear();
        _existedAtPlay.Clear();
        _playedScenes.Clear();
        _playStartScene = Scene;
        Scene.Volume.CaptureFrom(_window.Renderer.Post);   // Stop puts these post-processing settings back
        SnapshotScene(Scene);
        _window.Scenes.LoadOverride = LoadDuringPlay;
        SnapshotUi();
        var camera = _window.Camera;
        _editorView = (camera.Position, camera.Yaw, camera.Pitch, camera.Fov);
        _window.Game.ViewDetached = false;
        Playing = true;
        Scene.Simulate = true;
        HideSourceMarkers();
        // Hide the light markers now: Editor.Update is not called while an offline render (Render) runs, so it would not do it.
        _markers.Update(_window.Camera, show: false, SelectedLight);
        Say("Playing: scripts run and the game UI works. Press Stop to restore the scene." +
            (FindCameraObject() == null ? "" : " 'Free view' in the toolbar lets you fly around meanwhile."));
    }

    public void Stop()
    {
        if (!Playing) return;
        Playing = false;
        _window.Scenes.LoadOverride = null;
        _window.Game.Simulated.Clear();   // releases simulated input and answers the calls waiting on it
        ForgetMaterialEdits();

        // Back to the scene Play started in (scripts may have loaded others), with its own post-processing.
        if (_playStartScene != null && _playStartScene != Scene) OpenScene(_playStartScene, keepVolume: false);
        else _window.Scenes.Activate(Scene);
        _playStartScene = null;

        // Remove what the scripts spawned, put everything else back and give scripts a fresh start.
        foreach (var scene in _playedScenes)
        {
            scene.Simulate = false;
            foreach (var sound in scene.Sounds) sound.Stop();
            foreach (var obj in scene.Traverse().ToList())
                if (!obj.EditorOnly && !_existedAtPlay.Contains(obj)) obj.Destroy();
        }
        _playedScenes.Clear();

        foreach (var (obj, state) in _snapshot)
        {
            if (obj.IsDestroyed) continue;
            obj.Position = state.position;
            obj.Rotation = state.rotation;
            obj.Scale = state.scale;
            obj.Enabled = state.enabled;
            obj.Visible = state.visible;

            foreach (var script in obj.Scripts.ToList())
                ScriptWorkspace.ReplaceScript(obj, script, script.GetType());
        }
        _snapshot.Clear();
        foreach (var (scene, volumes) in _playedWater)
        {
            scene.Remove(scene.Fluids.Except(volumes.Select(v => v.volume)).ToArray());
            foreach (var (volume, water) in volumes)
            {
                scene.Add(volume);
                volume.RestoreWater(water);
            }
        }
        _playedWater.Clear();
        RestoreUi();
        _window.GameUi.ShowCursor = false;
        _window.Game.Reset();   // timers, time scale, script lights, camera mode
        _window.Game.ViewDetached = false;

        var camera = _window.Camera;
        (camera.Position, camera.Yaw, camera.Pitch, camera.Fov) = _editorView;
        RebaseHistory();
        Say("Stopped: scene restored.");
    }

    // ---- compile ---------------------------------------------------------------------------------

    /// <summary>Compiles the scripts, swaps the new versions onto their objects, and writes the generated map.</summary>
    public void Compile() => TryCompileGame();

    /// <summary>Save: the scripts, then the game written into generated-game. False if either failed.</summary>
    public bool TryCompileGame()
    {
        if (Playing) { Say("Stop playing before saving.", error: true); return false; }
        if (Paths == null) { Say("Project folder (SolciteEngine.csproj) not found.", error: true); return false; }
        if (!SaveDocuments()) { Say("Not saved: a file in the code editor could not be written.", error: true); return false; }
        if (_window.LoadProblem != null) { SayLoadProblem(); return false; }

        if (!CompileScripts(announceSuccess: true))
        {
            Say("Not saved: fix the script errors first (see the Console).", error: true);
            return false;
        }

        if (!WriteGame(automatic: false)) return false;
        return true;
    }

    /// <summary>The writing part of Save: the scenes and the game. An auto-save says it in one line.</summary>
    private bool WriteGame(bool automatic)
    {
        if (Paths == null) return false;
        try
        {
            Scene.Volume.CaptureFrom(_window.Renderer.Post);   // the open scene's post-processing as it is now
            RefreshPrefabMaterials();
            var result = new Export.GameExporter(_scenes, Paths, _window.GameUi).Generate();
            _autoSave.Saved();
            if (!Paths.IsLegacy) new VersionControl(Paths.Root).WriteInfo(Paths.VersionControlFile);
            if (automatic)
            {
                Say("Auto-saved.");
                _window.ThumbnailRequested = true;
                return true;
            }
            Say($"Saved: wrote {result.Files.Count} files to {Path.GetRelativePath(Paths.Root, result.Folder)}: " +
                $"{result.Scenes} scene(s) (the game starts with '{_scenes[0].Name}'), " +
                $"{result.Objects} object(s), {result.Terrains} terrain(s), {result.Waters} water body(ies), " +
                $"{result.Sounds} sound(s), {result.UiElements} UI element(s); {result.CopiedFiles} asset file(s) shipped " +
                "(models, textures, sounds, UI images).");
            if (result.PackSummary != null) Say(result.PackSummary);
            foreach (var warning in result.Warnings) Say("Warning: " + warning, error: true);
            _window.ThumbnailRequested = true;
            string game = Path.GetRelativePath(Paths.Root, Paths.GeneratedGame).Replace('\\', '/');
            if (!_builder.HasSources) Say("To ship it: Build > Build game.");
            else Say($"Play it: dotnet run --project {game}. Ship it: dotnet publish {game} -c Release -r win-x64 (only the game and the runtime it needs, no editor).");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Say($"Could not write the map: {e.Message}", error: true);
            return false;
        }
    }

    private bool CompileScripts(bool announceSuccess)
    {
        var result = Scripts.Compile();
        foreach (var error in result.Errors) Say(error, error: true);
        if (!result.Success) return false;

        // Reloading scripts is not an edit (a new field would otherwise count as one and forget the redo steps)
        bool recording = _sceneHistory.Count > 0;   // not yet while the editor starts
        if (recording) CommitHistory();
        int swapped = _scenes.Prepend(Scene).Distinct().Sum(Scripts.ReattachScripts);
        if (recording && swapped > 0) RebaseHistory();
        if (announceSuccess || swapped > 0)
            Say($"Scripts compiled in {result.Duration.TotalMilliseconds:0} ms: {Scripts.Types.Count} script type(s)" +
                (swapped > 0 ? $", {swapped} attached script(s) updated." : "."));
        ReportUnresolved();
        return true;
    }

    private void SayLoadProblem() =>
        Say($"The saved levels could not be opened, so Save is off and they stay as they are in {Path.GetRelativePath(Paths!.Root, Paths.GeneratedGame)}. " +
            $"The problem: {_window.LoadProblem!.TrimEnd('.')}. Fix it, then open the project again (earlier Saves are in the {Export.SceneBackups.FolderName} folder).", error: true);

    private string _unresolved = "";

    /// <summary>Lists the scripts and settings that the scenes have but the project's code does not. They are kept by Save.</summary>
    private void ReportUnresolved()
    {
        var problems = new List<string>();
        foreach (var scene in _scenes.Prepend(Scene).Distinct())
            foreach (var obj in scene.Traverse())
                foreach (var script in obj.Scripts)
                {
                    if (script is Scripting.MissingScript missing)
                        problems.Add($"The script '{missing.TypeName}' does not exist (kept with its settings). Renamed? Type its new name in the Inspector and recompile.");
                    else if (script.UnknownValues is { } unknown)
                        foreach (var (name, _) in unknown)
                            problems.Add($"'{script.GetType().Name}' has no setting '{name}' any more (its value is kept). Renamed? Put [FormerName(\"{name}\")] on the new field.");
                }
        var lines = problems.GroupBy(p => p).Select(p => $"{p.Key} Used on {p.Count()} object(s).").ToList();
        string all = string.Join('\n', lines);
        if (all == _unresolved) return;   // said already
        _unresolved = all;
        foreach (var line in lines) Say(line, error: true);
    }

    /// <summary>Recompiles when a script file was saved in the external editor (and the game is not running).</summary>
    private void WatchScripts()
    {
        if (Settings.AutoCompile && Scripts.ConsumeChange(TimeSpan.FromMilliseconds(450))) _recompilePending = true;
        if (!_recompilePending || Playing) return;

        _recompilePending = false;
        Say("A script file changed: recompiling...");
        SaveScenesBeforeC();
        CompileScripts(announceSuccess: true);
    }

    // ---- spawning --------------------------------------------------------------------------------

    private GameObject? Spawn(PaletteItem item, Vector3 position)
    {
        if (item.Kind == "model")
        {
            var imported = ModelImporter.Import(Scene, item.Path!, position, out var message);
            Say(message, error: imported == null);
            if (imported != null) Selected = imported;
            return imported;
        }

        if (item.Kind == "water")
        {
            AddWaterAt(position);
            return null;
        }

        if (item.Kind == "prefab")
        {
            var instance = Prefab.Instantiate(item.Path!, position);
            if (instance == null)
            {
                Say($"Prefab '{item.Path}' could not be loaded (see the log).", error: true);
                return null;
            }
            // Stand it on the point, like the shapes.
            instance.Translate(0f, position.Y - instance.Bounds.Min.Y, 0f);
            instance.Name = ModelImporter.UniqueName(Scene, instance.Name);
            Scene.Add(instance);
            Selected = instance;
            Say($"Added '{instance.Name}' (prefab {item.Path}).");
            return instance;
        }

        var mesh = item.Make!();
        // A decal's box is centred on the surface it lands on; everything else stands on the point
        var obj = new GameObject(mesh, item.Kind == "decal" ? position : position + new Vector3(0f, -mesh.Bounds.Min.Y, 0f))
        {
            Name = ModelImporter.UniqueName(Scene, item.Name),
        };
        if (item.Kind == "puddle") MakePuddle(obj);
        else if (item.Kind == "decal") MakeDecal(obj);
        else if (item.Kind == "soundzone") MakeSoundZone(obj);
        else if (item.Kind == "particles") Scripting.ParticleSystem.Setup(obj, Enum.Parse<Scripting.ParticlePreset>(item.Name));
        else if (_editingColliders) MakeCollisionShape(obj);
        Scene.Add(obj);
        Selected = obj;
        Say($"Added {obj.Name}.");
        return obj;
    }

    /// <summary>A puddle marker: no collision or shadow, and the component that wets the ground it touches.</summary>
    private static void MakePuddle(GameObject obj)
    {
        obj.Collision = CollisionMode.None;
        obj.CastShadow = false;
        obj.AddScript<Scripting.Puddle>();
    }

    /// <summary>A decal box: 1 m square, half a metre deep, no collision or shadow, and the component that projects the image.</summary>
    private static void MakeDecal(GameObject obj)
    {
        obj.Collision = CollisionMode.None;
        obj.CastShadow = false;
        obj.Scale = new Vector3(1f, 0.5f, 1f);
        obj.AddScript<Scripting.Decal>();
    }

    /// <summary>A box the size of a room, unseen and walked through, that changes how things sound inside it.</summary>
    private static void MakeSoundZone(GameObject obj)
    {
        obj.CastShadow = false;
        obj.Scale = new Vector3(8f, 4f, 8f);
        obj.Position = new Vector3(obj.Position.X, obj.Position.Y + 1.5f, obj.Position.Z);   // its floor stays on the point
        Scripting.SoundZone.Make(obj);
    }

    /// <summary>A primitive with a Rigidbody, a little above the point in front of the camera: press Play and it falls.</summary>
    private void AddPhysicsBody(string primitive, CollisionMode collision, Vector3 position, float bounciness = 0f)
    {
        var item = Primitives.First(p => p.Name == primitive);
        var obj = Spawn(item, position + new Vector3(0f, 1.5f, 0f));
        if (obj == null) return;
        obj.Collision = collision;
        var body = obj.AddScript<Scripting.Rigidbody>();
        body.Bounciness = bounciness;
        Say($"Added {obj.Name} with a Rigidbody: press Play and it falls. Tune Mass, Friction and Bounciness in the Inspector.");
    }

    /// <summary>
    /// A pyramid of 15 crates with a heavy ball hanging above it, all with a Rigidbody: press Play and the ball comes down.
    /// Sits on the ground in front of the camera.
    /// </summary>
    private void AddCratePyramid()
    {
        var ground = GroundPointInFront(12f);
        var group = new List<GameObject>();
        var palette = new[] { new Color4(0.85f, 0.55f, 0.25f, 1f), new Color4(0.75f, 0.45f, 0.2f, 1f) };
        int n = 0;
        for (int row = 0; row < 5; row++)
        {
            int count = 5 - row;
            for (int i = 0; i < count; i++)
            {
                var position = ground + new Vector3((i - (count - 1) * 0.5f) * 1.03f, 0.5f + row * 1.01f, 0f);
                var crate = new GameObject(Utils.Primitives.Cube(1f), position)
                {
                    Name = ModelImporter.UniqueName(Scene, "Crate"),
                    Collision = CollisionMode.Box,
                    Color = palette[(row + i) % 2],
                };
                crate.AddScript(new Scripting.Rigidbody { Friction = 0.7f });
                Scene.Add(crate);
                group.Add(crate);
                n++;
            }
        }

        var ball = new GameObject(Utils.Primitives.Sphere(0.6f, 32), ground + new Vector3(0.2f, 12f, 0f))
        {
            Name = ModelImporter.UniqueName(Scene, "Wrecking ball"),
            Collision = CollisionMode.Sphere,
            Color = new Color4(0.25f, 0.28f, 0.34f, 1f),
        };
        ball.AddScript(new Scripting.Rigidbody { Mass = 25f, Bounciness = 0.15f });
        Scene.Add(ball);
        Selected = ball;
        Say($"Added a pyramid of {n} crates and a heavy ball above it: press Play.");
    }

    private void AddPointLight()
    {
        var position = _window.Camera.Position + _window.Camera.Front * 5f + Vector3.UnitY;
        string name = "Point Light";
        for (int i = 2; Scene.PointLights.Any(l => l.Name == name); i++) name = $"Point Light {i}";
        var light = new PointLight(position, Color4.White, 3f, 12f) { Name = name };
        Scene.AddLight(light);
        SelectLight(light);
        Say("Added a point light: drag it in the viewport or tune it in the Inspector.");
    }

    /// <summary>A reflection probe a little in front of the camera, at about head height.</summary>
    private void AddReflectionProbe()
    {
        var position = _window.Camera.Position + _window.Camera.Front * 4f;
        string name = "Reflection Probe";
        for (int i = 2; Scene.ReflectionProbes.Any(p => p.Name == name); i++) name = $"Reflection Probe {i}";
        var probe = new ReflectionProbe(position) { Name = name };
        Scene.ReflectionProbes.Add(probe);
        SelectLight(probe);
        Say("Added a reflection probe: shiny objects within its Radius reflect the scene around it. Place it in the middle of the room or yard and press Capture after moving things.");
    }

    /// <summary>A box of irradiance probes around the ground in front of the camera.</summary>
    private void AddIrradianceVolume()
    {
        var front = _window.Camera.Position + _window.Camera.Front * 8f;
        string name = "Irradiance Volume";
        for (int i = 2; Scene.IrradianceVolumes.Any(v => v.Name == name); i++) name = $"Irradiance Volume {i}";
        var volume = new IrradianceVolume(front) { Name = name };
        Scene.IrradianceVolumes.Add(volume);
        SelectLight(volume);
        Say("Added an irradiance volume: surfaces inside its box receive bounced light. Move and scale it to cover the room or yard.");
    }

    /// <summary>A spot light a little above the point in front of the camera, shining the way the camera looks (tilted down).</summary>
    private void AddSpotLight()
    {
        var camera = _window.Camera;
        var position = camera.Position + camera.Front * 4f + Vector3.UnitY * 2f;
        var direction = Vector3.Normalize(camera.Front - Vector3.UnitY * 0.6f);
        string name = "Spot Light";
        for (int i = 2; Scene.SpotLights.Any(s => s.Name == name); i++) name = $"Spot Light {i}";
        var light = new SpotLight(position, direction) { Name = name, Intensity = 4f, Range = 25f };
        Scene.AddLight(light);
        SelectLight(light);
        Say("Added a spot light: move it with W, aim it with Direction in the Inspector, or drag it onto an object in the Hierarchy to attach it.");
    }

    /// <summary>A capsule tagged "Player" that walks with PlayerController; adds a game camera following it if there is none.</summary>
    private void AddPlayer()
    {
        var controller = FindScriptType("PlayerController");
        if (controller == null) return;

        const float radius = 0.35f, height = 1.8f;
        var feet = GroundPointInFront(6f);
        var player = new GameObject(Utils.Primitives.Capsule(radius, height, 24), feet + new Vector3(0f, height * 0.5f, 0f))
        {
            Name = ModelImporter.UniqueName(Scene, "Player"),
            Tag = "Player",
            Color = new Color4(0.25f, 0.55f, 1f, 1f),
        };
        var script = player.AddScript(controller);
        // One collision sphere filling the bottom of the capsule, so the feet stand on the ground.
        ParameterAccess.TrySet(script, "Radius", radius);
        ParameterAccess.TrySet(script, "SphereOffset", radius - height * 0.5f);
        Scene.Add(player);

        bool addedCamera = false;
        if (FindCameraObject() == null && FindScriptType("GameCamera", quiet: true) != null)
        {
            var behind = player.Position + new Vector3(0f, 2.5f, 6f);
            addedCamera = AddCameraAt(behind, player.Position, fixedView: false) != null;
        }

        Selected = player;
        Say($"Added '{player.Name}': press Play and walk with WASD or the arrows, jump with Space." +
            (addedCamera ? " A game camera follows it (third person; change Mode in its Inspector)." : ""));
    }

    /// <summary>The game camera, placed where the editor camera is and looking the same way.</summary>
    private void AddCamera()
    {
        var view = _window.Camera;
        bool hasPlayer = Scene.Traverse().Any(o => string.Equals(o.Tag, "Player", StringComparison.OrdinalIgnoreCase));
        var camera = AddCameraAt(view.Position, view.Position + view.Front, fixedView: !hasPlayer);
        if (camera == null) return;

        Selected = camera;
        Say(hasPlayer
            ? $"Added '{camera.Name}': it follows the object tagged 'Player' when you press Play (Mode in the Inspector)."
            : $"Added '{camera.Name}' (Fixed: Play looks from here). Tag an object 'Player' and set Mode to follow it.");
        if (Scene.Traverse().Count(o => o.Scripts.Any(s => s.GetType().Name == "GameCamera")) > 1)
            Say("There is more than one game camera: the first enabled one is used.", error: true);
    }

    private GameObject? AddCameraAt(Vector3 position, Vector3 lookAt, bool fixedView)
    {
        var type = FindScriptType("GameCamera");
        if (type == null) return null;

        var camera = new GameObject(Utils.Primitives.CameraBody(), position)
        {
            Name = ModelImporter.UniqueName(Scene, "Camera"),
            Color = new Color4(0.2f, 0.22f, 0.26f, 1f),
            Collision = CollisionMode.None,   // the player walks through it
            CastShadow = false,
        };
        camera.LookAt(lookAt);
        var script = camera.AddScript(type);
        if (fixedView) ParameterAccess.TrySet(script, "Mode", "Fixed");
        Scene.Add(camera);
        return camera;
    }

    /// <summary>The first object with a GameCamera script, or null.</summary>
    private GameObject? FindCameraObject() =>
        Scene.Traverse().FirstOrDefault(o => !o.EditorOnly && o.Scripts.Any(s => s.GetType().Name == "GameCamera"));

    /// <summary>A script class from Scripts/ or from the engine, by name (with a message when it is missing).</summary>
    private Type? FindScriptType(string name, bool quiet = false)
    {
        var type = Scripts.AllTypes.FirstOrDefault(t => t.Name == name);
        if (type == null && !quiet)
            Say($"Script '{name}' not found: Scripts/{name}.cs is missing or the scripts do not compile.", error: true);
        return type;
    }

    /// <summary>The ground below the point <paramref name="distance"/> in front of the editor camera (y = 0 if there is none).</summary>
    private Vector3 GroundPointInFront(float distance)
    {
        var camera = _window.Camera;
        var flat = new Vector3(camera.Front.X, 0f, camera.Front.Z);
        flat = flat.LengthSquared > 1e-4f ? Vector3.Normalize(flat) : -Vector3.UnitZ;
        var point = camera.Position + flat * distance;
        var hit = Scene.Raycast(new Vector3(point.X, point.Y + 200f, point.Z), -Vector3.UnitY, out float d);
        point.Y = hit != null ? point.Y + 200f - d : 0f;
        return point;
    }

    /// <summary>Adds a lake on the ground in front of the camera (the button; dragging it into the viewport uses <see cref="AddWaterAt"/>).</summary>
    private void AddWater() => AddWaterAt(GroundPointInFront(14f));

    /// <summary>
    /// Adds a 16 x 16 m lake centred on <paramref name="ground"/>. On a terrain it digs its own basin and fills it just
    /// below the ground; elsewhere it lies a little above the ground (lower the ground or move it). It is selected, so
    /// the Inspector shows it and the Move / Scale tools (W / R) move and resize it.
    /// </summary>
    private void AddWaterAt(Vector3 ground)
    {
        const float size = 16f;
        string name = "Water";
        for (int i = 2; Scene.Waters.Any(w => w.Name == name); i++) name = $"Water {i}";

        var terrain = TerrainUnder(ground);
        Water water;
        if (terrain != null)
        {
            float level = ground.Y - 0.15f;
            terrain.CarveBasin(ground, size * 0.5f, size * 0.5f, level - 2.5f);
            water = new Water(ground.X, level, ground.Z, size, size) { Name = name };
            Say($"Added '{name}' and dug a basin for it in the terrain. Resize it with the Scale tool (R) or in the Inspector.");
        }
        else
        {
            water = new Water(ground.X, ground.Y + 0.3f, ground.Z, size, size) { Name = name };
            Say($"Added '{name}'. There is no terrain under it, so it sits on the ground: lower the ground there, " +
                "or set its Level, Width and Depth in the Inspector.");
        }
        Scene.Add(water);
        SelectWater(water);
        if (Tool is EditorTool.Select or EditorTool.Terrain) Tool = EditorTool.Move;
    }

    /// <summary>Digs a basin under the selected water (its size, 2.5 m deep), if it lies on a terrain.</summary>
    private void DigBasin(Water water)
    {
        var terrain = TerrainUnder(water.Position);
        if (terrain == null)
        {
            Say("There is no terrain under this water to dig into.", error: true);
            return;
        }
        terrain.CarveBasin(water.Position, water.Width * 0.5f, water.Depth * 0.5f, water.Level - 2.5f);
        Say($"Dug a basin under '{water.Name}'.");
    }

    private Terrain? TerrainUnder(Vector3 point) => Scene.Terrains.FirstOrDefault(t => !t.Object.IsCollisionShape &&
        MathF.Abs(point.X - t.Object.Position.X) <= t.Width * 0.5f && MathF.Abs(point.Z - t.Object.Position.Z) <= t.Depth * 0.5f);

    /// <summary>Lowers (or lifts) the object until its bottom touches the first surface below it.</summary>
    private void DropToGround(GameObject obj)
    {
        bool wasVisible = obj.Visible;
        obj.Visible = false; // so the ray does not hit the object itself
        var bounds = obj.Bounds;
        var from = new Vector3(bounds.Center.X, bounds.Max.Y + 50f, bounds.Center.Z);
        var hit = Scene.Raycast(from, -Vector3.UnitY, out float distance);
        obj.Visible = wasVisible;

        if (hit == null) { Say("Nothing below to land on.", error: true); return; }
        float groundY = from.Y - distance;
        obj.Translate(0f, groundY - bounds.Min.Y, 0f);
    }

    public void Dispose()
    {
        Settings.Save(Paths);
        EndCollab("Collaboration stopped: the editor is closing.");
        _mcp?.Dispose();
        _agent?.Dispose();
        Scripts.Dispose();
        _completion.Dispose();
        // The open scene is disposed by the window, the others here. Gizmo, markers and ring are objects of the open scene.
        foreach (var scene in _scenes)
            if (scene != Scene) scene.Dispose();
    }
}
