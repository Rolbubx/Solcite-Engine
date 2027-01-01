using System.Diagnostics;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Volumetric clouds: a slab of 3D-noise density that the sky shader ray-marches, lit by the scene's
/// <see cref="Sun"/> (with self-shadowing, a silver lining and sky ambient) and drifting with the wind.
/// Assign it to <see cref="PhysicalSky.Clouds"/>. Distances are in metres (world units).
/// </summary>
public sealed class CloudLayer : IDisposable
{
    private Texture3D? _shape, _detail;
    private Texture? _weather;
    private int _builtSeed;
    private float _time;
    private Vector3 _offset;
    private bool _disposed;

    public bool Enabled { get; set; } = true;

    /// <summary>Clouds block the sun on the ground: moving cloud shadows on everything lit by the sun.</summary>
    /// <summary>0..1: pushes the layer towards a dark, overcast storm sky (set from the scene's weather; you can also set it yourself).</summary>
    public float Storminess { get; set; }
    /// <summary>Scales the ray-march step counts (the renderer lowers it for mirror images, which are small and soft).</summary>
    internal float QualityScale { get; set; } = 1f;

    private float Storm => Math.Clamp(Storminess, 0f, 1f);

    /// <summary>How much the clouds are stretched upwards in a layer thicker than the usual 2500 m (1 or more).</summary>
    private float Stretch => MathF.Sqrt(MathF.Max(Thickness / 2500f, 1f));

    /// <summary>The cloud base sinks as the storm builds, so the ceiling closes in.</summary>
    private float EffectiveAltitude => Altitude * (1f - 0.3f * Storm);

    public bool CastShadows { get; set; } = true;

    /// <summary>How dark the cloud shadows get, 0 (none) to 1 (full).</summary>
    public float ShadowStrength { get; set; } = 0.85f;

    // ---- shape -----------------------------------------------------------------------------------

    /// <summary>How much of the sky is covered, 0 (clear) to 1 (overcast).</summary>
    public float Coverage { get; set; } = 0.5f;

    /// <summary>Thickness multiplier of the cloud material (higher = darker, more opaque clouds).</summary>
    public float Density { get; set; } = 1f;

    /// <summary>Height of the cloud base above the ground (0 or a little below: the clouds reach the ground).</summary>
    public float Altitude { get; set; } = 1500f;

    /// <summary>Height of the cloud slab. Above 2500 m the clouds themselves grow taller.</summary>
    public float Thickness { get; set; } = 2500f;

    /// <summary>Size in metres of one tile of the base noise (smaller = more, smaller clouds).</summary>
    public float ShapeSize { get; set; } = 9000f;

    /// <summary>How many times finer the erosion detail is than the base shape.</summary>
    public float DetailTiling { get; set; } = 6f;

    /// <summary>How strongly the detail noise erodes the cloud edges (0 = smooth blobs).</summary>
    public float DetailStrength { get; set; } = 0.55f;

    /// <summary>
    /// The kind of cloud where the weather does not decide (see <see cref="Variation"/>): 0 = a flat stratus sheet,
    /// 0.5 = stratocumulus, 1 = towering cumulus.
    /// </summary>
    public float CloudType { get; set; } = 0.75f;

    /// <summary>Changes the noise pattern and the weather (regenerates the textures).</summary>
    public int Seed { get; set; } = 1337;

    // ---- randomness ------------------------------------------------------------------------------

    /// <summary>
    /// How much the sky varies from place to place (0 = the same cover and <see cref="CloudType"/> everywhere,
    /// 1 = clear patches next to thick, towering clouds and flat sheets): random weather from a noise field that never repeats.
    /// </summary>
    public float Variation { get; set; } = 0.6f;

    /// <summary>How fast the weather and the cloud shapes change by themselves (0 = they only drift with the wind).</summary>
    public float Evolution { get; set; } = 1f;

    /// <summary>Size in metres of the weather pattern (bigger = larger cloudy and clear regions).</summary>
    public float WeatherSize { get; set; } = 40000f;

    // ---- motion ----------------------------------------------------------------------------------

    /// <summary>Wind direction on the ground plane (x = east, y = south).</summary>
    public Vector2 WindDirection { get; set; } = new(1f, 0.25f);

    /// <summary>Wind speed in metres per second (0 freezes the clouds).</summary>
    public float WindSpeed { get; set; } = 12f;

    // ---- lighting --------------------------------------------------------------------------------

    /// <summary>Strength of the sun's light on the clouds.</summary>
    public float SunIntensity { get; set; } = 1.8f;

    /// <summary>Strength of the sky's ambient light on the clouds (their shaded sides).</summary>
    public float AmbientIntensity { get; set; } = 1.5f;

    /// <summary>Forward scattering of the cloud droplets: higher gives a brighter silver lining towards the sun.</summary>
    public float Anisotropy { get; set; } = 0.6f;

    /// <summary>Colour multiplier for the clouds (sRGB).</summary>
    public Color4 Tint { get; set; } = Color4.White;

    /// <summary>Fades distant clouds into the sky (per metre; 0 = no fade).</summary>
    public float Haze { get; set; } = 2e-5f;

    // ---- quality ---------------------------------------------------------------------------------

    /// <summary>
    /// Smaller billows on the edges ("cauliflower" outlines), a bright rim where the sun comes through them and cooler
    /// shaded sides. Costs frames per second, mostly with many clouds close to the camera.
    /// </summary>
    public bool FineDetail { get; set; }

    /// <summary>Samples along a view ray looking straight up. More = smoother, slower.</summary>
    public int Steps { get; set; } = 32;

    /// <summary>The most samples along a long ray grazing the horizon (it crosses many kilometres of cloud).</summary>
    public int MaxSteps { get; set; } = 96;

    /// <summary>Samples along each ray towards the sun (cloud self-shadowing).</summary>
    public int LightSteps { get; set; } = 6;

    /// <summary>Clouds further away than this are not rendered.</summary>
    public float MaxDistance { get; set; } = 100000f;

    /// <summary>
    /// Ray-marches the clouds of the main view at half resolution and blends each frame with the previous ones
    /// (reprojected as the camera turns): about four times cheaper, which pays for more samples, and smooth instead of
    /// grainy. Off: every pixel of the sky marches its own clouds each frame.
    /// </summary>
    public bool HalfResolution { get; set; } = true;

    /// <summary>Weight of the new frame in the half-resolution accumulation: lower = smoother, slower to follow fast changes.</summary>
    public float TemporalBlend { get; set; } = 0.12f;

    /// <summary>Moves the clouds with the wind. Called by <see cref="PhysicalSky.Update"/>.</summary>
    public void Update(float deltaTime)
    {
        var wind = WindDirection.LengthSquared > 1e-6f ? Vector2.Normalize(WindDirection) : Vector2.Zero;
        _offset += new Vector3(wind.X, 0f, wind.Y) * (WindSpeed * deltaTime);
        _time += deltaTime;
    }

    /// <summary>Size of the shape noise (the detail noise is half as big).</summary>
    private const int ShapeTexels = 128;

    /// <summary>Changes every frame: offsets the jitter of the ray march, so the temporal passes average it away.</summary>
    internal float FrameNoise { get; private set; }

    /// <summary>Called once per frame of the main view (golden-ratio sequence: well spread over any run of frames).</summary>
    internal void NextFrame() => FrameNoise = (FrameNoise + 0.618034f) % 1f;

    /// <summary>
    /// The result of the half-resolution cloud pass for the main view (0 = none: the sky marches its clouds itself),
    /// and the size of the target the sky is drawn into. Set by the renderer around the main sky draw only.
    /// </summary>
    internal int BufferTexture { get; set; }
    internal Vector2 BufferScreen { get; set; }

    /// <summary>The texture unit of the cloud pass result in the sky shader (rebound per object by the lit shader, so free here).</summary>
    private const int BufferUnit = 15;

    /// <summary>Uploads the cloud parameters and binds the noise textures used by sky.frag (and clouds.frag).</summary>
    internal void SetUniforms(Shader shader, Vector3 cameraPosition, Sun? sun, Vector3 skyAmbient, Vector3 groundAlbedo)
    {
        if (!Enabled)
        {
            shader.SetBool("uClouds", false);
            return;
        }

        SetField(shader);
        _detail!.Bind(TextureUnit.Texture6);

        var tint = MathUtil.ToLinear(Tint);
        var sunLight = sun is { Enabled: true }
            ? MathUtil.ToLinear(sun.Color) * sun.AtmosphericTint * SunIntensity * (1f - 0.75f * Storm)
            : Vector3.Zero;
        var ambient = skyAmbient * AmbientIntensity * (1f - 0.7f * Storm);
        // The ground lit by the sun and the sky sends a little of it back up onto the cloud bases
        float sunHeight = MathF.Max(sun?.DirectionToSun.Y ?? 0f, 0f);
        var groundLight = groundAlbedo * (sunLight * (sunHeight / MathF.PI) + ambient * 0.5f) * 0.5f;

        shader.SetBool("uClouds", true);
        shader.SetInt("uCloudDetail", 6);
        shader.SetVector3("uCameraPos", cameraPosition);
        shader.SetFloat("uCloudDetailTiling", DetailTiling);
        shader.SetFloat("uCloudDetailStrength", Math.Clamp(DetailStrength, 0f, 0.95f));
        float finer = Stretch;   // a taller layer needs more samples, or its clouds turn faint
        int steps = Math.Clamp((int)(Steps * QualityScale * finer), 4, 128);
        shader.SetInt("uCloudSteps", steps);
        shader.SetInt("uCloudMaxSteps", Math.Clamp((int)(MaxSteps * QualityScale * finer), steps, 256));
        shader.SetInt("uCloudLightSteps", Math.Clamp((int)(LightSteps * QualityScale + 0.5f), 1, 12));
        shader.SetVector3("uCloudSunColor", sunLight * tint);
        shader.SetVector3("uCloudAmbient", ambient * tint);
        shader.SetVector3("uCloudGroundLight", groundLight * tint);
        shader.SetFloat("uCloudAnisotropy", Math.Clamp(Anisotropy, 0f, 0.95f));
        shader.SetFloat("uCloudMaxDistance", MaxDistance);
        shader.SetFloat("uCloudHaze", Haze);
        shader.SetFloat("uCloudShapeTexels", ShapeTexels);
        shader.SetBool("uCloudFine", FineDetail);
        shader.SetFloat("uCloudFrameNoise", FrameNoise);

        bool buffered = BufferTexture != 0;
        shader.SetBool("uCloudBuffered", buffered);
        if (buffered)
        {
            GL.ActiveTexture(TextureUnit.Texture0 + BufferUnit);
            GL.BindTexture(TextureTarget.Texture2D, BufferTexture);
            shader.SetInt("uCloudBuffer", BufferUnit);
            shader.SetVector2("uCloudBufferScreen", BufferScreen);
        }
    }

    /// <summary>Uploads the cloud shadow parameters used by lit.frag (the shape texture goes on unit 5, as for the sky).</summary>
    internal void SetShadowUniforms(Shader shader) => SetFieldUniforms(shader, CastShadows && ShadowStrength > 0f);

    /// <summary>Same as <see cref="SetShadowUniforms"/> but for the god-ray mask (always on while the clouds are).</summary>
    internal void SetOcclusionUniforms(Shader shader) => SetFieldUniforms(shader, true);

    private void SetFieldUniforms(Shader shader, bool wanted)
    {
        bool on = Enabled && wanted;
        shader.SetBool("uCloudShadows", on);
        if (!on) return;
        SetField(shader);
        shader.SetFloat("uCloudShadowStrength", Math.Clamp(ShadowStrength + (1f - ShadowStrength) * Storm, 0f, 1f));
    }

    /// <summary>The cloud field of cloud_field.glsl: its textures, shape and weather.</summary>
    private void SetField(Shader shader)
    {
        EnsureTextures();
        _shape!.Bind(TextureUnit.Texture5);
        _weather!.Bind(TextureUnit.Texture0 + WeatherUnit);
        shader.SetInt("uCloudShape", 5);
        shader.SetInt("uCloudWeather", WeatherUnit);
        shader.SetFloat("uCloudMin", EffectiveAltitude);
        shader.SetFloat("uCloudStorm", Storm);
        shader.SetFloat("uCloudMax", EffectiveAltitude + MathF.Max(Thickness * (1f + 0.2f * Storm), 1f));
        shader.SetFloat("uCloudStretch", Stretch);
        shader.SetFloat("uCloudCoverage", Math.Clamp(Coverage + (1.35f - Coverage) * Storm, 0f, 1.5f));
        shader.SetFloat("uCloudDensity", Density * (1f + 2f * Storm));   // storm clouds are thicker and darker
        shader.SetFloat("uCloudShapeScale", 1f / MathF.Max(ShapeSize, 1f));
        shader.SetVector3("uCloudOffset", _offset);
        shader.SetFloat("uCloudTime", _time);
        shader.SetFloat("uCloudEvolution", MathF.Max(Evolution, 0f));
        shader.SetFloat("uCloudWeatherScale", 1f / MathF.Max(WeatherSize, 100f));
        shader.SetFloat("uCloudVariation", Math.Clamp(Variation, 0f, 1f));
        shader.SetFloat("uCloudType", Math.Clamp(CloudType, 0f, 1f));
    }

    private void EnsureTextures()
    {
        if (_shape != null && _detail != null && _weather != null && _builtSeed == Seed) return;

        _shape?.Dispose();
        _detail?.Dispose();
        _weather?.Dispose();
        var watch = Stopwatch.StartNew();
        _shape = Texture3D.FromRgba(CloudNoise.Shape(ShapeTexels, Seed), ShapeTexels);
        _detail = Texture3D.FromRgba(CloudNoise.Detail(ShapeTexels / 2, Seed + 100), ShapeTexels / 2);
        // Random weather: coverage, cloud type and a finer coverage octave, sampled at kilometre scale.
        _weather = Texture.FromPixels(CloudNoise.Weather(256, Seed + 200), 256, 256, "cloud weather", srgb: false);
        _builtSeed = Seed;
        Log.Info($"Cloud noise generated in {watch.ElapsedMilliseconds} ms.");
    }

    /// <summary>The texture unit of the weather map (one no other pass samples from).</summary>
    private const int WeatherUnit = 14;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shape?.Dispose();
        _detail?.Dispose();
        _weather?.Dispose();
    }
}
