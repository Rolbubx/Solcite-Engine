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
}
