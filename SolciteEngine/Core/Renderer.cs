using SolciteEngine.Core.Fluid;
using SolciteEngine.Effects;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>When <see cref="Renderer.DepthPrepass"/> is used.</summary>
public enum DepthPrepassMode
{
    /// <summary>While surfaces with see-through pixels (leaves, fences) cover much of the picture.</summary>
    Auto,
    On,
    Off,
}

/// <summary>
/// Owns the shaders and render targets and runs the frame:
/// shadow pass, opaque, skybox, sorted transparent objects, MSAA resolve, then tone mapping to the screen.
/// </summary>
public sealed partial class Renderer : IDisposable
{
    private static readonly string[] SplashFields = Enumerable.Range(0, Water.MaxSplashes).Select(i => $"uSplashes[{i}]").ToArray();
    private static readonly string[] CausticFields = Enumerable.Range(0, MaxCausticWaters).Select(i => $"uCausticWater[{i}]").ToArray();

    /// <summary>How many bodies of water can throw caustics at once (must match MAX_CAUSTIC_WATERS in lit.frag).</summary>
    private const int MaxCausticWaters = 4;

    private readonly List<GameObject> _visible = new();
    private const int MaxPuddles = 16;   // the size of the arrays in lit.frag
    private readonly List<(float distance, GameObject obj, Scripting.Puddle puddle)> _puddles = new();

    // Decals: the closest MaxDecals, their data in a uniform buffer (DecalBlock in lit.frag), their images in one texture array
    private const int MaxDecals = 64;               // MAX_DECALS in lit.frag; each object gets a 64-bit mask of the ones touching it
    private const int DecalFloats = 24;             // six vec4 per decal (DecalData in lit.frag)
    private const int DecalBlockBinding = 1;
    private readonly List<(float distance, GameObject obj, Scripting.Decal decal)> _decals = new();
    private readonly Aabb[] _decalBounds = new Aabb[MaxDecals];
    private readonly float[] _decalData = new float[MaxDecals * DecalFloats];
    private readonly DecalTextures _decalTextures = new();
    private readonly HashSet<int> _decalBlockBound = new();   // programs whose DecalBlock is tied to the binding point
    private int _decalBuffer;
    private int _decalCount;
    private bool _hadDecals;

    /// <summary>The texture unit of the decal images: 16 when the GPU has more than 16, else 11 (custom shaders then get 8 to 10).</summary>
    private readonly int _decalUnit;

    /// <summary>Decals shown this frame (at most 64).</summary>
    public int DecalsDrawn => _decalCount;

    private readonly List<GameObject> _opaque = new();
    private readonly List<GameObject> _transparent = new();
    private readonly List<GameObject> _overlay = new();
    private readonly List<(float distance, GameObject obj)> _sortBuffer = new();
    private readonly List<GameObject> _offscreenOpaque = new();   // outside the camera's view, but maybe in a reflection
    private readonly OcclusionCuller _occlusion;
    private readonly ClusterCuller? _clusterCuller;   // null on OpenGL 4.1
    private readonly SoftwareRasterizer? _software;   // both need the culler
    private readonly ClusterStreamer? _streamer;
    private readonly InstanceBatcher _batcher = new();
    private readonly Action<ReflectionProbe?> _useProbe;
    private Framebuffer _sceneBuffer = null!;
    private Framebuffer? _resolveBuffer;
    private Framebuffer? _refractionBuffer;
    private readonly Texture _rippleMap;
    private Framebuffer? _puddleBuffer;
    private bool _puddleReady;
    private Framebuffer? _reflectionCasters;   // depth of the objects with CastReflection, as the camera sees them
    private bool _inMirror;
    private bool _capturingProbe;
    private readonly string _shaderDirectory;
    private readonly Shader _probeFilter;
    private readonly Shader _irradianceProject;
    private readonly Shader _irradianceDistance;
    private bool _capturingIrradiance;
    private readonly int _irradianceUnit;
    private IrradianceVolume? _volume;          // the irradiance volume of this frame
    private ProbeMaps? _irradianceCapture;      // the small cubemap its probes are photographed into
    private int _emptyVertexArray;

    // The main pass's frame settings, replayed on custom shader programs the first time each is used
    private Scene? _frameScene;
    private Matrix4 _frameView, _frameProjection;
    private Vector3 _frameViewPos;
    private bool _frameShadows;
    private Vector4 _frameClip;
    private readonly HashSet<Shader> _frameCustom = new();

    /// <summary>Custom shaders written in the SolciteEngine shader language (.shader files); see <see cref="ShaderLibrary"/>.</summary>
    public ShaderLibrary Custom { get; }

    /// <summary>Resolution of the puddle mirror relative to the screen.</summary>
    public float PuddleScale { get; set; } = 1f;

    /// <summary>Turns the puddle mirror pass off (puddles then reflect a plain sky colour).</summary>
    public bool ReflectionsEnabled { get; set; } = true;
    private readonly List<Water> _activeWaters = new();
    private readonly List<FluidVolume> _activeFluids = new();
    private readonly FluidRenderer _fluids;
    private int _width, _height;              // of the scene
    private int _outputWidth, _outputHeight;  // of the picture: larger while the resolution is lowered

    public Shader Lit { get; }
    public Shader Sky { get; }
    public Shader Depth { get; }
    public Shader PostShader { get; }
    public Shader WaterShader { get; }
    public Shader GrassShader { get; }
    public PostProcess Post { get; }
    /// <summary>Quality level, 0 (best) to 3 (fastest). Lowers the fog, puddle mirrors, cloud march and rain layers.</summary>
    public int Quality { get; set; }

    /// <summary>Lets the renderer lower <see cref="Quality"/> by itself while the frame rate is low, and raise it again when there is room.</summary>
    public bool AdaptiveQuality { get; set; } = true;

    /// <summary>Smoothed time of one frame, in seconds.</summary>
    public float AverageFrameTime { get; private set; } = 1f / 60f;

    private float _sinceQualityChange = -3f;   // start-up (shader compiles, noise textures) does not count

    /// <summary>Called by the window with the time the last frame took; drives <see cref="AdaptiveQuality"/>.</summary>
    public void ReportFrameTime(float dt)
    {
        dt = Math.Clamp(dt, 0.001f, 0.1f);
        AverageFrameTime += (dt - AverageFrameTime) * 0.04f;
        _sinceQualityChange += dt;
        if (!AdaptiveQuality || _sinceQualityChange < 0f) return;
        // While the GPU is over its time and the resolution can still go down, that goes first
        if (_scaling && Resolution.Scale > Resolution.MinScale && Resolution.GpuMilliseconds > Resolution.BudgetMilliseconds)
            _sinceQualityChange = MathF.Min(_sinceQualityChange, 0f);

        if (AverageFrameTime > 0.024f && _sinceQualityChange > 1.5f && Quality < 3)
        {
            Quality++;
            _sinceQualityChange = 0f;
            Log.Info($"Frame rate low ({1f / AverageFrameTime:0} fps): quality lowered to {Quality}.");
        }
        else if (AverageFrameTime < 0.0185f && _sinceQualityChange > 20f && Quality > 0)
        {
            Quality--;
            _sinceQualityChange = 0f;
            Log.Info($"Frame rate fine ({1f / AverageFrameTime:0} fps): quality raised to {Quality}.");
        }
    }

    /// <summary>
    /// Draws the scene smaller when the GPU cannot hold the target frame rate, and scales it up with temporal
    /// anti-aliasing. Off unless <see cref="DynamicResolution.Enabled"/> (games and the editor turn it on), and while TAA is
    /// off.
    /// </summary>
    public DynamicResolution Resolution { get; } = new();

    /// <summary>The scale the last frame's scene was drawn at (1 = the picture's size).</summary>
    public float RenderScale { get; private set; } = 1f;

    private GpuFrameTimer? _frameTimer;
    private bool _scaling;

    private float CloudQuality => Quality switch { 0 => 1f, 1 => 0.75f, 2 => 0.55f, _ => 0.4f };

    public ShadowMap Shadow { get; }
    private readonly LightBuffer _lights = new();

    /// <summary>Point and spot lights lit this frame.</summary>
    public int LightsDrawn => _lights.Count;

    public Color4 ClearColor { get; set; } = new(0.08f, 0.09f, 0.11f, 1f);
    public bool Wireframe { get; set; }

    /// <summary>Show one ingredient of the picture instead of the finished frame. Sky, water, grass and post effects are left out.</summary>
    public DebugView View { get; set; }
    public bool SkyboxEnabled { get; set; } = true;
    public bool ShadowsEnabled { get; set; } = true;
    public int MsaaSamples { get; private set; }

    /// <summary>Drawn again as a flat-colour wireframe outline (used for the selected object).</summary>
    public GameObject? Highlight { get; set; }
    public Color4 HighlightColor { get; set; } = new(1f, 0.65f, 0.1f, 1f);

    public int ObjectsDrawn { get; private set; }
    public int DrawCalls { get; private set; }

    /// <summary>
    /// Draws objects that share their geometry and material in one instanced call (opaque objects and shadows; see
    /// <see cref="InstanceBatcher"/>). The picture is the same either way.
    /// </summary>
    public bool Instancing { get; set; } = true;

    /// <summary>
    /// SAOS: pick the clusters of big meshes on the GPU, which also draws the copies of one mesh together. Needs OpenGL 4.3
    /// (<see cref="GraphicsApi.HasGL43"/>); without it, and when false, the CPU picks them. Transparent objects and the
    /// basic debug view always use the CPU.
    /// </summary>
    public bool GpuClusters { get; set; } = true;

    /// <summary>
    /// SAOS: of the clusters the GPU picks, leave out those hidden behind others in the camera's view, tested in two
    /// passes against a Hi-Z pyramid without reading anything back. Needs <see cref="GpuClusters"/> and
    /// <see cref="OcclusionCulling"/>. Off while a screen shader snaps vertices, and never for custom shaders.
    /// </summary>
    public bool ClusterOcclusion { get; set; } = true;

    /// <summary>
    /// SAOS: draw the clusters whose triangles are only a few pixels large with compute shaders, which is faster there than
    /// the graphics card's own rasterizer (see <see cref="SoftwareRasterizer"/>). In the camera's own view, for solid
    /// objects without a custom shader; everything else goes the usual way. Needs <see cref="GpuClusters"/>.
    /// </summary>
    public bool SoftwareRaster { get; set; } = true;

    /// <summary>The longest edge, in pixels, of the triangles <see cref="SoftwareRaster"/> takes (0.5 to 16).</summary>
    public float SoftwareTrianglePixels
    {
        get => _software?.TrianglePixels ?? 0f;
        set { if (_software != null) _software.TrianglePixels = value; }
    }

    /// <summary>Of <see cref="TrianglesDrawn"/>, those the software rasterizer drew (a frame or two ago).</summary>
    public int TrianglesInSoftware { get; private set; }

    /// <summary>
    /// SAOS: keep in video memory only the clusters the views need, loading them as the camera moves (see
    /// <see cref="ClusterStreamer"/>). What is not there yet shows coarser for a few frames. Needs
    /// <see cref="GpuClusters"/>.
    /// </summary>
    public bool GeometryStreaming { get; set; } = true;

    /// <summary>The most video memory <see cref="GeometryStreaming"/> uses, in MB. It starts small and grows as needed.</summary>
    public int GeometryPoolMegabytes
    {
        get => _streamer?.BudgetMegabytes ?? 0;
        set { if (_streamer != null) _streamer.BudgetMegabytes = Math.Max(value, 16); }
    }

    /// <summary>
    /// Wait for all the geometry a frame needs instead of showing it coarser at first: for renders and screenshots.
    /// </summary>
    public bool FillGeometry { get; set; }

    /// <summary>Video memory the streamed geometry fills, and all that is set aside for it, in bytes.</summary>
    public (long Used, long Pool) GeometryPool => (_streamer?.UsedBytes ?? 0, _streamer?.PoolBytes ?? 0);

    /// <summary>Groups of clusters the views need that are still on their way to video memory.</summary>
    public int GeometryPending => _streaming ? _streamer!.Pending : 0;

    /// <summary>The streaming pool, for the debug panel and tests; null on OpenGL 4.1.</summary>
    internal ClusterStreamer? Streamer => _streamer;

    /// <summary>For tests; null on OpenGL 4.1.</summary>
    internal ClusterCuller? Clusters => _clusterCuller;

    /// <summary>Leave out of the camera's view the clusters that only show their backs; the picture is the same.</summary>
    internal bool ClusterConeCulling { get; set; } = true;

    private bool Cones(Scene scene) => ClusterConeCulling && VertexSnap(scene) == 0f;

    /// <summary>
    /// SAOS: draw the depth of the camera's opaque objects first, then light only the surface that shows at each pixel. A
    /// graphics card cannot reject hidden pixels early for a surface that cuts some of its own away, so leaves in front of
    /// leaves are otherwise all lit. The picture is the same. Custom shaders are drawn the usual way.
    /// </summary>
    public DepthPrepassMode DepthPrepass { get; set; } = DepthPrepassMode.Auto;

    /// <summary>
    /// From what <see cref="CutoutCover"/> on <see cref="DepthPrepassMode.Auto"/> uses the prepass. It stops at 70% of it,
    /// so as not to go back and forth.
    /// </summary>
    public float DepthPrepassCover { get; set; } = 0.5f;

    /// <summary>
    /// How much of the picture surfaces with see-through pixels take, by the boxes around them (1 = all of it once; more
    /// where they lie behind one another). Only measured for <see cref="DepthPrepassMode.Auto"/>.
    /// </summary>
    public float CutoutCover { get; private set; }

    /// <summary>
    /// For tests: without the prepass, of two surfaces at the very same depth show the one drawn last, as with it, and not
    /// the first.
    /// </summary>
    internal bool LastOfEqualsShows { get; set; }

    /// <summary>True if this frame had a depth prepass.</summary>
    public bool DepthPrepassUsed { get; private set; }

    /// <summary>
    /// Draw a simplified version of a mesh when the difference would not show (see <see cref="Mesh.GenerateLods"/>):
    /// distant models cost far fewer triangles. Collision and picking always use the full mesh.
    /// </summary>
    public bool LevelOfDetail { get; set; } = true;

    /// <summary>How many pixels a simplified mesh may be off. Higher is faster and coarser.</summary>
    public float LodPixelError { get; set; } = 1f;

    /// <summary>Triangles of the main view's objects this frame, after level of detail.</summary>
    public int TrianglesDrawn { get; private set; }

    /// <summary>Triangles of the main view's grass, water and particles this frame (not in <see cref="TrianglesDrawn"/>).</summary>
    public int SceneryTriangles { get; private set; }

    /// <summary>Mesh copies of the main view that went through instanced draw calls this frame.</summary>
    public int ObjectsInstanced { get; private set; }

    /// <summary>Skip objects outside the camera's view (and, for shadows and reflections, outside those views).</summary>
    public bool FrustumCulling { get; set; } = true;

    /// <summary>Skip objects hidden behind others (a Hi-Z depth pyramid tested on the GPU; see <see cref="OcclusionCuller"/>).</summary>
    public bool OcclusionCulling { get; set; } = true;

    /// <summary>Settings of the occlusion culling (which objects are worth testing).</summary>
    public OcclusionCuller Occlusion => _occlusion;

    /// <summary>Objects skipped this frame in the main view because they were outside it.</summary>
    public int ObjectsCulled { get; private set; }

    /// <summary>Objects skipped this frame in the main view because something hid them.</summary>
    public int ObjectsOccluded { get; private set; }

    /// <summary>Shadow casters skipped this frame because they were outside the sun's shadow box.</summary>
    public int ShadowCastersCulled { get; private set; }

    public Renderer(string shaderDirectory, int width, int height)
    {
        _shaderDirectory = shaderDirectory;
        Lit = Load(shaderDirectory, "lit");
        Custom = new ShaderLibrary(shaderDirectory);
        Sky = Load(shaderDirectory, "sky");
        Depth = Load(shaderDirectory, "depth");
        Basic = new Shader(Path.Combine(shaderDirectory, "depth.vert"), Path.Combine(shaderDirectory, "basic.frag"));
        PostShader = Load(shaderDirectory, "post");
        WaterShader = Load(shaderDirectory, "water");
        GrassShader = Load(shaderDirectory, "grass");
        _fluids = new FluidRenderer(shaderDirectory);
        _probeFilter = Load(shaderDirectory, "probe_filter");
        _irradianceProject = new Shader(Path.Combine(shaderDirectory, "probe_filter.vert"), Path.Combine(shaderDirectory, "irradiance_project.frag"));
        _irradianceDistance = new Shader(Path.Combine(shaderDirectory, "probe_filter.vert"), Path.Combine(shaderDirectory, "irradiance_distance.frag"));
        _rippleMap = Texture.FromPixels(WaterNoise.NormalMap(512, 7), 512, 512, "water ripples", srgb: false);
        _rippleMap.SetMaxAnisotropy(16f);   // ripples stay sharp at grazing angles instead of blurring into mush
        Shadow = new ShadowMap(4096);
        Post = new PostProcess(shaderDirectory) { ExtraEffects = ScreenPasses };
        _occlusion = new OcclusionCuller(shaderDirectory);
        if (GraphicsApi.HasGL43)
        {
            _clusterCuller = new ClusterCuller(shaderDirectory);
            _software = new SoftwareRasterizer(shaderDirectory);
            _streamer = new ClusterStreamer();
        }
        _useProbe = probe => ApplyProbe(Lit, probe);
        int units = GraphicsApi.TextureUnits;
        _decalUnit = units > 16 ? 16 : 11;
        _irradianceUnit = units > 17 ? 17 : 10;
        // The decal block must always be backed by a buffer of its full size, even while there are no decals
        _decalBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.UniformBuffer, _decalBuffer);
        GL.BufferData(BufferTarget.UniformBuffer, _decalData.Length * sizeof(float), _decalData, BufferUsageHint.DynamicDraw);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
        _cloudPass = new CloudPass(shaderDirectory);

        _width = _outputWidth = Math.Max(1, width);
        _height = _outputHeight = Math.Max(1, height);
        CreateSceneBuffers(requestedSamples: 4);
    }

    /// <summary>The half-resolution, temporally accumulated clouds of the main view (CloudLayer.HalfResolution).</summary>
    private readonly CloudPass _cloudPass;

    /// <summary>The scene's clouds, when the main view gets them from the half-resolution cloud pass this frame.</summary>
    private CloudLayer? PassClouds(Scene scene) =>
        SkyboxEnabled && scene.Skybox?.ActivePhysical is { Clouds: { Enabled: true, HalfResolution: true } clouds } &&
        scene.Skybox.CustomShader is not { Enabled: true } && scene.Storm < 0.6f ? clouds : null;

    private static Shader Load(string directory, string name) =>
        new(Path.Combine(directory, name + ".vert"), Path.Combine(directory, name + ".frag"));

    public IEnumerable<Shader> Shaders
    {
        get
        {
            yield return Lit;
            if (_litTerrain != null) yield return _litTerrain;
            yield return Sky;
            yield return Depth;
            yield return Basic;
            yield return PostShader;
            yield return WaterShader;
            yield return GrassShader;
            yield return _fluids.Shader;
            yield return _probeFilter;
            yield return _irradianceProject;
            yield return _irradianceDistance;
            if (_saailProbes != null) yield return _saailProbes;
            if (_fieldView != null) yield return _fieldView;
            if (_cacheView != null) yield return _cacheView;
            if (_software?.LitIfUsed is { } software) yield return software;
            if (_layDepth != null) yield return _layDepth;
            if (_particles != null) yield return _particles;
            foreach (var shader in _occlusion.Shaders) yield return shader;
            foreach (var shader in Post.EffectShaders) yield return shader;
        }
    }

    /// <summary>Recompiles all shaders from disk. Shaders that fail to compile keep their previous version.</summary>
    public bool ReloadShaders()
    {
        bool ok = true;
        foreach (var shader in Shaders) ok &= shader.Reload();
        Custom.Invalidate();   // custom shaders are built from lit.frag, so they rebuild too
        return ok;
    }

    /// <summary>MSAA is used when the driver supports it; otherwise rendering falls back to no AA.</summary>
    private void CreateSceneBuffers(int requestedSamples)
    {
        _sceneBuffer?.Dispose();
        _resolveBuffer?.Dispose();
        _resolveBuffer = null;

        GL.GetInteger(GetPName.MaxSamples, out int maxSamples);
        int samples = Math.Min(requestedSamples, maxSamples);

        // Multisampled targets keep depth in a renderbuffer and resolve it into a depth texture for effects.
        _sceneBuffer = Framebuffer.CreateColor(_width, _height, samples, true,
            samples > 0 ? DepthMode.Renderbuffer : DepthMode.Texture);
        if (samples > 0 && !_sceneBuffer.IsComplete)
        {
            Log.Warn("Multisampled framebuffer unavailable; MSAA disabled.");
            samples = 0;
            _sceneBuffer.Dispose();
            _sceneBuffer = Framebuffer.CreateColor(_width, _height, 0, true, DepthMode.Texture);
        }

        MsaaSamples = samples;
        if (samples > 0)
        {
            _resolveBuffer = Framebuffer.CreateColor(_width, _height, 0, true, DepthMode.Texture);
            Log.Info($"MSAA {samples}x enabled.");
        }
    }

    /// <summary>Lower-left corner, in window pixels, where the finished image is drawn (the editor's viewport).</summary>
    public Vector2i OutputOffset { get; set; }

    public void Resize(int width, int height)
    {
        _outputWidth = Math.Max(1, width);
        _outputHeight = Math.Max(1, height);
        SetRenderSize(RenderScale);
    }

    private void SetRenderSize(float scale)
    {
        RenderScale = scale;
        int width = Math.Max(1, (int)MathF.Round(_outputWidth * scale)), height = Math.Max(1, (int)MathF.Round(_outputHeight * scale));
        if (width == _width && height == _height) return;
        _width = width;
        _height = height;
        _sceneBuffer.Resize(_width, _height);
        _resolveBuffer?.Resize(_width, _height);
        _refractionBuffer?.Resize(_width, _height);
    }

    public void Render(Scene scene, Camera camera)
    {
        // The size of this frame's scene: only TAA can scale it up, and renders and screenshots are drawn in full
        var taa = Post.Get<Effects.TaaEffect>() is { Enabled: true } enabled ? enabled : null;
        _scaling = Resolution.Enabled && taa != null && View == DebugView.Final && !Wireframe && !FillGeometry;
        if (_scaling)
        {
            _frameTimer ??= new GpuFrameTimer();
            while (_frameTimer.TryRead(out float milliseconds, out int thousandths)) Resolution.Report(milliseconds, thousandths / 1000f);
        }
        SetRenderSize(_scaling ? Resolution.Scale : 1f);
        if (_scaling) _frameTimer!.Begin((int)MathF.Round(RenderScale * 1000f));

        // The basic view colours each cluster, which needs the CPU's list of them
        ClusterCuller.Current = GpuClusters && View != DebugView.Basic ? _clusterCuller : null;
        if (ClusterCuller.Current is { } picking)
        {
            picking.BeginFrame(camera.Position, ClusterError(camera), FrustumCulling);
            picking.PixelsPerUnit = camera.ProjectionMatrix.M22 * _height * 0.5f;
            picking.LoadEverything = FillGeometry;
        }
        // Without clusters picked on the GPU nothing would draw from the pool, nor ask for anything
        _streaming = GeometryStreaming && LevelOfDetail && ClusterCuller.Current != null;
        if (_streaming) _streamer!.BeginFrame();
        else if (_streamer is { Meshes.Count: > 0 }) _streamer.Clear();
        if (scene.Skybox?.Physical?.Clouds is { } skyClouds) skyClouds.QualityScale = CloudQuality;
        scene.ViewPosition = camera.Position;
        Custom.Update(AverageFrameTime);
        scene.CollectEnabled(_visible);
        CollectPuddles(camera);
        CollectDecals(camera);
        Classify(scene, camera);
        if (OcclusionCulling) _occlusion.BeginFrame();
        // Before any pass: they all set their uniforms from the probes that serve this frame
        PrepareSaail(scene, camera);
        _volume = Post.Saail.Enabled ? null : SelectVolume(scene, camera.Position);

        bool basic = View == DebugView.Basic;   // one pass: no shadow map, no reflections
        bool shadows = !basic && ShadowsEnabled && scene.Sun is { CastShadow: true, IsEmitting: true };
        _frame++;
        ShadowCascadesDrawn = 0;
        if (shadows) RenderShadowPass(scene.Sun!, camera);
        RenderLightShadows(scene, camera);
        UpdateRainMap(scene, camera);
        _lights.Update(scene, _lightShadows, camera.Position);

        // From below, water only shows with the underwater effect
        bool submerged = false;
        var corner = Vector4.TransformRow(new Vector4(1f, 1f, -1f, 1f), Matrix4.Invert(camera.ProjectionMatrix));
        scene.WaterAroundCamera = View == DebugView.Final && Post.Get<UnderwaterEffect>() is { Enabled: true }
            ? UnderwaterEffect.Around(scene.Waters, camera.Position, (corner.Xyz / corner.W).Length, out submerged) : null;
        scene.Submerged = submerged;
        _activeWaters.Clear();
        foreach (var water in scene.Waters)
            if (!basic && water.Enabled && (camera.Position.Y > water.Level + 0.02f || water == scene.WaterAroundCamera) &&
                (!FrustumCulling || water.ReachHorizon || new Frustum(camera.ViewMatrix * camera.ProjectionMatrix).Intersects(water.Bounds)))
                _activeWaters.Add(water);   // a lake out of view needs no reflection pass either
        foreach (var water in _activeWaters)
            if (water.ReflectionEnabled && !Hidden(water)) RenderReflection(water, scene, camera, shadows);

        bool Hidden(Water water) => scene.Submerged && water == scene.WaterAroundCamera;   // its upper side, that mirrors

        // Puddles on the ground mirror the world too (one extra pass, only while the ground is wet).
        _puddleReady = false;
        if (!basic && scene.Wetness > 0.05f && ReflectionsEnabled && Quality < 2)
        {
            _puddleBuffer ??= Framebuffer.CreateColor((int)(_width * PuddleScale * (Quality == 0 ? 1f : 0.7f)), (int)(_height * PuddleScale * (Quality == 0 ? 1f : 0.7f)), 0, true, DepthMode.Renderbuffer);
            _puddleBuffer.Resize((int)(_width * PuddleScale * (Quality == 0 ? 1f : 0.7f)), (int)(_height * PuddleScale * (Quality == 0 ? 1f : 0.7f)));
            RenderMirror(_puddleBuffer, scene.PuddleLevel, scene, camera, shadows);
            _puddleReady = true;
        }

        UpdateProbes(scene, camera, shadows);
        UpdateIrradiance(scene, camera, shadows);
        UpdateSaail(scene, camera, shadows);

        // Temporal anti-aliasing: every frame the image is shifted by a fraction of a pixel (cleared again at the end)
        if (taa != null)
        {
            var pixels = taa.NextJitter(RenderScale);
            camera.Jitter = new Vector2(2f * pixels.X / _width, 2f * pixels.Y / _height);
        }

        UpdateSaailDetail(scene, camera, shadows);

        // The clouds of the main view: marched at half resolution and accumulated over frames, before the scene
        var passClouds = PassClouds(scene);
        if (passClouds != null)
            _cloudPass.Render(scene.Skybox!.ActivePhysical!, passClouds, camera, scene.Sun, _width, _height);

        var clear = MathUtil.ToLinear(ClearColor);
        bool debug = View != DebugView.Final;
        bool lines = Wireframe || View == DebugView.Wireframe;
        _sceneBuffer.Bind();
        GL.ClearColor(clear.X, clear.Y, clear.Z, 1f);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Less);
        GL.Disable(EnableCap.Blend);
        SetPolygonMode(lines);

        ObjectsDrawn = 0;
        DrawCalls = 0;
        ObjectsInstanced = 0;
        TrianglesDrawn = 0;
        SceneryTriangles = 0;

        Lit.Use();
        _detailShown = _detailMade;
        SetFrameUniforms(scene, camera.ViewMatrix, camera.ProjectionMatrix, camera.Position, shadows,
            new Vector4(0f, 0f, 0f, 1f));
        if (ClusterCuller.Current is { } counting) (counting.Counting, counting.ConeCulling) = (true, Cones(scene));

        if (View == DebugView.Basic)
        {
            DrawBasic(camera);
        }
        else
        {
        // Opaque objects front to back (the depth test then skips hidden pixels early), minus those the occlusion
        // tests found hidden; then new tests against the depth just drawn (a Hi-Z pyramid), answered a frame or two later.
        ObjectsOccluded = 0;
        DepthPrepassUsed = false;
        bool occlusion = OcclusionCulling && !lines;
        // Snapped vertices move out of their cluster's bounds: nothing is left out then
        var clusters = ClusterOcclusion && occlusion && VertexSnap(scene) == 0f ? ClusterCuller.Current : null;
        clusters?.BeginEarly(_occlusion.Latest);
        var software = SoftwareRaster && _software is { Broken: false } && !lines && VertexSnap(scene) == 0f && ClusterCuller.Current != null &&
                       _software.BeginFrame(_sceneBuffer) ? ClusterCuller.Current : null;
        _softwareReady = false;
        software?.BeginSoftware(_software!, camera.Near);
        bool laid = !lines && WantsDepthPrepass(camera, occlusion) && LayDepth(scene, camera, occlusion);
        // The software rasterizer's surfaces before the others then: what they hide is not lit either
        if (laid && software != null) ShadeSoftware(software, scene, camera, shadows);
        if (laid) ClusterCuller.Current?.BeginRepeating();
        foreach (var obj in _opaque)
        {
            if (occlusion && _occlusion.IsHidden(obj, camera.Position, camera.Near))
            {
                ObjectsOccluded++;
                continue;
            }
            if (laid) DrawWhereLaid(HasLaidDepth(obj));
            else if (LastOfEqualsShows) GL.DepthFunc(HasLaidDepth(obj) ? DepthFunction.Lequal : DepthFunction.Less);
            DrawOrBatch(obj, camera);
        }
        if (laid) DrawWhereLaid(true);
        else if (LastOfEqualsShows) GL.DepthFunc(DepthFunction.Lequal);
        DrawBatches();
        DrawWhereLaid(false);
        if (laid) ClusterCuller.Current?.EndKeeping();
        else if (software != null) ShadeSoftware(software, scene, camera, shadows);
        if (clusters != null) DrawRejectedClusters(clusters, scene, camera, shadows);
        software?.EndSoftware();
        if (occlusion)
        {
            _occlusion.Test(_opaque, _sceneBuffer, camera);
            if (clusters is { HasClusters: true }) _occlusion.Keep(_sceneBuffer, camera);
            Lit.Use();
        }

        // Grass after the occlusion tests (blades must not hide objects from them), before the sky.
        if (!debug && scene.Grass is { Enabled: true } grass) DrawGrass(grass, scene, camera, shadows);

        // After opaque and before transparent objects, so blended surfaces show the sky behind them.
        if (!debug && SkyboxEnabled && scene.Skybox != null)
        {
            SetPolygonMode(false);
            var skyProgram = SkyProgram(scene, camera.Position);
            SetFogUniforms(skyProgram, scene);
            SetSeaUniforms(scene, camera, skyProgram);
            if (passClouds != null)
            {
                passClouds.BufferTexture = _cloudPass.Texture;
                passClouds.BufferScreen = new Vector2(_width, _height);
            }
            scene.Skybox.Draw(camera, skyProgram, scene.Sun);
            if (passClouds != null) passClouds.BufferTexture = 0;   // mirrors and probes march their own clouds
            SetPolygonMode(lines);
            Lit.Use();
        }

        // Water refracts what is already drawn, so it goes after opaque objects and sky.
        if (!debug && _activeWaters.Count > 0) DrawWaters(scene, camera);
        if (!debug) DrawFluids(scene, camera, shadows);

        if (_transparent.Count > 0)
        {
            GL.Enable(EnableCap.Blend);
            // Colour blends normally; the destination alpha (the screen-space reflection mask) is left alone.
            GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.Zero, BlendingFactorDest.One);
            GL.DepthMask(false);
            foreach (var obj in _transparent) DrawObject(obj, camera);
            GL.DepthMask(true);
            GL.Disable(EnableCap.Blend);
        }

        if (!debug) DrawParticles(scene, camera);
        }

        if (ClusterCuller.Current is { } culler)
        {
            (culler.Counting, culler.ConeCulling) = (false, false);
            culler.EndFrame();
            TrianglesDrawn += culler.Triangles;
        }
        TrianglesInSoftware = SoftwareRaster ? ClusterCuller.Current?.SoftwareTriangles ?? 0 : 0;

        if (View == DebugView.Probes) DrawSaailProbes(camera);
        if (View is DebugView.DistanceField or DebugView.LightingCache) DrawField(camera);
        if (View == DebugView.TriangleScene) DrawTriangleScene(camera);
        else FreeTriangleView();
        DrawHighlight(camera);
        DrawOverlay(camera);
        _detailShown = false;
        SetPolygonMode(false);

        // Resolve MSAA, then tone-map into the window's framebuffer.
        var resolved = _resolveBuffer ?? _sceneBuffer;
        if (_resolveBuffer != null) _sceneBuffer.BlitColorTo(_resolveBuffer);
        if (_detailMade && !debug && !lines) _detail!.Keep(resolved);

        Post.Raw = debug;
        Post.Quality = Quality;
        Post.ShadowTexture = shadows ? Shadow.DepthTexture : 0;
        Post.SunShadow = Shadow;
        Post.ProbeBox = _saailActive ? SaailReach(camera.Position) : _volume is { Ready: true } ? _volume.Reach : null;
        Post.HasProbeDetail = _detailMade;
        Post.ReflectionCasterTexture = !debug && Post.Get<SsrEffect>() is { Enabled: true } ? RenderReflectionCasters(camera) : 0;
        Post.Render(PostShader, resolved.ColorTexture, resolved.DepthTexture, camera, scene, _outputWidth, _outputHeight, OutputOffset,
            new Vector2i(_width, _height));
        camera.Jitter = Vector2.Zero;
        if (_scaling) _frameTimer!.End();
        if (_streaming) _streamer!.EndFrame();
        ClusterCuller.Current = null;
    }

    // ---- the depth prepass -----------------------------------------------------------------------

    private Shader? _layDepth;       // lit.vert, so that both passes place every vertex alike, with depth.frag
    private bool _layDepthBroken;
    private long _keepBytes;

    // A custom shader may move vertices and cut pixels in its own way: the prepass would have to run all of it
    private static bool HasLaidDepth(GameObject obj) => obj.Material.CustomShader.Length == 0;

    private bool WantsDepthPrepass(Camera camera, bool occlusion)
    {
        CutoutCover = 0f;
        if (DepthPrepass == DepthPrepassMode.Off || _layDepthBroken) return _autoPrepass = false;

        bool measure = DepthPrepass == DepthPrepassMode.Auto;
        var viewProjection = camera.ViewMatrix * camera.ProjectionMatrix;
        long clusters = 0, copies = 0;
        foreach (var obj in _opaque)
        {
            if (!HasLaidDepth(obj) || (occlusion && _occlusion.IsHidden(obj, camera.Position, camera.Near))) continue;
            if (measure) CutoutCover += obj.CutoutCover(viewProjection);
            if (!obj.ClustersOnGpu) continue;
            foreach (var part in obj.Model.Parts)
            {
                if (!obj.UsesGpuClusters(part.Mesh)) continue;
                clusters += part.Mesh.Clusters!.Clusters.Length;
                copies++;
            }
        }
        _autoPrepass = measure && CutoutCover >= DepthPrepassCover * (_autoPrepass ? 0.7f : 1f);
        if (measure && !_autoPrepass) return false;
        _keepBytes = copies == 0 ? 0 : ClusterCuller.Current!.KeepingBytes(clusters, copies);
        return copies == 0 || _keepBytes > 0;
    }

    private bool _autoPrepass;

    /// <summary>
    /// Draws the depth of the opaque objects. The lit pass must then make the same draws in the same order, as clusters are
    /// picked here for both. False, with nothing drawn, if the driver refuses the shader.
    /// </summary>
    private bool LayDepth(Scene scene, Camera camera, bool occlusion)
    {
        try
        {
            _layDepth ??= new Shader(Path.Combine(_shaderDirectory, "lit.vert"), Path.Combine(_shaderDirectory, "depth.frag"),
                "#define DEPTH_ONLY\n");
        }
        catch (InvalidOperationException e)
        {
            _layDepthBroken = true;
            Log.Warn($"Depth prepass off: {e.Message}");
            return false;
        }
        DepthPrepassUsed = true;
        _layDepth.Use();
        _layDepth.SetMatrix4("uView", camera.ViewMatrix);
        _layDepth.SetMatrix4("uProjection", camera.ProjectionMatrix);
        _layDepth.SetVector2("uScreenSize", new Vector2(_width, _height));
        _layDepth.SetFloat("uVertexSnap", VertexSnap(scene));
        _layDepth.SetInt("uDiffuseMap", 0);
        _layDepth.SetFloat("uMipBias", MipBias);
        ClusterCuller.Current?.BeginKeeping(_keepBytes);
        GL.ColorMask(false, false, false, false);
        foreach (var obj in _opaque)
        {
            if (!HasLaidDepth(obj) || (occlusion && _occlusion.IsHidden(obj, camera.Position, camera.Near))) continue;
            // Grouped as DrawOrBatch does, probes included
            if (Instancing && InstanceBatcher.CanBatch(obj) && _batcher.Add(obj, FindProbe(obj))) continue;
            obj.Draw(camera, _layDepth, false, inViewOnly: true, depthOnly: true);
            DrawCalls += obj.Model.Parts.Count;
        }
        DrawCalls += _batcher.Pending.Count;
        _batcher.DrawDepth(_layDepth, culling: true);
        GL.ColorMask(true, true, true, true);
        ClusterCuller.Current?.EndKeeping();
        Lit.Use();
        return true;
    }

    /// <summary>Draw only where the prepass left this very surface, or the usual way again.</summary>
    private void DrawWhereLaid(bool laid)
    {
        GL.DepthFunc(laid ? DepthFunction.Equal : DepthFunction.Less);
        GL.DepthMask(!laid);
        Lit.SetBool("uDepthLaid", laid);
    }

    private bool _streaming, _softwareReady;

    /// <summary>
    /// Draws the clusters the software rasterizer was given since the last time, then goes through the opaque objects with
    /// clusters once more, in the same order, to light what of them shows.
    /// </summary>
    private void ShadeSoftware(ClusterCuller culler, Scene scene, Camera camera, bool shadows)
    {
        if (!culler.BeginShading(camera.ViewMatrix, camera.ProjectionMatrix))
        {
            culler.EndShading();
            return;
        }
        var lit = _software!.Lit;
        lit.Use();
        if (!_softwareReady)
        {
            _softwareReady = true;
            SetFrameUniforms(scene, camera.ViewMatrix, camera.ProjectionMatrix, camera.Position, shadows, new Vector4(0f, 0f, 0f, 1f), lit);
            _software.SetFrame(camera);
        }
        foreach (var obj in _opaque)
        {
            if (!obj.HasGpuClusters || obj.Material.CustomShader.Length > 0) continue;
            if (OcclusionCulling && _occlusion.IsHidden(obj, camera.Position, camera.Near)) continue;
            if (Instancing && InstanceBatcher.CanBatch(obj) && _batcher.Add(obj, FindProbe(obj))) continue;
            ApplyProbe(lit, FindProbe(obj));
            obj.Draw(camera, lit, false, inViewOnly: true);
        }
        _batcher.Draw(lit, probe => ApplyProbe(lit, probe), out _);
        culler.EndShading();
        Lit.Use();
    }

    /// <summary>
    /// The second occlusion pass: with a pyramid of what was just drawn, the clusters left aside that do show.
    /// The opaque objects with clusters go through the same code again, which now draws nothing else.
    /// </summary>
    private void DrawRejectedClusters(ClusterCuller culler, Scene scene, Camera camera, bool shadows)
    {
        if (!culler.HasRejected)
        {
            culler.EndOcclusion();
            return;
        }
        var pyramid = _occlusion.Build(_sceneBuffer, camera);
        Lit.Use();
        culler.BeginLate(pyramid);
        var counted = (ObjectsDrawn, DrawCalls, ObjectsInstanced, TrianglesDrawn, SceneryTriangles);   // all counted the first time
        foreach (var obj in _opaque)
        {
            // Custom shaders were not tested; hidden objects are skipped as before, or the two passes would differ
            if (!obj.HasGpuClusters || obj.Material.CustomShader.Length > 0) continue;
            if (_occlusion.IsHidden(obj, camera.Position, camera.Near)) continue;
            DrawOrBatch(obj, camera);
        }
        DrawBatches();
        (ObjectsDrawn, DrawCalls, ObjectsInstanced, TrianglesDrawn, SceneryTriangles) = counted;
        if (culler.Software != null) ShadeSoftware(culler, scene, camera, shadows);
        culler.EndOcclusion();
    }

    /// <summary>Draws the depth of the visible objects that cast reflections; 0 when there are none.</summary>
    private int RenderReflectionCasters(Camera camera)
    {
        if (!_opaque.Exists(o => o.CastReflection)) return 0;
        _reflectionCasters ??= Framebuffer.CreateDepth(_width, _height);
        _reflectionCasters.Resize(_width, _height);
        _reflectionCasters.Bind();
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Less);
        GL.Clear(ClearBufferMask.DepthBufferBit);
        Depth.Use();
        Depth.SetMatrix4("uLightSpace", camera.ViewMatrix * camera.ProjectionMatrix);   // depth.vert's view-projection
        ClusterCuller.Current?.SetPass(camera.ViewMatrix * camera.ProjectionMatrix);
        foreach (var obj in _opaque)
        {
            if (!obj.CastReflection || (Instancing && _batcher.AddDepth(obj, culling: true))) continue;
            if (obj.CullFace) GL.Enable(EnableCap.CullFace);
            else GL.Disable(EnableCap.CullFace);
            obj.DrawDepth(Depth);
        }
        _batcher.DrawDepth(Depth, culling: true);
        return _reflectionCasters.DepthTexture;
    }

    private Shader Basic { get; }

    /// <summary>The basic view: every visible mesh once, in a flat colour of its own.</summary>
    private void DrawBasic(Camera camera)
    {
        Basic.Use();
        Basic.SetMatrix4("uLightSpace", camera.ViewMatrix * camera.ProjectionMatrix);   // depth.vert's view-projection
        int index = 0;
        foreach (var list in new[] { _opaque, _transparent })
        foreach (var obj in list)
        {
            index = obj.DrawBasic(Basic, index);
            ObjectsDrawn++;
            DrawCalls += obj.Model.Parts.Count;
        }
        Lit.Use();   // the selection outline and the overlays draw with the lit shader
    }

    // ---- water -----------------------------------------------------------------------------------

    /// <summary>
    /// Renders the opaque scene and the sky as seen in a mirror lying in the water plane: the view matrix is
    /// reflected (which flips triangle winding) and everything below the surface is clipped away.
    /// </summary>
    private void RenderReflection(Water water, Scene scene, Camera camera, bool shadows)
    {
        float scale = Math.Clamp(water.ReflectionScale, 0.25f, 1f);
        var target = water.GetReflectionBuffer((int)(_width * scale), (int)(_height * scale));
        RenderMirror(target, water.Level, scene, camera, shadows);
    }

    /// <summary>Renders the opaque scene and sky mirrored in the horizontal plane y = <paramref name="level"/> into <paramref name="target"/>.</summary>
    private void RenderMirror(Framebuffer target, float level, Scene scene, Camera camera, bool shadows)
    {
        var cloudLayer = scene.Skybox?.Physical?.Clouds;
        if (cloudLayer != null) cloudLayer.QualityScale = CloudQuality * 0.4f;
        _inMirror = true;
        var mirror = Matrix4.CreateTranslation(0f, -level, 0f) * Matrix4.CreateScale(1f, -1f, 1f) *
                     Matrix4.CreateTranslation(0f, level, 0f);
        var view = mirror * camera.ViewMatrix;
        var mirroredEye = new Vector3(camera.Position.X, 2f * level - camera.Position.Y, camera.Position.Z);

        var clear = MathUtil.ToLinear(ClearColor);
        target.Bind();
        GL.ClearColor(clear.X, clear.Y, clear.Z, 1f);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Less);
        GL.Disable(EnableCap.Blend);
        SetPolygonMode(false);

        GL.FrontFace(FrontFaceDirection.Cw); // mirroring flips the winding
        GL.Enable(EnableCap.ClipDistance0);

        Lit.Use();
        SetFrameUniforms(scene, view, camera.ProjectionMatrix, mirroredEye, shadows,
            new Vector4(0f, 1f, 0f, -(level - 0.03f)));
        // The mirror sees its own view: cull against it (objects hidden in the main view may well show here).
        var mirrorFrustum = new Frustum(view * camera.ProjectionMatrix);
        foreach (var list in new[] { _opaque, _offscreenOpaque })
            foreach (var obj in list)
            {
                var bounds = obj.Bounds;
                if (bounds.Max.Y <= level || (FrustumCulling && !mirrorFrustum.Intersects(bounds))) continue;
                if (!Instancing || !_batcher.Add(obj, null)) obj.Draw(camera, Lit);
            }
        _batcher.Draw(Lit, null, out _);

        GL.Disable(EnableCap.ClipDistance0);
        if (SkyboxEnabled && scene.Skybox != null)
        {
            var skyProgram = SkyProgram(scene, camera.Position);
            SetFogUniforms(skyProgram, scene);
            skyProgram.SetBool("uOcean", false);   // the mirrored sky is never seen below its horizon
            scene.Skybox.Draw(view, camera.ProjectionMatrix, camera.Position, skyProgram, scene.Sun);
        }
        GL.FrontFace(FrontFaceDirection.Ccw);
        _inMirror = false;
        if (cloudLayer != null) cloudLayer.QualityScale = CloudQuality;
    }

    /// <summary>Copies the scene so far (colour and depth) and draws every water surface over it.</summary>
    private void DrawWaters(Scene scene, Camera camera)
    {
        _refractionBuffer ??= Framebuffer.CreateColor(_width, _height, 0, true, DepthMode.Texture);
        _sceneBuffer.BlitColorTo(_refractionBuffer);
        _sceneBuffer.Bind(); // the blit leaves the default framebuffer bound

        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(TriangleFace.Back);
        SetPolygonMode(Wireframe);

        var shader = WaterShader;
        shader.Use();
        shader.SetMatrix4("uView", camera.ViewMatrix);
        shader.SetMatrix4("uProjection", camera.ProjectionMatrix);
        shader.SetVector3("uViewPos", camera.Position);
        shader.SetFloat("uNear", camera.Near);
        shader.SetFloat("uFar", camera.Far);

        var sun = scene.Sun;
        bool lit = sun is { IsEmitting: true };
        shader.SetVector3("uSunDir", lit ? sun!.DirectionToSun : Vector3.UnitY);
        shader.SetVector3("uSunColor", lit ? sun!.LightColor * scene.LightDim : Vector3.Zero);
        shader.SetVector3("uAmbient", MathUtil.ToLinear(scene.AmbientColor) * scene.AmbientIntensity * scene.AmbientDim);

        shader.SetInt("uReflection", 0);
        shader.SetInt("uSceneColor", 1);
        shader.SetInt("uSceneDepth", 2);
        shader.SetInt("uRippleMap", 3);
        _refractionBuffer.BindColorTexture(TextureUnit.Texture1);
        _refractionBuffer.BindDepthTexture(TextureUnit.Texture2);
        _rippleMap.Bind(TextureUnit.Texture3);
        SetIrradianceUniforms(shader);

        var frustum = new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
        foreach (var water in _activeWaters)
        {
            water.UpdateOcean();   // first: it binds textures and a program, which must not disturb the ones used below
            shader.Use();
            var ocean = water.Ocean!;

            // In the water, or half in it: both sides of the surface show
            bool around = water == scene.WaterAroundCamera;
            if (around) GL.Disable(EnableCap.CullFace);
            else GL.Enable(EnableCap.CullFace);
            shader.SetBool("uUnderside", around);

            bool reflect = water.ReflectionEnabled && water.ReflectionBuffer != null && !(around && scene.Submerged);
            shader.SetBool("uReflect", reflect);
            if (reflect) water.ReflectionBuffer!.BindColorTexture(TextureUnit.Texture0);

            shader.SetFloat("uTime", water.Time);
            GL.ActiveTexture(TextureUnit.Texture4);
            GL.BindTexture(TextureTarget.Texture2D, ocean.DisplacementTexture);
            GL.ActiveTexture(TextureUnit.Texture5);
            GL.BindTexture(TextureTarget.Texture2D, ocean.SlopeTexture);
            shader.SetInt("uOceanDisplacement", 4);
            shader.SetInt("uOceanSlope", 5);
            shader.SetFloat("uPatchSize", ocean.PatchSize);
            shader.SetFloat("uOceanTexel", ocean.PatchSize / ocean.Size);
            shader.SetFloat("uWaveHeight", MathF.Max(water.WaveHeight, 1e-4f));
            shader.SetFloat("uSmallWaves", water.SmallWaves);
            var splashes = water.Splashes;
            for (int i = 0; i < splashes.Length; i++) shader.SetVector4(SplashFields[i], splashes[i]);
            shader.SetFloat("uRain", scene.RainAmount);
            SetFogUniforms(shader, scene);

            shader.SetVector3("uShallowColor", MathUtil.ToLinear(water.ShallowColor));
            shader.SetVector3("uDeepColor", MathUtil.ToLinear(water.DeepColor));
            shader.SetVector3("uAbsorption", water.Absorption);
            shader.SetFloat("uDepthColorRate", water.DepthColorRate);
            shader.SetVector2("uWind", water.WindDirection);
            shader.SetFloat("uRippleStrength", water.RippleStrength);
            shader.SetFloat("uRippleScale", water.RippleScale);
            shader.SetFloat("uReflectionDistortion", water.ReflectionDistortion);
            shader.SetFloat("uRefractionStrength", water.RefractionStrength);
            shader.SetFloat("uFresnelF0", water.FresnelF0);
            shader.SetFloat("uSpecularStrength", water.SpecularStrength);
            shader.SetFloat("uShininess", MathF.Max(water.Shininess, 1f));
            shader.SetFloat("uSparkle", MathF.Max(water.Sparkle, 0f));
            shader.SetFloat("uCrestLight", MathF.Max(water.CrestLight, 0f));
            shader.SetFloat("uFoamAmount", water.FoamAmount);
            shader.SetFloat("uShoreFoam", water.ShoreFoamWidth);
            shader.SetFloat("uEdgeSoftness", water.EdgeSoftness);
            shader.SetFloat("uSurfHeight", MathF.Max(water.SurfHeight, 0f));
            shader.SetFloat("uSurfPeriod", MathF.Max(water.SurfPeriod, 0.5f));
            shader.SetFloat("uSurfDepth", MathF.Max(water.SurfDepth, 0.1f));
            shader.SetFloat("uSwashHeight", MathF.Max(water.SwashHeight, 0f));
            // Quadtree tiles: small near the camera, doubling in size with distance; off-screen ones are skipped. Each
            // tile morphs into the grid of the next larger one before that one takes over.
            water.SelectNodes(camera.Position, camera.Far, FrustumCulling ? frustum : null);
            var cover = water.Coverage;
            shader.SetVector4("uWaterRect", new Vector4((cover.X + cover.Z) * 0.5f, (cover.Y + cover.W) * 0.5f,
                (cover.Z - cover.X) * 0.5f, (cover.W - cover.Y) * 0.5f));
            shader.SetFloat("uEdgeFade", water.ReachHorizon ? MathF.Max(camera.Far * 0.25f, 1f) : MathF.Max(water.EdgeFade, 0f));
            shader.SetFloat("uGridCells", water.GridCells);
            foreach (var node in water.Nodes)
            {
                shader.SetMatrix4("uModel", water.NodeMatrix(node));
                shader.SetVector2("uCellSize", new Vector2(node.Size / water.GridCells));
                shader.SetVector2("uMorph", water.MorphRange(node));
                water.Grid.Draw();
                SceneryTriangles += water.Grid.TriangleCount(0);
                DrawCalls++;
            }
        }
        GL.Enable(EnableCap.CullFace);
        SetPolygonMode(Wireframe);
        Lit.Use(); // later passes (transparent objects, highlight) set uniforms on and draw with the lit shader
    }

    /// <summary>Copies the scene so far and draws the water that flows (<see cref="FluidVolume"/>) over it.</summary>
    private void DrawFluids(Scene scene, Camera camera, bool shadows)
    {
        _fluids.Keep(scene.Fluids);
        Frustum? frustum = FrustumCulling ? new Frustum(camera.ViewMatrix * camera.ProjectionMatrix) : null;
        _activeFluids.Clear();
        foreach (var fluid in scene.Fluids)
            if (FluidRenderer.Visible(fluid, frustum)) _activeFluids.Add(fluid);
        if (_activeFluids.Count == 0) return;

        _refractionBuffer ??= Framebuffer.CreateColor(_width, _height, 0, true, DepthMode.Texture);
        _sceneBuffer.BlitColorTo(_refractionBuffer);
        _sceneBuffer.Bind(); // the blit leaves the default framebuffer bound

        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.CullFace);   // a waterfall shows from both sides; the shader leaves out surfaces seen from below
        SetPolygonMode(Wireframe);

        var shader = _fluids.Shader;
        shader.Use();
        SetFrameUniforms(scene, camera.ViewMatrix, camera.ProjectionMatrix, camera.Position, shadows, new Vector4(0f, 0f, 0f, 1f), shader);
        foreach (var fluid in _activeFluids)
        {
            var size = new Vector3(fluid.CellsX, 0f, fluid.CellsZ) * fluid.CellSize;
            ApplyProbe(shader, FindProbe(new Aabb(fluid.Corner, fluid.Corner + size)));
            DrawCalls += _fluids.Draw(fluid, _refractionBuffer, _rippleMap, scene.WeatherTime, camera, frustum);
        }
        GL.Enable(EnableCap.CullFace);
        Lit.Use(); // later passes set uniforms on and draw with the lit shader
    }

    private readonly List<GameObject> _benders = new();

    /// <summary>Draws the grass with the same sun, shadows, ambient light and fog as everything else.</summary>
    private void DrawGrass(GrassLayer grass, Scene scene, Camera camera, bool shadows)
    {
        var shader = GrassShader;
        shader.Use();
        SetFrameUniforms(scene, camera.ViewMatrix, camera.ProjectionMatrix, camera.Position, shadows, new Vector4(0f, 0f, 0f, 1f), shader);
        shader.SetFloat("uGrassHeight", grass.Height);
        shader.SetFloat("uGrassWidth", grass.Width);
        var own = grass.WindDirection.LengthSquared > 1e-6f ? grass.WindDirection.Normalized() : Vector2.UnitX;
        shader.SetVector2("uWind", grass.UseSceneWind ? scene.Wind.Heading * scene.Wind.Strength : own * grass.WindStrength);
        shader.SetFloat("uWindSpeed", grass.UseSceneWind ? scene.Wind.Speed : grass.WindSpeed);
        shader.SetFloat("uMaxDistance", grass.MaxDistance);
        shader.SetFloat("uFlowers", Math.Clamp(grass.Flowers, 0f, 1f));
        shader.SetVector3("uGrassBase", MathUtil.ToLinear(grass.BaseColor));
        shader.SetVector3("uGrassTip", MathUtil.ToLinear(grass.TipColor));

        // The player (and up to three more things tagged "Player") push the blades aside.
        _benders.Clear();
        if (grass.PlayerBendRadius > 0f)
            foreach (var obj in scene.Traverse())
                if (_benders.Count < 4 && obj.Enabled && string.Equals(obj.Tag, "Player", StringComparison.OrdinalIgnoreCase))
                    _benders.Add(obj);
        for (int i = 0; i < 4; i++)
        {
            var b = i < _benders.Count ? _benders[i] : null;
            float radius = b == null ? 0f : grass.PlayerBendRadius;
            var position = b == null ? Vector3.Zero : new Vector3(b.WorldPosition.X, b.Bounds.Min.Y, b.WorldPosition.Z);
            shader.SetVector4(BenderFields[i], new Vector4(position, radius));
        }

        GL.Disable(EnableCap.CullFace);   // blades are seen from both sides
        DrawCalls += grass.Draw(new Frustum(camera.ViewMatrix * camera.ProjectionMatrix), camera.Position);
        SceneryTriangles += grass.TrianglesDrawn;
        Lit.Use();
    }

    private static readonly string[] BenderFields = { "uBenders[0]", "uBenders[1]", "uBenders[2]", "uBenders[3]" };

    /// <summary>
    /// With a sea that reaches the horizon (and the camera above it), the sky draws distant sea below the horizon:
    /// the deep colour, turning into a mirror of the sky at grazing angles. It meets the water geometry where that fades
    /// out, so there is no grey band between the sea and the sky.
    /// </summary>
    private static void SetSeaUniforms(Scene scene, Camera camera, Shader sky)
    {
        var sea = scene.Waters.FirstOrDefault(w => w.Enabled && w.ReachHorizon && camera.Position.Y > w.Level);
        sky.SetBool("uOcean", sea != null);
        if (sea == null) return;
        var ambient = MathUtil.ToLinear(scene.AmbientColor) * scene.AmbientIntensity * scene.AmbientDim;
        var sunLight = scene.Sun is { IsEmitting: true } sun ? sun.LightColor * scene.LightDim * MathF.Max(sun.DirectionToSun.Y, 0f) * 0.35f : Vector3.Zero;
        sky.SetVector3("uOceanColor", MathUtil.ToLinear(sea.DeepColor) * (ambient + sunLight));
        sky.SetFloat("uOceanF0", sea.FresnelF0);
    }

    private float MipBias => _width < _outputWidth ? MathF.Log2((float)_width / _outputWidth) : 0f;

    private static void SetPolygonMode(bool wireframe) =>
        GL.PolygonMode(TriangleFace.FrontAndBack, wireframe ? PolygonMode.Line : PolygonMode.Fill);

    private void RenderShadowPass(Sun sun, Camera camera)
    {
        // After frames without shadows, the tiles hold another time's
        if (_frame != _lastShadowFrame + 1) Shadow.Invalidate();
        _lastShadowFrame = _frame;
        Shadow.Begin(sun, camera);
        GL.Disable(EnableCap.CullFace); // keeps thin geometry (planes) casting shadows
        SetPolygonMode(false);

        Depth.Use();
        _shadowCasters.Clear();
        SmlsCache.Collect(_visible, _cascadeCasters);
        for (int cascade = 0; cascade < ShadowMap.Cascades; cascade++)
        {
            var tile = new SmlsTile(cascade % 2 * Shadow.TileSize, cascade / 2 * Shadow.TileSize, Shadow.TileSize);
            // A far cascade out of its turn is kept while what is inside it stays as it was drawn (renders and
            // screenshots draw them all)
            bool redraw = !StaggeredShadows || FillGeometry || ShadowMap.IsDue(cascade, _frame) || Shadow.IsStale(cascade) ||
                          SmlsCache.Signature(Shadow.Matrix(cascade), tile, _cascadeCasters, _cascadeInside) != _cascadeDrawn[cascade];
            if (!redraw)
            {
                _shadowCasters.UnionWith(_cascadeInside);
                continue;
            }

            Shadow.Redraw(cascade);
            ShadowCascadesDrawn++;
            var matrix = Shadow.Matrix(cascade);
            // Casters outside this cascade's box cannot cast into it: skip them (objects off screen still can).
            _cascadeDrawn[cascade] = SmlsCache.Signature(matrix, tile, _cascadeCasters, _cascadeInside);
            Depth.SetMatrix4("uLightSpace", matrix);
            ClusterCuller.Current?.SetPass(matrix);
            foreach (var obj in FrustumCulling ? _cascadeInside : _visible)
            {
                if (!obj.CastShadow || !obj.Visible) continue;
                _shadowCasters.Add(obj);
                if (!Instancing || !_batcher.AddDepth(obj, culling: false)) obj.DrawShadow(Depth);
            }
            _batcher.DrawDepth(Depth, culling: false);   // this tile's batches, before the next tile is selected
        }

        // Skipped = in no cascade at all
        ShadowCastersCulled = 0;
        foreach (var obj in _visible)
            if (obj.CastShadow && obj.Visible && !_shadowCasters.Contains(obj)) ShadowCastersCulled++;
    }

    private readonly HashSet<GameObject> _shadowCasters = new();
    private readonly List<SmlsCache.Caster> _cascadeCasters = new();
    private readonly List<GameObject> _cascadeInside = new();
    private readonly ulong[] _cascadeDrawn = new ulong[ShadowMap.Cascades];
    private long _frame, _lastShadowFrame;

    /// <summary>
    /// Draw the two far sun cascades every 2nd and 4th frame only, unless the sun, the view or something inside them
    /// moves. When false, all four are drawn every frame.
    /// </summary>
    public bool StaggeredShadows { get; set; } = true;

    /// <summary>Sun cascades drawn this frame (of four).</summary>
    public int ShadowCascadesDrawn { get; private set; }

    // ---- reflection probes ------------------------------------------------------------------------

    /// <summary>Takes the pictures that are due (at most one probe per frame, so a scene full of probes does not stall).</summary>
    private void UpdateProbes(Scene scene, Camera camera, bool shadows)
    {
        if (scene.ReflectionProbes.Count == 0) return;
        long now = Environment.TickCount64;
        foreach (var probe in scene.ReflectionProbes)
        {
            if (!probe.Enabled) continue;
            bool moved = probe.Maps != null && probe.CapturedAt != probe.Position;
            bool resized = probe.Maps != null && probe.Maps.Resolution != Math.Clamp(probe.Resolution, 32, 1024);
            bool due = probe.Maps == null || probe.Dirty || moved || resized ||
                       (probe.Realtime && now - probe.CapturedTick >= probe.Interval * 1000f);
            if (!due) continue;

            CaptureProbe(probe, scene, camera, shadows);
            return;
        }
    }

    /// <summary>Renders the scene from the probe in the six directions, then blurs the result into the roughness chain.</summary>
    private void CaptureProbe(ReflectionProbe probe, Scene scene, Camera camera, bool shadows)
    {
        int resolution = Math.Clamp(probe.Resolution, 32, 1024);
        if (probe.Maps == null || probe.Maps.Resolution != resolution)
        {
            probe.Maps?.Dispose();
            probe.Maps = new ProbeMaps(resolution);
        }
        var maps = probe.Maps;

        RenderSurroundings(maps, probe.Position, scene, camera, shadows);

        maps.FinishCapture();
        if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();
        maps.Filter(_probeFilter, _emptyVertexArray);

        probe.Dirty = false;
        probe.CapturedAt = probe.Position;
        probe.CapturedTick = Environment.TickCount64;
        ObjectsDrawn = 0;
        DrawCalls = 0;
        ObjectsInstanced = 0;
    }

    private const float CaptureNear = 0.1f;

    /// <summary>
    /// In a 32 px probe picture, an object this much smaller than it is far (its radius over the distance) covers about a
    /// pixel at most: not worth drawing. What glows is kept, being a light source.
    /// </summary>
    private const float SmallInProbe = 0.04f;

    internal static bool TooSmallForProbe(GameObject obj, Vector3 probe)
    {
        var sphere = obj.BoundingSphere;
        if (sphere.Radius >= SmallInProbe * (sphere.Center - probe).Length) return false;
        foreach (var part in obj.Model.Parts)
            if (obj.Surface(part.Material).Emissive.LengthSquared > 0f) return false;
        return true;
    }

    /// <summary>Renders what is around <paramref name="position"/> into the six faces of <paramref name="target"/>, or the sky alone into one of them.</summary>
    private void RenderSurroundings(ProbeMaps target, Vector3 position, Scene scene, Camera camera, bool shadows, float near = CaptureNear, int? skyFace = null)
    {
        _capturingProbe = true;
        _inMirror = true;   // the clouds' shadows are too costly for a small picture
        var projection = Matrix4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1f, near, camera.Far);
        var clear = MathUtil.ToLinear(ClearColor);
        var clearColor = new Vector4(clear.X, clear.Y, clear.Z, 1f);

        for (int face = skyFace ?? 0; face <= (skyFace ?? 5); face++)
        {
            target.BeginFace(face, clearColor);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Less);
            GL.Disable(EnableCap.Blend);
            SetPolygonMode(false);

            var view = ProbeMaps.FaceView(face, position);
            Lit.Use();
            SetFrameUniforms(scene, view, projection, position, shadows, new Vector4(0f, 0f, 0f, 1f));
            var frustum = new Frustum(view * projection);
            foreach (var obj in _visible)
            {
                if (skyFace != null) break;
                if (!obj.Visible || obj.Overlay || obj.EditorOnly || obj.IsTransparent) continue;
                if (FrustumCulling && !frustum.Intersects(obj.Bounds)) continue;
                if (_capturingIrradiance && TooSmallForProbe(obj, position)) continue;
                DrawOrBatch(obj, camera);
            }
            DrawBatches();

            if (SkyboxEnabled && scene.Skybox != null)
            {
                var skyProgram = SkyProgram(scene, position);
                SetFogUniforms(skyProgram, scene);
                skyProgram.SetBool("uOcean", false);
                scene.Skybox.Draw(view, projection, position, skyProgram, scene.Sun);
                Lit.Use();
            }
        }

        _capturingProbe = false;
        _inMirror = false;
    }

    // ---- irradiance volume ------------------------------------------------------------------------

    /// <summary>One volume serves a frame: the one around the camera, else the closest.</summary>
    private static IrradianceVolume? SelectVolume(Scene scene, Vector3 eye)
    {
        IrradianceVolume? best = null;
        float bestDistance = float.MaxValue;
        foreach (var volume in scene.IrradianceVolumes)
        {
            if (!volume.Enabled) continue;
            volume.GetBox(out var min, out var max);
            float distance = (eye - Vector3.ComponentMin(Vector3.ComponentMax(eye, min), max)).LengthSquared;
            if (distance < bestDistance)
            {
                best = volume;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>Redoes the next few probes of this frame's volume.</summary>
    private void UpdateIrradiance(Scene scene, Camera camera, bool shadows)
    {
        if (_volume is not { } volume || View == DebugView.Basic) return;
        var counts = volume.ProbeCounts;
        var layout = (volume.Position, volume.Size, counts);
        if (volume.Maps == null || volume.Layout != layout)
        {
            if (volume.Maps == null || volume.Maps.Counts != counts)
            {
                volume.Maps?.Dispose();
                volume.Maps = new IrradianceMaps(counts);
            }
            volume.Layout = layout;
            volume.Shifts = new (int?, Vector3?)[counts.X * counts.Y * counts.Z];
            volume.Next = 0;
            volume.Ready = false;
        }

        volume.GetBox(out var min, out var max);
        var eye = camera.Position;
        float away = (eye - Vector3.ComponentMin(Vector3.ComponentMax(eye, min), max)).Length;
        int budget = volume.TakeBudget(IrradianceSignature.Of(scene, _visible, volume, shadows), away);
        if (budget == 0) return;

        _irradianceCapture ??= new ProbeMaps(32, readableDepth: true);
        if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();

        int total = counts.X * counts.Y * counts.Z;
        var cell = (max - min) / new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1);
        ProbePlacement? placement = null;
        for (int i = 0; i < budget; i++)
        {
            int index = volume.Next % total;
            int x = index % counts.X, y = index / counts.X % counts.Y, z = index / (counts.X * counts.Y);
            var point = volume.ProbePosition(x, y, z);
            var (placedFor, shift) = volume.Shifts[index];
            bool moved = false;
            placement ??= new ProbePlacement(volume, _visible, scene.Terrains);
            int around = placement.HashAround(point, cell);
            if (placedFor != around)   // a wall may have come or gone
            {
                var found = placement.Find(point, cell, volume.Position);
                moved = placedFor == null || found != shift;
                shift = found;
                volume.Shifts[index] = (around, shift);
            }
            if (shift is { } offset)
            {
                // Once the grid is in use, these pictures are lit by it too: every round adds one more bounce of light.
                _capturingIrradiance = true;
                RenderSurroundings(_irradianceCapture, point + offset, scene, camera, shadows, ProbePlacement.CaptureNear);
                _capturingIrradiance = false;
                _irradianceCapture.FinishCapture();
                volume.Maps.Project(_irradianceProject, _irradianceDistance, _irradianceCapture, ProbePlacement.CaptureNear, camera.Far,
                    cell.Length * 1.5f, _emptyVertexArray, x, y, z,
                    volume.Ready && !moved ? Math.Clamp(volume.Smoothing, 0f, 0.95f) : 0f);   // moved: the old light is another place's
            }
            if (moved) volume.Maps.SetShift(x, y, z, shift);
            volume.Next = (index + 1) % total;
            if (volume.Next == 0) volume.Ready = true;
        }
        ObjectsDrawn = 0;
        DrawCalls = 0;
        ObjectsInstanced = 0;
    }

    private void SetIrradianceUniforms(Shader shader)
    {
        shader.SetInt("uIrradiance", _irradianceUnit);   // always: a 3D sampler must not share a unit with a 2D one
        var volume = _volume is { Ready: true, Maps: not null } ready ? ready : null;
        shader.SetBool("uGi", _saailActive || volume != null);
        if (_saailActive)
        {
            SetSaailUniforms(shader);
            return;
        }
        if (volume == null) return;

        var (center, half, cell) = volume.Reach;   // it fades out over one cell
        shader.SetInt("uGiLevels", 1);
        shader.SetVector3("uGiCounts", volume.Maps!.Counts);
        shader.SetVector3("uGiCenter", center);
        SetGridUniforms(shader, 0, center - half, cell, wrap: Vector3.Zero, half, fade: cell);
        shader.SetFloat("uGiIntensity", volume.IntensityFor(_capturingProbe));
        shader.SetBool("uGiDark", false);
        BindProbes(volume.Maps);
    }

    private static void SetGridUniforms(Shader shader, int level, Vector3 min, Vector3 cell, Vector3 wrap, Vector3 half, Vector3 fade)
    {
        var names = GridFields[level];
        shader.SetVector3(names.Min, min);
        shader.SetVector3(names.Cell, cell);
        shader.SetVector3(names.Wrap, wrap);
        shader.SetVector3(names.Half, half);
        shader.SetVector3(names.Fade, fade);
    }

    private static readonly (string Min, string Cell, string Wrap, string Half, string Fade)[] GridFields =
        Enumerable.Range(0, SaailGrids.Levels).Select(i => ($"uGiMin[{i}]", $"uGiCell[{i}]", $"uGiWrap[{i}]", $"uGiHalf[{i}]", $"uGiFade[{i}]")).ToArray();

    private void BindProbes(IrradianceMaps maps)
    {
        GL.ActiveTexture(TextureUnit.Texture0 + _irradianceUnit);
        GL.BindTexture(TextureTarget.Texture3D, maps.Texture);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>The probe that serves this object (the closest one whose range reaches it), or null.</summary>
    private ReflectionProbe? FindProbe(GameObject obj) => _frameScene is { ReflectionProbes.Count: > 0 } ? FindProbe(obj.Bounds) : null;

    private ReflectionProbe? FindProbe(Aabb bounds)
    {
        ReflectionProbe? best = null;
        float bestDistance = float.MaxValue;
        if (!_capturingProbe && _frameScene is { ReflectionProbes.Count: > 0 } scene)
        {
            foreach (var probe in scene.ReflectionProbes)
            {
                if (!probe.Enabled || probe.Maps == null || probe.CapturedAt.X != probe.CapturedAt.X) continue;
                // distance from the probe to the closest point of the object's box (a big floor counts as near)
                var closest = Vector3.ComponentMin(Vector3.ComponentMax(probe.Position, bounds.Min), bounds.Max);
                float distance = (closest - probe.Position).Length;
                if (distance < probe.Radius && distance < bestDistance)
                {
                    best = probe;
                    bestDistance = distance;
                }
            }
        }
        return best;
    }

    private static void ApplyProbe(Shader shader, ReflectionProbe? best)
    {
        shader.SetBool("uHasProbe", best != null);
        if (best == null) return;

        best.GetBox(out var boxMin, out var boxMax);
        shader.SetVector3("uProbeCenter", best.Position);
        shader.SetFloat("uProbeRadius", MathF.Max(best.Radius, 0.01f));
        shader.SetBool("uProbeBox", best.BoxProjection);
        shader.SetVector3("uProbeBoxMin", boxMin);
        shader.SetVector3("uProbeBoxMax", boxMax);
        shader.SetFloat("uProbeIntensity", best.Intensity);
        shader.SetFloat("uProbeLevels", best.Maps!.Levels - 1);
        shader.SetFloat("uProbeDiffuse", Math.Clamp(best.DiffuseInfluence, 0f, 1f));
        GL.ActiveTexture(TextureUnit.Texture12);
        GL.BindTexture(TextureTarget.TextureCubeMap, best.Maps.Filtered);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private void CollectPuddles(Camera camera)
    {
        _puddles.Clear();
        foreach (var obj in _visible)
            if (obj.Visible && obj.GetScript<Scripting.Puddle>() is { Enabled: true } puddle)
                _puddles.Add(((obj.Bounds.Center - camera.Position).LengthSquared, obj, puddle));
        if (_puddles.Count > MaxPuddles) _puddles.Sort((a, b) => a.distance.CompareTo(b.distance));
    }

    private void SetPuddleUniforms(Shader shader)
    {
        int count = Math.Min(_puddles.Count, MaxPuddles);
        shader.SetInt("uPlacedCount", count);
        for (int i = 0; i < count; i++)
        {
            var (_, obj, puddle) = _puddles[i];
            var world = obj.Transform.WorldMatrix;
            var bounds = obj.Bounds;
            var scale = world.ExtractScale();
            var half = obj.Model.Bounds.Extents;
            var side = new Vector2(world.M11, world.M13);   // where the local X axis points on the ground
            side = side.LengthSquared > 1e-8f ? Vector2.Normalize(side) : Vector2.UnitX;
            shader.SetVector4($"uPlacedCenter[{i}]", new Vector4(bounds.Center, bounds.Size.Y * 0.5f + MathF.Max(puddle.Reach, 0f)));
            shader.SetVector4($"uPlacedShape[{i}]", new Vector4(
                MathF.Max(half.X * scale.X, 0.01f), MathF.Max(half.Z * scale.Z, 0.01f), side.X, side.Y));
            shader.SetVector4($"uPlacedLook[{i}]", new Vector4(
                MathUtil.Clamp(puddle.Reflection, 0f, 1f), MathUtil.Clamp(puddle.Irregularity, 0f, 1f), 0f, 0f));
        }
    }

    /// <summary>
    /// Picks this frame's decals (the closest <see cref="MaxDecals"/>, then lowest <see cref="Scripting.Decal.Order"/>
    /// first so higher orders land on top), makes sure their images are in the texture array, fills the uniform buffer,
    /// and gives every object the mask of the decals whose box touches it.
    /// </summary>
    private void CollectDecals(Camera camera)
    {
        _decals.Clear();
        var frustum = new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
        foreach (var obj in _visible)
            if (obj.Visible && obj.GetScript<Scripting.Decal>() is { Enabled: true } decal && decal.Fade > 0f &&
                (!FrustumCulling || frustum.Intersects(obj.Bounds)))   // one out of view must not take the place of one in it
                _decals.Add(((obj.Bounds.Center - camera.Position).LengthSquared, obj, decal));

        if (_decals.Count == 0)
        {
            _decalCount = 0;
            if (_hadDecals) foreach (var obj in _visible) obj.DecalMask = default;
            _hadDecals = false;
            return;
        }

        if (_decals.Count > MaxDecals)
        {
            _decals.Sort((a, b) => a.distance.CompareTo(b.distance));
            _decals.RemoveRange(MaxDecals, _decals.Count - MaxDecals);
        }
        _decals.Sort((a, b) => a.decal.Order != b.decal.Order ? a.decal.Order.CompareTo(b.decal.Order) : b.distance.CompareTo(a.distance));

        _decalTextures.Begin();
        foreach (var (_, _, decal) in _decals)
        {
            _decalTextures.Want(decal.Texture, normal: false);
            _decalTextures.Want(decal.NormalMap, normal: true);
        }
        _decalTextures.Update();

        int count = 0;
        foreach (var (_, obj, decal) in _decals)
        {
            // World -> box: the object's box (its model's bounds) becomes -0.5..0.5 on every axis
            var modelBounds = obj.Model.Bounds;
            var size = Vector3.ComponentMax(modelBounds.Size, new Vector3(1e-4f));
            var box = Matrix4.CreateScale(size) * Matrix4.CreateTranslation(modelBounds.Center) * obj.Transform.WorldMatrix;
            if (MathF.Abs(box.Determinant) < 1e-12f) continue;   // squashed flat: nothing to project
            var toBox = box.Inverted();

            float fade = decal.Fade;
            var color = MathUtil.ToLinear(decal.Color);
            float cosLimit = MathF.Cos(Math.Clamp(decal.AngleLimit, 0f, 180f) * MathUtil.Deg2Rad);
            int o = count * DecalFloats;
            Put(o, toBox.Column0);
            Put(o + 4, toBox.Column1);
            Put(o + 8, toBox.Column2);
            Put(o + 12, new Vector4(color, Math.Clamp(decal.Opacity, 0f, 1f) * fade));
            Put(o + 16, new Vector4(_decalTextures.Layer(decal.Texture, false), _decalTextures.Layer(decal.NormalMap, true),
                MathF.Max(decal.NormalStrength, 0f) * fade, cosLimit));
            Put(o + 20, new Vector4(Math.Clamp(decal.Roughness, 0f, 1f), Math.Clamp(decal.Metallic, 0f, 1f),
                Math.Clamp(decal.MaterialStrength, 0f, 1f) * fade, MathF.Max(decal.Glow, 0f)));
            _decalBounds[count++] = obj.Bounds;
        }
        _decalCount = count;
        _hadDecals = true;

        GL.BindBuffer(BufferTarget.UniformBuffer, _decalBuffer);
        GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, Math.Max(count, 1) * DecalFloats * sizeof(float), _decalData);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);

        // Which decals touch which object: the lit shader then only tries those (most objects try none)
        foreach (var obj in _visible)
        {
            var mask = default(Vector2i);
            if (obj.ReceiveDecals && !obj.Overlay && !obj.EditorOnly && !obj.IsPuddle)
            {
                var bounds = obj.Bounds;
                for (int i = 0; i < count; i++)
                    if (bounds.Intersects(_decalBounds[i]))
                    {
                        if (i < 32) mask.X |= 1 << i;
                        else mask.Y |= 1 << (i - 32);
                    }
            }
            obj.DecalMask = mask;
        }

        void Put(int at, Vector4 v)
        {
            _decalData[at] = v.X;
            _decalData[at + 1] = v.Y;
            _decalData[at + 2] = v.Z;
            _decalData[at + 3] = v.W;
        }
    }

    /// <summary>Points a lit program at the decal buffer and images.</summary>
    private void SetDecalUniforms(Shader shader)
    {
        if (_decalBlockBound.Add(shader.Handle))
        {
            int index = GL.GetUniformBlockIndex(shader.Handle, "DecalBlock");
            if (index >= 0) GL.UniformBlockBinding(shader.Handle, index, DecalBlockBinding);
            LightBuffer.BindBlock(shader);
        }
        shader.SetInt("uDecalMaps", _decalUnit);
        GL.BindBufferBase(BufferRangeTarget.UniformBuffer, DecalBlockBinding, _decalBuffer);
        GL.ActiveTexture(TextureUnit.Texture0 + _decalUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, _decalTextures.Handle);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private void Classify(Scene scene, Camera camera)
    {
        _opaque.Clear();
        _transparent.Clear();
        _overlay.Clear();
        _offscreenOpaque.Clear();
        _sortBuffer.Clear();
        ObjectsCulled = 0;

        var frustum = new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
        var eye = camera.Position;
        foreach (var obj in _visible)
        {
            if (!obj.Visible) continue;
            obj.LodError = 0f;
            obj.ClearCuts();
            if (obj.Overlay)
            {
                _overlay.Add(obj);
                continue;
            }

            if (_streaming && !obj.IsTransparent)
                foreach (var part in obj.Model.Parts)
                    if (part.Mesh.Clusters != null) _streamer!.For(part.Mesh);

            var bounds = obj.Bounds;
            // Off screen objects too: they still cast shadows and show in reflections
            if (LevelOfDetail)
            {
                obj.LodError = LodErrorFor(obj, bounds, camera);
                // Transparent meshes keep the CPU: their triangles must be drawn in the same order every frame
                if (ClusterCuller.Current != null && !obj.IsTransparent) (obj.ClustersOnGpu, obj.PreferClusters) = (true, SoftwareRaster && _software is { Broken: false });
                else obj.SelectClusters(camera.Position, ClusterError(camera), FrustumCulling ? frustum : null,
                    Cones(scene));
            }
            if (FrustumCulling && !frustum.Intersects(bounds))
            {
                ObjectsCulled++;
                // Off screen, but it may still show in a reflection: mirrors cull against their own view.
                if (!obj.IsTransparent) _offscreenOpaque.Add(obj);
                continue;
            }

            if (obj.IsTransparent) _transparent.Add(obj);
            else _sortBuffer.Add(((bounds.Center - eye).LengthSquared, obj));
        }

        // Opaque: near to far.
        _sortBuffer.Sort((a, b) => a.distance.CompareTo(b.distance));
        foreach (var (_, obj) in _sortBuffer) _opaque.Add(obj);

        // Transparent: back to front, farthest first.
        _transparent.Sort((a, b) =>
            (b.Bounds.Center - eye).LengthSquared.CompareTo((a.Bounds.Center - eye).LengthSquared));
    }

    /// <summary>
    /// The error a cluster may show per unit of distance. An angle: the same in the mesh's units as in the world's,
    /// whatever the object's scale.
    /// </summary>
    private float ClusterError(Camera camera) => LodPixelError * 2f / (camera.ProjectionMatrix.M22 * _outputHeight);

    /// <summary><see cref="LodPixelError"/> pixels at the nearest point of the object, in its model's units.</summary>
    private float LodErrorFor(GameObject obj, in Aabb bounds, Camera camera)
    {
        float distance = (Vector3.ComponentMax(bounds.Min, Vector3.ComponentMin(camera.Position, bounds.Max)) - camera.Position).Length;
        var scale = obj.Transform.WorldMatrix.ExtractScale();
        float largest = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        float pixel = 2f * distance / (camera.ProjectionMatrix.M22 * _outputHeight);   // one pixel's size out there
        return largest > 0f ? LodPixelError * pixel / largest : 0f;
    }

    private void CountTriangles(GameObject obj)
    {
        var parts = obj.Model.Parts;
        for (int i = 0; i < parts.Count; i++)
            if (!obj.UsesGpuClusters(parts[i].Mesh))   // the GPU counts those itself
                TrianglesDrawn += obj.Cut(i)?.InView.Triangles ?? parts[i].Mesh.TriangleCount(parts[i].Mesh.LodFor(obj.LodError));
    }

    private void DrawObject(GameObject obj, Camera camera)
    {
        CountTriangles(obj);
        if (ClusterCuller.Current is { } culler) culler.Untested = obj.Material.CustomShader.Length > 0;
        // Objects with a custom shader (a .shader file) are drawn with their own program built from lit.frag
        var custom = Custom.Get(obj.Material.CustomShader);
        if (custom?.Program is { } program && _frameScene != null)
        {
            if (_frameCustom.Add(program))
                SetFrameUniforms(_frameScene, _frameView, _frameProjection, _frameViewPos, _frameShadows, _frameClip, program);
            program.Use();
            int textureUnit = FirstShaderTextureUnit;
            foreach (var param in custom.Params)
            {
                if (param.Kind is ShaderParamKind.Texture or ShaderParamKind.Lut)
                {
                    if (textureUnit > LastShaderTextureUnit) continue;   // the units above belong to the engine
                    string path = obj.Material.ShaderTextures.TryGetValue(param.Name, out var own) ? own : param.DefaultTexture;
                    ShaderImage(param.Kind, path).Bind(TextureUnit.Texture0 + textureUnit);
                    program.SetInt(param.Name, textureUnit++);
                    continue;
                }
                var value = obj.Material.ShaderParams.TryGetValue(param.Name, out var set) ? set : param.Default;
                switch (param.Kind)
                {
                    case ShaderParamKind.Float: program.SetFloat(param.Name, value.X); break;
                    case ShaderParamKind.Bool: program.SetBool(param.Name, value.X > 0.5f); break;
                    case ShaderParamKind.Vec2: program.SetVector2(param.Name, new Vector2(value.X, value.Y)); break;
                    case ShaderParamKind.Color: program.SetVector3(param.Name, MathUtil.ToLinear(new Color4(value.X, value.Y, value.Z, 1f))); break;
                    default: program.SetVector3(param.Name, new Vector3(value.X, value.Y, value.Z)); break;
                }
            }
            ApplyProbe(program, FindProbe(obj));
            obj.Draw(camera, program, Wireframe, inViewOnly: !_capturingProbe, doubleSided: _capturingIrradiance);
            Lit.Use();
            ObjectsDrawn++;
            DrawCalls += obj.Model.Parts.Count;
            if (ClusterCuller.Current is { } done) done.Untested = false;
            return;
        }

        if (obj.PaintedBy is { HasTextures: true } terrain && _frameScene != null)
        {
            DrawPaintedTerrain(obj, terrain, camera);
            return;
        }

        ApplyProbe(Lit, FindProbe(obj));
        obj.Draw(camera, Lit, Wireframe, inViewOnly: !_capturingProbe, doubleSided: _capturingIrradiance);   // a probe looks all around
        if (ClusterCuller.Current is { } after) after.Untested = false;
        ObjectsDrawn++;
        DrawCalls += obj.Model.Parts.Count;
    }

    private Shader? _litTerrain;

    /// <summary>
    /// A terrain with painted textures: lit.frag built with TERRAIN_LAYERS, which reads the layers in place of the maps a
    /// terrain has no use for (so it needs no more texture units than the plain one).
    /// </summary>
    private void DrawPaintedTerrain(GameObject obj, Terrain terrain, Camera camera)
    {
        var program = _litTerrain ??= new Shader(Path.Combine(_shaderDirectory, "lit.vert"), Path.Combine(_shaderDirectory, "lit.frag"),
            "#define TERRAIN_LAYERS\n");
        if (_frameCustom.Add(program))
            SetFrameUniforms(_frameScene!, _frameView, _frameProjection, _frameViewPos, _frameShadows, _frameClip, program);
        program.Use();
        (terrain.GpuLayers ??= new TerrainLayerTextures()).Bind(terrain, TextureUnit.Texture1, TextureUnit.Texture2);
        program.SetInt("uTerrainWeights", 1);
        program.SetInt("uTerrainImages", 2);
        program.SetInt("uTerrainLayerCount", terrain.Layers.Count);
        program.SetVector2("uTerrainSize", new Vector2(terrain.Width, terrain.Depth));
        program.SetFloat("uTerrainCells", terrain.Resolution);
        for (int i = 0; i < terrain.Layers.Count; i++)
            program.SetFloat(TerrainTileFields[i], 1f / MathF.Max(terrain.Layers[i].TileSize, 0.01f));
        ApplyProbe(program, FindProbe(obj));
        obj.Draw(camera, program, Wireframe, inViewOnly: !_capturingProbe, doubleSided: _capturingIrradiance);
        Lit.Use();
        ObjectsDrawn++;
        DrawCalls += obj.Model.Parts.Count;
        if (ClusterCuller.Current is { } after) after.Untested = false;
    }

    private static readonly string[] TerrainTileFields = Enumerable.Range(0, Terrain.MaxLayers).Select(i => $"uTerrainTiling[{i}]").ToArray();

    /// <summary>Queues the object for instancing, or draws it at once when it cannot be batched.</summary>
    private void DrawOrBatch(GameObject obj, Camera camera)
    {
        // The wireframe view draws every object by itself, puddle markers included
        if (Instancing && !Wireframe && InstanceBatcher.CanBatch(obj) &&
            _batcher.Add(obj, FindProbe(obj), _capturingIrradiance))
        {
            ObjectsDrawn++;
            CountTriangles(obj);
        }
        else
            DrawObject(obj, camera);
    }

    /// <summary>Draws what <see cref="DrawOrBatch"/> queued.</summary>
    private void DrawBatches()
    {
        DrawCalls += _batcher.Draw(Lit, _useProbe, out int instanced);
        ObjectsInstanced += instanced;
    }

    // ---- screen shaders (the scene's Volume) -------------------------------------------------------

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScreenShaderUse, ScreenShaderPass> _screenPasses = new();
    private readonly List<PostEffect> _screenRun = new();

    /// <summary>The scene's enabled screen shaders that compiled, as steps of the post-processing chain.</summary>
    private IReadOnlyList<PostEffect> ScreenPasses(Scene scene)
    {
        _screenRun.Clear();
        foreach (var use in scene.Volume.ScreenShaders)
        {
            if (!use.Enabled || Custom.Get(use.Name) is not { IsScreen: true, Program: not null } shader) continue;
            var pass = _screenPasses.GetValue(use, _ => new ScreenShaderPass(ShaderImage));
            pass.Source = shader;
            pass.Use = use;
            _screenRun.Add(pass);
        }
        return _screenRun;
    }

    /// <summary>
    /// The program that draws the scene's sky: its sky shader (a .shader file with a 'sky' block, given the sun and its
    /// settings) when it has one that compiled, otherwise the engine's own.
    /// </summary>
    private Shader SkyProgram(Scene scene, Vector3 cameraPosition)
    {
        if (scene.Skybox?.CustomShader is not { Enabled: true } use ||
            Custom.Get(use.Name) is not { IsSky: true, Program: { } program } custom) return Sky;

        var sun = scene.Sun;
        program.SetVector3("uUserSunDirection", sun?.DirectionToSun ?? Vector3.UnitY);
        program.SetVector3("uUserSunColor", sun is { IsEmitting: true } ? sun.LightColor * scene.LightDim : Vector3.Zero);
        program.SetFloat("uUserSunSize", (sun?.AngularRadius ?? 0.53f) * MathUtil.Deg2Rad);
        program.SetFloat("uUserTime", scene.WeatherTime);
        program.SetVector3("uUserCameraPosition", cameraPosition);

        int unit = FirstShaderTextureUnit;
        foreach (var param in custom.Params)
        {
            if (param.Kind is ShaderParamKind.Texture or ShaderParamKind.Lut)
            {
                if (unit > LastShaderTextureUnit) continue;
                ShaderImage(param.Kind, use.GetTexture(param)).Bind(TextureUnit.Texture0 + unit);
                program.SetInt(param.Name, unit++);
                continue;
            }
            var value = use.Get(param);
            switch (param.Kind)
            {
                case ShaderParamKind.Float: program.SetFloat(param.Name, value.X); break;
                case ShaderParamKind.Bool: program.SetBool(param.Name, value.X > 0.5f); break;
                case ShaderParamKind.Vec2: program.SetVector2(param.Name, new Vector2(value.X, value.Y)); break;
                case ShaderParamKind.Color: program.SetVector3(param.Name, MathUtil.ToLinear(new Color4(value.X, value.Y, value.Z, 1f))); break;
                default: program.SetVector3(param.Name, new Vector3(value.X, value.Y, value.Z)); break;
            }
        }
        return program;
    }

    /// <summary>The PS1-style vertex snapping the scene's screen shaders ask for (the finest grid wins; 0 = off).</summary>
    private float VertexSnap(Scene scene)
    {
        float snap = 0f;
        foreach (var use in scene.Volume.ScreenShaders)
            if (use.Enabled && Custom.Get(use.Name) is { IsScreen: true, VertexSnap: > 0f } shader)
                snap = snap == 0f ? shader.VertexSnap : MathF.Max(snap, shader.VertexSnap);
        return snap;
    }

    /// <summary>Texture units from here on hold the <c>texture</c> params of custom shaders (lower ones are the engine's).</summary>
    private const int FirstShaderTextureUnit = 8;

    /// <summary>
    /// The last unit custom shaders may use (12 holds the reflection probe, 13 the spot shadow atlas, 14 the cloud weather,
    /// 15 is a scratch unit for uploads, 16 the decal images, 17 the irradiance volume, 18 the lights, 19 SAAIL's detail): 4 textures, or 2 on a GPU too
    /// small for units 16 and 17, where the irradiance volume and the decal images take units 10 and 11.
    /// </summary>
    private int LastShaderTextureUnit => _irradianceUnit == 10 ? 9 : 11;

    private Texture? _white;
    private readonly HashSet<string> _missingTextures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The image of a shader's texture parameter (cached), or plain white if there is none or it cannot be read.</summary>
    private Texture ShaderTexture(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && !_missingTextures.Contains(path))
        {
            try
            {
                if (File.Exists(ModelCache.ResolvePath(path))) return ModelCache.GetTexture(path);
                Log.Warn($"Shader texture '{path}' not found; using white.");
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                Log.Warn($"Shader texture '{path}' could not be loaded: {e.Message}");
            }
            _missingTextures.Add(path);   // say it once, not every frame
        }
        return _white ??= ModelCache.Register("procedural:white", Texture.FromPixels(new byte[] { 255, 255, 255, 255 }, 1, 1, "white"));
    }

    private Texture? _identityLut;

    /// <summary>The image of a shader's <c>texture</c> or <c>lut</c> parameter.</summary>
    private Texture ShaderImage(ShaderParamKind kind, string path) =>
        kind == ShaderParamKind.Lut ? ShaderLut(path) : ShaderTexture(path);

    /// <summary>The table of a shader's lut parameter (cached), or one that changes nothing if there is none or it cannot be read.</summary>
    private Texture ShaderLut(string path)
    {
        string key = "lut:" + path;
        if (!string.IsNullOrWhiteSpace(path) && !_missingTextures.Contains(key))
        {
            try
            {
                if (File.Exists(ModelCache.ResolvePath(path))) return ModelCache.GetLut(path);
                Log.Warn($"LUT '{path}' not found; colours are left as they are.");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                Log.Warn($"LUT '{path}' could not be loaded: {e.Message}");
            }
            _missingTextures.Add(key);   // say it once, not every frame
        }
        return _identityLut ??= ModelCache.Register("procedural:identity-lut", ColorLut.Identity().ToTexture("identity LUT"));
    }

    /// <summary>Gizmos and other overlay objects: drawn last, ignoring depth so they are always visible.</summary>
    private void DrawOverlay(Camera camera)
    {
        if (_overlay.Count == 0) return;

        Lit.Use();
        Lit.SetVector4("uHighlight", Vector4.Zero);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.Blend);
        SetPolygonMode(false);
        foreach (var obj in _overlay) obj.Draw(camera, Lit);
        GL.Enable(EnableCap.DepthTest);
    }

    private void DrawHighlight(Camera camera)
    {
        var target = Highlight;
        if (target == null || target.IsDestroyed || !target.Enabled) return;

        Lit.SetVector4("uHighlight", new Vector4(HighlightColor.R, HighlightColor.G, HighlightColor.B, 1f));
        GL.Enable(EnableCap.PolygonOffsetLine);
        GL.PolygonOffset(-1f, -1f);
        GL.Disable(EnableCap.Blend);

        bool wasVisible = target.Visible;
        target.Visible = true;
        target.Draw(camera, Lit, forceWireframe: true);
        target.Visible = wasVisible;

        GL.Disable(EnableCap.PolygonOffsetLine);
        Lit.SetVector4("uHighlight", Vector4.Zero);
    }

    /// <summary>Uploads the world fog (shared by the lit, water and sky shaders).</summary>
    private static void SetFogUniforms(Shader shader, Scene scene)
    {
        // The volumetric fog effect does the real thing; without it the shaders blend a simple distance fog.
        shader.SetFloat("uFogDensity", scene.VolumetricFogActive || scene.Submerged ? 0f : scene.FogDensity);
        shader.SetFloat("uFogReflect", scene.FogDensity);
        shader.SetFloat("uStorm", scene.Storm);
        shader.SetVector3("uFogColor", scene.FogColor);
    }

    private void SetFrameUniforms(Scene scene, Matrix4 view, Matrix4 projection, Vector3 viewPos, bool shadows,
        Vector4 clipPlane, Shader? target = null)
    {
        var shader = target ?? Lit;
        if (target == null)
        {
            // Remember this pass so custom shaders used later in it get the same lights, fog and shadows
            _frameScene = scene;
            _frameView = view;
            _frameProjection = projection;
            _frameViewPos = viewPos;
            _frameShadows = shadows;
            _frameClip = clipPlane;
            _frameCustom.Clear();
            ClusterCuller.Current?.SetPass(view * projection);
        }
        shader.SetMatrix4("uView", view);
        shader.SetMatrix4("uProjection", projection);
        shader.SetVector3("uViewPos", viewPos);
        shader.SetVector4("uClipPlane", clipPlane);
        SetSkyLight(shader, scene);
        shader.SetVector4("uHighlight", Vector4.Zero);
        shader.SetInt("uDebugView", _capturingProbe ? 0 : (int)View);   // a debug view must not get into the probes' light
        shader.SetFloat("uIblSpecular", scene.IblSpecular);

        shader.SetFloat("uMipBias", _inMirror ? 0f : MipBias);
        shader.SetInt("uDiffuseMap", 0);
        shader.SetInt("uSpecularMap", 1);
        shader.SetInt("uNormalMap", 2);
        shader.SetInt("uShadowMap", 3);
        shader.SetInt("uMRMap", 4);
        shader.SetInt("uAoMap", 6);
        shader.SetInt("uEmissiveMap", 15);
        shader.SetInt("uProbeMap", 12);   // a cube sampler must never share a unit with a 2D one
        shader.SetBool("uHasProbe", false);
        shader.SetBool("uShadowsEnabled", shadows);
        if (shadows)
        {
            Shadow.SetUniforms(shader);
            shader.SetFloat("uShadowBias", scene.Sun!.ShadowBias);
            Shadow.Bind(TextureUnit.Texture3);
        }

        // The mirror buffer is only sampled by the main pass, never while it is being drawn
        bool puddleMirror = _puddleReady && _puddleBuffer != null;
        shader.SetBool("uPuddleMirror", puddleMirror);
        if (puddleMirror)
        {
            shader.SetInt("uPuddleReflection", 7);
            _puddleBuffer!.BindColorTexture(TextureUnit.Texture7);
            shader.SetVector2("uScreenSize", new Vector2(_width, _height));
            shader.SetFloat("uPuddleLevel", scene.PuddleLevel);
        }
        SetFogUniforms(shader, scene);
        shader.SetFloat("uCloudStorm", scene.Storm);
        shader.SetFloat("uWetness", scene.Wetness);
        RainMap.SetLitUniforms(shader, scene.RainMap, scene.WeatherTime);
        SetPuddleUniforms(shader);
        SetDecalUniforms(shader);
        SetIrradianceUniforms(shader);
        SaailDetail.SetUniforms(shader, _detailShown ? _detail : null, _width, _height);
        shader.SetFloat("uRainAmount", scene.RainAmount);
        shader.SetFloat("uWeatherTime", scene.WeatherTime);
        shader.SetVector2("uScreenSize", new Vector2(_width, _height));
        shader.SetFloat("uVertexSnap", VertexSnap(scene));

        // Caustics: what lies under the water gets the dancing light the waves focus onto it.
        int caustics = 0;
        foreach (var water in scene.Waters)
        {
            if (!water.Enabled || caustics == MaxCausticWaters) continue;
            var half = water.ReachHorizon ? new Vector2(1e7f) : water.Size * 0.5f;
            shader.SetVector4(CausticFields[caustics], new Vector4(water.Position.X, water.Position.Z, half.X, half.Y));
            shader.SetVector4($"uCausticInfo[{caustics}]", new Vector4(water.Level, water.Time, water.Caustics, water.WaveLength));
            shader.SetVector4($"uShoreWet[{caustics}]", new Vector4(MathF.Max(water.WetSandHeight, 0f), 0f, 0f, 0f));
            caustics++;
        }
        shader.SetInt("uCausticCount", caustics);

        // The sampler must point at a 3D-texture unit even when cloud shadows are off.
        shader.SetInt("uCloudShape", 5);
        if (!_inMirror && scene.Skybox?.ActivePhysical?.Clouds is { } clouds) clouds.SetShadowUniforms(shader);   // too costly for the small mirror images
        else shader.SetBool("uCloudShadows", false);

        var sun = scene.Sun;
        bool hasSun = sun is { IsEmitting: true };
        shader.SetBool("uHasDirLight", hasSun);
        if (hasSun)
        {
            shader.SetVector3("uDirLight.direction", sun!.Direction);
            shader.SetVector3("uDirLight.color", sun.LightColor * scene.LightDim);
        }

        SetPlacedLights(shader);
    }

    /// <summary>The ambient light: the sky's harmonics (sky_light.glsl), or one colour.</summary>
    private static void SetSkyLight(Shader shader, Scene scene)
    {
        shader.SetVector3("uAmbient", MathUtil.ToLinear(scene.AmbientColor) * scene.AmbientIntensity * scene.AmbientDim);
        var harmonics = scene.SkyHarmonics;
        shader.SetBool("uIbl", harmonics != null);
        if (harmonics == null) return;
        for (int i = 0; i < 9; i++) shader.SetVector3(ShHarmonicFields[i], harmonics[i] * scene.AmbientDim);
        shader.SetFloat("uIblDiffuse", scene.IblDiffuse);
    }

    /// <summary>The point and spot lights (lights.glsl), and their shadows (smls_shadow.glsl).</summary>
    private void SetPlacedLights(Shader shader)
    {
        _lights.SetUniforms(shader);
        if (_lightShadows.Count == 0) return;
        shader.SetInt("uSpotShadowMap", 13);
        _smlsAtlas!.BindDepthTexture(TextureUnit.Texture13);
    }

    private static readonly string[] ShHarmonicFields = Enumerable.Range(0, 9).Select(i => $"uSH[{i}]").ToArray();

    public void Dispose()
    {
        _occlusion.Dispose();
        _frameTimer?.Dispose();
        _batcher.Dispose();
        _clusterCuller?.Dispose();
        _software?.Dispose();
        _streamer?.Dispose();
        _cloudPass.Dispose();
        foreach (var shader in Shaders) shader.Dispose();
        Custom.Dispose();
        _litTerrain?.Dispose();
        Post.Dispose();
        Shadow.Dispose();
        _smlsAtlas?.Dispose();
        _lights.Dispose();
        _probeFilter.Dispose();
        _irradianceCapture?.Dispose();
        DisposeSaail();
        _rainMap?.Dispose();
        DisposeParticles();
        if (_emptyVertexArray != 0) GL.DeleteVertexArray(_emptyVertexArray);
        _sceneBuffer.Dispose();
        _resolveBuffer?.Dispose();
        _refractionBuffer?.Dispose();
        _fluids.Dispose();
        _rippleMap.Dispose();
        _decalTextures.Dispose();
        if (_decalBuffer != 0) GL.DeleteBuffer(_decalBuffer);
    }
}
