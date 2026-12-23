using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Ships the compressed textures of the scenes' materials, mipmaps included (<see cref="TextureCompressor"/>), so the
/// game does not encode them itself. Waits for those still being encoded.
/// </summary>
internal static class TextureCacheExporter
{
    public static void Write(IReadOnlyList<Scene> scenes, AssetShipper assets)
    {
        var textures = new HashSet<Texture>();
        foreach (var scene in scenes)
            foreach (var obj in scene.Traverse())
            {
                if (obj.EditorOnly || obj.Overlay) continue;
                foreach (var material in obj.Model.Parts.Select(p => p.Material).Append(obj.Material))
                    foreach (var texture in new[] { material.DiffuseMap, material.SpecularMap, material.NormalMap,
                                 material.MetallicRoughnessMap, material.OcclusionMap, material.EmissiveMap })
                        if (texture != null) textures.Add(texture);
            }

        var tasks = textures.Select(t => t.Compression).OfType<Task<string?>>().ToList();
        int pending = tasks.Count(t => !t.IsCompleted);
        if (pending > 0) Log.Info($"Waiting for {pending} texture(s) to be compressed before shipping them...");

        var shipped = new HashSet<string>();
        int failed = 0;
        for (int i = 0; i < tasks.Count; i++)
        {
            bool waited = !tasks[i].IsCompleted;
            var file = tasks[i].GetAwaiter().GetResult();   // never faults: see TextureCompressor.Queue
            if (waited) Log.Info($"Textures for the game: {i + 1}/{tasks.Count}.");
            if (file == null || !File.Exists(file)) failed++;
            else if (shipped.Add(Path.GetFileName(file)))
                assets.WriteData(TextureCompressor.GameFolder, Path.GetFileName(file), path => File.Copy(file, path));
        }
        if (failed > 0)
            assets.Warnings.Add($"{failed} texture(s) could not be shipped compressed (see the log): the game compresses them itself.");
    }
}
