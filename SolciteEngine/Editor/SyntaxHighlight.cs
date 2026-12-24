using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SolciteEngine.Editor;

public enum TokenKind
{
    Keyword,
    Type,
    Function,
    Variable,   // the shader language's own names (albedo, time...)
    Text,       // a string or character
    Number,
    Comment,
}

/// <summary>A stretch of one line that has a colour of its own.</summary>
public readonly record struct Token(int Start, int Length, TokenKind Kind);

/// <summary>
/// What to colour in a script (read with Roslyn) or in a <c>.shader</c> file. The result has one list per line, split
/// like <see cref="Gui.TextBuffer"/> splits them.
/// </summary>
public static partial class SyntaxHighlight
{
    private static readonly char[] LineBreak = { '\n' };

    public static List<Token>[] CSharp(string text)
    {
        text = Normalize(text);
        var lines = new Lines(text);
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();

        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: false))
        {
            if (trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia)
            {
                // the text of a /// comment does not include its first slashes
                int start = trivia.FullSpan.Start;
                lines.Add(start, trivia.FullSpan.Length, TokenKind.Comment);
            }
            else if (trivia.IsDirective) lines.Add(trivia.SpanStart, trivia.Span.Length, TokenKind.Keyword);
        }

        foreach (var token in root.DescendantTokens())
            if (KindOf(token) is { } kind)
                lines.Add(token.SpanStart, token.Span.Length, kind);

        return lines.Sorted();
    }

    private static TokenKind? KindOf(SyntaxToken token)
    {
        var kind = token.Kind();
        if (SyntaxFacts.IsKeywordKind(kind)) return TokenKind.Keyword;
        if (kind is SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.InterpolatedStringTextToken
            or SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedStringEndToken
            or SyntaxKind.InterpolatedVerbatimStringStartToken or SyntaxKind.SingleLineRawStringLiteralToken
            or SyntaxKind.MultiLineRawStringLiteralToken) return TokenKind.Text;
        if (kind == SyntaxKind.NumericLiteralToken) return TokenKind.Number;
        if (kind != SyntaxKind.IdentifierToken) return null;

        var parent = token.Parent;
        if (parent is BaseTypeDeclarationSyntax) return TokenKind.Type;
        if (parent is MethodDeclarationSyntax or LocalFunctionStatementSyntax) return TokenKind.Function;
        if (parent is SimpleNameSyntax name)
        {
            if (name.Identifier.ValueText == "var") return TokenKind.Keyword;
            var whole = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? (ExpressionSyntax)access : name;
            if (whole.Parent is InvocationExpressionSyntax call && call.Expression == whole) return TokenKind.Function;
            if (SyntaxFacts.IsInTypeOnlyContext(name)) return TokenKind.Type;
            // "Vector3.Zero", "MathF.PI": a capitalised name with a member taken from it is most likely a type
            if (name.Parent is MemberAccessExpressionSyntax of && of.Expression == name && name.Identifier.ValueText is { Length: > 1 } id
                && char.IsUpper(id[0])) return TokenKind.Type;
        }
        return null;
    }

    // ---- the shader language ---------------------------------------------------------------------

    private static readonly HashSet<string> ShaderKeywords = new(StringComparer.Ordinal)
    {
        "param", "surface", "vertex", "screen", "sky", "stage", "range", "hdr", "ldr", "vertexSnap", "true", "false", "on", "off",
        "if", "else", "for", "while", "do", "return", "break", "continue", "discard", "switch", "case", "default", "struct",
        "uniform", "const", "in", "out", "inout",
    };

    private static readonly HashSet<string> ShaderTypes = new(StringComparer.Ordinal)
    {
        "void", "float", "int", "uint", "bool", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4", "bvec2", "bvec3", "bvec4",
        "mat2", "mat3", "mat4", "sampler2D", "sampler3D", "color", "texture", "lut",
    };

    // The values a shader can read or set (Shaders/SHADER_API.txt). "color" is one too, but it is also a param type.
    private static readonly HashSet<string> ShaderValues = new(StringComparer.Ordinal)
    {
        "uv", "position", "localPosition", "objectPosition", "view", "time", "base", "vertexColor", "screenUV", "sunDirection",
        "sunColor", "sunSize", "wetness", "albedo", "emission", "shininess", "specular", "normal", "alpha", "resolution",
        "depth", "worldPosition", "cameraPosition", "direction",
    };

    private static readonly string[] ShaderFunctions =
    {
        // the engine's library (Shaders/SHADER_API.txt)
        "sampleScene", "sampleDepth", "sampleWorld", "isSky", "dither", "sunDisc", "skyColor", "hash", "noise", "fbm",
        "voronoi", "remap", "saturate", "rotate", "hsv", "rgbToHsv", "fresnel", "stripes", "checker", "circle", "applyLut",
        "triplanar", "bump",
        // GLSL's own
        "abs", "acos", "asin", "atan", "ceil", "clamp", "cos", "cross", "dFdx", "dFdy", "distance", "dot", "exp", "floor",
        "fract", "fwidth", "inversesqrt", "length", "log", "max", "min", "mix", "mod", "normalize", "pow", "reflect",
        "refract", "sign", "sin", "smoothstep", "sqrt", "step", "tan", "texture",
    };

    /// <summary>Every word the shader language knows, for autocomplete.</summary>
    internal static IEnumerable<string> ShaderWords =>
        ShaderKeywords.Concat(ShaderTypes).Concat(ShaderValues).Concat(ShaderFunctions);

    [GeneratedRegex("""//.*|/\*[\s\S]*?(\*/|$)|"[^"\n]*"?|\d+(\.\d*)?([eE][+-]?\d+)?|\.\d+|[A-Za-z_]\w*|\#\w+""")]
    private static partial Regex ShaderToken();

    public static List<Token>[] Shader(string text)
    {
        text = Normalize(text);
        var lines = new Lines(text);
        foreach (Match match in ShaderToken().Matches(text))
        {
            string word = match.Value;
            TokenKind? kind = word[0] switch
            {
                '/' => TokenKind.Comment,
                '"' => TokenKind.Text,
                '#' => TokenKind.Keyword,
                '.' => TokenKind.Number,
                _ when char.IsAsciiDigit(word[0]) => TokenKind.Number,
                _ when ShaderKeywords.Contains(word) => TokenKind.Keyword,
                _ when ShaderTypes.Contains(word) => TokenKind.Type,
                _ when NextIs(text, match.Index + match.Length, '(') => TokenKind.Function,
                _ when ShaderValues.Contains(word) => TokenKind.Variable,
                _ => null,
            };
            if (kind is { } k) lines.Add(match.Index, match.Length, k);
        }
        return lines.Sorted();
    }

    private static bool NextIs(string text, int from, char wanted)
    {
        while (from < text.Length && text[from] is ' ' or '\t') from++;
        return from < text.Length && text[from] == wanted;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // ---- error lines -----------------------------------------------------------------------------

    [GeneratedRegex(@"^(?<file>[^(]+)\((?<line>\d+),\d+\): (?<message>.*)$")]
    private static partial Regex ScriptError();

    // "line 3: ..." from the shader reader; "0:3(5): ..." (Mesa), "0(3) : ..." (NVIDIA), "ERROR: 0:3: ..." (AMD, Apple)
    [GeneratedRegex(@"^\s*(?:line (?<line>\d+):|(?:ERROR:\s*)?\d+:(?<line>\d+)(?:\(\d+\))?:|\d+\((?<line>\d+)\)\s*:)\s*(?<message>.*)$")]
    private static partial Regex ShaderError();

    /// <summary>The errors of one script file, by line from 0, out of the compiler's "File.cs(line,column): message" lines.</summary>
    public static Dictionary<int, string> ScriptErrors(IEnumerable<string> errors, string fileName)
    {
        var result = new Dictionary<int, string>();
        foreach (var error in errors)
            if (ScriptError().Match(error) is { Success: true } m && m.Groups["file"].Value.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                result.TryAdd(int.Parse(m.Groups["line"].Value) - 1, m.Groups["message"].Value);
        return result;
    }

    /// <summary>The lines a shader's error message points at, from 0.</summary>
    public static Dictionary<int, string> ShaderErrors(string? error)
    {
        var result = new Dictionary<int, string>();
        foreach (var line in (error ?? "").Split(LineBreak, StringSplitOptions.RemoveEmptyEntries))
            if (ShaderError().Match(line.TrimEnd()) is { Success: true } m && int.TryParse(m.Groups["line"].Value, out int n) && n > 0)
                result.TryAdd(n - 1, m.Groups["message"].Value);
        return result;
    }

    /// <summary>Collects tokens given by their place in the whole text, cutting at line ends.</summary>
    private sealed class Lines
    {
        private readonly List<int> _starts = new() { 0 };
        private readonly List<Token>[] _tokens;
        private readonly int _length;

        public Lines(string text)
        {
            _length = text.Length;
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') _starts.Add(i + 1);
            _tokens = new List<Token>[_starts.Count];
            for (int i = 0; i < _tokens.Length; i++) _tokens[i] = new List<Token>();
        }

        public void Add(int start, int length, TokenKind kind)
        {
            int end = Math.Min(start + length, _length);
            int line = _starts.BinarySearch(start);
            if (line < 0) line = ~line - 1;
            for (; line < _starts.Count && _starts[line] < end; line++)
            {
                int from = Math.Max(start, _starts[line]);
                int to = Math.Min(end, line + 1 < _starts.Count ? _starts[line + 1] - 1 : _length);
                if (to > from) _tokens[line].Add(new Token(from - _starts[line], to - from, kind));
            }
        }

        public List<Token>[] Sorted()
        {
            foreach (var line in _tokens) line.Sort((a, b) => a.Start.CompareTo(b.Start));
            return _tokens;
        }
    }
}
