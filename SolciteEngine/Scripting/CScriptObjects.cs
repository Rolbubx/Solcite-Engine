using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// How C scripts refer to objects (a number, <c>sol_object</c>) and pass text. A number stays the object's own for as
/// long as it lives; 0 is the script's object, -1 is none.
/// </summary>
internal static unsafe class CScriptObjects
{
    private const int Self = 0, None = -1;

    private sealed class Number { public int Value; }

    private static readonly ConditionalWeakTable<GameObject, Number> Numbers = new();
    private static readonly Dictionary<int, WeakReference<GameObject>> Objects = new();
    private static int _last;
    private static int _forgetAt = 1024;

    private static CScript Script => CScript.Current ?? throw new InvalidOperationException("no C script is running");

    public static Game Game => Script.Game;

    public static int Handle(GameObject? obj)
    {
        if (obj == null || obj.IsDestroyed) return None;
        lock (Objects)
        {
            if (Numbers.TryGetValue(obj, out var number)) return number.Value;
            if (Objects.Count >= _forgetAt)
            {
                foreach (var gone in Objects.Where(o => !o.Value.TryGetTarget(out var target) || target.IsDestroyed).Select(o => o.Key).ToList())
                    Objects.Remove(gone);
                _forgetAt = Math.Max(1024, Objects.Count * 2);
            }
            Numbers.Add(obj, new Number { Value = ++_last });
            Objects[_last] = new WeakReference<GameObject>(obj);
            return _last;
        }
    }

    /// <summary>The object, or null if the number is SOL_NONE or the object is gone.</summary>
    public static GameObject? Find(int handle)
    {
        if (handle == Self) return Script.Self;
        lock (Objects) return Objects.TryGetValue(handle, out var found) && found.TryGetTarget(out var obj) && !obj.IsDestroyed ? obj : null;
    }

    public static GameObject Get(int handle) => Find(handle) ??
        throw new InvalidOperationException(handle == None ? "there is no object (SOL_NONE)" : $"the object {handle} no longer exists (see sol_exists)");

    public static T Component<T>(int handle) where T : Script
    {
        var obj = Get(handle);
        return obj.GetScript<T>() ?? throw new InvalidOperationException($"'{obj.Name}' has no {typeof(T).Name}");
    }

    /// <summary>Writes up to <paramref name="max"/> objects, and says how many there are.</summary>
    public static int Fill(IReadOnlyList<GameObject> objects, int* found, int max)
    {
        for (int i = 0; i < objects.Count && i < max && found != null; i++) found[i] = Handle(objects[i]);
        return objects.Count;
    }

    public static string Text(nint text) => Marshal.PtrToStringUTF8(text) ?? "";

    // Texts given to C stay readable until 16 more have been given
    [ThreadStatic] private static nint[]? _texts;
    [ThreadStatic] private static int _next;

    public static nint Keep(string? text)
    {
        var texts = _texts ??= new nint[16];
        int at = _next = (_next + 1) % texts.Length;
        Marshal.FreeCoTaskMem(texts[at]);
        return texts[at] = Marshal.StringToCoTaskMemUTF8(text ?? "");
    }
}
