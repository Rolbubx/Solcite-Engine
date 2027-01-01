using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SolciteHub.Core;

namespace SolciteHub;

public partial class MainWindow : Window
{
    private readonly HubPaths _paths;
    private readonly HubState _state;
    private readonly ProjectLibrary _library;
    private readonly EditorInstalls _editors;
    private readonly Releases _releases;
    private readonly SourceBuilder _builder;
    private readonly Dotnet _dotnet;
    private readonly SelfUpdate _selfUpdate;
    private EditorRelease? _hubUpdate;
    private bool _updatingHub;
    private bool _updatingAll;
    private bool _updateFailed;
    private News? _news;

    private List<ProjectRow> _projects = new();
    private List<EditorInstall> _installs = new();
    private List<ReleaseRow> _available = new();
    private bool _installingDotnet;
    private CancellationTokenSource? _joining;
    private bool _loadingReleases;

    public MainWindow() : this(HubPaths.ForCurrentUser()) { }

    public MainWindow(HubPaths paths)
    {
        InitializeComponent();
        _paths = paths;
        _state = HubState.Load(paths);
        _library = new ProjectLibrary(paths, _state);
        _editors = new EditorInstalls(paths, _state);
        _releases = new Releases(paths);
        _builder = new SourceBuilder(paths, _releases);
        _dotnet = new Dotnet(paths);
        _selfUpdate = new SelfUpdate(paths);
        _selfUpdate.CleanUp();
        HubVersion.Text = $"Version {SelfUpdate.CurrentVersion}";
        UpdateAllButton.Click += async (_, _) => await UpdateAllClickedAsync();
        AutoUpdateBox.IsChecked = _state.AutoUpdate;
        AutoUpdateBox.Click += async (_, _) => await AutoUpdateClickedAsync();
        LicenseButton.IsVisible = _state.NewLicense != null;
        LicenseButton.Click += (_, _) => ReadNewLicense();

        Search.TextChanged += (_, _) => ShowProjects();
        AddButton.Click += async (_, _) => await AddProjectAsync();
        NewButton.Click += (_, _) => ShowForm(NewPanel.IsVisible ? null : NewPanel);
        FirstProjectButton.Click += (_, _) => { ShowForm(NewPanel); NewName.Focus(); };
        CancelNewButton.Click += (_, _) => ShowForm(null);
        JoinButton.Click += (_, _) => ShowForm(JoinPanel.IsVisible ? null : JoinPanel);
        CancelJoinButton.Click += (_, _) => ShowForm(null);
        JoinNowButton.Click += async (_, _) => await JoinAsync();
        foreach (var box in new[] { JoinId, JoinPasskey, JoinAddress })
            box.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await JoinAsync(); };
        BrowseButton.Click += async (_, _) => { if (await PickFolderAsync("Where to create the project") is { } f) NewLocation.Text = f; };
        CreateButton.Click += async (_, _) => await CreateProjectAsync();
        HideLogButton.Click += (_, _) => LogPanel.IsVisible = false;
        LocateButton.Click += async (_, _) => await LocateInstallAsync();
        RefreshButton.Click += async (_, _) => { Reload(); await Task.WhenAll(LoadReleasesAsync(), LoadNewsAsync()); };
        UpdateButton.Click += async (_, _) => await UpdateAsync();
        NewsLink.Click += (_, _) => OpenNewsLink();
        CloseNewsButton.Click += (_, _) => CloseNews();
        AddHandler(DragDrop.DropEvent, OnDrop);

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents)) documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        NewLocation.Text = Path.Combine(documents, "SolciteProjects");

        if (SelfUpdate.IsPackaged && Environment.ProcessPath is { } program) AddShortcuts(program);

        Reload();
        // Back from the editor: new pictures, versions and projects
        Activated += (_, _) => Reload();
        Opened += async (_, _) =>
        {
            await LoadReleasesAsync();
            // Not after a failed Hub update: the message would be lost, and it would fail again
            if (_state.AutoUpdate && !_updateFailed) await UpdateAllAsync();
        };
        Opened += async (_, _) => await LoadNewsAsync();
    }

    // A shortcut that cannot be made (a locked desktop, a policy) never keeps the Hub from starting
    private void AddShortcuts(string program)
    {
        try { Shortcuts.Ensure(_paths, _state, program); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    // ---- lists ----------------------------------------------------------------------------------

    private void Reload() => Try(() =>
    {
        _editors.DeleteClosed();
        // The releases know best: one may have been marked or unmarked as a beta since it was installed
        _installs = _editors.Find()
            .Select(i => _available.FirstOrDefault(r => r.Release.Version == i.Version) is { } r ? i with { Channel = r.Release.Channel } : i)
            .OrderByDescending(i => i.Order)
            .ToList();
        InstallList.ItemsSource = _installs.Select(i => new InstallRow(i, _editors.IsDefault(i))).ToList();
        NoInstalls.IsVisible = _installs.Count == 0;
        foreach (var row in _available.Where(r => !r.Busy)) row.Installed = _installs.Any(i => i.Version == row.Release.Version);

        _projects = _library.Load()
            .Select(p => new ProjectRow(p, ProjectRow.LoadThumbnail(p.ThumbnailFile), _installs.Count > 0))
            .ToList();
        ShowProjects();
        ShowUpdate();
    });

    /// <summary>The Update button: there when a release is newer than every install.</summary>
    private void ShowUpdate()
    {
        var update = EditorInstalls.Update(_installs, _available.Select(r => r.Release));
        // Not during an install: it would start a second one
        UpdateButton.IsVisible = update != null && !_available.Any(r => r.Busy);
        ShowUpdateAll();
        if (update == null) return;
        UpdateButton.Content = $"Update to {update.Version}";
        ToolTip.SetTip(UpdateButton, EditorInstalls.Replaced(_installs) is { } old
            ? $"Installs SolciteEngine {update.Version}, then deletes {old.Version} from this computer"
            : $"Installs SolciteEngine {update.Version}. {EditorInstalls.Current(_installs)!.Version} stays: the Hub did not install it");
    }

    private void ShowProjects()
    {
        string search = Search.Text?.Trim() ?? "";
        var shown = _projects.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                         || p.Path.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        ProjectList.ItemsSource = shown;
        NoProjects.IsVisible = _projects.Count == 0;
        NoMatch.IsVisible = _projects.Count > 0 && shown.Count == 0;
    }

    private async Task LoadReleasesAsync()
    {
        // Retries take a while: a click on Refresh meanwhile must not start a second load
        if (_loadingReleases || _available.Any(r => r.Busy)) return;
        _loadingReleases = true;
        ReleaseStatus.Text = "Looking for releases on GitHub...";
        ReleaseStatus.IsVisible = true;
        try
        {
            var releases = await _releases.ListAsync(() =>
            {
                ReleaseStatus.Text = "GitHub is not answering, trying again...";
                ReleaseStatus.IsVisible = true;
            });
            ShowLoadedReleases(releases);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            ShowReleasesError(e);
        }
        finally
        {
            _loadingReleases = false;
        }
    }

    private void ShowLoadedReleases(List<EditorRelease> releases)
    {
        // An install may have started from the list on screen: replacing its row would lose its progress
        if (_available.Any(r => r.Busy)) { ReleaseStatus.IsVisible = false; return; }
        ShowReleases(releases);
        ShowHubUpdate(SelfUpdate.IsPackaged ? SelfUpdate.Newer(SelfUpdate.CurrentVersion, releases) : null);
    }

    /// <summary>Without GitHub the last list it gave stays usable, and says how old it is.</summary>
    internal void ShowReleasesError(Exception error)
    {
        string reason = error switch
        {
            HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests } =>
                "GitHub refused the request (too many in the last hour, perhaps)",
            HttpRequestException { StatusCode: { } status } => $"GitHub is not answering (error {(int)status})",
            HttpRequestException => "GitHub cannot be reached (check your connection)",
            TaskCanceledException => "GitHub took too long to answer",
            _ => "GitHub sent a list the Hub cannot read"
        };
        var saved = _releases.Remembered();
        if (saved is { } last && !_available.Any(r => r.Busy)) ShowLoadedReleases(last.Releases);
        ReleaseStatus.Text = saved is { } list
            ? $"{reason}. This is the list from {list.SavedUtc.ToLocalTime():g}. Click Refresh to try again."
            : $"{reason}. Click Refresh to try again.";
        ReleaseStatus.IsVisible = true;
    }

    /// <summary>The stable versions in sight, the others folded under their type.</summary>
    private void ShowReleaseLists()
    {
        var stable = _available.Where(r => r.Release.Channel == ReleaseChannel.Stable).ToList();
        LatestList.ItemsSource = stable.Take(1).ToList();
        ReleaseList.ItemsSource = stable.Skip(1).ToList();
        OlderReleases.Header = $"Older versions ({stable.Count - 1})";
        OlderReleases.IsVisible = stable.Count > 1;
        PreviewList.ItemsSource = _available.Where(r => r.Release.Channel != ReleaseChannel.Stable)
            .GroupBy(r => r.Release.Channel)
            .OrderByDescending(g => g.Key)
            .Select(g => new ChannelGroup($"{ReleaseChannels.Label(g.Key)} versions ({g.Count()})", g.ToList()))
            .ToList();
        ReleaseStatus.Text = "No stable release yet.";
        ReleaseStatus.IsVisible = stable.Count == 0;
    }

    internal void ShowReleases(IEnumerable<EditorRelease> releases)
    {
        _available = releases.Select(r => new ReleaseRow(r, _installs.Any(i => i.Version == r.Version))).ToList();
        ShowReleaseLists();
        Reload();   // the types of the installs, and the Update button
    }

    // ---- what's new -----------------------------------------------------------------------------

    /// <summary>The banner is a bonus: offline, or without the file, the Hub just has none.</summary>
    private async Task LoadNewsAsync()
    {
        News? news;
        try { news = await WhatsNew.FetchAsync(); }
        catch (Exception e) when (IsExpected(e)) { return; }
        ShowNews(news);
        if (news?.Picture == null || !NewsBanner.IsVisible) return;
        try { ShowNewsPicture(news, await WhatsNew.FetchPictureAsync(news.Picture)); }
        catch (Exception e) when (IsExpected(e)) { }
    }

    internal void ShowNews(News? news)
    {
        if (news?.Id != _news?.Id) NewsPicture.Source = null;
        _news = news;
        NewsBanner.IsVisible = news != null && news.Id != _state.ClosedNews;
        if (news == null) return;
        NewsTitle.Text = news.Title;
        NewsLines.ItemsSource = news.Lines;
        NewsLink.IsVisible = news.Link != null;
        NewsLink.Content = news.LinkText;
        ToolTip.SetTip(NewsLink, news.Link?.ToString());
    }

    internal void ShowNewsPicture(News news, byte[] data)
    {
        if (news.Id != _news?.Id) return;   // newer news arrived while this one was downloading
        // A damaged or unknown format throws all sorts of things: the banner stays without its picture
        try { NewsPicture.Source = Bitmap.DecodeToWidth(new MemoryStream(data), 1600); }
        catch (Exception) { }
    }

    private void OpenNewsLink() => Try(() =>
    {
        if (_news?.Link is { } link) Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    });

    private void CloseNews() => Try(() =>
    {
        NewsBanner.IsVisible = false;
        _state.ClosedNews = _news?.Id;
        _state.Save(_paths);
    });

    // ---- projects -------------------------------------------------------------------------------

    private async Task AddProjectAsync()
    {
        if (await PickFolderAsync("Choose a project folder (it contains infos.json)") is { } folder) AddProject(folder);
    }

    private void AddProject(string folder) => Try(() =>
    {
        Say(_library.Add(folder), error: true);
        Reload();
    });

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        AddProject(Directory.Exists(path) ? path : Path.GetDirectoryName(path)!);
    }

    private Task CreateProjectAsync() => TryAsync(async () =>
    {
        string name = NewName.Text ?? "", location = (NewLocation.Text ?? "").Trim();
        if (ProjectLibrary.CheckNewProject(location, name) is { } error) { Say(error, error: true); return; }
        if (_editors.Pick(_installs, null) is not { } editor) { Say("Install an editor first (Installs).", error: true); return; }

        bool versionControl = NewVersionControl.IsChecked == true;
        if (versionControl && !EditorInstalls.SupportsVersionControl(editor))
        {
            Say($"SolciteEngine {editor.Version} cannot set up version control. Install a newer version (Installs) and set it as default, or uncheck Version Control.", error: true);
            return;
        }

        var (ready, dotnet) = await DotnetForAsync(editor);
        if (!ready) return;
        var arguments = EditorInstalls.NewProjectArguments(location, ProjectLibrary.CleanName(name), AnimationTile.IsChecked == true, versionControl);
        EditorInstalls.Start(editor, dotnet, arguments.ToArray());
        ShowForm(null);
        NewName.Text = "";
        NewVersionControl.IsChecked = false;
        Say(versionControl
            ? $"SolciteEngine {editor.Version} is creating the project and its private GitHub repository. Progress and problems show in its window."
            : $"SolciteEngine {editor.Version} is creating the project. It shows up here once opened.");
    });

    /// <summary>Shows the New project or the Join project form in place of the news, or neither.</summary>
    private void ShowForm(Control? form)
    {
        NewPanel.IsVisible = form == NewPanel;
        JoinPanel.IsVisible = form == JoinPanel;
        NewsArea.IsVisible = EmptyArea.IsVisible = form == null;
        _joining?.Cancel();
        if (form != JoinPanel) return;
        JoinProject.ItemsSource = _projects.Where(p => !p.Info.Missing).Select(p => new JoinChoice(p))
            .Prepend(new JoinChoice(null)).ToList();
        JoinProject.SelectedIndex = 0;
        JoinId.Focus();
    }

    /// <summary>Joins a project someone hosts: finds the host first, then starts the editor in the chosen project or a new one.</summary>
    private Task JoinAsync() => TryAsync(async () =>
    {
        if (_joining != null) return;
        if (JoinSession.Parse(JoinId.Text, JoinPasskey.Text, JoinAddress.Text, out var session) is { } problem) { Say(problem, error: true); return; }
        if (_editors.Pick(_installs, (JoinProject.SelectedItem as JoinChoice)?.Row?.Info.EngineVersion) is not { } editor)
        {
            Say("Install an editor first (Installs).", error: true);
            return;
        }
        var project = (JoinProject.SelectedItem as JoinChoice)?.Row;
        string location = (NewLocation.Text ?? "").Trim();
        if (project != null && !ProjectLibrary.IsProjectFolder(project.Path)) { Say("That project folder is gone.", error: true); return; }

        // Joining the same session again goes back to the project made the first time
        string? folder = project?.Path ?? session!.ProjectFolder(location);
        if (!ProjectLibrary.IsProjectFolder(folder))
        {
            if (ProjectLibrary.CheckNewProject(location, session!.ProjectName) is { } error) { Say(error, error: true); return; }
            folder = null;
        }

        var joining = _joining = new CancellationTokenSource();
        JoinNowButton.IsEnabled = false;
        try
        {
            Say(session!.Host == null ? $"Looking for {session.Id} on your network..." : $"Connecting to {session.Host}:{session.Port}...");
            var (unreachable, reached) = await session.ReachAsync(joining.Token);
            if (unreachable != null) { Say(unreachable, error: true); return; }

            var (ready, dotnet) = await DotnetForAsync(editor);
            joining.Token.ThrowIfCancellationRequested();
            if (!ready) return;
            var open = folder != null ? new List<string> { "--project", folder }
                : EditorInstalls.NewProjectArguments(location, session.ProjectName, animation: false, versionControl: false);
            EditorInstalls.Start(editor, dotnet, open.Concat(reached.Arguments).ToArray());
            if (project != null) _library.MarkOpened(project.Path);
            JoinPasskey.Text = "";
            ShowForm(null);
            Say($"Found the host. SolciteEngine {editor.Version} is joining {session.Id}: if it does not connect (a wrong passkey, for example), its Console tab says why.");
            Reload();
        }
        catch (OperationCanceledException) { Say(null); }
        finally
        {
            _joining = null;
            joining.Dispose();
            JoinNowButton.IsEnabled = true;
        }
    });

    private Task OpenAsync(ProjectRow row, EditorInstall? editor = null) => TryAsync(async () =>
    {
        editor ??= _editors.Pick(_installs, row.Info.EngineVersion);
        if (editor == null) { Say("Install an editor first (Installs).", error: true); return; }
        if (!ProjectLibrary.IsProjectFolder(row.Path)) { Say("That project folder is gone.", error: true); Reload(); return; }

        var (ready, dotnet) = await DotnetForAsync(editor);
        if (!ready) return;
        EditorInstalls.Start(editor, dotnet, "--project", row.Path);
        _library.MarkOpened(row.Path);
        Say(row.Info.EngineVersion is { } v && v != editor.Version
            ? $"Opening {row.Name} with {editor.Version} (it was last opened with {v})."
            : $"Opening {row.Name}...");
        Reload();
    });

    private async void OnOpenProject(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ProjectRow row) await OpenAsync(row);
    }

    private async void OnProjectDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ProjectRow { CanOpen: true } row) await OpenAsync(row);
    }

    private void OnProjectMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectRow row } button) return;
        var items = new List<Control>();
        if (row.CanOpen)
            items.Add(new MenuItem { Header = "Open with", ItemsSource = _installs.Select(i => Item($"SolciteEngine {i.Version}", async () => await OpenAsync(row, i))).ToList() });
        items.Add(Item("Show in file manager", () => ShowFolder(row.Path)));
        items.Add(Item("Remove from list (files stay)", () => Try(() => { _library.Remove(row.Path); Reload(); })));
        new MenuFlyout { ItemsSource = items }.ShowAt(button);
    }

    // ---- installs -------------------------------------------------------------------------------

    private async Task LocateInstallAsync()
    {
        if (await PickFolderAsync("Choose a folder that contains the editor") is not { } folder) return;
        Try(() =>
        {
            Say(_editors.Locate(folder), error: true);
            Reload();
        });
    }

    private void OnSetDefault(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InstallRow row) Try(() => { _editors.SetDefault(row.Install); Reload(); });
    }

    private void OnInstallMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: InstallRow row } button) return;
        var items = new List<Control> { Item("Show in file manager", () => ShowFolder(row.Folder)) };
        if (row.Install.Source == InstallSource.Located)
            items.Add(Item("Remove from list", () => RemoveInstall(row.Install)));
        if (row.Install.Source == InstallSource.Hub)
        {
            // Deleting takes a second click, inside the submenu
            items.Add(new MenuItem { Header = "Uninstall", ItemsSource = new[] { Item($"Delete {row.Install.Version} from this computer", () => RemoveInstall(row.Install)) } });
        }
        new MenuFlyout { ItemsSource = items }.ShowAt(button);
    }

    private void RemoveInstall(EditorInstall install) => Try(() =>
    {
        _editors.Remove(install);
        Reload();
    });

    private async void OnGet(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ReleaseRow { CanInstall: true } row) await GetAsync(row);
    }

    /// <summary>The window of a version, then the install the user picked there. Whether it succeeded.</summary>
    private async Task<bool> GetAsync(ReleaseRow row)
    {
        var releases = _available.Select(r => r.Release);
        var window = new GetWindow(row.Release, ReleaseDetails.Previous(row.Release, releases), _dotnet);
        var choice = await window.ShowDialog<GetChoice>(this);
        // The list may have been loaded again while the window was open
        row = _available.FirstOrDefault(r => r.Release.Version == row.Release.Version) ?? row;
        if (choice == GetChoice.Cancel || !row.CanInstall) return false;
        // They share the build log, and one build already takes the whole processor
        if (choice == GetChoice.Build && _available.Any(r => r.Busy)) { Say("Wait for the other install to finish first.", error: true); return false; }
        return await InstallAsync(row, choice == GetChoice.Build ? BuildEditorAsync : DownloadEditorAsync);
    }

    private void OnCancelInstall(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ReleaseRow { Busy: true } row) row.Work?.Cancel();
    }

    /// <summary>Installs the latest release in place of the newest install.</summary>
    private Task UpdateAsync() => TryAsync(async () =>
    {
        if (_available.Any(r => r.Busy)) { Say("Wait for the other install to finish first.", error: true); return; }
        Reload();   // what is installed may have changed since the button was shown
        if (EditorInstalls.Update(_installs, _available.Select(r => r.Release)) is not { } release) return;
        var old = EditorInstalls.Replaced(_installs);
        string kept = EditorInstalls.Current(_installs)!.Version;

        if (!await GetAsync(_available.First(r => r.Release == release))) return;
        if (_installs.FirstOrDefault(i => i.Source == InstallSource.Hub && i.Version == release.Version) is not { } installed) return;
        if (old == null)
        {
            Say($"SolciteEngine {release.Version} is installed. {kept} is still there: the Hub did not install it.");
            return;
        }

        try
        {
            Say(_editors.Retire(old, installed)
                ? $"Updated from SolciteEngine {old.Version} to {release.Version}."
                : StillOpen(release, old));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"SolciteEngine {release.Version} is installed, but {old.Version} could not be deleted (close it, then uninstall it): {e.Message}", error: true);
        }
        Reload();
    });

    /// <summary>Whether the install succeeded.</summary>
    private async Task<bool> InstallAsync(ReleaseRow row, Func<ReleaseRow, CancellationToken, Task> install)
    {
        using var work = new CancellationTokenSource();
        row.Work = work;
        ShowUpdate();
        Say(null);
        bool done = false;
        try
        {
            await install(row, work.Token);
            Say($"SolciteEngine {row.Release.Version} is installed.");
            done = true;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            Say("Install cancelled.");
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Say($"Could not install {row.Release.Version}: {ex.Message}", error: true);
        }
        row.Work = null;
        Reload();
        return done;
    }

    private async Task DownloadEditorAsync(ReleaseRow row, CancellationToken cancel)
    {
        row.Step = "Downloading the editor...";
        await _releases.InstallAsync(row.Release, new Progress<double>(p => row.Progress = p), cancel);
        // Better now than when a project is waiting. Without it the editor is installed all the same: opening a project asks again
        if (Dotnet.RequiredBy(Path.Combine(_paths.Editors, row.Release.Version)) is { } major)
            await EnsureDotnetAsync(DotnetKind.Runtime, major, "run this editor", row, cancel);
    }

    private async Task BuildEditorAsync(ReleaseRow row, CancellationToken cancel)
    {
        try
        {
            row.Step = "Downloading the source code...";
            string source = await _builder.DownloadAsync(row.Release, new Progress<double>(p => row.Progress = p), cancel);

            string dotnet = await EnsureDotnetAsync(DotnetKind.Sdk, SourceBuilder.RequiredSdk(source), "compile the editor", row, cancel)
                            ?? throw new OperationCanceledException("Compiling needs the .NET SDK.");

            row.Step = "Compiling (this can take a few minutes)...";
            Log.Text = "";
            LogTitle.Text = $"Building SolciteEngine {row.Release.Version}";
            LogPanel.IsVisible = true;
            await _builder.BuildAsync(row.Release, source, dotnet, line => Dispatcher.UIThread.Post(() => AddLog(line)), cancel);
            LogPanel.IsVisible = false;
        }
        finally
        {
            try { await _builder.CleanAsync(row.Release); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the next build of this version tries again
        }
    }

    private void AddLog(string line)
    {
        const int longest = 200_000;
        string text = Log.Text + line + "\n";
        Log.Text = text.Length > longest ? text[^longest..] : text;
        Log.CaretIndex = Log.Text.Length;   // scrolls to the end
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_installingDotnet || _available.Any(r => r.Busy))
        {
            e.Cancel = true;
            Say("An install is running: cancel it or wait for it to finish before closing.", error: true);
        }
        base.OnClosing(e);
    }

    // ---- the Hub itself -------------------------------------------------------------------------

    internal void ShowHubUpdate(EditorRelease? update)
    {
        if (_updatingHub) return;
        _hubUpdate = update;
        ShowUpdateAll();
    }

    internal void UpdateFailed(string error)
    {
        _updateFailed = true;
        Say($"Could not update the Hub (close its other windows and try again): {error}", error: true);
    }

    private bool Installing => _installingDotnet || _available.Any(r => r.Busy);

    /// <summary>The one button: there when the Hub or the editor has a newer release.</summary>
    private void ShowUpdateAll()
    {
        if (_updatingHub) return;   // it shows the download
        var editor = EditorInstalls.Update(_installs, _available.Select(r => r.Release));
        UpdateAllButton.IsVisible = (_hubUpdate != null || editor != null) && !_updatingAll && !Installing;
        UpdateAllButton.Content = "Update all";
        var what = new List<string>();
        if (_hubUpdate != null) what.Add($"Solcite Hub {_hubUpdate.Version} (the Hub restarts)");
        if (editor != null) what.Add($"SolciteEngine {editor.Version}");
        ToolTip.SetTip(UpdateAllButton, $"Installs {string.Join(" and ", what)}");
    }

    /// <summary>What has to be accepted before anything is updated without showing its license.</summary>
    private async Task<bool> AgreeToAutoUpdateAsync()
    {
        if (_state.AutoUpdate) return true;
        bool yes = await AskWindow.ShowAsync(this, "Update automatically?",
            "The Hub will check at each start, and install the newer Hub and editor on its own.\n\n" +
            "The SolciteEngine License can change from one version to the next. By turning this on, you agree that it may change, " +
            "and that each automatic update accepts the license of the version it installs, without showing it first. " +
            "The Hub tells you when the editor's license changed. You can turn this off at any time.",
            "I accept");
        if (yes)
        {
            _state.AutoUpdate = true;
            _state.Save(_paths);
        }
        AutoUpdateBox.IsChecked = _state.AutoUpdate;
        return yes;
    }

    private Task AutoUpdateClickedAsync() => TryAsync(async () =>
    {
        if (AutoUpdateBox.IsChecked != true)
        {
            _state.AutoUpdate = false;
            _state.Save(_paths);
        }
        else if (await AgreeToAutoUpdateAsync()) await UpdateAllAsync();
    });

    private Task UpdateAllClickedAsync() => TryAsync(async () =>
    {
        if (!await AgreeToAutoUpdateAsync()) return;
        _state.TriedHub = null;   // asked for: tried again even if it failed before
        await UpdateAllAsync();
    });

    /// <summary>
    /// The Hub first: it restarts, and the new one goes on with the editor. An editor that is open is not touched
    /// (<see cref="EditorInstalls.Retire"/>). Only called once the user agreed.
    /// </summary>
    private async Task UpdateAllAsync()
    {
        if (_updatingAll || Installing) return;
        _updatingAll = true;
        ShowUpdateAll();
        try
        {
            if (_hubUpdate is { } hub && _state.TriedHub != hub.Version)
            {
                bool restarting = false;
                await TryAsync(async () =>
                {
                    restarting = await UpdateHubAsync();
                });
                if (restarting) return;
            }
            await TryAsync(UpdateEditorAsync);
        }
        finally
        {
            _updatingAll = false;
            Reload();
        }
    }

    private async Task UpdateEditorAsync()
    {
        Reload();
        if (Installing || EditorInstalls.Update(_installs, _available.Select(r => r.Release)) is not { } release) return;
        var row = _available.First(r => r.Release == release);
        var previous = EditorInstalls.Current(_installs)!;
        var old = EditorInstalls.Replaced(_installs);
        // Installed already by the Installs page, beside an older one: nothing to download
        if (!row.CanInstall) return;
        Say($"Updating to SolciteEngine {release.Version}... (progress in Installs)");
        if (!await InstallAsync(row, DownloadEditorAsync)) return;
        if (_installs.FirstOrDefault(i => i.Source == InstallSource.Hub && i.Version == release.Version) is not { } installed) return;

        if (EditorInstalls.LicenseChanged(previous, installed))
        {
            _state.NewLicense = ReleaseDetails.LicenseUrl(release);
            _state.Save(_paths);
            LicenseButton.IsVisible = true;
        }
        if (old == null) Say($"SolciteEngine {release.Version} is installed. {previous.Version} is still there: the Hub did not install it.");
        else Say(_editors.Retire(old, installed)
            ? $"Updated from SolciteEngine {old.Version} to {release.Version}."
            : StillOpen(release, old));
    }

    private static string StillOpen(EditorRelease release, EditorInstall old) =>
        $"SolciteEngine {release.Version} is installed. {old.Version} is open: it is kept as SolciteOld until you close it.";

    private void ReadNewLicense() => Try(() =>
    {
        if (_state.NewLicense is { } url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        _state.NewLicense = null;
        _state.Save(_paths);
        LicenseButton.IsVisible = false;
    });

    /// <summary>Downloads the newer Hub, starts it and closes this one: it takes this one's place and opens again. Whether it did.</summary>
    private async Task<bool> UpdateHubAsync()
    {
        if (_hubUpdate is not { } release || Environment.ProcessPath is not { } program) return false;
        if (Installing) { Say("Wait for the install to finish first.", error: true); return false; }

        SelfUpdate.CheckWritable(program);
        _updatingHub = true;
        UpdateAllButton.IsVisible = true;
        UpdateAllButton.IsEnabled = false;
        try
        {
            UpdateAllButton.Content = "Downloading...";
            string unpacked = await _selfUpdate.DownloadAsync(release,
                new Progress<double>(p => { if (_updatingHub) UpdateAllButton.Content = $"Downloading {p:P0}"; }));
            // One may have started during the download: closing now would cut it off
            if (Installing) { Say("Wait for the install to finish, then update the Hub.", error: true); return false; }
            // Noted only once it is about to be applied: a download that failed is tried again at the next start
            _state.TriedHub = release.Version;
            _state.Save(_paths);
            Process.Start(SelfUpdate.ApplyStartInfo(unpacked, program, Environment.ProcessId))?.Dispose();
            Close();
            return true;
        }
        finally
        {
            _updatingHub = false;
            UpdateAllButton.IsEnabled = true;
            ShowUpdateAll();
        }
    }

    // ---- .NET -----------------------------------------------------------------------------------

    /// <summary>Whether this editor can start, and the .NET to start it on (null: it brings its own).</summary>
    private async Task<(bool Ready, string? Root)> DotnetForAsync(EditorInstall editor)
    {
        if (Dotnet.RequiredBy(editor.Folder) is not { } major) return (true, null);
        string? root = await EnsureDotnetAsync(DotnetKind.Runtime, major, $"run SolciteEngine {editor.Version}");
        return (root != null, root);
    }

    /// <summary>The folder of a .NET that will do. Asks to install one when there is none; null if the user said no.</summary>
    private async Task<string?> EnsureDotnetAsync(DotnetKind kind, int major, string purpose, ReleaseRow? row = null, CancellationToken cancel = default)
    {
        if (_dotnet.Find(kind, major) is { } found) return found;
        if (_installingDotnet) { Say(".NET is being installed: wait for it to finish.", error: true); return null; }

        _installingDotnet = true;
        try
        {
            string name = kind == DotnetKind.Sdk ? $".NET {major} SDK" : $".NET {major} runtime";
            string size = kind == DotnetKind.Sdk ? "a download of over 200 MB" : "a download of about 30 MB";
            if (row != null) row.Step = $"Waiting for the {name}...";
            if (!await AskWindow.ShowAsync(this, $"Install the {name}?",
                    $"It is needed to {purpose}, and it is not on this computer.\n\n" +
                    $"The Hub can get it from Microsoft ({size}). It goes in the Hub's own folder: no administrator rights, and nothing else on this computer changes.",
                    "Install .NET")) return null;

            cancel.ThrowIfCancellationRequested();
            if (row != null) row.Step = $"Downloading the {name}...";
            else Say($"Installing the {name}...");
            string root = await _dotnet.InstallAsync(kind, major, new Progress<double>(p =>
            {
                if (row != null) { if (row.Busy) row.Progress = p; }
                else if (_installingDotnet) Say(p < 1 ? $"Downloading the {name}: {p:P0}" : $"Unpacking the {name}...");
            }), cancel);
            return root;
        }
        finally
        {
            _installingDotnet = false;
        }
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private void ShowFolder(string folder) => Try(() =>
    {
        if (!Directory.Exists(folder)) { Say("That folder is gone.", error: true); return; }
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open");
        start.ArgumentList.Add(folder);
        Process.Start(start)?.Dispose();
    });

    private void Say(string? message, bool error = false)
    {
        Status.Text = message ?? "";
        Status.Foreground = error && message != null ? Avalonia.Media.Brushes.Salmon : Avalonia.Media.Brushes.LightGray;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (IsExpected(e)) { Say(e.Message, error: true); }
    }

    private async Task TryAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (IsExpected(e)) { Say(e.Message, error: true); }
    }

    /// <summary>What a full disk, a lost network, a locked file or a failed build throws, as opposed to a bug.</summary>
    private static bool IsExpected(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception
            or InvalidDataException or HttpRequestException or OperationCanceledException or BuildFailedException
            or System.Text.Json.JsonException or KeyNotFoundException;
}
