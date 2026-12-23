using SolciteEngine.Core;

namespace SolciteEngine.Editor.Undo;

/// <summary>
/// The editable state of a scene (or of the game UI) at one moment: a list of values, each with the code that writes it
/// back. It holds the objects themselves, not copies, so restoring brings back the same object that was deleted.
/// Structure (what is in which list) is recorded before the objects' own values, and written in that order.
/// </summary>
public sealed class EditState
{
    private readonly List<((object owner, string key) id, object? value, Action write)> _cells = new();
    private readonly Dictionary<(object owner, string key), object?> _values = new();

    /// <summary>What holds GPU or audio resources among the things recorded (released once no state needs it).</summary>
    public HashSet<object> Resources { get; } = new(ReferenceEqualityComparer.Instance);

    public void Add<T>(object owner, string key, T value, Action<T> write)
    {
        _values[(owner, key)] = value;
        _cells.Add(((owner, key), value, () => write(value)));
    }

    /// <summary>A list of things, equal to another if it holds the same ones in the same order.</summary>
    public void AddList<T>(object owner, string key, IEnumerable<T> items, Action<T[]> write) =>
        Add(owner, key, new Items<T>(items.ToArray()), list => write(list.Array));

    public bool SameAs(EditState other) =>
        _cells.Count == other._cells.Count &&
        _cells.All(c => other._values.TryGetValue(c.id, out var value) && Equals(c.value, value));

    /// <summary>Writes every value of this state that differs from <paramref name="current"/>.</summary>
    public void RestoreFrom(EditState current)
    {
        foreach (var (id, value, write) in _cells)
            if (!current._values.TryGetValue(id, out var now) || !Equals(value, now)) write();
    }

    /// <summary>Keeps one copy of the big texts (terrain heights, grass) that did not change between two states.</summary>
    public void ShareWith(EditState previous)
    {
        foreach (var (id, value, _) in _cells)
            if (value is Blob blob && previous._values.TryGetValue(id, out var old) && old is Blob same && blob.Equals(same))
                blob.Text = same.Text;
    }

    /// <summary>A long text (base64 of heights, colours, grass blades).</summary>
    public sealed class Blob : IEquatable<Blob>
    {
        public Blob(string text) => Text = text;
        public string Text { get; set; }
        public bool Equals(Blob? other) => other != null && string.Equals(Text, other.Text, StringComparison.Ordinal);
        public override bool Equals(object? obj) => Equals(obj as Blob);
        public override int GetHashCode() => Text.Length;
    }

    private sealed class Items<T>(T[] array) : IEquatable<Items<T>>
    {
        public T[] Array { get; } = array;
        public bool Equals(Items<T>? other) => other != null && Array.SequenceEqual(other.Array);
        public override bool Equals(object? obj) => Equals(obj as Items<T>);
        public override int GetHashCode() => Array.Length;
    }
}
