using System.Text.Json;
using System.Text.Json.Nodes;

namespace SolciteEngine.Editor;

/// <summary>What a project is for.</summary>
public enum ProjectKind
{
    /// <summary>A game or an interactive map (scripts, Play, Save, Build).</summary>
    Game,

    /// <summary>A film: one <c>Sequenceur.cs</c> script, and Render writes a video frame by frame.</summary>
    Animation,
}

/// <summary>
/// Where the project's source folders are. The editor writes scripts, the generated map and imported assets there
/// (not into the build output folder, which is wiped by a rebuild).
/// </summary>
public sealed class ProjectPaths
{
    /// <summary>The file that marks a folder as a SolciteEngine project (name, engine, creation date).</summary>
    public const string ProjectFileName = "infos.json";

    /// <summary>Prefix of the folder a new project is created in: <c>Project-&lt;name&gt;</c>.</summary>
    public const string FolderPrefix = "Project-";

    private ProjectPaths(string root, string name, bool isEngineSandbox, ProjectKind kind = ProjectKind.Game)
    {
        Root = root;
        Name = name;
        IsEngineSandbox = isEngineSandbox;
        Kind = kind;
    }

    /// <summary>What the project is for: a game, or an Animation (one script, <c>Sequenceur.cs</c>, and a Render button that makes a video).</summary>
    public ProjectKind Kind { get; }

    public bool IsAnimation => Kind == ProjectKind.Animation;

    /// <summary>Where Render writes its videos.</summary>
    public string Renders => Path.Combine(Root, "renders");

    /// <summary>The project folder (a user project), or the folder that contains SolciteEngine.csproj (the engine sandbox).</summary>
    public string Root { get; }

    /// <summary>The project's name (shown in the launcher and in the window title).</summary>
    public string Name { get; }

    /// <summary>True for the engine's own folder, which the editor can still open as a sandbox project (it keeps its older layout).</summary>
    public bool IsEngineSandbox { get; }

    /// <summary>The SolciteEngine.csproj that the generated game builds against (null when the engine sources are not around).</summary>
    public string? EngineProject => LocateEngineProject();

    // ---- layout ---------------------------------------------------------------------------------
    //   Project-<name>/  infos.json  cache/
    //     S_Assets/            Models, Textures, Sounds, Skybox, Prefabs
    //     S_Scene/             scenes.json, S_Shared/S_Scripts/, S_<Scene>/ (S_Actor, S_Objects, S_Scripts): see SceneStore
    //     S_Engine/            Shaders, BuildSource (what Save writes: the game as a C# project; rebuilt at will)
    //     S_Project_Settings/  S_Editor, S_VCS, S_Other
    // Projects from before (IsLegacy): assets/ (with Scripts and Shaders/Custom), generated-game/, build.json.
    // The engine sandbox is the engine's own folder: Scripts/, Assets/, Prefabs/, Shaders/Custom and Generated/GeneratedGame.

    public const string AssetsFolder = "S_Assets", SceneFolder = "S_Scene", EngineFolder = "S_Engine", SettingsFolder = "S_Project_Settings";
    public const string SharedScene = "S_Shared";

    /// <summary>True for a project with the folders of before (and for the sandbox): its scenes are not encrypted.</summary>
    public bool IsLegacy => IsEngineSandbox || !Directory.Exists(Path.Combine(Root, SceneFolder));

    private string Pick(string old, params string[] current) => IsLegacy ? Path.Combine(Root, old) : Path.Combine(current.Prepend(Root).ToArray());

    /// <summary>The Build window's settings (compilation type, splash screen...), kept with the project so they are committed with it.</summary>
    public string BuildSettingsFile => Pick(BuildSettings.FileName, SettingsFolder, "S_Other", "other.json");

    /// <summary>The input actions of the Input window (Jump, Move...), as readable JSON, committed with the project.</summary>
    public string InputFile => Pick("input.json", SettingsFolder, "S_Other", "input.json");

    public string EditorSettingsFile => IsLegacy ? Path.Combine(Cache, "editor.settings.json") : Path.Combine(Root, SettingsFolder, "S_Editor", "editor_settings.json");

    public string VersionControlFile => Path.Combine(Root, SettingsFolder, "S_VCS", "vcs_info.json");

    /// <summary>Everything the user puts in the project but the scripts: models, textures, sounds, prefabs.</summary>
    public string Assets => IsEngineSandbox ? Path.Combine(Root, "Assets") : Pick("assets", AssetsFolder);

    /// <summary>The scenes of the project (encrypted) and their scripts.</summary>
    public string Scenes => Path.Combine(Root, SceneFolder);

    /// <summary>Where a script that belongs to no scene in particular is.</summary>
    public string Scripts => IsEngineSandbox ? Path.Combine(Root, "Scripts")
        : Pick(Path.Combine("assets", "Scripts"), SceneFolder, SharedScene, "S_Scripts", "S_Source");

    /// <summary>The scripts folder of a scene, given the name of the scene's folder.</summary>
    public string ScriptsOf(string sceneFolder) => IsLegacy ? Scripts : Path.Combine(Scenes, sceneFolder, "S_Scripts", "S_Source");

    /// <summary>Every folder that holds scripts: the shared one first, then each scene's.</summary>
    public IEnumerable<string> ScriptFolders
    {
        get
        {
            yield return Scripts;
            if (IsLegacy) yield break;
            foreach (var scene in Directory.EnumerateDirectories(Scenes).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string folder = ScriptsOf(Path.GetFileName(scene));
                if (Path.GetFileName(scene) != SharedScene && Directory.Exists(folder)) yield return folder;
            }
        }
    }

    public IEnumerable<string> ScriptFiles => ScriptFolders.Where(Directory.Exists)
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories));

    /// <summary>
    /// The folder of the Project panel that holds the installed packages, one folder each. On disk it is in the assets, in
    /// the shared scripts and in the shaders (see <see cref="ThirdPartyPackages"/>).
    /// </summary>
    public const string ThirdPartyFolder = "Third-party";

    public string ThirdParty => Path.Combine(Assets, ThirdPartyFolder);

    public string Models => Path.Combine(Assets, "Models");
    public string Textures => Path.Combine(Assets, "Textures");
    public string Sounds => Path.Combine(Assets, "Sounds");
    public string Skybox => Path.Combine(Assets, "Skybox");
    public string Prefabs => IsEngineSandbox ? Path.Combine(Root, "Prefabs") : Path.Combine(Assets, "Prefabs");
    public string CustomShaders => IsEngineSandbox ? Path.Combine(Root, "Shaders", "Custom")
        : Pick(Path.Combine("assets", "Shaders", "Custom"), EngineFolder, "Shaders");

    /// <summary>The generated game: GeneratedGame.csproj, Game.cs, and in Assets the scenes and every file they use (Save rewrites the whole folder).</summary>
    public string GeneratedGame => IsEngineSandbox ? Path.Combine(Root, "Generated", "GeneratedGame") : Pick("generated-game", EngineFolder, "BuildSource");

    /// <summary>The list of the game's scenes. A game saved before there were scene files has only <see cref="GeneratedGameFile"/>.</summary>
    public string SceneList => IsLegacy ? Path.Combine(GeneratedGame, "Assets", Core.SceneFile.Folder, Core.SceneFile.GameFileName)
        : Path.Combine(Scenes, SceneStore.ListFile);

    public string GeneratedGameFile => Path.Combine(GeneratedGame, "Game.cs");

    /// <summary>Files the editor can rebuild at any time (the asset index, thumbnail); safe to delete.</summary>
    public string Cache => IsEngineSandbox ? Root : Path.Combine(Root, "cache");

    /// <summary>Searches upwards from the executable (and the working directory) for SolciteEngine.csproj. Null if not found.</summary>
    private static string? LocateEngineProject()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "SolciteEngine.csproj")))
                    return Path.Combine(dir.FullName, "SolciteEngine.csproj");
        }
        return null;
    }

    /// <summary>The engine's own folder as a sandbox project (what the editor edited before there were projects). Null if not found.</summary>
    public static ProjectPaths? Locate() =>
        LocateEngineProject() is { } csproj ? new ProjectPaths(Path.GetDirectoryName(csproj)!, "SolciteEngine sandbox", isEngineSandbox: true) : null;

    /// <summary>The content of <c>infos.json</c>.</summary>
    private sealed class ProjectFile
    {
        public string Name { get; set; } = "";
        public string Engine { get; set; } = "SolciteEngine";
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>"Game" (the default, also for older projects) or "Animation".</summary>
        public string Type { get; set; } = "Game";
    }

    /// <summary>True if <paramref name="folder"/> holds a project file.</summary>
    public static bool IsProjectFolder(string folder) => File.Exists(Path.Combine(folder, ProjectFileName));

    /// <summary>A picture of the project's 3D view, written by the editor for Solcite Hub (in the cache: not committed).</summary>
    public string ThumbnailFile => Path.Combine(Root, "cache", "thumbnail.png");

    /// <summary>
    /// Notes in infos.json which engine version opened the project last (Solcite Hub shows it and picks that install).
    /// Other fields are kept, and the file is only rewritten when the version changed.
    /// </summary>
    public void StampEngineVersion(string version)
    {
        if (IsEngineSandbox) return;
        try
        {
            string file = Path.Combine(Root, ProjectFileName);
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject info) return;
            if (info["EngineVersion"]?.ToString() == version) return;
            info["EngineVersion"] = version;
            File.WriteAllText(file, info.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Utils.Log.Warn($"Could not write the engine version to {ProjectFileName}: {e.Message}");
        }
    }

    /// <summary>Opens the project in <paramref name="folder"/> (it must contain infos.json).</summary>
    public static ProjectPaths? Open(string folder, out string error)
    {
        error = "";
        try
        {
            folder = Path.GetFullPath(folder.Trim().Trim('"'));
            string file = Path.Combine(folder, ProjectFileName);
            if (!Directory.Exists(folder)) { error = "That folder does not exist."; return null; }
            if (!File.Exists(file)) { error = $"No {ProjectFileName} in that folder: it is not a SolciteEngine project."; return null; }

            string name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
            var kind = ProjectKind.Game;
            try
            {
                var info = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(file));
                if (!string.IsNullOrWhiteSpace(info?.Name)) name = info!.Name;
                if (string.Equals(info?.Type, nameof(ProjectKind.Animation), StringComparison.OrdinalIgnoreCase)) kind = ProjectKind.Animation;
            }
            catch (JsonException)
            {
                // a damaged project file: the folder name does as a name
            }
            return new ProjectPaths(folder, name, isEngineSandbox: false, kind);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>Letters, digits, spaces, '_' and '-' only (it becomes a folder name).</summary>
    public static string CleanName(string name) =>
        new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-').ToArray()).Trim();

    /// <summary>The default parent folder of new projects (Documents/SolciteProjects).</summary>
    public static string DefaultLocation()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents)) documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(documents)) documents = Directory.GetCurrentDirectory();
        return Path.Combine(documents, "SolciteProjects");
    }

    /// <summary>
    /// Creates the project <paramref name="name"/> in <c>&lt;location&gt;/Project-&lt;name&gt;</c>: <c>infos.json</c>, <c>assets/</c>
    /// (Scripts with the shared usings and a first script, Models, Textures, Sounds, Skybox, Prefabs, Shaders/Custom),
    /// <c>generated-game/</c> and <c>cache/</c>. The folder must not exist yet or must be empty.
    /// </summary>
    public static ProjectPaths? Create(string location, string name, out string error) =>
        Create(location, name, ProjectKind.Game, out error);

    /// <summary>
    /// Like the other overload, for a given kind. An <see cref="ProjectKind.Animation"/> project starts with a single
    /// script, <c>Sequenceur.cs</c> (and the shared usings), instead of <c>MyScript.cs</c>.
    /// </summary>
    public static ProjectPaths? Create(string location, string name, ProjectKind kind, out string error)
    {
        error = "";
        string clean = CleanName(name);
        if (clean.Length == 0) { error = "Give the project a name (letters, digits, spaces, '_' and '-')."; return null; }
        if (string.IsNullOrWhiteSpace(location)) { error = "Choose where to create the project."; return null; }

        try
        {
            string folder = Path.GetFullPath(Path.Combine(location.Trim().Trim('"'), FolderPrefix + clean));
            if (File.Exists(Path.Combine(folder, ProjectFileName))) { error = "There already is a project in that folder."; return null; }
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) { error = "That folder already exists and is not empty."; return null; }

            Directory.CreateDirectory(folder);
            var project = new ProjectPaths(folder, clean, isEngineSandbox: false, kind);
            Directory.CreateDirectory(project.Scenes);   // first: it is what says which folders the project has
            foreach (var sub in new[] { project.Scripts, project.Models, project.Textures, project.Sounds, project.Skybox, project.Prefabs,
                                        project.CustomShaders, project.GeneratedGame, project.Cache,
                                        Path.GetDirectoryName(project.EditorSettingsFile)!, Path.GetDirectoryName(project.VersionControlFile)!,
                                        Path.GetDirectoryName(project.BuildSettingsFile)! })
                Directory.CreateDirectory(sub);

            File.WriteAllText(Path.Combine(folder, ProjectFileName),
                JsonSerializer.Serialize(new ProjectFile { Name = clean, Type = kind.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(project.Scripts, "_Usings.cs"), UsingsTemplate);
            if (kind == ProjectKind.Animation) File.WriteAllText(Path.Combine(project.Scripts, "Sequenceur.cs"), SequenceurTemplate);
            else File.WriteAllText(Path.Combine(project.Scripts, "MyScript.cs"), ScriptTemplate);
            File.WriteAllText(Path.Combine(folder, ".gitignore"), VersionControl.DefaultIgnore);
            AssetDatabase.Sync(project);
            ProjectKeys.Create(project);
            return project;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = e.Message;
            return null;
        }
    }

    private const string UsingsTemplate = """
        // Shared by every script. The editor's live compiler uses these files too, so scripts need no `using` lines for
        // the engine, scripting API, game UI, OpenTK maths, keys or mouse buttons.
        global using SolciteEngine.Core;
        global using SolciteEngine.Scripting;
        global using SolciteEngine.Player.Data; // SaveData, SaveDataException, SaveIgnore
        global using SolciteEngine.UI; // TextLabel, Frame, TextButton, Image, ImageButton, BasicObject, CornerProp, GradientProp
        global using OpenTK.Mathematics;
        global using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
        global using MouseButton = OpenTK.Windowing.GraphicsLibraryFramework.MouseButton;
        """;

    private const string SequenceurTemplate = """
        /// <summary>
        /// The film. Press Play to preview it in the editor, Render to draw every frame slowly, at full quality, into a
        /// video (renders/*.mp4). Duration, Fps, Width, Height, Samples, SuperSampling and Output are in the Inspector.
        /// </summary>
        public class Sequenceur : Sequencer
        {
            // Animate is called for every frame with t = seconds into the film (0 .. Duration).
            public override void Animate(float t)
            {
                // The camera circles the scene while pulling back a little, then looks a bit higher at the end.
                float angle = Progress * MathF.PI * 1.2f;
                float radius = 9f - 2f * Smooth(t, 0f, Duration);
                var position = new Vector3(MathF.Sin(angle) * radius, 3f + Smooth(t, 2f, Duration), MathF.Cos(angle) * radius);
                Shoot(position, new Vector3(0f, 1.2f, 0f), fov: 55f);

                // Move an object of the scene by its name:
                // var ball = Game.Find("Ball");
                // if (ball != null) ball.Position = new Vector3(0f, 1f + MathF.Abs(MathF.Sin(t * 3f)), 0f);
            }
        }
        """;

    private const string ScriptTemplate = """
        /// <summary>A first script: drag it onto an object in the editor. Edit it in your code editor (Scripts/MyScript.cs).</summary>
        public class MyScript : Script
        {
            public float DegreesPerSecond = 45f;

            public override void OnUpdate(float deltaTime)
            {
                Self.RotateY(DegreesPerSecond * deltaTime);
            }
        }
        """;

    /// <summary>
    /// Path relative to the project (forward slashes) if <paramref name="file"/> lies inside the project folder or
    /// the build output folder; otherwise null.
    /// </summary>
    public string? ToProjectRelative(string file)
    {
        string full = Path.GetFullPath(file);
        // The build output folder lies inside the project folder, so check it first.
        foreach (var root in new[] { AppContext.BaseDirectory, Root })
        {
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Normalize(full[prefix.Length..].Replace('\\', '/'));
        }
        return null;
    }

    /// <summary>
    /// The paths the engine stores in a game are always <c>Assets/...</c> and <c>Generated/GeneratedGame/...</c>; a project's
    /// folders are named differently, so they are translated.
    /// </summary>
    private string Normalize(string relative)
    {
        if (IsEngineSandbox) return relative;
        foreach (var (folder, engine) in new[] { ("assets/", "Assets/"), (AssetsFolder + "/", "Assets/"),
                     ("generated-game/", "Generated/GeneratedGame/"), (EngineFolder + "/BuildSource/", "Generated/GeneratedGame/") })
            if (relative.StartsWith(folder, StringComparison.Ordinal)) return engine + relative[folder.Length..];
        return relative;
    }
}
