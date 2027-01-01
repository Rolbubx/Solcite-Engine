# Sky and water

## The sky

A new scene has a **physical sky**: an atmosphere lit by the sun, with clouds. Edit it in **Environment**.
If you switch it off, a Top / Horizon / Bottom gradient is drawn instead.

For a picture sky, put `right`, `left`, `top`, `bottom`, `front` and `back` images in `Assets/Skybox/`.

```csharp
Scene.Skybox = new Skybox(new PhysicalSky { MieCoefficient = 0.03f });   // more haze
```

Air settings: `Brightness`, `MieCoefficient`, `MieAnisotropy`, `RayleighCoefficient`, `PlanetRadius`,
`AtmosphereHeight`, `GroundAlbedo`, `Stars`, `AmbientScale`, `NightAmbient`. Sky light on objects:
`ImageBasedLighting`, `IblDiffuse`, `IblSpecular`.

The sky also sets the scene's **ambient light**. To choose it yourself, change its colour or intensity in
**Environment > Ambient**: this unticks **From the sky** (tick it again to go back). In a script:

```csharp
Scene.Skybox!.Physical!.AutoAmbient = false;
Scene.AmbientColor = new Color4(1f, 0.6f, 0.4f, 1f);
```

Limits: twilight is darker than in reality, and the ground below the horizon is simplified.

To draw your own sky, see [sky shaders](Effects-and-Shaders.md#sky-shaders).

## Clouds

```csharp
Scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer { Coverage = 0.55f, WindSpeed = 15f } });
```

![A cloudy sky](images/clouds.png)

- **Shape**: `Coverage`, `Density`, `Altitude`, `Thickness`, `ShapeSize`, `DetailTiling`, `DetailStrength`, `Seed`.
- **Type**: `CloudType`, 0 flat sheet, 1 tall cumulus.
- **Variety**: `Variation`, `WeatherSize`, `Evolution` (how fast shapes change).
- **Motion and light**: `WindDirection`, `WindSpeed`, `SunIntensity`, `AmbientIntensity`, `Anisotropy`, `Tint`, `Haze`.
- **Quality**: `FineDetail` (cauliflower edges and a rim of light against the sun, slower), `Steps`, `MaxSteps`, `LightSteps`, `MaxDistance`, `HalfResolution`, `TemporalBlend`.

Clouds cast shadows. The camera must stay below them.

## Water

In the editor: **+ > World > Water (lake)**. On a terrain it digs its own basin. Move it with **W** (up and down
changes the level), resize with **R**. **Dig basin** reshapes the terrain under it.

```csharp
var lake = new Water(x: 9f, level: -0.3f, z: -6f, width: 14f, depth: 14f) { WaveHeight = 0.07f };
Scene.Add(lake);
```

Water is a flat rectangle, not a `GameObject`. It reflects, refracts, has real ocean waves, foam, splashes and
caustics (light patterns under water). Objects moving through it leave rings; `Game.Splash(position)` makes them
from code, and `Game.WaterAt(position)` finds the water at a point.

## Water settings

- **Waves**: `WaveHeight`, `WaveLength`, `Choppiness`, `WindDirection`, `DirectionSpread`, `Speed`, `SmallWaves`,
  `RippleStrength`, `RippleScale`.
- **Colour**: `ShallowColor`, `DeepColor`, `Absorption`, `DepthColorRate`.
- **Surface**: `ReflectionScale`, `ReflectionDistortion`, `RefractionStrength`, `FresnelF0`, `SpecularStrength`,
  `Shininess`, `Sparkle`, `CrestLight`, `FoamAmount`, `ShoreFoamWidth`, `EdgeSoftness`, `EdgeFade`, `Caustics`.
- **Size**: `Width`, `Depth`, `TileSize`, `Detail`, `LodDistance`.

The debug window (F2) has a **Water** tab with sliders.

## A sea to the horizon

Tick **Reach horizon** (`ReachHorizon = true`). The water follows the camera; only its level matters.

## Under water

Put the camera below the surface: it just works. Settings are in the Volume under **Underwater**: `Density`,
`DepthDimming`, `Distortion`, `Waterline`. `UnderwaterDepth` (100 m) says how deep a water goes; 0 turns the view
off. Flowing water (`FluidVolume`) has no underwater view.

## Water that flows

`Water` is a surface with waves. A `FluidVolume` is an amount of water that runs downhill, fills holes, pours over
ledges and comes to rest, held back by terrain and solid objects.

**+ > Water (flowing)** adds a dry 16 x 16 m box, with the water brush in hand. Water can only be inside the box.

- **Pour**: left-drag; hold Shift to take water away.
- **Fill**: click in a hollow and it fills up to `Depth` above that point; Shift + click empties the whole pool.
- **Sources** pour (or drain, `Rate` below 0) while the game runs.
- The water flows while you edit, until it rests. Switch **Flows while editing** off to hold it still until Play.
- Move (W) and Scale (R) change the box, not the water. What is left outside is gone.
- `Lowest level` is flat ground at the bottom of the box: keep it under the terrain.
- `Column size` is the detail: half the size is about eight times the work.
- **Look**: colours, ripples, `Caustics` (sunlight on the bed), `Sparkle` and foam, which comes where water runs fast or falls.
- **Stop** puts the water back as it was before **Play**.

```csharp
using SolciteEngine.Core.Fluid;

var river = new FluidVolume(0, -5, 0, 32, 32);   // x, lowest level, z, width, depth
river.Sources.Add(new FluidSource { Position = new Vector3(0, 4, -10), Rate = 0.5f });   // cubic metres per second
Scene.Add(river);
river.Fill(new Vector3(0, 0, 5), 1f);   // the hollow there, up to a height
```

From scripts, with positions in the world and amounts in cubic metres:

| Call | What it does |
|---|---|
| `Game.AddWater(position, amount, radius)` | pours water, returns how much was added |
| `Game.RemoveWater(position, amount, radius)` | takes water, returns how much there was |
| `Game.TryGetWaterSurface(position, out height)` | the surface over or under a point, of a sea too |
| `Game.WaterDepth(position)` | metres under water (0 = not in it) |
| `Game.WaterFlow(position)` | the current in m/s |
| `Game.Splash(position, strength)` | rings |
| `Game.FluidAt(position)` | the volume itself |

## Floating

A `Rigidbody` floats by itself in both kinds of water: `FloatDensity` 0.5 is half under, 0.2 high, above 1 sinks, 0 ignores
water. `WaterDrag` is how readily a current takes it along.

Without a Rigidbody, add the `Buoyancy` script: the object bobs, tilts and drifts. `Density` 0.2 floats high, 0.5 half under, above 1
sinks. Also `Drag`, `Tilt`, `Drift`. It goes through walls. Do not use both on one object.

## Limits

Glass objects are drawn after water, so they do not show through it or in its reflection.
