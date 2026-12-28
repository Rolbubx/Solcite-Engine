using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>
/// The first screen of the editor: pick a recent project, open a project folder (typed or dropped onto the window) or
/// create a new one. Once <see cref="Chosen"/> is set the window starts the editor on that project.
/// </summary>
public sealed class ProjectLauncher
{
    private const float CardWidth = 760f, CardHeight = 540f;

    private readonly Window _window;
    private readonly ProjectPaths? _sandbox = ProjectPaths.Locate();
    private List<RecentProjects.Entry> _recent = RecentProjects.Load();

    private int _tab;
    private string? _selected;       // a recent project's folder, or "" for the sandbox
    private string _openPath = "";
    private string _newName = "MyGame";
    private string _newLocation = ProjectPaths.DefaultLocation();
    private string _error = "";
    private int _newKind;   // 0 = Game, 1 = Animation
    private bool _versionControl;

    private GitHubSetup? _setup;
    private Task<VersionedProject>? _running;   // a project being created under version control
    private VersionedProject? _unfinished;      // created, but not all of it reached GitHub
    private ProjectPaths? _locked, _old;        // waiting for its key, or for the answer about converting it
    private string _key = "";
    private bool _closeWarned;

    public ProjectLauncher(Window window)
    {
        _window = window;
        if (_recent.Count == 0) _tab = 1;   // nothing to open yet: start on "New project"
        else _selected = _recent[0].Path;
    }

    /// <summary>Creates a project with version control at once, showing how it goes (<c>--new-project ... --version-control</c>).</summary>
    public void CreateVersioned(string location, string name, ProjectKind kind)
    {
        _tab = 1;
        _newLocation = location;
        _newName = name;
        _newKind = kind == ProjectKind.Animation ? 1 : 0;
        _versionControl = true;
        StartCreating();
    }

    /// <summary>
    /// True when a project cannot simply be opened: its key is not on this computer, or it has the folders of an older
    /// version and can be converted. The launcher asks, also for a project given with <c>--project</c> (Solcite Hub).
    /// </summary>
    public static bool HasQuestion(ProjectPaths project) => NeedsKey(project) || CanConvert(project);

    private static bool NeedsKey(ProjectPaths project) =>
        !project.IsLegacy && ProjectKeys.IdOf(project) != null && ProjectKeys.Load(project) == null;

    private static bool CanConvert(ProjectPaths project) =>
        project.IsLegacy && !project.IsEngineSandbox && ProjectConverter.Problem(project) == null;

    /// <summary>Asks what <see cref="HasQuestion"/> is about, then opens the project.</summary>
    public void Ask(ProjectPaths project)
    {
        _tab = 0;
        _selected = project.Root;
        Choose(project);
    }

    /// <summary>False while files are on their way to GitHub: the first attempt to close only warns.</summary>
    public bool ConfirmExit()
    {
        if (_running is not { IsCompleted: false } || _closeWarned) return true;
        _closeWarned = true;
        return false;
    }

    /// <summary>Said in the editor's console once the chosen project is open.</summary>
    public string? Announcement { get; private set; }

    /// <summary>The project to open; set when the user picked or created one.</summary>
    public ProjectPaths? Chosen { get; private set; }

    /// <summary>Set with <see cref="Chosen"/> when the user joins a collaboration session: the editor starts it at once.</summary>
    public string? JoinCommand { get; private set; }

    private string _joinId = "", _joinPasskey = "", _joinAddress = "";

    public void Draw(float deltaTime)
    {
        var g = _window.Ui.Gui;
        var size = _window.Viewport;
        if (_running is { IsCompleted: true }) FinishCreating();
        const WindowFlags background = WindowFlags.Fixed | WindowFlags.Panel | WindowFlags.NoScroll;
        if (g.Begin("LauncherBackground", new UiRect(0f, 0f, size.Width, size.Height), background)) { }
        g.End();

        float width = MathF.Min(CardWidth, size.Width - 32f), height = MathF.Min(CardHeight, size.Height - 32f);
        var card = new UiRect((size.Width - width) * 0.5f, (size.Height - height) * 0.5f, width, height);
        if (g.Begin("LauncherCard", card, WindowFlags.Fixed | WindowFlags.NoScroll))
        {
            g.Spacing(6f);
            g.Heading("SolciteEngine");
            g.TextDim("Open a project or create a new one.");
            g.Spacing(8f);

            if (_locked != null || _old != null)
            {
                if (_locked != null) DrawKeyPrompt(g);
                else DrawConvertPrompt(g);
                if (_error.Length > 0) g.TextStatus(_error, error: true);
                g.End();
                return;
            }

            if (_running != null || _unfinished != null)
            {
                DrawVersionControl(g, height);
                g.End();
                return;
            }

            _tab = g.TabBar("launchertabs", new[] { "Projects", "New project", "Join project" }, _tab, new[] { IconKind.Folder, IconKind.Plus, IconKind.Cloud });
            g.Spacing(8f);

            if (_tab == 0) DrawOpenTab(g, height);
            else if (_tab == 1) DrawNewTab(g);
            else DrawJoinTab(g);

            if (_error.Length > 0)
            {
                g.Spacing(6f);
                // What git or gh answered can be long: it scrolls instead of leaving the card
                if (_error.Length <= 160) g.TextStatus(_error, error: true);
                else
                {
                    if (g.BeginChild("launchererror", 72f)) g.TextStatus(_error, error: true);
                    g.EndChild();
                }
            }
        }
        g.End();
    }

    private void DrawOpenTab(Gui.Gui g, float cardHeight)
    {
        if (g.BeginChild("recentprojects", MathF.Max(120f, cardHeight - 300f)))
        {
            if (_recent.Count == 0 && _sandbox == null)
                g.TextWrapped("No projects yet. Create one in the \"New project\" tab, or open an existing project folder below.", dim: true);

            foreach (var entry in _recent)
            {
                if (g.Selectable($"{entry.Name}    {entry.Path}##recent{entry.Path}", _selected == entry.Path, IconKind.Folder, 30f))
                {
                    _selected = entry.Path;
                    _error = "";
                }
                if (g.LastItemDoubleClicked) OpenFolder(entry.Path);
            }

            if (_sandbox != null)
            {
                g.Spacing(4f);
                g.SeparatorText("Engine");
                if (g.Selectable($"SolciteEngine sandbox    {_sandbox.Root}##sandbox", _selected == "", IconKind.Cube, 30f))
                {
                    _selected = "";
                    _error = "";
                }
                if (g.LastItemDoubleClicked) Choose(_sandbox);
            }
        }
        g.EndChild();

        g.Spacing(6f);
        bool canOpen = _selected != null;
        if (g.Button("Join project...", 160f)) { _tab = 2; _error = ""; }
        g.SameLine();
        if (g.Button("Open selected project", 220f, canOpen ? ButtonStyle.Primary : ButtonStyle.Normal) && canOpen)
        {
            if (_selected == "" && _sandbox != null) Choose(_sandbox);
            else if (_selected != null) OpenFolder(_selected);
        }

        g.Spacing(8f);
        g.SeparatorText("Open a project folder");
        g.InputText("Folder", ref _openPath, "path to a Project-<name> folder (it contains infos.json)");
        if (g.Button("Open folder", 160f)) OpenFolder(_openPath);
        g.SameLine();
        g.TextDim("or drop the folder onto this window");
    }

    /// <summary>Join a session from the hub: the host's Project ID and passkey, working inside the project selected in the first tab.</summary>
    private void DrawJoinTab(Gui.Gui g)
    {
        g.TextWrapped("Ask the host for the Project ID and the passkey. You work in a new scene, 'Shared - <name>', that mirrors theirs, " +
                      "inside the project you select in the Projects tab (models, textures and scripts come from your own copy of it).", dim: true);
        g.Spacing(6f);
        string where = _selected == null ? "none selected" : _selected == "" ? "SolciteEngine sandbox"
            : _recent.FirstOrDefault(r => r.Path == _selected)?.Name ?? _selected;
        g.TextDim("Your project: " + where);
        g.Spacing(4f);
        g.InputText("Project ID", ref _joinId, "ABCD-name");
        g.InputText("Passkey", ref _joinPasskey, "4 digits");
        _joinPasskey = new string(_joinPasskey.Where(char.IsDigit).Take(4).ToArray());
        g.SeparatorText("Not on the same network?");
        g.InputText("Host address", ref _joinAddress, "203.0.113.5 or 10.8.0.2:8777");
        g.TextWrapped("Only needed over a VPN or the internet. Leave it empty on a LAN: the host is found by its ID.", dim: true);
        g.Spacing(8f);

        if (g.Button("Join", 200f, ButtonStyle.Primary))
        {
            string id = _joinId.Trim().Replace(' ', '-');
            if (id.Length == 0) _error = "Give the Project ID.";
            else if (_joinPasskey.Length != 4) _error = "The passkey is 4 digits.";
            else if (_selected == null) _error = "Select a project in the Projects tab first (or create one).";
            else
            {
                string host = _joinAddress.Trim().Replace(' ', '_');
                var project = _selected == "" ? _sandbox : ProjectPaths.Open(_selected, out _error);
                if (project != null)
                {
                    JoinCommand = $"join {(host.Length == 0 ? "auto" : host)} {id} {_joinPasskey}";
                    Choose(project);
                }
                else if (_error.Length == 0) _error = "That project could not be opened.";
            }
        }
    }

    private void DrawNewTab(Gui.Gui g)
    {
        g.SeparatorText("Type");
        _newKind = g.TabBar("newprojectkind", new[] { "Game", "Animation" }, _newKind, new[] { IconKind.Cube, IconKind.Camera });
        g.Spacing(4f);
        g.InputText("Name", ref _newName, _newKind == 1 ? "MyFilm" : "MyGame");
        g.InputText("Location", ref _newLocation, "folder that will contain the project");
        g.Spacing(4f);

        string clean = ProjectPaths.CleanName(_newName);
        g.TextDim(clean.Length == 0
            ? "The project folder will be created inside the location."
            : "Creates: " + Path.Combine(_newLocation.Trim(), ProjectPaths.FolderPrefix + clean));
        g.Spacing(8f);
        if (_newKind == 1)
            g.TextWrapped("An Animation project opens the editor with a single script, Sequenceur.cs, that moves the camera and the objects over " +
                          "time. Play previews it; Render draws every frame slowly at a higher resolution and gives you an .mp4 (needs ffmpeg).", dim: true);
        else
            g.TextWrapped("A project is a Project-<name> folder with infos.json, S_Assets (models, textures, sounds, prefabs), S_Scene " +
                          "(encrypted scenes and their scripts), S_Engine (shaders, what Save builds) and S_Project_Settings.", dim: true);
        g.Spacing(6f);
        g.Checkbox("Version Control", ref _versionControl);
        if (_versionControl)
        {
            string repository = GitHubSetup.RepositoryName(clean);
            g.TextWrapped("git with Git LFS, pushed to a new private GitHub repository" + (repository.Length == 0 ? "." : ": " + repository), dim: true);
        }
        g.Spacing(6f);

        if (g.Button("Create project", 200f, ButtonStyle.Primary))
        {
            if (_versionControl) StartCreating();
            else
            {
                var project = ProjectPaths.Create(_newLocation, _newName, _newKind == 1 ? ProjectKind.Animation : ProjectKind.Game, out string error);
                if (project != null) Choose(project);
                else _error = error;
            }
        }
    }

    private void StartCreating()
    {
        _error = "";
        _closeWarned = false;
        var setup = _setup = new GitHubSetup();
        var (location, name, kind) = (_newLocation, _newName, _newKind == 1 ? ProjectKind.Animation : ProjectKind.Game);
        _running = Task.Run(() => setup.CreateProject(location, name, kind));   // the network must not freeze the window
    }

    private void FinishCreating()
    {
        var task = _running!;
        _running = null;
        var result = task.IsCompletedSuccessfully ? task.Result
            : new VersionedProject(null, "Version control failed: " + task.Exception?.GetBaseException().Message);

        if (result.Project == null)
        {
            _error = result.Error;   // nothing was created: back to the form
            Log.Warn(result.Error);
        }
        else if (result.Error.Length == 0)
        {
            Announcement = $"Version control: the project is in the private GitHub repository {result.Repository}";
            Choose(result.Project);
        }
        else
        {
            _unfinished = result;
            RecentProjects.Add(result.Project);   // it stays listed even if the window is closed now
            Log.Warn(result.Error);
        }
    }

    private void DrawVersionControl(Gui.Gui g, float cardHeight)
    {
        if (_unfinished is not { Project: { } project })
        {
            g.TextWrapped(_setup!.Status);
            g.TextWrapped(_closeWarned ? "Still working. Close the window again to quit anyway." : "This can take a while. The editor opens when it is done.", dim: true);
            return;
        }

        if (g.BeginChild("versioncontrolerror", MathF.Max(120f, cardHeight - 160f)))
            g.TextStatus(_unfinished.Error, error: true);
        g.EndChild();
        g.Spacing(6f);
        if (g.Button("Open the project", 200f, ButtonStyle.Primary))
        {
            Announcement = _unfinished.Error;
            _unfinished = null;
            Choose(project);
        }
        g.SameLine();
        if (g.Button("Copy the message", 180f)) _window.ClipboardString = _unfinished?.Error ?? Announcement;
    }

    private void OpenFolder(string folder)
    {
        var project = ProjectPaths.Open(folder, out string error);
        if (project != null)
        {
            Choose(project);
            return;
        }
        _error = error;
        if (_recent.Any(r => string.Equals(r.Path, folder, StringComparison.OrdinalIgnoreCase)) && !Directory.Exists(folder))
        {
            RecentProjects.Remove(folder);
            _recent = RecentProjects.Load();
            _selected = _recent.Count > 0 ? _recent[0].Path : null;
        }
    }

    private void Choose(ProjectPaths project)
    {
        _error = "";
        _locked = _old = null;
        if (NeedsKey(project)) _locked = project;
        else if (CanConvert(project)) _old = project;
        else Chosen = project;
    }

    private void DrawKeyPrompt(Gui.Gui g)
    {
        g.TextWrapped($"The scenes of '{_locked!.Name}' are encrypted. Paste the project key to open it: on the computer that has it, " +
                      "open the project and use scene menu > Copy the project key.");
        g.Spacing(6f);
        g.InputText("Key", ref _key, ProjectKeys.Prefix + "...");
        g.Spacing(6f);
        if (g.Button("Open", 160f, ButtonStyle.Primary))
        {
            if (ProjectKeys.Import(_locked, _key) is { } problem) _error = problem;
            else
            {
                _key = "";
                Choose(_locked);
            }
        }
        g.SameLine();
        if (g.Button("Cancel", 120f)) { _locked = null; _error = ""; JoinCommand = null; }
    }

    private void DrawConvertPrompt(Gui.Gui g)
    {
        g.TextWrapped($"'{_old!.Name}' has the folders of an older version. Converting it gives each object its own file in S_Scene/, " +
                      "encrypted with a key kept on this computer.");
        g.TextWrapped("The whole project is copied to its backups folder first. Older versions of the editor cannot open a converted project, " +
                      "and what is already in its git history stays readable there.", dim: true);
        g.Spacing(6f);
        if (g.Button("Convert and open", 200f, ButtonStyle.Primary))
        {
            if (ProjectConverter.Convert(_old, out string message) is { } converted)
            {
                Announcement = message;
                Choose(converted);
            }
            else _error = message;
        }
        g.SameLine();
        if (g.Button("Open as it is", 160f)) { Chosen = _old; _old = null; _error = ""; }
        g.SameLine();
        if (g.Button("Cancel", 120f)) { _old = null; _error = ""; JoinCommand = null; }
    }

    /// <summary>A folder dropped onto the window opens as a project.</summary>
    public void OnFileDrop(string[] files)
    {
        if (_running != null || _unfinished != null || _locked != null || _old != null) return;
        foreach (var file in files)
        {
            string folder = Directory.Exists(file) ? file : Path.GetDirectoryName(file) ?? file;
            if (string.Equals(Path.GetFileName(file), ProjectPaths.ProjectFileName, StringComparison.OrdinalIgnoreCase) || Directory.Exists(file))
            {
                OpenFolder(folder);
                return;
            }
        }
        _error = "Drop a project folder (it contains infos.json).";
    }
}
