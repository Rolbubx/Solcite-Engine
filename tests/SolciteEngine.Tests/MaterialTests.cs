using System.Text.Json.Nodes;
using SolciteEngine.Core;
using OpenTK.Mathematics;

namespace SolciteEngine.Tests;

/// <summary>Material files: what they hold, what linking gives an object, and where they are found.</summary>
[Collection("ProjectAssets")]   // ModelCache's project folders are one for the whole process
public sealed class MaterialTests : IDisposable
{
    private readonly string _assets = Directory.CreateTempSubdirectory("solcite-materials-").FullName;

    public MaterialTests()
    {
        ModelCache.ProjectAssets = _assets;
        MaterialLibrary.Refresh();
    }

    public void Dispose()
    {
        ModelCache.ProjectAssets = null;
        MaterialLibrary.Refresh();
        Directory.Delete(_assets, recursive: true);
    }

    private static Material Red()
    {
        var material = new Material { Color = new Color4(1f, 0f, 0f, 1f), Roughness = 0.2f, CustomShader = "Wave" };
        material.SetShaderParam("Speed", 3f);
        return material;
    }

    private void Write(string name, Material material)
    {
        string folder = Path.Combine(_assets, "Looks");
        Directory.CreateDirectory(folder);
        MaterialLibrary.Save(Path.Combine(folder, name + MaterialLibrary.Extension), MaterialLibrary.Capture(material));
        MaterialLibrary.Refresh();
    }

    [Fact]
    public void LinkingGivesTheFilesValuesAndDropsTheOthers()
    {
        Write("Red", Red());
        var other = new Material { Metallic = 1f };
        other.SetShaderParam("Old", 1f);

        MaterialLibrary.Link(other, "red");

        Assert.Equal("red", other.Asset);
        Assert.Equal(MaterialLibrary.Capture(Red()), MaterialLibrary.Capture(other));
        Assert.Equal(MaterialLibrary.State("Red"), MaterialLibrary.Capture(other));
        Assert.False(other.ShaderParams.ContainsKey("Old"));
        Assert.Equal(-1f, other.Metallic);
    }

    [Fact]
    public void AMissingFileKeepsTheValuesAndTheLink()
    {
        var material = Red();

        MaterialLibrary.Link(material, "Gone");

        Assert.Equal("Gone", material.Asset);
        Assert.Equal(0.2f, material.Roughness);
        Assert.Null(MaterialLibrary.State("Gone"));
    }

    [Fact]
    public void ACloneKeepsTheLink()
    {
        Write("Red", Red());
        var material = new Material();
        MaterialLibrary.Link(material, "Red");

        Assert.Equal("Red", material.Clone().Asset);
    }

    [Fact]
    public void AMovedTextureIsFollowedByTheMaterialFiles()
    {
        string from = Path.Combine(_assets, "wood.png"), to = Path.Combine(_assets, "Looks", "wood.png");
        Write("Wood", new Material());
        string file = MaterialLibrary.FindFile("Wood")!;
        File.WriteAllText(file, """{ "texture": "Assets/wood.png" }""");
        File.WriteAllText(to, "x");
        AssetMoves.Register(from, to);

        MaterialLibrary.FollowMoves();

        Assert.Equal("Assets/Looks/wood.png", JsonNode.Parse(File.ReadAllText(file))!["texture"]!.GetValue<string>());
    }
}
