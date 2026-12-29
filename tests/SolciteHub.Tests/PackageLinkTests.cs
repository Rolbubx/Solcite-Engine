using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class PackageLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-links-").FullName;
    private readonly HubPaths _paths;

    public PackageLinkTests() => _paths = new HubPaths(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("solcite://add?repo=owner/name", "owner/name")]
    [InlineData("solcite://add/?repo=owner/name", "owner/name")]   // as some browsers rewrite it
    [InlineData("SOLCITE://ADD?repo=Some-One/My_pack.2", "Some-One/My_pack.2")]
    [InlineData("solcite://add?repo=owner%2Fname", "owner/name")]
    public void ReadsAnAddLink(string link, string repo) => Assert.Equal(repo, PackageLink.ParseAdd(link));

    [Theory]
    [InlineData("solcite://install?repo=owner/name")]
    [InlineData("solcite://add/more?repo=owner/name")]
    [InlineData("solcite://add?repo=owner/name&install=1")]
    [InlineData("solcite://add?repo=owner/name#x")]
    [InlineData("solcite://add?repo=owner")]
    [InlineData("solcite://add?repo=owner/a/b")]
    [InlineData("solcite://add?repo=owner/..")]
    [InlineData("solcite://add?repo=owner/..%2F..%2Fx")]
    [InlineData("solcite://add?repo=owner/name%0A")]
    [InlineData("solcite://add?repo=owner/con")]
    [InlineData("solcite://add")]
    [InlineData("https://add?repo=owner/name")]
    public void RefusesEverythingElse(string link) => Assert.Null(PackageLink.ParseAdd(link));

    [Fact]
    public void AddsAPackageOnceAndKeepsTheOthers()
    {
        var packages = new MyPackages(_paths);
        packages.Add("a/one");
        packages.Add("b/two");
        packages.Add("A/One");
        Assert.Equal(new[] { "a/one", "b/two" }, packages.Load().Select(e => e.Repo));
        Assert.Throws<ArgumentException>(() => packages.Add("../x"));
    }

    [Fact]
    public void KeepsADamagedListAside()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.MyPackages)!);
        File.WriteAllText(_paths.MyPackages, "[{");
        new MyPackages(_paths).Add("a/one");
        Assert.Equal("[{", File.ReadAllText(_paths.MyPackages + ".damaged"));
        Assert.Single(new MyPackages(_paths).Load());
    }

    [Fact]
    public void DesktopEntryQuotesTheProgram() =>
        Assert.Contains("Exec=\"/home/me/100%%/My Hub/SolciteHub\" %u\n", LinkRegistration.DesktopEntry("/home/me/100%/My Hub/SolciteHub"));
}
