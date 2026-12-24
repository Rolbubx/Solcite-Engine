using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

// Drawing the rain's shelter map (RainMap.cs).
public sealed partial class Renderer
{
    private const long RainMapInterval = 100;   // milliseconds between two looks at what is under it

    private RainMap? _rainMap;
    private Vector3? _rainMiddle;
    private long _rainChecked;
    private readonly List<GameObject> _rainObjects = new();
    private readonly List<SmlsCache.Caster> _rainCasters = new();
    private readonly List<GameObject> _rainInside = new();

    /// <summary>Times the rain's shelter map has been drawn.</summary>
    public int RainMapDraws { get; private set; }

    /// <summary>Draws the map again if what it holds is out of date. Nothing at all while everything is dry.</summary>
    private void UpdateRainMap(Scene scene, Camera camera)
    {
        bool wet = View != DebugView.Basic && (scene.RainAmount > 0f || scene.Wetness > 0.001f);
        if (!wet)
        {
            _rainMap?.Forget();
            _rainMiddle = null;
            scene.RainMap = null;
            return;
        }

        _rainMap ??= new RainMap();
        var middle = RainMap.Recentre(_rainMiddle, camera.Position);
        long now = Environment.TickCount64;
        // Offline renders (FillGeometry) look every frame
        if (_rainMap.Drawn != 0 && middle == _rainMiddle && !FillGeometry && now - _rainChecked < RainMapInterval)
        {
            scene.RainMap = _rainMap;
            return;
        }
        _rainMiddle = middle;
        _rainChecked = now;

        _rainObjects.Clear();
        foreach (var obj in _visible)
            if (!obj.Overlay && !obj.EditorOnly) _rainObjects.Add(obj);
        SmlsCache.Collect(_rainObjects, _rainCasters, shelter: true);
        var matrix = RainMap.View(middle);
        ulong signature = SmlsCache.Signature(matrix, new SmlsTile(0, 0, RainMap.Resolution), _rainCasters, _rainInside);
        if (signature != _rainMap.Drawn)
        {
            _rainMap.Begin(matrix, signature);
            GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.Blend);
            SetPolygonMode(false);
            Depth.Use();
            Depth.SetMatrix4("uLightSpace", matrix);
            ClusterCuller.Current?.SetPass(matrix);
            foreach (var obj in _rainInside)
                if (!Instancing || !_batcher.AddDepth(obj, culling: false)) obj.DrawDepth(Depth);
            _batcher.DrawDepth(Depth, culling: false);
            RainMapDraws++;
        }
        scene.RainMap = _rainMap;
    }
}
