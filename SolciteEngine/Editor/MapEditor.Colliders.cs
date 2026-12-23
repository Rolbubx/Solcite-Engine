using SolciteEngine.Core;
using SolciteEngine.Gui;
using OpenTK.Mathematics;

namespace SolciteEngine.Editor;

/// <summary>
/// "Use your collisions": the scene's geometry stops being solid and the game collides with what is drawn here instead,
/// a plane that is sculpted like a terrain plus any shapes added to it. Edited in the Albedo view; invisible in the game.
/// </summary>
public sealed partial class MapEditor
{
    private bool _editingColliders;
    private DebugView _viewBeforeColliders;

    private static readonly Color4 ColliderColor = new(0.1f, 0.95f, 0.85f, 1f);

    private Terrain? CollisionPlane => Scene.Terrains.FirstOrDefault(t => t.Object.IsCollisionShape);

    private bool HasCollisionShapes => Scene.Traverse().Any(o => o.IsCollisionShape);

    /// <summary>The "Collisions" part of the editor settings.</summary>
    private void DrawCollisionSetting()
    {
        var g = G;
        g.SeparatorText("Collisions (this scene)");
        bool use = Scene.CustomCollisions;
        if (g.Checkbox("Use your collisions", ref use))
        {
            if (use) EnterColliderEditing();
            else
            {
                LeaveColliderEditing();
                Scene.CustomCollisions = false;
                Say("The scene's own geometry is solid again. Your collision shapes are kept for later.");
            }
        }
        g.TextWrapped("Only the plane and shapes you make are solid in the game. Objects with a Rigidbody, or ticked 'Keep with your collisions', stay solid too.", dim: true);
        if (Scene.CustomCollisions && !_editingColliders && g.Button("Edit collisions", 0f, ButtonStyle.Primary)) EnterColliderEditing();
    }

    private void EnterColliderEditing()
    {
        if (Playing)
        {
            Say("Stop playing before editing collisions.", error: true);
            return;
        }
        Scene.CustomCollisions = true;
        if (!_editingColliders) _viewBeforeColliders = _window.Renderer.View;
        _editingColliders = true;
        _window.Renderer.View = DebugView.Albedo;
        Scene.ShowCollisionShapes = true;
        Tool = EditorTool.Select;
        if (!HasCollisionShapes) CreateCollisionPlane();
        else Selected = CollisionPlane?.Object;
        _rightTab = RightInspector;
        Say("Editing your collisions: sculpt the plane and add shapes (Inspector). Press Done when finished, then Compile to keep them.");
    }

    private void LeaveColliderEditing()
    {
        if (!_editingColliders) return;
        _editingColliders = false;
        if (_stroking) EndStroke();
        _window.Renderer.View = _viewBeforeColliders;
        Scene.ShowCollisionShapes = false;
        Tool = EditorTool.Select;
        if (Selected is { IsCollisionShape: true }) Selected = null;
    }

    /// <summary>A flat plane under the scene, at the height of the ground below the camera.</summary>
    private void CreateCollisionPlane()
    {
        var solid = Scene.Traverse().Where(o => !o.EditorOnly && !o.IsCollisionShape && o.Visible && o.OwnCollision != CollisionMode.None).ToList();
        Vector3 min = new(-20f, 0f, -20f), max = new(20f, 0f, 20f);
        foreach (var obj in solid)
        {
            min = Vector3.ComponentMin(min, obj.Bounds.Min);
            max = Vector3.ComponentMax(max, obj.Bounds.Max);
        }
        float size = Math.Clamp(MathF.Max(max.X - min.X, max.Z - min.Z), 40f, 400f);

        var eye = _window.Camera.Position;
        float height = Scene.Raycast(eye, -Vector3.UnitY, out float distance) != null ? eye.Y - distance : 0f;

        var plane = new Terrain(size, size, Math.Clamp((int)size, 32, 200), 0f)
        {
            Object = { Name = "Collision plane", IsCollisionShape = true, Wireframe = true, CastShadow = false },
        };
        plane.Object.Position = new Vector3((min.X + max.X) * 0.5f, height, (min.Z + max.Z) * 0.5f);
        plane.Paint(plane.Object.Position, size * 2f, ColliderColor, 1000f, 1f);
        plane.Apply();
        plane.FinishEdit();
        Scene.Add(plane);
        Selected = plane.Object;
    }

    private void MakeCollisionShape(GameObject obj)
    {
        obj.IsCollisionShape = true;
        obj.Wireframe = true;
        obj.CastShadow = false;
        obj.Material.Color = ColliderColor;
    }

    /// <summary>Selects the nearest collision shape under the mouse (never the scene's geometry) and lets it be dragged.</summary>
    private void PickCollisionShape(Ray ray)
    {
        GameObject? nearest = null;
        float best = float.MaxValue;
        foreach (var obj in Scene.Traverse())
            if (obj.IsCollisionShape && obj.Raycast(ray, out float t) && t < best)
            {
                best = t;
                nearest = obj;
            }
        Selected = nearest;
        if (nearest != null && nearest != CollisionPlane?.Object && Tool is EditorTool.Select or EditorTool.Move)
        {
            _pressRay = ray;
            _pressMouse = _window.MousePosition;
            _freeDragPending = true;
        }
    }

    private void DrawColliderPanel()
    {
        var g = G;
        g.Heading("Your collisions");
        if (g.IconTextButton(IconKind.Check, "Done", 100f, ButtonStyle.Primary))
        {
            LeaveColliderEditing();
            return;
        }
        g.TextWrapped("Teal wireframe = solid in the game, and invisible there.", dim: true);

        g.SeparatorText("Plane");
        var plane = CollisionPlane;
        if (plane == null)
        {
            if (g.Button("Create plane", 0f, ButtonStyle.Primary)) CreateCollisionPlane();
        }
        else
        {
            bool sculpting = Tool == EditorTool.Terrain;
            if (g.Button(sculpting ? "Sculpting (click to stop)" : "Sculpt the plane", 0f, sculpting ? ButtonStyle.Primary : ButtonStyle.Normal))
            {
                Tool = sculpting ? EditorTool.Select : EditorTool.Terrain;
                if (_brush is BrushKind.Paint or BrushKind.Grass) _brush = BrushKind.Raise;
            }
            if (Tool == EditorTool.Terrain)
            {
                foreach (var kind in new[] { BrushKind.Raise, BrushKind.Lower, BrushKind.Smooth, BrushKind.Flatten })
                    if (g.Button(kind.ToString(), 0f, _brush == kind ? ButtonStyle.Primary : ButtonStyle.Normal)) _brush = kind;
                g.Slider("Radius (m)", _brushRadius, 0.5f, 40f, v => _brushRadius = v, "0.0");
                g.Slider("Strength", _brushStrength, 0.2f, 30f, v => _brushStrength = v, "0.0");
                g.TextWrapped("Left-drag on the plane. Shift inverts Raise / Lower.", dim: true);
            }
            g.Drag("Height", plane.Object.Position.Y, 0.05f, v =>
            {
                plane.Object.Position = plane.Object.Position with { Y = v };
                plane.FinishEdit();
            });
            if (g.IconTextButton(IconKind.Trash, "Delete plane", 0f, ButtonStyle.Danger))
            {
                Tool = EditorTool.Select;
                Selected = null;
                Scene.Remove(plane);
                DisposeDeleted(plane);
                return;
            }
        }

        g.SeparatorText("Add a shape");
        foreach (var item in Primitives.Where(i => i.Kind == "primitive"))
            if (g.Button(item.Name, 0f))
            {
                Tool = EditorTool.Select;
                Spawn(item, GroundPointInFront(8f));
            }

        if (Selected is { IsCollisionShape: true } shape && shape != plane?.Object)
        {
            g.SeparatorText("Selected shape");
            g.TextWrapped("Move, rotate and scale it with the gizmo. Del removes it.", dim: true);
            _window.DebugUI.DrawInspector();
        }
    }
}
