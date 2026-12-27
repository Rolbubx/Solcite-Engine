namespace SolciteEngine.Scripting;

/// <summary>
/// Stands in for a script whose class does not exist (deleted, renamed, or not compiling yet) and keeps its settings, so
/// that saving the scene does not lose them. The editor puts the script back as soon as the class is there; after a
/// rename, type the new name into <see cref="TypeName"/> and recompile.
/// </summary>
public sealed class MissingScript : Script
{
    /// <summary>The class that is missing.</summary>
    public string TypeName = "";

    /// <summary>Its settings, as JSON.</summary>
    public string Values = "{}";
}
