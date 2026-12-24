using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SolciteEngine.Editor;
using SolciteEngine.Scripting;

namespace SolciteEngine.Tests;

/// <summary>
/// Compiles every ```csharp block of docs/wiki with the editor's script compiler and the usings of a new project.
/// A block that declares a class is a script file; a block of members goes into a Script class; anything else is the
/// body of a Script method. The blocks of one page are compiled together, so they can use each other's classes.
/// </summary>
public class WikiExamplesTests
{
    private static readonly string Wiki = Path.Combine(RepositoryRoot(), "docs", "wiki");

    public static IEnumerable<object[]> Pages() =>
        Directory.GetFiles(Wiki, "*.md").Where(p => Blocks(p).Any()).Select(p => new object[] { Path.GetFileName(p) });

    [Theory]
    [MemberData(nameof(Pages))]
    public void ExamplesCompile(string page)
    {
        var usings = (string)typeof(ProjectPaths).GetField("UsingsTemplate", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        var sources = new List<(string Name, string Text)> { ("_Usings.cs", usings) };
        sources.AddRange(Blocks(Path.Combine(Wiki, page)).Select((b, i) => ($"{page}, line {b.Line}", AsFile(b.Code, i))));

        var result = new ScriptCompiler().Compile(sources);

        Assert.True(result.Success, string.Join("\n", result.Errors));
    }

    private static IEnumerable<(int Line, string Code)> Blocks(string path)
    {
        string text = File.ReadAllText(path).Replace("\r\n", "\n");
        foreach (Match m in Regex.Matches(text, @"^```csharp\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline))
            yield return (text[..m.Index].Count(c => c == '\n') + 1, m.Groups[1].Value);
    }

    private static string AsFile(string code, int index)
    {
        var usings = new StringBuilder();
        var rest = new StringBuilder();
        foreach (var line in code.Split('\n'))
            (Regex.IsMatch(line, @"^using [\w.]+;") ? usings : rest).AppendLine(line);
        string body = rest.ToString();

        if (Regex.IsMatch(body, @"^public (sealed )?class ", RegexOptions.Multiline)) return usings + body;
        if (Regex.IsMatch(body, @"^public override ", RegexOptions.Multiline))
            return $"{usings}public class Example{index} : Script\n{{\n{body}}}\n";
        return $"{usings}public class Example{index} : Script\n{{\n    void Run()\n    {{\n{body}    }}\n}}\n";
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !Directory.Exists(Path.Combine(folder.FullName, "docs", "wiki"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("docs/wiki not found above the test folder.");
    }
}
