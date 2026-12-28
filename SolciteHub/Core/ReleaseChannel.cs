namespace SolciteHub.Core;

/// <summary>How finished a version is, from the least to the most.</summary>
public enum ReleaseChannel { Alpha, Beta, ReleaseCandidate, Stable }

/// <summary>Reads the type of a version, and puts versions in order.</summary>
public static class ReleaseChannels
{
    /// <summary>
    /// The type written in a version ("0.2.0-beta.1"). A plain version number is stable, unless its GitHub release is
    /// ticked "pre-release": it is then a beta.
    /// </summary>
    public static ReleaseChannel Of(string version, bool prerelease = false)
    {
        string suffix = Suffix(version);
        if (suffix.Length == 0) return prerelease ? ReleaseChannel.Beta : ReleaseChannel.Stable;
        string word = new(suffix.TakeWhile(char.IsAsciiLetter).ToArray());
        return word.ToLowerInvariant() switch
        {
            "rc" => ReleaseChannel.ReleaseCandidate,
            "alpha" or "preview" or "pre" or "nightly" or "dev" => ReleaseChannel.Alpha,
            _ => ReleaseChannel.Beta,   // never taken for a stable one
        };
    }

    /// <summary>The number, then the type (0.2.0-beta comes before 0.2.0), then the number of that type (beta.2, beta.10).</summary>
    public static (Version Number, ReleaseChannel Channel, int Build) Order(string version, ReleaseChannel channel)
    {
        string digits = new(Suffix(version).SkipWhile(c => !char.IsAsciiDigit(c)).TakeWhile(char.IsAsciiDigit).ToArray());
        return (EditorInstalls.ParseVersion(version), channel, int.TryParse(digits, out int build) ? build : 0);
    }

    /// <summary>The name shown after a version; empty for a stable one.</summary>
    public static string Label(ReleaseChannel channel) => channel switch
    {
        ReleaseChannel.Alpha => "Alpha",
        ReleaseChannel.Beta => "Beta",
        ReleaseChannel.ReleaseCandidate => "Release candidate",
        _ => "",
    };

    private static string Suffix(string version)
    {
        string name = version.Split('+')[0];
        int dash = name.IndexOf('-');
        return dash < 0 ? "" : name[(dash + 1)..];
    }
}
