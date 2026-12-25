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
