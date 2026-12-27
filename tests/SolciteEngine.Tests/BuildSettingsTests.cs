using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SkiaSharp;
using SolciteEngine.Scripting;
using Xunit;

namespace SolciteEngine.Tests;

public class BuildSettingsTests
{
    [Fact]
    public void DefaultsKeepTheCurrentBehaviour()
    {
        var settings = new BuildSettings();
        Assert.Equal(CompilationType.ReadyToRun, settings.Compilation);
        Assert.Equal(SplashMode.Default, settings.Splash);
    }

    [Fact]
    public void SettingsSurviveSaveAndLoad()
    {
        string root = Path.Combine(Path.GetTempPath(), "solcite-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
            var paths = ProjectPaths.Open(root, out _)!;
            new BuildSettings { Compilation = CompilationType.NativeAot, Splash = SplashMode.Image, SplashImage = "Splash/logo.png" }.Save(paths);

            var loaded = BuildSettings.Load(paths);
            Assert.Equal(CompilationType.NativeAot, loaded.Compilation);
            Assert.Equal(SplashMode.Image, loaded.Splash);
            Assert.Equal("Splash/logo.png", loaded.SplashImage);
            Assert.Contains("\"NativeAot\"", File.ReadAllText(paths.BuildSettingsFile));   // readable names, not numbers
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ADamagedFileFallsBackToTheDefaults()
    {
        string root = Path.Combine(Path.GetTempPath(), "solcite-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
            var paths = ProjectPaths.Open(root, out _)!;
            File.WriteAllText(paths.BuildSettingsFile, "{ not json");
            Assert.Equal(CompilationType.ReadyToRun, BuildSettings.Load(paths).Compilation);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void EachCompilationTypeWritesItsOwnPublishProperties()
    {
        var aot = GameExporter.PublishProperties(CompilationType.NativeAot);
        Assert.Contains("<PublishAot>true</PublishAot>", aot);
        Assert.DoesNotContain("PublishReadyToRun", aot);

        var r2r = GameExporter.PublishProperties(CompilationType.ReadyToRun);
        Assert.Contains("<PublishReadyToRun>true</PublishReadyToRun>", r2r);
        Assert.Contains("<PublishSingleFile>true</PublishSingleFile>", r2r);
        Assert.DoesNotContain("PublishAot", r2r);

        var standard = GameExporter.PublishProperties(CompilationType.Standard);
        Assert.Contains("<SelfContained>false</SelfContained>", standard);
        Assert.DoesNotContain("PublishTrimmed", standard);
    }

    [Fact]
    public void DeployIsOptimizedAndDebugIsNotUnlessChosen()
    {
        Assert.True(new BuildSettings().IsOptimized);
        Assert.False(new BuildSettings { Kind = BuildKind.Debug }.IsOptimized);
        Assert.True(new BuildSettings { Kind = BuildKind.Debug, Optimize = true }.IsOptimized);
        Assert.False(new BuildSettings { Optimize = false }.IsOptimized);

        var deploy = GameExporter.PublishProperties(CompilationType.ReadyToRun);
        Assert.DoesNotContain("DEBUG", deploy);
        Assert.DoesNotContain("<Optimize>", deploy);
        var debug = GameExporter.PublishProperties(CompilationType.ReadyToRun, optimize: false, BuildKind.Debug);
        Assert.Contains(";DEBUG<", debug);
        Assert.Contains("<Optimize>false</Optimize>", debug);
        Assert.DoesNotContain("PublishTrimmed", debug);
    }

    [Fact]
    public void NoneSwitchesTheSplashOff()
    {
        var splash = new SplashScreen();
        Assert.True(splash.IsActive);
        splash.Mode = SplashMode.None;
        Assert.False(splash.IsActive);
    }

    [Theory]
    [InlineData("", "GeneratedGame")]
    [InlineData("   ", "GeneratedGame")]
    [InlineData("My Game", "My Game")]
    [InlineData("MyGame.exe", "MyGame")]
    [InlineData("a/b\\c:d*", "abcd")]
    [InlineData("..", "GeneratedGame")]
    public void TheExecutableNameIsCleanedUp(string typed, string expected) =>
        Assert.Equal(expected, new BuildSettings { ExeName = typed }.ExecutableName());

    [Fact]
    public void TheIconIsAnIcoHoldingEverySizeAsPng()
    {
        using var bitmap = new SKBitmap(100, 50);   // not square: it must be fitted, not stretched
        bitmap.Erase(SKColors.OrangeRed);
        using var image = SKImage.FromBitmap(bitmap);

        var ico = IconWriter.Ico(image);
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, ico[..4]);
        Assert.Equal(IconWriter.Sizes.Length, BitConverter.ToInt16(ico, 4));
        int offset = BitConverter.ToInt32(ico, 6 + 12);   // first entry's image: a png
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, ico[offset..(offset + 4)]);

        using var square = SKBitmap.Decode(IconWriter.SquarePng(image, 64));
        Assert.Equal((64, 64), (square.Width, square.Height));
        Assert.Equal(0, square.GetPixel(32, 2).Alpha);     // transparent border above the picture
        Assert.Equal(255, square.GetPixel(32, 32).Alpha);
    }
}
