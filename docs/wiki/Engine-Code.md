# Engine code

For people who change the engine. To contribute, see [CONTRIBUTING.md](../../CONTRIBUTING.md).

## Folders

```
SolciteEngine/
  Program.cs      start-up and command line
  Core/           render loop, scene, models, lights, sky, water, terrain, grass, collisions, navmesh, animation
  Core/Physics/   physics
  Effects/        post-processing effects
  Scripting/      Script, Game, Rigidbody, NavMesh, Animator, IK, the script compiler
  Scripts/        ready-made scripts (PlayerController, GameCamera, Buoyancy)
  Player/Data/    game saves
  Editor/         the editor, launcher, Save, importers
  Gui/            the editor's UI toolkit
  UI/             debug panels and the game's UI
  Utils/          primitives and helpers
  Shaders/        GLSL and .shader files
  Assets/         fonts and engine assets
  Generated/      the sandbox's saved game
```

Also at the root: `SolciteHub/`, `SolciteEngineDownloader/`, `installer/`, `packages-src/`, `samples/`, `tests/`.

The engine's own sandbox uses `Scripts/`, `Prefabs/` and `Generated/GeneratedGame/` instead of a project's folders, and does not encrypt.

## Build configurations

| Configuration | Purpose |
|---|---|
| `Editor` | the editor |
| `Game` | the game runtime without the editor |
| `Debug` / `Release` | default builds; `--editor` / `--game` pick the mode |

```bash
dotnet build SolciteEngine -c Editor
```

```bash
SolciteEngine/publish-game.ps1
```

(`-NoAot` makes a ReadyToRun build instead of Native AOT.) The Windows installer is built with
`./installer/build-msi.ps1`.

## Continuous integration

`.github/workflows/ci.yml` runs on every push and pull request: it builds `Editor`, `Game` and the generated game,
checks that the editor contains no game, and runs the tests. On `main` or a `v*` tag it publishes a release, only
if at least 97 % of tests pass and no critical test fails.

```bash
dotnet test tests/SolciteEngine.Tests
```

Critical tests only: add `--filter Category=Critical`.

The test `WikiExamplesTests` compiles every C# example of this wiki, so keep them valid.

## Graphics notes

- OpenGL 4.3 is used when available, else 4.1 (`GraphicsApi.HasGL43`). Custom shaders are GLSL 410.
- Debug builds log OpenGL driver messages.
- 4x MSAA on an HDR target, resolved before tone mapping.

## Adding to the engine

- **A primitive**: a static method in `Utils/Primitives.cs` returning a `Mesh`.
- **A debug panel**: a method in `UI/DebugUI.cs` using `Gui` widgets, called from one of its tabs.
