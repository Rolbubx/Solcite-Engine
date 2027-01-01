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

/// <summary>Where to work when joining a shared project: one of the projects, or a new one (null).</summary>
public sealed record JoinChoice(ProjectRow? Row)
{
    public override string ToString() => Row == null ? "A new empty project" : Row.Name;
}

public sealed class InstallRow(EditorInstall install, bool isDefault)
{
    public EditorInstall Install { get; } = install;
    public bool IsDefault { get; } = isDefault;
    public string Folder => Install.Folder;

    public string Title => Install.Old ? $"SolciteOld {Install.Version}  ·  still open, deleted once closed" : $"SolciteEngine {Install.Version}" + (Install.Channel == ReleaseChannel.Stable ? "" : $"  ·  {ReleaseChannels.Label(Install.Channel)}") + Install.Source switch
    {
        InstallSource.WindowsInstaller => "  ·  Windows installer",
        InstallSource.Downloader => "  ·  Downloader",
        InstallSource.Located => "  ·  added by you",
        _ => "",
    } + (IsDefault ? "  ·  default" : "");
}

/// <summary>The unfinished versions of one type, folded away.</summary>
public sealed record ChannelGroup(string Header, List<ReleaseRow> Rows);

public sealed class ReleaseRow(EditorRelease release, bool installed) : INotifyPropertyChanged
{
    private double? _progress;
    private string _step = "";
    private bool _installed = installed;
    private CancellationTokenSource? _work;

    public event PropertyChangedEventHandler? PropertyChanged;

    public EditorRelease Release { get; } = release;
    public string Title => $"SolciteEngine {Release.Version}";

    public string Details => Busy ? _step : FormattableString.Invariant($"{Release.PublishedUtc:d MMM yyyy}  ·  ")
        + (Release.DownloadUrl == null ? "source code only on this system" : FormattableString.Invariant($"{Release.Size / 1048576.0:F0} MB"));

    /// <summary>The running install, which its token cancels; null when there is none.</summary>
    public CancellationTokenSource? Work { get => _work; set { _work = value; _progress = null; _step = ""; Changed(); } }

    /// <summary>From 0 to 1, or null when it cannot be told.</summary>
    public double? Progress { get => _progress; set { _progress = value; Changed(); } }
    public string Step { get => _step; set { _step = value; _progress = null; Changed(); } }
    public bool Installed { get => _installed; set { _installed = value; Changed(); } }

    public bool Busy => _work != null;
    public double ProgressValue => _progress ?? 0;
    public bool Waiting => _progress == null;
    public bool ShowGet => !Busy;
    public bool CanInstall => !Busy && !Installed;
    public string Action => Installed ? "Installed" : "Get";

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
