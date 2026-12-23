// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using SolciteEngine.Core;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Ships the distance fields of the meshes in the scenes that use SAAIL (<see cref="MeshFieldStore"/>), so the game does not
/// measure them on the player's computer. The files are named after the geometry: the game finds them by itself, and
/// measures what is not there (a mesh made by a script).
/// </summary>
internal static class DistanceFieldExporter
{
    /// <returns>How many were shipped.</returns>
    public static int Write(IReadOnlyList<Scene> scenes, AssetShipper assets, string? cache)
    {
        using var store = new MeshFieldStore(cache);
        // Usually read back: the editor measured them while SAAIL was on
        var fields = MeshesOf(scenes).AsParallel().Select(m => (m.Key, Field: store.GetNow(m.Value))).ToList();
        int shipped = 0;
        foreach (var (key, field) in fields)
            if (field != null && assets.WriteData(MeshFieldStore.GameFolder, MeshFieldStore.FileName(key), field.Save) != null) shipped++;
        return shipped;
    }

    /// <summary>The meshes that SAAIL's rays can meet in those of the scenes that use it, by <see cref="Mesh.ContentKey"/>. Without terrains.</summary>
    public static Dictionary<UInt128, Mesh> MeshesOf(IEnumerable<Scene> scenes)
    {
        var meshes = new Dictionary<UInt128, Mesh>();
        foreach (var scene in scenes)
        {
            if (scene.Volume.Get(SaailSettings.Name, nameof(SaailSettings.Enabled)) is not true) continue;
            foreach (var obj in scene.Traverse())
            {
                // Hidden ones too: a script may show them
                if (obj.EditorOnly || obj.Overlay || obj.Model.Skeleton != null || FieldBodies.IsTerrain(obj, scene.Terrains)) continue;
                foreach (var part in obj.Model.Parts)
                    if (MeshDistanceField.Suits(part.Mesh)) meshes.TryAdd(part.Mesh.ContentKey, part.Mesh);
            }
        }
        return meshes;
    }
}
