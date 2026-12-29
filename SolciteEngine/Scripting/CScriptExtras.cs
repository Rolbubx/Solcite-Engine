using OpenTK.Mathematics;
using SolciteEngine.Core;
using ForceMode = SolciteEngine.Scripting.ForceMode;

namespace SolciteEngine.Scripting;

/// <summary>The functions of the C API whose C# form C cannot call as it is (optional values, structures, generics).</summary>
internal static class CScriptExtras
{
    [SolExport] public static bool Exists(int obj) => CScriptObjects.Find(obj) != null;

    /// <summary>The object's own number, to keep or pass around (SOL_SELF only means "the script's object").</summary>
    [SolExport] public static GameObject Handle(GameObject obj) => obj;

    [SolExport] public static GameObject Spawn(string primitive, Vector3 position) => CScriptObjects.Game.Spawn(primitive, position);
    [SolExport] public static GameObject SpawnColored(string primitive, Vector3 position, Color4 color) => CScriptObjects.Game.Spawn(primitive, position, color);
    [SolExport] public static void Destroy(GameObject obj) => CScriptObjects.Game.Destroy(obj);
    [SolExport] public static void DestroyAfter(GameObject obj, float seconds) => CScriptObjects.Game.Destroy(obj, seconds);
    [SolExport] public static float Random(float min, float max) => CScriptObjects.Game.Random(min, max);
    [SolExport] public static int RandomInt(int min, int max) => CScriptObjects.Game.Random(min, max);
    [SolExport] public static void PlaySound(string file, float volume) => CScriptObjects.Game.PlaySound(file, volume);
    [SolExport] public static void PlaySoundAt(string file, float volume, Vector3 at) => CScriptObjects.Game.PlaySound(file, volume, at);

    [SolExport]
    public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GameObject? hit, out Vector3 point, out float distance)
    {
        var found = CScriptObjects.Game.Raycast(origin, direction, maxDistance);
        (hit, point, distance) = (found?.Object, found?.Point ?? default, found?.Distance ?? 0f);
        return found != null;
    }

    [SolExport]
    public static bool MouseHit(out GameObject? hit, out Vector3 point)
    {
        var found = CScriptObjects.Game.MouseHit;
        (hit, point) = (found?.Object, found?.Point ?? default);
        return found != null;
    }

    [SolExport]
    public static bool PhysicsRaycast(Vector3 origin, Vector3 direction, float maxDistance, GameObject? ignore,
        out GameObject? hit, out Vector3 point, out Vector3 normal, out float distance)
    {
        var found = CScriptObjects.Game.PhysicsRaycast(origin, direction, maxDistance, ignore);
        (hit, point, normal, distance) = (found?.Object, found?.Point ?? default, found?.Normal ?? default, found?.Distance ?? 0f);
        return found != null;
    }

    [SolExport]
    public static Vector3 MoveAndSlide(GameObject obj, Vector3 delta, float radius, out bool grounded)
    {
        var result = obj.MoveAndSlide(delta, radius);
        grounded = result.Grounded;
        return result.Position;
    }

    /// <summary>Gives the object a Rigidbody if it has none.</summary>
    [SolExport]
    public static void AddBody(GameObject obj)
    {
        if (obj.GetScript<Rigidbody>() == null) obj.AddScript<Rigidbody>();
    }

    [SolExport] public static bool HasBody(GameObject obj) => obj.GetScript<Rigidbody>() != null;
}
