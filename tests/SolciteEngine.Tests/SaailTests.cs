// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

public sealed class SaailTests
{
    private static SaailGrids Grids(Vector3 eye, SaailQuality quality = SaailQuality.Low, float distance = 100f)
    {
        var grids = new SaailGrids();
        grids.Configure(quality, distance);
        grids.Follow(eye);
        return grids;
    }

    private static List<int> FinishAll(SaailGrids grids, Vector3 eye)
    {
        var next = new List<int>();
        grids.Next(eye, grids.Total, newOnly: true, next);
        foreach (int index in next) grids.Finish(index, 1, Vector3.Zero, atOnce: true);
        return next;
    }

    [Theory]
    [InlineData(SaailQuality.Low)]
    [InlineData(SaailQuality.Medium)]
    [InlineData(SaailQuality.High)]
    public void EachGrid_IsFourTimesAsWide_AndTheWidestReachesTheDistance(SaailQuality quality)
    {
        var grids = Grids(Vector3.Zero, quality, 120f);
        Assert.Equal(4f, grids.Spacing(1) / grids.Spacing(0), 4);
        Assert.Equal(4f, grids.Spacing(2) / grids.Spacing(1), 4);
        grids.Reach(2, out var half, out var fade);
        Assert.Equal(120f, half.X + fade.X, 2);
    }

    [Fact]
    public void WhatAGridServes_IsAlwaysInsideIt()
    {
        var grids = Grids(Vector3.Zero);
        var random = new Random(3);
        var eye = Vector3.Zero;
        for (int i = 0; i < 500; i++)
        {
            eye += new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 5f;
            grids.Follow(eye);
            for (int level = 0; level < SaailGrids.Levels; level++)
            {
                float spacing = grids.Spacing(level);
                grids.Reach(level, out var half, out var fade);
                var min = (Vector3)grids.Origin(level) * spacing;
                var max = min + (Vector3)(grids.Counts - Vector3i.One) * spacing;
                var low = eye - half - fade - min + new Vector3(1e-3f);
                var high = max - eye - half - fade + new Vector3(1e-3f);
                Assert.True(low.X >= 0f && low.Y >= 0f && low.Z >= 0f && high.X >= 0f && high.Y >= 0f && high.Z >= 0f);
            }
        }
    }

    [Fact]
    public void Moving_OnlyRedoesTheProbesThatEnter_AndKeepsTheOthersInPlace()
    {
        var grids = Grids(Vector3.Zero);
        FinishAll(grids, Vector3.Zero);
        Assert.Equal(0, grids.PendingCount);
        var before = Enumerable.Range(0, grids.Total).ToDictionary(i => (grids.LevelOf(i), grids.PointOf(i)), i => i);

        var eye = new Vector3(grids.Spacing(0) * 1.3f, 0f, 0f);   // far enough for one step of the finest grid, and only it
        grids.Follow(eye);
        Assert.Equal(grids.Counts.Y * grids.Counts.Z, grids.PendingCount);
        for (int i = 0; i < grids.Total; i++)
            if (grids.StateOf(i).Done) Assert.Equal(before[(grids.LevelOf(i), grids.PointOf(i))], i);
            else Assert.False(before.ContainsKey((grids.LevelOf(i), grids.PointOf(i))));
    }

    [Fact]
    public void SwayingAroundASpot_MovesNothing()
    {
        var grids = Grids(Vector3.Zero);
        float half = grids.Spacing(0) * 0.5f;
        grids.Follow(new Vector3(half * 0.99f));
        FinishAll(grids, Vector3.Zero);
        for (int i = 0; i < 20; i++) grids.Follow(new Vector3(half * (i % 2 == 0 ? 0.9f : 1.1f)));
        Assert.Equal(0, grids.PendingCount);
    }

    [Fact]
    public void Texels_AreUnique_AndWrapAlsoBelowZero()
    {
        var grids = Grids(new Vector3(-513f, -20f, 87f));
        var seen = new HashSet<Vector3i>();
        for (int level = 0; level < SaailGrids.Levels; level++)
            for (int z = 0; z < grids.Counts.Z; z++)
                for (int y = 0; y < grids.Counts.Y; y++)
                    for (int x = 0; x < grids.Counts.X; x++)
                    {
                        // As giTexel in gi_probes.glsl finds it
                        var c = grids.Counts;
                        var w = grids.Wrap(level);
                        var texel = new Vector3i((x + w.X) % c.X + level * c.X, (y + w.Y) % c.Y, (z + w.Z) % c.Z);
                        var probe = grids.Origin(level) + new Vector3i(x, y, z);
                        int index = grids.IndexOf(level, probe);
                        Assert.Equal(texel, grids.Texel(index));
                        Assert.Equal(level, grids.LevelOf(index));
                        Assert.Equal((Vector3)probe * grids.Spacing(level), grids.PointOf(index));
                        Assert.True(seen.Add(texel));
                    }
    }

    [Fact]
    public void NewProbes_ComeFirst_NearestFirst()
    {
        var grids = Grids(Vector3.Zero);
        FinishAll(grids, Vector3.Zero);
        var eye = new Vector3(grids.Spacing(0) * 1.3f, 0f, 0f);
        grids.Follow(eye);
        int entered = grids.PendingCount;
        Assert.True(entered > 0);

        var next = new List<int>();
        grids.Next(eye, entered + 10, newOnly: false, next);
        Assert.Equal(entered + 10, next.Count);
        Assert.All(next.Take(entered), i => Assert.False(grids.StateOf(i).Done));
        Assert.All(next.Skip(entered), i => Assert.True(grids.StateOf(i).Done));
        var distances = next.Take(entered).Select(i => (grids.PointOf(i) - eye).Length).ToList();
        Assert.Equal(distances.OrderBy(d => d), distances);
    }

    [Fact]
    public void EveryProbe_GetsItsTurnAgain()
    {
        var grids = Grids(Vector3.Zero);
        FinishAll(grids, Vector3.Zero);
        var redone = new HashSet<int>();
        var next = new List<int>();
        for (int i = 0; i < 1000; i++)
        {
            grids.Next(Vector3.Zero, 16, newOnly: false, next);
            foreach (int index in next)
            {
                grids.Finish(index, 1, Vector3.Zero, atOnce: true);
                redone.Add(index);
            }
        }
        Assert.Equal(grids.Total, redone.Count);
        Assert.False(grids.Settling);
    }

    [Fact]
    public void ANewProbe_ComesInSmoothly_AndAShutInOneNever()
    {
        var grids = Grids(Vector3.Zero);
        var next = new List<int>();
        grids.Next(Vector3.Zero, 2, newOnly: true, next);
        Assert.True(grids.Shifts[next[0]].W < 0f);   // not done yet
        grids.Finish(next[0], 1, new Vector3(0.1f, 0f, 0f), atOnce: false);
        grids.Finish(next[1], 1, null, atOnce: false);
        Assert.InRange(grids.Shifts[next[0]].W, 0.001f, 0.1f);
        Assert.Equal(0f, grids.Shifts[next[1]].W);
        grids.FadeIn(0.1f);
        Assert.InRange(grids.Shifts[next[0]].W, 0.1f, 0.9f);
        for (int i = 0; i < 10; i++) grids.FadeIn(0.1f);
        Assert.Equal(new Vector4(0.1f, 0f, 0f, 1f), grids.Shifts[next[0]]);
        Assert.Equal(0f, grids.Shifts[next[1]].W);
    }

    [Fact]
    public void ChangedStates_HoldWhatTheGpuHasToHear()
    {
        var grids = Grids(Vector3.Zero);
        Assert.Equal(Enumerable.Range(0, grids.Total), grids.ChangedStates.Distinct().Order());   // all "not done yet"
        FinishAll(grids, Vector3.Zero);
        grids.ChangedStates.Clear();
        grids.Follow(Vector3.Zero);
        grids.FadeIn(0.1f);
        Assert.Empty(grids.ChangedStates);

        grids.Follow(new Vector3(grids.Spacing(0) * 1.3f, 0f, 0f));
        Assert.Equal(grids.PendingCount, grids.ChangedStates.Count);
        Assert.All(grids.ChangedStates, i => Assert.False(grids.StateOf(i).Done));

        int entered = grids.ChangedStates[0];
        grids.ChangedStates.Clear();
        grids.Finish(entered, 0, Vector3.Zero, atOnce: false);
        grids.FadeIn(0.1f);
        Assert.Equal(new[] { entered }, grids.ChangedStates.Distinct());
    }

    [Fact]
    public void Turns_CountFromWhenAProbeEntered()
    {
        var grids = Grids(Vector3.Zero);
        var probe = grids.Origin(0);
        int index = grids.IndexOf(0, probe);
        for (int turn = 0; turn < 3; turn++)
        {
            Assert.Equal(turn, grids.TurnOf(index));
            grids.Finish(index, 0, Vector3.Zero, atOnce: true);
        }
        grids.Follow(new Vector3(grids.Spacing(0) * 1.3f, 0f, 0f));   // it leaves, another one takes its place
        Assert.Equal(0, grids.TurnOf(index));
    }

    [Fact]
    public void ChangingTheSize_StartsAgain()
    {
        var grids = Grids(Vector3.Zero);
        FinishAll(grids, Vector3.Zero);
        Assert.False(grids.Configure(SaailQuality.Low, 100f));
        Assert.True(grids.Configure(SaailQuality.Low, 150f));
        Assert.Equal(grids.Total, grids.PendingCount);
        Assert.True(grids.Configure(SaailQuality.High, 150f));
        Assert.False(grids.Configure(SaailQuality.High, 150f));
        grids.Configure(SaailQuality.High, float.NaN);
        Assert.True(float.IsFinite(grids.Spacing(0)));
    }

    [Fact]
    public void Signature_WithoutABox_CountsEveryObject()
    {
        Mesh.Headless = true;
        var scene = new Scene();
        var far = new GameObject(Primitives.Cube());
        far.Transform.Position = new Vector3(200f, 0f, 0f);
        int Signature() => IrradianceSignature.Of(scene, new[] { far }, near: null, shadows: true);
        int first = Signature();
        Assert.Equal(first, Signature());
        far.Transform.Position = new Vector3(210f, 0f, 0f);
        Assert.NotEqual(first, Signature());
    }

    [Fact]
    public void Settings_AreOffByDefault_AndSettableByName()
    {
        var saail = new SaailSettings();
        Assert.False(saail.Enabled);
        Assert.Equal(new[] { "Detail", "Distance", "Enabled", "Intensity", "Mode", "Quality" }, ParameterAccess.Describe(saail).Select(p => p.Name));
        Assert.True(ParameterAccess.TrySet(saail, "quality", "High"));
        Assert.Equal(SaailQuality.High, saail.Quality);
        Assert.Equal(SaailMode.Standard, saail.Mode);
        Assert.True(ParameterAccess.TrySet(saail, "mode", "Advanced"));
        Assert.Equal(SaailMode.Advanced, saail.Mode);
        Assert.True(saail.Detail);
        Assert.True(ParameterAccess.TrySet(saail, "detail", false));
        Assert.False(saail.Detail);
    }

    [Fact]
    public void Detail_KnowsWhatMoved_SinceItsLastFrame()
    {
        Mesh.Headless = true;
        var box = new GameObject(Primitives.Cube(1f), Vector3.Zero);
        Assert.False(box.MovedSince(0));   // never seen: there is no telling
        box.RememberPlace(1);
        Assert.False(box.MovedSince(1));
        box.Position = new Vector3(0.1f, 0f, 0f);
        Assert.True(box.MovedSince(1));
        Assert.Equal(Vector3.Zero, box.PlaceBefore.ExtractTranslation());
        Assert.False(box.MovedSince(2));   // out of sight for a frame: where it was then is not known
    }

    [Fact]
    public void Detail_ReachesALittleFurtherThanTheNextProbe_AndNotTooFar()
    {
        Assert.Equal(1.25f, SaailDetail.ReachFor(1f));
        Assert.Equal(4f, SaailDetail.ReachFor(20f));
        // At the furthest use a reach covers exactly the four texels the shader asks for at least
        float texel = 2f / 540f;
        Assert.Equal(4f, 1.25f / (SaailDetail.FurthestUse(1.25f, texel) * texel), 3);
    }

    [Fact]
    public void Asail_SendsAsManyRaysAsFitInItsTime()
    {
        Assert.Equal(1f, SaailDetail.PickRays(most: 1f, budget: 5f, cost: 0f, now: 0f));     // not measured yet
        Assert.Equal(4f, SaailDetail.PickRays(4f, 10f, 1f, 4f));
        Assert.Equal(0.5f, SaailDetail.PickRays(1f, 5f, 8f, 1f));
        Assert.Equal(0.25f, SaailDetail.PickRays(1f, 5f, 1000f, 1f));                        // never none at all
        // Around the edge it stays where it is, from either side
        Assert.Equal(1f, SaailDetail.PickRays(1f, 5f, 4.5f, 1f));
        Assert.Equal(0.5f, SaailDetail.PickRays(1f, 5f, 4.5f, 0.5f));
        Assert.Equal(1f, SaailDetail.PickRays(1f, 5f, 3.5f, 0.5f));
    }

    [Fact]
    public void Settings_AreExported()
    {
        Assert.Equal("global::SolciteEngine.Core.SaailQuality.High", SolciteEngine.Editor.Export.CodeWriter.Literal(SaailQuality.High));
    }

    [Fact]
    public void Collaboration_SharesTheSettings()
    {
        Mesh.Headless = true;
        SaailSettings here = new(), there = new();
        Scene a = new(), b = new();
        SolciteEngine.Editor.Collab.CollabSync Sync(Scene scene, SaailSettings saail) => new(() => scene, null, _ => null, (_, _) => { }, _ => { }, saail);
        var host = Sync(a, here);
        var guest = Sync(b, there);
        host.Prime();
        (here.Enabled, here.Mode, here.Quality, here.Distance, here.Detail) = (true, SaailMode.Advanced, SaailQuality.High, 60f, false);
        foreach (var op in host.Poll(slow: true)) guest.Apply(op);
        Assert.True(there.Enabled);
        Assert.Equal(SaailMode.Advanced, there.Mode);
        Assert.Equal(SaailQuality.High, there.Quality);
        Assert.Equal(60f, there.Distance);
        Assert.False(there.Detail);
        Assert.Empty(guest.Poll(slow: true));   // nothing echoes back
    }
}
