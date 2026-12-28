using System.Runtime.InteropServices;
using System.Text;

namespace SolciteEngine.Scripting;

/// <summary>
/// The memory of one object's C script (<c>SOL_MEM</c>): a fixed number of bytes, handed out as named blocks. A few
/// guard bytes follow each block, to say when the script wrote past its end.
/// </summary>
internal sealed unsafe class CMemory : IDisposable
{
    /// <summary>What a script gets without asking, and the least it can ask for.</summary>
    public const long Minimum = 64 * 1024;

    private const int Alignment = 16, Guard = 16;
    private const byte GuardByte = 0xA5;
    private const long Spare = 64 * 1024;   // room for the guards and the alignment, on top of the script's bytes

    private sealed record Block(string Name, long Offset, long Size);

    private readonly List<Block> _blocks = new();   // by offset
    private byte* _data;

    public CMemory(long required)
    {
        Size = Math.Max(required, Minimum);
        _data = (byte*)NativeMemory.AlignedAlloc((nuint)(Size + Spare), Alignment);
    }

    public long Size { get; }
    public long Used { get; private set; }
    public nint Data => (nint)_data;

    private static long Span(long size) => (size + Guard + Alignment - 1) / Alignment * Alignment;

    /// <summary>
    /// The block <paramref name="name"/>, created full of zeros the first time. 0 and why when it cannot be had.
    /// </summary>
    public nint Allocate(string name, long size, out string? problem)
    {
        problem = null;
        if (_blocks.Find(b => b.Name == name) is { } same)
        {
            if (size <= same.Size) return (nint)(_data + same.Offset);
            problem = $"\"{name}\" already has {same.Size} bytes: SOL_MEM_FREE it before asking for {size}.";
            return 0;
        }
        if (size < 0 || size > Size - Used)
        {
            problem = $"no room for \"{name}\": {size} bytes asked, {Size - Used} of {Size} left. Raise SOL_MIN_REQ_MEM.";
            return 0;
        }

        long offset = 0;
        int index = 0;
        for (; index < _blocks.Count && _blocks[index].Offset - offset < Span(size); index++)
            offset = _blocks[index].Offset + Span(_blocks[index].Size);
        if (index == _blocks.Count && offset + Span(size) > Size + Spare)
        {
            problem = $"no room in one piece for \"{name}\" ({size} bytes).";
            return 0;
        }

        _blocks.Insert(index, new Block(name, offset, size));
        Used += size;
        new Span<byte>(_data + offset, checked((int)size)).Clear();
        new Span<byte>(_data + offset + size, Guard).Fill(GuardByte);
        return (nint)(_data + offset);
    }

    public nint Get(string name) => _blocks.Find(b => b.Name == name) is { } block ? (nint)(_data + block.Offset) : 0;

    public bool Free(string name)
    {
        if (_blocks.Find(b => b.Name == name) is not { } block) return false;
        _blocks.Remove(block);
        Used -= block.Size;
        return true;
    }

    /// <summary>The names of the blocks written past their end since the last call.</summary>
    public List<string>? Overruns()
    {
        List<string>? found = null;
        foreach (var block in _blocks)
        {
            var guard = new Span<byte>(_data + block.Offset + block.Size, Guard);
            if (guard.IndexOfAnyExcept(GuardByte) < 0) continue;
            guard.Fill(GuardByte);
            (found ??= new()).Add(block.Name);
        }
        return found;
    }

    public void Dispose()
    {
        if (_data != null) NativeMemory.AlignedFree(_data);
        _data = null;
        _blocks.Clear();
        Used = 0;
        GC.SuppressFinalize(this);
    }

    ~CMemory() => Dispose();
}
