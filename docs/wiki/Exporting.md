# Exporting your game

## The Build window

Press **Build** (next to Save) and confirm. The project is saved, the editor closes and the build window opens in its
place, with every setting of the build. They are kept in `S_Project_Settings/S_Other/other.json` in the project (commit that file), and Save uses
them too.

![The Build window](images/build.png)

| Setting | Choices |
|---|---|
| Build type | `Deploy` (for players, default): no debug keys; `Debug` (for testing): keeps **F2**, **F3**, **F5** and **F6**, line numbers in errors, `#if DEBUG` in scripts |
| Optimize the code | on for Deploy and off for Debug, unless you choose otherwise. Off builds quicker and runs slower |
| Compilation type (from the source code only) | `ReadyToRun` (one trimmed exe, default); `Native AOT` (machine code, needs C++ build tools); `Standard` (plain .NET, the player needs the .NET 8 runtime) |
| Assets | `Loose files` (default); `Compressed pack, fast` or `smallest` (one `Assets.pak`) |
| Executable name | also the title of the game's window; empty keeps `GeneratedGame`, with the project's name as the title |
| Icon | a png, jpg or ico, used for the Windows exe and the game window |
| Display | full screen or window, resolution, VSync: how the game starts |
| Splash screen | the engine's, your own picture, or none |

With a pack, the game unpacks files into a cache on the player's machine as they are needed.

## Build it

Press **Build game**. It compiles and publishes into `builds/<name>-<platform>/` (`-debug` is added for a Debug build) for Windows x64, Linux x64,
macOS Apple silicon or macOS Intel. The **Output** tab shows what the build prints.

When it is finished, the editor opens again with a button to the game's folder. If the build fails or you cancel it, the
build window stays open: change a setting and try again, or press **Back to the editor**.

### From the installed editor

For `ReadyToRun` there is nothing else to install. The editor puts your game into a ready-made player: the engine without the editor,
and the .NET runtime. The game runs without .NET on the player's machine.

- It builds for **Windows x64** and **Linux x64**, from either system. macOS needs the engine's source code.
- The first build for a platform downloads its player (about 50 MB) into the editor's `Player/` folder. After that,
  building works offline. A new version of the editor downloads its own.
- With `ReadyToRun` the player's engine is already compiled, and .NET compiles your scripts when the game starts.
  `Standard` needs the engine's source code, and **Build game** says so.
- A Linux game built on Windows must be made executable before it is started: `chmod +x MyGame`.

#### Native AOT from the installed editor

Choose `Native AOT` and press **Build game**. The editor downloads the source code of its own version into a temporary
folder, compiles the engine and your game to machine code, then deletes everything it downloaded. Nothing is installed.

- **Install once, by hand:** the C++ build tools. On Windows, "Build Tools for Visual Studio" with **Desktop development
  with C++** (several GB). On Linux, `clang` and `zlib1g-dev`. Without them the build says so before downloading anything.
- **Downloaded for each build:** the engine's source code (about 40 MB), the compiler's packages (several hundred MB),
  and the .NET 8 SDK (about 200 MB) only if the computer has none.
- It takes several minutes, needs the internet, and only builds for the system you are on.

### From the engine's source code

An editor started from the source code builds with the **.NET 8 SDK** and the compilation type you chose.
`ReadyToRun` and `Native AOT` only build for the system you are on. `Standard` builds for any platform.

From the command line (exit code 0 = built, 1 = failed):

```bash
dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --build-game
```

The installed editor takes the same options: `SolciteEngine --project Project-MyGame --build-game`.

### Solcite Crash Report

Every finished game keeps a log of each run, and writes a report when it crashes. The player then sees the **Solcite
Crash Report** window, with buttons to copy the report or open its folder: ask them to send it to you. Nothing is sent
automatically.

| System | Folder |
|---|---|
| Windows | `%LocalAppData%\SolciteEngine\Logs\<game>` |
| Linux, macOS | `~/.local/share/SolciteEngine/Logs/<game>` |

`<game>` is the name of the game's program. The report holds the error with its call stack, the engine version, the
system, the scene and the last lines of the log (which has what your scripts print with `Console.WriteLine`). Export
with the **Debug** build kind to get line numbers in your scripts' errors. The report may contain folder paths of the
player's computer.

A crash outside .NET (graphics driver, native library) shows no window: its report is written the next time the game
starts. A game you killed from the task manager is reported the same way.

### The game's log on Windows

A finished game opens no terminal. To read its log, start it from one and send the output to a file:
`MyGame.exe > log.txt`.

## By hand

This needs the .NET 8 SDK and the engine's source code.

```bash
dotnet run --project Project-MyGame/S_Engine/BuildSource
```

```bash
dotnet publish Project-MyGame/S_Engine/BuildSource -c Release -r win-x64
```

Without `-r` the build targets your machine only.

## What the player gets

The game code, the engine (without the editor or the compiler), shaders, fonts, your assets and the native
libraries (OpenGL/GLFW, SDL3, OpenAL Soft, Skia, Assimp) of one platform. Give players the whole output folder.
OpenAL Soft is under the LGPL: keep its library as a separate file and ship `THIRD-PARTY-NOTICES.txt` with the game.

Sound works on all three systems with nothing to install: OpenAL Soft, shipped with the game, mixes it, and it goes
out through winmm on Windows, PipeWire, PulseAudio or ALSA on Linux and Core Audio on macOS. On Linux this needs
glibc 2.34 or newer (Ubuntu 22.04, Debian 12, Fedora 35); on an older one the game runs without sound.
