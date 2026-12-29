using System.Text;
using System.Text.Json;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;

namespace SolciteEngine.Tests;

/// <summary>Skeletal animation: skinned models load with their bones and clips, the Animator poses them. No window needed.</summary>
public sealed class AnimationTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "solcite-anim-" + Guid.NewGuid().ToString("N"));

    static AnimationTests()
    {
        Mesh.Headless = true;
        PreloadAssimp();
    }

    /// <summary>
    /// The Assimp library comes with the NuGet package under runtimes/&lt;rid&gt;/native, where the loader of Silk.NET does not
    /// look. Loading it first lets the system find it by its name afterwards (a machine without Assimp still runs these tests).
    /// </summary>
    internal static void PreloadAssimp()
    {
        string rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-x64" : "linux-x64";
        string folder = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native");
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*assimp*"))
        {
            try { System.Runtime.InteropServices.NativeLibrary.Load(file); break; }
            catch (Exception) { /* not loadable here: the tests will say so */ }
        }
    }

    public AnimationTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true);
    }

    /// <summary>
    /// A glTF arm: a flat strip from y = 0 to y = 2 skinned to two bones (Bone0 at the origin, Bone1 one metre up, its child).
    /// Clip "Bend" turns Bone1 90 degrees about Z over one second; clip "Straight" leaves it alone.
    /// </summary>
    private string WriteArm()
    {
        var bytes = new List<byte>();
        int Add(params float[] values) { int at = bytes.Count; foreach (var v in values) bytes.AddRange(BitConverter.GetBytes(v)); return at; }
        int AddBytes(params byte[] values) { int at = bytes.Count; bytes.AddRange(values); while (bytes.Count % 4 != 0) bytes.Add(0); return at; }

        var positions = new List<float>();
        foreach (float y in new[] { 0f, 1f, 2f }) { positions.AddRange(new[] { -0.1f, y, 0f }); positions.AddRange(new[] { 0.1f, y, 0f }); }
        int positionAt = Add(positions.ToArray());
        int indexAt = AddBytes(new byte[] { 0, 0, 1, 0, 2, 0, 1, 0, 3, 0, 2, 0, 2, 0, 3, 0, 4, 0, 3, 0, 5, 0, 4, 0 }.Select(b => b).ToArray());   // u16 pairs
        var joints = new List<byte>();
        for (int v = 0; v < 6; v++) joints.AddRange(v < 2 ? new byte[] { 0, 0, 0, 0 } : v < 4 ? new byte[] { 0, 1, 0, 0 } : new byte[] { 1, 0, 0, 0 });
        int jointAt = AddBytes(joints.ToArray());
        var weights = new List<float>();
        for (int v = 0; v < 6; v++) weights.AddRange(v < 2 ? new[] { 1f, 0f, 0f, 0f } : v < 4 ? new[] { 0.5f, 0.5f, 0f, 0f } : new[] { 1f, 0f, 0f, 0f });
        int weightAt = Add(weights.ToArray());
        int inverseAt = Add(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1,  1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1);
        int timeAt = Add(0f, 1f);
        float s = MathF.Sqrt(0.5f);
        int bendAt = Add(0, 0, 0, 1, 0, 0, s, s);
        int straightAt = Add(0, 0, 0, 1, 0, 0, 0, 1);
        int total = bytes.Count;

        var gltf = new
        {
            asset = new { version = "2.0" },
            scene = 0,
            scenes = new[] { new { nodes = new[] { 0, 1 } } },
            nodes = new object[]
            {
                new { name = "Arm", mesh = 0, skin = 0 },
                new { name = "Bone0", children = new[] { 2 } },
                new { name = "Bone1", translation = new[] { 0f, 1f, 0f } },
            },
            skins = new[] { new { joints = new[] { 1, 2 }, inverseBindMatrices = 4, skeleton = 1 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0, JOINTS_0 = 2, WEIGHTS_0 = 3 }, indices = 1 } } } },
            animations = new object[]
            {
                new
                {
                    name = "Bend",
                    samplers = new[] { new { input = 5, output = 6, interpolation = "LINEAR" } },
                    channels = new[] { new { sampler = 0, target = new { node = 2, path = "rotation" } } },
                },
                new
                {
                    name = "Straight",
                    samplers = new[] { new { input = 5, output = 7, interpolation = "LINEAR" } },
                    channels = new[] { new { sampler = 0, target = new { node = 2, path = "rotation" } } },
                },
            },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = 6, type = "VEC3", min = new[] { -0.1f, 0f, 0f }, max = new[] { 0.1f, 2f, 0f } },
                new { bufferView = 1, componentType = 5123, count = 12, type = "SCALAR" },
                new { bufferView = 2, componentType = 5121, count = 6, type = "VEC4" },
                new { bufferView = 3, componentType = 5126, count = 6, type = "VEC4" },
                new { bufferView = 4, componentType = 5126, count = 2, type = "MAT4" },
                new { bufferView = 5, componentType = 5126, count = 2, type = "SCALAR", min = new[] { 0f }, max = new[] { 1f } },
                new { bufferView = 6, componentType = 5126, count = 2, type = "VEC4" },
                new { bufferView = 7, componentType = 5126, count = 2, type = "VEC4" },
            },
            bufferViews = new object[]
            {
                new { buffer = 0, byteOffset = positionAt, byteLength = 72 },
                new { buffer = 0, byteOffset = indexAt, byteLength = 24 },
                new { buffer = 0, byteOffset = jointAt, byteLength = 24 },
                new { buffer = 0, byteOffset = weightAt, byteLength = 96 },
                new { buffer = 0, byteOffset = inverseAt, byteLength = 128 },
                new { buffer = 0, byteOffset = timeAt, byteLength = 8 },
                new { buffer = 0, byteOffset = bendAt, byteLength = 32 },
                new { buffer = 0, byteOffset = straightAt, byteLength = 32 },
            },
            buffers = new[] { new { byteLength = total, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes.ToArray()) } },
        };
        string path = Path.Combine(_temp, "arm.gltf");
        File.WriteAllText(path, JsonSerializer.Serialize(gltf));
        return path;
    }

    private (Scene scene, GameObject arm, Animator animator) Setup(Action<Animator>? configure = null)
    {
        var scene = new Scene { Simulate = true };
        var arm = new GameObject(Model.Load(WriteArm()), Vector3.Zero) { Name = "Arm" };
        var animator = arm.AddScript<Animator>();
        configure?.Invoke(animator);
        scene.Add(arm);
        scene.Update(0.0001f);   // starts the scripts
        return (scene, arm, animator);
    }

    /// <summary>Where the skinning puts the vertex, in the model's space (what the GPU computes).</summary>
    private static Vector3 Skinned(GameObject arm, int vertex)
    {
        var mesh = arm.Model.Parts[0].Mesh;
        var skin = mesh.Skin!;
        var vs = skin.Vertices[vertex];
        var position = mesh.Vertices[vertex].Position;
        var result = Vector3.Zero;
        for (int k = 0; k < 4; k++)
        {
            float weight = vs.Weights[k];
            if (weight <= 0f) continue;
            int bone = (int)vs.Bones[k];
            result += Vector3.TransformPosition(position, skin.BoneOffsets[bone] * arm.Pose!.NodeMatrix(skin.BoneNodes[bone])) * weight;
        }
        return result;
    }

    private static int TopVertex(GameObject arm) =>
        Enumerable.Range(0, arm.Model.Parts[0].Mesh.Vertices.Length).First(v => arm.Model.Parts[0].Mesh.Vertices[v].Position is { Y: > 1.9f, X: > 0f });

    private static void Run(Scene scene, float seconds, float dt = 1f / 60f)
    {
        for (int i = 0; i < (int)MathF.Round(seconds / dt); i++) scene.Update(dt);
    }

    [Fact]
    public void AnImportedRigSwaysOnTopOfItsAnimation()
    {
        var model = Model.Load(WriteArm());
        Assert.True(model.CanSway);
        var scene = new Scene();
        var arm = new GameObject(model, Vector3.Zero) { Foliage = new FoliageSway() };
        var animator = arm.AddScript<Animator>();
        animator.Clip = "Bend";
        animator.Loop = false;
        scene.Add(arm);
        int bone = model.Skeleton!.IndexOf("Bone1");

        for (int i = 0; i < 20; i++) scene.Update(0.1f);   // the clip ends: a quarter turn about Z

        var up = Vector3.TransformNormal(Vector3.UnitY, arm.Pose!.NodeMatrix(bone));
        Assert.True(up.X < -0.7f, "the animation still plays");
        arm.Foliage = null;
        var still = Vector3.TransformNormal(Vector3.UnitY, arm.Pose!.NodeMatrix(bone));
        Assert.True((up - still).Length > 0.01f, "the wind added to it");
    }

    [Fact]
    public void SkinnedModel_LoadsWithItsBonesAndClips()
    {
        var model = Model.Load(WriteArm());

        Assert.NotNull(model.Skeleton);
        Assert.Contains("Bone1", model.Skeleton!.Names);
        Assert.Equal(new[] { "Bend", "Straight" }, model.Animations.Select(a => a.Name).OrderBy(n => n));
        Assert.InRange(model.Animations.First(a => a.Name == "Bend").Duration, 0.99f, 1.01f);
        var skin = model.Parts[0].Mesh.Skin;
        Assert.NotNull(skin);
        Assert.Equal(6, skin!.Vertices.Length);
        Assert.All(skin.Vertices, v => Assert.InRange(v.Weights.X + v.Weights.Y + v.Weights.Z + v.Weights.W, 0.999f, 1.001f));
    }

    [Fact]
    public void BindPose_LeavesTheMeshAsModelled()
    {
        var (_, arm, _) = Setup(a => a.PlayOnStart = false);

        for (int v = 0; v < 6; v++)
            Assert.True((Skinned(arm, v) - arm.Model.Parts[0].Mesh.Vertices[v].Position).Length < 1e-3f, $"vertex {v}");
    }

    [Fact]
    public void Animator_BendsTheArm()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        int top = TopVertex(arm);

        Run(scene, 2f);   // the clip is one second long and does not loop: it holds its last pose

        // Bone1 turned 90 degrees about Z around (0, 1, 0): the tip (0.1, 2) lands at (-1, 1.1).
        var tip = Skinned(arm, top);
        Assert.InRange(tip.X, -1.02f, -0.98f);
        Assert.InRange(tip.Y, 1.08f, 1.12f);
        Assert.False(animator.IsPlaying);
    }

    [Fact]
    public void Animator_PlaysInTheMiddleOfAClip()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        int top = TopVertex(arm);

        Run(scene, 0.5f);

        Assert.InRange(animator.Time, 0.49f, 0.51f);
        var tip = Skinned(arm, top);   // 45 degrees: the tip's offset (0.1, 1) from the bone turns to (-0.636, 0.778)
        Assert.InRange(tip.X, -0.68f, -0.60f);
        Assert.InRange(tip.Y, 1.74f, 1.82f);
    }

    [Fact]
    public void Blend_MixesTwoClips_AndEasesTowardsTheAmount()
    {
        var (scene, arm, animator) = Setup(a => a.Clip = "Straight");
        int top = TopVertex(arm);
        Run(scene, 0.5f);

        Assert.True(animator.Blend("Straight", "Bend", 1f, fade: 1f));
        Assert.Equal("Straight", animator.CurrentClip);   // it starts from what played
        Assert.InRange(animator.NormalizedTime, 0.49f, 0.51f);
        Run(scene, 0.25f);
        Assert.Equal("Straight", animator.CurrentClip);
        Run(scene, 1f);   // all of Bend now, three quarters of the way through its second turn
        Assert.Equal("Bend", animator.CurrentClip);
        Assert.InRange(animator.NormalizedTime, 0.72f, 0.78f);
        var tip = Skinned(arm, top);   // 67.5 degrees
        Assert.InRange(tip.X, -0.92f, -0.85f);

        animator.Blend("Straight", "Bend", 0.5f, fade: 0f);
        Run(scene, 0.75f);   // half way through the cycle, half of the bend: 22.5 degrees
        tip = Skinned(arm, top);
        Assert.InRange(tip.X, -0.32f, -0.26f);
        Assert.False(animator.Blend("Straight", "Dance", 1f));
    }

    [Fact]
    public void Layer_PlaysOverItsBone_AndGivesItBackAtItsEnd()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Straight"; a.FadeTime = 0.2f; });
        int top = TopVertex(arm);
        var finished = new List<string>();
        animator.ClipFinished += finished.Add;

        Assert.True(animator.PlayLayer("Bend", "Bone1"));
        Run(scene, 0.5f);
        Assert.Equal("Straight", animator.CurrentClip);
        Assert.Equal("Bend", animator.LayerClip);
        Assert.InRange(Skinned(arm, top).X, -0.68f, -0.60f);   // 45 degrees

        Run(scene, 0.7f);
        Assert.Equal("", animator.LayerClip);
        Assert.Equal(new[] { "Bend" }, finished);
        Assert.InRange(Skinned(arm, top).X, 0.09f, 0.11f);
    }

    [Fact]
    public void Layer_Looping_StaysUntilStopped()
    {
        var (scene, arm, animator) = Setup(a => a.PlayOnStart = false);
        int top = TopVertex(arm);

        Assert.False(animator.PlayLayer("Bend", "Tail"));
        Assert.True(animator.PlayLayer("Bend", "Bone1", loop: true, fade: 0f));
        Run(scene, 1.5f);
        Assert.InRange(Skinned(arm, top).X, -0.68f, -0.60f);

        animator.StopLayer("Bone1", fade: 0.2f);
        Run(scene, 0.3f);
        Assert.Equal("", animator.LayerClip);
        Assert.InRange(Skinned(arm, top).X, 0.09f, 0.11f);
    }

    [Fact]
    public void Layer_OnTheSameBone_TakesThePlaceOfTheOther()
    {
        var (scene, arm, animator) = Setup(a => a.Clip = "Straight");
        int top = TopVertex(arm);
        animator.PlayLayer("Bend", "Bone1", loop: true, fade: 0.2f);
        Run(scene, 0.5f);
        animator.PlayLayer("Straight", "Bone1", loop: true, fade: 0.2f);
        Run(scene, 0.4f);
        Assert.Equal("Straight", animator.LayerClip);
        Assert.InRange(Skinned(arm, top).X, 0.09f, 0.11f);

        animator.StopLayer(fade: 0f);
        Run(scene, 0.1f);
        Assert.Equal("", animator.LayerClip);   // the one it replaced does not come back
        Assert.InRange(Skinned(arm, top).X, 0.09f, 0.11f);
    }

    [Fact]
    public void SwitchingClips_CrossFades()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        int top = TopVertex(arm);
        Run(scene, 1.5f);   // fully bent
        Assert.Equal("Bend", animator.CurrentClip);

        Assert.True(animator.Play("Straight", fade: 1f));
        Run(scene, 0.5f);   // halfway through the blend: 45 degrees
        var half = Skinned(arm, top);
        Assert.InRange(half.X, -0.68f, -0.60f);

        Run(scene, 0.7f);   // blend over: straight again
        var done = Skinned(arm, top);
        Assert.InRange(done.X, 0.09f, 0.11f);
        Assert.InRange(done.Y, 1.99f, 2.01f);
    }

    [Fact]
    public void Play_UnknownClip_IsRefused_AndPlayingTheSameClipTwiceKeepsItsTime()
    {
        var (scene, _, animator) = Setup(a => a.Clip = "Bend");
        Run(scene, 0.3f);

        Assert.False(animator.Play("Dance"));
        Assert.True(animator.Play("bend"));   // the case does not matter
        Assert.InRange(animator.Time, 0.29f, 0.31f);
    }

    [Fact]
    public void Events_FireOnceAsTheClipPassesThem()
    {
        var (scene, _, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = true; });
        int fired = 0;
        animator.AddEvent("Bend", 0.5f, () => fired++);

        Run(scene, 0.4f);
        Assert.Equal(0, fired);
        Run(scene, 0.2f);
        Assert.Equal(1, fired);
        Run(scene, 0.3f);
        Assert.Equal(1, fired);
        Run(scene, 0.6f);   // the clip looped
        Assert.Equal(2, fired);
    }

    [Fact]
    public void ClipFinished_IsRaisedWhenANonLoopingClipEnds()
    {
        var (scene, _, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        var finished = new List<string>();
        animator.ClipFinished += finished.Add;

        Run(scene, 1.5f);

        Assert.Equal(new[] { "Bend" }, finished);
    }

    [Fact]
    public void BonePosition_FollowsTheAnimation()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        arm.Position = new Vector3(10f, 0f, 0f);
        Run(scene, 1.2f);

        Assert.True(animator.TryGetBonePosition("Bone1", out var position));
        Assert.InRange((position - new Vector3(10f, 1f, 0f)).Length, 0f, 0.01f);
        Assert.False(animator.TryGetBonePosition("Tail", out _));
    }

    [Fact]
    public void StaticModel_HasNoSkeleton()
    {
        var cube = new GameObject(SolciteEngine.Utils.Primitives.Cube(1f), Vector3.Zero);

        Assert.Null(cube.Model.Skeleton);
        Assert.Null(cube.Pose);
    }

    [Fact]
    public void AnimatedModel_BoundsAreRoomyForCulling_ButCollisionBoundsAreNot()
    {
        var model = Model.Load(WriteArm());
        var arm = new GameObject(model, Vector3.Zero);

        Assert.True(arm.Bounds.Size.Y > model.Bounds.Size.Y);
        Assert.Equal(2f, model.Bounds.Size.Y, 3);
    }

    [Fact]
    public void Skeleton_ComposeAndDecompose_RoundTrip()
    {
        var m = Skeleton.Compose(new Vector3(1f, 2f, 3f), Quaternion.FromAxisAngle(Vector3.UnitY, 0.7f), new Vector3(2f, 2f, 2f));
        Skeleton.Decompose(m, out var p, out var q, out var s);
        var again = Skeleton.Compose(p, q, s);

        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++) Assert.InRange(MathF.Abs(m[r, c] - again[r, c]), 0f, 1e-4f);
    }

    // ---- root motion -----------------------------------------------------------------------------

    /// <summary>
    /// A walker as Blender and Mixamo export them: centimetres and Z up, under a node that scales and turns it. Its hips are
    /// 1 m up, 0.3 m off the origin. In one second "Walk" goes 2 m along the model's +Z, bobbing 0.1 m; "Circle" goes 1 m
    /// along +Z while turning a quarter to the left; "Idle" stands still.
    /// </summary>
    private static GameObject Walker()
    {
        var skeleton = new Skeleton(new[] { "Armature", "Hips" }, new[] { -1, 0 }, new[]
        {
            Matrix4.CreateScale(0.01f) * Matrix4.CreateRotationX(-MathF.PI / 2f),
            Matrix4.CreateTranslation(30f, 0f, 100f),
        });
        // In the hips' parent the model's +Z is -Y, and its up is +Z
        NodeTrack Track(float[] times, Vector3[] at, Quaternion[] turns) => new(1, times, at, times, turns, Array.Empty<float>(), Array.Empty<Vector3>());
        var none = Quaternion.Identity;
        var start = new Vector3(30f, 0f, 100f);
        var walk = Track(new[] { 0f, 0.5f, 1f }, new[] { start, start + new Vector3(0f, -100f, 10f), start + new Vector3(0f, -200f, 0f) }, new[] { none, none, none });
        var circle = Track(new[] { 0f, 1f }, new[] { start, start + new Vector3(0f, -100f, 0f) }, new[] { none, Quaternion.FromAxisAngle(Vector3.UnitZ, MathF.PI / 2f) });
        var idle = Track(new[] { 0f }, new[] { start }, new[] { none });

        var mesh = new Mesh(new Vertex[3], new uint[] { 0, 1, 2 });
        mesh.SetSkin(new MeshSkin(Enumerable.Repeat(new VertexSkin { Weights = Vector4.UnitX }, 3).ToArray(), new[] { 1 }, new[] { Matrix4.Identity }));
        var model = Model.FromMesh(mesh);
        model.Skeleton = skeleton;
        model.Animations = new[] { new AnimationClip("Walk", 1f, new[] { walk }), new AnimationClip("Circle", 1f, new[] { circle }), new AnimationClip("Idle", 1f, new[] { idle }) };
        return new GameObject(model, Vector3.Zero) { Name = "Walker" };
    }

    private static (Scene scene, GameObject walker, Animator animator) Walk(string clip, bool loop = true, Action<GameObject, Animator>? configure = null)
    {
        var scene = new Scene { Simulate = true };
        var walker = Walker();
        var animator = walker.AddScript(new Animator { Clip = clip, Loop = loop, RootMotion = true });
        configure?.Invoke(walker, animator);
        scene.Add(walker);
        return (scene, walker, animator);
    }

    private static Vector3 Hips(GameObject walker) => walker.Pose!.NodeMatrix(1).ExtractTranslation();

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.01f) =>
        Assert.True((expected - actual).Length <= tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void RootMotion_IsOffByDefault()
    {
        var (scene, walker, _) = Walk("Walk", loop: false, (_, a) => a.RootMotion = false);
        Run(scene, 1.5f);

        Near(Vector3.Zero, walker.Position);
        Near(new Vector3(0.3f, 1f, 2f), Hips(walker));
    }

    [Fact]
    public void RootMotion_CarriesTheObject_ThroughLoops_AndLeavesTheBobInThePose()
    {
        var (scene, walker, _) = Walk("Walk");
        Run(scene, 2.5f);

        Near(new Vector3(0f, 0f, 5f), walker.Position);
        Near(new Vector3(0.3f, 1.1f, 0f), Hips(walker));
    }

    [Fact]
    public void RootMotion_CountsEveryLoopOfALongFrame()
    {
        var (scene, walker, _) = Walk("Walk");
        scene.Update(3.25f);

        Near(new Vector3(0f, 0f, 6.5f), walker.Position);
    }

    [Fact]
    public void RootMotion_GoesBack_WhenPlayedBackwards()
    {
        var (scene, walker, _) = Walk("Walk", configure: (_, a) => a.Speed = -1f);
        Run(scene, 2.5f);

        Near(new Vector3(0f, 0f, -5f), walker.Position);
    }

    [Fact]
    public void RootMotion_FollowsTheObjectsTurnScaleAndParent()
    {
        var (scene, walker, _) = Walk("Walk", loop: false, (w, _) =>
        {
            w.Transform.EulerAngles = new Vector3(0f, 90f, 0f);
            w.Transform.Scale = new Vector3(2f);
        });
        var way = Vector3.TransformVector(Vector3.UnitZ, walker.Transform.WorldMatrix);   // twice as big, sideways
        Run(scene, 1.5f);

        Near(way * 2f, walker.Position);
        Assert.InRange(MathF.Abs(walker.Position.X), 3.99f, 4.01f);
    }

    [Fact]
    public void RootMotion_WhatIsSeen_IsWhereTheClipPutsIt_TurnsIncluded()
    {
        var (scene, walker, _) = Walk("Circle", loop: false);
        var (plainScene, plain, _) = Walk("Circle", loop: false, (_, a) => a.RootMotion = false);

        for (int i = 0; i < 66; i++)
        {
            scene.Update(1f / 60f);
            plainScene.Update(1f / 60f);
            var seen = walker.Pose!.NodeMatrix(1) * walker.Transform.WorldMatrix;
            var expected = plain.Pose!.NodeMatrix(1) * plain.Transform.WorldMatrix;
            for (int r = 0; r < 4; r++) Near(RowOf(expected, r), RowOf(seen, r));
        }
        Near(new Vector3(0.3f, 1f, 0f), Hips(walker));
        for (int r = 0; r < 3; r++) Near(RowOf(Walker().Pose!.NodeMatrix(1), r) * 100f, RowOf(walker.Pose!.NodeMatrix(1), r) * 100f);   // the turn left the pose
        Near(Vector3.UnitX, Vector3.TransformVector(Vector3.UnitZ, walker.Transform.WorldMatrix));   // a quarter turn to the left
    }

    private static Vector4 RowOf(Matrix4 m, int row) => new(m[row, 0], m[row, 1], m[row, 2], m[row, 3]);

    private static void Near(Vector4 expected, Vector4 actual) => Assert.True((expected - actual).Length <= 0.005f, $"expected {expected}, got {actual}");

    [Fact]
    public void RootMotion_FourQuarterCircles_ComeBackToTheStart()
    {
        var (scene, walker, _) = Walk("Circle");
        Run(scene, 4f, 1f / 50f);

        Near(Vector3.Zero, walker.Position, 0.02f);
        Near(Vector3.UnitZ, Vector3.TransformVector(Vector3.UnitZ, walker.Transform.WorldMatrix), 0.02f);
    }

    [Fact]
    public void RootMotion_FadesBetweenClips_AndDoesNotJumpOnPlayOrSeek()
    {
        var (scene, walker, animator) = Walk("Walk");
        Run(scene, 0.75f);
        float before = walker.Position.Z;
        animator.Play("Idle", fade: 0.5f);
        animator.Seek(0.9f);
        Assert.Equal(before, walker.Position.Z);

        float last = before, speed = 2f;
        for (int i = 0; i < 40; i++)
        {
            scene.Update(1f / 60f);
            float now = (walker.Position.Z - last) * 60f;
            Assert.InRange(now, -0.01f, speed + 0.01f);   // it slows down to a stop, never backwards
            (last, speed) = (walker.Position.Z, now);
        }
        Assert.InRange(speed, -0.001f, 0.001f);
        Assert.InRange(last - before, 0.45f, 0.55f);   // half of the metre it would have walked
    }

    [Fact]
    public void RootMotion_IsLeftToWhoeverListens()
    {
        var total = Vector3.Zero;
        var (scene, walker, animator) = Walk("Walk", loop: false, (_, a) => a.RootMoved += (move, _) => total += move);
        Run(scene, 0.5f);
        Assert.InRange(animator.RootMotionDelta.Z, 0.03f, 0.04f);
        Run(scene, 1f);

        Near(new Vector3(0f, 0f, 2f), total);
        Near(Vector3.Zero, walker.Position);
        Assert.Equal(Vector3.Zero, animator.RootMotionDelta);
    }

    [Fact]
    public void RootMotion_PushesARigidbody_AndLetsGoWhenPaused()
    {
        var (scene, walker, animator) = Walk("Walk", configure: (w, _) =>
        {
            w.Collision = CollisionMode.Sphere;
            w.AddScript(new Rigidbody { LockRotation = true, Drag = 0f });
        });
        Run(scene, 1f);
        var body = walker.GetScript<Rigidbody>()!;
        Assert.InRange(body.Velocity.Z, 1.9f, 2.1f);
        Assert.InRange(walker.Position.Z, 1.8f, 2.1f);
        Assert.True(body.Velocity.Y < -5f, "it still falls");

        animator.Paused = true;
        Run(scene, 0.1f);
        Assert.InRange(body.Velocity.Z, -0.01f, 0.01f);
        body.Velocity = new Vector3(3f, 0f, 0f);   // no longer the animation's
        Run(scene, 0.1f);
        Assert.InRange(body.Velocity.X, 2.9f, 3.1f);
    }

    [Fact]
    public void RootMotion_WithAnUnknownBone_PlaysInPlaceAsBefore()
    {
        var (scene, walker, _) = Walk("Walk", loop: false, (_, a) => a.RootBone = "Tail");
        Run(scene, 1.5f);

        Near(Vector3.Zero, walker.Position);
        Near(new Vector3(0.3f, 1f, 2f), Hips(walker));
    }

    // ---- inverse kinematics ----------------------------------------------------------------------

    /// <summary>A leg: thigh at 1 m, knee at 0.55 m a little forward (-Z), ankle at 0.1 m, toes in front. In centimetres under a scaling node.</summary>
    private static GameObject Leg()
    {
        var joints = new[] { new Vector3(0f, 100f, 0f), new Vector3(0f, 55f, -5f), new Vector3(0f, 10f, 0f), new Vector3(0f, 0f, -15f) };
        var locals = new List<Matrix4> { Matrix4.CreateScale(0.01f) };
        for (int i = 0; i < joints.Length; i++) locals.Add(Matrix4.CreateTranslation(joints[i] - (i == 0 ? Vector3.Zero : joints[i - 1])));
        var mesh = new Mesh(new Vertex[3], new uint[] { 0, 1, 2 });
        mesh.SetSkin(new MeshSkin(Enumerable.Repeat(new VertexSkin { Weights = Vector4.UnitX }, 3).ToArray(), new[] { 1 }, new[] { Matrix4.Identity }));
        var model = Model.FromMesh(mesh);
        model.Skeleton = new Skeleton(new[] { "Armature", "Thigh", "Shin", "Foot", "Toes" }, new[] { -1, 0, 1, 2, 3 }, locals.ToArray());
        return new GameObject(model, Vector3.Zero) { Name = "Leg", Collision = CollisionMode.None };
    }

    private static Vector3 Joint(GameObject obj, string bone) =>
        (obj.Pose!.NodeMatrix(obj.Pose.Skeleton.IndexOf(bone)) * obj.Transform.WorldMatrix).ExtractTranslation();

    private static (Scene scene, GameObject leg) Reaching(Script ik)
    {
        var scene = new Scene { Simulate = true };
        var leg = Leg();
        leg.AddScript(ik);
        scene.Add(leg);
        return (scene, leg);
    }

    [Theory]
    [InlineData(0f, 0.4f, -0.3f)]
    [InlineData(0.3f, 0.5f, 0.4f)]
    [InlineData(-0.5f, 0.9f, 0.1f)]
    [InlineData(0f, 1.6f, 0.2f)]
    public void TwoBoneIK_ReachesThePoint_WithoutStretching_AndKeepsTheFootsDirection(float x, float y, float z)
    {
        var target = new Vector3(x, y, z);
        var (scene, leg) = Reaching(new TwoBoneIK { Bone = "Foot", TargetPosition = target });
        var toes = Joint(leg, "Toes") - Joint(leg, "Foot");
        Run(scene, 0.5f);   // again and again: it does not add up

        Near(target, Joint(leg, "Foot"), 0.002f);
        Near(toes, Joint(leg, "Toes") - Joint(leg, "Foot"), 0.002f);
        float bone = new Vector2(0.45f, 0.05f).Length;
        Assert.Equal(bone, (Joint(leg, "Thigh") - Joint(leg, "Shin")).Length, 3);
        Assert.Equal(bone, (Joint(leg, "Shin") - Joint(leg, "Foot")).Length, 3);
        Near(new Vector3(0f, 1f, 0f), Joint(leg, "Thigh"), 0.001f);
    }

    [Fact]
    public void TwoBoneIK_OutOfReach_StretchesTowardsIt()
    {
        var (scene, leg) = Reaching(new TwoBoneIK { Bone = "Foot", TargetPosition = new Vector3(5f, 1f, 0f) });
        Run(scene, 0.1f);

        Near(new Vector3(2f * new Vector2(0.45f, 0.05f).Length, 1f, 0f), Joint(leg, "Foot"), 0.005f);
    }

    [Fact]
    public void TwoBoneIK_KneePointsForward_OrToTheBendTarget()
    {
        var ik = new TwoBoneIK { Bone = "Foot", TargetPosition = new Vector3(0f, 0.4f, 0f) };
        var (scene, leg) = Reaching(ik);
        scene.Add(new GameObject(SolciteEngine.Utils.Primitives.Cube(1f), new Vector3(3f, 0.7f, 0f)) { Name = "Pole", Collision = CollisionMode.None });
        Run(scene, 0.1f);
        Assert.True(Joint(leg, "Shin").Z < -0.2f, "the way it bent already");

        ik.BendTarget = "Pole";
        Run(scene, 0.1f);
        Assert.True(Joint(leg, "Shin").X > 0.2f, "towards the pole");
        Assert.InRange(Joint(leg, "Shin").Z, -0.01f, 0.01f);
        Near(new Vector3(0f, 0.4f, 0f), Joint(leg, "Foot"), 0.002f);
    }

    [Fact]
    public void TwoBoneIK_WeightAndDisabling_GiveTheLegBackToTheAnimation()
    {
        var ik = new TwoBoneIK { Bone = "Foot", Target = "Ball", Weight = 0.5f };
        var (scene, leg) = Reaching(ik);
        scene.Add(new GameObject(SolciteEngine.Utils.Primitives.Cube(0.1f), new Vector3(0f, 0.5f, -0.2f)) { Name = "Ball", Collision = CollisionMode.None });
        leg.Position = new Vector3(0f, 0f, 0f);
        Run(scene, 0.5f);
        Near(new Vector3(0f, 0.3f, -0.1f), Joint(leg, "Foot"), 0.002f);

        ik.Enabled = false;
        Run(scene, 0.1f);
        Near(new Vector3(0f, 0.1f, 0f), Joint(leg, "Foot"), 0.001f);
    }

    [Fact]
    public void TwoBoneIK_WorksOnAMovedTurnedScaledObject()
    {
        var target = new Vector3(4.2f, 3.0f, -2.3f);
        var (scene, leg) = Reaching(new TwoBoneIK { Bone = "Foot", TargetPosition = target });
        leg.Position = new Vector3(4f, 2f, -2f);
        leg.Transform.EulerAngles = new Vector3(10f, 130f, 0f);
        leg.Transform.Scale = new Vector3(2f);
        Run(scene, 0.1f);

        Near(target, Joint(leg, "Foot"), 0.005f);
    }

    [Fact]
    public void PlantOnGround_LiftsTheFootOntoAStep_AndTiltsItOnASlope()
    {
        var (scene, leg) = Reaching(new TwoBoneIK { Bone = "Foot", PlantOnGround = true });
        var step = new GameObject(SolciteEngine.Utils.Primitives.Cube(1f), new Vector3(0f, -0.3f, 0f)) { Collision = CollisionMode.Box };   // its top is at 0.2
        scene.Add(step);
        Run(scene, 1f);
        Near(new Vector3(0f, 0.3f, 0f), Joint(leg, "Foot"), 0.005f);

        step.Position = new Vector3(0f, -2f, 0f);   // nothing within reach: the animation's own place
        Run(scene, 1f);
        Near(new Vector3(0f, 0.1f, 0f), Joint(leg, "Foot"), 0.005f);

        step.Transform.Scale = new Vector3(4f, 1f, 4f);
        step.Transform.EulerAngles = new Vector3(20f, 0f, 0f);
        step.Position = new Vector3(0f, -0.5f, 0f);
        Run(scene, 1f);
        Assert.True(scene.PhysicsRaycast(new Vector3(0f, 2f, 0f), -Vector3.UnitY, 5f, out var hit));
        var up = Vector3.TransformVector(Vector3.UnitY, leg.Pose!.NodeMatrix(3)).Normalized();
        Near(hit.Normal, up, 0.02f);
        Assert.True(MathF.Abs(up.Z) > 0.3f);
    }

    [Fact]
    public void PlantOnGround_IgnoresTheColliderOfTheCharacterItself()
    {
        var scene = new Scene { Simulate = true };
        var player = new GameObject(SolciteEngine.Utils.Primitives.Cube(2f), new Vector3(0f, 0.5f, 0f)) { Collision = CollisionMode.Box };
        var leg = Leg();
        leg.Position = new Vector3(0f, -0.5f, 0f);
        leg.AddScript(new TwoBoneIK { Bone = "Foot", PlantOnGround = true });
        player.AddChild(leg);
        scene.Add(player);
        Run(scene, 0.5f);

        Near(new Vector3(0f, 0.1f, 0f), Joint(leg, "Foot"), 0.005f);
    }

    [Fact]
    public void IK_WithAWrongBone_ChangesNothing()
    {
        var (scene, leg) = Reaching(new TwoBoneIK { Bone = "Tail", TargetPosition = Vector3.One });
        leg.AddScript(new TwoBoneIK { Bone = "Thigh", TargetPosition = Vector3.One });   // nothing above it to bend
        leg.AddScript(new LookAtIK { Bone = "Nose", TargetPosition = Vector3.One });
        Run(scene, 0.1f);

        Near(new Vector3(0f, 0.1f, 0f), Joint(leg, "Foot"), 0.001f);
        Assert.All(leg.Scripts, s => Assert.True(s.Enabled));
    }

    private static Vector3 Gaze(GameObject arm) =>
        Vector3.TransformVector(-Vector3.UnitZ, arm.Pose!.NodeMatrix(arm.Pose.Skeleton.IndexOf("Bone1")) * arm.Transform.WorldMatrix).Normalized();

    [Fact]
    public void LookAtIK_FacesTheTarget_UpToItsLimit_AndEasesBack()
    {
        var look = new LookAtIK { Bone = "Bone1", TargetPosition = new Vector3(3f, 2f, -3f) };
        var (scene, arm, _) = Setup(a => a.PlayOnStart = false);
        arm.AddScript(look);
        Run(scene, 0.05f);
        float early = (Gaze(arm) - new Vector3(3f, 1f, -3f).Normalized()).Length;
        Run(scene, 2f);
        Near(new Vector3(3f, 1f, -3f).Normalized(), Gaze(arm), 0.005f);
        Assert.True(early > 0.1f, "it eases there");

        look.TargetPosition = new Vector3(5f, 1f, 5f);   // 135 degrees to the side: too far
        Run(scene, 2f);
        Assert.InRange(MathHelper.RadiansToDegrees(MathF.Acos(-Gaze(arm).Z)), 69f, 71f);

        look.TargetPosition = null;
        Run(scene, 3f);
        Near(-Vector3.UnitZ, Gaze(arm), 0.005f);
    }

    [Fact]
    public void LookAtIK_WorksOnTopOfTheAnimation_EvenPaused()
    {
        var (scene, arm, animator) = Setup(a => { a.Clip = "Bend"; a.Loop = false; });
        arm.AddScript(new LookAtIK { Bone = "Bone1", Speed = 0f, Weight = 0.5f, MaxAngle = 120f, TargetPosition = new Vector3(5f, 1f, 0f) });
        Run(scene, 1.5f);
        animator.Paused = true;
        var once = Gaze(arm);
        Run(scene, 1f);

        Near(once, Gaze(arm), 0.001f);
        Near(new Vector3(1f, 0f, -1f).Normalized(), once, 0.01f);   // half way to the side
    }

    [Fact]
    public void AnimationComponents_KeepTheirSettingsInACopy()
    {
        var leg = Leg();
        leg.AddScript(new Animator { RootMotion = true, RootBone = "Thigh" });
        leg.AddScript(new TwoBoneIK { Bone = "Foot", Target = "Ball", PlantOnGround = true, FootHeight = 0.2f });
        leg.AddScript(new LookAtIK { Forward = Vector3.UnitZ, MaxAngle = 30f });
        var copy = leg.Clone();

        Assert.Equal((true, "Thigh"), (copy.GetScript<Animator>()!.RootMotion, copy.GetScript<Animator>()!.RootBone));
        var ik = copy.GetScript<TwoBoneIK>()!;
        Assert.Equal(("Foot", "Ball", true, 0.2f), (ik.Bone, ik.Target, ik.PlantOnGround, ik.FootHeight));
        Assert.Equal((Vector3.UnitZ, 30f), (copy.GetScript<LookAtIK>()!.Forward, copy.GetScript<LookAtIK>()!.MaxAngle));
        Assert.DoesNotContain(ParameterAccess.Describe(ik), p => p.Name == "TargetPosition");
        Assert.DoesNotContain(ParameterAccess.Describe(copy.GetScript<Animator>()!), p => p.Name.EndsWith("Delta"));
    }
}
