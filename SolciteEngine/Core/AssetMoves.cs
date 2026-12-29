namespace SolciteEngine.Core;

/// <summary>
/// Where the files moved or renamed in the editor's Project panel are now. What is loaded still holds the old paths
/// (a model, a texture, a sound, <c>"Assets/..."</c> in a script's setting): they are followed to the new place.
/// </summary>
public static class AssetMoves
{
    private static readonly Dictionary<string, string> Moved = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string from, string to)
    {
        from = Path.GetFullPath(from);
        to = Path.GetFullPath(to);
        lock (Moved)
        {
            foreach (var key in Moved.Where(p => string.Equals(p.Value, from, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList())
                Moved[key] = to;
            Moved[from] = to;
            Moved.Remove(to);   // something is there again
        }
    }

    /// <summary><paramref name="path"/>, or where that file went if it is not there any more.</summary>
    public static string Follow(string path)
    {
        lock (Moved)
        {
            if (Moved.Count == 0 || File.Exists(path)) return path;
            return Moved.TryGetValue(Path.GetFullPath(path), out var now) ? now : path;
        }
    }
}
