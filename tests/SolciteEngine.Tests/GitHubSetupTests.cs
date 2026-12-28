using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

/// <summary>
/// "Version Control" for a new project: real git and Git LFS, a stand-in for the GitHub CLI whose "GitHub" is a bare
/// repository in a temporary folder. Nothing here reaches GitHub.
/// </summary>
public sealed class GitHubSetupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-github-").FullName;
    private readonly List<string[]> _commands = new();
    private readonly Dictionary<string, string?> _environment;

    // What the stand-in does
    private bool _signedIn = true, _exists, _createFails, _pushFails;
    private string _viewError = "GraphQL: Could not resolve to a Repository with the name 'me/x'. (repository)";
    private string? _missing;

    private string Remote => Path.Combine(_root, "remote.git");
    private string Location => Path.Combine(_root, "My projects");

    public GitHubSetupTests()
    {
        // The user's git settings are neither read nor changed
        string config = Path.Combine(_root, "gitconfig");
        File.WriteAllText(config, "[user]\n\tname = Test User\n\temail = test@example.com\n");
        _environment = new Dictionary<string, string?> { ["GIT_CONFIG_GLOBAL"] = config, ["GIT_CONFIG_NOSYSTEM"] = "1" };
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);   // git's objects are read-only, which Windows will not delete
        Directory.Delete(_root, recursive: true);
    }

    private (int Code, string Output) Git(string folder, params string[] args) =>
        VersionControl.RunProcess("git", folder, TimeSpan.FromMinutes(2), args, _environment);

    private (int Code, string Output) Run(string program, string folder, TimeSpan timeout, string[] args)
    {
        _commands.Add(args.Prepend(program).ToArray());
        if (program == _missing || (args[0] == "lfs" && _missing == "lfs")) return (-1, "not found");
        if (program == "git")
            return _pushFails && args[0] == "push" ? (1, "fatal: the network is gone") : Git(folder, args);

        switch (args[0], args.ElementAtOrDefault(1))
        {
            case ("--version", _): return (0, "gh version 2");
            case ("auth", "status"): return _signedIn ? (0, "Logged in") : (1, "You are not logged into any GitHub hosts.");
            case ("api", "user"): return (0, "me\n");
            case ("repo", "view"): return _exists ? (0, "{}") : (1, _viewError);
            case ("repo", "create"):
                if (_createFails) return (1, "HTTP 500");
                Assert.Contains("--private", args);
                Assert.DoesNotContain("--public", args);
                Assert.Equal(0, Git(_root, "init", "--bare", "-b", "main", Remote).Code);
                string source = args[Array.IndexOf(args, "--source") + 1];
                Assert.Equal(0, Git(source, "remote", "add", "origin", new Uri(Remote).AbsoluteUri).Code);
                return (0, "created");
            default: return (1, "unexpected");
        }
    }

    private VersionedProject Create(string name = "Mon été") => new GitHubSetup(Run).CreateProject(Location, name, ProjectKind.Game);

    [Theory]
    [InlineData("MyGame", "solcite-MyGame")]
    [InlineData("nom_du_projet", "solcite-nom_du_projet")]
    [InlineData("  Mon été - à l'Œil  ", "solcite-Mon-ete-a-l-OEil")]
    [InlineData("Straße 2", "solcite-Strasse-2")]
    [InlineData("ゲーム", "")]
    [InlineData("_-_", "")]
    public void RepositoryNames(string project, string repository) => Assert.Equal(repository, GitHubSetup.RepositoryName(project));

    [Fact]
    public void ALongNameIsCutToGitHubsLimit() => Assert.Equal(100, GitHubSetup.RepositoryName(new string('a', 200)).Length);

    [Fact]
    public void TheProjectIsCommittedAndPushedWithLfs()
    {
        var result = Create();
        Assert.Equal("", result.Error);
        Assert.Equal("https://github.com/me/solcite-Mon-ete", result.Repository);

        string folder = result.Project!.Root;
        Assert.Equal("Initial commit", Git(folder, "log", "--format=%s").Output.Trim());
        Assert.Equal("Test User <test@example.com>", Git(folder, "log", "--format=%an <%ae>").Output.Trim());
        Assert.Equal(Git(folder, "rev-parse", "HEAD").Output.Trim(), Git(Remote, "rev-parse", "main").Output.Trim());
        Assert.Equal(VersionControl.DefaultIgnore, File.ReadAllText(Path.Combine(folder, ".gitignore")));
        Assert.Contains("!gh auth git-credential", Git(folder, "config", "--local", "--get-all", "credential.https://github.com.helper").Output);

        // A file of any case goes through LFS, scripts do not, and what is committed later is pushed the same way
        File.WriteAllBytes(Path.Combine(result.Project.Textures, "Photo.PNG"), new byte[] { 1, 2, 3, 4 });
        Assert.Equal(0, Git(folder, "add", "-A").Code);
        Assert.Equal(0, Git(folder, "commit", "-m", "A texture").Code);
        var lfs = Git(folder, "lfs", "ls-files").Output;
        Assert.Contains("Photo.PNG", lfs);
        Assert.DoesNotContain(".cs", lfs);
        Assert.Equal(0, Git(folder, "push").Code);
        Assert.Single(Directory.EnumerateFiles(Path.Combine(Remote, "lfs", "objects"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("git", "git-scm.com")]
    [InlineData("lfs", "git-lfs.com")]
    [InlineData("gh", "cli.github.com")]
    public void AMissingToolBlocksAndNothingIsCreated(string tool, string advice)
    {
        _missing = tool;
        AssertNothingCreated(Create(), advice);
    }

    [Fact]
    public void SignedOutBlocks()
    {
        _signedIn = false;
        AssertNothingCreated(Create(), "gh auth login");
    }

    [Theory]
    [InlineData("name")]
    [InlineData("email")]
    public void NoGitIdentityBlocks(string key)
    {
        Assert.Equal(0, Git(_root, "config", "--global", "--unset", "user." + key).Code);
        AssertNothingCreated(Create(), "git config --global user." + key);
    }

    [Fact]
    public void AnExistingRepositoryIsNeverTouched()
    {
        _exists = true;
        AssertNothingCreated(Create(), "already exists");
        Assert.DoesNotContain(_commands, c => c is ["gh", "repo", "create", ..] or ["git", "push", ..]);
    }

    [Fact]
    public void NotKnowingWhetherItExistsBlocks()
    {
        _viewError = "error connecting to api.github.com";
        AssertNothingCreated(Create(), "could not check");
    }

    [Fact]
    public void GitHubRefusingKeepsTheProjectAndTheLocalRepository()
    {
        _createFails = true;
        var result = Create();
        Assert.Contains("HTTP 500", result.Error);
        Assert.Contains("gh repo create me/solcite-Mon-ete --private", result.Error);
        Assert.Equal("Initial commit", Git(result.Project!.Root, "log", "--format=%s").Output.Trim());
        Assert.DoesNotContain(_commands, c => c is ["git", "push", ..]);
    }

    [Fact]
    public void AFailedPushSaysHowToRetry()
    {
        _pushFails = true;
        var result = Create();
        Assert.NotNull(result.Project);
        Assert.Contains("the network is gone", result.Error);
        Assert.Contains("git push -u origin main", result.Error);
    }

    [Fact]
    public void AnEmptyNameIsRefusedBeforeAskingGitHub()
    {
        AssertNothingCreated(Create("  "), "give the project a name");
        Assert.Empty(_commands);
    }

    private void AssertNothingCreated(VersionedProject result, string message)
    {
        Assert.Null(result.Project);
        Assert.Contains(message, result.Error);
        Assert.False(Directory.Exists(Location));
    }
}
