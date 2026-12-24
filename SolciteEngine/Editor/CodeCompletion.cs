using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using SolciteEngine.Scripting;

namespace SolciteEngine.Editor;

/// <summary>One suggestion. <see cref="Item"/> is Roslyn's own, null for a word of the shader language.</summary>
public sealed record Suggestion(string Label, string Filter, string Sort, CompletionItem? Item = null);

/// <summary>A change to a file's text (with "\n" line breaks): replace a stretch, then put the caret somewhere.</summary>
public readonly record struct CompletionEdit(int Start, int Length, string Text, int Caret);

/// <summary>
/// The suggestions of one request. <see cref="Soft"/>: the user may well be making up a new name, so Enter must not take
/// a suggestion.
/// </summary>
public sealed record Suggestions(IReadOnlyList<Suggestion> All, bool Soft, Document? Document = null, int Position = 0)
{
    public static readonly Suggestions None = new(Array.Empty<Suggestion>(), false);
}

/// <summary>
/// Autocomplete for the code editor. Scripts are asked to Roslyn's completion service, the one Visual Studio uses; the
/// shader language has its own list of words. The methods are safe to call away from the UI thread.
/// </summary>
public sealed partial class CodeCompletion : IDisposable
{
    private readonly object _gate = new();
    private AdhocWorkspace? _workspace;
    private Solution? _solution;       // the project without any file in it
    private ProjectId? _project;
    private bool _warm;

    public void Dispose() => _workspace?.Dispose();

    // ---- C# --------------------------------------------------------------------------------------

    private (Solution solution, ProjectId project) Project()
    {
        lock (_gate)
        {
            if (_solution != null) return (_solution, _project!);
            _workspace = new AdhocWorkspace(MefHostServices.DefaultHost);
            _project = ProjectId.CreateNewId();
            var info = ProjectInfo.Create(_project, VersionStamp.Default, "Scripts", "Scripts", LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true),
                metadataReferences: References());
            _solution = _workspace.CurrentSolution.AddProject(info)
                .AddDocument(DocumentId.CreateNewId(_project), "_ImplicitUsings.cs", SourceText.From(ScriptCompiler.ImplicitUsings));
            return (_solution, _project);
        }
    }

    /// <summary>Does a first request in the background, so the one the user waits for is quick.</summary>
    public void WarmUp()
    {
        if (_warm) return;
        _warm = true;
        const string code = "class Warm { void F() { this.ToString(); } }";
        _ = Task.Run(() => CSharpAsync("_Warm.cs", code, code.IndexOf("ToString", StringComparison.Ordinal),
            Array.Empty<(string, string)>(), null));
    }

    // The compiler's references, with the engine's /// comments so suggestions can describe themselves
    private static IEnumerable<MetadataReference> References()
    {
        foreach (var path in ScriptCompiler.ReferencePaths())
        {
            MetadataReference reference;
            try
            {
                string xml = Path.ChangeExtension(path, ".xml");
                reference = File.Exists(xml)
                    ? MetadataReference.CreateFromFile(path, documentation: XmlDocumentationProvider.CreateFromFile(xml))
                    : MetadataReference.CreateFromFile(path);
            }
            catch (Exception e) when (e is IOException or BadImageFormatException)
            {
                continue;
            }
            yield return reference;
        }
    }

    /// <summary>
    /// The suggestions at <paramref name="position"/> of <paramref name="text"/>, seeing the other script files too.
    /// <paramref name="typed"/> is the character just typed, or null when the user asked for the list.
    /// </summary>
    public async Task<Suggestions> CSharpAsync(string name, string text, int position,
        IEnumerable<(string Name, string Text)> others, char? typed, CancellationToken cancel = default)
    {
        var (solution, project) = Project();
        foreach (var (otherName, otherText) in others)
            solution = solution.AddDocument(DocumentId.CreateNewId(project), otherName, SourceText.From(otherText));
        var id = DocumentId.CreateNewId(project);
        var source = SourceText.From(text);
        solution = solution.AddDocument(id, name, source);
        var document = solution.GetDocument(id)!;

        if (CompletionService.GetService(document) is not { } service) return Suggestions.None;
        var trigger = typed is { } c ? CompletionTrigger.CreateInsertionTrigger(c) : CompletionTrigger.Invoke;
        if (typed != null && !service.ShouldTriggerCompletion(source, position, trigger)) return Suggestions.None;

        var list = await service.GetCompletionsAsync(document, position, trigger: trigger, cancellationToken: cancel);
        var items = list.ItemsList
            .Select(i => new Suggestion(i.DisplayTextPrefix + i.DisplayText + i.DisplayTextSuffix, i.FilterText, i.SortText, i)).ToList();
        return new Suggestions(items, list.SuggestionModeItem != null, document, position);
    }

    /// <summary>The signature and summary of a C# suggestion, on one line, or null.</summary>
    public static async Task<string?> DescribeAsync(Suggestions suggestions, Suggestion suggestion, CancellationToken cancel = default)
    {
        if (suggestion.Item == null || suggestions.Document == null) return null;
        var service = CompletionService.GetService(suggestions.Document);
        var description = service == null ? null : await service.GetDescriptionAsync(suggestions.Document, suggestion.Item, cancel);
        string? text = description?.Text;
        return string.IsNullOrWhiteSpace(text) ? null : Spaces().Replace(text, " ").Trim();
    }

    /// <summary>
    /// What accepting <paramref name="suggestion"/> changes. <paramref name="start"/> is where the word being completed
    /// begins and <paramref name="caret"/> where the caret is now, maybe further than when the suggestions were asked.
    /// </summary>
    public static async Task<CompletionEdit> EditAsync(Suggestions suggestions, Suggestion suggestion, int start, int caret)
    {
        if (suggestion.Item != null && suggestions.Document is { } document && CompletionService.GetService(document) is { } service)
        {
            var change = await service.GetChangeAsync(document, suggestion.Item);
            var span = change.TextChange.Span;
            string text = (change.TextChange.NewText ?? "").Replace("\r\n", "\n");
            // Roslyn's change is to the text it was asked about: what was typed since is replaced too
            int typed = caret - suggestions.Position;
            int end = span.End >= suggestions.Position ? span.End + typed : span.End;
            int after = change.NewPosition ?? span.Start + text.Length;
            return new CompletionEdit(span.Start, end - span.Start, text, after);
        }
        return new CompletionEdit(start, caret - start, suggestion.Label, start + suggestion.Label.Length);
    }

    // ---- the shader language ---------------------------------------------------------------------

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"//[^\n]*|/\*[\s\S]*?(\*/|$)")]
    private static partial Regex Comment();

    [GeneratedRegex(@"\b[A-Za-z_]\w*")]
    private static partial Regex Word();

    /// <summary>The words of the shader language and the names already in the file (params, locals).</summary>
    public static Suggestions Shader(string text, int position)
    {
        int start = position;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
        // after a dot comes a swizzle or a field: the list of words would only be in the way
        if (start > 0 && text[start - 1] == '.') return Suggestions.None;

        var words = new HashSet<string>(SyntaxHighlight.ShaderWords, StringComparer.Ordinal);
        string code = text.Remove(start, position - start);   // not the word being typed
        foreach (Match match in Word().Matches(Comment().Replace(code, " ")))
            words.Add(match.Value);
        return new Suggestions(words.Select(w => new Suggestion(w, w, w)).ToList(), false, null, position);
    }

    // ---- filtering -------------------------------------------------------------------------------

    /// <summary>
    /// The suggestions that match what is typed, best first: the same start, then the same start in another case, then
    /// the capitals ("dps" for DegreesPerSecond).
    /// </summary>
    public static List<Suggestion> Filter(Suggestions suggestions, string typed)
    {
        int Rank(Suggestion s) =>
            s.Filter.StartsWith(typed, StringComparison.Ordinal) ? 0 :
            s.Filter.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 1 :
            Capitals(s.Filter).StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 2 : -1;

        return suggestions.All.Select(s => (s, rank: Rank(s))).Where(x => x.rank >= 0)
            .OrderBy(x => x.rank).ThenBy(x => x.s.Sort, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.s).Take(200).ToList();
    }

    private static string Capitals(string word) =>
        new(word.Where((c, i) => i == 0 || char.IsUpper(c) || word[i - 1] == '_').ToArray());
}
