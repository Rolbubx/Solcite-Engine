using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;

namespace SolciteHub.Core;

/// <summary>
/// The Hub's own shortcuts, as it ships as a zip with no installer: Start menu and desktop on Windows, the applications
/// menu on Linux. Made the first time the Hub runs; one the user deletes stays deleted.
/// </summary>
public static class Shortcuts
{
    public const string Name = "Solcite Hub";

    /// <summary>Makes or repairs the shortcuts of the running <paramref name="program"/>.</summary>
    public static void Ensure(HubPaths paths, HubState state, string program)
    {
        // Run from inside the zip, Windows unpacks to a temporary folder that does not last
        if (program.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;

        if (OperatingSystem.IsWindows())
            Ensure(paths, state, program,
                [Folder(Environment.SpecialFolder.Programs), Folder(Environment.SpecialFolder.DesktopDirectory)],
                Name + ".lnk", WriteLink);
        else if (OperatingSystem.IsLinux())
            Ensure(paths, state, program, [Path.Combine(paths.LocalData, "applications")], "solcite-hub.desktop",
                (file, target) => WriteDesktopEntry(file, target, Path.Combine(paths.HubData, "solcite-hub.png")));
    }

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    internal static void Ensure(HubPaths paths, HubState state, string program, string[] folders, string fileName,
        Action<string, string> write)
    {
        // Same place as last time (an update keeps it): nothing to do
        if (HubPaths.PathComparer.Equals(state.ShortcutTarget, program)) return;

        bool first = state.ShortcutTarget == null;
        foreach (string folder in folders.Where(f => f.Length > 0))
        {
            string file = Path.Combine(folder, fileName);
            if (!first && !File.Exists(file)) continue;   // the Hub moved: only the shortcuts still there follow it
            Directory.CreateDirectory(folder);
            write(file, program);
        }
        state.ShortcutTarget = program;
        state.Save(paths);
    }

    internal static void WriteDesktopEntry(string file, string program, string icon)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
        using (var from = typeof(Shortcuts).Assembly.GetManifestResourceStream("solcite-hub.png")!)
        using (var to = File.Create(icon))
            from.CopyTo(to);

        // Exec is quoted, and the characters special inside quotes are escaped (twice for the backslash: desktop entry spec)
        var exec = new StringBuilder("\"");
        foreach (char c in program)
            exec.Append(c switch { '\\' => @"\\\\", '"' or '`' or '$' => @"\\" + c, '%' => "%%", _ => c.ToString() });
        exec.Append('"');

        File.WriteAllText(file,
            $"[Desktop Entry]\nType=Application\nName={Name}\nComment=Your SolciteEngine projects and editor versions\n" +
            $"Exec={exec}\nIcon={icon}\nTerminal=false\nCategories=Development;\n");
    }

    /// <summary>A Windows <c>.lnk</c>, with the icon of the program it starts.</summary>
    [SupportedOSPlatform("windows")]
    internal static void WriteLink(string file, string program)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(program);
            link.SetWorkingDirectory(Path.GetDirectoryName(program)!);
            link.SetDescription("Your SolciteEngine projects and editor versions");
            link.SetIconLocation(program, 0);
            ((IPersistFile)link).Save(file, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    // The methods are in the order of the Windows interface: the ones not used only hold their place
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath();
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
