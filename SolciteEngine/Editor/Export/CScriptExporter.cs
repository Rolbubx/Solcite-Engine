namespace SolciteEngine.Editor.Export;

/// <summary>
/// The C scripts of a built game: the class that stands for each one in the game's code, which looks for its library in
/// <c>CScripts/</c> beside the game, and that library, compiled for the game's platform.
/// </summary>
internal static class CScriptExporter
{
    /// <summary>The folder of the libraries beside the game, and of the classes in the generated game.</summary>
    public const string Folder = "CScripts";

    /// <summary>The generated game's folder of libraries, one folder per platform.</summary>
    public const string LibraryFolder = "c-scripts";

    public static IReadOnlyList<string> Files(ProjectPaths project) =>
        project.ScriptFolders.Where(Directory.Exists).SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Where(ScriptWorkspace.IsC).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The C# class of the script in a built game. Its parameters are read from the C file.</summary>
    public static string Stub(string file, List<string> problems)
    {
        var (_, parameters, found) = CSource.Read(file, File.ReadAllText(file));
        problems.AddRange(found);
        return ScriptWorkspace.CStub(file, Folder + "/" + Path.GetFileNameWithoutExtension(file), parameters);
    }

    /// <summary>
    /// Compiles every C script for <paramref name="rid"/> into <paramref name="destination"/>, and returns what stopped
    /// any of them. With <paramref name="wait"/>, a missing compiler is downloaded first (else it only starts).
    /// </summary>
    public static List<string> Compile(ProjectPaths project, string rid, string destination, bool wait, CancellationToken cancel = default)
    {
        var problems = new List<string>();
        var compiler = new CCompiler();
        string cache = Path.Combine(project.Cache, "c-scripts", "export", rid);
        foreach (var file in Files(project))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            var build = compiler.Compile(file, cache, rid);
            if (wait && build.Library.Length == 0 && build.Errors.Count == 0 && CCompiler.Download is { } download)
            {
                download.Wait(cancel);
                build = compiler.Compile(file, cache, rid);
            }
            if (build.Library.Length == 0)
            {
                problems.AddRange(build.Errors.Count > 0 ? build.Errors : build.Warnings);
                continue;
            }
            Directory.CreateDirectory(destination);
            File.Copy(build.Library, Path.Combine(destination, name + CCompiler.Extension(rid)), overwrite: true);
        }
        return problems;
    }
}
