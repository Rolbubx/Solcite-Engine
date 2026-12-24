using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// One shape a mesh can take (a smile, a closed eye): how far it moves each vertex it touches. Shared by every object using
/// the model; how much of it an object shows is in its <see cref="SkeletonPose"/>.
/// </summary>
internal sealed class BlendShape
{
    private readonly int[] _vertices;
    private readonly Vector3[] _positions, _normals;

    /// <param name="positions">For every vertex of the mesh, what the shape adds to its position.</param>
    /// <param name="normals">The same for its normal.</param>
    public BlendShape(string name, float defaultWeight, Vector3[] positions, Vector3[] normals)
    {
        if (positions.Length != normals.Length) throw new ArgumentException("A shape needs a position and a normal for each vertex.");
        Name = name;
        DefaultWeight = defaultWeight;
        VertexCount = positions.Length;

        // A shape of a face leaves most of it alone: only what moves is kept
        float largest = 0f;
        foreach (var p in positions) largest = MathF.Max(largest, p.LengthSquared);
        Reach = MathF.Sqrt(largest);
        _vertices = Enumerable.Range(0, positions.Length).Where(v => positions[v].LengthSquared > largest * 1e-10f || normals[v].LengthSquared > 1e-6f).ToArray();
        _positions = _vertices.Select(v => positions[v]).ToArray();
        _normals = _vertices.Select(v => normals[v]).ToArray();
    }

    public string Name { get; }

    /// <summary>How much of it the model shows as it was made (nearly always 0).</summary>
    public float DefaultWeight { get; }

    public int VertexCount { get; }

    /// <summary>How far it moves the vertex it moves most.</summary>
    public float Reach { get; }

    /// <summary>How many vertices it moves.</summary>
    public int MovedCount => _vertices.Length;

    /// <summary>Moves <paramref name="positions"/>, one per vertex, by <paramref name="weight"/> times this shape.</summary>
    public void AddTo(System.Numerics.Vector3[] positions, float weight)
    {
        for (int i = 0; i < _vertices.Length; i++)
        {
            var by = _positions[i] * weight;
            positions[_vertices[i]] += new System.Numerics.Vector3(by.X, by.Y, by.Z);
        }
    }

    /// <summary>Adds <paramref name="weight"/> times this shape to <paramref name="sum"/>: two entries per vertex, position then normal.</summary>
    public void AddTo(Vector4[] sum, float weight)
    {
        for (int i = 0; i < _vertices.Length; i++)
        {
            int at = _vertices[i] * 2;
            sum[at].Xyz += _positions[i] * weight;
            sum[at + 1].Xyz += _normals[i] * weight;
        }
    }
}

/// <summary>
/// The shapes one mesh of one object shows. They are added up here, whatever their number, and the sum goes to the vertex
/// shaders in a buffer texture (<c>uShapes</c>), again only when a weight changed.
/// </summary>
internal sealed class ShapeMix : IDisposable
{
    /// <summary>The last texture unit every OpenGL 4.1 has: materials and the engine's own passes stay below.</summary>
    internal const int TextureUnitIndex = 79;

    private readonly Mesh _mesh;
    private readonly float[] _shown;
    private int _buffer, _texture;
    private bool _stale = true;
    private static bool _warned;

    public ShapeMix(Mesh mesh)
    {
        _mesh = mesh;
        Weights = new float[mesh.Shapes.Length];
        _shown = new float[mesh.Shapes.Length];
        Reset();
        Weights.CopyTo(_shown, 0);
    }

    /// <summary>What the animation asks for, one entry per shape of the mesh.</summary>
    public float[] Weights { get; }

    /// <summary>What is shown: <see cref="Weights"/>, but for those a script or the Inspector holds.</summary>
    public ReadOnlySpan<float> Shown => _shown;

    public void Reset()
    {
        for (int i = 0; i < Weights.Length; i++) Weights[i] = _mesh.Shapes[i].DefaultWeight;
    }

    /// <summary>Works out what is shown now; true if it changed.</summary>
    public bool Update(IReadOnlyDictionary<string, float> held)
    {
        bool changed = false;
        for (int i = 0; i < _shown.Length; i++)
        {
            float weight = held.Count > 0 && held.TryGetValue(_mesh.Shapes[i].Name, out float set) ? set : Weights[i];
            if (_shown[i] == weight) continue;
            _shown[i] = weight;
            changed = true;
        }
        _stale |= changed;
        return changed;
    }

    /// <summary>The sum of the shapes for every vertex the GPU has: two entries each, position then normal.</summary>
    internal Vector4[] Sum()
    {
        var sources = _mesh.ExtraSources;
        int count = _mesh.Vertices.Length;
        var sum = new Vector4[(count + sources.Length) * 2];
        for (int i = 0; i < _shown.Length; i++)
            if (_shown[i] != 0f) _mesh.Shapes[i].AddTo(sum, _shown[i]);
        for (int i = 0; i < sources.Length; i++)   // vertices only a level of detail has move like those they were made from
            (sum[(count + i) * 2], sum[(count + i) * 2 + 1]) = (sum[sources[i] * 2], sum[sources[i] * 2 + 1]);
        return sum;
    }

    /// <summary>Makes the sum ready for the next draw; false if there is none to add.</summary>
    public bool Bind()
    {
        bool any = false;
        foreach (float weight in _shown) any |= weight != 0f;
        if (!any) return false;

        if (_stale)
        {
            var sum = Sum();
            if (_texture == 0)
            {
                int most = GL.GetInteger(GetPName.MaxTextureBufferSize);
                if (sum.Length > most)
                {
                    if (!_warned) Log.Warn($"A mesh of {_mesh.Vertices.Length} vertices is too big for this graphics card to show its blend shapes.");
                    _warned = true;
                    return false;
                }
                _buffer = GL.GenBuffer();
                _texture = GL.GenTexture();
            }
            GL.BindBuffer(BufferTarget.TextureBuffer, _buffer);
            GL.BufferData(BufferTarget.TextureBuffer, sum.Length * Vector4.SizeInBytes, sum, BufferUsageHint.DynamicDraw);
            GL.BindBuffer(BufferTarget.TextureBuffer, 0);
        }
        GL.ActiveTexture(TextureUnit.Texture0 + TextureUnitIndex);
        GL.BindTexture(TextureTarget.TextureBuffer, _texture);
        if (_stale) GL.TexBuffer(TextureBufferTarget.TextureBuffer, SizedInternalFormat.Rgba32f, _buffer);
        GL.ActiveTexture(TextureUnit.Texture0);
        _stale = false;
        return true;
    }

    public void Dispose()
    {
        if (_texture != 0) GL.DeleteTexture(_texture);
        if (_buffer != 0) GL.DeleteBuffer(_buffer);
        _texture = _buffer = 0;
        _stale = true;
    }
}

/// <summary>The keys of a clip for the shapes of some parts of a model.</summary>
internal sealed class ShapeTrack
{
    /// <param name="parts">The model parts it moves (one mesh with several materials is several parts).</param>
    /// <param name="shapes">The shapes it moves, by their place in the mesh.</param>
    /// <param name="times">When each key is (seconds).</param>
    /// <param name="weights">For each key, a weight per shape of <paramref name="shapes"/>.</param>
    public ShapeTrack(int[] parts, int[] shapes, float[] times, float[][] weights) =>
        (Parts, Shapes, Times, Weights) = (parts, shapes, times, weights);

    public int[] Parts { get; }
    public int[] Shapes { get; }
    public float[] Times { get; }
    public float[][] Weights { get; }

    /// <summary>The weight of <c>Shapes[shape]</c> at a moment of the clip.</summary>
    public float Sample(int shape, float time)
    {
        int next = NodeTrack.Find(Times, time);
        if (next == 0) return Weights[0][shape];
        if (next >= Times.Length) return Weights[^1][shape];
        float span = Times[next] - Times[next - 1];
        return span <= 1e-9f ? Weights[next][shape] : MathHelper.Lerp(Weights[next - 1][shape], Weights[next][shape], (time - Times[next - 1]) / span);
    }
}
