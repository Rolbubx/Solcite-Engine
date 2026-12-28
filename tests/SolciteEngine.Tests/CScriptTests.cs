using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Runs only where there is a C compiler (Zig on the PATH or in SOLCITE_ZIG, or Visual Studio).</summary>
public sealed class CCompilerFactAttribute : FactAttribute
{
    public CCompilerFactAttribute()
    {
        if (CCompiler.Find() == null) Skip = "Needs a C compiler: Zig (SOLCITE_ZIG) or Visual Studio.";
    }
}

public sealed class CScriptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-c-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectPaths _project;

    public CScriptTests() => _project = ProjectPaths.Create(_root, "C", out _)!;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows keeps a loaded library */ }
    }

    private void Write(string name, string text)
    {
        Directory.CreateDirectory(_project.Scripts);
        File.WriteAllText(Path.Combine(_project.Scripts, name), text);
    }

    [CCompilerFact]
    public void ACScriptLoadsUpdatesAndTalksToTheEngine()
    {
        Write("Spinner.c", """
            static int updates;
            void SOL_ON_LOAD () { sol_log("loaded %d", 42); sol_set_position(SOL_SELF, 1.0f, 2.0f, 3.0f); }
            void SOL_ON_UPDATE(float dt) {
                sol_rotate_y(SOL_SELF, 90.0f * dt);
                sol_translate(SOL_SELF, 0.0f, sol_get_position(SOL_SELF).x, 0.0f);
                updates++;
            }
            """);
        Write("Other.cs", "public class Other : Script { public Spinner? Twin; }");   // C# sees it as a class
        using var workspace = new ScriptWorkspace(_project);
        var result = workspace.Compile();
        Assert.True(result.Success, string.Join('\n', result.Errors));
        var type = Assert.Single(workspace.Types, t => t.Name == "Spinner");

        var obj = new GameObject(Primitives.Cube(1f), OpenTK.Mathematics.Vector3.Zero);
        var expected = new GameObject(Primitives.Cube(1f), OpenTK.Mathematics.Vector3.Zero);
        var script = obj.AddScript(type);
        long before = Log.LastId;
        obj.Update(1f);
        expected.RotateY(90f);

        Assert.True(script.Enabled);
        Assert.Contains(Log.Recent(20, before), e => e.Message == "Spinner: loaded 42");
        Assert.Equal(new OpenTK.Mathematics.Vector3(1f, 3f, 3f), obj.Position);
        Assert.Equal(expected.Rotation, obj.Rotation);
    }

    [CCompilerFact]
    public void ACErrorFailsTheCompileWithItsLine()
    {
        Write("Broken.c", "void SOL_ON_UPDATE(float dt)\n{\n    nothing(dt)\n}\n");
        using var workspace = new ScriptWorkspace(_project);
        var result = workspace.Compile();
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.StartsWith("Broken.c("));
    }

    [Fact]
    public void WithoutACompilerTheClassStillExists()
    {
        // Objects keep the script (and Save keeps it) while the compiler downloads
        var stub = ScriptWorkspace.CStub("Spinner.c", "");
        var result = new ScriptCompiler().Compile(new[] { ("Spinner.c", stub) });
        Assert.True(result.Success, string.Join('\n', result.Errors));
        var obj = new GameObject(Primitives.Cube(1f), OpenTK.Mathematics.Vector3.Zero);
        var script = obj.AddScript(Assert.Single(result.ScriptTypes));
        obj.Update(0.1f);
        Assert.False(script.Enabled);
    }

    [Fact]
    public void NewScriptWritesCWhenTheNameEndsWithC()
    {
        using var workspace = new ScriptWorkspace(_project);
        var file = workspace.CreateScript("Door.c", out var error);
        Assert.Equal("Door.c", Path.GetFileName(file));
        Assert.Contains("SOL_ON_UPDATE", File.ReadAllText(file!));
        Assert.Null(workspace.CreateScript("Door", out error));
        Assert.Equal("Door.c already exists.", error);
    }

    [Fact]
    public void CompilerMessagesReadLikeTheCSharpOnes()
    {
        var found = CCompiler.Diagnostics(
            "C:\\p\\Spin.c:3:5: error: use of undeclared identifier 'x'\r\n" +
            "C:\\p\\Spin.c(7): error C2065: 'y': undeclared identifier\r\n" +
            "/p/Spin.c(8,2): warning C4101: unused\n" +
            "Spin.c\n").ToList();
        Assert.Equal(new[]
        {
            (true, "Spin.c(3,5): use of undeclared identifier 'x'"),
            (true, "Spin.c(7,1): C2065: 'y': undeclared identifier"),
            (false, "Spin.c(8,2): C4101: unused"),
        }, found);
    }

    [Fact]
    public void AutoSaveWaitsForTheIntervalUnsavedWorkAndAQuietMoment()
    {
        var clock = new AutoSaveClock();
        Assert.False(clock.Tick(600f, busy: false, unsavedFiles: false, minutes: 5));   // nothing to save
        clock.MarkEdited();
        Assert.False(clock.Tick(1f, busy: true, unsavedFiles: false, minutes: 5));      // a drag is going on
        Assert.False(clock.Tick(1f, busy: false, unsavedFiles: false, minutes: 5));
        Assert.True(clock.Tick(AutoSaveClock.Quiet, busy: false, unsavedFiles: false, minutes: 5));
        clock.Saved();
        clock.MarkEdited();
        Assert.False(clock.Tick(299f, busy: false, unsavedFiles: false, minutes: 5));
        Assert.True(clock.Tick(2f, busy: false, unsavedFiles: false, minutes: 5));
    }
}
