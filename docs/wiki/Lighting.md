# Lighting: SAAIL or ASAIL?

Direct light comes from the sun and lamps ([Lights and shadows](Lights-and-Shadows.md)). **Indirect light** is light
that bounces: sun hits the floor and lights the ceiling. SolciteEngine computes it live, with nothing to bake and
no box to place.

![The same room without SAAIL, with SAAIL, with ASAIL](images/lighting-compare.png)

## Turn it on

Select the scene's **Volume** in the Hierarchy and tick **SAAIL**. It is off by default. From a script:

```csharp
Game.Saail.Enabled = true;
```

## Which one to pick

**Start with SAAIL.** Move to ASAIL if light leaks through walls, or if you care about exact interiors.

| | SAAIL (`Standard` mode) | ASAIL (`Advanced` mode) |
|---|---|---|
| Good for | many graphics cards, large outdoor worlds | interiors, close-ups, renders, strong graphics cards |
| Rays meet | a rounded copy of the scene (a distance field) | the real triangles |
| Cost per frame | about 1, 2 or 4 ms for the probes, plus Detail | up to about 2.5, 5 or 10 ms more for the rays |
| Needs | OpenGL 4.1 (better with 4.3) | OpenGL 4.3 |

```csharp
Game.Saail.Mode = SaailMode.Advanced;   // ASAIL
```

Without OpenGL 4.3 the engine uses `Standard`.

## Settings

| Setting | Meaning |
|---|---|
| `Quality` | `Low`, `Medium` (default) or `High`: how many probes and rays |
| `Intensity` | brightness of the indirect light |
| `Distance` | how far from the camera it reaches, 20 to 1000 m (default 100). Shorter gives finer light |
| `Detail` | light and shade where things touch (on by default, needs 4.3, not used by ASAIL) |

```csharp
Game.Saail.Quality = SaailQuality.High;
Game.Saail.Distance = 40f;
```

## How SAAIL works

Three grids of **probes** follow the camera, each 4 times wider than the one inside it. Surfaces take their light
from the probes around them, leaving out those a wall hides. Moving the camera only redoes the probes that enter
a grid. While nothing changes, it spends less time.

With OpenGL 4.3 the probes send rays through two helpers:

- a **distance field**: for each point, how far the nearest surface is, so rays can take large steps;
- a **lighting cache**: the light leaving each surface, kept even behind the camera, one per direction, so a wall
  lit from outside stays dark inside.

With OpenGL 4.1 (macOS, `--gl41`) each probe takes 6 small pictures instead. It follows changes more slowly.

Both are prepared once per mesh, kept on disk and shipped with your game by Save.

## Detail

Probes are a metre or more apart. `Detail` adds a few short rays from each pixel on screen (1, 2 or 4) for the
small things: a red box tints the floor, the floor under a table gets dark. It works at half resolution and is
smoothed over several frames. SSAO still darkens on top: lower it if corners get too dark.

## How ASAIL works

Rays leave the points on screen and travel through your real triangles until they hit something. They see each
surface's colour, a small copy of its texture, vertex colours and glow, and check if the sun reaches it, even
behind the camera. Light is added up over up to 48 frames: something new on screen is blurry for about a second.
Normal maps show in it. The probes stay underneath for further bounces, water, grass and glass.

When the rays take too long, ASAIL sends fewer. The Volume panel shows the count and the time.

## Debug views

In the viewport's view list: **Indirect** (bounced light alone), **Probes** (each probe as a ball; green, yellow
and red rings are the three grids), **DistanceField**, **LightingCache** and **TriangleScene** (what ASAIL's rays
see; needs 4.3).

![The Probes debug view](images/probes.png)

## Limits of SAAIL

- Light can leak behind walls thinner than the space between probes.
- Pale patches in a room: the wide grid is lighting it. Raise `Distance` (30 to 60 for an 8 m room) or use ASAIL.
- Models with bones, glass, water and grass receive the light but do not block or bounce it (with `Detail`,
  models with bones do, up close).
- Beyond `Distance`, rays see the sky.
- Custom shaders count with their plain colour and texture. Decals, puddles and wetness are left out.

## Limits of ASAIL

- Lamps, sky and further bounces on a surface a ray hits come from the lighting cache, unless it is on screen.
- At most 256 textures get a copy.
- Models with bones only block light while on screen. Glass does not. Cut-out leaves count as solid.

For how it is built, see [the design notes](../plans/saail.md).
