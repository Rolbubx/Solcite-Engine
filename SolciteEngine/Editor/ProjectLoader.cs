using System.Reflection;
using System.Runtime.Loader;
using SolciteEngine.Core;
using SolciteEngine.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SolciteEngine.Editor;

/// <summary>
/// Opens what a project saved with Save: its scene files (<see cref="SceneFile"/>), whether or not its scripts compile.
/// Games saved before there were scene files hold their levels as code (<c>Game.cs</c>): that is compiled in memory with the
/// project's scripts, and the next Save turns it into scene files.
/// </summary>
public static class ProjectLoader
{
    private const string ImplicitUsings =
        "global using System; global using System.Collections.Generic; global using System.IO; " +
        "global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";

    /// <summary>
    /// Builds the project's saved game into the window (its scenes and UI). False if there is none, or if it could not be
    /// opened: <see cref="Window.LoadProblem"/> then says why, and keeps Save from writing over it.
    /// </summary>
    public static bool TryBuild(Window window, ProjectPaths project)
    {
        try
        {
            // A Save cut short between putting the old folder aside and the new one in its place
            if (!Directory.Exists(project.GeneratedGame) && Directory.Exists(project.GeneratedGame + ".old"))
                Directory.Move(project.GeneratedGame + ".old", project.GeneratedGame);

            if (!project.IsLegacy) return OpenScenes(window, project);
            if (File.Exists(project.SceneList))
            {
                Log.Info($"Opening the scenes of '{project.Name}'.");
                SceneFile.LoadGame(window, reportMissing: false);
                return true;
            }
            if (!File.Exists(project.GeneratedGameFile))
            {
                // Scenes without their list: not an empty project
                if (Directory.Exists(Path.GetDirectoryName(project.SceneList))) window.LoadProblem = $"'{project.SceneList}' is missing";
                return false;
            }
            window.LoadProblem = BuildFromCode(window, project);
        }
        catch (Exception e)   // whatever it is, the levels are still in the files: keep them
        {
            window.LoadProblem = ((e as TargetInvocationException)?.InnerException ?? e).Message;
        }
        if (window.LoadProblem == null) return true;

        Forget(window);
        return false;
    }

    private static void Forget(Window window)
    {
        window.Scenes.Clear();   // the scenes it registered before failing must not be built again by the editor
        window.GameUi.Clear();
    }

    /// <summary>The encrypted scenes of <c>S_Scene/</c>. Errors are thrown to <see cref="TryBuild"/>'s handler.</summary>
    private static bool OpenScenes(Window window, ProjectPaths project)
    {
        try
        {
            if (!File.Exists(project.SceneList))
            {
                if (!Directory.EnumerateFiles(project.Scenes, "*" + SceneStore.Extension, SearchOption.AllDirectories).Any()) return false;   // a new project
                throw new SceneFileException($"'{project.SceneList}' is missing");
            }
            if (ProjectKeys.Load(project) == null) throw new SceneFileException("this computer does not have the project's key");
            Log.Info($"Opening the scenes of '{project.Name}'.");
            var (game, scene) = SceneStore.Load(project);
            SceneFile.Load(window, game, scene, SceneStore.ListFile, reportMissing: false);
            return true;
        }
        catch (Exception e)
        {
            window.LoadProblem = e.Message;
            Forget(window);
            return false;
        }
    }

    /// <summary>A game from before the scene files. Returns what went wrong, or null.</summary>
    private static string? BuildFromCode(Window window, ProjectPaths project)
    {
        var files = new List<string>();
        files.AddRange(project.ScriptFiles);
        files.AddRange(Directory.EnumerateFiles(project.GeneratedGame, "*.cs", SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(project.GeneratedGame, f)));

        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(ImplicitUsings, path: "<implicit usings>") };
        // STANDALONE_GAME is not defined: the game's own Main stays out of the editor.
        foreach (var file in files) trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file));

        var compilation = CSharpCompilation.Create(
            "SolciteEngine.ProjectGame",
            trees,
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug,
                nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));

        using var dll = new MemoryStream();
        var emit = compilation.Emit(dll);
        if (!emit.Success)
        {
            var errors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.GetMessage()} ({Path.GetFileName(d.Location.GetLineSpan().Path)} {d.Location.GetLineSpan().StartLinePosition.Line + 1})").ToList();
            foreach (var error in errors.Take(8)) Log.Warn($"Could not open the saved game: {error}");
            return $"it is in the older format, which needs the scripts as they were when it was saved: {errors[0]}";
        }

        var context = new AssemblyLoadContext("project-game", isCollectible: false);
        dll.Position = 0;
        var assembly = context.LoadFromStream(dll);
        var generator = assembly.GetType("SolciteEngine.Generated.GameGenerator");
        var build = generator?.GetMethod("Build", BindingFlags.Public | BindingFlags.Static);
        if (build == null) return "Game.cs has no GameGenerator.Build";

        Log.Info($"Opening the saved game of '{project.Name}'.");
        build.Invoke(null, new object[] { window });
        return null;
    }

    private static bool IsBuildOutput(string root, string file)
    {
        string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        return relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<MetadataReference>? _references;

    private static IReadOnlyList<MetadataReference> References()
    {
        if (_references != null) return _references;
        var paths = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p) is { } name &&
                        !name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase) &&
                        !name.StartsWith("System.Reflection.Metadata", StringComparison.OrdinalIgnoreCase));
        var list = new List<MetadataReference>();
        foreach (var path in paths)
        {
            try { list.Add(MetadataReference.CreateFromFile(path)); }
            catch (Exception e) when (e is IOException or BadImageFormatException) { /* native file: not referenced */ }
        }
        return _references = list;
    }
}
