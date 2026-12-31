using Microsoft.CodeAnalysis.Emit;
using System.Text;
using System.IO.Compression;
using System.Net;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor.Export;

/// <summary>Why a game could not be exported, in words for the Build window.</summary>
public sealed class ExportException : Exception
{
    public ExportException(string message, string? hint = null) : base(message) => Hint = hint;

    public string? Hint { get; }
}

/// <summary>
/// Exports a game without the .NET SDK or the engine's sources, for the installed editor. The player (SolcitePlayer/) is
/// a finished but empty game: the .NET runtime, the engine without the editor, its shaders and fonts. Exporting copies
/// it, puts the project's compiled code in place of its Game.dll and adds the assets. The player of a platform is
/// downloaded from the editor's own release the first time it is needed.
/// </summary>
public static class PlayerExporter
{
    /// <summary>The platforms the releases have a player for (.github/workflows/ci.yml).</summary>
    public static readonly string[] Platforms = { "win-x64", "linux-x64" };

    private const string GameDll = "Game.dll";

    private static string PlayersFolder => Path.Combine(AppContext.BaseDirectory, "Player");

    /// <summary>Where the player for a platform is kept: beside the editor, by version, because the two must match.</summary>
    public static string PlayerFolder(string rid) => Path.Combine(PlayersFolder, Updater.CurrentVersion.ToString(), rid);

    public static string DownloadUrl(string rid) =>
        $"https://github.com/{Updater.Repository}/releases/download/v{Updater.CurrentVersion}{Updater.HiddenSuffix}/SolciteEngine-Player-{rid}.zip";

    /// <summary>Downloads the player if it is not there yet, then exports the saved game into <paramref name="output"/>.</summary>
    public static void Build(ProjectPaths project, string rid, string output, Action<string> print, CancellationToken cancel)
    {
        if (!Platforms.Contains(rid))
            throw new ExportException($"The installed editor cannot build for {rid}.", "macOS games are built from the engine's source code, with the .NET 8 SDK. See the wiki: Exporting.");

        string player = PlayerFolder(rid);
        if (!File.Exists(Path.Combine(player, GameDll))) Download(DownloadUrl(rid), player, print, cancel);
        Export(project, player, rid, output, print, cancel);
    }

    /// <summary>Downloads and unpacks a player. <paramref name="folder"/> only appears once it is complete.</summary>
    internal static void Download(string url, string folder, Action<string> print, CancellationToken cancel)
    {
        string partial = folder + ".partial";
        string zip = folder + ".zip";
        try
        {
            RemoveOtherVersions(Path.GetDirectoryName(folder)!);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);

            print("Downloading the player for this platform (first time only)...");
            Updater.DownloadFileAsync(url, zip, new Percent(print), cancel).GetAwaiter().GetResult();
            cancel.ThrowIfCancellationRequested();
            ZipFile.ExtractToDirectory(zip, partial);
            if (!File.Exists(Path.Combine(partial, GameDll))) throw new InvalidDataException("the download is not a player");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(partial, folder);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ExportException($"There is no player at {url}.", "This version of the editor has no player to export with. Update the editor and try again.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException ||
                                  e is OperationCanceledException && !cancel.IsCancellationRequested)   // a time-out
        {
            throw new ExportException($"Could not download the player: {e.Message}", "The first export for a platform needs the internet: check the connection and try again.");
        }
        finally
        {
            try
            {
                File.Delete(zip);
                if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* cleared by the next download */ }
        }
    }

    /// <summary>An updated editor leaves the players of its earlier versions behind.</summary>
    private static void RemoveOtherVersions(string current)
    {
        string players = Path.GetDirectoryName(current)!;
        if (!Directory.Exists(players)) return;
        foreach (var folder in Directory.GetDirectories(players))
        {
            if (Path.GetFileName(folder) == Path.GetFileName(current) || !Version.TryParse(Path.GetFileName(folder), out _)) continue;
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use: next time */ }
        }
    }

    /// <summary>Makes the game the last Save wrote out of the player in <paramref name="player"/>.</summary>
    internal static void Export(ProjectPaths project, string player, string rid, string output, Action<string> print, CancellationToken cancel)
    {
        var settings = BuildSettings.Load(project);
        if (settings.Compilation != CompilationType.ReadyToRun)
            print($"The compilation type {settings.Compilation} needs the engine's source code: exporting with the ready-made player.");

        print("Compiling the game...");
        byte[] game = Compile(project, player, settings);   // first: nothing is written if a script has an error
        cancel.ThrowIfCancellationRequested();
        string scripts = Path.Combine(output, CScriptExporter.Folder);
        if (CScriptExporter.Files(project).Count > 0)
        {
            print("Compiling the C scripts...");
            var problems = CScriptExporter.Compile(project, rid, scripts, wait: true, cancel);
            if (problems.Count > 0)
                throw new ExportException(string.Join("\n", problems), "The C scripts do not compile: fix what is above and build again.");
        }

        print("Copying the engine and the assets...");
        bool windows = rid.StartsWith("win", StringComparison.Ordinal);
        string playerExe = windows ? "Game.exe" : "Game";
        string exe = Path.Combine(output, settings.ExecutableName() + (windows ? ".exe" : ""));
        CopyFolder(player, output, cancel, except: name => name == playerExe || name == GameDll);
        File.Copy(Path.Combine(player, playerExe), exe, overwrite: true);
        File.WriteAllBytes(Path.Combine(output, GameDll), game);

        // The same files, in the same places, as GeneratedGame.csproj (GameExporter)
        if (settings.Packing == AssetPacking.Loose) CopyFolder(Path.Combine(project.GeneratedGame, "Assets"), Path.Combine(output, "Assets", "Game"), cancel);
        else File.Copy(Path.Combine(project.GeneratedGame, AssetPack.FileName), Path.Combine(output, AssetPack.FileName), overwrite: true);
        var warnings = new List<string>();
        if (CreditsWriter.Write(project, warnings) is { } credits) File.WriteAllText(Path.Combine(output, CreditsWriter.FileName), credits);
        foreach (var warning in warnings) print(warning);
        CopyFolder(project.CustomShaders, Path.Combine(output, "Shaders", "Custom"), cancel, IsReference);
        CopyFolder(project.Skybox, Path.Combine(output, "Assets", "Skybox"), cancel, IsReference);
        CopyFolder(project.Prefabs, Path.Combine(output, "Prefabs"), cancel, IsReference);
        foreach (var prefab in PrefabsElsewhere(project))
        {
            Directory.CreateDirectory(Path.Combine(output, "Prefabs"));
            File.Copy(prefab, Path.Combine(output, "Prefabs", Path.GetFileName(prefab)), overwrite: true);
        }

        if (windows)
        {
            string icon = Path.Combine(project.GeneratedGame, "icon.ico");
            ExeResources.Rewrite(exe, File.Exists(icon) ? File.ReadAllBytes(icon) : null);
        }
        else if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        else print($"On Linux, make the game executable before starting it: chmod +x \"{Path.GetFileName(exe)}\"");
        print($"Exported to {output}");
    }

    /// <summary>The prefabs that were put in other folders of the assets than Prefabs.</summary>
    private static IEnumerable<string> PrefabsElsewhere(ProjectPaths project)
    {
        if (!Directory.Exists(project.Assets)) return Array.Empty<string>();
        string home = Path.GetFullPath(project.Prefabs) + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(project.Assets, "*" + SolciteEngine.Core.Prefab.Extension, SearchOption.AllDirectories)
            .Where(f => !Path.GetFullPath(f).StartsWith(home, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsReference(string name) => name.EndsWith(".reference", StringComparison.OrdinalIgnoreCase);

    private static void CopyFolder(string from, string to, CancellationToken cancel, Func<string, bool>? except = null)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            cancel.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(from, file);
            if (except?.Invoke(relative) == true) continue;
            string target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>
    /// Compiles the project's scripts and Game.cs against the player's own assemblies (not the editor's: the game has no
    /// editor, and the editor may be running on a newer .NET).
    /// </summary>
    private static byte[] Compile(ProjectPaths project, string player, BuildSettings settings)
    {
        bool debug = settings.Kind == BuildKind.Debug;
        var options = new CSharpParseOptions(preprocessorSymbols: new[] { "STANDALONE_GAME", "TRACE", "RELEASE", "NET", "NET8_0", "NETCOREAPP", "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER", "NET8_0_OR_GREATER" }.Concat(debug ? new[] { "DEBUG" } : Array.Empty<string>()));
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(ScriptCompiler.ImplicitUsings + " global using System.Net.Http;", options, "<implicit usings>", Encoding.UTF8) };
        string keys = Path.Combine(project.GeneratedGame, GameExporter.KeyFile);
        var files = project.ScriptFiles.Append(project.GeneratedGameFile).Concat(File.Exists(keys) ? new[] { keys } : Array.Empty<string>());
        foreach (var file in files) trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), options, file, Encoding.UTF8));
        var cProblems = new List<string>();
        foreach (var file in CScriptExporter.Files(project))
            trees.Add(CSharpSyntaxTree.ParseText(CScriptExporter.Stub(file, cProblems), options, file + ".g.cs", Encoding.UTF8));
        if (cProblems.Count > 0) throw new ExportException(string.Join("\n", cProblems), "Fix the C scripts and build again.");

        var references = Directory.EnumerateFiles(player, "*.dll").Where(f => Path.GetFileName(f) != GameDll && IsManaged(f)).Select(f => MetadataReference.CreateFromFile(f));
        var compilation = CSharpCompilation.Create(Path.GetFileNameWithoutExtension(GameDll), trees, references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, mainTypeName: "SolciteEngine.Generated.GameProgram", optimizationLevel: settings.IsOptimized ? OptimizationLevel.Release : OptimizationLevel.Debug,
                nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));

        using var dll = new MemoryStream();
        var emit = compilation.Emit(dll, options: debug ? new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded) : null);   // line numbers in errors
        if (emit.Success) return dll.ToArray();

        var errors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(20).Select(d =>
        {
            var span = d.Location.GetLineSpan();
            return $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {d.Id} {d.GetMessage()}";
        });
        throw new ExportException(string.Join("\n", errors), "The game's code does not compile: fix the errors above and build again.");
    }

    private static bool IsManaged(string file)
    {
        using var pe = new PEReader(File.OpenRead(file));
        return pe.PEHeaders.CorHeader != null;
    }

    /// <summary>Prints the download's progress, every ten percent.</summary>
    internal sealed class Percent : IProgress<double>
    {
        private readonly Action<string> _print;
        private int _last;

        public Percent(Action<string> print) => _print = print;

        public void Report(double value)
        {
            int percent = (int)(value * 10) * 10;
            if (percent == _last) return;
            _last = percent;
            _print($"Downloading... {percent}%");
        }
    }
}
