using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.UI;

namespace SolciteEngine.Tests;

/// <summary>The generated map sets UseSceneWind after the wind values, which would otherwise turn it off.</summary>
public sealed class GrassExportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-grass-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Export(GrassLayer grass)
    {
        File.WriteAllText(Path.Combine(_root, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
        var paths = ProjectPaths.Open(_root, out _)!;
        var warnings = new List<string>();
        grass.Add(default, 0.5f);
        var scene = new Scene { Simulate = false, Grass = grass };
        using var ui = new UiCanvas();
        var assets = new AssetShipper(Path.Combine(_root, "out"), paths, warnings);
        return GrassExporter.Write(new ExportContext(scene, paths, ui, assets, warnings));
    }

    [Fact]
    public void FollowingTheSceneWind_IsWrittenAfterTheWindValues()
    {
        var grass = new GrassLayer { WindStrength = 0.9f };
        grass.UseSceneWind = true;
        string code = Export(grass);

        int own = code.IndexOf("WindStrength = 0.9f", StringComparison.Ordinal);
        int follow = code.IndexOf("scene.Grass.UseSceneWind = true;", StringComparison.Ordinal);
        Assert.True(own >= 0 && follow > own, code);
    }

    [Fact]
    public void OwnWind_WritesNoUseSceneWind() => Assert.DoesNotContain("UseSceneWind", Export(new GrassLayer()));
}
