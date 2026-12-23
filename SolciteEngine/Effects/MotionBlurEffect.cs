using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Effects;

/// <summary>
/// Smears the image along the camera's motion (turning, walking, flying) like a camera shutter that stays open for part
/// of the frame. Built from the depth buffer and last frame's camera, so only the camera's own movement blurs: moving
/// objects are not tracked. Needs no extra pass over the scene; skipped while the camera is still.
/// </summary>
public sealed class MotionBlurEffect : SinglePassEffect
{
    private Matrix4 _prevViewProj, _applyPrev;
    private bool _valid;
    private float _lastTime = float.NegativeInfinity;
    private float _frameScale = 1f;

    protected override string ShaderName => "fx_motionblur";

    /// <summary>Shutter: how much of the motion is blurred (0.5 = half the frame, like a 180 degree shutter).</summary>
    public float Intensity { get; set; } = 0.5f;

    /// <summary>The longest blur, as a fraction of the screen (stops a fast turn from smearing everything).</summary>
    public float MaxBlur { get; set; } = 0.06f;

    /// <summary>Taps along the blur: more is smoother but slower (4 .. 32).</summary>
    public int Samples { get; set; } = 12;

    public override bool ShouldRun(PostContext context)
    {
        var camera = context.Camera;
        var viewProj = camera.ViewMatrix * camera.UnjitteredProjectionMatrix;

        // Called once per frame: remember the previous camera for Apply, then move on to this one
        bool stale = !_valid || context.Time - _lastTime > 0.5f;
        _applyPrev = stale ? viewProj : _prevViewProj;
        _prevViewProj = viewProj;
        _valid = true;
        _lastTime = context.Time;

        // The blur is a length of the camera's path per frame; to keep the same look at any frame rate, it is
        // scaled to what a 60 fps frame would have (a faster frame moved less, so it is stretched, and the reverse)
        _frameScale = Math.Clamp(1f / 60f / MathF.Max(context.DeltaTime, 1e-3f), 0.25f, 4f);

        return Intensity > 0f && !stale && !viewProj.Equals(_applyPrev);
    }

    protected override void SetUniforms(Shader shader, PostContext context)
    {
        var camera = context.Camera;
        shader.SetMatrix4("uInvViewProj", Matrix4.Invert(camera.ViewMatrix * camera.ProjectionMatrix));
        shader.SetMatrix4("uViewProj", camera.ViewMatrix * camera.UnjitteredProjectionMatrix);
        shader.SetMatrix4("uPrevViewProj", _applyPrev);
        shader.SetFloat("uScale", Intensity * _frameScale);
        shader.SetFloat("uMaxBlur", MathF.Max(MaxBlur, 0.001f));
        shader.SetInt("uSamples", Math.Clamp(Samples, 4, 32));
    }
}
