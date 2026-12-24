using SkiaSharp;
using SolciteEngine.Core;
using SolciteEngine.Gui;

namespace SolciteEngine.Editor;

/// <summary>
/// The Packages window: "My packages" on the left, the details of the chosen one on the right. Installing asks first (third-party
/// code), then puts the package in <c>assets/Third-party/&lt;name&gt;/</c>; removing deletes that folder.
/// </summary>
public sealed partial class MapEditor
{
    private const float PackageListWidth = 270f, PackageRowHeight = 58f;

    private bool _packagesOpen;
    private List<PackageRow> _packages = new();
    private DateTime _lastPackageScan = DateTime.MinValue;
    private string? _packageSelection;      // owner/name
    private PackageInfo? _packageToInstall; // the warning is open for this one
    private float _packageWarningHeight = 260f;
    private readonly Dictionary<string, SKImage?> _packagePreviews = new(StringComparer.OrdinalIgnoreCase);

    private void DrawPackagesWindow()
    {
        if (!_packagesOpen) return;
        // Solcite Hub may have added to the list, and a pull may have brought packages
        if ((DateTime.Now - _lastPackageScan).TotalSeconds >= 2) RefreshPackages();

        var g = G;
        var vp = _window.Viewport;
        if (g.Begin("Packages", new UiRect(MathF.Max(20f, vp.X - 60f), vp.Y + 20f, 780f, 500f), WindowFlags.Title | WindowFlags.Movable | WindowFlags.Resizable))
        {
            float footer = g.Theme.ButtonHeight + g.Theme.ItemSpacing * 2f;
            float height = MathF.Max(120f, g.AvailableHeight - footer);
            g.SetNextItemWidth(PackageListWidth);
            g.BeginChild("packagelist", height);
            g.Heading("My packages");
            foreach (var row in _packages) DrawPackageRow(row);
            g.EndChild();

            g.SameLine();
            g.BeginChild("packagedetails", height);
            if (_packages.FirstOrDefault(p => p.Repo == _packageSelection) is { } selected) DrawPackageDetails(selected);
            else g.TextWrapped("Choose a package on the left.", dim: true);
            g.EndChild();

            if (g.Button("Close")) _packagesOpen = false;
            g.SameLine();
            g.TextDim("Sample packages for now: nothing is downloaded yet.");
        }
        g.End();
        DrawPackageWarning();
    }

    private void RefreshPackages()
    {
        _lastPackageScan = DateTime.Now;
        var installed = Paths != null ? ThirdPartyPackages.Installed(Paths) : new List<InstalledPackage>();
        _packages = PackageRow.List(MyPackages.Load().Concat(SamplePackages.All.Select(p => p.Repo)), SamplePackages.Find, installed);
        if (_packages.All(p => p.Repo != _packageSelection)) _packageSelection = _packages.FirstOrDefault()?.Repo;
    }

    private void DrawPackageRow(PackageRow row)
    {
        var g = G;
        if (g.Selectable("##package" + row.Repo, row.Repo == _packageSelection, IconKind.None, PackageRowHeight)) _packageSelection = row.Repo;
        var rect = g.LastItemRect;

        var picture = new UiRect(rect.X + 6f, rect.Y + 6f, rect.Height - 12f, rect.Height - 12f);
        DrawPackagePreview(row, picture);

        float x = picture.Right + 10f, right = rect.Right - 8f;
        if (row.Installed != null)
        {
            string badge = row.HasUpdate ? "Update" : "Installed";
            float width = g.MeasureText(badge, g.Theme.SmallFontSize, FontWeight.SemiBold) + 12f;
            var chip = new UiRect(right - width, rect.CenterY - 9f, width, 18f);
            g.PanelRect(chip, row.HasUpdate ? g.Theme.Accent : g.Theme.Success, 9f, SKColors.Transparent);
            g.LabelRect(chip, badge, row.HasUpdate ? g.Theme.OnAccent : new SKColor(8, 32, 12), g.Theme.SmallFontSize, FontWeight.SemiBold, TextAlign.Center);
            right = chip.X - 6f;
        }
        g.LabelRect(new UiRect(x, rect.Y + 9f, right - x, 20f), row.Name, g.Theme.Text, g.Theme.FontSize, FontWeight.SemiBold, TextAlign.Left);
        g.LabelRect(new UiRect(x, rect.Y + 29f, right - x, 18f), row.Author, g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Left);
    }

    private void DrawPackagePreview(PackageRow row, UiRect rect)
    {
        var g = G;
        if (!_packagePreviews.TryGetValue(row.Repo, out var image))
            _packagePreviews[row.Repo] = image = row.Available?.Preview is { } data ? SKImage.FromEncodedData(data) : null;
        if (image != null)
        {
            g.ImageRect(rect, image, SKColors.White, g.Theme.Rounding);
            return;
        }
        g.PanelRect(rect, g.Theme.Button, g.Theme.Rounding, SKColors.Transparent);
        g.LabelRect(rect, row.Name[..1].ToUpperInvariant(), g.Theme.TextDim, rect.Height * 0.45f, FontWeight.SemiBold, TextAlign.Center);
    }

    private void DrawPackageDetails(PackageRow row)
    {
        var g = G;
        var (package, installed) = (row.Available, row.Installed);

        var picture = g.Reserve(0f, 96f);
        DrawPackagePreview(row, new UiRect(picture.X, picture.Y, 96f, 96f));
        float x = picture.X + 110f, width = picture.Right - x;
        g.LabelRect(new UiRect(x, picture.Y + 16f, width, 26f), row.Name, g.Theme.Text, 18f, FontWeight.SemiBold, TextAlign.Left);
        g.LabelRect(new UiRect(x, picture.Y + 44f, width, 18f), $"by {row.Author}", g.Theme.TextDim, g.Theme.FontSize, FontWeight.Regular, TextAlign.Left);
        g.LabelRect(new UiRect(x, picture.Y + 64f, width, 18f), $"github.com/{row.Repo}", g.Theme.TextDim, g.Theme.SmallFontSize, FontWeight.Regular, TextAlign.Left);
        g.Spacing(4f);

        DrawPackageActions(row);
        g.Spacing(4f);

        string description = package?.Description ?? installed?.Description ?? "";
        if (description.Length > 0) g.TextWrapped(description);
        if (package == null && installed == null) return;

        string license = package?.License ?? installed!.License, art = package?.ArtLicense ?? installed!.ArtLicense;
        g.Spacing(4f);
        if (art.Length > 0)
        {
            g.LabelValue("Code licence", LicenceName(license));
            g.LabelValue("Art licence", LicenceName(art));
        }
        else g.LabelValue("Licence", LicenceName(license));
        g.LabelValue("Version", package?.Version ?? installed!.Version);
        if (row.HasUpdate) g.LabelValue("Installed version", installed!.Version);

        var files = package?.Files.Select(f => $"{f.Path}   ({FormatSize(f.Data.Length)})").ToList() ?? installed!.Files;
        g.SeparatorText($"Files ({files.Count})");
        foreach (var file in files) g.TextDim(file);

        static string LicenceName(string id) => PackageRules.FindLicence(id)?.Name ?? (id.Length > 0 ? id : "none");
        static string FormatSize(int bytes) => bytes < 1024 ? $"{bytes} B" : FormattableString.Invariant($"{bytes / 1024.0:0.#} KB");
    }

    private void DrawPackageActions(PackageRow row)
    {
        var g = G;
        if (Paths == null) { g.TextStatus("Open a project to install packages.", error: true); return; }
        if (Playing) { g.TextStatus("Stop playing to install or remove packages.", error: true); return; }

        bool offered = false;
        if (row.Available == null)
        {
            if (row.Installed == null) g.TextWrapped("Added from Solcite Hub. Its details and its install come with the downloads: for now the editor only knows its sample packages.", dim: true);
        }
        else if (row.Installed == null || row.HasUpdate)
        {
            if (PackageRules.WhyRefused(row.Available) is { } reason)
                g.TextStatus($"{(row.Installed == null ? "This package" : $"Version {row.Available.Version}")} cannot be installed: {reason}", error: true);
            else
            {
                offered = true;
                if (g.Button(row.Installed == null ? "Install [Third-party]" : "Update [Third-party]", 0f, ButtonStyle.Primary)) _packageToInstall = row.Available;
            }
        }
        if (row.Installed != null)
        {
            if (offered) g.SameLine();
            if (g.IconTextButton(IconKind.Trash, "Remove", 0f, ButtonStyle.Danger)) RemovePackage(row.Installed);
            g.Tooltip($"Deletes {Path.GetRelativePath(Paths.Root, row.Installed.Folder).Replace('\\', '/')} with everything in it.");
        }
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

        const float width = 460f;
        bool install = false, cancel = g.Input.WasPressed(OpenTK.Windowing.GraphicsLibraryFramework.Keys.Escape);
        var rect = new UiRect((screen.Width - width) * 0.5f, (screen.Height - _packageWarningHeight) * 0.5f, width, _packageWarningHeight);
        if (g.Begin("Third-party package##packagewarning", rect, front | WindowFlags.Title | WindowFlags.NoScroll))
        {
            int scripts = package.Files.Count(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            bool update = _packages.Any(p => p.Repo == package.Repo && p.Installed != null);
            g.Heading($"{(update ? "Update to" : "Install")} {package.Name} {package.Version}?");
            g.TextWrapped($"It was made by {package.Author} (github.com/{package.Repo}), not by SolciteEngine, and nobody has checked it.");
            g.Spacing(4f);
            if (scripts > 0)
                g.TextStatus($"It contains {scripts} script{(scripts == 1 ? "" : "s")}: code that runs with your own rights, in the editor and in your game. It can read, change and send your files.", error: true);
            else
                g.TextWrapped("It contains no scripts.");
            g.Spacing(4f);
            g.TextWrapped("Only install packages from people you trust.");
            string folder = $"Third-party/{PackageRules.FolderOf(package.Repo)}/";
            g.TextWrapped(update ? $"Replaces everything in {folder}, your own changes there included." : $"Goes into {folder}. Remove deletes it again.", dim: true);
            g.Spacing(6f);
            cancel |= g.Button("Cancel", 110f);
            g.SameLine();
            install = g.Button(update ? "Update anyway" : "Install anyway", 150f, ButtonStyle.Danger);
            _packageWarningHeight = g.LastItemRect.Bottom - rect.Y + g.Theme.WindowPadding;
        }
        g.End();

        if (cancel || install) _packageToInstall = null;
        if (install && !cancel) InstallPackage(package);
    }

    private void InstallPackage(PackageInfo package)
    {
        var result = ThirdPartyPackages.Install(package, Paths!);
        Say(result.Message, error: !result.Success);
        if (result.Success) PackagesChanged(package.Files.Any(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)),
            $"The scripts no longer compile with {package.Name}: removing it brings them back.");
    }

    private void RemovePackage(InstalledPackage package)
    {
        var result = ThirdPartyPackages.Remove(package, Paths!);
        Say(result.Message, error: !result.Success);
        if (result.Success) PackagesChanged(package.Files.Any(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)),
            $"Some of your scripts used {package.Name} and no longer compile.");
    }

    private void PackagesChanged(bool scripts, string broken)
    {
        UsePackageFolders();
        _lastFileScan = DateTime.MinValue;
        RefreshPackages();
        if (scripts && !CompileScripts(announceSuccess: false)) Say(broken, error: true);
    }

    /// <summary>Makes the shaders and prefabs of the installed packages known (folders already known are skipped).</summary>
    private void UsePackageFolders()
    {
        if (Paths == null) return;
        foreach (var folder in ThirdPartyPackages.ShaderFolders(Paths)) _window.Renderer.Custom.AddDirectory(folder);
        foreach (var folder in ThirdPartyPackages.PrefabFolders(Paths))
            if (!Prefab.SearchFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) Prefab.SearchFolders.Add(folder);
    }
}
