using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace SolciteHub.Core;

/// <summary>The compiler reported an error; the build log has the details.</summary>
public sealed class BuildFailedException(string message) : Exception(message);

/// <summary>Downloads the source code of a release and compiles the editor from it, with the command the releases are made with.</summary>
public sealed class SourceBuilder(HubPaths paths, Releases releases)
{
    internal const string Project = "SolciteEngine/SolciteEngine.csproj";

    /// <summary>Downloads and unpacks the source code of a release. Returns its folder, which <see cref="CleanAsync"/> deletes.</summary>
    public async Task<string> DownloadAsync(EditorRelease release, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        string folder = Path.Combine(paths.Builds, release.Version), zip = Path.Combine(paths.Builds, $".{release.Version}.zip");
        Directory.CreateDirectory(paths.Builds);
        await CleanAsync(release);
        try
        {
            await Download.FileAsync(release.SourceUrl, zip, progress, cancel);
            await Task.Run(() => UnpackSource(zip, folder), cancel);
            return folder;
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    /// <summary>Unpacks what the editor is built from: SolciteEngine/ and the files at the root, not the site or the screenshots.</summary>
    public static void UnpackSource(string zip, string folder)
    {
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            // GitHub puts everything in one folder, named after the repository and the tag
            string name = entry.FullName[(entry.FullName.IndexOf('/') + 1)..];
            if (name.Length == 0 || name.EndsWith('/')) continue;
            if (name.Contains('/') && !name.StartsWith("SolciteEngine/")) continue;
            string file = Path.GetFullPath(Path.Combine(root, name));
            if (!file.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException($"Unsafe path in the source code: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file);
        }
        if (!File.Exists(Path.Combine(root, Project))) throw new InvalidDataException("The source code holds no editor.");
    }

    /// <summary>The major version of the .NET SDK the source code needs.</summary>
    public static int RequiredSdk(string source) => SdkIn(File.ReadAllText(Path.Combine(source, Project)));

    /// <summary>The same, from the text of the project file.</summary>
    public static int SdkIn(string project)
    {
        var match = Regex.Match(project, @"<TargetFramework>net(\d+)\.\d+</TargetFramework>");
        return match.Success ? int.Parse(match.Groups[1].Value) : throw new InvalidDataException("The source code does not say which .NET it needs.");
    }

    public static ProcessStartInfo Command(string source, string version, string dotnetRoot, string output)
    {
        var start = new ProcessStartInfo(Dotnet.Host(dotnetRoot))
        {
            WorkingDirectory = source, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        // --disable-build-servers: a compiler left running would keep the files of the build open
        foreach (var argument in new[] { "publish", Project, "-c", "Editor", "-r", Dotnet.Platform, "--self-contained", "false", $"-p:Version={version}",
                                         "-o", output, "--nologo", "-v", "minimal", "--disable-build-servers" })
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_ROOT"] = dotnetRoot;
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        return start;
    }

    /// <summary>Compiles the source code and installs the editor. <paramref name="log"/> gets each line the build prints, on any thread.</summary>
    public async Task BuildAsync(EditorRelease release, string source, string dotnetRoot, Action<string>? log = null, CancellationToken cancel = default)
    {
        string output = Path.Combine(paths.Editors, $".{release.Version}.partial");
        await DeleteAsync(output);
        try
        {
            var errors = new ConcurrentQueue<string>();
            void Line(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                if (line.Contains("error ", StringComparison.OrdinalIgnoreCase)) errors.Enqueue(line.Trim());
                log?.Invoke(line.TrimEnd());
            }

            int exitCode = await RunAsync(Command(source, release.Version, dotnetRoot, output), Line, cancel);
            if (exitCode != 0)
                throw new BuildFailedException(errors.TryPeek(out var first) ? first : $"dotnet stopped with code {exitCode}.");
            await Task.Run(() => releases.Finish(output, release.Version, release.Channel), cancel);
        }
        finally
        {
            // What stays is hidden, and the next build of this version deletes it: no reason to hide how this one ended
            try { await DeleteAsync(output); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<int> RunAsync(ProcessStartInfo command, Action<string?> line, CancellationToken cancel)
    {
        using var process = new Process { StartInfo = command };
        process.OutputDataReceived += (_, e) => line(e.Data);
        process.ErrorDataReceived += (_, e) => line(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            // The compiler runs in child processes; wait for them to let go of the files
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        return process.ExitCode;
    }

    /// <summary>Deletes the source code of a release: it is over 100 MB once compiled.</summary>
    public Task CleanAsync(EditorRelease release) => DeleteAsync(Path.Combine(paths.Builds, release.Version));

    /// <summary>Windows keeps the files of a build that was just stopped locked for a moment: tries again for two seconds.</summary>
    private static Task DeleteAsync(string folder) => Task.Run(async () =>
    {
        for (int attempt = 0; Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (attempt < 10 && (e is IOException or UnauthorizedAccessException)) { await Task.Delay(200); }
        }
    });
}
