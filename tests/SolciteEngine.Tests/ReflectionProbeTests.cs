using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Tests;

/// <summary>Reflection probes are saved into the generated game as code: every setting must be writable as a literal.</summary>
public sealed class ReflectionProbeTests
{
    [Fact]
    public void EverySetting_CanBeWrittenAsCode()
    {
        var probe = new ReflectionProbe(new Vector3(1f, 2f, 3f))
        {
            Radius = 20f, Resolution = 256, Realtime = true, Interval = 0.5f, BoxSize = new Vector3(10f, 4f, 8f), DiffuseInfluence = 0.5f,
        };

        var written = new List<string>();
        foreach (var parameter in ParameterAccess.Describe(probe))
            if (parameter.Value != null) written.Add($"{parameter.Name} = {CodeWriter.Literal(parameter.Value)}");

        Assert.Contains(written, l => l.StartsWith("Radius = 20f"));
        Assert.Contains(written, l => l.StartsWith("Resolution = 256"));
        Assert.Contains(written, l => l.StartsWith("Realtime = true"));
        Assert.Contains(written, l => l.StartsWith("BoxSize = new Vector3(10f, 4f, 8f)"));
    }

    [Fact]
    public void BoxIsTwiceTheRadius_UnlessSet()
    {
        var probe = new ReflectionProbe(new Vector3(0f, 1f, 0f)) { Radius = 5f };
        probe.GetBox(out var min, out var max);
        Assert.Equal(new Vector3(-5f, -4f, -5f), min);
        Assert.Equal(new Vector3(5f, 6f, 5f), max);

        probe.BoxSize = new Vector3(4f, 0f, 2f);
        probe.GetBox(out min, out max);
        Assert.Equal(new Vector3(-2f, -4f, -1f), min);
        Assert.Equal(new Vector3(2f, 6f, 1f), max);
    }
}
