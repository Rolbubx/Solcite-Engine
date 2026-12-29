using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Gui;
using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Editor;

public sealed partial class MapEditor
{
    private enum BrushKind { Raise, Lower, Smooth, Flatten, Noise, Paint, Texture, Grass, Water }

    private float _grassDensity = 40f;
    private readonly Random _grassRandom = new();

    private static readonly (string name, Color4 color)[] PaintSwatches =
    {
        ("Grass", new Color4(0.36f, 0.5f, 0.24f, 1f)), ("Dirt", new Color4(0.45f, 0.33f, 0.2f, 1f)),
        ("Rock", new Color4(0.5f, 0.5f, 0.52f, 1f)), ("Sand", new Color4(0.82f, 0.72f, 0.5f, 1f)),
        ("Snow", new Color4(0.95f, 0.96f, 1f, 1f)),
    };

    private BrushKind _brush = BrushKind.Raise;
    private float _brushRadius = 6f, _brushStrength = 6f, _paintStrength = 3f;
    private Color4 _paintColor = PaintSwatches[1].color;
    private float _newTerrainSize = 80f;
    private int _newTerrainResolution = 160;
    private bool _stroking;
    private float _flattenHeight;
    private Terrain? _strokeTerrain;

    private void HandleTerrain(float deltaTime, bool overUi, bool leftDown)
    {
        if (_brush == BrushKind.Grass)
        {
            HandleGrass(deltaTime, overUi, leftDown);
            return;
        }
        if (_brush == BrushKind.Water)
        {
            HandleWaterBrush(deltaTime, overUi, leftDown);
            return;
        }
        var terrain = ActiveTerrain();
        if (terrain == null)
        {
            _ring.Hide();
            return;
        }

        var ray = _window.GetMouseRay();
        bool hit = !overUi && terrain.Raycast(ray, out _);
        if (!hit || !terrain.Raycast(ray, out var point))
        {
            _ring.Hide();
            if (_stroking && !leftDown) EndStroke();
            return;
        }

        _ring.Show(terrain, point, _brushRadius);

        if (leftDown)
        {
            if (!_stroking)
            {
                _stroking = true;
                _strokeTerrain = terrain;
                _flattenHeight = point.Y;
            }

            bool invert = _window.KeyboardState.IsKeyDown(Keys.LeftShift);
            switch (_brush)
            {
                case BrushKind.Raise:
                    terrain.Sculpt(invert ? TerrainBrush.Lower : TerrainBrush.Raise, point, _brushRadius, _brushStrength, deltaTime);
                    break;
                case BrushKind.Lower:
                    terrain.Sculpt(invert ? TerrainBrush.Raise : TerrainBrush.Lower, point, _brushRadius, _brushStrength, deltaTime);
                    break;
                case BrushKind.Smooth:
                    terrain.Sculpt(TerrainBrush.Smooth, point, _brushRadius, _brushStrength, deltaTime);
                    break;
                case BrushKind.Flatten:
                    terrain.Sculpt(TerrainBrush.Flatten, point, _brushRadius, _brushStrength, deltaTime, _flattenHeight);
                    break;
                case BrushKind.Noise:
                    terrain.Sculpt(TerrainBrush.Noise, point, _brushRadius, _brushStrength, deltaTime);
                    break;
                case BrushKind.Paint:
                    terrain.Paint(point, _brushRadius, _paintColor, _paintStrength, deltaTime);
                    break;
                case BrushKind.Texture:
                    // Shift takes the texture away, back to plain ground
                    if (invert) terrain.Paint(point, _brushRadius, PaintSwatches[0].color, _paintStrength, deltaTime);
                    else terrain.PaintTexture(point, _brushRadius, SelectedLayer(terrain), _paintStrength, deltaTime);
                    break;
            }
            terrain.Apply();
            // Grass stays on the ground while it is sculpted.
            if (_brush is not (BrushKind.Paint or BrushKind.Texture)) Scene.Grass?.Reground(point.Xz, _brushRadius, (x, z) => terrain.GetHeight(x, z));
        }
        else if (_stroking)
        {
            EndStroke();
        }
    }

    /// <summary>
    /// The Grass brush: paints blades up to the chosen density on whatever ground is under the mouse (terrain or any
    /// solid object); Shift erases. No grass grows under water.
    /// </summary>
    private void HandleGrass(float deltaTime, bool overUi, bool leftDown)
    {
        var ray = _window.GetMouseRay();
        Vector3 point;
        if (overUi) { _ring.Hide(); return; }
        if (ActiveTerrain() is { } terrain && terrain.Raycast(ray, out var onTerrain)) point = onTerrain;
        else if (Scene.Raycast(ray.Origin, ray.Direction, out float distance) != null) point = ray.GetPoint(distance);
        else { _ring.Hide(); return; }

        _ring.Show((x, z) => GrassGround(x, z) ?? point.Y, point, _brushRadius);
        if (!leftDown) return;

        var grass = Scene.Grass ??= new GrassLayer { UseSceneWind = true };
        bool erase = _window.KeyboardState.IsKeyDown(Keys.LeftShift) || _window.KeyboardState.IsKeyDown(Keys.RightShift);
        if (erase) grass.Erase(point.Xz, _brushRadius, Math.Clamp(deltaTime * 4f, 0f, 1f), _grassRandom);
        else
        {
            // On a terrain the height lookup is cheap; on other objects every blade needs a ray, so fewer per frame.
            int perFrame = TerrainUnder(point) != null ? 600 : 80;
            grass.Paint(point.Xz, _brushRadius, _grassDensity, GrassGround, _grassRandom, perFrame);
        }
    }

    /// <summary>The ground height where a blade could grow at (x, z), or null (nothing there, or under water).</summary>
    private float? GrassGround(float x, float z)
    {
        float? ground = null;
        if (TerrainUnder(new Vector3(x, 0f, z)) is { } terrain) ground = terrain.GetHeight(x, z);
        else
        {
            var from = new Vector3(x, 500f, z);
            if (Scene.Raycast(from, -Vector3.UnitY, out float distance) != null) ground = from.Y - distance;
        }
        if (ground is { } y && Scene.WaterAt(new Vector3(x, y, z)) is { } water && water.Level > y - 0.02f) return null;
        if (ground is { } dry && Scene.FluidAt(new Vector3(x, dry, z))?.GetDepth(new Vector3(x, dry, z)) > 0.03f) return null;
        return ground;
    }

    // ---- water that flows --------------------------------------------------------------------------

    private string WaterBrushHint => _fillWater ? "Water brush: click to fill, Shift+click empties" : "Water brush: left-drag to pour, Shift removes";

    /// <summary>The volume of flowing water picked in the viewport or the Hierarchy.</summary>
    private FluidVolume? SelectedFluid { get; set; }

    /// <summary>One of its sources, picked by its marker or in the Inspector: the gizmo moves it.</summary>
    private FluidSource? SelectedSource { get; set; }

    /// <summary>
    /// Place and size of the selected volume while they are being changed. A volume reads its ground again when it changes, so
    /// it only does when the mouse is released.
    /// </summary>
    private sealed class FluidBox
    {
        public Vector3 Position;
        public float Width, Depth, CellSize;
        public bool Changed;
    }

    private readonly Dictionary<Scene, (FluidVolume volume, FluidVolume.WaterState water)[]> _playedWater = new();
    private readonly List<GameObject> _sourceMarkers = new();
    private FluidBox? _fluidBox;
    private bool _waterFlows = true;   // while editing
    private bool _fillWater;           // the water brush fills to a height instead of pouring
    private float _pourSpeed = 0.5f, _fillDepth = 1f;
    private double _shownVolume;
    private float _shownVolumeAge = 1f;

    private void SelectFluid(FluidVolume? fluid)
    {
        if (fluid != null)
        {
            ClearSelection();
            _rightTab = RightInspector;
        }
        SelectedFluid = fluid;
        SelectedSource = null;
        _fluidBox = null;
        _shownVolumeAge = 1f;
    }

    private FluidVolume? PickFluid(Ray ray, float reach)
    {
        FluidVolume? best = null;
        reach = MathF.Min(reach, _window.Camera.Far);
        foreach (var fluid in Scene.Fluids)
        {
            if (!fluid.Enabled || !fluid.Raycast(ray, reach, out float distance)) continue;
            best = fluid;
            reach = distance;
        }
        return best;
    }

    private float SourceMarkerSize(FluidSource source) => MathF.Max((_window.Camera.Position - source.Position).Length * 0.035f, 0.12f);

    private bool PickSource(Ray ray)
    {
        if (SelectedFluid == null) return false;
        FluidSource? best = null;
        float closest = float.MaxValue;
        foreach (var source in SelectedFluid.Sources)
        {
            float along = Vector3.Dot(source.Position - ray.Origin, ray.Direction);
            if (along <= 0f || along >= closest || Vector3.Cross(ray.Direction, source.Position - ray.Origin).Length > SourceMarkerSize(source) * 0.9f) continue;
            closest = along;
            best = source;
        }
        if (best != null) SelectedSource = best;
        return best != null;
    }

    private FluidBox BoxOf(FluidVolume fluid) =>
        _fluidBox ??= new FluidBox { Position = fluid.Position, Width = fluid.Width, Depth = fluid.Depth, CellSize = fluid.CellSize };

    private GizmoTarget FluidBoxTarget()
    {
        var box = BoxOf(SelectedFluid!);
        return new GizmoTarget(() => box.Position, p => { box.Position = p; box.Changed = true; })
        {
            GetScale = () => new Vector3(box.Width, 1f, box.Depth),
            SetScale = scale =>
            {
                box.Width = Math.Clamp(scale.X, 1f, FluidVolume.MaxCells * box.CellSize);
                box.Depth = Math.Clamp(scale.Z, 1f, FluidVolume.MaxCells * box.CellSize);
                box.Changed = true;
            },
        };
    }

    /// <summary>Every frame: lets the water settle, applies the new place and size, and shows the outline and the sources.</summary>
    private void UpdateFluids(bool leftDown)
    {
        Scene.EditWater = !Playing;
        Scene.HoldWater = !_waterFlows;
        if (SelectedFluid != null && !Scene.Fluids.Contains(SelectedFluid)) SelectFluid(null);
        if (SelectedFluid is not { } fluid || Playing)
        {
            HideSourceMarkers();
            return;
        }
        if (SelectedSource != null && !fluid.Sources.Contains(SelectedSource)) SelectedSource = null;

        var box = BoxOf(fluid);
        if (box.Changed && !leftDown && !_gizmo.IsDragging && !G.WantTextInput)
        {
            // In whole columns from where it was: the water keeps its exact place
            float width = MathF.Ceiling(box.Width / box.CellSize - 1e-3f) * box.CellSize, depth = MathF.Ceiling(box.Depth / box.CellSize - 1e-3f) * box.CellSize;
            float Snap(float corner, float old) => box.CellSize == fluid.CellSize ? old + MathF.Round((corner - old) / box.CellSize) * box.CellSize : corner;
            float x = Snap(box.Position.X - width * 0.5f, fluid.Corner.X) + width * 0.5f;
            float z = Snap(box.Position.Z - depth * 0.5f, fluid.Corner.Z) + depth * 0.5f;
            fluid.SetBox(new Vector3(x, box.Position.Y, z), width, depth, box.CellSize);
            _fluidBox = null;
            box = BoxOf(fluid);
            MarkEdited();
        }

        var half = new Vector3(box.Width * 0.5f, 0f, box.Depth * 0.5f);
        float top = MathF.Max(FluidGround(box.Position.X, box.Position.Z) ?? box.Position.Y, box.Position.Y) + 3f;
        _colliderOutline.ShowBox(box.Position - half, (box.Position + half) with { Y = top }, new Color4(0.3f, 0.75f, 1f, 1f));

        while (_sourceMarkers.Count < fluid.Sources.Count)
        {
            var marker = new GameObject(Utils.Primitives.Sphere(0.5f, 14), Vector3.Zero)
            {
                Name = "Water source marker", Unlit = true, CastShadow = false, ReceiveShadow = false,
                Collision = CollisionMode.None, EditorOnly = true, Overlay = true,
            };
            Scene.Add(marker);
            _sourceMarkers.Add(marker);
        }
        for (int i = 0; i < _sourceMarkers.Count; i++)
        {
            var marker = _sourceMarkers[i];
            marker.Visible = i < fluid.Sources.Count;
            if (!marker.Visible) continue;
            var source = fluid.Sources[i];
            marker.Position = source.Position;
            marker.UniformScale = SourceMarkerSize(source) * (source == SelectedSource ? 1.35f : 1f);
            marker.Color = source == SelectedSource ? new Color4(1f, 0.95f, 0.3f, 1f)
                : !source.Enabled ? new Color4(0.35f, 0.35f, 0.35f, 1f)
                : source.Rate < 0f ? new Color4(0.9f, 0.45f, 0.25f, 1f) : new Color4(0.25f, 0.7f, 1f, 1f);
        }
    }

    private void HideSourceMarkers()
    {
        foreach (var marker in _sourceMarkers) marker.Visible = false;
    }

    /// <summary>The height of the ground at (x, z), terrain or object, or null.</summary>
    private float? FluidGround(float x, float z)
    {
        if (TerrainUnder(new Vector3(x, 0f, z)) is { } terrain) return terrain.GetHeight(x, z);
        var from = new Vector3(x, 500f, z);
        return Scene.Raycast(from, -Vector3.UnitY, out float distance) != null ? from.Y - distance : null;
    }

    /// <summary>
    /// Adds a 16 x 16 m volume of flowing water in front of the camera, still dry, with the water brush in hand. On a terrain
    /// it reaches 2 m under the lowest ground there, elsewhere it starts at the ground.
    /// </summary>
    private void AddFluid()
    {
        const float size = 16f;
        var ground = GroundPointInFront(14f);
        string name = "Flowing water";
        for (int i = 2; Scene.Fluids.Any(f => f.Name == name); i++) name = $"Flowing water {i}";

        float lowest = ground.Y;
        if (TerrainUnder(ground) is { } terrain)
        {
            for (float z = -size * 0.5f; z <= size * 0.5f; z += 0.5f)
            for (float x = -size * 0.5f; x <= size * 0.5f; x += 0.5f)
                lowest = MathF.Min(lowest, terrain.GetHeight(ground.X + x, ground.Z + z));
            lowest -= 2f;
        }
        var fluid = new FluidVolume(ground.X, lowest, ground.Z, size, size) { Name = name };
        Scene.Add(fluid);
        SelectFluid(fluid);
        Tool = EditorTool.Terrain;
        _brush = BrushKind.Water;
        Say($"Added '{name}': left-drag inside the blue box to pour water. Resize the box with the Scale tool (R).");
    }

    /// <summary>The water brush: pours where the mouse is, or fills the hollow there up to a height. Shift takes water away.</summary>
    private void HandleWaterBrush(float deltaTime, bool overUi, bool leftDown)
    {
        var ray = _window.GetMouseRay();
        float reach = Scene.Raycast(ray.Origin, ray.Direction, out float hit) != null ? hit : float.MaxValue;
        if (!overUi && ActiveTerrain() is { } terrain && terrain.Raycast(ray, out var ground))
            reach = MathF.Min(reach, (ground - ray.Origin).Length);
        if (!overUi && PickFluid(ray, reach) is { } wet && wet.Raycast(ray, MathF.Min(reach, _window.Camera.Far), out float toWater)) reach = toWater;

        var point = ray.GetPoint(reach == float.MaxValue ? 0f : reach);
        bool Holds(FluidVolume v) => v.Enabled && MathF.Abs(point.X - v.Position.X) <= v.Width * 0.5f && MathF.Abs(point.Z - v.Position.Z) <= v.Depth * 0.5f;
        var fluid = SelectedFluid != null && Holds(SelectedFluid) ? SelectedFluid : Scene.Fluids.FirstOrDefault(Holds);
        if (overUi || reach == float.MaxValue || fluid == null)
        {
            _ring.Hide();
            if (!leftDown) _stroking = false;
            else if (!overUi && !_stroking && reach < float.MaxValue)
            {
                _stroking = true;
                Say(Scene.Fluids.Count == 0 ? "There is no flowing water in this scene yet: add it with + in the Hierarchy, 'Water (flowing)'."
                    : "That is outside the volume of the water (the blue box): make it bigger with the Scale tool (R).", error: true);
            }
            return;
        }

        float radius = _fillWater ? 0.4f : _brushRadius;
        float WaterOrGround(float x, float z)
        {
            var at = new Vector3(x, point.Y + radius, z);
            return fluid.TryGetSurface(at, out float surface) && fluid.GetDepth(at) > 0.02f ? surface
                : TerrainUnder(at) is { } under ? under.GetHeight(x, z) : point.Y;
        }
        _ring.Show(WaterOrGround, point, radius);

        bool first = leftDown && !_stroking;
        _stroking = leftDown;
        if (!leftDown) return;
        bool take = _window.KeyboardState.IsKeyDown(Keys.LeftShift) || _window.KeyboardState.IsKeyDown(Keys.RightShift);
        if (_fillWater)
        {
            if (!first) return;
            var from = point + new Vector3(0f, 0.05f, 0f);
            if (take) Say($"Took away {fluid.Drain(from):0.##} m³ of water.");
            else
            {
                float added = fluid.Fill(from, point.Y + _fillDepth, out bool atEdge);
                Say(added <= 0f ? "It is already that full there." : $"Filled with {added:0.##} m³ of water." +
                    (atEdge ? " It reaches the edge of the volume (the blue box), which holds it like a wall: a bigger box takes in the whole hollow." : ""));
            }
            _shownVolumeAge = 1f;
            return;
        }

        // Uphill of the mouse too, but not onto a roof above it
        float room = Scene.Raycast(point + new Vector3(0f, 0.05f, 0f), Vector3.UnitY, out float roof) != null ? MathF.Min(roof - fluid.CellSize, radius) : radius;
        var over = point + new Vector3(0f, MathF.Max(room, 0f), 0f);
        float amount = _pourSpeed * MathF.Min(deltaTime, 0.1f) * MathF.PI * radius * radius;
        if (take) fluid.RemoveWater(over, amount * 3f, radius);
        else fluid.AddWater(over, amount, radius);
    }

    private void DrawWaterBrush()
    {
        var g = G;
        g.SeparatorText("Water brush");
        float half = (g.AvailableWidth - g.Theme.ItemSpacing) / 2f;
        if (g.Button("Pour", half, _fillWater ? ButtonStyle.Normal : ButtonStyle.Primary)) _fillWater = false;
        g.SameLine();
        if (g.Button("Fill", half, _fillWater ? ButtonStyle.Primary : ButtonStyle.Normal)) _fillWater = true;
        if (_fillWater)
        {
            g.Slider("Depth (m)", _fillDepth, 0.05f, 10f, v => _fillDepth = v);
            g.TextWrapped("Click in a hollow: it fills up to this height above the point you click. Shift+click empties the whole pool.", dim: true);
        }
        else
        {
            g.Slider("Radius (m)", _brushRadius, 0.5f, 40f, v => _brushRadius = v, "0.0");
            g.Slider("Speed (m/s)", _pourSpeed, 0.05f, 3f, v => _pourSpeed = v);
            g.Tooltip("How fast the water rises under the brush.");
            g.TextWrapped("Left-drag to pour. Hold Shift to take water away.", dim: true);
        }
        g.Check("Flows while editing", _waterFlows, v => _waterFlows = v);
        g.Tooltip("Off: the water stands still until you press Play, so it can start as a wave or a falling block. Sources only run in Play.");
        if (Scene.Fluids.Count == 0 && g.IconTextButton(IconKind.Water, "Add flowing water", 0f, ButtonStyle.Primary)) AddFluid();
    }

    private void DrawFluidInspector(FluidVolume fluid)
    {
        var g = G;
        g.Heading(fluid.Name);
        g.TextDim("Flowing water");
        string name = fluid.Name;
        if (g.InputText("Name", ref name, "Flowing water") && name.Trim().Length > 0) fluid.Name = name.Trim();
        g.Check("Enabled", fluid.Enabled, v => fluid.Enabled = v);

        if (!Playing)
        {
            bool brush = Tool == EditorTool.Terrain && _brush == BrushKind.Water;
            if (brush)
            {
                if (g.IconTextButton(IconKind.Check, "Done", 100f)) Tool = EditorTool.Select;
            }
            else if (g.IconTextButton(IconKind.Water, "Pour water", 0f, ButtonStyle.Primary))
            {
                Tool = EditorTool.Terrain;
                _brush = BrushKind.Water;
            }
            g.SameLine();
            if (g.IconTextButton(IconKind.Trash, "Delete", 0f, ButtonStyle.Danger))
            {
                SelectedSource = null;
                DeleteSelection();
                return;
            }
            if (brush) DrawWaterBrush();
        }

        // Adds up every column: not every frame
        if ((_shownVolumeAge += g.DeltaTime) > 0.25f)
        {
            _shownVolumeAge = 0f;
            _shownVolume = fluid.TotalVolume;
        }
        g.SeparatorText("Water");
        g.TextDim($"{_shownVolume:N1} m³, {(fluid.AwakeTiles == 0 ? "at rest" : "moving")}");
        if (_shownVolume > 0 && g.IconTextButton(IconKind.Trash, "Remove all water"))
        {
            fluid.Clear();
            _shownVolumeAge = 1f;
            Say($"Removed all the water of '{fluid.Name}'.");
        }

        g.SeparatorText("Sources");
        g.TextWrapped("They pour or drain while the game runs. Drag their markers with the Move tool (W).", dim: true);
        for (int i = 0; i < fluid.Sources.Count; i++)
        {
            var source = fluid.Sources[i];
            g.PushId(i);
            if (g.Selectable($"{(source.Rate < 0f ? "Drain" : "Source")} {i + 1}##source", source == SelectedSource, IconKind.Water))
            {
                SelectedSource = source;
                if (Tool is EditorTool.Select or EditorTool.Terrain or EditorTool.Scale) Tool = EditorTool.Move;
            }
            if (source == SelectedSource)
            {
                g.Check("Open", source.Enabled, v => source.Enabled = v);
                g.Drag3("Position##source", source.Position, 0.05f, v => source.Position = v);
                g.Drag("Rate (m³/s)", source.Rate, 0.01f, v => source.Rate = v, -100f, 100f);
                g.Tooltip("A garden hose is 0.0005, a stream 0.5. Below 0 it drains.");
                g.Drag("Radius (m)", source.Radius, 0.02f, v => source.Radius = MathF.Max(v, 0f), 0f, 50f);
                if (g.IconTextButton(IconKind.Trash, "Remove source"))
                {
                    fluid.Sources.RemoveAt(i--);
                    SelectedSource = null;
                }
            }
            g.PopId();
        }
        if (g.IconTextButton(IconKind.Plus, "Add source"))
        {
            var at = fluid.Position with { Y = FluidGround(fluid.Position.X, fluid.Position.Z) ?? fluid.Position.Y };
            if (fluid.TryGetSurface(at, out float surface)) at.Y = surface;
            at.Y += 1f;
            fluid.Sources.Add(SelectedSource = new FluidSource { Position = at });
            Tool = EditorTool.Move;
        }

        if (!Playing) DrawFluidBox(fluid);

        g.SeparatorText("Movement");
        g.Slider("Gravity", fluid.Gravity, 0f, 30f, v => fluid.Gravity = v, "0.0");
        g.Slider("Friction", fluid.Friction, 0f, 0.1f, v => fluid.Friction = v, "0.000");
        g.Slider("Damping", fluid.Damping, 0f, 2f, v => fluid.Damping = v);
        g.Tooltip("How fast waves die out.");
        g.Slider("Max substeps", fluid.MaxSubsteps, 1f, 16f, v => fluid.MaxSubsteps = (int)MathF.Round(v), "0");
        g.Tooltip("Deep water needs more; past this its waves run slower than they should.");
        g.Slider("Interaction", fluid.Interaction, 0f, 3f, v => fluid.Interaction = v);
        g.Tooltip("How much things that move through the water push it and make it splash.");

        g.SeparatorText("Look");
        g.Rgb("Shallow colour", fluid.ShallowColor, v => fluid.ShallowColor = v);
        g.Rgb("Deep colour", fluid.DeepColor, v => fluid.DeepColor = v);
        g.Drag3("Absorption", fluid.Absorption, 0.005f, v => fluid.Absorption = v);
        g.Slider("Depth colour rate", fluid.DepthColorRate, 0.02f, 2f, v => fluid.DepthColorRate = v);
        g.Slider("Ripple strength", fluid.RippleStrength, 0f, 2f, v => fluid.RippleStrength = v);
        g.Slider("Refraction", fluid.RefractionStrength, 0f, 0.3f, v => fluid.RefractionStrength = v, "0.000");
        g.Slider("Caustics", fluid.Caustics, 0f, 3f, v => fluid.Caustics = v);
        g.Tooltip("The net of sunlight on the ground under the water.");
        g.Slider("Sparkle", fluid.Sparkle, 0f, 3f, v => fluid.Sparkle = v);
        g.Slider("Foam", fluid.FoamAmount, 0f, 2f, v => fluid.FoamAmount = v);
    }

    private void DrawFluidBox(FluidVolume fluid)
    {
        var g = G;
        g.SeparatorText("Place and size");
        g.TextWrapped("The part of the world where water can be. What it leaves behind outside is gone.", dim: true);
        var box = BoxOf(fluid);
        float widest = FluidVolume.MaxCells * box.CellSize;
        g.Drag("Centre X", box.Position.X, 0.1f, v => { box.Position.X = v; box.Changed = true; });
        g.Drag("Centre Z", box.Position.Z, 0.1f, v => { box.Position.Z = v; box.Changed = true; });
        g.Drag("Lowest level (Y)", box.Position.Y, 0.05f, v => { box.Position.Y = v; box.Changed = true; });
        g.Tooltip("Flat ground at the bottom of the volume: put it under the terrain, below anything the water can reach.");
        g.Drag("Width (X)", box.Width, 0.1f, v => { box.Width = v; box.Changed = true; }, 1f, widest);
        g.Drag("Depth (Z)", box.Depth, 0.1f, v => { box.Depth = v; box.Changed = true; }, 1f, widest);
        g.Slider("Column size (m)", box.CellSize, 0.1f, 1f, v => { box.CellSize = v; box.Changed = true; });
        g.Tooltip("Smaller columns show finer flows, for much more work: half the size costs about eight times as much.");
        g.TextDim($"{MathF.Ceiling(box.Width / box.CellSize):N0} x {MathF.Ceiling(box.Depth / box.CellSize):N0} columns");
    }

    private void EndStroke()
    {
        _stroking = false;
        _strokeTerrain?.FinishEdit(); // rebuild collision once, not every frame
        _strokeTerrain = null;
    }

    private Terrain? ActiveTerrain() => _editingColliders
        ? CollisionPlane
        : Scene.Terrains.FirstOrDefault(t => t.Object == Selected && !t.Object.IsCollisionShape) ??
          Scene.Terrains.FirstOrDefault(t => !t.Object.IsCollisionShape);

    // ---- panel -----------------------------------------------------------------------------------

    /// <summary>Grass: the brush (works on any ground, terrain or not), how the blades look and move.</summary>
    private void DrawGrassSection()
    {
        var g = G;
        g.SeparatorText("Grass");
        bool painting = Tool == EditorTool.Terrain && _brush == BrushKind.Grass;
        if (g.IconTextButton(IconKind.Terrain, painting ? "Painting grass" : "Paint grass", 0f, painting ? ButtonStyle.Primary : ButtonStyle.Normal))
        {
            Tool = EditorTool.Terrain;
            _brush = BrushKind.Grass;
        }
        g.TextWrapped("Left-drag on any ground to grow grass up to the density below; hold Shift to remove it. " +
                      "It never grows under water, and follows the terrain when you sculpt.", dim: true);
        g.Slider("Brush radius (m)", _brushRadius, 0.5f, 40f, v => _brushRadius = v, "0.0");
        g.Slider("Density (blades/m²)", _grassDensity, 2f, 150f, v => _grassDensity = v, "0");

        if (Scene.Grass is not { } grass) return;
        g.TextDim($"{grass.Count:N0} blades");
        g.Check("Visible", grass.Enabled, v => grass.Enabled = v);
        g.Slider("Height (m)", grass.Height, 0.05f, 2f, v => grass.Height = v);
        g.Slider("Blade width (m)", grass.Width, 0.01f, 0.25f, v => grass.Width = v, "0.000");
        g.Rgb("Root colour", grass.BaseColor, v => grass.BaseColor = v);
        g.Rgb("Tip colour", grass.TipColor, v => grass.TipColor = v);
        g.Check("Use the scene's wind", grass.UseSceneWind, v => grass.UseSceneWind = v);
        if (!grass.UseSceneWind)
        {
            g.Slider("Wind strength", grass.WindStrength, 0f, 1.5f, v => grass.WindStrength = v);
            g.Slider("Wind speed", grass.WindSpeed, 0f, 6f, v => grass.WindSpeed = v);
        }
        g.Slider("Draw distance (m)", grass.MaxDistance, 10f, 300f, v => grass.MaxDistance = v, "0");
        g.Slider("Flowers", grass.Flowers, 0f, 0.2f, v => grass.Flowers = v, "0.000");
        g.Slider("Player bend radius", grass.PlayerBendRadius, 0f, 3f, v => grass.PlayerBendRadius = v);
        if (g.IconTextButton(IconKind.Trash, "Remove all grass", 0f, ButtonStyle.Danger))
        {
            grass.Clear();
            Say("Removed all the grass.");
        }
    }

    /// <summary>The terrain tools, in the Inspector: while the Terrain brush (T) is active or a terrain is selected.</summary>
    private void DrawTerrainPanel()
    {
        var g = G;
        var terrain = ActiveTerrain();
        g.Heading("Terrain");
        if (Tool == EditorTool.Terrain)
        {
            if (g.IconTextButton(IconKind.Check, "Done", 100f)) Tool = EditorTool.Select;
            g.Tooltip("Back to the Select tool (Q).");
            g.SameLine();
            g.TextDim("Left-drag in the view to use the brush.");
        }
        else if (terrain != null)
        {
            if (g.IconTextButton(IconKind.Terrain, "Sculpt and paint (T)", 0f, ButtonStyle.Primary)) Tool = EditorTool.Terrain;
        }

        if (terrain == null)
        {
            g.TextWrapped("This scene has no terrain yet. Create one, then sculpt it, paint it and grow grass on it.", dim: true);
            DrawNewTerrain();
        }
        else
        {
            g.TextDim($"{terrain.Width:0} x {terrain.Depth:0} m, {terrain.Resolution} x {terrain.Resolution} cells");
            g.SeparatorText("Brush");
            var kinds = Enum.GetValues<BrushKind>();
            float cell = (g.AvailableWidth - 2f * g.Theme.ItemSpacing) / 3f;
            for (int i = 0; i < kinds.Length; i++)
            {
                if (i % 3 != 0) g.SameLine();
                if (g.Button(kinds[i].ToString(), cell, _brush == kinds[i] ? ButtonStyle.Primary : ButtonStyle.Normal))
                    _brush = kinds[i];
            }
            if (_brush == BrushKind.Water)
            {
                DrawWaterBrush();
                return;
            }

            g.Spacing(2f);
            g.Slider("Radius (m)", _brushRadius, 0.5f, 40f, v => _brushRadius = v, "0.0");
            if (_brush == BrushKind.Texture)
            {
                DrawTextureBrush(terrain);
            }
            else if (_brush == BrushKind.Paint)
            {
                g.Slider("Paint strength", _paintStrength, 0.2f, 10f, v => _paintStrength = v, "0.0");
                g.Text("Palette");
                foreach (var (name, color) in PaintSwatches)
                {
                    DrawSwatch(name, color);
                    g.SameLine();
                }
                g.NewLine();
                g.Rgb("Colour", _paintColor, v => _paintColor = v);
            }
            else if (_brush == BrushKind.Grass)
            {
                g.TextWrapped("Grass settings are below.", dim: true);
            }
            else
            {
                g.Slider("Strength", _brushStrength, 0.2f, 30f, v => _brushStrength = v, "0.0");
                g.TextWrapped("Hold Shift to invert Raise / Lower. Flatten levels to where you click.", dim: true);
            }

            g.SeparatorText("Terrain");
            g.Drag("Height offset", terrain.Object.Position.Y, 0.05f, v =>
            {
                terrain.Object.Position = terrain.Object.Position with { Y = v };
                terrain.FinishEdit();
            });
        }

        DrawGrassSection();

        if (terrain != null && g.CollapsingHeader("Replace with a new terrain", defaultOpen: false)) DrawNewTerrain();
    }

    private void DrawNewTerrain()
    {
        var g = G;
        g.SeparatorText("New terrain");
        g.Drag("Size (m)", _newTerrainSize, 1f, v => _newTerrainSize = v, 10f, 1000f);
        int resolution = _newTerrainResolution;
        if (g.SliderInt("Resolution", ref resolution, 32, 384)) _newTerrainResolution = resolution;
        g.TextDim($"{(_newTerrainResolution + 1) * (_newTerrainResolution + 1):N0} vertices");
        if (g.IconTextButton(IconKind.Terrain, Scene.Terrains.Count > 0 ? "Replace terrain" : "Create terrain", 0f, ButtonStyle.Primary))
            CreateTerrain();
    }

    /// <summary>A new flat terrain (replacing the scene's old one), selected and ready for the brush.</summary>
    private void CreateTerrain()
    {
        foreach (var old in Scene.Terrains.Where(t => !t.Object.IsCollisionShape).ToList())
        {
            Scene.Remove(old);
            DisposeDeleted(old);
        }
        var fresh = new Terrain(_newTerrainSize, _newTerrainSize, _newTerrainResolution) { Object = { Name = "Terrain" } };
        Scene.Add(fresh);
        Selected = fresh.Object;
        Tool = EditorTool.Terrain;
        Say($"Created a {_newTerrainSize:0} m terrain: left-drag in the view to sculpt it (brushes in the Inspector).");
    }

    private void DrawSwatch(string name, Color4 color)
    {
        var g = G;
        if (g.ColorSwatch(name, color, 38f, 24f, _paintColor == color)) _paintColor = color;
        g.Tooltip(name);
    }
}
