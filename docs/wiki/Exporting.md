# Exporting your game

## The Build window

Press **Build** (next to Save) and confirm. The project is saved, the editor closes and the build window opens in its
place, with every setting of the build. They are kept in `build.json` in the project (commit that file), and Save uses
them too.

![The Build window](images/build.png)

| Setting | Choices |
|---|---|
| Build type | `Deploy` (for players, default): no debug keys; `Debug` (for testing): keeps **F2**, **F5** and **F6**, line numbers in errors, `#if DEBUG` in scripts |
| Optimize the code | on for Deploy and off for Debug, unless you choose otherwise. Off builds quicker and runs slower |
| Compilation type (from the source code only) | `ReadyToRun` (one trimmed exe, default); `Native AOT` (machine code, needs C++ build tools); `Standard` (plain .NET, the player needs the .NET 8 runtime) |
| Assets | `Loose files` (default); `Compressed pack, fast` or `smallest` (one `Assets.pak`) |
| Executable name | also the title of the game's window; empty keeps `GeneratedGame`, with the project's name as the title |
| Icon | a png, jpg or ico, used for the Windows exe and the game window |
| Splash screen | the engine's, your own picture, or none |

With a pack, the game unpacks files into a cache on the player's machine as they are needed.

## Build it

Press **Build game**. It compiles and publishes into `builds/<name>-<platform>/` (`-debug` is added for a Debug build) for Windows x64, Linux x64,
macOS Apple silicon or macOS Intel. The **Output** tab shows what the build prints.

When it is finished, the editor opens again with a button to the game's folder. If the build fails or you cancel it, the
build window stays open: change a setting and try again, or press **Back to the editor**.

### From the installed editor

There is nothing else to install. The editor puts your game into a ready-made player: the engine without the editor,
and the .NET runtime. The game runs without .NET on the player's machine.

- It builds for **Windows x64** and **Linux x64**, from either system. macOS needs the engine's source code.
- The first build for a platform downloads its player (about 50 MB) into the editor's `Player/` folder. After that,
  building works offline. A new version of the editor downloads its own.
- The compilation type is not used: your scripts are compiled by .NET when the game starts, the engine already is.
- A Linux game built on Windows must be made executable before it is started: `chmod +x MyGame`.

### From the engine's source code

An editor started from the source code builds with the **.NET 8 SDK** and the compilation type you chose.
`ReadyToRun` and `Native AOT` only build for the system you are on. `Standard` builds for any platform.

From the command line (exit code 0 = built, 1 = failed):

```bash
dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --build-game
```

The installed editor takes the same options: `SolciteEngine --project Project-MyGame --build-game`.

### The game's log on Windows

A finished game opens no terminal. To read its log, start it from one and send the output to a file:
`MyGame.exe > log.txt`.

## By hand

This needs the .NET 8 SDK and the engine's source code.

```bash
dotnet run --project Project-MyGame/generated-game
```

```bash
dotnet publish Project-MyGame/generated-game -c Release -r win-x64
```

Without `-r` the build targets your machine only.

## What the player gets

The game code, the engine (without the editor or the compiler), shaders, fonts, your assets and the native
libraries (OpenGL/GLFW, SDL3, OpenAL, Skia, Assimp) of one platform. Give players the whole output folder.

Sound works on all three systems with nothing to install: winmm on Windows, PipeWire, PulseAudio or ALSA on Linux,
Core Audio on macOS.
