namespace SolciteEngine.Core;

/// <summary>What the renderer shows instead of the finished picture (see <see cref="Renderer.View"/>).</summary>
public enum DebugView
{
    /// <summary>The normal, finished picture.</summary>
    Final,
    /// <summary>Plain grey shapes, lit from the camera: the geometry alone.</summary>
    Geometry,
    /// <summary>Triangle edges.</summary>
    Wireframe,
    /// <summary>Surface colour (textures and tints) without any light.</summary>
    Albedo,
    /// <summary>Surface direction as a colour.</summary>
    Normals,
    /// <summary>Distance from the camera: black is near, white is far (logarithmic, up to 500 m).</summary>
    Depth,
    /// <summary>Light alone, on grey surfaces.</summary>
    Lighting,
    /// <summary>Sun shadows: black is shadowed.</summary>
    Shadows,
    /// <summary>The cheapest pass there is: one flat colour per mesh, nothing else.</summary>
    Basic,
    /// <summary>Indirect light alone, on white surfaces: the ambient light, or the probes' in its place.</summary>
    Indirect,
    /// <summary>The probes of SAAIL as small balls, over the indirect light.</summary>
    Probes,
    /// <summary>The surfaces SAAIL's distance field knows of. Needs OpenGL 4.3.</summary>
    DistanceField,
    /// <summary>The light SAAIL's lighting cache keeps of those surfaces. Needs OpenGL 4.3.</summary>
    LightingCache,
    /// <summary>The scene's triangles as rays on the GPU find them, and what those rays cost. Needs OpenGL 4.3, not SAAIL.</summary>
    TriangleScene
}
