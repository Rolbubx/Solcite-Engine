# Getting started

## What you need

- A graphics card with **OpenGL 4.1** or newer. **4.3** unlocks more features (macOS stops at 4.1).
- The **.NET 8 runtime** (or newer) to run the editor.
- The **.NET 8 SDK** only to build the engine from source. The installed editor [builds games](Exporting.md) without it.

## Install on Windows

The easiest way is [Solcite Hub](../../README.md#solcite-hub), from the latest release.

For the installer, download `SolciteEngine-Editor-win-x64.msi` from the newest release tagged `-hidden` and run it.
It installs for you only (no admin rights) into `%LocalAppData%\Programs\SolciteEngine`, and adds Start menu and
desktop shortcuts. It replaces an older SolciteEngine it finds.

For a silent install: `msiexec /i SolciteEngine-Editor-win-x64.msi /qn`.

## Install on Linux

Use [Solcite Hub](../../README.md#solcite-hub), or download `SolciteEngine-Editor-linux-x64.zip` from the newest release tagged `-hidden`, unzip it and run `SolciteEngine`.

## Build from source (needed on macOS)

```bash
dotnet run --project SolciteEngine -c Editor
```

## First launch

The first start (and the first start after a graphics driver update) shows a setup screen. It:

1. checks your graphics driver;
2. checks the native libraries it needs (GLFW, Skia, Assimp) and tells you what to install if one is missing;
3. compiles the engine's shaders once, so later starts are faster;
4. saves the result in `setup.json`.

The compiled shaders are kept in `shader-cache/` in the engine's data folder
(`%LocalAppData%/SolciteEngine` on Windows, `~/.local/share/SolciteEngine` on Linux). Games use the same cache.
You can delete it at any time. Start the editor with `--setup` to run the setup again.

## Create a project

The launcher has three tabs: **Projects**, **New project** and **Join project**.
In **New project**, pick **Game**, give a name and a location, and create it.

![The "New project" tab](images/new-project-tab.png)

Tick **Version Control** to also push the new project to a private GitHub repository, with Git LFS. It needs git, Git
LFS and the GitHub CLI: see [Version control](Tools.md#version-control-git).

A project is a folder named `Project-<name>`:

```
Project-MyGame/
  infos.json            marks the folder as a project
  S_Assets/             Models/ Textures/ Sounds/ Skybox/ Prefabs/
  S_Scene/
    scenes.json         the order of the scenes and the game UI
    S_Shared/S_Scripts/ scripts of no scene in particular
    S_Main/             one folder per scene: S_Actor/, S_Objects/, S_Scripts/
  S_Engine/
    Shaders/            your shaders
    BuildSource/        what Save builds: your game as a small C# project (not in git)
  S_Project_Settings/   editor, version control and build settings
  backups/              your scenes as they were before the last Saves
  cache/                asset index and thumbnail; safe to delete
```

The scenes are **encrypted**. Keep a copy of the project's key: see [The project key](Scenes-and-Saves.md#the-project-key).

## Asset identity files

The editor puts a `<file>.reference` file next to every asset (for example `tree.glb.reference`).
It holds a stable ID. If you move or rename an asset, move its `.reference` file with it.
These files are not shipped with your game.

## Save

**Save** (Ctrl+S) writes your scenes into `S_Scene/`, as [scene files](Scenes-and-Saves.md#scene-files). When you open the project again, the editor shows the
map as you left it.

Next: [Your first game](Your-First-Game.md).
