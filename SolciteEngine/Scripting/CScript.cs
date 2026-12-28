using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SolciteEngine.Utils;

namespace SolciteEngine.Scripting;

/// <summary>
/// A script written in C (<c>Scripts/*.c</c>), compiled to a native library. The editor writes one small class that
/// derives from this for each file, so that a C script is added, saved and reloaded like a C# one. Its hooks are
/// <c>SOL_ON_LOAD</c> and <c>SOL_ON_UPDATE</c>; the API it calls is declared in <c>solcite.h</c>.
/// A memory error in the C code ends the whole process: .NET cannot recover from it.
/// </summary>
public abstract class CScript : Script
{
    /// <summary>The compiled library, or "" while there is no C compiler yet.</summary>
    protected abstract string Library { get; }

    /// <summary>The script whose C code is running: what <c>SOL_SELF</c> means. Per thread: the engine runs scripts on one.</summary>
    internal static CScript? Current { get => _current; private set => _current = value; }

    /// <summary>An exception raised by an API call: it cannot cross the C code, so it is thrown once that returns.</summary>
    internal static Exception? Failure { get => _failure; set => _failure = value; }

    [ThreadStatic] private static CScript? _current;
    [ThreadStatic] private static Exception? _failure;

    private CLibrary? _library;
    private CMemory? _memory;
    private HashSet<string>? _said;

    /// <summary>Gives this object's parameters their values in the C file. Called by the class made for the script.</summary>
    protected void Defaults()
    {
        if (Library.Length == 0) return;
        try { Exchange(new CParameters(CLibrary.Load(Library).Defaults, write: false)); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Log.Warn($"{GetType().Name}: its library could not be loaded: {e.Message}");
        }
    }

    /// <summary>Passes each parameter of <c>SOL_PARAMS</c> to <paramref name="parameters"/>, in their order.</summary>
    protected virtual void Exchange(CParameters parameters) { }

    public override unsafe void OnStart()
    {
        if (Library.Length == 0)
            throw new InvalidOperationException("its C code is not compiled yet: there is no C compiler on this computer yet (see the Console).");
        _library = CLibrary.Load(Library);
        _memory = new CMemory(_library.RequiredMemory);
        if (_library.OnLoad == 0) return;
        var previous = Enter();
        try { ((delegate* unmanaged[Cdecl]<void>)_library.OnLoad)(); }
        finally { Leave(previous); }
    }

    public override unsafe void OnUpdate(float deltaTime)
    {
        if (_library == null || _library.OnUpdate == 0) return;
        var previous = Enter();
        try { ((delegate* unmanaged[Cdecl]<float, void>)_library.OnUpdate)(deltaTime); }
        finally { Leave(previous); }
    }

    public override void OnDestroy()
    {
        _memory?.Dispose();
        _memory = null;
        _library = null;
    }

    // The C globals are one for all the objects: this object's values go in before its code runs, and come back after
    private CScript? Enter()
    {
        var previous = Current;
        Current = this;
        Exchange(new CParameters(_library!.Parameters, write: true));
        PublishMemory();
        return previous;
    }

    private void Leave(CScript? previous)
    {
        if (_library != null) Exchange(new CParameters(_library.Parameters, write: false));
        if (_memory?.Overruns() is { } overruns)
            foreach (var name in overruns)
                Say($"{GetType().Name} on '{Self.Name}' wrote past the end of its block \"{name}\".");
        Current = previous;
        if (Failure is not { } failure) return;
        Failure = null;
        throw new InvalidOperationException(failure.Message, failure);
    }

    private void Say(string problem)
    {
        if ((_said ??= new()).Add(problem)) Log.Error(problem);   // once, not every frame
    }

    private unsafe void PublishMemory()
    {
        if (_library!.Memory == 0 || _memory == null) return;
        var memory = (long*)_library.Memory;   // sol_memory: data, size, used
        memory[0] = _memory.Data;
        memory[1] = _memory.Size;
        memory[2] = _memory.Used;
    }

    internal nint Allocate(string name, long size)
    {
        if (_memory == null) return 0;
        nint block = _memory.Allocate(name, size, out var problem);
        if (problem != null) Say($"{GetType().Name} on '{Self.Name}': {problem}");
        PublishMemory();
        return block;
    }

    internal nint Block(string name) => _memory?.Get(name) ?? 0;

    internal void Free(string name)
    {
        _memory?.Free(name);
        PublishMemory();
    }

    /// <summary>A loaded library and its hooks. Kept until the process ends: a recompile makes a new file.</summary>
    private sealed class CLibrary
    {
        private static readonly Dictionary<string, CLibrary> Loaded = new();

        public nint OnLoad { get; private init; }
        public nint OnUpdate { get; private init; }
        public nint Memory { get; private init; }
        public long RequiredMemory { get; private init; }
        public nint[] Parameters { get; private init; } = Array.Empty<nint>();
        /// <summary>A copy of each parameter as the library was loaded, before any code of the script ran.</summary>
        public nint[] Defaults { get; private init; } = Array.Empty<nint>();

        public static unsafe CLibrary Load(string path)
        {
            if (Loaded.TryGetValue(path, out var found)) return found;
            nint handle = NativeLibrary.Load(path);
            ((delegate* unmanaged[Cdecl]<CScriptApi*, void>)NativeLibrary.GetExport(handle, "sol__bind"))(CScriptApi.Table);
            var parameters = new List<nint>();
            var defaults = new List<nint>();
            if (Export(handle, "sol__parameter") is var find and not 0)
            {
                var at = (delegate* unmanaged[Cdecl]<int, int*, nint>)find;
                int size = 0;
                for (int i = 0; at(i, &size) is var address and not 0; i++)
                {
                    var copy = (byte*)NativeMemory.AllocZeroed(16);
                    Buffer.MemoryCopy((void*)address, copy, 16, size);
                    parameters.Add(address);
                    defaults.Add((nint)copy);
                }
            }
            nint required = Export(handle, "sol__required_memory");
            return Loaded[path] = new CLibrary
            {
                OnLoad = Export(handle, "SOL_ON_LOAD"), OnUpdate = Export(handle, "SOL_ON_UPDATE"), Memory = Export(handle, "SOL_MEM"),
                RequiredMemory = required == 0 ? 0 : (long)Math.Min(*(ulong*)required, int.MaxValue / 2),
                Parameters = parameters.ToArray(), Defaults = defaults.ToArray(),
            };
        }

        private static nint Export(nint handle, string name) => NativeLibrary.TryGetExport(handle, name, out var address) ? address : 0;
    }
}

/// <summary>The functions C scripts call, in the order of <c>sol__api_table</c> in <c>solcite.h</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CScriptApi
{
    public delegate* unmanaged[Cdecl]<int, byte*, void> Log;
    public delegate* unmanaged[Cdecl]<int, float, float, float, void> Rotate;
    public delegate* unmanaged[Cdecl]<int, float, float, float, void> Translate;
    public delegate* unmanaged[Cdecl]<int, float*, void> GetPosition;
    public delegate* unmanaged[Cdecl]<int, float, float, float, void> SetPosition;
    public delegate* unmanaged[Cdecl]<byte*, long, nint> MemoryAllocate;
    public delegate* unmanaged[Cdecl]<byte*, nint> MemoryGet;
    public delegate* unmanaged[Cdecl]<byte*, void> MemoryFree;

    /// <summary>One table for the whole process, never freed: the libraries keep its address.</summary>
    public static CScriptApi* Table { get; } = Create();

    private static CScriptApi* Create()
    {
        var table = (CScriptApi*)NativeMemory.Alloc((nuint)sizeof(CScriptApi));
        table->Log = &LogText;
        table->Rotate = &RotateObject;
        table->Translate = &TranslateObject;
        table->GetPosition = &ReadPosition;
        table->SetPosition = &WritePosition;
        table->MemoryAllocate = &AllocateMemory;
        table->MemoryGet = &GetMemory;
        table->MemoryFree = &FreeMemory;
        return table;
    }

    // Only SOL_SELF (0) exists for now
    private static Core.GameObject Object(int handle) => handle == 0 && CScript.Current is { } script
        ? script.Self
        : throw new InvalidOperationException($"there is no object {handle}");

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void LogText(int level, byte* text)
    {
        try
        {
            string message = $"{CScript.Current?.GetType().Name}: {Marshal.PtrToStringUTF8((nint)text)}";
            if (level == 2) Utils.Log.Error(message);
            else if (level == 1) Utils.Log.Warn(message);
            else Utils.Log.Info(message);
        }
        catch (Exception e) { CScript.Failure = e; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void RotateObject(int handle, float x, float y, float z)
    {
        try
        {
            var obj = Object(handle);
            if (x != 0f) obj.RotateX(x);
            if (y != 0f) obj.RotateY(y);
            if (z != 0f) obj.RotateZ(z);
        }
        catch (Exception e) { CScript.Failure = e; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void TranslateObject(int handle, float x, float y, float z)
    {
        try { Object(handle).Translate(x, y, z); }
        catch (Exception e) { CScript.Failure = e; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void ReadPosition(int handle, float* position)
    {
        try
        {
            var p = Object(handle).Position;
            position[0] = p.X;
            position[1] = p.Y;
            position[2] = p.Z;
        }
        catch (Exception e) { CScript.Failure = e; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void WritePosition(int handle, float x, float y, float z)
    {
        try { Object(handle).Position = new OpenTK.Mathematics.Vector3(x, y, z); }
        catch (Exception e) { CScript.Failure = e; }
    }

    private static string Name(byte* name) => Marshal.PtrToStringUTF8((nint)name) ?? "";

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static nint AllocateMemory(byte* name, long size)
    {
        try { return CScript.Current?.Allocate(Name(name), size) ?? 0; }
        catch (Exception e) { CScript.Failure = e; return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static nint GetMemory(byte* name)
    {
        try { return CScript.Current?.Block(Name(name)) ?? 0; }
        catch (Exception e) { CScript.Failure = e; return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void FreeMemory(byte* name)
    {
        try { CScript.Current?.Free(Name(name)); }
        catch (Exception e) { CScript.Failure = e; }
    }
}

/// <summary>Copies parameters between a C script's global variables and the fields of the object's script.</summary>
public readonly unsafe struct CParameters
{
    private readonly nint[] _addresses;
    private readonly bool _write;
    private readonly int[] _next;

    internal CParameters(nint[] addresses, bool write)
    {
        _addresses = addresses;
        _write = write;
        _next = new int[1];
    }

    /// <summary>The next parameter: into the C variable, or out of it.</summary>
    public void Value<T>(ref T field) where T : unmanaged
    {
        int index = _next[0]++;
        if (index >= _addresses.Length) return;
        if (_write) System.Runtime.CompilerServices.Unsafe.WriteUnaligned((void*)_addresses[index], field);
        else field = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<T>((void*)_addresses[index]);
    }
}

