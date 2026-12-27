using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using SolciteHub.Core;

namespace SolciteHub.Tests;

/// <summary>Finding and installing .NET, and compiling the editor from the source code of a release.</summary>
public sealed class SourceBuildTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-hub-").FullName;
    private readonly HubPaths _paths;

    public SourceBuildTests() => _paths = new HubPaths(Path.Combine(_root, "local"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Write(string file, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private string MakeDotnet(string name, string? runtime = null, string? sdk = null)
    {
        string root = Path.Combine(_root, name);
        Write(Dotnet.Host(root));
        if (runtime != null) Write(Path.Combine(root, "shared", "Microsoft.NETCore.App", runtime, "System.Private.CoreLib.dll"));
        if (sdk != null) Write(Path.Combine(root, "sdk", sdk, "dotnet.dll"));
        return root;
    }

    [Fact]
    public void FindsADotnetThatIsNewEnough()
    {
        string old = MakeDotnet("old", "6.0.1", "6.0.100"), runtime = MakeDotnet("runtime", "10.0.1"), sdk = MakeDotnet("sdk", "8.0.1", "8.0.100");
        var dotnet = new Dotnet(_paths, [Path.Combine(_root, "missing"), old, runtime, sdk]);
        Assert.Equal(runtime, dotnet.Find(DotnetKind.Runtime, 8));
        Assert.Equal(sdk, dotnet.Find(DotnetKind.Sdk, 8));
        Assert.Null(dotnet.Find(DotnetKind.Sdk, 9));
    }

    [Fact]
    public void KnowsWhichDotnetAnEditorNeeds()
    {
        string config = Path.Combine(_root, "SolciteEngine.runtimeconfig.json");
        Assert.Null(Dotnet.RequiredBy(_root));
        Write(config, """{"runtimeOptions":{"rollForward":"Major","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}""");
        Assert.Equal(8, Dotnet.RequiredBy(_root));
        Write(config, """{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"8.0.1"}]}}""");
        Assert.Null(Dotnet.RequiredBy(_root));   // it carries its own
    }

    [Fact]
    public void ReadsMicrosoftsListOfReleases()
    {
        const string json = """
            { "releases": [
              { "runtime": null, "sdk": { "version": "8.0.428", "files": [
                  { "name": "dotnet-sdk-win-x64.exe", "url": "exe", "hash": "e" },
                  { "name": "dotnet-sdk-win-x64.zip", "url": "zip", "hash": "z" },
                  { "name": "dotnet-sdk-linux-x64.tar.gz", "url": "tar", "hash": "t" } ] } },
              { "runtime": { "version": "8.0.33", "files": [
                  { "name": "dotnet-runtime-linux-x64.tar.gz", "url": "old", "hash": "o" } ] } } ] }
            """;
        Assert.Equal(new Dotnet.Package("8.0.428", "zip", "z"), Dotnet.ParsePackage(json, DotnetKind.Sdk, "win-x64"));
        Assert.Equal("tar", Dotnet.ParsePackage(json, DotnetKind.Sdk, "linux-x64")!.Url);
        Assert.Equal("old", Dotnet.ParsePackage(json, DotnetKind.Runtime, "linux-x64")!.Url);
        Assert.Null(Dotnet.ParsePackage(json, DotnetKind.Runtime, "win-x64"));
    }

    [Theory]
    [InlineData(".zip")]
    [InlineData(".tar.gz")]
    public void UnpacksDotnetAndRefusesADamagedDownload(string extension)
    {
        string content = MakeDotnet("content", "8.0.34"), archive = Path.Combine(_root, "archive");
        if (extension == ".zip") ZipFile.CreateFromDirectory(content, archive);
        else
        {
            using var gzip = new GZipStream(File.Create(archive), CompressionLevel.Fastest);
            TarFile.CreateFromDirectory(content, gzip, includeBaseDirectory: false);
        }
        Directory.CreateDirectory(_paths.Dotnet);
        var dotnet = new Dotnet(_paths, []);
        var package = new Dotnet.Package("8.0.34", "https://example.com/dotnet" + extension, "00");
        Assert.Throws<InvalidDataException>(() => dotnet.Unpack(archive, package, DotnetKind.Runtime));
        Assert.Empty(Directory.GetFileSystemEntries(_paths.Dotnet));

        string hash = Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(archive))).ToLowerInvariant();
        string root = dotnet.Unpack(archive, package with { Sha512 = hash }, DotnetKind.Runtime);
        Assert.Equal(root, dotnet.Find(DotnetKind.Runtime, 8));
        Assert.Single(Directory.GetFileSystemEntries(_paths.Dotnet));
    }

    private const string Csproj = "SolciteEngine/SolciteEngine.csproj";

    private string SourceZip(params (string Name, string Text)[] files)
    {
        string zip = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry("Solcite-Engine-1.0/" + name).Open());
            writer.Write(text);
        }
        return zip;
    }

    [Fact]
    public void UnpacksOnlyWhatTheEditorIsBuiltFrom()
    {
        string source = Path.Combine(_root, "source");
        SourceBuilder.UnpackSource(SourceZip((Csproj, "<TargetFramework>net8.0</TargetFramework>"), ("LICENSE", "x"), ("site/index.html", "x")), source);
        Assert.Equal(8, SourceBuilder.RequiredSdk(source));
        Assert.True(File.Exists(Path.Combine(source, "LICENSE")));
        Assert.False(Directory.Exists(Path.Combine(source, "site")));

        Assert.Throws<InvalidDataException>(() => SourceBuilder.UnpackSource(SourceZip(("LICENSE", "x")), Path.Combine(_root, "empty")));
        Assert.Throws<InvalidDataException>(() => SourceBuilder.UnpackSource(SourceZip(("SolciteEngine/../../escaped.txt", "x")), Path.Combine(_root, "bad")));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
    }

    // The tests run on the SDK, so there is one
    private string Sdk => new Dotnet(_paths).Find(DotnetKind.Sdk, 8)!;

    private static readonly EditorRelease Release = new("1.2.3", null, 0, DateTime.UtcNow, "");

    private (SourceBuilder Builder, string Source) MakeSource(string program, string extra = "")
    {
        string source = Path.Combine(_paths.Builds, Release.Version);
        SourceBuilder.UnpackSource(SourceZip(("SolciteEngine/Program.cs", program), (Csproj, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Configurations>Editor</Configurations></PropertyGroup>
              {extra}
            </Project>
            """)), source);
        return (new SourceBuilder(_paths, new Releases(_paths)), source);
    }

    [Fact]
    public async Task CompilesAndInstallsAnEditorThatStarts()
    {
        var (builder, source) = MakeSource("System.Console.Write(\"started\");");
        await builder.BuildAsync(Release, source, Sdk);

        var install = Assert.Single(new EditorInstalls(_paths, new HubState()).Find(), i => i.Source == InstallSource.Hub);
        Assert.Equal("1.2.3", install.Version);
        Assert.Equal(8, Dotnet.RequiredBy(install.Folder));
        var start = new ProcessStartInfo(install.Executable) { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment["DOTNET_ROOT"] = Sdk;
        using var process = Process.Start(start)!;
        Assert.Equal("started", await process.StandardOutput.ReadToEndAsync());

        await builder.CleanAsync(Release);
        Assert.False(Directory.Exists(source));
    }

    /// <summary>A stand-in for the editor writes whether it has a terminal window at its start, and after OwnConsole.Close.</summary>
    [Fact]
    public async Task TheEditorShowsNoTerminal()
    {
        if (!OperatingSystem.IsWindows()) return;   // no other system opens a terminal for a program

        using var resource = new StreamReader(typeof(SourceBuildTests).Assembly.GetManifestResourceStream("OwnConsole.cs")!);
        var (builder, source) = MakeSource("""
            using System.Runtime.InteropServices;
            [DllImport("kernel32.dll")] static extern nint GetConsoleWindow();
            bool before = GetConsoleWindow() != 0;
            SolciteEngine.Utils.OwnConsole.Close();
            Console.ForegroundColor = ConsoleColor.Red;   // what the log does: must not fail without a terminal
            Console.WriteLine("log");
            File.WriteAllText(args[^1], $"{before} {GetConsoleWindow() != 0}");
            """, "<PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>");
        File.WriteAllText(Path.Combine(source, "SolciteEngine", "OwnConsole.cs"), await resource.ReadToEndAsync());
        await builder.BuildAsync(Release, source, Sdk);
        var install = new EditorInstall(Path.Combine(_paths.Editors, Release.Version), Release.Version, InstallSource.Hub);

        async Task<string> Run(ProcessStartInfo start, string result)
        {
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(0, process.ExitCode);
            return File.ReadAllText(result);
        }

        string hub = Path.Combine(_root, "hub.txt"), shortcut = Path.Combine(_root, "shortcut.txt");
        Assert.Equal("False False", await Run(EditorInstalls.StartInfo(install, Sdk, hub), hub));
        Assert.Equal("True False", await Run(new ProcessStartInfo(install.Executable, $"\"{shortcut}\"") { UseShellExecute = true }, shortcut));
    }

    [Fact]
    public async Task SaysWhyABuildFailedAndLeavesNothingBehind()
    {
        var (builder, source) = MakeSource("not C#");
        var error = await Assert.ThrowsAsync<BuildFailedException>(() => builder.BuildAsync(Release, source, Sdk));
        Assert.Contains("CS", error.Message);
        Assert.False(Directory.Exists(_paths.Editors) && Directory.GetFileSystemEntries(_paths.Editors).Length > 0);
    }

    [Fact]
    public async Task ABuildCanBeCancelled()
    {
        string sleep = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";
        var (builder, source) = MakeSource("", $"""
            <Target Name="Wait" BeforeTargets="CoreCompile"><Message Importance="high" Text="waiting" /><Exec Command="{sleep}" /></Target>
            """);
        using var cancel = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            builder.BuildAsync(Release, source, Sdk, line => { if (line.Contains("waiting")) cancel.Cancel(); }, cancel.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(45));
        await builder.CleanAsync(Release);
    }
}
