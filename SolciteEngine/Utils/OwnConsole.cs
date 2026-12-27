using System.Runtime.InteropServices;

namespace SolciteEngine.Utils;

/// <summary>
/// The editor is a console program, so that its command-line options can print. On Windows, a shortcut or a double-click
/// therefore opens a terminal beside it: this closes that one, and leaves a terminal the editor was started from alone.
/// </summary>
public static class OwnConsole
{
    /// <summary>Closes the terminal that Windows opened for this process only. The log stays in the editor's Console tab.</summary>
    public static void Close()
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return;
        // No window: started without a terminal, by the Hub. Another process on it: a shell the user typed the command in
        if (GetConsoleWindow() == 0 || GetConsoleProcessList(new uint[2], 2) != 1) return;

        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
        FreeConsole();
        // The handles died with the terminal: programs started from here must not get them
        for (int handle = -12; handle <= -10; handle++) SetStdHandle(handle, 0);
    }

    /// <summary>False on Windows when this process has no terminal: Windows then opens one for each console program it starts.</summary>
    public static bool IsOpen => !OperatingSystem.IsWindows() || GetConsoleWindow() != 0;

    [DllImport("kernel32.dll")] private static extern nint GetConsoleWindow();
    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);
    [DllImport("kernel32.dll")] private static extern int FreeConsole();
    [DllImport("kernel32.dll")] private static extern int SetStdHandle(int which, nint handle);
}
