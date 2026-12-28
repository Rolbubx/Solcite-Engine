using System.Text.Json.Nodes;
using SolciteEngine.Core;

namespace SolciteEngine.Editor;

/// <summary>
/// Turns the <c>Assets/Game/...</c> paths of a saved game into what the project's scene files hold, and back: an asset
/// becomes <c>{ "ref": guid, "asset": path in S_Assets }</c>, and level data (a terrain...) <c>{ "sceneData": file }</c>.
/// An asset that is not in <c>S_Assets/</c> yet is copied into <c>S_Assets/Imported/</c>.
/// </summary>
internal sealed class AssetRefs
{
    private const string GamePrefix = "Assets/Game/", Imported = "Imported";

    private readonly ProjectPaths _project;
    private readonly string _build;
    private readonly IReadOnlyDictionary<string, string> _sources;
    private readonly Dictionary<string, string> _assets = new(StringComparer.OrdinalIgnoreCase);

    public AssetRefs(ProjectPaths project, string buildAssets, IReadOnlyDictionary<string, string> sources)
    {
        _project = project;
        _build = buildAssets;
        _sources = sources;
    }

    /// <summary>Rewrites the paths in <paramref name="node"/>. Level data is added to <paramref name="written"/>, encrypted.</summary>
    public void ToReferences(JsonNode node, string? sceneFolder, byte[] key, Dictionary<string, byte[]> written)
    {
        Rewrite(node, value =>
        {
            if (value is not JsonValue v || !v.TryGetValue(out string? path) || !path.StartsWith(GamePrefix, StringComparison.Ordinal)) return null;
            string relative = path[GamePrefix.Length..];
            string built = Path.Combine(_build, relative);
            string category = relative.Split('/')[0];

            if (sceneFolder != null && SceneStore.LevelData.Contains(category) && File.Exists(built))
            {
                string name = Path.GetFileName(built);
                written[Path.Combine(sceneFolder, "S_Objects", "Data", name)] = SecureFile.Encrypt(SecureFile.ReadAllBytes(built), key);
                return new JsonObject { ["sceneData"] = name };
            }
            return Asset(path, relative) is { } asset ? Reference(asset) : null;
        });
    }

    private JsonObject Reference(string file)
    {
        var reference = AssetDatabase.Read(file);
        if (reference == null || reference.Guid.Length == 0)
        {
            AssetDatabase.Sync(_project);
            reference = AssetDatabase.Read(file);
        }
        var data = new JsonObject();
        if (reference != null) data["ref"] = reference.Guid;
        data["asset"] = Path.GetRelativePath(_project.Assets, file).Replace('\\', '/');
        return data;
    }

    /// <summary>The file in S_Assets that the shipped <paramref name="path"/> stands for, copying it there if it is not.</summary>
    public string? Asset(string path, string relative)
    {
        if (_assets.TryGetValue(path, out var known)) return known;
        string built = Path.Combine(_build, relative);
        string source = _sources.TryGetValue(path, out var from) ? from : built;
        if (Inside(source, _project.Assets) && File.Exists(source)) return _assets[path] = Path.GetFullPath(source);
        if (!File.Exists(built)) return null;

        // A model comes with the files beside it: its whole folder is taken along
        var parts = relative.Split('/');
        string target;
        if (parts.Length > 2 && parts[0] == "Models")
        {
            string folder = Path.Combine(_build, parts[0], parts[1]);
            string into = Free(Path.Combine(_project.Assets, Imported, parts[0], parts[1]), dir => SameFolder(folder, dir), Directory.Exists);
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                Copy(file, Path.Combine(into, Path.GetRelativePath(folder, file)));
            target = Path.Combine(into, Path.Combine(parts[2..]));
        }
        else
        {
            target = Free(Path.Combine(_project.Assets, Imported, relative), file => Same(built, file), File.Exists);
            Copy(built, target);
        }
        return _assets[path] = Path.GetFullPath(target);
    }

    private static void Copy(string from, string to)
    {
        if (File.Exists(to)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to);
    }

    /// <summary><paramref name="wanted"/>, or with a number when something else is there.</summary>
    private static string Free(string wanted, Func<string, bool> same, Func<string, bool> exists)
    {
        string candidate = wanted;
        for (int i = 2; exists(candidate) && !same(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(wanted)!, $"{Path.GetFileNameWithoutExtension(wanted)}{i}{Path.GetExtension(wanted)}");
        return candidate;
    }

    internal static bool Same(string a, string b) =>
        new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    private static bool SameFolder(string from, string to) => Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)
        .All(f => Path.Combine(to, Path.GetRelativePath(from, f)) is var copy && File.Exists(copy) && Same(f, copy));

    private static bool Inside(string file, string folder) =>
        Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ---- reading ---------------------------------------------------------------------------------

    /// <summary>Where each GUID of S_Assets is now.</summary>
    public static Dictionary<string, string> Index(ProjectPaths project)
    {
        var index = new Dictionary<string, string>();
        if (!Directory.Exists(project.Assets)) return index;
        foreach (var file in Directory.EnumerateFiles(project.Assets, "*" + AssetDatabase.ReferenceExtension, SearchOption.AllDirectories))
        {
            string asset = file[..^AssetDatabase.ReferenceExtension.Length];
            if (File.Exists(asset) && AssetDatabase.Read(asset) is { Guid.Length: > 0 } reference)
                index[reference.Guid] = Path.GetRelativePath(project.Assets, asset).Replace('\\', '/');
        }
        return index;
    }

    public static void ToPaths(JsonNode node, ProjectPaths project, IReadOnlyDictionary<string, string> index, string? sceneFolder) =>
        Rewrite(node, value =>
        {
            if (value is not JsonObject o) return null;
            if (o["sceneData"]?.ToString() is { } data && sceneFolder != null)
                return JsonValue.Create(Path.Combine(sceneFolder, "S_Objects", "Data", Path.GetFileName(data)));
            if (o["asset"]?.ToString() is not { } path) return null;
            return JsonValue.Create("Assets/" + (index.TryGetValue(o["ref"]?.ToString() ?? "", out var now) ? now : path));
        });

    /// <summary>Replaces each value under <paramref name="node"/> for which <paramref name="replace"/> gives another one.</summary>
    private static void Rewrite(JsonNode node, Func<JsonNode, JsonNode?> replace)
    {
        if (node is JsonObject obj)
            foreach (var (key, value) in obj.ToList())
            {
                if (value == null) continue;
                if (replace(value) is { } other) obj[key] = other;
                else Rewrite(value, replace);
            }
        else if (node is JsonArray list)
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not { } value) continue;
                if (replace(value) is { } other) list[i] = other;
                else Rewrite(value, replace);
            }
    }
}
