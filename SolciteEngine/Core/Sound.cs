using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A sound you can play from code or place in the editor (<c>Sound sound;</c>): a .wav, .ogg or .mp3 file with a
/// volume, pitch, looping and, optionally, a place in the world that makes it louder when you are close and pans it
/// left or right. Add it to the scene (<c>scene.Add(sound)</c>) so it is saved with the map, and start it with
/// <see cref="Play()"/>; <see cref="PlayOnStart"/> starts it when the game starts.
/// </summary>
/// <example>
/// <code>
/// var rainSound = new Sound("Assets/Sounds/rain.ogg") { Loop = true, Volume = 0.6f, PlayOnStart = true };
/// scene.Add(rainSound);
/// // a 3D sound that follows an object
/// scene.Add(new Sound("Assets/Sounds/engine.wav") { Loop = true, Spatial = true, Follow = car, PlayOnStart = true });
/// // a one-off
/// Sound.PlayOnce("Assets/Sounds/click.wav");
/// </code>
/// </example>
public sealed class Sound : IDisposable
{
    private string _file = "";
    private SoundData? _data;
    private bool _dataTried;
    private Vector3 _lastPosition;
    private bool _moved;
    private float _sinceRay = 1f;
    private float _px, _py, _pz;
    private bool _autoStarted;

    // Mixer state (touched by the audio thread; see AudioEngine)
    internal double Cursor;                 // position in the file, in seconds
    internal int Serial;                    // changes on play, stop and seek
    internal volatile bool Active;          // being mixed (playing or paused)
    internal volatile bool IsPausedFlag;
    internal float VolumeFactor = 1f, PitchFactor = 1f;   // this play's random variation
    internal Vector3 Velocity;              // for the Doppler effect
    internal volatile bool Blocked;         // something solid stands between it and the listener
    internal float FadeGain = 1f, FadeTarget = 1f, FadeRate;
    internal bool StopAfterFade;
    internal bool Transient;                // a one-shot made by PlayOnce: removed when it ends

    public Sound() { }

    public Sound(string file) => File = file;

    public string Name { get; set; } = "Sound";

    /// <summary>Asset path ("Assets/Sounds/rain.ogg") or absolute path of a .wav, .ogg or .mp3 file.</summary>
    public string File
    {
        get => _file;
        set
        {
            if (_file == value) return;
            bool wasPlaying = IsPlaying;
            if (Active) Stop();
            _file = value ?? "";
            _data = null;
            _dataTried = false;
            if (wasPlaying) Play();
        }
    }

    /// <summary>A disabled sound is silent and cannot be started.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Loudness, 0 (silent) to 1 (as recorded); above 1 boosts.</summary>
    public float Volume { get; set; } = 1f;

    /// <summary>Speed and pitch, 1 = normal, 2 = twice as fast and an octave higher.</summary>
    public float Pitch { get; set; } = 1f;

    /// <summary>Which volume it follows (<see cref="SetBusVolume"/>).</summary>
    public SoundBus Bus { get; set; }

    /// <summary>
    /// When more than 64 sounds play, the ones with the highest priority are heard, then the loudest; the others go on
    /// silently and come back when there is room.
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// Other files for the same sound (footsteps, impacts): each <see cref="Play()"/> picks one of <see cref="File"/>
    /// and these at random, never the same twice in a row.
    /// </summary>
    /// <example><code>step.Variations.Add("Assets/Sounds/step2.wav");</code></example>
    public List<string> Variations { get; } = new();

    /// <summary>Each play is faster or slower by up to this much at random (0.1 = ±10 %).</summary>
    public float PitchVariation { get; set; }

    /// <summary>Each play is quieter by up to this much at random (0.2 = down to 80 %).</summary>
    public float VolumeVariation { get; set; }

    /// <summary>Starts over when it reaches the end.</summary>
    public bool Loop { get; set; }

    /// <summary>Starts by itself when the game starts (in the editor: when you press Play), and stops when it ends.</summary>
    public bool PlayOnStart { get; set; }

    /// <summary>True: the sound comes from <see cref="Position"/> (or <see cref="Follow"/>): it fades with distance and pans.</summary>
    public bool Spatial { get; set; }

    /// <summary>Where a spatial sound is in the world.</summary>
    public Vector3 Position
    {
        get => new(_px, _py, _pz);
        set { _px = value.X; _py = value.Y; _pz = value.Z; }
    }

    /// <summary>Inside this distance a spatial sound is at full volume.</summary>
    public float MinDistance { get; set; } = 2f;

    /// <summary>Beyond this distance a spatial sound can no longer be heard.</summary>
    public float MaxDistance { get; set; } = 40f;

    /// <summary>How a spatial sound gets quieter from <see cref="MinDistance"/> to <see cref="MaxDistance"/>.</summary>
    public SoundFalloff Falloff { get; set; }

    /// <summary>The pitch change of a spatial sound and the player moving past each other: 0 = none, 1 = as in real life.</summary>
    public float Doppler { get; set; }

    /// <summary>A spatial sound is muffled when something solid (a collider) stands between it and the camera.</summary>
    public bool Occlusion { get; set; }

    /// <summary>A spatial sound that sticks to this object (it moves with it every frame). <see cref="AttachTo"/> sets it.</summary>
    public GameObject? Follow { get; set; }

    /// <summary>Where the sound sits in the followed object's own coordinates (zero = at the object's origin).</summary>
    public Vector3 FollowOffset { get; set; }

    /// <summary>Attaches the sound to <paramref name="obj"/> where it is now, so it moves with it; null detaches it.</summary>
    public void AttachTo(GameObject? obj)
    {
        Follow = obj;
        if (obj != null) FollowOffset = Light.ToLocal(obj, Position);
    }

    // ---- state -----------------------------------------------------------------------------------

    public bool IsPlaying => Active && !IsPausedFlag;
    public bool IsPaused => Active && IsPausedFlag;

    /// <summary>Length of the file in seconds (0 if it could not be loaded).</summary>
    public float Length => (float)(Data?.Duration ?? 0.0);

    /// <summary>How far into the file the sound is, in seconds.</summary>
    public float Time => (float)Cursor;

    /// <summary>The file this play uses (one of <see cref="Variations"/>), loaded or ready to be streamed; null if unreadable.</summary>
    internal SoundData? Data
    {
        get
        {
            if (_data == null && !_dataTried)
            {
                _dataTried = true;
                _data = SoundData.Load(_file);
            }
            return _data;
        }
    }

    private void Choose()
    {
        VolumeFactor = 1f - Random.Shared.NextSingle() * Math.Clamp(VolumeVariation, 0f, 1f);
        PitchFactor = 1f + (Random.Shared.NextSingle() * 2f - 1f) * Math.Clamp(PitchVariation, 0f, 0.9f);
        if (Variations.Count == 0) return;

        var files = Variations.Prepend(_file).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var others = files.Where(f => SoundData.Load(f) != _data).ToList();
        if (others.Count == 0) others = files;
        if (others.Count == 0) return;
        _data = SoundData.Load(others[Random.Shared.Next(others.Count)]);
        _dataTried = true;
    }

    // ---- control ---------------------------------------------------------------------------------

    /// <summary>Starts from the beginning (or continues if it was paused).</summary>
    /// <example>
    /// <code>
    /// var click = new Sound("Assets/Sounds/click.wav");
    /// scene.Add(click);
    /// click.Play();
    /// </code>
    /// </example>
    public void Play()
    {
        if (!Enabled) return;
        if (Active && IsPausedFlag) { Resume(); return; }
        Choose();
        if (Data == null) return;
        Cursor = 0;
        FadeGain = FadeTarget = 1f;
        FadeRate = 0f;
        StopAfterFade = false;
        Blocked = false;
        _sinceRay = 1f;   // look for a wall right away
        AudioEngine.Start(this);
    }

    /// <summary>Starts from the beginning and fades in over <paramref name="fadeInSeconds"/>.</summary>
    public void Play(float fadeInSeconds)
    {
        Play();
        if (Active && fadeInSeconds > 0f)
        {
            FadeGain = 0f;
            FadeTo(1f, fadeInSeconds);
        }
    }

    public void Pause()
    {
        if (Active) IsPausedFlag = true;
    }

    public void Resume() => IsPausedFlag = false;

    public void Stop()
    {
        if (!Active) return;
        AudioEngine.Stop(this);
    }

    /// <summary>Fades the loudness multiplier to <paramref name="target"/> (0..1) over a number of seconds; stops the sound at 0 when asked.</summary>
    public void FadeTo(float target, float seconds, bool stopWhenSilent = false)
    {
        FadeTarget = Math.Clamp(target, 0f, 1f);
        FadeRate = seconds <= 0f ? 1000f : Math.Abs(FadeTarget - FadeGain) / seconds;
        StopAfterFade = stopWhenSilent && FadeTarget <= 0f;
    }

    /// <summary>Fades out over <paramref name="seconds"/>, then stops.</summary>
    public void FadeOut(float seconds) => FadeTo(0f, seconds, stopWhenSilent: true);

    /// <summary>Jumps to a time in the file.</summary>
    public void Seek(float seconds)
    {
        if (Data is { } data) AudioEngine.Seek(this, Math.Clamp(seconds, 0.0, data.Duration));
    }

    /// <summary>Plays a file once, fire and forget (no object to keep). <paramref name="at"/> makes it a 3D sound.</summary>
    public static Sound? PlayOnce(string file, float volume = 1f, Vector3? at = null, float pitch = 1f, SoundBus bus = SoundBus.Effects)
    {
        var sound = new Sound(file) { Volume = volume, Pitch = pitch, Bus = bus, Transient = true, Name = System.IO.Path.GetFileNameWithoutExtension(file) };
        if (at is { } position)
        {
            sound.Spatial = true;
            sound.Position = position;
        }
        sound.Play();
        return sound.Active ? sound : null;
    }

    /// <summary>The volume of one group of sounds (music, effects...), 1 = as set on each sound.</summary>
    public static void SetBusVolume(SoundBus bus, float volume) => AudioEngine.SetBusVolume(bus, volume);

    public static float GetBusVolume(SoundBus bus) => AudioEngine.BusVolume(bus);

    /// <summary>Binaural 3D (HRTF) for a player wearing headphones: sounds are heard behind and above too. Off by default.</summary>
    public static bool Headphones
    {
        get => AudioEngine.Headphones;
        set => AudioEngine.Headphones = value;
    }

    /// <summary>The master volume of the whole game, 0..1.</summary>
    public static float MasterVolume
    {
        get => AudioEngine.MasterVolume;
        set => AudioEngine.MasterVolume = Math.Clamp(value, 0f, 2f);
    }

    // ---- scene -----------------------------------------------------------------------------------

    /// <summary>Called by the scene every frame: follows its object and handles <see cref="PlayOnStart"/>.</summary>
    internal void Update(Scene scene, float deltaTime = 0f)
    {
        if (Follow is { IsDestroyed: false } target) Position = Light.ToWorld(target, FollowOffset);

        if (deltaTime > 1e-5f)
        {
            var velocity = _moved ? (Position - _lastPosition) / deltaTime : Vector3.Zero;
            Velocity = velocity.Length > 150f ? Vector3.Zero : velocity;   // a jump that far is not a movement
            _lastPosition = Position;
            _moved = true;
        }

        // a few times a second is enough to notice a wall
        if (Occlusion && Spatial && IsPlaying && (_sinceRay += deltaTime) >= 0.15f)
        {
            _sinceRay = 0f;
            var toListener = AudioEngine.CurrentListener.Position - Position;
            float distance = toListener.Length;
            Blocked = distance > 1f && scene.PhysicsRaycast(Position, toListener / distance, distance - 0.75f, out _, Follow);
        }

        if (scene.Simulate)
        {
            if (PlayOnStart && !_autoStarted)
            {
                _autoStarted = true;
                Play();
            }
        }
        else if (_autoStarted)
        {
            _autoStarted = false;
            Stop();   // the editor stopped playing: silence what the game started
        }

        if (!Enabled && Active) Stop();
    }

    public void Dispose() => Stop();
}
