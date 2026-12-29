using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Native AOT from the installed editor. It compiles the engine and the game into one program, so it needs the engine's
/// source code: the release's own is downloaded into a temporary folder, with the .NET SDK if this computer has none and
/// the packages the compiler asks for, and the whole folder is deleted once the game is built. Only the C++ build tools
/// have to be installed by hand.
/// </summary>
public static class NativeAotExporter
{
    private const string FolderPrefix = "SolciteEngine-aot-", LockName = "in-use";
    private const int Sdk = 8;

    /// <summary>Why this computer cannot build for <paramref name="rid"/>, or null.</summary>
    public static string? Refusal(string rid) => rid == GameBuilder.HostPlatform() ? null
        : $"Native AOT only builds for the system you are on ({Array.Find(GameBuilder.Platforms, p => p.Rid == GameBuilder.HostPlatform()).Name}). " +
          "Choose it as the platform, or pick ReadyToRun.";

    /// <summary>The source code of the release this editor comes from.</summary>
    public static string SourceUrl => $"https://github.com/{Updater.Repository}/archive/refs/tags/{Updater.CurrentTag}.zip";

    /// <summary>Builds the saved game of <paramref name="project"/> into <paramref name="output"/>, printing its progress.</summary>
    public static void Build(ProjectPaths project, string rid, string output, Action<string> print, CancellationToken cancel)
    {
        if (Refusal(rid) is { } refusal) throw new ExportException(refusal);
        if (!HasCppTools())
            throw new ExportException("Native AOT needs the C++ build tools, and this computer has none.", CppHint());
        Build(project, rid, output, SourceUrl, Path.GetTempPath(), print, cancel);
    }

    /// <summary><paramref name="source"/> is the address of the source code's zip, or a zip on this computer.</summary>
    internal static void Build(ProjectPaths project, string rid, string output, string source, string temp, Action<string> print, CancellationToken cancel)
    {
        RemoveLeftovers(temp);
        // A short name: the compiler makes long paths under it, which Windows limits
        string work = Path.Combine(temp, FolderPrefix + Guid.NewGuid().ToString("N")[..8]);
        var buildFiles = new[] { "bin", "obj" }.Select(name => Path.Combine(project.GeneratedGame, name)).ToArray();
        FileStream? inUse = null;
        try
        {
            Directory.CreateDirectory(work);
            inUse = new FileStream(Path.Combine(work, LockName), FileMode.Create, FileAccess.Write, FileShare.None);

            print($"Downloading the engine's source code ({Updater.CurrentTag}), deleted after the build...");
            string zip = Path.Combine(work, "source.zip"), engine = Path.Combine(work, "src");
            if (File.Exists(source)) File.Copy(source, zip);
            else Download(source, zip, print, cancel);
            string engineProject = Unpack(zip, engine);
            File.Delete(zip);
            cancel.ThrowIfCancellationRequested();

            string dotnet = FindSdk() ?? DownloadSdk(Path.Combine(work, "dotnet"), rid, work, print, cancel);

            if (CScriptExporter.Files(project).Count > 0)
            {
                print("Compiling the C scripts...");
                var problems = CScriptExporter.Compile(project, rid, Path.Combine(project.GeneratedGame, CScriptExporter.LibraryFolder, rid), wait: true, cancel);
                if (problems.Count > 0)
                    throw new ExportException(string.Join("\n", problems), "The C scripts do not compile: fix what is above and build again.");
            }

            print("Compiling the engine and the game to machine code (several minutes)...");
            DeleteFolders(buildFiles);
            GameExporter.UseEngine(project, engineProject);
            Publish(dotnet, Path.Combine(project.GeneratedGame, "GeneratedGame.csproj"), rid, output, Path.Combine(work, "packages"), print, cancel);
            print($"Exported to {output}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException ||
                                  e is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new ExportException($"Native AOT build: {e.Message}", "Check the internet connection and the free disk space (a few GB), then build again.");
        }
        finally
        {
            print("Deleting what was downloaded...");
            try
            {
                // The project's own files must not keep pointing at a folder that is gone
                if (File.Exists(project.GeneratedGameFile)) GameExporter.UseEngine(project, null);
                DeleteFolders(buildFiles);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Could not tidy the generated game: {e.Message}"); }
            inUse?.Dispose();
            Delete(work);
        }
    }

    private static void Download(string url, string file, Action<string> print, CancellationToken cancel)
    {
        try
        {
            Updater.DownloadFileAsync(url, file, new PlayerExporter.Percent(print), cancel).GetAwaiter().GetResult();
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ExportException($"There is nothing to download at {url}.", "This version of the editor has no published source code. Update the editor and try again.");
        }
    }

    /// <summary>The engine and the files at the root (not the site or the screenshots). Returns SolciteEngine.csproj.</summary>
    private static string Unpack(string zip, string folder)
    {
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            // GitHub puts everything in one folder, named after the repository and the tag
            string name = entry.FullName[(entry.FullName.IndexOf('/') + 1)..];
            if (name.Length == 0 || name.EndsWith('/') || name.Contains('/') && !name.StartsWith("SolciteEngine/", StringComparison.Ordinal)) continue;
            string file = Path.GetFullPath(Path.Combine(root, name));
            if (!file.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException($"Unsafe path in the source code: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file);
        }
        string project = Path.Combine(root, "SolciteEngine", "SolciteEngine.csproj");
        return File.Exists(project) ? project : throw new InvalidDataException("the source code holds no engine");
    }

    // ---- the .NET SDK -------------------------------------------------------------------------------

    private static string HostName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    /// <summary>The <c>dotnet</c> of an SDK that is already here (the system's, or the one Solcite Hub installed), or null.</summary>
    internal static string? FindSdk()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
            "/usr/share/dotnet", "/usr/lib/dotnet", "/usr/lib64/dotnet", "/usr/local/share/dotnet",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet"),
        };
        string hub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolciteHub", "Dotnet");
        if (Directory.Exists(hub)) roots.AddRange(Directory.GetDirectories(hub));
        roots.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        return roots.OfType<string>().Where(r => r.Length > 0).Select(r => Path.Combine(r, HostName)).FirstOrDefault(HasSdk);
    }

    private static bool HasSdk(string host)
    {
        try
        {
            if (!File.Exists(host)) return false;
            // /usr/bin/dotnet, for one, is a link to the real place
            string root = Path.GetDirectoryName(new FileInfo(host).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? host)!;
            string sdks = Path.Combine(root, "sdk");
            return Directory.Exists(sdks) && Directory.GetDirectories(sdks).Any(v =>
                int.TryParse(Path.GetFileName(v).Split('.')[0], out int major) && major >= Sdk && File.Exists(Path.Combine(v, "dotnet.dll")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Microsoft's .NET SDK, unpacked into <paramref name="folder"/>: nothing is installed on the system.</summary>
    private static string DownloadSdk(string folder, string rid, string work, Action<string> print, CancellationToken cancel)
    {
        print($"Downloading the .NET {Sdk} SDK (about 200 MB), deleted after the build...");
        string list = Path.Combine(work, "releases.json");
        Updater.DownloadFileAsync($"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{Sdk}.0/releases.json", list, null, cancel).GetAwaiter().GetResult();
        var (url, sha512) = SdkPackage(File.ReadAllText(list), rid) ?? throw new InvalidDataException($"Microsoft has no .NET {Sdk} SDK for {rid}");

        string archive = Path.Combine(work, "sdk");
        Download(url, archive, print, cancel);
        using (var stream = File.OpenRead(archive))
            if (!Convert.ToHexString(SHA512.HashData(stream)).Equals(sha512, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("the .NET SDK download is damaged");

        Directory.CreateDirectory(folder);
        if (rid.StartsWith("win", StringComparison.Ordinal)) ZipFile.ExtractToDirectory(archive, folder);
        else
        {
            using var gzip = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
            System.Formats.Tar.TarFile.ExtractToDirectory(gzip, folder, overwriteFiles: false);
        }
        File.Delete(archive);
        return Path.Combine(folder, HostName);
    }

    /// <summary>The newest SDK for this platform in Microsoft's list of releases.</summary>
    internal static (string Url, string Sha512)? SdkPackage(string json, string rid)
    {
        using var doc = JsonDocument.Parse(json);
        string wanted = $"dotnet-sdk-{rid}{(rid.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.gz")}";
        foreach (var release in doc.RootElement.GetProperty("releases").EnumerateArray())
        {
            if (!release.TryGetProperty("sdk", out var sdk) || sdk.ValueKind != JsonValueKind.Object) continue;
            foreach (var file in sdk.GetProperty("files").EnumerateArray())
                if (file.GetProperty("name").GetString() == wanted)
                    return (file.GetProperty("url").GetString() ?? "", file.GetProperty("hash").GetString() ?? "");
        }
        return null;
    }

    // ---- the compiler -------------------------------------------------------------------------------

    private static void Publish(string dotnet, string project, string rid, string output, string packages, Action<string> print, CancellationToken cancel)
    {
        var command = GameBuilder.PublishCommand(project, rid, output);
        command.FileName = dotnet;
        command.ArgumentList.Add("--disable-build-servers");   // one left running would keep the downloaded files open
        command.UseShellExecute = false;
        command.CreateNoWindow = true;
        command.RedirectStandardOutput = true;
        command.RedirectStandardError = true;
        command.Environment.Remove("DOTNET_HOST_PATH");
        command.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(new FileInfo(dotnet).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? dotnet)!;
        command.Environment["DOTNET_NOLOGO"] = "1";
        command.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        // The compiler and the runtime packs (hundreds of MB) go in the temporary folder, so they leave with it
        command.Environment["NUGET_PACKAGES"] = packages;
        command.Environment["NUGET_HTTP_CACHE_PATH"] = packages + "-http";

        var lines = new List<string>();
        void Line(object _, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            lock (lines) lines.Add(e.Data);
            print(e.Data);
        }

        using var process = new Process { StartInfo = command };
        process.OutputDataReceived += Line;
        process.ErrorDataReceived += Line;
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception e) { throw new ExportException($"Cannot start '{dotnet}': {e.Message}"); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (cancel.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it just ended */ }
        }))
            process.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode == 0) return;

        string text = string.Join("\n", lines);
        var errors = lines.Where(l => l.Contains("error ", StringComparison.Ordinal)).Select(l => l.Trim()).Distinct().Take(20).ToList();
        throw new ExportException(errors.Count > 0 ? string.Join("\n", errors) : $"dotnet stopped with code {process.ExitCode}.", GameBuilder.Explain(text));
    }

    // ---- the C++ build tools ------------------------------------------------------------------------

    /// <summary>The linker Native AOT ends with: Visual Studio's C++ tools on Windows, clang or gcc elsewhere.</summary>
    internal static bool HasCppTools()
    {
        if (!OperatingSystem.IsWindows())
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Any(folder => File.Exists(Path.Combine(folder, "clang")) || File.Exists(Path.Combine(folder, "gcc")));

        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return false;
        string tools = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "ARM64" : "x86.x64";
        var info = new ProcessStartInfo(vswhere) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-latest", "-prerelease", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools." + tools, "-property", "installationPath" })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        string found = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return found.Trim().Length > 0;
    }

    private static string CppHint() => OperatingSystem.IsWindows()
        ? "Install \"Build Tools for Visual Studio\" (free, several GB) with the workload \"Desktop development with C++\": https://visualstudio.microsoft.com/downloads/ Then build again, or pick ReadyToRun."
        : OperatingSystem.IsMacOS() ? "Run \"xcode-select --install\" in a terminal, then build again, or pick ReadyToRun."
        : "Install clang and zlib1g-dev (for example: sudo apt install clang zlib1g-dev), then build again, or pick ReadyToRun.";

    // ---- cleaning up --------------------------------------------------------------------------------

    /// <summary>What a build that was cut short (the editor closed or crashed) left behind.</summary>
    private static void RemoveLeftovers(string temp)
    {
        if (!Directory.Exists(temp)) return;
        foreach (var folder in Directory.GetDirectories(temp, FolderPrefix + "*"))
        {
            try
            {
                string held = Path.Combine(folder, LockName);
                if (File.Exists(held)) new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();   // throws while a build holds it
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            Delete(folder);
        }
    }

    private static void DeleteFolders(IEnumerable<string> folders)
    {
        foreach (var folder in folders)
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Windows keeps the files of a compiler that was just stopped locked for a moment: tries again for two seconds.</summary>
    private static void Delete(string folder)
    {
        for (int attempt = 0; Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    Log.Warn($"Could not delete {folder}: {e.Message}. The next Native AOT build tries again.");
                    return;
                }
                Thread.Sleep(200);
            }
        }
    }
}
