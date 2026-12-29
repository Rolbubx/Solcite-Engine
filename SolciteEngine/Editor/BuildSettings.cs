using System.Text.Json;
using System.Text.Json.Serialization;
using SolciteEngine.Scripting;

namespace SolciteEngine.Editor;

/// <summary>How the game's assets (models, textures, sounds...) are shipped.</summary>
public enum AssetPacking
{
    /// <summary>One file each in Assets/Game, as the editor has them. Simple, biggest.</summary>
    Loose,

    /// <summary>One compressed Assets.pak, unpacked when first used. Quick to build.</summary>
    Fast,

    /// <summary>The same with stronger compression: a smaller download, a slower Save.</summary>
    Small,
}

/// <summary>Who the build is for.</summary>
public enum BuildKind
{
    /// <summary>For players: no debug tools, optimized unless the settings say otherwise. The default.</summary>
    Deploy,

    /// <summary>For testing: the debug window (F2), and DEBUG defined in the scripts. Not optimized unless the settings say otherwise.</summary>
    Debug,
}

/// <summary>How the game is compiled into an executable (what <c>dotnet publish</c> of the generated game produces).</summary>
public enum CompilationType
{
    /// <summary>Trimmed, precompiled (ReadyToRun) single-file exe that runs without .NET installed. The default.</summary>
    ReadyToRun,

    /// <summary>Native AOT: real machine code, no IL to decompile and the fastest start. Needs a C++ toolchain to publish.</summary>
    NativeAot,

    /// <summary>Plain .NET build: small, easy to debug, but the player needs the .NET 8 runtime.</summary>
    Standard,
}

/// <summary>
/// What the Build window sets. It is read by Save and written into the generated game (its project file and its
/// start-up code), and kept in <c>build.json</c> at the root of the project. More options will be added here.
/// </summary>
public sealed class BuildSettings
{
    public const string FileName = "build.json";

    /// <summary>Who the build is for: players, or testing.</summary>
    public BuildKind Kind { get; set; } = BuildKind.Deploy;

    /// <summary>Whether the code is optimized. Null: as usual for the <see cref="Kind"/> (see <see cref="IsOptimized"/>).</summary>
    public bool? Optimize { get; set; }

    /// <summary>Whether the code is optimized: the choice made in the build window, else yes for Deploy and no for Debug.</summary>
    [JsonIgnore] public bool IsOptimized => Optimize ?? Kind == BuildKind.Deploy;

    /// <summary>The title of the game's window: the executable's name if one was chosen, else the project's name.</summary>
    public string WindowTitle(string projectName) => string.IsNullOrWhiteSpace(ExeName) ? projectName : ExecutableName();

    /// <summary>The executable's name without extension (<c>MyGame</c> gives MyGame.exe). Empty keeps the default, GeneratedGame.</summary>
    public string ExeName { get; set; } = "";

    /// <summary>The game's icon (png, jpg or ico), relative to the project's assets folder or a full path. Empty: no icon.</summary>
    public string Icon { get; set; } = "";

    /// <summary>How the assets are shipped: loose files, or one compressed pack that is unpacked as the game asks for them.</summary>
    public AssetPacking Packing { get; set; } = AssetPacking.Loose;

    /// <summary>With a pack: also unpack everything in the background while the game runs, so later loads find the files ready.</summary>
    public bool PackPrefetch { get; set; } = true;

    /// <summary>The platform the Build button builds for (a .NET runtime identifier such as win-x64). Empty: the machine the editor runs on.</summary>
    public string Platform { get; set; } = "";

    /// <summary>How the game is compiled.</summary>
    public CompilationType Compilation { get; set; } = CompilationType.ReadyToRun;

    /// <summary>The start-up screen of the game: the engine's, your own picture, or none.</summary>
    public SplashMode Splash { get; set; } = SplashMode.Default;

    /// <summary>With <see cref="SplashMode.Image"/>: the picture, relative to the project's assets folder (or a full path).</summary>
    public string SplashImage { get; set; } = "";

    /// <summary>The game starts in full screen.</summary>
    public bool Fullscreen { get; set; }

    /// <summary>The size the game starts in. 0: a 1280 x 720 window, or the desktop's size in full screen.</summary>
    public int Width { get; set; }

    /// <inheritdoc cref="Width"/>
    public int Height { get; set; }

    /// <summary>Each frame waits for the screen.</summary>
    public bool VSync { get; set; } = true;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static BuildSettings Load(ProjectPaths? paths)
    {
        if (paths == null) return new BuildSettings();
        try
        {
            if (File.Exists(paths.BuildSettingsFile))
                return JsonSerializer.Deserialize<BuildSettings>(File.ReadAllText(paths.BuildSettingsFile), Json) ?? new BuildSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Utils.Log.Warn($"Could not read {FileName}: {e.Message}. Using the defaults.");
        }
        return new BuildSettings();
    }

    public void Save(ProjectPaths? paths)
    {
        if (paths == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(paths.BuildSettingsFile)!);
            File.WriteAllText(paths.BuildSettingsFile, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Utils.Log.Warn($"Could not save {FileName}: {e.Message}");
        }
    }

    /// <summary>The platform to build for: <see cref="Platform"/> if it is one the editor knows, else this machine's.</summary>
    public string TargetPlatform() =>
        GameBuilder.Platforms.Any(p => p.Rid == Platform) ? Platform : GameBuilder.HostPlatform();

    /// <summary>The name used for the executable: <see cref="ExeName"/> cleaned up (letters, digits, space, '_', '-', '.'), or GeneratedGame.</summary>
    public string ExecutableName()
    {
        string name = ExeName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.').ToArray()).Trim(' ', '.');
        if (name.Length > 64) name = name[..64].TrimEnd(' ', '.');
        return name.Length == 0 ? DefaultExeName : name;
    }

    public const string DefaultExeName = "GeneratedGame";

    /// <summary>The icon as a file on disk, or null if there is none.</summary>
    public string? ResolveIcon(ProjectPaths paths)
    {
        if (Icon.Length == 0) return null;
        string full = Path.IsPathRooted(Icon) ? Icon : Path.Combine(paths.Assets, Icon);
        return File.Exists(full) ? full : null;
    }

    /// <summary>The picture as a file on disk (the setting is relative to the project's assets), or null if there is none.</summary>
    public string? ResolveSplashImage(ProjectPaths paths)
    {
        if (SplashImage.Length == 0) return null;
        string full = Path.IsPathRooted(SplashImage) ? SplashImage : Path.Combine(paths.Assets, SplashImage);
        return File.Exists(full) ? full : null;
    }
}
