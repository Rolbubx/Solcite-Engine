using System.Text;
using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class ShortcutsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-hub-shortcuts-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void MadeOnceAndADeletedOneStaysDeleted()
    {
        var paths = new HubPaths(Path.Combine(_root, "data"));
        string[] folders = [Path.Combine(_root, "menu"), Path.Combine(_root, "desktop")];
        string menu = Path.Combine(folders[0], "hub"), desktop = Path.Combine(folders[1], "hub");
        void Ensure(string program) =>
            Shortcuts.Ensure(paths, HubState.Load(paths), program, folders, "hub", File.WriteAllText);

        Ensure("first");
        Assert.Equal(("first", "first"), (File.ReadAllText(menu), File.ReadAllText(desktop)));

        File.Delete(desktop);
        Ensure("first");   // started again, or updated in place
        Assert.False(File.Exists(desktop));

        Ensure("moved");
        Assert.Equal("moved", File.ReadAllText(menu));
        Assert.False(File.Exists(desktop));
    }

    [Fact]
    public void TheLinuxEntryStartsTheHubWithItsLogo()
    {
        if (OperatingSystem.IsWindows()) return;
        string file = Path.Combine(_root, "solcite-hub.desktop"), icon = Path.Combine(_root, "data", "solcite-hub.png");

        Shortcuts.WriteDesktopEntry(file, "/home/me/My Apps/$x/SolciteHub", icon);

        string entry = File.ReadAllText(file);
        Assert.Contains(@"Exec=""/home/me/My Apps/\\$x/SolciteHub""" + "\n", entry);
        Assert.Contains($"Icon={icon}\n", entry);
        Assert.True(new FileInfo(icon).Length > 0);
    }

    [Fact]
    public void TheWindowsShortcutPointsToTheHub()
    {
        if (!OperatingSystem.IsWindows()) return;
        string program = Path.Combine(_root, "SolciteHub.exe"), file = Path.Combine(_root, "Solcite Hub.lnk");
        File.WriteAllText(program, "");

        Shortcuts.WriteLink(file, program);

        byte[] link = File.ReadAllBytes(file);
        Assert.Equal(0x4C, link[0]);   // the .lnk header
        Assert.Contains("SolciteHub.exe", Encoding.Unicode.GetString(link) + Encoding.Unicode.GetString(link, 1, link.Length - 1));
    }
}
