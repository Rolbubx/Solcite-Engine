using System.Diagnostics;
using System.Text;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Turns frames into an .mp4 by feeding raw RGBA pictures to an <c>ffmpeg</c> process (h264, yuv420p, faststart: plays
/// everywhere). The frames come bottom-up as OpenGL reads them; ffmpeg flips them, and shrinks them when the render
/// was made larger than the film (super-sampling) with a high-quality filter.
/// </summary>
public sealed class VideoEncoder : IDisposable
{
    private readonly Process _process;
    private Stream _input = Stream.Null;
    private readonly StringBuilder _log = new();

    private VideoEncoder(Process process)
    {
        _process = process;
    }

    /// <summary>Everything ffmpeg complained about (empty when it was happy).</summary>
    public string Log => _log.ToString();

    /// <summary>Path of the ffmpeg to use: <c>SOLCITE_FFMPEG</c>, a copy next to the program, or the one on the PATH. Null if there is none.</summary>
    public static string? FindFfmpeg()
    {
        string exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("SOLCITE_FFMPEG") is { Length: > 0 } fromEnv) candidates.Add(fromEnv);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, exe));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg", exe));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim('"'), exe)); }
            catch (ArgumentException) { /* a malformed PATH entry */ }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>The ffmpeg arguments for a raw RGBA input of <paramref name="inWidth"/>x<paramref name="inHeight"/>.</summary>
    public static string BuildArguments(int inWidth, int inHeight, int outWidth, int outHeight, int fps, int crf, string output)
    {
        string filter = inWidth == outWidth && inHeight == outHeight ? "vflip" : $"vflip,scale={outWidth}:{outHeight}:flags=lanczos";
        return $"-y -loglevel error -f rawvideo -pix_fmt rgba -s {inWidth}x{inHeight} -r {fps} -i - -vf {filter} " +
               $"-c:v libx264 -preset slow -crf {Math.Clamp(crf, 0, 51)} -pix_fmt yuv420p -movflags +faststart \"{output}\"";
    }

    /// <summary>Starts ffmpeg; null (with a log line) if it cannot be started.</summary>
    public static VideoEncoder? Start(string ffmpeg, int inWidth, int inHeight, int outWidth, int outHeight, int fps, int crf, string output)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(ffmpeg, BuildArguments(inWidth, inHeight, outWidth, outHeight, fps, crf, output))
                {
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            var encoder = new VideoEncoder(process);
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (encoder._log) encoder._log.AppendLine(e.Data); };
            process.OutputDataReceived += (_, _) => { };
            process.Start();
            encoder._input = process.StandardInput.BaseStream;
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            return encoder;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Utils.Log.Warn($"Could not start ffmpeg: {e.Message}");
            return null;
        }
    }

    /// <summary>Sends one RGBA frame. False when ffmpeg is gone (it died or rejected the settings).</summary>
    public bool WriteFrame(byte[] rgba)
    {
        try
        {
            _input.Write(rgba, 0, rgba.Length);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Closes the input and waits for ffmpeg to finish the file. True if it exited cleanly.</summary>
    public bool Finish()
    {
        try { _input.Flush(); _input.Close(); }
        catch (IOException) { /* ffmpeg already gone: its exit code tells */ }
        if (!_process.WaitForExit(120_000))
        {
            try { _process.Kill(); } catch (InvalidOperationException) { }
            return false;
        }
        _process.WaitForExit();   // lets the redirected streams drain
        return _process.ExitCode == 0;
    }

    /// <summary>Stops ffmpeg without finishing (a cancelled render).</summary>
    public void Abort()
    {
        try { if (!_process.HasExited) _process.Kill(); }
        catch (InvalidOperationException) { }
    }

    public void Dispose() => _process.Dispose();
}
