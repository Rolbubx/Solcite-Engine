using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;
using OpenTK.Mathematics;
using Xunit;

namespace SolciteEngine.Tests;

public sealed class ParticleSystemTests
{
    private static ParticleSystem Emitter()
    {
        var system = new GameObject(Primitives.Cube(1f), new Vector3(0f, 2f, 0f)).AddScript<ParticleSystem>();
        (system.Rate, system.Lifetime, system.Randomness) = (10f, 1f, 0f);
        return system;
    }

    private static void Run(ParticleSystem system, float seconds)
    {
        for (int i = 0; i < (int)MathF.Round(seconds * 20f); i++) system.Simulate(0.05f, Array.Empty<Terrain>());
    }

    [Fact]
    public void ParticlesAreBornAtTheRateAndDieAtTheirAge()
    {
        var system = Emitter();
        Run(system, 3f);
        Assert.InRange(system.Count, 9, 11);
        system.Emitting = false;
        Run(system, 1.1f);
        Assert.Equal(0, system.Count);
    }

    [Fact]
    public void NeverMoreThanTheMost()
    {
        var system = Emitter();
        (system.MaxParticles, system.StartBurst) = (5, 50);
        Run(system, 0.1f);
        Assert.Equal(5, system.Count);
    }

    [Fact]
    public void OneCycleWithoutLoop()
    {
        var system = Emitter();
        (system.Loop, system.Duration, system.Lifetime) = (false, 0.5f, 0.2f);
        Run(system, 2f);
        Assert.Equal(0, system.Count);
    }

    [Fact]
    public void BouncingParticlesStayAboveTheFloor()
    {
        var system = Emitter();
        (system.Gravity, system.Speed, system.Lifetime, system.Bounce, system.Shape) = (1f, 0f, 3f, true, EmitterShape.Point);
        Run(system, 2.5f);
        Assert.True(system.Count > 0);
        foreach (var particle in system.Particles) Assert.True(particle.Position.Y >= -0.3f);
    }

    [Fact]
    public void AMarkerHidesItsObjectAndACopyHasItsOwnParticles()
    {
        var obj = new GameObject(Primitives.Cube(1f), Vector3.Zero);
        var system = ParticleSystem.Setup(obj, ParticlePreset.Fire);
        Assert.True(obj.IsPuddle);
        Run(system, 0.5f);
        var copy = obj.Clone().GetScript<ParticleSystem>()!;
        Assert.Equal(system.Rate, copy.Rate);
        Assert.Equal(system.Blend, copy.Blend);
        Assert.Equal(0, copy.Count);
    }
}
