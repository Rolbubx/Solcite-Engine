using SolciteEngine.Core;
using SolciteEngine.Gui;
using SkiaSharp;

namespace SolciteEngine.Editor;

// The Texture brush of the Terrain tool: the layers as pictures, and the chosen one's image and tile size.
public sealed partial class MapEditor
{
    private int _textureLayer;
    private readonly Dictionary<string, SKImage> _layerThumbnails = new(StringComparer.OrdinalIgnoreCase);
    private string _layerImage = "", _layerImageOf = "";

    private int SelectedLayer(Terrain terrain) => Math.Clamp(_textureLayer, 0, terrain.Layers.Count - 1);

    private SKImage Thumbnail(string texture)
    {
        if (_layerThumbnails.TryGetValue(texture, out var kept)) return kept;
        const int size = 64;
        var pixels = TerrainTextures.Resized(TerrainTextures.Get(texture), size);
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var rows = new byte[pixels.Length];   // decoded with the first row at the bottom
        for (int y = 0; y < size; y++) Array.Copy(pixels, y * size * 4, rows, (size - 1 - y) * size * 4, size * 4);
        return _layerThumbnails[texture] = SKImage.FromPixelCopy(info, rows, size * 4);
    }

    private void DrawTextureBrush(Terrain terrain)
    {
        var g = G;
        int selected = SelectedLayer(terrain);
        g.Slider("Paint strength", _paintStrength, 0.2f, 10f, v => _paintStrength = v, "0.0");

        const float tile = 46f;
        int perRow = Math.Max(1, (int)((g.AvailableWidth + g.Theme.ItemSpacing) / (tile + g.Theme.ItemSpacing)));
        for (int i = 0; i < terrain.Layers.Count; i++)
        {
            if (i % perRow != 0) g.SameLine();
            var layer = terrain.Layers[i];
            if (g.ImageSwatch($"layer{i}", Thumbnail(layer.Texture), tile, i == selected)) _textureLayer = selected = i;
            g.Tooltip(layer.Name);
        }
        g.TextWrapped("Left-drag to paint the texture. Hold Shift to remove it.", dim: true);

        var current = terrain.Layers[selected];
        g.TextDim(current.Name);
        g.Slider("Tile size (m)", current.TileSize, 0.5f, 30f, v =>
        {
            terrain.SetLayer(selected, terrain.Layers[selected] with { TileSize = v });
            MarkEdited();
        }, "0.0");

        // The field follows the chosen layer
        if (_layerImageOf != current.Texture) _layerImage = _layerImageOf = current.Texture;
        if (g.InputText("Image", ref _layerImage, "drop a .png / .jpg here") && _layerImage.Trim() is { Length: > 0 } path && path != current.Texture
            && (path.StartsWith(TerrainTextures.Builtin) ? TerrainLayer.Defaults.Any(d => d.Texture == path) : File.Exists(ModelCache.ResolvePath(path))))
            SetLayerImage(terrain, selected, path);
        g.TextWrapped("Drop your own image onto the window to give it to this layer.", dim: true);

        if (terrain.Layers.Count < Terrain.MaxLayers && g.IconTextButton(IconKind.Plus, "Add layer"))
        {
            _textureLayer = terrain.AddLayer(new TerrainLayer($"Layer {terrain.Layers.Count + 1}", "builtin:grass"));
            MarkEdited();
        }
        if (selected >= TerrainLayer.Defaults.Count)
        {
            g.SameLine();
            if (g.IconTextButton(IconKind.Trash, "Remove layer"))
            {
                terrain.RemoveLayer(selected);
                _textureLayer = selected - 1;
                MarkEdited();
            }
        }
        else if (current != TerrainLayer.Defaults[selected])
        {
            g.SameLine();
            if (g.Button("Built-in image", 120f))
            {
                terrain.SetLayer(selected, TerrainLayer.Defaults[selected]);
                MarkEdited();
            }
        }
    }

    private void SetLayerImage(Terrain terrain, int index, string texture)
    {
        TerrainTextures.Forget(texture);
        if (_layerThumbnails.Remove(texture, out var old)) old.Dispose();
        var builtin = TerrainLayer.Defaults.FirstOrDefault(d => d.Texture == texture);
        string name = builtin?.Name ?? Path.GetFileNameWithoutExtension(texture);
        terrain.SetLayer(index, terrain.Layers[index] with { Name = name, Texture = texture });
        MarkEdited();
    }

    /// <summary>An image dropped while the Texture brush is in hand becomes the chosen layer's.</summary>
    private bool DropTerrainTexture(string file)
    {
        if (Tool != EditorTool.Terrain || _brush != BrushKind.Texture || ActiveTerrain() is not { } terrain) return false;
        if (Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga")) return false;
        string fileName = Path.GetFileName(file);
        try
        {
            // Into the project (kept) and the build output (so it shows right now, before the next build)
            foreach (var folder in new[] { Paths?.Textures, Path.Combine(AppContext.BaseDirectory, "Assets", "Textures") })
            {
                if (folder == null) continue;
                string target = Path.Combine(folder, fileName);
                if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not copy '{fileName}': {e.Message}", error: true);
            return true;
        }
        int index = SelectedLayer(terrain);
        SetLayerImage(terrain, index, "Assets/Textures/" + fileName);
        // The same file again, with other pixels
        if (terrain.Layers[index].Texture == "Assets/Textures/" + fileName) terrain.SetLayers(terrain.Layers.ToArray());
        Say($"'{fileName}' is now the texture of this layer.");
        return true;
    }
}
