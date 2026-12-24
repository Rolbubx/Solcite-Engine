using OpenTK.Mathematics;

namespace SolciteEngine.Scripting;

/// <summary>
/// Turns a head (or an eye, a turret...) towards an object, on top of the <see cref="Animator"/>. It eases from one target
/// to the next, turns no further than <see cref="MaxAngle"/>, and returns to the animation when there is no target.
/// </summary>
/// <example>
/// <code>
/// Self.AddScript(new LookAtIK { Bone = "Head", Target = "Player" });
/// </code>
/// </example>
public class LookAtIK : InverseKinematics
{
    /// <summary>The bone that turns.</summary>
    public string Bone = "Head";

    /// <summary>The furthest it turns away from where the animation looks, in degrees.</summary>
    public float MaxAngle = 70f;

    /// <summary>How quickly it follows the target (0 = at once).</summary>
    public float Speed = 8f;

    /// <summary>Which way the model faces as it was made, in its own space. The engine's forward is -Z; many models (Mixamo's) face +Z.</summary>
    public Vector3 Forward = -Vector3.UnitZ;

    private Vector3 _turn;   // the turn applied now, in the model's space: axis times angle

    public override void OnLateUpdate(float deltaTime)
    {
        if (Self.Pose is not { } pose) return;
        int bone = FindBone(pose, Bone);
        if (bone < 0) return;

        var wanted = Vector3.Zero;
        var world = Self.Transform.WorldMatrix;
        if (Weight > 0f && Forward.LengthSquared > 1e-12f && MathF.Abs(world.Determinant) > 1e-12f && Aim is { } aim)
        {
            pose.UpdateNodes();
            var head = pose.NodeMatrix(bone);
            var way = Vector3.TransformPosition(aim, Matrix4.Invert(world)) - head.ExtractTranslation();

            // Forward as the model was made, carried along by what the animation did to the bone since
            var made = new Matrix3(Matrix4.CreateFromQuaternion(pose.BindGlobal(bone).ExtractRotation()));
            var now = new Matrix3(Matrix4.CreateFromQuaternion(head.ExtractRotation()));
            var gaze = Vector3.TransformRow(Forward.Normalized(), Matrix3.Transpose(made) * now).Normalized();
            if (way.LengthSquared > 1e-12f)
            {
                wanted = Arc(gaze, way.Normalized());
                float angle = wanted.Length, most = MathHelper.DegreesToRadians(Math.Clamp(MaxAngle, 0f, 180f));
                if (angle > most) wanted *= most / angle;
                wanted *= Math.Clamp(Weight, 0f, 1f);
            }
        }

        _turn = Speed <= 0f ? wanted : Vector3.Lerp(_turn, wanted, 1f - MathF.Exp(-Speed * deltaTime));
        if (_turn.LengthSquared < 1e-10f) return;
        pose.Reach(bone, Turn(_turn));
        pose.Update();
    }
}
