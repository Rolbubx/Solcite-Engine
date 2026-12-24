using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using SolciteEngine.Editor;
using SolciteEngine.Scripting;
using Xunit;

namespace SolciteEngine.Tests;

/// <summary>The API tab: every public scripting type is listed, the descriptions read cleanly, and search knows synonyms.</summary>
public sealed class ApiReferenceTests
{
    /// <summary>Written out here, not read from ApiReference, so a change to the tab's own filter cannot hide a type from this test.</summary>
    private static readonly string[] ScriptNamespaces =
    {
        "SolciteEngine.Core", "SolciteEngine.Core.Physics", "SolciteEngine.Core.Fluid", "SolciteEngine.Scripting", "SolciteEngine.UI",
        "SolciteEngine.Player.Data", "OpenTK.Mathematics",
    };

    private static readonly Regex ValueTypeNullDefault = new(
        @"\b(Vector[234]\w*|Quaternion|Matrix4|Color4|float|int|bool|double|ForceMode|Keys|MouseButton)\s+\w+\s*=\s*null\b");

    /// <summary>
    /// A hole left where an inline tag was dropped: a punctuation mark cut off from its word ("touched ." , "by ,") or a bracket
    /// followed by a space. A file extension such as ".bin" is not a hole: its dot is glued to the word.
    /// </summary>
    private static readonly Regex Hole = new(@"\s[.,](?=\s|$)|\s\)|\( ");

    [Fact]
    public void Every_public_script_type_is_listed()
    {
        var assemblies = new[] { typeof(Script).Assembly, typeof(Vector3).Assembly };
        var expected = assemblies
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t.Namespace is { } ns && ScriptNamespaces.Contains(ns) && !t.IsNested && !t.Name.StartsWith('<'))
            .Select(t => t.Name)
            .ToHashSet();

        var listed = new ApiReference().All.Select(t => t.Name).ToHashSet();

        Assert.NotEmpty(expected);
        Assert.DoesNotContain(expected, name => !listed.Contains(name));
    }

    [Fact]
    public void Named_types_are_filed_under_their_topic()
    {
        var api = new ApiReference();
        Assert.Equal("Physics", api.All.Single(t => t.Name == "Rigidbody").Topic);
        Assert.Equal("Maths", api.All.Single(t => t.Name == "Vector3").Topic);
    }

    [Fact]
    public void No_description_has_a_hole_before_punctuation_or_after_a_bracket()
    {
        var api = new ApiReference();
        var summaries = api.All.Select(t => t.Summary)
            .Concat(api.All.SelectMany(t => t.Members).Select(m => m.Summary))
            .ToList();

        // The docs must actually be loaded, or this test would pass on empty strings.
        Assert.Contains(summaries, s => s.Length > 0);

        Assert.DoesNotContain(summaries, s => Hole.IsMatch(s));
    }

    [Fact]
    public void Struct_parameters_default_to_default_not_null()
    {
        var signatures = new ApiReference().All.SelectMany(t => t.Members).Select(m => m.Signature).ToList();
        Assert.DoesNotContain(signatures, s => ValueTypeNullDefault.IsMatch(s));
    }

    [Fact]
    public void Members_are_listed_most_used_first()
    {
        foreach (var type in new ApiReference().All)
        {
            var uses = type.Members.Select(m => m.Uses).ToList();
            Assert.Equal(uses.OrderByDescending(u => u), uses);
        }
    }

    [Fact]
    public void Searching_push_finds_AddForce()
    {
        var found = new ApiReference().Search("push")
            .SelectMany(t => t.Members)
            .Select(m => m.Signature)
            .ToList();
        Assert.Contains(found, s => s.Contains("AddForce"));
    }
}
