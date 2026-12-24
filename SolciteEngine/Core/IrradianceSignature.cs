using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A hash of what an <see cref="IrradianceVolume"/>'s probes see: the lights, and the objects in and around its box
/// (for SAAIL's, all objects). While it stays the same the probes refresh slowly. Values are rounded, so a slowly running
/// clock does not count as a change every frame. What it leaves out (clouds, wind, bone animation, custom shaders that move by themselves) still
/// shows up through that slow refresh.
/// </summary>
internal static class IrradianceSignature
{
    /// <summary>How far beyond the box an object still counts, in metres.</summary>
    private const float Reach = 10f;

    public static int Of(Scene scene, IReadOnlyList<GameObject> objects, IrradianceVolume volume, bool shadows)
    {
        volume.GetBox(out var min, out var max);
        return Of(scene, objects, new Aabb(min - new Vector3(Reach), max + new Vector3(Reach)), shadows);
    }

    /// <param name="near">Only the objects touching this box count; null = all of them.</param>
    public static int Of(Scene scene, IReadOnlyList<GameObject> objects, Aabb? near, bool shadows)
    {
        var hash = new HashCode();
        hash.Add(shadows);
        Add(ref hash, scene.AmbientDim * scene.AmbientIntensity * MathUtil.ToLinear(scene.AmbientColor), 100f);
        Add(ref hash, scene.LightDim, 100f);
        Add(ref hash, scene.Wetness, 10f);
        if (scene.SkyHarmonics is { } sky) Add(ref hash, sky[0], 50f);

        if (scene.Sun is { IsEmitting: true } sun)
        {
            Add(ref hash, sun.Direction, 100f);
            Add(ref hash, sun.LightColor, 50f);
        }
        foreach (var light in scene.PointLights)
        {
            if (!light.Enabled) continue;
            Add(ref hash, light.Position, 50f);
            Add(ref hash, MathUtil.ToLinear(light.Color) * light.Intensity, 50f);
            Add(ref hash, light.Range, 10f);
            hash.Add(light.CastShadow);
        }
        foreach (var spot in scene.SpotLights)
        {
            if (!spot.Enabled) continue;
            Add(ref hash, spot.Position, 50f);
            Add(ref hash, spot.Direction, 100f);
            Add(ref hash, MathUtil.ToLinear(spot.Color) * spot.Intensity, 50f);
            Add(ref hash, spot.Range, 10f);
            Add(ref hash, spot.InnerAngle, 2f);
            Add(ref hash, spot.OuterAngle, 2f);
            hash.Add(spot.CastShadow);
        }

        foreach (var obj in objects)
        {
            if (!obj.Visible || obj.Overlay || obj.EditorOnly || obj.IsTransparent) continue;
            var bounds = obj.Bounds;
            if (near is { } box && !bounds.Intersects(box)) continue;

            hash.Add(obj.Id);
            Add(ref hash, bounds.Min, 100f);
            Add(ref hash, bounds.Max, 100f);
            var world = obj.Transform.WorldMatrix;   // turning in place keeps a box's bounds
            Add(ref hash, world.Row0.Xyz, 100f);
            Add(ref hash, world.Row1.Xyz, 100f);
            Add(ref hash, world.Row2.Xyz, 100f);
            hash.Add(obj.CastShadow);
            hash.Add(obj.CullFace);
            var material = obj.Material;
            hash.Add(material.Color);
            hash.Add(material.Emissive);
            hash.Add(material.EmissiveIntensity);
            hash.Add(material.Metallic);
            hash.Add(material.Unlit);
            hash.Add(material.DiffuseMap);
            hash.Add(material.EmissiveMap);
            hash.Add(material.CustomShader);
            foreach (var part in obj.Model.Parts) hash.Add(part.Mesh.GeometryKey);   // changes when terrain is sculpted
        }
        return hash.ToHashCode();
    }

    private static void Add(ref HashCode hash, float value, float steps) => hash.Add((int)MathF.Round(value * steps));

    private static void Add(ref HashCode hash, Vector3 value, float steps)
    {
        Add(ref hash, value.X, steps);
        Add(ref hash, value.Y, steps);
        Add(ref hash, value.Z, steps);
    }
}
