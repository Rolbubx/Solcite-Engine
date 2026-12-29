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
    public void TheGeneratedApiCompilesAndReachesTheEngine()
    {
        // every function the header declares is referenced, so that one with a wrong C type fails here
        var names = System.Text.RegularExpressions.Regex.Matches(CScriptExports.Header, @"static inline [\w *]+?\b(sol_\w+)\(")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(names.Count > 100, $"{names.Count} functions");
        Write("Uses.c", "void* uses[] = { " + string.Join(", ", names.Select(n => "(void*)" + n)) + " };\n" + """
            void SOL_ON_LOAD(void) {
                sol_set_name(SOL_SELF, "Crate é");
                sol_set_tag(SOL_SELF, sol_get_name(SOL_SELF));
                sol_add_body(SOL_SELF);
                sol_body_set_mass(SOL_SELF, 4.0f);
                sol_log("mass %.0f, exists %d %d", sol_body_get_mass(SOL_SELF), sol_exists(sol_handle(SOL_SELF)), sol_exists(SOL_NONE));
            }
            void SOL_ON_COLLISION_ENTER(sol_object other, sol_vec3 normal) { sol_log("hit %s %.0f %s", sol_get_tag(other), normal.y, uses[0] ? "ok" : ""); }
            void SOL_ON_DESTROY(void) { sol_log("bye %s", sol_get_name(SOL_SELF)); }
            """);
        using var workspace = new ScriptWorkspace(_project);
        var result = workspace.Compile();
        Assert.True(result.Success, string.Join('\n', result.Errors));

        var obj = new GameObject(Primitives.Cube(1f), OpenTK.Mathematics.Vector3.Zero);
        var script = obj.AddScript(Assert.Single(workspace.Types, t => t.Name == "Uses"));
        long before = Log.LastId;
        obj.Update(0.1f);
        script.OnCollisionEnter(obj, OpenTK.Mathematics.Vector3.UnitY);
        script.OnDestroy();

        var said = Log.Recent(20, before).Select(e => e.Message).ToList();
        Assert.Equal("Crate é", obj.Tag);
        Assert.Contains("Uses: mass 4, exists 1 0", said);
        Assert.Contains("Uses: hit Crate é 1 ok", said);
        Assert.Contains("Uses: bye Crate é", said);
    }

    [CCompilerFact]
    public void ABuiltGameGetsAClassAndALibraryForEachCScript()
    {
        Write("Door.c", "SOL_PARAMS( float speed = 2.0f; ) void SOL_ON_UPDATE(float dt) { speed += dt; }");
        string destination = Path.Combine(_root, "game", "CScripts");
        var problems = SolciteEngine.Editor.Export.CScriptExporter.Compile(_project, GameBuilder.HostPlatform(), destination, wait: false);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
        Assert.True(File.Exists(Path.Combine(destination, "Door" + CCompiler.Extension())));

        var found = new List<string>();
        string stub = SolciteEngine.Editor.Export.CScriptExporter.Stub(Path.Combine(_project.Scripts, "Door.c"), found);
        Assert.Empty(found);
        Assert.Contains("Library => @\"CScripts/Door\"", stub);
        Assert.True(new ScriptCompiler().Compile(new[] { ("Door.g.cs", stub) }).Success);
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

/// <summary><c>SOL_PARAMS</c> and <c>SOL_MEM</c>.</summary>
public sealed class CParameterAndMemoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-c-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectPaths _project;

    public CParameterAndMemoryTests() => _project = ProjectPaths.Create(_root, "C", out _)!;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows keeps a loaded library */ }
    }

    private Type Compile(ScriptWorkspace workspace, string name, string text)
    {
        Directory.CreateDirectory(_project.Scripts);
        File.WriteAllText(Path.Combine(_project.Scripts, name + ".c"), text);
        var result = workspace.Compile();
        Assert.True(result.Success, string.Join('\n', result.Errors));
        return Assert.Single(workspace.Types, t => t.Name == name);
    }

    private static GameObject Box() => new(Primitives.Cube(1f), OpenTK.Mathematics.Vector3.Zero);

    [Fact]
    public void TheParametersBlockBecomesPlainCWithItsLinesKept()
    {
        var (code, parameters, errors) = CSource.Read("/p/A.c", """
            // SOL_PARAMS( in a comment is not one
            SOL_PARAMS(
                float speed = 5.0f, turn;   // a ')' here; changes nothing
                SOL_PRIV sol_vec3 home = { 1, 2, 3 };
            )
            int shared;
            """);
        Assert.Empty(errors);
        Assert.Equal(new[] { new CParameter("float", "speed", false), new CParameter("float", "turn", false), new CParameter("sol_vec3", "home", true) }, parameters);
        var lines = code.Split('\n');
        Assert.StartsWith("#line 1 ", lines[0]);
        Assert.Equal("int shared;", lines[6]);
        Assert.Contains("sol_vec3 home = { 1, 2, 3 };", lines[4]);
        Assert.DoesNotContain("SOL_PRIV", lines[4]);
    }

    [Theory]
    [InlineData("SOL_PARAMS(\n double d;\n)", "A.c(2,1): a parameter is written")]
    [InlineData("SOL_PARAMS(\n float a[3];\n)", "arrays and pointers")]
    [InlineData("SOL_PARAMS(\n float Enabled;\n)", "a name the engine uses")]
    [InlineData("SOL_PARAMS(\n float a\n)", "a ';' is missing")]
    [InlineData("SOL_PARAMS( float a;", "never closed")]
    public void AWrongParameterSaysWhereAndWhy(string text, string expected) =>
        Assert.Contains(expected, Assert.Single(CSource.Read("A.c", text).Errors));

    [CCompilerFact]
    public void EachObjectHasItsOwnParameters()
    {
        using var workspace = new ScriptWorkspace(_project);
        var type = Compile(workspace, "Mover", """
            #define START 2
            SOL_PARAMS(
                float speed = START * 2.5f;
                int steps = 3;
                bool back = false;
                sol_vec3 way = { 1.0f, 0.0f, 0.0f };
                SOL_PRIV float travelled;
            )
            void SOL_ON_UPDATE(float dt)
            {
                travelled += speed * dt;
                if (back) way.x = -1.0f;
                sol_set_position(SOL_SELF, way.x * travelled, (float)steps, 0.0f);
                steps++;
            }
            """);
        var first = Box();
        var second = Box();
        var one = first.AddScript(type);
        var two = second.AddScript(type);
        Assert.Equal(new[] { "back", "speed", "steps", "way" }, ParameterAccess.Describe(one).Select(p => p.Name).Where(n => n != "Enabled"));
        Assert.Equal(5f, ParameterAccess.Get(one, "speed"));
        Assert.True(ParameterAccess.TrySet(two, "speed", 1f));
        Assert.True(ParameterAccess.TrySet(two, "back", true));

        for (int i = 0; i < 2; i++) { first.Update(1f); second.Update(1f); }

        Assert.Equal(new OpenTK.Mathematics.Vector3(10f, 4f, 0f), first.Position);
        Assert.Equal(new OpenTK.Mathematics.Vector3(-2f, 4f, 0f), second.Position);
        Assert.Equal(5, ParameterAccess.Get(one, "steps"));
        Assert.Equal(new OpenTK.Mathematics.Vector3(-1f, 0f, 0f), ParameterAccess.Get(two, "way"));
    }

    [CCompilerFact]
    public void MemoryIsPerObjectNamedAndBounded()
    {
        using var workspace = new ScriptWorkspace(_project);
        var type = Compile(workspace, "Keeper", """
            SOL_MIN_REQ_MEM(SOL_KB(100))
            SOL_PARAMS( int count; int size; int used; int refused; )

            void SOL_ON_LOAD()
            {
                int* kept = SOL_MEM_ALLOC(sizeof(int), 4, "kept");
                *kept = 0;
                size = (int)SOL_MEM.size;
                refused = SOL_MEM_ALLOC(SOL_KB(200), 0, "huge") == NULL;
                SOL_MEM_ALLOC(64, 0, "gone");
                SOL_MEM_FREE("gone");
            }

            void SOL_ON_UPDATE(float dt)
            {
                int* kept = SOL_MEM_ALLOC(sizeof(int), 4, "kept");   // the same block again
                count = ++*kept;
                used = (int)SOL_MEM.used;
                if (count == 2) ((char*)SOL_MEM_GET("kept"))[8] = 1;   // one byte too far
            }
            """);
        var first = Box();
        var second = Box();
        var one = first.AddScript(type);
        var two = second.AddScript(type);
        long before = Log.LastId;
        first.Update(1f);
        first.Update(1f);
        second.Update(1f);

        Assert.Equal(2, ParameterAccess.Get(one, "count"));
        Assert.Equal(1, ParameterAccess.Get(two, "count"));
        Assert.Equal(100 * 1024, ParameterAccess.Get(one, "size"));
        Assert.Equal(8, ParameterAccess.Get(one, "used"));
        Assert.Equal(1, ParameterAccess.Get(one, "refused"));
        var errors = Log.Recent(50, before, Log.Severity("ERROR")).Select(e => e.Message).ToList();
        Assert.Contains(errors, e => e.Contains("no room for \"huge\""));
        Assert.Single(errors, e => e.Contains("past the end of its block \"kept\""));
    }

    [Fact]
    public void ASmallRequestGetsTheEngineMinimumAndFreedRoomIsUsedAgain()
    {
        using var memory = new CMemory(10);
        Assert.Equal(CMemory.Minimum, memory.Size);
        nint a = memory.Allocate("a", 100, out _), b = memory.Allocate("b", 100, out _);
        Assert.True(a != 0 && b > a);
        Assert.True(memory.Free("a"));
        Assert.Equal(a, memory.Allocate("c", 50, out _));
        Assert.Equal(150, memory.Used);
        Assert.Equal(0, memory.Allocate("b", 200, out var problem));
        Assert.Contains("already has 100 bytes", problem);
        Assert.Null(memory.Overruns());
    }
}

public sealed class CBackupsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "solcite-c-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectPaths _project;

    public CBackupsTests() => _project = ProjectPaths.Create(_root, "C", out _)!;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void EveryChangeOfACFileKeepsAVersion()
    {
        Directory.CreateDirectory(_project.Scripts);
        string file = Path.Combine(_project.Scripts, "A.c");
        foreach (var text in new[] { "int one;", "int one;", "int two;", "int one;" })
        {
            File.WriteAllText(file, text);
            CBackups.Keep(_project, file);
        }
        Assert.Equal(new[] { "int one;", "int two;", "int one;" }, CBackups.Versions(_project, file).Select(v => File.ReadAllText(v.File)));

        for (int i = 0; i < CBackups.Kept + 5; i++)
        {
            File.WriteAllText(file, $"int v{i};");
            CBackups.Keep(_project, file);
        }
        var versions = CBackups.Versions(_project, file);
        Assert.Equal(CBackups.Kept, versions.Count);
        Assert.Equal($"int v{CBackups.Kept + 4};", File.ReadAllText(versions[0].File));
    }

    [Fact]
    public void CompilingKeepsTheCFilesEvenBrokenOnesAndNotTheOthers()
    {
        Directory.CreateDirectory(_project.Scripts);
        string broken = Path.Combine(_project.Scripts, "Broken.c"), header = Path.Combine(_project.Scripts, "common.h");
        string other = Path.Combine(_project.Scripts, "B.cs");
        File.WriteAllText(broken, "SOL_PARAMS( float");
        File.WriteAllText(header, "#define N 1");
        File.WriteAllText(other, "class B { }");
        using var workspace = new ScriptWorkspace(_project);
        Assert.False(workspace.Compile().Success);
        Assert.Single(CBackups.Versions(_project, broken));
        Assert.Single(CBackups.Versions(_project, header));
        Assert.Empty(CBackups.Versions(_project, other));
    }
}
