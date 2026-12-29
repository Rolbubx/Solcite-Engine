# Scripting

## Your first script

A script is a C# class that inherits `Script`. Create it with a right-click in the **Project** panel > **C# script**, then add it to an object with
**Add script** in the Inspector.

```csharp
public class Spin : Script
{
    public float DegreesPerSecond = 45f;   // public values show in the Inspector
    public override void OnUpdate(float deltaTime) => Self.RotateY(DegreesPerSecond * deltaTime);
}
```

You can also add it from code:

```csharp
Self.AddScript(new Buoyancy { Density = 0.3f });
```

![A script's settings in the Inspector](images/script.png)

## Scripts in C

A file ending in `.c` is a script too: type `Door.c` in **New script**, then add it like any other. `solcite.h`
declares the API (the editor includes it for you).

```c
SOL_MIN_REQ_MEM(SOL_MB(1))             // the memory each object gets (at least 64 KB)

SOL_PARAMS(
    float speed = 45.0f;               // in the Inspector, saved with the scene
    int   count = 16;
    SOL_PRIV float timer = 0.0f;       // hidden, still one per object
)

typedef struct { float x, y, z; } Point;

void SOL_ON_LOAD(void)                 // once, like OnStart
{
    SOL_MEM_ALLOC(sizeof(Point) * count, 0, "points");
}

void SOL_ON_UPDATE(float dt)           // every frame
{
    Point* points = SOL_MEM_GET("points");
    timer += dt;
    sol_rotate_y(SOL_SELF, speed * dt);
}
```

**Parameters.** `float`, `int`, `bool`, `sol_vec2`, `sol_vec3`, `sol_vec4` and `sol_color`. Each object has its own
values. A global variable outside `SOL_PARAMS` is plain C: one for all the objects.

**Memory.** `SOL_MEM_ALLOC(size, plus, name)` gives `size + plus` bytes full of zeros; the same name gives the same
block again. `SOL_MEM_GET(name)` finds it, `SOL_MEM_FREE(name)` gives it back, and `SOL_MEM.size` and `SOL_MEM.used`
say how full it is. With no room left you get `NULL` and the Console says why. It also says when a script wrote just
past a block. Each object has its own memory, freed with it, and empty again after Play or a recompile: ask for your
blocks by name rather than keeping their addresses in global variables.

**Hooks.** `SOL_ON_LOAD`, `SOL_ON_UPDATE`, `SOL_ON_FIXED_UPDATE`, `SOL_ON_LATE_UPDATE`,
`SOL_ON_COLLISION_ENTER / EXIT`, `SOL_ON_TRIGGER_ENTER / EXIT` and `SOL_ON_DESTROY`.

**API.** The C names are the C# ones in snake_case with `sol_` in front. Properties have `get_` and `set_`, and what
belongs to an object takes it first:

| C# | C |
|---|---|
| `Game.IsKeyDown(Keys.Space)` | `sol_is_key_down(SOL_KEY_SPACE)` |
| `Game.MouseDelta` | `sol_get_mouse_delta()` |
| `Game.Find("Door")` | `sol_find("Door")` (`SOL_NONE` if there is none) |
| `obj.Visible = false` | `sol_set_visible(obj, false)` |
| `body.AddForce(f, ForceMode.Impulse)` | `sol_body_add_force(obj, f, SOL_FORCE_IMPULSE)` |

```c
void SOL_ON_UPDATE(float dt)
{
    if (sol_was_key_pressed(SOL_KEY_SPACE)) {
        sol_object ball = sol_spawn("sphere", (sol_vec3){ 0.0f, 5.0f, 0.0f });
        sol_add_body(ball);
        sol_body_add_force(ball, (sol_vec3){ 0.0f, 0.0f, 8.0f }, SOL_FORCE_VELOCITY_CHANGE);
    }
}
```

An object is a number (`sol_object`): keep it in a `SOL_PRIV` parameter or in memory if you like, and check
`sol_exists` before using one that may be gone. Functions that find several objects fill your array and return how many
there are: `int n = sol_find_by_tag("Enemy", found, 32);`. A text the engine gives you (`sol_get_name`) stays valid
for a few calls only: copy it to keep it. The full list is in `solcite_api.h`, which the engine writes from its own
code into the project's `cache/c-scripts/include`.

**Adding to the API** (in the engine's code): put `[SolExport]` on a member of `Game`, `GameObject` or a component.
Its C function is written at the next engine compile.

**Compiler.** On Windows, Visual Studio ("Desktop development with C++") is used when it is installed; without it, and on
Linux and macOS, the editor uses Zig and downloads it the first time.

**In a built game.** C scripts are compiled for the platform you build for and put in `CScripts/` beside the game.
Building for a system other than yours uses Zig, whatever compiler you have. After changing the platform in the Build
window, Save again before a `dotnet publish` of your own.

**Older versions.** Every time a `.c` or `.h` file changes, the editor keeps a copy in the project's `backups/C`
folder (the last 100 per file). With the file open, **Versions** puts one back in the editor: save to keep it, or Undo.
When a changed C script is reloaded, unsaved scene edits are saved first (with Auto-save on).

**Good to know.**

- The editor compiles with [Zig](https://ziglang.org) (`SOLCITE_ZIG`, or one on the PATH), else with Visual Studio
  ("Desktop development with C++"). With neither, it downloads Zig the first time (about 80 MB).
- A memory error in C (a bad pointer, a large overrun) closes the editor or the game.

## Auto-save

The editor saves the project every 5 minutes when something changed, and before Play. The interval and the switch are
in **Editor settings**; earlier saves stay in the project's `backups` folder.

## When your code runs

| Method | Called |
|---|---|
| `OnStart()` | once, at the start |
| `OnUpdate(dt)` | every frame |
| `OnFixedUpdate(dt)` | before each physics step, 60 times a second |
| `OnLateUpdate(dt)` | after every object was updated (good for cameras) |
| `OnKeyDown / OnKeyHeld / OnKeyUp(key, mouseWorld, cameraPosition)` | keyboard |
| `OnCollision(other, normal)` | something touches the object |
| `OnCollisionEnter / OnCollisionExit` | a [physics](Physics.md) contact starts or ends |
| `OnTriggerEnter / OnTriggerExit` | something enters or leaves a trigger zone |
| `OnDestroy()` | the object is destroyed |

Inside a script, `Self` is the object, `Scene` is the scene, `Game` is the main API, and `Enabled` switches the
script off.

## Rules of the road

- Scripts only run while the editor is playing (and always in the built game).
- A script that throws an error is switched off, and the error is logged.
- `_Usings.cs` in your scripts folder gives every script the engine namespaces, so you rarely write `using`.
- The **API** tab at the bottom of the editor lists everything `Game` can do.

## Input

```csharp
if (Game.WasKeyPressed(Keys.E)) Game.Log("E was pressed");
if (Game.IsKeyDown(Keys.W)) Self.Translate(0f, 0f, -3f * Game.DeltaTime);
if (Game.WasMousePressed(MouseButton.Left) && !Game.IsMouseOverUi && Game.MouseHit is { } hit)
    Game.Log($"Clicked {hit.Object.Name} at {hit.Point}");
```

Also: `WasKeyReleased`, `IsMouseDown`, `WasMouseReleased`, `MousePosition`, `MouseDelta`, `MouseScroll`,
`MouseWorldPosition`, `CursorLocked`. Set `Game.FreeCamera = false` if WASD should not fly the camera.

**Display**: `Game.Fullscreen`, `Game.SetResolution(1920, 1080)`, `Game.ResolutionWidth` / `ResolutionHeight`,
`Game.VSync`, and `Game.ScreenResolutions` for a resolution menu. Full screen and resolution change the built game, not
the editor's window.

For controllers, see [Gamepads](Gamepads.md).

## Time

`Game.Time`, `Game.DeltaTime`, `Game.UnscaledDeltaTime`, `Game.TimeScale` (0.5 is slow motion) and `Game.Paused`.

```csharp
if (Game.WasKeyPressed(Keys.P)) Game.Paused = !Game.Paused;
```

## Timers

```csharp
public class Spawner : Script
{
    public float Interval = 2f;

    public override void OnStart() => Game.Every(Interval, () =>
    {
        var ball = Game.Spawn("sphere", Game.RandomPointAround(Self.Position, 5f) + Vector3.UnitY * 8f, Color4.Orange);
        Game.Destroy(ball, 10f);
    });
}
```

`Game.After(seconds, action)` runs once. Both return a timer you can `Cancel()` or pause.

## Finding and making objects

- `Game.Find(name)` gives one object, `Game.FindByTag(tag)` gives a list
- `Game.Spawn("cube", position, color)`: also `sphere`, `cylinder`, `cone`, `capsule`, `torus`
- `Game.SpawnModel(file, position)`, `Game.SpawnPrefab(name, position)`
- `Game.Instantiate(original, position)`, `Game.Destroy(obj)`, `Game.Destroy(obj, seconds)`

## Looking around

- `Game.Raycast(origin, direction, maxDistance)` gives the object, the point and the distance.
- `Game.OverlapSphere(center, radius)` lists what is near.
- `Game.GroundHeight(x, z)` gives the height of the ground.

## The world

`StartRain`, `StopRain`, `Sun`, `SetTimeOfDay`, `Fog`, `AddLight(position, color, intensity, range)`,
`RemoveLight`, `PlaySound`, `FindSound`, `Ui`, `Camera`, `Scene`.

```csharp
Game.StartRain();
Game.SetTimeOfDay(19f);
Game.PlaySound("Assets/Sounds/thunder.ogg");
```

## Sound

A `Sound` plays a `.wav`, `.ogg` or `.mp3`. Drop a file onto the editor window to place one; its settings are in the
inspector. Files longer than 10 seconds are streamed, so music does not fill the memory.

```csharp
var steps = new Sound("Assets/Sounds/step1.wav") { PitchVariation = 0.08f, Spatial = true, Occlusion = true };
steps.Variations.Add("Assets/Sounds/step2.wav");   // one of the two at random, never twice in a row
Scene.Add(steps);
steps.Play();

Game.PlaySound("Assets/Sounds/click.wav");
Sound.SetBusVolume(SoundBus.Music, 0.5f);          // Effects, Music, Ambience, Voice, Interface
Sound.Headphones = true;                           // binaural 3D
```

| Setting | What it does |
|---|---|
| `Bus` | Which volume group it follows. |
| `Priority` | Past 64 sounds, the highest priority then the loudest are heard; the others go on silently. |
| `Variations`, `PitchVariation`, `VolumeVariation` | Makes repeated sounds differ. |
| `Falloff` | How a 3D sound fades with distance: `Natural`, `Linear` or `Smooth`. |
| `Doppler` | Pitch change of things moving past (0 = off, 1 = real life). |
| `Occlusion` | Muffled when a collider stands between the sound and the camera. |

**Sound zones:** drag **SoundZone** from the Project panel's shapes into the scene and scale its box to a room. While
the camera is inside, the sounds of the world echo like a `Room`, `Hall`, `Cave` or `Forest`, or are muffled
`Underwater`. Music and interface sounds do not change.

## Small helpers

`Game.Random(min, max)`, `Game.Chance(p)`, `Game.RandomPointAround(center, radius)`, `Game.Log(text)`.

## What Stop resets

When you stop playing in the editor, timers are cancelled, and `TimeScale`, the free camera, the cursor,
lights added with `AddLight` and gamepad effects are put back.

## Ready-made scripts

- `PlayerController`: walk, run and jump. Settings: `Speed`, `RunSpeed`, `JumpSpeed`, `Gravity`, `TurnSpeed`.
- `GameCamera`: follows the object tagged `Player`.
- `Buoyancy`: [floating on water](Sky-and-Water.md#floating).

## Reacting to keys without a script

Any object has key callbacks. They run for every key, with no selection needed.

```csharp
Self.OnKeyHeld = (key, mouse, camera, position, self, dt) =>
{
    var forward = position - camera;
    forward.Y = 0;
    forward.Normalize();
    if (key == Keys.Up) self.Translate(forward * 4f * dt);          // walk away from the camera
};

Self.OnKeyDown = (key, mouse, camera, position, self, dt) =>
{
    if (key == Keys.F) self.SetPosition(mouse.X, position.Y, mouse.Z);   // jump to the mouse
};
```

`mouse` is the point of the world under the cursor. Callbacks are skipped while a UI text box has focus.

## Conventions

Y is up. An object's forward direction is its local **-Z**. Colours are written as you see them (sRGB).

## The start-up screen

The built game opens with a splash screen. Your script can end or change it:

```csharp
public class SkipSplash : Script
{
    public override void OnStart()
    {
        Game.SplashScreen.IsActive = false;       // gone at once (it cannot come back)
        // Game.SplashScreen.Duration = 0.5f;     // or keep it shorter (default 2 s)
        // Game.SplashScreen.Status = "Welcome";  // replaces the loading text
    }
}
```

Choose the picture in the [Build window](Exporting.md). The editor ignores `Game.SplashScreen`.
