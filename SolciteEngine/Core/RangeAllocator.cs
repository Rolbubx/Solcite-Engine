// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
namespace SolciteEngine.Core;

/// <summary>Hands out ranges of a buffer that can grow: the first free one large enough, freed neighbours joined again.</summary>
internal sealed class RangeAllocator
{
    private readonly List<(int First, int Count)> _free = new();   // by place, never touching each other

    public int Capacity { get; private set; }
    public int Used { get; private set; }

    /// <summary>The start of a range of <paramref name="count"/>, or -1 when no free one is that long.</summary>
    public int Take(int count)
    {
        for (int i = 0; i < _free.Count; i++)
        {
            var (first, room) = _free[i];
            if (room < count) continue;
            if (room == count) _free.RemoveAt(i);
            else _free[i] = (first + count, room - count);
            Used += count;
            return first;
        }
        return -1;
    }

    public void Free(int first, int count)
    {
        Used -= count;
        Add(first, count);
    }

    public void Grow(int capacity)
    {
        if (capacity <= Capacity) return;
        int old = Capacity;
        Capacity = capacity;
        Add(old, capacity - old);
    }

    /// <summary>Back to nothing.</summary>
    public void Reset()
    {
        _free.Clear();
        Capacity = Used = 0;
    }

    private void Add(int first, int count)
    {
        int low = 0, high = _free.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_free[middle].First < first) low = middle + 1;
            else high = middle;
        }
        if (low < _free.Count && first + count == _free[low].First)
        {
            count += _free[low].Count;
            _free.RemoveAt(low);
        }
        if (low > 0 && _free[low - 1].First + _free[low - 1].Count == first)
            _free[low - 1] = (_free[low - 1].First, _free[low - 1].Count + count);
        else
            _free.Insert(low, (first, count));
    }
}
