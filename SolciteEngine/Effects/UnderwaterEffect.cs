using SolciteEngine.Core;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Effects;

/// <summary>
/// What the camera sees from inside a <see cref="Water"/>: colours fade with distance (red first) into the haze of the water,
/// and it gets darker further down. Each pixel finds out for itself on which side of the waves it starts, so a camera half in
/// the water shows both, with the waterline across the picture. The colours are those of the water
/// (<see cref="Water.Absorption"/>, <see cref="Water.ShallowColor"/>, <see cref="Water.DeepColor"/>). While this effect is
/// on, the renderer also draws the surface from below; without it a water is hidden from there.
/// </summary>
public sealed class UnderwaterEffect : SinglePassEffect
{
    protected override string ShaderName => "fx_underwater";

    /// <summary>How thick the water is: multiplies what it absorbs (0.5 = see twice as far).</summary>
    public float Density { get; set; } = 1f;

    /// <summary>How quickly it gets darker further down, as a share of what the water absorbs along the view (0 = never).</summary>
    public float DepthDimming { get; set; } = 0.25f;

    /// <summary>How much the picture sways under water (0 = not at all).</summary>
    public float Distortion { get; set; } = 1f;

    /// <summary>How thick the waterline is when the camera is half in the water (0 = none).</summary>
    public float Waterline { get; set; } = 1f;

    public override bool ShouldRun(PostContext context) => context.Scene.WaterAroundCamera != null;

    /// <summary>
    /// The water the camera's near plane is in, or may be with these waves; null when it is clear of all of them.
    /// <paramref name="submerged"/>: no part of the picture is above it.
    /// </summary>
    internal static Water? Around(IEnumerable<Water> waters, Vector3 eye, float reach, out bool submerged)
    {
        submerged = false;
        Water? found = null;
        foreach (var water in waters)
        {
            if (!water.Enabled || water.UnderwaterDepth <= 0f || !water.Contains(eye.X, eye.Z)) continue;
            if (eye.Y < water.Level - water.UnderwaterDepth || (found != null && found.Level >= water.Level)) continue;
            float surface = water.GetHeightAt(eye.X, eye.Z);
            if (eye.Y - reach > surface + 0.05f + water.WaveHeight) continue;
            found = water;
            submerged = eye.Y + reach < surface - 0.05f - water.WaveHeight * 0.5f;
        }
        return found;
    }

    protected override void SetUniforms(Shader shader, PostContext context)
    {
        var scene = context.Scene;
        var camera = context.Camera;
        var water = scene.WaterAroundCamera!;

        shader.SetMatrix4("uInvViewProj", Matrix4.Invert(camera.ViewMatrix * camera.ProjectionMatrix));
        shader.SetVector3("uCameraPos", camera.Position);
        shader.SetVector3("uFront", camera.Front);
        shader.SetFloat("uNear", camera.Near);
        shader.SetFloat("uFar", camera.Far);
        shader.SetFloat("uTime", water.Time);

        shader.SetFloat("uLevel", water.Level);
        shader.SetFloat("uCrest", water.WaveHeight * 3f + MathF.Max(water.SurfHeight, 0f) + 0.1f);
        shader.SetVector4("uWaterRect", water.ReachHorizon
            ? new Vector4(camera.Position.X, camera.Position.Z, 1e6f, 1e6f)
            : new Vector4(water.Position.X, water.Position.Z, water.Size.X * 0.5f, water.Size.Y * 0.5f));
        shader.SetVector3("uAbsorption", water.Absorption * MathF.Max(Density, 0f));
        shader.SetVector3("uShallowColor", MathUtil.ToLinear(water.ShallowColor));
        shader.SetVector3("uDeepColor", MathUtil.ToLinear(water.DeepColor));
        shader.SetFloat("uDepthColorRate", water.DepthColorRate * MathF.Max(Density, 0f));
        shader.SetVector3("uLight", LightIn(scene));
        shader.SetFloat("uDimming", Math.Clamp(DepthDimming, 0f, 0.95f));
        shader.SetFloat("uDistortion", MathF.Max(Distortion, 0f));
        shader.SetFloat("uWaterline", MathF.Max(Waterline, 0f));

        // The waves the surface is drawn with, as fine as its nearest tiles
        var ocean = water.Ocean;
        shader.SetBool("uWaves", ocean != null);
        shader.SetInt("uOceanDisplacement", 2);
        if (ocean == null) return;
        shader.SetFloat("uPatchSize", ocean.PatchSize);
        shader.SetFloat("uOceanTexel", ocean.PatchSize / ocean.Size);
        shader.SetFloat("uSpacing", water.Spacing);
        shader.SetVector2("uGridOrigin", water.GridOrigin);
        context.BindTexture(TextureUnit.Texture2, ocean.DisplacementTexture);
    }

    /// <summary>The light the water scatters towards the eye: the sky's and a share of the sun's (as in water.frag).</summary>
    private static Vector3 LightIn(Scene scene)
    {
        var light = MathUtil.ToLinear(scene.AmbientColor) * scene.AmbientIntensity * scene.AmbientDim;
        if (scene.Sun is { IsEmitting: true } sun) light += sun.LightColor * scene.LightDim * MathF.Max(sun.DirectionToSun.Y, 0f) * 0.35f;
        return light;
    }
}
