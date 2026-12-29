namespace SolciteEngine.Core;

/// <summary>One of the textures a <see cref="Terrain"/> can be painted with (<see cref="Terrain.PaintTexture"/>).</summary>
/// <param name="Name">Shown in the editor.</param>
/// <param name="Texture">An image file ("Assets/Textures/moss.png"), or one of the engine's: "builtin:grass", "builtin:dirt",
/// "builtin:rock", "builtin:sand", "builtin:snow".</param>
/// <param name="TileSize">How many metres one copy of the image covers.</param>
public sealed record TerrainLayer(string Name, string Texture, float TileSize = 4f)
{
    /// <summary>The layers of a new terrain: the engine's own textures.</summary>
    public static IReadOnlyList<TerrainLayer> Defaults { get; } = new TerrainLayer[]
    {
        new("Grass", "builtin:grass", 4f), new("Dirt", "builtin:dirt", 4f), new("Rock", "builtin:rock", 6f),
        new("Sand", "builtin:sand", 4f), new("Snow", "builtin:snow", 6f),
    };
}
