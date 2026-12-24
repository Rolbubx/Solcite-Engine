using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>The four bones that move a vertex and how much each does (weights add up to 1). Bone numbers index <see cref="MeshSkin.BoneNodes"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct VertexSkin
{
    public Vector4 Bones;
    public Vector4 Weights;

    public static readonly int SizeInBytes = Marshal.SizeOf<VertexSkin>();
}

/// <summary>How a mesh follows a skeleton.</summary>
public sealed class MeshSkin
{
    /// <summary>The most bones one mesh can use (the size of the array the shaders skin with).</summary>
    public const int MaxBones = 128;

    public MeshSkin(VertexSkin[] vertices, int[] boneNodes, Matrix4[] boneOffsets)
    {
        if (boneNodes.Length != boneOffsets.Length) throw new ArgumentException("A bone needs a node and an offset.");
        if (boneNodes.Length > MaxBones) throw new ArgumentException($"A mesh can use at most {MaxBones} bones.", nameof(boneNodes));
        Vertices = vertices;
        BoneNodes = boneNodes;
        BoneOffsets = boneOffsets;
    }

    /// <summary>One entry per mesh vertex.</summary>
    public VertexSkin[] Vertices { get; }

    /// <summary>The skeleton node each bone of this mesh follows.</summary>
    public int[] BoneNodes { get; }

    /// <summary>Takes a vertex from the model's rest shape into the space of its bone (the inverse of the bone's rest pose).</summary>
    public Matrix4[] BoneOffsets { get; }

    private Aabb[]? _boxes;

    /// <summary>For each bone, the box around the vertices it moves, in the rest shape (not valid for a bone that moves none).</summary>
    internal Aabb[] Boxes(ReadOnlySpan<Vertex> vertices)
    {
        if (_boxes != null) return _boxes;
        var boxes = new Aabb[BoneNodes.Length];
        Array.Fill(boxes, Aabb.Empty);
        for (int v = 0; v < Vertices.Length; v++)
            for (int i = 0; i < 4; i++)
                if (Vertices[v].Weights[i] > 0f)
                {
                    ref var box = ref boxes[(int)(Vertices[v].Bones[i] + 0.5f)];
                    box = box.Encapsulate(vertices[v].Position);
                }
        return _boxes = boxes;
    }

    /// <summary>The mesh was edited: work the boxes out again.</summary>
    internal void ForgetBoxes() => _boxes = null;
}
