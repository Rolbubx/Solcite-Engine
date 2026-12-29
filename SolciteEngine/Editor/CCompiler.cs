using SolciteEngine.Scripting;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SolciteEngine.Editor;

/// <summary>The result of compiling one C script: the library, or the errors. Neither while there is no compiler yet.</summary>
public sealed record CBuild(string Library, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<CParameter> Parameters { get; init; } = Array.Empty<CParameter>();
}

/// <summary>
/// Compiles the C scripts (<c>*.c</c>) into native libraries. On Windows it uses Visual Studio's compiler, else Zig (the
/// copy the editor downloaded, or the PATH); elsewhere Zig. SOLCITE_ZIG names a Zig to use instead. Zig is downloaded
/// when there is nothing to compile with, and also builds for the other systems when a game is exported for them.
/// </summary>
public sealed partial class CCompiler
{
    public const string ZigVersion = "0.14.1";

    /// <summary>A compiler found on this computer: Zig, or Visual Studio's vcvars64.bat.</summary>
    internal sealed record Toolchain(bool IsVisualStudio, string Path)
    {
        public string Name => IsVisualStudio ? "Visual Studio" : "Zig";
    }

    // The official Zig builds as published on PyPI (the "ziglang" package): a zip, which .NET unpacks by itself
    private static readonly Dictionary<string, (string Url, string Sha256)> Downloads = new()
    {
        ["win-x64"] = ("9d/53/b15661c6f4442c0e1ec1223c17f7a47e5cc108cb171bbdadbc675479582d/ziglang-0.14.1-py3-none-win_amd64.whl",
            "e4f7e089a44d5ce34181853a90cdb8456e63c6640f5d44b844a117055326c375"),
        ["linux-x64"] = ("9d/ef/494f128ea7ec3345850bbd75d2cb7b987006fb5601c37543e8fa83e5e3d4/ziglang-0.14.1-py3-none-manylinux_2_12_x86_64.manylinux2010_x86_64.musllinux_1_1_x86_64.whl",
            "6eb9d4d759b292c83810dbee2e9e8e3fbfbf01d864e6e9811bae711fd74e1c2f"),
        ["osx-arm64"] = ("16/a8/6989b2d0f61f6b33ec7f711b48089fc9d1a53787ce657e81b0b941d22f59/ziglang-0.14.1-py3-none-macosx_12_0_arm64.whl",
            "eae7d46746b8e80a4d1a8369b09f7a6aace973ee39207b1b63cfb6bb086e84dc"),
        ["osx-x64"] = ("fa/15/ff2df54335b247df74776a65904a704402904fd503fc185d386e0b03f27c/ziglang-0.14.1-py3-none-macosx_12_0_x86_64.whl",
            "7b880229c41e822c0388318de89dffe034a146ce44a7342b7e74b167329a67b9"),
    };

    private static readonly object Gate = new();
    private static Task<string?>? _download;
    private static Toolchain? _found;

    private readonly Func<Toolchain?> _find;

    public CCompiler() : this(Find) { }

    internal CCompiler(Func<Toolchain?> find) => _find = find;

    /// <summary>The download of Zig, while or after it runs; its result is what went wrong, or null.</summary>
    internal static Task<string?>? Download => _download;

    // What Zig calls the platforms games are built for. An old glibc, so that a Linux game runs on older systems too
    private static readonly Dictionary<string, string> Targets = new()
    {
        ["win-x64"] = "x86_64-windows-gnu",
        ["linux-x64"] = "x86_64-linux-gnu.2.27",
        ["osx-arm64"] = "aarch64-macos",
        ["osx-x64"] = "x86_64-macos",
    };

    /// <summary>The file name ending of a native library on <paramref name="rid"/>, or on this computer.</summary>
    internal static string Extension(string? rid = null) =>
        (rid?.StartsWith("win") ?? OperatingSystem.IsWindows()) ? ".dll" : (rid?.StartsWith("osx") ?? OperatingSystem.IsMacOS()) ? ".dylib" : ".so";

    /// <summary>
    /// Compiles one script into <paramref name="folder"/>; the same sources give the same file, which is reused. With
    /// <paramref name="rid"/>, for a game on that platform rather than for the editor.
    /// </summary>
    public CBuild Compile(string source, string folder, string? rid = null)
    {
        string name = Path.GetFileNameWithoutExtension(source);
        string prepared;
        List<CParameter> parameters;
        try
        {
            List<string> problems;
            (prepared, parameters, problems) = CSource.Read(source, File.ReadAllText(source));
            if (problems.Count > 0) return new CBuild("", problems, Array.Empty<string>());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new CBuild("", new[] { $"{name}.c(1,1): could not be read: {e.Message}" }, Array.Empty<string>());
        }
        return Build(source, prepared, folder, rid) with { Parameters = parameters };
    }

    private CBuild Build(string source, string text, string folder, string? rid)
    {
        string name = Path.GetFileNameWithoutExtension(source);
        // Visual Studio only builds for Windows: a game for another platform needs Zig (the only compiler off Windows anyway)
        bool here = rid == null || (rid == "win-x64" && OperatingSystem.IsWindows());
        if ((here ? _find() : FindZig()) is not { } tool)
        {
            StartDownload();
            string why = _download is { IsCompletedSuccessfully: true, Result: { } problem }
                ? $"Could not download the C compiler: {problem} Install Visual Studio with 'Desktop development with C++', or check the connection and Recompile."
                : "Downloading the C compiler (Zig, about 80 MB, first time only): C scripts run once it is here.";
            return new CBuild("", Array.Empty<string>(), new[] { why });
        }

        try
        {
            Directory.CreateDirectory(folder);
            string include = Path.Combine(folder, "include");
            Directory.CreateDirectory(include);
            string header = Path.Combine(include, "solcite.h"), runtime = Path.Combine(include, "solcite_runtime.c");
            WriteIfChanged(header, Resource("solcite.h"));
            WriteIfChanged(runtime, Resource("solcite_runtime.c"));
            string api = Path.Combine(include, "solcite_api.h");
            WriteIfChanged(api, CScriptExports.Header);

            string scripts = Path.GetDirectoryName(Path.GetFullPath(source))!;
            var inputs = new[] { header, runtime }.Concat(Directory.EnumerateFiles(scripts, "*.h"));
            var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes(tool.Path));
            hash.AppendData(Encoding.UTF8.GetBytes(rid ?? ""));
            hash.AppendData(Encoding.UTF8.GetBytes(text));
            foreach (var input in inputs) hash.AppendData(File.ReadAllBytes(input));
            string extension = Extension(rid);
            string library = Path.GetFullPath(Path.Combine(folder, $"{name}-{Convert.ToHexString(hash.GetHashAndReset())[..16]}{extension}"));
            if (File.Exists(library)) return new CBuild(library, Array.Empty<string>(), Array.Empty<string>());

            string prepared = Path.GetFullPath(Path.Combine(folder, "src", name + ".c"));
            Directory.CreateDirectory(Path.GetDirectoryName(prepared)!);
            File.WriteAllText(prepared, text);
            string building = library + ".new" + extension;
            var command = tool.IsVisualStudio
                ? VisualStudioCommand(tool.Path, prepared, runtime, include, scripts, building, Path.Combine(folder, "obj", name))
                : ZigCommand(tool.Path, prepared, runtime, include, scripts, building, folder, rid);
            var (code, output) = Run(command);
            var diagnostics = Diagnostics(output).ToList();
            var errors = diagnostics.Where(d => d.IsError).Select(d => d.Text).ToList();
            var warnings = diagnostics.Where(d => !d.IsError).Select(d => d.Text).ToList();
            if (code != 0 || !File.Exists(building))
            {
                if (errors.Count == 0) errors.Add($"{name}.c(1,1): {tool.Name} failed: {output.Trim()}");
                return new CBuild("", errors, warnings);
            }
            File.Move(building, library, overwrite: true);
            return new CBuild(library, Array.Empty<string>(), warnings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return new CBuild("", new[] { $"{name}.c(1,1): could not compile with {tool.Name}: {e.Message}" }, Array.Empty<string>());
        }
    }

    private static ProcessStartInfo ZigCommand(string zig, string source, string runtime, string include, string scripts, string output, string folder, string? rid)
    {
        var info = new ProcessStartInfo(zig);
        foreach (var argument in new[] { "cc", "-shared", "-O2", "-std=c11", "-fno-sanitize=undefined", "-I" + include, "-I" + scripts, "-include", "solcite.h", source, runtime, "-o", output })
            info.ArgumentList.Add(argument);
        if (rid != null && Targets.TryGetValue(rid, out var target)) { info.ArgumentList.Add("-target"); info.ArgumentList.Add(target); }
        if (Extension(rid) != ".dll") { info.ArgumentList.Add("-fPIC"); info.ArgumentList.Add("-lm"); }
        info.Environment["ZIG_LOCAL_CACHE_DIR"] = Path.GetFullPath(Path.Combine(folder, "zig-cache"));
        return info;
    }

    internal static ProcessStartInfo VisualStudioCommand(string vcvars, string source, string runtime, string include, string scripts, string output, string objects)
    {
        Directory.CreateDirectory(objects);
        // /Fo and /Fe keep every file Visual Studio writes out of the project's scripts folder
        return new ProcessStartInfo("cmd.exe",
            $"/d /s /c \"call \"{vcvars}\" >nul && cl /nologo /utf-8 /std:c11 /O2 /MT /LD /I\"{include}\" /I\"{scripts}\" /FIsolcite.h " +
            $"\"{source}\" \"{runtime}\" /Fo\"{objects.TrimEnd('\\', '/')}/\" /Fe\"{output}\" /link /IMPLIB:\"{Path.Combine(objects, "script.lib")}\"\"");
    }

    private static (int Code, string Output) Run(ProcessStartInfo info)
    {
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("the compiler did not finish within 3 minutes");
        }
        return (process.ExitCode, output.Result + error.Result);
    }

    // "path:3:5: error: text" (Zig) and "path(3): error C2065: text" (Visual Studio)
    [GeneratedRegex(@"^(?<file>.+?)(?::(?<line>\d+):(?<column>\d+):|\((?<line>\d+)(?:,(?<column>\d+))?\)\s*:)\s*(?:fatal )?(?<kind>error|warning)\b:?\s*(?<message>.*)$")]
    private static partial Regex Diagnostic();

    /// <summary>The compiler's errors and warnings, written like the C# ones so the console and the code editor read them.</summary>
    internal static IEnumerable<(bool IsError, string Text)> Diagnostics(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            if (Diagnostic().Match(line.TrimEnd('\r')) is not { Success: true } m) continue;
            string column = m.Groups["column"].Success ? m.Groups["column"].Value : "1";
            string file = m.Groups["file"].Value;
            file = file[(file.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
            yield return (m.Groups["kind"].Value == "error", $"{file}({m.Groups["line"].Value},{column}): {m.Groups["message"].Value}");
        }
    }

    // ---- finding the compiler --------------------------------------------------------------------

    private static string Tools => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SolciteEngine", "zig-" + ZigVersion);

    private static string ZigName => OperatingSystem.IsWindows() ? "zig.exe" : "zig";

    internal static Toolchain? Find()
    {
        if (_found != null && File.Exists(_found.Path)) return _found;
        if (Environment.GetEnvironmentVariable("SOLCITE_ZIG") is { Length: > 0 } chosen && File.Exists(chosen)) return _found = new Toolchain(false, chosen);
        return _found = FindVisualStudio() is { } vcvars ? new Toolchain(true, vcvars) : FindZig();
    }

    private static Toolchain? FindZig()
    {
        var places = new[] { Environment.GetEnvironmentVariable("SOLCITE_ZIG"), Path.Combine(Tools, ZigName) }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(folder => Path.Combine(folder, ZigName)));
        return places.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p)) is { } zig ? new Toolchain(false, zig) : null;
    }

    /// <summary>vcvars64.bat of a Visual Studio (or its Build Tools) that has the C++ compiler, or null.</summary>
    internal static string? FindVisualStudio()
    {
        if (!OperatingSystem.IsWindows()) return null;
        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        try
        {
            var info = new ProcessStartInfo(vswhere);
            foreach (var argument in new[] { "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath" })
                info.ArgumentList.Add(argument);
            string folder = Run(info).Output.Trim();
            string vcvars = Path.Combine(folder, "VC", "Auxiliary", "Build", "vcvars64.bat");
            return folder.Length > 0 && File.Exists(vcvars) ? vcvars : null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return null;
        }
    }

    // ---- downloading Zig -------------------------------------------------------------------------

    private static void StartDownload()
    {
        lock (Gate)
        {
            // One at a time. After a failure, a minute before trying again, so that the failure is what gets reported
            if (_download is { IsCompleted: false }) return;
            if (_download is { IsCompletedSuccessfully: true, Result: not null } && DateTime.UtcNow - _ended < TimeSpan.FromMinutes(1)) return;
            _download = Task.Run(async () =>
            {
                var problem = await DownloadZig();
                _ended = DateTime.UtcNow;
                return problem;
            });
        }
    }

    private static DateTime _ended;

    private static async Task<string?> DownloadZig()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string rid = $"{os}-{(RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64")}";
        if (!Downloads.TryGetValue(rid, out var download)) return $"there is no download for {rid}.";

        string zip = Tools + ".zip", partial = Tools + ".partial";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Tools)!);
            await Utils.Updater.DownloadFileAsync("https://files.pythonhosted.org/packages/" + download.Url, zip, null, CancellationToken.None);
            await using (var stream = File.OpenRead(zip))
                if (Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant() != download.Sha256)
                    return "the download is damaged.";

            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            ZipFile.ExtractToDirectory(zip, partial);
            string folder = Path.Combine(partial, "ziglang");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Path.Combine(folder, ZigName), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (Directory.Exists(Tools)) Directory.Delete(Tools, recursive: true);
            Directory.Move(folder, Tools);
            return null;
        }
        catch (Exception e)
        {
            return e.Message.TrimEnd('.') + ".";
        }
        finally
        {
            try
            {
                File.Delete(zip);
                if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* replaced by the next download */ }
        }
    }

    // ---- files -----------------------------------------------------------------------------------

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SolciteEngine.CScripts." + name)!;
        return new StreamReader(stream).ReadToEnd();
    }

    private static void WriteIfChanged(string file, string text)
    {
        if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);
    }
}
