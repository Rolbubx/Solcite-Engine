using System.Globalization;
using System.Text;

namespace SolciteEngine.Editor;

/// <summary>
/// What came of creating a project under version control. No <see cref="Project"/>: nothing was created, and
/// <see cref="Error"/> says why. A project and an error: the project is there, but it did not all reach GitHub.
/// </summary>
public sealed record VersionedProject(ProjectPaths? Project, string Error, string Repository = "");

/// <summary>
/// The "Version Control" box of a new project: checks git, Git LFS and the GitHub CLI, creates the project, commits it
/// and pushes it to a new private GitHub repository named <c>solcite-&lt;name&gt;</c>. It only ever creates a repository:
/// one that already exists is never touched. Everything here blocks, so call it from a background thread.
/// </summary>
public sealed class GitHubSetup
{
    public const string RepositoryPrefix = "solcite-";

    /// <summary>The files stored with Git LFS (any mix of upper and lower case).</summary>
    public static readonly string[] LargeFiles =
    {
        "png", "jpg", "jpeg", "tga", "bmp", "hdr", "exr", "fbx", "glb", "gltf-binary", "obj", "dae", "blend", "3ds", "ply",
        "stl", "mesh", "bin", "wav", "ogg", "mp3", "flac", "mp4",
    };

    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(60), Upload = TimeSpan.FromMinutes(30);

    /// <summary>Runs "git" or "gh"; the tests put a stand-in for GitHub here.</summary>
    internal delegate (int Code, string Output) Runner(string program, string folder, TimeSpan timeout, string[] args);

    private readonly Runner _run;
    private volatile string _status = "";
    private bool _ownSshCommand;

    public GitHubSetup() => _run = (program, folder, timeout, args) => VersionControl.RunProcess(program, folder, timeout, args, Environment());

    internal GitHubSetup(Runner run) => _run = run;

    /// <summary>What is being done right now.</summary>
    public string Status => _status;

    /// <summary>The repository of a project: <c>solcite-</c> and its name in characters GitHub accepts ("Mon été" is solcite-Mon-ete). Empty: no character is left.</summary>
    public static string RepositoryName(string projectName)
    {
        var name = new StringBuilder();
        foreach (char c in projectName.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;   // the accent of a decomposed letter
            string plain = c switch
            {
                'ß' => "ss", 'æ' => "ae", 'Æ' => "AE", 'œ' => "oe", 'Œ' => "OE", 'ø' => "o", 'Ø' => "O", 'ł' => "l", 'Ł' => "L", 'đ' => "d", 'Đ' => "D",
                _ => char.IsAsciiLetterOrDigit(c) || c == '_' ? c.ToString() : "-",
            };
            if (plain != "-" || (name.Length > 0 && name[^1] != '-')) name.Append(plain);
        }
        string clean = name.ToString().Trim('-');
        if (!clean.Any(char.IsAsciiLetterOrDigit)) return "";
        int longest = 100 - RepositoryPrefix.Length;   // GitHub's limit
        return RepositoryPrefix + (clean.Length > longest ? clean[..longest].TrimEnd('-') : clean);
    }

    /// <summary>
    /// Creates the project and puts it on GitHub. Everything that can be checked is checked before anything is written.
    /// </summary>
    public VersionedProject CreateProject(string location, string name, ProjectKind kind)
    {
        string repository = RepositoryName(ProjectPaths.CleanName(name));
        ProjectPaths? project = null;
        try
        {
            var (problem, login) = Check(name, repository);
            if (problem != null) return new VersionedProject(null, "Version control: " + problem + "\nNothing was created.");

            _status = "Creating the project...";
            project = ProjectPaths.Create(location, name, kind, out string error);
            if (project == null) return new VersionedProject(null, error);
            project.StampEngineVersion(Utils.Updater.CurrentVersion.ToString());   // now, or opening it would leave a change to commit
            return new VersionedProject(project, Publish(project.Root, login, repository) ?? "", $"https://github.com/{login}/{repository}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return new VersionedProject(project, "Version control failed: " + e.Message, repository);
        }
    }

    /// <summary>What stands in the way (null: nothing), and the GitHub account the repository goes to.</summary>
    private (string? Problem, string Login) Check(string name, string repository)
    {
        // Away from any repository, so that only the user's own git settings are read
        string folder = Path.GetTempPath();
        (int Code, string Output) Run(string program, params string[] args) => _run(program, folder, Quick, args);

        if (ProjectPaths.CleanName(name).Length == 0) return ("give the project a name (letters, digits, spaces, '_' and '-').", "");
        if (repository.Length == 0)
            return ("the name needs at least one letter or digit from A to Z, or a number, to name the GitHub repository.", "");

        _status = "Checking git...";
        if (Run("git", "--version").Code != 0) return ("git was not found. Install it from https://git-scm.com, then restart the editor.", "");
        if (Run("git", "config", "--get", "user.name") is not { Code: 0 } user || user.Output.Trim().Length == 0)
            return ("git does not know your name. Run: git config --global user.name \"Your Name\"", "");
        if (Run("git", "config", "--get", "user.email") is not { Code: 0 } email || email.Output.Trim().Length == 0)
            return ("git does not know your email address. Run: git config --global user.email \"you@example.com\"", "");
        if (Run("git", "lfs", "version").Code != 0) return ("Git LFS was not found. Install it from https://git-lfs.com, then restart the editor.", "");
        _ownSshCommand = Run("git", "config", "--get", "core.sshCommand").Code == 0;

        _status = "Checking GitHub...";
        if (Run("gh", "--version").Code != 0) return ("the GitHub CLI (gh) was not found. Install it from https://cli.github.com, then restart the editor.", "");
        var auth = Run("gh", "auth", "status", "--hostname", "github.com");
        if (auth.Code != 0) return (("the GitHub CLI is not signed in (or GitHub cannot be reached). Run: gh auth login\n" + auth.Output.Trim()).TrimEnd(), "");
        var who = Run("gh", "api", "user", "--jq", ".login");
        string login = who.Output.Trim();
        if (who.Code != 0 || login.Length == 0 || !login.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return ("could not read your GitHub account: " + login, "");

        // Only GitHub saying that there is no such repository will do: any other failure proves nothing
        var existing = Run("gh", "repo", "view", $"{login}/{repository}", "--json", "name");
        if (existing.Code == 0)
            return ($"the repository {login}/{repository} already exists, and it will not be touched. Choose another project name.", "");
        if (!existing.Output.Contains("Could not resolve to a Repository", StringComparison.OrdinalIgnoreCase))
            return ($"could not check whether {login}/{repository} already exists: {existing.Output.Trim()}", "");
        return (null, login);
    }

    /// <summary>Commits the new project and pushes it. Returns null, or what failed and how to finish by hand.</summary>
    private string? Publish(string folder, string login, string repository)
    {
        (int Code, string Output) Git(TimeSpan timeout, params string[] args) => _run("git", folder, timeout, args);
        string here = $"in the folder \"{folder}\"";
        string create = $"gh repo create {login}/{repository} --private --source . --remote origin";
        const string push = "git lfs push --all origin main\ngit push -u origin main";

        _status = "Creating the git repository...";
        string ignore = Path.Combine(folder, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, VersionControl.DefaultIgnore);
        // Before the first "git add": a file added earlier would be stored whole, not with LFS
        File.WriteAllText(Path.Combine(folder, ".gitattributes"), Attributes());

        var local = new List<string[]>
        {
            new[] { "init", "-b", "main" },
            new[] { "lfs", "install", "--local" },
            // For this repository only: git signs in to GitHub with the GitHub CLI's account ("" drops the other helpers)
            new[] { "config", "--local", "--add", "credential.https://github.com.helper", "" },
            new[] { "config", "--local", "--add", "credential.https://github.com.helper", "!gh auth git-credential" },
            new[] { "add", "-A" },
            new[] { "commit", "-m", "Initial commit" },
        };
        foreach (var step in local)
        {
            var result = Git(Quick, step);
            if (result.Code != 0 && step[0] == "init")   // git older than 2.28 has no -b
                result = Git(Quick, "init") is { Code: 0 } ? Git(Quick, "symbolic-ref", "HEAD", "refs/heads/main") : result;
            if (result.Code != 0)
                return $"The project was created, but not put under version control: \"git {string.Join(' ', step)}\" failed.\n" +
                       $"{result.Output.Trim()}\nNothing was sent to GitHub. Once that is fixed, run {here}:\n" +
                       $"git init -b main\ngit lfs install --local\ngit add -A\ngit commit -m \"Initial commit\"\n{create}\n{push}";
        }

        _status = $"Creating the private repository {login}/{repository}...";
        var created = _run("gh", folder, Upload, new[] { "repo", "create", $"{login}/{repository}", "--private", "--source", folder, "--remote", "origin" });
        if (created.Code != 0)
            return $"The project and its local repository are ready, but GitHub did not create {login}/{repository}:\n{created.Output.Trim()}\n" +
                   $"To try again, run {here}:\n{create}\n{push}\n" +
                   $"If GitHub says that it exists by now, check that it is yours and empty, then replace the first line with:\n" +
                   $"git remote add origin https://github.com/{login}/{repository}.git";

        _status = "Sending the files to GitHub...";
        var sent = Git(Upload, "lfs", "push", "--all", "origin", "main");
        if (sent.Code == 0) sent = Git(Upload, "push", "-u", "origin", "main");
        if (sent.Code != 0)
            return $"The private repository {login}/{repository} was created, but the push failed:\n{sent.Output.Trim()}\n" +
                   $"To try again, run {here}:\n{push}";
        return null;
    }

    /// <summary>The .gitattributes of a new project.</summary>
    internal static string Attributes()
    {
        var text = new StringBuilder("# Large files are stored with Git LFS\n");
        foreach (var extension in LargeFiles)
        {
            // [pP][nN][gG]: git matches these patterns case by case on Linux
            text.Append("*.");
            foreach (char c in extension)
                if (char.IsAsciiLetter(c)) text.Append('[').Append(c).Append(char.ToUpperInvariant(c)).Append(']');
                else text.Append(c);
            text.Append(" filter=lfs diff=lfs merge=lfs -text\n");
        }
        return text.ToString();
    }

    /// <summary>Nothing may stop to ask for a password: there may be no terminal, and nobody watching one.</summary>
    private Dictionary<string, string?> Environment()
    {
        var variables = new Dictionary<string, string?>
        {
            ["GCM_INTERACTIVE"] = "never", ["GIT_ASKPASS"] = "", ["SSH_ASKPASS"] = "",
            ["GH_PROMPT_DISABLED"] = "1", ["GH_NO_UPDATE_NOTIFIER"] = "1", ["GH_HOST"] = "github.com",
            // A connection that stalls is given up
            ["GIT_HTTP_LOW_SPEED_LIMIT"] = "1000", ["GIT_HTTP_LOW_SPEED_TIME"] = "120",
            ["GIT_DIR"] = null, ["GIT_WORK_TREE"] = null, ["GIT_INDEX_FILE"] = null,
        };
        if (!_ownSshCommand && System.Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") == null && System.Environment.GetEnvironmentVariable("GIT_SSH") == null)
            variables["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        return variables;
    }
}
