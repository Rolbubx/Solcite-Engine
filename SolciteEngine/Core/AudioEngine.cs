using System.Runtime.InteropServices;
using SDL;
using SolciteEngine.Utils;
using OpenTK.Mathematics;
using static SDL.SDL3;

namespace SolciteEngine.Core;

/// <summary>
/// What plays behind <see cref="Sound"/>: a background thread has OpenAL Soft mix every playing sound (see
/// <see cref="AudioRenderer"/>) and streams the result to the sound card: through winmm on Windows, and through SDL3
/// (which the engine already ships for controllers) on Linux (PipeWire, PulseAudio or ALSA) and macOS (Core Audio).
/// Like <see cref="ModelCache"/>, this is intentionally static.
/// </summary>
internal static unsafe class AudioEngine
{
    public const int FramesPerBuffer = 1024;   // ~23 ms
    private const int BufferCount = 4;

    private static readonly object Gate = new();
    private static readonly List<Sound> Playing = new();
    private static Thread? _thread;
    private static volatile bool _run;
    private static bool _failed;
    private static bool _sdlStarted;
    private static Listener _listener = new(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.Zero);
    private static readonly float[] BusVolumes = Enumerable.Repeat(1f, Enum.GetValues<SoundBus>().Length).ToArray();

    /// <summary>Where the player hears from.</summary>
    internal sealed record Listener(Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Velocity);

    /// <summary>The room around the player: what it is and how much of it (0..1).</summary>
    internal sealed record Environment(SoundEnvironment Kind, float Amount);

    private static Environment _environment = new(SoundEnvironment.None, 0f);

    /// <summary>Master volume of everything, 0..2.</summary>
    public static float MasterVolume { get; set; } = 1f;

    /// <summary>Binaural 3D for headphones (HRTF).</summary>
    public static volatile bool Headphones;

    /// <summary>For tests: nothing is sent to a sound card, the test renders the sounds itself.</summary>
    internal static bool Manual;

    public static float BusVolume(SoundBus bus) => BusVolumes[(int)bus];

    public static void SetBusVolume(SoundBus bus, float volume) => BusVolumes[(int)bus] = MathF.Max(volume, 0f);

    internal static Listener CurrentListener => _listener;
    internal static Environment CurrentEnvironment => _environment;

    /// <summary>
    /// Where the player hears from: the camera. <paramref name="deltaTime"/> gives its speed (for the Doppler effect);
    /// a jump faster than sound travels is a teleport, not a speed.
    /// </summary>
    public static void SetListener(Vector3 position, Vector3 right, Vector3? up = null, float deltaTime = 0f)
    {
        var velocity = deltaTime > 1e-5f ? (position - _listener.Position) / deltaTime : Vector3.Zero;
        if (velocity.Length > 150f) velocity = Vector3.Zero;
        _listener = new Listener(position, right, up ?? Vector3.UnitY, velocity);
    }

    public static void SetEnvironment(SoundEnvironment kind, float amount) =>
        _environment = new Environment(amount > 0f ? kind : SoundEnvironment.None, Math.Clamp(amount, 0f, 1f));

    public static void Start(Sound sound)
    {
        lock (Gate)
        {
            if (!sound.Active) Playing.Add(sound);
            sound.IsPausedFlag = false;
            sound.Active = true;
            sound.Serial++;
        }
        EnsureThread();
    }

    public static void Stop(Sound sound)
    {
        lock (Gate)
        {
            Playing.Remove(sound);
            sound.Active = false;
            sound.IsPausedFlag = false;
            sound.Cursor = 0;
            sound.Serial++;
        }
    }

    /// <summary>Moves a sound to a time in its file.</summary>
    public static void Seek(Sound sound, double seconds)
    {
        lock (Gate)
        {
            sound.Cursor = seconds;
            sound.Serial++;
        }
    }

    /// <summary>The mixer's note of where a sound got to, unless the game restarted, moved or stopped it meanwhile.</summary>
    internal static void Report(Sound sound, int serial, double cursor, bool ended)
    {
        lock (Gate)
        {
            if (sound.Serial != serial) return;
            if (ended) Stop(sound);
            else sound.Cursor = cursor;
        }
    }

    internal static void Snapshot(List<(Sound sound, int serial, double cursor)> into)
    {
        into.Clear();
        lock (Gate)
            foreach (var sound in Playing) into.Add((sound, sound.Serial, sound.Cursor));
    }

    public static void Shutdown()
    {
        _run = false;
        bool ended = _thread?.Join(500) ?? true;
        _thread = null;
        if (_sdlStarted && ended)   // never close SDL under a mixer that is still writing to it
        {
            SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
            _sdlStarted = false;
        }
        lock (Gate)
        {
            foreach (var sound in Playing) { sound.Active = false; sound.Cursor = 0; sound.Serial++; }
            Playing.Clear();
        }
    }

    private static void EnsureThread()
    {
        if (_run || _failed || Manual) return;
        ThreadStart run = RunWinMm;
        if (!OperatingSystem.IsWindows())
        {
            // opened here and not on the mixer thread: SDL wants to be started on the main thread, like the controllers
            var stream = OpenSdl();
            if (stream == null) return;
            run = () => RunSdl(stream);
        }
        _run = true;
        _thread = new Thread(run) { IsBackground = true, Name = "Audio mixer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    // ---- mixing ----------------------------------------------------------------------------------

    /// <summary>The OpenAL mixer, or null (with a warning) when its library cannot be used.</summary>
    private static AudioRenderer? CreateRenderer()
    {
        try
        {
            return new AudioRenderer();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            Fail(e.Message);
            return null;
        }
    }

    /// <summary>Linear below 0.9, then a smooth squeeze towards 1 so loud mixes do not crackle.</summary>
    private static short ToPcm(float x)
    {
        float a = MathF.Abs(x);
        if (a > 0.9f) a = 0.9f + 0.1f * MathF.Tanh((a - 0.9f) * 10f);
        return (short)(MathF.Sign(x) * a * 32700f);
    }

    /// <summary>Mixes the next buffer of everything that plays.</summary>
    private static void MixNext(AudioRenderer renderer, float[] mixed, short[] pcm)
    {
        renderer.Render(mixed);
        for (int i = 0; i < pcm.Length; i++) pcm[i] = ToPcm(mixed[i]);
    }

    private static void Fail(string? why)
    {
        Log.Warn($"Sound: no audio output device, sounds stay silent{(string.IsNullOrEmpty(why) ? "" : $" ({why})")}.");
        _failed = true;
    }

    // ---- SDL3 (Linux, macOS) ---------------------------------------------------------------------

    /// <summary>Opens the default output, which SDL keeps following when the player plugs in a headset. Null if there is none.</summary>
    private static SDL_AudioStream* OpenSdl()
    {
        try
        {
            SDL_SetHint(SDL_HINT_APP_NAME, AppDomain.CurrentDomain.FriendlyName);   // the name in the system's volume mixer
            SDL_SetHint(SDL_HINT_AUDIO_DEVICE_STREAM_ROLE, "Game"u8);
            if (!_sdlStarted && !SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO))
            {
                Fail(SDL_GetError());
                return null;
            }
            _sdlStarted = true;

            var spec = new SDL_AudioSpec { format = SDL_AUDIO_S16, channels = 2, freq = AudioClip.SampleRate };
            var stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, IntPtr.Zero);
            if (stream == null) Fail(SDL_GetError());
            return stream;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            Fail(e.Message);
            return null;
        }
    }

    private static void RunSdl(SDL_AudioStream* stream)
    {
        var mixed = new float[FramesPerBuffer * 2];
        var pcm = new short[FramesPerBuffer * 2];
        AudioRenderer? renderer = null;
        int bufferBytes = pcm.Length * sizeof(short);

        try
        {
            renderer = CreateRenderer();
            if (renderer == null) return;
            bool playing = false;
            while (_run)
            {
                // the device empties the queue at its own pace: keep it as full as the winmm one
                while (_run && SDL_GetAudioStreamQueued(stream) <= bufferBytes * (BufferCount - 1))
                {
                    MixNext(renderer, mixed, pcm);
                    bool queued;
                    fixed (short* data = pcm) queued = SDL_PutAudioStreamData(stream, (IntPtr)data, bufferBytes);
                    if (queued) continue;
                    Fail(SDL_GetError());
                    return;
                }
                if (!playing) playing = SDL_ResumeAudioStreamDevice(stream);
                Thread.Sleep(4);
            }
        }
        finally
        {
            renderer?.Dispose();
            SDL_DestroyAudioStream(stream);   // closes the device with it
            _run = false;
        }
    }

    // ---- winmm (Windows) -------------------------------------------------------------------------

    private static void RunWinMm()
    {
        var format = new WaveFormat
        {
            FormatTag = 1, Channels = 2, SamplesPerSec = AudioClip.SampleRate, BitsPerSample = 16,
            BlockAlign = 4, AvgBytesPerSec = AudioClip.SampleRate * 4, ExtraSize = 0,
        };

        if (WinMm.waveOutOpen(out var device, 0xFFFFFFFF, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
        {
            Fail(null);
            _run = false;
            return;
        }

        int dataBytes = FramesPerBuffer * 4;
        int headerSize = Marshal.SizeOf<WaveHeader>();
        var headers = new IntPtr[BufferCount];
        var data = new IntPtr[BufferCount];
        var mixed = new float[FramesPerBuffer * 2];
        var pcm = new short[FramesPerBuffer * 2];
        var renderer = CreateRenderer();
        if (renderer == null)
        {
            WinMm.waveOutClose(device);
            _run = false;
            return;
        }

        void Fill(int index)
        {
            MixNext(renderer, mixed, pcm);
            Marshal.Copy(pcm, 0, data[index], pcm.Length);
        }

        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                data[i] = Marshal.AllocHGlobal(dataBytes);
                headers[i] = Marshal.AllocHGlobal(headerSize);
                Marshal.StructureToPtr(new WaveHeader { Data = data[i], BufferLength = (uint)dataBytes }, headers[i], false);
                WinMm.waveOutPrepareHeader(device, headers[i], (uint)headerSize);
                Fill(i);
                WinMm.waveOutWrite(device, headers[i], (uint)headerSize);
            }

            int flagsOffset = (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags));
            while (_run)
            {
                bool wrote = false;
                for (int i = 0; i < BufferCount; i++)
                {
                    if ((Marshal.ReadInt32(headers[i], flagsOffset) & 1) == 0) continue;   // WHDR_DONE
                    Fill(i);
                    WinMm.waveOutWrite(device, headers[i], (uint)headerSize);
                    wrote = true;
                }
                if (!wrote) Thread.Sleep(4);
            }
        }
        finally
        {
            renderer.Dispose();
            WinMm.waveOutReset(device);
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] != IntPtr.Zero)
                {
                    WinMm.waveOutUnprepareHeader(device, headers[i], (uint)headerSize);
                    Marshal.FreeHGlobal(headers[i]);
                }
                if (data[i] != IntPtr.Zero) Marshal.FreeHGlobal(data[i]);
            }
            WinMm.waveOutClose(device);
            _run = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    private static class WinMm
    {
        [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr device, uint id, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr device);
    }
}
