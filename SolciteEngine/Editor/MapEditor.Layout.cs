using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.UI;
using OpenTK.Mathematics;
using SkiaSharp;

namespace SolciteEngine.Editor;

// The editor's layout, like Unity: the toolbar on top, the Hierarchy (every item of the open scene) on the left, the
// Inspector (whatever is selected) on the right, the Project browser and the Console along the bottom, and the 3D view
// in the middle.
public sealed partial class MapEditor
{
    private const float ToolbarHeight = 50f;
    private UiRect _projectsAnchor;   // the Projects button: the Join project popup opens from there too
    private const float SplitterThickness = 6f;

    private static readonly string[] LeftTabs = { "Hierarchy", "UI" };
    private static readonly IconKind[] LeftIcons = { IconKind.Scene, IconKind.Layout };
    private static readonly string[] RightTabs = { "Inspector", "Render" };
    private static readonly IconKind[] RightIcons = { IconKind.Select, IconKind.Camera };

    private const int LeftUi = 1;
    private const int RightInspector = 0;

    private float _leftWidth = 280f, _rightWidth = 360f, _bottomHeight = 240f;
    private int _leftTab, _rightTab;
    private EditorTool _lastTool = EditorTool.Select;
    private string _hierarchyFilter = "";
    private bool? _themeLight;

    /// <summary>True while the UI designer is in front: the viewport edits the game UI instead of the 3D scene.</summary>
    private bool UiMode => _leftTab == LeftUi;

    // ---- the whole layout ------------------------------------------------------------------------

    public void Draw(float deltaTime)
    {
        if (_themeLight != Settings.LightMode)
        {
            G.Theme.Apply(Settings.LightMode ? Gui.Theme.Light() : Gui.Theme.Dark());
            _themeLight = Settings.LightMode;
        }
        _window.DebugUI.Draw(deltaTime); // keeps the FPS smoothing running; the debug window itself stays hidden here
        WatchScripts();
        WatchDocuments(deltaTime);

        var g = G;
        var size = g.DisplaySize;
        _leftWidth = Math.Clamp(_leftWidth, 220f, MathF.Max(220f, size.X * 0.4f));
        _rightWidth = Math.Clamp(_rightWidth, 260f, MathF.Max(260f, size.X * 0.45f));
        _bottomHeight = Math.Clamp(_bottomHeight, 120f, MathF.Max(120f, size.Y * 0.6f));

        // Switching to the terrain brush shows its settings in the Inspector.
        if (Tool != _lastTool)
        {
            if (Tool == EditorTool.Terrain) _rightTab = RightInspector;
            _lastTool = Tool;
        }

        // Unity's arrangement: the Inspector runs the full height on the right, the bottom panel spans everything left of it.
        float bodyTop = ToolbarHeight;
        float bodyHeight = size.Y - bodyTop;
        var right = new UiRect(size.X - _rightWidth, bodyTop, _rightWidth, bodyHeight);
        var bottom = new UiRect(0f, size.Y - _bottomHeight, right.X, _bottomHeight);
        var left = new UiRect(0f, bodyTop, _leftWidth, bottom.Y - bodyTop);
        var centre = new UiRect(left.Right, bodyTop, right.X - left.Right, left.Height);
        float tabs = CodeTabsHeight;
        _window.Viewport = new UiRect(centre.X, centre.Y + tabs, centre.Width, centre.Height - tabs);

        const WindowFlags dock = WindowFlags.Fixed | WindowFlags.Panel;
        if (g.Begin("Toolbar", new UiRect(0f, 0f, size.X, ToolbarHeight), dock | WindowFlags.NoScroll)) DrawToolbar();
        g.End();

        if (g.Begin("Left", left, dock))
        {
            _leftTab = g.TabBar("lefttabs", LeftTabs, _leftTab, LeftIcons, flush: true);
            g.Spacing(4f);
            if (UiMode) DrawUiTree();
            else DrawHierarchy();
        }
        g.End();

        if (g.Begin("Right", right, dock))
        {
            _rightTab = g.TabBar("righttabs", RightTabs, _rightTab, RightIcons, flush: true);
            g.Spacing(4f);
            if (_rightTab == RightInspector) DrawInspectorPanel();
            else _window.DebugUI.DrawRender();
        }
        g.End();

        DrawBottomPanel(bottom, dock);
        if (WantsMenu("agents")) ShowAgents();
        DrawCodeTabs(centre.WithHeight(CodeTabsHeight));
        DrawCodeEditor(_window.Viewport);   // over the 3D view while a file is in front
        _agent?.Pump();   // read even while the tab is behind, so that the program never waits
        DrawAgents(_window.Viewport);

        g.Splitter("left", new UiRect(left.Right - SplitterThickness * 0.5f, bodyTop, SplitterThickness, left.Height), true, ref _leftWidth, 220f, size.X * 0.4f, 1f);
        g.Splitter("right", new UiRect(right.X - SplitterThickness * 0.5f, bodyTop, SplitterThickness, bodyHeight), true, ref _rightWidth, 260f, size.X * 0.45f, -1f);
        g.Splitter("bottom", new UiRect(bottom.X, bottom.Y - SplitterThickness * 0.5f, bottom.Width, SplitterThickness), false, ref _bottomHeight, 120f, size.Y * 0.6f, -1f);

        if (!CodeMode) DrawViewportOverlay();
        _window.DebugUI.DrawTriangleReport();
        DrawCollabOverlay();
        DrawBuildQuestion();
        DrawPackagesWindow();
        DrawInputWindow();
        DrawBuiltGame();
        DriveBuildAndExit();
        if (!CodeMode) DrawUiSelection();
        HandlePaletteDrop();
    }

    // ---- toolbar ---------------------------------------------------------------------------------

    // Widths of the middle and right groups as last drawn, to place them (a frame late, which nobody sees).
    private float _playGroupWidth = 96f, _menuGroupWidth = 480f;

    private void DrawToolbar()
    {
        var g = G;
        g.Spacing(2f);
        float line = g.AvailableWidth;

        // Left: the tools.
        ToolButton(IconKind.Select, "Select (Q)", EditorTool.Select, first: true);
        ToolButton(IconKind.Move, "Move (W)", EditorTool.Move);
        ToolButton(IconKind.Rotate, "Rotate (E)", EditorTool.Rotate);
        ToolButton(IconKind.Scale, "Scale (R)", EditorTool.Scale);
        ToolButton(IconKind.Terrain, "Terrain brush (T)", EditorTool.Terrain);

        g.SameLine();
        g.VerticalSeparator();

        g.SameLine();
        if (g.Button(Space == GizmoSpace.World ? "World" : "Local", 76f)) Space = Space == GizmoSpace.World ? GizmoSpace.Local : GizmoSpace.World;
        g.Tooltip("Gizmo orientation: world axes or the object's own axes.");

        g.SameLine();
        bool snap = Settings.SnapEnabled;
        if (g.Checkbox("Snap", ref snap, g.Theme.ButtonHeight))
        {
            Settings.SnapEnabled = snap;
            ApplySnapSettings();
        }
        g.Tooltip("Snap moves, rotations and scales to the steps set in Settings.");

        g.SameLine();
        g.VerticalSeparator();

        g.SameLine();
        if (g.Button("Undo", 64f)) Undo();
        g.Tooltip("Undo the last change (Ctrl+Z). In the UI tab: the last change to the game UI.");
        g.SameLine();
        if (g.Button("Redo", 64f)) Redo();
        g.Tooltip("Redo (Ctrl+Y or Ctrl+Shift+Z).");

        float leftEnd = g.LastItemRect.Right - G.Theme.WindowPadding;

        // Middle: Play, centred unless the window is too narrow for it.
        float playAt = MathF.Max(leftEnd + 12f, (line - _playGroupWidth) * 0.5f);
        g.SameLine(playAt);
        if (Playing)
        {
            if (g.IconTextButton(IconKind.Stop, "Stop", 96f, ButtonStyle.Danger)) Stop();
        }
        else if (g.IconTextButton(IconKind.Play, "Play", 96f, ButtonStyle.Primary)) Play();
        g.Tooltip("Run the scripts and the game UI in the open scene. Stop restores every scene.");

        if (Paths is { IsAnimation: true } && !Playing)
        {
            g.SameLine();
            if (g.IconTextButton(IconKind.Camera, "Render", 120f, ButtonStyle.Primary)) RenderAnimation();
            g.Tooltip("Draw the film frame by frame, slowly, at the size and quality set on the Sequenceur object (Inspector), and write an .mp4 into the project's renders folder. Needs ffmpeg.");
        }

        g.SameLine();
        if (Playing)
        {
            var game = _window.Game;
            if (g.IconTextButton(game.ViewDetached ? IconKind.Camera : IconKind.Eye, game.ViewDetached ? "Player view" : "Free view", 140f))
                game.ViewDetached = !game.ViewDetached;
            g.Tooltip(game.ViewDetached
                ? "Back to the game camera (what the player sees)."
                : "Detach the view from the game camera: fly around with the right mouse button + WASD while the game runs.");
        }
        float playEnd = g.LastItemRect.Right - G.Theme.WindowPadding;
        _playGroupWidth = playEnd - playAt;

        // Right: the view, the map and the menus.
        float menusAt = MathF.Max(playEnd + 12f, line - _menuGroupWidth);
        float room = menusAt - playEnd - 24f;
        if (room >= 80f)
        {
            g.SameLine(playEnd + 12f);
            var statusRect = g.Reserve(room, g.Theme.ButtonHeight);
            g.LabelRect(statusRect, $"{Scene.Name}  ·  {SelectionName()}", g.Theme.TextDim, g.Theme.FontSize, FontWeight.Regular, TextAlign.Left);
        }
        g.SameLine(menusAt);
        var renderer = _window.Renderer;
        if (g.IconTextButton(IconKind.Eye, renderer.View == Core.DebugView.Final ? "View" : renderer.View.ToString(), 120f) || WantsMenu("view"))
            g.TogglePopup("##debugview", g.LastItemRect);
        g.Tooltip("Debug view: choose what to render (F6 / Shift+F6 to cycle).");
        if (g.BeginPopup("##debugview", 190f, 320f))
        {
            if (Core.GraphicsApi.HasGL43)
            {
                bool onGpu = renderer.GpuClusters;
                if (g.Checkbox("GPU clusters", ref onGpu)) renderer.GpuClusters = onGpu;
                g.Tooltip("SAOS: pick the clusters of big meshes on the GPU (off = on the CPU). The picture is the same.");
                bool hide = renderer.ClusterOcclusion;
                if (g.Checkbox("Cluster occlusion", ref hide)) renderer.ClusterOcclusion = hide;
                g.Tooltip("SAOS: leave out the clusters hidden behind others (needs GPU clusters and occlusion culling).");
                bool software = renderer.SoftwareRaster;
                if (g.Checkbox("Software rasterizer", ref software)) renderer.SoftwareRaster = software;
                g.Tooltip("SAOS: draw the triangles of a few pixels with compute shaders (needs GPU clusters).");
                bool streaming = renderer.GeometryStreaming;
                if (g.Checkbox("Geometry streaming", ref streaming)) renderer.GeometryStreaming = streaming;
                g.Tooltip("SAOS: keep in video memory only the detail of big meshes that the views need (needs GPU clusters).");
            }
            bool prepass = renderer.DepthPrepass != Core.DepthPrepassMode.Off;
            if (g.Checkbox("Depth prepass", ref prepass)) renderer.DepthPrepass = prepass ? Core.DepthPrepassMode.Auto : Core.DepthPrepassMode.Off;
            g.Tooltip("SAOS: draw the depth of opaque objects first when leaves, fences and the like cover much of the view, so that only what shows is lit.");
            g.Separator();
            foreach (var view in Enum.GetValues<Core.DebugView>())
            {
                if (renderer.WhyNoView(view) is { } why)
                {
                    g.MenuItem(view.ToString(), why, enabled: false);
                    continue;
                }
                if (g.Selectable(view.ToString(), view == renderer.View))
                {
                    renderer.View = view;
                    g.CloseCurrentPopup();
                }
            }
            g.EndPopup();
        }

        if (!Playing)
        {
            g.SameLine();
            if (g.IconTextButton(IconKind.Save, "Save", 100f)) Compile();
            g.Tooltip("Save (Ctrl+S): compile the scripts, then write the game (every scene) into the generated-game folder,\nwith the models, textures and sounds it needs. Ship it with Build > Build game (only the game and its runtime, no editor)");
            g.SameLine();
            if (g.IconTextButton(IconKind.Cube, "Build", 100f) || WantsMenu("build")) _buildAsked = true;
            g.Tooltip("Build the game: platform, icon, splash screen... Opens the build window in place of the editor.");
        }

        g.SameLine();
        if (g.IconButton(IconKind.Folder, "projects") || WantsMenu("projects")) g.TogglePopup("##projects", g.LastItemRect);
        g.Tooltip(Paths != null ? $"Project: {Paths.Name}" : "Projects");
        _projectsAnchor = g.LastItemRect;
        if (WantsMenu("join")) g.TogglePopup("##joinproject", _projectsAnchor);
        DrawProjectPopup();
        DrawJoinPopup();

        g.SameLine();
        if (WantsMenu("packages")) _packagesOpen = true;
        if (g.IconButton(IconKind.ArrowDown, "packages", active: _packagesOpen)) _packagesOpen = !_packagesOpen;
        g.Tooltip("Packages: install and remove packages");

        g.SameLine();
        if (WantsMenu("input")) _inputOpen = true;
        if (g.IconButton(IconKind.Gamepad, "input", active: _inputOpen)) _inputOpen = !_inputOpen;
        g.Tooltip("Input: the actions of the game (Jump, Move...) and their keys and buttons");


        g.SameLine();
        if (Vcs is { } vcs && (g.IconButton(IconKind.ArrowUp, "vcs") || WantsMenu("vcs"))) { vcs.Refresh(); g.TogglePopup("##vcs", g.LastItemRect); }
        if (Vcs != null) { g.Tooltip("Version control (git / GitHub)"); DrawVersionControlPopup(); }

        g.SameLine();
        if (g.IconButton(IconKind.Cloud, "collab", active: _net != null) || WantsMenu("collab")) g.TogglePopup("##collab", g.LastItemRect);
        g.Tooltip(_net == null ? "Collaboration: edit the scene together, live" : $"Collaboration: {_collabPeers.Count + 1} editing");
        DrawCollabPopup();

        g.SameLine();
        if (g.IconButton(IconKind.Code, "mcp", active: _mcp != null) || WantsMenu("mcp")) g.TogglePopup("##mcp", g.LastItemRect);
        g.Tooltip(_mcp == null ? "MCP server: let an AI client drive the editor" : $"MCP server running on port {_mcp.Port}");
        DrawMcpPopup();

        g.SameLine();
        if (g.IconButton(IconKind.Gear, "settings") || WantsMenu("settings")) g.TogglePopup("##settings", g.LastItemRect);
        g.Tooltip("Editor settings");
        DrawSettingsPopup();

        _menuGroupWidth = g.LastItemRect.Right - G.Theme.WindowPadding - menusAt;
    }

    /// <summary>True once, on the frame the command line asked (--menu) for this toolbar menu to be open.</summary>
    private bool WantsMenu(string name)
    {
        if (_window.StartMenu != name) return false;
        _window.StartMenu = null;
        return true;
    }

    private void DrawProjectPopup()
    {
        var g = G;
        if (!g.BeginPopup("##projects", 360f)) return;

        g.Heading(Paths?.Name ?? "No project");
        if (Paths != null) g.TextWrapped(Paths.Root, dim: true);
        g.Spacing(4f);
        g.TextWrapped("Opens the project launcher again, to open another project or create a new one. Press Save first: " +
                      "switching does not keep unsaved changes.", dim: true);
        g.Spacing(4f);
        if (g.Button("Switch project...", 0f, ButtonStyle.Primary)) SwitchProject();

        g.SeparatorText("Collaborate");
        g.TextWrapped("Join a project someone else is hosting, with their Project ID and passkey.", dim: true);
        if (g.Button(_net != null || _finding != null ? "Join project... (in a session)" : "Join project..."))
        {
            g.CloseCurrentPopup();
            g.TogglePopup("##joinproject", _projectsAnchor);
        }
        g.EndPopup();
    }

    /// <summary>Starts the editor again on its project launcher and closes this one.</summary>
    private void SwitchProject()
    {
        if (!ConfirmExit()) return;   // unsaved files: ask before a second editor is started
        if (EditorProcess.Start() is { } error) Say($"Could not restart the editor: {error}", error: true);
        else _window.Close();
    }

    private string SelectionName() =>
        SelectedLight != null ? $"Light: {SelectedLight.Name}"
        : SelectedWater != null ? $"Water: {SelectedWater.Name}"
        : SelectedFluid != null ? $"Water: {SelectedFluid.Name}"
        : SelectedSound != null ? $"Sound: {SelectedSound.Name}"
        : Selected != null ? Selected.Name
        : SelectedUi != null ? $"UI: {SelectedUi.Name}"
        : VolumeSelected ? "Volume"
        : EnvironmentSelected ? "Environment"
        : GrassSelected ? "Grass"
        : "Nothing selected";

    private void ToolButton(IconKind icon, string tip, EditorTool tool, bool first = false)
    {
        var g = G;
        if (!first) g.SameLine();
        if (g.IconButton(icon, tip, Tool == tool))
        {
            Tool = tool;
            if (UiMode) _leftTab = 0; // the 3D tools only make sense on the scene
            _rightTab = RightInspector;
        }
        g.Tooltip(tip);
    }

    private void DrawSettingsPopup()
    {
        var g = G;
        if (!g.BeginPopup("##settings", 340f)) return;

        g.Heading("Editor settings");
        bool builtIn = Settings.BuiltInCodeEditor;
        if (g.Checkbox("Built-in code editor", ref builtIn)) Settings.BuiltInCodeEditor = builtIn;
        g.Tooltip("Open scripts and shaders in the editor itself. Off: in the program below.");
        string editor = Settings.ExternalEditor;
        if (g.InputText("Script editor", ref editor, "code")) Settings.ExternalEditor = editor;
        g.TextWrapped("The program that opens scripts: code (Visual Studio Code), rider, notepad... or default for the system's own choice.", dim: true);
        bool autoCompile = Settings.AutoCompile;
        if (g.Checkbox("Auto-compile on save", ref autoCompile)) Settings.AutoCompile = autoCompile;
        bool autoSave = Settings.AutoSave;
        if (g.Checkbox("Auto-save", ref autoSave)) Settings.AutoSave = autoSave;
        g.Tooltip("Saves the project by itself, and before Play. Earlier saves are in the backups folder.");
        if (Settings.AutoSave)
            g.Drag("Every (minutes)", Settings.AutoSaveMinutes, 0.1f, v => Settings.AutoSaveMinutes = (int)MathF.Round(v), 1f, 60f);
        bool lightMode = Settings.LightMode;
        if (g.Checkbox("Light mode", ref lightMode)) Settings.LightMode = lightMode;

        DrawCollisionSetting();

        g.SeparatorText("Snapping");
        g.Drag("Move step", Settings.MoveSnap, 0.05f, v => { Settings.MoveSnap = v; ApplySnapSettings(); }, 0.01f, 100f);
        g.Drag("Rotate step", Settings.RotateSnap, 0.5f, v => { Settings.RotateSnap = v; ApplySnapSettings(); }, 1f, 180f);
        g.Drag("Scale step", Settings.ScaleSnap, 0.01f, v => { Settings.ScaleSnap = v; ApplySnapSettings(); }, 0.01f, 10f);

        g.SeparatorText("Debug");
        bool debugFlag = Settings.DebugFlag;
        if (g.Checkbox("debug_flag", ref debugFlag)) Settings.DebugFlag = debugFlag;
        g.TextWrapped("Temporary switch for testing: read it in code with DebugFlag.On (SolciteEngine.Utils).", dim: true);
        g.EndPopup();
    }

    // ---- viewport overlay ------------------------------------------------------------------------

    private void DrawViewportOverlay()
    {
        var g = G;
        var vp = _window.Viewport;
        const WindowFlags flags = WindowFlags.Fixed | WindowFlags.NoBackground | WindowFlags.NoScroll | WindowFlags.ClickThrough;
        if (g.Begin("##vpoverlay", vp, flags))
        {
            string hint = Playing ? $"PLAYING  {Scene.Name}" : UiMode ? "UI designer: click to select, drag to move, corner to resize"
                : Tool == EditorTool.Terrain && _brush == BrushKind.Water ? WaterBrushHint
                : Tool == EditorTool.Terrain ? "Terrain brush: left-drag to sculpt" : "RMB + WASD fly   F focus   Del delete   Ctrl+D duplicate";
            var chip = new UiRect(vp.X + 12f, vp.Bottom - 38f, g.MeasureText(hint, 12f, FontWeight.Medium) + 24f, 26f);
            g.PanelRect(chip, Playing ? new SKColor(220, 70, 70, 230) : new SKColor(20, 20, 20, 180), g.Theme.Rounding, SKColors.Transparent);
            g.LabelRect(chip, hint, SKColors.White, 12f, FontWeight.Medium, TextAlign.Center);
        }
        g.End();
    }

    // ---- hierarchy: everything in the open scene, in one list ------------------------------------

    private void DrawHierarchy()
    {
        var g = G;

        // The open scene (its menu switches, adds and renames scenes) and the Create menu.
        if (g.IconTextButton(IconKind.Scene, Scene.Name + "##scenebutton", MathF.Max(120f, g.RemainingWidth - g.Theme.ButtonHeight - 8f)))
            g.TogglePopup("##scenemenu", g.LastItemRect);
        g.Tooltip("The open scene. Click to open another one, add a scene or rename this one.");
        DrawSceneMenu();
        g.SameLine();
        if (g.IconButton(IconKind.Plus, "create")) g.TogglePopup("##create", g.LastItemRect);
        g.Tooltip("Create: shapes, lights, water, player, camera, sound...");
        DrawCreateMenu();

        g.InputTextBare("##hierarchyfilter", ref _hierarchyFilter, "Search the scene");
        g.Spacing(2f);

        if (Matches("Volume") && g.Selectable("Volume##volume", VolumeSelected, IconKind.Camera)) SelectVolume();
        g.Tooltip("This scene's post-processing: tone mapping, bloom, depth of field, colour grading... (each scene has its own)");
        if (Matches("Environment") && g.Selectable("Environment##environment", EnvironmentSelected, IconKind.Cloud)) SelectEnvironment();
        g.Tooltip("Sun and time of day, sky and clouds, rain, fog and ambient light.");

        if (Scene.Grass is { Count: > 0 } && Matches("Grass"))
        {
            if (g.Selectable("Grass##grass", GrassSelected, IconKind.Terrain)) SelectGrass();
            g.Tooltip("The painted grass: its look and wind. Del removes all of it.");
        }

        foreach (var root in Scene.Roots.ToArray()) DrawSceneNode(root);

        // Lights and sounds that are not attached to an object (attached ones are listed under their object)
        foreach (var light in Scene.PointLights.ToArray()) if (!IsAttachedHere(light.Follow)) DrawLightRow(light);
        foreach (var spot in Scene.SpotLights.ToArray()) if (!IsAttachedHere(spot.Follow)) DrawLightRow(spot);
        foreach (var probe in Scene.ReflectionProbes.ToArray()) DrawLightRow(probe);
        foreach (var volume in Scene.IrradianceVolumes.ToArray()) DrawLightRow(volume);
        foreach (var water in Scene.Waters)
        {
            if (!Matches(water.Name)) continue;
            if (g.Selectable(water.Name + "##w" + water.GetHashCode(), water == SelectedWater, IconKind.Water)) SelectWater(water);
            if (g.LastItemDoubleClicked && water == SelectedWater) FocusSelection();
        }
        foreach (var fluid in Scene.Fluids.ToArray())
        {
            if (!Matches(fluid.Name)) continue;
            if (g.Selectable(fluid.Name + "##f" + fluid.GetHashCode(), fluid == SelectedFluid, IconKind.Water)) SelectFluid(fluid);
            if (g.LastItemDoubleClicked && fluid == SelectedFluid) FocusSelection();
        }
        foreach (var sound in Scene.Sounds.ToArray()) if (!IsAttachedHere(sound.Follow)) DrawSoundRow(sound);

        DrawDetachZone();
    }

    private bool Matches(string name) =>
        _hierarchyFilter.Trim().Length == 0 || name.Contains(_hierarchyFilter.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a light or sound follows an object of the open scene (it is then listed under that object).</summary>
    private bool IsAttachedHere(GameObject? target) => target is { IsDestroyed: false } && target.Scene == Scene;

    private void DrawSceneNode(GameObject obj)
    {
        if (obj.EditorOnly) return;
        var g = G;
        bool filtering = _hierarchyFilter.Trim().Length > 0;
        if (filtering)
        {
            // Searching: matching objects (and what is attached to them) as a flat list.
            if (Matches(obj.Name))
            {
                if (g.Selectable($"{obj.Name}##{obj.Id}", obj == Selected, IconFor(obj))) Selected = obj;
                ObjectRowDragAndDrop(obj);
                if (g.LastItemDoubleClicked && obj == Selected) FocusSelection();
            }
            foreach (var child in obj.Children.ToArray()) DrawSceneNode(child);
            DrawAttached(obj);
            return;
        }

        bool hasAttached = Scene.PointLights.Any(l => l.Follow == obj) || Scene.SpotLights.Any(l => l.Follow == obj) || Scene.Sounds.Any(s => s.Follow == obj);
        bool leaf = obj.Children.Count == 0 && !hasAttached;
        bool open = g.TreeNode($"{obj.Name}##{obj.Id}", obj == Selected, out bool clicked, leaf, IconFor(obj), defaultOpen: true);
        if (clicked) Selected = obj;
        ObjectRowDragAndDrop(obj);
        if (g.LastItemDoubleClicked && obj == Selected) FocusSelection();
        if (!open) return;

        foreach (var child in obj.Children.ToArray()) DrawSceneNode(child);
        DrawAttached(obj);
        g.TreePop();
    }

    /// <summary>The lights and sounds attached to <paramref name="obj"/>, listed under it.</summary>
    private void DrawAttached(GameObject obj)
    {
        foreach (var light in Scene.PointLights.ToArray()) if (light.Follow == obj) DrawLightRow(light);
        foreach (var spot in Scene.SpotLights.ToArray()) if (spot.Follow == obj) DrawLightRow(spot);
        foreach (var sound in Scene.Sounds.ToArray()) if (sound.Follow == obj) DrawSoundRow(sound);
    }

    private void DrawLightRow(Light light)
    {
        if (!Matches(light.Name)) return;
        var g = G;
        string kind = light is SpotLight ? "spot" : light is ReflectionProbe ? "probe" : light is IrradianceVolume ? "volume" : "point";
        if (g.Selectable($"{light.Name}##{kind}{light.GetHashCode()}", SelectedLight == light, IconKind.Light)) SelectLight(light);
        g.DragSource(light.Name, new HierarchyDrag(light));
        if (g.LastItemDoubleClicked && SelectedLight == light) FocusSelection();
    }

    private void DrawSoundRow(Sound sound)
    {
        if (!Matches(sound.Name)) return;
        var g = G;
        if (g.Selectable($"{sound.Name}##snd{sound.GetHashCode()}", sound == SelectedSound, IconKind.Sound)) SelectSound(sound);
        g.DragSource(sound.Name, new HierarchyDrag(sound));
    }

    private IconKind IconFor(GameObject obj) =>
        Scene.Terrains.Any(t => t.Object == obj) ? IconKind.Terrain
        : obj.Scripts.Any(s => s.GetType().Name == "GameCamera") ? IconKind.Camera
        : obj.Children.Count > 0 ? IconKind.Folder
        : IconKind.Cube;

    // ---- hierarchy drag and drop: attach things to objects ---------------------------------------

    /// <summary>Something dragged out of the Hierarchy: an object, a light or a sound.</summary>
    private sealed record HierarchyDrag(object Item);

    /// <summary>
    /// An object row is something to drag (terrains excepted) and a place to drop onto: objects become its children,
    /// lights and sounds get attached to it, and scripts from the Project panel get added to it.
    /// </summary>
    private void ObjectRowDragAndDrop(GameObject obj)
    {
        var g = G;
        bool terrain = Scene.Terrains.Any(t => t.Object == obj);
        if (!terrain) g.DragSource(obj.Name, new HierarchyDrag(obj));

        if (!g.IsLastItemHovered) return;
        if (g.DragPayload is HierarchyDrag or PaletteItem { Kind: "script" or "material" })
            g.PanelRect(g.LastItemRect, SKColors.Transparent, g.Theme.Rounding, g.Theme.Accent, 1.5f);
        if (!g.TryGetDrop(out var payload, out _)) return;
        if (payload is PaletteItem { Kind: "script" } script) AttachScript(obj, script);
        else if (payload is PaletteItem { Kind: "material" } material) UseMaterial(obj, material.Name);
        else if (payload is HierarchyDrag drag) Attach(drag.Item, obj);
    }

    /// <summary>While something attached is being dragged: a strip to drop it on to put it back at the scene's top level.</summary>
    private void DrawDetachZone()
    {
        var g = G;
        if (g.DragPayload is not HierarchyDrag drag || !IsAttachedItem(drag.Item)) return;
        g.Spacing(4f);
        var rect = g.Reserve(0f, 30f);
        bool over = g.IsLastItemHovered;
        g.PanelRect(rect, over ? g.Theme.Selection : SKColors.Transparent, g.Theme.Rounding, g.Theme.Accent, 1.5f);
        g.LabelRect(rect, "Drop here: back to the scene", g.Theme.TextDim, g.Theme.FontSize, FontWeight.Regular, TextAlign.Center);
        if (over && g.TryGetDrop(out var payload, out _) && payload is HierarchyDrag dropped) Detach(dropped.Item);
    }

    private static bool IsAttachedItem(object item) => item switch
    {
        GameObject obj => obj.Parent != null,
        Light light => light.Follow != null,
        Sound sound => sound.Follow != null,
        _ => false,
    };

    /// <summary>Puts an object under another one, or attaches a light or sound to it; it stays where it is in the world.</summary>
    private void Attach(object item, GameObject target)
    {
        if (Playing)
        {
            Say("Stop playing to change what is attached to what.", error: true);
            return;
        }
        switch (item)
        {
            case GameObject child:
                if (child.Contains(target))
                {
                    Say($"'{child.Name}' cannot go inside itself or one of its own children.", error: true);
                    return;
                }
                if (child.Parent == target) return;
                child.SetParent(target);
                Selected = child;
                Say($"'{child.Name}' is now a child of '{target.Name}': it moves, turns and scales with it.");
                break;
            case PointLight point:
                point.AttachTo(target);
                SelectLight(point);
                Say($"'{point.Name}' is attached to '{target.Name}': it moves with it.");
                break;
            case SpotLight spot:
                spot.AttachTo(target);
                SelectLight(spot);
                Say($"'{spot.Name}' is attached to '{target.Name}': it moves and turns with it.");
                break;
            case Sound sound:
                sound.AttachTo(target);
                if (!sound.Spatial)
                {
                    sound.Spatial = true;   // following only matters for a sound that comes from a place
                    Say($"'{sound.Name}' was made 3D, so it is heard from where '{target.Name}' is.");
                }
                SelectSound(sound);
                Say($"'{sound.Name}' is attached to '{target.Name}': it moves with it.");
                break;
        }
    }

    /// <summary>Takes an object out of its parent, or detaches a light or sound; it stays where it is.</summary>
    private void Detach(object item)
    {
        switch (item)
        {
            case GameObject obj when obj.Parent != null:
                string parent = obj.Parent.Name;
                obj.SetParent(null);
                Selected = obj;
                Say($"'{obj.Name}' is no longer a child of '{parent}'.");
                break;
            case PointLight point:
                point.AttachTo(null);
                Say($"'{point.Name}' is no longer attached.");
                break;
            case SpotLight spot:
                spot.AttachTo(null);
                Say($"'{spot.Name}' is no longer attached.");
                break;
            case Sound sound:
                sound.AttachTo(null);
                Say($"'{sound.Name}' is no longer attached.");
                break;
        }
    }

    /// <summary>Unity's "+" menu: everything that can be added to the scene.</summary>
    private void DrawCreateMenu()
    {
        var g = G;
        if (!g.BeginPopup("##create", 230f, 520f)) return;
        var front = _window.Camera.Position + _window.Camera.Front * 6f;

        g.SeparatorText("3D object");
        foreach (var item in Primitives.Where(i => i.Kind == "primitive"))
            if (g.MenuItem(item.Name + "##create", icon: item.Name == "Sphere" ? IconKind.Sphere : IconKind.Cube)) Spawn(item, front);

        g.SeparatorText("World");
        if (g.MenuItem("Point light", icon: IconKind.Light)) AddPointLight();
        if (g.MenuItem("Spot light", icon: IconKind.Light)) AddSpotLight();
        if (g.MenuItem("Reflection probe", icon: IconKind.Sphere)) AddReflectionProbe();
        if (g.MenuItem("Irradiance volume", icon: IconKind.Cube)) AddIrradianceVolume();
        if (g.MenuItem("Water (lake)", icon: IconKind.Water)) AddWater();
        if (g.MenuItem("Water (flowing)", icon: IconKind.Water)) AddFluid();
        if (g.MenuItem("Puddle##world", icon: IconKind.Water)) Spawn(Primitives.First(i => i.Kind == "puddle"), front);
        if (g.MenuItem("Decal##world", icon: IconKind.Image))
        {
            // On whatever the camera looks at (a decal in mid-air shows nothing), else 6 m ahead
            var camera = _window.Camera;
            var spot = Scene.Raycast(camera.Position, camera.Front, out float hit) != null && hit < 200f
                ? camera.Position + camera.Front * hit : front;
            Spawn(Primitives.First(i => i.Kind == "decal"), spot);
        }
        foreach (var preset in Primitives.Where(i => i.Kind == "particles"))
            if (g.MenuItem($"Particles: {preset.Name}", icon: IconKind.Light))
                Spawn(preset, preset.Name == "Snow" ? front + new Vector3(0f, 8f, 0f) : front);
        if (g.MenuItem("Terrain", "T", icon: IconKind.Terrain))
        {
            // One terrain per scene: create it if there is none, otherwise pick it up for sculpting.
            if (Scene.Terrains.FirstOrDefault(t => !t.Object.IsCollisionShape) is { } existing)
            {
                Selected = existing.Object;
                Tool = EditorTool.Terrain;
            }
            else CreateTerrain();
        }

        g.SeparatorText("Physics");
        if (g.MenuItem("Physics crate", icon: IconKind.Cube)) AddPhysicsBody("Cube", CollisionMode.Box, front);
        if (g.MenuItem("Physics ball", icon: IconKind.Sphere)) AddPhysicsBody("Sphere", CollisionMode.Sphere, front, bounciness: 0.6f);
        if (g.MenuItem("Physics capsule", icon: IconKind.Sphere)) AddPhysicsBody("Capsule", CollisionMode.Capsule, front);
        if (g.MenuItem("Crate pyramid + ball", icon: IconKind.Cube)) AddCratePyramid();

        g.SeparatorText("Gameplay");
        if (g.MenuItem("Player (capsule)", icon: IconKind.Sphere)) AddPlayer();
        if (g.MenuItem("Camera", icon: IconKind.Camera)) AddCamera();

        g.SeparatorText("Audio");
        if (g.MenuItem("Sound", icon: IconKind.Sound))
        {
            var sound = new Sound { Name = $"Sound {Scene.Sounds.Count + 1}", Position = front };
            Scene.Add(sound);
            SelectSound(sound);
            Say("Added an empty sound: set its file in the Inspector, or drag a sound from the Project panel into the scene.");
        }
        g.EndPopup();
    }

    // ---- inspector: whatever is selected ---------------------------------------------------------

    private void DrawInspectorPanel()
    {
        var g = G;
        if (UiMode)
        {
            DrawUiProperties();
            return;
        }
        if (_editingColliders && !Playing)
        {
            DrawColliderPanel();
            return;
        }
        if (Tool == EditorTool.Terrain && !Playing)
        {
            if (_brush == BrushKind.Water && SelectedFluid != null) DrawFluidInspector(SelectedFluid);
            else DrawTerrainPanel();
            return;
        }
        if (DrawMaterialAssetInspector()) return;
        // A selected terrain shows its tools first, like Unity, then its object settings.
        if (Selected is { } picked && Scene.Terrains.Any(t => t.Object == picked) && !Playing)
        {
            DrawTerrainPanel();
            if (g.CollapsingHeader("Object (transform, material...)", defaultOpen: false)) _window.DebugUI.DrawInspector();
            return;
        }

        if (VolumeSelected)
        {
            g.Heading("Volume");
            g.TextWrapped($"Post-processing of the scene '{Scene.Name}'. Every scene has its own: opening another scene (or Game.LoadScene) switches to its settings.", dim: true);
            _window.DebugUI.DrawVolume();
        }
        else if (EnvironmentSelected)
        {
            g.Heading("Environment");
            g.TextWrapped($"Sun, sky, clouds, rain, fog and ambient light of the scene '{Scene.Name}'.", dim: true);
            _window.DebugUI.DrawEnvironment();
        }
        else if (GrassSelected)
        {
            g.Heading("Grass");
            DrawGrassSection();
        }
        else if (SelectedLight != null) DrawLightInspector(SelectedLight);
        else if (SelectedWater != null) DrawWaterInspector(SelectedWater);
        else if (SelectedFluid != null) DrawFluidInspector(SelectedFluid);
        else if (SelectedSound is { } sound)
        {
            if (!Scene.Sounds.Contains(sound))
            {
                SelectedSound = null;
                return;
            }
            g.Heading(sound.Name);
            g.TextDim("Sound");
            DrawAttachment(sound.Follow, () => sound.AttachTo(null), "sound");
            if (!_window.DebugUI.DrawSoundSettings(sound)) SelectedSound = null;
        }
        else _window.DebugUI.DrawInspector();
    }

    private void DrawWaterInspector(Water water)
    {
        var g = G;
        g.Heading(water.Name);
        string name = water.Name;
        if (g.InputText("Name", ref name, "Water") && name.Trim().Length > 0) water.Name = name.Trim();
        g.TextWrapped("Move it with the Move tool (W; the up arrow changes the level), resize it with the Scale tool (R), " +
                      "or type the numbers below.", dim: true);

        if (TerrainUnder(water.Position) != null)
        {
            if (g.IconTextButton(IconKind.Terrain, "Dig basin")) DigBasin(water);
            g.Tooltip("Lower the terrain under this water into a bowl 2.5 m below its level (the shape follows its size).");
            g.SameLine();
        }
        if (g.IconTextButton(IconKind.Trash, "Delete", 0f, ButtonStyle.Danger))
        {
            DeleteSelection();
            return;
        }

        _window.DebugUI.DrawWaterSettings(water);
    }

    private void DrawProbeInspector(ReflectionProbe probe)
    {
        var g = G;
        g.Heading(probe.Name);
        g.TextDim("Reflection probe");
        g.Input("Name", probe.Name, v => probe.Name = v);
        g.Check("Enabled", probe.Enabled, v => probe.Enabled = v);
        g.Drag3("Position", probe.Position, 0.05f, v => probe.Position = v);
        g.Slider("Radius", probe.Radius, 1f, 100f, v => probe.Radius = v, "0.0");
        g.Slider("Intensity", probe.Intensity, 0f, 4f, v => probe.Intensity = v);
        g.Check("Box projection", probe.BoxProjection, v => probe.BoxProjection = v);
        g.Tooltip("On: reflections stick to the walls of a room or yard (the box is twice the Radius unless set). Off: for open land.");
        if (probe.BoxProjection)
            g.Drag3("Box size", probe.BoxSize, 0.1f, v => probe.BoxSize = new Vector3(MathF.Max(v.X, 0f), MathF.Max(v.Y, 0f), MathF.Max(v.Z, 0f)));
        g.Slider("Diffuse influence", probe.DiffuseInfluence, 0f, 1f, v => probe.DiffuseInfluence = v);
        g.Tooltip("How much the probe's picture also tints the light that objects receive (a red wall reddens what is near it).");
        g.Slider("Resolution", probe.Resolution, 64f, 512f, v => probe.Resolution = (int)MathF.Round(v / 64f) * 64, "0");
        g.Check("Realtime", probe.Realtime, v => probe.Realtime = v);
        g.Tooltip("Off: the picture is taken once; press Capture after changing the scene. On: it is retaken every Interval seconds (6 scene renders each time).");
        if (probe.Realtime) g.Slider("Interval (s)", probe.Interval, 0.1f, 10f, v => probe.Interval = v, "0.0");
        if (g.Button("Capture")) probe.Recapture();
    }

    private void DrawVolumeInspector(IrradianceVolume volume)
    {
        var g = G;
        g.Heading(volume.Name);
        g.TextDim("Irradiance volume");
        g.Input("Name", volume.Name, v => volume.Name = v);
        g.Check("Enabled", volume.Enabled, v => volume.Enabled = v);
        g.Drag3("Position", volume.Position, 0.05f, v => volume.Position = v);
        g.Drag3("Size", volume.Size, 0.1f, v => volume.Size = Vector3.ComponentMax(v, new Vector3(0.5f)));
        g.Slider("Spacing (m)", volume.Spacing, 0.5f, 8f, v => volume.Spacing = v, "0.0");
        var counts = volume.ProbeCounts;
        g.TextDim($"{counts.X} x {counts.Y} x {counts.Z} = {counts.X * counts.Y * counts.Z} probes");
        g.Slider("Intensity", volume.Intensity, 0f, 4f, v => volume.Intensity = v);
        g.Slider("Probes per frame", volume.ProbesPerFrame, 1f, 16f, v => volume.ProbesPerFrame = (int)MathF.Round(v), "0");
        g.Tooltip("How many probes are redone each frame (6 small scene renders each). More reacts faster and costs more.");
        g.Slider("Smoothing", volume.Smoothing, 0f, 0.95f, v => volume.Smoothing = v);
        g.Tooltip("How much of the old light a probe keeps when redone: higher hides steps but reacts slower.");
        g.Slider("Idle interval (frames)", volume.IdleInterval, 1f, 16f, v => volume.IdleInterval = (int)MathF.Round(v), "0");
        g.Tooltip("With nothing changed, one probe is redone every this many frames.");
        g.Slider("Update distance (m)", volume.UpdateDistance, 0f, 300f, v => volume.UpdateDistance = v, "0");
        g.Tooltip("Probes are not redone while the camera is further than this from the box (0 = always).");
        if (g.Button("Restart")) volume.Recapture();
    }

    private void DrawLightInspector(Light light)
    {
        if (light is IrradianceVolume irradianceVolume)
        {
            DrawVolumeInspector(irradianceVolume);
            return;
        }
        if (light is ReflectionProbe reflectionProbe)
        {
            DrawProbeInspector(reflectionProbe);
            return;
        }
        var g = G;
        g.Heading(light.Name);
        g.TextDim(light is SpotLight ? "Spot light" : "Point light");
        g.Input("Name", light.Name, v => light.Name = v);
        g.Check("Enabled", light.Enabled, v => light.Enabled = v);
        g.Rgb("Colour", light.Color, v => light.Color = v);
        g.Slider("Intensity", light.Intensity, 0f, 10f, v => light.Intensity = v);

        // An attached light keeps a changed place or direction relative to its object
        switch (light)
        {
            case PointLight point:
                DrawAttachment(point.Follow, () => point.AttachTo(null), "light");
                g.Drag3("Position", point.Position, 0.05f, v =>
                {
                    point.Position = v;
                    if (point.Follow != null) point.AttachTo(point.Follow);
                });
                g.Slider("Range", point.Range, 1f, 60f, v => point.Range = v, "0.0");
                g.Check("Cast shadow", point.CastShadow, v => point.CastShadow = v);
                break;
            case SpotLight spot:
                DrawAttachment(spot.Follow, () => spot.AttachTo(null), "light");
                g.Drag3("Position", spot.Position, 0.05f, v =>
                {
                    spot.Position = v;
                    if (spot.Follow != null) spot.AttachTo(spot.Follow);
                });
                g.Drag3("Direction", spot.Direction, 0.01f, v =>
                {
                    spot.Direction = v;
                    if (spot.Follow != null) spot.AttachTo(spot.Follow);
                });
                g.Slider("Inner angle", spot.InnerAngle, 1f, 80f, v => spot.InnerAngle = v, "0");
                g.Slider("Outer angle", spot.OuterAngle, 1f, 89f, v => spot.OuterAngle = v, "0");
                g.Slider("Range", spot.Range, 1f, 80f, v => spot.Range = v, "0.0");
                g.Check("Cast shadow", spot.CastShadow, v => spot.CastShadow = v);
                break;
        }

        g.Spacing(4f);
        if (g.IconTextButton(IconKind.Trash, "Delete light", 0f, ButtonStyle.Danger))
        {
            DeleteSelection();
            return;
        }
        g.TextWrapped("Drag the light in the viewport with the Move tool (W). In the Hierarchy, drag it onto an object to attach it.", dim: true);
    }

    /// <summary>"Attached to 'X'" with a Detach button, for a light or sound that follows an object.</summary>
    private void DrawAttachment(GameObject? target, Action detach, string what)
    {
        var g = G;
        if (target is not { IsDestroyed: false })
        {
            g.TextDim($"Not attached: drag the {what} onto an object in the Hierarchy to make it follow the object.");
            return;
        }
        g.TextDim($"Attached to '{target.Name}': it moves with it.");
        if (g.IconTextButton(IconKind.Close, "Detach", 110f))
        {
            detach();
            Say($"Detached from '{target.Name}'.");
        }
    }

    // The name typed for "Save as prefab", reset when another object is selected.
    private string _prefabName = "";
    private GameObject? _prefabNameFor;

    /// <summary>Called from the inspector for the selected object: prefab, collision, model source, scripts.</summary>
    public void DrawInspectorExtras(GameObject obj)
    {
        var g = G;
        DrawPrefabSection(obj);

        if (g.CollapsingHeader("Collision##inspector"))
        {
            g.Choose("Mode", obj.OwnCollision, v => obj.Collision = v);
            if (Scene.CustomCollisions && !obj.IsCollisionShape)
                g.Check("Keep with your collisions", obj.KeepCollision, v => obj.KeepCollision = v);
            if (obj.Model.SourcePath != null) g.TextDim($"Imported from {Path.GetFileName(obj.Model.SourcePath)}");
        }

        g.SeparatorText("Scripts");
        for (int i = 0; i < obj.Scripts.Count; i++)
        {
            var script = obj.Scripts[i];
            g.PushId(i);
            bool open = g.CollapsingHeader(script.GetType().Name + "##script", defaultOpen: true);
            if (open)
            {
                ParameterEditor.Draw(g, script, script is Scripting.Animator ? new[] { nameof(Scripting.Animator.Shapes) } : Array.Empty<string>());
                if (script is Scripting.Animator { BlendShapes.Count: > 0 } animator && g.CollapsingHeader("Blend shapes##shapes"))
                    foreach (string shape in animator.BlendShapes)
                    {
                        g.Slider(shape, animator.GetBlendShape(shape), 0f, 1f, v => animator.SetBlendShape(shape, v));
                        g.Tooltip("Held at this weight, whatever the animation does with it.");
                    }
                if (script is Scripting.Animator { Shapes.Length: > 0 } held && held.BlendShapes.Count > 0 && g.Button("Release blend shapes")) held.Shapes = "";
                if (g.IconTextButton(IconKind.Code, "Edit", 90f)) OpenScriptSource(script.GetType());
                g.SameLine();
                if (g.IconTextButton(IconKind.Trash, "Remove", 100f, ButtonStyle.Danger))
                {
                    obj.RemoveScript(script);
                    g.PopId();
                    break;
                }
            }
            g.PopId();
        }

        if (Scripts.Types.Count == 0) g.TextDim("No project scripts compiled yet (right-click in the Project panel, or the Console for errors).");

        var addable = Scripts.AllTypes.ToList();
        var names = addable.Select(t => t.Name).ToList();
        int choice = -1;
        if (g.Combo("Add script", ref choice, names) && choice >= 0)
        {
            obj.AddScript(addable[choice]);
            Say($"Attached {names[choice]} to '{obj.Name}'.");
        }

        g.Spacing(2f);
        if (g.IconTextButton(IconKind.ArrowDown, "Drop to ground")) DropToGround(obj);
    }

    /// <summary>Save as prefab; for an instance also Apply (update the prefab and its other copies), Revert and Unlink.</summary>
    private void DrawPrefabSection(GameObject obj)
    {
        var g = G;
        if (!g.CollapsingHeader("Prefab##inspector")) return;
        if (Playing)
        {
            g.TextDim(obj.PrefabName != null ? $"Instance of '{obj.PrefabName}'. Stop playing to change prefabs." : "Stop playing to save prefabs.");
            return;
        }
        if (_prefabNameFor != obj)
        {
            _prefabNameFor = obj;
            _prefabName = obj.PrefabName ?? PrefabLibrary.CleanName(obj.Name);
        }

        if (obj.PrefabName is { } linked)
        {
            bool exists = Prefab.Exists(linked);
            g.TextDim(exists ? $"Instance of '{linked}'." : $"Instance of '{linked}' (its file is missing).");

            if (g.IconTextButton(IconKind.Check, "Apply", 90f, ButtonStyle.Primary)) ApplyToPrefab(obj, linked);
            g.Tooltip("Save this object into the prefab, then update every other copy of it in the scene\n(they keep their own name, place and rotation).");
            g.SameLine();
            if (exists && g.IconTextButton(IconKind.Refresh, "Revert", 90f))
            {
                var fresh = PrefabLibrary.Rebuild(Scene, obj);
                if (fresh != null)
                {
                    Selected = fresh;
                    Say($"'{fresh.Name}' reverted to the prefab '{linked}'.");
                }
            }
            if (exists) g.Tooltip("Throw away the changes made to this copy: rebuild it from the prefab.");
            g.SameLine();
            if (g.IconTextButton(IconKind.Close, "Unlink", 90f))
            {
                obj.PrefabName = null;
                Say($"'{obj.Name}' is no longer linked to the prefab '{linked}'.");
            }
            g.Tooltip("Keep this object as it is, but stop treating it as a copy of the prefab.");
            g.Spacing(2f);
        }

        g.InputTextBare("##prefabname", ref _prefabName, "Prefab name");
        string clean = PrefabLibrary.CleanName(_prefabName);
        bool replaces = clean.Length > 0 && Prefab.Exists(clean) && !string.Equals(clean, obj.PrefabName, StringComparison.OrdinalIgnoreCase);
        if (g.IconTextButton(IconKind.Plus, replaces ? "Replace prefab" : "Save as prefab", 0f, obj.PrefabName == null ? ButtonStyle.Primary : ButtonStyle.Normal))
        {
            if (string.Equals(clean, obj.PrefabName, StringComparison.OrdinalIgnoreCase)) ApplyToPrefab(obj, clean);
            else SaveAsPrefab(obj, clean);
        }
        g.Tooltip("Save this object, its children and scripts as Prefabs/<name>.prefab, to place copies from the Project panel\nor spawn them from scripts with Game.SpawnPrefab(\"name\", position).");
        if (replaces) g.TextStatus($"A prefab called '{clean}' exists: it will be replaced.", true);
    }

    private bool SaveAsPrefab(GameObject obj, string name)
    {
        var warnings = new List<string>();
        bool ok = Prefabs.Save(obj, name, warnings, out var message);
        Say(message, error: !ok);
        foreach (var warning in warnings) Say("Warning: " + warning, error: true);
        return ok;
    }

    private void ApplyToPrefab(GameObject obj, string name)
    {
        if (!SaveAsPrefab(obj, name)) return;
        int updated = PrefabLibrary.RebuildInstances(Scene, name, except: obj);
        if (updated > 0) Say($"Updated {updated} other cop{(updated == 1 ? "y" : "ies")} of '{name}'.");
    }

    private void OpenScriptSource(Type type)
    {
        var file = Scripts.FindSourceFile(type.Name);
        if (file == null) Say($"Could not find the source file of {type.Name}.", error: true);
        else OpenInEditor(file);
    }
}
