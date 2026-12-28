using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Scripting;
using Xunit;

namespace SolciteEngine.Tests;

public class AnimationProjectTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-anim-" + Guid.NewGuid().ToString("N"));

    public AnimationProjectTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* a temp folder: the OS cleans it */ }
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void AnimationProjectStartsWithOneScript()
    {
        var project = ProjectPaths.Create(_root, "Film", ProjectKind.Animation, out string error);
        Assert.True(project != null, error);
        Assert.True(project!.IsAnimation);

        var scripts = Directory.EnumerateFiles(project.Scripts, "*.cs").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Sequenceur.cs", "_Usings.cs" }, scripts);   // the shared usings and the one script
        Assert.Contains("class Sequenceur : Sequencer", File.ReadAllText(Path.Combine(project.Scripts, "Sequenceur.cs")));
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void ProjectKindSurvivesReopening()
    {
        ProjectPaths.Create(_root, "Film", ProjectKind.Animation, out _);
        ProjectPaths.Create(_root, "Jeu", out _);

        Assert.Equal(ProjectKind.Animation, ProjectPaths.Open(Path.Combine(_root, "Project-Film"), out _)!.Kind);
        Assert.Equal(ProjectKind.Game, ProjectPaths.Open(Path.Combine(_root, "Project-Jeu"), out _)!.Kind);
        Assert.True(File.Exists(Path.Combine(_root, "Project-Jeu", "S_Scene", "S_Shared", "S_Scripts", "S_Source", "MyScript.cs")));
    }

    [Fact]
    public void ProjectsWithoutATypeAreGames()
    {
        File.WriteAllText(Path.Combine(_root, ProjectPaths.ProjectFileName), "{\"Name\":\"Old\"}");
        Assert.Equal(ProjectKind.Game, ProjectPaths.Open(_root, out _)!.Kind);
    }

    [Fact]
    public void RenderSettingsAreMadeUsable()
    {
        var s = new OfflineRenderSettings { Width = 1921, Height = 1081, Fps = 0, Frames = 0, Samples = 0, SuperSampling = 9, Crf = 99 }.Normalized();
        Assert.Equal(1920, s.Width);   // h264 needs even sizes
        Assert.Equal(1080, s.Height);
        Assert.Equal(1, s.Fps);
        Assert.Equal(1, s.Frames);
        Assert.Equal(1, s.Samples);
        Assert.Equal(4, s.SuperSampling);
        Assert.Equal(51, s.Crf);
    }

    [Fact]
    public void RenderOverridesReplaceOnlyWhatIsSet()
    {
        var settings = new OfflineRenderSettings { Width = 1920, Height = 1080, Fps = 30, Samples = 8 };
        new RenderOverrides { Width = 640, Height = 360, Samples = 2 }.Apply(settings);
        Assert.Equal((640, 360, 30, 2), (settings.Width, settings.Height, settings.Fps, settings.Samples));
    }

    [Fact]
    public void FfmpegArgumentsFlipAndOnlyScaleWhenSuperSampled()
    {
        string plain = VideoEncoder.BuildArguments(1920, 1080, 1920, 1080, 30, 14, "out.mp4");
        Assert.Contains("-vf vflip ", plain);
        Assert.DoesNotContain("scale=", plain);
        Assert.Contains("-s 1920x1080", plain);
        Assert.Contains("-crf 14", plain);

        string scaled = VideoEncoder.BuildArguments(3840, 2160, 1920, 1080, 24, 18, "out.mp4");
        Assert.Contains("vflip,scale=1920:1080:flags=lanczos", scaled);
        Assert.Contains("-s 3840x2160", scaled);
    }

    [Fact]
    public void SequencerHelpersEaseAndInterpolate()
    {
        Assert.Equal(0f, Sequencer.Smooth(0f, 1f, 3f));
        Assert.Equal(1f, Sequencer.Smooth(9f, 1f, 3f));
        Assert.Equal(0.5f, Sequencer.Smooth(2f, 1f, 3f), 4);

        var a = new Vector3(0, 0, 0);
        var b = new Vector3(10, 0, 0);
        Assert.Equal(a, Sequencer.Path(-1f, (0f, a), (2f, b)));
        Assert.Equal(b, Sequencer.Path(5f, (0f, a), (2f, b)));
        Assert.Equal(5f, Sequencer.Path(1f, (0f, a), (2f, b)).X, 4);
    }
}

public class BuiltInScriptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-builtin-" + Guid.NewGuid().ToString("N"));

    public BuiltInScriptTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* a temp folder: the OS cleans it */ }
    }

    [Fact]
    public void NewProjectHasThePlayerAndCameraScripts()
    {
        var project = ProjectPaths.Create(_root, "Game", ProjectKind.Game, out string error);
        Assert.True(project != null, error);
        using var scripts = new ScriptWorkspace(project);
        Assert.True(scripts.Compile().Success);

        // "+ > Player" and "Add script" look the engine's scripts up by name: a new project has no copy of them.
        foreach (var name in new[] { "PlayerController", "GameCamera", "Buoyancy" })
            Assert.Single(scripts.AllTypes, t => t.Name == name);
    }

    [Fact]
    public void AProjectScriptReplacesTheBuiltInOneOfTheSameName()
    {
        var project = ProjectPaths.Create(_root, "Own", ProjectKind.Game, out string error);
        Assert.True(project != null, error);
        File.WriteAllText(Path.Combine(project!.Scripts, "PlayerController.cs"), "public class PlayerController : Script { }");
        using var scripts = new ScriptWorkspace(project);
        var result = scripts.Compile();
        Assert.True(result.Success, string.Join("\n", result.Errors));

        var found = Assert.Single(scripts.AllTypes, t => t.Name == "PlayerController");
        Assert.NotEqual(typeof(PlayerController), found);
    }
}
