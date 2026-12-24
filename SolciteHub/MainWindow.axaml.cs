using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SolciteHub.Core;

namespace SolciteHub;

public partial class MainWindow : Window
{
    private readonly HubPaths _paths;
    private readonly HubState _state;
    private readonly ProjectLibrary _library;
    private readonly EditorInstalls _editors;
    private readonly Releases _releases;

    private List<ProjectRow> _projects = new();
    private List<EditorInstall> _installs = new();
    private List<ReleaseRow> _available = new();

    public MainWindow() : this(HubPaths.ForCurrentUser()) { }

    public MainWindow(HubPaths paths)
    {
        InitializeComponent();
        _paths = paths;
        _state = HubState.Load(paths);
        _library = new ProjectLibrary(paths, _state);
        _editors = new EditorInstalls(paths, _state);
        _releases = new Releases(paths);

        Search.TextChanged += (_, _) => ShowProjects();
        AddButton.Click += async (_, _) => await AddProjectAsync();
        NewButton.Click += (_, _) => NewPanel.IsVisible = !NewPanel.IsVisible;
        CancelNewButton.Click += (_, _) => NewPanel.IsVisible = false;
        BrowseButton.Click += async (_, _) => { if (await PickFolderAsync("Where to create the project") is { } f) NewLocation.Text = f; };
        CreateButton.Click += (_, _) => CreateProject();
        LocateButton.Click += async (_, _) => await LocateInstallAsync();
        RefreshButton.Click += async (_, _) => { Reload(); await LoadReleasesAsync(); };
        AddHandler(DragDrop.DropEvent, OnDrop);

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents)) documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        NewLocation.Text = Path.Combine(documents, "SolciteProjects");

        Reload();
        // Back from the editor: new pictures, versions and projects
        Activated += (_, _) => Reload();
        Opened += async (_, _) => await LoadReleasesAsync();
    }

    // ---- lists ----------------------------------------------------------------------------------

    private void Reload() => Try(() =>
    {
        _installs = _editors.Find();
        InstallList.ItemsSource = _installs.Select(i => new InstallRow(i, _editors.IsDefault(i))).ToList();
        NoInstalls.IsVisible = _installs.Count == 0;
        foreach (var row in _available.Where(r => !r.Busy)) row.Installed = _installs.Any(i => i.Version == row.Release.Version);

        _projects = _library.Load()
            .Select(p => new ProjectRow(p, ProjectRow.LoadThumbnail(p.ThumbnailFile), _installs.Count > 0))
            .ToList();
        ShowProjects();
    });

    private void ShowProjects()
    {
        string search = Search.Text?.Trim() ?? "";
        var shown = _projects.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                         || p.Path.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        ProjectList.ItemsSource = shown;
        NoProjects.IsVisible = shown.Count == 0;
    }

    private async Task LoadReleasesAsync()
    {
        if (_available.Any(r => r.Busy)) return;
        ReleaseStatus.Text = "Looking for releases on GitHub...";
        ReleaseStatus.IsVisible = true;
        try
        {
            var releases = await _releases.ListAsync();
            _available = releases.Select(r => new ReleaseRow(r, _installs.Any(i => i.Version == r.Version))).ToList();
            ReleaseList.ItemsSource = _available;
            ReleaseStatus.Text = "No editor package for this system.";
            ReleaseStatus.IsVisible = _available.Count == 0;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            ReleaseStatus.Text = $"Could not get the releases: {e.Message}";
        }
    }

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

    private void CreateProject() => Try(() =>
    {
        string name = NewName.Text ?? "", location = (NewLocation.Text ?? "").Trim();
        if (ProjectLibrary.CheckNewProject(location, name) is { } error) { Say(error, error: true); return; }
        if (_editors.Pick(_installs, null) is not { } editor) { Say("Install an editor first (Installs).", error: true); return; }

        var arguments = new List<string> { "--new-project", location, ProjectLibrary.CleanName(name) };
        if (NewType.SelectedIndex == 1) arguments.Add("--animation");
        EditorInstalls.Start(editor, arguments.ToArray());
        NewPanel.IsVisible = false;
        NewName.Text = "";
        Say($"SolciteEngine {editor.Version} is creating the project. It shows up here once opened.");
    });

    private void Open(ProjectRow row, EditorInstall? editor = null) => Try(() =>
    {
        editor ??= _editors.Pick(_installs, row.Info.EngineVersion);
        if (editor == null) { Say("Install an editor first (Installs).", error: true); return; }
        if (!ProjectLibrary.IsProjectFolder(row.Path)) { Say("That project folder is gone.", error: true); Reload(); return; }

        EditorInstalls.Start(editor, "--project", row.Path);
        _library.MarkOpened(row.Path);
        Say(row.Info.EngineVersion is { } v && v != editor.Version
            ? $"Opening {row.Name} with {editor.Version} (it was last opened with {v})."
            : $"Opening {row.Name}...");
        Reload();
    });

    private void OnOpenProject(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ProjectRow row) Open(row);
    }

    private void OnProjectDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ProjectRow { CanOpen: true } row) Open(row);
    }

    private void OnProjectMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectRow row } button) return;
        var items = new List<Control>();
        if (row.CanOpen)
            items.Add(new MenuItem { Header = "Open with", ItemsSource = _installs.Select(i => Item($"SolciteEngine {i.Version}", () => Open(row, i))).ToList() });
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

    private async void OnInstall(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not ReleaseRow { CanInstall: true } row) return;
        row.Busy = true;
        row.Progress = 0;
        try
        {
            await _releases.InstallAsync(row.Release, new Progress<double>(p => row.Progress = p));
            Say($"SolciteEngine {row.Release.Version} is installed.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Say($"Could not install {row.Release.Version}: {ex.Message}", error: true);
        }
        row.Busy = false;
        Reload();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_available.Any(r => r.Busy))
        {
            e.Cancel = true;
            Say("An install is running: wait for it to finish before closing.", error: true);
        }
        base.OnClosing(e);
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                    or NotSupportedException or Win32Exception)
        {
            Say(e.Message, error: true);
        }
    }
}
