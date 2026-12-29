using OpenTK.Graphics.OpenGL4;

namespace SolciteEngine.Core;

/// <summary>
/// What the graphics card holds of a painted terrain: its layers' images in one array, and their weights per grid point in
/// another (four layers to a slice). Refreshed when the terrain is drawn and has changed.
/// </summary>
internal sealed class TerrainLayerTextures : IDisposable
{
    private const int WeightSlices = Terrain.MaxLayers / 4;

    private int _images, _weights;
    private int _layersVersion, _weightsVersion;
    private byte[] _slices = Array.Empty<byte>();

    /// <summary>Brings both arrays up to date and binds them.</summary>
    public void Bind(Terrain terrain, TextureUnit weights, TextureUnit images)
    {
        GL.ActiveTexture(images);
        if (_images == 0 || _layersVersion != terrain.LayersVersion) LoadImages(terrain);
        GL.BindTexture(TextureTarget.Texture2DArray, _images);
        GL.ActiveTexture(weights);
        if (_weights == 0 || _weightsVersion != terrain.WeightsVersion) LoadWeights(terrain);
        GL.BindTexture(TextureTarget.Texture2DArray, _weights);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private void LoadImages(Terrain terrain)
    {
        _layersVersion = terrain.LayersVersion;
        if (_images != 0) GL.DeleteTexture(_images);
        _images = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2DArray, _images);

        var layers = terrain.Layers;
        var images = layers.Select(l => TerrainTextures.Get(l.Texture)).ToArray();
        // The engine's own are 512; an image of the user's own gets 1024 if it has them
        int size = images.Any(i => Math.Max(i.Width, i.Height) > 512) ? 1024 : 512;
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        GL.TexImage3D(TextureTarget.Texture2DArray, 0, PixelInternalFormat.Srgb8Alpha8, size, size, Math.Max(layers.Count, 1), 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        for (int i = 0; i < images.Length; i++)
            GL.TexSubImage3D(TextureTarget.Texture2DArray, 0, 0, 0, i, size, size, 1, PixelFormat.Rgba, PixelType.UnsignedByte,
                TerrainTextures.Resized(images[i], size));
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2DArray);
        const TextureParameterName maxAnisotropy = (TextureParameterName)0x84FE;   // GL_TEXTURE_MAX_ANISOTROPY
        GL.GetFloat((GetPName)0x84FF, out float supported);
        if (supported > 1f) GL.TexParameter(TextureTarget.Texture2DArray, maxAnisotropy, Math.Min(8f, supported));
    }

    private void LoadWeights(Terrain terrain)
    {
        _weightsVersion = terrain.WeightsVersion;
        int side = terrain.Resolution + 1;
        bool first = _weights == 0;
        if (first) _weights = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2DArray, _weights);

        if (_slices.Length != side * side * 4 * WeightSlices) _slices = new byte[side * side * 4 * WeightSlices];
        for (int slice = 0; slice < WeightSlices; slice++)
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        for (int c = 0; c < 4; c++)
            _slices[((slice * side + z) * side + x) * 4 + c] = (byte)(Math.Clamp(terrain.GetWeight(x, z, slice * 4 + c), 0f, 1f) * 255f + 0.5f);

        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        if (first)
        {
            GL.TexImage3D(TextureTarget.Texture2DArray, 0, PixelInternalFormat.Rgba8, side, side, WeightSlices, 0,
                PixelFormat.Rgba, PixelType.UnsignedByte, _slices);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        }
        else
            GL.TexSubImage3D(TextureTarget.Texture2DArray, 0, 0, 0, 0, side, side, WeightSlices, PixelFormat.Rgba, PixelType.UnsignedByte, _slices);
    }

    public void Dispose()
    {
        if (_images != 0) GL.DeleteTexture(_images);
        if (_weights != 0) GL.DeleteTexture(_weights);
        _images = _weights = 0;
    }
}
