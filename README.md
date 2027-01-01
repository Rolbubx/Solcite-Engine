<div align="center">

# SolciteEngine

**A 3D game engine and map editor for C#, built on .NET 8 and OpenGL.**

Sculpt a world, script it, press Play and ship it.

### Lit in real time by [SAAIL](#saail) and [ASAIL](#asail), light that bounces with nothing to bake

### Optimized by [SAOS](#saos), heavy meshes at the detail you can see

### Textured by [SATS](#sats), a quarter of the video memory

[![CI](https://github.com/Rolbubx/Solcite-Engine/actions/workflows/ci.yml/badge.svg)](https://github.com/Rolbubx/Solcite-Engine/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Rolbubx/Solcite-Engine)](https://github.com/Rolbubx/Solcite-Engine/releases/latest)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%7C%20macOS-informational)

[![A sailboat gliding past a lighthouse at sunset, made with SolciteEngine](docs/hero.jpg)](https://github.com/Rolbubx/Solcite-Engine/releases/latest)

**[Hub for Windows](https://github.com/Rolbubx/Solcite-Engine/releases/latest/download/SolciteHub-win-x64.zip)** ·
**[Hub for Linux](https://github.com/Rolbubx/Solcite-Engine/releases/latest/download/SolciteHub-linux-x64.zip)** ·
**[Solcite Hub](#solcite-hub)** ·
**[Documentation](docs/wiki/Home.md)**

</div>

<div align="center">

# SAAIL

### Solcite Adaptive Approximate Indirect Lighting

**Open a window and the whole room lights up.**

Real-time bounced light, all around the camera, down to where things touch.

**One checkbox · Nothing to bake · No box to place**

[![A modern villa with a pool at sunset, warm light filling its open rooms](docs/villa.jpg)](Screenshots/villa-saail.png)

<sub>A villa at sunset with SAAIL. Everything in it is made in code.</sub>

### See the difference

| Without | SAAIL | ASAIL |
|:---:|:---:|:---:|
| ![A room with sun on the floor and flat, blue shadows](Screenshots/room-without.png) | ![The same room, filled with warm light bouncing off the floor](Screenshots/room-saail.png) | ![The same room with ASAIL: smoother light and more exact shading](Screenshots/room-asail.png) |

<sub>Same room, same sun, no lamps. Straight from the engine, with SSAO, SSGI and the other lighting effects off, and Distance at 60 m.</sub>

</div>

The classic way is to light a scene, bake it, wait, move one wall and bake again. Here you tick **SAAIL** in the scene's Volume and
keep working: the light is simply there, and it follows everything you do.

### What it feels like

- **Rooms light themselves.** Sun through a window hits the floor, bounces to the ceiling and fills the room. No fake lamps
  to hide in the corners.
- **Colours rub off.** A red wall warms the floor next to it. Light picks up the colour of everything it touches, bounce
  after bounce, from the sun, the sky, lamps and glowing surfaces.
- **Objects sit in the world.** It gets dark under a table, and a glowing box lights the ground it stands on. That is real
  indirect light, not a darkening painted on top.
- **Change anything, live.** Knock down a wall, open a roof, drag the sun to sunset: the light adapts over the next frames,
  and stays steady when nothing moves.
- **It goes where you go.** The light follows the camera and reaches from 20 to 1000 m, finest close to you. Objects,
  animated models, terrain, grass and water all receive it.

### Make it yours

| Setting | What it changes |
|---|---|
| **Mode** | Standard, or Advanced for [ASAIL](#asail). |
| **Quality** | Low, Medium or High: more probes and more rays, for about 1, 2 or 4 ms of probe work per frame. |
| **Distance** | How far it reaches. Shorter also means finer light. |
| **Intensity** | How bright the indirect light is. |
| **Detail** | The light and shade where things touch, on or off. |

It is off by default. From a script, it is one line:

```csharp
Game.Saail.Enabled = true;
```

Settings are saved with the scene and work with undo, live collaboration, exported games and MCP.

<details>
<summary><b>How it works</b></summary>

1. **Probes around the camera.** Three nested grids of probes gather the light, each 4 times as wide as the last and blended
   where they meet. Probes stay put in the world, so moving the camera only computes the new ones.
2. **Rays through a distance field.** The engine measures how far every point is from the closest surface, so rays cross the
   scene in a few large steps. It is built in the background from your meshes and terrain, cached on disk and
   shipped with your game.
3. **A cache of the light.** The light leaving each surface is kept, even behind the camera, and separately for each
   direction: a wall lit from outside stays dark inside.
4. **Short rays from the screen.** They add the detail that is too fine for probes, where things touch.
5. **A time budget.** New and near probes go first, and less work is done while nothing changes.

Four debug views show the indirect light alone, the probes, the distance field and the lighting cache. Steps 2 to 4 need
OpenGL 4.3; on 4.1 the probes take small pictures of the scene instead, and follow changes more slowly.

</details>

<sub>See the [wiki](docs/wiki/Lighting.md).</sub>

<div align="center">

# ASAIL

### Advanced Solcite Approximate Indirect Lighting

**Rays through the real triangles of your scene. No ray tracing hardware.**

**40 % less error than SAAIL · As bright as the reference · Only OpenGL 4.3**

<sub>Measured on the indirect light of a sunlit test room, against a path traced reference.</sub>

[![A wood-panelled library lit by one tall window with ASAIL: the sun on the red carpet warms the walls and ceiling](docs/library-asail.jpg)](Screenshots/library-asail.png)

<sub>A library lit by its window, with ASAIL. Below, the same picture without indirect light, then with SAAIL.</sub>

| Without | SAAIL |
|:---:|:---:|
| [![The library without indirect light: pale walls and white objects that ignore the red carpet](docs/library-without.jpg)](Screenshots/library-without.png) | [![The library with SAAIL: red light from the carpet on the walls and ceiling](docs/library-saail.jpg)](Screenshots/library-saail.png) |

<sub>Models and textures from [Poly Haven](https://polyhaven.com) (CC0). The haze is turned down with a small change to the
engine: see the [credits](Screenshots/CREDITS.md).</sub>

</div>

ASAIL is SAAIL's advanced mode, for when you want the light to be *right*. Rays leave the points on screen and travel through
your actual geometry, as far as they go, until they hit something. All of it runs in compute shaders.

- **Light lands where it should.** Sun falling between slats *behind the camera* still lights the wall in front of you, from
  the exact spot it hits, in the colours and textures it hits.
- **Shadows with a true shape.** Soft shadows from the sky and from bounced light follow the real outline of things, and thin
  walls hold the light back.
- **Every bump counts.** Normal maps catch the indirect light too, so bricks and fabric keep their relief in the shade.
- **It keeps to its budget.** ASAIL measures what its rays cost on *your* GPU and sends fewer when they take too long.

### Which one should I use?

| | SAAIL | ASAIL |
|---|---|---|
| **Best for** | Games that must run on many GPUs, large outdoor worlds | Interiors, close-ups, renders, stronger GPUs |
| **Rays meet** | A distance field, slightly rounded | The real triangles |
| **Time per frame** | About 1, 2 or 4 ms for the probes, plus Detail | Up to about 2.5, 5 or 10 ms for the rays, on top of the probes |
| **Runs on** | OpenGL 4.1, best on 4.3 | OpenGL 4.3 |

Start with SAAIL. To switch, set **Mode** to **Advanced**, or:

```csharp
Game.Saail.Mode = SaailMode.Advanced;
```

<sub>Water, grass and transparent objects keep SAAIL's light. [How it works and its limits](docs/wiki/Lighting.md#how-asail-works).</sub>

<div align="center">

# SAOS

### Solcite Advanced Optimization System

**Drop in the heavy mesh. Pay for the detail you can see.**

</div>

SAOS cuts static meshes of 50,000 triangles or more into small clusters, and each picks its own level of detail: fine under
your nose, coarse at the far end of the same mesh, without cracks.

- **The GPU does the sorting.** The CPU does a few operations per copy, whatever the mesh's size, and copies of one
  mesh are drawn in one call.
- **What you can't see isn't drawn.** Clusters hidden behind something else, or facing away from the camera, are skipped.
- **Far away gets really cheap.** Neighbouring clusters are grouped and simplified together, level after level.
- **Tiny triangles skip the hardware rasterizer.** Triangles a few pixels large are drawn by compute shaders, the idea
  behind Nanite, and lit once per pixel by the same shader as everything else.
- **Leaves behind leaves aren't lit.** When foliage, fences and the like cover much of the view, a depth prepass starts by
  itself, and only the surface that shows at each pixel is lit.
- **Geometry streaming.** Video memory holds the detail the views need, loaded as the camera moves. What is still on its way
  shows coarser, never as a hole.
- **Wait once, not every time.** For a test mesh of a million triangles, the levels took about 9 s to build and 0.1 s to
  load again. They are kept on disk and shipped with your game.

<sub>See the [wiki](docs/wiki/Performance.md).</sub>

<div align="center">

# SATS

### Solcite Advanced Texture System

**The same textures, in about a quarter of the video memory.**

</div>

There is nothing to set up. Import your textures, and SATS compresses them into formats the GPU reads directly.

- **You never wait for it.** A texture appears at once, is encoded in the background, then swapped in.
- **The right format for each texture.** BC7 for colour and data maps, BC5 for normal maps.
- **Sharp where it matters.** Mipmaps are filtered in linear light, and surfaces seen at an angle stay crisp.
- **Encoded once.** The result is kept on disk, and Save finishes the textures of the scenes' materials and ships them with the game.

<sub>Needs OpenGL 4.3. See the [wiki](docs/wiki/Performance.md).</sub>

## What's new

| Feature | Description |
|---|---|
| [Solcite debug](docs/wiki/Performance.md#solcite-debug-f3) | **F3** shows the scene, its actors, post effects, memory, scripts and their time, triangles, a frame graph and the last errors; **Shift+F3** copies it all. Editor and Debug builds only. |
| [Scene files](docs/wiki/Scenes-and-Saves.md#scene-files) | One encrypted file per object, so two people working on different objects don't get in each other's way in git. Keep a copy of the [project key](docs/wiki/Scenes-and-Saves.md#the-project-key): without it the scenes can't be read. |
| [Version control](docs/wiki/Tools.md#a-new-project-on-github) | Tick **Version Control** on a new project and it is pushed to a private GitHub repository, with Git LFS. |
| [Build window](docs/wiki/Exporting.md#the-build-window) | **Build** opens a window with every setting: Deploy (no debug keys) or Debug, assets packed or loose, name, icon and splash screen. |
| [Solcite Crash Report](docs/wiki/Exporting.md#solcite-crash-report) | A finished game that crashes writes a report the player can copy and send you. Nothing is sent automatically. |
| [Sound](docs/wiki/Scripting.md#sound) | Mixed by OpenAL Soft: volume groups, sound variations, streamed music, Doppler, muffling behind walls, room, cave and underwater zones, binaural 3D for headphones. |
| [Input actions](docs/wiki/Input.md) | `Game.Input("Jump")` works on any key or button you choose in the Input window, with a ready-made menu where players rebind them. |
| [Controllers](#controllers) | Xbox, PlayStation, Switch and other gamepads, up to 4 players, menus included. |
| [Rumble](#controllers) | Xbox and other controllers with motors now shake from your scripts, not only the DualSense. |
| [Adaptive triggers](#dualsense-adaptive-triggers) | A DualSense's triggers resist, click or shake as your scripts say. |
| [SAAIL](docs/wiki/Lighting.md) | Real-time bounced light everywhere around the camera, down to where things touch: one checkbox, nothing to bake or place. [More above](#saail). |
| [ASAIL](docs/wiki/Lighting.md#how-asail-works) | SAAIL's advanced mode: rays through the real triangles of the scene, without ray tracing hardware. [More above](#asail). |
| [SATS](docs/wiki/Performance.md) | Textures compressed to BC7 and BC5 in the background, kept on disk and shipped with exported games. [More above](#sats). |
| [Light tree](docs/wiki/Lights-and-Shadows.md#many-lights) | Scenes with a thousand small lamps: each pixel only pays for the lights that reach it, not for all those in the scene. |
| [SMLS](docs/wiki/Lights-and-Shadows.md#lamp-shadows-smls) | Shadows for many spot and point lights: kept while nothing moves, sharper for the lights close to you. |
| [SAOS](docs/wiki/Performance.md) | A software rasterizer for tiny triangles, geometry streaming, GPU cluster selection, cluster occlusion and levels of detail kept on disk for heavy meshes. [More above](#saos). |
| [Irradiance volumes](docs/wiki/Lights-and-Shadows.md#irradiance-volumes) | Real-time bounced light from a grid of probes, with less light leaking through walls and little work while nothing changes. |
| [Cascaded sun shadows](docs/wiki/Lights-and-Shadows.md#the-sun) | Four shadow maps follow the camera: sharp nearby, still there far away. |
| [GPU instancing](docs/wiki/Performance.md) | Opaque objects sharing geometry and material are drawn in one call, shadows included. |
| [Automatic mesh LODs](docs/wiki/Performance.md) | Imported models get simpler versions generated at load time, including a dedicated method for leaves. |
| [Dynamic foliage](docs/wiki/Landscape.md#swaying-trees) | Rigged trees and plants sway in the scene's wind. |
| [Cluster level of detail](docs/wiki/Performance.md) | Static meshes of 50,000 triangles or more pick their detail per cluster, without cracks. |
| [LUT colour grading](docs/wiki/Effects-and-Shaders.md#colour-grading-with-luts) | Apply `.cube` or strip-image lookup tables, with three samples included. |
| AgX tone mapping | A new tone mapping operator next to ACES and Reinhard. |
| [Undo and redo](docs/wiki/Editor-Tour.md#undo-what-counts) | Available throughout the map editor. |

Features merged recently may reach the downloadable release slightly after the source.

## Highlights

<div align="center">

| SAAIL | ASAIL |
|:---:|:---:|
| [![A stream through a misty fir forest in the rain, with a lantern glowing on a mossy stump, lit by SAAIL](docs/forest-saail.jpg)](Screenshots/forest-saail.png) | [![The same forest lit by ASAIL](docs/forest-asail.jpg)](Screenshots/forest-asail.png) |

<sub>Rain, fog, water and foliage. The scene had too many triangles for all of them to be in ASAIL's rays here, so it does not
show all that ASAIL can do. Models and textures from [Poly Haven](https://polyhaven.com) (CC0),
[adapted](Screenshots/CREDITS.md). Click a picture to see it in full quality.</sub>

</div>

- **[SAAIL](#saail) indirect lighting.** Light bounces through the scene in real time, with nothing to bake.
- **[ASAIL](#asail), its advanced mode.** Rays through the scene's real triangles, without ray tracing hardware.
- **[SAOS](#saos) optimization.** Heavy meshes are drawn at the detail you can see, with the work done on the GPU.
- **[SATS](#sats) textures.** Compressed automatically, to fit far more in video memory.
- **High-quality rendering by default.** Physically based materials and sky, volumetric clouds, FFT ocean, screen-space
  global illumination and reflections, and a full post-processing stack.
- **A complete editor.** Gizmos, undo and redo, terrain sculpting, prefabs, multiple scenes, a UI designer and live C#
  compilation.
- **Scales to dense scenes.** Automatic levels of detail, cluster-based detail for large meshes, instancing and
  occlusion culling.
- **[Controllers](#controllers).** Gamepads work out of the box, with DualSense adaptive triggers.
- **Real-time collaboration.** Several people can edit the same scene at once.
- **Video rendering.** Animate in code, press **Render** and get an `.mp4` (requires ffmpeg).
- **Lean builds.** A shipped game contains the runtime it needs, never the editor. Native AOT is supported.

## Features

| Area | Included |
|---|---|
| **Rendering** | PBR materials, image-based lighting, reflection probes, real-time indirect light (SAAIL, ASAIL, irradiance volumes), cascaded, spot and contact shadows, water with buoyancy, wakes and an underwater view, puddles, rain, particles, grass, volumetric fog and clouds, decals |
| **Performance** | Mesh LODs, cluster LOD (SAOS), texture compression (SATS), instancing, frustum and Hi-Z occlusion culling, shader cache |
| **Post-processing** | TAA, SSAO, SSGI, SSR, bloom, depth of field, motion blur, sun shafts, lens flare, ACES / AgX / Reinhard tone mapping, colour grading and LUTs, custom screen shaders |
| **Input** | Keyboard, mouse, gamepads (Xbox, PlayStation, Switch and others), rumble, DualSense adaptive triggers |
| **Physics** | BepuPhysics rigid bodies, joints, triggers, raycasts, mesh collision that follows animations |
| **Animation** | GPU skinning, cross-fades, walk-to-run blending, upper-body layers, blend shapes, root motion, inverse kinematics, animation events, wind-driven foliage |
| **AI navigation** | Navmesh baking, A* pathfinding, `NavMeshAgent` |
| **Assets** | FBX, glTF/GLB, OBJ, DAE, PNG, JPG, WAV, MP3, OGG, shareable packages (particles included) |
| **Game systems** | C# scripting, HUDs and menus, positional audio, save data |
| **Debugging** | [Solcite debug overlay](docs/wiki/Performance.md#solcite-debug-f3) (F3), debug window (F2), debug views (F6), [crash reports](docs/wiki/Exporting.md#solcite-crash-report) in finished games |
| **Projects** | [Encrypted scene files](docs/wiki/Scenes-and-Saves.md#scene-files), one per object, and [version control](docs/wiki/Tools.md#version-control-git) with git |

## Solcite Hub

**Your projects and your editor versions, in one window.**

**[Windows](https://github.com/Rolbubx/Solcite-Engine/releases/latest/download/SolciteHub-win-x64.zip)** ·
**[Linux](https://github.com/Rolbubx/Solcite-Engine/releases/latest/download/SolciteHub-linux-x64.zip)**

Unzip it where you want to keep it and run `SolciteHub`. The first start adds a **Solcite Hub** shortcut with its logo
(Start menu and desktop on Windows, applications menu on Linux).

- **Projects:** each with a picture of its last view, its name, folder, type (Game or Animation), engine version and when you
  last opened it. Create one, add an existing folder or drop it on the window, and open it with the version you choose.
  Tick [Version Control](docs/wiki/Tools.md#a-new-project-on-github) to push a new project to a private GitHub repository.
- **Join project:** work live in a project someone is hosting, with their Project ID and passkey, plus their IP address if you
  are not on the same network. See [Working together](docs/wiki/Tools.md#working-together).
- **Installs:** download editor versions from the releases, keep several side by side, pick a default and uninstall the ones
  you no longer want. Only stable versions are in sight: betas, alphas and release candidates are folded under **Beta versions** and the like, and
  **Update** never installs one. A release is one when it is ticked *pre-release* on GitHub, or tagged like `v0.2.0-beta.1`. When a newer release is out, **Update** installs it in place of your newest version. Editors you installed with the MSI or the downloader are found too.
- **Updates:** the Hub checks at each start. **Update all** (bottom left) installs the newer Hub and editor in one click.
  Tick **Update automatically** and it does so on its own at start: you then agree that the license may change and that each
  automatic update accepts the new one (the Hub says when it did change). An editor you have open is left alone: it is shown
  as **SolciteOld** and deleted once closed.
- **What's new:** a banner shows the news of [Hub-What-New.md](Hub-What-New.md), read from the main branch.
- **Get:** opens a window for that version, with what is new in it, its exact size, its requirements and its license. Once
  you accept the license, choose **Install** or **Build from source**.
- **Build from source:** or let the Hub download the source code of a version and compile it on your computer. This also works
  for versions without a ready-made package for your system.
- **.NET included:** when .NET is missing (the runtime to open an editor, the SDK to compile one), the Hub offers to install it
  in its own folder, without administrator rights.
- **Package links:** a `solcite://add?repo=owner/name` link adds a package to the editor's *My packages*, once you confirm. It
  never installs it.

The Hub is a separate app and needs nothing else to start. A project gets its picture
once it has been saved or closed with editor 0.1.0.20 or newer.

## Getting started

### Install the editor

Install it from [Solcite Hub](#solcite-hub), which can also get .NET for you. The editor requires the .NET 8 runtime
or newer.

The releases show the Hub only. The editor's own files (zips, Windows installer, Linux downloader) are in the release of
the same version tagged `-hidden`, on the [releases page](https://github.com/Rolbubx/Solcite-Engine/releases).

### Build from source

Only needed to work on the engine or on macOS. To only compile an editor, use
"Get", then "Build from source", in [Solcite Hub](#solcite-hub). The installed editor
[builds finished games](docs/wiki/Exporting.md) for Windows and Linux by itself, Native AOT included
(with the C++ build tools installed).

```bash
git clone https://github.com/Rolbubx/Solcite-Engine.git
cd Solcite-Engine
dotnet run --project SolciteEngine -c Editor
```

Requirements: the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and OpenGL 4.1 (4.3 is
used where the driver has it). On Linux, also install `libglfw3` and `libassimp5`. Then create a project in the launcher.

## Scripting

Gameplay is written in plain C#:

```csharp
public class Beacon : Script
{
    public float DegreesPerSecond = 45f;   // editable in the Inspector

    public override void OnUpdate(float dt) => Self.RotateY(DegreesPerSecond * dt);
}
```

## Controllers

Plug in an Xbox, PlayStation, Switch or other gamepad, at any time: up to 4 players. It works right away with:

| What | Controls |
|---|---|
| **Player** | Left stick to walk, push it in or hold LT / L2 to run, A / Cross to jump |
| **Game camera** | Right stick to look, bumpers to zoom |
| **Free camera** | Sticks to move and look, triggers to go down and up |
| **Game menus** | D-pad to pick, A / Cross to confirm, B / Circle to leave |

In a script:

```csharp
var move = Game.Gamepad.LeftStick;                        // X right, Y up
if (Game.WasButtonPressed(GamepadButton.A)) Jump();       // A is PlayStation's Cross
var second = Game.GetGamepad(1);                          // the second player
```

`Game.Gamepad.Rumble(1f, 0.5f, 0.2f)` shakes it (heavy motor, light motor, seconds), if the controller has motors.

For a pad that is not recognised, put an SDL `gamecontrollerdb.txt` in your project's `Assets` folder.

### DualSense adaptive triggers

With a PS5 DualSense **plugged in by USB**, scripts change how L2 and R2 feel:

```csharp
var pad = Game.Gamepad;
pad.SetRightTriggerEffect(TriggerEffect.Weapon(0.3f, 0.6f, 1f));   // a gun's click
pad.SetLeftTriggerEffect(TriggerEffect.Resistance(0.2f, 0.5f));    // a brake
pad.Rumble(1f, 0.5f, 0.2f);                                        // heavy motor, light motor, seconds
pad.SetRightTriggerEffect(TriggerEffect.Off);                      // free again
```

There is also `TriggerEffect.Vibration(start, force, frequency)`. The triggers are freed by themselves when the game stops or
loses focus. Other controllers ignore the trigger effects, but `Rumble` also works on Xbox and other controllers with
motors. See the [wiki](docs/wiki/Gamepads.md#dualsense-triggers).

## Current limitations

SolciteEngine is at an early stage (0.1):

- **Adaptive triggers on the DualSense over USB only**.
- **No mobile, web or console builds**, and OpenGL only (no Vulkan, DirectX or Metal).
- **No ready-made macOS download**: build from source.

macOS has limitations as it doesn't support OpenGL 4.3, thanks Apple !

## MCP server (experimental)

The editor includes an MCP server that lets an AI client control it. It can run any C# code on your computer, so every
request needs a secret token, and requests from web pages are refused. It is off unless you turn it on (the editor's MCP
button, or `--mcp`).

To connect Claude Code, open the editor's **MCP** menu, start the server, click **Copy command** and run that command in a
terminal. It contains your token, so don't share it. If you added the server before the token existed, run
`claude mcp remove solcite` first. Details are in the
[wiki](docs/wiki/Tools.md#ai-clients-mcp-server).

## Documentation

The [wiki](docs/wiki/Home.md) covers [projects](docs/wiki/Getting-Started.md#create-a-project), [scripting](docs/wiki/Scripting.md),
[building and shipping](docs/wiki/Exporting.md#the-build-window),
[collaboration](docs/wiki/Tools.md#working-together), [command line](docs/wiki/Tools.md#command-line) and more. To contribute, see [CONTRIBUTING.md](CONTRIBUTING.md).

<sub>Built on [OpenTK](https://opentk.net/), [Silk.NET.Assimp](https://github.com/dotnet/Silk.NET), [BepuPhysics](https://github.com/bepu/bepuphysics2), [SkiaSharp](https://github.com/mono/SkiaSharp), [SDL3](https://www.libsdl.org/) ([SDL3-CS](https://github.com/ppy/SDL3-CS)), [OpenAL Soft](https://openal-soft.org/), [StbImageSharp](https://github.com/StbSharp/StbImageSharp), [NLayer](https://github.com/naudio/NLayer), [NVorbis](https://github.com/NVorbis/NVorbis), [meshoptimizer](https://github.com/zeux/meshoptimizer), [BCnEncoder.NET](https://github.com/Nominom/BCnEncoder.NET) and Roslyn. Fonts Inter and JetBrains Mono keep their own [licenses](SolciteEngine/Assets/Fonts/).</sub>

## License

SolciteEngine is source-available, under the [SolciteEngine License](LICENSE):

- **SAAIL, ASAIL, SAOS and everything else marked Proprietary** ([list](PROPRIETARY.md)): use them inside SolciteEngine and ship
  them in your games, free or paid. You cannot copy them, change them or reuse them in another engine or project. You may only change SAAIL and ASAIL for your own
  game, to fix bugs or optimise them, without redistributing them.
- **The rest of the engine**: free to reuse, on MIT terms.
- **Your games** are yours.
- **Your contributions** stay yours, and what you create cannot be made Proprietary.

Third-party libraries and fonts keep their own licenses.
