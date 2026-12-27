# Troubleshooting

## The editor does not start

- You need OpenGL 4.1 or newer. Update your graphics driver.
- You need the .NET 8 runtime.
- On Linux, the setup screen tells you which native library is missing (for Assimp, the package is `libassimp5`).
- Run `SolciteEngine --setup` to check again.

## Strange pictures after a driver change

Delete the `shader-cache/` folder in the engine's data folder (see [Getting started](Getting-Started.md#first-launch)).

## My script does nothing

- Scripts only run while **playing**.
- Is it added to an object? Check the Inspector.
- Open the **Console**: a script that throws is switched off and the error is there.
- Compile errors show when you save the script or press **Save**.

## My script does not compile

- The file must contain a `public class` that inherits `Script`.
- Some classes need a line at the top: `using SolciteEngine.Utils;` (for `Primitives`) or
  `using SolciteEngine.Effects;` (for effect classes).
- In an old project without it, add `using SolciteEngine.Player.Data;` for saves.

## "The saved levels could not be opened"

Your levels are still on disk, and Save is off so that they stay there. The message says which file or script is the
problem. See [Scene files](Scenes-and-Saves.md#scene-files).

## WASD moves the camera instead of my player

Set `Game.FreeCamera = false`, or add a game camera.

## I fall through things, or bump into nothing

- Check **Collision** in the Inspector.
- Is **Use your collisions** ticked in the gear menu? Then only your own shapes are solid.
- Fast objects: tick `FastMoving` on the Rigidbody.

## A model is tiny or huge

The editor scales by 0.01 a model that looks like it is in centimetres (larger than 40 units). Fix it with **R**.

## No bounced light

Tick **SAAIL** in the Volume. See [Lighting](Lighting.md) for pale patches.

## The game is slow

Press **F2** to see where the time goes. Lower the SAAIL quality, keep light ranges short, and read
[Performance](Performance.md).

## Lines about OpenGL 4.3

Some features are greyed out on OpenGL 4.1 (always on macOS): ASAIL, SAAIL's Detail, geometry streaming,
texture compression. Start with `--gl41` to see what players with 4.1 get.

## The first Save takes very long

Large textures are compressed the first time. The editor does not respond meanwhile; the log counts them.

## Version control does not work

You need `git` on your PATH, signed in to your remote. Press **Save** before committing.

## The build fails

- Installed editor: the first build for a platform needs the internet, to download its player.
- Editor started from the source code: check you have the .NET 8 SDK, and, for Native AOT, the C++ build tools.
