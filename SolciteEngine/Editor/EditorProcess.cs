using System.ComponentModel;
using System.Diagnostics;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>Starts another window of the editor, as a program of its own: the launcher, the build helper, or a project.</summary>
public static class EditorProcess
{
    /// <summary>The options that open this project.</summary>
    public static string[] Open(ProjectPaths project) => project.IsEngineSandbox ? new[] { "--sandbox" } : new[] { "--project", project.Root };

    /// <summary>Starts the editor with these options (after "--editor"). Returns an error message, or null.</summary>
    public static string? Start(params string[] arguments)
    {
        if (Environment.ProcessPath is not { } exe) return "the editor's program was not found";
        // Without a terminal here, Windows would open one for the new editor
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = !OwnConsole.IsOpen };
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);   // started as "dotnet SolciteEngine.dll"
        start.ArgumentList.Add("--editor");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return e.Message;
        }
    }
}
