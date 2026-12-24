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

Limits: twilight is darker than in reality, and the ground below the horizon is simplified.

To draw your own sky, see [sky shaders](Effects-and-Shaders.md#sky-shaders).

## Clouds

```csharp
Scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer { Coverage = 0.55f, WindSpeed = 15f } });
```

> 📷 Screenshot here: a cloudy sky.

- **Shape**: `Coverage`, `Density`, `Altitude`, `Thickness`, `ShapeSize`, `DetailTiling`, `DetailStrength`, `Seed`.
- **Type**: `CloudType`, 0 flat sheet, 1 tall cumulus.
- **Variety**: `Variation`, `WeatherSize`, `Evolution` (how fast shapes change).
- **Motion and light**: `WindDirection`, `WindSpeed`, `SunIntensity`, `AmbientIntensity`, `Anisotropy`, `Tint`, `Haze`.
- **Quality**: `Steps`, `MaxSteps`, `LightSteps`, `MaxDistance`, `HalfResolution`, `TemporalBlend`.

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

## Floating

Add the `Buoyancy` script: the object bobs, tilts and drifts. `Density` 0.2 floats high, 0.5 half under, above 1
sinks. Also `Drag`, `Tilt`, `Drift`.

## Limits

Glass objects are drawn after water, so they do not show through it or in its reflection.
