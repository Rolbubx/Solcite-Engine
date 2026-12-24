using SolciteEngine.Utils;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SolciteEngine.Core;

/// <summary>Free-fly camera: WASD + Q/E, mouse look, scroll zoom, shift to sprint.</summary>
public sealed class Camera
{
    private float _yaw = -90f;
    private float _pitch;

    public Vector3 Position { get; set; }
    public float Fov { get; set; } = 60f;
    public float Near { get; set; } = 0.1f;
    public float Far { get; set; } = 500f;
    public float AspectRatio { get; set; } = 16f / 9f;
    public float MoveSpeed { get; set; } = 6f;
    public float SprintMultiplier { get; set; } = 3f;
    public float MouseSensitivity { get; set; } = 0.12f;

    /// <summary>How fast an accelerating flight speeds up: the speed is multiplied by e^(this) every second.</summary>
    public float Acceleration { get; set; } = 0.7f;

    private float _flightTime;   // seconds of uninterrupted flight, for the acceleration

    /// <summary>The next flight starts from <see cref="MoveSpeed"/> again.</summary>
    public void StopAccelerating() => _flightTime = 0f;

    public Camera(Vector3 position, float aspectRatio)
    {
        Position = position;
        AspectRatio = aspectRatio;
    }

    public float Yaw
    {
        get => _yaw;
        set => _yaw = value;
    }

    public float Pitch
    {
        get => _pitch;
        set => _pitch = MathUtil.Clamp(value, -89f, 89f);
    }

    public Vector3 Front
    {
        get
        {
            float yaw = _yaw * MathUtil.Deg2Rad, pitch = _pitch * MathUtil.Deg2Rad;
            return Vector3.Normalize(new Vector3(
                MathF.Cos(pitch) * MathF.Cos(yaw),
                MathF.Sin(pitch),
                MathF.Cos(pitch) * MathF.Sin(yaw)));
        }
    }

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Front, Vector3.UnitY));
    public Vector3 Up => Vector3.Normalize(Vector3.Cross(Right, Front));

    public Matrix4 ViewMatrix => Matrix4.LookAt(Position, Position + Front, Vector3.UnitY);

    /// <summary>
    /// Sub-pixel shift of the image, in normalised device coordinates (the renderer sets it every frame while temporal
    /// anti-aliasing is on, and clears it afterwards). It is part of <see cref="ProjectionMatrix"/>, so the depth buffer
    /// and every effect that reads it agree with what was drawn.
    /// </summary>
    public Vector2 Jitter { get; set; }

    public Matrix4 ProjectionMatrix
    {
        get
        {
            var projection = UnjitteredProjectionMatrix;
            projection.M31 -= Jitter.X;   // x_ndc = x * M11 / -z - M31
            projection.M32 -= Jitter.Y;
            return projection;
        }
    }

    /// <summary>The projection without the anti-aliasing jitter (picking, motion reprojection).</summary>
    public Matrix4 UnjitteredProjectionMatrix =>
        Matrix4.CreatePerspectiveFieldOfView(Fov * MathUtil.Deg2Rad, AspectRatio, Near, Far);

    /// <summary>Flies with the keys. With <paramref name="accelerate"/> the speed grows exponentially, without limit,
    /// for as long as a direction is held.</summary>
    public void Move(KeyboardState keys, float deltaTime, bool accelerate = false)
    {
        bool moving = keys.IsKeyDown(Keys.W) || keys.IsKeyDown(Keys.S) || keys.IsKeyDown(Keys.A) || keys.IsKeyDown(Keys.D)
                      || keys.IsKeyDown(Keys.E) || keys.IsKeyDown(Keys.Q) || keys.IsKeyDown(Keys.Space) || keys.IsKeyDown(Keys.LeftControl);
        _flightTime = moving && accelerate ? _flightTime + deltaTime : 0f;

        float speed = MoveSpeed * (keys.IsKeyDown(Keys.LeftShift) ? SprintMultiplier : 1f) * MathF.Exp(Acceleration * _flightTime) * deltaTime;
        var start = Position;
        var front = Front;
        var right = Right;

        if (keys.IsKeyDown(Keys.W)) Position += front * speed;
        if (keys.IsKeyDown(Keys.S)) Position -= front * speed;
        if (keys.IsKeyDown(Keys.D)) Position += right * speed;
        if (keys.IsKeyDown(Keys.A)) Position -= right * speed;
        if (keys.IsKeyDown(Keys.E) || keys.IsKeyDown(Keys.Space)) Position += Vector3.UnitY * speed;
        if (keys.IsKeyDown(Keys.Q) || keys.IsKeyDown(Keys.LeftControl)) Position -= Vector3.UnitY * speed;

        // no speed limit, but never let the position overflow to infinity: the view could not come back from that
        if (!float.IsFinite(Position.LengthSquared)) Position = start;
    }

    /// <summary>Flies with a controller: the left stick moves, the right stick looks, the triggers go down (left) and up (right).</summary>
    public void Fly(Gamepad pad, float deltaTime)
    {
        const float degreesPerSecond = 120f;
        _yaw += pad.RightStick.X * degreesPerSecond * deltaTime;
        Pitch = _pitch + pad.RightStick.Y * degreesPerSecond * deltaTime;

        float speed = MoveSpeed * (pad.IsDown(GamepadButton.LeftStick) ? SprintMultiplier : 1f) * deltaTime;
        Position += (Front * pad.LeftStick.Y + Right * pad.LeftStick.X + Vector3.UnitY * (pad.RightTrigger - pad.LeftTrigger)) * speed;
    }

    public void Look(float deltaX, float deltaY)
    {
        _yaw += deltaX * MouseSensitivity;
        Pitch = _pitch - deltaY * MouseSensitivity;
    }

    public void Zoom(float scroll) => Fov = MathUtil.Clamp(Fov - scroll * 2f, 10f, 100f);

    public void LookAt(Vector3 target)
    {
        var d = Vector3.Normalize(target - Position);
        Pitch = MathF.Asin(d.Y) * MathUtil.Rad2Deg;
        _yaw = MathF.Atan2(d.Z, d.X) * MathUtil.Rad2Deg;
    }

    /// <summary>World-space ray through a pixel (origin top-left, in the same units as <paramref name="viewportSize"/>).</summary>
    public Ray ScreenPointToRay(Vector2 screenPoint, Vector2 viewportSize)
    {
        float ndcX = 2f * screenPoint.X / viewportSize.X - 1f;
        float ndcY = 1f - 2f * screenPoint.Y / viewportSize.Y;
        var inverse = Matrix4.Invert(ViewMatrix * ProjectionMatrix);

        var near = Vector4.TransformRow(new Vector4(ndcX, ndcY, -1f, 1f), inverse);
        var far = Vector4.TransformRow(new Vector4(ndcX, ndcY, 1f, 1f), inverse);
        var nearPoint = near.Xyz / near.W;
        var farPoint = far.Xyz / far.W;
        return new Ray(nearPoint, farPoint - nearPoint);
    }
}
