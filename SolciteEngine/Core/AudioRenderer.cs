using OpenTK.Mathematics;
using SolciteEngine.Utils;
using Al = SolciteEngine.Core.OpenAl;

namespace SolciteEngine.Core;

/// <summary>
/// Turns the playing sounds into samples with OpenAL Soft. It mixes into memory (a "loopback" device), so the engine
/// keeps its own way to the sound card and a test can hear what a player would. Loudness with distance, priorities and
/// the Doppler effect are decided here; OpenAL does the resampling, the 3D panning (binaural with headphones), the
/// filters and the reverb. One thread at a time.
/// </summary>
internal sealed unsafe class AudioRenderer : IDisposable
{
    /// <summary>How many sounds are heard at once; beyond that the least important ones play on silently.</summary>
    public const int MaxVoices = 64;

    private const int StreamBuffers = 6, StreamFrames = 4096;
    private const float SpeedOfSound = 343f;

    /// <summary>OpenAL spreads a centred mono sound over both ears below full level: this brings it back to the recorded one.</summary>
    private const float SpatialLevel = 1.4142f;

    private sealed class Voice
    {
        public uint Source;
        public int Serial = -1;
        public bool Spatial, Started;
        public float Occlusion = -1f;
        public SoundData? Data;
        // streaming only
        public AudioDecoder? Decoder;
        public readonly List<(uint buffer, double start)> Queue = new();
        public readonly Stack<uint> Free = new();
        public double DecodedTo;
        public bool Exhausted;
    }

    private readonly record struct Wanted(Sound Sound, int Serial, double Cursor, SoundData Data, float Gain, float Pitch);

    private readonly IntPtr _device, _context;
    private readonly uint _filter, _effect, _slot;
    private readonly Dictionary<Sound, Voice> _voices = new();
    private readonly Dictionary<(AudioClip, bool mono), uint> _buffers = new();
    private readonly List<(Sound sound, int serial, double cursor)> _snapshot = new();
    private readonly List<Wanted> _wanted = new();
    private readonly HashSet<Sound> _heard = new();
    private readonly List<Sound> _gone = new();
    private float[] _decoded = Array.Empty<float>(), _mono = Array.Empty<float>();
    private bool _headphones;
    private SoundEnvironment _kind;
    private float _amount;

    public AudioRenderer()
    {
        Al.Load();
        _device = Al.LoopbackOpenDevice(null);
        if (_device == IntPtr.Zero) throw new InvalidOperationException("OpenAL Soft could not open its mixing device.");
        _headphones = AudioEngine.Headphones;
        var attributes = Attributes(_headphones);
        fixed (int* list = attributes) _context = Al.CreateContext(_device, list);
        if (_context == IntPtr.Zero || Al.MakeContextCurrent(_context) == 0)
        {
            Al.CloseDevice(_device);
            throw new InvalidOperationException("OpenAL Soft could not create its mixer.");
        }

        uint id;
        Al.GenFilters(1, &id); _filter = id;
        Al.Filteri(_filter, Al.FilterType, Al.FilterLowPass);
        Al.GenEffects(1, &id); _effect = id;
        Al.Effecti(_effect, Al.EffectType, Al.EffectReverb);
        Al.GenEffectSlots(1, &id); _slot = id;
        Al.EffectSlotf(_slot, Al.EffectSlotGain, 0f);
    }

    private static int[] Attributes(bool headphones) => new[]
    {
        Al.FormatChannels, Al.StereoSoft, Al.FormatType, Al.FloatSoft, Al.Frequency, AudioClip.SampleRate,
        Al.Hrtf, headphones ? 1 : 0, Al.OutputLimiter, 0, Al.MaxAuxiliarySends, 1,
        Al.MonoSources, 128, Al.StereoSources, 128, 0,
    };

    /// <summary>Mixes the next <c>output.Length / 2</c> stereo frames of everything that plays.</summary>
    public void Render(float[] output)
    {
        int frames = output.Length / 2;
        float dt = frames / (float)AudioClip.SampleRate;

        if (_headphones != AudioEngine.Headphones)
        {
            _headphones = AudioEngine.Headphones;
            var attributes = Attributes(_headphones);
            fixed (int* list = attributes) Al.ResetDevice(_device, list);
        }
        UpdateEnvironment(dt);

        var listener = AudioEngine.CurrentListener;
        Gather(dt, listener);

        if (_wanted.Count > MaxVoices)
            _wanted.Sort((a, b) => a.Sound.Priority != b.Sound.Priority ? b.Sound.Priority.CompareTo(a.Sound.Priority) : b.Gain.CompareTo(a.Gain));

        _heard.Clear();
        for (int i = 0; i < _wanted.Count && i < MaxVoices; i++) _heard.Add(_wanted[i].Sound);

        // free the sources of what stopped, was paused or lost its place before asking for new ones
        _gone.Clear();
        foreach (var sound in _voices.Keys)
            if (!_heard.Contains(sound)) _gone.Add(sound);
        foreach (var sound in _gone) Release(sound);

        for (int i = 0; i < _wanted.Count; i++)
        {
            if (i < MaxVoices) Prepare(_wanted[i], listener, dt);
            else Advance(_wanted[i], dt);
        }

        fixed (float* samples = output) Al.RenderSamples(_device, samples, frames);

        for (int i = 0; i < _wanted.Count && i < MaxVoices; i++) Follow(_wanted[i]);
        Al.GetError();   // nothing to do about it, but it must not stick
    }

    /// <summary>What wants to be heard now, with how loud and how fast; fades move on here.</summary>
    private void Gather(float dt, AudioEngine.Listener listener)
    {
        AudioEngine.Snapshot(_snapshot);
        _wanted.Clear();
        float master = MathF.Max(AudioEngine.MasterVolume, 0f);

        foreach (var (sound, serial, cursor) in _snapshot)
        {
            if (sound.IsPausedFlag) continue;
            if (sound.Data is not { } data)
            {
                AudioEngine.Stop(sound);
                continue;
            }

            if (sound.FadeGain != sound.FadeTarget)
            {
                float step = sound.FadeRate * dt;
                sound.FadeGain = MathF.Abs(sound.FadeTarget - sound.FadeGain) <= step
                    ? sound.FadeTarget
                    : sound.FadeGain + MathF.Sign(sound.FadeTarget - sound.FadeGain) * step;
                if (sound.FadeGain <= 0f && sound.StopAfterFade)
                {
                    AudioEngine.Stop(sound);
                    continue;
                }
            }

            float gain = MathF.Max(sound.Volume, 0f) * sound.VolumeFactor * AudioEngine.BusVolume(sound.Bus) * master * sound.FadeGain;
            float pitch = sound.Pitch * sound.PitchFactor;
            if (sound.Spatial)
            {
                var offset = sound.Position - listener.Position;
                float distance = offset.Length;
                gain *= Attenuation(sound, distance);

                if (sound.Doppler > 0f && distance > 1e-3f)
                {
                    var towards = offset / distance;   // from the listener to the sound
                    float listenerCloses = Vector3.Dot(listener.Velocity, towards) * sound.Doppler;
                    float soundCloses = -Vector3.Dot(sound.Velocity, towards) * sound.Doppler;
                    pitch *= (SpeedOfSound + Math.Clamp(listenerCloses, -SpeedOfSound * 0.5f, SpeedOfSound * 0.5f))
                             / (SpeedOfSound - Math.Clamp(soundCloses, -SpeedOfSound * 0.5f, SpeedOfSound * 0.5f));
                }
            }
            _wanted.Add(new Wanted(sound, serial, cursor, data, gain, Math.Clamp(pitch, 0.1f, 8f)));
        }
    }

    internal static float Attenuation(Sound sound, float distance)
    {
        float min = MathF.Max(sound.MinDistance, 0.01f);
        float max = MathF.Max(sound.MaxDistance, min + 0.01f);
        float linear = Math.Clamp((max - distance) / (max - min), 0f, 1f);
        return sound.Falloff switch
        {
            SoundFalloff.Linear => linear,
            SoundFalloff.Smooth => linear * linear * (3f - 2f * linear),
            _ => min / MathF.Max(distance, min) * Math.Clamp((max - distance) / (max * 0.25f), 0f, 1f),
        };
    }

    /// <summary>A sound with no voice keeps its time, so it comes back where it should be.</summary>
    private static void Advance(in Wanted wanted, float dt)
    {
        double cursor = wanted.Cursor + dt * wanted.Pitch;
        double duration = wanted.Data.Duration;
        bool ended = false;
        if (cursor >= duration)
        {
            if (wanted.Sound.Loop && duration > 0) cursor %= duration;
            else ended = true;
        }
        AudioEngine.Report(wanted.Sound, wanted.Serial, cursor, ended);
    }

    private void Prepare(in Wanted wanted, AudioEngine.Listener listener, float dt)
    {
        var sound = wanted.Sound;
        bool spatial = sound.Spatial;
        if (_voices.TryGetValue(sound, out var voice) && (voice.Serial != wanted.Serial || voice.Spatial != spatial))
        {
            Release(sound);
            voice = null;
        }

        if (voice == null)
        {
            voice = Create(wanted);
            if (voice == null) return;
            _voices[sound] = voice;
        }

        uint source = voice.Source;
        Al.Sourcef(source, Al.Pitch, wanted.Pitch);
        if (voice.Decoder == null) Al.Sourcei(source, Al.Looping, sound.Loop ? 1 : 0);
        Al.Sourcef(source, Al.Gain, wanted.Gain * (spatial ? SpatialLevel : 1f));

        if (spatial)
        {
            var offset = sound.Position - listener.Position;
            float distance = offset.Length;
            var direction = new Vector3(0f, 0f, -1f);
            if (distance > 1e-3f)
            {
                var forward = Vector3.Cross(listener.Up, listener.Right);
                var local = new Vector3(Vector3.Dot(offset, listener.Right), Vector3.Dot(offset, listener.Up),
                    -Vector3.Dot(offset, forward)) / distance;
                // inside the minimum distance the sound comes from less and less of a side
                var blended = Vector3.Lerp(direction, local, Math.Clamp(distance / MathF.Max(sound.MinDistance, 0.01f), 0f, 1f));
                direction = blended.LengthSquared > 1e-6f ? Vector3.Normalize(blended) : local;
            }
            Al.Source3f(source, Al.Position, direction.X, direction.Y, direction.Z);
        }

        // muffled behind a wall and under water; the room's echo for the sounds of the world
        bool world = sound.Bus is SoundBus.Effects or SoundBus.Ambience or SoundBus.Voice;
        float occluded = spatial && sound.Occlusion && sound.Blocked ? 1f : 0f;
        voice.Occlusion = voice.Occlusion < 0f ? occluded : voice.Occlusion + Math.Clamp(occluded - voice.Occlusion, -dt * 6f, dt * 6f);
        float water = world && _kind == SoundEnvironment.Underwater ? _amount : 0f;
        Al.Filterf(_filter, Al.LowPassGain, MathHelper.Lerp(1f, 0.6f, voice.Occlusion) * MathHelper.Lerp(1f, 0.8f, water));
        Al.Filterf(_filter, Al.LowPassGainHf, MathHelper.Lerp(1f, 0.1f, voice.Occlusion) * MathHelper.Lerp(1f, 0.06f, water));
        Al.Sourcei(source, Al.DirectFilter, (int)_filter);
        bool echo = world && _amount > 0f;
        Al.Source3i(source, Al.AuxiliarySendFilter, echo ? (int)_slot : 0, 0, 0);

        if (voice.Decoder != null) Fill(voice, sound.Loop);
        if (!voice.Started)
        {
            Al.SourcePlay(source);
            voice.Started = true;
        }
        else if (voice.Decoder != null && voice.Queue.Count > 0 && State(source) != Al.Playing)
        {
            Al.SourcePlay(source);   // it ran dry for a moment
        }
    }

    private Voice? Create(in Wanted wanted)
    {
        var sound = wanted.Sound;
        var data = wanted.Data;
        var voice = new Voice { Serial = wanted.Serial, Spatial = sound.Spatial, Data = data };

        if (data.Clip == null)
        {
            try
            {
                voice.Decoder = AudioDecoder.Open(data.Path);
                double at = data.Duration > 0 && sound.Loop ? wanted.Cursor % data.Duration : wanted.Cursor;
                if (at > 0) voice.Decoder.Seek(at);
                voice.DecodedTo = at;
            }
            catch (Exception e)
            {
                Log.Warn($"Could not play sound '{data.Path}': {e.Message}");
                voice.Decoder?.Dispose();
                AudioEngine.Stop(sound);
                return null;
            }
        }

        uint source;
        Al.GenSources(1, &source);
        voice.Source = source;
        Al.Sourcei(source, Al.SourceRelative, 1);
        Al.Sourcef(source, Al.RolloffFactor, 0f);   // distance is in the gain
        Al.Sourcef(source, Al.MaxGain, 1000f);
        // music and other flat sounds go to the two ears as recorded
        if (!sound.Spatial) Al.Sourcei(source, Al.DirectChannels, 1);

        if (data.Clip is { } clip)
        {
            Al.Sourcei(source, Al.Buffer, (int)BufferOf(clip, sound.Spatial));
            int offset = (int)(wanted.Cursor * AudioClip.SampleRate);
            if (offset > 0 && offset < clip.Frames) Al.Sourcei(source, Al.SampleOffset, offset);
        }
        else
        {
            for (int i = 0; i < StreamBuffers; i++)
            {
                uint buffer;
                Al.GenBuffers(1, &buffer);
                voice.Free.Push(buffer);
            }
        }
        return voice;
    }

    /// <summary>Where the sound got to, and whether it is over.</summary>
    private void Follow(in Wanted wanted)
    {
        if (!_voices.TryGetValue(wanted.Sound, out var voice)) return;
        uint source = voice.Source;
        double cursor = wanted.Cursor;
        bool ended = false;

        if (voice.Decoder == null)
        {
            if (State(source) != Al.Playing) ended = true;
            else
            {
                int offset;
                Al.GetSourcei(source, Al.SampleOffset, &offset);
                cursor = offset / (double)AudioClip.SampleRate;
            }
        }
        else
        {
            int processed;
            Al.GetSourcei(source, Al.BuffersProcessed, &processed);
            for (; processed > 0 && voice.Queue.Count > 0; processed--)
            {
                uint buffer;
                Al.SourceUnqueueBuffers(source, 1, &buffer);
                voice.Queue.RemoveAt(0);
                voice.Free.Push(buffer);
            }

            if (voice.Queue.Count == 0) ended = voice.Exhausted;
            else
            {
                int offset;
                Al.GetSourcei(source, Al.SampleOffset, &offset);
                cursor = voice.Queue[0].start + offset / (double)voice.Decoder.Rate;
                if (voice.Data!.Duration > 0) cursor %= voice.Data.Duration;
            }
        }
        AudioEngine.Report(wanted.Sound, wanted.Serial, cursor, ended);
    }

    /// <summary>Decodes ahead of what a streamed sound is playing.</summary>
    private void Fill(Voice voice, bool loop)
    {
        var decoder = voice.Decoder!;
        if (loop) voice.Exhausted = false;
        int channels = decoder.Channels;
        if (_decoded.Length < StreamFrames * channels) _decoded = new float[StreamFrames * channels];

        while (!voice.Exhausted && voice.Free.Count > 0)
        {
            int frames = 0;
            try
            {
                frames = decoder.Read(_decoded, StreamFrames);
                if (frames == 0 && loop)
                {
                    decoder.Seek(0);
                    voice.DecodedTo = 0;
                    frames = decoder.Read(_decoded, StreamFrames);
                }
            }
            catch (Exception e)
            {
                Log.Warn($"Sound '{voice.Data!.Path}' stopped: {e.Message}");
            }
            if (frames == 0)
            {
                voice.Exhausted = true;
                break;
            }

            uint buffer = voice.Free.Pop();
            Upload(buffer, _decoded, frames, channels, decoder.Rate, voice.Spatial);
            Al.SourceQueueBuffers(voice.Source, 1, &buffer);
            voice.Queue.Add((buffer, voice.DecodedTo));
            voice.DecodedTo += frames / (double)decoder.Rate;
        }
    }

    private uint BufferOf(AudioClip clip, bool mono)
    {
        if (_buffers.TryGetValue((clip, mono), out uint buffer)) return buffer;
        Al.GenBuffers(1, &buffer);
        Upload(buffer, clip.Samples, clip.Frames, 2, AudioClip.SampleRate, mono);
        _buffers[(clip, mono)] = buffer;
        return buffer;
    }

    /// <summary>Fills a buffer with one channel (for a sound placed in the world) or two, whatever the file has.</summary>
    private void Upload(uint buffer, float[] samples, int frames, int channels, int rate, bool mono)
    {
        int wanted = mono ? 1 : 2;
        float[] data = samples;
        if (channels != wanted)
        {
            if (_mono.Length < frames * wanted) _mono = new float[frames * wanted];
            data = _mono;
            for (int f = 0; f < frames; f++)
            {
                float left = samples[f * channels];
                float right = channels > 1 ? samples[f * channels + 1] : left;
                if (mono) data[f] = (left + right) * 0.5f;
                else
                {
                    data[f * 2] = left;
                    data[f * 2 + 1] = right;
                }
            }
        }
        fixed (float* pointer = data)
            Al.BufferData(buffer, mono ? Al.FormatMonoFloat : Al.FormatStereoFloat, pointer, frames * wanted * sizeof(float), rate);
    }

    private static int State(uint source)
    {
        int state;
        Al.GetSourcei(source, Al.SourceState, &state);
        return state;
    }

    private void Release(Sound sound)
    {
        if (!_voices.Remove(sound, out var voice)) return;
        uint source = voice.Source;
        Al.SourceStop(source);
        Al.Sourcei(source, Al.Buffer, 0);   // lets go of the queue too
        Al.DeleteSources(1, &source);
        foreach (var buffer in voice.Queue.Select(q => q.buffer).Concat(voice.Free))
        {
            uint id = buffer;
            Al.DeleteBuffers(1, &id);
        }
        voice.Decoder?.Dispose();
    }

    // ---- the room around the player ---------------------------------------------------------------

    private void UpdateEnvironment(float dt)
    {
        var wanted = AudioEngine.CurrentEnvironment;
        // one room fades out before the next one comes in
        float target = wanted.Kind == _kind ? wanted.Amount : 0f;
        float before = _amount;
        _amount += Math.Clamp(target - _amount, -dt * 3f, dt * 3f);

        if (_amount <= 0f && wanted.Kind != _kind)
        {
            _kind = wanted.Kind;
            if (_kind != SoundEnvironment.None) SetReverb(_kind);
        }
        if (_amount != before) Al.EffectSlotf(_slot, Al.EffectSlotGain, _amount);
    }

    private void SetReverb(SoundEnvironment kind)
    {
        // density, diffusion, gain, high gain, decay (s), high decay ratio, early gain and delay, late gain and delay
        var p = kind switch
        {
            SoundEnvironment.Room => new[] { 0.43f, 1f, 0.32f, 0.59f, 0.6f, 0.67f, 0.3f, 0.008f, 1.1f, 0.01f },
            SoundEnvironment.Hall => new[] { 1f, 1f, 0.32f, 0.56f, 2.9f, 0.7f, 0.24f, 0.02f, 1f, 0.03f },
            SoundEnvironment.Cave => new[] { 1f, 1f, 0.35f, 0.9f, 4.2f, 0.9f, 0.5f, 0.015f, 0.9f, 0.022f },
            SoundEnvironment.Forest => new[] { 1f, 0.3f, 0.32f, 0.02f, 1.5f, 0.54f, 0.05f, 0.16f, 0.77f, 0.088f },
            _ => new[] { 0.36f, 1f, 0.32f, 0.01f, 1.5f, 0.1f, 0.6f, 0.007f, 1.3f, 0.011f },   // under water
        };
        Al.Effectf(_effect, Al.ReverbDensity, p[0]);
        Al.Effectf(_effect, Al.ReverbDiffusion, p[1]);
        Al.Effectf(_effect, Al.ReverbGain, p[2]);
        Al.Effectf(_effect, Al.ReverbGainHf, p[3]);
        Al.Effectf(_effect, Al.ReverbDecayTime, p[4]);
        Al.Effectf(_effect, Al.ReverbDecayHfRatio, p[5]);
        Al.Effectf(_effect, Al.ReverbReflectionsGain, p[6]);
        Al.Effectf(_effect, Al.ReverbReflectionsDelay, p[7]);
        Al.Effectf(_effect, Al.ReverbLateGain, p[8]);
        Al.Effectf(_effect, Al.ReverbLateDelay, p[9]);
        Al.EffectSloti(_slot, Al.EffectSlotEffect, (int)_effect);
    }

    public void Dispose()
    {
        Al.MakeContextCurrent(_context);
        foreach (var sound in _voices.Keys.ToList()) Release(sound);
        foreach (var buffer in _buffers.Values)
        {
            uint id = buffer;
            Al.DeleteBuffers(1, &id);
        }
        _buffers.Clear();
        uint item = _slot; Al.DeleteEffectSlots(1, &item);
        item = _effect; Al.DeleteEffects(1, &item);
        item = _filter; Al.DeleteFilters(1, &item);
        Al.MakeContextCurrent(IntPtr.Zero);
        Al.DestroyContext(_context);
        Al.CloseDevice(_device);
    }
}
