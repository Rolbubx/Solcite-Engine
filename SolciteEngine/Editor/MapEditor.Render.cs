using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>
/// Animation projects: the editor opens with a single script, <c>Sequenceur.cs</c>, on an object called "Sequenceur";
/// Play previews the film in real time and Render draws it frame by frame, slowly, at the size and quality set on the
/// script, into <c>renders/&lt;Output&gt;</c>.
/// </summary>
public sealed partial class MapEditor
{
    private const string SequencerName = "Sequenceur";

    /// <summary>Command-line overrides for <c>--render</c> (size, length, quality) applied on top of the script's settings.</summary>
    public RenderOverrides? RenderOverrides { get; set; }

    /// <summary>The Sequencer script of the open scenes' objects, or null if the project has none yet.</summary>
    public Sequencer? FindSequencer() =>
        _scenes.Prepend(Scene).Distinct().SelectMany(s => s.Traverse()).SelectMany(o => o.Scripts).OfType<Sequencer>().FirstOrDefault();

    /// <summary>
    /// An Animation project always has its Sequenceur: if the scene has none (a new project), an object carrying the
    /// script is added. Needs the scripts compiled.
    /// </summary>
    private void EnsureSequencer()
    {
        if (Paths is not { IsAnimation: true } || FindSequencer() != null) return;
        var type = Scripts.Types.FirstOrDefault(t => t.Name == SequencerName && typeof(Sequencer).IsAssignableFrom(t));
        if (type == null)
        {
            Say($"Scripts/{SequencerName}.cs is missing (or does not compile): an Animation project needs it.", error: true);
            return;
        }
        var holder = new GameObject(SolciteEngine.Utils.Primitives.Cube(0.3f), 0f, 3f, 0f) { Name = SequencerName, Visible = false, CastShadow = false };
        holder.AddScript(type);
        Scene.Add(holder);
        Say($"Added the '{SequencerName}' object: it holds Sequenceur.cs and the render settings (see its Inspector).");
    }

    /// <summary>Render: plays the film from the start in fixed steps, drawing every frame at full quality, then writes the video.</summary>
    public void RenderAnimation()
    {
        if (_window.Offline != null) return;
        if (Paths == null) { Say("Open a project first.", error: true); return; }
        if (Playing) Stop();

        if (!CompileScripts(announceSuccess: false)) { Say("Render not started: fix the script errors first.", error: true); return; }
        EnsureSequencer();
        var sequencer = FindSequencer();
        if (sequencer == null) { Say($"No '{SequencerName}' script in the scene: nothing to render.", error: true); return; }

        var settings = new OfflineRenderSettings
        {
            Width = sequencer.Width,
            Height = sequencer.Height,
            Fps = sequencer.Fps,
            Samples = sequencer.Samples,
            SuperSampling = sequencer.SuperSampling,
            Crf = sequencer.Crf,
        };
        RenderOverrides?.Apply(settings);
        settings.Frames = RenderOverrides?.Seconds is { } seconds
            ? (int)MathF.Round(seconds * settings.Fps)
            : (int)MathF.Round(sequencer.Duration * settings.Fps);

        string name = string.IsNullOrWhiteSpace(sequencer.Output) ? "render.mp4" : Path.GetFileName(sequencer.Output.Trim());
        if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name += ".mp4";
        settings.OutputFile = Path.Combine(Paths.Renders, name);

        Play();   // snapshots the scene (Stop puts it back) and starts the scripts from the beginning
        _window.OfflineFinished = job =>
        {
            Stop();
            Say(job.Summary, error: job.Error != null || job.Cancelled);
        };
        var render = _window.StartOfflineRender(settings);
        Say($"Rendering {render.TotalFrames} frames ({settings.Width}x{settings.Height}, {settings.Samples} samples each). Esc cancels.");
    }
}
