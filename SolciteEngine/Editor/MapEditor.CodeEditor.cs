using SolciteEngine.Core;
using SolciteEngine.Gui;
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
    }

    private readonly List<CodeDocument> _documents = new();
    private CodeDocument? _activeDocument;    // null: the 3D view is in front
    private float _diskCheck;
    private bool _exitWarned;

    /// <summary>True while a file is in front of the 3D view.</summary>
    private bool CodeMode => _activeDocument != null;

    private static bool IsCodeFile(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(ShaderLibrary.Extension, StringComparison.OrdinalIgnoreCase);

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
        }
        Show(document);
        return true;
    }

    private void Show(CodeDocument? document)
    {
        _activeDocument = document;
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
            File.WriteAllText(document.Path, document.Buffer.Text, new System.Text.UTF8Encoding(document.Bom));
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

    /// <summary>The tab strip above the view: the 3D scene, then the open files.</summary>
    private void DrawCodeTabs(UiRect area)
    {
        var g = G;
        if (g.Begin("CodeTabs", area, WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll))
        {
            var labels = new List<string> { "Scene##view" };
            var icons = new List<IconKind> { IconKind.Scene };
            foreach (var document in _documents)
            {
                labels.Add($"{document.Name}{(document.Buffer.IsModified ? " *" : "")}##{document.Path}");
                icons.Add(document.IsShader ? IconKind.Image : IconKind.Script);
            }
            int selected = _activeDocument == null ? 0 : _documents.IndexOf(_activeDocument) + 1;
            int chosen = g.TabBar("codetabs", labels, selected, icons, flush: true);
            if (chosen != selected) Show(chosen == 0 ? null : _documents[chosen - 1]);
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
            if (g.CodeEditor("code:" + document.Path, document.Buffer, g.AvailableHeight - footer, document.Colors, errors))
                SaveDocument(document);
            if (errors.Count > 0)
            {
                var first = errors.MinBy(e => e.Key);
                g.TextStatus($"Line {first.Key + 1}: {first.Value}" + (errors.Count > 1 ? $"  (+{errors.Count - 1} more)" : ""), true);
            }
            if (close) CloseDocument(document);
        }
        g.End();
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
