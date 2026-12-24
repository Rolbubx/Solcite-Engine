namespace SolciteEngine.Core;

/// <summary>How a <see cref="GameObject"/> takes part in collision queries (<see cref="Scene.MoveAndSlide"/>).</summary>
public enum CollisionMode
{
    /// <summary>Not solid: things pass through.</summary>
    None,

    /// <summary>The model's bounding box (cheap; fine for crates and rough shapes).</summary>
    Box,

    /// <summary>The model's bounding sphere.</summary>
    Sphere,

    /// <summary>Every triangle of the model (exact; uses a BVH so large imported models stay fast), following its animation.</summary>
    Mesh,

    /// <summary>
    /// A capsule fitted to the model's bounding box (upright along Y). For <see cref="SolciteEngine.Scripting.Rigidbody"/>
    /// characters and barrels; <see cref="Scene.MoveAndSlide"/> treats it as the bounding box.
    /// </summary>
    Capsule,
}
