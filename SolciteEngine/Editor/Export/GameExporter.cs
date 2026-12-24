using System.Text;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.UI;
using static SolciteEngine.Editor.Export.CodeWriter;

namespace SolciteEngine.Editor.Export;

/// <summary>What <see cref="GameExporter"/> wrote.</summary>
public sealed record GenerateResult(string Folder, IReadOnlyList<string> Files, int Scenes, int Objects, int Terrains, int Waters,
    int UiElements, int Sounds, int CopiedFiles, IReadOnlyList<string> Warnings, string? PackSummary = null);

/// <summary>
/// The Save button: turns the editor's scenes into a small game project in <c>Generated/GeneratedGame</c>: a
/// <c>GeneratedGame.csproj</c>, one monolithic <c>Game.cs</c> and the <c>Assets</c> folder. <c>Game.cs</c> holds
/// <c>GameGenerator</c> (builds the game UI and registers every scene with the <see cref="SceneManager"/>, then loads the
/// first one), <c>UiGenerator</c> and, per scene and in its own namespace, <c>SceneGenerator</c> (calls the others),
/// <c>EnvironmentGenerator</c> (sun, rain, sky, lights), <c>PostProcessingGenerator</c> (the scene's Volume),
/// <c>TerrainGenerator</c>, <c>GrassGenerator</c>, <c>ObjectsGenerator</c>, <c>WaterGenerator</c> and <c>SoundsGenerator</c>.
/// Every model (.fbx, .gltf, .obj, ...), texture, sound and UI image the game uses is copied into
/// <c>GeneratedGame/Assets</c>; the csproj lists that folder, so a build ships it to <c>Assets/Game</c> next to the
/// executable. The csproj also builds the game on its own (<c>dotnet run --project Generated/GeneratedGame</c>).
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
            var files = new List<(string path, string text)>();
            var registered = new List<(string name, string ns)>();
            int objects = 0, terrains = 0, waters = 0, sounds = 0;

            var usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var scene in _scenes)
            {
                string id = Identifier(scene.Name);
                for (int i = 2; !usedFolders.Add(id); i++) id = Identifier(scene.Name) + i;
                string ns = $"{ExportContext.RootNamespace}.Scenes.{id}";
                var context = new ExportContext(scene, _paths, _ui, assets, warnings, ns);
                string dir = $"Scenes/{id}/";

                files.Add((dir + "SceneGenerator.cs", WriteSceneEntry(scene, ns)));
                files.Add((dir + EnvironmentExporter.FileName, EnvironmentExporter.Write(context)));
                files.Add((dir + PostProcessingExporter.FileName, PostProcessingExporter.Write(context)));
                files.Add((dir + TerrainExporter.FileName, TerrainExporter.Write(context)));
                files.Add((dir + GrassExporter.FileName, GrassExporter.Write(context)));
                files.Add((dir + ObjectsExporter.FileName, ObjectsExporter.Write(context)));
                files.Add((dir + WaterExporter.FileName, WaterExporter.Write(context)));
                files.Add((dir + SoundsExporter.FileName, SoundsExporter.Write(context)));

                registered.Add((scene.Name, ns));
                objects += context.Objects;
                terrains += context.Terrains;
                waters += context.Waters;
                sounds += context.Sounds;
            }

            DistanceFieldExporter.Write(_scenes, assets, MeshFieldStore.UserCache);
            TriangleTreeExporter.Write(_scenes, assets, TriangleTreeStore.UserCache);
            LodCacheExporter.Write(_scenes, assets);
            TextureCacheExporter.Write(_scenes, assets);

            var build = BuildSettings.Load(_paths);
            string? splashImage = null;
            if (build.Splash == SplashMode.Image)
            {
                string? file = build.ResolveSplashImage(_paths);
                splashImage = file != null ? assets.ShipFile(file, "Splash") : null;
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
                    File.WriteAllBytes(Path.Combine(staging, "icon.ico"), IconWriter.Ico(image));
                    iconFile = "icon.ico";
                    iconGame = assets.WriteData("Icon", "icon.png", path => File.WriteAllBytes(path, IconWriter.SquarePng(image, 256)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"Build window: the icon '{build.Icon}' could not be used ({e.Message}).");
                }
            }

            var uiContext = new ExportContext(_scenes[0], _paths, _ui, assets, warnings);
            files.Add((UiExporter.FileName, UiExporter.Write(uiContext)));
            files.Insert(0, ("GameGenerator.cs", WriteEntryPoint(registered, _paths.Name, build.Splash == SplashMode.Image && splashImage == null ? SplashMode.Default : build.Splash, splashImage, iconGame, build.PackPrefetch)));

            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(staging, "Game.cs"), Merge(files.Select(f => f.text)), utf8);
            File.WriteAllText(Path.Combine(staging, "GeneratedGame.csproj"), ProjectFileFor(warnings, build.Compilation, build.ExecutableName(), iconFile, build.Packing != AssetPacking.Loose), utf8);

            if (CreditsWriter.Write(_paths, warnings) is { } credits) File.WriteAllText(Path.Combine(staging, CreditsWriter.FileName), credits, utf8);

            // The compressed pack of the game's assets (the loose copies stay: the editor opens the compiled map from them).
            string? packSummary = null;
            string assetsFolder = Path.Combine(staging, "Assets");
            if (build.Packing != AssetPacking.Loose && Directory.Exists(assetsFolder))
            {
                var (quality, window) = AssetPackWriter.Settings(build.Packing);
                var pack = AssetPackWriter.Write(assetsFolder, Path.Combine(staging, AssetPack.FileName), quality, window, Path.Combine(folder, AssetPack.FileName));
                double mb(long bytes) => bytes / 1048576.0;
                packSummary = $"{AssetPack.FileName}: {pack.Files} files, {mb(pack.RawBytes):0.#} MB packed into {mb(pack.PackBytes):0.#} MB" +
                              (pack.RawBytes > 0 ? $" ({100.0 * (1.0 - (double)pack.PackBytes / pack.RawBytes):0}% smaller)" : "") + (pack.Reused ? ", unchanged since the last Save" : "") + ".";
            }

            SwapIn(staging, folder);

            return new GenerateResult(folder, new[] { "GeneratedGame.csproj", "Game.cs" }, _scenes.Count, objects, terrains, waters,
                uiContext.UiElements, sounds, assets.Copied, warnings, packSummary);
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }
    }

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

    /// <summary>
    /// Merges the pieces (each written by a <see cref="CodeWriter"/>: banner, usings, <c>namespace X;</c>, body) into one
    /// file: one banner and one set of usings, then every piece in a block namespace, then the standalone entry point.
    /// </summary>
    private static string Merge(IEnumerable<string> pieces)
    {
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        var bodies = new List<(string ns, string[] lines)>();
        foreach (var piece in pieces)
        {
            var lines = piece.Replace("\r\n", "\n").Split('\n');
            int at = Array.FindIndex(lines, l => l.StartsWith("namespace ", StringComparison.Ordinal) && l.EndsWith(';'));
            foreach (var line in lines.Take(at))
                if (line.StartsWith("using ", StringComparison.Ordinal)) usings.Add(line);
            string ns = lines[at]["namespace ".Length..^1];
            bodies.Add((ns, lines.Skip(at + 1).SkipWhile(l => l.Length == 0).ToArray()));
        }

        var sb = new StringBuilder();
        sb.Append("// <auto-generated>\n");
        sb.Append("// The generated game: the game UI, then every scene, starting with the first.\n");
        sb.Append("// Written by the SolciteEngine editor (Save button) on ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append(".\n");
        sb.Append("// Do not edit by hand: the whole Generated/GeneratedGame folder is rewritten every time you press Save.\n");
        sb.Append("// </auto-generated>\n#nullable enable\n");
        foreach (var u in usings) sb.Append(u).Append('\n');
        foreach (var (ns, lines) in bodies)
        {
            sb.Append("\nnamespace ").Append(ns).Append("\n{\n");
            foreach (var line in lines) sb.Append(line.Length == 0 ? "" : "    " + line).Append('\n');
            while (sb[^1] == '\n' && sb[^2] == '\n') sb.Length--;
            sb.Append("}\n");
        }
        sb.Append(StandaloneEntry.Replace("\r\n", "\n"));
        return sb.ToString();
    }

    /// <summary>Makes Game.cs a program of its own when GeneratedGame.csproj builds it (STANDALONE_GAME); inside SolciteEngine.csproj it is left out.</summary>
    private const string StandaloneEntry = """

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

                    using var window = new Window("SolciteEngine", 1280, 720, frames) { IsEditor = false, UncappedFps = novsync, ScreenshotPath = screenshot };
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

    private string ProjectFileFor(List<string> warnings, CompilationType compilation, string exeName, string? iconFile, bool packed)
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
                            $"""<None Include="{Relative(_paths.CustomShaders)}\**\*.*" Exclude="{Relative(_paths.CustomShaders)}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Shaders\Custom\%(RecursiveDir)%(Filename)%(Extension)" />""" + "\n                " +
                            "<!-- Installed packages -->\n                " +
                            $"""<Compile Include="{Relative(_paths.ThirdParty)}\**\*.cs" />""" + "\n                " +
                            $"""<None Include="{Relative(_paths.ThirdParty)}\**\*{ShaderLibrary.Extension}" CopyToOutputDirectory="PreserveNewest" Link="Shaders\Custom\%(Filename)%(Extension)" />""" + "\n                " +
                            $"""<None Include="{Relative(_paths.ThirdParty)}\**\*{Prefab.Extension}" CopyToOutputDirectory="PreserveNewest" Link="Prefabs\%(Filename)%(Extension)" />""";
        }
        else
        {
            warnings.Add("The SolciteEngine sources (SolciteEngine.csproj) were not found: edit the ProjectReference in GeneratedGame.csproj to build the game.");
            engineProject = @"..\..\SolciteEngine.csproj";
            engineDirectory = @"..\..\";
        }
        return ProjectFile.Replace("{SKYBOX}", Relative(_paths.Skybox)).Replace("{PREFABS}", Relative(_paths.Prefabs))
            .Replace("{ENGINEDIR}", engineDirectory).Replace("{ENGINE}", engineProject).Replace("{CUSTOMSHADERS}", customShaders)
            .Replace("{PUBLISH}", PublishProperties(compilation))
            .Replace("{GAMEASSETS}", packed
                ? """<None Include="Assets.pak" CopyToOutputDirectory="PreserveNewest" />"""
                : """<None Include="Assets\**\*.*" CopyToOutputDirectory="PreserveNewest" Link="Assets\Game\%(RecursiveDir)%(Filename)%(Extension)" />""")
            .Replace("{EXENAME}", System.Security.SecurityElement.Escape(exeName))
            .Replace("{ICON}", iconFile != null ? $"<ApplicationIcon>{iconFile}</ApplicationIcon>" : "<!-- no icon: set one in the Build window -->");
    }

    /// <summary>
    /// The publish properties of GeneratedGame.csproj for a compilation type (the Build window's "Compilation type"), as
    /// project-file lines to put inside a PropertyGroup. They apply to <c>dotnet publish -c Release -r &lt;platform&gt;</c>.
    /// </summary>
    public static string PublishProperties(CompilationType type)
    {
        const string indent = "                ";
        string[] lines = type switch
        {
            CompilationType.NativeAot => new[]
            {
                "<!-- Native AOT: machine code only (no IL to decompile), no .NET install needed. Needs the C++ build tools (Windows: Desktop development with C++; Linux: clang and zlib1g-dev) -->",
                "<SelfContained>true</SelfContained>",
                "<PublishAot>true</PublishAot>",
                "<OptimizationPreference>Speed</OptimizationPreference>",
            },
            CompilationType.Standard => new[]
            {
                "<!-- Standard .NET build: IL assemblies, the player needs the .NET 8 runtime -->",
                "<SelfContained>false</SelfContained>",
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
                <DebugType>none</DebugType>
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
                <!-- The authors and licences of the installed packages -->
                <None Include="CREDITS.txt" Condition="Exists('CREDITS.txt')" CopyToOutputDirectory="PreserveNewest" />
                <!-- The engine's own files -->
                <None Include="{ENGINEDIR}Shaders\**\*.*" Exclude="{ENGINEDIR}Shaders\Custom\**" CopyToOutputDirectory="PreserveNewest" Link="Shaders\%(RecursiveDir)%(Filename)%(Extension)" />
                <None Include="{ENGINEDIR}Assets\Fonts\**\*.*" CopyToOutputDirectory="PreserveNewest" Link="Assets\Fonts\%(RecursiveDir)%(Filename)%(Extension)" />
                {CUSTOMSHADERS}
                <None Include="{SKYBOX}\**\*.*" Exclude="{SKYBOX}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Assets\Skybox\%(RecursiveDir)%(Filename)%(Extension)" />
                <None Include="{PREFABS}\**\*.*" Exclude="{PREFABS}\**\*.reference" CopyToOutputDirectory="PreserveNewest" Link="Prefabs\%(RecursiveDir)%(Filename)%(Extension)" />
            </ItemGroup>

        </Project>

        """;

    /// <summary>A scene's SceneGenerator.cs: fills a scene by calling the scene's other generators in order.</summary>
    private static string WriteSceneEntry(Scene scene, string ns)
    {
        var w = new CodeWriter($"The scene '{scene.Name}': builds it by calling the other generators of this folder in order.", ns);
        w.Line($"/// <summary>Fills a new scene with everything of '{System.Security.SecurityElement.Escape(scene.Name)}'.</summary>");
        w.Open("public static class SceneGenerator");
        w.Open("public static void Build(Scene scene)");
        if (scene.CustomCollisions) w.Line("scene.CustomCollisions = true;   // Use your collisions");
        w.Line("EnvironmentGenerator.Build(scene);");
        w.Line("PostProcessingGenerator.Build(scene);");
        w.Line("TerrainGenerator.Build(scene);");
        w.Line("GrassGenerator.Build(scene);");
        w.Line("ObjectsGenerator.Build(scene);");
        w.Line("WaterGenerator.Build(scene);");
        w.Line("SoundsGenerator.Build(scene);   // after the objects, so sounds can follow them");
        w.Close();
        w.Close();
        return w.ToString();
    }

    private static string WriteEntryPoint(IReadOnlyList<(string name, string ns)> scenes, string gameName, SplashMode splash, string? splashImage, string? icon, bool prefetch)
    {
        var w = new CodeWriter("The entry point of the generated game: the game UI, then every scene, starting with the first.");
        w.Line("/// <summary>");
        w.Line("/// Builds the whole game the editor saved. Call <c>GameGenerator.Build(window)</c> instead of building a scene by hand.");
        w.Line("/// Scripts switch scenes with <c>Game.LoadScene(\"Name\")</c>.");
        w.Line("/// </summary>");
        w.Open("public static class GameGenerator");
        w.Line("/// <summary>True once the editor has generated a game (a project without one has an empty GameGenerator).</summary>");
        w.Line("public static readonly bool IsGenerated = true;");
        w.Line();
        w.Line("/// <summary>The scenes, in order: the game starts with the first one.</summary>");
        w.Line($"public static readonly string[] SceneNames = {{ {string.Join(", ", scenes.Select(s => Str(s.name)))} }};");
        w.Line();
        w.Line("/// <summary>Applies the Build window's settings (the start-up screen) to the window. Call it before <c>window.Run()</c>.</summary>");
        w.Open("public static void ApplyBuildSettings(Window window)");
        w.Line($"window.Splash.Mode = global::SolciteEngine.Scripting.SplashMode.{splash};");
        if (splash == SplashMode.Image && splashImage != null) w.Line($"window.Splash.ImagePath = {Str(splashImage)};");
        if (icon != null) w.Line($"window.IconPath = {Str(icon)};");
        w.Line($"window.PackPrefetch = {(prefetch ? "true" : "false")};   // with an Assets.pak: unpack in the background");
        w.Close();
        w.Line();
        w.Open("public static void Build(Window window)");
        w.Line($"global::SolciteEngine.Player.Data.SaveData.GameName = {Str(gameName)};   // DataSave/DataLoad use this game's save folder");
        w.Line("UiGenerator.Build(window.GameUi);");
        foreach (var (name, ns) in scenes)
            w.Line($"window.Scenes.Register({Str(name)}, global::{ns}.SceneGenerator.Build);");
        w.Line($"window.Scenes.LoadNow({Str(scenes[0].name)});");
        w.Close();
        w.Close();
        return w.ToString();
    }
}
