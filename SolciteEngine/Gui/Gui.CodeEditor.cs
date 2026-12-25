using OpenTK.Windowing.GraphicsLibraryFramework;
using SkiaSharp;

namespace SolciteEngine.Gui;

/// <summary>A coloured stretch of one line of code.</summary>
public readonly record struct CodeSpan(int Start, int Length, SKColor Color);

/// <summary>
/// The suggestion list of a code editor. The caller fills <see cref="Items"/>; the editor draws them under the word at
/// <see cref="Start"/>, moves through them with the keys and reports below what happened this frame.
/// </summary>
public sealed class CompletionPopup
{
    public IReadOnlyList<string> Items = Array.Empty<string>();
    public TextPos Start;
    public int Selected;
    public string? Detail;       // a line about the selected item
    public bool Soft;            // Enter starts a new line instead of taking the item (Tab still takes it)

    public char? Typed;          // the last character typed
    public bool Asked;           // Ctrl+Space
    public bool Dismissed;       // Escape, or a click elsewhere
    public int Accepted = -1;    // the item chosen: the caller puts it in the text

    public bool IsOpen => Items.Count > 0;

    public void Close()
    {
        Items = Array.Empty<string>();
        Selected = 0;
        Detail = null;
    }
}

public sealed partial class Gui
{
    private const float CodeLineHeight = 18f;
    private const float CodeFontSize = 13f;

    private sealed class CodeView
    {
        public float ScrollX, ScrollY;
        public TextPos Caret = new(-1, -1);   // the caret last drawn: the view follows it only when it moves
        public int Version = -1;
        public float Height;
        public float LongestLine;
        public bool Selecting;
        public UiRect Popup;      // where the suggestion list was drawn last, empty when it was not
        public int PopupFirst;    // its first item shown
    }

    private readonly Dictionary<int, CodeView> _codeViews = new();

    /// <summary>The fixed-width fonts of the code editor, or null to use <see cref="Fonts"/>.</summary>
    public UiFonts? MonoFonts { get; set; }

    /// <summary>
    /// The letter printed on a key, for shortcuts: <see cref="Keys"/> are places on a US keyboard, so on AZERTY the key
    /// that types Z is <see cref="Keys.W"/>.
    /// </summary>
    private static string KeyLetter(Keys key) =>
        GLFW.GetKeyName(key, GLFW.GetKeyScancode(key))?.ToUpperInvariant() ?? key.ToString();

    /// <summary>Gives the keyboard to the code editor <paramref name="id"/> (a file just opened).</summary>
    public void FocusCodeEditor(string id) => _codeFocusRequest = id;

    private string? _codeFocusRequest;

    /// <summary>
    /// A multi-line code editor filling <paramref name="height"/>. <paramref name="colors"/> has the coloured spans of
    /// each line, <paramref name="errorLines"/> the lines (from 0) to mark with their message. Returns true when the
    /// user pressed Ctrl+S in it.
    /// </summary>
    public bool CodeEditor(string name, TextBuffer buffer, float height, IReadOnlyList<IReadOnlyList<CodeSpan>>? colors = null,
        IReadOnlyDictionary<int, string>? errorLines = null, CompletionPopup? popup = null)
    {
        if (popup != null)
        {
            popup.Typed = null;
            popup.Asked = popup.Dismissed = false;
            popup.Accepted = -1;
        }
        var rect = AllocItem(0f, height);
        int id = GetId(name);
        if (!_codeViews.TryGetValue(id, out var view)) _codeViews[id] = view = new CodeView();

        var fonts = MonoFonts ?? Fonts;
        var font = fonts.Get(CodeFontSize);
        float charWidth = font.MeasureText("0");
        float gutter = charWidth * Math.Max(3, buffer.Lines.Count.ToString().Length) + 22f;
        var area = new UiRect(rect.X + gutter, rect.Y, rect.Width - gutter, rect.Height);
        // a file longer than the view scrolls until its last line reaches the top
        float maxY = buffer.Lines.Count * CodeLineHeight > area.Height ? (buffer.Lines.Count - 1) * CodeLineHeight : 0f;

        if (view.Version != buffer.Version)
        {
            view.Version = buffer.Version;
            int longest = 0;
            for (int i = 0; i < buffer.Lines.Count; i++) longest = Math.Max(longest, buffer.VisualColumn(i, buffer.Lines[i].Length));
            view.LongestLine = longest * charWidth;
        }
        float maxX = MathF.Max(0f, view.LongestLine - area.Width + 40f);

        bool hovered = IsHovered(rect) && (_activeId == 0 || _activeId == id);
        var scrollTrack = new UiRect(rect.Right - 12f, rect.Y, 12f, rect.Height);
        float thumbHeight = MathF.Max(24f, rect.Height * rect.Height / (maxY + rect.Height));
        int barId = HashCode.Combine(id, "bar");

        // ---- mouse -------------------------------------------------------------------------------
        // the suggestion list lies over the text: the mouse is its own while over it
        bool overPopup = popup is { IsOpen: true } && hovered && view.Popup.Contains(Input.MousePosition);
        bool overBar = hovered && !overPopup && maxY > 0f && scrollTrack.Contains(Input.MousePosition);
        if (hovered && !overBar && !overPopup) Cursor = CursorShape.IBeam;

        TextPos PositionAt(Vector2 mouse)
        {
            int line = Math.Clamp((int)MathF.Floor((mouse.Y - rect.Y + view.ScrollY) / CodeLineHeight), 0, buffer.Lines.Count - 1);
            int visual = Math.Max(0, (int)MathF.Round((mouse.X - area.X - 6f + view.ScrollX) / charWidth));
            return new TextPos(line, buffer.ColumnAt(line, visual));
        }

        if (overPopup)
        {
            if (Input.MousePressed[0])
            {
                int item = view.PopupFirst + (int)((Input.MousePosition.Y - view.Popup.Y) / CodeLineHeight);
                if (item < popup!.Items.Count) popup.Accepted = item;
                _focusId = id;
            }
            if (Input.Wheel != 0f && !_wheelConsumed)
            {
                popup!.Selected = Math.Clamp(popup.Selected - Math.Sign(Input.Wheel), 0, popup.Items.Count - 1);
                _wheelConsumed = true;
            }
        }
        else if (hovered && Input.MousePressed[0])
        {
            if (popup != null) popup.Dismissed = true;
            _focusId = id;
            if (overBar) _activeId = barId;
            else
            {
                _activeId = id;
                var at = PositionAt(Input.MousePosition);
                view.Selecting = false;
                if (Input.MouseDoubleClicked[0]) buffer.SelectWord(at);
                else if (Input.MousePosition.X < area.X) buffer.Select(new TextPos(at.Line, 0), new TextPos(at.Line + 1, 0));
                else
                {
                    buffer.MoveTo(at, extend: Input.Shift);
                    view.Selecting = true;
                }
            }
        }
        else if (!hovered && Input.MousePressed[0] && _focusId == id) _focusId = 0;

        if (_activeId == id)
        {
            if (!Input.MouseDown[0]) _activeId = 0;
            else if (view.Selecting && !Input.MousePressed[0])
            {
                var at = PositionAt(Input.MousePosition);
                if (at != buffer.Caret) buffer.MoveTo(at, extend: true);
            }
        }
        if (_activeId == barId)
        {
            if (!Input.MouseDown[0]) _activeId = 0;
            else
            {
                float t = (Input.MousePosition.Y - rect.Y - thumbHeight * 0.5f) / MathF.Max(1f, rect.Height - thumbHeight);
                view.ScrollY = Math.Clamp(t, 0f, 1f) * maxY;
            }
        }
        if (hovered && Input.Wheel != 0f && !_wheelConsumed)
        {
            if (Input.Shift) view.ScrollX -= Input.Wheel * 48f;
            else view.ScrollY -= Input.Wheel * CodeLineHeight * 3f;
            _wheelConsumed = true;
        }

        // after the mouse: the click that opens a file lands outside this editor
        if (_codeFocusRequest == name)
        {
            _codeFocusRequest = null;
            _focusId = id;
            _caretBlinkStart = Time;
        }

        // ---- keyboard ----------------------------------------------------------------------------
        bool focused = _focusId == id;
        bool save = false;
        if (focused)
        {
            _focusDrawnFrame = Frame;
            int page = Math.Max(1, (int)(area.Height / CodeLineHeight) - 1);
            foreach (var key in Input.KeyPresses)
            {
                // AltGr arrives as Ctrl+Alt: it types { [ @ on many keyboards and must not be a shortcut
                bool ctrl = key.Ctrl && !key.Alt, shift = key.Shift;
                if (popup is { IsOpen: true } && !ctrl && popup.Accepted < 0)
                {
                    int count = popup.Items.Count;
                    bool used = true;
                    switch (key.Key)
                    {
                        case Keys.Up: popup.Selected = (popup.Selected + count - 1) % count; break;
                        case Keys.Down: popup.Selected = (popup.Selected + 1) % count; break;
                        case Keys.Escape: popup.Dismissed = true; popup.Close(); break;
                        case Keys.Tab when !shift: popup.Accepted = popup.Selected; break;
                        case Keys.Enter or Keys.KeyPadEnter when !popup.Soft && !IsTypedInFull(buffer, popup):
                            popup.Accepted = popup.Selected;
                            break;
                        default: used = false; break;
                    }
                    if (used) continue;
                }
                if (ctrl && key.Key == Keys.Space && popup != null) popup.Asked = true;
                if (ctrl)
                {
                    switch (KeyLetter(key.Key))
                    {
                        case "S": save = true; break;
                        case "Z": if (shift) buffer.Redo(); else buffer.Undo(); break;
                        case "Y": buffer.Redo(); break;
                        case "A": buffer.SelectAll(); break;
                        case "C": CopyCode(buffer, cut: false); break;
                        case "X": CopyCode(buffer, cut: true); break;
                        case "V": if (Input.GetClipboard != null) buffer.Insert(Input.GetClipboard()); break;
                        case "/" or ":": buffer.ToggleComment(); break;   // ":" is that key on AZERTY
                    }
                }
                switch (key.Key)
                {
                    case Keys.Left: buffer.MoveLeft(ctrl, shift); break;
                    case Keys.Right: buffer.MoveRight(ctrl, shift); break;
                    case Keys.Up: buffer.MoveLines(-1, shift); break;
                    case Keys.Down: buffer.MoveLines(1, shift); break;
                    case Keys.PageUp: buffer.MoveLines(-page, shift); break;
                    case Keys.PageDown: buffer.MoveLines(page, shift); break;
                    case Keys.Home: if (ctrl) buffer.MoveTo(default, shift); else buffer.Home(shift); break;
                    case Keys.End: if (ctrl) buffer.MoveTo(buffer.End, shift); else buffer.LineEnd(shift); break;
                    case Keys.Backspace: buffer.Backspace(ctrl); break;
                    case Keys.Delete: buffer.Delete(ctrl); break;
                    case Keys.Enter or Keys.KeyPadEnter: buffer.NewLine(); break;
                    case Keys.Tab: if (shift) buffer.Outdent(); else buffer.Indent(); break;
                    case Keys.Escape: _focusId = 0; break;
                }
                _caretBlinkStart = Time;
            }
            if (Input.Typed.Length > 0 && (!Input.Ctrl || Input.Alt))
            {
                foreach (var rune in Input.Typed.ToString().EnumerateRunes()) buffer.Type(rune.ToString());
                if (popup != null) popup.Typed = Input.Typed[Input.Typed.Length - 1];
                _caretBlinkStart = Time;
            }
        }

        // ---- keep the caret in view when it moves ------------------------------------------------
        // (or when the view gets shorter, e.g. when the error line appears under it)
        if (view.Caret != buffer.Caret || area.Height < view.Height)
        {
            view.Caret = buffer.Caret;
            float top = buffer.Caret.Line * CodeLineHeight;
            float left = buffer.VisualColumn(buffer.Caret.Line, buffer.Caret.Column) * charWidth;
            if (top < view.ScrollY) view.ScrollY = top;
            if (top + CodeLineHeight > view.ScrollY + area.Height) view.ScrollY = top + CodeLineHeight - area.Height;
            if (left < view.ScrollX) view.ScrollX = MathF.Max(0f, left - charWidth * 8f);
            if (left > view.ScrollX + area.Width - 30f) view.ScrollX = left - area.Width + 60f;
        }
        view.Height = area.Height;
        // typing may have changed the number of lines; a short file still follows the caret past its edge
        maxY = buffer.Lines.Count * CodeLineHeight > area.Height ? (buffer.Lines.Count - 1) * CodeLineHeight : 0f;
        view.ScrollX = Math.Clamp(view.ScrollX, 0f, MathF.Max(maxX, view.ScrollX));
        view.ScrollY = Math.Clamp(view.ScrollY, 0f, maxY);

        // ---- drawing -----------------------------------------------------------------------------
        var canvas = Canvas;
        canvas.Save();
        canvas.ClipRect(rect.ToSk());
        FillRect(canvas, rect, 0f, Theme.Frame);

        int first = (int)(view.ScrollY / CodeLineHeight);
        int last = Math.Min(buffer.Lines.Count - 1, (int)((view.ScrollY + area.Height) / CodeLineHeight));
        var previous = UseFonts(fonts);

        for (int i = first; i <= last; i++)
        {
            float y = rect.Y + i * CodeLineHeight - view.ScrollY;
            bool error = errorLines != null && errorLines.ContainsKey(i);
            if (i == buffer.Caret.Line && !buffer.HasSelection)
                FillRect(canvas, new UiRect(rect.X, y, rect.Width, CodeLineHeight), 0f, Theme.Hover);
            if (error) FillRect(canvas, new UiRect(rect.X, y, gutter - 6f, CodeLineHeight), 0f, WithAlpha(Theme.Danger, 90));
            DrawText(canvas, (i + 1).ToString(), new UiRect(rect.X, y, gutter - 12f, CodeLineHeight),
                i == buffer.Caret.Line ? Theme.Text : Theme.TextDisabled, TextAlign.Right, CodeFontSize, elide: false);
        }

        canvas.Save();
        canvas.ClipRect(area.ToSk());
        float x0 = area.X + 6f - view.ScrollX;
        for (int i = first; i <= last; i++)
        {
            float y = rect.Y + i * CodeLineHeight - view.ScrollY;
            string line = buffer.Lines[i];
            float X(int column) => x0 + buffer.VisualColumn(i, column) * charWidth;

            var (from, to) = (buffer.SelectionStart, buffer.SelectionEnd);
            if (buffer.HasSelection && i >= from.Line && i <= to.Line)
            {
                float a = X(i == from.Line ? from.Column : 0);
                float b = i == to.Line ? X(to.Column) : X(line.Length) + charWidth * 0.6f;
                if (b > a) FillRect(canvas, new UiRect(a, y, b - a, CodeLineHeight), 0f, Theme.Selection);
            }

            var spans = colors != null && i < colors.Count ? colors[i] : null;
            void Run(int start, int end, SKColor color)
            {
                // tabs are drawn as space, so a run is cut at each of them
                while (start < end)
                {
                    int tab = line.IndexOf('\t', start, end - start);
                    int stop = tab < 0 ? end : tab;
                    if (stop > start)
                        DrawText(canvas, line[start..stop], new UiRect(X(start), y, 100000f, CodeLineHeight), color, TextAlign.Left, CodeFontSize, elide: false);
                    start = stop + 1;
                }
            }
            int done = 0;
            if (spans != null)
                foreach (var span in spans)
                {
                    int start = Math.Clamp(span.Start, done, line.Length), end = Math.Clamp(span.Start + span.Length, start, line.Length);
                    Run(done, start, Theme.Text);
                    Run(start, end, span.Color);
                    done = end;
                }
            Run(done, line.Length, Theme.Text);

            if (errorLines != null && errorLines.TryGetValue(i, out var message))
            {
                _paint.Style = SKPaintStyle.Stroke;
                _paint.StrokeWidth = 1f;
                _paint.Color = Theme.Danger;
                float a = X(line.Length - line.TrimStart().Length), b = MathF.Max(a + charWidth * 2f, X(line.Length));
                for (float x = a; x < b; x += 4f)
                {
                    canvas.DrawLine(x, y + CodeLineHeight - 1f, x + 2f, y + CodeLineHeight - 3f, _paint);
                    canvas.DrawLine(x + 2f, y + CodeLineHeight - 3f, x + 4f, y + CodeLineHeight - 1f, _paint);
                }
                DrawText(canvas, message, new UiRect(b + charWidth * 3f, y, 100000f, CodeLineHeight), Theme.Danger,
                    TextAlign.Left, CodeFontSize, elide: false);
            }
        }

        if (focused && (int)((Time - _caretBlinkStart) * 2f) % 2 == 0)
        {
            float x = x0 + buffer.VisualColumn(buffer.Caret.Line, buffer.Caret.Column) * charWidth;
            float y = rect.Y + buffer.Caret.Line * CodeLineHeight - view.ScrollY;
            FillRect(canvas, new UiRect(x, y + 1f, 1.5f, CodeLineHeight - 2f), 0f, Theme.Text);
        }
        canvas.Restore();

        view.Popup = default;
        if (focused && popup is { IsOpen: true })
        {
            float x = x0 + buffer.VisualColumn(popup.Start.Line, popup.Start.Column) * charWidth - 6f;
            float y = rect.Y + popup.Start.Line * CodeLineHeight - view.ScrollY;
            DrawCompletion(canvas, rect, popup, view, x, y, charWidth);
        }
        UseFonts(previous);

        if (maxY > 0f)
        {
            float total = maxY + rect.Height;
            float thumb = MathF.Max(24f, rect.Height * rect.Height / total);
            FillRect(canvas, new UiRect(rect.Right - Theme.ScrollbarWidth - 3f, rect.Y + (rect.Height - thumb) * view.ScrollY / maxY,
                Theme.ScrollbarWidth, thumb), Theme.Rounding, Theme.ScrollThumb);
        }
        canvas.Restore();
        return save;
    }

    /// <summary>True when the text already says the selected item: Enter is then just Enter.</summary>
    private static bool IsTypedInFull(TextBuffer buffer, CompletionPopup popup)
    {
        if (popup.Selected >= popup.Items.Count || popup.Start.Line != buffer.Caret.Line || popup.Start.Column > buffer.Caret.Column) return false;
        string typed = buffer.Lines[buffer.Caret.Line][popup.Start.Column..buffer.Caret.Column], item = popup.Items[popup.Selected];
        return item == typed || item == typed + "<>";   // a generic type is listed as List<>
    }

    private void DrawCompletion(UiRecorder canvas, UiRect editor, CompletionPopup popup, CodeView view, float x, float lineY, float charWidth)
    {
        const int Rows = 8;
        int count = popup.Items.Count, rows = Math.Min(Rows, count);
        popup.Selected = Math.Clamp(popup.Selected, 0, count - 1);
        view.PopupFirst = Math.Clamp(view.PopupFirst, Math.Max(0, popup.Selected - rows + 1), Math.Min(popup.Selected, count - rows));

        int longest = 0;
        foreach (var item in popup.Items) longest = Math.Max(longest, item.Length);
        float width = MathF.Min(editor.Width - 8f, MathF.Max(220f, longest * charWidth + 24f));
        float height = rows * CodeLineHeight;
        // under the line, or above it when there is no room
        float y = lineY + CodeLineHeight + height <= editor.Bottom ? lineY + CodeLineHeight : MathF.Max(editor.Y, lineY - height);
        x = Math.Clamp(x, editor.X + 4f, MathF.Max(editor.X + 4f, editor.Right - width - 4f));
        var list = new UiRect(x, y, width, height);
        view.Popup = list;

        FillRect(canvas, list, Theme.Rounding, Theme.Window);
        for (int row = 0; row < rows; row++)
        {
            int i = view.PopupFirst + row;
            var line = new UiRect(list.X, list.Y + row * CodeLineHeight, list.Width, CodeLineHeight);
            if (i == popup.Selected) FillRect(canvas, line, 0f, Theme.Selection);
            DrawText(canvas, popup.Items[i], line.Deflate(8f, 0f), Theme.Text, TextAlign.Left, CodeFontSize);
        }
        if (count > rows)
        {
            float thumb = MathF.Max(12f, height * rows / count);
            FillRect(canvas, new UiRect(list.Right - 4f, list.Y + (height - thumb) * view.PopupFirst / (count - rows), 3f, thumb), 1f, Theme.ScrollThumb);
        }
        StrokeRect(canvas, list, Theme.Rounding, Theme.Border);

        if (popup.Detail is { } detail)
        {
            var about = new UiRect(editor.X, editor.Bottom - CodeLineHeight - 2f, editor.Width, CodeLineHeight + 2f);
            // out of the way of the list
            if (list.Bottom > about.Y) about = new UiRect(editor.X, editor.Y, editor.Width, CodeLineHeight + 2f);
            FillRect(canvas, about, 0f, Theme.Window);
            DrawText(canvas, detail, about.Deflate(8f, 0f), Theme.TextDim, TextAlign.Left, CodeFontSize);
        }
    }

    private void CopyCode(TextBuffer buffer, bool cut)
    {
        if (Input.SetClipboard == null) return;
        // with nothing selected, the whole line
        if (!buffer.HasSelection)
        {
            int line = buffer.Caret.Line;
            buffer.Select(new TextPos(line, 0), line < buffer.Lines.Count - 1 ? new TextPos(line + 1, 0) : new TextPos(line, buffer.Lines[line].Length));
        }
        Input.SetClipboard(buffer.SelectedText);
        if (cut) buffer.Delete();
    }
}
