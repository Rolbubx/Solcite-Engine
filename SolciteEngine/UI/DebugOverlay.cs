using System.Diagnostics;
using System.Globalization;
using System.Text;
using SkiaSharp;
using SolciteEngine.Core;
using SolciteEngine.Gui;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.UI;

public enum DebugOverlayMode { Off, Compact, Full }

/// <summary>
/// The "[Solcite debug]" overlay (F3: off, compact, full; Shift+F3 copies it as text). In the editor and in Debug builds
/// only (<see cref="Window.DebugTools"/>), at the top right of the picture, over the game without taking its clicks.
/// </summary>
internal sealed class DebugOverlay
{
    private const int History = 180;            // frames the graph shows
    private const double RefreshSeconds = 0.25; // the lists and averages are rebuilt this often, not every frame
    private const int ListedNames = 12, ListedScripts = 8, ListedErrors = 4;
    private const float Width = 520f, LabelWidth = 112f, LineHeight = 18f, TextSize = 12.5f, Pad = 10f;

    private readonly Window _window;
    private readonly float[] _frames = new float[History];
    private int _next;
    private DebugOverlayMode _mode;
    private readonly Stopwatch _sinceRefresh = new();
    private int _framesSinceRefresh;
    private float _secondsSinceRefresh;
    private string _summary = "";
    private List<(string Label, string Value)> _rows = new();
    private List<LogEntry> _errors = new();
    private Dictionary<string, double> _scriptMs = new();
    private readonly Stopwatch _copied = new();

    public DebugOverlay(Window window) => _window = window;

    public DebugOverlayMode Mode
    {
        get => _window.DebugTools ? _mode : DebugOverlayMode.Off;
        set
        {
            _mode = value;
            ScriptTimes.Enabled = Mode == DebugOverlayMode.Full;
            ScriptTimes.Take();
            _scriptMs = new();
            _sinceRefresh.Reset();
            (_framesSinceRefresh, _secondsSinceRefresh) = (0, 0f);
        }
    }

    public void Cycle() => Mode = (DebugOverlayMode)(((int)Mode + 1) % 3);

    /// <summary>Puts the whole report (every name, not only those that fit) on the clipboard.</summary>
    public void Copy()
    {
        if (!_window.DebugTools) return;
        _window.ClipboardString = Report(Summary(_frames), Rows(int.MaxValue, int.MaxValue), Log.Recent(20, minSeverity: 2));
        _copied.Restart();
        Log.Info("Debug report copied to the clipboard.");
    }

    /// <summary>Called every rendered frame.</summary>
    public void Draw(float deltaTime)
    {
        _frames[_next] = deltaTime * 1000f;
        _next = (_next + 1) % History;
        if (Mode == DebugOverlayMode.Off) return;

        _framesSinceRefresh++;
        _secondsSinceRefresh += deltaTime;
        if (!_sinceRefresh.IsRunning || _sinceRefresh.Elapsed.TotalSeconds >= RefreshSeconds)
        {
            float ms = _secondsSinceRefresh * 1000f / _framesSinceRefresh;
            _summary = $"{1000f / MathF.Max(ms, 0.001f):0} FPS · {Number(ms)} ms";
            _scriptMs = ScriptTimes.Take().ToDictionary(p => p.Key, p => p.Value / _framesSinceRefresh);
            if (Mode == DebugOverlayMode.Full)
            {
                _rows = Rows(ListedNames, ListedScripts);
                _errors = Log.Recent(ListedErrors, minSeverity: 2);
            }
            (_framesSinceRefresh, _secondsSinceRefresh) = (0, 0f);
            _sinceRefresh.Restart();
        }
        DrawPanel();
    }

    // ---- what is shown ---------------------------------------------------------------------------

    private List<(string, string)> Rows(int names, int scripts)
    {
        var scene = _window.Scene;
        var renderer = _window.Renderer;
        var actors = scene.Traverse().Where(o => !o.EditorOnly).ToList();

        var post = renderer.Post;
        var effects = post.Effects.Concat(post.ExtraEffects?.Invoke(scene) ?? Array.Empty<PostEffect>())
            .Where(e => e.Enabled).Select(e => e.Name).ToList();
        if (post.Enabled) effects.Add($"ToneMapping ({post.ToneMap}, exposure {Number(post.Exposure)})");

        using var process = Process.GetCurrentProcess();
        string memory = $"{process.WorkingSet64 >> 20} MB process · {GC.GetTotalMemory(false) >> 20} MB C#";
        if (GraphicsApi.HasGL43)
        {
            var (used, pool) = renderer.GeometryPool;
            memory += $" · {used >> 20}/{pool >> 20} MB geometry (GPU)";
        }

        int objects = renderer.TrianglesDrawn, extra = renderer.SceneryTriangles;
        return new List<(string, string)>
        {
            ("Scene loaded", scene.Name),
            ($"Actors ({actors.Count})", ActorList(actors.Select(o => o.Name), names)),
            ("Post process", post.Enabled ? string.Join(", ", effects) : "off"),
            ("Allocated mem", memory),
            ("Scripts", ScriptList(actors.SelectMany(a => a.Scripts).Select(s => s.GetType().Name), _scriptMs, scripts)),
            ("Triangles", $"{objects + extra} on camera  ({objects} objects, {extra} grass, water, particles)"),
        };
    }

    /// <summary>Objects named like their scene files (S_A_Cube), the same name once with its count.</summary>
    internal static string ActorList(IEnumerable<string> names, int limit)
    {
        var groups = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count == 0) return "none";
        var shown = groups.Take(limit).Select(g =>
            "S_A_" + new string(g.Key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray()) +
            (g.Count() > 1 ? $" ×{g.Count()}" : ""));
        int more = groups.Skip(limit).Sum(g => g.Count());
        return string.Join(", ", shown) + (more > 0 ? $", +{more} more" : "");
    }

    /// <summary>Script types with their count and their time per frame, the slowest first.</summary>
    internal static string ScriptList(IEnumerable<string> types, IReadOnlyDictionary<string, double> milliseconds, int limit)
    {
        var groups = types.GroupBy(t => t).OrderByDescending(g => milliseconds.GetValueOrDefault(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (groups.Count == 0) return "none";
        var shown = groups.Take(limit).Select(g => $"{g.Key}.cs ×{g.Count()}" +
            (milliseconds.TryGetValue(g.Key, out double ms) ? $" {ms.ToString("0.00", CultureInfo.InvariantCulture)} ms" : ""));
        return string.Join(", ", shown) + (groups.Count > limit ? $", +{groups.Count - limit} more" : "");
    }

    /// <summary>The average and the worst frame of those the graph shows.</summary>
    internal static string Summary(IReadOnlyList<float> frames)
    {
        var real = frames.Where(f => f > 0f).ToList();
        if (real.Count == 0) return "no frame yet";
        float average = real.Average();
        return $"{1000f / average:0} FPS · {Number(average)} ms average · {Number(real.Max())} ms worst of {real.Count} frames";
    }

    internal static string Report(string summary, IEnumerable<(string Label, string Value)> rows, IEnumerable<LogEntry> errors)
    {
        var text = new StringBuilder("[Solcite debug]\n").Append(summary).Append('\n');
        foreach (var (label, value) in rows) text.Append(label).Append(" : ").Append(value).Append('\n');
        foreach (var entry in errors) text.Append(entry.Level).Append(' ').Append(entry.Time.ToString("HH:mm:ss")).Append(' ').Append(entry.Message).Append('\n');
        return text.ToString();
    }

    private static string Number(float value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    // ---- drawing ---------------------------------------------------------------------------------

    private void DrawPanel()
    {
        var g = _window.Ui.Gui;
        var view = _window.Viewport;
        float width = MathF.Min(Width, view.Width - 16f);
        if (width < 240f) return;
        float x = view.X + view.Width - width - 8f, y = view.Y + 8f;
        float inner = width - Pad * 2f, valueWidth = inner - LabelWidth;

        var lines = new List<(string Label, string Value, SKColor Color)>();
        if (Mode == DebugOverlayMode.Full)
        {
            foreach (var (label, value) in _rows)
            {
                string name = label;
                foreach (string part in Wrap(g, value, valueWidth))
                {
                    lines.Add((name, part, SKColors.White));
                    name = "";
                }
            }
            foreach (var entry in _errors)
                lines.Add(("", Fit(g, $"{entry.Level} {entry.Message.Split('\n')[0]}", inner),
                    entry.Level == "ERROR" ? new SKColor(255, 120, 110) : new SKColor(255, 200, 90)));
        }

        const float graphHeight = 34f, buttonHeight = 30f;
        float height = Pad * 2f + LineHeight;
        if (Mode == DebugOverlayMode.Full) height += graphHeight + 8f + lines.Count * LineHeight + buttonHeight;

        if (g.Begin("##solcitedebug", new UiRect(x, y, width, height), WindowFlags.Fixed | WindowFlags.NoBackground | WindowFlags.NoScroll | WindowFlags.ClickThrough))
        {
            g.PanelRect(new UiRect(x, y, width, height), new SKColor(16, 16, 18, 215), g.Theme.Rounding, SKColors.Transparent);
            float line = y + Pad;
            g.LabelRect(new UiRect(x + Pad, line, inner, LineHeight), "[Solcite debug]", new SKColor(255, 165, 30), TextSize, FontWeight.SemiBold, TextAlign.Left);
            string cpu = $"{_summary}  (CPU {Number(_window.UpdateMs + _window.InterfaceMs + _window.SceneMs)})";
            g.LabelRect(new UiRect(x + Pad + LabelWidth, line, valueWidth, LineHeight), cpu, SKColors.White, TextSize, FontWeight.Medium, TextAlign.Left);
            line += LineHeight;
            if (Mode == DebugOverlayMode.Full)
            {
                DrawGraph(g, new UiRect(x + Pad, line + 4f, inner, graphHeight));
                line += graphHeight + 8f;
                foreach (var (label, value, color) in lines)
                {
                    bool message = color != SKColors.White;
                    if (label.Length > 0)
                        g.LabelRect(new UiRect(x + Pad, line, LabelWidth, LineHeight), label, new SKColor(170, 170, 178), TextSize, FontWeight.Medium, TextAlign.Left);
                    float left = message ? x + Pad : x + Pad + LabelWidth;
                    g.LabelRect(new UiRect(left, line, message ? inner : valueWidth, LineHeight), value, color, TextSize, FontWeight.Regular, TextAlign.Left);
                    line += LineHeight;
                }
            }
        }
        g.End();

        if (Mode != DebugOverlayMode.Full) return;
        // A window of its own, only as large as the button, so that the rest of the panel lets clicks through
        var button = new UiRect(x + Pad, y + height - Pad - 24f, 200f, 28f);
        if (g.Begin("##solcitedebugcopy", button, WindowFlags.Fixed | WindowFlags.NoBackground | WindowFlags.NoScroll))
        {
            if (g.Button(_copied.IsRunning && _copied.Elapsed.TotalSeconds < 1.5 ? "Copied" : "Copy report (Shift+F3)", 184f)) Copy();
        }
        g.End();
    }

    /// <summary>One bar per frame, scaled to 33 ms; the line is 16.7 ms (60 FPS).</summary>
    private void DrawGraph(Gui.Gui g, UiRect area)
    {
        const float top = 33.3f;
        float bar = area.Width / History;
        for (int i = 0; i < History; i++)
        {
            float ms = _frames[(_next + i) % History];
            if (ms <= 0f) continue;
            float h = MathF.Max(1f, MathF.Min(ms / top, 1f) * area.Height);
            var color = ms <= 17.5f ? new SKColor(110, 210, 130) : ms <= top ? new SKColor(255, 190, 70) : new SKColor(255, 95, 85);
            g.PanelRect(new UiRect(area.X + i * bar, area.Y + area.Height - h, bar, h), color, 0f, SKColors.Transparent);
        }
        g.PanelRect(new UiRect(area.X, area.Y + area.Height * 0.5f, area.Width, 1f), new SKColor(255, 255, 255, 70), 0f, SKColors.Transparent);
    }

    private static IEnumerable<string> Wrap(Gui.Gui g, string text, float width)
    {
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && g.MeasureText(longer, TextSize) > width)
            {
                yield return line;
                line = word;
            }
            else line = longer;
        }
        yield return Fit(g, line, width);
    }

    private static string Fit(Gui.Gui g, string text, float width)
    {
        if (g.MeasureText(text, TextSize) <= width) return text;
        int length = text.Length;
        while (length > 0 && g.MeasureText(text[..length] + "…", TextSize) > width) length--;
        return text[..length] + "…";
    }
}
