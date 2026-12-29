using SkiaSharp;
using SolciteEngine.Core;
using SolciteEngine.Gui;

namespace SolciteEngine.Editor;

/// <summary>
/// The Packages window: "My packages" on the left, the details of the chosen one on the right. Installing asks first (third-party
/// code), then puts the package in <c>Third-party/&lt;name&gt;</c> (see <see cref="ThirdPartyPackages"/>).
/// </summary>
public sealed partial class MapEditor
{
    private const float PackageListWidth = 270f, PackageRowHeight = 60f, PackageRounding = 5f;

    private bool _packagesOpen;
    private List<PackageRow> _packages = new();
    private DateTime _lastPackageScan = DateTime.MinValue;
    private string? _packageSelection;      // owner/name
    private PackageInfo? _packageToInstall; // the warning is open for this one
    private float _packageWarningHeight = 260f;
    private readonly Dictionary<string, SKImage?> _packagePreviews = new(StringComparer.OrdinalIgnoreCase);
    // What GitHub says of each package of the list, asked once each time the window is opened
    private readonly Dictionary<string, Task<GitHubPackages.Listing>> _packageListings = new(StringComparer.OrdinalIgnoreCase);
    private (string Repo, Task<GitHubPackages.Listing> Task)? _packageDownload;
    private (string Repo, string Why)? _packageProblem;
    private string _packageToAdd = "";

    private void DrawPackagesWindow()
    {
        FinishPackageDownload();
        if (!_packagesOpen)
        {
            _packageListings.Clear();
            return;
        }
        // Solcite Hub may have added to the list, and a pull may have brought packages
        if ((DateTime.Now - _lastPackageScan).TotalSeconds >= 2) RefreshPackages();

        var g = G;
        var vp = _window.Viewport;
        if (g.Begin("Packages", new UiRect(MathF.Max(20f, vp.X - 60f), vp.Y + 20f, 800f, 510f), WindowFlags.Title | WindowFlags.Movable | WindowFlags.Resizable))
        {
            float footer = g.Theme.ButtonHeight * 2f + g.Theme.ItemSpacing * 3f + 8f;
            float height = MathF.Max(120f, g.AvailableHeight - footer);
            g.SetNextItemWidth(PackageListWidth);
            g.BeginChild("packagelist", height);
            var title = g.Reserve(g.AvailableWidth - 6f, 28f).Deflate(6f, 0f);
            g.LabelRect(title, "My packages", g.Theme.Text, g.Theme.HeadingFontSize, FontWeight.SemiBold, TextAlign.Left);
            g.LabelRect(title, $"{_packages.Count(p => p.Installed != null)} installed", g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Right);
            if (_packages.Count == 0) g.TextWrapped("No package yet. Add one from GitHub below, or drop a SolcitePackage_*.zip on the editor.", dim: true);
            foreach (var row in _packages) DrawPackageRow(row);
            g.EndChild();

            // No frame: the details sit on the window itself, with some air around them
            g.SameLine(PackageListWidth + 16f);
            g.SetNextItemWidth(g.AvailableWidth - 12f);   // measured from the list, not from the 16
            g.BeginChild("packagedetails", height, border: false);
            if (_packages.FirstOrDefault(p => p.Repo == _packageSelection) is { } selected) DrawPackageDetails(selected);
            else if (_packages.Count > 0) g.TextWrapped("Choose a package on the left.", dim: true);
            g.EndChild();

            g.Spacing(4f);
            DrawPackageAdd();
            g.Spacing(4f);
            var line = g.Reserve(0f, g.Theme.ButtonHeight);
            g.LabelRect(line.Deflate(4f, 0f), "To make a package, right-click a folder in the Project panel.", g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Left);
            g.PlaceNext(new UiRect(line.Right - 84f, line.Y, 84f, line.Height));
            if (g.Button("Close")) _packagesOpen = false;
        }
        g.End();
        DrawPackageWarning();
    }

    private void RefreshPackages()
    {
        _lastPackageScan = DateTime.Now;
        var installed = Paths != null ? ThirdPartyPackages.Installed(Paths) : new List<InstalledPackage>();
        var listed = MyPackages.Load();
        foreach (var repo in listed.Concat(installed.Select(p => p.Repo)).Where(r => GitHubPackages.ParseRepo(r) != null))
            if (!_packageListings.ContainsKey(repo)) _packageListings[repo] = GitHubPackages.Look(repo);
        _packages = PackageRow.List(listed, ListedPackage, installed);
        if (_packages.All(p => p.Repo != _packageSelection)) _packageSelection = _packages.FirstOrDefault()?.Repo;
    }

    private PackageInfo? ListedPackage(string repo) =>
        _packageListings.TryGetValue(repo, out var task) && task.IsCompletedSuccessfully ? task.Result.Package : null;

    /// <summary>The box that adds a repository to My packages.</summary>
    private void DrawPackageAdd()
    {
        var g = G;
        var line = g.Reserve(0f, g.Theme.ButtonHeight);
        g.PlaceNext(new UiRect(line.X, line.Y, line.Width - 92f, line.Height));
        g.InputTextBare("##packageadd", ref _packageToAdd, "Add from GitHub: owner/name or the repository's address");
        g.PlaceNext(new UiRect(line.Right - 84f, line.Y, 84f, line.Height));
        if (!g.Button("Add") || _packageToAdd.Trim().Length == 0) return;
        if (GitHubPackages.ParseRepo(_packageToAdd) is not { } repo)
        {
            Say($"'{_packageToAdd.Trim()}' is not a GitHub repository: write owner/name or its address.", error: true);
            return;
        }
        try { MyPackages.Add(repo); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not add it to My packages: {e.Message}", error: true);
            return;
        }
        _packageToAdd = "";
        _packageSelection = repo;
        _packageListings.Remove(repo);
        RefreshPackages();
    }

    private void StartPackageDownload(string repo)
    {
        _packageProblem = null;
        _packageDownload = (repo, GitHubPackages.Download(repo));
    }

    /// <summary>A downloaded package is checked, then shown with its warning: the user still has to say yes.</summary>
    private void FinishPackageDownload()
    {
        if (_packageDownload is not { Task.IsCompleted: true } download) return;
        _packageDownload = null;
        var listing = download.Task.IsCompletedSuccessfully ? download.Task.Result
            : new GitHubPackages.Listing(null, download.Task.Exception?.GetBaseException().Message ?? "The download stopped.");
        string? why = listing.Package == null ? listing.Problem
            : PackageRules.WhyRefused(listing.Package) is { } reason ? $"{listing.Package.Name} cannot be installed: {reason}" : null;
        if (why != null)
        {
            _packageProblem = (download.Repo, why);
            Say(why, error: true);
            return;
        }
        _packagesOpen = true;
        _packageToInstall = listing.Package;
    }

    private void DrawPackageRow(PackageRow row)
    {
        var g = G;
        g.SetNextItemWidth(g.AvailableWidth - 6f);   // room for the scrollbar
        if (g.Selectable("##package" + row.Repo, row.Repo == _packageSelection, IconKind.None, PackageRowHeight)) _packageSelection = row.Repo;
        var rect = g.LastItemRect;

        if (row.Repo == _packageSelection) g.PanelRect(new UiRect(rect.X, rect.Y, 3f, rect.Height), g.Theme.Accent, 1.5f, SKColors.Transparent);

        var picture = new UiRect(rect.X + 10f, rect.Y + 8f, rect.Height - 16f, rect.Height - 16f);
        DrawPackagePreview(row, picture);

        float x = picture.Right + 10f, right = rect.Right - 10f;
        if (row.Installed != null)
        {
            // Quiet, tinted badges: the names stay what one reads first
            string badge = row.HasUpdate ? "Update" : "Installed";
            var color = row.HasUpdate ? g.Theme.AccentHover : Settings.LightMode ? new SKColor(24, 104, 40) : g.Theme.Success;
            float width = g.MeasureText(badge, g.Theme.SmallFontSize, FontWeight.Medium) + 14f;
            var chip = new UiRect(right - width, rect.CenterY - 9f, width, 18f);
            g.PanelRect(chip, row.Repo == _packageSelection ? g.Theme.Frame : color.WithAlpha(38), 9f, SKColors.Transparent);
            g.LabelRect(chip, badge, color, g.Theme.SmallFontSize, FontWeight.Medium, TextAlign.Center);
            right = chip.X - 6f;
        }
        g.LabelRect(new UiRect(x, rect.Y + 11f, right - x, 20f), row.Name, g.Theme.Text, g.Theme.FontSize, FontWeight.SemiBold, TextAlign.Left);
        g.LabelRect(new UiRect(x, rect.Y + 31f, right - x, 18f), row.Author, g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Left);
    }

    private void DrawPackagePreview(PackageRow row, UiRect rect)
    {
        var g = G;
        if (!_packagePreviews.TryGetValue(row.Repo, out var image))
            _packagePreviews[row.Repo] = image = row.Available?.Preview is { } data ? SKImage.FromEncodedData(data) : null;
        if (image != null)
        {
            g.ImageRect(rect, image, SKColors.White, PackageRounding);
            return;
        }
        g.PanelRect(rect, g.Theme.Button, PackageRounding, SKColors.Transparent);
        g.LabelRect(rect, row.Name[..1].ToUpperInvariant(), g.Theme.TextDim, rect.Height * 0.45f, FontWeight.SemiBold, TextAlign.Center);
    }

    private void DrawPackageDetails(PackageRow row)
    {
        var g = G;
        var (package, installed) = (row.Available, row.Installed);

        var header = g.Reserve(0f, 104f);
        DrawPackagePreview(row, new UiRect(header.X, header.Y, 104f, 104f));
        float x = header.X + 120f, width = header.Right - x;
        g.LabelRect(new UiRect(x, header.Y + 2f, width, 26f), row.Name, g.Theme.Text, 19f, FontWeight.SemiBold, TextAlign.Left);
        g.LabelRect(new UiRect(x, header.Y + 30f, width, 18f), $"by {row.Author}", g.Theme.Text, g.Theme.FontSize, FontWeight.Regular, TextAlign.Left);
        g.LabelRect(new UiRect(x, header.Y + 49f, width, 16f), row.IsLocal ? "Package file" : $"github.com/{row.Repo}", g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Left);
        DrawPackageActions(row, x, header.Bottom - g.Theme.ButtonHeight);
        g.Spacing(10f);

        string description = package?.Description ?? installed?.Description ?? "";
        if (description.Length > 0) g.TextWrapped(description);
        if (!row.IsLocal && _packageListings.TryGetValue(row.Repo, out var asked))
        {
            if (!asked.IsCompleted) g.TextWrapped("Asking GitHub...", dim: true);
            else if (asked.IsCompletedSuccessfully && asked.Result.Problem.Length > 0)
            {
                g.Spacing(6f);
                DrawPackageNotice(asked.Result.Problem, g.Theme.Warning);
                if (g.Button("Try again")) _packageListings.Remove(row.Repo);
            }
        }
        if (_packageProblem is { } problem && problem.Repo == row.Repo)
        {
            g.Spacing(6f);
            DrawPackageNotice(problem.Why, g.Theme.Danger);
        }
        if (package == null && installed == null) return;

        string license = package?.License ?? installed!.License, art = package?.ArtLicense ?? installed!.ArtLicense;
        g.Spacing(8f);
        g.SeparatorText("Details");
        if (row.IsLocal && license.Length == 0 && art.Length == 0) { }
        else if (art.Length > 0)
        {
            g.LabelValue("Code licence", LicenceName(license));
            g.LabelValue("Art licence", LicenceName(art));
        }
        else g.LabelValue("Licence", LicenceName(license));
        if ((package?.Version ?? installed!.Version).Length > 0) g.LabelValue("Version", package?.Version ?? installed!.Version);
        if (row.HasUpdate) g.LabelValue("Installed version", installed!.Version);

        var files = package is { Files.Count: > 0 }
            ? package.Files.Select(f => (f.Path, Size: FormatSize(f.Data.Length))).ToList()
            : installed?.Files.Select(f => (Path: f, Size: "")).ToList() ?? new();
        if (files.Count == 0) return;
        g.Spacing(8f);
        g.SeparatorText($"Files ({files.Count})");
        foreach (var (path, size) in files)
        {
            var line = g.Reserve(0f, 20f);
            g.LabelRect(line with { Width = line.Width - 70f }, path, g.Theme.Text, g.Theme.FontSize, FontWeight.Regular, TextAlign.Left);
            g.LabelRect(line, size, g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Right);
        }

        static string LicenceName(string id) => PackageRules.FindLicence(id)?.Name ?? (id.Length > 0 ? id : "none");
        static string FormatSize(int bytes) => bytes < 1024 ? $"{bytes} B" : FormattableString.Invariant($"{bytes / 1024.0:0.#} KB");
    }

    /// <summary>The buttons, at (<paramref name="x"/>, <paramref name="y"/>) in the header, or below it why there are none.</summary>
    private void DrawPackageActions(PackageRow row, float x, float y)
    {
        var g = G;
        string? notice = null;
        var color = g.Theme.Warning;
        if (Paths == null) notice = "Open a project to install packages.";
        else if (Playing) notice = "Stop playing to install or remove packages.";
        else
        {
            if (_packageDownload?.Repo == row.Repo) (notice, color) = ("Downloading...", g.Theme.Accent);
            else if (row.Available != null && (row.Installed == null || row.HasUpdate) && _packageDownload == null)
            {
                g.PlaceNext(new UiRect(x, y, 160f, g.Theme.ButtonHeight));
                if (g.Button(row.Installed == null ? "Install [Third-party]" : "Update [Third-party]", 0f, ButtonStyle.Primary)) StartPackageDownload(row.Repo);
                x += 168f;
            }
            if (row.Installed == null && !row.IsLocal)
            {
                g.PlaceNext(new UiRect(x, y, 130f, g.Theme.ButtonHeight));
                if (g.Button("Take off the list"))
                {
                    try { MyPackages.Remove(row.Repo); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, error: true); }
                    RefreshPackages();
                }
            }
            if (row.Installed != null)
            {
                g.PlaceNext(new UiRect(x, y, 96f, g.Theme.ButtonHeight));
                if (g.IconTextButton(IconKind.Trash, "Remove")) RemovePackage(row.Installed);
                g.Tooltip("Moves the package's files to backups/Trash in the project.");
            }
        }
        if (notice == null) return;
        g.Spacing(10f);
        DrawPackageNotice(notice, color);
    }

    /// <summary>Wrapped text with a coloured bar on its left.</summary>
    private void DrawPackageNotice(string text, SKColor color)
    {
        var g = G;
        float top = g.Reserve(0f, 1f).Y;
        g.Indent(12f);
        g.TextWrapped(text);
        g.Unindent(12f);
        var last = g.LastItemRect;
        g.PanelRect(new UiRect(last.X - 12f, top + 3f, 3f, last.Bottom - top - 3f), color, 1.5f, SKColors.Transparent);
    }

    // ---- the warning -----------------------------------------------------------------------------

    /// <summary>"This is third-party": in front of everything, until the user installs or cancels.</summary>
    private void DrawPackageWarning()
    {
        if (_packageToInstall is not { } package) return;
        var g = G;
        const WindowFlags front = WindowFlags.Fixed | WindowFlags.Popup;
        var screen = new UiRect(0f, 0f, g.DisplaySize.X, g.DisplaySize.Y);
        // A veil over the editor, which also takes the clicks meant for what is behind
        if (g.Begin("##packageveil", screen, front | WindowFlags.NoBackground | WindowFlags.NoScroll)) g.PanelRect(screen, new SKColor(0, 0, 0, 130), 0f, SKColors.Transparent);
        g.End();

        const float width = 470f;
        bool install = false, cancel = g.Input.WasPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape);
        var rect = new UiRect((screen.Width - width) * 0.5f, (screen.Height - _packageWarningHeight) * 0.5f, width, _packageWarningHeight);
        if (g.Begin("Third-party package##packagewarning", rect, front | WindowFlags.Title | WindowFlags.NoScroll))
        {
            int scripts = package.Files.Count(f => IsScript(f.Path));
            bool update = _packages.Any(p => p.Repo == package.Repo && p.Installed != null);
            g.PanelRect(new UiRect(rect.X + 1f, rect.Y + g.Theme.TitleBarHeight, rect.Width - 2f, 2f), g.Theme.Warning, 0f, SKColors.Transparent);
            g.Spacing(4f);
            g.Heading($"{(update ? "Update to" : "Install")} {package.Name} {package.Version}?");
            g.TextWrapped(package.Local
                ? $"It comes from a package file{(package.Author.Length > 0 ? $" made by {package.Author}" : "")}. SolciteEngine has not checked it."
                : $"It was made by {package.Author} (github.com/{package.Repo}), not by SolciteEngine, and nobody has checked it.");
            g.Spacing(6f);
            if (scripts > 0)
                DrawPackageNotice($"It contains {scripts} script{(scripts == 1 ? "" : "s")}: code that runs with your own rights, in the editor and in your game. It can read, change and send your files.", g.Theme.Danger);
            else
                g.TextWrapped("It contains no scripts.");
            g.Spacing(6f);
            g.TextWrapped("Only install packages from people you trust.");
            string folder = $"Third-party/{PackageRules.FolderOf(package.Repo)}";
            g.TextWrapped(update ? $"Replaces {folder}. What is there now, your changes included, goes to backups/Trash." : $"Goes into {folder}. Remove takes it out again.", dim: true);
            g.Spacing(10f);
            var buttons = g.Reserve(0f, g.Theme.ButtonHeight);
            g.PlaceNext(new UiRect(buttons.Right - 140f, buttons.Y, 140f, buttons.Height));
            install = g.Button(update ? "Update anyway" : "Install anyway", 0f, ButtonStyle.Danger);
            g.PlaceNext(new UiRect(buttons.Right - 140f - 98f, buttons.Y, 90f, buttons.Height));
            cancel |= g.Button("Cancel");
            _packageWarningHeight = g.LastItemRect.Bottom - rect.Y + g.Theme.WindowPadding;
        }
        g.End();

        if (cancel || install) _packageToInstall = null;
        if (install && !cancel) InstallPackage(package);
    }

    private static bool IsScript(string file) => Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".c" or ".h";

    private void InstallPackage(PackageInfo package)
    {
        ThirdPartyPackages.Result? result = null;
        PackagesChange(() => (result = ThirdPartyPackages.Install(package, Paths!)).Success ? result.Message : throw new IOException(result.Message));
        if (result is { Success: true }) _packageSelection = package.Repo;
        if (result is { Success: true } && package.Files.Any(f => IsScript(f.Path)) && Scripts.LastResult is { Success: false })
            Say($"The scripts do not compile with {package.Name}: removing it brings them back.", error: true);
    }

    private void RemovePackage(InstalledPackage package)
    {
        ThirdPartyPackages.Result? result = null;
        PackagesChange(() => (result = ThirdPartyPackages.Remove(package, Paths!)).Success ? result.Message : throw new IOException(result.Message));
        if (result is { Success: true } && package.Files.Any(IsScript) && Scripts.LastResult is { Success: false })
            Say($"Some of your scripts used {package.Name} and no longer compile.", error: true);
    }

    /// <summary>Like any change to the project's files: open tabs are saved first, and the scripts compile again.</summary>
    private void PackagesChange(Func<string> change)
    {
        FileAction(() => change());
        foreach (var document in _documents.Where(d => !File.Exists(d.Path)).ToList()) CloseDocument(document);
        RefreshPackages();
    }
}
