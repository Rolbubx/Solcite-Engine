using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;

namespace SolciteEngine.Tests;

/// <summary>What the mixer gives, on every platform and without a sound card: the test asks for the samples itself.</summary>
[Collection("SDL")]   // the mixer is shared with AudioTests
public class AudioMixTests : IDisposable
{
    private const float ToneHz = 441f;

    private readonly string _folder = Directory.CreateTempSubdirectory("solcite-mix-").FullName;
    private readonly AudioRenderer _mixer;

    public AudioMixTests()
    {
        AudioEngine.Manual = true;
        AudioEngine.SetListener(default, Vector3.UnitX);
        AudioEngine.SetListener(default, Vector3.UnitX);
        _mixer = new AudioRenderer();
    }

    public void Dispose()
    {
        AudioEngine.Shutdown();
        _mixer.Dispose();
        AudioEngine.Manual = false;
        AudioEngine.Headphones = false;
        AudioEngine.SetEnvironment(SoundEnvironment.None, 0f);
        foreach (var bus in Enum.GetValues<SoundBus>()) Sound.SetBusVolume(bus, 1f);
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void AFlatSoundAndASoundStraightAheadPlayAsRecorded()
    {
        new Sound(Tone(1f)).Play();
        var (left, right) = Mix(0.5f);
        Assert.InRange(Peak(left), 0.48f, 0.52f);
        Assert.InRange(Peak(right), 0.48f, 0.52f);
        Assert.InRange(Frequency(left), ToneHz * 0.98f, ToneHz * 1.02f);

        AudioEngine.Shutdown();
        Mix(0.1f);
        new Sound(Tone(1f)) { Spatial = true, Position = new(0f, 0f, -2f) }.Play();
        (left, right) = Mix(0.5f);
        Assert.InRange(Peak(left), 0.4f, 0.6f);
        Assert.InRange(Peak(right), 0.4f, 0.6f);
    }

    [Fact]
    public void EachBusHasItsOwnVolume()
    {
        new Sound(Tone(1f)) { Bus = SoundBus.Music }.Play();
        Sound.SetBusVolume(SoundBus.Music, 0.5f);
        Sound.SetBusVolume(SoundBus.Effects, 0f);

        Assert.InRange(Peak(Mix(0.3f).left), 0.23f, 0.27f);
    }

    [Fact]
    public void BeyondTheVoiceLimitTheLeastImportantSoundIsSilentButGoesOn()
    {
        string tone = Tone(1f);
        for (int i = 0; i < AudioRenderer.MaxVoices; i++) new Sound(tone) { Volume = 0f }.Play();
        var minor = new Sound(tone) { Priority = -1 };
        minor.Play();

        Assert.True(Peak(Mix(0.4f).left) < 0.001f);
        Assert.InRange(minor.Time, 0.35f, 0.5f);   // its time went by anyway
        Mix(1f);
        Assert.False(minor.IsPlaying);             // and it ended when it should have

        var major = new Sound(tone) { Priority = 1 };
        for (int i = 0; i < AudioRenderer.MaxVoices; i++) new Sound(tone) { Volume = 0f }.Play();
        major.Play();
        Assert.InRange(Peak(Mix(0.3f).left), 0.48f, 0.52f);
    }

    [Theory]
    [InlineData(44100, 1)]
    [InlineData(48000, 2)]
    public void ALongFileIsStreamedToItsEnd(int rate, int channels)
    {
        var music = new Sound(Tone(12f, rate, channels));
        music.Play();
        Assert.Null(music.Data!.Clip);
        Assert.InRange(music.Length, 11.9f, 12.1f);

        var (left, _) = Mix(3f);
        Assert.InRange(Frequency(left), ToneHz * 0.98f, ToneHz * 1.02f);
        Assert.InRange(music.Time, 2.9f, 3.1f);
        Assert.True(Silences(left) < 0.01f, "The stream has holes.");

        music.Seek(11f);
        Mix(0.5f);
        Assert.InRange(music.Time, 11.4f, 11.6f);
        Mix(1f);
        Assert.False(music.IsPlaying);
    }

    [Fact]
    public void AStreamedLoopStartsOverAndPauseKeepsTheTime()
    {
        var music = new Sound(Tone(11f)) { Loop = true };
        music.Play();
        music.Seek(10f);
        var (left, _) = Mix(2f);

        Assert.True(music.IsPlaying);
        Assert.InRange(music.Time, 0.9f, 1.1f);
        Assert.True(Silences(left) < 0.01f);

        music.Pause();
        Mix(0.1f);   // OpenAL fades a stopped voice out rather than clicking
        Assert.True(Peak(Mix(0.5f).left) < 0.001f);
        music.Resume();
        Mix(0.5f);
        Assert.InRange(music.Time, 1.4f, 1.6f);
    }

    [Fact]
    public void ASoundComingCloserSoundsHigher()
    {
        var car = new Sound(Tone(3f)) { Spatial = true, Position = new(0f, 0f, -2f), Doppler = 1f };
        car.Play();
        car.Velocity = new Vector3(0f, 0f, 34.3f);   // a tenth of the speed of sound, towards the listener

        Assert.InRange(Frequency(Mix(1f).left), ToneHz * 1.09f, ToneHz * 1.13f);
    }

    [Fact]
    public void AWallMufflesAndACaveEchoes()
    {
        var sound = new Sound(Tone(3f)) { Spatial = true, Position = new(0f, 0f, -2f), Occlusion = true };
        sound.Play();
        float open = Peak(Mix(0.5f).left);
        sound.Blocked = true;
        Mix(0.5f);
        Assert.True(Peak(Mix(0.3f).left) < open * 0.7f);
        AudioEngine.Shutdown();
        Mix(0.2f);

        Assert.True(Peak(Tail(SoundEnvironment.None)) < 0.001f);
        Assert.True(Peak(Tail(SoundEnvironment.Cave)) > 0.01f);

        float[] Tail(SoundEnvironment place)
        {
            AudioEngine.SetEnvironment(place, place == SoundEnvironment.None ? 0f : 1f);
            Mix(1f);
            new Sound(Tone(0.3f)).Play();
            Mix(0.4f);
            return Mix(0.3f).left;
        }
    }

    [Fact]
    public void HeadphonesCanBeTurnedOnWhilePlaying()
    {
        new Sound(Tone(2f)) { Spatial = true, Position = new(2f, 0f, 0f) }.Play();
        Mix(0.3f);
        AudioEngine.Headphones = true;
        var (left, right) = Mix(0.5f);

        Assert.True(Peak(right) > Peak(left) * 1.3f, $"left {Peak(left)}, right {Peak(right)}");
        Assert.True(Peak(left) > 0.001f);   // binaural: the far ear hears it too
    }

    [Fact]
    public void VariationsNeverPlayTheSameFileTwiceInARow()
    {
        var step = new Sound(Tone(0.2f));
        step.Variations.Add(Tone(0.3f));
        string previous = "";
        for (int i = 0; i < 8; i++)
        {
            step.Play();
            Assert.NotEqual(previous, step.Data!.Path);
            previous = step.Data.Path;
        }
    }

    [Theory]
    [InlineData(SoundFalloff.Natural, 0.1f)]
    [InlineData(SoundFalloff.Linear, 0.5f)]
    [InlineData(SoundFalloff.Smooth, 0.5f)]
    public void FalloffGoesFromFullToSilent(SoundFalloff falloff, float halfway)
    {
        var sound = new Sound { MinDistance = 2f, MaxDistance = 18f, Falloff = falloff };
        Assert.Equal(1f, AudioRenderer.Attenuation(sound, 1f), 3);
        Assert.Equal(0f, AudioRenderer.Attenuation(sound, 18f), 3);
        Assert.InRange(AudioRenderer.Attenuation(sound, 10f), halfway - 0.11f, halfway + 0.11f);
    }

    [Fact]
    public void ASoundZoneIsHeardInsideItsBoxOnly()
    {
        var box = new GameObject(Utils.Primitives.Cube(1f), new Vector3(10f, 0f, 0f)) { Scale = new Vector3(8f, 4f, 8f) };
        var zone = SoundZone.Make(box);

        Assert.Equal(0f, zone.At(Vector3.Zero));
        Assert.Equal(1f, zone.At(new Vector3(10f, 0f, 0f)), 3);
        Assert.Equal(0.5f, zone.At(new Vector3(13.5f, 0f, 0f)), 3);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private (float[] left, float[] right) Mix(float seconds)
    {
        var left = new List<float>();
        var right = new List<float>();
        var buffer = new float[AudioEngine.FramesPerBuffer * 2];
        for (int n = (int)MathF.Round(seconds * AudioClip.SampleRate / AudioEngine.FramesPerBuffer); n > 0; n--)
        {
            _mixer.Render(buffer);
            for (int i = 0; i < AudioEngine.FramesPerBuffer; i++)
            {
                left.Add(buffer[i * 2]);
                right.Add(buffer[i * 2 + 1]);
            }
        }
        return (left.ToArray(), right.ToArray());
    }

    private static float Peak(float[] samples) => samples.Max(MathF.Abs);

    /// <summary>The share of 5 ms pieces with nothing in them.</summary>
    private static float Silences(float[] samples) => samples.Chunk(220).Average(c => c.Max(MathF.Abs) < 0.05f ? 1f : 0f);

    private static float Frequency(float[] samples)
    {
        int first = Array.FindIndex(samples, s => Math.Abs(s) > 0.1f), last = Array.FindLastIndex(samples, s => Math.Abs(s) > 0.1f);
        int edges = 0;
        for (int i = first + 1; i <= last; i++)
            if (samples[i - 1] < 0f && samples[i] >= 0f) edges++;
        return edges * (float)AudioClip.SampleRate / (last - first);
    }

    /// <summary>A WAV file of a sine at half of the full level.</summary>
    private string Tone(float seconds, int rate = 44100, int channels = 1)
    {
        string file = Path.Combine(_folder, $"{Guid.NewGuid():N}.wav");
        int frames = (int)(rate * seconds);
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write("RIFF"u8);
        writer.Write(36 + frames * channels * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(frames * channels * 2);
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++)
                writer.Write((short)(MathF.Sin(i * MathF.Tau * ToneHz / rate) * 16384f));
        return file;
    }
}
