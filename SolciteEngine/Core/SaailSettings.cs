// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
namespace SolciteEngine.Core;

/// <summary>How finely <see cref="SaailSettings"/> covers the scene, and how much of each frame it may use.</summary>
public enum SaailQuality
{
    Low,
    Medium,
    High,
}

/// <summary>How <see cref="SaailSettings"/> finds the light at the points on screen.</summary>
public enum SaailMode
{
    /// <summary>SAAIL: the light of the probes, and short rays for what lies between them.</summary>
    Standard,
    /// <summary>
    /// ASAIL (Advanced Solcite Approximate Indirect Lighting): rays through the scene's triangles, as far as they go. Finer and
    /// truer, and dearer. Needs OpenGL 4.3; <see cref="Standard"/> is used where there is none.
    /// </summary>
    Advanced,
}

/// <summary>
/// SAAIL (Solcite Adaptive Approximate Indirect Lighting): real-time bounced light around the camera, with nothing to bake
/// and no box to place. Part of a scene's Volume, next to the tone mapping: <c>post.Set("Saail", "Enabled", true)</c>, or
/// <c>Game.Saail.Enabled = true</c> from a script. While it is on, the scene's <see cref="IrradianceVolume"/>s are not used.
/// See <see cref="SaailGrids"/> for how it works.
/// </summary>
public sealed class SaailSettings
{
    /// <summary>The name of these settings in <see cref="PostProcess.Set"/> and in a scene's Volume.</summary>
    internal const string Name = "Saail";

    public const float MinDistance = 20f, MaxDistance = 1000f;

    public bool Enabled { get; set; }

    /// <summary>Standard (SAAIL), or Advanced (ASAIL), whose rays meet the scene's real triangles.</summary>
    public SaailMode Mode { get; set; } = SaailMode.Standard;

    /// <summary>Brightness of the indirect light in the view (bounces are always gathered at 1).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>Probes per grid, and time spent on them each frame.</summary>
    public SaailQuality Quality { get; set; } = SaailQuality.Medium;

    /// <summary>
    /// How far from the camera the light reaches, in metres; beyond, surfaces keep the sky's ambient light. The probes are
    /// spread over it, so a shorter distance also gives finer light.
    /// </summary>
    public float Distance { get; set; } = 100f;

    /// <summary>
    /// Adds what lies between the probes: light and shade where things touch or stand close together, from short rays that
    /// leave every point on screen. Off: the light of the probes alone, and none of the cost. Needs OpenGL 4.3.
    /// Not used with <see cref="SaailMode.Advanced"/>, whose rays do this too.
    /// </summary>
    public bool Detail { get; set; } = true;
}
