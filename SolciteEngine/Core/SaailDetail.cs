// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// SAAIL's detail: the light and shade close to surfaces, which the probes stand too far apart to show. Before the scene is
/// drawn, its depth is drawn at half the resolution, and a few short rays leave every point of it: through what is on screen
/// first, then through the <see cref="GlobalField"/> where the screen does not know. What they find is added up over frames,
/// following moving objects, and smoothed. lit.frag puts it in the place of a part of the probes' light (gi_detail.glsl).
/// The scheme is that of the screen traces of Lumen (Wright et al., SIGGRAPH 2022); two sums over time, a long one held to a
/// short one, are from recurrent blurring (Zhdan, "ReBLUR", Ray Tracing Gems II, 2021). Needs OpenGL 4.3.
/// <para>
/// ASAIL (<see cref="SaailMode.Advanced"/>) is the same with rays that do not end: they go through the scene's triangles
/// (<see cref="TriangleScene"/>) until they meet something, and take the whole place of the probes' light. How many leave each
/// frame follows from what they are measured to cost (<see cref="PickRays(float, float, float, float)"/>).
/// </para>
/// </summary>
internal sealed class SaailDetail : IDisposable
{
    /// <summary>Unit of the result for lit.frag. A GPU with fewer units does without the detail.</summary>
    private const int TextureUnitIndex = 19;

    /// <summary>What the shaders must know, after their version line.</summary>
    internal static string Defines => Possible ? "#define SAAIL_DETAIL\n" : "";

    public static bool Possible => GraphicsApi.HasGL43 && GraphicsApi.TextureUnits > TextureUnitIndex;

    private const int Steps = 8;            // along a ray on screen
    private const int RaysAtOnce = 32;      // for a picture that must be right at the first frame
    private const float MostReach = 4f;     // metres

    private static readonly int[] FarSteps = { 1, 3, 6, 12 };   // texels apart in each run of the filter, for ASAIL
    private const float FarWidest = 2f;     // metres

    private readonly Shader _motionShader, _trace, _blend, _hold, _filter;
    private readonly Shader? _surfaceShader;   // ASAIL only
    private readonly int _framebuffer = GL.GenFramebuffer(), _pictureBuffer = GL.GenFramebuffer();
    private int _depth, _motion, _picture, _found, _result;
    private readonly int[] _surfaces = new int[2], _long = new int[2], _short = new int[2];
    private readonly int[] _towards = new int[2], _longTowards = new int[2];   // ASAIL only
    private readonly int[] _variance = new int[2];                             // ASAIL only
    private int _smooth;                                                       // ASAIL only
    private Vector2i _size;
    private int _now, _frame;
    private bool _hasBefore, _hasPicture;
    private Vector3 _eyeBefore;
    private Matrix4 _turnBefore, _viewProjectionBefore;
    private readonly List<GameObject> _moving = new();
    private readonly GpuTimer _timer = new(), _rayTimer = new(), _smoothTimer = new();
    private float _cost, _smoothCost, _costPerRay;

    /// <summary>What the detail takes of a frame on the GPU, in milliseconds (0 = not known yet).</summary>
    public float Cost => _cost + _costPerRay * Rays + _smoothCost;

    /// <summary>True for ASAIL.</summary>
    public bool Far { get; }

    /// <summary>ASAIL: rays per point and frame, a quarter to four. Below one, the points take turns.</summary>
    public float Rays { get; private set; }

    /// <param name="far">ASAIL instead of SAAIL's detail.</param>
    public SaailDetail(string directory, bool far)
    {
        Far = far;
        string defines = far ? "#define ASAIL\n" : "";
        if (far) _surfaceShader = Shader.Compute(Path.Combine(directory, "asail_surfaces.comp"));
        _motionShader = new Shader(Path.Combine(directory, "saail_motion.vert"), Path.Combine(directory, "saail_motion.frag"));
        _trace = Shader.Compute(Path.Combine(directory, far ? "asail_rays.comp" : "saail_detail_trace.comp"));
        _blend = Shader.Compute(Path.Combine(directory, "saail_detail_blend.comp"), defines);
        _hold = Shader.Compute(Path.Combine(directory, "saail_detail_hold.comp"), defines);
        _filter = Shader.Compute(Path.Combine(directory, "saail_detail_filter.comp"), defines);
    }

    /// <summary>Rays per point and frame.</summary>
    public static int RaysFor(SaailQuality quality) => quality switch { SaailQuality.Low => 1, SaailQuality.High => 4, _ => 2 };

    /// <summary>The most rays per point and frame with ASAIL.</summary>
    public static float FarRaysFor(SaailQuality quality) => quality switch { SaailQuality.Low => 0.5f, SaailQuality.High => 4f, _ => 1f };

    /// <summary>What those may take of a frame, in milliseconds. The smoothing comes on top.</summary>
    public static float FarBudgetFor(SaailQuality quality) => quality switch { SaailQuality.Low => 2.5f, SaailQuality.High => 10f, _ => 5f };

    /// <summary>
    /// How many rays per point to send: a quarter, a half, one, two or four, the most that fit in the budget.
    /// </summary>
    /// <param name="cost">What one ray per point takes, in milliseconds; 0 = not known yet.</param>
    /// <param name="now">How many are sent now: more only if they clearly fit, so that it does not go back and forth.</param>
    public static float PickRays(float most, float budget, float cost, float now)
    {
        float rays = 4f;
        while (rays > 0.25f && (rays > most || rays * cost > budget * (rays > now && now > 0f ? 0.75f : 1f))) rays *= 0.5f;
        return rays;
    }

    /// <summary>The same, from what the rays took so far.</summary>
    public float PickRays(float most, float budget) => PickRays(most, budget, _costPerRay, Rays);

    /// <summary>How far they go, in metres: a little further than from one probe of the finest grid to the next.</summary>
    public static float ReachFor(float spacing) => MathF.Min(spacing * 1.25f, MostReach);

    /// <summary>Beyond this distance the rays would cover too few texels to show (LEAST_TEXELS in saail_detail_trace.comp).</summary>
    public static float FurthestUse(float reach, float texelSize) => reach / (4f * texelSize);

    /// <summary>Everything seen so far is another place's: starts again.</summary>
    public void Reset() => _hasBefore = _hasPicture = false;

    /// <summary>Makes the light for this frame. <paramref name="visible"/> are the objects about to be drawn, near to far.</summary>
    /// <param name="setProbes">Sets what gi_probes.glsl reads.</param>
    /// <param name="triangles">For ASAIL: what the rays meet.</param>
    /// <param name="setSun">For ASAIL: sets the sun, the clouds' shadows and the sky's light (cloud textures at units 5 and 14).</param>
    /// <param name="sky">For ASAIL: the cube map they take the light of when they meet nothing.</param>
    public void Update(Camera camera, int width, int height, IEnumerable<GameObject> visible, Shader depthShader, InstanceBatcher? batcher,
        SaailGrids grids, GlobalField field, LightingCache cache, Action<Shader> setProbes, float intensity, float rays, bool atOnce,
        TriangleScene? triangles = null, Action<Shader>? setSun = null, int sky = 0)
    {
        while (_timer.TryRead(out float spent, out _)) Learn(ref _cost, spent, 0.05f);
        while (_smoothTimer.TryRead(out float spent, out _)) Learn(ref _smoothCost, spent, 0.05f);
        while (_rayTimer.TryRead(out float spent, out int quarters)) Learn(ref _costPerRay, spent * 4f / quarters, 0.2f);
        _timer.Begin();
        Resize(new Vector2i((width + 1) / 2, (height + 1) / 2));
        var projection = camera.ProjectionMatrix;
        var turn = camera.ViewMatrix;
        turn.Row3 = Vector4.UnitW;   // places are relative to the camera
        float reach = ReachFor(grids.Spacing(0)), texelSize = 2f / (projection.M22 * _size.Y);
        DrawDepth(camera, visible, depthShader, batcher, Far ? float.PositiveInfinity : FurthestUse(reach, texelSize));

        var back = Matrix4.Transpose(turn);
        Vector3 Through(float x, float y) =>
            Vector3.TransformVector(new Vector3((x + projection.M31) / projection.M11, (y + projection.M32) / projection.M22, -1f), back);
        Vector3 corner = Through(-1f, -1f), alongX = (Through(1f, -1f) - corner) / _size.X, alongY = (Through(-1f, 1f) - corner) / _size.Y;
        var before = Matrix4.CreateTranslation(camera.Position - _eyeBefore) * _turnBefore;
        var steady = turn * camera.UnjitteredProjectionMatrix;
        int then = 1 - _now;

        if (Far)
        {
            Begin(_surfaceShader!);
            SetFinding(_surfaceShader!);
            Write(0, _found);
            Write(1, _surfaces[_now]);
            Run();
            _timer.End(1);

            Rays = atOnce ? RaysAtOnce : rays;
            var cell = new Vector2i(Rays < 1f ? 2 : 1, Rays < 0.5f ? 2 : 1);
            int each = Math.Max((int)Rays, 1);
            _rayTimer.Begin();
            Begin(_trace);
            SetFinding(_trace);
            Bind(_trace, "uSurfacesNow", _surfaces[_now], 8);
            _trace.SetInt("uSky", 9);
            GL.Enable(EnableCap.TextureCubeMapSeamless);
            GL.ActiveTexture(TextureUnit.Texture9);
            GL.BindTexture(TextureTarget.TextureCubeMap, sky);
            GL.ActiveTexture(TextureUnit.Texture0);
            triangles!.Bind(_trace);
            triangles.BindLooks(_trace, 15);
            cache.SetUnsunned(_trace, 12);
            _trace.SetInt("uCloudShape", 5);   // samplers of different kinds must not share a unit, even those not read
            _trace.SetInt("uCloudWeather", 14);
            setSun!(_trace);
            _trace.SetVector2i("uCell", cell);
            _trace.SetInt("uRays", each);
            Write(0, _found);
            Write(1, _towards[0]);
            Run((_size.X + cell.X - 1) / cell.X, (_size.Y + cell.Y - 1) / cell.Y);
            TriangleScene.Unbind();
            _rayTimer.End(Math.Max((int)(Rays * 4f), 1));
            _smoothTimer.Begin();
        }
        else
        {
            Begin(_trace);
            SetFinding(_trace);
            _trace.SetInt("uRays", atOnce ? RaysAtOnce : (int)rays);
            Write(0, _found);
            Write(1, _surfaces[_now]);
            Run();
        }
        _frame++;

        Begin(_blend);
        Bind(_blend, "uFound", _found, 0);
        Bind(_blend, "uMotion", _motion, 1);
        Bind(_blend, "uLongBefore", _long[then], 2);
        Bind(_blend, "uShortBefore", _short[then], 3);
        Bind(_blend, "uSurfacesBefore", _surfaces[then], 4);
        _blend.SetMatrix4("uToClipSteady", steady);
        _blend.SetMatrix4("uToClipBefore", before);
        _blend.SetBool("uHasBefore", _hasBefore);
        Write(0, _long[_now]);
        Write(1, _short[_now]);
        Write(2, _surfaces[_now], TextureAccess.ReadWrite);
        if (Far)
        {
            Bind(_blend, "uTowards", _towards[0], 5);
            Bind(_blend, "uLongTowardsBefore", _longTowards[then], 6);
            Write(3, _longTowards[_now]);
            WriteVariance(0);
        }
        Run();

        Begin(_hold);
        Bind(_hold, "uShort", _short[_now], 0);
        Bind(_hold, "uSurfacesNow", _surfaces[_now], 1);
        Write(0, _long[_now], TextureAccess.ReadWrite);
        Write(2, _surfaces[_now], TextureAccess.ReadWrite);
        if (Far)
        {
            Bind(_hold, "uVaried", _variance[0], 2);
            Write(3, _longTowards[_now], TextureAccess.ReadWrite);
            WriteVariance(1);
        }
        Run();

        for (int run = 0; Far && run < FarSteps.Length; run++)
        {
            // Back and forth between two pairs of textures
            bool first = run == 0, last = run == FarSteps.Length - 1, odd = run % 2 == 1;
            Begin(_filter);
            Bind(_filter, "uRough", first ? _long[_now] : odd ? _found : _smooth, 0);
            Bind(_filter, "uRoughTowards", first ? _longTowards[_now] : _towards[odd ? 0 : 1], 1);
            Bind(_filter, "uSurfacesNow", _surfaces[_now], 2);
            Bind(_filter, "uVariance", _variance[1], 3);
            _filter.SetInt("uStep", FarSteps[run]);
            _filter.SetBool("uFirst", first);
            _filter.SetBool("uLast", last);
            _filter.SetFloat("uWidest", FarWidest);
            Write(0, last ? 0 : odd ? _smooth : _found);
            Write(2, last ? 0 : _towards[odd ? 1 : 0]);
            GL.BindImageTexture(1, _result, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
            Run();
        }
        for (int run = 0; !Far && run < 2; run++)
        {
            bool last = run == 1;
            Begin(_filter);
            Bind(_filter, "uRough", last ? _found : _long[_now], 0);
            Bind(_filter, "uSurfacesNow", _surfaces[_now], 1);
            _filter.SetInt("uStep", run + 1);
            _filter.SetBool("uLast", last);
            _filter.SetFloat("uWidest", reach * 0.15f);
            Write(0, last ? 0 : _found);
            GL.BindImageTexture(1, _result, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
            Run();
        }
        for (int i = 0; i < 5; i++) Write(i, 0);
        (Far ? _smoothTimer : _timer).End(1);

        _eyeBefore = camera.Position;
        _turnBefore = steady;
        _viewProjectionBefore = camera.ViewMatrix * camera.UnjitteredProjectionMatrix;
        _now = then;
        _hasBefore = true;
        _hasPicture = false;

        void WriteVariance(int i) =>
            GL.BindImageTexture(4, _variance[i], 0, false, 0, TextureAccess.WriteOnly, SizedInternalFormat.R16f);

        static void Learn(ref float cost, float spent, float share) => cost += (spent - cost) * (cost == 0f ? 1f : share);

        // What saail_find.glsl reads
        void SetFinding(Shader shader)
        {
            field.SetUniforms(shader, grids, 0);
            cache.SetUniforms(shader, 3);
            setProbes(shader);
            Bind(shader, "uDepth", _depth, 4);
            Bind(shader, "uMotion", _motion, 11);   // 5 is that of the clouds
            Bind(shader, "uPicture", _picture, 6);
            Bind(shader, "uSurfacesBefore", _surfaces[then], 7);
            shader.SetBool("uHasPicture", _hasBefore && _hasPicture);
            shader.SetVector3("uViewPos", camera.Position);
            shader.SetMatrix4("uToClip", turn * projection);
            shader.SetMatrix4("uToClipBefore", before);
            shader.SetFloat("uNear", camera.Near);
            shader.SetFloat("uFar", camera.Far);
            shader.SetFloat("uReach", reach);
            shader.SetFloat("uTexelSize", texelSize);
            shader.SetFloat("uIntensity", intensity);
            shader.SetInt("uSteps", Steps);
            shader.SetInt("uFrame", _frame & 1023);
        }

        void Begin(Shader shader)
        {
            shader.Use();
            shader.SetVector3("uRayCorner", corner);
            shader.SetVector3("uRayX", alongX);
            shader.SetVector3("uRayY", alongY);
        }
    }

    /// <summary>Keeps the finished picture of the scene: the next frame's rays take the light of what they meet from it.</summary>
    public void Keep(Framebuffer scene)
    {
        if (_picture == 0) return;
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, scene.Handle);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _pictureBuffer);
        GL.BlitFramebuffer(0, 0, scene.Width, scene.Height, 0, 0, _size.X, _size.Y, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _hasPicture = true;
    }

    /// <summary>Tells a program made from lit.frag whether to use the detail. Always: its sampler must not share a unit with another kind.</summary>
    public static void SetUniforms(Shader shader, SaailDetail? detail, int width, int height)
    {
        if (!Possible) return;
        shader.SetInt("uDetailMap", TextureUnitIndex);
        shader.SetBool("uDetail", detail != null);
        shader.SetBool("uDetailTowards", detail is { Far: true });
        if (detail == null) return;
        shader.SetVector2("uDetailScale", new Vector2((float)detail._size.X / width, (float)detail._size.Y / height));
        GL.ActiveTexture(TextureUnit.Texture0 + TextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2DArray, detail._result);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>The depth of what is near enough, then where the parts that move were in the last frame.</summary>
    private void DrawDepth(Camera camera, IEnumerable<GameObject> visible, Shader depthShader, InstanceBatcher? batcher, float furthest)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        GL.Viewport(0, 0, _size.X, _size.Y);
        GL.ClearBuffer(ClearBuffer.Color, 0, new float[4]);
        GL.Enable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Less);
        GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        GL.Clear(ClearBufferMask.DepthBufferBit);
        GL.ColorMask(false, false, false, false);

        var viewProjection = camera.ViewMatrix * camera.ProjectionMatrix;
        depthShader.Use();
        depthShader.SetMatrix4("uLightSpace", viewProjection);
        ClusterCuller.Current?.SetPass(viewProjection);
        _moving.Clear();
        foreach (var obj in visible)
        {
            var bounds = obj.Bounds;
            var closest = Vector3.ComponentMin(Vector3.ComponentMax(camera.Position, bounds.Min), bounds.Max);
            if ((closest - camera.Position).LengthSquared > furthest * furthest) continue;
            if (_hasBefore && obj.MovedSince(_frame - 1)) _moving.Add(obj);
            else obj.RememberPlace(_frame);
            if (batcher != null && batcher.AddDepth(obj, culling: true)) continue;
            SetCulling(obj);
            obj.DrawDepth(depthShader);
        }
        batcher?.DrawDepth(depthShader, culling: true);
        GL.ColorMask(true, true, true, true);
        if (_moving.Count == 0) return;

        GL.DepthFunc(DepthFunction.Lequal);
        GL.DepthMask(false);
        GL.Enable(EnableCap.PolygonOffsetFill);
        GL.PolygonOffset(-1f, -1f);
        _motionShader.Use();
        _motionShader.SetMatrix4("uLightSpace", viewProjection);
        _motionShader.SetMatrix4("uBefore", _viewProjectionBefore);
        foreach (var obj in _moving)
        {
            SetCulling(obj);
            _motionShader.SetMatrix4("uModelBefore", obj.PlaceBefore);
            _motionShader.SetFloat("uKind", obj.Pose == null ? 1f : 2f);
            obj.DrawDepth(_motionShader);
            obj.RememberPlace(_frame);
        }
        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Less);

        static void SetCulling(GameObject obj)
        {
            if (obj.CullFace) GL.Enable(EnableCap.CullFace);
            else GL.Disable(EnableCap.CullFace);
            GL.CullFace(TriangleFace.Back);
        }
    }

    private static void Bind(Shader shader, string name, int texture, int unit)
    {
        shader.SetInt(name, unit);
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private static void Write(int unit, int texture, TextureAccess access = TextureAccess.WriteOnly) =>
        GL.BindImageTexture(unit, texture, 0, false, 0, access, SizedInternalFormat.Rgba16f);

    private void Run() => Run(_size.X, _size.Y);

    private static void Run(int width, int height)
    {
        GL.DispatchCompute((width + 7) / 8, (height + 7) / 8, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.ShaderImageAccessBarrierBit);
    }

    private void Resize(Vector2i size)
    {
        if (_size == size) return;
        DeleteTextures();
        _size = size;
        _depth = Create(size, SizedInternalFormat.DepthComponent32f, TextureMinFilter.Nearest);
        _motion = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
        _picture = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Linear);
        _found = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
        for (int i = 0; i < 2; i++)
        {
            _surfaces[i] = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
            _long[i] = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
            _short[i] = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
            if (!Far) continue;
            _towards[i] = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
            _longTowards[i] = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
            _variance[i] = Create(size, SizedInternalFormat.R16f, TextureMinFilter.Nearest);
        }
        if (Far) _smooth = Create(size, SizedInternalFormat.Rgba16f, TextureMinFilter.Nearest);
        _result = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2DArray, _result);
        GL.TexStorage3D(TextureTarget3d.Texture2DArray, 1, SizedInternalFormat.Rgba16f, size.X, size.Y, Far ? 3 : 2);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _motion, 0);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _depth, 0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pictureBuffer);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _picture, 0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        Reset();
    }

    private static int Create(Vector2i size, SizedInternalFormat format, TextureMinFilter filter)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexStorage2D(TextureTarget2d.Texture2D, 1, format, size.X, size.Y);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)filter);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)filter);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }

    private void DeleteTextures()
    {
        foreach (int texture in new[] { _depth, _motion, _picture, _found, _smooth, _result }.Concat(_surfaces).Concat(_long).Concat(_short)
                     .Concat(_towards).Concat(_longTowards).Concat(_variance))
            if (texture != 0) GL.DeleteTexture(texture);
    }

    public void Dispose()
    {
        DeleteTextures();
        foreach (var timer in new[] { _timer, _rayTimer, _smoothTimer }) timer.Dispose();
        GL.DeleteFramebuffer(_framebuffer);
        GL.DeleteFramebuffer(_pictureBuffer);
        foreach (var shader in new[] { _motionShader, _surfaceShader, _trace, _blend, _hold, _filter }) shader?.Dispose();
    }
}
