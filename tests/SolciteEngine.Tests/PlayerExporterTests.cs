using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SkiaSharp;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Tests;

/// <summary>A test with a published SolcitePlayer (see the "Export" job of .github/workflows/ci.yml): SOLCITE_PLAYER is its folder.</summary>
public sealed class PlayerFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("SOLCITE_PLAYER");

    public PlayerFactAttribute()
    {
        if (string.IsNullOrEmpty(Folder)) Skip = "Needs a published SolcitePlayer: set SOLCITE_PLAYER to its folder.";
    }
}

public sealed class PlayerExporterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-export-").FullName;
    private readonly ProjectPaths _project;
    private readonly List<string> _printed = new();

    public PlayerExporterTests()
    {
        _project = ProjectPaths.Create(_root, "Export", out _)!;
        new BuildSettings { ExeName = "My Game" }.Save(_project);
        Write(Path.Combine(_project.Scripts, "Enemies", "Ghost.cs"), "public class Ghost : Script { public static string Name => \"ghost\"; }");
        // A Game.cs that opens no window: the test machines have no OpenGL
        Write(_project.GeneratedGameFile, """
            #if STANDALONE_GAME
            namespace SolciteEngine.Generated
            {
                public static class GameProgram
                {
                    public static int Main() { Console.WriteLine($"{Ghost.Name} {System.Text.Json.JsonSerializer.Serialize(new[] { 1, 2 })} {SolciteEngine.Utils.Updater.Repository}"); return 7; }
                }
            }
            #endif
            """);
        Write(Path.Combine(_project.GeneratedGame, "Assets", "Models", "rock.obj"), "o rock");
        Write(Path.Combine(_project.CustomShaders, "Water.frag"), "void main() {}");
        Write(Path.Combine(_project.CustomShaders, "Water.frag.reference"), "{}");
        Write(Path.Combine(_project.Prefabs, "Tree.prefab"), "{}");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    /// <summary>What a player's folder holds, as far as the exporter can tell: the assemblies to compile against and an exe.</summary>
    private string FakePlayer()
    {
        string folder = Path.Combine(_root, "player");
        Directory.CreateDirectory(folder);
        string[] names = { "System.Private.CoreLib", "System.Runtime", "System.Console", "System.Collections", "System.Linq", "System.Net.Http",
                           "System.Threading", "System.Text.Json", "SolciteEngine", "OpenTK.Mathematics", "OpenTK.Windowing.GraphicsLibraryFramework" };
        foreach (var path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
            if (names.Contains(Path.GetFileNameWithoutExtension(path))) File.Copy(path, Path.Combine(folder, Path.GetFileName(path)), overwrite: true);
        File.WriteAllText(Path.Combine(folder, "Game.dll"), "the empty game");
        File.WriteAllText(Path.Combine(folder, "Game"), "a Linux program");
        File.WriteAllBytes(Path.Combine(folder, "Game.exe"), WindowsProgram());
        return folder;
    }

    /// <summary>A Windows program with version information and a manifest.</summary>
    private static byte[] WindowsProgram()
    {
        var compilation = CSharpCompilation.Create("Game", new[] { CSharpSyntaxTree.ParseText("class P { static void Main() { } }") },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) }, new CSharpCompilationOptions(OutputKind.ConsoleApplication, platform: Platform.X64));
        using var exe = new MemoryStream();
        Assert.True(compilation.Emit(exe, win32Resources: compilation.CreateDefaultWin32Resources(true, false, null, null)).Success);
        return exe.ToArray();
    }

    private string Export(string player, string rid)
    {
        string output = Path.Combine(_root, "out-" + rid);
        PlayerExporter.Export(_project, player, rid, output, _printed.Add, CancellationToken.None);
        return output;
    }

    private void SaveIcon()
    {
        using var bitmap = new SKBitmap(32, 32);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        File.WriteAllBytes(Path.Combine(_project.GeneratedGame, "icon.ico"), IconWriter.Ico(image));
    }

    [Theory]
    [InlineData("linux-x64", "My Game")]
    [InlineData("win-x64", "My Game.exe")]
    [Trait(Critical.Category, Critical.Value)]
    public void ExportFillsThePlayerWithTheGame(string rid, string exe)
    {
        string output = Export(FakePlayer(), rid);

        Assert.True(File.Exists(Path.Combine(output, exe)));
        Assert.False(File.Exists(Path.Combine(output, rid == "win-x64" ? "Game.exe" : "Game")));
        Assert.Equal("Game", System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(output, "Game.dll")).Name);
        Assert.True(File.Exists(Path.Combine(output, "SolciteEngine.dll")));
        Assert.True(File.Exists(Path.Combine(output, "Assets", "Game", "Models", "rock.obj")));
        Assert.True(File.Exists(Path.Combine(output, "Shaders", "Custom", "Water.frag")));
        Assert.False(File.Exists(Path.Combine(output, "Shaders", "Custom", "Water.frag.reference")));
        Assert.True(File.Exists(Path.Combine(output, "Prefabs", "Tree.prefab")));
    }

    [Fact]
    public void APackedGameShipsItsPackOnly()
    {
        new BuildSettings { Packing = AssetPacking.Fast }.Save(_project);
        File.WriteAllText(Path.Combine(_project.GeneratedGame, "Assets.pak"), "pack");
        string output = Export(FakePlayer(), "linux-x64");
        Assert.True(File.Exists(Path.Combine(output, "Assets.pak")));
        Assert.False(Directory.Exists(Path.Combine(output, "Assets", "Game")));
    }

    [Fact]
    public void AScriptErrorIsReportedAndNothingIsWritten()
    {
        Write(Path.Combine(_project.Scripts, "Broken.cs"), "public class Broken : Script { int x = nothing; }");
        var error = Assert.Throws<ExportException>(() => Export(FakePlayer(), "linux-x64"));
        Assert.Contains("Broken.cs(1,", error.Message);
        Assert.Contains("CS0103", error.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "out-linux-x64")));
    }

    [Fact]
    public void TheWindowsExeGetsTheIconAndLosesThePlayersVersion()
    {
        SaveIcon();
        string player = FakePlayer();
        var before = ExeResources.Read(File.ReadAllBytes(Path.Combine(player, "Game.exe")));
        var after = ExeResources.Read(File.ReadAllBytes(Path.Combine(Export(player, "win-x64"), "My Game.exe")));

        Assert.Contains(before, r => r.Type is 16);
        Assert.DoesNotContain(after, r => r.Type is 16);
        Assert.Equal(before.Single(r => r.Type is 24).Data, after.Single(r => r.Type is 24).Data);   // the manifest is kept
        Assert.Equal(IconWriter.Sizes.Length, after.Count(r => r.Type is 3));
        Assert.Equal(6 + 14 * IconWriter.Sizes.Length, after.Single(r => r.Type is 14).Data.Length);
        byte[] ico = File.ReadAllBytes(Path.Combine(_project.GeneratedGame, "icon.ico"));
        Assert.All(after.Where(r => r.Type is 3), r => Assert.True(ico.AsSpan().IndexOf(r.Data) > 0));
    }

    [Fact]
    public void TheWindowsExeOpensNoTerminal()
    {
        static ushort Subsystem(string exe)
        {
            byte[] file = File.ReadAllBytes(exe);
            return BitConverter.ToUInt16(file, BitConverter.ToInt32(file, 0x3C) + 24 + ExeResources.SubsystemOffset);
        }
        string player = FakePlayer();
        Assert.Equal(3, Subsystem(Path.Combine(player, "Game.exe")));
        Assert.Equal(ExeResources.WindowedProgram, Subsystem(Path.Combine(Export(player, "win-x64"), "My Game.exe")));   // without an icon too
    }

    /// <summary>Game.cs leaves the debug tools on only where DEBUG is defined.</summary>
    [Theory]
    [InlineData(BuildKind.Deploy, false)]
    [InlineData(BuildKind.Debug, true)]
    public void OnlyADebugBuildDefinesDebug(BuildKind kind, bool expected)
    {
        Write(Path.Combine(_project.Scripts, "Probe.cs"), """
            public class Probe : Script
            {
            #if DEBUG
                public static void OnlyInDebug() { }
            #endif
            }
            """);
        new BuildSettings { ExeName = "My Game", Kind = kind }.Save(_project);
        byte[] game = File.ReadAllBytes(Path.Combine(Export(FakePlayer(), "linux-x64"), "Game.dll"));
        using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(game));
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(game).Contains("OnlyInDebug"));
        Assert.Equal(expected, pe.ReadDebugDirectory().Any(e => e.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.EmbeddedPortablePdb));
    }

    [Fact]
    public void ADownloadedPlayerIsUnpackedAndReplacesOlderVersions()
    {
        string source = Path.Combine(_root, "source"), players = Path.Combine(_root, "players");
        Write(Path.Combine(source, "Game.dll"), "game");
        ZipFile.CreateFromDirectory(source, Path.Combine(_root, "player.zip"));
        Write(Path.Combine(players, "0.1.0.1", "linux-x64", "Game.dll"), "old");
        string folder = Path.Combine(players, "0.1.0.2", "linux-x64");

        using var server = new Server(File.ReadAllBytes(Path.Combine(_root, "player.zip")));
        PlayerExporter.Download(server.Url + "player.zip", folder, _printed.Add, CancellationToken.None);

        Assert.Equal("game", File.ReadAllText(Path.Combine(folder, "Game.dll")));
        Assert.Equal(new[] { folder }, Directory.GetFileSystemEntries(Path.GetDirectoryName(folder)!));   // no .zip or .partial left
        Assert.False(Directory.Exists(Path.Combine(players, "0.1.0.1")));
    }

    [Fact]
    public void AMissingPlayerSaysWhatToDo()
    {
        using var server = new Server(null);
        string folder = Path.Combine(_root, "players", "0.1.0", "linux-x64");
        var error = Assert.Throws<ExportException>(() => PlayerExporter.Download(server.Url + "player.zip", folder, _printed.Add, CancellationToken.None));
        Assert.Contains("Update the editor", error.Hint);
        Assert.False(Directory.Exists(folder));
        Assert.Contains("source code", Assert.Throws<ExportException>(() => PlayerExporter.Build(_project, "osx-arm64", _root, _printed.Add, CancellationToken.None)).Hint);
    }

    [PlayerFact]
    public void AGameExportedWithTheRealPlayerStarts()
    {
        SaveIcon();
        bool windows = OperatingSystem.IsWindows();
        string output = Export(PlayerFactAttribute.Folder!, windows ? "win-x64" : "linux-x64");
        string exe = Path.Combine(output, windows ? "My Game.exe" : "My Game");

        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DOTNET_ROOT"] = _root;   // not the .NET installed here
        using var game = Process.Start(start)!;
        var errors = game.StandardError.ReadToEndAsync();
        string printed = game.StandardOutput.ReadToEnd();
        Assert.True(game.WaitForExit(60000));
        Assert.True(game.ExitCode == 7, errors.Result);
        Assert.Equal("ghost [1,2] Rolbubx/Solcite-Engine", printed.Trim());

        if (!windows) return;
        nint module = LoadLibraryEx(exe, 0, 2);   // LOAD_LIBRARY_AS_DATAFILE
        Assert.NotEqual(0, module);
        nint group = FindResource(module, 32512, 14), icon = FindResource(module, 1, 3);
        Assert.Equal(6u + 14u * (uint)IconWriter.Sizes.Length, SizeofResource(module, group));
        Assert.NotEqual(0u, SizeofResource(module, icon));
        FreeLibrary(module);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "LoadLibraryExW")] private static extern nint LoadLibraryEx(string file, nint reserved, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "FindResourceW")] private static extern nint FindResource(nint module, nint name, nint type);
    [DllImport("kernel32")] private static extern uint SizeofResource(nint module, nint resource);
    [DllImport("kernel32")] private static extern bool FreeLibrary(nint module);

    /// <summary>Answers every request with the same file, or "not found".</summary>
    private sealed class Server : IDisposable
    {
        private readonly HttpListener _listener = new();

        public string Url { get; }

        public Server(byte[]? file)
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            probe.Stop();
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                var context = await _listener.GetContextAsync();
                if (file == null) context.Response.StatusCode = 404;
                else await context.Response.OutputStream.WriteAsync(file);
                context.Response.Close();
            });
        }

        public void Dispose() => _listener.Close();
    }
}
