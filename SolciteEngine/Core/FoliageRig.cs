using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// What the wind needs to know about a model's bones, worked out once from the pose it was modelled in: which nodes may
/// bend, how much each gives (thick bases little, thin tips a lot) and how far it is from the base.
/// </summary>
internal sealed class FoliageRig
{
    /// <summary>One bone the wind turns.</summary>
    internal readonly record struct Joint(
        int Node,
        float Weight,       // share of the whole bend this bone takes; along a branch the shares add up to about 1
        float Along,        // 0 at the base .. 1 at the farthest tip
        float Horizontal,   // 0 upright .. 1 level: how much it swings sideways too
        bool Tip,           // no bone beyond it: leaves flutter
        float Phase,        // so branches do not move in step
        Vector3 Direction); // along the bone, in model space

    public Joint[] Joints { get; }

    public FoliageRig(Model model)
    {
        var skeleton = model.Skeleton;
        if (skeleton == null) { Joints = Array.Empty<Joint>(); return; }

        int count = skeleton.Count;
        var isBone = new bool[count];
        foreach (var part in model.Parts)
            if (part.Mesh.Skin is { } skin)
                foreach (int node in skin.BoneNodes) isBone[node] = true;

        var position = new Vector3[count];
        var global = new Matrix4[count];
        var parentBone = new int[count];
        var above = new int[count];   // the nearest bone at or above each node (-1: none)
        float low = float.MaxValue, high = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            int parent = skeleton.Parents[i];
            global[i] = parent < 0 ? skeleton.BindLocal[i] : skeleton.BindLocal[i] * global[parent];
            position[i] = global[i].ExtractTranslation();
            parentBone[i] = parent < 0 ? -1 : above[parent];
            above[i] = isBone[i] ? i : parentBone[i];
            if (!isBone[i]) continue;
            low = MathF.Min(low, position[i].Y);
            high = MathF.Max(high, position[i].Y);
        }

        // Length of each bone (to its children; a tip is as long as the step that led to it) and distance from the base
        var toChildren = new Vector3[count];
        var childLength = new float[count];
        var children = new int[count];
        var along = new float[count];
        for (int i = 0; i < count; i++)
        {
            int p = parentBone[i];
            if (!isBone[i] || p < 0) continue;
            var step = position[i] - position[p];
            toChildren[p] += step;
            childLength[p] += step.Length;
            children[p]++;
            along[i] = along[p] + step.Length;
        }

        var length = new float[count];
        float reach = 0f;
        for (int i = 0; i < count; i++)
        {
            if (!isBone[i]) continue;
            int p = parentBone[i];
            length[i] = children[i] > 0 ? childLength[i] / children[i] : p >= 0 ? (position[i] - position[p]).Length : 0f;
            reach = MathF.Max(reach, along[i] + (children[i] == 0 ? length[i] : 0f));
        }

        var joints = new List<Joint>();
        var forks = new int[count];   // how many times the tree has branched below this bone
        for (int i = 0; i < count; i++)
        {
            if (!isBone[i]) continue;
            int p = parentBone[i];
            if (p >= 0) forks[i] = forks[p] + (children[p] > 1 ? 1 : 0);
            // The bone at the foot of the plant holds it to the ground
            if (p < 0 && position[i].Y <= low + 0.05f * (high - low)) continue;
            if (reach <= 1e-6f) continue;

            float share = MathF.Max(length[i], 0.02f * reach) / reach;
            float at = Math.Clamp(along[i] / reach, 0f, 1f);
            float weight = share * (0.35f + 1.3f * at) * (1f + 0.25f * Math.Min(forks[i], 3));

            var direction = children[i] > 0 ? toChildren[i] : p >= 0 ? position[i] - position[p] : Vector3.UnitY;
            if (direction.LengthSquared < 1e-12f) direction = Vector3.UnitY;
            direction.Normalize();
            float horizontal = MathF.Sqrt(MathF.Max(0f, 1f - direction.Y * direction.Y));

            float phase = (i * 0.6180339887f % 1f) * MathF.Tau;
            joints.Add(new Joint(i, weight, at, horizontal, children[i] == 0, phase, direction));
        }
        Joints = joints.ToArray();
    }
}
