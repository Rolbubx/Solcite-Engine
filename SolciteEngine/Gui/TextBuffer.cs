using System.Text;

namespace SolciteEngine.Gui;

/// <summary>A place in a <see cref="TextBuffer"/>: line and column, both from 0.</summary>
public readonly record struct TextPos(int Line, int Column) : IComparable<TextPos>
{
    public int CompareTo(TextPos other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    public static bool operator <(TextPos a, TextPos b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPos a, TextPos b) => a.CompareTo(b) > 0;
}

/// <summary>
/// The text of a code editor: lines, a caret with a selection, and undo. It draws nothing (see <c>Gui.CodeEditor</c>).
/// Lines are split on any line break; <see cref="Text"/> joins them with the break the text came with.
/// </summary>
public sealed class TextBuffer
{
    public const int TabSize = 4;

    private readonly List<string> _lines = new() { "" };
    private string _newline = "\n";

    /// <summary>One replacement: <see cref="Removed"/> at <see cref="Start"/> became <see cref="Inserted"/>.</summary>
    private sealed class Edit
    {
        public TextPos Start;
        public string Removed = "", Inserted = "";
    }

    private sealed class Step
    {
        public readonly List<Edit> Edits = new();
        public TextPos CaretBefore, AnchorBefore, CaretAfter, AnchorAfter;
        public bool Typing;      // consecutive typed characters undo together
        public int Version;      // the version of the text before this step
    }

    private readonly List<Step> _undo = new(), _redo = new();
    private Step? _step;
    private int _nextVersion = 1, _savedVersion;
    private int _wantedColumn = -1;   // the column up/down try to return to (a visual column)

    public TextBuffer(string text = "") => Load(text);

    public IReadOnlyList<string> Lines => _lines;
    public TextPos Caret { get; private set; }
    public TextPos Anchor { get; private set; }

    /// <summary>Changes with every edit (and goes back with undo): a cheap way to know when to re-read the text.</summary>
    public int Version { get; private set; }

    public bool IsModified => Version != _savedVersion;

    public void MarkSaved()
    {
        _savedVersion = Version;
        BreakUndoMerge();
    }

    public string Text => string.Join(_newline, _lines);

    /// <summary>Replaces everything, forgetting the undo steps (a file read from disk). The caret stays where it can.</summary>
    public void Load(string text)
    {
        _newline = text.Contains("\r\n") ? "\r\n" : "\n";
        _lines.Clear();
        _lines.AddRange(Normalize(text).Split('\n'));
        _undo.Clear();
        _redo.Clear();
        Caret = Anchor = Clamp(Caret);
        _wantedColumn = -1;
        Version = _savedVersion = _nextVersion++;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // ---- selection -------------------------------------------------------------------------------

    public bool HasSelection => Caret != Anchor;
    public TextPos SelectionStart => Caret < Anchor ? Caret : Anchor;
    public TextPos SelectionEnd => Caret < Anchor ? Anchor : Caret;
    public string SelectedText => GetRange(SelectionStart, SelectionEnd);

    public TextPos End => new(_lines.Count - 1, _lines[^1].Length);

    public TextPos Clamp(TextPos p)
    {
        int line = Math.Clamp(p.Line, 0, _lines.Count - 1);
        return new TextPos(line, Math.Clamp(p.Column, 0, _lines[line].Length));
    }

    /// <summary>Puts the caret at <paramref name="p"/>; with <paramref name="extend"/> the selection grows to it.</summary>
    public void MoveTo(TextPos p, bool extend = false)
    {
        Caret = Clamp(p);
        if (!extend) Anchor = Caret;
        _wantedColumn = -1;
        BreakUndoMerge();
    }

    public void Select(TextPos anchor, TextPos caret)
    {
        Anchor = Clamp(anchor);
        Caret = Clamp(caret);
        _wantedColumn = -1;
        BreakUndoMerge();
    }

    public void SelectAll() => Select(default, End);

    public void SelectWord(TextPos p)
    {
        p = Clamp(p);
        string line = _lines[p.Line];
        int a = p.Column, b = p.Column;
        while (a > 0 && IsWord(line[a - 1])) a--;
        while (b < line.Length && IsWord(line[b])) b++;
        if (a == b && b < line.Length) b++;
        Select(new TextPos(p.Line, a), new TextPos(p.Line, b));
    }

    private string GetRange(TextPos a, TextPos b)
    {
        if (a.Line == b.Line) return _lines[a.Line].Substring(a.Column, b.Column - a.Column);
        var s = new StringBuilder(_lines[a.Line][a.Column..]);
        for (int i = a.Line + 1; i < b.Line; i++) s.Append('\n').Append(_lines[i]);
        return s.Append('\n').Append(_lines[b.Line], 0, b.Column).ToString();
    }

    // ---- moving ----------------------------------------------------------------------------------

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    public TextPos Left(TextPos p, bool word)
    {
        if (p.Column == 0) return p.Line == 0 ? p : new TextPos(p.Line - 1, _lines[p.Line - 1].Length);
        if (!word) return p with { Column = p.Column - 1 };
        string line = _lines[p.Line];
        int i = p.Column;
        while (i > 0 && !IsWord(line[i - 1])) i--;
        while (i > 0 && IsWord(line[i - 1])) i--;
        return p with { Column = i };
    }

    public TextPos Right(TextPos p, bool word)
    {
        string line = _lines[p.Line];
        if (p.Column >= line.Length) return p.Line == _lines.Count - 1 ? p : new TextPos(p.Line + 1, 0);
        if (!word) return p with { Column = p.Column + 1 };
        int i = p.Column;
        while (i < line.Length && IsWord(line[i])) i++;
        while (i < line.Length && !IsWord(line[i])) i++;
        return p with { Column = i };
    }

    public void MoveLeft(bool word = false, bool extend = false) =>
        MoveTo(!extend && HasSelection && !word ? SelectionStart : Left(Caret, word), extend);

    public void MoveRight(bool word = false, bool extend = false) =>
        MoveTo(!extend && HasSelection && !word ? SelectionEnd : Right(Caret, word), extend);

    /// <summary>Up (negative) or down, keeping to the same visual column across shorter lines.</summary>
    public void MoveLines(int delta, bool extend = false)
    {
        int wanted = _wantedColumn >= 0 ? _wantedColumn : VisualColumn(Caret.Line, Caret.Column);
        int line = Math.Clamp(Caret.Line + delta, 0, _lines.Count - 1);
        MoveTo(new TextPos(line, ColumnAt(line, wanted)), extend);
        _wantedColumn = wanted;
    }

    /// <summary>To the first character of the line, or to column 0 if already there.</summary>
    public void Home(bool extend = false)
    {
        int indent = IndentOf(_lines[Caret.Line]).Length;
        MoveTo(Caret with { Column = Caret.Column == indent ? 0 : indent }, extend);
    }

    public void LineEnd(bool extend = false) => MoveTo(Caret with { Column = _lines[Caret.Line].Length }, extend);

    /// <summary>The column on screen of a character index: a tab reaches the next multiple of <see cref="TabSize"/>.</summary>
    public int VisualColumn(int line, int column)
    {
        int visual = 0;
        string s = _lines[line];
        for (int i = 0; i < column && i < s.Length; i++) visual += s[i] == '\t' ? TabSize - visual % TabSize : 1;
        return visual;
    }

    /// <summary>The character index closest to a column on screen.</summary>
    public int ColumnAt(int line, int visualColumn)
    {
        int visual = 0;
        string s = _lines[line];
        for (int i = 0; i < s.Length; i++)
        {
            int width = s[i] == '\t' ? TabSize - visual % TabSize : 1;
            if (visualColumn < visual + (width + 1) / 2) return i;
            visual += width;
        }
        return s.Length;
    }

    // ---- editing ---------------------------------------------------------------------------------

    /// <summary>Every change goes through here, so that undo sees all of them. Returns the end of what was inserted.</summary>
    private TextPos Replace(TextPos start, TextPos end, string text)
    {
        var edit = new Edit { Start = start, Removed = GetRange(start, end), Inserted = text };
        _step!.Edits.Add(edit);
        return Apply(start, end, text);
    }

    private TextPos Apply(TextPos start, TextPos end, string text)
    {
        string head = _lines[start.Line][..start.Column], tail = _lines[end.Line][end.Column..];
        var parts = text.Split('\n');
        _lines.RemoveRange(start.Line, end.Line - start.Line + 1);
        var caret = new TextPos(start.Line + parts.Length - 1, (parts.Length == 1 ? head.Length : 0) + parts[^1].Length);
        parts[0] = head + parts[0];
        parts[^1] += tail;
        _lines.InsertRange(start.Line, parts);
        return caret;
    }

    private static TextPos EndOf(TextPos start, string text)
    {
        int lines = 0, last = -1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') { lines++; last = i; }
        return lines == 0 ? start with { Column = start.Column + text.Length } : new TextPos(start.Line + lines, text.Length - last - 1);
    }

    /// <summary>Runs <paramref name="change"/> as one undo step.</summary>
    private void Do(Action change, bool typing = false)
    {
        var step = new Step { CaretBefore = Caret, AnchorBefore = Anchor, Typing = typing, Version = Version };
        _step = step;
        change();
        _step = null;
        _wantedColumn = -1;
        if (step.Edits.Count == 0) return;

        step.CaretAfter = Caret;
        step.AnchorAfter = Anchor;
        _redo.Clear();
        Version = _nextVersion++;

        if (typing && _undo.Count > 0 && _undo[^1] is { Typing: true } last && last.CaretAfter == step.CaretBefore)
        {
            last.Edits.AddRange(step.Edits);
            last.CaretAfter = step.CaretAfter;
            last.AnchorAfter = step.AnchorAfter;
        }
        else _undo.Add(step);
    }

    private void BreakUndoMerge()
    {
        if (_undo.Count > 0) _undo[^1].Typing = false;
    }

    /// <summary>Replaces the selection with <paramref name="text"/>.</summary>
    public void Insert(string text) => Do(() => InsertCore(Normalize(text)));

    private void InsertCore(string text) => Caret = Anchor = Replace(SelectionStart, SelectionEnd, text);

    /// <summary>A typed character. A closing brace on an empty line moves back one level.</summary>
    public void Type(string text)
    {
        Do(() =>
        {
            if (text == "}" && !HasSelection)
            {
                string line = _lines[Caret.Line];
                if (Caret.Column > 0 && line[..Caret.Column].All(char.IsWhiteSpace))
                {
                    int remove = line[Caret.Column - 1] == '\t' ? 1 : Math.Min(Caret.Column, (Caret.Column - 1) % TabSize + 1);
                    Caret = Anchor = Replace(Caret with { Column = Caret.Column - remove }, Caret, "");
                }
            }
            InsertCore(Normalize(text));
        }, typing: text.Length == 1 && !HasSelection);
    }

    public void Backspace(bool word = false) => Do(() =>
    {
        if (HasSelection) { InsertCore(""); return; }
        var from = Left(Caret, word);
        // inside the indentation, go back a whole level
        string line = _lines[Caret.Line];
        if (!word && Caret.Column > 1 && line[..Caret.Column].All(c => c == ' '))
            from = Caret with { Column = (Caret.Column - 1) / TabSize * TabSize };
        Caret = Anchor = Replace(from, Caret, "");
    });

    public void Delete(bool word = false) => Do(() =>
    {
        if (HasSelection) InsertCore("");
        else Caret = Anchor = Replace(Caret, Right(Caret, word), "");
    });

    private static string IndentOf(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        return line[..i];
    }

    /// <summary>Enter: keeps the indentation, one more level after an opening brace.</summary>
    public void NewLine() => Do(() =>
    {
        if (HasSelection) InsertCore("");
        string line = _lines[Caret.Line];
        string before = line[..Caret.Column], after = line[Caret.Column..];
        string indent = IndentOf(before);
        bool opens = before.TrimEnd().EndsWith('{');
        InsertCore("\n" + indent + (opens ? new string(' ', TabSize) : ""));
        if (opens && after.TrimStart().StartsWith('}'))
        {
            var inside = Caret;
            InsertCore("\n" + indent);
            Caret = Anchor = inside;
        }
    });

    /// <summary>The lines the selection touches (a selection ending at column 0 does not touch that line).</summary>
    private (int first, int last) SelectedLines()
    {
        int first = SelectionStart.Line, last = SelectionEnd.Line;
        if (last > first && SelectionEnd.Column == 0) last--;
        return (first, last);
    }

    /// <summary>Changes the start of each selected line, keeping the selection on the same text.</summary>
    private void EditLineStarts(Func<string, (int at, int remove, string add)> change)
    {
        Do(() =>
        {
            var (first, last) = SelectedLines();
            var caret = Caret;
            var anchor = Anchor;
            for (int i = first; i <= last; i++)
            {
                var (at, remove, add) = change(_lines[i]);
                if (remove == 0 && add.Length == 0) continue;
                Replace(new TextPos(i, at), new TextPos(i, at + remove), add);
                caret = Shift(caret, i, at, remove, add.Length);
                anchor = Shift(anchor, i, at, remove, add.Length);
            }
            Caret = Clamp(caret);
            Anchor = Clamp(anchor);
        });

        static TextPos Shift(TextPos p, int line, int at, int remove, int added) =>
            p.Line != line || p.Column < at || (p.Column == at && remove == 0 && p.Column == 0) ? p
            : p with { Column = Math.Max(at, p.Column - remove) + added };
    }

    /// <summary>Tab: indents the selected lines, or inserts spaces up to the next tab stop.</summary>
    public void Indent()
    {
        if (SelectionStart.Line == SelectionEnd.Line)
            Insert(new string(' ', TabSize - VisualColumn(SelectionStart.Line, SelectionStart.Column) % TabSize));
        else
            EditLineStarts(line => (0, 0, line.Length == 0 ? "" : new string(' ', TabSize)));
    }

    public void Outdent() => EditLineStarts(line =>
    {
        if (line.StartsWith('\t')) return (0, 1, "");
        int spaces = 0;
        while (spaces < TabSize && spaces < line.Length && line[spaces] == ' ') spaces++;
        return (0, spaces, "");
    });

    /// <summary>Comments the selected lines with //, or uncomments them if they all are.</summary>
    public void ToggleComment()
    {
        var (first, last) = SelectedLines();
        var used = _lines.GetRange(first, last - first + 1).Where(l => l.Trim().Length > 0).ToList();
        if (used.Count == 0) return;
        if (used.All(l => l.TrimStart().StartsWith("//")))
            EditLineStarts(line =>
            {
                int at = IndentOf(line).Length;
                return !line.AsSpan(at).StartsWith("//") ? (0, 0, "") : (at, line.AsSpan(at).StartsWith("// ") ? 3 : 2, "");
            });
        else
        {
            int column = used.Min(l => IndentOf(l).Length);
            EditLineStarts(line => line.Trim().Length == 0 ? (0, 0, "") : (column, 0, "// "));
        }
    }

    // ---- undo ------------------------------------------------------------------------------------

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        for (int i = step.Edits.Count - 1; i >= 0; i--)
        {
            var e = step.Edits[i];
            Apply(e.Start, EndOf(e.Start, e.Inserted), e.Removed);
        }
        Caret = step.CaretBefore;
        Anchor = step.AnchorBefore;
        step.Typing = false;
        int after = Version;
        Version = step.Version;
        step.Version = after;
        _redo.Add(step);
        _wantedColumn = -1;
        BreakUndoMerge();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var e in step.Edits) Apply(e.Start, EndOf(e.Start, e.Removed), e.Inserted);
        Caret = step.CaretAfter;
        Anchor = step.AnchorAfter;
        int before = Version;
        Version = step.Version;
        step.Version = before;
        _undo.Add(step);
        _wantedColumn = -1;
        return true;
    }
}
