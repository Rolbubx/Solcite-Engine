using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using SolciteHub.Core;

namespace SolciteHub;

// What the lists show.

public sealed class ProjectRow(ProjectInfo info, Bitmap? thumbnail, bool hasEditor)
{
    public ProjectInfo Info { get; } = info;
    public Bitmap? Thumbnail { get; } = thumbnail;
    public string Name => Info.Name;
    public string Path => Info.Path;
    public string Type => Info.Type;
    public bool CanOpen => !Info.Missing && hasEditor;

    public string Details => Info.Missing
        ? "Folder not found"
        : (Info.EngineVersion is { } v ? $"Engine {v}  ·  " : "") + "Opened " + Ago(Info.LastOpenedUtc);

    private static string Ago(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours} h ago";
        if (age.TotalDays < 30) return $"{(int)age.TotalDays} d ago";
        return utc.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>Read into memory, so the editor can write the file again while the Hub runs.</summary>
    public static Bitmap? LoadThumbnail(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = new MemoryStream(File.ReadAllBytes(file));
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;   // a half-written or damaged picture: the placeholder shows
        }
    }
}

public sealed class InstallRow(EditorInstall install, bool isDefault)
{
    public EditorInstall Install { get; } = install;
    public bool IsDefault { get; } = isDefault;
    public string Folder => Install.Folder;

    public string Title => $"SolciteEngine {Install.Version}" + Install.Source switch
    {
        InstallSource.WindowsInstaller => "  ·  Windows installer",
        InstallSource.Downloader => "  ·  Downloader",
        InstallSource.Located => "  ·  added by you",
        _ => "",
    } + (IsDefault ? "  ·  default" : "");
}

public sealed class ReleaseRow(EditorRelease release, bool installed) : INotifyPropertyChanged
{
    private double _progress;
    private bool _busy, _installed = installed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public EditorRelease Release { get; } = release;
    public string Title => $"SolciteEngine {Release.Version}";
    public string Details => FormattableString.Invariant($"{Release.PublishedUtc:d MMM yyyy}  ·  {Release.Size / 1048576.0:F0} MB");

    public double Progress { get => _progress; set { _progress = value; Changed(); } }
    public bool Busy { get => _busy; set { _busy = value; Changed(); } }
    public bool Installed { get => _installed; set { _installed = value; Changed(); } }
    public bool CanInstall => !Busy && !Installed;
    public string Action => Installed ? "Installed" : Busy ? "Installing..." : "Install";

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
