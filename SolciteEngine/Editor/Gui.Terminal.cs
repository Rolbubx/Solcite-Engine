using OpenTK.Windowing.GraphicsLibraryFramework;
using SkiaSharp;
using SolciteEngine.Editor;

namespace SolciteEngine.Gui;

// The terminal widget of the Agents tab. It lives in Editor/ because games ship without the terminal libraries.
public sealed partial class Gui
{
    private const float TerminalLineHeight = 17f, TerminalPadding = 6f;
    private static readonly SKColor TerminalBack = new(0x16, 0x17, 0x1b), TerminalText = new(0xd6, 0xd8, 0xde);

    private readonly Dictionary<int, SKFont?> _fallbackFonts = new();
    private (int Line, int Column) _terminalFrom, _terminalTo;   // the selection, in lines of the whole history
    private bool _terminalSelecting;
    private string? _terminalFocusRequest;

    /// <summary>Gives the keyboard to the terminal <paramref name="id"/> (its tab was just opened).</summary>
    public void FocusTerminal(string id) => _terminalFocusRequest = id;

    public void Terminal(string name, AgentTerminal session, float height)
    {
        var rect = AllocItem(0f, height);
        int id = GetId(name);
        var fonts = MonoFonts ?? Fonts;
        var font = fonts.Get(CodeFontSize);
        float cell = font.MeasureText("0");
        var screen = session.Screen;
        session.Resize(Math.Max(20, (int)((rect.Width - TerminalPadding * 2f) / cell)),
                       Math.Max(4, (int)((rect.Height - TerminalPadding * 2f) / TerminalLineHeight)));
        var buffer = screen.Buffer;
        float x0 = rect.X + TerminalPadding, y0 = rect.Y + TerminalPadding;

        // ---- mouse -------------------------------------------------------------------------------
        bool hovered = IsHovered(rect) && (_activeId == 0 || _activeId == id);
        if (hovered) Cursor = CursorShape.IBeam;

        (int Line, int Column) CellAt() => (
            buffer.ViewportY + Math.Clamp((int)((Input.MousePosition.Y - y0) / TerminalLineHeight), 0, screen.Rows - 1),
            Math.Clamp((int)MathF.Round((Input.MousePosition.X - x0) / cell), 0, screen.Cols));

        if (hovered && Input.MousePressed[0])
        {
            _focusId = id;
            _activeId = id;
            _terminalFrom = _terminalTo = CellAt();
            _terminalSelecting = true;
        }
        else if (!hovered && Input.MousePressed[0] && _focusId == id) _focusId = 0;
        if (_terminalSelecting)
        {
            if (!Input.MouseDown[0]) { _terminalSelecting = false; if (_activeId == id) _activeId = 0; }
            else _terminalTo = CellAt();
        }
        if (hovered && Input.Wheel != 0f && !_wheelConsumed)
        {
            int lines = Math.Sign(Input.Wheel) * 3;
            // full-screen programs have no history: the wheel moves in them with the arrow keys
            if (buffer.IsAlternateBuffer)
                for (int i = 0; i < 3; i++)
                    session.Write(AgentTerminal.Encode(lines > 0 ? Keys.Up : Keys.Down, "", false, false, false, screen.ApplicationCursor)!);
            else screen.ScrollLines(-lines, false);
            _wheelConsumed = true;
        }
        if (_terminalFocusRequest == name)
        {
            _terminalFocusRequest = null;
            _focusId = id;
        }

        // ---- keyboard ----------------------------------------------------------------------------
        var (from, to) = _terminalFrom.CompareTo(_terminalTo) <= 0 ? (_terminalFrom, _terminalTo) : (_terminalTo, _terminalFrom);
        bool selection = from != to;
        bool focused = _focusId == id;
        if (focused)
        {
            _focusDrawnFrame = Frame;
            bool typed = false;
            // AltGr arrives as Ctrl+Alt and types characters; Alt alone is sent as a shortcut (except on a Mac)
            if (Input.Typed.Length > 0 && (Input.Ctrl ? Input.Alt : !Input.Alt || OperatingSystem.IsMacOS()))
            {
                session.Write(Input.Typed.ToString());
                typed = true;
            }
            foreach (var key in Input.KeyPresses)
            {
                string letter = key.Ctrl || key.Alt ? KeyLetter(key.Key) : "";
                bool ctrl = key.Ctrl && !key.Alt;
                if (ctrl && letter == "C" && selection)
                {
                    Input.SetClipboard?.Invoke(SelectedTerminalText(buffer, screen.Cols, from, to));
                    _terminalTo = _terminalFrom;
                    selection = false;
                }
                else if (ctrl && letter == "V")
                {
                    if (Input.GetClipboard != null) session.Paste(Input.GetClipboard());
                    typed = true;
                }
                else if (AgentTerminal.Encode(key.Key, letter, key.Ctrl, key.Shift, key.Alt, screen.ApplicationCursor) is { } sent)
                {
                    session.Write(sent);
                    typed = true;
                }
            }
            if (typed)
            {
                screen.ScrollLines(int.MaxValue / 2, false);   // back to where the typing goes
                _terminalTo = _terminalFrom;
                selection = false;
            }
        }

        // ---- drawing -----------------------------------------------------------------------------
        var canvas = Canvas;
        canvas.Save();
        canvas.ClipRect(rect.ToSk());
        FillRect(canvas, rect, 0f, TerminalBack);
        var palette = screen.Palette;
        SKColor Colour(int index, SKColor otherwise) =>
            index >= 0 && index < palette.Length ? new SKColor(palette[index].Red, palette[index].Green, palette[index].Blue) : otherwise;

        float baseline = (TerminalLineHeight - font.Metrics.Ascent - font.Metrics.Descent) * 0.5f;
        using var text = new SKPaint { IsAntialias = true };
        var run = new System.Text.StringBuilder();
        for (int row = 0; row < screen.Rows; row++)
        {
            float y = y0 + row * TerminalLineHeight;
            int line = buffer.ViewportY + row, runStart = 0;
            SKColor runColour = TerminalText;
            void Flush()
            {
                if (run.Length == 0) return;
                text.Color = runColour;
                canvas.DrawText(run.ToString(), x0 + runStart * cell, y + baseline, run.Length * cell, font, text);
                run.Clear();
            }

            for (int column = 0; column < screen.Cols; column++)
            {
                var at = buffer.GetCell(column, row);
                int flags = at.Attribute >> 18;   // 1 bold, 2 underline, 8 inverse, 16 invisible, 32 dim
                if (at.Text == WideCharacterPadding.Filler) { Flush(); continue; }   // drawn with the emoji before it
                bool emoji = column + 1 < screen.Cols && buffer.GetCell(column + 1, row).Text == WideCharacterPadding.Filler;
                int width = emoji ? 2 : Math.Max(1, at.Width);
                var fore = Colour(at.ForegroundColorIndex, TerminalText);
                var back = Colour(at.BackgroundColorIndex, TerminalBack);
                if ((flags & 8) != 0) (fore, back) = (back, fore);
                if ((flags & 32) != 0) fore = fore.WithAlpha(150);

                bool selected = selection && (line, column).CompareTo(from) >= 0 && (line, column).CompareTo(to) < 0;
                if (selected) FillRect(canvas, new UiRect(x0 + column * cell, y, emoji ? cell * 2f : cell, TerminalLineHeight), 0f, Theme.Selection);
                else if (back != TerminalBack) FillRect(canvas, new UiRect(x0 + column * cell, y, cell * width + 0.5f, TerminalLineHeight), 0f, back);
                if ((flags & 2) != 0) FillRect(canvas, new UiRect(x0 + column * cell, y + TerminalLineHeight - 2f, cell, 1f), 0f, fore);

                string glyph = at.Code == 0 || (flags & 16) != 0 ? " " : at.Text;
                // Plain ASCII is drawn in runs; anything else alone in its cell, so that it can't shift the columns
                if (glyph.Length == 1 && glyph[0] < 128)
                {
                    if (run.Length > 0 && fore != runColour) Flush();
                    if (run.Length == 0) { runStart = column; runColour = fore; }
                    run.Append(glyph);
                }
                else
                {
                    Flush();
                    if (at.Width == 0 || glyph.Length == 0) continue;   // the second half of a wide character
                    text.Color = fore;
                    canvas.DrawText(glyph, x0 + column * cell, y + baseline, width * cell, FontFor(font, char.ConvertToUtf32(glyph, 0)), text);
                }
            }
            Flush();
        }

        if (buffer.IsCursorInViewport && !screen.CursorHidden)
        {
            var caret = new UiRect(x0 + buffer.CursorX * cell, y0 + buffer.CursorY * TerminalLineHeight, cell, TerminalLineHeight);
            if (focused) FillRect(canvas, caret, 0f, TerminalText.WithAlpha(120));
            else StrokeRect(canvas, caret, 0f, TerminalText.WithAlpha(120));
        }
        canvas.Restore();
    }

    /// <summary>The terminal's font, or for a character it lacks, one of the system's that has it.</summary>
    private SKFont FontFor(SKFont font, int character)
    {
        if (font.ContainsGlyph(character)) return font;
        if (!_fallbackFonts.TryGetValue(character, out var other))
            _fallbackFonts[character] = other = SKFontManager.Default.MatchCharacter(character) is { } face ? new SKFont(face, CodeFontSize) : null;
        return other ?? font;
    }

    private static string SelectedTerminalText(XtermSharp.Net.ITerminalBuffer buffer, int columns, (int Line, int Column) from, (int Line, int Column) to)
    {
        var text = new System.Text.StringBuilder();
        for (int line = from.Line; line <= to.Line; line++)
        {
            if (buffer.GetLine(line) is not { } content) continue;
            int start = line == from.Line ? from.Column : 0, end = line == to.Line ? to.Column : columns;
            text.Append(content.TranslateToString(true, start, end));
            if (line < to.Line) text.Append('\n');
        }
        return text.ToString().Replace(WideCharacterPadding.Filler, "");
    }
}
