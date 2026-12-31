using System.IO.Compression;
using System.Text.Json;
using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class HubTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-hub-").FullName;
    private readonly HubPaths _paths;
    private readonly HubState _state = new();

    public HubTests() => _paths = new HubPaths(Path.Combine(_root, "local"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string MakeProject(string folder, string json = """{"Name":"My game","Type":"Animation","EngineVersion":"0.1.0.9"}""")
    {
        string path = Path.Combine(_root, folder);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "infos.json"), json);
        return path;
    }

    private void WriteRecent(string project, DateTime opened)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.EngineRecentProjects)!);
        File.WriteAllText(_paths.EngineRecentProjects,
            JsonSerializer.Serialize(new[] { new { Path = project, Name = "x", LastOpenedUtc = opened } }));
    }

    [Fact]
    public void ReadsTheProjectFile()
    {
        var library = new ProjectLibrary(_paths, _state);
        Assert.Null(library.Add(MakeProject("Project-a")));
        var project = Assert.Single(library.Load());
        Assert.Equal(("My game", "Animation", "0.1.0.9", false), (project.Name, project.Type, project.EngineVersion, project.Missing));
    }

    [Fact]
    public void RefusesAFolderThatIsNoProject() => Assert.NotNull(new ProjectLibrary(_paths, _state).Add(_root));

    [Fact]
    public void TakesTheEditorsRecentProjectsAndKeepsRemovedOnesOut()
    {
        string path = MakeProject("Project-b");
        WriteRecent(path, DateTime.UtcNow.AddHours(-1));
        var library = new ProjectLibrary(_paths, _state);
        Assert.Single(library.Load());

        library.Remove(path);
        Assert.Empty(library.Load());
        Assert.True(File.Exists(Path.Combine(path, "infos.json")));

        WriteRecent(path, DateTime.UtcNow.AddHours(1));   // opened again in the editor since
        Assert.Single(library.Load());
    }

    [Fact]
    public void KeepsAMissingProjectAndItsListAcrossRuns()
    {
        var library = new ProjectLibrary(_paths, _state);
        string path = MakeProject("Project-c");
        library.Add(path);
        Directory.Delete(path, recursive: true);
        var project = Assert.Single(new ProjectLibrary(_paths, HubState.Load(_paths)).Load());
        Assert.True(project.Missing);
        Assert.Equal("c", project.Name);
    }

    [Fact]
    public void AsksForVersionControlOnlyWhenTicked()
    {
        Assert.Equal(new[] { "--new-project", "here", "g" }, EditorInstalls.NewProjectArguments("here", "g", animation: false, versionControl: false));
        Assert.Equal(new[] { "--new-project", "here", "g", "--animation", "--version-control" },
            EditorInstalls.NewProjectArguments("here", "g", animation: true, versionControl: true));
    }

    [Fact]
    public void KnowsWhichEditorsCanDoVersionControl()
    {
        var install = new EditorInstall(MakeProject("editor"), "1.0.0", InstallSource.Located);
        Assert.False(EditorInstalls.SupportsVersionControl(install));
        File.WriteAllText(Path.Combine(install.Folder, "editor-features.txt"), "version-control\n");
        Assert.True(EditorInstalls.SupportsVersionControl(install));
    }

    [Fact]
    public void OffersAnUpdateOnlyForANewerPackage()
    {
        var installs = new List<EditorInstall> { new("a", "0.1.0.9", InstallSource.Hub) };
        static EditorRelease Release(string version, string? url = "u") => new(version, url, 1, DateTime.UtcNow, "s");

        Assert.Equal("0.1.0.11", EditorInstalls.Update(installs, new[] { Release("0.1.0.10"), Release("0.1.0.11"), Release("0.1.0.12", null) })?.Version);
        Assert.Null(EditorInstalls.Update(installs, new[] { Release("0.1.0.9") }));
        Assert.Null(EditorInstalls.Update(new List<EditorInstall>(), new[] { Release("0.1.0.10") }));
    }

    [Fact]
    public void ReplacesTheNewestInstallOnlyIfTheHubInstalledIt()
    {
        var older = new EditorInstall("older", "1.0", InstallSource.Hub);
        var located = new EditorInstall("mine", "2.0", InstallSource.Located);
        var hub = new EditorInstall("hub", "2.0", InstallSource.Hub);

        Assert.Equal(hub, EditorInstalls.Replaced(new[] { located, hub, older }));
        Assert.Null(EditorInstalls.Replaced(new[] { located, older }));
    }

    [Fact]
    public void ReplacingTheDefaultInstallMovesTheDefault()
    {
        EditorInstall Make(string version)
        {
            string folder = Path.Combine(_paths.Editors, version);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, EditorInstalls.ExecutableName), "");
            return new EditorInstall(folder, version, InstallSource.Hub);
        }
        var old = Make("1.0");
        var replacement = Make("1.1");
        var editors = new EditorInstalls(_paths, _state);
        editors.SetDefault(old);

        editors.Replace(old, replacement);

        Assert.True(editors.IsDefault(replacement));
        Assert.Equal(replacement.Folder, Assert.Single(Directory.GetDirectories(_paths.Editors)));
    }

    [Fact]
    public void AnOpenEditorIsKeptAsOldUntilClosed()
    {
        EditorInstall Make(string version)
        {
            string folder = Path.Combine(_paths.Editors, version);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, EditorInstalls.ExecutableName), "");
            File.WriteAllText(Path.Combine(folder, "installed-version.txt"), "v" + version);
            return new EditorInstall(folder, version, InstallSource.Hub);
        }
        var old = Make("1.0");
        var replacement = Make("1.1");
        bool open = true;
        var editors = new EditorInstalls(_paths, _state) { IsRunning = _ => open };
        editors.SetDefault(old);

        Assert.False(editors.Retire(old, replacement));
        editors.DeleteClosed();

        Assert.True(editors.IsDefault(replacement));
        var kept = Assert.Single(editors.Find(), i => i.Old);
        Assert.Equal(old.Folder, kept.Folder);
        Assert.Equal("1.1", editors.Pick(editors.Find(), "1.0")?.Version);

        open = false;
        editors.DeleteClosed();

        Assert.False(Directory.Exists(old.Folder));
        Assert.Empty(HubState.Load(_paths).OldInstalls);
    }

    [Fact]
    public void SeesThatTheLicenseChanged()
    {
        var one = new EditorInstall(MakeProject("one"), "1.0", InstallSource.Hub);
        var two = new EditorInstall(MakeProject("two"), "1.1", InstallSource.Hub);
        File.WriteAllText(Path.Combine(one.Folder, "LICENSE"), "Version 1.1\n");
        Assert.False(EditorInstalls.LicenseChanged(one, two));   // nothing to compare with
        File.WriteAllText(Path.Combine(two.Folder, "LICENSE"), "Version 1.1\r\n");
        Assert.False(EditorInstalls.LicenseChanged(one, two));   // line endings alone are no change
        File.WriteAllText(Path.Combine(two.Folder, "LICENSE"), "Version 1.2\n");
        Assert.True(EditorInstalls.LicenseChanged(one, two));
    }

    [Fact]
    public void RefusesABadNewProject()
    {
        Assert.NotNull(ProjectLibrary.CheckNewProject(_root, "../.."));
        MakeProject("Project-d");
        Assert.NotNull(ProjectLibrary.CheckNewProject(_root, "d"));
        Assert.Null(ProjectLibrary.CheckNewProject(_root, "e"));
    }

    private string Package(string entry)
    {
        string zip = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
        writer.Write("x");
        return zip;
    }

    [Fact]
    public void InstallsPicksAndRemovesAVersion()
    {
        Directory.CreateDirectory(_paths.Editors);
        var releases = new Releases(_paths);
        releases.Unpack(Package(EditorInstalls.ExecutableName), "0.1.0.9");
        releases.Unpack(Package(EditorInstalls.ExecutableName), "0.1.0.14");

        var editors = new EditorInstalls(_paths, _state);
        var installs = editors.Find();
        Assert.Equal(new[] { "0.1.0.14", "0.1.0.9" }, installs.Select(i => i.Version));
        Assert.Equal("0.1.0.9", editors.Pick(installs, "0.1.0.9")!.Version);
        Assert.Equal("0.1.0.14", editors.Pick(installs, "9.9.9")!.Version);
        editors.SetDefault(installs[1]);
        Assert.Equal("0.1.0.9", editors.Pick(installs, null)!.Version);

        editors.Remove(installs[1]);
        Assert.Single(editors.Find());
        Assert.Null(_state.DefaultInstall);
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("readme.txt")]   // no editor inside
    public void LeavesNothingBehindAfterABadPackage(string entry)
    {
        Directory.CreateDirectory(_paths.Editors);
        Assert.ThrowsAny<Exception>(() => new Releases(_paths).Unpack(Package(entry), "1.0.0"));
        Assert.Empty(Directory.GetFileSystemEntries(_paths.Editors));
    }

    [Fact]
    public void NeverDeletesAnInstallItDidNotMake()
    {
        var install = new EditorInstall(MakeProject("elsewhere"), "1.0.0", InstallSource.WindowsInstaller);
        new EditorInstalls(_paths, _state).Remove(install);
        Assert.True(Directory.Exists(install.Folder));
    }

    [Fact]
    public void ReadsTheEditorPackagesOfTheReleases()
    {
        const string json = """
            [ { "tag_name": "v0.1.0.9", "draft": false, "published_at": "2026-01-01T00:00:00Z", "assets": [
                  { "name": "SolciteEngine-Editor-linux-x64.zip", "browser_download_url": "u9", "size": 1 } ] },
              { "tag_name": "v0.1.0.14", "draft": false, "published_at": "2026-01-02T00:00:00Z", "assets": [
                  { "name": "SolciteEngine-Editor-win-x64.msi", "browser_download_url": "m", "size": 1 },
                  { "name": "SolciteEngine-Editor-linux-x64.zip", "browser_download_url": "u14", "size": 2 } ] },
              { "tag_name": "v../..", "draft": false, "published_at": "2026-01-03T00:00:00Z", "assets": [
                  { "name": "SolciteEngine-Editor-linux-x64.zip", "browser_download_url": "bad", "size": 1 } ] } ]
            """;
        Assert.Equal(new[] { "u14", "u9" }, Releases.Parse(json, "linux-x64").Select(r => r.DownloadUrl));
        // No package for this system: only the source code is left
        var windows = Releases.Parse(json, "win-x64");
        Assert.All(windows, r => Assert.Null(r.DownloadUrl));
        Assert.Equal("https://github.com/Rolbubx/Solcite-Engine/archive/refs/tags/v0.1.0.14.zip", windows[0].SourceUrl);
    }
}
