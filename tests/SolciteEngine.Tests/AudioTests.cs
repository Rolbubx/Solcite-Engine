using SDL;
using SolciteEngine.Core;
using static SDL.SDL3;

namespace SolciteEngine.Tests;

/// <summary>Sound output on Linux and macOS, up to the sound card: SDL's "disk" driver writes what the card would get to a file.</summary>
[Collection("SDL")]
public class AudioTests : IDisposable
{
    private const float ToneHz = 441f;

    private readonly string _folder = Directory.CreateTempSubdirectory("solcite-audio-").FullName;

    public void Dispose()
    {
        AudioEngine.Shutdown();
        SDL_ResetHint(SDL_HINT_AUDIO_DRIVER);
        SDL_ResetHint(SDL_HINT_AUDIO_DISK_OUTPUT_FILE);
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void ASoundReachesTheOutputDeviceOnLinuxAndMacOS()
    {
        if (OperatingSystem.IsWindows()) return;   // winmm there

        var (left, right) = Record(new Sound(Tone()) { Volume = 0.5f });

        Assert.InRange(left.Max(Math.Abs), 0.2f, 0.3f);   // the tone is recorded at 0.5
        Assert.InRange(right.Max(Math.Abs), 0.2f, 0.3f);
        Assert.InRange(Frequency(left), ToneHz * 0.97f, ToneHz * 1.03f);
    }

    [Fact]
    public void ASpatialSoundIsPannedToItsSide()
    {
        if (OperatingSystem.IsWindows()) return;

        AudioEngine.SetListener(default, new OpenTK.Mathematics.Vector3(1f, 0f, 0f));
        var (left, right) = Record(new Sound(Tone()) { Spatial = true, Position = new(2f, 0f, 0f) });

        Assert.True(right.Max(Math.Abs) > 0.4f);
        Assert.True(left.Max(Math.Abs) < 0.05f);
    }

    /// <summary>Plays the sound to its end and returns what the device received.</summary>
    private (float[] left, float[] right) Record(Sound sound)
    {
        string file = Path.Combine(_folder, "output.raw");
        SDL_SetHint(SDL_HINT_AUDIO_DRIVER, "disk");
        SDL_SetHint(SDL_HINT_AUDIO_DISK_OUTPUT_FILE, file);

        sound.Play();
        Assert.True(sound.IsPlaying);
        Assert.True(SpinWait.SpinUntil(() => !sound.IsPlaying, 10_000), "The sound never ended.");
        Thread.Sleep(300);   // what is still queued
        AudioEngine.Shutdown();

        byte[] raw = File.ReadAllBytes(file);
        int frames = raw.Length / 4;
        var left = new float[frames];
        var right = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            left[i] = BitConverter.ToInt16(raw, i * 4) / 32768f;
            right[i] = BitConverter.ToInt16(raw, i * 4 + 2) / 32768f;
        }
        return (left, right);
    }

    /// <summary>Counts the rising edges between the first and the last loud sample.</summary>
    private static float Frequency(float[] samples)
    {
        int first = Array.FindIndex(samples, s => Math.Abs(s) > 0.1f), last = Array.FindLastIndex(samples, s => Math.Abs(s) > 0.1f);
        int edges = 0;
        for (int i = first + 1; i <= last; i++)
            if (samples[i - 1] < 0f && samples[i] >= 0f) edges++;
        return edges * (float)AudioClip.SampleRate / (last - first);
    }

    /// <summary>A mono WAV file: half a second of a sine at half of the full level.</summary>
    private string Tone()
    {
        string file = Path.Combine(_folder, "tone.wav");
        int frames = AudioClip.SampleRate / 2;
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write("RIFF"u8);
        writer.Write(36 + frames * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(AudioClip.SampleRate);
        writer.Write(AudioClip.SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(frames * 2);
        for (int i = 0; i < frames; i++)
            writer.Write((short)(MathF.Sin(i * MathF.Tau * ToneHz / AudioClip.SampleRate) * 16384f));
        return file;
    }
}
