using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// The clouds of the main view, ray-marched at half resolution (<see cref="CloudLayer.HalfResolution"/>): each frame
/// marches with a new jitter (clouds.frag), then is blended with the previous result reprojected by the camera's
/// rotation (clouds_resolve.frag). The sky shader lays the accumulated result over the sky. Mirrors and probes still
/// march their small images themselves.
/// </summary>
internal sealed class CloudPass : IDisposable
{
    private readonly Shader _march, _resolve;
    private readonly Mesh _quad = Primitives.Quad();
    private Framebuffer? _current;
    private readonly Framebuffer?[] _history = new Framebuffer?[2];
    private int _write;
    private bool _valid;
    private Matrix4 _prevViewProj;
    private Vector3 _prevCamera;
    private double _lastTime = double.NegativeInfinity;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private bool _disposed;

    public CloudPass(string shaderDirectory)
    {
        string vert = Path.Combine(shaderDirectory, "post.vert");
        _march = new Shader(vert, Path.Combine(shaderDirectory, "clouds.frag"));
        _resolve = new Shader(vert, Path.Combine(shaderDirectory, "clouds_resolve.frag"));
    }

    /// <summary>The accumulated clouds (rgb scattered light, a transmittance) of the last <see cref="Render"/>.</summary>
    public int Texture => _history[1 - _write]?.ColorTexture ?? 0;

    /// <summary>
    /// Marches and accumulates the clouds seen by <paramref name="camera"/> (its unjittered projection) into a buffer
    /// of half the target's size. Leaves the framebuffer unbound: the caller binds its own target again.
    /// </summary>
    public void Render(PhysicalSky sky, CloudLayer clouds, Camera camera, Sun? sun, int width, int height)
    {
        int w = Math.Max(width / 2, 1), h = Math.Max(height / 2, 1);
        if (_current == null)
        {
            _current = Framebuffer.CreateColor(w, h, 0, hdr: true, DepthMode.None);
            _history[0] = Framebuffer.CreateColor(w, h, 0, hdr: true, DepthMode.None);
            _history[1] = Framebuffer.CreateColor(w, h, 0, hdr: true, DepthMode.None);
            _valid = false;
        }
        // The size changes with the dynamic resolution. The last result is kept and read at its old size, so the clouds do
        // not start over: each buffer is resized when it is next written.
        _current.Resize(w, h);
        _history[_write]!.Resize(w, h);

        // The history is stale after a pause (the clouds moved on) or a jump of the camera (another place, other clouds)
        double time = _clock.Elapsed.TotalSeconds;
        if (time - _lastTime > 2.0 || (camera.Position - _prevCamera).Length > 200f) _valid = false;
        _lastTime = time;
        _prevCamera = camera.Position;

        // The sky is at infinity: the view's rotation is all that moves it
        var view = new Matrix4(new Matrix3(camera.ViewMatrix));
        var viewProj = view * camera.UnjitteredProjectionMatrix;
        var invViewProj = Matrix4.Invert(viewProj);
        if (!_valid) _prevViewProj = viewProj;

        clouds.NextFrame();
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.DepthMask(false);

        // 1. this frame's march
        _current.Bind();
        _march.Use();
        sky.SetCloudPassUniforms(_march, camera.Position, sun);
        _march.SetBool("uCloudBuffered", false);
        _march.SetMatrix4("uInvViewProj", invViewProj);
        _march.SetFloat("uFrameNoise", clouds.FrameNoise);
        _march.SetFloat("uQuality", 1f);
        _quad.Draw();

        // 2. blended with the reprojected history
        int read = 1 - _write;
        _history[_write]!.Bind();
        _resolve.Use();
        _current.BindColorTexture(TextureUnit.Texture0);
        _history[read]!.BindColorTexture(TextureUnit.Texture1);
        _resolve.SetInt("uCurrent", 0);
        _resolve.SetInt("uHistory", 1);
        _resolve.SetMatrix4("uInvViewProj", invViewProj);
        _resolve.SetMatrix4("uPrevViewProj", _prevViewProj);
        _resolve.SetVector2("uTexel", new Vector2(1f / w, 1f / h));
        _resolve.SetFloat("uBlend", Math.Clamp(clouds.TemporalBlend, 0.02f, 1f));
        _resolve.SetBool("uValid", _valid);
        _quad.Draw();

        _prevViewProj = viewProj;
        _write = read;
        _valid = true;

        GL.DepthMask(true);
        GL.Enable(EnableCap.DepthTest);
    }

    /// <summary>Forgets the accumulated frames (the next one starts from scratch).</summary>
    public void Reset() => _valid = false;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _march.Dispose();
        _resolve.Dispose();
        _quad.Dispose();
        _current?.Dispose();
        _history[0]?.Dispose();
        _history[1]?.Dispose();
    }
}
