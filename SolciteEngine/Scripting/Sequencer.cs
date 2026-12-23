using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// The base of an Animation project's one script (<c>Sequenceur.cs</c>). It holds the render settings (shown in the
/// editor's Inspector) and a clock that behaves the same while previewing (Play) and while rendering (Render): the
/// render steps the world by exactly 1/<see cref="Fps"/> second per frame, however long each frame takes to draw.
/// Override <see cref="Animate"/> and move the camera and the objects as a function of the time <c>t</c>.
/// </summary>
public abstract class Sequencer : Script
{
    // ---- Render settings (Inspector) ----------------------------------------------------------------

    /// <summary>Length of the film, in seconds.</summary>
    public float Duration = 8f;

    /// <summary>Frames per second of the film.</summary>
    public int Fps = 30;

    /// <summary>Size of the film in pixels.</summary>
    public int Width = 1920;
    public int Height = 1080;

    /// <summary>
    /// How many times every frame is drawn and averaged (anti-aliasing, soft shadows of the global illumination, clouds).
    /// More is smoother and slower: the render takes its time on purpose.
    /// </summary>
    public int Samples = 8;

    /// <summary>1 draws at the film's size; 2 draws at twice the size and shrinks it (sharper edges, four times slower).</summary>
    public int SuperSampling = 1;

    /// <summary>The video's file name, written into the project's <c>renders</c> folder.</summary>
    public string Output = "render.mp4";

    /// <summary>Quality of the h264 video: 0 is lossless, 18 looks perfect, 28 is small. Lower is better and bigger.</summary>
    public int Crf = 14;

    /// <summary>While previewing with Play: start again when the film ends.</summary>
    public bool Loop = true;

    // ---- Clock ---------------------------------------------------------------------------------------

    /// <summary>Seconds into the film, as of the frame being drawn (0 on the first frame).</summary>
    public float Time { get; private set; }

    /// <summary>0 at the start of the film, 1 at its end.</summary>
    public float Progress => Duration <= 0f ? 1f : Math.Clamp(Time / Duration, 0f, 1f);

    /// <summary>True while a Render is running (not while previewing).</summary>
    public bool IsRendering => Self.Scene?.Game?.IsRendering ?? false;

    /// <summary>Number of frames the film has.</summary>
    public int FrameCount => Math.Max(1, (int)MathF.Round(Duration * Math.Max(1, Fps)));

    /// <summary>The camera the film is shot with.</summary>
    protected Camera Cam => Game.Camera;

    /// <summary>Jumps the film's clock to <paramref name="t"/> seconds (to test a shot without playing what comes before).</summary>
    protected void Seek(float t) => Time = Math.Max(0f, t);

    /// <summary>Called once per frame with the time in seconds: move the camera and the objects here.</summary>
    public abstract void Animate(float t);

    public override void OnStart()
    {
        Time = 0f;
        Game.FreeCamera = false;   // the film's camera is moved by Animate, not by WASD
    }

    public override void OnUpdate(float deltaTime)
    {
        // The frame is drawn for the current Time; the clock moves on afterwards, so the first frame is t = 0.
        Animate(Time);
        Time += deltaTime;
        if (!IsRendering && Loop && Duration > 0f && Time > Duration) Time -= Duration;
    }

    // ---- Helpers for Animate -------------------------------------------------------------------------

    /// <summary>Eases from 0 to 1 between <paramref name="from"/> and <paramref name="to"/> (slow start, slow end).</summary>
    public static float Smooth(float t, float from = 0f, float to = 1f) =>
        SmoothStep01(Math.Clamp((t - from) / MathF.Max(to - from, 1e-5f), 0f, 1f));

    private static float SmoothStep01(float x) => x * x * (3f - 2f * x);

    /// <summary>Position on a path through <paramref name="keys"/> (time, value) at time <paramref name="t"/>, smooth between keys.</summary>
    public static Vector3 Path(float t, params (float time, Vector3 value)[] keys)
    {
        if (keys.Length == 0) return Vector3.Zero;
        if (t <= keys[0].time) return keys[0].value;
        for (int i = 1; i < keys.Length; i++)
        {
            if (t > keys[i].time) continue;
            float k = Smooth(t, keys[i - 1].time, keys[i].time);
            return Vector3.Lerp(keys[i - 1].value, keys[i].value, k);
        }
        return keys[^1].value;
    }

    /// <summary>Shoots from <paramref name="position"/> looking at <paramref name="target"/>.</summary>
    protected void Shoot(Vector3 position, Vector3 target, float fov = 60f)
    {
        var camera = Cam;
        camera.Position = position;
        camera.LookAt(target);
        camera.Fov = fov;
    }
}
