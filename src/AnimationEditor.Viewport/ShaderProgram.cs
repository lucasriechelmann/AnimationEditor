using System.Numerics;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

public sealed class ShaderProgram : IDisposable
{
    private readonly GL _gl;
    public uint Handle { get; }
    private readonly Dictionary<string, int> _uniformCache = new();

    public ShaderProgram(GL gl, string vertexSource, string fragmentSource)
    {
        _gl = gl;
        uint vs = Compile(ShaderType.VertexShader, vertexSource);
        uint fs = Compile(ShaderType.FragmentShader, fragmentSource);

        Handle = _gl.CreateProgram();
        _gl.AttachShader(Handle, vs);
        _gl.AttachShader(Handle, fs);
        _gl.LinkProgram(Handle);

        _gl.GetProgram(Handle, ProgramPropertyARB.LinkStatus, out int status);
        if (status == 0)
        {
            string log = _gl.GetProgramInfoLog(Handle);
            _gl.DeleteShader(vs);
            _gl.DeleteShader(fs);
            _gl.DeleteProgram(Handle);
            throw new InvalidOperationException($"Shader link error:\n{log}");
        }

        _gl.DetachShader(Handle, vs);
        _gl.DetachShader(Handle, fs);
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
    }

    private uint Compile(ShaderType type, string source)
    {
        uint shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
        {
            string log = _gl.GetShaderInfoLog(shader);
            _gl.DeleteShader(shader);
            throw new InvalidOperationException($"{type} compile error:\n{log}");
        }
        return shader;
    }

    public void Use() => _gl.UseProgram(Handle);

    public int GetLocation(string name)
    {
        if (!_uniformCache.TryGetValue(name, out int loc))
        {
            loc = _gl.GetUniformLocation(Handle, name);
            _uniformCache[name] = loc;
        }
        return loc;
    }

    public unsafe void SetMatrix4(string name, in Matrix4x4 value)
    {
        int loc = GetLocation(name);
        if (loc < 0) return;
        fixed (float* ptr = &value.M11)
            _gl.UniformMatrix4(loc, 1, false, ptr);
    }

    public unsafe void SetMatrix4Array(string name, ReadOnlySpan<Matrix4x4> matrices)
    {
        int loc = GetLocation(name);
        if (loc < 0 || matrices.Length == 0) return;
        fixed (Matrix4x4* ptr = matrices)
            _gl.UniformMatrix4(loc, (uint)matrices.Length, false, (float*)ptr);
    }

    public void SetVector3(string name, Vector3 v)
    {
        int loc = GetLocation(name);
        if (loc >= 0) _gl.Uniform3(loc, v.X, v.Y, v.Z);
    }

    public void SetVector4(string name, Vector4 v)
    {
        int loc = GetLocation(name);
        if (loc >= 0) _gl.Uniform4(loc, v.X, v.Y, v.Z, v.W);
    }

    public void SetFloat(string name, float v)
    {
        int loc = GetLocation(name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void SetInt(string name, int v)
    {
        int loc = GetLocation(name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void Dispose() => _gl.DeleteProgram(Handle);
}
