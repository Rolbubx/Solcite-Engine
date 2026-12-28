using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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

    /// <summary>The script whose C code is running: what <c>SOL_SELF</c> means. Main thread only.</summary>
    internal static CScript? Current { get; private set; }

    /// <summary>An exception raised by an API call: it cannot cross the C code, so it is thrown once that returns.</summary>
    internal static Exception? Failure { get; set; }

    private CLibrary? _library;

    public override unsafe void OnStart()
    {
        if (Library.Length == 0)
            throw new InvalidOperationException("its C code is not compiled yet: there is no C compiler on this computer yet (see the Console).");
        _library = CLibrary.Load(Library);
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

    private CScript? Enter()
    {
        var previous = Current;
        Current = this;
        return previous;
    }

    private static void Leave(CScript? previous)
    {
        Current = previous;
        if (Failure is not { } failure) return;
        Failure = null;
        throw new InvalidOperationException(failure.Message, failure);
    }

    /// <summary>A loaded library and its hooks. Kept until the process ends: a recompile makes a new file.</summary>
    private sealed class CLibrary
    {
        private static readonly Dictionary<string, CLibrary> Loaded = new();

        public nint OnLoad { get; private init; }
        public nint OnUpdate { get; private init; }

        public static unsafe CLibrary Load(string path)
        {
            if (Loaded.TryGetValue(path, out var found)) return found;
            nint handle = NativeLibrary.Load(path);
            ((delegate* unmanaged[Cdecl]<CScriptApi*, void>)NativeLibrary.GetExport(handle, "sol__bind"))(CScriptApi.Table);
            return Loaded[path] = new CLibrary { OnLoad = Export(handle, "SOL_ON_LOAD"), OnUpdate = Export(handle, "SOL_ON_UPDATE") };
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
}
