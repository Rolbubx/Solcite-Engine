using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The GPU side of an <see cref="IrradianceVolume"/> or of <see cref="SaailGrids"/>: a 3D texture holding, per probe, the light around it as spherical
/// harmonics of order 1 (four numbers per colour channel, one RGBA texel each). It is as wide and high as the grid and
/// three times as deep: the red coefficients of all probes, then the green ones, then the blue ones. The GPU's own
/// gi_probes.glsl reads them probe by probe. Below them, further layers hold how far the walls are from each probe: the mean
/// distance and mean squared distance in <see cref="OctSide"/> x <see cref="OctSide"/> directions (an octahedral map),
/// two directions per texel. A last layer holds how far each probe stands from its point of the grid (xyz) and whether it is
/// used (w = 1) or shut in (0), see <see cref="ProbePlacement"/>. All in one texture, so the lit shader needs no extra sampler.
/// </summary>
internal sealed class IrradianceMaps : IDisposable
{
    /// <summary>Directions along one side of a probe's distance map. The same in gi_probes.glsl and irradiance_distance.frag.</summary>
    public const int OctSide = 8;

    /// <summary>Layers of distances (two directions each), after the three colour channels.</summary>
    public const int DistanceLayers = OctSide * OctSide / 2;

    /// <summary>The layer of the probes' shifts. The same in gi_probes.glsl.</summary>
    public const int ShiftLayer = 3 + DistanceLayers;

    private readonly int _fbo;
    private bool _disposed;

    public Vector3i Counts { get; }
    public int Texture { get; }

    public IrradianceMaps(Vector3i counts)
    {
        Counts = counts;
        Texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture3D, Texture);
        GL.TexImage3D(TextureTarget.Texture3D, 0, PixelInternalFormat.Rgba16f, counts.X, counts.Y, counts.Z * (ShiftLayer + 1), 0,
            PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture3D, 0);
        _fbo = GL.GenFramebuffer();
    }

    /// <summary>
    /// Turns a probe's picture of its surroundings into its texels (<paramref name="project"/> is irradiance_project.frag,
    /// <paramref name="distance"/> irradiance_distance.frag).
    /// </summary>
    /// <param name="maxDistance">Distances are cut off here: nothing further matters to the probes' neighbourhood.</param>
    /// <param name="keep">Share of the old value that stays (0 replaces it).</param>
    public void Project(Shader project, Shader distance, ProbeMaps capture, float near, float far, float maxDistance,
        int emptyVertexArray, int x, int y, int z, float keep)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.Viewport(x, y, 1, 1);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        if (keep > 0f)
        {
            GL.Enable(EnableCap.Blend);
            GL.BlendColor(0f, 0f, 0f, 1f - keep);
            GL.BlendFunc(BlendingFactor.ConstantAlpha, BlendingFactor.OneMinusConstantAlpha);
        }
        else GL.Disable(EnableCap.Blend);

        project.Use();
        project.SetInt("uSource", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.TextureCubeMap, capture.Capture);
        GL.BindVertexArray(emptyVertexArray);
        Attach(3, layer: i => z + i * Counts.Z);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

        distance.Use();
        distance.SetInt("uDepth", 0);
        distance.SetFloat("uNear", near);
        distance.SetFloat("uFar", far);
        distance.SetFloat("uMaxDistance", maxDistance);
        GL.BindTexture(TextureTarget.TextureCubeMap, capture.DepthTexture);
        const int perDraw = 6;   // within the 8 draw buffers every GL 4.1 driver has
        for (int first = 0; first < DistanceLayers; first += perDraw)
        {
            Attach(Math.Min(perDraw, DistanceLayers - first), layer: i => z + (3 + first + i) * Counts.Z);
            distance.SetInt("uFirst", first);
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }
        GL.BindVertexArray(0);
        GL.Disable(EnableCap.Blend);
    }

    /// <summary>Stores where a probe stands: its shift from its point of the grid, or null when it is not used.</summary>
    public void SetShift(int x, int y, int z, Vector3? shift)
    {
        var texel = new Vector4(shift ?? Vector3.Zero, shift.HasValue ? 1f : 0f);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture3D, Texture);
        GL.TexSubImage3D(TextureTarget.Texture3D, 0, x, y, z + ShiftLayer * Counts.Z, 1, 1, 1, PixelFormat.Rgba, PixelType.Float, ref texel);
        GL.BindTexture(TextureTarget.Texture3D, 0);
    }

    /// <summary>Stores where every probe stands and its state at once (<see cref="SaailGrids.Shifts"/>).</summary>
    public void SetShifts(Vector4[] shifts)
    {
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture3D, Texture);
        GL.TexSubImage3D(TextureTarget.Texture3D, 0, 0, 0, ShiftLayer * Counts.Z, Counts.X, Counts.Y, Counts.Z, PixelFormat.Rgba, PixelType.Float, shifts);
        GL.BindTexture(TextureTarget.Texture3D, 0);
    }

    /// <summary>Makes layers of the texture the draw buffers 0..count-1.</summary>
    private void Attach(int count, Func<int, int> layer)
    {
        var buffers = new DrawBuffersEnum[count];
        for (int i = 0; i < count; i++)
        {
            GL.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + i, Texture, 0, layer(i));
            buffers[i] = DrawBuffersEnum.ColorAttachment0 + i;
        }
        GL.DrawBuffers(count, buffers);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GL.DeleteTexture(Texture);
        GL.DeleteFramebuffer(_fbo);
    }
}
