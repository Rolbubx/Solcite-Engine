using OpenTK.Mathematics;

namespace SolciteEngine.Core;

// Texture layers. Each grid point has a weight per layer; what they leave over shows the painted colour. The vertex colour
// follows the average colour of the textures painted there, which is what bounced light and the other passes go by.
public sealed partial class Terrain
{
    /// <summary>The most texture layers one terrain can hold.</summary>
    public const int MaxLayers = 8;

    private readonly List<TerrainLayer> _layers = new(TerrainLayer.Defaults);
    private readonly float[] _weights;   // MaxLayers per grid point

    /// <summary>The textures this terrain can be painted with.</summary>
    public IReadOnlyList<TerrainLayer> Layers => _layers;

    /// <summary>True when a texture is painted somewhere.</summary>
    public bool HasTextures { get; private set; }

    /// <summary>Goes up when the weights or the layers change: what the graphics card holds is then out of date.</summary>
    internal int WeightsVersion { get; private set; } = 1;
    internal int LayersVersion { get; private set; } = 1;

    internal TerrainLayerTextures? GpuLayers;

    /// <summary>True when the layers are not those of a new terrain (the scene file then lists them).</summary>
    internal bool HasOwnLayers => !_layers.SequenceEqual(TerrainLayer.Defaults);

    /// <summary>Changes a layer's name, image or tile size. What was painted with it shows the new image.</summary>
    public void SetLayer(int index, TerrainLayer layer)
    {
        var old = _layers[index];
        if (old == layer) return;
        if (!string.Equals(old.Texture, layer.Texture, StringComparison.OrdinalIgnoreCase))
        {
            if (HasTextures)
            {
                var change = TerrainTextures.Get(layer.Texture).Average - TerrainTextures.Get(old.Texture).Average;
                for (int i = 0; i < _stride * _stride; i++)
                {
                    float w = _weights[i * MaxLayers + index];
                    if (w <= 0f) continue;
                    ref var color = ref Vertices[i].Color;
                    color.X = Math.Clamp(color.X + change.X * w, 0f, 1f);
                    color.Y = Math.Clamp(color.Y + change.Y * w, 0f, 1f);
                    color.Z = Math.Clamp(color.Z + change.Z * w, 0f, 1f);
                }
                Apply();
            }
        }
        _layers[index] = layer;
        LayersVersion++;
    }

    /// <summary>Adds a layer and returns its number.</summary>
    public int AddLayer(TerrainLayer layer)
    {
        if (_layers.Count == MaxLayers) throw new InvalidOperationException($"A terrain holds at most {MaxLayers} texture layers.");
        _layers.Add(layer);
        LayersVersion++;
        return _layers.Count - 1;
    }

    /// <summary>Takes a layer away. Where it was painted, its colour stays.</summary>
    public void RemoveLayer(int index)
    {
        _layers.RemoveAt(index);
        for (int i = 0; i < _stride * _stride; i++)
        {
            int at = i * MaxLayers;
            for (int l = index; l < MaxLayers - 1; l++) _weights[at + l] = _weights[at + l + 1];
            _weights[at + MaxLayers - 1] = 0f;
        }
        LayersVersion++;
        WeightsChanged();
    }

    /// <summary>Replaces all the layers (loading, undo). Colours and weights are left as they are.</summary>
    internal void SetLayers(IEnumerable<TerrainLayer> layers)
    {
        _layers.Clear();
        _layers.AddRange(layers.Take(MaxLayers));
        LayersVersion++;
    }

    /// <summary>
    /// Paints the texture of layer <paramref name="layer"/> under the brush. Call <see cref="Apply"/> afterwards. Painting a
    /// colour (<see cref="Paint"/>) over it takes the texture away again.
    /// </summary>
    public void PaintTexture(Vector3 center, float radius, int layer, float strength, float deltaTime)
    {
        if (layer < 0 || layer >= _layers.Count)
            throw new ArgumentOutOfRangeException(nameof(layer), $"This terrain has layers 0 to {_layers.Count - 1}.");
        var average = new Vector4(TerrainTextures.Get(_layers[layer].Texture).Average, 1f);
        bool painted = false;
        ForEachInBrush(center, radius, (x, z, weight, _, _) =>
        {
            int i = z * _stride + x;
            float t = Math.Clamp(weight * strength * deltaTime, 0f, 1f);
            for (int l = 0; l < MaxLayers; l++)
            {
                ref float w = ref _weights[i * MaxLayers + l];
                w += ((l == layer ? 1f : 0f) - w) * t;
            }
            ref var vertex = ref Vertices[i];
            vertex.Color = Vector4.Lerp(vertex.Color, average, t);
            painted = true;
        });
        if (!painted) return;
        HasTextures = true;
        WeightsVersion++;
    }

    /// <summary>The layer that shows most at (x, z), or -1 where it is mostly plain colour (footstep sounds, for one).</summary>
    public int GetLayerAt(float worldX, float worldZ)
    {
        int x = Math.Clamp((int)MathF.Round((worldX - Object.Position.X + Width * 0.5f) / CellWidth), 0, Resolution);
        int z = Math.Clamp((int)MathF.Round((worldZ - Object.Position.Z + Depth * 0.5f) / CellDepth), 0, Resolution);
        int at = (z * _stride + x) * MaxLayers, best = -1;
        float most = 0f, total = 0f;
        for (int l = 0; l < _layers.Count; l++)
        {
            float w = _weights[at + l];
            total += w;
            if (w > most) (best, most) = (l, w);
        }
        return total >= 0.5f ? best : -1;
    }

    /// <summary>How much of layer <paramref name="layer"/> the grid point shows (0..1).</summary>
    internal float GetWeight(int x, int z, int layer) => _weights[(z * _stride + x) * MaxLayers + layer];

    private void FadeTextures(int i, float t)
    {
        if (!HasTextures) return;
        for (int l = 0; l < MaxLayers; l++) _weights[i * MaxLayers + l] *= 1f - t;
    }

    private void WeightsChanged()
    {
        HasTextures = false;
        foreach (float w in _weights)
            if (w >= 0.5f / 255f) { HasTextures = true; break; }
        WeightsVersion++;
    }

    /// <summary>One byte per layer per grid point, or null when nothing is painted with a texture.</summary>
    internal byte[]? WeightBytes()
    {
        if (!HasTextures) return null;
        var bytes = new byte[_weights.Length];
        bool any = false;
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(Math.Clamp(_weights[i], 0f, 1f) * 255f + 0.5f);
            any |= bytes[i] != 0;
        }
        return any ? bytes : null;
    }

    internal void ImportWeights(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) Array.Clear(_weights);
        else
        {
            if (bytes.Length != _weights.Length)
                throw new ArgumentException($"Expected {_weights.Length} texture weights but got {bytes.Length}.");
            for (int i = 0; i < bytes.Length; i++) _weights[i] = bytes[i] / 255f;
        }
        WeightsChanged();
    }
}
