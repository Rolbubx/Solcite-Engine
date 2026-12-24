using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Everything the lit shader is told about a surface: the object's material already combined with the model part's.
/// Two parts with equal values look the same, so <see cref="InstanceBatcher"/> can draw them in one call.
/// </summary>
internal readonly record struct SurfaceState(
    Vector4 Color, float Shininess, float SpecularStrength, Vector2 UvScale, bool Unlit, float AlphaCutoff,
    float Metallic, float Roughness, float Reflection, Vector3 Emissive,
    Texture? Diffuse, Texture? Specular, Texture? Normal, Texture? MetallicRoughness, Texture? Occlusion, Texture? EmissiveMap)
{
    /// <summary>
    /// True when no pixel of the surface can be cut away: its shape is that of its triangles. With a margin, as the
    /// compressed texture is a little off.
    /// </summary>
    public bool IsSolid => Solid(Diffuse, AlphaCutoff);

    internal static bool Solid(Texture? diffuse, float cutoff) => diffuse == null || diffuse.LeastAlpha > cutoff + 0.05f;

    /// <summary>Sets the material uniforms and binds the maps; the program must already be in use.</summary>
    public void Apply(Shader shader)
    {
        shader.SetVector4("uColor", Color);
        shader.SetFloat("uShininess", Shininess);
        shader.SetFloat("uSpecularStrength", SpecularStrength);
        shader.SetVector2("uUvScale", UvScale);
        shader.SetBool("uUnlit", Unlit);
        shader.SetFloat("uAlphaCutoff", AlphaCutoff);

        BindMap(shader, Diffuse, TextureUnit.Texture0, "uHasDiffuse");
        BindMap(shader, Specular, TextureUnit.Texture1, "uHasSpecular");
        BindMap(shader, Normal, TextureUnit.Texture2, "uHasNormal");

        shader.SetFloat("uMetallic", Metallic);
        shader.SetFloat("uRoughness", Roughness);
        shader.SetFloat("uReflection", Reflection);
        BindMap(shader, MetallicRoughness, TextureUnit.Texture4, "uHasMR");
        BindMap(shader, Occlusion, TextureUnit.Texture6, "uHasAO");
        BindMap(shader, EmissiveMap, TextureUnit.Texture15, "uHasEmissive");
        shader.SetVector3("uEmissive", Emissive);
    }

    /// <summary>The same for a program that only writes depth (depth.frag): just what cuts pixels away.</summary>
    public void ApplyDepth(Shader shader)
    {
        bool cutout = !IsSolid;
        shader.SetBool("uCutout", cutout);
        if (!cutout) return;
        shader.SetFloat("uAlphaCutoff", AlphaCutoff);
        shader.SetVector2("uUvScale", UvScale);
        Diffuse!.Bind(TextureUnit.Texture0);
    }

    private static void BindMap(Shader shader, Texture? texture, TextureUnit unit, string flag)
    {
        shader.SetBool(flag, texture != null);
        texture?.Bind(unit);
    }
}
