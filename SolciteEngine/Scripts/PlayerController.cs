/// <summary>
/// Walks relative to the camera with the input actions Move, Run and Jump (the Input window changes their keys). To start with:
/// arrow keys (and WASD when a game camera is in charge) walk, Shift runs, Space jumps. On a
/// controller: left stick walks, pushing it in or LT runs, A (Cross) jumps. Uses
/// gravity and collides with everything solid (imported FBX/glTF models, terrain, primitives) through
/// <c>MoveAndSlide</c>. Assets &gt; World &gt; Player adds a capsule with this script and a camera that follows it.
/// </summary>
public class PlayerController : Script
{
    public float Speed = 4f;
    public float RunSpeed = 7f;
    public float JumpSpeed = 6f;
    public float Gravity = 15f;

    /// <summary>Radius of the sphere used for collisions.</summary>
    public float Radius = 0.5f;

    /// <summary>Height of that sphere's centre relative to the object's centre (negative = lower: a capsule puts it in its feet).</summary>
    public float SphereOffset = 0f;

    /// <summary>How quickly the object turns to face where it walks (0 = it never turns).</summary>
    public float TurnSpeed = 10f;

    private Vector3 _velocity;

    public override void OnUpdate(float deltaTime)
    {
        // "Forward" is where the camera looks, flattened onto the ground (Camera.Yaw works even looking straight down).
        float yaw = Game.Camera.Yaw * MathF.PI / 180f;
        var forward = new Vector3(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        var right = Vector3.Cross(forward, Vector3.UnitY);

        // WASD and the left stick fly the editor camera unless a camera script (GameCamera) turned FreeCamera off:
        // only the arrow keys walk then.
        var input = Game.FreeCamera ? Arrows() : Game.Input("Move").Vector;
        bool running = Game.Input("Run").IsDown;
        float push = input.Length;   // a stick pushed half way walks at half speed
        var move = forward * input.Y + right * input.X;
        if (move.LengthSquared > 0f)
        {
            move = Vector3.Normalize(move);
            TurnTowards(move, deltaTime);
            move *= (running ? RunSpeed : Speed) * MathF.Min(push, 1f);
        }

        _velocity.X = move.X;
        _velocity.Z = move.Z;
        _velocity.Y -= Gravity * deltaTime;

        var result = Self.MoveAndSlide(_velocity * deltaTime, Radius, new Vector3(0f, SphereOffset, 0f));
        if (result.Grounded && _velocity.Y < 0f) _velocity.Y = 0f;
        if (result.Grounded && Game.Input("Jump").WasPressed) _velocity.Y = JumpSpeed;
    }

    private Vector2 Arrows() => new(
        (Game.IsKeyDown(Keys.Right) ? 1f : 0f) - (Game.IsKeyDown(Keys.Left) ? 1f : 0f),
        (Game.IsKeyDown(Keys.Up) ? 1f : 0f) - (Game.IsKeyDown(Keys.Down) ? 1f : 0f));

    /// <summary>Turns the object (its forward is -Z) smoothly towards <paramref name="direction"/>.</summary>
    private void TurnTowards(Vector3 direction, float deltaTime)
    {
        if (TurnSpeed <= 0f) return;
        var target = Quaternion.FromAxisAngle(Vector3.UnitY, MathF.Atan2(-direction.X, -direction.Z));
        Self.Rotation = Quaternion.Slerp(Self.Rotation, target, 1f - MathF.Exp(-TurnSpeed * deltaTime));
    }
}
