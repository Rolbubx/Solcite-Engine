using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Editor;

/// <summary>
/// A project's scenes on disk, every file encrypted with the project's key:
/// <code>
/// S_Scene/scenes.json                          the order of the scenes, and the game UI
/// S_Scene/S_Main/S_Main.solcite                sun, sky, Volume...
/// S_Scene/S_Main/S_Actor/S_A_Cube.solcite      one object, with its guid and its parent's
/// S_Scene/S_Main/S_Objects/S_O_Lamp.solcite    one light, sound, water, terrain...
/// S_Scene/S_Main/S_Objects/Data/               terrain heights, grass, water, baked meshes
/// </code>
/// It takes and gives the JSON of a <see cref="SceneFile"/> scene. In the files, an asset is named by its GUID (and its
/// path in <c>S_Assets/</c>, in case the GUID is not found).
/// </summary>
public static class SceneStore
{
    public const string ListFile = "scenes.json";
    public const string Extension = ".solcite";
    private const string Actors = "S_Actor", Objects = "S_Objects", DataFolder = "Data";

    /// <summary>The lists of a scene whose entries each get a file in S_Objects.</summary>
    private static readonly string[] Lists = { "terrains", "waters", "fluids", "pointLights", "spotLights", "reflectionProbes", "irradianceVolumes", "sounds" };

    /// <summary>The folders of a saved game whose files are part of the levels (not assets the project already has).</summary>
    internal static readonly string[] LevelData = { "Terrains", "Grass", "Water", "Meshes" };

    // ---- writing ---------------------------------------------------------------------------------

    /// <summary>
    /// Writes the scenes. <paramref name="buildAssets"/> is the Assets folder of the game being saved, which the scenes'
    /// <c>Assets/Game/...</c> paths are in, and <paramref name="sources"/> says which files those were copied from.
    /// Files that did not change are left alone.
    /// </summary>
    public static void Save(ProjectPaths project, byte[] key, IReadOnlyList<(string Name, JsonObject Data)> scenes, JsonObject ui,
        string buildAssets, IReadOnlyDictionary<string, string> sources)
    {
        SecureFile.AddKey(key);
        Directory.CreateDirectory(project.Scenes);
        var assets = new AssetRefs(project, buildAssets, sources);
        var folders = FoldersById(project);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ProjectPaths.SharedScene };
        var written = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var list = new JsonArray();
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, data) in scenes)
        {
            var scene = (JsonObject)data.DeepClone();
            string id = Text(scene, "guid") ?? Guid.NewGuid().ToString("N");
            scene["guid"] = id;
            string stem = "S_" + SceneWriter.Identifier(name), folderName = stem;
            for (int i = 2; !used.Add(folderName); i++) folderName = $"{stem}_{i}";
            string folder = Path.Combine(project.Scenes, folderName);

            // A renamed scene takes its folder (and the scripts in it) along
            if (folders.Remove(id, out var old) && !string.Equals(old, folder, StringComparison.Ordinal) && !Directory.Exists(folder))
                Directory.Move(old, folder);
            kept.Add(folderName);
            Directory.CreateDirectory(project.ScriptsOf(folderName));
            Split(project, key, folder, name, scene, assets, written);
            list.Add(new JsonObject { ["name"] = name, ["guid"] = id, ["folder"] = folderName });
        }

        var game = new JsonObject { ["format"] = SceneFile.FormatVersion, ["scenes"] = list, ["ui"] = ui.DeepClone() };
        assets.ToReferences(game, null, key, written);
        written[Path.Combine(project.Scenes, ListFile)] = Encode(game, key);

        foreach (var (file, bytes) in written)
        {
            if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file + ".tmp", bytes);
            File.Move(file + ".tmp", file, overwrite: true);
        }

        // What the scenes no longer have. The list is written by then, so a deleted scene is not opened again
        foreach (var folder in Directory.GetDirectories(project.Scenes))
        {
            foreach (var file in LevelFiles(folder).ToList())
                if (!written.ContainsKey(file)) File.Delete(file);
            string folderName = Path.GetFileName(folder);
            if (folderName != ProjectPaths.SharedScene && !kept.Contains(folderName) && folders.ContainsValue(folder)) RemoveScene(project, folder);
        }
    }

    private static void Split(ProjectPaths project, byte[] key, string folder, string name, JsonObject scene, AssetRefs assets, Dictionary<string, byte[]> written)
    {
        var existing = Existing(folder);
        var actors = new List<JsonObject>();
        var things = new List<JsonObject>();
        var guids = new Dictionary<int, string>();   // the number lights and sounds follow an object by

        void Flatten(JsonObject obj, string? parent)
        {
            string id = Text(obj, "guid") ?? Guid.NewGuid().ToString("N");
            obj["guid"] = id;
            if (obj["id"] is { } number) guids[(int)number] = id;
            obj.Remove("id");
            if (parent != null) obj["parent"] = new JsonObject { ["ref"] = parent };
            var children = obj["children"] as JsonArray;
            obj.Remove("children");
            actors.Add(obj);
            foreach (var child in children?.Cast<JsonObject>().ToList() ?? new()) Flatten(child, id);
        }

        foreach (var obj in Take(scene, "objects")) Flatten(obj, null);
        foreach (var kind in Lists)
            foreach (var entry in Take(scene, kind))
            {
                entry["kind"] = kind;
                if (entry["object"] is JsonObject o && o["id"] is { } number)
                {
                    guids[(int)number] = Text(o, "guid")!;
                    o.Remove("id");
                }
                things.Add(entry);
            }
        if (scene["grass"] is JsonObject grass)
        {
            scene.Remove("grass");
            grass["kind"] = "grass";
            things.Add(grass);
        }
        foreach (var entry in things)
            if (entry["follow"] is JsonValue follow && follow.TryGetValue(out int n))
                entry["follow"] = new JsonObject { ["ref"] = guids[n] };

        WriteEntries(Path.Combine(folder, Actors), "S_A_", actors);
        WriteEntries(Path.Combine(folder, Objects), "S_O_", things);
        assets.ToReferences(scene, folder, key, written);
        written[Path.Combine(folder, Path.GetFileName(folder) + Extension)] = Encode(scene, key);

        void WriteEntries(string into, string prefix, List<JsonObject> entries)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var last = new Dictionary<string, int>();   // the order, among the children of one parent or one kind of thing
            foreach (var entry in entries)
            {
                string id = Text(entry, "guid") ?? Guid.NewGuid().ToString("N");
                entry["guid"] = id;
                existing.TryGetValue(id, out var before);

                // The order is kept while it still sorts right, so that adding or removing one changes no other file
                string group = entry["parent"]?["ref"]?.ToString() ?? Text(entry, "kind") ?? "";
                int order = last.TryGetValue(group, out int previous)
                    ? (before.Order > previous ? before.Order : previous + 1)
                    : Math.Max(before.Order, 0);
                entry["order"] = last[group] = order;

                string stem = prefix + SceneWriter.Identifier(Text(entry, "name") ?? Text(entry, "kind") ?? "Object");
                string file = before.File is { } f && Path.GetDirectoryName(f) == into && StemMatches(f, stem) && !names.Contains(Path.GetFileNameWithoutExtension(f))
                    ? Path.GetFileNameWithoutExtension(f) : stem;
                for (int i = 2; !names.Add(file); i++) file = $"{stem}_{i}";

                assets.ToReferences(entry, folder, key, written);
                written[Path.Combine(into, file + Extension)] = Encode(entry, key);
            }
        }
    }

    private static bool StemMatches(string file, string stem)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        return name == stem || name.StartsWith(stem + "_", StringComparison.Ordinal) && int.TryParse(name[(stem.Length + 1)..], out _);
    }

    /// <summary>Where each thing of a scene folder is now, and its order.</summary>
    private static Dictionary<string, (string? File, int Order)> Existing(string folder)
    {
        var found = new Dictionary<string, (string?, int)>();
        foreach (var file in EntryFiles(folder, Actors).Concat(EntryFiles(folder, Objects)))
        {
            // A file that cannot be read stops the Save: writing over it would lose what it holds
            var entry = ReadFile(file);
            if (Text(entry, "guid") is { } id) found[id] = (file, entry["order"] is { } order ? (int)order : 0);
        }
        return found;
    }

    private static Dictionary<string, string> FoldersById(ProjectPaths project)
    {
        var found = new Dictionary<string, string>();
        foreach (var folder in Directory.GetDirectories(project.Scenes))
        {
            string file = Path.Combine(folder, Path.GetFileName(folder) + Extension);
            // After a rename outside the editor the scene file keeps the old name
            file = File.Exists(file) ? file : Directory.GetFiles(folder, "*" + Extension).FirstOrDefault() ?? "";
            if (file.Length > 0 && Text(ReadFile(file), "guid") is { } id) found[id] = folder;
        }
        return found;
    }

    /// <summary>The scripts of a deleted scene move to the shared folder, and what is left of its folder goes.</summary>
    private static void RemoveScene(ProjectPaths project, string folder)
    {
        string scripts = project.ScriptsOf(Path.GetFileName(folder));
        if (Directory.Exists(scripts))
            foreach (var file in Directory.GetFiles(scripts, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(project.Scripts, Path.GetRelativePath(scripts, file));
                if (File.Exists(target)) continue;   // left where it is
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target);
            }
        if (!Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Any()) Directory.Delete(folder, recursive: true);
    }

    private static IEnumerable<string> EntryFiles(string sceneFolder, string sub)
    {
        string folder = Path.Combine(sceneFolder, sub);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*" + Extension).OrderBy(f => f, StringComparer.Ordinal) : Enumerable.Empty<string>();
    }

    /// <summary>The files a Save owns in a scene folder (never the scripts).</summary>
    internal static IEnumerable<string> LevelFiles(string sceneFolder)
    {
        string data = Path.Combine(sceneFolder, Objects, DataFolder);
        return Directory.EnumerateFiles(sceneFolder, "*" + Extension)
            .Concat(EntryFiles(sceneFolder, Actors)).Concat(EntryFiles(sceneFolder, Objects))
            .Concat(Directory.Exists(data) ? Directory.EnumerateFiles(data) : Enumerable.Empty<string>());
    }

    // ---- reading ---------------------------------------------------------------------------------

    /// <summary>
    /// The game list (as <see cref="SceneFile.Load"/> takes it) and the JSON of each scene. Throws a
    /// <see cref="SceneFileException"/> when a file is missing, damaged or cannot be decrypted.
    /// </summary>
    public static (JsonObject Game, Func<string, JsonObject> Scene) Load(ProjectPaths project)
    {
        var index = AssetRefs.Index(project);
        var game = SceneFile.Upgrade(ReadFile(Path.Combine(project.Scenes, ListFile)), ListFile);
        AssetRefs.ToPaths(game, project, index, null);
        var scenes = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var entry in (game["scenes"] as JsonArray ?? new()).Cast<JsonObject>())
        {
            string folderName = Text(entry, "folder") ?? "";
            string folder = Path.Combine(project.Scenes, folderName);
            entry["file"] = folderName;
            scenes[folderName] = Join(project, folder, index);
        }
        return (game, file => SceneFile.Upgrade((JsonObject)scenes[file].DeepClone(), file));
    }

    private static JsonObject Join(ProjectPaths project, string folder, IReadOnlyDictionary<string, string> index)
    {
        var scene = ReadFile(Path.Combine(folder, Path.GetFileName(folder) + Extension));
        AssetRefs.ToPaths(scene, project, index, folder);

        List<JsonObject> Entries(string sub) => EntryFiles(folder, sub).Select(ReadFile)
            .OrderBy(e => e["order"] is { } o ? (int)o : 0).ThenBy(e => Text(e, "guid"), StringComparer.Ordinal).ToList();

        var actors = Entries(Actors);
        var things = Entries(Objects);
        var byId = new Dictionary<string, JsonObject>();
        foreach (var entry in actors.Concat(things.Select(t => t["object"] as JsonObject).OfType<JsonObject>()))
            if (Text(entry, "guid") is { } id) byId[id] = entry;

        var numbers = 0;
        foreach (var entry in things)
        {
            if (entry["follow"] is not JsonObject follow) continue;
            if (!byId.TryGetValue(Text(follow, "ref") ?? "", out var target))
            {
                entry.Remove("follow");   // its object was deleted (by a merge, say)
                continue;
            }
            if (target["id"] == null) target["id"] = ++numbers;
            entry["follow"] = (int)target["id"]!;
        }

        var objects = new JsonArray();
        foreach (var actor in actors)
        {
            AssetRefs.ToPaths(actor, project, index, folder);
            string? parent = actor["parent"]?["ref"]?.ToString();
            actor.Remove("parent");
            actor.Remove("order");
            if (parent != null && byId.TryGetValue(parent, out var above))
            {
                if (above["children"] is not JsonArray children) above["children"] = children = new JsonArray();
                children.Add(actor);
            }
            else objects.Add(actor);   // a child whose parent is gone stays in the scene
        }
        if (objects.Count > 0) scene["objects"] = objects;

        foreach (var entry in things)
        {
            AssetRefs.ToPaths(entry, project, index, folder);
            string kind = Text(entry, "kind") ?? "";
            entry.Remove("kind");
            entry.Remove("order");
            if (kind == "grass") scene["grass"] = entry;
            else if (Lists.Contains(kind))
            {
                if (scene[kind] is not JsonArray list) scene[kind] = list = new JsonArray();
                list.Add(entry);
            }
            else throw new SceneFileException($"'{folder}' holds something this version does not know ('{kind}').");
        }
        return scene;
    }

    /// <summary>The JSON of one of the project's files.</summary>
    internal static JsonObject ReadFile(string file)
    {
        try
        {
            var bytes = SecureFile.ReadAllBytes(file);
            using var reader = new StreamReader(new MemoryStream(bytes));
            return JsonNode.Parse(reader.ReadToEnd()) as JsonObject ?? throw new SceneFileException($"'{file}' is not a scene file.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException && e is not SceneFileException)
        {
            throw new SceneFileException(e is SecureFileException ? e.Message : $"'{file}' could not be read: {e.Message}", e);
        }
    }

    private static byte[] Encode(JsonObject data, byte[] key) => SecureFile.Encrypt(Encoding.UTF8.GetBytes(SceneWriter.ToText(data)), key);

    private static string? Text(JsonObject data, string key) => data[key] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;

    private static List<JsonObject> Take(JsonObject data, string key)
    {
        var list = (data[key] as JsonArray)?.Cast<JsonObject>().ToList() ?? new();
        (data[key] as JsonArray)?.Clear();
        data.Remove(key);
        return list;
    }
}
