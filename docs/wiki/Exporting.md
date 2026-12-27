# Exporting your game

## The Build window

Press **Build** (next to Save). Its settings are kept in `build.json` in the project (commit that file) and applied
by **Save**.

![The Build window](images/build.png)

| Setting | Choices |
|---|---|
| Compilation type | `ReadyToRun` (one trimmed exe, default); `Native AOT` (machine code, needs C++ build tools); `Standard` (plain .NET, the player needs the .NET 8 runtime) |
| Assets | `Loose files` (default); `Compressed pack, fast` or `smallest` (one `Assets.pak`) |
| Executable name | empty keeps `GeneratedGame` |
| Icon | a png, jpg or ico, used for the Windows exe and the game window |
| Splash screen | the engine's, your own picture, or none |

With a pack, the game unpacks files into a cache on the player's machine as they are needed.

## Build it

Press **Build game**. It compiles and publishes into `builds/<name>-<platform>/` for Windows x64, Linux x64,
macOS Apple silicon or macOS Intel. **Cancel** stops it and **Open folder** shows the result.

You need the **.NET 8 SDK** and the **engine's source code**. `ReadyToRun` and `Native AOT` only build for the
system you are on. `Standard` builds for any platform.

From the command line (exit code 0 = built, 1 = failed):

```bash
dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --build-game
```

## By hand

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
