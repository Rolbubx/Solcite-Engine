using System.Runtime.CompilerServices;

namespace SolciteEngine.Core;

/// <summary>The identity (GUID) of the things of a scene, kept beside them: it names their file in the project.</summary>
public static class SceneIds
{
    private static readonly ConditionalWeakTable<object, string> Ids = new();

    public static string Of(object thing) => Ids.GetValue(thing, _ => Guid.NewGuid().ToString("N"));

    public static void Set(object thing, string id)
    {
        if (id.Length > 0) Ids.AddOrUpdate(thing, id);
    }
}
