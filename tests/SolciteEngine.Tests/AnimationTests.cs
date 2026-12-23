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
    private static void PreloadAssimp()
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
}
