using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Scripting;
using SolciteEngine.UI;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>A scene file that cannot be read: damaged, incomplete or written by a newer engine.</summary>
public sealed class SceneFileException : Exception
{
    public SceneFileException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Reads the scenes the editor saves: one JSON file per scene (<c>Assets/Scenes/&lt;Name&gt;.scene</c>), and <c>game.json</c>
/// with the order of the scenes and the game UI. Settings are stored by name, and only when they differ from the default.
/// Big data (terrain heights, grass, water, baked meshes) is in binary files next to them.
/// <para>A scene never depends on the scripts compiling: a script class that is not there becomes a
/// <see cref="MissingScript"/>, and a setting the class no longer has is kept in <see cref="Script.UnknownValues"/>. Both
/// are written back by the next Save. The same goes for missing models and textures.</para>
/// </summary>
public static class SceneFile
{
    /// <summary>The version written by this engine. Raise it when old files need a change, and add that change to <see cref="Migrations"/>.</summary>
    public const int FormatVersion = 1;

    public const string Extension = ".scene";
    public const string Folder = "Scenes";
    public const string GameFileName = "game.json";

    /// <summary>Where a game finds its list of scenes.</summary>
    public const string GameFile = "Assets/Game/" + Folder + "/" + GameFileName;

    /// <summary>What brings an older scene up to date: entry 0 turns version 1 into version 2, and so on.</summary>
    private static readonly Action<JsonObject>[] Migrations = { };

    /// <summary>The yes/no settings of an object: their name in the file, their default, and how to get and set them.</summary>
    internal static readonly (string Key, bool Default, Func<GameObject, bool> Get, Action<GameObject, bool> Set)[] Flags =
    {
        ("enabled", true, o => o.Enabled, (o, v) => o.Enabled = v),
        ("visible", true, o => o.Visible, (o, v) => o.Visible = v),
        ("castShadow", true, o => o.CastShadow, (o, v) => o.CastShadow = v),
        ("receiveShadow", true, o => o.ReceiveShadow, (o, v) => o.ReceiveShadow = v),
        ("receiveDecals", true, o => o.ReceiveDecals, (o, v) => o.ReceiveDecals = v),
        ("castReflection", false, o => o.CastReflection, (o, v) => o.CastReflection = v),
        ("wireframe", false, o => o.Wireframe, (o, v) => o.Wireframe = v),
        ("cullFace", true, o => o.CullFace, (o, v) => o.CullFace = v),
        ("collisionShape", false, o => o.IsCollisionShape, (o, v) => o.IsCollisionShape = v),
        ("keepCollision", false, o => o.KeepCollision, (o, v) => o.KeepCollision = v),
    };

    // ---- files -----------------------------------------------------------------------------------

    /// <summary>
    /// Builds the game UI, registers every scene of <paramref name="gameFile"/> with the window and loads the first one.
    /// Throws a <see cref="SceneFileException"/> if a file cannot be read.
    /// </summary>
    /// <param name="reportMissing">Log the scripts and settings that are not there (the editor reports them itself, once its scripts are compiled).</param>
    public static void LoadGame(Window window, string gameFile = GameFile, bool reportMissing = true)
    {
        var game = Read(gameFile);
        string folder = gameFile.Replace('\\', '/');
        folder = folder[..(folder.LastIndexOf('/') + 1)];
        foreach (var scene in Items(game, "scenes"))
            if (!File.Exists(ModelCache.ResolvePath(folder + Get(scene, "file", ""))))
                throw new SceneFileException($"The file of the scene '{Get(scene, "name", "")}' is missing ({folder + Get(scene, "file", "")}).");
        Load(window, game, file => Read(folder + file), gameFile, reportMissing);
    }

    /// <summary>Like <see cref="LoadGame"/>, for a game list and scenes that are not one file each (the project's <c>S_Scene/</c>).</summary>
    public static void Load(Window window, JsonObject game, Func<string, JsonObject> read, string gameFile, bool reportMissing = true)
    {
        var scenes = Items(game, "scenes").Select(s => (Name: Get(s, "name", ""), File: Get(s, "file", ""))).ToList();
        if (scenes.Count == 0) throw new SceneFileException($"'{gameFile}' lists no scene.");
        if (game["ui"] is JsonObject ui) BuildUi(window.GameUi, ui);
        foreach (var (name, file) in scenes) window.Scenes.Register(name, scene => Build(scene, read(file), reportMissing));
        window.Scenes.LoadNow(scenes[0].Name);
    }

    /// <summary>Reads a file and brings it up to <see cref="FormatVersion"/>.</summary>
    public static JsonObject Read(string path)
    {
        JsonNode? node;
        try
        {
            using var reader = new StreamReader(SecureFile.OpenRead(ModelCache.ResolvePath(path)));
            node = JsonNode.Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new SceneFileException($"'{path}' could not be read: {e.Message}", e);
        }
        if (node is not JsonObject root) throw new SceneFileException($"'{path}' is not a scene file.");
        return Upgrade(root, path);
    }

    /// <summary>Brings what <paramref name="path"/> holds up to <see cref="FormatVersion"/>.</summary>
    public static JsonObject Upgrade(JsonObject root, string path)
    {
        int version = Get(root, "format", 0);
        if (version < 1) throw new SceneFileException($"'{path}' has no format version.");
        if (version > FormatVersion)
            throw new SceneFileException($"'{path}' was saved by a newer version of the engine (format {version}, this one reads up to {FormatVersion}).");
        for (; version < FormatVersion; version++) Migrations[version - 1](root);
        root["format"] = FormatVersion;
        return root;
    }

    // ---- the scene -------------------------------------------------------------------------------

    /// <summary>Fills <paramref name="scene"/> with what <paramref name="data"/> (see <see cref="Read"/>) describes.</summary>
    public static void Build(Scene scene, JsonObject data, bool reportMissing = true)
    {
        SceneIds.Set(scene, Get(data, "guid", ""));
        scene.CustomCollisions = Get(data, "customCollisions", false);
        scene.Gravity = Get(data, "gravity", scene.Gravity);
        if (data["environment"] is JsonObject environment) BuildEnvironment(scene, environment);

        if (data["volume"] is JsonObject volume)
            foreach (var (effect, settings) in volume)
                foreach (var (name, value) in Object(settings, effect))
                    scene.Volume.Set(effect, name, ToValue(value));
        foreach (var shader in Items(data, "screenShaders"))
            ApplyShader(scene.Volume.AddScreenShader(Get(shader, "name", "")), shader);

        // Objects that lights and sounds are attached to have a number in the file
        var numbered = new Dictionary<int, GameObject>();
        foreach (var entry in Items(data, "terrains"))
        {
            var terrain = new Terrain(Get(entry, "width", 0f), Get(entry, "depth", 0f), Get(entry, "resolution", 0));
            if (entry["layers"] is JsonArray)
                terrain.SetLayers(Items(entry, "layers").Select(l => new TerrainLayer(Get(l, "name", "Layer"), Get(l, "texture", "builtin:grass"), Get(l, "size", 4f))).ToList());
            if (Get(entry, "data", "") is { Length: > 0 } file) terrain.LoadData(file);
            SceneIds.Set(terrain, Get(entry, "guid", ""));
            if (entry["object"] is JsonObject o) Apply(terrain.Object, o, numbered, reportMissing);
            scene.Add(terrain);
        }
        if (data["grass"] is JsonObject grass) SceneIds.Set(scene.Grass = BuildGrass(grass), Get(grass, "guid", ""));
        foreach (var entry in Items(data, "objects")) scene.Add(BuildObject(entry, numbered, reportMissing));

        foreach (var entry in Items(data, "waters"))
        {
            var water = new Water(0f, 0f, 0f, 1f, 1f) { Name = Get(entry, "name", "Water") };
            Apply(water, entry["values"]);
            SceneIds.Set(water, Get(entry, "guid", ""));
            scene.Add(water);
        }
        foreach (var entry in Items(data, "fluids"))
        {
            var fluid = BuildFluid(entry);
            SceneIds.Set(fluid, Get(entry, "guid", ""));
            scene.Add(fluid);
        }

        foreach (var entry in Items(data, "pointLights")) scene.PointLights.Add(BuildLight(new PointLight(Vector3.Zero), entry));
        foreach (var entry in Items(data, "spotLights")) scene.SpotLights.Add(BuildLight(new SpotLight(Vector3.Zero, -Vector3.UnitY), entry));
        foreach (var entry in Items(data, "reflectionProbes")) scene.ReflectionProbes.Add(BuildLight(new ReflectionProbe(Vector3.Zero), entry));
        foreach (var entry in Items(data, "irradianceVolumes")) scene.IrradianceVolumes.Add(BuildLight(new IrradianceVolume(Vector3.Zero), entry));
        foreach (var entry in Items(data, "sounds"))
        {
            var sound = new Sound(Get(entry, "file", "")) { Name = Get(entry, "name", "Sound") };
            sound.Follow = Followed(entry);
            Apply(sound, entry["values"]);
            if (entry["variations"] is JsonArray variations)
                sound.Variations.AddRange(variations.Select(v => v?.GetValue<string>()).OfType<string>());
            SceneIds.Set(sound, Get(entry, "guid", ""));
            scene.Add(sound);
        }

        T BuildLight<T>(T light, JsonObject entry) where T : Light
        {
            light.Name = Get(entry, "name", light.Name);
            light.Follow = Followed(entry);
            Apply(light, entry["values"]);
            SceneIds.Set(light, Get(entry, "guid", ""));
            return light;
        }

        GameObject? Followed(JsonObject entry) =>
            !entry.ContainsKey("follow") ? null
            : numbered.TryGetValue(Get(entry, "follow", 0), out var target) ? target
            : throw new SceneFileException($"'{Get(entry, "name", "")}' follows an object that is not in the scene.");
    }

    private static void BuildEnvironment(Scene scene, JsonObject data)
    {
        if (data["sun"] is JsonObject sun) Apply(scene.Sun = new Sun(), sun);
        if (data["wind"] is JsonObject wind) Apply(scene.Wind = new Wind(), wind);
        if (data["rain"] is JsonObject rain) Apply(scene.Rain = new Rain(), rain);
        scene.Fog = Get(data, "fog", scene.Fog);
        scene.PuddleLevel = Get(data, "puddleLevel", scene.PuddleLevel);
        scene.AmbientColor = Get(data, "ambientColor", scene.AmbientColor);
        scene.AmbientIntensity = Get(data, "ambientIntensity", scene.AmbientIntensity);

        if (data["sky"] is not JsonObject sky) return;
        if (sky["physical"] is JsonObject physical)
        {
            var atmosphere = new PhysicalSky();
            Apply(atmosphere, physical);
            if (sky["clouds"] is JsonObject clouds) Apply(atmosphere.Clouds = new CloudLayer(), clouds);
            scene.Skybox = new Skybox(atmosphere);
        }
        else if (Get(sky, "cubemap", "") is { Length: > 0 } folder)
        {
            var cubemap = Cubemap.TryFromFolder(ModelCache.ResolvePath(folder));
            scene.Skybox = new Skybox(cubemap) { MissingCubemap = cubemap == null ? folder : null };
        }
        else scene.Skybox = new Skybox();

        Apply(scene.Skybox, sky["gradient"]);
        if (sky["shader"] is JsonObject shader)
            ApplyShader(scene.Skybox.CustomShader = new ScreenShaderUse(Get(shader, "name", "")), shader);
    }

    private static void ApplyShader(ScreenShaderUse use, JsonObject data)
    {
        use.Enabled = Get(data, "enabled", true);
        if (data["values"] is JsonObject values)
            foreach (var (name, _) in values) use.Set(name, Get(values, name, Vector4.Zero));
        if (data["textures"] is JsonObject textures)
            foreach (var (name, _) in textures) use.SetTexture(name, Get(textures, name, ""));
    }

    private static GrassLayer BuildGrass(JsonObject data)
    {
        var grass = new GrassLayer();
        var values = Object(data["values"] ?? new JsonObject(), "grass");
        Apply(grass, values);
        grass.UseSceneWind = Get(values, nameof(GrassLayer.UseSceneWind), false);   // each of the wind settings turns it off
        if (Get(data, "data", "") is { Length: > 0 } file) grass.LoadData(file);
        return grass;
    }

    private static FluidVolume BuildFluid(JsonObject data)
    {
        var values = Object(data["values"], "fluid");
        var at = Get(values, nameof(FluidVolume.Position), Vector3.Zero);
        var fluid = new FluidVolume(at.X, at.Y, at.Z, Get(values, nameof(FluidVolume.Width), 0f), Get(values, nameof(FluidVolume.Depth), 0f),
            Get(values, nameof(FluidVolume.CellSize), 0.25f)) { Name = Get(data, "name", "Water") };
        // The box is made: setting it again would lay the grid out anew
        foreach (var (name, value) in values)
            if (name is not (nameof(FluidVolume.Position) or nameof(FluidVolume.Width) or nameof(FluidVolume.Depth) or nameof(FluidVolume.CellSize)))
                Apply(fluid, name, value);
        foreach (var entry in Items(data, "sources"))
        {
            var source = new FluidSource();
            Apply(source, entry);
            fluid.Sources.Add(source);
        }
        if (Get(data, "data", "") is { Length: > 0 } file) fluid.LoadWaterFile(file);
        return fluid;
    }

    // ---- objects ---------------------------------------------------------------------------------

    private static GameObject BuildObject(JsonObject data, Dictionary<int, GameObject> numbered, bool reportMissing)
    {
        var mesh = Object(data["mesh"], "mesh");
        GameObject obj;
        if (Get(mesh, "model", "") is { Length: > 0 } model)
        {
            var loaded = Model.TryLoad(model);
            obj = new GameObject(loaded ?? Model.FromMesh(Primitives.Cube()));
            if (loaded == null) obj.MissingModel = (obj.Model, model);
        }
        else if (Get(mesh, "primitive", "") is { Length: > 0 } recipe)
            obj = new GameObject(Prefab.FromRecipe(recipe) ?? throw new SceneFileException($"Unknown shape '{recipe}'."));
        else if (Get(mesh, "data", "") is { Length: > 0 } file)
            obj = new GameObject(Mesh.LoadData(file));
        else throw new SceneFileException($"The object '{Get(data, "name", "")}' has no mesh.");

        Apply(obj, data, numbered, reportMissing);
        return obj;
    }

    /// <summary>Everything of an object but its mesh.</summary>
    private static void Apply(GameObject obj, JsonObject data, Dictionary<int, GameObject> numbered, bool reportMissing)
    {
        if (data.ContainsKey("id")) numbered[Get(data, "id", 0)] = obj;
        SceneIds.Set(obj, Get(data, "guid", ""));
        obj.Name = Get(data, "name", obj.Name);
        obj.Tag = Get(data, "tag", "");
        if (data.ContainsKey("prefab")) obj.PrefabName = Get(data, "prefab", "");
        obj.Position = Get(data, "position", Vector3.Zero);
        obj.EulerAngles = Get(data, "rotation", Vector3.Zero);
        obj.Scale = Get(data, "scale", Vector3.One);
        obj.Collision = Get(data, "collision", CollisionMode.Mesh);
        foreach (var flag in Flags) flag.Set(obj, Get(data, flag.Key, flag.Default));

        Apply(obj.Material, data["material"]);
        if (Get(data, "texture", "") is { Length: > 0 } texture) SetTexture(obj.Material, texture, obj.Name);
        if (data["shader"] is JsonObject shader)
        {
            obj.SetShader(Get(shader, "name", ""));
            if (shader["values"] is JsonObject values)
                foreach (var (name, _) in values)
                {
                    var v = Get(values, name, Vector3.Zero);
                    obj.SetShaderParam(name, v.X, v.Y, v.Z);
                }
            if (shader["textures"] is JsonObject textures)
                foreach (var (name, _) in textures) obj.SetShaderTexture(name, Get(textures, name, ""));
        }
        // The file is the truth where it can be read (the editor); the values above are what a game has
        if (Get(data, "materialAsset", "") is { Length: > 0 } asset) MaterialLibrary.Link(obj.Material, asset);
        if (data["foliage"] is JsonObject foliage) Apply(obj.Foliage = new FoliageSway(), foliage);

        foreach (var entry in Items(data, "scripts"))
            AddScript(obj, Get(entry, "type", ""), entry["values"] as JsonObject ?? new JsonObject(), reportMissing);
        foreach (var child in Items(data, "children")) obj.AddChild(BuildObject(child, numbered, reportMissing));
    }

    internal static void SetTexture(Material material, string texture, string owner)
    {
        // The one texture made in code: Texture.Checkerboard(512, 16, (200, 200, 200), (120, 125, 120))
        if (texture.StartsWith("Texture.Checkerboard(", StringComparison.Ordinal))
        {
            var n = Regex.Matches(texture, @"\d+").Select(m => int.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (n.Length != 8) throw new SceneFileException($"Unknown texture '{texture}'.");
            material.DiffuseMap = (Texture.Checkerboard(n[0], n[1], ((byte)n[2], (byte)n[3], (byte)n[4]), ((byte)n[5], (byte)n[6], (byte)n[7])));
            return;
        }
        try
        {
            material.DiffuseMap = ModelCache.GetTexture(texture);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Log.Warn($"'{owner}': texture '{texture}' could not be loaded: {e.Message}");
            material.MissingTexture = texture;
        }
    }

    // ---- scripts ---------------------------------------------------------------------------------

    /// <summary>Attaches the script class <paramref name="type"/> with its settings, or a <see cref="MissingScript"/> that keeps them.</summary>
    private static void AddScript(GameObject obj, string type, JsonObject values, bool reportMissing)
    {
        if (Prefab.ScriptTypeResolver(type) is not { IsAbstract: false } found)
        {
            obj.AddScript(new MissingScript { TypeName = type, Values = values.ToJsonString() });
            if (reportMissing) Log.Warn($"'{obj.Name}': the script '{type}' does not exist, so it does nothing.");
            return;
        }
        var script = obj.AddScript(found);
        ApplyScript(script, values);
        if (reportMissing && script.UnknownValues is { } unknown)
            Log.Warn($"'{obj.Name}': the script '{type}' has no setting {string.Join(", ", unknown.Select(v => $"'{v.Key}'"))}.");
    }

    /// <summary>Gives a script its saved settings. Those it does not have (or no longer understands) go to <see cref="Script.UnknownValues"/>.</summary>
    internal static void ApplyScript(Script script, JsonObject values)
    {
        foreach (var (name, value) in values)
        {
            if (value == null) continue;
            var setting = ParameterAccess.Find(script, name);
            if (setting != null && setting.Name != name && values.ContainsKey(setting.Name)) continue;   // saved under its new name too
            if (setting?.TrySet(ToValue(value)) != true) (script.UnknownValues ??= new JsonObject())[name] = value.DeepClone();
        }
    }

    // ---- the game UI -----------------------------------------------------------------------------

    internal static void BuildUi(UiCanvas canvas, JsonObject data)
    {
        canvas.Scale = Get(data, "scale", 1f);
        foreach (var element in Items(data, "elements")) canvas.Add(BuildElement(element));
    }

    private static UiElement BuildElement(JsonObject data)
    {
        var element = UiElement.Create(Get(data, "kind", UiKind.Panel));
        element.Name = Get(data, "name", "");
        element.Text = Get(data, "text", element.Text);
        element.Hint = Get(data, "hint", element.Hint);
        element.Action = Get(data, "action", element.Action);
        element.ImagePath = Get(data, "image", element.ImagePath);
        Apply(element, data["values"]);
        foreach (var entry in Items(data, "props"))
        {
            UiProp prop = Get(entry, "type", "") switch
            {
                nameof(CornerProp) => new CornerProp(),
                nameof(GradientProp) => new GradientProp(),
                var type => throw new SceneFileException($"Unknown UI property '{type}'."),
            };
            Apply(prop, entry["values"]);
            element.Props.Add(prop);
        }
        foreach (var child in Items(data, "children")) element.Add(BuildElement(child));
        return element;
    }

    // ---- values ----------------------------------------------------------------------------------

    /// <summary>Settings of the engine's own classes, by name. One this version does not have is skipped.</summary>
    private static void Apply(object target, JsonNode? values)
    {
        if (values == null) return;
        foreach (var (name, value) in Object(values, target.GetType().Name)) Apply(target, name, value);
    }

    private static void Apply(object target, string name, JsonNode? value)
    {
        if (!ParameterAccess.TrySet(target, name, ToValue(value))) Log.Warn($"{target.GetType().Name} has no setting '{name}': skipped.");
    }

    /// <summary>A setting as JSON: a number, true/false, text (also for enums) or a list of numbers (vectors and colours).</summary>
    internal static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        float f => Number(f),
        double d => Number((float)d),
        int i => JsonValue.Create(i),
        bool b => JsonValue.Create(b),
        string s => JsonValue.Create(s),
        Enum e => JsonValue.Create(e.ToString()),
        Vector2 v => Numbers(v.X, v.Y),
        Vector3 v => Numbers(v.X, v.Y, v.Z),
        Vector4 v => Numbers(v.X, v.Y, v.Z, v.W),
        Color4 c => Numbers(c.R, c.G, c.B, c.A),
        float[] list => Numbers(list),
        _ => throw new NotSupportedException($"Cannot save a {value.GetType().Name} in a scene."),
    };

    // JSON has no NaN and no infinity
    private static JsonNode Number(float value) => JsonValue.Create(float.IsFinite(value) ? value : 0f);

    private static JsonArray Numbers(params float[] values) => new(values.Select(v => (JsonNode?)Number(v)).ToArray());

    /// <summary>The reverse of <see cref="ToNode"/>: something <see cref="ParameterAccess"/> can convert.</summary>
    internal static object? ToValue(JsonNode? node) => node switch
    {
        JsonArray list => list.Select(v => v is JsonValue n && n.TryGetValue(out float f) ? f
            : throw new SceneFileException($"'{list.ToJsonString()}' is not a list of numbers.")).ToArray(),
        JsonValue value when value.TryGetValue(out bool b) => b,
        JsonValue value when value.TryGetValue(out string? s) => s,
        JsonValue value when value.TryGetValue(out int i) => i,   // before float, which cannot hold every int
        JsonValue value when value.TryGetValue(out float f) => f,
        _ => null,
    };

    /// <summary>The value called <paramref name="key"/>, or <paramref name="fallback"/> when the file does not have it.</summary>
    private static T Get<T>(JsonObject data, string key, T fallback)
    {
        if (data[key] is not { } node) return fallback;
        return ParameterAccess.TryConvert(ToValue(node), typeof(T), out var value) ? (T)value!
            : throw new SceneFileException($"'{key}' should be a {typeof(T).Name}, not {node.ToJsonString()}.");
    }

    private static JsonObject Object(JsonNode? node, string what) =>
        node as JsonObject ?? throw new SceneFileException($"The settings of '{what}' are missing or damaged.");

    private static IEnumerable<JsonObject> Items(JsonObject data, string key) => data[key] switch
    {
        null => Enumerable.Empty<JsonObject>(),
        JsonArray list => list.Select(item => Object(item, key)),
        _ => throw new SceneFileException($"'{key}' should be a list."),
    };
}
