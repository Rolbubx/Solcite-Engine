using System.Text.Json;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using Silk.NET.Assimp;
using StbImageSharp;
using AiMaterial = Silk.NET.Assimp.Material;
using AiMesh = Silk.NET.Assimp.Mesh;
using AiScene = Silk.NET.Assimp.Scene;
using AiTexture = Silk.NET.Assimp.Texture;

namespace SolciteEngine.Core;

/// <summary>
/// Assimp import for FBX, glTF/GLB, OBJ and friends: triangulates, bakes node transforms, generates normals and
/// tangents when missing, and loads textures (external files, files stored under another machine's paths, and
/// textures embedded in the model file).
/// </summary>
internal static unsafe class ModelLoader
{
    private sealed class Context
    {
        public required Assimp Assimp { get; init; }
        public required AiScene* Scene { get; init; }
        public required string Directory { get; init; }
        public Dictionary<string, Texture?> Textures { get; } = new();
        public Dictionary<string, PendingTexture> Pending { get; } = new();
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A texture to decode: from a file, from bytes embedded in the model, or already raw pixels.</summary>
    private sealed class PendingTexture
    {
        public required string Name { get; init; }      // the file path, or "embedded:N"
        public required bool Srgb { get; init; }
        public string? File { get; init; }
        public byte[]? Encoded { get; init; }            // PNG/JPG bytes stored inside the model
        public byte[]? Rgba { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string? Error { get; set; }
    }

    public static Model Load(string path)
    {
        if (!System.IO.File.Exists(path)) throw new FileNotFoundException($"Model file not found: {path}", path);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var assimp = Assimp.GetApi();
        const PostProcessSteps steps =
            PostProcessSteps.Triangulate |
            PostProcessSteps.GenerateSmoothNormals |
            PostProcessSteps.CalculateTangentSpace |
            PostProcessSteps.JoinIdenticalVertices |
            PostProcessSteps.GenerateUVCoords |
            PostProcessSteps.SortByPrimitiveType |
            PostProcessSteps.ImproveCacheLocality |
            PostProcessSteps.RemoveRedundantMaterials |   // identical materials become one...
            PostProcessSteps.LimitBoneWeights;            // at most four bones move a vertex

        AiScene* scene = assimp.ImportFile(path, (uint)steps);
        if (scene == null || scene->MRootNode == null || (scene->MFlags & (uint)SceneFlags.Incomplete) != 0)
            throw new InvalidOperationException($"Assimp failed to import '{path}': {assimp.GetErrorStringS()}");

        // A model with bones (or animated parts) keeps its node tree: the pose moves it. Any other is flattened into
        // world-space meshes, and meshes sharing a material merge (fewer draw calls).
        bool skeletal = HasSkeleton(scene);
        if (!skeletal)
        {
            AiScene* flattened = assimp.ApplyPostProcessing(scene, (uint)(PostProcessSteps.OptimizeMeshes | PostProcessSteps.PreTransformVertices));
            if (flattened == null)
            {
                assimp.ReleaseImport(scene);
                throw new InvalidOperationException($"Assimp failed to process '{path}': {assimp.GetErrorStringS()}");
            }
            scene = flattened;
        }

        try
        {
            var context = new Context
            {
                Assimp = assimp,
                Scene = scene,
                Directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "",
            };
            context.Files.Add(Path.GetFullPath(path));
            AddCompanionFiles(path, context.Files);
            long importMs = watch.ElapsedMilliseconds;

            // Textures first, all of them decoded at once on every core (the slowest part of loading a big model),
            // while the meshes are built on this thread.
            Dictionary<nint, int>? nodeIndex = null;
            Skeleton? skeleton = skeletal ? BuildSkeleton(scene, out nodeIndex) : null;
            var used = new List<(uint mesh, int node)>();   // node: the skeleton node a mesh hangs on (-1: none)
            if (skeleton != null) CollectMeshInstances(scene, scene->MRootNode, nodeIndex!, used);
            else
                for (uint i = 0; i < scene->MNumMeshes; i++) used.Add((i, -1));
            used.RemoveAll(u => scene->MMeshes[u.mesh]->MNumVertices == 0 || scene->MMeshes[u.mesh]->MNumFaces == 0);
            foreach (var (i, _) in used) RequestTextures(context, scene->MMaterials[scene->MMeshes[i]->MMaterialIndex]);
            var decoding = DecodeTexturesAsync(context);

            var meshes = new List<(uint index, Mesh mesh)>();
            var skinned = new Dictionary<uint, Mesh>();   // a skinned mesh is one object, whatever number of nodes name it
            foreach (var (i, node) in used)
            {
                AiMesh* aiMesh = scene->MMeshes[i];
                if (skeleton != null && aiMesh->MNumBones > 0)
                {
                    if (!skinned.TryGetValue(i, out var shared))
                    {
                        shared = BuildMesh(aiMesh);
                        shared.SetSkin(BuildSkin(aiMesh, skeleton, path));
                        shared.SetShapes(BuildShapes(aiMesh, shared, path));
                        skinned[i] = shared;
                    }
                    meshes.Add((i, shared));   // its shapes were read with it
                }
                else
                {
                    var mesh = BuildMesh(aiMesh);
                    // A part without bones follows its node, rigidly.
                    if (skeleton != null)
                    {
                        mesh.SetSkin(RigidSkin(mesh.Vertices.Length, node));
                        mesh.SetShapes(BuildShapes(aiMesh, mesh, path));
                    }
                    meshes.Add((i, mesh));
                }
            }

            decoding.Wait();
            long decodedMs = watch.ElapsedMilliseconds;
            UploadTextures(context);
            long uploadMs = watch.ElapsedMilliseconds - decodedMs;

            var parts = new List<ModelPart>();
            foreach (var (i, mesh) in meshes)
            {
                AiMesh* aiMesh = scene->MMeshes[i];
                var material = BuildMaterial(context, scene->MMaterials[aiMesh->MMaterialIndex]);
                if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                    material.Color = LinearToSrgb(material.Color);
                string name = aiMesh->MName.AsString;
                parts.Add(new ModelPart(mesh, material, string.IsNullOrEmpty(name) ? $"mesh{i}" : name));
            }

            long beforeLods = watch.ElapsedMilliseconds;
            int cached = MeshLodCache.Hits;
            GenerateLods(parts, skeleton);
            long lodMs = watch.ElapsedMilliseconds - beforeLods;
            cached = MeshLodCache.Hits - cached;

            if (parts.Count == 0) throw new InvalidOperationException($"'{path}' contains no triangle meshes.");

            var model = new Model(Path.GetFileName(path), parts, context.Textures.Values.OfType<Texture>())
            {
                SourcePath = Path.GetFullPath(path),
            };
            model.SourceFiles = context.Files.ToList();
            if (skeleton != null)
            {
                model.Skeleton = skeleton;
                model.Animations = BuildAnimations(scene, skeleton, parts, used.Select(u => u.node).ToArray());
            }
            int textureCount = context.Textures.Values.Count(t => t != null);
            Log.Info($"'{Path.GetFileName(path)}': {parts.Count} part(s), {parts.Sum(p => p.Mesh.Indices.Length / 3)} triangles, " +
                     $"{textureCount} texture(s) in {watch.ElapsedMilliseconds} ms (Assimp {importMs} ms, " +
                     $"levels of detail {lodMs} ms{(cached > 0 ? $" with {cached} read from disk" : "")}" +
                     (textureCount > 0 ? $", textures decoded {decodedMs - importMs} ms, GPU upload {uploadMs} ms)." : ")."));
            return model;
        }
        finally
        {
            assimp.ReleaseImport(scene);
        }
    }

    /// <summary>Levels of detail for every part, on every core (a skinned mesh named by several parts only once).</summary>
    private static void GenerateLods(List<ModelPart> parts, Skeleton? skeleton)
    {
        var meshes = parts.Select(p => p.Mesh).Distinct().ToList();
        var levels = new MeshLevels[meshes.Count];
        // Parts meet edge to edge: their borders stay put, or gaps would open between them
        Parallel.For(0, meshes.Count, i => levels[i] = meshes[i].LoadOrBuildLevels(meshes.Count > 1, MeshLodCache.Folder));
        for (int i = 0; i < meshes.Count; i++)
        {
            if (skeleton != null && meshes[i].Skin is { } skin) meshes[i].LodScale = RestScale(skeleton, skin);
            meshes[i].SetLevels(levels[i]);
        }
    }

    /// <summary>The most the bones enlarge the mesh in the model's rest pose.</summary>
    private static float RestScale(Skeleton skeleton, MeshSkin skin)
    {
        var global = new Matrix4[skeleton.Count];
        for (int i = 0; i < global.Length; i++)
            global[i] = skeleton.Parents[i] < 0 ? skeleton.BindLocal[i] : skeleton.BindLocal[i] * global[skeleton.Parents[i]];

        float largest = 0f;
        for (int b = 0; b < skin.BoneNodes.Length; b++)
        {
            var s = (skin.BoneOffsets[b] * global[skin.BoneNodes[b]]).ExtractScale();
            largest = MathF.Max(largest, MathF.Max(MathF.Abs(s.X), MathF.Max(MathF.Abs(s.Y), MathF.Abs(s.Z))));
        }
        return largest > 0f ? largest : 1f;
    }

    // ---- skeletons and animations ----------------------------------------------------------------

    /// <summary>True if the file has bones, blend shapes or animations: it needs its node tree.</summary>
    private static bool HasSkeleton(AiScene* scene)
    {
        if (scene->MNumAnimations > 0) return true;
        for (uint i = 0; i < scene->MNumMeshes; i++)
            if (scene->MMeshes[i]->MNumBones > 0 || scene->MMeshes[i]->MNumAnimMeshes > 0) return true;
        return false;
    }

    /// <summary>Assimp's matrices (column vectors) as the engine's (row vectors).</summary>
    internal static Matrix4 ToMatrix(System.Numerics.Matrix4x4 m) =>
        new(m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44);

    private static Skeleton BuildSkeleton(AiScene* scene, out Dictionary<nint, int> index)
    {
        var names = new List<string>();
        var parents = new List<int>();
        var locals = new List<Matrix4>();
        var found = new Dictionary<nint, int>();
        void Visit(Node* node, int parent)
        {
            int id = names.Count;
            found[(nint)node] = id;
            names.Add(node->MName.AsString);
            parents.Add(parent);
            locals.Add(ToMatrix(node->MTransformation));
            for (uint c = 0; c < node->MNumChildren; c++) Visit(node->MChildren[c], id);
        }
        Visit(scene->MRootNode, -1);
        index = found;
        return new Skeleton(names.ToArray(), parents.ToArray(), locals.ToArray());
    }

    private static void CollectMeshInstances(AiScene* scene, Node* node, Dictionary<nint, int> index, List<(uint, int)> result)
    {
        for (uint m = 0; m < node->MNumMeshes; m++) result.Add((node->MMeshes[m], index[(nint)node]));
        for (uint c = 0; c < node->MNumChildren; c++) CollectMeshInstances(scene, node->MChildren[c], index, result);
    }

    private static MeshSkin BuildSkin(AiMesh* m, Skeleton skeleton, string file)
    {
        int vertexCount = (int)m->MNumVertices;
        var ids = new float[vertexCount * 4];
        var weights = new float[vertexCount * 4];
        var used = new int[vertexCount];

        var nodes = new List<int>();
        var offsets = new List<Matrix4>();
        for (uint b = 0; b < m->MNumBones; b++)
        {
            Bone* bone = m->MBones[b];
            int node = skeleton.IndexOf(bone->MName.AsString);
            if (node < 0) continue;
            int slot = nodes.Count;
            if (slot >= MeshSkin.MaxBones)
            {
                Log.Warn($"'{Path.GetFileName(file)}': a mesh uses more than {MeshSkin.MaxBones} bones; the others are ignored.");
                break;
            }
            nodes.Add(node);
            offsets.Add(ToMatrix(bone->MOffsetMatrix));
            for (uint w = 0; w < bone->MNumWeights; w++)
            {
                var weight = bone->MWeights[w];
                int v = (int)weight.MVertexId;
                if (v >= vertexCount || weight.MWeight <= 0f) continue;
                int at = used[v];
                if (at == 4)   // more than four: the smallest goes
                {
                    int smallest = 0;
                    for (int k = 1; k < 4; k++) if (weights[v * 4 + k] < weights[v * 4 + smallest]) smallest = k;
                    if (weights[v * 4 + smallest] >= weight.MWeight) continue;
                    at = smallest;
                }
                else used[v]++;
                ids[v * 4 + at] = slot;
                weights[v * 4 + at] = weight.MWeight;
            }
        }
        if (nodes.Count == 0) { nodes.Add(0); offsets.Add(Matrix4.Identity); }

        var vertices = new VertexSkin[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            float sum = weights[v * 4] + weights[v * 4 + 1] + weights[v * 4 + 2] + weights[v * 4 + 3];
            if (sum <= 1e-6f)   // no bone moves it: it stays with the first one, as modelled
            {
                vertices[v] = new VertexSkin { Bones = Vector4.Zero, Weights = new Vector4(1f, 0f, 0f, 0f) };
                continue;
            }
            vertices[v] = new VertexSkin
            {
                Bones = new Vector4(ids[v * 4], ids[v * 4 + 1], ids[v * 4 + 2], ids[v * 4 + 3]),
                Weights = new Vector4(weights[v * 4], weights[v * 4 + 1], weights[v * 4 + 2], weights[v * 4 + 3]) / sum,
            };
        }
        return new MeshSkin(vertices, nodes.ToArray(), offsets.ToArray());
    }

    /// <summary>A mesh without bones that belongs to a node: all its vertices follow that node.</summary>
    private static MeshSkin RigidSkin(int vertexCount, int node)
    {
        var vertices = new VertexSkin[vertexCount];
        Array.Fill(vertices, new VertexSkin { Bones = Vector4.Zero, Weights = new Vector4(1f, 0f, 0f, 0f) });
        return new MeshSkin(vertices, new[] { Math.Max(node, 0) }, new[] { Matrix4.Identity });
    }

    private static List<AnimationClip> BuildAnimations(AiScene* scene, Skeleton skeleton, List<ModelPart> parts, int[] partNodes)
    {
        var clips = new List<AnimationClip>();
        for (uint a = 0; a < scene->MNumAnimations; a++)
        {
            Animation* animation = scene->MAnimations[a];
            float ticksPerSecond = animation->MTicksPerSecond > 0 ? (float)animation->MTicksPerSecond : 25f;
            float Seconds(double ticks) => (float)(ticks / ticksPerSecond);

            var tracks = new List<NodeTrack>();
            for (uint c = 0; c < animation->MNumChannels; c++)
            {
                NodeAnim* channel = animation->MChannels[c];
                int node = skeleton.IndexOf(channel->MNodeName.AsString);
                if (node < 0) continue;

                var positionTimes = new float[channel->MNumPositionKeys];
                var positions = new Vector3[positionTimes.Length];
                for (int k = 0; k < positions.Length; k++)
                {
                    var key = channel->MPositionKeys[k];
                    positionTimes[k] = Seconds(key.MTime);
                    positions[k] = new Vector3(key.MValue.X, key.MValue.Y, key.MValue.Z);
                }
                var rotationTimes = new float[channel->MNumRotationKeys];
                var rotations = new Quaternion[rotationTimes.Length];
                for (int k = 0; k < rotations.Length; k++)
                {
                    var key = channel->MRotationKeys[k];
                    rotationTimes[k] = Seconds(key.MTime);
                    rotations[k] = new Quaternion(key.MValue.X, key.MValue.Y, key.MValue.Z, key.MValue.W);
                }
                var scaleTimes = new float[channel->MNumScalingKeys];
                var scales = new Vector3[scaleTimes.Length];
                for (int k = 0; k < scales.Length; k++)
                {
                    var key = channel->MScalingKeys[k];
                    scaleTimes[k] = Seconds(key.MTime);
                    scales[k] = new Vector3(key.MValue.X, key.MValue.Y, key.MValue.Z);
                }
                tracks.Add(new NodeTrack(node, positionTimes, positions, rotationTimes, rotations, scaleTimes, scales));
            }

            string name = animation->MName.AsString;
            clips.Add(new AnimationClip(string.IsNullOrEmpty(name) ? $"clip{a}" : name, Seconds(animation->MDuration), tracks.ToArray())
            {
                Shapes = BuildShapeTracks(animation, ticksPerSecond, skeleton, parts, partNodes),
            });
        }
        return clips;
    }

    /// <summary>The blend shape keys of a clip. <paramref name="partNodes"/>: the node each part hangs on.</summary>
    private static ShapeTrack[] BuildShapeTracks(Animation* animation, float ticksPerSecond, Skeleton skeleton, List<ModelPart> parts, int[] partNodes)
    {
        var tracks = new List<ShapeTrack>();
        for (uint c = 0; c < animation->MNumMorphMeshChannels; c++)
        {
            MeshMorphAnim* channel = animation->MMorphMeshChannels[c];
            if (channel->MNumKeys == 0) continue;
            // Named after the node; from an FBX, with "*" and a number behind it
            string name = channel->MName.AsString;
            int node = skeleton.IndexOf(name);
            if (node < 0 && name.LastIndexOf('*') is > 0 and var star) node = skeleton.IndexOf(name[..star]);
            var moved = Enumerable.Range(0, parts.Count).Where(p => partNodes[p] == node && parts[p].Mesh.Shapes.Length > 0).ToArray();
            if (node < 0 || moved.Length == 0) continue;

            int count = moved.Min(p => parts[p].Mesh.Shapes.Length);
            var shapes = new SortedSet<int>();
            for (uint k = 0; k < channel->MNumKeys; k++)
                for (uint v = 0; v < channel->MKeys[k].MNumValuesAndWeights; v++)
                    if (channel->MKeys[k].MValues[v] < count) shapes.Add((int)channel->MKeys[k].MValues[v]);
            var order = shapes.ToArray();
            var times = new float[channel->MNumKeys];
            var weights = new float[times.Length][];
            for (int k = 0; k < times.Length; k++)
            {
                var key = channel->MKeys[k];
                times[k] = (float)(key.MTime / ticksPerSecond);
                weights[k] = new float[order.Length];
                for (uint v = 0; v < key.MNumValuesAndWeights; v++)
                    if (Array.BinarySearch(order, (int)key.MValues[v]) is >= 0 and var at) weights[k][at] = (float)key.MWeights[v];
            }
            if (order.Length > 0) tracks.Add(new ShapeTrack(moved, order, times, weights));
        }
        return tracks.ToArray();
    }

    /// <summary>The blend shapes of a mesh, as what they add to it (Assimp gives the whole vertices).</summary>
    private static BlendShape[] BuildShapes(AiMesh* m, Mesh mesh, string file)
    {
        if (m->MNumAnimMeshes == 0) return Array.Empty<BlendShape>();
        var shapes = new List<BlendShape>();
        Vertex[]? flat = null;   // the mesh with normals worked out the way those of a shape without any are
        for (uint s = 0; s < m->MNumAnimMeshes; s++)
        {
            AnimMesh* shape = m->MAnimMeshes[s];
            var positions = new Vector3[mesh.Vertices.Length];
            var normals = new Vector3[positions.Length];
            string name = shape->MName.AsString;
            // From an FBX the name comes twice, once for the slider and once for its shape: "Smile.Smile"
            int half = name.Length / 2;
            if (name.Length > 2 && name[half] == '.' && name[..half] == name[(half + 1)..]) name = name[..half];
            if (string.IsNullOrEmpty(name)) name = $"shape{s}";
            // One that does not fit still takes its place, empty: the animations count them
            if (shape->MNumVertices != positions.Length)
                Log.Warn($"'{Path.GetFileName(file)}': the blend shape '{name}' does not fit its mesh; it is ignored.");
            else if (shape->MVertices != null)
            {
                for (int v = 0; v < positions.Length; v++)
                {
                    var p = shape->MVertices[v];
                    positions[v] = new Vector3(p.X, p.Y, p.Z) - mesh.Vertices[v].Position;
                }
                if (shape->MNormals != null)
                    for (int v = 0; v < normals.Length; v++)
                    {
                        var n = shape->MNormals[v];
                        normals[v] = new Vector3(n.X, n.Y, n.Z) - mesh.Vertices[v].Normal;
                    }
                else
                {
                    if (flat == null) Mesh.GenerateNormals(flat = mesh.Vertices.ToArray(), mesh.Indices);
                    var bent = mesh.Vertices.ToArray();
                    for (int v = 0; v < bent.Length; v++) bent[v].Position += positions[v];
                    Mesh.GenerateNormals(bent, mesh.Indices);
                    for (int v = 0; v < normals.Length; v++) normals[v] = bent[v].Normal - flat[v].Normal;
                }
            }
            shapes.Add(new BlendShape(name, shape->MWeight, positions, normals));
        }
        return shapes.ToArray();
    }

    // ---- meshes ----------------------------------------------------------------------------------

    private static Mesh BuildMesh(AiMesh* m)
    {
        var vertices = new Vertex[m->MNumVertices];
        bool hasNormals = m->MNormals != null;
        bool hasUvs = m->MTextureCoords[0] != null;
        bool hasTangents = m->MTangents != null;
        bool hasColors = m->MColors[0] != null;

        for (int v = 0; v < vertices.Length; v++)
        {
            var p = m->MVertices[v];
            vertices[v].Position = new Vector3(p.X, p.Y, p.Z);
            vertices[v].Color = Vector4.One;

            if (hasNormals)
            {
                var n = m->MNormals[v];
                vertices[v].Normal = new Vector3(n.X, n.Y, n.Z);
            }
            if (hasUvs)
            {
                var uv = m->MTextureCoords[0][v];
                vertices[v].UV = new Vector2(uv.X, uv.Y);
            }
            if (hasTangents)
            {
                var t = m->MTangents[v];
                vertices[v].Tangent = new Vector3(t.X, t.Y, t.Z);
            }
            if (hasColors)
            {
                var c = m->MColors[0][v];
                vertices[v].Color = new Vector4(c.X, c.Y, c.Z, c.W);
            }
        }

        var indices = new List<uint>((int)m->MNumFaces * 3);
        for (uint f = 0; f < m->MNumFaces; f++)
        {
            var face = m->MFaces[f];
            if (face.MNumIndices != 3) continue; // points/lines are skipped
            indices.Add(face.MIndices[0]);
            indices.Add(face.MIndices[1]);
            indices.Add(face.MIndices[2]);
        }
        var indexArray = indices.ToArray();

        if (!hasNormals) Mesh.GenerateNormals(vertices, indexArray);
        return new Mesh(vertices, indexArray, OpenTK.Graphics.OpenGL4.PrimitiveType.Triangles, generateTangents: !hasTangents);
    }

    // ---- materials -------------------------------------------------------------------------------

    // glTF colour factors are linear; Material.Color is sRGB (the renderer converts it to linear). Without this
    // a factor below 1 darkens twice (0.33 became 0.09).
    private static Color4 LinearToSrgb(Color4 c)
    {
        static float S(float x) => x <= 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(x, 1f / 2.4f) - 0.055f;
        return new Color4(S(c.R), S(c.G), S(c.B), c.A);
    }

    private static Material BuildMaterial(Context ctx, AiMaterial* m)
    {
        var assimp = ctx.Assimp;
        var material = new Material
        {
            // glTF stores its colour texture as "base colour", FBX/OBJ as "diffuse"
            DiffuseMap = LoadTexture(ctx, m, TextureType.Diffuse, srgb: true)
                         ?? LoadTexture(ctx, m, TextureType.BaseColor, srgb: true),
            SpecularMap = LoadTexture(ctx, m, TextureType.Specular, srgb: false),
            // OBJ files often store bump maps under "Height"
            NormalMap = LoadTexture(ctx, m, TextureType.Normals, srgb: false)
                        ?? LoadTexture(ctx, m, TextureType.Height, srgb: false),
            // glTF packs occlusion / roughness / metallic in one image (older Assimp files it under "Unknown")
            MetallicRoughnessMap = LoadTexture(ctx, m, TextureType.Metalness, srgb: false)
                                   ?? LoadTexture(ctx, m, TextureType.DiffuseRoughness, srgb: false)
                                   ?? LoadTexture(ctx, m, TextureType.Unknown, srgb: false),
            OcclusionMap = LoadTexture(ctx, m, TextureType.AmbientOcclusion, srgb: false)
                           ?? LoadTexture(ctx, m, TextureType.Lightmap, srgb: false),
            EmissiveMap = LoadTexture(ctx, m, TextureType.Emissive, srgb: true)
                          ?? LoadTexture(ctx, m, TextureType.EmissionColor, srgb: true),
        };

        // PBR factors (glTF); without them a metallic-roughness image alone means "use the image as it is"
        float factor = 0;
        uint count = 1;
        if (assimp.GetMaterialFloatArray(m, "$mat.metallicFactor", 0, 0, &factor, &count) == Return.Success)
            material.Metallic = Math.Clamp(factor, 0f, 1f);
        count = 1;
        if (assimp.GetMaterialFloatArray(m, "$mat.roughnessFactor", 0, 0, &factor, &count) == Return.Success)
            material.Roughness = Math.Clamp(factor, 0f, 1f);
        if (material.MetallicRoughnessMap != null)
        {
            if (material.Metallic < 0f) material.Metallic = 1f;
            if (material.Roughness < 0f) material.Roughness = 1f;
        }

        System.Numerics.Vector4 emissive;
        if (assimp.GetMaterialColor(m, "$clr.emissive", 0, 0, &emissive) == Return.Success)
        {
            material.Emissive = new Color4(emissive.X, emissive.Y, emissive.Z, 1f);
            if (material.EmissiveMap != null && emissive.X + emissive.Y + emissive.Z < 0.03f) material.Emissive = Color4.White;
        }
        else if (material.EmissiveMap != null)
        {
            material.Emissive = Color4.White;
        }
        count = 1;
        if (assimp.GetMaterialFloatArray(m, "$mat.emissiveIntensity", 0, 0, &factor, &count) == Return.Success && factor > 0f)
            material.EmissiveIntensity = factor;

        System.Numerics.Vector4 color;
        if (assimp.GetMaterialColor(m, Assimp.MaterialColorDiffuseBase, 0, 0, &color) == Return.Success ||
            assimp.GetMaterialColor(m, "$clr.base", 0, 0, &color) == Return.Success)
        {
            material.Color = new Color4(color.X, color.Y, color.Z, 1f);
            // A white-ish tint is expected when a texture supplies the colour; very dark factors come from
            // exporters that leave the factor at (0,0,0) next to a texture, which would hide it.
            if (material.DiffuseMap != null && color.X + color.Y + color.Z < 0.03f) material.Color = Color4.White;
        }

        float shininess = 0;
        uint max = 1;
        if (assimp.GetMaterialFloatArray(m, Assimp.MaterialShininessBase, 0, 0, &shininess, &max) == Return.Success
            && shininess > 1f)
            material.Shininess = Math.Min(shininess, 256f);

        float opacity = 1f;
        max = 1;
        if (assimp.GetMaterialFloatArray(m, Assimp.MaterialOpacityBase, 0, 0, &opacity, &max) == Return.Success &&
            opacity is > 0.01f and < 0.999f)
            material.Opacity = opacity;

        return material;
    }

    // The texture slots read for every material (the same list BuildMaterial uses).
    private static readonly (TextureType type, bool srgb)[] TextureSlots =
    {
        (TextureType.Diffuse, true), (TextureType.BaseColor, true), (TextureType.Specular, false),
        (TextureType.Normals, false), (TextureType.Height, false),
        (TextureType.Metalness, false), (TextureType.DiffuseRoughness, false), (TextureType.Unknown, false),
        (TextureType.AmbientOcclusion, false), (TextureType.Lightmap, false),
        (TextureType.Emissive, true), (TextureType.EmissionColor, true),
    };

    /// <summary>The texture of a material slot, decoded and uploaded earlier (null if the slot is empty or failed).</summary>
    private static Texture? LoadTexture(Context ctx, AiMaterial* m, TextureType type, bool srgb) =>
        Reference(ctx, m, type) is { } reference && ctx.Textures.TryGetValue(Key(reference, srgb), out var texture) ? texture : null;

    private static string Key(string reference, bool srgb) => (srgb ? "s:" : "l:") + reference;

    private static string? Reference(Context ctx, AiMaterial* m, TextureType type)
    {
        if (ctx.Assimp.GetMaterialTextureCount(m, type) == 0) return null;
        AssimpString str;
        if (ctx.Assimp.GetMaterialTexture(m, type, 0, &str, null, null, null, null, null, null) != Return.Success) return null;
        string reference = str.AsString;
        return reference.Length == 0 ? null : reference;
    }

    /// <summary>Finds where each texture of the material comes from (file or embedded); decoding happens later, in parallel.</summary>
    private static void RequestTextures(Context ctx, AiMaterial* m)
    {
        foreach (var (type, srgb) in TextureSlots)
        {
            if (Reference(ctx, m, type) is not { } reference) continue;
            string key = Key(reference, srgb);
            if (ctx.Pending.ContainsKey(key) || ctx.Textures.ContainsKey(key)) continue;

            PendingTexture? pending;
            if (reference.StartsWith('*'))
            {
                pending = int.TryParse(reference.AsSpan(1), out int index) ? PrepareEmbedded(ctx, index, srgb) : null;
            }
            else if (ResolveTextureFile(ctx.Directory, reference) is { } file)
            {
                ctx.Files.Add(file);
                pending = new PendingTexture { Name = file, Srgb = srgb, File = file };
            }
            else
            {
                // Some files (GLB, FBX) keep the image inside and refer to it by its original file name.
                int index = FindEmbeddedByName(ctx, reference);
                pending = index >= 0 ? PrepareEmbedded(ctx, index, srgb) : null;
                if (pending == null) Log.Warn($"Texture '{reference}' referenced by the model was not found near '{ctx.Directory}'.");
            }

            if (pending != null) ctx.Pending[key] = pending;
            else ctx.Textures[key] = null;
        }
    }

    /// <summary>Decodes every requested image on the thread pool (file reading and PNG/JPG decoding).</summary>
    private static Task DecodeTexturesAsync(Context ctx)
    {
        var work = ctx.Pending.Values.Where(p => p.Rgba == null).ToList();
        if (work.Count == 0) return Task.CompletedTask;

        StbImage.stbi_set_flip_vertically_on_load(1); // GL's v axis points up (set once, before the workers start)
        return Task.Run(() => Parallel.ForEach(work, pending =>
        {
            try
            {
                var bytes = pending.Encoded ?? System.IO.File.ReadAllBytes(pending.File!);
                var image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
                pending.Rgba = image.Data;
                pending.Width = image.Width;
                pending.Height = image.Height;
            }
            catch (Exception e)
            {
                pending.Error = e.Message;
            }
        }));
    }

    /// <summary>Creates the GL textures (this must happen on the GL thread).</summary>
    private static void UploadTextures(Context ctx)
    {
        // An image used as a normal map and nothing else is compressed as one (BC5)
        var normals = new HashSet<string>();
        var others = new HashSet<string>();
        for (uint i = 0; i < ctx.Scene->MNumMaterials; i++)
            foreach (var (type, srgb) in TextureSlots)
                if (Reference(ctx, ctx.Scene->MMaterials[i], type) is { } reference)
                    (type is TextureType.Normals or TextureType.Height ? normals : others).Add(Key(reference, srgb));
        normals.ExceptWith(others);

        foreach (var (key, pending) in ctx.Pending)
        {
            if (Mesh.Headless)   // no graphics context (tests, tools): the model has its geometry but no images
            {
                ctx.Textures[key] = null;
                continue;
            }
            if (pending.Rgba == null)
            {
                Log.Warn($"Texture '{pending.Name}' failed to load: {pending.Error ?? "unknown format"}");
                ctx.Textures[key] = null;
                continue;
            }
            var texture = Texture.FromPixels(pending.Rgba, pending.Width, pending.Height, pending.Name, pending.Srgb);
            texture.SetMaxAnisotropy(8f);   // sharp at grazing angles (floors, walls seen along their length)
            TextureCompressor.Queue(texture, pending.Rgba, pending.Srgb, normals.Contains(key));
            ctx.Textures[key] = texture;
        }
        ctx.Pending.Clear();
    }

    /// <summary>The embedded texture whose stored file name matches <paramref name="reference"/>, or -1.</summary>
    private static int FindEmbeddedByName(Context ctx, string reference)
    {
        string wanted = Path.GetFileName(Uri.UnescapeDataString(reference.Replace('\\', '/')));
        for (int i = 0; i < ctx.Scene->MNumTextures; i++)
        {
            string stored = ctx.Scene->MTextures[i]->MFilename.AsString;
            if (stored.Length > 0 && string.Equals(Path.GetFileName(stored.Replace('\\', '/')), wanted, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Textures can be stored relative to the model, as absolute paths from the artist's machine, or under a
    /// different folder name. Try the path as written, then the file name next to the model, then a search below
    /// the model's folder (and its parent).
    /// </summary>
    private static string? ResolveTextureFile(string directory, string reference)
    {
        if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;   // inline data: embedded
        // glTF writes URIs: "my%20wood.png" is the file "my wood.png".
        if (reference.Contains('%'))
        {
            string unescaped = Uri.UnescapeDataString(reference);
            if (unescaped != reference && ResolveTextureFile(directory, unescaped) is { } found) return found;
        }

        string normalized = reference.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

        string direct = Path.IsPathRooted(normalized) ? normalized : Path.Combine(directory, normalized);
        if (System.IO.File.Exists(direct)) return direct;

        string fileName = Path.GetFileName(normalized);
        if (fileName.Length == 0) return null;

        string sibling = Path.Combine(directory, fileName);
        if (System.IO.File.Exists(sibling)) return sibling;

        foreach (var root in new[] { directory, Directory.GetParent(directory)?.FullName })
        {
            if (root == null || !Directory.Exists(root)) continue;
            try
            {
                var found = Directory.EnumerateFiles(root, fileName, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MatchCasing = MatchCasing.CaseInsensitive,
                    MaxRecursionDepth = 4,
                    IgnoreInaccessible = true,
                }).FirstOrDefault();
                if (found != null) return found;
            }
            catch (IOException) { }
        }
        return null;
    }

    /// <summary>
    /// A texture stored inside the model file ("*0", "*1", ... as used by GLB and many FBX files): compressed bytes are
    /// copied out for the parallel decoder, raw texels are converted right away.
    /// </summary>
    private static PendingTexture? PrepareEmbedded(Context ctx, int index, bool srgb)
    {
        if (index < 0 || index >= ctx.Scene->MNumTextures)
        {
            Log.Warn($"Embedded texture '*{index}' does not exist.");
            return null;
        }

        AiTexture* embedded = ctx.Scene->MTextures[index];
        string name = $"embedded:{index}";
        if (embedded->MHeight == 0)
        {
            // Compressed (PNG/JPG...) bytes; MWidth is the byte count.
            var bytes = new ReadOnlySpan<byte>(embedded->PcData, (int)embedded->MWidth).ToArray();
            return new PendingTexture { Name = name, Srgb = srgb, Encoded = bytes };
        }

        // Raw BGRA texels; flip rows to match the bottom-left origin used everywhere else.
        int width = (int)embedded->MWidth, height = (int)embedded->MHeight;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var texel = embedded->PcData[y * width + x];
            int o = ((height - 1 - y) * width + x) * 4;
            pixels[o] = texel.R;
            pixels[o + 1] = texel.G;
            pixels[o + 2] = texel.B;
            pixels[o + 3] = texel.A;
        }
        return new PendingTexture { Name = name, Srgb = srgb, Rgba = pixels, Width = width, Height = height };
    }

    // ---- files the model depends on --------------------------------------------------------------

    /// <summary>Lists side files a format refers to by name: the .mtl of an OBJ, the .bin/images of a glTF.</summary>
    private static void AddCompanionFiles(string path, HashSet<string> files)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".obj":
                    foreach (var line in System.IO.File.ReadLines(path))
                        if (line.StartsWith("mtllib ", StringComparison.Ordinal))
                        {
                            string mtl = Path.GetFullPath(Path.Combine(directory, line[7..].Trim()));
                            if (System.IO.File.Exists(mtl)) files.Add(mtl);
                        }
                    break;

                case ".gltf":
                    using (var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path)))
                        foreach (var section in new[] { "buffers", "images" })
                            if (doc.RootElement.TryGetProperty(section, out var array))
                                foreach (var entry in array.EnumerateArray())
                                    if (entry.TryGetProperty("uri", out var uri) && uri.GetString() is { } value &&
                                        !value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string file = Path.GetFullPath(Path.Combine(directory, Uri.UnescapeDataString(value)));
                                        if (System.IO.File.Exists(file)) files.Add(file);
                                    }
                    break;
            }
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Warn($"Could not scan '{path}' for side files: {e.Message}");
        }
    }
}
