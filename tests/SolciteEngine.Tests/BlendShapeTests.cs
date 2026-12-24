using System.Globalization;
using System.Text.Json;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Blend shapes: they load with their names and keys, the Animator plays or holds them. No window needed.</summary>
public sealed class BlendShapeTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "solcite-shapes-" + Guid.NewGuid().ToString("N"));

    static BlendShapeTests()
    {
        Mesh.Headless = true;
        AnimationTests.PreloadAssimp();
    }

    public BlendShapeTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true);
    }

    /// <summary>
    /// A flat square, one metre wide, in two parts (two materials' worth), without bones. "Smile" lifts the corners at x = 1
    /// by 0.5, "Blink" moves everything 0.25 forward. Clip "Talk" takes Smile from 0 to 1 over a second and leaves Blink at
    /// 0.5; clip "Rest" leaves both at 0.
    /// </summary>
    private string WriteFace(bool animated = true)
    {
        var bytes = new List<byte>();
        var views = new List<object>();
        var accessors = new List<object>();
        int Add(string type, int components, float[] values)
        {
            views.Add(new { buffer = 0, byteOffset = bytes.Count, byteLength = values.Length * 4 });
            foreach (float v in values) bytes.AddRange(BitConverter.GetBytes(v));
            var columns = Enumerable.Range(0, components).Select(c => values.Where((_, i) => i % components == c).ToArray()).ToArray();
            accessors.Add(new { bufferView = views.Count - 1, componentType = 5126, count = values.Length / components, type, min = columns.Select(c => c.Min()).ToArray(), max = columns.Select(c => c.Max()).ToArray() });
            return accessors.Count - 1;
        }
        int[] position = new int[2], smile = new int[2], blink = new int[2];
        for (int p = 0; p < 2; p++)   // a triangle each
        {
            position[p] = Add("VEC3", 3, p == 0 ? new[] { 0f, 0, 0, 1, 0, 0, 1, 1, 0 } : new[] { 0f, 0, 0, 1, 1, 0, 0, 1, 0 });
            smile[p] = Add("VEC3", 3, p == 0 ? new[] { 0f, 0, 0, 0, 0.5f, 0, 0, 0.5f, 0 } : new[] { 0f, 0, 0, 0, 0.5f, 0, 0, 0, 0 });
            blink[p] = Add("VEC3", 3, new[] { 0f, 0, 0.25f, 0, 0, 0.25f, 0, 0, 0.25f });
        }
        int times = Add("SCALAR", 1, new[] { 0f, 1f });
        int talk = Add("SCALAR", 1, new[] { 0f, 0.5f, 1f, 0.5f });
        int rest = Add("SCALAR", 1, new[] { 0f, 0f, 0f, 0f });
        object Clip(string name, int output) => new
        {
            name,
            samplers = new[] { new { input = times, output, interpolation = "LINEAR" } },
            channels = new[] { new { sampler = 0, target = new { node = 0, path = "weights" } } },
        };
        var gltf = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new[] { new { nodes = new[] { 0 } } },
            ["nodes"] = new[] { new { name = "Face", mesh = 0 } },
            ["meshes"] = new[]
            {
                new
                {
                    name = "FaceMesh", weights = new[] { 0f, 0f }, extras = new { targetNames = new[] { "Smile", "Blink" } },
                    primitives = Enumerable.Range(0, 2).Select(p => new { attributes = new { POSITION = position[p] }, targets = new[] { new { POSITION = smile[p] }, new { POSITION = blink[p] } } }).ToArray(),
                },
            },
            ["accessors"] = accessors,
            ["bufferViews"] = views,
            ["buffers"] = new[] { new { byteLength = bytes.Count, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes.ToArray()) } },
        };
        if (animated) gltf["animations"] = new[] { Clip("Talk", talk), Clip("Rest", rest) };
        string path = Path.Combine(_temp, animated ? "face.gltf" : "still.gltf");
        File.WriteAllText(path, JsonSerializer.Serialize(gltf));
        return path;
    }

    private static (Scene scene, GameObject face, Animator animator) Play(string path, string clip = "Talk", bool loop = false)
    {
        var scene = new Scene { Simulate = true };
        var face = new GameObject(Model.Load(path), Vector3.Zero);
        var animator = face.AddScript(new Animator { Clip = clip, Loop = loop });
        scene.Add(face);
        scene.Update(0.0001f);
        return (scene, face, animator);
    }

    private static void Run(Scene scene, float seconds)
    {
        for (int i = 0; i < (int)MathF.Round(seconds * 60f); i++) scene.Update(1f / 60f);
    }

    /// <summary>What the shapes add to the vertex that was made at <paramref name="at"/>, in every part that has one.</summary>
    private static List<Vector3> Added(GameObject face, Vector3 at)
    {
        var found = new List<Vector3>();
        for (int p = 0; p < face.Model.Parts.Count; p++)
        {
            var vertices = face.Model.Parts[p].Mesh.Vertices;
            var sum = face.Pose!.ShapesOf(p)!.Sum();
            for (int v = 0; v < vertices.Length; v++)
                if ((vertices[v].Position - at).Length < 1e-4f) found.Add(sum[v * 2].Xyz);
        }
        Assert.NotEmpty(found);
        return found;
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True((expected - actual).Length < 0.01f, $"expected {expected}, got {actual}");

    [Fact]
    public void AModelWithShapesOnly_LoadsThemByName_AndRestsAsItWasMade()
    {
        var face = new GameObject(Model.Load(WriteFace(animated: false)), Vector3.Zero);

        Assert.Equal(new[] { "Smile", "Blink" }, face.Model.BlendShapes);
        Assert.Equal(2, face.Model.Parts.Count);
        Assert.NotNull(face.Pose);
        Assert.All(Added(face, new Vector3(1f, 1f, 0f)), v => Near(Vector3.Zero, v));
    }

    [Fact]
    public void AClip_MovesTheShapesOfEveryPart()
    {
        var (scene, face, animator) = Play(WriteFace());
        Run(scene, 0.5f);

        Assert.Equal(1f, face.Model.Animations.First(a => a.Name == "Talk").Duration, 2);
        Assert.InRange(animator.GetBlendShape("Smile"), 0.49f, 0.51f);
        var corner = Added(face, new Vector3(1f, 1f, 0f));
        Assert.Equal(2, corner.Count);
        Assert.All(corner, v => Near(new Vector3(0f, 0.25f, 0.125f), v));
        Assert.All(Added(face, Vector3.Zero), v => Near(new Vector3(0f, 0f, 0.125f), v));
    }

    [Fact]
    public void SwitchingClips_FadesTheShapes()
    {
        var (scene, _, animator) = Play(WriteFace());
        Run(scene, 1.2f);
        Assert.Equal(1f, animator.GetBlendShape("Smile"), 3);

        animator.Play("Rest", fade: 1f);
        Run(scene, 0.5f);
        Assert.InRange(animator.GetBlendShape("Smile"), 0.48f, 0.52f);
        Assert.InRange(animator.GetBlendShape("Blink"), 0.24f, 0.26f);
        Run(scene, 0.6f);
        Assert.Equal(0f, animator.GetBlendShape("Smile"), 3);
    }

    [Fact]
    public void AShapeSetByHand_StaysOverTheAnimation_UntilItIsCleared()
    {
        var (scene, _, animator) = Play(WriteFace());
        Assert.True(animator.SetBlendShape("Smile", 0.2f));
        Assert.False(animator.SetBlendShape("Frown", 1f));
        Run(scene, 0.5f);
        Assert.Equal(0.2f, animator.GetBlendShape("Smile"), 4);
        Assert.Equal(0.5f, animator.GetBlendShape("Blink"), 2);   // still the animation's

        animator.Stop();
        Assert.Equal(0.2f, animator.GetBlendShape("Smile"), 4);
        animator.Play("Talk", 0f, loop: false);
        animator.ClearBlendShape("Smile");
        Run(scene, 0.5f);
        Assert.InRange(animator.GetBlendShape("Smile"), 0.49f, 0.51f);
    }

    [Fact]
    public void HeldShapes_AreSavedAsASetting_WhateverTheCulture()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
        try
        {
            var face = new GameObject(Model.Load(WriteFace(animated: false)), Vector3.Zero);
            var animator = face.AddScript(new Animator { Shapes = "Smile=0.75; Blink = 1" });   // as a saved scene makes it
            Assert.Equal(0.75f, animator.GetBlendShape("Smile"));   // at once, with no scene running
            animator.SetBlendShape("Blink", 0.5f);
            Assert.Equal("Smile=0.75; Blink=0.5", ParameterAccess.Get(animator, "Shapes"));

            var copy = face.Clone();
            Assert.Equal(0.5f, copy.GetScript<Animator>()!.GetBlendShape("Blink"));
            copy.GetScript<Animator>()!.SetBlendShape("Blink", 0f);
            Assert.Equal(0.5f, animator.GetBlendShape("Blink"));   // each its own

            animator.Shapes = "";
            Assert.Equal(0f, animator.GetBlendShape("Smile"));
            copy.RemoveScript(copy.GetScript<Animator>()!);
            Assert.Equal(0f, copy.Pose!.BlendShapeWeight("Smile"));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void ThePose_IsOnlyNew_WhenAShapeChanged()
    {
        var face = new GameObject(Model.Load(WriteFace(animated: false)), Vector3.Zero);
        var pose = face.Pose!;
        int before = pose.Revision;
        pose.SetBlendShape("Smile", 0.5f);
        Assert.Equal(before + 1, pose.Revision);   // the shadows kept from earlier frames are drawn again
        pose.SetBlendShape("Smile", 0.5f);
        pose.Update();
        Assert.Equal(before + 1, pose.Revision);
    }

    [Fact]
    public void AnAnimatorWithoutShapes_SaysSo()
    {
        var cube = new GameObject(Primitives.Cube(1f), Vector3.Zero);
        var animator = cube.AddScript(new Animator { Shapes = "Smile=1" });

        Assert.Empty(animator.BlendShapes);
        Assert.False(animator.SetBlendShape("Smile", 1f));
        Assert.Equal(0f, animator.GetBlendShape("Smile"));
        Assert.Equal("Smile=1", animator.Shapes);   // not lost if the model could not be loaded this time
    }

    /// <summary>The same kind of face as an FBX: a triangle whose "Smile" lifts one corner by 0.5, from 0 to 100 % in a second.</summary>
    private string WriteFbx()
    {
        const string second = "46186158000";
        string path = Path.Combine(_temp, "face.fbx");
        File.WriteAllText(path, $$"""
            ; FBX 7.4.0 project file
            FBXHeaderExtension:  {
            	FBXHeaderVersion: 1003
            	FBXVersion: 7400
            }
            GlobalSettings:  {
            	Version: 1000
            	Properties70:  {
            		P: "UpAxis", "int", "Integer", "",1
            		P: "UnitScaleFactor", "double", "Number", "",1
            		P: "TimeMode", "enum", "", "",6
            	}
            }
            Objects:  {
            	Geometry: 100, "Geometry::Face", "Mesh" {
            		Vertices: *9 {
            			a: 0,0,0,1,0,0,1,1,0
            		}
            		PolygonVertexIndex: *3 {
            			a: 0,1,-3
            		}
            		GeometryVersion: 124
            	}
            	Geometry: 101, "Geometry::Smile", "Shape" {
            		Version: 100
            		Indexes: *1 {
            			a: 2
            		}
            		Vertices: *3 {
            			a: 0,0.5,0
            		}
            		Normals: *3 {
            			a: 0,0,0
            		}
            	}
            	Model: 200, "Model::Face", "Mesh" {
            		Version: 232
            	}
            	Deformer: 300, "Deformer::Shapes", "BlendShape" {
            		Version: 100
            	}
            	Deformer: 301, "SubDeformer::Smile", "BlendShapeChannel" {
            		Version: 100
            		DeformPercent: 0
            		FullWeights: *1 {
            			a: 100
            		}
            	}
            	AnimationStack: 400, "AnimStack::Talk", "" {
            		Properties70:  {
            			P: "LocalStop", "KTime", "Time", "",{{second}}
            		}
            	}
            	AnimationLayer: 401, "AnimLayer::Base", "" {
            	}
            	AnimationCurveNode: 402, "AnimCurveNode::DeformPercent", "" {
            		Properties70:  {
            			P: "d|DeformPercent", "Number", "", "A",0
            		}
            	}
            	AnimationCurve: 403, "AnimCurve::", "" {
            		Default: 0
            		KeyVer: 4008
            		KeyTime: *2 {
            			a: 0,{{second}}
            		}
            		KeyValueFloat: *2 {
            			a: 0,100
            		}
            	}
            }
            Connections:  {
            	C: "OO",200,0
            	C: "OO",100,200
            	C: "OO",300,100
            	C: "OO",301,300
            	C: "OO",101,301
            	C: "OO",401,400
            	C: "OO",402,401
            	C: "OP",402,301, "DeformPercent"
            	C: "OP",403,402, "d|DeformPercent"
            }
            """);
        return path;
    }

    [Fact]
    public void AnFbx_BringsItsShapesAndTheirKeysToo()
    {
        var (scene, face, animator) = Play(WriteFbx());
        Assert.Equal(new[] { "Smile" }, face.Model.BlendShapes);
        Assert.Single(face.Model.Animations[0].Shapes);
        Run(scene, 0.5f);

        Assert.InRange(animator.GetBlendShape("Smile"), 0.45f, 0.55f);   // a share, not a percentage
        Run(scene, 1f);
        var made = face.Model.Parts[0].Mesh.Vertices.Select(v => v.Position).MaxBy(p => p.Y);
        Near(new Vector3(0f, 0.5f * made.Y, 0f), Added(face, made)[0]);
    }
}

/// <summary>What the graphics card shows of them.</summary>
[Collection(RenderingCollection.Name)]
public class BlendShapeRenderingTests
{
    /// <summary>A ball over a floor, its top half pulled up and aside: as a blend shape at 0.6, or made that way.</summary>
    private static Scene Ball(bool shaped)
    {
        var scene = ClusterOcclusionTests.Lit();
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, -1f, 0f)) { Scale = new Vector3(12f, 0.2f, 12f) });

        var round = Primitives.Sphere(1f);
        var vertices = round.Vertices.ToArray();
        var positions = vertices.Select(v => v.Position.Y > 0f ? new Vector3(v.Position.Y, 1.5f * v.Position.Y, 0f) : Vector3.Zero).ToArray();
        var normals = vertices.Select(v => v.Position.Y > 0f ? new Vector3(0.5f, -0.3f, 0f) : Vector3.Zero).ToArray();
        const float weight = 0.6f;
        if (!shaped)
            for (int v = 0; v < vertices.Length; v++)
            {
                vertices[v].Position += positions[v] * weight;
                vertices[v].Normal += normals[v] * weight;
            }
        var mesh = new Mesh(vertices, round.Indices);
        // Both are skinned, so that all that differs is where the shape is added
        mesh.SetSkin(new MeshSkin(vertices.Select(_ => new VertexSkin { Weights = Vector4.UnitX }).ToArray(), new[] { 0 }, new[] { Matrix4.CreateRotationY(0.4f) }));
        if (shaped) mesh.SetShapes(new[] { new BlendShape("Pull", 0f, positions, normals) });
        var model = Model.FromMesh(mesh);
        model.Skeleton = new Skeleton(new[] { "root" }, new[] { -1 }, new[] { Matrix4.Identity });
        var ball = new GameObject(model, new Vector3(0f, 0.3f, 0f));
        ball.Material.Roughness = 0.4f;
        scene.Add(ball);
        if (shaped) Assert.True(ball.Pose!.SetBlendShape("Pull", weight));
        return scene;
    }

    [GlTheory]
    [InlineData(false, DebugView.Final, false)]
    [InlineData(true, DebugView.Final, false)]
    [InlineData(false, DebugView.Basic, false)]
    [InlineData(false, DebugView.Final, true)]
    public void AShape_LooksLikeTheMeshMadeThatWay(bool prepass, DebugView view, bool saail)
    {
        ClusterOcclusionTests.WithAContext(() =>
        {
            var views = new List<ClusterOcclusionTests.View> { new(new(2f, 2.5f, 6f), new(0f, 0.8f, 0f)), new(new(2f, 2.5f, 6f), new(0f, 0.8f, 0f)) };
            List<(byte[] Pixels, int Triangles)> Shoot(Scene scene) => ClusterOcclusionTests.Draw(scene, views,
                r =>
                {
                    (r.DepthPrepass, r.View) = (prepass ? DepthPrepassMode.On : DepthPrepassMode.Off, view);
                    r.Post.Saail.Enabled = saail;   // its detail draws what moves with a shader of its own
                }, r => Assert.True(!saail || r.AddsSaailDetail));
            using var shaped = Ball(shaped: true);
            using var made = Ball(shaped: false);
            var with = Shoot(shaped);
            var expected = Shoot(made);
            SoftwareRasterizerTests.Save(with[1].Pixels, $"blend shape {view} {prepass} {saail}");
            ClusterOcclusionTests.Same(with, expected, "a blend shape");

            // And it does show: without it the picture is another one
            shaped.Roots[^1].Pose!.SetBlendShape("Pull", 0f);
            var without = Shoot(shaped);
            int moved = 0;
            for (int p = 0; p < with[1].Pixels.Length; p += 4) if (with[1].Pixels[p] != without[1].Pixels[p]) moved++;
            Assert.True(moved > 2000, $"{moved} pixels changed");
        });
    }
}
