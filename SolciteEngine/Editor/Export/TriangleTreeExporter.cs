// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using SolciteEngine.Core;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Ships how the big meshes of the scenes that use ASAIL are divided for rays (<see cref="TriangleTreeStore"/>), which takes
/// seconds to work out for hundreds of thousands of triangles. As with the distance fields, the game finds the files by itself
/// and works out what is not there.
/// </summary>
internal static class TriangleTreeExporter
{
    /// <returns>How many were shipped.</returns>
    public static int Write(IReadOnlyList<Scene> scenes, AssetShipper assets, string? cache)
    {
        using var store = new TriangleTreeStore(cache);
        var meshes = DistanceFieldExporter.MeshesOf(scenes.Where(UsesAsail));
        // One after the other onto the disk: a scene's trees together can take a lot of memory
        int shipped = 0;
        foreach (var tree in meshes.AsParallel().Select(m => store.GetNow(m.Value)))
            if (tree is { } made && assets.WriteData(TriangleTreeStore.GameFolder, made.Name, made.Tree.Save) != null) shipped++;
        return shipped;
    }

    private static bool UsesAsail(Scene scene)
    {
        var settings = new SaailSettings();
        return scene.Volume.Get(SaailSettings.Name, nameof(SaailSettings.Mode)) is { } mode
            && ParameterAccess.TrySet(settings, nameof(SaailSettings.Mode), mode) && settings.Mode == SaailMode.Advanced;
    }
}
