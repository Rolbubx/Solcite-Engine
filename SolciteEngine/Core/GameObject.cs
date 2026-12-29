using SolciteEngine.Scripting;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>A model (or mesh) placed in the world, with a transform, material and optional behaviour.</summary>
public sealed class GameObject
{
    private readonly List<GameObject> _children = new();
    private Model _model;

    // ---- construction ----------------------------------------------------------------------------

    public GameObject(Model model, float x, float y, float z) : this(model, new Vector3(x, y, z)) { }

    public GameObject(Model model) : this(model, Vector3.Zero) { }

    public GameObject(Model model, Vector3 position)
    {
        _model = model;
        model.Retain();
        Transform.Position = position;
    }

    /// <summary>Wraps the mesh in a model owned by this object (the mesh is freed on <see cref="Destroy"/>).</summary>
    public GameObject(Mesh mesh, float x, float y, float z) : this(Model.FromMesh(mesh), new Vector3(x, y, z)) { }

    public GameObject(Mesh mesh, Vector3 position) : this(Model.FromMesh(mesh), position) { }

    public GameObject(Mesh mesh) : this(Model.FromMesh(mesh), Vector3.Zero) { }

    // ---- identity --------------------------------------------------------------------------------

    public Guid Id { get; } = Guid.NewGuid();
    [SolExport]
    public string Name { get; set; } = "GameObject";
    [SolExport]
    public string Tag { get; set; } = "";

    /// <summary>The prefab this object was made from (see <see cref="Prefab"/>), or null. Kept by <see cref="Clone"/>.</summary>
    public string? PrefabName { get; set; }

    /// <summary>A disabled object is neither updated nor drawn (nor are its children).</summary>
    [SolExport]
    public bool Enabled { get; set; } = true;

    /// <summary>Hides this object only; children are still drawn.</summary>
    [SolExport]
    public bool Visible { get; set; } = true;

    public bool IsDestroyed { get; private set; }

    /// <summary>Belongs to the editor (gizmos, brush ring): not listed in the hierarchy, not pickable, not saved in the map.</summary>
    public bool EditorOnly { get; set; }

    /// <summary>Drawn last with the depth test off, so it always shows on top (gizmos). Never casts shadows or reflects.</summary>
    public bool Overlay { get; set; }
    public Scene? Scene { get; internal set; }
    public GameObject? Parent { get; private set; }
    public IReadOnlyList<GameObject> Children => _children;
    public Model Model => _model;

    /// <summary>The model file the scene asks for when it could not be loaded, and what is drawn instead, so that Save keeps it.</summary>
    internal (Model Placeholder, string Path)? MissingModel { get; set; }

    /// <summary>Behaviour hook: called every frame with the object and the frame time.</summary>
    public Action<GameObject, float>? OnUpdate { get; set; }

    private readonly List<Script> _scripts = new();

    /// <summary>Behaviours attached to this object (see <see cref="Script"/>).</summary>
    public IReadOnlyList<Script> Scripts => _scripts;

    /// <summary>Attaches a new script of type <typeparamref name="T"/> and returns it so fields can be set.</summary>
    public T AddScript<T>() where T : Script, new() => AddScript(new T());

    public T AddScript<T>(T script) where T : Script
    {
        script.Self = this;
        _scripts.Add(script);
        if (script is Scripting.Animator animator) animator.HoldShapes();   // also while editing, when scripts do not run
        return script;
    }

    /// <summary>Attaches a script created from its type (used by the editor and generated maps).</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "SolciteEngine is a trimmer root (SolciteEngine.csproj), so every script keeps its constructor.")]
    public Script AddScript(Type type)
    {
        if (!typeof(Script).IsAssignableFrom(type) || type.IsAbstract)
            throw new ArgumentException($"{type.Name} is not a script type.", nameof(type));
        return AddScript((Script)Activator.CreateInstance(type)!);
    }

    public T? GetScript<T>() where T : Script => _scripts.OfType<T>().FirstOrDefault();

    public void RemoveScript(Script script)
    {
        if (!_scripts.Remove(script)) return;
        if (script.Started) script.OnDestroy();
        if (script is Scripting.Animator) _pose?.ClearBlendShapes();
    }

    /// <summary>Puts <paramref name="fresh"/> in the place of <paramref name="old"/> (the order of the scripts is the order they run in).</summary>
    internal void ReplaceScript(Script old, Script fresh)
    {
        int index = _scripts.IndexOf(old);
        RemoveScript(old);
        AddScript(fresh);
        if (index < 0) return;
        _scripts.RemoveAt(_scripts.Count - 1);
        _scripts.Insert(index, fresh);
    }

    /// <summary>Called once when a key goes down (any key, automatically). Null = ignore.</summary>
    public KeyCallback? OnKeyDown { get; set; }

    /// <summary>Called every frame for each key that is held down. Null = ignore.</summary>
    public KeyCallback? OnKeyHeld { get; set; }

    /// <summary>Called when a key is released. Null = ignore.</summary>
    public KeyCallback? OnKeyUp { get; set; }

    // ---- transform -------------------------------------------------------------------------------

    public Transform Transform { get; } = new();

    public Vector3 Position
    {
        get => Transform.Position;
        set => Transform.Position = value;
    }

    public float X { get => Transform.Position.X; set => Transform.Position = Transform.Position with { X = value }; }
    public float Y { get => Transform.Position.Y; set => Transform.Position = Transform.Position with { Y = value }; }
    public float Z { get => Transform.Position.Z; set => Transform.Position = Transform.Position with { Z = value }; }

    public Quaternion Rotation
    {
        get => Transform.Rotation;
        set => Transform.Rotation = value;
    }

    /// <summary>Rotation as Euler angles in degrees.</summary>
    [SolExport]
    public Vector3 EulerAngles
    {
        get => Transform.EulerAngles;
        set => Transform.EulerAngles = value;
    }

    [SolExport]
    public Vector3 Scale
    {
        get => Transform.Scale;
        set => Transform.Scale = value;
    }

    /// <summary>Sets/gets the scale as a single number (getter returns the largest axis).</summary>
    public float UniformScale
    {
        get => MathF.Max(Scale.X, MathF.Max(Scale.Y, Scale.Z));
        set => Transform.Scale = new Vector3(value);
    }

    [SolExport]
    public Vector3 Forward => Transform.Forward;
    [SolExport]
    public Vector3 Right => Transform.Right;
    [SolExport]
    public Vector3 Up => Transform.Up;

    [SolExport]
    public Vector3 WorldPosition => Transform.WorldPosition;

    // ---- appearance ------------------------------------------------------------------------------

    public Material Material { get; private set; } = new();

    [SolExport]
    public Color4 Color
    {
        get => Material.Color;
        set => Material.Color = value;
    }

    [SolExport]
    public float Opacity
    {
        get => Material.Opacity;
        set => Material.Opacity = value;
    }

    public float Shininess
    {
        get => Material.Shininess;
        set => Material.Shininess = value;
    }

    public bool Unlit
    {
        get => Material.Unlit;
        set => Material.Unlit = value;
    }

    [SolExport]
    public bool CastShadow { get; set; } = true;
    public bool ReceiveShadow { get; set; } = true;

    /// <summary>Lets <see cref="Scripting.Decal"/>s show on this object (untick it for characters and things that move through them).</summary>
    public bool ReceiveDecals { get; set; } = true;

    /// <summary>Which of this frame's decals touch this object (bit i = decal i of the renderer's list); set by the renderer.</summary>
    internal Vector2i DecalMask;

    /// <summary>
    /// Shows this object in the screen-space reflections of reflective surfaces (see <see cref="Material.Reflection"/>).
    /// Off by default: tick it on the objects that should be mirrored.
    /// </summary>
    public bool CastReflection { get; set; }
    public bool Wireframe { get; set; }
    public bool CullFace { get; set; } = true;

    /// <summary>How solid this object is for <see cref="Scene.MoveAndSlide"/> (default: exact triangle mesh).</summary>
    [SolExport]
    public CollisionMode Collision
    {
        // With the scene's own collisions on, a running game ignores the geometry: only the collision shapes are solid
        // (and whatever moves by physics or is marked to keep its collision). While editing, the object's own value shows.
        get => Scene is { CustomCollisions: true, Simulate: true } && !IsCollisionShape && !KeepCollision && GetScript<Scripting.Rigidbody>() == null
            ? CollisionMode.None
            : _collision;
        set => _collision = value;
    }

    private CollisionMode _collision = CollisionMode.Mesh;

    /// <summary>The value set on this object, whether or not <see cref="Scene.CustomCollisions"/> overrides it.</summary>
    public CollisionMode OwnCollision => _collision;

    /// <summary>A shape made for <see cref="Scene.CustomCollisions"/>: solid, and only drawn while the editor is editing collisions.</summary>
    public bool IsCollisionShape { get; set; }

    /// <summary>Stays solid when the scene uses its own collision shapes (for example a car).</summary>
    public bool KeepCollision { get; set; }

    internal bool HiddenShape => IsCollisionShape && Scene is not { ShowCollisionShapes: true };

    /// <summary>
    /// Called when this object, or something it moved with <see cref="MoveAndSlide"/>, touches another solid object:
    /// (self, other, contact normal pointing away from <c>other</c>). Null = ignore.
    /// </summary>
    public Action<GameObject, GameObject, Vector3>? OnCollision { get; set; }

    /// <summary>
    /// How much this object's surface may be off, in model units, without it showing in this frame's view (the renderer
    /// sets it; 0 = draw every triangle).
    /// </summary>
    internal float LodError { get; set; }

    private ClusterCut?[]? _cuts;       // one per part, reused from frame to frame
    private bool[]? _clustered;         // which parts draw their cut this frame

    /// <summary>The clusters part <paramref name="part"/> draws this frame, or null when it draws a whole level.</summary>
    internal ClusterCut? Cut(int part) => _clustered != null && part < _clustered.Length && _clustered[part] ? _cuts![part] : null;

    internal bool HasCuts { get; private set; }

    /// <summary>Set by the renderer: this frame the clusters are picked on the GPU (<see cref="ClusterCuller"/>).</summary>
    internal bool ClustersOnGpu { get; set; }

    /// <summary>
    /// Set by the renderer with <see cref="ClustersOnGpu"/>: the software rasterizer is on. It only takes clusters, so a
    /// whole level is then drawn just where going through all of the mesh's clusters would cost more than its triangles.
    /// </summary>
    internal bool PreferClusters { get; set; }

    /// <summary>True when the mesh is drawn by clusters the GPU picks: it is too close for any whole level.</summary>
    internal bool UsesGpuClusters(Mesh mesh) =>
        ClustersOnGpu && mesh.Clusters is { } lod && (mesh.LodFor(LodError) is var level && level == 0 ||
        PreferClusters && mesh.TriangleCount(level) > lod.Clusters.Length);

    /// <summary>True when any part is drawn by clusters the GPU picks.</summary>
    internal bool HasGpuClusters => ClustersOnGpu && _model.Parts.Any(p => UsesGpuClusters(p.Mesh));

    internal void ClearCuts()
    {
        HasCuts = false;
        ClustersOnGpu = false;
        if (_clustered != null) Array.Clear(_clustered);
    }

    /// <summary>
    /// Picks clusters for the parts too close for any whole level: parts of them may still be far enough to be coarser,
    /// and parts may be out of view. <paramref name="allowed"/> is the error allowed per unit of distance.
    /// </summary>
    /// <param name="cones">Back faces may be left out of the camera's view (no vertex snapping).</param>
    internal void SelectClusters(Vector3 eye, float allowed, Frustum? frustum, bool cones = false)
    {
        var parts = _model.Parts;
        Matrix4 world = default;
        Vector3 localEye = default;
        float scale = 0f;
        bool facing = false;
        for (int i = 0; i < parts.Count; i++)
        {
            var mesh = parts[i].Mesh;
            if (mesh.Clusters == null || mesh.LodFor(LodError) != 0) continue;
            if (!HasCuts)
            {
                world = Transform.WorldMatrix;
                if (MathF.Abs(world.Determinant) < 1e-12f) return;
                localEye = Vector3.TransformPosition(eye, Matrix4.Invert(world));
                var s = world.ExtractScale();
                scale = MathF.Max(MathF.Abs(s.X), MathF.Max(MathF.Abs(s.Y), MathF.Abs(s.Z)));
                HasCuts = true;
                facing = cones && CullFace && Material.CustomShader.Length == 0 && world.Determinant > 0f;
            }
            if (_cuts == null || _cuts.Length != parts.Count) (_cuts, _clustered) = (new ClusterCut?[parts.Count], new bool[parts.Count]);
            _clustered![i] = true;
            mesh.UpdateCut(_cuts[i] ??= new ClusterCut(), localEye, allowed, (center, radius) =>
            {
                if (frustum is not { } view) return true;
                var middle = Vector3.TransformPosition(center, world);
                var reach = new Vector3(radius * scale);
                return view.Intersects(new Aabb(middle - reach, middle + reach));
            }, facing);
        }
    }

    private void DrawPart(int part, Mesh mesh, Shader shader, in Matrix4 world, bool inViewOnly = false, bool solid = false)
    {
        var culler = ClusterCuller.Current;
        if (UsesGpuClusters(mesh) && culler != null && culler.Draw(mesh, world, shader, solid)) return;
        if (culler is { ClustersOnly: true }) return;   // every other part is drawn already
        if (Cut(part) is { } cut) mesh.Draw(cut.For(inViewOnly));
        else mesh.Draw(mesh.LodFor(LodError));
    }

    /// <summary>The terrain this object is the ground of, whose textures it is drawn with; null for any other object.</summary>
    internal Terrain? PaintedBy { get; set; }

    public bool IsTransparent => Material.IsTransparent || _model.Parts.Any(p => p.Material.IsTransparent);

    // ---- bounds ----------------------------------------------------------------------------------

    /// <summary>World-space AABB of the model under the current transform.</summary>
    public Aabb Bounds => _model.AnimatedBounds.Transformed(Transform.WorldMatrix);

    /// <summary>The model's triangles as they stand now, bones and blend shapes included (the wind left out), in its own space.</summary>
    internal TriangleBvh SolidMesh => Pose is { } pose ? pose.Solid.Tree : _model.GetMeshBvh();

    /// <summary>A box in the world around <see cref="SolidMesh"/>, wherever the animation takes it.</summary>
    internal Aabb SolidBounds => Pose is { } pose ? pose.Solid.Bounds.Transformed(Transform.WorldMatrix) : Bounds;

    /// <summary>A box in the world around the object's collider.</summary>
    internal Aabb ColliderBounds => Collision == CollisionMode.Mesh ? SolidBounds : Bounds;

    public BoundingSphere BoundingSphere
    {
        get
        {
            var world = Transform.WorldMatrix;
            var center = Vector3.TransformPosition(_model.AnimatedBounds.Center, world);
            var s = world.ExtractScale();
            float maxScale = MathF.Max(MathF.Abs(s.X), MathF.Max(MathF.Abs(s.Y), MathF.Abs(s.Z)));
            return new BoundingSphere(center, _model.AnimatedBounds.Extents.Length * maxScale);
        }
    }

    // ---- transform helpers -----------------------------------------------------------------------

    public void SetPosition(float x, float y, float z) => Transform.Position = new Vector3(x, y, z);
    public void Translate(float dx, float dy, float dz) => Transform.Position += new Vector3(dx, dy, dz);
    public void Translate(Vector3 delta) => Transform.Position += delta;

    public void Rotate(Vector3 axis, float degrees) => Transform.Rotate(axis, degrees);
    public void RotateX(float degrees) => Transform.Rotate(Vector3.UnitX, degrees);
    public void RotateY(float degrees) => Transform.Rotate(Vector3.UnitY, degrees);
    public void RotateZ(float degrees) => Transform.Rotate(Vector3.UnitZ, degrees);

    public void SetScale(float uniform) => Transform.Scale = new Vector3(uniform);
    public void SetScale(float x, float y, float z) => Transform.Scale = new Vector3(x, y, z);

    [SolExport("look_at")]
    public void LookAt(Vector3 target) => Transform.LookAt(target);
    [SolExport("look_at_object")]
    public void LookAt(GameObject target) => Transform.LookAt(target.WorldPosition);

    [SolExport]
    public float DistanceTo(GameObject other) => (WorldPosition - other.WorldPosition).Length;

    [SolExport]
    public bool Intersects(GameObject other) => Bounds.Intersects(other.Bounds);

    // ---- material helpers ------------------------------------------------------------------------

    /// <summary>Loads (and caches) a diffuse texture. Relative paths resolve next to the executable.</summary>
    /// <summary>Draws this object with a custom shader (a .shader file, see <see cref="ShaderLibrary"/>); "" goes back to the normal look.</summary>
    [SolExport]
    public void SetShader(string name) => Material.CustomShader = name;

    /// <summary>Changes a parameter of this object's custom shader, e.g. <c>obj.SetShaderParam("Speed", 3f)</c> or a colour <c>("Tint", 1f, 0f, 0f)</c>.</summary>
    public void SetShaderParam(string name, float x, float y = 0f, float z = 0f) => Material.SetShaderParam(name, x, y, z);

    /// <summary>Gives a <c>texture</c> parameter of this object's custom shader an image, e.g. <c>obj.SetShaderTexture("Mask", "Assets/Textures/mask.png")</c>.</summary>
    public void SetShaderTexture(string name, string path) => Material.SetShaderTexture(name, path);

    [SolExport]
    public void SetTexture(string path) => Material.DiffuseMap = ModelCache.GetTexture(path);

    public void SetTexture(Texture texture) => Material.DiffuseMap = texture;

    public void SetMaterial(Material material) => Material = material;

    public void SetColor(float r, float g, float b, float a = 1f) => Material.Color = new Color4(r, g, b, a);
    public void SetColor(Color4 color) => Material.Color = color;

    // ---- hierarchy -------------------------------------------------------------------------------

    public void AddChild(GameObject child)
    {
        if (child == this || child.IsAncestorOf(this))
            throw new InvalidOperationException("A GameObject cannot be parented to itself or its descendant.");

        child.Parent?.RemoveChild(child);
        child.Scene?.RemoveRoot(child);
        child.Parent = this;
        child.Transform.Parent = Transform;
        Scene.SetScene(child, Scene);
        _children.Add(child);
    }

    /// <summary>
    /// Moves this object under <paramref name="newParent"/> (null = back to the scene's top level) without moving it in
    /// the world: from then on it moves, turns and scales with its parent.
    /// </summary>
    [SolExport]
    public void SetParent(GameObject? newParent)
    {
        if (newParent == Parent) return;
        var world = Transform.WorldMatrix;
        var scene = Scene ?? newParent?.Scene;
        if (newParent == null)
        {
            Parent!.RemoveChild(this);
            scene?.Add(this);
        }
        else newParent.AddChild(this);

        var local = newParent == null ? world : world * Matrix4.Invert(newParent.Transform.WorldMatrix);
        Position = local.ExtractTranslation();
        Rotation = local.ExtractRotation();
        Scale = local.ExtractScale();
    }

    /// <summary>True if <paramref name="other"/> is this object or one of its children (at any depth).</summary>
    public bool Contains(GameObject other)
    {
        for (var p = other; p != null; p = p.Parent)
            if (p == this) return true;
        return false;
    }

    public void RemoveChild(GameObject child)
    {
        if (!_children.Remove(child)) return;
        child.Parent = null;
        child.Transform.Parent = null;
        Scene.SetScene(child, null);
    }

    private bool IsAncestorOf(GameObject other)
    {
        for (var p = other.Parent; p != null; p = p.Parent)
            if (p == this) return true;
        return false;
    }

    /// <summary>Copy sharing the model; children are cloned too. The clone is not added to any scene.</summary>
    public GameObject Clone()
    {
        var copy = new GameObject(_model, Transform.Position)
        {
            Name = Name + " (Clone)",
            Tag = Tag,
            PrefabName = PrefabName,
            Enabled = Enabled,
            Visible = Visible,
            CastShadow = CastShadow,
            ReceiveShadow = ReceiveShadow,
            ReceiveDecals = ReceiveDecals,
            CastReflection = CastReflection,
            Wireframe = Wireframe,
            CullFace = CullFace,
            OnUpdate = OnUpdate,
            OnKeyDown = OnKeyDown,
            OnKeyHeld = OnKeyHeld,
            OnKeyUp = OnKeyUp,
            Collision = OwnCollision,
            IsCollisionShape = IsCollisionShape,
            KeepCollision = KeepCollision,
            OnCollision = OnCollision,
        };
        copy.MissingModel = MissingModel;
        copy.Transform.Rotation = Transform.Rotation;
        copy.Transform.Scale = Transform.Scale;
        copy.Material = Material.Clone();
        copy.Foliage = Foliage?.Clone();
        foreach (var script in _scripts)
        {
            var copyScript = copy.AddScript(script.GetType());
            ParameterAccess.CopyValues(script, copyScript);
            copyScript.UnknownValues = script.UnknownValues;
        }
        foreach (var child in _children) copy.AddChild(child.Clone());
        return copy;
    }

    /// <summary>
    /// Moves this object like a sphere of <paramref name="radius"/> (centred on its position, plus
    /// <paramref name="offset"/>) by <paramref name="delta"/>, sliding along solid objects in the scene instead of
    /// passing through them. Fires <see cref="OnCollision"/> on both sides of every contact. Gravity is yours to add:
    /// <c>self.MoveAndSlide(velocity * dt, 0.4f)</c>, and check <see cref="MoveResult.Grounded"/> before jumping.
    /// For a standing capsule put the sphere in its feet: <c>offset = new Vector3(0, radius - height / 2, 0)</c>.
    /// </summary>
    public MoveResult MoveAndSlide(Vector3 delta, float radius, Vector3 offset = default)
    {
        var start = WorldPosition + offset;
        if (Scene == null)
        {
            Translate(delta);
            return new MoveResult(start + delta, false, false, Vector3.UnitY, null);
        }

        var contacts = new List<(GameObject other, Vector3 normal)>();
        var result = Scene.MoveAndSlide(start, delta, radius, this, (other, normal) => contacts.Add((other, normal)));

        var position = result.Position - offset;
        Transform.Position = Parent == null
            ? position
            : Vector3.TransformPosition(position, Matrix4.Invert(Parent.Transform.WorldMatrix));

        foreach (var (other, normal) in contacts)
        {
            OnCollision?.Invoke(this, other, normal);
            foreach (var script in _scripts.ToArray()) if (script.Enabled) script.OnCollision(other, normal);
            other.OnCollision?.Invoke(other, this, -normal);
            foreach (var script in other._scripts.ToArray()) if (script.Enabled) script.OnCollision(this, -normal);
        }
        return result;
    }

    internal KeyCallback? GetKeyCallback(KeyAction action) => action switch
    {
        KeyAction.Down => OnKeyDown,
        KeyAction.Held => OnKeyHeld,
        _ => OnKeyUp,
    };

    /// <summary>Removes the object (and its children) from the scene and releases the model reference.</summary>
    public void Destroy()
    {
        if (IsDestroyed) return;
        IsDestroyed = true;
        foreach (var script in _scripts.ToArray()) if (script.Started) script.OnDestroy();

        foreach (var child in _children.ToArray()) child.Destroy();
        _children.Clear();

        Parent?.RemoveChild(this);
        Scene?.RemoveRoot(this);
        Scene = null;
        _pose?.Release();
        _model.Release();
    }

    // ---- update / draw ---------------------------------------------------------------------------

    public void Update(float deltaTime)
    {
        if (!Enabled || IsDestroyed) return;
        if (Scene is { Simulate: false }) return; // the editor pauses the world while you edit it

        OnUpdate?.Invoke(this, deltaTime);
        RunScripts(deltaTime);

        if (_children.Count == 0) return;
        foreach (var child in _children.ToArray()) child.Update(deltaTime);
    }

    /// <summary>Calls <see cref="Script.OnFixedUpdate"/> on this object and its children (the physics world does this before each step).</summary>
    internal void RunFixedUpdate(float fixedDeltaTime)
    {
        if (!Enabled || IsDestroyed) return;
        if (_scripts.Count > 0)
        {
            foreach (var script in _scripts.ToArray())
            {
                if (IsDestroyed) return;
                if (!script.Enabled || !script.Started) continue;
                long started = ScriptTimes.Start();
                try
                {
                    script.OnFixedUpdate(fixedDeltaTime);
                }
                catch (Exception e)
                {
                    script.Enabled = false;
                    Log.Error($"Script {script.GetType().Name} on '{Name}' failed and was disabled: {e.Message}");
                    Console.Error.WriteLine(e.StackTrace);   // where, for the log and the crash report
                }
                finally { ScriptTimes.Stop(script, started); }
            }
        }
        if (_children.Count == 0) return;
        foreach (var child in _children.ToArray()) child.RunFixedUpdate(fixedDeltaTime);
    }

    /// <summary>Calls <see cref="Script.OnLateUpdate"/> once every object has updated (the scene does this each frame).</summary>
    public void LateUpdate(float deltaTime)
    {
        if (!Enabled || IsDestroyed) return;
        if (Scene is { Simulate: false }) return;

        _pose?.ClearReach();   // the inverse kinematics below starts again from the animation
        foreach (var script in _scripts.ToArray())
        {
            if (IsDestroyed) return;
            if (!script.Enabled || !script.Started) continue;
            long started = ScriptTimes.Start();
            try
            {
                script.OnLateUpdate(deltaTime);
            }
            catch (Exception e)
            {
                script.Enabled = false;
                Log.Error($"Script {script.GetType().Name} on '{Name}' failed and was disabled: {e.Message}");
                Console.Error.WriteLine(e.StackTrace);   // where, for the log and the crash report
            }
            finally { ScriptTimes.Stop(script, started); }
        }
        _pose?.Update();

        if (_children.Count == 0) return;
        foreach (var child in _children.ToArray()) child.LateUpdate(deltaTime);
    }

    private void RunScripts(float deltaTime)
    {
        if (_scripts.Count == 0) return;
        foreach (var script in _scripts.ToArray())
        {
            if (IsDestroyed) return;
            if (!script.Enabled) continue;
            long started = ScriptTimes.Start();
            try
            {
                if (!script.Started)
                {
                    script.Started = true;
                    script.OnStart();
                }
                script.OnUpdate(deltaTime);
            }
            catch (Exception e)
            {
                script.Enabled = false; // do not repeat the error every frame
                Log.Error($"Script {script.GetType().Name} on '{Name}' failed and was disabled: {e.Message}");
                Console.Error.WriteLine(e.StackTrace);   // where, for the log and the crash report
            }
            finally { ScriptTimes.Stop(script, started); }
        }
    }

    /// <summary>True if a key callback or any script wants key events of this kind.</summary>
    internal bool HasKeyHandler(KeyAction action)
    {
        if (GetKeyCallback(action) != null) return true;
        foreach (var script in _scripts)
            if (script.Enabled && script.Handles(action)) return true;
        return false;
    }

    internal void RaiseKey(KeyAction action, OpenTK.Windowing.GraphicsLibraryFramework.Keys key, Vector3 mouseWorld,
        Vector3 cameraPosition, float deltaTime)
    {
        GetKeyCallback(action)?.Invoke(key, mouseWorld, cameraPosition, WorldPosition, this, deltaTime);
        foreach (var script in _scripts.ToArray())
        {
            if (!script.Enabled || !script.Handles(action)) continue;
            try
            {
                script.RaiseKey(action, key, mouseWorld, cameraPosition);
            }
            catch (Exception e)
            {
                script.Enabled = false;
                Log.Error($"Script {script.GetType().Name} on '{Name}' failed and was disabled: {e.Message}");
                Console.Error.WriteLine(e.StackTrace);   // where, for the log and the crash report
            }
        }
    }

    /// <summary>True for a puddle or decal marker: the surfaces it touches show it, the object itself is not drawn.</summary>
    internal bool IsPuddle => GetScript<Scripting.Puddle>() != null || GetScript<Scripting.Decal>() != null ||
                              GetScript<Scripting.ParticleSystem>() is { HideObject: true };

    /// <summary>Draws with the lit shader; frame uniforms (camera, lights) must already be set.</summary>
    public void Draw(Camera camera, Shader shader, bool forceWireframe = false) => Draw(camera, shader, forceWireframe, false);

    /// <param name="inViewOnly">The camera's own view: clusters outside it can be left out.</param>
    /// <param name="depthOnly">For the depth prepass: the same draws, with a program that writes no colour.</param>
    internal void Draw(Camera camera, Shader shader, bool forceWireframe, bool inViewOnly, bool doubleSided = false, bool depthOnly = false)
    {
        if (!Visible || !Enabled || IsDestroyed || HiddenShape) return;
        if (IsPuddle && !forceWireframe) return;   // the selection outline still draws

        var world = Transform.WorldMatrix;
        shader.SetMatrix4("uModel", world);
        if (!depthOnly)
        {
            shader.SetMatrix3("uNormalMatrix", NormalMatrix(world));
            shader.SetBool("uReceiveShadow", ReceiveShadow);
            shader.SetVector2i("uDecalMask", forceWireframe ? default : DecalMask);
        }

        if (CullFace && !doubleSided)
        {
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(TriangleFace.Back);
        }
        else
        {
            GL.Disable(EnableCap.CullFace);
        }

        bool wire = Wireframe || forceWireframe;
        if (wire) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        var pose = Pose;
        var parts = _model.Parts;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var surface = Surface(part.Material);
            if (depthOnly) surface.ApplyDepth(shader);
            else surface.Apply(shader);
            ApplySkin(shader, pose, i, part.Mesh);
            DrawPart(i, part.Mesh, shader, world, inViewOnly, surface.IsSolid);
        }

        if (wire && !forceWireframe) GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
    }

    /// <summary>Draws the surfaces for SAAIL's lighting cache, simplified by at most <paramref name="error"/> metres.</summary>
    internal void DrawSurfaces(Shader shader, float error)
    {
        var world = Transform.WorldMatrix;
        shader.SetMatrix4("uModel", world);
        shader.SetMatrix3("uNormalMatrix", NormalMatrix(world));
        var scale = world.ExtractScale();
        float largest = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        foreach (var part in _model.Parts)
        {
            if (part.Mesh.PrimitiveType != PrimitiveType.Triangles) continue;
            Surface(part.Material).Apply(shader);
            part.Mesh.Draw(part.Mesh.WholeLodFor(largest > 0f ? error / largest : 0f));
        }
    }

    /// <summary>Flat-colour draw for the basic view. Returns the next colour number.</summary>
    public int DrawBasic(Shader shader, int colorIndex)
    {
        if (!Visible || !Enabled || IsDestroyed || IsPuddle || HiddenShape) return colorIndex;
        shader.SetMatrix4("uModel", Transform.WorldMatrix);
        if (CullFace) GL.Enable(EnableCap.CullFace);
        else GL.Disable(EnableCap.CullFace);
        var pose = Pose;
        for (int i = 0; i < _model.Parts.Count; i++)
        {
            var part = _model.Parts[i];
            // Golden-ratio hues: neighbouring numbers get clearly different colours
            float hue = colorIndex++ * 0.618034f % 1f;
            var color = Color4.FromHsv(new Vector4(hue, 0.45f, 0.85f, 1f));
            shader.SetVector3("uFlatColor", new Vector3(color.R, color.G, color.B));
            ApplySkin(shader, pose, i, part.Mesh);
            if (Cut(i) is { } cut) DrawClusterColors(shader, part.Mesh, cut.InView);
            else part.Mesh.Draw(part.Mesh.LodFor(LodError));
        }
        return colorIndex;
    }

    // The basic view shows the clusters: each run of them in a colour of its own
    private static void DrawClusterColors(Shader shader, Mesh mesh, ClusterCut.Ranges ranges)
    {
        var one = new ClusterCut.Ranges();
        for (int i = 0; i < ranges.Length; i++)
        {
            long first = (long)ranges.Offsets[i] / sizeof(uint);
            for (int done = 0; done < ranges.Counts[i]; done += 384)
            {
                var color = Color4.FromHsv(new Vector4((first + done) / 384 * 0.618034f % 1f, 0.65f, 0.9f, 1f));
                shader.SetVector3("uFlatColor", new Vector3(color.R, color.G, color.B));
                one.Clear();
                one.Add(first + done, Math.Min(384, ranges.Counts[i] - done));
                mesh.Draw(one);
            }
        }
    }

    /// <summary>Depth-only draw used by the shadow pass.</summary>
    public void DrawShadow(Shader depthShader)
    {
        if (CastShadow) DrawDepth(depthShader);
    }

    /// <summary>Depth-only draw, whatever the shadow setting (also used to find what reflections may show).</summary>
    internal void DrawDepth(Shader depthShader)
    {
        if (!Visible || !Enabled || IsDestroyed || IsPuddle || HiddenShape) return;
        var world = Transform.WorldMatrix;
        depthShader.SetMatrix4("uModel", world);
        var pose = Pose;
        var parts = _model.Parts;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            ApplySkin(depthShader, pose, i, part.Mesh);
            var diffuse = Material.DiffuseMap ?? part.Material.DiffuseMap;
            depthShader.SetBool("uCutout", diffuse != null);
            if (diffuse != null)
            {
                depthShader.SetFloat("uAlphaCutoff", AlphaCutoff(part.Material));
                depthShader.SetVector2("uUvScale", Material.UvScale * part.Material.UvScale);
                diffuse.Bind(TextureUnit.Texture0);
            }
            DrawPart(i, part.Mesh, depthShader, world);
        }
    }

    /// <summary>The pose of an object whose model has bones or animated parts (null for a static model). An <see cref="Scripting.Animator"/> moves it.</summary>
    public SkeletonPose? Pose => _model.Skeleton == null ? null : _pose ??= new SkeletonPose(_model);

    private SkeletonPose? _pose;

    /// <summary>
    /// Sway in the scene's wind like a tree or plant (null: off). Needs a model with bones:
    /// <c>tree.Foliage = new FoliageSway();</c>
    /// </summary>
    public FoliageSway? Foliage
    {
        get => _foliage;
        set
        {
            _foliage = value;
            _foliageStep = long.MinValue;
            if (value == null) _pose?.ClearSway();
            _pose?.Update();
        }
    }

    private FoliageSway? _foliage;

    private long _foliageStep = long.MinValue;   // the last slice of time posed while far from the camera

    /// <summary>Sways the object for this moment. Far from <paramref name="eye"/> it does less, then nothing (null: full).</summary>
    internal void UpdateFoliage(Wind wind, float time, Vector3? eye)
    {
        if (_foliage == null || !Visible || !Enabled || IsDestroyed || Pose is not { } pose) return;

        float fade = 1f, detail = 1f;
        if (eye is { } from)
        {
            var bounds = Bounds;
            float distance = (Vector3.Clamp(from, bounds.Min, bounds.Max) - from).Length;
            fade = Nearness(distance, wind.MaxDistance);
            detail = Nearness(distance, wind.DetailDistance);
            if (fade <= 0f)
            {
                pose.ClearSway();
                pose.Update();
                _foliageStep = long.MinValue;
                return;
            }
            if (distance >= wind.DetailDistance)
            {
                // Objects take turns, so a forest is not all posed in the same frame
                var at = Transform.WorldMatrix.ExtractTranslation();
                float turn = MathF.Abs(at.X * 0.37f + at.Z * 0.61f) % 1f;
                long step = (long)MathF.Floor(time * FoliageSway.FarRate + turn);
                if (step == _foliageStep) return;
                _foliageStep = step;
            }
            else _foliageStep = long.MinValue;
        }

        _foliage.Apply(_model.FoliageRig, pose, wind, time, Transform.WorldMatrix, fade, detail);
        pose.Update();
    }

    /// <summary>1 well inside <paramref name="limit"/>, falling to 0 over its last quarter.</summary>
    private static float Nearness(float distance, float limit) =>
        limit <= 0f ? 0f : Math.Clamp((limit - distance) / (limit * 0.25f), 0f, 1f);

    private static void ApplySkin(Shader shader, SkeletonPose? pose, int part, Mesh mesh)
    {
        var bones = pose != null && mesh.Skin != null ? pose.BonesOf(part) : null;
        shader.SetSkinned(bones != null, pose != null && pose.BindShapes(part));
        if (bones != null) shader.SetMatrix4Array("uBones", bones, mesh.Skin!.BoneNodes.Length);
    }

    /// <summary>What the lit shader is told to draw one part of this object with.</summary>
    internal SurfaceState Surface(Material part)
    {
        // Object-level values tint/override the model's own material.
        var tint = MathUtil.ToLinear(Material.Color) * MathUtil.ToLinear(part.Color);
        float opacity = Material.Opacity * part.Opacity * Material.Color.A * part.Color.A;

        // PBR. Unset values (-1) fall back to the model's, then to a default; roughness is derived from the shininess
        // so a scene made before PBR keeps its look.
        float metallic = Material.Metallic >= 0f ? Material.Metallic : MathF.Max(part.Metallic, 0f);
        float roughness = Material.Roughness >= 0f ? Material.Roughness
            : part.Roughness >= 0f ? part.Roughness
            : MathF.Sqrt(2f / (Material.Shininess + 2f));
        var emissive = MathUtil.ToLinear(Material.Emissive) + MathUtil.ToLinear(part.Emissive);

        return new SurfaceState(
            new Vector4(tint, opacity), Material.Shininess, Material.SpecularStrength, Material.UvScale * part.UvScale,
            Material.Unlit || part.Unlit, AlphaCutoff(part), metallic, roughness, Material.Reflection,
            emissive * (Material.EmissiveIntensity * part.EmissiveIntensity),
            Material.DiffuseMap ?? part.DiffuseMap, Material.SpecularMap ?? part.SpecularMap,
            Material.NormalMap ?? part.NormalMap, Material.MetallicRoughnessMap ?? part.MetallicRoughnessMap,
            Material.OcclusionMap ?? part.OcclusionMap, Material.EmissiveMap ?? part.EmissiveMap);
    }

    /// <summary>This object's transform and decals, as one instance of an instanced draw.</summary>
    /// <summary>Where the object was when SAAIL's detail last saw it, and in which of its frames.</summary>
    internal Matrix4 PlaceBefore { get; private set; }
    private int _placeFrame = int.MinValue;

    /// <summary>True if it is not where it was in that frame, or may have changed its shape. False if it was not seen in it.</summary>
    internal bool MovedSince(int frame) => _placeFrame == frame && (Pose != null || PlaceBefore != Transform.WorldMatrix);

    internal void RememberPlace(int frame) => (PlaceBefore, _placeFrame) = (Transform.WorldMatrix, frame);

    internal InstanceData InstanceData()
    {
        var world = Transform.WorldMatrix;
        return new InstanceData { Model = world, NormalMatrix = NormalMatrix(world), DecalMask = DecalMask };
    }

    /// <summary>
    /// How much of the view's picture the parts with see-through pixels take, by the boxes around them: 1 = all of it once,
    /// more where they lie behind one another.
    /// </summary>
    internal float CutoutCover(in Matrix4 viewProjection)
    {
        float cover = 0f;
        foreach (var part in _model.Parts)
        {
            var diffuse = Material.DiffuseMap ?? part.Material.DiffuseMap;
            if (diffuse == null || SurfaceState.Solid(diffuse, AlphaCutoff(part.Material))) continue;
            cover += (Pose != null ? Bounds : part.Mesh.Bounds.Transformed(Transform.WorldMatrix)).ScreenCover(viewProjection);
        }
        return cover;
    }

    // Opaque surfaces only lose pixels that are almost fully clear. Blended ones only lose the fully clear pixels, so soft alpha still fades.
    private float AlphaCutoff(Material part) => Material.IsTransparent || part.IsTransparent ? 0.01f : 0.1f;

    private static Matrix3 NormalMatrix(Matrix4 world)
    {
        if (MathF.Abs(world.Determinant) < 1e-12f) return Matrix3.Identity;
        return new Matrix3(Matrix4.Transpose(Matrix4.Invert(world)));
    }

    // ---- picking ---------------------------------------------------------------------------------

    /// <summary>
    /// Ray test against the AABB first, then the actual triangles (through the model's triangle tree, the one collisions
    /// use, so even huge models answer quickly), as the animation has them now. Distance is along the ray.
    /// </summary>
    public bool Raycast(Ray ray, out float distance)
    {
        distance = float.MaxValue;
        if (EditorOnly || !Visible || !Enabled || (HiddenShape && Scene is { Simulate: false }) || !SolidBounds.IntersectRay(ray, out _)) return false;

        var world = Transform.WorldMatrix;
        if (MathF.Abs(world.Determinant) < 1e-12f) return false;

        // Work in local space; the un-normalised direction keeps t identical to the world-space distance.
        var inverse = Matrix4.Invert(world);
        var origin = Vector3.TransformPosition(ray.Origin, inverse);
        var direction = Vector3.TransformVector(ray.Direction, inverse);
        return SolidMesh.Raycast(origin, direction, out distance);
    }
}
