using System.Text;

namespace SolciteEngine.Core;

/// <summary>Reads a sound file piece by piece, so music and ambiences play without being held in memory whole.</summary>
internal abstract class AudioDecoder : IDisposable
{
    /// <summary>Files longer than this many seconds are streamed; shorter ones are loaded once and shared.</summary>
    public const double StreamAfterSeconds = 10.0;

    public int Channels { get; protected init; }
    public int Rate { get; protected init; }

    /// <summary>Length in seconds.</summary>
    public double Duration { get; protected init; }

    /// <summary>Fills the buffer with whole frames (interleaved) and returns how many; 0 at the end.</summary>
    public abstract int Read(float[] buffer, int frames);

    public abstract void Seek(double seconds);

    public abstract void Dispose();

    /// <summary>Opens a .wav, .ogg or .mp3 file; throws what reading it throws.</summary>
    public static AudioDecoder Open(string file) => System.IO.Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".wav" => new Wav(file),
        ".ogg" => new Vorbis(file),
        ".mp3" => new Mp3(file),
        var other => throw new NotSupportedException($"'{other}' is not a supported sound format (use .wav, .ogg or .mp3)."),
    };

    private sealed class Vorbis : AudioDecoder
    {
        private readonly NVorbis.VorbisReader _reader;

        public Vorbis(string file)
        {
            _reader = new NVorbis.VorbisReader(file);
            Channels = _reader.Channels;
            Rate = _reader.SampleRate;
            Duration = _reader.TotalTime.TotalSeconds;
        }

        public override int Read(float[] buffer, int frames) => _reader.ReadSamples(buffer, 0, frames * Channels) / Channels;

        public override void Seek(double seconds) => _reader.TimePosition = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.0, Duration));

        public override void Dispose() => _reader.Dispose();
    }

    private sealed class Mp3 : AudioDecoder
    {
        private readonly NLayer.MpegFile _reader;

        public Mp3(string file)
        {
            _reader = new NLayer.MpegFile(file);
            Channels = _reader.Channels;
            Rate = _reader.SampleRate;
            Duration = _reader.Duration.TotalSeconds;
        }

        public override int Read(float[] buffer, int frames) => _reader.ReadSamples(buffer, 0, frames * Channels) / Channels;

        public override void Seek(double seconds) => _reader.Time = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.0, Duration));

        public override void Dispose() => _reader.Dispose();
    }

    /// <summary>PCM (8/16/24/32-bit) and float .wav files.</summary>
    internal sealed class Wav : AudioDecoder
    {
        private readonly FileStream _file;
        private readonly long _start, _length;
        private readonly int _bits, _frameBytes;
        private readonly bool _isFloat;
        private byte[] _bytes = Array.Empty<byte>();

        public Wav(string file)
        {
            _file = File.OpenRead(file);
            try
            {
                var reader = new BinaryReader(_file);
                if (_file.Length < 44 || Tag(reader) != "RIFF" || reader.ReadInt32() == int.MinValue || Tag(reader) != "WAVE")
                    throw new InvalidDataException("Not a WAV file.");

                int format = 0, channels = 0, rate = 0, bits = 0;
                long start = -1, length = 0;
                while (_file.Position + 8 <= _file.Length)
                {
                    string id = Tag(reader);
                    int size = reader.ReadInt32();
                    long body = _file.Position;
                    if (id == "fmt ")
                    {
                        format = reader.ReadUInt16();
                        channels = reader.ReadUInt16();
                        rate = reader.ReadInt32();
                        _file.Position = body + 14;
                        bits = reader.ReadUInt16();
                        if (format == 0xFFFE && size >= 26)
                        {
                            _file.Position = body + 24;   // extensible: the real format
                            format = reader.ReadUInt16();
                        }
                    }
                    else if (id == "data")
                    {
                        start = body;
                        length = Math.Min(size < 0 ? long.MaxValue : size, _file.Length - body);
                        break;
                    }
                    _file.Position = body + Math.Max(size, 0) + (size & 1);
                }

                if (start < 0 || channels < 1 || rate < 1) throw new InvalidDataException("The WAV file has no readable audio.");
                _isFloat = format == 3;
                if (format != 1 && !_isFloat) throw new NotSupportedException("Only PCM and float WAV files are supported (not compressed ones).");
                if (bits is not (8 or 16 or 24 or 32)) throw new NotSupportedException($"{bits}-bit WAV files are not supported.");

                _bits = bits;
                _frameBytes = bits / 8 * channels;
                _start = start;
                _length = length / _frameBytes * _frameBytes;
                Channels = channels;
                Rate = rate;
                Duration = _length / _frameBytes / (double)rate;
                _file.Position = start;
            }
            catch
            {
                _file.Dispose();
                throw;
            }
        }

        private static string Tag(BinaryReader reader) => Encoding.ASCII.GetString(reader.ReadBytes(4));

        public override int Read(float[] buffer, int frames)
        {
            int wanted = (int)Math.Min(frames * (long)_frameBytes, _start + _length - _file.Position);
            if (wanted <= 0) return 0;
            if (_bytes.Length < wanted) _bytes = new byte[wanted];
            int got = _file.ReadAtLeast(_bytes.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);

            int size = _bits / 8;
            int count = got / _frameBytes * Channels;
            var data = _bytes;
            for (int i = 0; i < count; i++)
            {
                int at = i * size;
                buffer[i] = _bits switch
                {
                    8 => (data[at] - 128) / 128f,
                    16 => BitConverter.ToInt16(data, at) / 32768f,
                    24 => (((data[at + 2] << 24) | (data[at + 1] << 16) | (data[at] << 8)) >> 8) / 8388608f,
                    _ => _isFloat ? BitConverter.ToSingle(data, at) : BitConverter.ToInt32(data, at) / 2147483648f,
                };
            }
            return count / Channels;
        }

        public override void Seek(double seconds) =>
            _file.Position = _start + Math.Clamp((long)(seconds * Rate), 0, _length / _frameBytes) * _frameBytes;

        public override void Dispose() => _file.Dispose();
    }
}
