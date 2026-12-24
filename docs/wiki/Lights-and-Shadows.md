# Lights and shadows

For bounced light, see [Lighting: SAAIL or ASAIL](Lighting.md).

## Lamps

In the editor: **+ > Point light** or **+ > Spot light**. Set colour, range and angles in the Inspector.

```csharp
Scene.PointLights.Add(new PointLight(new Vector3(0f, 2f, 0f), Color4.Red, intensity: 4f, range: 10f) { CastShadow = true });
Scene.SpotLights.Add(new SpotLight(new Vector3(0f, 5f, 0f), -Vector3.UnitY) { InnerAngle = 15f, OuterAngle = 25f });
```

`Game.AddLight(position, color, intensity, range)` adds one that is removed when you stop playing.

## Lamp shadows (SMLS)

Tick **Cast shadow** on a light. It is off by default.

- A shadow is only redrawn when the light or something it sees moves.
- Close lights get sharper shadows. If there are too many, the least important go without.
- A point light costs six maps; a spot light costs one.

## Many lights

Each pixel only pays for the lights that reach it, so keep `Range` short. A thousand small lamps are cheap; a
hundred on the same spot are not. On macOS there is room for about 1000 point lights.

## The sun

Edit it in **Environment**: time of day, latitude, season. You can switch it off, hide its disc, or remove it.

```csharp
Scene.Sun = new Sun { TimeOfDay = 16f, TimeSpeed = 0.5f, Latitude = -30f, Declination = 23f, NorthRotation = -40f };
Game.Log($"Sun height: {Scene.Sun.Elevation} degrees, bearing {Scene.Sun.Azimuth}");
Scene.Sun.Direction = new Vector3(-1f, -2f, -1f);   // or aim it by hand
```

- **Place**: `TimeOfDay` (hours), `TimeSpeed` (game hours per real second), `Latitude`, `Declination`,
  `NorthRotation`. +X is east, -Z is north.
- **Light**: `Color`, `Intensity`, `Enabled`, `AtmosphericLighting` (orange at sunset, off at night).
- **Disc**: `AngularRadius`, `DiscBrightness`, `ShowDisc`.
- **Shadows**: `CastShadow`, `ShadowDistance` (150 m), `ShadowBias`, `ShadowSoftness` (0 to 2 m). Four shadow maps
  follow the camera, sharp near and coarser far.

## Reflections

Two things control mirror-like surfaces:

- **Cast Reflection** (Inspector > Rendering) on the objects that should appear in reflections. Off by default.
- **Reflection** (Inspector > Material) on the surface: 0 none, 1 mirror, -1 automatic.

Water, puddles and probes do not use these.

## Reflection probes

A probe photographs its surroundings so shiny surfaces reflect them. Add it with **+ > Reflection probe**.

```csharp
Scene.ReflectionProbes.Add(new ReflectionProbe(new Vector3(0f, 1.6f, 0f)) { Radius = 12f, Realtime = false });
```

| Property | Meaning |
|---|---|
| `Position`, `Radius` | where, and how far it serves |
| `BoxProjection`, `BoxSize` | for rooms: reflections stick to the walls |
| `Resolution` | 64 to 512 (default 128) |
| `Realtime`, `Interval` | retake every few seconds; otherwise once (press **Capture** after changes) |
| `Intensity` | brightness |
| `DiffuseInfluence` | above 0, it also tints nearby objects |

It does not include water, grass, glass or post-processing.

## Irradiance volumes

The older way to get bounced light: a box of probes you place yourself. Use it when SAAIL is off. Add it with
**+ > Irradiance volume**.

```csharp
Scene.IrradianceVolumes.Add(new IrradianceVolume(new Vector3(0f, 3f, 0f)) { Size = new Vector3(16f, 6f, 16f), Spacing = 2f });
```

| Property | Meaning |
|---|---|
| `Position`, `Size` | the box |
| `Spacing` | distance between probes (max 32 per side, 4096 in all) |
| `ProbesPerFrame` | probes redone per frame after a change (2) |
| `IdleInterval` | when nothing changes, one probe every N frames (4) |
| `UpdateDistance` | no updates when the camera is further than this (60 m, 0 = always) |
| `Smoothing` | how much old light a probe keeps (0.3) |
| `Intensity` | brightness |

It updates by itself; 500 probes at 2 per frame take about 4 seconds at 60 fps. Probes inside walls move out or are
left out, so the box can be exactly the size of a room.

Limits: one volume at a time, none while SAAIL is on, light can leak through very thin walls, and clouds, wind and
bone animation only show up slowly.
