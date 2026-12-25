using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>GLSL program with cached uniform locations and hot reload.</summary>
public sealed class Shader : IDisposable
{
    private readonly Dictionary<string, int> _uniforms = new();
    private readonly string? _vertPath;
    private readonly string? _fragPath;
    private readonly string _versionHeader;
    private bool _disposed;

    /// <summary>The compiler's message from the most recent failed build (null after a good one); used to show errors in the editor.</summary>
    public static string? LastError { get; private set; }

    public int Handle { get; private set; }
    public string Name { get; }

    /// <summary>Loads and compiles a program from two files (hot-reloadable).</summary>
    public Shader(string vertPath, string fragPath) : this(vertPath, fragPath, "") { }

    /// <summary>The same, with lines such as <c>#define X</c> in front of both sources.</summary>
    internal Shader(string vertPath, string fragPath, string defines)
    {
        _vertPath = vertPath;
        _fragPath = fragPath;
        _versionHeader = GraphicsApi.EngineGlsl + LightBuffer.Defines + SaailDetail.Defines + RainMap.Defines + defines;
        Name = Path.GetFileNameWithoutExtension(fragPath);
        Handle = Build(ReadSource(vertPath), ReadSource(fragPath), Name, _versionHeader)
                 ?? throw new InvalidOperationException($"Shader '{Name}' failed to compile (see log).");
    }

    private Shader(bool custom, string name, string vertSource, string fragSource)
    {
        Name = name;
        _versionHeader = GraphicsApi.CustomGlsl + LightBuffer.Defines + SaailDetail.Defines + RainMap.Defines;
        Handle = Build(vertSource, fragSource, name, _versionHeader)
                 ?? throw new InvalidOperationException($"Shader '{name}' failed to compile (see log).");
    }

    private Shader(string name, string defines, params (ShaderType Type, string Path)[] stages)
    {
        Name = name;
        _versionHeader = GraphicsApi.EngineGlsl + LightBuffer.Defines + SaailDetail.Defines + RainMap.Defines + defines;
        Handle = Build(Name, _versionHeader, stages.Select(s => (s.Type, ReadSource(s.Path))).ToArray())
                 ?? throw new InvalidOperationException($"Shader '{Name}' failed to compile (see log).");
    }

    /// <summary>Loads and compiles a compute shader. Needs <see cref="GraphicsApi.HasGL43"/>.</summary>
    public static Shader Compute(string path) =>
        Compute(path, "");

    /// <summary>The same, with lines such as <c>#define X</c> in front of the source.</summary>
    internal static Shader Compute(string path, string defines) =>
        new(Path.GetFileNameWithoutExtension(path), defines, (ShaderType.ComputeShader, path));

    /// <summary>Loads a program from <paramref name="path"/> with .vert, .geom and .frag behind it.</summary>
    public static Shader WithGeometry(string path) => new(Path.GetFileName(path), "",
        (ShaderType.VertexShader, path + ".vert"), (ShaderType.GeometryShader, path + ".geom"), (ShaderType.FragmentShader, path + ".frag"));

    /// <summary>Compiles a program from source strings (no hot reload).</summary>
    public static Shader FromSource(string name, string vertSource, string fragSource) =>
        new(custom: true, name, vertSource, fragSource);

    public void Use() => GL.UseProgram(Handle);

    /// <summary>Recompiles from disk. The previous program stays active if compilation fails.</summary>
    public bool Reload()
    {
        if (_vertPath == null || _fragPath == null) return false;

        try
        {
            var vert = ReadSource(_vertPath);
            var frag = ReadSource(_fragPath);
            int program = Build(vert, frag, Name, _versionHeader) ?? 0;
            if (program == 0) return false;

            GL.DeleteProgram(Handle);
            Handle = program;
            _uniforms.Clear();
            _skinned = _shaped = -1;   // the new program has not been told
            Log.Info($"Shader '{Name}' reloaded.");
            return true;
        }
        catch (IOException e)
        {
            Log.Error($"Shader '{Name}' reload failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// A shader file's text, with every line <c>#include "other.glsl"</c> replaced by that file (next to it), so two
    /// shaders can share code.
    /// </summary>
    internal static string ReadSource(string path)
    {
        var lines = File.ReadAllLines(path);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (!line.StartsWith("#include \"") || !line.EndsWith('"')) continue;
            var other = Path.Combine(Path.GetDirectoryName(path) ?? "", line[10..^1]);
            lines[i] = File.ReadAllText(other);
        }
        return string.Join('\n', lines);
    }

    private static int? Build(string vertSource, string fragSource, string name, string versionHeader) =>
        Build(name, versionHeader, (ShaderType.VertexShader, vertSource), (ShaderType.FragmentShader, fragSource));

    private static int? Build(string name, string versionHeader, params (ShaderType Type, string Source)[] stages)
    {
        LastError = null;

        // A program compiled before (same source, same driver) is loaded from the shader cache.
        string key = ShaderCache.KeyOf(stages.Select(s => versionHeader + s.Source));
        int cached = ShaderCache.TryLoad(key);
        if (cached != 0) return Ready(cached);

        var shaders = stages.Select(s => Compile(s.Type, s.Source, name, versionHeader)).ToArray();
        if (shaders.Contains(0))
        {
            foreach (int shader in shaders) if (shader != 0) GL.DeleteShader(shader);
            return null;
        }

        int program = GL.CreateProgram();
        if (ShaderCache.Supported) GL.ProgramParameter(program, ProgramParameterName.ProgramBinaryRetrievableHint, 1);
        foreach (int shader in shaders) GL.AttachShader(program, shader);
        GL.LinkProgram(program);

        foreach (int shader in shaders)
        {
            GL.DetachShader(program, shader);
            GL.DeleteShader(shader);
        }

        GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int ok);
        if (ok == 0)
        {
            Log.Error($"Shader '{name}' link error:\n{GL.GetProgramInfoLog(program)}");
            GL.DeleteProgram(program);
            return null;
        }
        ShaderCache.Store(key, program);
        return Ready(program);
    }

    /// <summary>Points the blend shapes' sampler at its own unit: left at 0 it would clash with the texture of another kind there.</summary>
    private static int Ready(int program)
    {
        int shapes = GL.GetUniformLocation(program, "uShapes");
        if (shapes >= 0) GL.ProgramUniform1(program, shapes, ShapeMix.TextureUnitIndex);
        return program;
    }

    private static int Compile(ShaderType type, string source, string name, string versionHeader)
    {
        int shader = GL.CreateShader(type);
        GL.ShaderSource(shader, versionHeader + source);
        GL.CompileShader(shader);

        GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0)
        {
            string kind = type switch { ShaderType.VertexShader => "vertex", ShaderType.ComputeShader => "compute", ShaderType.GeometryShader => "geometry", _ => "fragment" };
            LastError = GL.GetShaderInfoLog(shader);
            Log.Error($"Shader '{name}' {kind} compile error (line numbers include {versionHeader.Count(c => c == '\n')} header line(s)):\n" +
                      GL.GetShaderInfoLog(shader));
            GL.DeleteShader(shader);
            return 0;
        }
        return shader;
    }

    private int Location(string name)
    {
        if (_uniforms.TryGetValue(name, out int loc)) return loc;
        loc = GL.GetUniformLocation(Handle, name);
        _uniforms[name] = loc;
        return loc;
    }

    // ProgramUniform* is core in 4.1 and does not require the program to be bound.
    public void SetInt(string name, int value) => GL.ProgramUniform1(Handle, Location(name), value);
    public void SetBool(string name, bool value) => GL.ProgramUniform1(Handle, Location(name), value ? 1 : 0);
    public void SetFloat(string name, float value) => GL.ProgramUniform1(Handle, Location(name), value);
    public void SetVector2i(string name, Vector2i v) => GL.ProgramUniform2(Handle, Location(name), v.X, v.Y);
    public void SetVector3i(string name, Vector3i v) => GL.ProgramUniform3(Handle, Location(name), v.X, v.Y, v.Z);
    public void SetVector2(string name, Vector2 v) => GL.ProgramUniform2(Handle, Location(name), v.X, v.Y);
    public void SetVector3(string name, Vector3 v) => GL.ProgramUniform3(Handle, Location(name), v.X, v.Y, v.Z);
    public void SetVector4(string name, Vector4 v) => GL.ProgramUniform4(Handle, Location(name), v.X, v.Y, v.Z, v.W);

    public void SetMatrix3(string name, Matrix3 m) =>
        GL.ProgramUniformMatrix3(Handle, Location(name), false, ref m);

    /// <summary>Sets an array of matrices (each 16 floats, row by row as <see cref="Matrix4"/> is laid out).</summary>
    public void SetMatrix4Array(string name, float[] matrices, int count) =>
        GL.ProgramUniformMatrix4(Handle, Location(name), count, false, matrices);

    private int _skinned = -1, _shaped = -1;

    /// <summary>
    /// Tells the vertex shader whether the next draws are skinned, and have blend shapes (<see cref="ShapeMix.Bind"/>). Sets
    /// the uniforms only when they change.
    /// </summary>
    public void SetSkinned(bool skinned, bool shaped = false)
    {
        if (_shaped != (shaped ? 1 : 0))
        {
            _shaped = shaped ? 1 : 0;
            GL.ProgramUniform1(Handle, Location("uShaped"), _shaped);
        }
        int value = skinned ? 1 : 0;
        if (_skinned == value) return;
        _skinned = value;
        GL.ProgramUniform1(Handle, Location("uSkinned"), value);
    }

    public void SetMatrix4(string name, Matrix4 m) =>
        GL.ProgramUniformMatrix4(Handle, Location(name), false, ref m);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GL.DeleteProgram(Handle);
    }
}
