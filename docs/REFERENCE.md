# SolciteEngine reference

Detailed documentation of the editor and the engine API. For a quick start, see the [README](../README.md).

> **Paths.** In a project (`Project-<name>/`), scripts are in `assets/Scripts/`, prefabs in `assets/Prefabs/`, custom shaders in
> `assets/Shaders/Custom/` and the game the editor writes in `generated-game/`. The engine's own sandbox keeps the older
> `Scripts/`, `Prefabs/` and `Generated/GeneratedGame/` folders; paths below use the sandbox names.

| Key / mouse | Action |
|---|---|
| WASD, Q/E (or Ctrl/Space), Shift | move, down/up, sprint |
| Right mouse (hold) or **F1** | mouse look / toggle mouse capture |
| Scroll | zoom (FOV) |
| Left click | select the object under the cursor (editor, or with the debug window open) |
| **F2** | show/hide the debug window (hidden by default in the game) |
| **F5** | hot-reload shaders |
| Esc | quit (in the editor: deselect) |

## Windows installer (MSI)

Each release has `SolciteEngine-Editor-win-x64.msi`, a Windows Installer package of the editor. It installs for the
current user (no admin rights) into `%LocalAppData%\Programs\SolciteEngine`, adds Start menu and desktop shortcuts and
an entry in *Apps & features* (uninstall, repair), and replaces any SolciteEngine it finds. It needs the .NET 8 runtime
(or newer). Silent install: `msiexec /i SolciteEngine-Editor-win-x64.msi /qn`. Build one locally with
`./installer/build-msi.ps1` (WiX v5, restored by `dotnet`; output in `installer/bin/Release`).

## First launch

On its first start, and again after a graphics driver update, the editor shows a setup screen that:

1. checks the graphics driver (OpenGL 4.1 or newer is required; 4.3 is used where available) and reports the renderer and the anti-aliasing available;
2. checks the native libraries it needs (GLFW, Skia, Assimp) and tells you what to install if one is missing;
3. compiles every engine shader once and stores the linked GPU programs in a **shader cache**;
4. prepares the per-user folders and records the result in `setup.json`.

The shader cache (`shader-cache/<driver>/` in the engine's user data folder: `%LocalAppData%/SolciteEngine` on Windows,
`~/.local/share/SolciteEngine` on Linux) is keyed by the shader source and the exact driver, so later starts load the
programs from disk instead of compiling them, and a new driver gets a fresh cache. Games use the same cache. Delete the
folder at any time to rebuild it, or start the editor with `--setup` to run the setup again. (OpenGL itself is the
driver's: the engine uses it through OpenTK, so there is nothing to compile for it.)

## Projects

A project is a `Project-<name>` folder, laid out like a Unity project:

```
Project-MyGame/
  infos.json                 name, engine and creation date: marks the folder as a project
  assets/                    everything you author
    Scripts/                 C# scripts, compiled live by the editor
    Models/ Textures/ Sounds/ Skybox/ Prefabs/ Shaders/Custom/
    tree.glb
    tree.glb.reference       the asset's identity (GUID, type), next to every asset
  generated-game/            what Save writes: the whole game (scenes, UI) as a small C# project
  cache/                     asset index and editor settings; rebuilt by the editor, safe to delete
```

Every file in `assets/` gets a `<file>.reference` companion with a stable GUID and its type, created and kept up to date
by the editor (orphans are removed, and `cache/asset-index.json` maps GUIDs to paths). Move or rename an asset together
with its `.reference` file to keep its identity. References are not shipped with a game.

**Save** (or Ctrl+S) writes the map into `generated-game/`. Reopening the project compiles it in memory and shows the map as it was
left. The folder button in the toolbar returns to the launcher. Recent projects are stored in
`recent-projects.json` in the same user data folder.

## Version control

Each project can live in a git repository (GitHub or any other remote). In the editor, the toolbar's **up-arrow** button
opens the version control panel: start a repository (`cache/` and the build folders are ignored), commit all changes with
a message, set the GitHub remote URL, then pull and push. It needs `git` on the PATH, and git signed in to GitHub
(credential manager or SSH key). Press **Save** before committing: only what is saved gets committed.

## MCP server (drive the editor from an AI client)

> ⚠️ **New and experimental.** `execute_script` runs any C# code with your user's rights: anyone who has the token can do
> anything you can. Keep it secret, and close the editor or stop the server when you're done.

Start the editor with `--mcp [port]` (default `8765`), or use **Start MCP server** in the editor's MCP menu, and it serves twelve tools over MCP (JSON-RPC over HTTP, localhost only,
`http://127.0.0.1:8765/mcp`). The calls run on the editor's thread, on the open scene:

| Tool | Arguments | What it does |
|---|---|---|
| `execute_script` | `content` | Compiles a C# snippet (method body, `scene` and `print(...)` in scope) and runs it |
| `create_object` | `type`, `name`, `properties` | Adds a Cube/Sphere/Plane/Cylinder/Cone/Capsule/Torus/Decal, PointLight or SpotLight; `properties` sets `position`, `rotation` (degrees), `scale`, `color` and any other public property |
| `set_properties` | `path`, `properties`, `component` | Changes an existing object or light, or with `component` one of its scripts (`Decal`, `Rigidbody`, your own...) or its `Material`. With `path: "Volume"`, `component` is a part of the scene's post-processing (`Saail`, `ToneMapping`, `Bloom`...); all values are checked first, so a bad one changes nothing |
| `delete_object` | `name` | Deletes an object (or light, sound) by name or `Parent/Child` path |
| `get_tree` | | The scene as JSON: objects, transforms, scripts, lights, available script types |
| `attach_component` | `type`, `path`, `where` | Attaches a script class (or a PointLight/SpotLight) to the object at `path`; `where` is `self` (default) or `children` |
| `create_script` | `content`, `name` | Writes `Scripts/<name>.cs` in the project and compiles the scripts (errors are returned) |
| `compile_game` | | Same as the Save button: scripts, then the game into `generated-game/` |
| `set_camera` | `position`, `target`, `fov` | Moves the editor's camera; any argument left out keeps its value |
| `focus_object` | `name`, `from`, `distance` | Frames an object or light, like the F key; `from` is the direction to look from (e.g. `[0,1,1]`) |
| `screenshot` | `ui`, `width`, `position`, `target`, `focus` | A PNG of the 3D view (no panels), or of the whole window with `ui: true`; can move the camera first. Returned as an MCP image, at most `width` pixels wide (default 1024) |
| `get_logs` | `level`, `since`, `contains`, `limit` | The editor's recent log lines (the last 1000 are kept): compile errors, warnings, scripts' `Game.Log(...)` lines. Each line has an id; pass the last one as `since` to get only new lines |

**Token.** Every request must send `Authorization: Bearer <token>`. The token is made at the first start and kept in
`SolciteEngine/mcp-token` in your local application data (`%LOCALAPPDATA%` on Windows, `~/.local/share` on Linux);
delete that file to get a new one. Requests from web pages (with an `Origin` header), with another `Host`, or not sent as
`application/json` are refused.

Claude Code: use **Copy command** in the editor's MCP menu, or:
`claude mcp add --transport http solcite http://127.0.0.1:8765/mcp --header "Authorization: Bearer <token>"`.
If you added the server before it needed a token, run `claude mcp remove solcite` first.

A refused request gets one of these HTTP statuses:

| Status | Reason |
|---|---|
| `401` | The token is missing or wrong |
| `403` | The request has an `Origin` header, or its `Host` is not `127.0.0.1:<port>` or `localhost:<port>` |
| `413` | The body is larger than 4 MB |
| `415` | The `Content-Type` is not `application/json` |

## Screenshots of editor menus

`--menu <projects|vcs|settings|build>` opens that toolbar menu at start; it works with `--frames` and `--screenshot`, e.g.
`dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --menu vcs --frames 10 --screenshot vcs.png`.

## Running and shipping a game

```bash
dotnet run --project Project-MyGame/generated-game                    # play it
dotnet publish Project-MyGame/generated-game -c Release -r win-x64   # ship it
```

A shipped game (with the Build window's *Assets* set to a pack, the assets are in one compressed `Assets.pak`) contains the game code, the engine runtime (without the editor or Roslyn), the shaders, the UI fonts, the
game's own assets and the native libraries (OpenGL/GLFW, OpenAL, Skia, Assimp) of **one** platform. The publish step
produces a trimmed, precompiled single executable with the native libraries beside it. Without `-r`, the build targets
the current machine only.

The editor itself ships no game: the `Editor` configuration leaves the generated game out of the program, and CI fails if
it ever contains one.

## The Build window

The **Build** button next to Save opens a window with the settings of the shipped game. They are saved in `build.json` in
the project folder (commit it) and applied by **Save**:

| Setting | Choices |
|---|---|
| Compilation type | `ReadyToRun` (trimmed single-file exe, the default), `Native AOT` (machine code, nothing to decompile, needs the C++ build tools to publish), `Standard` (plain .NET, the player needs the .NET 8 runtime) |
| Assets | `Loose files` (the default: one file each in `Assets/Game`), `Compressed pack, fast` or `Compressed pack, smallest`: one `Assets.pak` (Brotli, every file compressed on its own). The game **streams** it: a file is unpacked the first time it is asked for (a model with its textures at once) into a cache folder in the user's local app data, and with *Unpack in the background* spare threads unpack the rest while the game runs. The next start finds the cache ready, and a new version of the game replaces the old cache. Already compressed files (png, jpg, ogg, mp3) are stored as they are. Save reuses the last pack when no asset changed. |
| Executable name | the name of the exe (`MyGame` gives `MyGame.exe`); empty keeps `GeneratedGame` |
| Icon | a png / jpg / ico (drop it on the icon frame): the Windows exe's icon (an `.ico` with every size is made for you) and the game window's icon on every platform |
| Splash screen | the SolciteEngine splash, your own picture (drop a png / jpg on the window while Build is open), or none |

**Build game** (top of the window) compiles, then runs `dotnet publish` of the generated game for the chosen platform (Windows
x64, Linux x64, macOS Apple silicon or Intel) into `builds/<name>-<platform>/` in the project, showing the output as it
comes; **Cancel** stops it and **Open folder** shows the result. It needs the .NET 8 SDK on the PATH and the engine sources
(the game is built against them). ReadyToRun and Native AOT build for the system the editor runs on; Standard builds for any
platform. From the command line, `--build-game` does the same and closes with exit code 0 (built) or 1 (failed):
`dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --build-game`.

More options will land here later.

## Build configurations

| Configuration | Purpose |
|---|---|
| `Editor` | the map editor (debug build); starts on the project launcher |
| `Game` | the game runtime without the editor (optimised) |
| `Debug` / `Release` | the default builds; `--editor` / `--game` choose the mode |

```bash
dotnet build SolciteEngine -c Editor
dotnet build SolciteEngine -c Game
SolciteEngine/publish-game.ps1            # Windows: Native AOT executable (needs the Visual Studio C++ build tools)
SolciteEngine/publish-game.ps1 -NoAot     # Windows: trimmed ReadyToRun single-file executable
```

### Command line

| Option | Effect |
|---|---|
| `--editor` / `--game` | force editor or game mode |
| `--project <folder>` | open a project without the launcher |
| `--mcp [port]` | editor: serve the MCP tools on `http://127.0.0.1:<port>/mcp` (default 8765); clients need the [token](#mcp-server-drive-the-editor-from-an-ai-client) |
| `--sandbox` | open the engine's own folder as a project |
| `--setup` | run the first-launch setup again |
| `--launcher` | show the launcher even with `--frames` |
| `--frames N` | close after N frames (smoke tests) |
| `--screenshot <file.png>` | with `--frames`: save the last frame |
| `--camera x,y,z,tx,ty,tz` | fix the view (screenshots) |
| `--new-project <folder> <name>` | the editor: create a project in `<folder>` and open it (with `--animation`: an Animation project) |
| `--render` | the editor: render the open Animation project to `renders/*.mp4`, then close. Overrides: `--render-size 1280x720`, `--render-fps N`, `--render-seconds S`, `--render-samples N`, `--render-supersampling N` |
| `--testroom` | a closed cubic test room (red / green / blue / white walls, a red and a green ball, one white light) for lighting tests; `--camera` still overrides the view |
| `--lights N` | the new-project scene at night with N coloured lamps (every 8th a spot light with a shadow), to test speed |
| `--meshes N` | the new-project scene with N different round shapes of 3,000 to 6,000 triangles, to test speed |
| `--prepass` | always draw a depth prepass, to compare speed; `--off Prepass` never does (without either, it starts by itself) |
| `--dense N` | the new-project scene with N shapes of 320,000 triangles, to test SAOS; add `--off Software` or `--off Streaming` to compare without the software rasterizer or geometry streaming |
| `--saail [low\|medium\|high]` | turn on [SAAIL](#saail-real-time-indirect-light-everywhere) (medium by default) |
| `--asail [low\|medium\|high]` | the same in its `Advanced` mode, [ASAIL](#asail-rays-through-triangles) |
| `--saail-fill` | with `--saail` or `--asail`: do all its probes in the first frame (slow), for screenshots |
| `--view <name>` | start in a debug view: `Lighting`, `Indirect`, `Probes`, `DistanceField`, `LightingCache`, [`TriangleScene`](#asail-rays-through-triangles)... |
| `--sea` | the new-project scene with a sea to the horizon, to look at the waves |
| `--novsync` | uncap the frame rate |
| `--renderscale 0.7` | draw the scene at this share of the width and height, scaled up by TAA |
| `--nosplash` | game: start without the start-up screen |
| `--build-game` | editor: build the game like the Build window's button, then close (exit code 0 or 1) |
| `--debug` | enable the debug flag |

## Continuous integration

GitHub Actions (`.github/workflows/`):

- **CI/CD** (`ci.yml`) runs on every push and pull request. It builds the `Editor` and `Game` configurations on
  Ubuntu and Windows, builds the generated game project, checks that the editor build contains no game, and runs the
  tests (`tests/SolciteEngine.Tests`, xUnit).
- On a push to `main` (or a `v*` tag, or a manual run on `main`) it then publishes the editor and the game for `win-x64`
  and `linux-x64`, plus an installer (the `SolciteEngine-Editor-win-x64.msi` package on Windows, the downloader on
  Linux), and attaches them to a GitHub release, **only
  if the test gate passes**: at least 97% of all tests pass and **no critical test fails**. A tag `v1.2.3` gives release
  `v1.2.3`; a push to `main` gives `v<Version>.<run number>` (e.g. `v0.1.0.42`, `<Version>` from `SolciteEngine.csproj`).
- Critical tests are marked `[Fact, Trait(Critical.Category, Critical.Value)]` (start-up, loading and saves). The gate is
  `.github/scripts/test_gate.py`; it reads the TRX reports and writes a summary on the workflow run. Run the tests
  locally with `dotnet test tests/SolciteEngine.Tests` (critical only: add `--filter Category=Critical`).

## Live collaboration

Several editors can work on the same scene at once. One hosts with the **Cloud** button in the toolbar and gets a session ID
and a 4-digit passkey; up to 8 guests join with them (on a local network the ID and passkey are enough, elsewhere give the
host's address). Objects, lights, water and the environment are mirrored live, and everyone sees the others' cameras.
Terrains, sounds and the UI are not mirrored, and project files are shared through git (**Version control**). The traffic is
plain TCP, **not encrypted**: use a LAN, a VPN or an SSH tunnel. Ports: 8777 (TCP), 8778 (UDP, discovery).

## Source layout

```
SolciteEngine/
  Program.cs            entry point: command line, editor or game start-up
  Core/                 window and render loop, scene graph, materials, models, lights, sky, clouds, water, terrain,
                        grass, collisions, NavMesh (navigation mesh and pathfinding), Skeleton, AnimationClip and SkeletonPose (skeletal animation), post-processing base classes
  Effects/              BloomEffect, DepthOfFieldEffect, SunRaysEffect, VignetteEffect, ChromaticAberrationEffect,
                        FilmGrainEffect, ColorGradingEffect, ColorCorrectionEffect, FxaaEffect, SsrEffect, SsgiEffect, SsaoEffect, ContactShadowsEffect, TaaEffect, MotionBlurEffect, LensFlareEffect
  Core/Physics/         PhysicsWorld: the BepuPhysics simulation behind Rigidbody (fixed step, static world, queries)
  Scripting/            Script (base class), Game (the API for scripts), Rigidbody and the joints, NavMeshSurface and NavMeshAgent, Animator, TwoBoneIK, LookAtIK, ScriptCompiler (Roslyn, editor only)
  Player/Data/          SaveData: game saves (DataSave, DataLoad, DataUpdate, DataDelete), one JSON file per save
  Editor/               the map editor, project launcher and loader, exporter (Save), importers, gizmos
  Gui/                  the immediate-mode UI toolkit (SkiaSharp)
  UI/                   debug panels, parameter editor, the game's own UI (HUD, menus)
  Utils/                primitives, asset helpers, logging, maths
  Shaders/              GLSL shaders and custom shaders (.shader)
  Assets/               fonts and engine assets copied next to the executable
  Generated/            the engine's own saved game (Save output)
```

## The map editor and the generated map

Start the editor with the **Editor** build configuration (or `--editor`; `--game` forces game mode). It opens the
project launcher, then the chosen project (see [Projects](#projects)).

**Workflow:** build the map in the editor, press **Play** to try it (**Stop** restores the scene), press **Save**,
run the game (`dotnet run --project Generated/GeneratedGame`). Save (1) compiles `Scripts/*.cs` and reports errors, and (2) writes the whole scene to
`Generated/GeneratedGame/`, a small game project (a `.csproj` and one C# file) that rebuilds it: terrain heights and paint, every object with its model,
material, texture, transform, collision mode and attached scripts, water, sun, sky, clouds and lights. Models and
textures from anywhere on your disk are copied into the project so it is self-contained. When a project is opened again,
the editor compiles the saved game in memory and shows the map as it was left.

| In the editor | |
|---|---|
| **Fly** | hold the right mouse button and use WASD / QE, Shift to sprint, scroll to zoom |
| **Import models** | drop `.fbx` `.gltf` `.glb` `.obj` `.dae` files from your file manager onto the window; they load from where they are and are copied into `Assets/Models/` on Save |
| **Add things** | the **+** button of the **Hierarchy** (shapes, point light, water that lies or flows, player, camera, sound), or drag a tile from the **Project** panel into the viewport (it lands where the mouse points) |
| **Select** | click an object or light in the viewport, or pick anything in the **Hierarchy**: objects, lights, water, sounds, the scene's **Volume** (post-processing) and **Environment** (sun, sky, rain, fog). The **Inspector** edits whatever is selected |
| **Move / Rotate / Scale** | tools **W / E / R** (Q = select). **Drag an object itself** to slide it over the ground (Shift + drag = up/down; works with Q and W). Arrows move along one axis, rings rotate, cube handles scale per axis and the centre cube scales uniformly. The toolbar switches World/Local axes and turns on **Snap** (moves land on the grid; steps in the gear menu) |
| **Player and camera** | **Hierarchy > + > Player** adds a capsule tagged `Player` that walks with WASD/arrows (Shift runs, Space jumps), plus a **Camera** that follows it; **Camera** adds one on its own. Pick the camera's **Mode** in the Inspector: ThirdPerson, FirstPerson, TopDown or Fixed |
| **Player view** | **Play** looks through the game camera; **Free view** in the toolbar flies around while the game runs, **Player view** goes back. Stop puts your editor camera back |
| **Lighting** | select **Environment** in the Hierarchy for the sun (time of day, latitude, season), ambient, physical sky, clouds, rain and fog; every point/spot light is in the Hierarchy too, with a marker in the viewport you can pick and move |
| **Render** | the scene's **Volume** (Hierarchy) holds tone mapping, exposure and every post-processing effect; the **Render** tab next to the Inspector has shadows, skybox, VSync and quality |
| **Lights** | **+ > Point light** or **+ > Spot light**, as many as you want (position, direction, cone angles, range in the Inspector) |
| **Attach / parent** | in the Hierarchy, drag an object onto another to make it its child (it then moves, turns and scales with it), or drag a light or sound onto an object to attach it; it stays where it is in the world. Drag it onto *Drop here: back to the scene* (shown while dragging) to undo. In code: `obj.SetParent(parent)`, `light.AttachTo(obj)`, `sound.AttachTo(obj)` |
| **Delete / Duplicate / Focus** | `Del` / `Ctrl+D` / `F` (or double-click in the Hierarchy) |
| **Undo / Redo** | `Ctrl+Z` / `Ctrl+Y` or `Ctrl+Shift+Z` (`Cmd` on macOS), or the toolbar buttons ([details](#undo-and-redo)) |
| **Scripts** | **Project > Scripts** (bottom panel) creates scripts and opens them in your own editor (below); drag a script onto an object, in the viewport or the Hierarchy, to attach it |
| **Scenes** | the scene button at the top of the Hierarchy opens, adds, renames and deletes scenes (below) |
| **Game UI** | the **UI** tab next to the Hierarchy designs the game's HUD and menus (below) |
| **Terrain** | the Terrain tool (below) |

Like Unity, the **Hierarchy** is on the left, the **Inspector** on the right, and the **Project** browser (shapes, models,
prefabs, scripts, shaders, sounds), the **Console** and the **API** reference along the bottom; drag the thin bars between
them to resize.

### Scenes

A game has one or more scenes, each with its own environment, objects, sounds and **Volume** (post-processing). The scene
button at the top of the Hierarchy switches between them, adds new ones, renames them and picks the one the game starts
with. Save writes every scene (`Generated/GeneratedGame/Scenes/<Name>/`). Scripts switch scenes like Unity's
SceneManager; the new scene starts fresh at the end of the frame:

```csharp
Game.LoadScene("Level 2");     // Game.ReloadScene() starts the current one again
Game.Log(Game.SceneName);      // Game.SceneNames lists them all
```

`dotnet run -c Game -- --scene "Level 2"` starts the compiled game in another scene, to test it.

### The code editor

Double-click a script or a shader in the Project panel to open it in a tab above the view, next to **Scene**. C# and the
[shader language](../SolciteEngine/Shaders/SHADER_API.txt) are coloured, and errors are underlined on their line after the
file is saved.

| | |
|---|---|
| Save the file | `Ctrl+S` (Play and Save write every changed file too) |
| Undo / redo | `Ctrl+Z` / `Ctrl+Y` or `Ctrl+Shift+Z` |
| Indent / outdent | `Tab` / `Shift+Tab` |
| Comment the lines | `Ctrl+/` (`Ctrl+:` on AZERTY) |
| Copy, cut, paste, select all | `Ctrl+C`, `Ctrl+X`, `Ctrl+V`, `Ctrl+A` (copy or cut with nothing selected takes the line) |
| Suggestions | they appear as you type and after a `.`; `Ctrl+Space` asks for them |
| Take a suggestion | `Tab`, `Enter` or a click (`Up` / `Down` choose) |
| Close the suggestions, then leave the text | `Esc` |

A saved script is recompiled and the new code is swapped onto every object (turn this off in the gear menu); a saved
shader reloads by itself. A file changed by another program is read again, or offers **Reload** if you have unsaved edits.

In scripts the suggestions come from Roslyn, the C# compiler the editor already uses, so they know your other scripts and
show what the engine's methods take; in shaders they are the language's words and the names in the file.

**External** opens the file in your own editor, and unticking **Built-in code
editor** in the gear menu makes double-click do so too. The program is Visual Studio Code (`code`, which must be on the
PATH) unless you name another in the gear menu: `rider`, `notepad`, ... or `default`. **Open project in editor** always
uses it. Settings are kept in `editor.settings.json` next to the project file.

### Designing the game's UI

Open the **UI** tab next to the Hierarchy. Add a Panel, Label, Button, Progress bar, Slider, Check box, Text box, Image, Image button or Shape (or a
ready-made HUD / Menu preset), click it in the viewport to select it, drag it to move it and drag its corner to resize it
(`Snap` rounds to 8 px). Elements nest inside panels and are placed from an **anchor** of their parent (corners, edges,
centre or stretch) plus an offset, so they stay in place at any window size; *UI scale* enlarges everything. The properties
tab sets text, font size, colours, border, corners, value range, image and what a button does. Drop an image file on the
window to use it (it is copied to `Assets/UI` on Save).

A button's **Action** is `quit`, `show:Name`, `hide:Name`, `toggle:Name`, `cursor:on`, `cursor:off`, or any other text,
which reaches your code. Play shows the UI working; Save writes it into the generated game, which builds it at
start. Scripts reach it by name:

```csharp
Game.Ui.Find("HealthBar").Value = 0.4f;               // progress bar / slider value
Game.Ui.Find("Score").Text = $"Score {score}";        // label text
Game.Ui.Find("PauseMenu").Visible = true;
Game.Ui.ActionTriggered += e => { if (e.Action == "start") { /* ... */ } };   // custom button actions
Game.Ui.Find("Volume").Changed += e => volume = e.Value;                      // slider / checkbox / text box changes
```

#### Building UI in code

Scripts can also create the UI themselves with typed elements (no `using` needed):

| Class | What it is |
|---|---|
| `Frame` | a box that holds other elements (background, border, corners) |
| `TextLabel` | a piece of text |
| `TextButton` | a button with text (`Clicked` event or an `Action`) |
| `Image` | a picture from `ImagePath`, tinted by `Tint` |
| `ImageButton` | a clickable picture (`Clicked` / `Action`, like a `TextButton`) |
| `BasicObject` | a simple shape: `UiShape.Line`, `Rectangle`, `Ellipse`, `Triangle` in the colour `Fill` (`Filled = false` outlines it with `Thickness`) |

**Props** modify an element's look; add them to `Props` (or with `AddProp`):

- `CornerProp(radius)` rounds the corners (overrides `CornerRadius`).
- `GradientProp(from, to, rotation)` fills the background with a gradient (0° = left to right, 90° = top to bottom); on a
  `BasicObject` it replaces the `Fill` colour.

```csharp
var card = Game.Ui.Add(new Frame
{
    Anchor = UiAnchor.Center, Size = new Vector2(360f, 220f),
    Props = { new CornerProp(20f), new GradientProp(new Color4(0.1f, 0.1f, 0.3f, 0.95f), new Color4(0.5f, 0.1f, 0.4f, 0.95f), 45f) },
});
card.Add(new TextLabel("Game over") { Name = "Title", Offset = new Vector2(16f, 12f), FontSize = 26f, Bold = true });
card.Add(BasicObject.Line(new Vector2(16f, 52f), new Vector2(344f, 52f), 2f));   // a separator, in pixels inside the card
var retry = card.Add(new TextButton("Retry") { Offset = new Vector2(16f, 150f), Props = { new CornerProp(22f) } });
retry.Clicked += _ => Game.ReloadScene();
card.Add(new ImageButton("Assets/UI/home.png") { Anchor = UiAnchor.BottomRight, Offset = new Vector2(-16f, -16f), Size = new Vector2(48f, 48f) });

Game.Ui.Find<TextLabel>("Title")!.Text = "You win!";   // Find<T> returns the element as its class
```

The game's UI is written in **Liberation Sans**, the default font of Unity's TextMeshPro (LiberationSans SDF), shipped in
`Assets/Fonts` (SIL Open Font License); the editor's own interface keeps Inter. `Bold = true` uses Liberation Sans Bold.

The editor's UI tab adds the same elements (ImageButton and Shape buttons included) and has a **Props** section to add or
remove a CornerProp and a GradientProp on the selected element; Save writes them into the generated game.

Not saved in the map: C# lambdas set in code (`OnUpdate`, `OnKeyDown`...). Each scene's Volume (post-processing settings) is saved; the effects themselves are added in
`Program.cs`. Everything else in the scene is written, including objects you created in code.

### Undo and redo

One finished action is one step: a gizmo drag, a click in the Inspector, a brush stroke, a text field you leave, one MCP
call. It covers objects (also deleted ones, their children, materials and scripts), lights, reflection probes, water,
sounds, terrain, grass, the environment, the Volume and the game UI. Each scene keeps its last 100 steps; the game UI has
its own history, used while the **UI** tab is in front.

Not undone:

- creating, deleting, renaming or reordering **scenes**;
- **files**: saved prefabs, created or edited scripts, imported assets, what Save writes;
- anything done while **playing** or during a **live collaboration** session (undo is off; a session clears the history);
- objects a script destroyed with `Destroy()` (for example through MCP `execute_script`).

## Importing models (FBX, glTF, OBJ...) and collisions

`LoadModel("Assets/Models/thing.fbx")`, `Model.Load(path)` and the editor all use the same importer (Assimp):

- Textures are found wherever the model keeps them: next to it, in sub-folders, under the **absolute path of the
  artist's machine** (it falls back to searching for the file name near the model), or **embedded in the file**
  (`.glb`, many FBX). Diffuse/base-colour, normal (or bump) and specular maps are used, plus material colour and opacity.
  glTF/GLB metallic-roughness factors and maps, occlusion and emissive maps are used too (see [Materials (PBR)](#materials-pbr)).
- The editor sizes an import: a model that looks like centimetres (larger than 40 units) is scaled by 0.01. Animated models keep their
  skeleton and clips (see *Skeletal animation* below).
- Supported: glTF/GLB (embedded and external textures), OBJ + MTL and FBX, all through Assimp.

Every object is solid by default. `obj.Collision` is `None`, `Box`, `Sphere`, `Capsule` or `Mesh` (exact triangles, accelerated by a
BVH that is built when a model is imported). `MoveAndSlide` (below) is for characters you steer yourself; for things that
fall, tumble and get pushed, use the **rigid-body physics** that follows it.

```csharp
// A player: gravity + sliding along walls and over terrain and imported models.
var result = self.MoveAndSlide(velocity * dt, radius: 0.5f);        // moves the object like a sphere
if (result.Grounded && Game.WasKeyPressed(Keys.Space)) velocity.Y = 6f;
scene.MoveAndSlide(position, delta, radius, ignore: self);          // the same without an object
scene.OverlapSphere(center, radius);                                // which solid objects are near
obj.OnCollision = (self, other, normal) => { ... };                 // and scripts get OnCollision(other, normal)
```

## Scripts

A script is a C# class in `Scripts/` that inherits `Script`; attach it to any object in the Inspector or with
`obj.AddScript(new Spin { DegreesPerSecond = 90f })`.

```csharp
public class Spin : Script
{
    public float DegreesPerSecond = 45f;                  // public fields/properties of simple types show in the editor
    public override void OnUpdate(float deltaTime) => Self.RotateY(DegreesPerSecond * deltaTime);
}
```

Hooks: `OnStart`, `OnUpdate(dt)`, `OnLateUpdate(dt)` (after every object updated: cameras), `OnKeyDown/OnKeyHeld/OnKeyUp(key, mouseWorld, cameraPosition)`,
`OnCollision(other, normal)`, `OnDestroy`. Properties: `Self` (the object), `Scene`, `Game`, `Enabled`.
`Game` is the small API (the editor's Code > API tab lists all of it, with descriptions):

- **Time**: `Time`, `DeltaTime`, `UnscaledDeltaTime`, `TimeScale` (0.5 = slow motion), `Paused`.
- **Controllers** (Xbox, PlayStation, Switch and other pads; plug them in at any time): `Game.Gamepad` is the one in use,
  `Game.GetGamepad(0..3)` one per player. It has `Connected`, `Name`, `Kind`, `LeftStick`/`RightStick` (Y up),
  `LeftTrigger`/`RightTrigger` (0 to 1), `IsDown`, `WasPressed`, `WasReleased`; `Game.IsButtonDown`,
  `Game.WasButtonPressed` and `Game.WasButtonReleased` are shortcuts. Buttons are named as on Xbox
  (`GamepadButton.A` is PlayStation's Cross). `PlayerController`, `GameCamera`, the free camera and the game's menus
  (D-pad, A, B) work with them already. On a DualSense plugged in by USB (`HasAdaptiveTriggers`),
  `SetLeftTriggerEffect`/`SetRightTriggerEffect` take `TriggerEffect.Resistance(start, force)`,
  `.Weapon(start, end, force)`, `.Vibration(start, force, frequency)` or `.Off`. `Rumble(strong, weak, seconds)` shakes any
  controller with motors (Xbox, PlayStation and others). For an unknown pad, put an SDL `gamecontrollerdb.txt` in `Assets`.
- **Input**: `IsKeyDown`, `WasKeyPressed`, `WasKeyReleased`, `IsMouseDown`, `WasMousePressed`, `WasMouseReleased`,
  `MousePosition`, `MouseDelta`, `MouseScroll`, `IsMouseOverUi`, `MouseWorldPosition`, `MouseHit`, `CursorLocked`,
  `FreeCamera` (false = WASD no longer flies the camera).
- **Objects**: `Find(name)`, `FindByTag(tag)`, `Spawn("cube", position, color)`, `SpawnModel(file, position)`,
  `Instantiate(original, position)`, `Destroy(obj)`, `Destroy(obj, seconds)`.
- **Queries**: `Raycast(origin, direction, maxDistance)` (a `RaycastHit` with `Object`, `Point`, `Distance`),
  `OverlapSphere(center, radius)`, `GroundHeight(x, z)`.
- **Timers**: `After(seconds, action)`, `Every(seconds, action)`; both return a `GameTimer` you can `Cancel()` or pause.
- **World**: `StartRain`, `StopRain`, `Rain`, `Sun`, `SetTimeOfDay`, `Fog`, `AddLight(position, color, intensity, range)`,
  `RemoveLight`, `PlaySound`, `FindSound`, `Ui`, `Camera`, `Scene`.
- **Other**: `Random(min, max)`, `Chance(p)`, `RandomPointAround(center, radius)`, `Log(text)`.
- **Saves** (on the script itself, see [Game saves](#game-saves-solciteengineplayerdata)): `DataSave`, `DataLoad`, `DataUpdate`, `DataDelete`, `DataExists`, `DataList`.

```csharp
public class Spawner : Script
{
    public float Interval = 2f;
    public override void OnStart() => Game.Every(Interval, () =>
    {
        var ball = Game.Spawn("sphere", Game.RandomPointAround(Self.Position, 5f) + Vector3.UnitY * 8f, Color4.Orange);
        Game.Destroy(ball, 10f);
    });

    public override void OnUpdate(float dt)
    {
        if (Game.WasMousePressed(MouseButton.Left) && !Game.IsMouseOverUi && Game.MouseHit is { } hit)
            Game.Log($"Clicked {hit.Object.Name} at {hit.Point}");
        if (Game.WasKeyPressed(Keys.P)) Game.Paused = !Game.Paused;
    }
}
```

When the editor stops playing, timers are cancelled and `TimeScale`, `FreeCamera`, the cursor and the lights added
with `AddLight` are put back.

`Scripts/_Usings.cs` gives every script the engine, scripting and OpenTK maths namespaces and `Keys`. The engine includes
`Buoyancy`, `PlayerController` and `GameCamera`. In the editor scripts are compiled live with **Roslyn**
(`Microsoft.CodeAnalysis.CSharp`; only the editor uses it) when you press Save or a script file changes, and the new version replaces the old one on every object, keeping its settings. The game build compiles the
same files normally. Scripts only run while the editor is playing (always in the game). A script that throws is
disabled and the error is logged.

### The start-up screen (`Game.SplashScreen`)

The shipped game opens with the SolciteEngine splash (logo, status line, progress bar). The game starts underneath it,
so a script can end or shorten it:

```csharp
public override void OnStart()
{
    Game.SplashScreen.IsActive = false;   // gone at once (it cannot come back)
    // Game.SplashScreen.Duration = 0.5f; // or keep it for 0.5 s only (default 2 s, counted from the window opening)
    // Game.SplashScreen.Status = "Welcome"; // replaces "Loading engine..." / "Loading assets..."
}
```

The splash itself is chosen in the editor's **Build** window (the engine's, your own picture, or none), which also
sets the compilation type; see the README. A script's `Game.SplashScreen` then adjusts it at run time.

The first frame of the splash is always drawn (the window needs something while the game loads), then it disappears
when a script turns it off. `--nosplash` on the command line starts the game without it at all. The editor has its own
start-up screen and ignores `Game.SplashScreen`.

## Rigid-body physics (BepuPhysics)

Add a **`Rigidbody`** to an object (Inspector > *Add script*, or **Create > Physics** for a ready crate, ball or capsule, or
*Crate pyramid + ball*) and press Play: it falls, collides with everything solid, tumbles, stacks, slides, bounces and can be
pushed from scripts. Everything solid **without** a Rigidbody (the ground, walls, imported models, the terrain) is the static
world it collides with. It runs on [BepuPhysics v2](https://github.com/bepu/bepuphysics2) (pure C#, so nothing native to ship;
it works in the Native AOT game build).

```csharp
// A crate that jumps when you press Space
public class Jumper : Script
{
    public override void OnUpdate(float dt)
    {
        var body = Self.GetScript<Rigidbody>();
        if (Game.WasKeyPressed(Keys.Space)) body.AddForce(Vector3.UnitY * 6f, ForceMode.VelocityChange);
    }
}
```

**The shape** comes from `obj.Collision`: `Box` (the model's bounding box), `Sphere` (radius = the largest half-size),
`Capsule` (upright along Y: characters, barrels) or `Mesh`. A *moving* body with `Mesh` becomes the **convex hull** of the
model (a mesh cannot be simulated exactly); a *static* object with `Mesh` keeps its exact triangles. Triangle meshes are
one-sided, so use closed models (or a thin `Box`) for walls. The editor outlines the selected object's collider in green
(Rigidbody) or blue (static).

**Rigidbody settings** (all in the Inspector, saved with the map and prefabs):

| Setting | Meaning |
|---|---|
| `Mass` | kilograms: heavier bodies are harder to push and push lighter ones |
| `Drag`, `AngularDrag` | air resistance on speed and spin |
| `Friction` | grip, 0 = ice, 1 = rubber (the two surfaces are averaged) |
| `Bounciness` | speed that comes back after a hit, 0 = dead stop, 1 = perfect ball (the higher of the two surfaces) |
| `UseGravity` | false for balloons and ships; the scene's gravity is `scene.Gravity` (default 9.81 down) |
| `IsKinematic` | you move it (its Transform); it pushes bodies aside and carries them, nothing pushes it: lifts, platforms, a player moved with `MoveAndSlide` |
| `IsTrigger` | a zone: nothing bumps into it, but it reports who enters and leaves |
| `LockRotation` | keeps it upright |
| `FloatDensity` | how it floats in water, whatever its mass: 0.5 = half under (default), 0.2 = high like a cork, above 1 it sinks, 0 = water does nothing to it |
| `WaterDrag` | how hard water holds it back, and how readily a current takes it along |
| `FastMoving` | continuous collision detection, for bullets that would otherwise tunnel through walls |

**From scripts**

```csharp
var body = Self.GetScript<Rigidbody>();
body.Velocity = new Vector3(0, 5, 0);                 // m/s, world space (also AngularVelocity in rad/s)
body.AddForce(force);                                 // ForceMode.Force (default), Impulse, Acceleration or VelocityChange
body.AddForceAtPosition(force, worldPoint);           // off-centre pushes make it spin too
body.AddTorque(Vector3.UnitY * 3f, ForceMode.Impulse);
bool resting = body.IsSleeping;                       // bodies at rest fall asleep and wake up when hit
```

Setting `obj.Position` / `obj.Rotation` **teleports** the body. Scripts get these callbacks (both objects hear about a contact):

```csharp
public override void OnFixedUpdate(float fixedDt) { }               // before every physics step, 60 times a second: push bodies here
public override void OnCollisionEnter(GameObject other, Vector3 normal) { }
public override void OnCollisionExit(GameObject other) { }
public override void OnTriggerEnter(GameObject other) { }           // on the object whose Rigidbody has IsTrigger
public override void OnTriggerExit(GameObject other) { }
```

The simulation runs at a fixed 60 Hz whatever the frame rate, and what is drawn is **interpolated** between steps, so
movement stays smooth on a 144 Hz screen. Triggers sense other Rigidbodies (dynamic or kinematic), never the static ground.

**Queries** go through the physics world (they see bodies and every solid object; triggers are skipped; `ignore` leaves out one
object, usually the shooter):

```csharp
var hit = Game.PhysicsRaycast(origin, direction, maxDistance: 50f, ignore: Self);   // PhysicsHit?: Object, Point, Normal, Distance
var fat = Game.PhysicsSphereCast(origin, 0.3f, direction, 50f);                      // a sphere swept along the ray
var near = Game.PhysicsOverlapSphere(center, 2f);                                    // exact shapes, unlike OverlapSphere
```

**Joints** connect the object's Rigidbody to the Rigidbody of another object (`Target` = its name) or, with an empty `Target`,
to the world. Put the joint on the object that moves and place both objects as you want them: the joint is made already
satisfied when the game starts. `Anchor` is the joint point in the object's own space (a door's hinge is at its edge).

| Joint | What it does |
|---|---|
| `HingeJoint` | turns around `Axis` only (doors, wheels). `UseLimits` + `MinAngle`/`MaxAngle` stop it (soft stops: a very hard hit goes a few degrees past); `UseMotor` + `MotorSpeed` (deg/s) + `MotorForce` turn it by itself |
| `BallJoint` | ball-and-socket: free to turn, cannot come off the anchor (ropes, chains, wrecking balls) |
| `FixedJoint` | glues the two together (or the object to the world), keeping their placement from the start |
| `SpringJoint` | a spring: `RestLength` (negative = how far apart they start), `Frequency` (stiffness) and `Damping` |

Scripts can have `string` settings (that is how a joint names its `Target`); they show as text fields in the Inspector.

`Scene.Physics` is the simulation itself (`BodyCount`, `StaticCount`) and exists only while a Rigidbody (or a physics query)
needs it. The MCP `attach_component` tool also attaches `Rigidbody` and the joints.

## Reflections

Screen-space reflections show only the objects that have **Cast Reflection** ticked (Inspector > Rendering, or `obj.CastReflection = true`; off by default).
How strongly a surface mirrors them is its **Reflection** slider (Inspector > Material, or `obj.Material.Reflection`): 0 = none, 1 = mirror, -1 = automatic from Metallic and Roughness.
Water, wet-ground puddles and reflection probes are not affected by these two settings.

## Puddles

Place a **Puddle** (Project panel > Shapes, or the Add menu > World). Where it touches flat ground, that ground turns wet and reflective.
Move it to move the water, scale X and Z to resize it. In the Inspector, the Puddle component has **Reflection**, **Reach** (how far the
ground may be above or below the object) and **Irregularity** (how ragged the shore is). Like other reflective surfaces it mirrors the
objects that have **Cast Reflection** ticked, plus the sky. Up to 16 show at once.

## Decals

A **Decal** projects an image onto whatever lies inside its box: the ground, walls, models, the terrain. Graffiti, posters,
blood, bullet holes, cracks, footprints, road markings. It is blended into the surface before lighting, so it takes the
light, shadows, fog, rain and reflections of what it lies on. Place one from the Add menu > World (it lands where the camera
looks) or Project panel > Shapes; the box itself is not drawn, only its selection outline.

- **Where it projects**: from the top of the box downwards (local −Y). The image's width runs along local X and its top
  along local −Z. Scale X and Z to size it, scale Y to set how deep it reaches (keep it thin so it does not spill onto
  what lies behind). Rotate it to put it on a wall: rotation X = 90 projects onto a wall facing +Z, upright.
- **Inspector**: **Texture** (`Assets/Textures/...png`; its alpha cuts the shape out; empty = a plain rectangle),
  **Normal Map** (relief: cracks, dents), **Color** (tint), **Opacity** (0 keeps only the relief and material),
  **Normal Strength**, **Roughness** / **Metallic** / **Material Strength** (the material it gives the surface: low roughness
  for fresh paint or blood), **Glow** (shines by itself: neon signs), **Angle Limit** (surfaces turned further than this many
  degrees from the projection fade out), **Order** (higher is drawn on top where decals overlap), **Lifetime** / **Fade Out**
  (seconds, in a running game; 0 = for ever).
- **Receive decals** (Inspector > Rendering, or `obj.ReceiveDecals = false`): untick it on characters and moving things
  so the decals around them stay on the ground.
- **Limits**: the 64 closest decals in view show at once; up to 32 different images (decal colour images and normal maps
  together). Images are scaled to 1024×1024 while there are 8 or fewer, 512×512 above that, so keep the aspect with the box's
  X/Z scale. Each object only tests the decals whose box touches it.

From code, `Decal.Spawn` adds one where a ray hit, facing out of the surface:

```csharp
if (Scene.PhysicsRaycast(origin, direction, 100f, out var hit))   // the physics raycast also gives the surface's normal
{
    var hole = Decal.Spawn(Scene, "Assets/Textures/bullet_hole.png", hit.Point, hit.Normal, size: 0.12f,
        spin: Random.Shared.Next(360));
    hole.Lifetime = 30f;   // fades and is deleted after 30 s
}
```

`Decal.Orientation(normal, spin)` gives the rotation alone, to place a decal object of your own.

The images are shipped with the game by Save and with a prefab when one is saved. The MCP `create_object` tool takes
`type: "Decal"`, and its `properties` may also set the decal's settings (`Texture`, `Color`, `Opacity`...); to change
them later, `set_properties` with `component: "Decal"`. `screenshot` (with `focus` to frame it) shows the result.

## Skeletal animation

Import a model with bones and animations (FBX, glTF/GLB or DAE, from Mixamo or Blender for instance) and its animations come
with it: put an **`Animator`** on the object and press Play. The skinning (bending the mesh with its bones) runs on the GPU,
shadows and reflections included. Models without bones load exactly as before; a model with only animated parts (a fan, a door)
keeps its node tree so its animation plays too.

| Setting | |
|---|---|
| `Clip` | the animation played at start (empty: the first one) |
| `Speed`, `Loop`, `Paused` | playback; a negative speed plays backwards |
| `FadeTime` | seconds spent blending when you switch clips |
| `PlayOnStart` | start `Clip` when the scene starts |
| `RootMotion`, `RootBone` | the animation moves the object (see [Root motion](#root-motion)) |
| Blend shapes | a slider for each shape of the model (see [Blend shapes](#blend-shapes)) |

```csharp
public class Hero : Script
{
    public override void OnStart()
    {
        var animator = Self.GetScript<Animator>();
        animator.AddEvent("Run", 0.25f, () => Game.Log("left foot"));   // runs whenever the clip passes 0.25 s
        animator.ClipFinished += clip => { if (clip == "Attack") animator.Play("Idle"); };
    }

    public override void OnUpdate(float dt)
    {
        var animator = Self.GetScript<Animator>();
        if (Game.IsKeyDown(Keys.Space)) animator.Play("Attack", loop: false);
        else if (animator.CurrentClip != "Attack" || !animator.IsPlaying) animator.Play(Game.IsKeyDown(Keys.W) ? "Run" : "Idle");
    }
}
```

`Play(name, fade, loop)` cross-fades from the clip playing (asking for the one already playing does nothing); `Stop()` returns
to the rest pose, `Seek(seconds)` jumps, `Clips` lists the names, `CurrentClip`, `Time`, `NormalizedTime` and `IsPlaying` tell
where it is. `TryGetBonePosition("RightHand", out var position)` gives a bone's world position (to hang a weapon on it).

Limits: at most 128 bones per mesh and 4 bones per vertex; culling uses a generous box around the model (arms swing out of
its rest shape).

### Root motion

Some animations really travel: the walk goes forward, the roll crosses the room. Tick **`RootMotion`** on the `Animator` and
the object goes along: what the root bone does along the ground (steps and turns) is taken out of the pose and given to the
object, so feet do not slide. Up and down stays in the pose. It follows loops, cross-fades, `Speed` and the object's scale.

- **`RootBone`**: the bone that carries the object. Empty = the topmost one the animations move (usually the root or the hips).
- An animation made "in place" has nothing to give: export it without that option (Mixamo: untick **In Place**).
- An object with a (not kinematic) `Rigidbody` is given the speed instead, so it still falls and bumps into things.
- To move it yourself, with collisions for instance, listen to `RootMoved`: the Animator then leaves the object where it is.

```csharp
var animator = Self.GetScript<Animator>();
animator.RootMotion = true;
animator.RootMoved += (move, turn) =>   // metres in the world, degrees about the vertical
{
    Self.MoveAndSlide(move, 0.5f);
    Self.RotateY(turn);
};
```

`RootMotionDelta` and `RootTurnDelta` hold the same values for the last frame.

### Inverse kinematics

Two components bend the bones after the `Animator` posed them (or without one). Add as many as you need to the object with
the model; they work in the order they were added. `Target` is the name of an object; from code, `TargetPosition` aims at a
point instead. `Weight` goes from 0 (the animation alone) to 1.

**`TwoBoneIK`** makes a hand or a foot reach a point by bending the arm or the leg:

| Setting | |
|---|---|
| `Bone` | the hand or foot |
| `MiddleBone`, `UpperBone` | the forearm and upper arm (empty: the two bones above `Bone`; name them if the rig has twist bones between) |
| `BendTarget` | an object the elbow or knee points to (empty: it bends the way the animation does) |
| `KeepRotation` | the hand or foot keeps the direction the animation gave it |
| `PlantOnGround` | for a foot without a target: lift it onto stairs and slopes and tilt it with them |
| `FootHeight`, `StepHeight` | height of the ankle above the sole; the highest step it is lifted onto (metres) |

**`LookAtIK`** turns a head to a target: `Bone`, `MaxAngle` (degrees), `Speed` (0 = at once) and `Forward`, the way the model
faces as it was made: (0, 0, -1), or (0, 0, 1) for most Mixamo models.

```csharp
Self.AddScript(new TwoBoneIK { Bone = "RightHand", Target = "Handle" });
Self.AddScript(new TwoBoneIK { Bone = "LeftFoot", PlantOnGround = true });
Self.AddScript(new LookAtIK { Bone = "Head", Target = "Player", Forward = Vector3.UnitZ });
```

Limits: `PlantOnGround` only lifts a foot, it does not lower the hips to reach a step down. Inverse kinematics runs in
`OnLateUpdate`: `TryGetBonePosition` gives this frame's result there in a script added after it, the last frame's in `OnUpdate`.

### Collisions that follow the animation

An object whose `Collision` is `Mesh` (the default) is solid where you see it: a gate its animation opens lets you through, a
lift carries what stands on it, a swinging arm pushes crates. This goes for `MoveAndSlide`, `OverlapSphere`, the physics and
its raycasts; clicks and `scene.Raycast` always meet the animated mesh. Bones, inverse kinematics and blend shapes count, the
wind does not.

- **For a character's body, choose `Capsule`** (or `Box`, `Sphere`): these keep the size of the rest pose, so an idle animation
  does not shake what stands next to it. `scene.Raycast` still tells whether a shot hit the arm or passed under it.
- A moving `Rigidbody` with `Mesh` keeps the convex hull of its rest pose. A kinematic one follows the animation.
- The mesh pushes by being in the way: what a limb hits is shoved, not launched, and a thin limb that crosses a small object
  within one frame can miss it.
- The new pose is only worked out when a body, a character or a ray comes near. Budget a few milliseconds a frame for each
  character of 50,000 triangles something is close to; a `Capsule` costs nothing.
- Water, the navigation mesh and light probes still see the rest pose.

### Blend shapes

Blend shapes (shape keys in Blender, morph targets in glTF) bend a mesh without bones: a smile, a blink, a lip-sync mouth.
They come with the model (glTF/GLB or FBX), and the clips that animate them play in the `Animator` like any other,
cross-fades included. A model that has shapes but no bones works too: put an `Animator` on it.

To set one yourself, use the **Blend shapes** sliders of the `Animator` in the Inspector (saved with the scene), or:

```csharp
var animator = Self.GetScript<Animator>();
animator.SetBlendShape("Smile", 0.8f);   // 0 = none, 1 = all of it; false if the model has no such shape
animator.ClearBlendShape("Smile");       // back to what the animation does with it
```

A shape you set stays at that weight whatever the animation does. `BlendShapes` lists the names, `GetBlendShape(name)` tells
how much shows. A name that several meshes of the model share (face, eyelashes) moves them together. Any number of shapes can
show at once; the mesh is only sent to the graphics card again when a weight changes.

Clicks and `Mesh` colliders follow the shapes (see [Collisions that follow the animation](#collisions-that-follow-the-animation)).
In a model with shapes, as in one with bones, no part is instanced or cut
into clusters: keep big scenery in a file of its own.

## Dynamic foliage (bones that sway)

A tree or plant rigged with bones (FBX, glTF, DAE) can sway in the wind without any animation. Import it, then tick
**Sway in the wind** in the Inspector, or in code:

```csharp
tree.Foliage = new FoliageSway { Flexibility = 1f, Flutter = 1f };
scene.Wind.Strength = 0.5f;                       // 0 = still, 1 = a gale
scene.Wind.Direction = new Vector2(1f, 0.3f);     // where it blows (x, z)
scene.Wind.Speed = 1.6f;
```

The bone at the foot holds still, bones further out bend more and lag behind, and the tips flutter. Shadows and
reflections follow. It needs a real bone chain (trunk, branches); `obj.Model.CanSway` is false otherwise. A mesh can
use at most 128 bones. Collision leaves the wind out: the tree stays solid where it stands. The same wind moves the grass whose `UseSceneWind` is on.

Distance from the camera saves work: up to `scene.Wind.DetailDistance` (30 m) foliage moves in full; farther it is posed
15 times a second without leaf flutter; past `scene.Wind.MaxDistance` (80 m) it stands still. Both changes fade in.

## Navigation (navmesh)

A **navigation mesh** tells agents where they can walk and finds the shortest way between two points, around walls and
over steps and ramps. It is baked from the scene's colliders (anything solid, the terrain included), sized for your agents.

1. Put a **`NavMeshSurface`** on any object (an empty "Navigation" object is fine) and set the agent size: `AgentRadius`,
   `AgentHeight`, `StepHeight` (highest step they climb), `MaxSlope` (degrees) and `CellSize` (smaller = more exact, slower
   to bake). It bakes when the scene starts. Tick `ShowMesh` to see the polygons as blue lines.
2. Put a **`NavMeshAgent`** on what should walk (`Speed`, `TurnSpeed`, `StoppingDistance`, `FootOffset` = distance from the
   object's origin to its feet) and send it somewhere:

```csharp
public class Wanderer : Script
{
    public override void OnUpdate(float dt)
    {
        var agent = Self.GetScript<NavMeshAgent>();
        if (!agent.HasPath && Game.NavMesh?.RandomPoint() is { } spot) agent.SetDestination(spot);
    }
}
```

`SetDestination` returns false when there is no mesh or the point is too far from it; an unreachable destination sends the
agent to the closest reachable point. `Stop()`, `Warp(position)`, `HasPath`, `RemainingDistance`, `Velocity`, `Path` and
the `Arrived` event are there too. Agents and moving rigid bodies are left out of the bake (they do not block the mesh); a
`Rigidbody` on an agent would fight it, so do not add one.

The same queries are available without an agent, on `Game.NavMesh` (a `NavMesh`, null until baked):

| Call | Returns |
|---|---|
| `Game.FindPath(from, to)` | a `NavPath`: `Status` (Complete, Partial, Failed), `Corners`, `Length` |
| `mesh.TryGetNearestPoint(p, out point, maxDistance)` | the mesh point closest to `p` |
| `mesh.IsOnMesh(p, tolerance)` | whether `p` is walkable |
| `mesh.RandomPoint()` | a random walkable point (null if the mesh is empty) |

`NavMeshSurface.Bake()` rebakes after the level changes (a wall that falls); `NavMesh.Build(scene, settings)` bakes by hand.

How it works: the world is sampled on a grid (floors, and the bands that walls and ceilings take up); a cell is walkable if
the slope, step height and headroom allow it and it is at least `AgentRadius` from any edge; walkable cells are merged into
rectangles and linked to their neighbours; A* runs over the rectangles and the funnel algorithm pulls the path tight.
Cells are sampled at their centre, so geometry thinner than `CellSize` (a fence) can slip through: keep `CellSize` below it.

## Game saves (`SolciteEngine.Player.Data`)

Scripts save and load the player's progress with a few functions they can call directly (they are members of
`Script`; any other class calls them on `SaveData`, e.g. `SaveData.DataSave(data, "slot1")`). `_Usings.cs` of new
projects already has `global using SolciteEngine.Player.Data;`; in an older project add `using SolciteEngine.Player.Data;`
at the top of a script to use `SaveData`, `SaveDataException` or `[SaveIgnore]`.

| Call | What it does |
|---|---|
| `DataSave(data, name)` | Saves `data` under `name`. **A save with that name is replaced** (saving over a slot is the normal case). |
| `DataUpdate(name, data)` | Replaces the existing save `name`. Throws a `SaveDataException` if there is none (catches typos in slot names). |
| `DataDelete(name)` | Deletes the save; returns `false` if there was none (not an error). |
| `DataLoad<T>(name)` | Reads the save back as a `T`. Throws a `SaveDataException` if there is none. |
| `DataLoad(name, defaultValue)` | Same, but returns `defaultValue` when there is no save (first launch). |
| `DataExists(name)`, `DataList()` | Is there a save with that name / every save name, most recent first. `SaveData.DataSavedAt(name)` gives its date. |

```csharp
public class Progress
{
    public int Level = 1;
    public Vector3 Position;
    public List<string> Items = new();           // give collections a starting value
    public Dictionary<string, int> Coins = new();
    [SaveIgnore] public float Timer;              // not saved
}

public class SaveSystem : Script
{
    public override void OnStart()
    {
        var p = DataLoad("slot1", new Progress());   // a new Progress on the first launch
        Self.Position = p.Position;
    }

    public override void OnKeyDown(Keys key, Vector3 mouseWorld, Vector3 cameraPosition)
    {
        if (key == Keys.F5) DataSave(new Progress { Level = 2, Position = Self.Position }, "slot1");
        if (key == Keys.F9 && DataExists("slot1")) Self.Position = DataLoad<Progress>("slot1").Position;
        if (key == Keys.Delete) DataDelete("slot1");
    }
}
```

**What can be saved**: your own classes and structs (their public fields and public get/set properties), numbers,
`string`, `bool`, `char`, enums, `DateTime`, `TimeSpan`, `Guid`, nullable values, `Vector2/3/4`, `Vector2i/3i/4i`,
`Quaternion`, `Color4`, arrays, `List<T>` and `Dictionary<K, V>` (string, number or enum keys). Engine objects
(`GameObject`, `Script`, `Sound`...) are refused with a clear message: save their `Position`, `Name` or whatever you
need and rebuild them when you load. A field added to your class after a save was written simply keeps its default
value when that older save is loaded; fields that no longer exist are ignored.

In the compiled (Native AOT) game, give collection fields a starting value (`= new()`) and avoid a collection inside
another collection (`Dictionary<string, List<int>>`): the game cannot build those from nothing and `DataLoad` says so.
Lists of your own classes/structs and arrays work everywhere.

**Where**: one readable JSON file per save, `<name>.save.json`, in `%LocalAppData%/SolciteEngine/Saves/<game>/`
(Windows) or `~/.local/share/SolciteEngine/Saves/<game>/` (Linux). `<game>` is the project's name: the editor and
the compiled game share their saves, and saves made while playing in the editor are real files that stay after you
stop. Any name works (`"Partie 1"`, `"été"`, `"a/b"`: unusual characters are escaped in the file name). Set
`SaveData.Folder` to use another folder. Files are written to a temporary file first, so a crash never leaves a
half-written save. A failure (disk full, damaged file, save of another type) is a `SaveDataException` whose message
names the save and the reason; like any exception in a script it disables the script and is logged, so wrap the call
in `try`/`catch (SaveDataException e)` to handle it yourself.

## Custom shaders (the SolciteEngine shader language)

A `.shader` file in `Shaders/Custom` describes how a surface looks, and optionally how its vertices move; the engine
builds a full lit shader from it, so lighting, shadows, fog, rain, puddles and caustics keep working. Pick it in the
Inspector (Shader), or `obj.SetShader("Name")`. Files reload by themselves when saved; errors show in the Inspector
with their line numbers. Shaders > New shader starts from a commented template.

```glsl
param color Tint = (1.0, 0.4, 0.1)
param float Speed = 2.0 range 0 10              // a slider in the Inspector
param bool Animate = true                       // a checkbox
param vec2 Scroll = (0.1, 0.0)
param texture Mask = "Assets/Textures/mask.png" // white when empty or missing

vertex                                          // optional: move the vertices (world space)
{
    position += normal * sin(time * Speed + position.y * 4.0) * 0.03;
}

surface
{
    float n = fbm(position * 3.0, 4);
    albedo = base * Tint * (0.8 + 0.4 * n);
    emission = Tint * texture(Mask, uv + Scroll * time).r * (Animate ? 0.5 + 0.5 * sin(time * Speed) : 1.0);
    normal = bump(normal, position, n, 0.3);
    alpha = n + 0.2;                            // below 0.5 the pixel is cut away
}
```

| | |
|---|---|
| **params** | `float` (with `range min max` for a slider), `color`, `vec2`, `vec3`, `bool`, `texture "path"`, `lut "path"`; per-object values in the Inspector, from code `obj.SetShaderParam("Speed", 3f)`, `obj.SetShaderTexture("Mask", path)` |
| **surface reads** | `uv`, `position` (world), `localPosition` (model), `objectPosition`, `view`, `time`, `base` (colour and texture), `vertexColor`, `screenUV`, `sunDirection`, `sunColor`, `wetness` |
| **surface sets** | `albedo`, `emission`, `shininess`, `specular`, `normal` (bumps), `alpha` (cut-out below 0.5) |
| **vertex** | changes `position`, `normal`, `uv`; reads `localPosition`, `objectPosition`, `time`, `vertexColor` (shadows and reflections keep the unmoved shape) |
| **library** | `noise(p)`, `fbm(p, octaves)`, `voronoi(p)` (distance, cell id, edge), `hash(p)`, `hash2(p)`, `remap`, `saturate`, `rotate(p, angle)`, `hsv(c)`, `rgbToHsv(c)`, `fresnel(normal, view, power)`, `stripes`, `checker`, `circle`, `triplanar(tex, position, normal, scale)`, `bump(normal, position, height, strength)` (surface only) |

Examples in `Shaders/Custom`: **Pulse** (glow), **Dissolve** (noise + cut-out + burning edge), **Sway** (wind in grass,
plants and flags, a vertex block), **Hologram** (fresnel rim, screen-space scanlines, a texture param). Save ships the
`.shader` files and their textures with the game.

### Screen shaders (the whole picture: PS1, CRT...)

A `.shader` file with a `screen` block changes the whole picture instead of one object. Add it to a scene's **Volume**
(Hierarchy > Volume > *Add screen shader*, or drag its tile from Project > Shaders into the view); each scene has its own
list, run in order after the built-in effects, with the `param` settings in the Inspector. **New screen shader** in
Project > Shaders starts one from a template.

```glsl
// Shaders/Custom/Posterize.shader
param float Levels = 6.0 range 2 32
// stage hdr             // optional: run before tone mapping, on linear light (the default runs after it)
// vertexSnap 160        // optional: vertices snap to a 160-row screen grid while it is on (the PS1 wobble)

screen
{
    color = floor(color * Levels + 0.5) / Levels;
}
```

The block reads and changes `color` (this pixel), reads `uv` (0..1), `resolution` (pixels), `time`, `depth` (metres from
the camera to what is seen there), `worldPosition` (where that is in the world: `worldPosition.y` is its height) and
`cameraPosition`, and can call `sampleScene(uv)`, `sampleDepth(uv)`, `sampleWorld(uv)`, `isSky(uv)`, `dither(pixel)`
(4x4 Bayer, -0.5..0.5) and the library above. For example `if (!isSky(uv) && worldPosition.y < 20.0) color *= 0.5;`
darkens everything below 20 m. Bundled: **PS1** (240p big pixels, 15-bit colour with dithering, vertex wobble, optional short fog) and
**CRT** (curved glass, scanlines, RGB mask, colour bleed). From a script:

```csharp
Game.Volume.AddScreenShader("PS1");
Game.Volume.GetScreenShader("CRT")?.Set("Curvature", 0.2f);
```

Screen shaders also read `sunDirection` (towards the sun) and `sunColor` (its light, zero when it is off).

### LUTs (colour grading tables)

A LUT says, for every colour, which colour to show instead: the usual way to give a game a film look. Add the bundled
**LUT** screen shader to a scene's Volume and set **Table** to a `.cube` file (3D, 0..1 input range, up to size 128; 1D
tables are not supported) or to a strip image (N squares of N x N side by side, such as 256 x 16 or 1024 x 32: red to
the right, green downwards, blue from square to square). **Strength** fades it in. Samples in `Shaders/LUTs`:
`TealOrange.cube`, `Vintage.cube` and `Noir.cube`. To make your own, screenshot the game, grade the screenshot together
with a neutral strip in any photo editor, then save the strip as PNG.

```csharp
var grade = Game.Volume.AddScreenShader("LUT");
grade.SetTexture("Table", "Shaders/LUTs/Noir.cube");
grade.Set("Strength", 0.8f);
```

It runs after tone mapping, on display colours. In your own `.shader` files, declare `param lut Look = "..."` and call
`applyLut(Look, color)`. A missing or broken file leaves the colours as they are (the reason is logged).

### Sky shaders (your own sky and sun)

A `.shader` file with a `sky` block draws the sky. Pick it in Hierarchy > **Environment** > Sky > *Shader* (or drag its
tile into the view); **New sky shader** in Project > Shaders starts one. `color` starts as the engine's sky in that
direction (the physical atmosphere with its clouds, or the gradient): keep it, change it or replace it. It reads
`direction`, `sunDirection`, `sunColor`, `sunSize` (radians), `time` and `cameraPosition`, and can call
`sunDisc(direction, sunDirection, size)`, `skyColor(direction)` and the library. Colours are linear light (the sun is far
brighter than 1). Storm and fog still cover it. Bundled: **ToonSky** (day / sunset / night gradient that follows the sun,
a hard toon sun with a glow ring, a moon and stars).

```glsl
sky
{
    vec3 mine = mix(vec3(0.9, 0.5, 0.3), vec3(0.1, 0.2, 0.6), saturate(direction.y));
    mine += sunColor * sunDisc(direction, sunDirection, 0.05) * 10.0;   // a big sun
    color = mine;
}
```

In **Environment**, the **Sun** can be switched off (light and disc), keep its light but hide the disc, or be removed and
added again; the **Physical sky** can be switched off, which draws the Top / Horizon / Bottom gradient instead (with the
sun's disc) and leaves the ambient light to you.

## Packages (`SolcitePackage_<name>.zip`)

A package bundles scripts, shaders and assets so they can be shared between projects. It is a zip file named
`SolcitePackage_<name>.zip` (or `.solcitepackage`). **Drop it onto the editor window** and its files go to the project's usual
folders; the scripts are recompiled and the shaders reloaded straight away.

```
SolcitePackage_Fx.zip
  package.json          optional: { "version": "1.0", "description": "..." }
  Scripts/              *.cs                       -> assets/Scripts
  Shaders/              *.shader                   -> assets/Shaders/Custom
  Models/ Textures/ Sounds/ Prefabs/ Skybox/       -> the same folders in assets/ (sub-folders are kept)
```

- Every install is listed in `packages/<name>.json` at the project root. Installing the same package again **updates** its own files.
- A file that already exists in the project (or comes from another package) is **never overwritten**; the editor says which were kept.
- Only known file types are installed (no `.dll` or `.exe`), and nothing can be written outside the project's `assets/` folder.
- A package's scripts are C# code that runs in your game: only import packages you trust.

### Bundled package: Particles

`packages-src/SolcitePackage_Particles.zip` (sources in `packages-src/Particles/`, rebuilt with `packages-src/build.sh`) adds
the **ParticleEmitter** script and the **Particle** (glowing dot) and **ParticleSmoke** (ragged puff) shaders. Attach
`ParticleEmitter` to any object and pick a preset (Fire, Smoke, Sparks, Explosion, Magic), or tune the rate, lifetime, speed,
cone `Spread`, `Gravity`, `Drag`, sizes, colours and opacity in the Inspector. From code: `emitter.Burst(30)` throws particles
now, and `ParticleEmitter.Explode(scene, position)` plays a one-shot explosion that cleans itself up. Particles are pooled
quads that face the camera, blended through the object opacity.

## Prefabs

A prefab is a reusable object saved to `Prefabs/<Name>.prefab` (JSON): the object and its children, with their mesh,
material, texture, custom shader, tag, collision and scripts (with their settings).

- **Make one**: select an object, type a name in the Inspector's **Prefab** section and press **Save as prefab**.
  Models and textures from outside the project are copied into `Assets/` so the game finds them (a texture generated
  in code is left out, with a warning).
- **Place copies**: **Assets > Prefabs**, click (in front of the camera) or drag into the viewport.
- **Edit all copies**: change one copy, then **Apply** (saves it into the prefab and rebuilds every other copy, which
  keep their own name, place and rotation). **Revert** throws away a copy's changes, **Unlink** detaches it.
- **From code**: `Game.SpawnPrefab("Enemy", position)` in a script, or `Prefab.Spawn(scene, "Enemy", position)`.

`Prefabs/Player.prefab` is an example: the walking capsule with `PlayerController`. The build copies `Prefabs/` next
to the executable, and copies keep their link (`GameObject.PrefabName`) through Save.

## Performance

- **Dynamic resolution** (`renderer.Resolution`, on in games and the editor): when the GPU cannot hold `TargetFrameRate`
  (60), the scene is drawn smaller, down to `MinScale` (0.6) of the width and height, and TAA scales it back up. The
  interface and the effects after TAA stay at full size. The scale follows the GPU time of the last frames in steps of 5 %.
  It does nothing while TAA is off, in debug views, renders and screenshots, and it cannot help a frame the CPU holds up.
  "Automatic quality" only lowers the other settings once the resolution cannot help any more.
  `--renderscale 0.7` keeps one scale; `--off DynamicResolution` turns it off.
- **Staggered shadow cascades** (`renderer.StaggeredShadows`, on): the two far cascades of the sun are drawn every 2nd and
  4th frame, never both in one. A cascade is drawn at once when the sun moves, something inside it moves or changes, or the
  camera moves too far for what it holds. `--off Staggering` draws all four every frame.

- **Level of detail**: imported models get up to five simpler versions of each mesh with 500 triangles or more, built by
  [meshoptimizer](https://github.com/zeux/meshoptimizer) while loading (each about half the triangles of the one before).
  Each frame an object draws the simplest one that stays within one pixel of the full mesh on screen, in the view, its
  shadows and its reflections; collision and picking use the full mesh. `renderer.LodPixelError` sets the pixels allowed
  (higher = faster, coarser), `renderer.LevelOfDetail` switches it off, and the debug panel shows the triangle count. For a
  mesh you build in code, call `mesh.GenerateLods()`. **Foliage** (a mesh that is mostly small, separate, open cards
  facing many ways, like a tree's leaves) is not simplified edge by edge: each level keeps half the leaves and enlarges
  them to cover the same area. Terrain has none, and on macOS the native library is not included, so
  everything is drawn in full.
- **Clusters** (the idea behind Nanite): a static mesh of 50,000 triangles or more is also cut into clusters of up to
  128 triangles, in a hierarchy of simpler and simpler ones. When an object is too close for a whole simpler level, each
  cluster picks its own detail (fine near the camera, coarse further along the same mesh, without cracks) and clusters
  out of view are not drawn. The basic debug view colours them.
- **SAOS: clusters picked on the GPU** (OpenGL 4.3): a compute shader (`cluster_cull.comp`) runs the test for every
  cluster of every copy and writes the commands of one `glMultiDrawElementsIndirect`, so the CPU does a few operations
  per copy whatever the mesh's size, and copies of one mesh are drawn in one call. The detail follows the camera in
  every pass; each pass (camera, shadow cascade, spot light, mirror, probe face) leaves out the clusters outside its own
  view. **GPU clusters** in the game's debug window (F2) or the editor's **View** menu, or `renderer.GpuClusters`, switches it off. The CPU picks them on OpenGL
  4.1 and macOS, for transparent objects (their triangles must keep one order) and in the basic debug view. The
  picture is the same either way. Without `ARB_indirect_parameters` the empty commands are sent to the GPU too, which
  costs it some time.
- **SAOS: cluster occlusion**: in the camera's view, clusters hidden behind others are left out, in two passes and with no
  read-back. The first draws what last frame's Hi-Z pyramid does not hide; the second tests what was left aside against
  the pyramid of that and draws what does show, so a wrong guess costs time, never a hole. Custom shaders are never
  tested, and nothing is while a screen shader snaps vertices. It needs GPU clusters and occlusion culling:
  **Cluster occlusion** next to **GPU clusters**, or `renderer.ClusterOcclusion`, switches it off.
- **SAOS: software rasterizer** (OpenGL 4.3): graphics cards are slow at triangles of a few pixels, so clusters whose
  longest edge is at most `renderer.SoftwareTrianglePixels` (8 by default, 16 at most) on screen are drawn by a compute
  shader (`cluster_raster.comp`): it finds the nearest triangle at every sample, then `lit.frag` itself lights each pixel
  once. As it only takes clusters, objects far away use clusters too rather than a whole level, unless that would mean more
  clusters than triangles. It is used in the camera's view for opaque objects; shadows, mirrors, reflection probes, custom
  shaders, textures with transparent parts, wireframe and screen shaders that snap vertices keep the graphics card's
  rasterizer, and so do clusters that reach the camera or do not fit on the list. The picture is not the same to the last
  pixel: edges between triangles are shaded once instead of once per triangle. It takes 8 bytes of video memory per sample
  of the screen (63 MB in 1080p with 4x MSAA). **Software rasterizer** next to **GPU clusters**, or `renderer.SoftwareRaster`,
  switches it off; the debug window shows how many triangles it drew. If a driver refuses its shaders, a warning is
  logged and the graphics card draws everything.
- **SAOS: geometry streaming** (OpenGL 4.3): video memory holds only the groups of clusters the views need, in one pool that
  starts at 16 MB and grows to at most `renderer.GeometryPoolMegabytes` (512). The culling shader notes what is missing, it
  is put together in the background and sent over the next frames (at most 8 MB each); until then coarser clusters show,
  never a hole. When the pool is full, what was unused for longest goes; when the view needs more than fits, everything
  gets slightly coarser. Vertices take 40 bytes there instead of 60. A mesh's full buffers are only made when something
  else draws from them (transparent objects, the basic view), and go when nothing has for 120 frames.
  System memory does not shrink: `Mesh.Vertices` and `Mesh.Indices` stay, for physics and ray casts, and the pool is
  filled from them. Meshes with vertex colours outside of 0 to 1 are not streamed. Offline renders and `--screenshot` wait for full detail (`renderer.FillGeometry`). **Geometry
  streaming** next to **GPU clusters**, or `renderer.GeometryStreaming`, switches it off.
- **SAOS: depth prepass**: a graphics card cannot reject a hidden pixel early on a surface that cuts some of its own away,
  so in a forest leaves behind leaves may all be lit. With the prepass, the opaque objects of the camera's view are first
  drawn for their depth alone, holes included, and then lit only where their depth is the nearest one. Both passes use
  the vertex code of `lit.vert` (`invariant` and `precise`), and the clusters picked for the first are kept for the
  second, up to 128 MB of commands (beyond that, there is no prepass that frame). What the software rasterizer draws is lit
  in between, and custom shaders are drawn the usual way. It also works on OpenGL 4.1. `renderer.DepthPrepass` is `Auto` (the
  default), `On` or `Off`. `Auto` uses it when the boxes around surfaces with see-through pixels add up to half of the picture
  (`renderer.DepthPrepassCover`; `renderer.CutoutCover` is the current figure) and stops at 70% of that. It
  costs a second run of the vertices. The picture is the same but for one case: where two surfaces lie at exactly the same
  depth, the one drawn last shows instead of the first. **Depth prepass** in the debug window (F2) or the editor's
  **View** menu.
- **SAOS: a hierarchy that keeps simplifying**: neighbouring clusters are grouped by meshoptimizer's partitioner and
  each group is simplified to half. A group that hard edges or texture seams hold back (flat shading, scanned ground)
  may collapse across them, and as a last resort drops its small loose pieces; such a mesh is also clustered when no
  whole simpler level could be made of it. A cluster's error is the largest of its own and its children's, not their
  sum, so far parts get much coarser.
- **SAOS: clusters that face away**: each cluster keeps the cone of its triangles' normals, and in the camera's view the
  ones that only show their backs are left out, on the GPU and the CPU alike. Only where back faces are not drawn
  anyway: not for double-sided objects (`CullFace` off), custom shaders, mirrored (negative-scale) copies, while a
  screen shader snaps vertices, or in shadows, mirrors and reflection probes.
- **SAOS: levels of detail kept on disk** (Solcite Advanced Optimization System): building the levels and clusters of a
  big mesh takes seconds, so for a mesh of 5,000 triangles or more they are built once and kept in `lod-cache/` in the
  engine's user data folder (`%LocalAppData%/SolciteEngine` on Windows; at most 1 GB, the files unused for longest go
  first; it can be deleted at any time). A file is named after a hash of the geometry and of the build settings, so a
  changed model or a new engine version that builds differently never reads an old file. **Save** ships the files of
  the meshes in the scenes (`Assets/Game/LodCache`), so a player's first start does not build them; a model that only a
  script or a prefab brings in is built then and kept in the player's own cache. With a generated torus of a million
  triangles, the levels took about 9 s to build and 0.1 s to read back (the model file itself still takes Assimp 2 s).
  A mesh edited at run time (`UpdateVertices`) is never kept.
- **Instancing**: opaque objects that share their geometry and material (a forest of one tree, a wall of cubes) are
  drawn in one call, also into the shadow maps, mirrors and reflection probes. It is automatic: the meshes only need the
  same vertices (built separately is fine) and the same colour, textures and material values; position, rotation, scale
  and decals are free. Skinned or animated models, custom shaders, wireframe and transparent objects are drawn one by
  one. `renderer.Instancing` switches it off; `renderer.ObjectsInstanced` and the debug panel show how many copies were
  instanced.
- **Frustum culling**: objects outside the camera's view are not drawn; water and puddle reflections cull against
  their own mirrored view, and the shadow pass skips casters outside the sun's shadow box.
- **Occlusion culling (Hi-Z)**: after the opaque objects are drawn, the depth buffer is turned into a pyramid of the
  farthest depth per block (GL 4.1, fragment passes), and the bounding box of every object with at least
  `renderer.Occlusion.MinTriangles` (64) triangles is tested against it in one batched pass. An object whose box is
  entirely behind the occluders is skipped. Answers come back through an asynchronous readback, so the CPU never waits,
  but they are one to two frames old. Safeguards: the screen margin grows with camera motion, an object is skipped only
  after two consecutive hidden tests (visible again at once), a camera cut resets everything, and objects near the camera
  are never hidden. `renderer.Occlusion.ObjectsTested` and the margin show in the debug panel.
- Opaque objects are drawn front to back, so hidden pixels are rejected before shading.
- `renderer.FrustumCulling` / `renderer.OcclusionCulling` switch them off; the debug panel's Performance section shows
  how many objects were drawn, off screen, hidden and skipped for shadows.

**Texture compression (SATS)**: with OpenGL 4.3, textures of models and of `ModelCache.GetTexture` are compressed to
BC7 (normal maps of models to BC5, whose Z the shader rebuilds), a quarter of the video memory. A texture is shown
uncompressed first, encoded once in the background and then swapped in; a large one takes minutes, and the log says when
it is done. Results are kept in `%LocalAppData%/SolciteEngine/tex-cache` (up to 2 GB, safe to delete). Save waits for the
ones of the scenes' materials and ships them with their mipmaps, so the first Save of a project with large textures
can take many minutes (the editor does not respond meanwhile; the log counts them). UI images, fonts, LUTs, decal images
and textures with a side under 64 pixels stay uncompressed, and so does everything on 4.1 (`--gl41`, macOS). In a custom
shader, read a normal map with `tangentNormal(map, uv)`.

**Model import**: textures are decoded on all CPU cores while the meshes are built, collision is prepared in the
background, and meshes sharing a material are merged (fewer draw calls). The log shows each model's load time.
glTF/GLB textures come along automatically: embedded images (`*0`, or by their file name), external files (also with
spaces, written `%20`) and the base colour slot. A model dropped onto the editor from outside the project is copied,
with its textures and side files, into `Assets/Models/<name>/`.

## Terrain

```csharp
var terrain = new Terrain(width: 80f, depth: 80f, resolution: 160);   // a flat heightfield object
scene.Add(terrain);
terrain.Sculpt(TerrainBrush.Raise, worldPoint, radius: 6f, strength: 4f, deltaTime);   // Raise, Lower, Smooth, Flatten, Noise
terrain.Paint(worldPoint, 6f, Color4.Orange, strength: 3f, deltaTime);                  // vertex colours
terrain.Apply();                                                                        // update mesh + normals
terrain.FinishEdit();                                                                   // rebuild collision (end of a stroke)
float y = terrain.GetHeight(x, z);   bool hit = terrain.Raycast(ray, out var point);
```

In the editor choose the **Terrain** tool and hold the left mouse button over the ground: pick Raise, Lower (or Shift
to invert), Smooth, Flatten (levels to where you clicked), Noise or Paint, with a radius, strength and colour palette.
The terrain is a normal object with mesh collision; the generated game stores its heights and colours as base64. Do not
rotate or scale it. It is coloured per vertex (no texture layers yet).

## Grass

```csharp
scene.Grass = new GrassLayer { Height = 0.45f, UseSceneWind = true };   // blows with scene.Wind
scene.Grass.Scatter(new Vector2(-20, -20), new Vector2(20, 20), density: 40f,
    (x, z) => terrain.GetHeight(x, z));          // return null where no grass should grow
```

Thousands of blades drawn with GPU instancing (one draw call per 16 m chunk on screen).
Every blade has its own height, width, facing, lean and shade, and the field has noise patches (lush, tall and dark
in places, shorter and drier in others) and a few wildflowers. Blades turn partly towards the camera so they never
vanish edge-on, wind gusts roll across the field as visible waves of lighter grass, bend away from objects tagged
`Player` walking through them, get the sun's shadows, glow when the sun is behind them, darken when wet, and thin out
gradually towards `MaxDistance`. Settings: `Height`, `Width`, `BaseColor`, `TipColor`, `UseSceneWind`,
`WindStrength`, `WindSpeed`, `WindDirection`, `MaxDistance`, `PlayerBendRadius`, `Flowers` (share of blades that are flowers, 0.015). Brushes from code: `Paint(center, radius, density, ground, random)`,
`Erase(center, radius, fraction, random)`, `Reground(...)`.

**Wind**: with `UseSceneWind` on, the blades follow `scene.Wind`; otherwise they use `WindStrength`, `WindSpeed` and
`WindDirection`. Grass painted in the editor has it on. Grass created in code, or loaded from a scene that does not
have the setting, has it off. Setting any of the three wind values turns it off, so to follow the scene again, set
`UseSceneWind = true` after them.

**In the editor**: Terrain tab > Grass > **Paint grass** (or the Grass brush of the Terrain tool): left-drag on any ground,
terrain or not, to grow grass up to the chosen density; Shift removes it. It never grows under water and follows the
terrain when you sculpt. Save saves every blade with the map.

## Object API

```csharp
var tree   = new GameObject(LoadModel("Assets/Models/tree.obj"), 0, 0, 0);   // cached by path
var crate  = new GameObject(Primitives.Cube(), 2, 0.5f, -3) { Name = "Crate", Color = Color4.Orange };
var ground = new GameObject(Primitives.Plane(50, 50), 0, 0, 0);
scene.Add(tree, crate, ground);

crate.SetTexture("Assets/Textures/crate.png");
crate.OnUpdate = (self, dt) => self.RotateY(40f * dt);       // behaviour without subclassing
crate.AddChild(new GameObject(Primitives.Sphere(0.2f), 0, 1.1f, 0));

crate.LookAt(tree);
float d = crate.DistanceTo(tree);
bool hit = crate.Intersects(tree);                            // AABB test
var clone = crate.Clone();                                    // shares the model
crate.Destroy();                                              // leaves the scene, releases the model

GameObject? picked = scene.Raycast(origin, direction);        // closest hit, triangle accurate
scene.Find("Crate"); scene.FindByTag("enemy");
```

Properties: `Name Id Tag Enabled Visible Parent Children`, `Position X Y Z`, `Rotation` (quaternion),
`EulerAngles` (degrees), `Scale` / `UniformScale`, `Color Opacity Shininess Unlit Material`,
`CastShadow ReceiveShadow Wireframe CullFace`, `Bounds` (world AABB), `BoundingSphere`, `OnUpdate`,
`OnKeyDown OnKeyHeld OnKeyUp` (see below).
Methods: `SetPosition Translate Rotate RotateX/Y/Z SetScale LookAt AddChild RemoveChild Clone DistanceTo
Intersects SetTexture SetMaterial SetColor Destroy Update Draw`.

### Materials (PBR)

`obj.Material` is a metallic-roughness (PBR) material: lights use a Cook-Torrance GGX specular lobe, and the sky's
light (image-based lighting) is reflected on top.

| Property | Meaning |
|---|---|
| `Metallic` | 0 = plastic, wood, stone; 1 = bare metal (tinted reflections, no diffuse). `-1` (default) = not set: the model's value, or 0 |
| `Roughness` | 0 = mirror, 1 = matt. `-1` (default) = not set: the model's value, or derived from `Shininess`, so older scenes look the same |
| `Emissive`, `EmissiveIntensity` | light the surface gives off itself; above 1 it glows through the bloom |
| `SpecularStrength` | reflectance of non-metals (0.5 = the usual 4%) |
| `MetallicRoughnessMap` | glTF layout: green = roughness, blue = metallic (multiplied with the two values above) |
| `OcclusionMap` | red = ambient occlusion; dims the sky light in crevices (for glTF this is usually the same image as the metallic-roughness map) |
| `EmissiveMap` | colour of the glow |

glTF/GLB models bring their own factors and maps; the inspector's Material section edits the object-level values, which
override the model's. `obj.Material.Metallic = 1f; obj.Material.Roughness = 0.25f;` makes a polished metal.
Separate roughness-only or metalness-only images (FBX/OBJ) are not read yet.

### Reflection probes

A `ReflectionProbe` photographs the scene from a point (six renders into a cubemap, blurred into one level per roughness) so
shiny surfaces reflect the real surroundings instead of only the sky. Add one with the Hierarchy's "+" menu (Reflection
probe) or in code:

```csharp
scene.ReflectionProbes.Add(new ReflectionProbe(new Vector3(0, 1.6f, 0)) { Radius = 12f, Realtime = false });
```

| Property | Meaning |
|---|---|
| `Position`, `Radius` | where the picture is taken, and how far it serves (an object uses the closest probe whose range reaches it; it fades out towards the edge) |
| `BoxProjection`, `BoxSize` | treat the picture as taken inside a box (default twice the radius): reflections then stick to the walls of a room or yard. Off for open land |
| `Resolution` | pixels per side (64 .. 512, default 128) |
| `Realtime`, `Interval` | false: taken once when the scene starts (call `Recapture()`, or press Capture in the editor, after changing the scene); true: retaken every `Interval` seconds, at most one probe per frame |
| `Intensity` | brightness of the reflection |
| `DiffuseInfluence` | 0 = reflections only; 1 = the picture also lights the objects near it (a coloured wall tints them), replacing the sky's ambient light |

The picture contains the opaque objects and the sky (not water, grass or transparent objects) and no post-processing. The
water and the puddles keep their own mirrors. Metallic, low-roughness materials show it best.

### SAAIL: real-time indirect light everywhere

SAAIL (Solcite Adaptive Approximate Indirect Lighting) lights the whole scene around the camera with bounced light. Nothing
is baked and there is no box to place: tick **SAAIL** in the scene's Volume (off by default), or

```csharp
Game.Saail.Enabled = true;                               // from a script
window.Renderer.Post.Set("Saail", "Quality", "High");    // by name, like the effects
```

| Property | Meaning |
|---|---|
| `Enabled` | off by default |
| `Mode` | `Standard` (default), or `Advanced`: [ASAIL](#asail-rays-through-triangles), whose rays meet the scene's real triangles. Without OpenGL 4.3 `Standard` is used |
| `Intensity` | brightness of the indirect light in the view (bounces are always gathered at 1) |
| `Quality` | `Low`, `Medium` (default) or `High`: 10x8x10, 12x10x12 or 16x12x16 probes per grid, 128, 256 or 512 rays per probe, and about 1, 2 or 4 ms of each frame to redo them (less at the lower engine quality levels). The distance field and the lighting cache come on top |
| `Distance` | how far from the camera it reaches sideways, in metres (20 .. 1000, default 100); beyond, surfaces keep the ambient light. The probes are spread over it, so a shorter distance also gives finer light |
| `Detail` | light and shade where things touch (default on, see [below](#detail)). Off: the light of the probes alone, and none of its cost. Not used in the `Advanced` mode. Greyed out with "Needs OpenGL 4.3" on 4.1 |

Three grids of probes follow the camera, each 4 times as wide as the one inside it, blended where they meet. They move in
whole steps and a probe stays put in the world, so moving the camera only redoes the probes that enter a grid: the ones
never done come first, then the nearest. A new probe fades in, and the next wider grid (or the ambient light) stands in
for it until then. While nothing changes, less time goes into them. Surfaces read the probes as in an
[irradiance volume](#irradiance-volumes-real-time-global-illumination), leaving out those a wall hides. Objects, terrain,
grass and water all receive the light.

With OpenGL 4.3 the probes send out rays, in a compute shader:

- A ray crosses the scene's *distance field* (below) until it meets a surface, takes the light leaving it from the *lighting
  cache* (below), or the sky's if it meets nothing. The cache is lit by the probes in turn, so light goes on bouncing.
- The directions of a probe's rays never change, and what each one found is kept. A turn sends a part of them out again. So
  the light does not flicker while the scene stands still, and a ray that finds other light than before shows a change:
  small ones are blended in slowly, larger ones at once and with all rays.
- A probe in a wall, or against one, moves to the closest free place around it. The distance field tells where that is.

With OpenGL 4.1 (macOS, `--gl41`) a probe takes 6 small pictures of the scene instead, as those of an irradiance volume do. The light
is about the same, but it follows changes much more slowly in heavy scenes.

The settings belong to the scene's Volume, so undo, collaboration, the compiled game and the MCP server
(`set_properties`, `path: "Volume"`, `component: "Saail"`) all handle them.

Four debug views in the viewport's list show it: **Indirect** (indirect light alone, on white surfaces) and **Probes** (every probe as a
ball showing its light, with a green, yellow or red ring for the fine, middle and wide grid; grey = not done yet),
**DistanceField** and **LightingCache** (both below).

#### Distance fields

With OpenGL 4.3, SAAIL also keeps a *distance field* of the scene: for every point around the camera, how far the closest
surface is. The probes' rays cross it in a few large steps. The **DistanceField** debug view shows what it knows, tinted
green, yellow or red for its fine, middle and wide level (greyed out with "Needs OpenGL 4.3" where there is none, such as on macOS).

- Every static mesh is measured once, on background threads, up to 64 points a side. The results are kept in
  `%LocalAppData%/SolciteEngine/distance-fields` (at most 512 MB; can be deleted at any time). A mesh of 400,000 triangles
  without simplified versions can take some seconds; until then it is missing from the field.
- Save ships the fields of all meshes in the scenes with SAAIL on (`Assets/Game/DistanceFields`). A game measures only
  what is not there, such as a mesh made by a script.
- A compute shader merges them around the camera, one level per grid of probes, with 8 points between two probes. Only the parts
  that enter or where something moved are merged again.
- Terrain goes in by its heights, so sculpting shows up at once.

Left out are models with bones, transparent objects, water, grass, and objects smaller than a level's points are apart. A
mesh a script reshapes shows its last shape until it holds still. Things look rounder the wider the level.

#### Lighting cache

Also with OpenGL 4.3, SAAIL keeps the light that leaves the surfaces around the camera, for the rays that hit them. The
**LightingCache** debug view shows the scene as those rays see it; purple means that a surface has no light stored, and rays
that end there are left out.

- Space is divided into cells, 4 between two probes, on the same three levels. Each cell knows the colour and glow of the
  surfaces in it, from the objects' textures, vertex colours and materials.
- A cell keeps six lights, one per direction a surface can face. A wall lit by the sun outside stays dark inside.
- It holds the sun (shadowed through the distance field, so also behind the camera and out of view), cloud shadows, point
  and spot lights as in the picture (spots with their shadows), glow, and the light of the probes, for more bounces.
- A tenth of the cells is lit again each frame, so a change of light is all in after 10 frames. What moved, or was
  painted, is drawn into its cells again within 4 frames.

Limits: custom shaders count with their object's plain colour, texture and glow; decals, puddles and wetness are left out;
bare metal counts as a matt surface of its colour. Two surfaces closer together than a cell and facing the same way share
their light, which far from the camera, where cells are metres wide, can mix a roof with the floor below it.

#### Detail

Probes stand a metre or more apart, so what is smaller than that does not show in their light. With `Detail` on (OpenGL
4.3), a few short rays also leave every point on screen: 1, 2 or 4 per frame for `Low`, `Medium` and `High`, fewer at the lower
engine quality levels. Turn it off to have SAAIL without this step.

- A ray looks at what is on screen first, and takes the light of what it meets from the last frame's picture. Where the screen does
  not know (behind something, past its edge), it goes on through the finest level of the distance field and reads the
  lighting cache. It goes 1.25 times as far as from one probe to the next, 4 m at most.
- What it finds takes the place of the probes' light from that direction; the rest of the probes' light stays. So this is
  not a darkening on top, as SSAO is: a red box tints the floor, and the floor below a table gets dark.
- It is worked out at half the resolution, added up over up to 24 frames and smoothed within each surface. Moving objects are
  followed exactly, animated characters roughly. What the last few frames found keeps the older light in check, so a thing
  that moves leaves no trail.
- Things with bones do block and reflect light here, as long as they are on screen.
- The Volume panel shows what it takes of each frame on your GPU.

Transparent objects, water, grass and vertices moved by a custom shader keep the light of the probes alone, and so does what is so
far away that a ray would cover under 4 texels. With `Detail`, `SsgiEffect` adds nothing within SAAIL's reach, and does
not run at all if that is further than its own `FadeEnd`. SSAO still darkens on top: lower its intensity if corners get too
dark. The **Indirect** debug view takes the light of what is on screen from the lighting cache, so it is a little coarser there.

#### Limits of SAAIL

Light can leak behind walls much thinner than the distance between probes; `Detail` mends that only close to corners. With
`Detail` off, things smaller than that distance get no indirect shadows of their own (use SSAO and SSGI with it). A shorter
`Distance` helps with both close to the camera, but the fine grids then end sooner: a wall past them is lit by the wide one,
whose probes can stand further apart than a room is wide, and gets pale patches. If you see those, raise `Distance` (30 to 60 in
a room 8 m long) or use ASAIL; the **Probes** debug view shows which grid reaches where. The probes' rays only know what is in the distance field: models with bones, transparent
objects, water and grass receive the light but neither block nor reflect it (with `Detail`, models with bones do, up close),
and beyond `Distance` rays see the sky. A small bright lamp can fall between two rays of a far probe. With OpenGL 4.1 the
probes see the sun's shadows only where the camera's shadow cascades reach.
How it is built is in [docs/plans/saail.md](plans/saail.md).

#### ASAIL: rays through triangles

ASAIL (Advanced Solcite Approximate Indirect Lighting) is SAAIL's `Advanced` mode, for OpenGL 4.3:

```csharp
Game.Saail.Mode = SaailMode.Advanced;
```

Rays leave the points on screen and go on until they meet something, however far, through the scene's real triangles. The
light they find takes the whole place of the probes' light there. So light does not leak through thin walls at those points,
shadows from the sky and from bounces have their right shape, and small things reflect as they should.

- In `--testroom`, against a reference that follows 24 bounces, the picture of the indirect light is on average 10 steps of
  255 off with SAAIL (`Medium`) and 3 to 4 with ASAIL, at half a ray to four per point and with the camera moving.
- What a ray meets is seen in its own colours: the material, its texture (a small copy, 128 texels a side), vertex colours and
  glow. One more ray asks whether the sun reaches it, so sunlight that falls through a window or between slats lights the
  room from the right place, also behind the camera.
- With the sun falling between slats onto a striped floor behind the camera, the walls were 5.6 steps of 255 off a reference
  of that scene and as bright as in it; SAAIL was 9.3 off.
- `Quality` sets the most rays per point and frame (0.5, 1 or 4) and what they may take of a frame (2.5, 5 or 10 ms, less
  at the lower engine quality levels). When they take longer there are fewer, down to
  one from every fourth point. The Volume panel shows how many there are and what all of ASAIL takes, smoothing included.
- Light is worked out at half the resolution, added up over up to 48 frames and smoothed within each surface, less the surer
  it is. Something new in view starts out blurry and gets sharp within a second.
- Normal maps show in it: a bump is brighter on the side the light comes from. Its colour stays that of the flat surface.
- The probes stay underneath: they give the further bounces, and the light of water, grass and transparent objects.
- **Save** ships how the meshes of 5,000 triangles or more in the scenes with `Advanced` on are divided for rays
  (`Assets/Game/TriangleTrees`, about 8 bytes per triangle), so a player's first start does not work it out. Terrains, small
  meshes and those a script makes are made ready in the game.
- The triangles are made ready in the background when it is turned on. Until then SAAIL's `Detail` stands in.

Limits: what lamps, the sky and further bounces add to a surface that a ray meets comes from the [lighting cache](#lighting-cache)
unless it is on screen, so it is no finer than that; beyond `Distance` it is the ambient light. Cloud shadows count, shadows of
lamps only as far as the cache has them. No more than 256 textures have a copy; surfaces with others are seen as the cache has them. Models with bones block and reflect light only as
long as they are on screen, transparent objects do not, and cut-out leaves count as solid.

The **TriangleScene** debug view (OpenGL 4.3, works without SAAIL) shows the scene as such rays find
it, with the time they take on your GPU at the top. *Bounce rays* are those indirect light needs: one from every second point
across and down, in a random direction. The time at 1080p is worked out from that at the current size. To measure without the
frame rate cap slowing the GPU down:

```
SolciteEngine --game --meshes 200 --view TriangleScene --novsync --nosplash
```

The trees that rays need are built in the background; those of big meshes are kept in
`%LocalAppData%/SolciteEngine/triangle-trees` (at most 1 GB; can be deleted at any time). Models with bones and transparent
objects are left out.

### Irradiance volumes (real-time global illumination)

An `IrradianceVolume` is a box filled with a grid of probes that gather the light arriving from every direction. Surfaces
inside it take their ambient light from the nearest probes instead of the sky: rooms get darker than the yard outside, and
a lit red wall tints what is next to it. Add one with the Hierarchy's "+" menu (Irradiance volume) or in code:

```csharp
scene.IrradianceVolumes.Add(new IrradianceVolume(new Vector3(0, 3, 0)) { Size = new Vector3(16, 6, 16), Spacing = 2f });
```

| Property | Meaning |
|---|---|
| `Position`, `Size` | the box; its light fades out over one probe spacing beyond the faces |
| `Spacing` | wanted distance between probes, in metres (at most 32 probes per side and 4096 per volume) |
| `ProbesPerFrame` | probes redone each frame after a change (default 2), each costing 6 small scene renders |
| `IdleInterval` | with nothing changed, one probe is redone every this many frames (default 4) |
| `UpdateDistance` | probes are not redone while the camera is further than this from the box (default 60 m, 0 = always) |
| `Smoothing` | share of its old light a probe keeps when redone (default 0.3) |
| `Intensity` | brightness of the gathered light in the view (bounces are always gathered at 1) |

It updates by itself: a change of lights or objects shows up once the probes around it have had their turn (a grid of 500
probes at 2 per frame is gone through in about 4 seconds at 60 fps). The grid is used once every probe has been done once,
and each further round adds one more bounce. After 8 rounds with no change in the lights or in the objects within 10 m of
the box, it drops to one probe every `IdleInterval` frames. Clouds, wind, bone animation and self-animated shaders do not
count as changes: they show up at that slower pace. Objects too small to show in a probe's 32 px pictures are left out of
them, unless they glow.

Each probe also keeps the distance to the walls around it, so a surface ignores the probes a wall hides from it. A probe
whose point of the grid is inside a wall or against one moves out of it, by up to 45% of the distance between probes and
towards the middle of the box first; one shut in on all sides is left out. So the box can be exactly the size of a room.
This is found again when something moves near a probe. Rigged models do not count, and a terrain is solid below its surface.
Inside the volume, `SsgiEffect` adds only part of its own bounce (`InVolume`, default 0.35), as the volume already holds bounced light.

Grass and water take this light too: each blade of grass from its root, water for its body, foam and flat reflection.

Limits: one volume is used at a time (the one around the camera, else the closest), and none while
[SAAIL](#saail-real-time-indirect-light-everywhere) is on. Reflections still come from the sky or a reflection probe. Light can still leak a little
behind walls much thinner than the probe spacing (thicker walls or a smaller spacing help). The probes see the sun's
shadows only where the camera's shadow cascades reach.

### Key callbacks

Any object can react to the keyboard. The callbacks are properties that can be null (the default); when set they are
called **automatically** for every key, on every enabled object that has one, with no selection needed.

```csharp
// (key, mouse position in the world, camera position, this object's position, the object, delta time)
player.OnKeyHeld = (key, mouse, camera, position, self, dt) =>      // every frame while a key is down
{
    var forward = position - camera; forward.Y = 0; forward.Normalize();
    if (key == Keys.Up) self.Translate(forward * 4f * dt);          // walk away from the camera
};
player.OnKeyDown = (key, mouse, camera, position, self, dt) =>      // once, when a key goes down
{
    if (key == Keys.F) self.SetPosition(mouse.X, position.Y, mouse.Z);   // teleport to the mouse cursor
};
player.OnKeyUp = null;                                              // when a key is released
```

- `mouse` is the world point under the cursor: where the cursor ray hits the scene, else where it crosses the ground
  plane (`y = 0`), else 100 units along the ray. While the mouse is captured (F1) it is the screen centre.
- `self` is passed so one lambda can be shared by several objects; `Clone()` copies the callbacks.
- They are skipped while a UI text box has focus. WASD/QE also fly the camera: set `window.FreeCamera = false`
  if your objects use those keys.

Conventions: right-handed, Y up, an object's forward is local **-Z**. Colours are given in sRGB and converted to
linear for lighting; the post pass applies tone mapping + gamma (turning it off shows raw linear output, which
looks dark).

Ownership: a `GameObject(Mesh)` owns that mesh (wrapped in its own model); don't pass the same `Mesh` to two
objects — build a `Model.FromMesh(mesh)` and share the model, or use `Clone()`.

## How to…

**Add a primitive** — add a static method to `Utils/Primitives.cs` that builds `Vertex[]` + `uint[]` and returns
`new Mesh(vertices, indices, generateTangents: true)` (use `PrimitiveType.Lines` for line meshes, with
`Unlit = true` on the object).

**Load a model** — drop the file (obj, fbx, gltf, …) and its textures into `Assets/Models/`, then
`new GameObject(LoadModel("Assets/Models/thing.obj"))`. `Model.TryLoad(path)` returns null with a warning instead
of throwing. Diffuse/specular/normal (or OBJ "bump") maps and the diffuse colour are picked up from the material.

**Add a light**

```csharp
scene.AddLight(new PointLight(new Vector3(0, 2, 0), Color4.Red, intensity: 4f, range: 10f)); // as many as you want
scene.Spot = new SpotLight(position, direction) { InnerAngle = 15, OuterAngle = 25 };
scene.Sun  = new Sun { TimeOfDay = 16f };                                                    // see "The sun" below
```

**Spot and point light shadows (SMLS, the Solcite Multiple Light System)** — `new SpotLight(...) { CastShadow = true }`,
`new PointLight(...) { CastShadow = true }` or "Cast shadow" in the inspector: objects with `CastShadow` then block that
light. It is off by default. All the shadow maps share one atlas (4096 x 4096 at most):

- **Kept while nothing moves** — a map is drawn again only when its light, or something it sees, moves or changes. Animated
  and swaying objects change every frame, so the lights around them are redrawn every frame.
- **Sized by what you see** — from 1024 texels (spot) or 512 (each face of a point light) for close lights down to 128 for
  far ones. When the atlas is full, maps shrink, and the lights that matter least go without.
- **Point lights cost more** — six maps each. Spots are the cheaper choice where a cone is enough.

The performance panel shows how many lights have shadows and how many maps were redrawn. Custom shaders get 4 texture slots,
or 2 on a GPU with 17 texture units or fewer, such as on macOS (the units above belong to the engine).

**Many lights** — every pixel walks a tree of the scene's lights (`Core/LightTree.cs`) and only pays for those that reach it,
so keep `Range` as short as looks right: a thousand small lamps are cheap, a hundred that all light the same spot are not.
On a GPU with 18 texture units or fewer (macOS) the tree is in a uniform buffer with room for about 1000 point lights; the
farthest from the camera are left out beyond that. `--lights N` starts with N test lights.

**Add a debug panel** — add a `DrawMyPanel()` method to `UI/DebugUI.cs` using `Gui` widgets (`g.Slider("Label", value, min, max, v => ...)`, `g.Button(...)`), and call it
from `Draw`. It has access to `_window.Scene`, `_window.Camera` and `_window.Renderer`.

**Skybox** — put `right/left/top/bottom/front/back` images (png/jpg/bmp/tga) in `Assets/Skybox/`. Without them the
physically based sky (below) is used.

## The sun

`scene.Sun` is a `Sun`, not a generic light: it has a place in the sky and drives the scene's shadows.

```csharp
scene.Sun = new Sun { TimeOfDay = 16f, TimeSpeed = 0.5f, Latitude = -30f, Declination = 23f, NorthRotation = -40f };
scene.Sun.Elevation; scene.Sun.Azimuth;            // degrees above the horizon / compass bearing (read-only)
scene.Sun.Direction = new Vector3(-1, -2, -1);     // or aim it by hand (switches AutoPosition off)
```

- **Position**: `TimeOfDay` (hours), `TimeSpeed` (in-game hours per real second), `Latitude`, `Declination`
  (season), `NorthRotation` (turns the compass). Axes: +X east, -Z north. `AutoPosition` false = use `Direction`.
- **Light**: `Color`, `Intensity`, `Enabled`; `AtmosphericLighting` tints and dims it by the air it crosses (orange and
  weak at sunset, off at night, only with a `PhysicalSky`). `LightColor` is what the renderer actually uses.
- **Disc** (in the physical sky): `AngularRadius`, `DiscBrightness`.
- **Shadows**: `CastShadow`, `ShadowDistance` (150: how far from the camera shadows reach), `ShadowBias`,
  `ShadowSoftness` (0 to 2: width of the blurred edges in metres, the same at any distance; 0 = sharpest and cheapest).
  Four cascades follow the camera, sharp nearby and coarser further out. `ShadowSize` and `ShadowCenter` are obsolete and ignored.

## Physically based sky

`PhysicalSky` is a single-scattering atmosphere (Rayleigh + Mie, ray-marched in `Shaders/sky.frag`) lit by `scene.Sun`.
Give it to a `Skybox` instead of a cubemap:

```csharp
scene.Skybox = new Skybox(new PhysicalSky { MieCoefficient = 0.03f });
```

- It describes the air only: `Brightness`, `MieCoefficient` + `MieAnisotropy` (haze), `RayleighCoefficient` (air
  colour), `PlanetRadius`/`AtmosphereHeight`, `GroundAlbedo`, `Stars`, `AmbientScale`, `NightAmbient`, plus image-based lighting: `ImageBasedLighting`, `IblDiffuse`, `IblSpecular` (the sky lights objects from every direction and shiny surfaces reflect it; 9 spherical harmonics rebuilt when the sun or sky changes).
- With the sun's `AtmosphericLighting` on, it also sets the scene's ambient colour/intensity from the sky, so shadows,
  sun rays and bloom follow the time of day.
- Limits: single scattering only (no multiple scattering or ozone), so twilight is darker than reality, and
  the ground below the horizon is a flat approximation. The Lights panel has live controls.

### Volumetric clouds

```csharp
scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer { Coverage = 0.55f, WindSpeed = 15f } });
```

`CloudLayer` ray-marches a layer of 3D noise that follows the earth's curvature (it bends down to the horizon instead
of being a flat ceiling). The shape is a 128³ Perlin-Worley noise eroded by a 64³ Worley detail noise, with a 256²
weather map for coverage and cloud type, all generated at startup (a few seconds, once per `Seed`). Lighting: Beer-Lambert
absorption, multiple-scattering octaves (thick clouds stay bright inside), a dual-lobe phase function (silver lining
towards the sun), the "powder" darkening of edges seen away from the sun, self-shadowing, sky light on the tops and light
bounced from the ground on the bases, and haze with distance. The sun's colour and the time of day tint them.
The same cloud field (`Shaders/cloud_field.glsl`) casts the shadows on the ground, the volumetric fog's shade and the
sun's shafts.

- Shape: `Coverage`, `Density`, `Altitude` and `Thickness` (metres), `ShapeSize`, `DetailTiling`, `DetailStrength`, `Seed`.
- Cloud type: `CloudType`, 0 = flat stratus sheet, 0.5 = stratocumulus, 1 = towering cumulus (0.75 default).
- Randomness: a seeded weather map makes some areas clear, others overcast, mixes flat sheets with tall towers
  (`Variation`, 0 = uniform, 0.6 default; `WeatherSize`, metres per weather pattern). The shapes also slowly boil and
  change over time (`Evolution`, 0 = frozen). Change `Seed` for a different sky.
- Motion: `WindDirection`, `WindSpeed`. Light: `SunIntensity`, `AmbientIntensity`, `Anisotropy`, `Tint`, `Haze`.
- Quality: `Steps` (32, looking straight up), `MaxSteps` (96, for long grazing rays near the horizon), `LightSteps` (6),
  `MaxDistance` (100 km). `HalfResolution` (on) marches the main view's clouds at half resolution with a new jitter every
  frame and blends the frames together, reprojected as the camera turns (`TemporalBlend`, weight of the new frame,
  0.12): about four times cheaper and free of grain. Water mirrors and reflection probes march their own, smaller images.
  `Enabled = false` hides them.
- Limits: the layer cannot be seen from above (the camera stays below the cloud tops), and very fast camera turns can
  leave a frame or two of softer clouds while the accumulation catches up.

## Water

```csharp
// A lake: a heightmap ground with a basin, and water at level -0.3 over it (see Program.cs).
var ground = new GameObject(Primitives.Heightmap(50, 50, 160, (x, z) => /* height at x, z */ 0f), 0, 0, 0);
var lake = new Water(x: 9f, level: -0.3f, z: -6f, width: 14f, depth: 14f) { WaveHeight = 0.07f };
scene.Add(lake);
```

**In the editor**: Assets > World > **Water (lake)** — click it for a 16 x 16 m lake in front of the camera, or drag it
into the viewport to place it. On a terrain it digs its own basin; elsewhere it sits just above the ground. The new
water is selected: move it with **W** (the up arrow changes its level), resize it with **R** (or type Width / Depth in
the Inspector), **Dig basin** lowers the terrain under it to match a new size, **Del** removes it. Click a water surface
in the viewport (or in the Hierarchy) to select it again.

**Sea to the horizon**: tick **Reach horizon** (`ReachHorizon = true`): the water then follows the camera out to the end
of the view, and below the horizon the sky is drawn as distant sea (its deep colour turning into a mirror of the sky),
so there is no grey band or edge between the sea and the sky. Only its level is used.

**Size and detail**: `Width` and `Depth` can be changed at any time. The surface is drawn as a quadtree of tiles: the
nearest are `TileSize` metres, and they double in size at every doubling of `LodDistance`; every tile has the same
`Detail` x `Detail` grid, so a sea of several kilometres takes a few dozen draw calls. Before a tile hands over to the
larger one, its in-between vertices glide onto the larger grid (geomorphing), so the change never pops; small strips
hanging under the tile edges hide any remaining seam. Waves too small for a tile's grid are averaged away (mipmaps)
instead of turning jagged, and the lighting is per pixel, so distant tiles do not look faceted.

**Waves (FFT ocean)**: the surface is real ocean noise (Tessendorf, "Simulating Ocean Water"): a 256 x 256 patch summing
65536 waves drawn at random from an ocean spectrum (Phillips) around `WindDirection` (`DirectionSpread` sets how
tightly), each moving at the speed real water waves of its length move. Every frame the spectrum is turned into heights,
slopes and choppy sideways displacement with inverse FFTs in compute shaders on the GPU. On OpenGL 4.1 the CPU does it on a
background thread, with the 128 x 128 longest of the same waves. `--sea` starts with a sea to look at. The patch is drawn twice, as is and 2.7x larger turned by 34 degrees, so it never visibly
repeats; a third, smaller copy adds the fine chop real water always has, so it glitters and breaks up reflections even
with the ripple layers off. `WaveLength` is the longest waves, `WaveHeight` a typical crest, `Choppiness` sharpens them, and foam forms
where the surface folds over (whitecaps). The small ripples on top are periodic Perlin noise with domain warping, in
layers turned at odd angles, with slow rougher and calmer patches. `EdgeFade` (metres, wider with distance) makes the
outer border of a rectangle of water fade out instead of ending in a hard straight line.

`Water` is a rectangle at a given level (it is not a `GameObject`; the scene keeps a separate `Waters` list). It draws:

- **Reflections** of the scene and the sky (clouds included): the scene is rendered mirrored in the water plane into a
  target at 3/4 of the screen resolution (`ReflectionScale`), with everything below the surface clipped away.
- **Refraction** of what lies under the surface, bent by the ripples, with colour that absorbs with depth
  (`Absorption`: red disappears first) and turns from `ShallowColor` to `DeepColor`; the depth comes from the depth buffer.
- **Waves**: FFT ocean waves moving the mesh (`WaveHeight`, `WaveLength`, `Choppiness`, `WindDirection`,
  `DirectionSpread`, `Speed`) plus scrolling ripple layers for fine detail, the finest only close to the camera (`RippleStrength`, `RippleScale`).
- A Fresnel mix between the two (`FresnelF0`), a sun glint (`SpecularStrength`, `Shininess`) with pin-point
  `Sparkle`s on the ripples, sunlight through the wave tops (`CrestLight`), foam on crests and along
  shores or around submerged objects (`FoamAmount`, `ShoreFoamWidth`) and a soft shoreline (`EdgeSoftness`).
- **Splashes and wakes**: anything that moves (an object driven by a script or `OnUpdate`) splashes when it drops in
  and leaves rings behind it as it moves through the water (`Interaction` sets the strength, 0 = none);
  `water.Splash(position, strength)` or `Game.Splash(position)` makes rings from code.
- **Caustics**: the light the waves focus onto everything under the water (lake bed, rocks, legs): a moving web of
  bright lines, strongest just under the surface (`Caustics`, 0 = none). Lapping foam bands roll in towards the shore.
- `GetHeightAt(x, z)` gives the wave height for floating objects (vertical motion only, so it is approximate);
  `Game.WaterAt(position)` finds the water under a point.

**Floating**: attach the `Buoyancy` script (Scripts/Buoyancy.cs): the object bobs on the real waves, tilts with their
slope, drifts with the wind and settles; `Density` sets how it floats (0.2 high like a cork, 0.5 half under, above 1 it
sinks), `Drag`, `Tilt` and `Drift` tune it. Out of the water it falls until it lands. It goes through walls; an object that
has to bump into things gets a `Rigidbody` instead, which floats by itself (`FloatDensity`). Do not use both on one object.

Every setting is a property, so it can also be set by name: `ParameterAccess.TrySet(lake, "WaveHeight", 0.1f)`. The
Water panel in the debug UI has live sliders. `Primitives.Heightmap(width, depth, subdivisions, height, color?)` builds
terrain from a height function (with optional vertex colours, used for the sandy lake bed).

**Underwater**: let the camera go below the surface and it sees from in the water, with nothing to set up. Colours fade with
distance and depth, red first, into the haze of the water; the surface shows from below, with the sky in the window
overhead and a mirror of the deep around it. A camera half in the water sees both, split along the waves. The look comes from
the water itself: less `Absorption` is clearer water, `ShallowColor` and `DeepColor` tint it. In the scene's Volume,
**Underwater** tunes it for every water: `Density` (0.5 = see twice as far), `DepthDimming` (darker further down), `Distortion`
(the picture sways) and `Waterline` (thickness of the line). `UnderwaterDepth` (100 m) is how far down a water goes: set it for a
pond with a cellar or a tunnel under it, or to 0 for no underwater view. To work on a lake bed with a clear view, switch the effect
off: the surface is then hidden from below. Flowing water (`FluidVolume`) has no underwater view, there are no light shafts in the
water, and right at a shore with surf the waterline can be a little off the waves.

### Water that flows (`FluidVolume`)

`Water` is a surface with waves. A `FluidVolume` is an amount of water that runs downhill, fills holes, pours over ledges and
comes to rest level, held back by the terrains and solid objects of the scene.

**In the editor**: **+** in the Hierarchy > **Water (flowing)** adds a 16 x 16 m volume in front of the camera, still dry, with the
water brush in hand. The blue box is the part of the world where water can be.

- **Pour**: left-drag inside the box; hold Shift to take water away. **Fill**: click in a hollow and it fills up, level, to `Depth`
  above that point; Shift+click empties the whole pool. The brush is also in the Terrain tool (T), next to Grass.
- The water flows while you edit, until it rests. That is how the game starts, and how it is saved. Switch **Flows while editing**
  off to make it stand still until Play, for a wave or a block of water that falls when the game starts.
- **Sources** pour or drain (`Rate` below 0) while the game runs, not while you edit. Click a marker and drag it with the Move tool (W).
- Move (W) and Scale (R) change the box, not the water: it stays where it is in the world, and what is left outside is gone. The
  edges hold water like walls. `Lowest level` is flat ground at the bottom of the box: keep it under the terrain.
- `Column size` is the detail: half the size is about eight times the work.
- **Look** has the colours and how strong the ripples, the foam, the net of sunlight on the bed (`Caustics`) and the sparkles
  (`Sparkle`) are. Foam comes by itself where the water runs fast, tumbles or lands.
- **Stop** puts the water back as it was before **Play**. Undo takes back what you pour, fill or resize, not where the water ran
  by itself. In a live collaboration everyone gets the water as it was last edited, and it settles on each computer.

From code:

```csharp
var river = new FluidVolume(x, ground, z, width, depth);   // ground: under everything the water can reach
river.Sources.Add(new FluidSource { Position = spring, Rate = 0.5f });   // m³ per second; below 0 it drains
Scene.Add(river);
river.Fill(pond, level);   // the hollow there, up to a height: it lies still at once
```

`Position`, `Width`, `Depth` and `CellSize` can be changed later (not every frame: the whole volume is worked out again).
`SaveWater()` gives where the water is as text, and `LoadWater(text)` puts it back.

From scripts (positions are in the world; amounts in cubic metres, a bucket is 0.01):

| Call | What it does |
|---|---|
| `Game.AddWater(position, amount, radius)` | pours water onto the ground under the position; returns how much was added |
| `Game.RemoveWater(position, amount, radius)` | takes water away; returns how much there was to take |
| `Game.TryGetWaterSurface(position, out height)` | the surface over or under a point, of a sea or of flowing water |
| `Game.WaterDepth(position)` | metres the point is under water (0 = not in it), of either kind |
| `Game.WaterFlow(position)` | the current there in m/s |
| `Game.Splash(position, strength)` | rings, in either kind |
| `Game.FluidAt(position)` | the volume itself: `GetDepth`, `Push(position, velocity, radius, amount)`, its `Sources`... |

A `Rigidbody` floats in it, tilts, drifts with the current and goes to sleep when the water is calm. What falls in splashes, and
what moves through the water drags it along (`Interaction`, 0 = not at all). Bodies do not hold the water back.

### Limits

Transparent objects are drawn after the water, so they do not show through it or in its reflection, and the reflection is
rendered at reduced resolution. Only objects with a `Rigidbody` or the `Buoyancy` script float.

## Post-processing effects

Effects are added in code (see the end of `Program.cs`) and tuned in code or by name (below). They run in the order added: **HDR**
effects first, then exposure + tone mapping + gamma, then **LDR** effects.

```csharp
var post = window.Renderer.Post;
post.Add(new DepthOfFieldEffect { FocusTarget = crate, FocusRange = 12f, MaxBlur = 6f });
post.Add(new BloomEffect { Threshold = 0.9f, Intensity = 0.5f });
post.Add(new SunRaysEffect());                 // follows scene.Sun
post.Add(new ChromaticAberrationEffect());
post.Add(new ColorGradingEffect { Saturation = 1.2f });
post.Add(new VignetteEffect());
post.Add(new FilmGrainEffect());

post.Get<BloomEffect>()!.Enabled = false;      // toggle or tweak at any time
post.Remove(someEffect);
```

| Effect | Stage | Needs |
|---|---|---|
| `BloomEffect` | HDR | threshold, soft knee, intensity, radius, iterations |
| `DepthOfFieldEffect` | HDR | scene depth; `FocusDistance` or `FocusTarget`, `FocusRange`, `MaxBlur` |
| `TaaEffect` | HDR | `Blend Clip JitterScale` (temporal anti-aliasing: sub-pixel camera jitter + reprojected history; no velocity buffer, so moving objects can ghost slightly; on by default, FXAA is off) |
| `MotionBlurEffect` | HDR | `Intensity MaxBlur Samples` (smears the image along the camera's motion, scaled to a 60 fps frame; moving objects are not tracked; off in the editor) |
| `LensFlareEffect` | HDR | `Intensity Ghosts Dispersal Chroma Halo HaloRadius Streak Glow` (ghosts, halo, streak and glow when the sun is in view; tinted by the sun, hidden by objects in front of it, gone in a storm or at night) |
| `SsgiEffect` | HDR | `Radius Intensity Thickness ColorBleed Rays Steps MaxBrightness FadeStart FadeEnd BlurSharpness` (screen-space global illumination: light bounced between visible surfaces, gathered by rays marched in the depth buffer, blurred depth-aware; runs after SSR and before SSAO and TAA; only sees what is on screen) |
| `SsaoEffect` | HDR | `Radius Intensity Power Bias FadeStart FadeEnd Blur BlurSharpness` (ambient occlusion from the depth buffer, depth-aware blur; runs before fog) |
| `SsrEffect` | HDR | `MaxDistance Thickness Intensity Steps FadeStart FadeEnd` (screen-space reflections: glossy / metallic surfaces reflect what is on screen, from their Metallic and Roughness; a miss keeps the sky / probe reflection; must stay first in the chain) |
| `ContactShadowsEffect` | HDR | `Length Thickness Intensity Steps FadeStart FadeEnd` (short screen-space ray towards the sun: small sharp shadows under rocks, stems, props; fades with distance and at sunset; runs after SSAO) |
| `UnderwaterEffect` | HDR | `Density DepthDimming Distortion Waterline` (the view from in the water; does nothing while the camera is out of it; on by default) |
| `SunRaysEffect` | HDR | volumetric shafts in the air (the sun's shadow map + the clouds), seen in every direction; plus the glare around the sun while it is on screen |
| `ChromaticAberrationEffect` | HDR | `Strength` |
| `ColorCorrectionEffect` | LDR | `Exposure Temperature Tint HueShift Saturation Vibrance Contrast Brightness Lift Gamma Gain` (all neutral by default) |
| `ColorGradingEffect` | LDR | simple version: `Brightness Contrast Saturation Tint` |
| `VignetteEffect` | LDR | `Intensity Radius Softness Roundness` |
| `FxaaEffect` | LDR | `Subpixel EdgeThreshold EdgeThresholdMin` (anti-aliasing for what MSAA misses; runs before sharpen) |
| `FilmGrainEffect` | LDR | `Strength` |

### Parameters by name

Every setting of every effect (and of the tone mapping, as `"ToneMapping"`) can be read and written by name, so
scripts, key bindings or config files do not need to know the effect classes. Names are case-insensitive; numbers,
`(r, g, b)` tuples, arrays and enum names are converted for you.

```csharp
post.Set("Bloom", "Intensity", 0.8f);                    // returns false and logs a warning if it does not fit
post.Set("ColorCorrection", "Lift", (0.02f, 0f, 0.05f)); // Vector3 from a tuple
post.Set("ToneMapping", "ToneMap", "Reinhard");          // enum by name: Reinhard, Aces (default) or AgX
post.Set("Vignette", "Enabled", false);
post.Set("Saail", "Enabled", true);                     // SAAIL is found by name too
float? v = post.Get("Bloom", "Threshold") as float?;
foreach (var line in post.Describe()) Console.WriteLine(line);   // "Bloom.Intensity: Single = 0.8", ...

bloom.SetParameter("Radius", 1.5f); bloom.Parameters;    // the same, directly on an effect instance
ParameterAccess.TrySet(anyObject, "Name", value);        // works on any object's public settings
```

Supported types: `float`, `int`, `bool`, enums, `Vector2/3/4` and `Color4`. Settings of other types (such as
`DepthOfFieldEffect.FocusTarget`) are set in code. If two effects of one kind exist, the first one is used.

**Write your own**: derive from `SinglePassEffect` (one fullscreen shader), or from `PostEffect` for multi-pass
effects. Put the fragment shader in `Shaders/fx_myeffect.frag` (it receives `vUV`, `uInput`, `uDepth`,
`uTexel`, `uAspect`), return its name from `ShaderName`, and set uniforms in `SetUniforms`. Effect shaders are
included in F5 hot reload. Override `Stage` to `PostStage.Ldr` to run after tone mapping, and `ShouldRun` to skip
the effect on frames where it has nothing to do.

## Notes

- The engine asks for OpenGL 4.3 and falls back to 4.1 where the driver has no more (always on macOS). Code that needs 4.3
  (compute shaders, storage buffers) checks `GraphicsApi.HasGL43` and keeps a 4.1 way of doing the same. Engine shaders
  are compiled as GLSL 430 or 410 to match (`#if __VERSION__ >= 430`), custom shaders always as 410 so that games work on
  both. Start with `--gl41` to test the fallback.
- Debug builds request a GL debug context and log driver messages; where that is unavailable (macOS) `glGetError`
  is polled once per frame instead.
- MSAA (4x) renders into an offscreen HDR target and is resolved before tone mapping; it falls back to no AA if
  the driver cannot create it.
- The skybox is drawn after opaque and before transparent objects so blended surfaces show the sky behind them.


## Animation projects (Sequenceur and Render)

Pick **Animation** in the launcher's *New project* tab (or `--new-project <folder> <name> --animation`). The project holds
a single script, `assets/Scripts/Sequenceur.cs`, and the editor adds an invisible **Sequenceur** object that carries it.
`infos.json` stores `"Type": "Animation"`; projects without a type are games.

```csharp
public class Sequenceur : Sequencer
{
    public override void Animate(float t)          // once per frame, t = seconds into the film
    {
        Shoot(new Vector3(MathF.Sin(t) * 9f, 3f, MathF.Cos(t) * 9f), new Vector3(0f, 1.2f, 0f), fov: 55f);
        Game.Find("Ball")!.Position = new Vector3(0f, 1f + MathF.Abs(MathF.Sin(t * 3f)), 0f);
    }
}
```

`Sequencer` (the base class) provides `Time`, `Progress` (0..1), `FrameCount`, `IsRendering`, `Smooth(t, from, to)`,
`Path(t, (time, Vector3)...)` and `Shoot(position, target, fov)`. Its public fields are the render settings, edited in the
Sequenceur object's Inspector:

| Field | Default | Meaning |
|---|---|---|
| `Duration` | 8 | length of the film in seconds |
| `Fps` | 30 | frames per second |
| `Width`, `Height` | 1920, 1080 | size of the video |
| `Samples` | 8 | times each frame is drawn and averaged (temporal anti-aliasing, GI and cloud noise converge) |
| `SuperSampling` | 1 | 2 draws at twice the size and shrinks it with a Lanczos filter (4x slower) |
| `Crf` | 14 | h264 quality (0 lossless, 18 visually lossless, 28 small) |
| `Output` | render.mp4 | file name, written to the project's `renders/` folder |
| `Loop` | true | while previewing with Play: restart at the end |

**Play** previews in real time (the clock follows the frame rate). **Render** stops Play, then for every film frame steps
the world by exactly `1/Fps` second (so the result never depends on how slow the drawing is), draws it `Samples` times at
`Width*SuperSampling` x `Height*SuperSampling` with adaptive quality off, quality 0 and denser SSGI / SSR rays, reads the
pixels back and pipes them to `ffmpeg` (`libx264`, `yuv420p`, `+faststart`). A progress panel shows the last frame, the
elapsed and remaining time; **Esc** or *Cancel* stops it. The scene is restored afterwards, as after Stop.

ffmpeg is looked up in `SOLCITE_FFMPEG`, next to the editor (`ffmpeg` or `ffmpeg/ffmpeg`), then on the PATH. Without it the
frames are written as PNG files in `renders/<name>_frames/`, with the command that turns them into a video.
Headless: `dotnet run --project SolciteEngine -c Editor -- --editor --project Project-Film --render` renders and exits.
Limits: motion blur sees no motion between the samples of one frame, and a script that uses the real clock or random numbers
without a seed gives a different film each time.
