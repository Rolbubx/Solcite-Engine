using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.Utils;
using SkiaSharp;

namespace SolciteEngine.Editor;

// The built-in code editor, for scripts (C#) and shaders: tabs above the view, like Unity's Scene and Game tabs, with
// one tab per open file next to the 3D view.
public sealed partial class MapEditor
{
    private const float CodeTabsHeight = 26f;

    private sealed class CodeDocument
    {
        public required string Path;
        public readonly TextBuffer Buffer = new();
        public DateTime Written;              // the file's time when last read or written
        public bool Bom;
        public bool ChangedOnDisk;            // changed by someone else while this has unsaved edits
        public bool ConfirmClose;
        public int ColoredVersion = -1;
        public bool ColoredLight;
        public IReadOnlyList<IReadOnlyList<CodeSpan>> Colors = Array.Empty<IReadOnlyList<CodeSpan>>();

        public string Name => System.IO.Path.GetFileName(Path);
        public bool IsShader => Path.EndsWith(ShaderLibrary.Extension, StringComparison.OrdinalIgnoreCase);
        public bool IsC => ScriptWorkspace.IsC(Path) || Path.EndsWith(".h", StringComparison.OrdinalIgnoreCase);
    }

    private readonly List<CodeDocument> _documents = new();
    private CodeDocument? _activeDocument;    // null: the 3D view is in front
    private float _diskCheck;
    private bool _exitWarned;

    /// <summary>True while a file or the Agents tab is in front of the 3D view. The game UI is hidden then, so it can't draw over the code.</summary>
    public bool CodeMode => _activeDocument != null || _agentsFront;

    private static bool IsCodeFile(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || ScriptWorkspace.IsC(path) || path.EndsWith(".h", StringComparison.OrdinalIgnoreCase) || path.EndsWith(ShaderLibrary.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a file in a tab (or brings its tab forward). False if it cannot be read.</summary>
    private bool OpenDocument(string path)
    {
        path = Path.GetFullPath(path);
        var document = _documents.FirstOrDefault(d => d.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (document == null)
        {
            document = new CodeDocument { Path = path };
            if (!ReadDocument(document)) return false;
            _documents.Add(document);
            if (!document.IsShader && !document.IsC) _completion.WarmUp();
        }
        Show(document);
        return true;
    }

    private void Show(CodeDocument? document)
    {
        if (document != _activeDocument) StopCompletion();
        _activeDocument = document;
        _agentsFront = false;
        if (document != null) G.FocusCodeEditor("code:" + document.Path);
    }

    private bool ReadDocument(CodeDocument document)
    {
        try
        {
            var bytes = File.ReadAllBytes(document.Path);
            document.Bom = bytes is [0xEF, 0xBB, 0xBF, ..];
            document.Buffer.Load(System.Text.Encoding.UTF8.GetString(bytes, document.Bom ? 3 : 0, bytes.Length - (document.Bom ? 3 : 0)));
            document.Written = File.GetLastWriteTimeUtc(document.Path);
            document.ChangedOnDisk = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Cannot open {document.Name}: {e.Message}", error: true);
            return false;
        }
    }

    private bool SaveDocument(CodeDocument document)
    {
        try
        {
            CBackups.Keep(Paths, document.Path);   // what another program may have written since the last version
            File.WriteAllText(document.Path, document.Buffer.Text, new System.Text.UTF8Encoding(document.Bom));
            CBackups.Keep(Paths, document.Path);
            document.Written = File.GetLastWriteTimeUtc(document.Path);
            document.Buffer.MarkSaved();
            document.ChangedOnDisk = false;
            _exitWarned = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Cannot save {document.Name}: {e.Message}", error: true);
            return false;
        }
    }

    /// <summary>Writes every file with unsaved edits, before anything that reads them from disk. False if one failed.</summary>
    private bool SaveDocuments()
    {
        bool ok = true;
        foreach (var document in _documents.Where(d => d.Buffer.IsModified))
            ok &= SaveDocument(document);
        return ok;
    }

    /// <summary>
    /// Asked before the editor closes: false the first time there are unsaved files (their tab is brought forward, so
    /// nothing is lost by accident), true when it may close.
    /// </summary>
    public bool ConfirmExit()
    {
        var unsaved = _documents.FirstOrDefault(d => d.Buffer.IsModified);
        if (unsaved == null || _exitWarned) return true;
        _exitWarned = true;
        Show(unsaved);
        Say($"{unsaved.Name} has unsaved changes: save it (Ctrl+S), or close the window again to lose them.", error: true);
        return false;
    }

    private void CloseDocument(CodeDocument document)
    {
        if (document.Buffer.IsModified && !document.ConfirmClose)
        {
            document.ConfirmClose = true;
            return;
        }
        int index = _documents.IndexOf(document);
        _documents.Remove(document);
        if (_activeDocument == document) Show(_documents.Count == 0 ? null : _documents[Math.Min(index, _documents.Count - 1)]);
    }

    /// <summary>Re-reads files that something else changed (the external editor, git, a collaborator).</summary>
    private void WatchDocuments(float deltaTime)
    {
        if ((_diskCheck += deltaTime) < 0.5f) return;
        _diskCheck = 0f;
        foreach (var document in _documents.ToArray())
        {
            if (!File.Exists(document.Path)) continue;
            var written = File.GetLastWriteTimeUtc(document.Path);
            if (written == document.Written) continue;
            if (document.Buffer.IsModified)
            {
                document.ChangedOnDisk = true;
                document.Written = written;
            }
            else ReadDocument(document);
        }
    }

    // ---- drawing ---------------------------------------------------------------------------------

    /// <summary>The tab strip above the view: the 3D scene, the agents terminal, then the open files.</summary>
    private void DrawCodeTabs(UiRect area)
    {
        var g = G;
        if (g.Begin("CodeTabs", area, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            var labels = new List<string> { "Scene##view", "Agents##view" };
            var icons = new List<IconKind> { IconKind.Scene, IconKind.Code };
            foreach (var document in _documents)
            {
                labels.Add($"{document.Name}{(document.Buffer.IsModified ? " *" : "")}##{document.Path}");
                icons.Add(document.IsShader ? IconKind.Image : IconKind.Script);
            }
            int selected = _agentsFront ? 1 : _activeDocument == null ? 0 : _documents.IndexOf(_activeDocument) + 2;
            int chosen = g.TabBar("codetabs", labels, selected, icons, flush: true);
            if (chosen != selected)
            {
                if (chosen == 1) ShowAgents();
                else Show(chosen == 0 ? null : _documents[chosen - 2]);
            }
        }
        g.End();
    }

    private void DrawCodeEditor(UiRect area)
    {
        if (_activeDocument is not { } document) return;
        var g = G;
        if (g.Begin("CodeView", area, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            if (g.IconTextButton(IconKind.Save, "Save file", 0f, document.Buffer.IsModified ? ButtonStyle.Primary : ButtonStyle.Normal))
                SaveDocument(document);
            g.Tooltip("Write this file (Ctrl+S).");
            g.SameLine();
            if (g.Button("Undo##code", 56f)) document.Buffer.Undo();
            g.SameLine();
            if (g.Button("Redo##code", 56f)) document.Buffer.Redo();
            g.SameLine();
            if (g.Button("External##code", 72f)) OpenExternally(document.Path);
            g.Tooltip($"Open this file in {DescribeEditor()} (Settings > Script editor).");
            if (CBackups.Covers(document.Path)) DrawVersions(document);
            if (document.ChangedOnDisk)
            {
                g.SameLine();
                if (g.Button("Reload##code", 0f, ButtonStyle.Danger)) ReadDocument(document);
                g.Tooltip("The file changed on disk. Reload it (your unsaved edits are lost), or save to keep yours.");
            }
            g.SameLine();
            bool close = g.Button(document.ConfirmClose ? "Close without saving##code" : "Close##code", 0f,
                document.ConfirmClose ? ButtonStyle.Danger : ButtonStyle.Normal);
            if (!document.Buffer.IsModified) document.ConfirmClose = false;

            g.SameLine();
            var status = g.Reserve(0f, g.Theme.ButtonHeight);
            var caret = document.Buffer.Caret;
            g.LabelRect(status.Deflate(4f, 0f), $"Ln {caret.Line + 1}, Col {document.Buffer.VisualColumn(caret.Line, caret.Column) + 1}",
                g.Theme.TextDim, g.Theme.FontSize, FontWeight.Regular, TextAlign.Right);

            var errors = ErrorsOf(document);
            float footer = errors.Count > 0 ? 22f : 0f;
            Colorize(document);
            if (g.CodeEditor("code:" + document.Path, document.Buffer, g.AvailableHeight - footer, document.Colors, errors, _popup))
                SaveDocument(document);
            UpdateCompletion(document);
            if (errors.Count > 0)
            {
                var first = errors.MinBy(e => e.Key);
                g.TextStatus($"Line {first.Key + 1}: {first.Value}" + (errors.Count > 1 ? $"  (+{errors.Count - 1} more)" : ""), true);
            }
            if (close) CloseDocument(document);
        }
        g.End();
    }

    /// <summary>The older versions of a C file: choosing one puts its text in the editor, for Undo to take back.</summary>
    private void DrawVersions(CodeDocument document)
    {
        var g = G;
        g.SameLine();
        if (g.Button("Versions##code", 80f)) g.TogglePopup("##cversions", g.LastItemRect);
        g.Tooltip("Older versions of this file, one per change (kept in the project's backups folder).");
        if (!g.BeginPopup("##cversions", 260f, 340f)) return;
        var versions = CBackups.Versions(Paths, document.Path);
        if (versions.Count == 0) g.TextWrapped("No older version yet.", dim: true);
        foreach (var (time, file) in versions)
            if (g.MenuItem($"{time:yyyy-MM-dd HH:mm:ss}##{file}")) RestoreVersion(document, file);
        g.EndPopup();
    }

    private void RestoreVersion(CodeDocument document, string version)
    {
        try
        {
            string text = File.ReadAllText(version);
            document.Buffer.SelectAll();
            document.Buffer.Insert(text);
            Say($"{document.Name}: this is an older version. Save file (Ctrl+S) to keep it, or Undo to go back.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Cannot read that version: {e.Message}", error: true);
        }
    }

    // ---- autocomplete ----------------------------------------------------------------------------

    private readonly CodeCompletion _completion = new();
    private readonly CompletionPopup _popup = new();
    private Task<Suggestions>? _asking;
    private Suggestions? _suggestions;                        // the last answer, filtered as the user types
    private List<Suggestion> _shown = new();
    private (CodeDocument document, TextPos start)? _word;    // the word being completed
    private (Suggestion suggestion, Task<string?> text)? _detail;

    private static TextPos WordStart(TextBuffer buffer)
    {
        string line = buffer.Lines[buffer.Caret.Line];
        int column = buffer.Caret.Column;
        while (column > 0 && (char.IsLetterOrDigit(line[column - 1]) || line[column - 1] == '_')) column--;
        return buffer.Caret with { Column = column };
    }

    private static int OffsetOf(TextBuffer buffer, TextPos p)
    {
        int offset = p.Column;
        for (int i = 0; i < p.Line; i++) offset += buffer.Lines[i].Length + 1;
        return offset;
    }

    private static TextPos PositionOf(TextBuffer buffer, int offset)
    {
        int line = 0;
        while (line < buffer.Lines.Count - 1 && offset > buffer.Lines[line].Length) offset -= buffer.Lines[line++].Length + 1;
        return buffer.Clamp(new TextPos(line, offset));
    }

    private void StopCompletion()
    {
        _popup.Close();
        _word = null;
        _asking = null;
        _suggestions = null;
        _detail = null;
    }

    /// <summary>Runs after the editor has taken the frame's input: asks for, filters and applies suggestions.</summary>
    private void UpdateCompletion(CodeDocument document)
    {
        var buffer = document.Buffer;
        if (_popup.Accepted >= 0 && _popup.Accepted < _shown.Count && _suggestions != null)
        {
            Accept(buffer, _suggestions, _shown[_popup.Accepted]);
            StopCompletion();
            return;
        }
        if (_popup.Dismissed) StopCompletion();

        var start = WordStart(buffer);
        // the caret left the word: its suggestions are over
        if (_word is { } word && (word.document != document || word.start != start || buffer.HasSelection)) StopCompletion();

        bool letter = _popup.Typed is { } c && (char.IsLetter(c) || c == '_');
        bool wants = _popup.Asked || _popup.Typed == '.' || (letter && _word == null && buffer.Caret.Column - start.Column == 1);
        if (wants)
        {
            StopCompletion();
            _word = (document, start);
            _asking = Ask(document, _popup.Asked ? null : _popup.Typed);
        }
        if (_word == null) return;

        if (_asking is { IsCompleted: true })
        {
            if (_asking.IsCompletedSuccessfully) _suggestions = _asking.Result;
            else
            {
                Log.Warn($"Autocomplete failed: {_asking.Exception?.GetBaseException().Message}");
                StopCompletion();
                return;
            }
            _asking = null;
        }
        if (_suggestions == null) return;

        string typed = buffer.Lines[start.Line][start.Column..buffer.Caret.Column];
        var selected = _popup.Selected < _shown.Count && _popup.IsOpen ? _shown[_popup.Selected] : null;
        var shown = CodeCompletion.Filter(_suggestions, typed);
        if (!shown.SequenceEqual(_shown) || !_popup.IsOpen)
        {
            _shown = shown;
            _popup.Items = shown.Select(s => s.Label).ToList();
            _popup.Selected = Math.Max(0, selected == null ? 0 : shown.IndexOf(selected));
        }
        _popup.Start = start;
        // nothing typed yet (after a dot, or Ctrl+Space) or a name of the user's own: Enter stays Enter
        _popup.Soft = _suggestions.Soft || (typed.Length == 0 && !_popup.Asked);
        if (!_popup.IsOpen) return;   // nothing matches now; Backspace may bring some back

        var current = _shown[Math.Min(_popup.Selected, _shown.Count - 1)];
        if (_detail?.suggestion != current)
        {
            var from = _suggestions;
            _detail = (current, Task.Run(() => CodeCompletion.DescribeAsync(from, current)));
            _popup.Detail = null;
        }
        if (_detail is { text.IsCompletedSuccessfully: true } done) _popup.Detail = done.text.Result;
    }

    private Task<Suggestions> Ask(CodeDocument document, char? typed)
    {
        var buffer = document.Buffer;
        string text = string.Join("\n", buffer.Lines);
        int position = OffsetOf(buffer, buffer.Caret);
        if (document.IsShader) return Task.FromResult(CodeCompletion.Shader(text, position));
        if (document.IsC) return Task.FromResult(Suggestions.None);   // no completion for C yet

        // the other scripts, as they are in their tabs or else on disk
        var others = new List<(string, string)>();
        foreach (var file in Scripts.Files.Select(Path.GetFullPath))
        {
            if (file.Equals(document.Path, StringComparison.OrdinalIgnoreCase)) continue;
            var open = _documents.FirstOrDefault(d => d.Path.Equals(file, StringComparison.OrdinalIgnoreCase));
            // a C script is a class of its name to the C# ones
            try { others.Add((Path.GetFileName(file), ScriptWorkspace.IsC(file) ? ScriptWorkspace.CStub(file, "", CSource.Read(file, open?.Buffer.Text ?? File.ReadAllText(file)).Parameters) : open?.Buffer.Text ?? File.ReadAllText(file))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        string name = document.Name;
        return Task.Run(() => _completion.CSharpAsync(name, text, position, others, typed));
    }

    private void Accept(TextBuffer buffer, Suggestions suggestions, Suggestion suggestion)
    {
        int start = OffsetOf(buffer, WordStart(buffer)), caret = OffsetOf(buffer, buffer.Caret);
        try
        {
            var edit = Task.Run(() => CodeCompletion.EditAsync(suggestions, suggestion, start, caret)).GetAwaiter().GetResult();
            buffer.Select(PositionOf(buffer, edit.Start), PositionOf(buffer, edit.Start + edit.Length));
            buffer.Insert(edit.Text);
            buffer.MoveTo(PositionOf(buffer, edit.Caret));
        }
        catch (Exception e)
        {
            Log.Warn($"Autocomplete failed: {e.Message}");
        }
    }

    /// <summary>The errors of the file as last saved (none while it has newer, unsaved edits: the lines may have moved).</summary>
    private Dictionary<int, string> ErrorsOf(CodeDocument document)
    {
        if (document.Buffer.IsModified) return new Dictionary<int, string>();
        if (!document.IsShader)
            return SyntaxHighlight.ScriptErrors(Scripts.LastResult?.Errors ?? Array.Empty<string>(), document.Name);
        var shader = _window.Renderer.Custom.Shaders.FirstOrDefault(s => Path.GetFullPath(s.File).Equals(document.Path, StringComparison.OrdinalIgnoreCase));
        return SyntaxHighlight.ShaderErrors(shader?.Error);
    }

    private void Colorize(CodeDocument document)
    {
        bool light = Settings.LightMode;
        if (document.ColoredVersion == document.Buffer.Version && document.ColoredLight == light) return;
        document.ColoredVersion = document.Buffer.Version;
        document.ColoredLight = light;

        var tokens = document.IsShader ? SyntaxHighlight.Shader(document.Buffer.Text) : SyntaxHighlight.CSharp(document.Buffer.Text);
        document.Colors = tokens.Select(line => (IReadOnlyList<CodeSpan>)line.Select(t => new CodeSpan(t.Start, t.Length, ColorOf(t.Kind, light))).ToList()).ToList();
    }

    private static SKColor ColorOf(TokenKind kind, bool light) => kind switch
    {
        TokenKind.Keyword => light ? new SKColor(138, 92, 0) : new SKColor(232, 180, 52),
        TokenKind.Type => light ? new SKColor(0, 105, 110) : new SKColor(126, 204, 190),
        TokenKind.Function => light ? new SKColor(30, 80, 160) : new SKColor(150, 188, 240),
        TokenKind.Variable => light ? new SKColor(120, 60, 140) : new SKColor(208, 164, 226),
        TokenKind.Text => light ? new SKColor(160, 60, 30) : new SKColor(226, 150, 116),
        TokenKind.Number => light ? new SKColor(60, 110, 30) : new SKColor(178, 212, 132),
        _ => light ? new SKColor(105, 104, 94) : new SKColor(128, 126, 116),
    };
}
