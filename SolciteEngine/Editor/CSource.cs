using System.Text;
using System.Text.RegularExpressions;

namespace SolciteEngine.Editor;

/// <summary>One setting declared in a script's <c>SOL_PARAMS</c>.</summary>
public sealed record CParameter(string Type, string Name, bool Private);

/// <summary>
/// Reads the <c>SOL_PARAMS( ... )</c> blocks of a C script and turns it into plain C: the block's declarations become
/// global variables, where they stand (lines keep their numbers), and a function that gives their addresses is added at
/// the end. The engine copies each object's values into them before its hooks, and back after.
/// </summary>
internal static partial class CSource
{
    private static readonly string[] Types = { "float", "int", "bool", "sol_vec2", "sol_vec3", "sol_vec4", "sol_color" };

    // names a parameter cannot take in the class that stands for the script
    private static readonly string[] Taken = { "Self", "Game", "Scene", "Enabled", "Library", "Exchange", "Started", "UnknownValues" };

    [GeneratedRegex(@"\bSOL_PARAMS\b\s*\(")]
    private static partial Regex Block();

    [GeneratedRegex(@"^\s*(?<type>[A-Za-z_]\w*)\s+(?<rest>\S.*)$", RegexOptions.Singleline)]
    private static partial Regex Statement();

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_]\w*)\s*(?:=.*)?$", RegexOptions.Singleline)]
    private static partial Regex Declarator();

    [GeneratedRegex(@"\bSOL_PRIV\b")]
    private static partial Regex Priv();

    /// <summary>The C to compile for the script <paramref name="path"/>, its parameters, and what is wrong with them.</summary>
    public static (string Code, List<CParameter> Parameters, List<string> Errors) Read(string path, string text)
    {
        string file = Path.GetFileName(path), script = Path.GetFileNameWithoutExtension(path);
        string mask = Mask(text);
        var code = new StringBuilder(text);
        var parameters = new List<CParameter>();
        var errors = new List<string>();

        foreach (Match block in Block().Matches(mask))
        {
            int open = block.Index + block.Length - 1, close = Closing(mask, open);
            if (close < 0)
            {
                Error(block.Index, "SOL_PARAMS( is never closed by a ')'.");
                continue;
            }
            Blank(block.Index, block.Length);
            code[close] = ' ';
            int start = open + 1, depth = 0;
            for (int i = open + 1; i <= close; i++)
            {
                if (mask[i] is '{' or '(' or '[') depth++;
                else if (mask[i] is '}' or ']' || (mask[i] == ')' && i < close)) depth--;
                if (i < close && (mask[i] != ';' || depth != 0)) continue;
                string statement = mask[start..i];
                if (statement.Trim().Length > 0)
                {
                    if (i == close) Error(start + statement.Length - statement.TrimStart().Length, "a ';' is missing at the end of this parameter.");
                    else Declare(statement, start);
                }
                start = i + 1;
            }
        }

        // the path as C reads it in a #line: forward slashes, which every system takes
        string origin = Path.GetFullPath(path).Replace('\\', '/').Replace("\"", "\\\"");
        var generated = new StringBuilder($"#line 1 \"{origin}\"\n").Append(code).Append('\n');
        if (parameters.Count > 0)
        {
            generated.Append("SOL_EXPORT void* sol__parameter(int sol__index, int32_t* sol__size)\n{\n    switch (sol__index) {\n");
            for (int i = 0; i < parameters.Count; i++) generated.Append($"    case {i}: *sol__size = sizeof({parameters[i].Name}); return &{parameters[i].Name};\n");
            generated.Append("    default: return 0;\n    }\n}\n");
        }
        return (generated.ToString(), parameters, errors);

        void Declare(string statement, int at)
        {
            int first = at + statement.Length - statement.TrimStart().Length;
            bool hidden = false;
            foreach (Match priv in Priv().Matches(statement))
            {
                hidden = true;
                Blank(at + priv.Index, priv.Length);
            }
            var match = Statement().Match(Priv().Replace(statement, m => new string(' ', m.Length)));
            if (!match.Success || !Types.Contains(match.Groups["type"].Value))
            {
                Error(first, $"a parameter is written 'type name = value;', with one of these types: {string.Join(", ", Types)}.");
                return;
            }
            foreach (string declarator in Split(match.Groups["rest"].Value))
            {
                var found = Declarator().Match(declarator);
                string name = found.Groups["name"].Value;
                if (!found.Success) Error(first, $"'{declarator.Trim()}' is not a parameter name (arrays and pointers cannot be parameters).");
                else if (Taken.Contains(name) || name == script) Error(first, $"'{name}' is a name the engine uses: call the parameter something else.");
                else if (parameters.Any(p => p.Name == name)) Error(first, $"'{name}' is declared twice.");
                else parameters.Add(new CParameter(match.Groups["type"].Value, name, hidden));
            }
        }

        void Blank(int from, int length)
        {
            for (int i = from; i < from + length; i++)
                if (code[i] is not ('\r' or '\n')) code[i] = ' ';
        }

        void Error(int at, string message) => errors.Add($"{file}({text.AsSpan(0, at).Count('\n') + 1},1): {message}");
    }

    private static int Closing(string mask, int open)
    {
        int depth = 0;
        for (int i = open; i < mask.Length; i++)
        {
            if (mask[i] == '(') depth++;
            else if (mask[i] == ')' && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>"a = 1, b, c = { 1, 2 }" at its top-level commas.</summary>
    private static IEnumerable<string> Split(string declarators)
    {
        int depth = 0, start = 0;
        for (int i = 0; i < declarators.Length; i++)
        {
            if (declarators[i] is '{' or '(' or '[') depth++;
            else if (declarators[i] is '}' or ')' or ']') depth--;
            else if (declarators[i] == ',' && depth == 0)
            {
                yield return declarators[start..i];
                start = i + 1;
            }
        }
        yield return declarators[start..];
    }

    /// <summary>The text with comments, strings and preprocessor lines turned into spaces, each character in its place.</summary>
    private static string Mask(string text)
    {
        var mask = text.ToCharArray();
        bool lineStart = true;
        for (int i = 0; i < mask.Length;)
        {
            int end = i;
            char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') end = text.IndexOf('\n', i) is >= 0 and var n ? n : text.Length;
            else if (c == '/' && next == '*') end = text.IndexOf("*/", i + 2, StringComparison.Ordinal) is >= 0 and var n ? n + 2 : text.Length;
            else if (c is '"' or '\'')
            {
                for (end = i + 1; end < text.Length && text[end] != c && text[end] != '\n'; end++)
                    if (text[end] == '\\') end++;
                end = Math.Min(end + 1, text.Length);
            }
            else if (c == '#' && lineStart)
            {
                // to the end of the line, and of the lines a '\' continues it on
                for (end = i; end < text.Length && !(text[end] == '\n' && !text.AsSpan(i, end - i).TrimEnd('\r').EndsWith("\\")); end++) { }
            }

            if (end == i)
            {
                if (c == '\n') lineStart = true;
                else if (!char.IsWhiteSpace(c)) lineStart = false;
                i++;
                continue;
            }
            for (; i < end; i++)
                if (mask[i] is not ('\r' or '\n')) mask[i] = ' ';
        }
        return new string(mask);
    }
}
