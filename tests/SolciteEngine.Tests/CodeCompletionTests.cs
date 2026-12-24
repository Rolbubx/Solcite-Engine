using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

/// <summary>Autocomplete in the code editor, without the editor: Roslyn's suggestions and the shader words.</summary>
public class CodeCompletionTests
{
    // what a project's Scripts/_Usings.cs gives every script
    private static readonly (string, string) Usings = ("_Usings.cs",
        "global using SolciteEngine.Core; global using SolciteEngine.Scripting; global using OpenTK.Mathematics;");

    /// <summary>Asks for suggestions where <c>|</c> is.</summary>
    private static async Task<(string text, int at, Suggestions found)> Ask(CodeCompletion completion, string marked,
        char? typed = null, (string, string)[]? others = null)
    {
        int at = marked.IndexOf('|');
        string text = marked.Remove(at, 1);
        return (text, at, await completion.CSharpAsync("Door.cs", text, at, (others ?? Array.Empty<(string, string)>()).Append(Usings), typed));
    }

    private static string Apply(string text, CompletionEdit edit) => text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);

    [Fact]
    public async Task Members_OfTheEngine_AfterADot()
    {
        using var completion = new CodeCompletion();
        var (_, _, found) = await Ask(completion, "public class Door : Script { public override void OnStart() { Self.| } }", '.');

        Assert.Contains(found.All, s => s.Label == "RotateY");
        Assert.Contains(found.All, s => s.Label == "Position");
    }

    [Fact]
    public async Task OtherScripts_AreSeen_AndAWordIsReplaced()
    {
        using var completion = new CodeCompletion();
        var others = new[] { ("Key.cs", "public class GoldenKey : Script { }") };
        var (text, at, found) = await Ask(completion, "public class Door : Script { Gol| key; }", others: others);
        var key = Assert.Single(CodeCompletion.Filter(found, "Gol"), s => s.Label == "GoldenKey");

        // one more letter typed since the suggestions were asked for
        text = text.Insert(at, "d");
        var edit = await CodeCompletion.EditAsync(found, key, at - 3, at + 1);
        Assert.Equal("public class Door : Script { GoldenKey key; }", Apply(text, edit));
        Assert.Equal(at - 3 + "GoldenKey".Length, edit.Caret);
    }

    [Fact]
    public async Task Override_WritesTheWholeMethod()
    {
        using var completion = new CodeCompletion();
        var (text, at, found) = await Ask(completion, "public class Door : Script\n{\n    public override |\n}");
        var update = Assert.Single(found.All, s => s.Filter == "OnUpdate");

        var result = Apply(text, await CodeCompletion.EditAsync(found, update, at, at));
        Assert.Contains("public override void OnUpdate(float deltaTime)", result);
    }

    [Fact]
    public async Task Nothing_WhileTypingAComment()
    {
        using var completion = new CodeCompletion();
        var (_, _, found) = await Ask(completion, "// the d|", 'd');
        Assert.Empty(found.All);
    }

    [Fact]
    public async Task Summary_OfAnEngineMember_IsDescribed()
    {
        using var completion = new CodeCompletion();
        var (_, _, found) = await Ask(completion, "public class Door : Script { void F() { Self.| } }", '.');
        var description = await CodeCompletion.DescribeAsync(found, found.All.First(s => s.Label == "RotateY"));
        Assert.Contains("RotateY", description);
    }

    [Fact]
    public void Filter_MatchesTheStartThenTheCapitals()
    {
        var all = new Suggestions(new[] { "speed", "DegreesPerSecond", "Depth", "depthOf", "other" }
            .Select(w => new Suggestion(w, w, w)).ToList(), false);

        Assert.Equal(new[] { "depthOf", "DegreesPerSecond" }, CodeCompletion.Filter(all, "de").Take(2).Select(s => s.Label));
        Assert.Equal("DegreesPerSecond", Assert.Single(CodeCompletion.Filter(all, "dps")).Label);
    }

    [Fact]
    public void Shader_OffersItsWords_AndTheFilesNames()
    {
        const string code = "param float Speed = 1.0\n// Sparkles\nsurface { S";
        var labels = CodeCompletion.Filter(CodeCompletion.Shader(code, code.Length), "S").Select(s => s.Label).ToList();

        Assert.Contains("Speed", labels);
        Assert.Contains("smoothstep", labels);
        Assert.DoesNotContain("Sparkles", labels);   // only in a comment
        Assert.DoesNotContain("S", labels);          // the word being typed
        Assert.Empty(CodeCompletion.Shader("albedo.", 7).All);
    }
}
