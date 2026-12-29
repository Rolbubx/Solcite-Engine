using System.Text.Json;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>
/// The editor's view of the project's scripts (<see cref="ProjectPaths.ScriptFolders"/>): lists the files, creates new ones from a template, compiles them live
/// with Roslyn and re-attaches the new versions of the scripts to the objects that use them.
/// </summary>
public sealed class ScriptWorkspace : IDisposable
{
    private const string Template = """
        /// <summary>Describe what this script does.</summary>
        public class {NAME} : Script
        {
            // Public fields of simple types (float, int, bool, Vector3, Color4, enums) appear in the editor.
            public float Speed = 1f;

            public override void OnStart()
            {
            }

            public override void OnUpdate(float deltaTime)
            {
                // Self is the object this script is attached to; Game gives time, input, Find(...) and Spawn(...).
            }
        }
        """;

    private const string CTemplate = """
        // Runs on every object it is added to. The API is the sol_... functions of solcite.h.

        SOL_PARAMS(
            float speed = 45.0f;   // in the Inspector: degrees per second
        )

        void SOL_ON_LOAD(void)
        {
            sol_log("{NAME} loaded");
        }

        void SOL_ON_UPDATE(float dt)
        {
            sol_rotate_y(SOL_SELF, speed * dt);
        }

        """;

    private readonly ScriptCompiler _compiler = new();
    private readonly CCompiler _cCompiler;
    private bool _waitingForCompiler;
    private readonly ProjectPaths? _paths;

    private FileSystemWatcher? _watcher;
    private long _changedAtTicks;

    public ScriptWorkspace(ProjectPaths? paths) : this(paths, new CCompiler()) { }

    internal ScriptWorkspace(ProjectPaths? paths, CCompiler cCompiler)
    {
        _cCompiler = cCompiler;
        _paths = paths;
        StartWatching();
    }

    // ---- watching the folder ---------------------------------------------------------------------

    private void StartWatching()
    {
        if (_paths == null) return;
        try
        {
            Directory.CreateDirectory(_paths.Scripts);
            _watcher = new FileSystemWatcher(_paths.IsLegacy ? _paths.Scripts : _paths.Scenes, "*.cs")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = true,
                EnableRaisingEvents = true,
            };
            _watcher.Filters.Add("*.c");
            _watcher.Filters.Add("*.h");
            _watcher.Changed += OnFolderChanged;
            _watcher.Created += OnFolderChanged;
            _watcher.Deleted += OnFolderChanged;
            _watcher.Renamed += (_, _) => OnFolderChanged(null, null!);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warn($"Not watching the Scripts folder: {e.Message}");
        }
    }

    private void OnFolderChanged(object? sender, FileSystemEventArgs? e) =>
        Interlocked.Exchange(ref _changedAtTicks, DateTime.UtcNow.Ticks);

    /// <summary>
    /// True once after a script file was saved and the folder has been quiet for <paramref name="quiet"/> (editors write
    /// a file in several steps), so the caller can recompile.
    /// </summary>
    public bool ConsumeChange(TimeSpan quiet)
    {
        // The C compiler has arrived (or could not be downloaded): compile the C scripts with it, or say why not
        if (_waitingForCompiler && CCompiler.Download is not { IsCompleted: false })
        {
            _waitingForCompiler = false;
            return true;
        }
        long changed = Interlocked.Read(ref _changedAtTicks);
        if (changed == 0 || DateTime.UtcNow.Ticks - changed < quiet.Ticks) return false;
        return Interlocked.CompareExchange(ref _changedAtTicks, 0, changed) == changed;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    /// <summary>Script classes from the last successful compile.</summary>
    public IReadOnlyList<Type> Types { get; private set; } = Array.Empty<Type>();

    public ScriptCompileResult? LastResult { get; private set; }

    public string ScriptsFolder => _paths?.Scripts ?? "";

    public IEnumerable<string> Files =>
        _paths == null
            ? Enumerable.Empty<string>()
            : _paths.ScriptFolders.Where(Directory.Exists).SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Concat(CFilesIn(folder)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

    // "*.c" alone would also give ".cs" files on Windows, where a pattern matches longer extensions
    private static IEnumerable<string> CFilesIn(string folder) => Directory.EnumerateFiles(folder, "*.c", SearchOption.AllDirectories).Where(IsC);

    internal static bool IsC(string file) => file.EndsWith(".c", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The class that stands for the C script <paramref name="file"/> in the compiled scripts: a field per parameter, so
    /// that the Inspector, the scenes and the prefabs take it like a C# script.
    /// </summary>
    internal static string CStub(string file, string library, IReadOnlyList<CParameter>? parameters = null)
    {
        parameters ??= Array.Empty<CParameter>();
        var code = new System.Text.StringBuilder();
        string name = Path.GetFileNameWithoutExtension(file);
        code.AppendLine($"public sealed class @{name} : SolciteEngine.Scripting.CScript\n{{");
        code.AppendLine($"    protected override string Library => @\"{library.Replace("\"", "\"\"")}\";");
        foreach (var p in parameters)
        {
            string type = p.Type switch
            {
                "sol_vec2" => "OpenTK.Mathematics.Vector2",
                "sol_vec3" => "OpenTK.Mathematics.Vector3",
                "sol_vec4" => "OpenTK.Mathematics.Vector4",
                "sol_color" => "OpenTK.Mathematics.Color4",
                _ => p.Type,
            };
            code.AppendLine($"    {(p.Private ? "private" : "public")} {type} @{p.Name};");
        }
        code.AppendLine($"    public @{name}() => Defaults();");
        code.AppendLine("    protected override void Exchange(SolciteEngine.Scripting.CParameters parameters)\n    {");
        foreach (var p in parameters) code.AppendLine($"        parameters.Value(ref @{p.Name});");
        return code.AppendLine("    }\n}").ToString();
    }

    /// <summary>The folder name of the open scene: new scripts go there. Null puts them with the shared ones.</summary>
    public Func<string?>? SceneFolder { get; set; }

    /// <summary>The script file that declares <c>class &lt;typeName&gt;</c>, or null.</summary>
    public string? FindSourceFile(string typeName)
    {
        foreach (var file in Files)
        {
            if (IsC(file))
            {
                if (Path.GetFileNameWithoutExtension(file) == typeName) return file;
                continue;
            }
            try
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), $@"\bclass\s+{System.Text.RegularExpressions.Regex.Escape(typeName)}\b"))
                    return file;
            }
            catch (IOException)
            {
                // unreadable right now (being saved): skip it
            }
        }
        return null;
    }

    /// <summary>
    /// Scripts that ship with the engine (player, camera, buoyancy, physics...): offered by "Add script" next to the project's own, and kept
    /// as they are when the project's scripts are recompiled.
    /// </summary>
    public static IReadOnlyList<Type> BuiltInTypes { get; } = new[] { typeof(Scripting.Rigidbody), typeof(Scripting.HingeJoint), typeof(Scripting.BallJoint), typeof(Scripting.FixedJoint), typeof(Scripting.SpringJoint), typeof(Scripting.NavMeshSurface), typeof(Scripting.NavMeshAgent), typeof(Scripting.Animator), typeof(Scripting.TwoBoneIK), typeof(Scripting.LookAtIK), typeof(Scripting.Puddle), typeof(Scripting.Decal), typeof(Scripting.ParticleSystem), typeof(PlayerController), typeof(GameCamera), typeof(Buoyancy) };

    /// <summary>The project's scripts and the engine's. A project script replaces the built-in one of the same name.</summary>
    public IEnumerable<Type> AllTypes => Merge(Types);

    internal static IEnumerable<Type> Merge(IReadOnlyList<Type> project) =>
        BuiltInTypes.Where(b => project.All(p => p.Name != b.Name)).Concat(project);

    /// <summary>Compiles every file in the Scripts folder. On success <see cref="Types"/> is replaced.</summary>
    public ScriptCompileResult Compile()
    {
        var files = Files.ToList();
        KeepCFiles();
        ScriptCompileResult result;
        try
        {
            result = CompileAll(files);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result = new ScriptCompileResult { Success = false, Errors = new[] { $"Could not read scripts: {e.Message}" } };
        }

        LastResult = result;
        if (result.Success) Types = result.ScriptTypes.OrderBy(t => t.Name).ToList();
        if (result.Success && _paths is { IsLegacy: false } && result.Image is { } image) KeepCompiled(image);
        return result;
    }

    /// <summary>A version of every C file as it is now, before anything is done with it (<see cref="CBackups"/>).</summary>
    internal void KeepCFiles()
    {
        if (_paths == null) return;
        foreach (var folder in _paths.ScriptFolders.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(CBackups.Covers))
                CBackups.Keep(_paths, file);
    }

    /// <summary>The C files first, each into its library, then the C# ones with a class per C file.</summary>
    private ScriptCompileResult CompileAll(List<string> files)
    {
        var sources = files.Where(f => !IsC(f)).Select(f => (Name: f, Text: File.ReadAllText(f))).ToList();
        var errors = new List<string>();
        var warnings = new List<string>();
        foreach (var file in files.Where(IsC))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name))
            {
                errors.Add($"{Path.GetFileName(file)}(1,1): the file's name is the script's name: use letters, digits and _ only, not starting with a digit.");
                continue;
            }
            var build = _cCompiler.Compile(file, Path.Combine(_paths!.Cache, "c-scripts"));
            errors.AddRange(build.Errors);
            warnings.AddRange(build.Warnings);
            _waitingForCompiler |= build.Library.Length == 0 && build.Errors.Count == 0 && CCompiler.Download is { IsCompleted: false };
            sources.Add((file, CStub(file, build.Library, build.Parameters)));
        }
        if (errors.Count > 0) return new ScriptCompileResult { Success = false, Errors = errors, Warnings = warnings };

        var result = _compiler.Compile(sources);
        return warnings.Count == 0 ? result : new ScriptCompileResult
        {
            Success = result.Success, Assembly = result.Assembly, Image = result.Image, ScriptTypes = result.ScriptTypes,
            Errors = result.Errors, Warnings = warnings.Concat(result.Warnings).ToList(), Duration = result.Duration,
        };
    }

    /// <summary>The compiled scripts, in S_Compiled beside the shared sources (git ignores it).</summary>
    private void KeepCompiled(byte[] image)
    {
        try
        {
            string folder = Path.Combine(Path.GetDirectoryName(_paths!.Scripts)!, "S_Compiled");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "Scripts.dll"), image);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not keep the compiled scripts: {e.Message}");
        }
    }

    /// <summary>Creates Scripts/&lt;name&gt;.cs from the template. Returns the new path or null (with a reason).</summary>
    public string? CreateScript(string name, out string error, string subfolder = "")
    {
        error = "";
        string extension = ".cs";
        if (IsC(name.Trim())) { extension = ".c"; name = name.Trim()[..^2]; }
        name = new string(name.Where(char.IsLetterOrDigit).ToArray());
        if (_paths == null) { error = "Project folder not found."; return null; }
        if (name.Length == 0 || char.IsDigit(name[0])) { error = "Use a name that starts with a letter."; return null; }

        string folder = SceneFolder?.Invoke() is { } scene ? _paths.ScriptsOf(scene) : _paths.Scripts;
        folder = Path.GetFullPath(Path.Combine(folder, subfolder));
        string file = Path.Combine(folder, name + extension);
        // One class per name, whatever the language
        if (Files.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase)) is { } taken)
        { error = $"{Path.GetFileName(taken)} already exists."; return null; }

        Directory.CreateDirectory(folder);
        File.WriteAllText(file, (extension == ".c" ? CTemplate : Template).Replace("{NAME}", name));
        CBackups.Keep(_paths, file);
        return file;
    }

    /// <summary>
    /// Replaces each attached script with a fresh instance of the newly compiled type of the same name, copying its
    /// settings, and puts back the scripts that were missing. Scripts whose class no longer exists are left as they are.
    /// Returns how many were replaced.
    /// </summary>
    public int ReattachScripts(Scene scene)
    {
        int replaced = 0;
        foreach (var obj in scene.Traverse().ToList())
        {
            foreach (var old in obj.Scripts.ToList())
            {
                string? name = old is MissingScript missing ? missing.TypeName : old.GetType().FullName;
                var type = Types.FirstOrDefault(t => t.FullName == name);
                if (type == null)
                {
                    if (old is not MissingScript && !BuiltInTypes.Contains(old.GetType()))   // those are part of the engine, not of Scripts/
                        Log.Warn($"Script '{old.GetType().Name}' on '{obj.Name}' no longer exists in Scripts/; kept the old version.");
                    continue;
                }
                if (type == old.GetType()) continue;

                ReplaceScript(obj, old, type);
                replaced++;
            }
        }
        return replaced;
    }

    /// <summary>
    /// Swaps <paramref name="old"/> for a new instance of <paramref name="type"/> at the same position in the list. Settings
    /// the new version does not have are kept aside (<see cref="Script.UnknownValues"/>).
    /// </summary>
    public static Script ReplaceScript(GameObject obj, Script old, Type type)
    {
        var fresh = (Script)Activator.CreateInstance(type)!;
        if (old is MissingScript missing && fresh is not MissingScript)
        {
            try { SceneFile.ApplyScript(fresh, JsonNode.Parse(missing.Values) as JsonObject ?? new JsonObject()); }
            catch (JsonException e) { Log.Warn($"'{obj.Name}': the settings kept for '{missing.TypeName}' are damaged: {e.Message}"); }
        }
        else
        {
            // What was set aside first: it fills the new fields, unless they were changed since
            if (old.UnknownValues != null) SceneFile.ApplyScript(fresh, old.UnknownValues);
            if (old.GetType() == type) ParameterAccess.CopyValues(old, fresh);
            else CopyChanged(old, fresh);
        }
        obj.ReplaceScript(old, fresh);
        return fresh;
    }

    /// <summary>Copies the settings of <paramref name="old"/> that are not the default of its class; those the new class does not have are kept aside.</summary>
    private static void CopyChanged(Script old, Script fresh)
    {
        object? defaults = null;
        try { defaults = Activator.CreateInstance(old.GetType()); } catch (MissingMethodException) { }
        foreach (var parameter in ParameterAccess.Describe(old))
        {
            if (defaults != null && Equals(parameter.Value, ParameterAccess.Get(defaults, parameter.Name))) continue;
            var value = SceneFile.ToNode(parameter.Value);
            if (value != null) SceneFile.ApplyScript(fresh, new JsonObject { [parameter.Name] = value });
        }
    }
}
