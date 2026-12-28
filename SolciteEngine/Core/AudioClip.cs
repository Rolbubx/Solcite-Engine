using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// A decoded sound file: stereo float samples at the mixer's sample rate. Reads .wav (8/16/24/32-bit PCM and float),
/// .ogg (Vorbis) and .mp3. Loaded once per file and shared by every <see cref="Sound"/> that plays it.
/// </summary>
public sealed class AudioClip
{
    /// <summary>The mixer's sample rate; every clip is converted to it when it is loaded.</summary>
    public const int SampleRate = 44100;

    public static readonly string[] Extensions = { ".wav", ".ogg", ".mp3" };

    private static readonly Dictionary<string, AudioClip?> Cache = new(StringComparer.OrdinalIgnoreCase);

    private AudioClip(string path, float[] samples)
    {
        Path = path;
        Samples = samples;
    }

    public string Path { get; }

    /// <summary>Interleaved left/right samples, -1..1.</summary>
    public float[] Samples { get; }

    public int Frames => Samples.Length / 2;

    public float Duration => Frames / (float)SampleRate;

    public static bool IsAudioFile(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads (or fetches from the cache) the file at an asset path or absolute path. Null if it cannot be read.</summary>
    public static AudioClip? Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full = ModelCache.ResolvePath(path);
        lock (Cache)
        {
            if (Cache.TryGetValue(full, out var cached)) return cached;
        }

        AudioClip? clip = null;
        try
        {
            if (!File.Exists(full)) throw new FileNotFoundException("File not found.", full);
            var (samples, channels, rate) = Decode(full);
            clip = new AudioClip(full, ToMixerFormat(samples, channels, rate));
            Log.Info($"Loaded sound '{path}' ({clip.Duration:0.0#} s).");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
                                      or ArgumentException or FormatException)
        {
            Log.Warn($"Could not load sound '{path}': {e.Message}");
        }

        lock (Cache) Cache[full] = clip;
        return clip;
    }

    // ---- decoding --------------------------------------------------------------------------------

    private static (float[] samples, int channels, int rate) Decode(string file)
    {
        using var decoder = AudioDecoder.Open(file);
        int channels = Math.Max(decoder.Channels, 1);
        var all = new List<float>();
        var buffer = new float[16384 * channels];
        int frames;
        while ((frames = decoder.Read(buffer, 16384)) > 0)
            all.AddRange(new ArraySegment<float>(buffer, 0, frames * channels));
        return (all.ToArray(), channels, decoder.Rate);
    }

    /// <summary>Makes any channel count stereo and resamples to <see cref="SampleRate"/> (linear interpolation).</summary>
    private static float[] ToMixerFormat(float[] samples, int channels, int rate)
    {
        channels = Math.Max(channels, 1);
        int frames = samples.Length / channels;
        var stereo = new float[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            float left, right;
            if (channels == 1)
            {
                left = right = samples[f];
            }
            else
            {
                left = samples[f * channels];
                right = samples[f * channels + 1];
            }
            stereo[f * 2] = left;
            stereo[f * 2 + 1] = right;
        }

        if (rate == SampleRate || frames < 2) return stereo;

        int outFrames = (int)((long)frames * SampleRate / rate);
        var result = new float[outFrames * 2];
        double step = (double)rate / SampleRate;
        for (int f = 0; f < outFrames; f++)
        {
            double at = f * step;
            int i = Math.Min((int)at, frames - 2);
            float t = (float)(at - i);
            result[f * 2] = stereo[i * 2] + (stereo[i * 2 + 2] - stereo[i * 2]) * t;
            result[f * 2 + 1] = stereo[i * 2 + 1] + (stereo[i * 2 + 3] - stereo[i * 2 + 1]) * t;
        }
        return result;
    }
}

/// <summary>What playing a file needs: its samples when it is short, only its length when it is streamed.</summary>
internal sealed record SoundData(string Path, double Duration, AudioClip? Clip)
{
    private static readonly Dictionary<string, SoundData?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null if the file cannot be read.</summary>
    public static SoundData? Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full = ModelCache.ResolvePath(path);
        lock (Cache)
        {
            if (Cache.TryGetValue(full, out var cached)) return cached;
        }

        SoundData? data = null;
        try
        {
            double duration = 0;
            if (File.Exists(full))
            {
                using var decoder = AudioDecoder.Open(full);
                duration = decoder.Duration;
            }
            if (duration > AudioDecoder.StreamAfterSeconds) data = new SoundData(full, duration, null);
            else if (AudioClip.Load(path) is { } clip) data = new SoundData(full, clip.Duration, clip);   // warns if it cannot
        }
        catch (Exception e)
        {
            Log.Warn($"Could not load sound '{path}': {e.Message}");
        }

        lock (Cache) return Cache[full] = data;
    }
}
