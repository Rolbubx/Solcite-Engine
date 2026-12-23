// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The TriangleScene debug view: the scene as rays through its triangles find it, and what such rays cost on this GPU. They
/// are sent from half as many points across and down as the picture has pixels, as ASAIL is to do.
/// </summary>
internal sealed class TriangleView : IDisposable
{
    private const int HdPoints = 960 * 540;   // half of 1920 x 1080 each way

    private readonly TriangleScene _scene;
    private readonly Shader _trace, _show;
    private readonly GpuTimer _firstTimer = new(), _bounceTimer = new();
    private readonly int _hits = GL.GenTexture(), _more = GL.GenTexture();
    private Vector2i _size;
    private float _first, _bounce;   // milliseconds

    public TriangleView(string directory, TriangleScene scene)
    {
        _scene = scene;
        _trace = Shader.Compute(Path.Combine(directory, "triangle_view.comp"));
        _show = new Shader(Path.Combine(directory, "field_view.vert"), Path.Combine(directory, "triangle_view.frag"));
    }

    /// <summary>What is measured, line by line for the screen.</summary>
    public string[] Report
    {
        get
        {
            float hd = _bounce * HdPoints / Math.Max(_size.X * _size.Y, 1);
            string scene = FormattableString.Invariant(
                $"{_scene.TriangleCount:N0} triangles in {_scene.InstanceCount} parts, {_scene.Bytes / 1048576f:0} MB, CPU {_scene.UpdateTime:0.00} ms");
            if (_scene.Pending > 0) scene += $", {_scene.Pending} still to come";
            if (_bounce == 0f) return new[] { "Measuring the GPU...", scene };
            return new[]
            {
                FormattableString.Invariant($"Bounce rays at 1080p: about {hd:0.0} ms"),
                FormattableString.Invariant($"GPU at {_size.X}x{_size.Y}: camera rays {_first:0.00} ms, bounce rays {_bounce:0.00} ms"),
                scene,
            };
        }
    }

    /// <summary>Traces and draws over the whole of the bound framebuffer, with depth. An empty vertex array must be bound.</summary>
    public void Draw(Camera camera, int width, int height)
    {
        Resize(new Vector2i((width + 1) / 2, (height + 1) / 2));
        while (_firstTimer.TryRead(out float ms, out _)) _first += (ms - _first) * (_first == 0f ? 1f : 0.05f);
        while (_bounceTimer.TryRead(out float ms, out _)) _bounce += (ms - _bounce) * (_bounce == 0f ? 1f : 0.05f);

        var view = camera.ViewMatrix;
        view.Row3 = Vector4.UnitW;   // directions only, as in Renderer.DrawField
        var fromClip = Matrix4.Invert(view * camera.ProjectionMatrix);
        _trace.Use();
        _trace.SetMatrix4("uFromClip", fromClip);
        _trace.SetVector3("uViewPos", camera.Position);
        _scene.Bind(_trace);
        GL.BindImageTexture(0, _hits, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rgba32f);
        GL.BindImageTexture(1, _more, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rg32f);
        Run(_firstTimer, bounce: false);
        Run(_bounceTimer, bounce: true);
        GL.BindImageTexture(0, 0, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rgba32f);
        GL.BindImageTexture(1, 0, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rg32f);
        TriangleScene.Unbind();

        _show.Use();
        _show.SetMatrix4("uFromClip", fromClip);
        _show.SetMatrix4("uViewProjection", camera.ViewMatrix * camera.ProjectionMatrix);
        _show.SetVector3("uViewPos", camera.Position);
        _show.SetVector2("uScreen", new Vector2(width, height));
        _show.SetInt("uHits", 0);
        _show.SetInt("uMore", 1);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _more);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _hits);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

        void Run(GpuTimer timer, bool bounce)
        {
            _trace.SetBool("uBounce", bounce);
            timer.Begin();
            GL.DispatchCompute((_size.X + 7) / 8, (_size.Y + 7) / 8, 1);
            timer.End(1);
            GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);
        }
    }

    private void Resize(Vector2i size)
    {
        if (_size == size) return;
        _size = size;
        _first = _bounce = 0f;
        foreach (var (texture, format, layout) in new[]
                 { (_hits, PixelInternalFormat.Rgba32f, PixelFormat.Rgba), (_more, PixelInternalFormat.Rg32f, PixelFormat.Rg) })
        {
            GL.BindTexture(TextureTarget.Texture2D, texture);
            GL.TexImage2D(TextureTarget.Texture2D, 0, format, size.X, size.Y, 0, layout, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        }
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    public void Dispose()
    {
        _trace.Dispose();
        _show.Dispose();
        _firstTimer.Dispose();
        _bounceTimer.Dispose();
        GL.DeleteTexture(_hits);
        GL.DeleteTexture(_more);
    }
}
