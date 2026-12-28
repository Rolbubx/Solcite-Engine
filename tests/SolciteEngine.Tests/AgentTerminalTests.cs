using OpenTK.Windowing.GraphicsLibraryFramework;
using SolciteEngine.Editor;
using Xunit;

namespace SolciteEngine.Tests;

public sealed class AgentTerminalTests
{
    [Theory]
    [InlineData(Keys.C, "C", true, false, false, "\u0003")]
    [InlineData(Keys.Enter, "", false, false, false, "\r")]
    [InlineData(Keys.Enter, "", false, true, false, "\u001b\r")]
    [InlineData(Keys.Tab, "", false, true, false, "\u001b[Z")]
    [InlineData(Keys.Up, "", false, false, false, "\u001b[A")]
    [InlineData(Keys.Right, "", true, false, false, "\u001b[1;5C")]
    [InlineData(Keys.F5, "", false, false, false, "\u001b[15~")]
    [InlineData(Keys.A, "", false, false, false, null)]
    [InlineData(Keys.E, "E", true, false, true, null)]   // AltGr+E types the euro sign
    public void KeysAreSentAsATerminalSendsThem(Keys key, string letter, bool ctrl, bool shift, bool alt, string? sent) =>
        Assert.Equal(sent, AgentTerminal.Encode(key, letter, ctrl, shift, alt, applicationCursor: false));

    [Theory]
    [InlineData("\u001b[>4;2mA", "A")]
    [InlineData("\u001b[?4mA\u001b[>1uB\u001b[<uC\u001b[?uD", "ABCD")]
    [InlineData("\u001b[4mA\u001b[?25l\u001b[>c\u001b[38;5;174mB\u001b7", "\u001b[4mA\u001b[?25l\u001b[>c\u001b[38;5;174mB\u001b7")]
    public void PrivateKeyboardSettingsNeverReachTheEmulator(string sent, string shown)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(sent);
        // whole, and cut anywhere the reads may cut it
        for (int cut = 0; cut <= bytes.Length; cut++)
        {
            var filter = new PrivateSequenceFilter();
            var got = filter.Filter(bytes.AsSpan(0, cut)).Concat(filter.Filter(bytes.AsSpan(cut))).ToArray();
            Assert.Equal(shown, System.Text.Encoding.UTF8.GetString(got));
        }
    }

    [Fact]
    public void ABareLineFeedGoesStraightDown()
    {
        var screen = AgentTerminal.NewScreen(new NoDelegate(), 20, 5);
        var bytes = "Ca\nn"u8.ToArray();
        screen.Feed(bytes, bytes.Length);
        Assert.Equal("n", screen.Buffer.GetCell(2, 1).Text);
    }

    [Fact]
    public void AnEmojiTakesTwoColumns()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("\u2705 ok \U0001F680!\u00e9\u276f");
        // whole, and cut anywhere the reads may cut it
        for (int cut = 0; cut <= bytes.Length; cut++)
        {
            var padding = new WideCharacterPadding();
            var got = padding.Pad(bytes.AsSpan(0, cut)).Concat(padding.Pad(bytes.AsSpan(cut))).ToArray();
            var screen = AgentTerminal.NewScreen(new NoDelegate(), 20, 5);
            screen.Feed(got, got.Length);
            Assert.Equal(11, screen.Buffer.CursorX);
        }
    }

    private sealed class NoDelegate : XtermSharp.Net.ITerminalDelegate
    {
        public void Send(byte[] data) { }
        public void ShowCursor(XtermSharp.Net.Terminal source) { }
        public void SetTerminalTitle(XtermSharp.Net.Terminal source, string title) { }
        public void SetTerminalIconTitle(XtermSharp.Net.Terminal source, string title) { }
        public void SizeChanged(XtermSharp.Net.Terminal source) { }
        public string WindowCommand(XtermSharp.Net.Terminal source, XtermSharp.Net.WindowManipulationCommand command, int[] args) => "";
        public bool IsProcessTrusted() => false;
    }

    [Fact]
    public void AShellRunsAndItsOutputReachesTheScreen()
    {
        using var terminal = AgentTerminal.Start(Path.GetTempPath(), 100, 30);
        terminal.Write("echo solcite-$((6*7))\r");
        if (OperatingSystem.IsWindows()) terminal.Write("set /a 6*7\r");
        string expected = OperatingSystem.IsWindows() ? "42" : "solcite-42";

        var time = System.Diagnostics.Stopwatch.StartNew();
        while (!terminal.Screen.ExportText(false).Contains(expected) && time.Elapsed.TotalSeconds < 20)
        {
            terminal.Pump();
            Thread.Sleep(20);
        }
        Assert.Contains(expected, terminal.Screen.ExportText(false));

        terminal.Resize(90, 20);
        terminal.Write("exit\r");
        while (!terminal.Exited && time.Elapsed.TotalSeconds < 40)
        {
            terminal.Pump();
            Thread.Sleep(20);
        }
        Assert.True(terminal.Exited);
    }
}
