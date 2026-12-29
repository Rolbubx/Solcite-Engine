using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Material files: <c>&lt;name&gt;.material</c>, anywhere in the project's assets, holds a surface's settings, texture and
/// shader. Objects linked to one (<see cref="Material.Asset"/>) each keep a copy of its values, so nothing changes for
/// the renderer, and the editor copies the file into them again whenever it changes. A game has no material files: its
/// scenes hold the values.
/// </summary>
internal static class MaterialLibrary
{
    public const string Extension = ".material";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string? _indexed;
    private static DateTime _scanned;
    private static Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DateTime stamp, string state)> States = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forgets what was read, after files were created, moved or deleted.</summary>
    public static void Refresh() => _indexed = null;

    private static Dictionary<string, string> Files
    {
        get
        {
            string? root = ModelCache.ProjectAssets;
            if (root == _indexed && (DateTime.UtcNow - _scanned).TotalSeconds < 1) return _files;
            _indexed = root;
            _scanned = DateTime.UtcNow;
            _files = new(StringComparer.OrdinalIgnoreCase);
            if (root != null && Directory.Exists(root))
                foreach (var file in Directory.EnumerateFiles(root, "*" + Extension, SearchOption.AllDirectories))
                    _files.TryAdd(Path.GetFileNameWithoutExtension(file), file);
            return _files;
        }
    }

    public static IEnumerable<string> Names => Files.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

    public static string? FindFile(string name) => Files.TryGetValue(name, out var file) && File.Exists(file) ? file : null;

    /// <summary>
    /// What the file of material <paramref name="name"/> says, in the form <see cref="Capture"/> gives (so the two can
    /// be compared). Null if there is no such file or it cannot be read.
    /// </summary>
    public static string? State(string name)
    {
        if (FindFile(name) is not { } file) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(file);
            if (States.TryGetValue(file, out var cached) && cached.stamp == stamp) return cached.state;
            var material = new Material();
            Apply(material, JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new JsonException("not a material"), name);
            string state = Capture(material);
            States[file] = (stamp, state);
            return state;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or SceneFileException or InvalidOperationException)
        {
            Log.Warn($"Material '{name}' could not be read: {e.Message}");
            States[file] = (File.GetLastWriteTimeUtc(file), "");
            return null;
        }
    }

    /// <summary>Links <paramref name="material"/> to the file <paramref name="name"/> and gives it the file's values, if there is one.</summary>
    public static void Link(Material material, string name)
    {
        material.Asset = name;
        if (State(name) is { Length: > 0 } state) Apply(material, (JsonObject)JsonNode.Parse(state)!, name);
    }

    /// <summary>Writes a material's values as the file <paramref name="file"/>.</summary>
    public static void Save(string file, string state)
    {
        File.WriteAllText(file, JsonNode.Parse(state)!.ToJsonString(Readable) + "\n");
        States.Remove(file);
    }

    /// <summary>The values a material file holds, as text: settings that differ from the defaults, texture and shader.</summary>
    public static string Capture(Material material)
    {
        var data = new JsonObject();
        var defaults = new Material();
        var settings = new JsonObject();
        foreach (var parameter in ParameterAccess.Describe(material))
            if (!Equals(parameter.Value, ParameterAccess.Get(defaults, parameter.Name)))
                settings[parameter.Name] = SceneFile.ToNode(parameter.Value);
        if (settings.Count > 0) data["material"] = settings;

        if (material.DiffuseMap is { } texture)
        {
            if (texture.Origin is { } origin) data["texture"] = origin;
            else if (texture.Path is { } path && !path.StartsWith('<')) data["texture"] = Portable(path);
        }
        else if (material.MissingTexture is { } missing) data["texture"] = missing;

        if (material.CustomShader.Length > 0)
        {
            var shader = new JsonObject { ["name"] = material.CustomShader };
            var values = new JsonObject();
            foreach (var (name, v) in material.ShaderParams.OrderBy(p => p.Key, StringComparer.Ordinal))
                values[name] = SceneFile.ToNode(v.Xyz);
            var textures = new JsonObject();
            foreach (var (name, path) in material.ShaderTextures.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (path.Length > 0) textures[name] = Portable(path);
            if (values.Count > 0) shader["values"] = values;
            if (textures.Count > 0) shader["textures"] = textures;
            data["shader"] = shader;
        }
        return data.ToJsonString();
    }

    /// <summary>Replaces everything a material file holds in <paramref name="material"/> with what <paramref name="data"/> says.</summary>
    public static void Apply(Material material, JsonObject data, string owner)
    {
        ParameterAccess.CopyValues(new Material(), material);
        if (data["material"] is JsonObject settings)
            foreach (var (name, value) in settings) ParameterAccess.TrySet(material, name, SceneFile.ToValue(value));

        material.DiffuseMap = null;
        material.MissingTexture = null;
        if (data["texture"]?.GetValue<string>() is { Length: > 0 } texture) SceneFile.SetTexture(material, texture, owner);

        foreach (var name in material.ShaderParams.Keys.ToList()) material.ClearShaderParam(name);
        foreach (var name in material.ShaderTextures.Keys.ToList()) material.ClearShaderTexture(name);
        var shader = data["shader"] as JsonObject;
        material.CustomShader = shader?["name"]?.GetValue<string>() ?? "";
        if (shader?["values"] is JsonObject values)
            foreach (var (name, value) in values)
                if (value is JsonArray { Count: 3 } v)
                    material.SetShaderParam(name, v[0]!.GetValue<float>(), v[1]!.GetValue<float>(), v[2]!.GetValue<float>());
        if (shader?["textures"] is JsonObject textures)
            foreach (var (name, path) in textures) material.SetShaderTexture(name, path?.GetValue<string>() ?? "");
    }

    /// <summary>The project's files are written as <c>Assets/...</c>, so a material means the same on every computer.</summary>
    internal static string Portable(string path)
    {
        if (!Path.IsPathRooted(path)) return path.Replace('\\', '/');
        string full = Path.GetFullPath(AssetMoves.Follow(path));
        foreach (var (folder, prefix) in new[] { (ModelCache.ProjectGameAssets, "Assets/Game/"), (ModelCache.ProjectAssets, "Assets/") })
        {
            if (folder == null) continue;
            string relative = Path.GetRelativePath(Path.GetFullPath(folder), full);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative)) return prefix + relative.Replace('\\', '/');
        }
        return path;
    }

    /// <summary>After files moved in the Project panel: the material files that name one of them say where it is now.</summary>
    public static void FollowMoves()
    {
        Refresh();
        foreach (var file in Files.Values.ToList())
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject data) continue;
                bool changed = Follow(data, "texture");
                if (data["shader"]?["textures"] is JsonObject textures)
                    foreach (var name in textures.Select(t => t.Key).ToList()) changed |= Follow(textures, name);
                if (changed) Save(file, data.ToJsonString());
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log.Warn($"Could not update {Path.GetFileName(file)}: {e.Message}");
            }
        }
    }

    private static bool Follow(JsonObject data, string key)
    {
        if (data[key]?.GetValue<string>() is not { } path || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            || ModelCache.ProjectAssets is not { } assets) return false;
        string was = Path.GetFullPath(Path.Combine(assets, path["Assets/".Length..]));
        string now = AssetMoves.Follow(was);
        if (now == was) return false;
        data[key] = Portable(now);
        return true;
    }
}
