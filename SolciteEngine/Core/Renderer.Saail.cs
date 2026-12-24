// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Diagnostics;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

// SAAIL: the grids of probes around the camera (SaailGrids), and how they gather light: with rays through a distance field of
// the scene (ProbeTracer), or, where there is no OpenGL 4.3, from pictures they take of it. Everything that takes the light
// (objects, grass, water) reads it through gi_probes.glsl, like that of an irradiance volume.
public sealed partial class Renderer
{
    private const int SignatureInterval = 10;   // frames between two looks at what changed in the scene
    private const int IdleInterval = 4;         // with nothing changed, one probe is redone every this many frames
    private const float Smoothing = 0.3f;       // share of its old light a probe keeps when redone
    private const int FillRounds = 3;           // rounds over a grid that is filled at once, for the light to bounce
    private const float IdleShare = 0.25f;      // of the budget for rays while nothing changes: clouds do, unnoticed
    private const int LeastTraced = 16;         // probes per frame, whatever they cost: starting the GPU on fewer is as dear

    private readonly SaailGrids _saail = new();
    private readonly List<int> _saailNext = new();
    private readonly Stopwatch _saailClock = new();
    private IrradianceMaps? _saailMaps;
    private GpuTimer? _saailTimer;
    private Shader? _saailProbes, _fieldView, _cacheView;
    private GlobalField? _field;
    private LightingCache? _lightingCache;
    private MeshFieldStore? _meshFields;
    private ProbeTracer? _tracer;
    private SaailDetail? _detail;
    private bool _detailMade;            // there is detail for this frame...
    private bool _detailShown;           // ...and what is drawn right now is what it was made for: the view, not a mirror
    private TriangleScene? _triangles;   // for ASAIL and the TriangleScene view
    private Scene? _trianglesScene;
    private TriangleView? _triangleView;
    private ProbeMaps? _saailSky;        // the sky alone, for the rays that meet nothing
    private int _saailSkyFace;
    private Scene? _saailScene;
    private int? _saailSignature;
    private int _saailFrame;
    private float _saailCost = GraphicsApi.HasGL43 ? 0.02f : 0.5f;   // what one probe takes, in milliseconds: measured as it runs
    private float _saailCredit;          // budget not spent yet
    private Vector3 _saailEye;           // where the camera is this frame, also in a mirror's or a probe's own view
    private bool _saailActive;           // the grids light this frame
    private bool _saailStarted;          // the grids were just started from nothing

    /// <summary>
    /// Do all new probes in the frame they appear, however long it takes, instead of within the time budget: for films
    /// (<see cref="OfflineRender"/>) and screenshots, which must not show the light coming in.
    /// </summary>
    internal bool FillSaail { get; set; }

    /// <summary>SAAIL's probes in all, and those still to be done for the first time (0, 0 while it is off).</summary>
    public (int Total, int Pending) SaailProbes => _saailActive ? (_saail.Total, _saail.PendingCount) : (0, 0);

    /// <summary>Moves the grids along with the camera. Before any pass: they all read them.</summary>
    private void PrepareSaail(Scene scene, Camera camera)
    {
        var settings = Post.Saail;
        _saailActive = settings.Enabled && View != DebugView.Basic;
        if (!settings.Enabled && _saailMaps != null) FreeSaail();
        if (!_saailActive) return;

        bool started = _saail.Configure(settings.Quality, settings.Distance);
        if (_saailScene != scene)
        {
            if (!started) _saail.Reset();
            _saailScene = scene;
            _detail?.Reset();
            started = true;
        }
        _saailStarted |= started;

        var size = new Vector3i(_saail.Counts.X * SaailGrids.Levels, _saail.Counts.Y, _saail.Counts.Z);
        if (_saailMaps == null || _saailMaps.Counts != size)
        {
            _saailMaps?.Dispose();
            _saailMaps = new IrradianceMaps(size);
            _saail.ShiftsChanged = true;
        }
        _saailEye = camera.Position;
        _saail.Follow(_saailEye);
        _saail.FadeIn(AverageFrameTime);
        if (GraphicsApi.HasGL43)
        {
            (_tracer ??= new ProbeTracer(_shaderDirectory)).SendStates(_saail, _saailMaps);
            UpdateField(scene, started);
        }
        else SendSaailShifts();
    }

    private void SendSaailShifts()
    {
        if (!_saail.ShiftsChanged) return;
        _saailMaps!.SetShifts(_saail.Shifts);
        _saail.ShiftsChanged = false;
        _saail.ChangedStates.Clear();
    }

    /// <summary>Redoes the most urgent probes, as many as fit in the time budget.</summary>
    private void UpdateSaail(Scene scene, Camera camera, bool shadows)
    {
        if (!_saailActive) return;

        bool changed = false;
        if (_saailFrame++ % SignatureInterval == 1)   // an odd frame: the field and the cache look at the scene in even ones
        {
            int signature = IrradianceSignature.Of(scene, _visible, near: null, shadows);
            if (_saailSignature != signature)
            {
                _saailSignature = signature;
                _saail.Settle();
                changed = true;
            }
        }
        if (GraphicsApi.HasGL43)
        {
            TraceSaail(scene, camera, shadows, changed);
            return;
        }

        var eye = camera.Position;
        ProbePlacement? placement = null;
        if (FillSaail)
        {
            for (int round = 0; round < (_saailStarted ? FillRounds : 1); round++)
                for (int left = round == 0 ? _saail.PendingCount : _saail.Total; left > 0; left -= _saailNext.Count)
                {
                    _saail.Next(eye, Math.Min(left, 64), newOnly: round == 0, _saailNext);
                    foreach (int index in _saailNext) RedoProbe(index, scene, camera, shadows, ref placement);
                    SendSaailShifts();
                    GL.Flush();   // in small batches: a driver may give up on one that takes seconds
                }
        }
        _saailStarted = false;

        while ((_saailTimer ??= new GpuTimer()).TryRead(out float gpu, out int work))
            LearnSaailCost(gpu / work);

        int captures;
        if (_saail.PendingCount > 0 || _saail.Settling)
        {
            // What one frame leaves over goes to the next, so a probe dearer than the whole budget still gets its turn
            float budget = SaailGrids.BudgetFor(Post.Saail.Quality) / (1 + Quality);
            _saailCredit = MathF.Min(_saailCredit + budget, MathF.Max(budget, _saailCost));
            captures = Math.Min((int)(_saailCredit / _saailCost), 64);
            if (captures == 0) return;
        }
        else
        {
            _saailCredit = 0f;
            if (_saailFrame % IdleInterval != 0) return;
            captures = 1;
        }

        // Probes shut in a wall take no picture: some more are picked, to make up for them
        _saail.Next(eye, captures * 4, newOnly: false, _saailNext);
        float mostTime = MathF.Max(_saailCredit, _saailCost);
        int captured = 0;
        _saailClock.Restart();
        _saailTimer.Begin();
        foreach (int index in _saailNext)
        {
            if (RedoProbe(index, scene, camera, shadows, ref placement)) captured++;
            if (captured == captures || _saailClock.Elapsed.TotalMilliseconds > mostTime) break;
        }
        _saailTimer.End(captured);
        float spent = (float)_saailClock.Elapsed.TotalMilliseconds;
        if (captured > 0 && spent / captured > _saailCost) LearnSaailCost(spent / captured);   // held up by the CPU, not the GPU
        // Never in debt: a hitch (a shader compiled, a texture sent) would leave the probes standing still for seconds
        _saailCredit = MathF.Max(_saailCredit - MathF.Max(captured * _saailCost, spent), 0f);
        SendSaailShifts();

        ObjectsDrawn = 0;
        DrawCalls = 0;
        ObjectsInstanced = 0;
    }

    /// <summary>
    /// Redoes the most urgent probes with rays, after the surfaces those meet (<see cref="UpdateLightingCache"/>): as many as
    /// fit in the time budget, a part of it while nothing changes.
    /// </summary>
    private void TraceSaail(Scene scene, Camera camera, bool shadows, bool changed)
    {
        if (_field!.Changed) _saail.Settle();
        UpdateSaailSky(scene, camera, shadows, all: changed || FillSaail);
        int groups = ProbeTracer.GroupsFor(Post.Saail.Quality);
        var eye = camera.Position;

        if (FillSaail)
        {
            // Each round takes the light one bounce further
            for (int round = 0; round < (_saailStarted ? FillRounds : 1); round++)
            {
                UpdateLightingCache(scene, shadows);
                for (int left = _saail.Total; left > 0; left -= _saailNext.Count)
                {
                    _saail.Next(eye, Math.Min(left, 256), newOnly: false, _saailNext);
                    Trace(everyRay: true);
                    GL.Flush();   // in small batches: a driver may give up on one that takes seconds
                }
            }
            _saailStarted = false;
            return;
        }
        _saailStarted = false;
        UpdateLightingCache(scene, shadows);

        while ((_saailTimer ??= new GpuTimer()).TryRead(out float gpu, out int work))
            LearnSaailCost(gpu / work, quickly: gpu / work > _saailCost);   // too many at once would show
        // After a jump of the camera, the field and the cache show another place for a few frames
        if (_field.Entering > 0 || _lightingCache!.Entering > 0) return;

        float budget = SaailGrids.BudgetFor(Post.Saail.Quality) / (1 + Quality);
        if (_saail.PendingCount == 0 && !_saail.Settling) budget *= IdleShare;
        int count = Math.Min(Math.Max((int)(budget / _saailCost), LeastTraced), _saail.Total);
        _saail.Next(eye, count, newOnly: false, _saailNext);
        _saailTimer.Begin();
        Trace(everyRay: false);
        _saailTimer.End(count);

        void Trace(bool everyRay) =>
            _tracer!.Trace(_saailNext, _saail, _saailMaps!, _field!, _lightingCache!, _saailSky!.Capture, groups, everyRay, atOnce: FillSaail);
    }

    /// <summary>Why there is no detail (for menus), or null if it is to be had.</summary>
    public string? WhyNoSaailDetail => !GraphicsApi.HasGL43 ? "Needs OpenGL 4.3" : !SaailDetail.Possible ? "Needs a GPU with more texture units" : null;

    /// <summary>True while ASAIL lights the scene (<see cref="SaailMode.Advanced"/>): it needs OpenGL 4.3, and its triangles first.</summary>
    public bool AsailActive => _detailMade && _detail is { Far: true };

    /// <summary>True while SAAIL's detail is part of the picture.</summary>
    internal bool AddsSaailDetail => _detailMade;

    /// <summary>Rays ASAIL sends per point on screen and frame (0 while it is off): fewer when they take too long.</summary>
    public float AsailRays => AsailActive ? _detail!.Rays : 0f;

    /// <summary>Meshes whose triangles are still being made ready for rays.</summary>
    public int TrianglesPending => _triangles?.Pending ?? 0;

    /// <summary>What the detail takes of a frame on the GPU, in milliseconds (0 while there is none).</summary>
    public float SaailDetailCost => _detail?.Cost ?? 0f;

    /// <summary>The light close to what is on screen, between the probes: just before the scene is drawn with it.</summary>
    private void UpdateSaailDetail(Scene scene, Camera camera, bool shadows)
    {
        bool far = _saailActive && Post.Saail.Mode == SaailMode.Advanced && SaailDetail.Possible;
        UpdateTriangles(scene, wanted: far || (View == DebugView.TriangleScene && GraphicsApi.HasGL43));
        _detailMade = _saailActive && (Post.Saail.Detail || far) && SaailDetail.Possible && _lightingCache != null && View != DebugView.Wireframe;
        if (!_detailMade)
        {
            _detail?.Dispose();
            _detail = null;
            return;
        }
        far = far && _triangles!.Ready && _saailSky != null;   // SAAIL's own detail stands in until then
        if (_detail != null && _detail.Far != far)
        {
            _detail.Dispose();
            _detail = null;
        }
        _detail ??= new SaailDetail(_shaderDirectory, far);
        float rays = far
            ? _detail.PickRays(SaailDetail.FarRaysFor(Post.Saail.Quality), SaailDetail.FarBudgetFor(Post.Saail.Quality) / (1 + Quality))
            : Math.Max(SaailDetail.RaysFor(Post.Saail.Quality) >> (Quality / 2), 1);
        var drawn = OcclusionCulling && !Wireframe ? _opaque.Where(o => !_occlusion.IsHidden(o, camera.Position, camera.Near)) : _opaque;
        _detail.Update(camera, _outputWidth, _outputHeight, drawn, Depth, Instancing ? _batcher : null, _saail, _field!, _lightingCache!,
            SetIrradianceUniforms, MathF.Max(Post.Saail.Intensity, 0f), rays, FillSaail, _triangles, SetSun, _saailSky?.Capture ?? 0);

        void SetSun(Shader shader)
        {
            SetSkyLight(shader, scene);
            SetSunLight(shader, scene, shadows);
        }
    }

    /// <summary>Keeps the scene's triangles on the GPU up to date while something sends rays through them.</summary>
    private void UpdateTriangles(Scene scene, bool wanted)
    {
        if (!wanted)
        {
            _triangles?.Dispose();
            (_triangles, _trianglesScene) = (null, null);
            return;
        }
        _triangles ??= new TriangleScene(TriangleTreeStore.UserCache, _shaderDirectory);
        if (_trianglesScene != scene) _triangles.Reset();
        _trianglesScene = scene;
        _triangles.Update(_visible, FillSaail);
    }

    /// <summary>Keeps a small picture of the sky, one side of it per frame, or all six when something changed.</summary>
    private void UpdateSaailSky(Scene scene, Camera camera, bool shadows, bool all)
    {
        all |= _saailSky == null;
        _saailSky ??= new ProbeMaps(32);
        for (int i = 0; i < (all ? 6 : 1); i++)
        {
            RenderSurroundings(_saailSky, camera.Position, scene, camera, shadows, skyFace: _saailSkyFace);
            _saailSkyFace = (_saailSkyFace + 1) % 6;
        }
        _saailSky.FinishCapture();
        ObjectsDrawn = 0;
        DrawCalls = 0;
        ObjectsInstanced = 0;
    }

    /// <summary>Takes in what a probe has cost, in milliseconds. One far off the others, from a hitch, counts for little.</summary>
    private void LearnSaailCost(float cost, bool quickly = false) =>
        _saailCost += (Math.Clamp(cost, 0.0005f, MathF.Min(_saailCost * 4f, 100f)) - _saailCost) * (quickly ? 0.6f : 0.2f);

    /// <summary>Places a probe if something around it changed, and takes its picture. False if it is shut in and took none.</summary>
    private bool RedoProbe(int index, Scene scene, Camera camera, bool shadows, ref ProbePlacement? placement)
    {
        placement ??= new ProbePlacement(SaailBounds(), _visible, scene.Terrains);
        var point = _saail.PointOf(index);
        var cell = new Vector3(_saail.Spacing(_saail.LevelOf(index)));
        var (placedFor, shift, done) = _saail.StateOf(index);
        int around = placement.HashAround(point, cell);
        bool fresh = !done;
        if (placedFor != around)
        {
            var found = placement.Find(point, cell, camera.Position);
            fresh |= found != shift;   // moved: the old light is another place's
            shift = found;
        }

        if (shift is { } offset)
        {
            _irradianceCapture ??= new ProbeMaps(32, readableDepth: true);
            if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();
            // Lit by the grids as they are: every round adds one more bounce of light
            _capturingIrradiance = true;
            RenderSurroundings(_irradianceCapture, point + offset, scene, camera, shadows, ProbePlacement.CaptureNear);
            _capturingIrradiance = false;
            _irradianceCapture.FinishCapture();
            var at = _saail.Texel(index);
            _saailMaps!.Project(_irradianceProject, _irradianceDistance, _irradianceCapture, ProbePlacement.CaptureNear, camera.Far,
                cell.Length * 1.5f, _emptyVertexArray, at.X, at.Y, at.Z, fresh ? 0f : Smoothing);
        }
        _saail.Finish(index, around, shift, atOnce: FillSaail);
        return shift != null;
    }

    /// <summary>The widest grid, and a cell more on every side.</summary>
    private Aabb SaailBounds()
    {
        const int widest = SaailGrids.Levels - 1;
        float spacing = _saail.Spacing(widest);
        var min = (Vector3)_saail.Origin(widest) * spacing;
        return new Aabb(min - new Vector3(spacing), min + (Vector3)_saail.Counts * spacing);
    }

    /// <summary>The box the widest grid serves.</summary>
    private ProbeBox SaailReach(Vector3 eye)
    {
        _saail.Reach(SaailGrids.Levels - 1, out var half, out var fade);
        return new ProbeBox(eye, half, fade);
    }

    private void SetSaailUniforms(Shader shader)
    {
        shader.SetInt("uGiLevels", SaailGrids.Levels);
        shader.SetVector3("uGiCounts", _saail.Counts);
        shader.SetVector3("uGiCenter", _saailEye);
        for (int level = 0; level < SaailGrids.Levels; level++)
        {
            float spacing = _saail.Spacing(level);
            _saail.Reach(level, out var half, out var fade);
            SetGridUniforms(shader, level, (Vector3)_saail.Origin(level) * spacing, new Vector3(spacing), _saail.Wrap(level), half, fade);
        }
        shader.SetFloat("uGiIntensity", _capturingIrradiance ? 1f : MathF.Max(Post.Saail.Intensity, 0f));
        // The sky's light must not get into a closed room by way of probes that have not seen its walls yet
        shader.SetBool("uGiDark", _capturingIrradiance);
        BindProbes(_saailMaps!);
    }

    // ---- distance field --------------------------------------------------------------------------

    /// <summary>Why a debug view has nothing to show right now (for menus), or null if it can be shown.</summary>
    public string? WhyNoView(DebugView view) => view switch
    {
        DebugView.DistanceField or DebugView.LightingCache or DebugView.TriangleScene when !GraphicsApi.HasGL43 => "Needs OpenGL 4.3",
        DebugView.Probes or DebugView.DistanceField or DebugView.LightingCache when !Post.Saail.Enabled => "SAAIL is off",
        _ => null,
    };

    /// <summary>Meshes whose distance fields are still being measured, and parts of the scene's field still to be put together.</summary>
    public (int Meshes, int Bricks) SaailFieldPending => (_meshFields?.Pending ?? 0, _field?.Pending ?? 0);

    /// <summary>Keeps the distance field of the scene up to date. The meshes' own are measured in the background.</summary>
    private void UpdateField(Scene scene, bool started)
    {
        _meshFields ??= new MeshFieldStore(MeshFieldStore.UserCache);
        if (started) _lightingCache?.Reset();
        if (_field == null) _field = new GlobalField(_shaderDirectory);
        else if (started) _field.Reset();
        _field.Update(_saail, _saailEye, _visible, scene.Terrains, _meshFields, MostBricks, FillSaail);
    }

    /// <summary>Bricks of the distance field merged, and of the lighting cache drawn, per frame.</summary>
    private int MostBricks => Post.Saail.Quality switch { SaailQuality.Low => 256, SaailQuality.High => 1024, _ => 512 };

    /// <summary>
    /// Keeps the lighting cache up to date, with this frame's shadows and the probes as they are now.
    /// </summary>
    private void UpdateLightingCache(Scene scene, bool shadows)
    {
        _lightingCache ??= new LightingCache(_shaderDirectory);
        _lightingCache.Update(_saail, _field!, _saailEye, _visible, scene.Terrains, MostBricks, FillSaail,
            keepUnsunned: Post.Saail.Mode == SaailMode.Advanced && SaailDetail.Possible, SetLights);

        void SetLights(Shader shader)
        {
            // Samplers of different kinds must not share a unit, even those not read this time
            shader.SetInt("uShadowMap", 7);
            shader.SetInt("uSpotShadowMap", 13);
            shader.SetInt("uCloudShape", 5);
            shader.SetInt("uCloudWeather", 14);
            SetSkyLight(shader, scene);
            SetPlacedLights(shader);
            _capturingIrradiance = true;   // the light as it is, whatever intensity it is shown at
            SetIrradianceUniforms(shader);
            _capturingIrradiance = false;
            SetSunLight(shader, scene, shadows);
        }
    }

    /// <summary>The sun, and the clouds in front of it, for shaders that ask with rays whether it reaches a place.</summary>
    private static void SetSunLight(Shader shader, Scene scene, bool shadows)
    {
        shader.SetFloat("uCloudStorm", scene.Storm);
        if (scene.Skybox?.ActivePhysical?.Clouds is { } clouds) clouds.SetShadowUniforms(shader);
        else shader.SetBool("uCloudShadows", false);
        bool hasSun = scene.Sun is { IsEmitting: true };
        shader.SetBool("uHasDirLight", hasSun);
        if (!hasSun) return;
        shader.SetVector3("uSunDirection", scene.Sun!.Direction);
        shader.SetVector3("uSunColor", scene.Sun.LightColor * scene.LightDim);
        shader.SetBool("uSunShadows", shadows);
    }

    /// <summary>The DistanceField and LightingCache views: rays through the field, in place of the scene.</summary>
    private void DrawField(Camera camera)
    {
        if (_field == null || !_saailActive) return;
        bool lit = View == DebugView.LightingCache;
        if (lit && _lightingCache == null) return;
        var shader = lit
            ? _cacheView ??= new Shader(Path.Combine(_shaderDirectory, "field_view.vert"), Path.Combine(_shaderDirectory, "cache_view.frag"))
            : _fieldView ??= Load(_shaderDirectory, "field_view");
        if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();
        var view = camera.ViewMatrix;
        view.Row3 = Vector4.UnitW;   // directions only: far from the origin the camera's place would cost them precision
        shader.Use();
        shader.SetMatrix4("uFromClip", Matrix4.Invert(view * camera.ProjectionMatrix));
        shader.SetMatrix4("uViewProjection", camera.ViewMatrix * camera.ProjectionMatrix);
        shader.SetVector3("uViewPos", camera.Position);
        _field.SetUniforms(shader, _saail, 0);
        if (lit) _lightingCache!.SetUniforms(shader, 3);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.DepthFunc(DepthFunction.Always);
        SetPolygonMode(false);
        GL.BindVertexArray(_emptyVertexArray);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.BindVertexArray(0);
        GL.DepthFunc(DepthFunction.Less);
        Lit.Use();
    }

    /// <summary>What the TriangleScene view measured, for the screen; null while it is not shown.</summary>
    public string[]? TriangleReport => _triangleView?.Report;

    /// <summary>The TriangleScene view: rays through the triangles, in place of the scene.</summary>
    private void DrawTriangleScene(Camera camera)
    {
        if (_triangles == null) return;
        _triangleView ??= new TriangleView(_shaderDirectory, _triangles);
        if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.DepthFunc(DepthFunction.Always);
        SetPolygonMode(false);
        GL.BindVertexArray(_emptyVertexArray);
        _triangleView.Draw(camera, _width, _height);
        GL.BindVertexArray(0);
        GL.DepthFunc(DepthFunction.Less);
        Lit.Use();
    }

    private void FreeTriangleView()
    {
        _triangleView?.Dispose();
        _triangleView = null;
    }

    /// <summary>The Probes view: every probe as a small ball showing its light.</summary>
    private void DrawSaailProbes(Camera camera)
    {
        if (!_saailActive) return;
        var shader = _saailProbes ??= Load(_shaderDirectory, "saail_probes");
        if (_emptyVertexArray == 0) _emptyVertexArray = GL.GenVertexArray();
        shader.Use();
        shader.SetMatrix4("uView", camera.ViewMatrix);
        shader.SetMatrix4("uProjection", camera.ProjectionMatrix);
        shader.SetVector3("uViewPos", camera.Position);
        SetIrradianceUniforms(shader);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        SetPolygonMode(false);
        GL.BindVertexArray(_emptyVertexArray);
        GL.DrawArraysInstanced(PrimitiveType.Triangles, 0, 6, _saail.Total);
        GL.BindVertexArray(0);
        Lit.Use();
    }

    /// <summary>Gives back the memory of what is only needed while SAAIL is on. It starts again from nothing.</summary>
    private void FreeSaail()
    {
        _saailMaps?.Dispose();
        _field?.Dispose();
        _lightingCache?.Dispose();
        _tracer?.Dispose();
        _saailSky?.Dispose();
        _detail?.Dispose();
        (_saailMaps, _field, _lightingCache, _tracer, _saailSky, _detail, _saailScene) = (null, null, null, null, null, null, null);
    }

    private void DisposeSaail()
    {
        FreeSaail();
        FreeTriangleView();
        _triangles?.Dispose();
        _saailTimer?.Dispose();
        _meshFields?.Dispose();
    }
}
