# Effects and shaders

## Post-processing

Select the scene's **Volume** in the Hierarchy: tone mapping, exposure and every effect are there.
The **Render** tab has shadows, skybox, VSync and quality.

From a script:

```csharp
using SolciteEngine.Effects;

public class Mood : Script
{
    public override void OnStart()
    {
        var bloom = Game.GetEffect<BloomEffect>();
        if (bloom != null) bloom.Intensity = 0.8f;
        var vignette = Game.GetEffect<VignetteEffect>();
        if (vignette != null) vignette.Enabled = false;
    }
}
```

Settings can also be set by name (case does not matter):

```csharp
Game.Volume.Set("Bloom", "Intensity", 0.8f);
Game.Volume.Set("ColorCorrection", "Lift", (0.02f, 0f, 0.05f));
Game.Volume.Set("ToneMapping", "ToneMap", "Reinhard");   // Reinhard, Aces (default) or AgX
```

## The effects

Effects before tone mapping (HDR):

| Effect | Settings |
|---|---|
| `SsrEffect` (reflections from the screen; must be first) | `MaxDistance Thickness Intensity Steps FadeStart FadeEnd` |
| `SsgiEffect` (bounced light on screen) | `Radius Intensity Thickness ColorBleed Rays Steps MaxBrightness FadeStart FadeEnd BlurSharpness InVolume` |
| `SsaoEffect` (dark corners) | `Radius Intensity Power Bias FadeStart FadeEnd Blur BlurSharpness` |
| `ContactShadowsEffect` | `Length Thickness Intensity Steps FadeStart FadeEnd` |
| `VolumetricFogEffect` | `Strength HeightFalloff MaxDistance Steps Anisotropy` |
| `TaaEffect` (anti-aliasing) | `Blend Clip JitterScale` |
| `UnderwaterEffect` | `Density DepthDimming Distortion Waterline` |
| `MotionBlurEffect` (off in the editor) | `Intensity MaxBlur Samples` |
| `DepthOfFieldEffect` (off in the editor) | `FocusDistance` or `FocusTarget`, `FocusRange MaxBlur FocusSpeed` |
| `LensFlareEffect` | `Intensity Ghosts Dispersal Chroma Halo HaloRadius Streak Glow` |
| `BloomEffect` | threshold, soft knee, intensity, radius, iterations |
| `SunRaysEffect` | sun shafts and glare |
| `RainEffect` | the rain you see; it thins out under roofs, where floors also stay dry, gradually when a roof moves (nothing to set up; on macOS floors still get wet) |
| `ChromaticAberrationEffect` (off in the editor) | `Strength` |

Effects after tone mapping (LDR):

| Effect | Settings |
|---|---|
| `ColorCorrectionEffect` | `Exposure Temperature Tint HueShift Saturation Vibrance Contrast Brightness Lift Gamma Gain` |
| `ColorGradingEffect` | `Brightness Contrast Saturation Tint` |
| `FxaaEffect` (off by default) | `Subpixel EdgeThreshold EdgeThresholdMin` |
| `SharpenEffect` | `Strength Clarity` |
| `VignetteEffect` | `Intensity Radius Softness Roundness` |
| `FilmGrainEffect` (off in the editor) | `Strength` |

## Custom shaders

A `.shader` file in `Shaders/Custom` changes how a surface looks. Lighting, shadows, fog and rain keep working.
Create one with a right-click in the **Project** panel > **Shader (objects)**, then pick it in the Inspector or with `Self.SetShader("Name")`.
Files reload when saved.

```glsl
param color Tint = (1.0, 0.4, 0.1)
param float Speed = 2.0 range 0 10
param bool Animate = true
param texture Mask = "Assets/Textures/mask.png"

vertex                       // optional: move the vertices
{
    position += normal * sin(time * Speed + position.y * 4.0) * 0.03;
}

surface
{
    float n = fbm(position * 3.0, 4);
    albedo = base * Tint * (0.8 + 0.4 * n);
    emission = Tint * texture(Mask, uv).r * (Animate ? 0.5 + 0.5 * sin(time * Speed) : 1.0);
    normal = bump(normal, position, n, 0.3);
    alpha = n + 0.2;         // below 0.5 the pixel is cut away
}
```

| | |
|---|---|
| **param types** | `float` (with `range`), `color`, `vec2`, `vec3`, `bool`, `texture`, `lut` |
| **surface reads** | `uv position localPosition objectPosition view time base vertexColor screenUV sunDirection sunColor wetness` |
| **surface sets** | `albedo emission shininess specular normal alpha` |
| **vertex** | changes `position normal uv`; shadows keep the unmoved shape |
| **library** | `noise fbm voronoi hash hash2 remap saturate rotate hsv rgbToHsv fresnel stripes checker circle triplanar bump` |

Set values from code with `Self.SetShaderParam("Speed", 3f)` and `Self.SetShaderTexture("Mask", path)`.
Read a normal map with `tangentNormal(map, uv)`. The full language is in
[SHADER_API.txt](../../SolciteEngine/Shaders/SHADER_API.txt). Examples: Pulse, Dissolve, Sway, Hologram.

## Screen shaders

A `screen` block changes the whole picture. Add it in **Volume > Add screen shader**.

```glsl
param float Levels = 6.0 range 2 32
// stage hdr        // optional: run before tone mapping
// vertexSnap 160   // optional: PS1 wobble

screen
{
    color = floor(color * Levels + 0.5) / Levels;
}
```

It reads `color uv resolution time depth worldPosition cameraPosition sunDirection sunColor`, and can call
`sampleScene sampleDepth sampleWorld isSky dither`. Bundled: **PS1**, **CRT**, **LUT**, **RealisticGrade**.

```csharp
Game.Volume.AddScreenShader("PS1");
Game.Volume.GetScreenShader("CRT")?.Set("Curvature", 0.2f);
```

## Colour grading with LUTs

A LUT is a table that replaces colours, for a film look. Add the **LUT** screen shader and set **Table** to a
`.cube` file (3D, up to size 128) or a strip image (such as 256×16). Samples: `TealOrange`, `Vintage`, `Noir`.

```csharp
var grade = Game.Volume.AddScreenShader("LUT");
grade.SetTexture("Table", "Shaders/LUTs/Noir.cube");
grade.Set("Strength", 0.8f);
```

## Sky shaders

A `sky` block draws the sky. Pick it in **Environment > Sky > Shader**. Bundled: **ToonSky**.

```glsl
sky
{
    vec3 mine = mix(vec3(0.9, 0.5, 0.3), vec3(0.1, 0.2, 0.6), saturate(direction.y));
    mine += sunColor * sunDisc(direction, sunDirection, 0.05) * 10.0;
    color = mine;
}
```

It reads `direction sunDirection sunColor sunSize time cameraPosition`, and can call `sunDisc` and `skyColor`.

## Decals

A decal projects a picture onto what is inside its box: graffiti, bullet holes, road lines. Add it with
**+ > World > Decal**.

- It projects **downwards**. Scale X and Z for size, Y for depth. Rotate X by 90 to put it on a wall facing +Z.
- Settings: `Texture`, `NormalMap`, `Color`, `Opacity`, `NormalStrength`, `Roughness`, `Metallic`,
  `MaterialStrength`, `Glow`, `AngleLimit`, `Order`, `Lifetime`, `FadeOut`.
- Untick **Receive decals** on characters.
- The 64 closest show, with up to 32 different images.

```csharp
if (Scene.PhysicsRaycast(Self.Position, -Vector3.UnitY, 100f, out var hit))
{
    var hole = Decal.Spawn(Scene, "Assets/Textures/bullet_hole.png", hit.Point, hit.Normal, size: 0.12f);
    hole.Lifetime = 30f;
}
```

## Puddles

Place a **Puddle** (**+ > World**). Flat ground it touches turns wet and mirrors the sky and the objects with
**Cast Reflection**. Settings: `Reflection`, `Reach`, `Irregularity`. Up to 16 show at once.

## Your own effect (engine code)

Effect classes live in the engine: derive from `SinglePassEffect` or `PostEffect`, put the shader in
`Shaders/fx_<name>.frag` and add it in `Program.cs`. In a project, use a screen shader instead.

## Particles

Fire, smoke, sparks, fountains and snow: **+ > Particles** adds an emitter that already runs, in the editor too. Every
setting of its `ParticleSystem` component is in the Inspector: how many and for how long, the shape they leave from,
speed, gravity, wind, turbulence, bouncing on the ground, colour and size over their life, a texture or sprite sheet,
additive or alpha blending, lit or glowing. Particles leave along the object's +Y axis, so rotate it to aim them.

```csharp
var sparks = ParticleSystem.Spawn(Scene, ParticlePreset.Sparks, new Vector3(0f, 1f, 0f));
sparks.Loop = false;          // one burst
```

Add the component to any object to make it emit; tick `HideObject` if the object only marks the place. Particles are
simulated on the CPU (up to 20,000 per emitter). They do not show in mirrors or probes, cast no shadows, are lit only
by the sky and sun, and bounce only on terrain and a floor height.
