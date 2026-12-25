using System.Collections.Concurrent;
using System.Text;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Porta.Pty;
using SolciteEngine.Utils;
using XtermSharp.Net;

namespace SolciteEngine.Editor;

/// <summary>
/// A shell running on a pseudo-terminal (Porta.Pty), with its screen kept by a terminal emulator (XtermSharp.Net).
/// Everything here is used from the editor's thread, except the two background threads that move bytes.
/// </summary>
public sealed class AgentTerminal : ITerminalDelegate, IDisposable
{
    private const int MaxBytesPerFrame = 512 * 1024;

    private readonly BlockingCollection<byte[]> _output = new(256);   // shell -> screen
    private readonly BlockingCollection<byte[]> _input = new();       // keyboard -> shell
    private readonly IPtyConnection _pty;
    private readonly PrivateSequenceFilter _filter = new();
    private volatile bool _ended, _disposed;

    private AgentTerminal(IPtyConnection pty, int columns, int rows)
    {
        _pty = pty;
        Screen = new Terminal(this, new TerminalOptions { Cols = columns, Rows = rows, Scrollback = 5000, TermName = "xterm-256color" });
        new Thread(ReadLoop) { IsBackground = true, Name = "Agent terminal output" }.Start();
        new Thread(WriteLoop) { IsBackground = true, Name = "Agent terminal input" }.Start();
    }

    public Terminal Screen { get; }

    /// <summary>The shell has ended and everything it printed is on the screen.</summary>
    public bool Exited => _ended && _output.Count == 0;

    /// <summary>The user's shell: COMSPEC (cmd.exe) on Windows, $SHELL elsewhere.</summary>
    public static AgentTerminal Start(string folder, int columns = 80, int rows = 24)
    {
        bool windows = OperatingSystem.IsWindows();
        string shell = Environment.GetEnvironmentVariable(windows ? "COMSPEC" : "SHELL")
                       ?? (windows ? @"C:\Windows\System32\cmd.exe" : "/bin/bash");
        var options = new PtyOptions
        {
            Name = "SolciteEngine",
            App = shell,
            // A login shell, so that PATH is the one of the user's own terminal
            CommandLine = windows ? Array.Empty<string>() : new[] { "-l" },
            Cwd = folder,
            Cols = columns,
            Rows = rows,
            Environment = new Dictionary<string, string> { ["TERM"] = "xterm-256color" },
        };
        // Started off the editor's thread: waiting for it here must not depend on that thread
        var pty = Task.Run(() => PtyProvider.SpawnAsync(options, CancellationToken.None)).GetAwaiter().GetResult();
        return new AgentTerminal(pty, columns, rows);
    }

    /// <summary>Puts what the shell printed since the last call on the screen.</summary>
    public void Pump()
    {
        int taken = 0;
        while (taken < MaxBytesPerFrame && _output.TryTake(out var bytes))
        {
            var shown = _filter.Filter(bytes);
            if (shown.Length > 0) Screen.Feed(shown, shown.Length);
            taken += bytes.Length;
        }
    }

    /// <summary>Types into the shell.</summary>
    public void Write(string text) => Send(Encoding.UTF8.GetBytes(text));

    /// <summary>Types a pasted text: line ends become Enter, and programs that ask for it are told it is a paste.</summary>
    public void Paste(string text)
    {
        text = text.Replace("\r\n", "\r").Replace('\n', '\r').Replace("\u001b", "");
        Write(Screen.BracketedPasteMode ? $"\u001b[200~{text}\u001b[201~" : text);
    }

    public void Resize(int columns, int rows)
    {
        if (columns == Screen.Cols && rows == Screen.Rows) return;
        Screen.Resize(columns, rows);
        try { if (!_ended) _pty.Resize(columns, rows); }
        catch (Exception e) { Log.Warn($"Could not resize the agent terminal: {e.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _input.CompleteAdding();
        try { _pty.Kill(); } catch (Exception e) { Log.Debug($"Agent terminal already gone: {e.Message}"); }
        (_pty as IDisposable)?.Dispose();
    }

    private void Send(byte[] bytes)
    {
        if (!_disposed && !_ended && bytes.Length > 0) _input.Add(bytes);
    }

    private void ReadLoop()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            int read;
            while (!_disposed && (read = _pty.ReaderStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                var chunk = buffer.AsSpan(0, read).ToArray();
                while (!_disposed && !_output.TryAdd(chunk, 100)) { }   // the screen is behind: wait for it
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }   // how a pty says it has ended
        _ended = true;
    }

    private void WriteLoop()
    {
        try
        {
            foreach (var bytes in _input.GetConsumingEnumerable())
            {
                _pty.WriterStream.Write(bytes, 0, bytes.Length);
                _pty.WriterStream.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { _ended = true; }
    }

    // ---- what the emulator asks for ---------------------------------------------------------------

    void ITerminalDelegate.Send(byte[] data) => Send(data);   // answers to the program's questions (cursor position...)
    void ITerminalDelegate.ShowCursor(Terminal source) { }
    void ITerminalDelegate.SetTerminalTitle(Terminal source, string title) { }
    void ITerminalDelegate.SetTerminalIconTitle(Terminal source, string title) { }
    void ITerminalDelegate.SizeChanged(Terminal source) { }
    string ITerminalDelegate.WindowCommand(Terminal source, WindowManipulationCommand command, int[] args) => "";
    bool ITerminalDelegate.IsProcessTrusted() => false;

    // ---- keys ------------------------------------------------------------------------------------

    /// <summary>
    /// What a key sends to the shell, or null for keys that only type text (that arrives as characters). letter is the
    /// letter printed on the key, so that shortcuts follow the keyboard layout.
    /// </summary>
    public static string? Encode(Keys key, string letter, bool ctrl, bool shift, bool alt, bool applicationCursor)
    {
        int modifiers = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        string Cursor(char end) => modifiers > 1 ? $"\u001b[1;{modifiers}{end}" : applicationCursor ? $"\u001bO{end}" : $"\u001b[{end}";
        string Tilde(int code) => modifiers > 1 ? $"\u001b[{code};{modifiers}~" : $"\u001b[{code}~";

        switch (key)
        {
            case Keys.Enter or Keys.KeyPadEnter: return shift || alt ? "\u001b\r" : "\r";   // Shift+Enter: a new line in Claude Code
            case Keys.Tab: return shift ? "\u001b[Z" : "\t";
            case Keys.Escape: return "\u001b";
            case Keys.Backspace: return ctrl ? "\u0017" : alt ? "\u001b\u007f" : "\u007f";
            case Keys.Up: return Cursor('A');
            case Keys.Down: return Cursor('B');
            case Keys.Right: return Cursor('C');
            case Keys.Left: return Cursor('D');
            case Keys.Home: return Cursor('H');
            case Keys.End: return Cursor('F');
            case Keys.Insert: return Tilde(2);
            case Keys.Delete: return Tilde(3);
            case Keys.PageUp: return Tilde(5);
            case Keys.PageDown: return Tilde(6);
            case >= Keys.F1 and <= Keys.F4: return "\u001bO" + (char)('P' + (key - Keys.F1));
            case >= Keys.F5 and <= Keys.F12: return Tilde(new[] { 15, 17, 18, 19, 20, 21, 23, 24 }[key - Keys.F5]);
        }

        if (ctrl && alt) return null;   // AltGr: it types { [ @ on many keyboards
        if (ctrl && key == Keys.Space) return "\0";
        if (letter.Length != 1) return null;
        char c = char.ToUpperInvariant(letter[0]);
        if (ctrl && c is >= 'A' and <= 'Z') return ((char)(c - 'A' + 1)).ToString();
        if (alt && c is >= 'A' and <= 'Z' && !OperatingSystem.IsMacOS()) return "\u001b" + (shift ? c : char.ToLowerInvariant(c));
        return null;
    }
}

/// <summary>
/// Drops the private keyboard settings programs send (CSI &gt; 4;2 m, CSI &gt; 1 u, CSI &lt; u, CSI ? u...), which this
/// terminal does not offer. The emulator would take them for ordinary commands: everything underlined and dim, or the
/// cursor sent back to a saved place.
/// </summary>
internal sealed class PrivateSequenceFilter
{
    private const int LongestHeld = 32;
    private readonly List<byte> _held = new();   // the start of a sequence that may be one to drop

    public byte[] Filter(ReadOnlySpan<byte> bytes)
    {
        var shown = new List<byte>(bytes.Length + _held.Count);
        foreach (byte b in bytes)
        {
            bool goesOn = _held.Count switch
            {
                0 => b == 0x1b,
                1 => b == '[',
                2 => b is (byte)'<' or (byte)'=' or (byte)'>' or (byte)'?',
                _ => b is >= (byte)'0' and <= (byte)';' && _held.Count < LongestHeld,
            };
            if (goesOn) { _held.Add(b); continue; }

            if (_held.Count > 2 && b is (byte)'m' or (byte)'u') { _held.Clear(); continue; }
            shown.AddRange(_held);
            _held.Clear();
            if (b == 0x1b) _held.Add(b);
            else shown.Add(b);
        }
        return shown.ToArray();
    }
}
