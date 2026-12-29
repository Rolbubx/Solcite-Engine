namespace SolciteEngine.Scripting;

/// <summary>
/// Gives this member to C scripts too: SolciteApiGenerator writes <c>sol_&lt;name in snake_case&gt;</c> (and <c>get_</c> /
/// <c>set_</c> for properties and fields) when the engine is compiled. A <see cref="Core.GameObject"/> or component
/// member takes the object first. On a class, the name is put before those of its members (<c>sol_body_...</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field)]
internal sealed class SolExportAttribute : Attribute
{
    public SolExportAttribute() { }
    public SolExportAttribute(string name) => Name = name;

    public string? Name { get; }
}
