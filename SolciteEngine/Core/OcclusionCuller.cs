using System.Runtime.InteropServices;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Occlusion culling with a Hi-Z pyramid, all on the GPU in a handful of passes whatever the number of objects.
/// After the opaque objects are drawn, the frame's depth is reduced into a pyramid that keeps the FARTHEST depth of each
/// block of pixels. One more pass then tests every candidate object at once: its world box is projected to the screen
/// and compared with the pyramid at the level where it covers about 2x2 texels. An object whose nearest point lies
/// behind the farthest depth of everything in its screen rectangle is hidden for certain.
/// </summary>
/// <remarks>
/// The answers go to the CPU through pixel buffers and fences, never stalling the pipeline, and arrive a frame or two
/// later. Three safeguards keep that delay from showing: the box is grown on screen by a margin that follows how fast the
/// camera moves, an object is only skipped after two tests in a row found it hidden (and drawn again at the first test
/// that does not), and a camera cut forgets everything. Objects the camera is inside or close to are never hidden.
/// </remarks>
public sealed class OcclusionCuller : IDisposable
{
    private const int RowObjects = 256;   // objects per row of the bounds and result textures
    private const int Slots = 3;          // read-backs in flight

    private sealed class State
    {
        public int HiddenTests;   // consecutive tests that found it hidden
        public int LastSeenFrame;
    }

    private sealed class Slot
    {
        public int Buffer;
        public int Capacity;
        public IntPtr Fence;
        public bool InFlight;
        public GameObject[] Objects = Array.Empty<GameObject>();
        public int Count;
        public byte[] Bytes = Array.Empty<byte>();
    }

    /// <summary>A Hi-Z pyramid and the view it was made in (<see cref="ClusterCuller"/> tests against it).</summary>
    internal readonly record struct Pyramid(int Texture, Vector2 Screen, Vector2 Size0, int Levels, Matrix4 ViewProjection,
        float Near, float Far);

    private Pyramid? _latest;
    private int _latestFrame;

    private readonly Shader _down, _test;
    private readonly Mesh _quad = Primitives.Quad();
    private readonly Dictionary<GameObject, State> _states = new();
    private readonly List<GameObject> _stale = new();
    private readonly Slot[] _slots = Enumerable.Range(0, Slots).Select(_ => new Slot()).ToArray();
    private readonly List<GameObject> _tested = new();
    private int _frame;
    private int _nextSlot;

    // the frame's depth, single sampled (the scene may be multisampled)
    private int _depthFbo, _depthTexture, _width, _height;
    // the pyramid: its levels as separate textures (read by the next pass) and as the mip chain the test samples
    private int _hiz;
    private int[] _levelTextures = Array.Empty<int>();
    private int[] _levelFbos = Array.Empty<int>();
    private Vector2i[] _levelSizes = Array.Empty<Vector2i>();
    // the test pass: object boxes in, one byte per object out
    private int _boundsTexture, _resultTexture, _resultFbo, _rows;
    private float[] _boundsData = Array.Empty<float>();

    private Matrix4 _previousViewProj;
    private bool _hasPrevious;

    /// <summary>
    /// Objects with fewer triangles than this are always drawn: testing them is cheap, but skipping a few triangles is not
    /// worth the chance of a late reappearance.
    /// </summary>
    public int MinTriangles { get; set; } = 64;

    /// <summary>How many objects the last test covered.</summary>
    public int ObjectsTested { get; private set; }

    /// <summary>The screen margin, in pixels, the last test used (it grows with camera speed).</summary>
    public float PaddingPixels { get; private set; }

    public OcclusionCuller(string shaderDirectory)
    {
        _down = new Shader(Path.Combine(shaderDirectory, "post.vert"), Path.Combine(shaderDirectory, "occ_down.frag"));
        _test = new Shader(Path.Combine(shaderDirectory, "post.vert"), Path.Combine(shaderDirectory, "occ_test.frag"));
    }

    public IEnumerable<Shader> Shaders
    {
        get
        {
            yield return _down;
            yield return _test;
        }
    }

    /// <summary>Starts a frame: takes in the answers the GPU has finished, and forgets objects no longer seen.</summary>
    public void BeginFrame()
    {
        _frame++;
        foreach (var slot in _slots) Collect(slot);

        foreach (var (obj, state) in _states)
            if (obj.IsDestroyed || _frame - state.LastSeenFrame > 120) _stale.Add(obj);
        foreach (var obj in _stale) _states.Remove(obj);
        _stale.Clear();
    }

    /// <summary>The pyramid made this frame or the one before, or null.</summary>
    internal Pyramid? Latest => _frame - _latestFrame <= 1 ? _latest : null;

    /// <summary>
    /// The pyramid of the depth drawn so far in <paramref name="scene"/>, without testing any object against it. Leaves
    /// <paramref name="scene"/> bound again.
    /// </summary>
    internal Pyramid Build(Framebuffer scene, Camera camera)
    {
        var state = Save();
        EnsureTargets(scene.Width, scene.Height, 1);
        BuildPyramid(scene);
        Restore(state, scene);
        return Remember(scene, camera);
    }

    /// <summary>
    /// Makes sure there is a pyramid for the next frame: <see cref="Test"/> builds none when it has nothing to test,
    /// as when the camera is inside the only object.
    /// </summary>
    internal void Keep(Framebuffer scene, Camera camera)
    {
        if (_latestFrame != _frame) Build(scene, camera);
    }

    private Pyramid Remember(Framebuffer scene, Camera camera)
    {
        _latestFrame = _frame;
        return (_latest = new Pyramid(_hiz, new Vector2(scene.Width, scene.Height), new Vector2(_levelSizes[0].X, _levelSizes[0].Y),
            _levelSizes.Length, camera.ViewMatrix * camera.ProjectionMatrix, camera.Near, camera.Far)).Value;
    }

    // State the passes change, put back after them
    private static (bool Cull, bool DepthTest, bool Blend, int Read) Save()
    {
        var state = (GL.IsEnabled(EnableCap.CullFace), GL.IsEnabled(EnableCap.DepthTest), GL.IsEnabled(EnableCap.Blend), 0);
        GL.GetInteger(GetPName.ReadFramebufferBinding, out state.Item4);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.DepthMask(false);
        return state;
    }

    private static void Restore((bool Cull, bool DepthTest, bool Blend, int Read) state, Framebuffer scene)
    {
        GL.DepthMask(true);
        if (state.DepthTest) GL.Enable(EnableCap.DepthTest);
        if (state.Cull) GL.Enable(EnableCap.CullFace);
        if (state.Blend) GL.Enable(EnableCap.Blend);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, state.Read);
        scene.Bind();
    }

    /// <summary>True if the last tests found the object completely hidden.</summary>
    public bool IsHidden(GameObject obj, Vector3 eye, float near)
    {
        if (!_states.TryGetValue(obj, out var state)) return false;
        state.LastSeenFrame = _frame;
        return state.HiddenTests >= 2 && !IsClose(obj.Bounds, eye, near);
    }

    /// <summary>
    /// Builds the pyramid from the depth drawn so far in <paramref name="scene"/> and tests every candidate against it.
    /// Call right after the opaque objects are drawn. Leaves <paramref name="scene"/> bound again, ready for the next draws.
    /// </summary>
    public void Test(IReadOnlyList<GameObject> candidates, Framebuffer scene, Camera camera)
    {
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;
        float motion = _hasPrevious ? CameraMotionPixels(camera, scene, viewProj) : 0f;
        _previousViewProj = viewProj;
        _hasPrevious = true;
        if (motion > scene.Height * 0.4f) Reset();   // a cut or a teleport: nothing known about the old view holds

        _tested.Clear();
        foreach (var obj in candidates)
        {
            if (!IsCandidate(obj)) continue;
            if (!_states.TryGetValue(obj, out var state)) _states[obj] = state = new State();
            state.LastSeenFrame = _frame;
            if (IsClose(obj.Bounds, camera.Position, camera.Near)) { state.HiddenTests = 0; continue; }
            _tested.Add(obj);
        }
        ObjectsTested = _tested.Count;
        if (_tested.Count == 0) return;

        Slot? slot = null;
        for (int i = 0; i < Slots && slot == null; i++)
        {
            var candidate = _slots[(_nextSlot + i) % Slots];
            if (!candidate.InFlight) { slot = candidate; _nextSlot = (_nextSlot + i + 1) % Slots; }
        }
        if (slot == null) return;   // the GPU is still busy with the answers of earlier frames: skip this round

        var saved = Save();
        EnsureTargets(scene.Width, scene.Height, _tested.Count);
        BuildPyramid(scene);
        PaddingPixels = Math.Clamp(2f + 2.5f * motion, 2f, 64f);
        RunTest(camera, viewProj, scene);
        StartReadback(slot);
        Restore(saved, scene);
        Remember(scene, camera);
    }

    /// <summary>Forgets every verdict: all objects are drawn until new tests come in.</summary>
    public void Reset()
    {
        foreach (var state in _states.Values) state.HiddenTests = 0;
    }

    /// <summary>
    /// How far, in pixels, points in front of the camera moved on screen since the last test. The tests are answered a
    /// frame or two late, so this is also how far an object may have crept into view meanwhile.
    /// </summary>
    private float CameraMotionPixels(Camera camera, Framebuffer scene, Matrix4 viewProj)
    {
        float worst = 0f;
        foreach (float distance in new[] { 3f, 25f })
        {
            var point = new Vector4(camera.Position + camera.Front * distance, 1f);
            var a = Vector4.TransformRow(point, _previousViewProj);
            var b = Vector4.TransformRow(point, viewProj);
            if (a.W <= 0.01f || b.W <= 0.01f) return float.MaxValue;   // swung right round
            var delta = (new Vector2(a.X / a.W, a.Y / a.W) - new Vector2(b.X / b.W, b.Y / b.W)) * 0.5f * new Vector2(scene.Width, scene.Height);
            worst = MathF.Max(worst, delta.Length);
        }
        return worst;
    }

    public bool IsCandidate(GameObject obj)
    {
        int triangles = 0;
        foreach (var part in obj.Model.Parts) triangles += part.Mesh.Indices.Length / 3;
        return triangles >= MinTriangles;
    }

    /// <summary>The camera is inside the box, or so close that the near plane could cut it: always draw it.</summary>
    private static bool IsClose(Aabb bounds, Vector3 eye, float near)
    {
        float margin = near * 2f + 0.05f;
        return eye.X > bounds.Min.X - margin && eye.X < bounds.Max.X + margin &&
               eye.Y > bounds.Min.Y - margin && eye.Y < bounds.Max.Y + margin &&
               eye.Z > bounds.Min.Z - margin && eye.Z < bounds.Max.Z + margin;
    }

    // ---- GPU passes -----------------------------------------------------------------------------

    private void BuildPyramid(Framebuffer scene)
    {
        // The scene's depth, resolved to one sample (a blit needs matching depth formats: both are 24 bit).
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, scene.Handle);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _depthFbo);
        GL.BlitFramebuffer(0, 0, scene.Width, scene.Height, 0, 0, _width, _height, ClearBufferMask.DepthBufferBit, BlitFramebufferFilter.Nearest);

        _down.Use();
        _down.SetInt("uSrc", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        for (int level = 0; level < _levelSizes.Length; level++)
        {
            var source = level == 0 ? new Vector2i(_width, _height) : _levelSizes[level - 1];
            GL.BindTexture(TextureTarget.Texture2D, level == 0 ? _depthTexture : _levelTextures[level - 1]);
            _down.SetVector2i("uSrcSize", source);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _levelFbos[level]);
            GL.Viewport(0, 0, _levelSizes[level].X, _levelSizes[level].Y);
            _quad.Draw();
        }
    }

    private void RunTest(Camera camera, Matrix4 viewProj, Framebuffer scene)
    {
        // The boxes the pass reads, two texels per object.
        for (int i = 0; i < _tested.Count; i++)
        {
            var b = _tested[i].Bounds;
            int row = i / RowObjects, col = i % RowObjects;
            int at = (row * RowObjects * 2 + col * 2) * 4;
            _boundsData[at] = b.Min.X; _boundsData[at + 1] = b.Min.Y; _boundsData[at + 2] = b.Min.Z; _boundsData[at + 3] = 0f;
            _boundsData[at + 4] = b.Max.X; _boundsData[at + 5] = b.Max.Y; _boundsData[at + 6] = b.Max.Z; _boundsData[at + 7] = 0f;
        }
        int rows = (_tested.Count + RowObjects - 1) / RowObjects;
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _boundsTexture);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, RowObjects * 2, rows, PixelFormat.Rgba, PixelType.Float, _boundsData);

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _hiz);

        _test.Use();
        _test.SetInt("uHiZ", 0);
        _test.SetInt("uBounds", 1);
        _test.SetInt("uCount", _tested.Count);
        _test.SetInt("uRowObjects", RowObjects);
        _test.SetMatrix4("uViewProj", viewProj);
        _test.SetVector2("uScreen", new Vector2(scene.Width, scene.Height));
        _test.SetVector2("uHiZSize0", new Vector2(_levelSizes[0].X, _levelSizes[0].Y));
        _test.SetFloat("uNear", camera.Near);
        _test.SetFloat("uFar", camera.Far);
        _test.SetFloat("uPad", PaddingPixels);
        _test.SetInt("uLevels", _levelSizes.Length);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _resultFbo);
        GL.Viewport(0, 0, RowObjects, rows);
        _quad.Draw();
    }

    private void StartReadback(Slot slot)
    {
        int rows = (_tested.Count + RowObjects - 1) / RowObjects;
        int size = RowObjects * rows;
        if (slot.Buffer == 0) slot.Buffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.PixelPackBuffer, slot.Buffer);
        if (slot.Capacity < size)
        {
            GL.BufferData(BufferTarget.PixelPackBuffer, size, IntPtr.Zero, BufferUsageHint.StreamRead);
            slot.Capacity = size;
        }
        GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _resultFbo);
        GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
        GL.ReadPixels(0, 0, RowObjects, rows, PixelFormat.Red, PixelType.UnsignedByte, IntPtr.Zero);
        GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);

        slot.Fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
        slot.InFlight = true;
        slot.Count = _tested.Count;
        if (slot.Objects.Length < _tested.Count) slot.Objects = new GameObject[_tested.Count];
        _tested.CopyTo(slot.Objects);
        slot.Bytes = slot.Bytes.Length >= size ? slot.Bytes : new byte[size];
    }

    /// <summary>If the GPU has finished this slot's tests, reads them and updates the objects' verdicts.</summary>
    private void Collect(Slot slot)
    {
        if (!slot.InFlight) return;
        var status = GL.ClientWaitSync(slot.Fence, ClientWaitSyncFlags.None, 0);
        if (status is WaitSyncStatus.TimeoutExpired or WaitSyncStatus.WaitFailed) return;

        GL.DeleteSync(slot.Fence);
        slot.InFlight = false;

        int rows = (slot.Count + RowObjects - 1) / RowObjects;
        int size = RowObjects * rows;
        GL.BindBuffer(BufferTarget.PixelPackBuffer, slot.Buffer);
        var mapped = GL.MapBufferRange(BufferTarget.PixelPackBuffer, IntPtr.Zero, size, BufferAccessMask.MapReadBit);
        if (mapped != IntPtr.Zero)
        {
            Marshal.Copy(mapped, slot.Bytes, 0, size);
            GL.UnmapBuffer(BufferTarget.PixelPackBuffer);
            for (int i = 0; i < slot.Count; i++)
            {
                var obj = slot.Objects[i];
                slot.Objects[i] = null!;
                if (!_states.TryGetValue(obj, out var state)) continue;
                state.HiddenTests = slot.Bytes[i] == 0 ? state.HiddenTests + 1 : 0;   // visible at once, hidden only when it keeps being so
            }
        }
        GL.BindBuffer(BufferTarget.PixelPackBuffer, 0);
    }

    // ---- targets --------------------------------------------------------------------------------

    private void EnsureTargets(int width, int height, int objects)
    {
        if (_depthFbo == 0 || width != _width || height != _height) CreatePyramid(width, height);

        int rows = Math.Max(1, (objects + RowObjects - 1) / RowObjects);
        if (rows > _rows)
        {
            _rows = Math.Max(rows, _rows * 2);
            DeleteTexture(ref _boundsTexture);
            DeleteTexture(ref _resultTexture);
            if (_resultFbo != 0) GL.DeleteFramebuffer(_resultFbo);

            _boundsTexture = NewTexture(RowObjects * 2, _rows, PixelInternalFormat.Rgba32f, PixelFormat.Rgba, PixelType.Float);
            _resultTexture = NewTexture(RowObjects, _rows, PixelInternalFormat.R8, PixelFormat.Red, PixelType.UnsignedByte);
            _boundsData = new float[RowObjects * 2 * _rows * 4];
            _resultFbo = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _resultFbo);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _resultTexture, 0);
        }
    }

    private void CreatePyramid(int width, int height)
    {
        FreePyramid();
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);

        _depthTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _depthTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent24, _width, _height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
        SetNearest();
        _depthFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _depthFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _depthTexture, 0);
        GL.DrawBuffer(DrawBufferMode.None);
        GL.ReadBuffer(ReadBufferMode.None);

        // Level 0 is half the scene's size; every level halves again down to one texel.
        var sizes = new List<Vector2i> { new(Math.Max(1, _width / 2), Math.Max(1, _height / 2)) };
        while (sizes[^1].X > 1 || sizes[^1].Y > 1) sizes.Add(new Vector2i(Math.Max(1, sizes[^1].X / 2), Math.Max(1, sizes[^1].Y / 2)));
        _levelSizes = sizes.ToArray();

        _hiz = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _hiz);
        for (int i = 0; i < _levelSizes.Length; i++)
            GL.TexImage2D(TextureTarget.Texture2D, i, PixelInternalFormat.R32f, _levelSizes[i].X, _levelSizes[i].Y, 0, PixelFormat.Red, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.NearestMipmapNearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, 0);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, _levelSizes.Length - 1);

        _levelTextures = new int[_levelSizes.Length];
        _levelFbos = new int[_levelSizes.Length];
        for (int i = 0; i < _levelSizes.Length; i++)
        {
            _levelTextures[i] = NewTexture(_levelSizes[i].X, _levelSizes[i].Y, PixelInternalFormat.R32f, PixelFormat.Red, PixelType.Float);
            _levelFbos[i] = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _levelFbos[i]);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _levelTextures[i], 0);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment1, TextureTarget.Texture2D, _hiz, i);
            GL.DrawBuffers(2, new[] { DrawBuffersEnum.ColorAttachment0, DrawBuffersEnum.ColorAttachment1 });
        }
        Reset();   // the old pyramid's answers belong to another size
    }

    private static int NewTexture(int width, int height, PixelInternalFormat format, PixelFormat pixels, PixelType type)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, format, width, height, 0, pixels, type, IntPtr.Zero);
        SetNearest();
        return texture;
    }

    private static void SetNearest()
    {
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    private static void DeleteTexture(ref int texture)
    {
        if (texture != 0) GL.DeleteTexture(texture);
        texture = 0;
    }

    private void FreePyramid()
    {
        _latest = null;
        foreach (var fbo in _levelFbos) GL.DeleteFramebuffer(fbo);
        foreach (var texture in _levelTextures) GL.DeleteTexture(texture);
        _levelFbos = Array.Empty<int>();
        _levelTextures = Array.Empty<int>();
        DeleteTexture(ref _hiz);
        DeleteTexture(ref _depthTexture);
        if (_depthFbo != 0) GL.DeleteFramebuffer(_depthFbo);
        _depthFbo = 0;
    }

    public void Dispose()
    {
        FreePyramid();
        DeleteTexture(ref _boundsTexture);
        DeleteTexture(ref _resultTexture);
        if (_resultFbo != 0) GL.DeleteFramebuffer(_resultFbo);
        foreach (var slot in _slots)
        {
            if (slot.InFlight) GL.DeleteSync(slot.Fence);
            if (slot.Buffer != 0) GL.DeleteBuffer(slot.Buffer);
        }
        _states.Clear();
        _quad.Dispose();
        _down.Dispose();
        _test.Dispose();
    }
}
