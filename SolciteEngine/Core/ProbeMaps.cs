using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The GPU side of a <see cref="ReflectionProbe"/>: the raw capture (a cubemap with mips) and the filtered chain, where
/// mip level i holds the reflection of a surface of roughness i / (levels - 1).
/// </summary>
internal sealed class ProbeMaps : IDisposable
{
    // Direction and up vector of each cube face, in the order of TextureTarget.TextureCubeMapPositiveX + i
    private static readonly (Vector3 Direction, Vector3 Up)[] Faces =
    {
        (new(1, 0, 0), new(0, -1, 0)), (new(-1, 0, 0), new(0, -1, 0)),
        (new(0, 1, 0), new(0, 0, 1)), (new(0, -1, 0), new(0, 0, -1)),
        (new(0, 0, 1), new(0, -1, 0)), (new(0, 0, -1), new(0, -1, 0)),
    };

    private readonly int _fbo, _filterFbo, _depth;
    private bool _disposed;

    public int Resolution { get; }

    /// <summary>Number of filtered mip levels (the last one is the roughest).</summary>
    public int Levels { get; }

    public int Capture { get; }
    public int Filtered { get; }

    /// <summary>The raw capture's depth as a cubemap to read back (0 unless asked for).</summary>
    public int DepthTexture { get; }

    public ProbeMaps(int resolution, bool readableDepth = false)
    {
        Resolution = Math.Clamp(resolution, 32, 1024);
        Levels = Math.Max((int)MathF.Log2(Resolution) - 2, 2);   // down to 8 x 8

        Capture = CreateCube(Resolution, mips: true);
        Filtered = CreateCube(Resolution, mips: false);

        // The filtered chain is allocated level by level
        GL.BindTexture(TextureTarget.TextureCubeMap, Filtered);
        for (int level = 0; level < Levels; level++)
            for (int face = 0; face < 6; face++)
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, level, PixelInternalFormat.Rgba16f,
                    Math.Max(Resolution >> level, 1), Math.Max(Resolution >> level, 1), 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureBaseLevel, 0);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMaxLevel, Levels - 1);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);

        _fbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        if (readableDepth)
        {
            DepthTexture = GL.GenTexture();
            GL.BindTexture(TextureTarget.TextureCubeMap, DepthTexture);
            for (int face = 0; face < 6; face++)
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.DepthComponent24, Resolution, Resolution, 0,
                    PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        }
        else
        {
            _depth = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depth);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.DepthComponent24, Resolution, Resolution);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment,
                RenderbufferTarget.Renderbuffer, _depth);
        }
        _filterFbo = GL.GenFramebuffer();
    }

    private static int CreateCube(int size, bool mips)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, texture);
        if (mips)
            for (int face = 0; face < 6; face++)
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba16f, size, size, 0,
                    PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter,
            (int)(mips ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        return texture;
    }

    /// <summary>The view matrix of a cube face seen from <paramref name="position"/>.</summary>
    public static Matrix4 FaceView(int face, Vector3 position) =>
        Matrix4.LookAt(position, position + Faces[face].Direction, Faces[face].Up);

    /// <summary>Renders into one face of the raw capture: binds it, sizes the viewport and clears it.</summary>
    public void BeginFace(int face, Vector4 clearColor)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
            TextureTarget.TextureCubeMapPositiveX + face, Capture, 0);
        if (DepthTexture != 0)
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment,
                TextureTarget.TextureCubeMapPositiveX + face, DepthTexture, 0);
        GL.Viewport(0, 0, Resolution, Resolution);
        GL.ClearColor(clearColor.X, clearColor.Y, clearColor.Z, 1f);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
    }

    /// <summary>Builds the mips of the raw capture (the filter samples them to stay smooth with few taps).</summary>
    public void FinishCapture()
    {
        GL.BindTexture(TextureTarget.TextureCubeMap, Capture);
        GL.GenerateMipmap(GenerateMipmapTarget.TextureCubeMap);
    }

    /// <summary>Fills the filtered chain from the raw capture, one roughness per mip level (<paramref name="filter"/> is in use).</summary>
    public void Filter(Shader filter, int emptyVertexArray)
    {
        GL.Enable(EnableCap.TextureCubeMapSeamless);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _filterFbo);
        GL.BindVertexArray(emptyVertexArray);
        filter.Use();
        filter.SetInt("uSource", 0);
        filter.SetFloat("uSourceSize", Resolution);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.TextureCubeMap, Capture);

        for (int level = 0; level < Levels; level++)
        {
            int size = Math.Max(Resolution >> level, 1);
            GL.Viewport(0, 0, size, size);
            filter.SetFloat("uRoughness", level / (float)(Levels - 1));
            for (int face = 0; face < 6; face++)
            {
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                    TextureTarget.TextureCubeMapPositiveX + face, Filtered, level);
                filter.SetInt("uFace", face);
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
            }
        }
        GL.BindVertexArray(0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GL.DeleteTexture(Capture);
        GL.DeleteTexture(Filtered);
        GL.DeleteFramebuffer(_fbo);
        GL.DeleteFramebuffer(_filterFbo);
        if (_depth != 0) GL.DeleteRenderbuffer(_depth);
        if (DepthTexture != 0) GL.DeleteTexture(DepthTexture);
    }
}
