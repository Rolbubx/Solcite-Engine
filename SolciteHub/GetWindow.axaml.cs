using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using SolciteHub.Core;

namespace SolciteHub;

/// <summary>How the user wants a version, if at all. Closing the window is Cancel.</summary>
public enum GetChoice { Cancel, Install, Build }

/// <summary>
/// The window of a version: what is new, its size, what it needs and its license, which has to be accepted before
/// installing or building it.
/// </summary>
public partial class GetWindow : Window
{
    private readonly EditorRelease _release = null!;
    private readonly EditorRelease? _previous;
    private readonly Dotnet _dotnet = null!;
    private readonly CancellationTokenSource _closed = new();
    private bool _licenseShown;

    public GetWindow() => InitializeComponent();

    public GetWindow(EditorRelease release, EditorRelease? previous, Dotnet dotnet) : this()
    {
        _release = release;
        _previous = previous;
        _dotnet = dotnet;
        Title = $"Get SolciteEngine {release.Version}";
        Heading.Text = $"SolciteEngine {release.Version}";
        Published.Text = string.Create(CultureInfo.InvariantCulture, $"Released {release.PublishedUtc:d MMM yyyy}")
            + (release.Channel == ReleaseChannel.Stable ? "" : $"  ·  {ReleaseChannels.Label(release.Channel)}");
        DownloadSize.Text = release.DownloadUrl == null ? "No ready-made package for this system." : $"Download: {Size(release.Size)}";
        SourceSize.Text = "Source code: measuring...";
        InstallButton.IsVisible = release.DownloadUrl != null;
        ShowRequirements(8);

        Accept.IsCheckedChanged += (_, _) => Enable();
        CancelButton.Click += (_, _) => Close(GetChoice.Cancel);
        InstallButton.Click += (_, _) => Close(GetChoice.Install);
        BuildButton.Click += (_, _) => Close(GetChoice.Build);
        LicenseLink.Click += (_, _) => Browse(ReleaseDetails.LicenseUrl(release));
        ProprietaryLink.Click += (_, _) => Browse(ReleaseDetails.LicenseUrl(release, "PROPRIETARY.md"));
        RetryButton.Click += async (_, _) => await LoadLicenseAsync();
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => _closed.Cancel();
    }

    /// <summary>To the byte, and in a unit one can picture.</summary>
    internal static string Size(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:F1} MB ({bytes:N0} bytes)");

    private void Enable() => InstallButton.IsEnabled = BuildButton.IsEnabled = _licenseShown && Accept.IsChecked == true;

    private void ShowRequirements(int major)
    {
        string Have(DotnetKind kind, string download) =>
            _dotnet.Find(kind, major) != null ? "already on this computer" : $"not found: the Hub offers to download it ({download})";

        var lines = new List<string>
        {
            "•  Windows or Linux (macOS: build from source only)",
            "•  A graphics card with OpenGL 4.1 at least; 4.3 for ASAIL, SAOS and SATS",
        };
        if (_release.DownloadUrl != null) lines.Add($"•  To run it: .NET {major} runtime, {Have(DotnetKind.Runtime, "about 30 MB")}");
        lines.Add($"•  To build it: .NET {major} SDK, {Have(DotnetKind.Sdk, "over 200 MB")}");
        Requirements.Text = string.Join('\n', lines);
    }

    // Each part on its own: one that cannot be read does not hide the others
    private Task LoadAsync() => Task.WhenAll(LoadLicenseAsync(), LoadNewsAsync(), LoadInstalledSizeAsync(), LoadSourceSizeAsync(), LoadDotnetAsync());

    /// <summary>Nothing can be installed before the license of this very version is on screen.</summary>
    private async Task LoadLicenseAsync()
    {
        RetryButton.IsVisible = false;
        License.Text = "Loading...";
        try { ShowLicense(await ReleaseDetails.LicenseAsync(_release, _closed.Token)); }
        catch (Exception e) when (IsExpected(e))
        {
            License.Text = $"Could not read the license of this version, so it cannot be installed yet: {e.Message}";
            RetryButton.IsVisible = true;
        }
    }

    internal void ShowLicense(string text)
    {
        License.Text = text.ReplaceLineEndings("\n").Trim();
        _licenseShown = true;
        Accept.IsEnabled = true;
        Enable();
    }

    private async Task LoadNewsAsync()
    {
        try { ShowNews(await ReleaseDetails.NewsAsync(_release, _previous, _closed.Token)); }
        catch (Exception e) when (IsExpected(e)) { News.Text = "Could not get the list of changes from GitHub."; }
    }

    internal void ShowNews(ReleaseNews news) => News.Text = news.Lines.Count == 0
        ? "No list of changes for this version."
        : string.Join('\n', news.Lines.Select(line => "•  " + line)) + (news.More > 0 ? $"\nand {news.More} more" : "");

    private async Task LoadInstalledSizeAsync()
    {
        if (_release.DownloadUrl == null) return;
        InstalledSize.Text = "Installed: measuring...";
        try { InstalledSize.Text = $"Installed: {Size(await ReleaseDetails.InstalledSizeAsync(_release, _closed.Token))}"; }
        catch (Exception e) when (IsExpected(e)) { InstalledSize.Text = "Installed size: unknown"; }
    }

    private async Task LoadSourceSizeAsync()
    {
        try { SourceSize.Text = $"Source code: {Size(await ReleaseDetails.SourceSizeAsync(_release, _closed.Token))}"; }
        catch (Exception e) when (IsExpected(e)) { SourceSize.Text = "Source code size: unknown"; }
    }

    private async Task LoadDotnetAsync()
    {
        try { ShowRequirements(await ReleaseDetails.DotnetAsync(_release, _closed.Token)); }
        catch (Exception e) when (IsExpected(e)) { }   // .NET 8, as shown
    }

    private static bool IsExpected(Exception e) =>
        e is IOException or HttpRequestException or OperationCanceledException or InvalidDataException or InvalidOperationException
            or System.Text.Json.JsonException or KeyNotFoundException;

    private static void Browse(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }
}
