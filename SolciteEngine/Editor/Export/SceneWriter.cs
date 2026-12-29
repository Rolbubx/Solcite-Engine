using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Scripting;
using SolciteEngine.UI;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Writes a scene (or the game UI) as the JSON that <see cref="SceneFile"/> reads, and ships the files it uses: models,
/// textures, sounds and shaders are copied, big data (terrains, grass, water, baked meshes) goes to binary files.
/// </summary>
public static class SceneWriter
{
    // ---- the scene -------------------------------------------------------------------------------

    public static JsonObject Write(ExportContext context)
    {
        var scene = context.Scene;
        NumberFollowed(context);

        var data = new JsonObject { ["format"] = SceneFile.FormatVersion };
        if (scene.CustomCollisions) data["customCollisions"] = true;
        if (scene.Gravity != new Vector3(0f, -9.81f, 0f)) data["gravity"] = SceneFile.ToNode(scene.Gravity);
        data["environment"] = Environment(context);

        // All values are written (not only changes), so what the editor shows wins over the start-up code
        var volume = new JsonObject();
        foreach (var (effect, parameter, value) in scene.Volume.Values)
        {
            if (value == null) continue;
            if (volume[effect] is not JsonObject settings) volume[effect] = settings = new JsonObject();
            settings[parameter] = SceneFile.ToNode(value);
        }
        data["volume"] = volume;
        AddList(data, "screenShaders", scene.Volume.ScreenShaders, use => Shader(context, use, "screen shader"));

        AddList(data, "terrains", scene.Terrains, terrain => Terrain(context, terrain));
        if (scene.Grass is { } grass)
        {
            var entry = new JsonObject { ["guid"] = SceneIds.Of(grass), ["values"] = Values(grass, new GrassLayer()) };
            if (grass.Count > 0) entry["data"] = Data(context, "Grass", "Grass.grass", grass.SaveData);
            data["grass"] = entry;
        }
        AddList(data, "objects", scene.Roots.Where(r => IsSaved(context, r)), root => Object(context, root));

        AddList(data, "waters", scene.Waters, water =>
        {
            context.Waters++;
            return new JsonObject { ["guid"] = SceneIds.Of(water), ["name"] = water.Name, ["values"] = Values(water, null, nameof(Water.Level)) };
        });
        AddList(data, "fluids", scene.Fluids, fluid => Fluid(context, fluid));

        AddList(data, "pointLights", scene.PointLights, light => Light(context, light));
        AddList(data, "spotLights", scene.SpotLights, light => Light(context, light));
        AddList(data, "reflectionProbes", scene.ReflectionProbes, light => Light(context, light));
        AddList(data, "irradianceVolumes", scene.IrradianceVolumes, light => Light(context, light));
        AddList(data, "sounds", scene.Sounds, sound => Sound(context, sound));
        return data;
    }

    private static JsonObject Environment(ExportContext context)
    {
        var scene = context.Scene;
        var data = new JsonObject();
        if (scene.Sun is { } sun)
        {
            // The last two are obsolete
            var skip = new List<string> { nameof(Sun.AutoPosition), nameof(Sun.ShadowSize), nameof(Sun.ShadowCenter) };
            if (sun.AutoPosition) skip.Add(nameof(Sun.Direction));
            data["sun"] = Values(sun, new Sun(), skip.ToArray());
            if (!sun.AutoPosition) data["sun"]![nameof(Sun.Direction)] = SceneFile.ToNode(sun.Direction);
        }
        data["wind"] = Values(scene.Wind, new Wind());
        if (scene.Rain is { } rain) data["rain"] = Values(rain, new Rain());
        if (scene.Fog != 0f) data["fog"] = SceneFile.ToNode(scene.Fog);
        if (scene.PuddleLevel != 0f) data["puddleLevel"] = SceneFile.ToNode(scene.PuddleLevel);
        data["ambientColor"] = SceneFile.ToNode(scene.AmbientColor);
        data["ambientIntensity"] = SceneFile.ToNode(scene.AmbientIntensity);

        if (scene.Skybox is not { } skybox) return data;
        var sky = new JsonObject();
        if (skybox.Physical is { } physical)
        {
            sky["physical"] = Values(physical, new PhysicalSky());
            if (physical.Clouds is { } clouds) sky["clouds"] = Values(clouds, new CloudLayer(), "Storminess");   // it follows the rain
        }
        else if (skybox.MissingCubemap is { } missing) sky["cubemap"] = missing;
        else if (skybox.Cubemap?.SourceDirectory is { } directory)
        {
            if (context.Paths.ToProjectRelative(directory) is { } relative) sky["cubemap"] = relative;
            else context.Warnings.Add($"Scene '{scene.Name}': the skybox folder '{directory}' is outside the project, so it was left out.");
        }
        using (var defaults = new Skybox()) sky["gradient"] = Values(skybox, defaults);
        if (skybox.CustomShader is { } use) sky["shader"] = Shader(context, use, "sky shader");
        data["sky"] = sky;
        return data;
    }

    private static JsonObject Shader(ExportContext context, ScreenShaderUse use, string what)
    {
        if (!ShipShader(context, use.Name))
            context.Warnings.Add($"Scene '{context.Scene.Name}': {what} '{use.Name}{ShaderLibrary.Extension}' not found, so the game runs without it.");
        var data = new JsonObject { ["name"] = use.Name };
        if (!use.Enabled) data["enabled"] = false;
        AddMap(data, "values", use.Values, v => SceneFile.ToNode(v));
        AddMap(data, "textures", use.Textures.Where(t => t.Value.Length > 0), path => ShipImage(context, path, $"Shader '{use.Name}'"));
        return data;
    }

    private static JsonObject Terrain(ExportContext context, Terrain terrain)
    {
        context.Terrains++;
        var data = new JsonObject
        {
            ["guid"] = SceneIds.Of(terrain),
            ["width"] = SceneFile.ToNode(terrain.Width),
            ["depth"] = SceneFile.ToNode(terrain.Depth),
            ["resolution"] = terrain.Resolution,
            ["data"] = Data(context, "Terrains", Identifier(terrain.Object.Name) + ".terrain", terrain.SaveData),
            ["object"] = Common(context, terrain.Object),
        };
        if (terrain.HasOwnLayers)
        {
            var layers = new JsonArray();
            foreach (var layer in terrain.Layers)
            {
                string image = layer.Texture.StartsWith(TerrainTextures.Builtin, StringComparison.OrdinalIgnoreCase)
                    ? layer.Texture
                    : ShipImage(context, layer.Texture, $"Terrain '{terrain.Object.Name}'");
                layers.Add((JsonNode)new JsonObject { ["name"] = layer.Name, ["texture"] = image, ["size"] = SceneFile.ToNode(layer.TileSize) });
            }
            data["layers"] = layers;
        }
        return data;
    }

    private static JsonObject Fluid(ExportContext context, FluidVolume fluid)
    {
        context.Waters++;
        var data = new JsonObject { ["guid"] = SceneIds.Of(fluid), ["name"] = fluid.Name, ["values"] = Values(fluid, null) };
        AddList(data, "sources", fluid.Sources, source => Values(source, null));
        // Where the water is when the game starts
        if (fluid.TotalVolume > 0) data["data"] = Data(context, "Water", Identifier(fluid.Name) + ".fluid", fluid.SaveWaterFile);
        return data;
    }

    private static JsonObject Light(ExportContext context, Light light)
    {
        var data = new JsonObject { ["guid"] = SceneIds.Of(light), ["name"] = light.Name };
        AddFollow(context, data, light.Follow);
        data["values"] = Values(light, null);
        return data;
    }

    private static JsonObject Sound(ExportContext context, Sound sound)
    {
        context.Sounds++;
        string file = sound.File;
        if (file.Length > 0)
        {
            if (context.Assets.ShipFile(file, "Sounds") is { } shipped) file = shipped;
            else context.Warnings.Add($"Sound '{sound.Name}': the file '{sound.File}' was not found, so it cannot be shipped.");
        }
        var data = new JsonObject { ["guid"] = SceneIds.Of(sound), ["name"] = sound.Name, ["file"] = file };
        AddList(data, "variations", sound.Variations.Where(v => !string.IsNullOrWhiteSpace(v)), variation =>
        {
            if (context.Assets.ShipFile(variation, "Sounds") is { } shippedVariation) return JsonValue.Create(shippedVariation);
            context.Warnings.Add($"Sound '{sound.Name}': the file '{variation}' was not found, so it cannot be shipped.");
            return JsonValue.Create(variation);
        });
        AddFollow(context, data, sound.Follow);
        data["values"] = Values(sound, new Sound());
        return data;
    }

    // ---- objects ---------------------------------------------------------------------------------

    private static bool IsSaved(ExportContext context, GameObject obj) =>
        !obj.EditorOnly && !obj.IsDestroyed && !context.Scene.Terrains.Any(t => t.Object == obj);

    /// <summary>Gives a number to every object that a light or a sound is attached to.</summary>
    private static void NumberFollowed(ExportContext context)
    {
        var scene = context.Scene;
        var followed = scene.PointLights.Cast<Light>().Concat(scene.SpotLights).Concat(scene.ReflectionProbes).Concat(scene.IrradianceVolumes)
            .Select(l => l.Follow).Concat(scene.Sounds.Select(s => s.Follow)).OfType<GameObject>().ToHashSet();
        foreach (var obj in scene.Traverse())
            if (followed.Contains(obj) && !obj.EditorOnly) context.Numbers[obj] = context.Numbers.Count + 1;
    }

    private static void AddFollow(ExportContext context, JsonObject data, GameObject? target)
    {
        if (target != null && context.Numbers.TryGetValue(target, out int number)) data["follow"] = number;
    }

    private static JsonObject Object(ExportContext context, GameObject obj)
    {
        var data = Common(context, obj);
        data["mesh"] = Mesh(context, obj);
        return data;
    }

    /// <summary>Everything of an object but its mesh.</summary>
    private static JsonObject Common(ExportContext context, GameObject obj)
    {
        context.Objects++;
        var data = new JsonObject { ["guid"] = SceneIds.Of(obj), ["name"] = obj.Name };
        if (context.Numbers.TryGetValue(obj, out int number)) data["id"] = number;
        if (obj.Tag.Length > 0) data["tag"] = obj.Tag;
        if (obj.PrefabName != null) data["prefab"] = obj.PrefabName;
        if (obj.Position != Vector3.Zero) data["position"] = SceneFile.ToNode(obj.Position);
        if (obj.EulerAngles != Vector3.Zero) data["rotation"] = SceneFile.ToNode(obj.EulerAngles);
        if (obj.Scale != Vector3.One) data["scale"] = SceneFile.ToNode(obj.Scale);
        if (obj.OwnCollision != CollisionMode.Mesh) data["collision"] = SceneFile.ToNode(obj.OwnCollision);
        foreach (var flag in SceneFile.Flags)
            if (flag.Get(obj) != flag.Default) data[flag.Key] = !flag.Default;

        var material = obj.Material;
        if (material.Asset.Length > 0) data["materialAsset"] = material.Asset;
        if (Values(material, new Material()) is { Count: > 0 } settings) data["material"] = settings;
        if (material.DiffuseMap is { } texture)
        {
            if (texture.Origin != null) data["texture"] = texture.Origin;
            else if (texture.Path is { } path && !path.StartsWith('<')) data["texture"] = ShipImage(context, path, $"'{obj.Name}'");   // <memory>: made in code
            else context.Warnings.Add($"'{obj.Name}': the texture is not a file, so it was left out.");
        }
        else if (material.MissingTexture is { } missing) data["texture"] = missing;

        if (material.CustomShader.Length > 0)
        {
            if (!ShipShader(context, material.CustomShader))
                context.Warnings.Add($"'{obj.Name}': shader file '{material.CustomShader}{ShaderLibrary.Extension}' not found, so the game draws it normally.");
            var shader = new JsonObject { ["name"] = material.CustomShader };
            AddMap(shader, "values", material.ShaderParams, v => SceneFile.ToNode(v.Xyz));
            AddMap(shader, "textures", material.ShaderTextures.Where(t => t.Value.Length > 0), path => ShipImage(context, path, $"'{obj.Name}'"));
            data["shader"] = shader;
        }
        if (obj.Foliage is { } foliage) data["foliage"] = Values(foliage, new FoliageSway());

        AddList(data, "scripts", obj.Scripts, script => Script(context, obj, script));
        AddList(data, "children", obj.Children.Where(c => IsSaved(context, c)), child => Object(context, child));
        return data;
    }

    private static JsonObject Mesh(ExportContext context, GameObject obj)
    {
        var model = obj.Model;
        if (obj.MissingModel is { } missing && missing.Placeholder == model)
        {
            context.Warnings.Add($"'{obj.Name}': the model '{missing.Path}' is still missing; a cube stands in for it.");
            return new JsonObject { ["model"] = missing.Path };
        }
        if (model.SourcePath != null)
        {
            if (context.Assets.ShipModel(model) is { } path) return new JsonObject { ["model"] = path };
            context.Warnings.Add($"'{obj.Name}': model file '{model.SourcePath}' could not be shipped; the object was baked from its mesh.");
        }

        var mesh = model.Parts[0].Mesh;
        if (model.Parts.Count == 1 && mesh.Origin is { } origin && Prefab.FromRecipe(origin) is { } same)
        {
            same.Dispose();
            return new JsonObject { ["primitive"] = origin };
        }

        // No file and no recipe: ship the vertices themselves
        if (model.Parts.Count > 1)
            context.Warnings.Add($"'{obj.Name}' has {model.Parts.Count} parts and no model file; only the first part was saved.");
        return new JsonObject { ["data"] = Data(context, "Meshes", Identifier(obj.Name) + ".mesh", mesh.SaveData) };
    }

    private static JsonObject Script(ExportContext context, GameObject obj, Script script)
    {
        if (script is MissingScript missing)
        {
            context.Warnings.Add($"'{obj.Name}': the script '{missing.TypeName}' does not exist; its settings are kept.");
            JsonNode? kept = null;
            try { kept = JsonNode.Parse(missing.Values); }
            catch (JsonException e) { throw new IOException($"'{obj.Name}': the settings of the missing script '{missing.TypeName}' are not valid JSON ({e.Message})."); }
            return new JsonObject { ["type"] = missing.TypeName, ["values"] = kept };
        }

        var type = script.GetType();
        object? defaults = null;
        try { defaults = Activator.CreateInstance(type); } catch (MissingMethodException) { }
        var values = Values(script, defaults);
        if (script is Decal decal)
        {
            ShipSetting(nameof(Decal.Texture), decal.Texture);
            ShipSetting(nameof(Decal.NormalMap), decal.NormalMap);
        }
        else if (script is ParticleSystem particles) ShipSetting(nameof(ParticleSystem.Texture), particles.Texture);

        if (script.UnknownValues is { } unknown)
            foreach (var (name, value) in unknown)
                if (!values.ContainsKey(name)) values[name] = value?.DeepClone();
        return new JsonObject { ["type"] = type.FullName, ["values"] = values };

        void ShipSetting(string name, string path)
        {
            if (!string.IsNullOrWhiteSpace(path)) values[name] = ShipImage(context, path.Trim(), $"'{obj.Name}'");
        }
    }

    // ---- the game UI -----------------------------------------------------------------------------

    public static JsonObject WriteUi(ExportContext context)
    {
        var data = new JsonObject();
        if (Math.Abs(context.Ui.Scale - 1f) > 1e-4f) data["scale"] = SceneFile.ToNode(context.Ui.Scale);
        AddList(data, "elements", context.Ui.Roots, root => Element(context, root));
        return data;
    }

    private static JsonObject Element(ExportContext context, UiElement element)
    {
        context.UiElements++;
        var defaults = UiElement.Create(element.Kind);
        var data = new JsonObject { ["kind"] = element.Kind.ToString(), ["name"] = element.Name };
        if (element.Text != defaults.Text) data["text"] = element.Text;
        if (element.Hint != defaults.Hint) data["hint"] = element.Hint;
        if (element.Action.Length > 0) data["action"] = element.Action;
        if (element.ImagePath.Length > 0) data["image"] = ShipImage(context, element.ImagePath, $"UI element '{element.Name}'", "UI");
        data["values"] = Values(element, defaults);
        AddList(data, "props", element.Props, prop => new JsonObject
        {
            ["type"] = prop.GetType().Name,
            ["values"] = Values(prop, Activator.CreateInstance(prop.GetType())),
        });
        AddList(data, "children", element.Children, child => Element(context, child));
        return data;
    }

    // ---- files -----------------------------------------------------------------------------------

    /// <summary>Ships an image and returns the game's path to it. A missing one keeps its path, so nothing is lost if it comes back.</summary>
    private static string ShipImage(ExportContext context, string path, string user, string category = "Textures")
    {
        if (context.Assets.ShipFile(path, category) is { } shipped) return shipped;
        context.Warnings.Add($"{user}: image '{path}' was not found.");
        if (!Path.IsPathRooted(path) || context.Paths.ToProjectRelative(path) is not { } relative) return path;
        const string generated = "Generated/GeneratedGame/Assets/";
        return relative.StartsWith(generated, StringComparison.OrdinalIgnoreCase) ? AssetShipper.GamePrefix + "/" + relative[generated.Length..] : relative;
    }

    /// <summary>Ships a .shader file into Assets/Shaders, where the game's shader library finds it. False if it is not found.</summary>
    private static bool ShipShader(ExportContext context, string name)
    {
        string? file = new[]
            {
                context.Paths.CustomShaders,
                Path.Combine(AppContext.BaseDirectory, "Shaders", "Custom"),
                Path.Combine(AppContext.BaseDirectory, "Assets", "Game", "Shaders"),
            }
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*" + ShaderLibrary.Extension, SearchOption.AllDirectories))
            .FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
        return file != null && context.Assets.ShipFile(file, "Shaders") != null;
    }

    /// <summary>
    /// Writes a part of the level to a file of its own. Failing stops the Save (the old one stays): a scene without its
    /// terrain is not a scene that was saved.
    /// </summary>
    internal static string Data(ExportContext context, string category, string name, Action<string> write) =>
        context.Assets.WriteData(category, name, write) ?? throw new IOException(context.Warnings.LastOrDefault() ?? $"{category}/{name} could not be written.");

    // ---- values ----------------------------------------------------------------------------------

    /// <summary>The settings of <paramref name="target"/> that differ from <paramref name="defaults"/> (all of them when null).</summary>
    private static JsonObject Values(object target, object? defaults, params string[] skip)
    {
        var values = new JsonObject();
        foreach (var parameter in ParameterAccess.Describe(target))
        {
            if (skip.Contains(parameter.Name)) continue;
            if (defaults != null && Equals(parameter.Value, ParameterAccess.Get(defaults, parameter.Name))) continue;
            values[parameter.Name] = SceneFile.ToNode(parameter.Value);
        }
        return values;
    }

    private static void AddList<T>(JsonObject data, string key, IEnumerable<T> items, Func<T, JsonNode?> write)
    {
        var list = new JsonArray(items.Select(write).ToArray());
        if (list.Count > 0) data[key] = list;
    }

    private static void AddMap<T>(JsonObject data, string key, IEnumerable<KeyValuePair<string, T>> items, Func<T, JsonNode?> write)
    {
        var map = new JsonObject();
        foreach (var (name, value) in items) map[name] = write(value);
        if (map.Count > 0) data[key] = map;
    }

    /// <summary>A file name made from an object's or a scene's name ("Tree 2" becomes "Tree2").</summary>
    public static string Identifier(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
            if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    // ---- text ------------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Indented JSON with one setting per line and vectors on a single line, so that git shows (and merges) what changed.</summary>
    public static string ToText(JsonNode node)
    {
        var sb = new StringBuilder();
        Append(sb, node, 0);
        return sb.Append('\n').ToString();
    }

    private static void Append(StringBuilder sb, JsonNode? node, int indent)
    {
        if (node is JsonObject { Count: > 0 } obj)
            Block('{', '}', obj.ToList(), pair =>
            {
                sb.Append(JsonValue.Create(pair.Key).ToJsonString(Readable)).Append(": ");
                Append(sb, pair.Value, indent + 1);
            });
        else if (node is JsonArray list && list.Any(item => item is JsonObject or JsonArray))
            Block('[', ']', list, item => Append(sb, item, indent + 1));
        else if (node is JsonArray numbers)
            sb.Append('[').AppendJoin(", ", numbers.Select(n => n?.ToJsonString(Readable) ?? "null")).Append(']');
        else sb.Append(node?.ToJsonString(Readable) ?? "null");

        void Block<T>(char open, char close, IEnumerable<T> items, Action<T> write)
        {
            sb.Append(open);
            string separator = "\n";
            foreach (var item in items)
            {
                sb.Append(separator).Append(' ', (indent + 1) * 2);
                write(item);
                separator = ",\n";
            }
            sb.Append('\n').Append(' ', indent * 2).Append(close);
        }
    }
}
