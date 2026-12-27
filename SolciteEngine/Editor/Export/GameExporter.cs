using System.Text;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.UI;

namespace SolciteEngine.Editor.Export;

/// <summary>What <see cref="GameExporter"/> wrote.</summary>
public sealed record GenerateResult(string Folder, IReadOnlyList<string> Files, int Scenes, int Objects, int Terrains, int Waters,
    int UiElements, int Sounds, int CopiedFiles, IReadOnlyList<string> Warnings, string? PackSummary = null);

/// <summary>
/// The Save button: writes the editor's scenes as a small game project in <c>generated-game</c>. The levels are data:
/// <c>Assets/Scenes/&lt;Name&gt;.scene</c> per scene and <c>Assets/Scenes/game.json</c> (their order, the game UI), written by
/// <see cref="SceneWriter"/> and read by <see cref="SceneFile"/>. <c>Game.cs</c> only starts the game and loads them.
/// Every model (.fbx, .gltf, .obj, ...), texture, sound and UI image the game uses is copied into <c>Assets</c> too; the
/// csproj lists that folder, so a build ships it to <c>Assets/Game</c> next to the executable. The csproj also builds the
/// game on its own (<c>dotnet run --project generated-game</c>).
/// </summary>
public sealed class GameExporter
{
    private readonly IReadOnlyList<Scene> _scenes;
    private readonly ProjectPaths _paths;
    private readonly UiCanvas _ui;

    /// <param name="scenes">The scenes in order; the first one is where the game starts.</param>
    public GameExporter(IReadOnlyList<Scene> scenes, ProjectPaths paths, UiCanvas ui)
    {
        _scenes = scenes;
        _paths = paths;
        _ui = ui;
    }

    public GenerateResult Generate()
    {
        // Write everything beside the old folder first: the editor's models may still be read from the old assets.
        string folder = _paths.GeneratedGame;
        string staging = folder + ".new";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);

        try
        {
            var warnings = new List<string>();
            var assets = new AssetShipper(Path.Combine(staging, "Assets"), _paths, warnings);
            var list = new JsonArray();
            int objects = 0, terrains = 0, waters = 0, sounds = 0;

            foreach (var scene in _scenes)
            {
                var context = new ExportContext(scene, _paths, _ui, assets, warnings);
                string file = WriteJson(context, SceneWriter.Identifier(scene.Name) + SceneFile.Extension, SceneWriter.Write(context));
                list.Add(new JsonObject { ["name"] = scene.Name, ["file"] = Path.GetFileName(file) });
                objects += context.Objects;
                terrains += context.Terrains;
                waters += context.Waters;
                sounds += context.Sounds;
            }
            var uiContext = new ExportContext(_scenes[0], _paths, _ui, assets, warnings);
            WriteJson(uiContext, SceneFile.GameFileName, new JsonObject
            {
                ["format"] = SceneFile.FormatVersion,
                ["scenes"] = list,
                ["ui"] = SceneWriter.WriteUi(uiContext),
            });

            DistanceFieldExporter.Write(_scenes, assets, MeshFieldStore.UserCache);
            TriangleTreeExporter.Write(_scenes, assets, TriangleTreeStore.UserCache);
            LodCacheExporter.Write(_scenes, assets);
            TextureCacheExporter.Write(_scenes, assets);

            var build = BuildSettings.Load(_paths);
            WriteBuildFiles(staging, assets, build, warnings);
            string? packSummary = WritePack(build, Path.Combine(staging, "Assets"), Path.Combine(staging, AssetPack.FileName), Path.Combine(folder, AssetPack.FileName));

            try { SceneBackups.Make(_paths); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add($"The previous Save could not be backed up: {e.Message}"); }

            SwapIn(staging, folder);

            return new GenerateResult(folder, new[] { "GeneratedGame.csproj", "Game.cs", SceneFile.GameFileName }.Concat(list.Select(e => (string)e!["file"]!)).ToList(), _scenes.Count, objects, terrains, waters,
                uiContext.UiElements, sounds, assets.Copied, warnings, packSummary);
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    /// <summary>What the build settings decide: Game.cs, the project file, the icon and the splash picture.</summary>
    private void WriteBuildFiles(string folder, AssetShipper assets, BuildSettings build, List<string> warnings)
    {
        string? splashImage = null;
        if (build.Splash == SplashMode.Image)
        {
            string? file = build.ResolveSplashImage(_paths);
            splashImage = file != null ? assets.ShipFile(file, SplashFolder) : null;
            if (splashImage == null) warnings.Add($"Build window: the splash image '{build.SplashImage}' was not found, the default splash is used.");
        }

        string? iconGame = null, iconFile = null;
        if (build.Icon.Length > 0)
        {
            string? file = build.ResolveIcon(_paths);
            try
            {
                using var image = file != null ? SkiaSharp.SKImage.FromEncodedData(file) : null;
                if (image == null) throw new IOException("the file is missing or is not a picture");
                File.WriteAllBytes(Path.Combine(folder, IconFile), IconWriter.Ico(image));
                iconFile = IconFile;
                iconGame = assets.WriteData(IconFolder, "icon.png", path => File.WriteAllBytes(path, IconWriter.SquarePng(image, 256)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Build window: the icon '{build.Icon}' could not be used ({e.Message}).");
            }
        }

        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(folder, "Game.cs"), EntryPoint(_paths.Name, build.WindowTitle(_paths.Name), build.Splash == SplashMode.Image && splashImage == null ? SplashMode.Default : build.Splash, splashImage, iconGame, build.PackPrefetch), utf8);
        File.WriteAllText(Path.Combine(folder, "GeneratedGame.csproj"), ProjectFileFor(build, iconFile), utf8);
    }

    /// <summary>The compressed pack of the game's assets (the loose copies stay: the editor opens the scenes from them). Returns what to say about it.</summary>
    private static string? WritePack(BuildSettings build, string assetsFolder, string packFile, string previousPack)
    {
        if (build.Packing == AssetPacking.Loose || !Directory.Exists(assetsFolder)) return null;
        var (quality, window) = AssetPackWriter.Settings(build.Packing);
        var pack = AssetPackWriter.Write(assetsFolder, packFile, quality, window, previousPack);
        double mb(long bytes) => bytes / 1048576.0;
        return $"{AssetPack.FileName}: {pack.Files} files, {mb(pack.RawBytes):0.#} MB packed into {mb(pack.PackBytes):0.#} MB" +
               (pack.RawBytes > 0 ? $" ({100.0 * (1.0 - (double)pack.PackBytes / pack.RawBytes):0}% smaller)" : "") + (pack.Reused ? ", unchanged since the last Save" : "") + ".";
    }

    /// <summary>
    /// Writes the project's build settings into the game the last Save wrote, whose levels and assets stay as they are: the
    /// build window changes settings without the editor. Returns the warnings.
    /// </summary>
    public static IReadOnlyList<string> ApplyBuildSettings(ProjectPaths paths)
    {
        string folder = paths.GeneratedGame, staging = folder + ".build";
        if (!File.Exists(paths.GeneratedGameFile)) throw new IOException("the project has no saved game. Open it in the editor and press Save");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        try
        {
            var warnings = new List<string>();
            var build = BuildSettings.Load(paths);
            string assets = Path.Combine(folder, "Assets"), newAssets = Path.Combine(staging, "Assets");
            new GameExporter(Array.Empty<Scene>(), paths, new UiCanvas()).WriteBuildFiles(staging, new AssetShipper(newAssets, paths, warnings), build, warnings);

            Directory.CreateDirectory(assets);
            foreach (var category in new[] { IconFolder, SplashFolder })
            {
                string old = Path.Combine(assets, category), made = Path.Combine(newAssets, category);
                if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
                if (Directory.Exists(made)) MoveWithRetry(made, old);
            }
            WritePack(build, assets, Path.Combine(staging, AssetPack.FileName), Path.Combine(folder, AssetPack.FileName));
            foreach (var name in new[] { "Game.cs", "GeneratedGame.csproj", IconFile, AssetPack.FileName })
            {
                string made = Path.Combine(staging, name), target = Path.Combine(folder, name);
                if (File.Exists(made)) File.Move(made, target, overwrite: true);
                else File.Delete(target);   // an icon or a pack the settings no longer ask for
            }
            return warnings;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private const string IconFolder = "Icon", SplashFolder = "Splash", IconFile = "icon.ico";

    /// <summary>
    /// Replaces <paramref name="folder"/> with the finished <paramref name="staging"/> folder. The old folder is moved
    /// aside first and only deleted once the new one is in place (it is put back if that fails), so a failure never
    /// leaves the project without its generated game. Moves are retried: a virus scanner or file indexer looking at
    /// the freshly written files can block them for a moment.
    /// </summary>
    private static void SwapIn(string staging, string folder)
    {
        string old = folder + ".old";
        if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        if (Directory.Exists(folder)) MoveWithRetry(folder, old);
        try
        {
            MoveWithRetry(staging, folder);
        }
        catch
        {
            if (Directory.Exists(old) && !Directory.Exists(folder)) MoveWithRetry(old, folder);
            throw;
        }
        try { Directory.Delete(old, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* left for the next Save */ }
    }

    private static void MoveWithRetry(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(150);
            }
        }
    }

    private static string WriteJson(ExportContext context, string name, JsonObject data) =>
        SceneWriter.Data(context, SceneFile.Folder, name, path => File.WriteAllText(path, SceneWriter.ToText(data), new UTF8Encoding(false)));

    /// <summary>Game.cs. There is nothing of the levels in it, so a change to a script never stops it from compiling.</summary>
    private static string EntryPoint(string gameName, string title, SplashMode splash, string? splashImage, string? icon, bool prefetch) =>
        GameCode.Replace("\r\n", "\n")
            .Replace("{GAME}", Str(gameName))
            .Replace("{TITLE}", Str(title))
            .Replace("{SPLASH}", splash.ToString())
            .Replace("{SPLASHIMAGE}", splash == SplashMode.Image && splashImage != null ? $"window.Splash.ImagePath = {Str(splashImage)};" : "// the default picture")
            .Replace("{ICON}", icon != null ? $"window.IconPath = {Str(icon)};" : "// no icon")
            .Replace("{PREFETCH}", prefetch ? "true" : "false");

    private static string Str(string s) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(s, quote: true);

    private const string GameCode = """
        // <auto-generated>
        // Starts the game: its levels are in Assets/Scenes.
        // Written by the SolciteEngine editor (Save button). Do not edit by hand: Save writes the whole folder anew.
        // </auto-generated>
        #nullable enable
        using SolciteEngine.Core;
        using SolciteEngine.UI;
        using SolciteEngine.Utils;

        namespace SolciteEngine.Generated
        {
            /// <summary>Loads the game the editor saved.</summary>
            public static class GameGenerator
            {
                /// <summary>Applies the Build window's settings (the start-up screen) to the window. Call it before <c>window.Run()</c>.</summary>
                public static void ApplyBuildSettings(Window window)
                {
                    window.Splash.Mode = global::SolciteEngine.Scripting.SplashMode.{SPLASH};
                    {SPLASHIMAGE}
                    {ICON}
                    window.PackPrefetch = {PREFETCH};   // with an Assets.pak: unpack in the background
        #if !DEBUG
                    window.DebugTools = false;   // no debug window (F2) for the players
        #endif
                }

                public static void Build(Window window)
                {
                    global::SolciteEngine.Player.Data.SaveData.GameName = {GAME};   // DataSave/DataLoad use this game's save folder
                    SceneFile.LoadGame(window);
                }
            }
        }

        #if STANDALONE_GAME
        namespace SolciteEngine.Generated
        {
            /// <summary>Entry point of GeneratedGame.csproj. Options: --frames N, --scene Name, --screenshot file.png, --novsync.</summary>
            public static class GameProgram
            {
                public static int Main(string[] args)
                {
                    int frames = 0;
                    bool novsync = false;
                    string? scene = null, screenshot = null;
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (args[i] == "--frames" && i + 1 < args.Length && int.TryParse(args[i + 1], out int n)) frames = n;
                        if (args[i] == "--novsync") novsync = true;
                        if (args[i] == "--scene" && i + 1 < args.Length) scene = args[i + 1];
                        if (args[i] == "--screenshot" && i + 1 < args.Length) screenshot = args[i + 1];
                    }

                    using var window = new Window({TITLE}, 1280, 720, frames) { IsEditor = false, UncappedFps = novsync, ScreenshotPath = screenshot };
                    GameGenerator.ApplyBuildSettings(window);
                    if (args.Contains("--nosplash")) window.Splash.IsActive = false;
                    window.Initialize = w =>
                    {
                        GamePostProcessing.Setup(w, editor: false);
                        GameGenerator.Build(w);
                        if (scene != null) w.Scenes.LoadNow(scene);
                    };
                    window.Run();
                    return 0;
                }
            }
        }
        #endif

        """;

    /// <summary>
    /// GeneratedGame.csproj: builds Game.cs against the SolciteEngine engine project and ships the assets (every model, texture,
    /// sound, mesh and shader the editor copied into Assets/) as <c>Assets/Game/...</c>, plus the engine's own shaders,
    /// fonts, skybox and prefabs, next to the executable.
    /// </summary>
    /// <summary>A project folder as seen from GeneratedGame.csproj (MSBuild path with backslashes).</summary>
    private string Relative(string folder) => Path.GetRelativePath(_paths.GeneratedGame, folder).Replace('/', '\\');

    private string ProjectFileFor(BuildSettings build, string? iconFile)
    {
        string engineProject, engineDirectory, customShaders = "";
        if (_paths.IsEngineSandbox)
        {
            engineProject = @"..\..\SolciteEngine.csproj";
            engineDirectory = @"..\..\";
        }
        else if (_paths.EngineProject is { } csproj)
        {
            // A project of its own builds against the engine sources the editor was started from.
            engineProject = Path.GetRelativePath(_paths.GeneratedGame, csproj).Replace('/', '\\');
            engineDirectory = Path.GetRelativePath(_paths.GeneratedGame, Path.GetDirectoryName(csproj)!).Replace('/', '\\') + "\\";
            customShaders = $"""<Compile Include="{Relative(_paths.Scripts)}\**\*.cs" />""" + "\n                " +
                            $"""<None Include="{Relative(_paths.CustomShaders)}\**\*.*" Exclude="{Relative(_paths.CustomShaders)}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Shaders\Custom\%(RecursiveDir)%(Filename)%(Extension)" />""";
        }
        else
        {
            // The installed editor: it exports with a player (PlayerExporter) and does not use this file.
            engineProject = @"..\..\SolciteEngine.csproj";
            engineDirectory = @"..\..\";
        }
        return ProjectFile.Replace("{SKYBOX}", Relative(_paths.Skybox)).Replace("{PREFABS}", Relative(_paths.Prefabs))
            .Replace("{ENGINEDIR}", engineDirectory).Replace("{ENGINE}", engineProject).Replace("{CUSTOMSHADERS}", customShaders)
            .Replace("{PUBLISH}", PublishProperties(build.Compilation, build.IsOptimized, build.Kind))
            .Replace("{GAMEASSETS}", build.Packing != AssetPacking.Loose
                ? """<None Include="Assets.pak" CopyToOutputDirectory="PreserveNewest" />"""
                : """<None Include="Assets\**\*.*" CopyToOutputDirectory="PreserveNewest" Link="Assets\Game\%(RecursiveDir)%(Filename)%(Extension)" />""")
            .Replace("{EXENAME}", System.Security.SecurityElement.Escape(build.ExecutableName()))
            .Replace("{ICON}", iconFile != null ? $"<ApplicationIcon>{iconFile}</ApplicationIcon>" : "<!-- no icon: set one in the Build window -->");
    }

    /// <summary>
    /// The publish properties of GeneratedGame.csproj for a compilation type (the Build window's "Compilation type"), as
    /// project-file lines to put inside a PropertyGroup. They apply to <c>dotnet publish -c Release -r &lt;platform&gt;</c>.
    /// </summary>
    public static string PublishProperties(CompilationType type, bool optimize = true, BuildKind kind = BuildKind.Deploy)
    {
        const string indent = "                ";
        IEnumerable<string> lines = type switch
        {
            CompilationType.NativeAot => new[]
            {
                "<!-- Native AOT: machine code only (no IL to decompile), no .NET install needed. Needs the C++ build tools (Windows: Desktop development with C++; Linux: clang and zlib1g-dev) -->",
                "<SelfContained>true</SelfContained>",
                "<PublishAot>true</PublishAot>",
                optimize ? "<OptimizationPreference>Speed</OptimizationPreference>" : "<!-- not optimized -->",
            },
            CompilationType.Standard => new[]
            {
                "<!-- Standard .NET build: IL assemblies, the player needs the .NET 8 runtime -->",
                "<SelfContained>false</SelfContained>",
            },
            _ when !optimize => new[]
            {
                "<!-- One exe with the native libraries beside it, neither trimmed nor precompiled: quick to build -->",
                "<SelfContained>true</SelfContained>",
                "<PublishSingleFile>true</PublishSingleFile>",
                "<IncludeNativeLibrariesForSelfExtract>false</IncludeNativeLibrariesForSelfExtract>",
            },
            _ => new[]
            {
                "<!-- \"dotnet publish -c Release -r win-x64\": one trimmed, precompiled exe with the native libraries beside it -->",
                "<SelfContained>true</SelfContained>",
                "<PublishTrimmed>true</PublishTrimmed>",
                "<PublishReadyToRun>true</PublishReadyToRun>",
                "<PublishSingleFile>true</PublishSingleFile>",
                "<IncludeNativeLibrariesForSelfExtract>false</IncludeNativeLibrariesForSelfExtract>",
            },
        };
        if (!optimize) lines = lines.Append("<Optimize>false</Optimize>");
        lines = kind == BuildKind.Debug
            ? lines.Append("<!-- Debug build: line numbers in errors, and DEBUG for the scripts, which keeps the debug window (F2) -->")
                .Append("<DebugType>embedded</DebugType>").Append("<DefineConstants>$(DefineConstants);DEBUG</DefineConstants>")
            : lines.Append("<DebugType>none</DebugType>");
        return string.Join("\n" + indent, lines);
    }

    private const string ProjectFile = """
        <Project Sdk="Microsoft.NET.Sdk">

            <!-- Written by the SolciteEngine editor (Save button); rewritten every time you press Save. -->
            <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net8.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                <RollForward>Major</RollForward>
                <AssemblyName>{EXENAME}</AssemblyName>
                {ICON}
                <RootNamespace>SolciteEngine.Generated</RootNamespace>
                <StartupObject>SolciteEngine.Generated.GameProgram</StartupObject>
                <DefineConstants>$(DefineConstants);STANDALONE_GAME</DefineConstants>
                <!-- SolciteEngine.csproj compiles Game.cs too (the editor opens the compiled map), so this project's own copy shadows that one -->
                <NoWarn>$(NoWarn);CS0436;1591</NoWarn>
                <!-- Ship only what a game needs -->
                <!-- Only the native libraries of one platform (this machine's, or the one given with -r): not Skia and OpenAL for every OS -->
                <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">$(NETCoreSdkRuntimeIdentifier)</RuntimeIdentifier>
                <SelfContained Condition="'$(SelfContained)' == ''">false</SelfContained>
                <InvariantGlobalization>true</InvariantGlobalization>
                <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
                <GenerateDocumentationFile>false</GenerateDocumentationFile>
            </PropertyGroup>

            <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <!-- No terminal beside the finished game on Windows. "dotnet run" keeps it, for the log -->
                <OutputType>WinExe</OutputType>
                {PUBLISH}
            </PropertyGroup>

            <ItemGroup>
                <!-- Scripts, effects and settings are found by reflection: keep the engine and the game whole when trimming -->
                <TrimmerRootAssembly Include="SolciteEngine" />
                <TrimmerRootAssembly Include="{EXENAME}" />
                <!-- BepuPhysics creates its constraint processors with Activator.CreateInstance: trimmed or Native AOT, the first Rigidbody would crash -->
                <TrimmerRootAssembly Include="BepuPhysics" />
                <TrimmerRootAssembly Include="BepuUtilities" />
            </ItemGroup>

            <ItemGroup>
                <!-- Only the runtime of the engine: its Game configuration (no editor, no Roslyn), without the engine's own sample game and assets -->
                <ProjectReference Include="{ENGINE}" SetConfiguration="Configuration=Game" AdditionalProperties="EmbedGeneratedGame=false" />
            </ItemGroup>

            <ItemGroup>
                <!-- Models, textures, sounds, meshes, shaders and UI images of the game: the game loads them from Assets/Game -->
                {GAMEASSETS}
                <!-- The engine's own files -->
                <None Include="{ENGINEDIR}Shaders\**\*.*" Exclude="{ENGINEDIR}Shaders\Custom\**" CopyToOutputDirectory="PreserveNewest" Link="Shaders\%(RecursiveDir)%(Filename)%(Extension)" />
                <None Include="{ENGINEDIR}Assets\Fonts\**\*.*" CopyToOutputDirectory="PreserveNewest" Link="Assets\Fonts\%(RecursiveDir)%(Filename)%(Extension)" />
                {CUSTOMSHADERS}
                <None Include="{SKYBOX}\**\*.*" Exclude="{SKYBOX}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Assets\Skybox\%(RecursiveDir)%(Filename)%(Extension)" />
                <None Include="{PREFABS}\**\*.*" Exclude="{PREFABS}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Prefabs\%(RecursiveDir)%(Filename)%(Extension)" />
            </ItemGroup>

        </Project>

        """;
}
