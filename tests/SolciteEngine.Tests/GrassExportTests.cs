using OpenTK.Mathematics;
using SolciteEngine.Core.Fluid;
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

    [Fact]
    public void FlowingWater_IsWrittenWithItsSourcesAndWhereItIs()
    {
        File.WriteAllText(Path.Combine(_root, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
        var paths = ProjectPaths.Open(_root, out _)!;
        var warnings = new List<string>();
        var fluid = new FluidVolume(1f, -2f, 3f, 8f, 6f, 0.5f) { Name = "River \"A\"", Damping = 0.4f };
        fluid.Sources.Add(new FluidSource { Rate = -0.7f });
        fluid.AddWater(new Vector3(1f, 0f, 3f), 5f, 1f);
        var scene = new Scene { Simulate = false };
        scene.Add(fluid);
        using var ui = new UiCanvas();
        var context = new ExportContext(scene, paths, ui, new AssetShipper(Path.Combine(_root, "out"), paths, warnings), warnings);
        string code = WaterExporter.Write(context);

        Assert.Equal(1, context.Waters);
        Assert.Contains("FluidVolume(1f, -2f, 3f, 8f, 6f, 0.5f)", code);
        Assert.Contains("Name = \"River \\\"A\\\"\"", code);
        Assert.Contains("Damping = 0.4f", code);
        Assert.Contains("Rate = -0.7f", code);
        Assert.Contains("water.LoadWaterFile(", code);
        var copy = new FluidVolume(1f, -2f, 3f, 8f, 6f, 0.5f);
        copy.LoadWaterFile(Assert.Single(Directory.GetFiles(Path.Combine(_root, "out", "Water"))));
        Assert.Equal(5.0, copy.TotalVolume, 0.01);
        Assert.Empty(warnings);
    }
}
