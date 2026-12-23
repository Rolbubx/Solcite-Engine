using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The node hierarchy of an imported model (bones, and the rigid parts that move with them), in the pose it was modelled
/// in. Parents always come before their children. Shared by every object using the model; the pose of one object is a
/// <see cref="SkeletonPose"/>.
/// </summary>
public sealed class Skeleton
{
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public Skeleton(string[] names, int[] parents, Matrix4[] bindLocal)
    {
        if (names.Length != parents.Length || names.Length != bindLocal.Length) throw new ArgumentException("Mismatched skeleton arrays.");
        Names = names;
        Parents = parents;
        BindLocal = bindLocal;
        BindPosition = new Vector3[names.Length];
        BindRotation = new Quaternion[names.Length];
        BindScale = new Vector3[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            if (parents[i] >= i) throw new ArgumentException("A node must come after its parent.");
            Decompose(bindLocal[i], out BindPosition[i], out BindRotation[i], out BindScale[i]);
            _index.TryAdd(names[i], i);
        }
    }

    public int Count => Names.Length;

    /// <summary>Name of every node.</summary>
    public string[] Names { get; }

    /// <summary>Index of every node's parent (-1 for the root).</summary>
    public int[] Parents { get; }

    /// <summary>Every node's transform relative to its parent, as modelled.</summary>
    public Matrix4[] BindLocal { get; }

    public Vector3[] BindPosition { get; }
    public Quaternion[] BindRotation { get; }
    public Vector3[] BindScale { get; }

    /// <summary>The index of the node called <paramref name="name"/>, or -1.</summary>
    public int IndexOf(string name) => _index.TryGetValue(name, out int i) ? i : -1;

    /// <summary>Position, rotation and scale to a matrix (scale first, then rotate, then move: the engine's row-vector convention).</summary>
    public static Matrix4 Compose(Vector3 position, Quaternion rotation, Vector3 scale) =>
        Matrix4.CreateScale(scale) * Matrix4.CreateFromQuaternion(rotation) * Matrix4.CreateTranslation(position);

    public static void Decompose(Matrix4 m, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = m.ExtractTranslation();
        scale = m.ExtractScale();
        rotation = m.ExtractRotation(true);
    }
}
