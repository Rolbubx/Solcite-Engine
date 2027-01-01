using SkiaSharp;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Tests;

/// <summary>The build window changes the settings of a saved game without the editor: only what they decide is written again.</summary>
public sealed class BuildHelperTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-build-").FullName;
    private readonly ProjectPaths _project;

    public BuildHelperTests() => _project = ProjectPaths.Create(_root, "Build", out _)!;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Saved(params string[] path) => Path.Combine(path.Prepend(_project.GeneratedGame).ToArray());

    private void SaveGame()
    {
        Directory.CreateDirectory(Saved("Assets", "Scenes"));
        File.WriteAllText(Saved("Game.cs"), "old");
        File.WriteAllText(Saved("Assets", "Scenes", "Main.scene"), "the level");
    }

    private void Picture(string folder)
    {
        Directory.CreateDirectory(Path.Combine(_project.Assets, folder));
        using var bitmap = new SKBitmap(64, 64);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode();
        File.WriteAllBytes(Path.Combine(_project.Assets, folder, "me.png"), data.ToArray());
    }

    [Fact]
    public void TheInstalledEditorHasNoStandardBuild()
    {
        foreach (var type in Enum.GetValues<CompilationType>())
        {
            Assert.Null(GameBuilder.Refusal(hasSources: true, type));
            Assert.Equal(type != CompilationType.Standard, GameBuilder.Refusal(hasSources: false, type) == null);
        }
    }

    [Fact]
    public void ChangedSettingsReachTheSavedGame()
    {
        SaveGame();
        Picture("Icon");
        Picture("Splash");
        new BuildSettings { ExeName = "My Game", Icon = "Icon/me.png", Splash = Scripting.SplashMode.Image, SplashImage = "Splash/me.png", Packing = AssetPacking.Fast }.Save(_project);

        for (int i = 0; i < 2; i++) Assert.Empty(GameExporter.ApplyBuildSettings(_project));   // again: same names, nothing piles up

        Assert.Contains("Assets/Game/Splash/me.png", File.ReadAllText(Saved("Game.cs")));
        Assert.Contains("Key:Space", File.ReadAllText(Saved("Game.cs")));   // the actions of the Input window
        Assert.Contains("new Window(\"My Game\"", File.ReadAllText(Saved("Game.cs")));
        Assert.Contains("<AssemblyName>My Game</AssemblyName>", File.ReadAllText(Saved("GeneratedGame.csproj")));
        Assert.Equal("the level", File.ReadAllText(Saved("Assets", "Scenes", "Main.scene")));
        Assert.Equal("icon.png", Path.GetFileName(Assert.Single(Directory.GetFiles(Saved("Assets", "Icon")))));
        Assert.Single(Directory.GetFiles(Saved("Assets", "Splash")));
        Assert.True(File.Exists(Saved("icon.ico")));
        Assert.True(File.Exists(Saved(AssetPack.FileName)));

        new BuildSettings().Save(_project);
        GameExporter.ApplyBuildSettings(_project);
        Assert.Contains($"new Window(\"{_project.Name}\"", File.ReadAllText(Saved("Game.cs")));   // no name chosen: the project's
        Assert.False(File.Exists(Saved("icon.ico")) || File.Exists(Saved(AssetPack.FileName)));
        Assert.False(Directory.Exists(Saved("Assets", "Icon")) || Directory.Exists(Saved("Assets", "Splash")));
        Assert.False(Directory.Exists(_project.GeneratedGame + ".build"));
    }

    [Fact]
    public void AProjectThatWasNeverSavedSaysSo() =>
        Assert.Contains("press Save", Assert.Throws<IOException>(() => GameExporter.ApplyBuildSettings(_project)).Message);
}
