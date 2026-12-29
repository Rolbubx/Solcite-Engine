using System.Diagnostics;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Tests;

/// <summary>
/// A real Native AOT export as the installed editor does it, from a zip of the sources (see the "Native AOT" job of
/// .github/workflows/ci.yml): SOLCITE_SOURCE_ZIP is its path. Needs the C++ build tools and the internet.
/// </summary>
public sealed class SourceZipFactAttribute : FactAttribute
{
    public static string? Zip => Environment.GetEnvironmentVariable("SOLCITE_SOURCE_ZIP");

    public SourceZipFactAttribute()
    {
        if (string.IsNullOrEmpty(Zip)) Skip = "Needs a zip of the sources: set SOLCITE_SOURCE_ZIP to it.";
    }
}

public sealed class NativeAotExporterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-aot-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void OnlyTheSystemYouAreOnCanBeBuilt()
    {
        foreach (var (rid, _) in GameBuilder.Platforms)
            Assert.Equal(rid == GameBuilder.HostPlatform(), NativeAotExporter.Refusal(rid) == null);
    }

    [Fact]
    public void TheSdkOfThisPlatformIsPicked()
    {
        const string json = """
            {"releases":[{"runtime":{}},{"sdk":{"files":[
              {"name":"dotnet-sdk-linux-x64.tar.gz","url":"https://x/linux","hash":"AA"},
              {"name":"dotnet-sdk-win-x64.exe","url":"https://x/setup","hash":"BB"},
              {"name":"dotnet-sdk-win-x64.zip","url":"https://x/win","hash":"CC"}]}}]}
            """;
        Assert.Equal(("https://x/win", "CC"), NativeAotExporter.SdkPackage(json, "win-x64"));
        Assert.Equal(("https://x/linux", "AA"), NativeAotExporter.SdkPackage(json, "linux-x64"));
        Assert.Null(NativeAotExporter.SdkPackage(json, "osx-x64"));
    }

    [Fact]
    public void AFailedBuildLeavesNothingBehind()
    {
        var project = ProjectPaths.Create(_root, "Aot", out _)!;
        string temp = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        Directory.CreateDirectory(Path.Combine(temp, "SolciteEngine-aot-old"));   // of a build that was cut short
        string broken = Path.Combine(_root, "source.zip");
        File.WriteAllText(broken, "not a zip");

        Assert.Throws<ExportException>(() => NativeAotExporter.Build(project, GameBuilder.HostPlatform(), Path.Combine(_root, "out"), broken, temp, _ => { }, default));
        Assert.Empty(Directory.GetFileSystemEntries(temp));
    }

    [SourceZipFact]
    public void ExportsAGameWithACScriptAndDeletesTheSources()
    {
        var project = ProjectPaths.Create(_root, "Aot", out _)!;
        new BuildSettings { ExeName = "My Game", Compilation = CompilationType.NativeAot }.Save(project);
        File.WriteAllText(Path.Combine(project.Scripts, "Spin.c"), """
            void SOL_ON_UPDATE(float dt) { sol_rotate_y(SOL_SELF, 45.0f * dt); }
            """);
        // As the installed editor's Save and Build window write it, then a Game.cs that opens no window (the test machines have no OpenGL)
        Directory.CreateDirectory(project.GeneratedGame);
        File.WriteAllText(project.GeneratedGameFile, "");
        GameExporter.ApplyBuildSettings(project);
        Directory.CreateDirectory(Path.Combine(project.GeneratedGame, "Assets"));
        File.WriteAllText(project.GeneratedGameFile, """
            #if STANDALONE_GAME
            namespace SolciteEngine.Generated
            {
                public static class GameProgram
                {
                    public static int Main() { Console.WriteLine(typeof(MyScript).Name + " " + System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported); return 7; }
                }
            }
            #endif
            """);

        string temp = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName, output = Path.Combine(_root, "out");
        var printed = new List<string>();
        try { NativeAotExporter.Build(project, GameBuilder.HostPlatform(), output, SourceZipFactAttribute.Zip!, temp, printed.Add, default); }
        catch (ExportException e) { Assert.Fail(e.Message + "\n" + e.Hint + "\n" + string.Join("\n", printed.TakeLast(40))); }

        Assert.Empty(Directory.GetFileSystemEntries(temp));
        Assert.False(Directory.Exists(Path.Combine(project.GeneratedGame, "obj")) || Directory.Exists(Path.Combine(project.GeneratedGame, "bin")));
        Assert.DoesNotContain(temp, File.ReadAllText(Path.Combine(project.GeneratedGame, "GeneratedGame.csproj")));
        Assert.Single(Directory.GetFiles(Path.Combine(output, "CScripts")));
        Assert.False(File.Exists(Path.Combine(output, "My Game.dll")));   // machine code, no .NET assemblies
        using var game = Process.Start(new ProcessStartInfo(Path.Combine(output, OperatingSystem.IsWindows() ? "My Game.exe" : "My Game")) { RedirectStandardOutput = true })!;
        string said = game.StandardOutput.ReadToEnd();
        game.WaitForExit();
        Assert.Equal(("MyScript False", 7), (said.Trim(), game.ExitCode));
    }
}
