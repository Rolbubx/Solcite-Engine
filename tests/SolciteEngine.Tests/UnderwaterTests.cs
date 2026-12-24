using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Effects;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Which water a camera is in. No window needed.</summary>
public sealed class UnderwaterTests
{
    private static Water? Around(Vector3 eye, out bool submerged, params Water[] waters) => UnderwaterEffect.Around(waters, eye, 0.15f, out submerged);

    [Fact]
    public void ACameraIsAbove_HalfIn_OrSubmerged()
    {
        var lake = new Water(0f, 10f, 0f, 40f, 20f) { WaveHeight = 0f };
        Assert.Null(Around(new(0f, 10.3f, 0f), out bool submerged, lake));
        Assert.Same(lake, Around(new(0f, 10.1f, 0f), out submerged, lake));
        Assert.False(submerged);
        Assert.Same(lake, Around(new(0f, 9.9f, 0f), out submerged, lake));
        Assert.False(submerged);
        Assert.Same(lake, Around(new(0f, 9.5f, 0f), out submerged, lake));
        Assert.True(submerged);
    }

    [Fact]
    public void BesideAWater_FarUnderIt_OrWithItOff_ThereIsNone()
    {
        var pond = new Water(0f, 10f, 0f, 40f, 20f) { UnderwaterDepth = 3f };
        Assert.Null(Around(new(21f, 8f, 0f), out _, pond));
        Assert.Null(Around(new(0f, 6f, 0f), out bool submerged, pond));   // in the cellar
        Assert.False(submerged);
        Assert.NotNull(Around(new(0f, 8f, 0f), out _, pond));
        pond.UnderwaterDepth = 0f;
        Assert.Null(Around(new(0f, 9.9f, 0f), out _, pond));
        pond.UnderwaterDepth = 100f;
        pond.Enabled = false;
        Assert.Null(Around(new(0f, 8f, 0f), out _, pond));
    }

    [Fact]
    public void OfTwoWaters_TheUpperOneCounts()
    {
        var sea = new Water(0f, 0f, 0f, 1f, 1f) { ReachHorizon = true };
        var pool = new Water(0f, 5f, 0f, 10f, 10f);
        Assert.Same(pool, Around(new(0f, -2f, 0f), out _, sea, pool));
        Assert.Same(pool, Around(new(0f, -2f, 0f), out _, pool, sea));
        Assert.Same(sea, Around(new(50f, -2f, 0f), out _, sea, pool));
        Assert.Null(Around(new(50f, 2f, 0f), out _, sea, pool));
    }
}

/// <summary>What it looks like.</summary>
[Collection(RenderingCollection.Name)]
public class UnderwaterRenderingTests
{
    private const int Width = ClusterOcclusionTests.Width, Height = ClusterOcclusionTests.Height;

    /// <summary>A lake at y = 0, 5 m deep, with posts standing in it that reach out of the water.</summary>
    private static (Scene Scene, Water Lake) Lake(float waves)
    {
        var scene = ClusterOcclusionTests.Lit();
        scene.Skybox = new Skybox(new PhysicalSky());
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, -5.5f, 0f)) { Scale = new Vector3(200f, 1f, 200f), Color = new Color4(0.8f, 0.7f, 0.5f, 1f) });
        for (int i = 0; i < 6; i++)
            scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(i % 2 * 3f - 1.5f, -1.5f, -3f - i * 2.5f)) { Scale = new Vector3(0.5f, 7f, 0.5f), Color = new Color4(0.8f, 0.25f, 0.15f, 1f) });
        var lake = new Water(0f, 0f, 0f, 200f, 200f) { WaveHeight = waves };
        if (waves == 0f) (lake.RippleStrength, lake.SmallWaves, lake.FoamAmount) = (0f, 0f, 0f);
        scene.Add(lake);
        return (scene, lake);
    }

    private static List<byte[]> Draw(Scene scene, Action<Renderer> set, params (Vector3 From, Vector3 At)[] views)
    {
        var errors = new List<ErrorCode>();
        var frames = ClusterOcclusionTests.Draw(scene, views.Select(v => new ClusterOcclusionTests.View(v.From, v.At)).ToList(),
            set,
            _ => { for (var e = GL.GetError(); e != ErrorCode.NoError; e = GL.GetError()) errors.Add(e); });
        Assert.Empty(errors);
        return frames.Select(f => f.Pixels).ToList();
    }

    private static void On(Renderer renderer) => renderer.Post.Add(new UnderwaterEffect());
    private static void Off(Renderer renderer) { }

    private static int Changed(byte[] a, byte[] b, int fromRow = 0, int toRow = Height)
    {
        int count = 0;
        for (int p = fromRow * Width * 4; p < toRow * Width * 4; p += 4)
            if (Math.Abs(a[p] - b[p]) > 1 || Math.Abs(a[p + 1] - b[p + 1]) > 1 || Math.Abs(a[p + 2] - b[p + 2]) > 1) count++;   // 1 is rounding
        return count;
    }

    private static Vector3 Mean(byte[] pixels, int fromRow, int toRow)   // rows count from the bottom
    {
        var sum = Vector3.Zero;
        for (int p = fromRow * Width * 4; p < toRow * Width * 4; p += 4) sum += new Vector3(pixels[p], pixels[p + 1], pixels[p + 2]);
        return sum / ((toRow - fromRow) * Width);
    }

    [GlFact]
    public void EveryViewIsDrawnWithoutErrors()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, _) = Lake(0.18f);
            using (scene)
            {
                scene.Update(3f);
                var ahead = new Vector3(0f, 0f, -20f);
                var views = new[]
                {
                    ("above", new Vector3(0f, 1.5f, 5f), new Vector3(0f, -1f, -10f)),
                    ("half", new Vector3(0f, 0.02f, 3f), new Vector3(0f, 0f, -10f)),
                    ("half 2", new Vector3(1f, 0.05f, 4f), new Vector3(0f, 0f, -10f)),
                    ("half 3", new Vector3(3f, 0.0f, 5f), new Vector3(0f, 0.5f, -10f)),
                    ("half 4", new Vector3(-2f, 0.1f, 3f), new Vector3(0f, -0.5f, -10f)),
                    ("under", new Vector3(0f, -1.2f, 3f), new Vector3(0f, -1.2f, -10f)),
                    ("up", new Vector3(0f, -3f, 0f), new Vector3(0f, 2f, -4f)),
                    ("deep", new Vector3(0f, -4.5f, 6f), new Vector3(0f, -3.5f, -10f)),
                };
                var frames = Draw(scene, On, views.Select(v => (v.Item2, v.Item3)).ToArray());
                for (int i = 0; i < views.Length; i++) SoftwareRasterizerTests.Save(frames[i], "underwater " + views[i].Item1);
            }
        });
    }

    [GlFact]
    public void AboveTheWater_NothingChanges()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, _) = Lake(0.18f);
            using (scene)
            {
                scene.Update(3f);
                var view = (new Vector3(0f, 1.5f, 5f), new Vector3(0f, -1f, -10f));
                Assert.Equal(0, Changed(Draw(scene, On, view)[0], Draw(scene, Off, view)[0]));
            }
        });
    }

    [GlFact]
    public void HalfInStillWater_ThePictureIsSplitAtTheHorizon_AndColoursFadeWithDistance()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, _) = Lake(0f);
            using (scene)
            {
                scene.Update(1f);
                var level = (new Vector3(0f, 0f, 3f), new Vector3(0f, 0f, -10f));
                var with = Draw(scene, On, level)[0];
                var without = Draw(scene, Off, level)[0];
                SoftwareRasterizerTests.Save(with, "underwater still");
                Assert.Equal(0, Changed(with, without, Height / 2 + 12));
                Assert.True(Changed(with, without, 0, Height / 2 - 12) > Width * (Height / 2 - 12) * 0.99f);

                // The same bed from 2 m and from 5 m down: further away less of it is left, red least of all
                var down = Draw(scene, On, (new Vector3(20f, -3f, 0f), new Vector3(20f, -5f, -0.1f)), (new Vector3(20f, -0.5f, 0f), new Vector3(20f, -5f, -0.1f)));
                Vector3 near = Mean(down[0], 0, Height), far = Mean(down[1], 0, Height);
                Assert.True(far.X < near.X * 0.75f, $"red {near.X} then {far.X}");
                Assert.True(far.X / near.X < far.Z / near.Z, $"near {near}, far {far}");
            }
        });
    }

    /// <summary>Where the picture is in the water, the surface or something in the water must show, never the bare sky next to it.</summary>
    [GlFact]
    public void TheWaterline_MeetsTheWaves()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, lake) = Lake(0.18f);
            using (scene)
            {
                scene.Skybox = null;
                scene.Update(3f);
                // So bright that no part of the surface lets the background through as it is
                scene.AmbientIntensity = 100f;
                lake.ShallowColor = lake.DeepColor = Color4.White;
                var views = Enumerable.Range(0, 8).Select(i => (new Vector3(0f, 0.012f * i, 3f), new Vector3(0f, 0.012f * i, -10f))).ToArray();
                void Magenta(Renderer r, float density)
                {
                    r.ClearColor = new Color4(1f, 0f, 1f, 1f);
                    r.Post.Add(new UnderwaterEffect { Density = density, DepthDimming = 0f, Distortion = 0f, Waterline = 0f });
                }
                var clear = Draw(scene, r => Magenta(r, 0f), views);   // the water takes nothing away: what is behind it shows as it is
                var hazy = Draw(scene, r => Magenta(r, 1f), views);
                int split = 0;
                for (int v = 0; v < views.Length; v++)
                {
                    int air = 0, gap = 0;
                    byte r = 0, g = 0, b = 0;
                    var c = clear[v];
                    for (int p = Height * 6 / 10 * Width * 4; p < c.Length; p += 4)
                    {
                        if (c[p + 1] > 20 || c[p] < 150 || c[p + 2] < 150) continue;   // not the bare background
                        (r, g, b) = (c[p], c[p + 1], c[p + 2]);
                        if (hazy[v][p] == r && hazy[v][p + 1] == g && hazy[v][p + 2] == b) air++;
                        else gap++;
                    }
                    if (air > 1000 && air < Width * Height * 4 / 10 * 95 / 100) split++;
                    Assert.True(gap < Width, $"view {v}: {gap} pixels between the waterline and the waves, {air} of air");   // about one row
                }
                Assert.True(split >= 2, $"the waterline is in {split} pictures");
            }
        });
    }

    [GlFact]
    public void UnderWater_TheFogOfTheAirIsGone()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, _) = Lake(0.1f);
            using (scene)
            {
                scene.Update(1f);
                var view = (new Vector3(0f, -4f, 6f), new Vector3(0f, -4.5f, -10f));
                var clear = Draw(scene, On, view)[0];
                scene.Fog = 0.05f;
                Assert.Equal(0, Changed(clear, Draw(scene, On, view)[0], 0, Height / 3));   // the bed; the sky above has fog
            }
        });
    }

    [GlFact]
    public void ItWorksWithTemporalAntiAliasingAndTheOtherEffects()
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var (scene, _) = Lake(0.18f);
            using (scene)
            {
                scene.Fog = 0.003f;
                scene.Update(3f);
                var half = (new Vector3(0f, 0.02f, 3f), new Vector3(0f, 0f, -10f));
                var frames = Draw(scene, r =>
                {
                    r.Post.Add(new SsaoEffect());
                    r.Post.Add(new VolumetricFogEffect());
                    r.Post.Add(new TaaEffect());
                    r.Post.Add(new UnderwaterEffect());
                    r.Post.Add(new BloomEffect());
                }, Enumerable.Repeat(half, 8).ToArray());
                SoftwareRasterizerTests.Save(frames[^1], "underwater with effects");
                var picture = frames[^1];
                Assert.True(Mean(picture, 0, Height / 4).Z > Mean(picture, 0, Height / 4).X * 2f, "the lower half is blue");
            }
        });
    }
}
