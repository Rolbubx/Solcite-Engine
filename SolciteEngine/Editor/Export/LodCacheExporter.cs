// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using SolciteEngine.Core;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Ships the levels of detail and clusters of the meshes in the scenes (<see cref="MeshLodCache"/>), so the game does not
/// build them at its first start. They are written from what the editor holds in memory. The game builds what is not
/// there (a model only a script loads) and keeps it in the player's own cache.
/// </summary>
internal static class LodCacheExporter
{
    /// <returns>How many were shipped.</returns>
    public static int Write(IReadOnlyList<Scene> scenes, AssetShipper assets)
    {
        var shipped = new HashSet<UInt128>();
        foreach (var scene in scenes)
            foreach (var obj in scene.Traverse())
            {
                if (obj.EditorOnly || obj.Overlay) continue;   // hidden ones are shipped: a script may show them
                foreach (var part in obj.Model.Parts)
                {
                    var mesh = part.Mesh;
                    if (mesh.LevelsKey is not { } key || shipped.Contains(key)) continue;
                    var levels = new MeshLevels(mesh.Lods.ToArray(), mesh.Clusters, key);
                    if (assets.WriteData(MeshLodCache.GameFolder, MeshLodCache.FileName(key),
                            path => MeshLodCache.Save(path, key, levels, mesh.Vertices.Length)) != null)
                        shipped.Add(key);
                }
            }
        return shipped.Count;
    }
}
