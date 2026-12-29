# Editor tour

![The whole editor, with the panels numbered](images/editor-tour.png)

1 toolbar, 2 Hierarchy, 3 view, 4 Inspector, 5 Project panel.

## The layout

- **Toolbar** (top): tools, Play/Stop, Save, Build and more.
- **Hierarchy** and **UI** tabs (left): everything in the scene, and the game's interface.
- **Inspector** and **Render** tabs (right): settings of what you selected, and drawing settings.
- **Project**, **Console** and **API** (bottom): your files, the log, and the script reference.

Drag the thin bars between panels to resize them.

## The workflow

Build the map, press **Play** to try it, press **Stop** (the scene comes back as it was), press **Save**.

To run the saved game outside the editor:

```bash
dotnet run --project Project-MyGame/S_Engine/BuildSource
```

Save also compiles your scripts and tells you about errors.

## Moving around

| Key / mouse | Action |
|---|---|
| Hold right mouse + **WASD** | fly |
| **Q** / **E** (or Ctrl / Space), while holding right mouse | down / up |
| **Shift** | faster |
| Scroll | zoom |
| Left click | select |
| **F** or double-click in the Hierarchy | focus on the selection |
| **F2** | show or hide the debug window (in a built game: Debug builds only) |
| **F3** | the [Solcite debug overlay](Performance.md#solcite-debug-f3): compact, full, off; **Shift+F3** copies it (same) |
| **F5** | reload shaders (same) |
| **Esc** | deselect (in a game it does not quit: scripts can use it, for a pause menu for example) |

## Tools

**Q** select, **W** move, **E** rotate, **R** scale, **T** terrain.

- Drag an object itself to slide it on the ground. **Shift**+drag moves it up and down.
- Arrows move along one axis, rings rotate, cube handles scale.
- The toolbar switches **World** / **Local** axes and turns on **Snap** (grid). Set the steps in the gear menu.

## Selecting and editing

Pick anything in the Hierarchy: objects, lights, water, sounds, the scene's **Volume** (post-processing) and
**Environment** (sun, sky, rain, fog). The Inspector edits whatever is selected.

| Key | Action |
|---|---|
| **Del** | delete |
| **Ctrl+D** | duplicate |
| **Ctrl+Z** / **Ctrl+Y** or **Ctrl+Shift+Z** | undo / redo |
| **Ctrl+S** | save |

On macOS, **Cmd** works like Ctrl.

## Adding things

- The **+** button of the Hierarchy: shapes, lights, probes, water, puddle, decal, terrain, physics objects,
  player, camera, sound.
- Drag a tile from the **Project** panel into the view.
- Drop files from your file manager onto the window: models (`.fbx .gltf .glb .obj .dae`), sounds
  (`.wav .ogg .mp3`) and [packages](Objects-and-Assets.md#packages).

## Parents and attachments

In the Hierarchy, drag an object onto another to make it a child. It then moves, turns and scales with it.
Lights and sounds can be attached the same way. Drop it on **Drop here: back to the scene** to undo.

In code: `child.SetParent(parent)`, `light.AttachTo(obj)`, `sound.AttachTo(obj)`.

## Player and camera

**+ > Gameplay > Player (capsule)** adds a capsule tagged `Player` that walks, plus a camera that follows it.
**Camera** adds only a camera. Pick its **Mode** in the Inspector: ThirdPerson, FirstPerson, TopDown or Fixed.

While playing you look through the game camera. **Free view** flies around; **Player view** goes back.

## The Project panel

All your files are in one tree under **Assets**: models, textures, sounds, prefabs, scripts and shaders, in any folder you like.

- **Right-click** an empty spot (or press **+**) to create a folder, a C# or C script, or a shader.
- **Right-click** a file or a folder to rename or delete it. Deleted files go to `backups/Trash` in the project.
- **Drag** a file or a folder onto another folder to move it. Scenes keep finding what you moved.
- **Drop files** from your computer onto the panel to add them to the open folder.
- Renaming a script, a shader or a prefab updates the objects that use it and saves the scenes.
- A path written by hand in your own code (`"Assets/Sounds/..."`) is not rewritten: change it after moving the file.

## The code editor

Double-click a script or a shader in the Project panel to open it in a tab next to **Scene**.
Errors are underlined after you save the file.

| Key | Action |
|---|---|
| **Ctrl+S** | save the file (Play and Save also write changed files) |
| **Ctrl+Z** / **Ctrl+Y** | undo / redo |
| **Tab** / **Shift+Tab** | indent / outdent |
| **Ctrl+/** (**Ctrl+:** on AZERTY) | comment lines |
| **Ctrl+C X V A** | copy, cut, paste, select all |
| **Ctrl+Space** | ask for suggestions |
| **Tab**, **Enter** or click | take a suggestion |
| **Esc** | close suggestions, then leave the text |

A saved script is recompiled and swapped onto every object (you can turn this off in the gear menu).
A saved shader reloads by itself.

## Using your own code editor

Press **External**, or untick **Built-in code editor** in the gear menu. The default is Visual Studio Code
(the `code` command must be on your PATH). You can name another one in the gear menu: `rider`, `notepad`,
or `default`. These settings are stored in the project's `cache/editor.settings.json`.

## Undo: what counts

One finished action is one step (a drag, a click, a brush stroke, a text field you leave). Each scene keeps its
last 100 steps. The game UI has its own history, used while the **UI** tab is in front.

Undo does **not** cover:

- creating, deleting, renaming or reordering scenes;
- files (prefabs, scripts, imported assets, what Save writes);
- anything done while playing or during a live collaboration session;
- objects destroyed by a script with `Destroy()`.

## What Save keeps

Save writes every object, light, water, sound, terrain, the sky, the Volume of each scene and the UI, including
objects made by code. It does **not** keep C# callbacks you set in code (`OnUpdate`, `OnKeyDown`...).
Models and textures from outside the project are copied into it.
