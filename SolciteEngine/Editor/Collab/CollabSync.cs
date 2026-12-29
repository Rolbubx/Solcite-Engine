using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;

namespace SolciteEngine.Editor.Collab;

/// <summary>
/// Keeps one scene identical on every machine of a collaboration session. Objects and lights get a network id (nid) the
/// first time they are seen; each tick <see cref="Poll"/> compares them with what was last sent and returns the
/// operations to broadcast (<c>add</c>, <c>set</c> with only the changed fields, <c>del</c>); <see cref="Apply"/> runs an
/// operation that came from another machine. Applying a remote change also records it as already sent, so nothing
/// echoes back. Conflicts: the last change the host relays wins. Runs on the editor's thread only.
/// What is shared: objects (hierarchy, name, tag, transform, flags, material, texture, shader, scripts and their
/// settings), point and spot lights, waters (of the kind that flows: the water as it was last edited, each machine lets it settle), and the environment (ambient, sun, sky, clouds, rain, grass, SAAIL). Terrains, sounds and the UI are not.
/// </summary>
internal sealed class CollabSync
{
    private sealed class Entity
    {
        public required string Nid;
        public required object Target;          // GameObject, PointLight or SpotLight
        public required string Kind;            // "object", "point" or "spot"
        public readonly Dictionary<string, string> Sent = new();
    }

    private static readonly HashSet<string> SlowObjectKeys = new()
        { "castShadow", "receiveShadow", "receiveDecals", "castReflection", "wireframe", "cullFace", "foliage", "collision", "prefab", "mat", "tex", "shader", "scripts" };

    private static readonly string[] FluidBoxKeys = { "Position", "Width", "Depth", "CellSize" };   // sent together, as "box"


    public const string EnvId = "env";

    private readonly Func<Scene> _scene;
    private readonly SaailSettings? _saail;
    private readonly ProjectPaths? _paths;
    private readonly Func<string, Type?> _scriptType;
    private readonly Action<string, bool> _say;
    private readonly Action<object> _removing;   // an object or light is about to disappear (the editor drops its selection)

    private readonly Dictionary<string, Entity> _byNid = new();
    private readonly Dictionary<object, Entity> _byTarget = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _envSent = new();
    private readonly List<JsonObject> _pending = new();
    private readonly HashSet<string> _warned = new();

    public CollabSync(Func<Scene> scene, ProjectPaths? paths, Func<string, Type?> scriptType, Action<string, bool> say, Action<object> removing,
        SaailSettings? saail = null)   // the renderer's: the shared scene is the open one while anything is synced
    {
        _saail = saail;
        _scene = scene;
        _paths = paths;
        _scriptType = scriptType;
        _say = say;
        _removing = removing;
    }

    public int Count => _byNid.Count;

    /// <summary>Forgets everything (the session ended or the scene changed). The scene itself is left alone.</summary>
    public void Reset()
    {
        _byNid.Clear();
        _byTarget.Clear();
        _envSent.Clear();
        _pending.Clear();
    }

    /// <summary>Starts tracking what is in the scene right now without announcing it (a host's own scene).</summary>
    public void Prime()
    {
        Reset();
        Poll(slow: true);
        _pending.Clear();
    }

    // ---- local changes ---------------------------------------------------------------------------

    /// <summary>The operations that describe what changed in the scene since the last call. <paramref name="slow"/> also checks materials, scripts and the environment.</summary>
    public List<JsonObject> Poll(bool slow)
    {
        var ops = new List<JsonObject>(_pending);
        _pending.Clear();
        var scene = _scene();
        var seen = new HashSet<Entity>();

        foreach (var o in scene.Traverse())
        {
            if (!Syncable(scene, o)) continue;
            if (!_byTarget.TryGetValue(o, out var e))
            {
                e = Register(o, NewNid(), "object");
                ops.Add(AddOp(e));
            }
            else Diff(e, slow, ops);
            seen.Add(e);
        }
        foreach (var light in scene.PointLights) Track(light, "point", seen, slow, ops);
        foreach (var light in scene.SpotLights) Track(light, "spot", seen, slow, ops);
        foreach (var water in scene.Waters) Track(water, "water", seen, slow, ops);
        foreach (var fluid in scene.Fluids) Track(fluid, "fluid", seen, slow, ops);

        foreach (var e in _byNid.Values.Where(e => !seen.Contains(e)).ToList())
        {
            Unregister(e);
            ops.Add(new JsonObject { ["t"] = "del", ["nid"] = e.Nid });
        }

        if (slow && DiffEnv() is { } env) ops.Add(new JsonObject { ["t"] = "set", ["nid"] = EnvId, ["p"] = env });
        return ops;
    }

    private void Track(object light, string kind, HashSet<Entity> seen, bool slow, List<JsonObject> ops)
    {
        if (!_byTarget.TryGetValue(light, out var e))
        {
            e = Register(light, NewNid(), kind);
            ops.Add(AddOp(e));
        }
        else Diff(e, slow, ops);
        seen.Add(e);
    }

    private void Diff(Entity e, bool slow, List<JsonObject> ops)
    {
        JsonObject? changed = null;
        foreach (var (key, node) in Fields(e, slow))
        {
            string json = node.ToJsonString();
            if (e.Sent.TryGetValue(key, out var old) && old == json) continue;
            e.Sent[key] = json;
            (changed ??= new())[key] = node;
        }
        if (changed != null) ops.Add(new JsonObject { ["t"] = "set", ["nid"] = e.Nid, ["p"] = changed });
    }

    private JsonObject? DiffEnv()
    {
        JsonObject? changed = null;
        foreach (var (key, node) in EnvFields(GrassMode.Debounced))
        {
            string json = node.ToJsonString();
            if (_envSent.TryGetValue(key, out var old) && old == json) continue;
            _envSent[key] = json;
            (changed ??= new())[key] = node;
        }
        return changed;
    }

    /// <summary>Every object and light, then the environment, as <c>add</c> operations (parents first): what a new guest starts from.</summary>
    public JsonObject Snapshot()
    {
        // Changes not sent yet go out with the next tick, as usual; the snapshot reads the scene as it is now.
        _pending.AddRange(Poll(slow: true));

        var scene = _scene();
        var adds = new JsonArray();
        foreach (var o in scene.Traverse())
            if (Syncable(scene, o) && _byTarget.TryGetValue(o, out var e)) adds.Add(AddOp(e));
        foreach (var light in scene.PointLights.Cast<object>().Concat(scene.SpotLights).Concat(scene.Waters).Concat(scene.Fluids))
            if (_byTarget.TryGetValue(light, out var e)) adds.Add(AddOp(e));

        var env = new JsonObject();
        foreach (var (key, node) in EnvFields(GrassMode.Force)) env[key] = node;
        return new JsonObject { ["adds"] = adds, ["env"] = env };
    }

    // ---- remote changes --------------------------------------------------------------------------

    /// <summary>Replaces the scene's content with a snapshot (the guest's mirror of the host's scene).</summary>
    public void ApplySnapshot(JsonObject snapshot)
    {
        var scene = _scene();
        foreach (var root in scene.Roots.Where(r => Syncable(scene, r)).ToList())
        {
            _removing(root);
            root.Destroy();
        }
        scene.PointLights.Clear();
        scene.SpotLights.Clear();
        foreach (var water in scene.Waters.ToList())
        {
            _removing(water);
            scene.Remove(water);
            water.Dispose();
        }
        foreach (var fluid in scene.Fluids.ToList())
        {
            _removing(fluid);
            scene.Remove(fluid);
        }
        Reset();
        _grassData = "";
        _grassCount = _grassSeen = -1;

        if (snapshot["adds"] is JsonArray adds)
            foreach (var add in adds.OfType<JsonObject>()) Apply(add);
        if (snapshot["env"] is JsonObject env) ApplyEnv(env);
    }

    public void Apply(JsonObject op)
    {
        try
        {
            switch (op["t"]?.GetValue<string>())
            {
                case "add": ApplyAdd(op); break;
                case "set": ApplySet(op); break;
                case "del": ApplyDel(op); break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or InvalidCastException or IOException or InvalidDataException or KeyNotFoundException)
        {
            _say($"Collaboration: could not apply a change ({e.Message}).", true);
        }
    }

    private void ApplyAdd(JsonObject op)
    {
        string nid = Str(op["nid"]), kind = Str(op["kind"]);
        if (nid.Length == 0 || _byNid.ContainsKey(nid)) return;
        var fields = op["p"] as JsonObject ?? new JsonObject();
        var scene = _scene();

        switch (kind)
        {
            case "object":
            {
                var obj = new GameObject(BuildModel(op["mesh"] as JsonObject, Str(fields["name"])), Vector3.Zero);
                var e = Register(obj, nid, kind);
                ApplyFields(e, fields);
                if (obj.Scene == null && obj.Parent == null) scene.Add(obj);
                Rebase(e, null);
                break;
            }
            case "point":
            {
                var light = new PointLight(Vector3.Zero);
                var e = Register(light, nid, kind);
                ApplyFields(e, fields);
                scene.AddLight(light);
                if (!scene.PointLights.Contains(light)) Unregister(e);
                else Rebase(e, null);
                break;
            }
            case "spot":
            {
                var light = new SpotLight(Vector3.Zero, -Vector3.UnitY);
                var e = Register(light, nid, kind);
                ApplyFields(e, fields);
                scene.AddLight(light);
                if (!scene.SpotLights.Contains(light)) Unregister(e);
                else Rebase(e, null);
                break;
            }
            case "water":
            {
                var water = new Water(0f, 0f, 0f, 16f, 16f);
                var e = Register(water, nid, kind);
                ApplyFields(e, fields);
                scene.Add(water);
                Rebase(e, null);
                break;
            }
            case "fluid":
            {
                var fluid = new FluidVolume(0f, 0f, 0f, 1f, 1f);
                var e = Register(fluid, nid, kind);
                ApplyFields(e, fields);
                scene.Add(fluid);
                Rebase(e, null);
                break;
            }
        }
    }

    private void ApplySet(JsonObject op)
    {
        if (op["p"] is not JsonObject fields) return;
        string nid = Str(op["nid"]);
        if (nid == EnvId)
        {
            ApplyEnv(fields);
            return;
        }
        if (!_byNid.TryGetValue(nid, out var e)) return;
        ApplyFields(e, fields);
        Rebase(e, fields);
    }

    private void ApplyDel(JsonObject op)
    {
        if (!_byNid.TryGetValue(Str(op["nid"]), out var e)) return;
        var scene = _scene();
        switch (e.Target)
        {
            case GameObject o:
                foreach (var d in Subtree(o)) if (_byTarget.TryGetValue(d, out var child)) Unregister(child);
                _removing(o);
                o.Destroy();
                break;
            case PointLight p:
                Unregister(e);
                _removing(p);
                scene.PointLights.Remove(p);
                break;
            case SpotLight s:
                Unregister(e);
                _removing(s);
                scene.SpotLights.Remove(s);
                break;
            case Water w:
                Unregister(e);
                _removing(w);
                scene.Remove(w);
                w.Dispose();
                break;
            case FluidVolume f:
                Unregister(e);
                _removing(f);
                scene.Remove(f);
                break;
        }
    }

    // ---- environment: ambient, sun, sky, clouds, rain and grass ----------------------------------

    private string _grassData = "";   // the grass blades as last exported / imported
    private int _grassCount = -1;     // their count at that moment
    private int _grassSeen = -1;      // the count at the previous check (a stroke in progress changes it every time)
    private int _grassTicks;

    /// <summary>How <see cref="EnvFields"/> gets the grass blades: they are big, so they are not exported at every look.</summary>
    private enum GrassMode
    {
        /// <summary>Re-export once the count has stopped changing (a brush stroke is over), or every few checks to catch edits that keep the count.</summary>
        Debounced,

        /// <summary>Export now (a snapshot for a new guest).</summary>
        Force,

        /// <summary>The last export (after applying remote values).</summary>
        Cached,
    }

    private void ApplyEnv(JsonObject fields)
    {
        var scene = _scene();

        // What exists first (rain, clouds, grass), then the values of each.
        if (fields["rain.on"] != null) scene.Rain = Bool(fields["rain.on"]) ? scene.Rain ?? new Rain() : null;
        if (fields["clouds.on"] != null && scene.Skybox?.Physical is { } physical)
            physical.Clouds = Bool(fields["clouds.on"]) ? physical.Clouds ?? new CloudLayer() : null;
        if (fields["grass.on"] != null)
        {
            if (Bool(fields["grass.on"])) scene.Grass ??= new GrassLayer();
            else if (scene.Grass != null)
            {
                scene.Grass.Dispose();
                scene.Grass = null;
            }
        }

        foreach (var (key, node) in fields)
        {
            int dot = key.IndexOf('.');
            if (dot < 0 || key.EndsWith(".on", StringComparison.Ordinal)) continue;
            string group = key[..dot], name = key[(dot + 1)..];
            if (group == "grass" && name == "data")
            {
                ApplyGrassData(Str(node));
                continue;
            }
            object? target = group switch
            {
                "scene" => scene,
                "wind" => scene.Wind,
                "sun" => scene.Sun,
                "rain" => scene.Rain,
                "skybox" => scene.Skybox,
                "sky" => scene.Skybox?.Physical,
                "clouds" => scene.Skybox?.Physical?.Clouds,
                "grass" => scene.Grass,
                "saail" => _saail,
                _ => null,
            };
            if (target is GrassLayer layer && name != nameof(GrassLayer.UseSceneWind))
                layer.KeepWindSource(() => ParameterAccess.TrySet(layer, name, FromNode(node)));
            else if (target != null) ParameterAccess.TrySet(target, name, FromNode(node));
        }
        foreach (var (key, node) in EnvFields(GrassMode.Cached)) _envSent[key] = node.ToJsonString();
    }

    private void ApplyGrassData(string data)
    {
        if (_scene().Grass is not { } grass || data == _grassData) return;
        grass.Clear();
        if (data.Length > 0) grass.Import(data);
        _grassData = data;
        _grassCount = _grassSeen = grass.Count;
    }

    private Dictionary<string, JsonNode> EnvFields(GrassMode mode)
    {
        var d = new Dictionary<string, JsonNode>();
        var scene = _scene();
        AddParams(d, "scene", scene, "Simulate");
        AddParams(d, "wind", scene.Wind);
        if (_saail != null) AddParams(d, "saail", _saail);
        if (scene.Sun is { } sun)
            AddParams(d, "sun", sun, "Direction", "ShadowCenter", "FollowOffset", sun.TimeSpeed != 0f ? "TimeOfDay" : "");   // a running clock is local
        d["rain.on"] = scene.Rain != null;
        if (scene.Rain is { } rain) AddParams(d, "rain", rain);
        if (scene.Skybox is { } skybox)
        {
            AddParams(d, "skybox", skybox);
            if (skybox.Physical is { } physical)
            {
                AddParams(d, "sky", physical);
                d["clouds.on"] = physical.Clouds != null;
                if (physical.Clouds is { } clouds) AddParams(d, "clouds", clouds);
            }
        }
        d["grass.on"] = scene.Grass != null;
        if (scene.Grass is { } grass)
        {
            AddParams(d, "grass", grass);
            int count = grass.Count;
            bool export = mode == GrassMode.Force;
            if (mode == GrassMode.Debounced)
            {
                bool settled = count == _grassSeen;
                _grassSeen = count;
                if (settled && (count != _grassCount || ++_grassTicks >= 4)) export = true;
            }
            if (export)
            {
                _grassTicks = 0;
                _grassData = grass.Export();
                _grassCount = count;
            }
            d["grass.data"] = _grassData;
        }
        return d;
    }

    private static void AddParams(Dictionary<string, JsonNode> into, string group, object target, params string[] skip)
    {
        foreach (var p in ParameterAccess.Describe(target))
            if (!skip.Contains(p.Name) && ToNode(p.Value) is { } node) into[$"{group}.{p.Name}"] = node;
    }

    // ---- fields ----------------------------------------------------------------------------------

    private Dictionary<string, JsonNode> Fields(Entity e, bool slow)
    {
        var d = new Dictionary<string, JsonNode>();
        switch (e.Target)
        {
            case GameObject o:
                d["name"] = o.Name;
                d["tag"] = o.Tag;
                d["parent"] = o.Parent != null && _byTarget.TryGetValue(o.Parent, out var parent) ? parent.Nid : "";
                d["enabled"] = o.Enabled;
                d["visible"] = o.Visible;
                d["pos"] = Vec(o.Position);
                d["rot"] = new JsonArray(o.Rotation.X, o.Rotation.Y, o.Rotation.Z, o.Rotation.W);
                d["scale"] = Vec(o.Scale);
                if (!slow) break;

                d["castShadow"] = o.CastShadow;
                d["receiveShadow"] = o.ReceiveShadow;
                d["receiveDecals"] = o.ReceiveDecals;
                d["castReflection"] = o.CastReflection;
                d["wireframe"] = o.Wireframe;
                d["cullFace"] = o.CullFace;
                d["foliage"] = o.Foliage is { } sway ? new JsonArray(sway.Flexibility, sway.Flutter) : new JsonArray();
                d["collision"] = o.Collision.ToString();
                d["prefab"] = o.PrefabName ?? "";
                d["materialAsset"] = o.Material.Asset;
                d["mat"] = Params(o.Material);
                d["tex"] = o.Material.DiffuseMap is { } tex ? AssetRef(tex.Path) ?? "" : "";
                d["shader"] = o.Material.CustomShader;
                var scripts = new JsonArray();
                foreach (var s in o.Scripts) scripts.Add(new JsonObject { ["type"] = s.GetType().FullName, ["values"] = Params(s) });
                d["scripts"] = scripts;
                break;

            case Light light:
                d["name"] = light.Name;
                foreach (var p in ParameterAccess.Describe(light))
                    if (p.Name != "FollowOffset" && p.Name != "FollowDirection" && ToNode(p.Value) is { } node) d[p.Name] = node;
                break;

            case FluidVolume fluid:
                d["name"] = fluid.Name;
                d["box"] = new JsonArray(fluid.Position.X, fluid.Position.Y, fluid.Position.Z, fluid.Width, fluid.Depth, fluid.CellSize);
                foreach (var p in ParameterAccess.Describe(fluid))
                    if (!FluidBoxKeys.Contains(p.Name) && ToNode(p.Value) is { } node) d[p.Name] = node;
                var sources = new JsonArray();
                foreach (var source in fluid.Sources) sources.Add(Params(source));
                d["sources"] = sources;
                if (slow) d["water"] = fluid.CaptureWater().Text;   // last: it is for this box
                break;

            case Water water:
                d["name"] = water.Name;
                foreach (var p in ParameterAccess.Describe(water))
                    if (ToNode(p.Value) is { } node) d[p.Name] = node;
                break;
        }
        return d;
    }

    private static JsonObject Params(object target)
    {
        var values = new JsonObject();
        foreach (var p in ParameterAccess.Describe(target))
            if (ToNode(p.Value) is { } node) values[p.Name] = node;
        return values;
    }

    private void ApplyFields(Entity e, JsonObject fields)
    {
        // The parent first: the transform fields are local to it.
        if (e.Target is GameObject obj && fields["parent"] != null) ApplyParent(obj, Str(fields["parent"]));

        foreach (var (key, node) in fields)
        {
            if (node == null || key == "parent") continue;
            try
            {
                switch (e.Target)
                {
                    case GameObject o: ApplyObjectField(o, key, node); break;
                    case Light l: ApplyLightField(l, key, node); break;
                    case FluidVolume f: ApplyFluidField(f, key, node); break;
                    case Water w:
                        if (key == "name") w.Name = Str(node);
                        else ParameterAccess.TrySet(w, key, FromNode(node));
                        break;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or InvalidCastException or IOException or InvalidDataException)
            {
                _say($"Collaboration: could not apply '{key}' ({ex.Message}).", true);
            }
        }
    }

    private void ApplyParent(GameObject o, string parentNid)
    {
        var parent = parentNid.Length > 0 && _byNid.TryGetValue(parentNid, out var p) ? p.Target as GameObject : null;
        if (parent == o.Parent) return;
        if (parent != null) parent.AddChild(o);   // keeps the local transform: pos/rot/scale are synced as local values
        else
        {
            o.Parent?.RemoveChild(o);
            _scene().Add(o);
        }
    }

    private void ApplyObjectField(GameObject o, string key, JsonNode node)
    {
        switch (key)
        {
            case "name": o.Name = Str(node); break;
            case "tag": o.Tag = Str(node); break;
            case "enabled": o.Enabled = Bool(node); break;
            case "visible": o.Visible = Bool(node); break;
            case "pos": o.Position = Vec3(node); break;
            case "rot": o.Rotation = Quat(node); break;
            case "scale": o.Scale = Vec3(node); break;
            case "castShadow": o.CastShadow = Bool(node); break;
            case "receiveShadow": o.ReceiveShadow = Bool(node); break;
            case "receiveDecals": o.ReceiveDecals = Bool(node); break;
            case "castReflection": o.CastReflection = Bool(node); break;
            case "wireframe": o.Wireframe = Bool(node); break;
            case "cullFace": o.CullFace = Bool(node); break;
            case "foliage":
                o.Foliage = node is JsonArray { Count: 2 } sway
                    ? new FoliageSway { Flexibility = sway[0]!.GetValue<float>(), Flutter = sway[1]!.GetValue<float>() }
                    : null;
                break;
            case "collision":
                if (Enum.TryParse<CollisionMode>(Str(node), true, out var mode)) o.Collision = mode;
                break;
            case "prefab": o.PrefabName = Str(node) is { Length: > 0 } prefab ? prefab : null; break;
            case "shader": o.SetShader(Str(node)); break;
            case "materialAsset": o.Material.Asset = Str(node); break;
            case "mat":
                if (node is JsonObject material)
                    foreach (var (name, value) in material) ParameterAccess.TrySet(o.Material, name, FromNode(value));
                break;
            case "tex": ApplyTexture(o, Str(node)); break;
            case "scripts": if (node is JsonArray scripts) ApplyScripts(o, scripts); break;
        }
    }

    private void ApplyLightField(Light l, string key, JsonNode node)
    {
        if (key == "name") l.Name = Str(node);
        else ParameterAccess.TrySet(l, key, FromNode(node));
    }

    private static void ApplyFluidField(FluidVolume f, string key, JsonNode node)
    {
        switch (key)
        {
            case "name": f.Name = Str(node); break;
            case "box":
                var box = node.AsArray().Select(F).ToArray();
                f.SetBox(new Vector3(box[0], box[1], box[2]), box[3], box[4], box[5]);
                break;
            case "sources":
                f.Sources.Clear();
                foreach (var values in node.AsArray().OfType<JsonObject>())
                {
                    var source = new FluidSource();
                    foreach (var (name, value) in values) ParameterAccess.TrySet(source, name, FromNode(value));
                    f.Sources.Add(source);
                }
                break;
            case "water": f.LoadWater(Str(node)); break;
            default: ParameterAccess.TrySet(f, key, FromNode(node)); break;
        }
    }

    private void ApplyTexture(GameObject o, string reference)
    {
        string? current = o.Material.DiffuseMap is { } tex ? AssetRef(tex.Path) ?? "" : "";
        if (current == reference) return;
        if (reference.Length == 0)
        {
            o.Material.DiffuseMap = null;
            return;
        }
        if (Resolve(reference) is { } file) o.SetTexture(file);
        else Warn($"Collaboration: texture '{reference}' is not in your project (pull the project to get it).");
    }

    private void ApplyScripts(GameObject o, JsonArray list)
    {
        var wanted = list.OfType<JsonObject>().Select(w => (type: Str(w["type"]), values: w["values"] as JsonObject)).ToList();
        if (!o.Scripts.Select(s => s.GetType().FullName).SequenceEqual(wanted.Select(w => w.type)))
        {
            foreach (var s in o.Scripts.ToList()) o.RemoveScript(s);
            foreach (var (type, _) in wanted)
            {
                if (_scriptType(type) is { } scriptType) o.AddScript(scriptType);
                else Warn($"Collaboration: script '{type}' is not in your project (pull the project, then it attaches).");
            }
        }

        var pool = o.Scripts.ToList();
        foreach (var (type, values) in wanted)
        {
            var script = pool.FirstOrDefault(s => s.GetType().FullName == type);
            if (script == null || values == null) continue;
            pool.Remove(script);
            foreach (var (name, value) in values) ParameterAccess.TrySet(script, name, FromNode(value));
        }
    }

    // ---- meshes and assets -----------------------------------------------------------------------

    private JsonObject MeshSpec(GameObject o)
    {
        var model = o.Model;
        if (model.SourcePath != null)
        {
            if (AssetRef(model.SourcePath) is { } reference) return new JsonObject { ["kind"] = "model", ["ref"] = reference };
            Warn($"Collaboration: '{o.Name}' uses a model file outside the project, so only its first part is shared. " +
                 "Import it (Assets/Models) to share it whole.");
        }

        var mesh = model.Parts[0].Mesh;
        if (model.Parts.Count == 1 && mesh.Origin is { } origin && Prefab.FromRecipe(origin) != null)
            return new JsonObject { ["kind"] = "prim", ["recipe"] = origin };

        return new JsonObject
        {
            ["kind"] = "verts",
            ["v"] = Convert.ToBase64String(MemoryMarshal.AsBytes<Vertex>(mesh.Vertices)),
            ["i"] = Convert.ToBase64String(MemoryMarshal.AsBytes<uint>(mesh.Indices)),
        };
    }

    private Model BuildModel(JsonObject? spec, string name)
    {
        switch (spec == null ? "" : Str(spec["kind"]))
        {
            case "prim" when Prefab.FromRecipe(Str(spec!["recipe"])) is { } mesh:
                return Model.FromMesh(mesh);
            case "model":
                if (Resolve(Str(spec!["ref"])) is { } file && Model.TryLoad(file) is { } model) return model;
                Warn($"Collaboration: the model '{Str(spec["ref"])}' of '{name}' is not in your project (pull the project); a cube stands in for it.");
                break;
            case "verts":
                var vertices = MemoryMarshal.Cast<byte, Vertex>(Convert.FromBase64String(Str(spec!["v"]))).ToArray();
                var indices = MemoryMarshal.Cast<byte, uint>(Convert.FromBase64String(Str(spec["i"]))).ToArray();
                if (indices.All(i => i < vertices.Length)) return Model.FromMesh(new Mesh(vertices, indices));
                break;
        }
        return Model.FromMesh(Utils.Primitives.Cube(1f));
    }

    /// <summary>A file as the other machines can find it (a path inside the project), or null if it is not in the project.</summary>
    private string? AssetRef(string? file)
    {
        if (string.IsNullOrEmpty(file) || _paths == null) return null;
        string full = ModelCache.ResolvePath(file);
        return File.Exists(full) ? _paths.ToProjectRelative(full) : null;
    }

    /// <summary>The file of a project path, on this machine. Only ever inside the project or the build folder.</summary>
    private string? Resolve(string reference)
    {
        if (reference.Length == 0 || Path.IsPathRooted(reference) || reference.Split('/', '\\').Contains("..")) return null;

        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, reference) };
        if (_paths != null)
        {
            candidates.Add(Path.Combine(_paths.Root, reference));
            if (reference.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) candidates.Add(Path.Combine(_paths.Assets, reference[7..]));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    // ---- bookkeeping -----------------------------------------------------------------------------

    private static bool Syncable(Scene scene, GameObject o) => !o.EditorOnly && !o.IsDestroyed && !scene.Terrains.Any(t => t.Object == o);

    private static IEnumerable<GameObject> Subtree(GameObject o)
    {
        yield return o;
        foreach (var child in o.Children)
            foreach (var d in Subtree(child)) yield return d;
    }

    private static string NewNid() => Guid.NewGuid().ToString("N")[..12];

    private Entity Register(object target, string nid, string kind)
    {
        var e = new Entity { Nid = nid, Target = target, Kind = kind };
        _byNid[nid] = e;
        _byTarget[target] = e;
        return e;
    }

    private void Unregister(Entity e)
    {
        _byNid.Remove(e.Nid);
        _byTarget.Remove(e.Target);
    }

    /// <summary>The full description of an entity (also records it as sent).</summary>
    private JsonObject AddOp(Entity e)
    {
        var fields = new JsonObject();
        foreach (var (key, node) in Fields(e, slow: true))
        {
            e.Sent[key] = node.ToJsonString();
            fields[key] = node;
        }
        var op = new JsonObject { ["t"] = "add", ["nid"] = e.Nid, ["kind"] = e.Kind, ["p"] = fields };
        if (e.Target is GameObject o) op["mesh"] = MeshSpec(o);
        return op;
    }

    /// <summary>After applying remote values: remember what the entity looks like now as already sent (all of it when <paramref name="applied"/> is null).</summary>
    private void Rebase(Entity e, JsonObject? applied)
    {
        bool slow = applied == null ||
                    e.Target is GameObject && applied.Any(kv => SlowObjectKeys.Contains(kv.Key)) || e.Target is FluidVolume && applied.ContainsKey("water");
        var now = Fields(e, slow);
        foreach (var (key, node) in now)
            if (applied == null || applied.ContainsKey(key)) e.Sent[key] = node.ToJsonString();
    }

    private void Warn(string message)
    {
        if (_warned.Add(message)) _say(message, true);
    }

    // ---- values ----------------------------------------------------------------------------------

    private static JsonArray Vec(Vector3 v) => new(v.X, v.Y, v.Z);

    private static JsonNode? ToNode(object? value) => value switch
    {
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        float f => JsonValue.Create(f),
        Enum e => JsonValue.Create(e.ToString()),
        Vector2 v => new JsonArray(v.X, v.Y),
        Vector3 v => new JsonArray(v.X, v.Y, v.Z),
        Vector4 v => new JsonArray(v.X, v.Y, v.Z, v.W),
        Color4 c => new JsonArray(c.R, c.G, c.B, c.A),
        _ => null,
    };

    /// <summary>A JSON value as something <see cref="ParameterAccess"/> converts: bool, string, double or float[].</summary>
    private static object? FromNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray a: return a.Select(F).ToArray();
            case JsonValue v:
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<string>(out var s)) return s;
                return (double)F(v);
            default: return null;
        }
    }

    private static float F(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return (float)d;
            if (v.TryGetValue<float>(out var f)) return f;
            if (v.TryGetValue<int>(out var i)) return i;
        }
        return 0f;
    }

    private static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static bool Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static Vector3 Vec3(JsonNode? node) => node is JsonArray { Count: 3 } a ? new Vector3(F(a[0]), F(a[1]), F(a[2])) : Vector3.Zero;

    private static Quaternion Quat(JsonNode? node) => node is JsonArray { Count: 4 } a ? new Quaternion(F(a[0]), F(a[1]), F(a[2]), F(a[3])) : Quaternion.Identity;
}
