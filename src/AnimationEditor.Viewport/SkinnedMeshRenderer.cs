using System.Numerics;
using System.Runtime.InteropServices;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

/// <summary>
/// GPU matrix-palette linear-blend skinning renderer for rigged character meshes + translucent onion-skin ghosts.
/// </summary>
public sealed class SkinnedMeshRenderer : IDisposable
{
    public const int MaxBones = 200;

    private sealed class GpuMesh : IDisposable
    {
        private readonly GL _gl;
        public uint Vao, Vbo, Ebo;
        public uint IndexCount;
        public Vector4 BaseColor;

        public GpuMesh(GL gl) => _gl = gl;

        public void Dispose()
        {
            _gl.DeleteVertexArray(Vao);
            _gl.DeleteBuffer(Vbo);
            _gl.DeleteBuffer(Ebo);
        }
    }

    private readonly GL _gl;
    private readonly ShaderProgram _shader;
    private readonly List<GpuMesh> _gpuMeshes = new();
    private readonly Matrix4x4[] _boneUploadBuffer = new Matrix4x4[MaxBones];

    private const string VertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUV;
        layout(location = 3) in ivec4 aBoneIds;
        layout(location = 4) in vec4 aWeights;

        uniform mat4 uView;
        uniform mat4 uProj;
        uniform mat4 uBoneMatrices[200];

        out vec3 vWorldNormal;
        out vec3 vWorldPos;

        void main() {
            mat4 skinMat =
                uBoneMatrices[clamp(aBoneIds.x, 0, 199)] * aWeights.x +
                uBoneMatrices[clamp(aBoneIds.y, 0, 199)] * aWeights.y +
                uBoneMatrices[clamp(aBoneIds.z, 0, 199)] * aWeights.z +
                uBoneMatrices[clamp(aBoneIds.w, 0, 199)] * aWeights.w;

            vec4 worldPos = skinMat * vec4(aPos, 1.0);
            vWorldPos = worldPos.xyz;
            vWorldNormal = normalize(mat3(skinMat) * aNormal);
            gl_Position = uProj * uView * worldPos;
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec3 vWorldNormal;
        in vec3 vWorldPos;
        out vec4 FragColor;

        uniform vec4 uBaseColor;
        uniform vec3 uCameraPos;

        void main() {
            vec3 N = normalize(vWorldNormal);
            vec3 V = normalize(uCameraPos - vWorldPos);
            vec3 keyLight = normalize(vec3(0.6, 0.85, 0.55));
            vec3 fillLight = normalize(vec3(-0.7, 0.35, -0.4));

            float diffKey = max(dot(N, keyLight), 0.0);
            float diffFill = max(dot(N, fillLight), 0.0) * 0.30;
            vec3 H = normalize(keyLight + V);
            float spec = pow(max(dot(N, H), 0.0), 32.0) * 0.18;
            float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * 0.22;
            float hemi = mix(0.24, 0.48, N.y * 0.5 + 0.5);

            vec3 col = uBaseColor.rgb * (hemi + diffKey * 0.72 + diffFill) + vec3(spec + rim * 0.7);
            FragColor = vec4(col, uBaseColor.a);
        }
        """;

    public SkinnedMeshRenderer(GL gl)
    {
        _gl = gl;
        _shader = new ShaderProgram(gl, VertexShader, FragmentShader);
        Array.Fill(_boneUploadBuffer, Matrix4x4.Identity);
    }

    public unsafe void UploadRigMeshes(Rig? rig)
    {
        foreach (var m in _gpuMeshes) m.Dispose();
        _gpuMeshes.Clear();

        if (rig == null) return;

        foreach (var mesh in rig.Meshes)
        {
            if (mesh.Vertices.Length == 0 || mesh.Indices.Length == 0) continue;

            var gpu = new GpuMesh(_gl)
            {
                Vao = _gl.GenVertexArray(),
                Vbo = _gl.GenBuffer(),
                Ebo = _gl.GenBuffer(),
                IndexCount = (uint)mesh.Indices.Length,
                BaseColor = mesh.BaseColor
            };

            _gl.BindVertexArray(gpu.Vao);

            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, gpu.Vbo);
            fixed (SkinnedVertex* ptr = mesh.Vertices)
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(mesh.Vertices.Length * Marshal.SizeOf<SkinnedVertex>()), ptr, BufferUsageARB.StaticDraw);

            _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, gpu.Ebo);
            fixed (uint* ptr = mesh.Indices)
                _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(mesh.Indices.Length * sizeof(uint)), ptr, BufferUsageARB.StaticDraw);

            uint stride = (uint)Marshal.SizeOf<SkinnedVertex>();
            // 0: Position (3 floats, offset 0)
            _gl.EnableVertexAttribArray(0);
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            // 1: Normal (3 floats, offset 12)
            _gl.EnableVertexAttribArray(1);
            _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)12);
            // 2: TexCoord (2 floats, offset 24)
            _gl.EnableVertexAttribArray(2);
            _gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)24);
            // 3: BoneIds (4 ints, offset 32)
            _gl.EnableVertexAttribArray(3);
            _gl.VertexAttribIPointer(3, 4, VertexAttribIType.Int, stride, (void*)32);
            // 4: Weights (4 floats, offset 48)
            _gl.EnableVertexAttribArray(4);
            _gl.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, stride, (void*)48);

            _gl.BindVertexArray(0);
            _gpuMeshes.Add(gpu);
        }
    }

    public bool HasMeshes => _gpuMeshes.Count > 0;

    public unsafe void Render(
        PoseState pose,
        in Matrix4x4 view,
        in Matrix4x4 proj,
        Vector3 cameraPos,
        bool wireframe = false,
        Vector4? ghostTint = null)
    {
        if (_gpuMeshes.Count == 0) return;

        int count = Math.Min(pose.BoneCount, MaxBones);
        Array.Copy(pose.SkinMatrices, _boneUploadBuffer, count);

        bool isGhost = ghostTint.HasValue;
        _gl.Enable(EnableCap.DepthTest);

        if (isGhost)
        {
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            _gl.DepthMask(false);
        }
        else
        {
            _gl.Disable(EnableCap.Blend);
            _gl.DepthMask(true);
        }

        if (wireframe)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

        _shader.Use();
        _shader.SetMatrix4("uView", view);
        _shader.SetMatrix4("uProj", proj);
        _shader.SetVector3("uCameraPos", cameraPos);
        _shader.SetMatrix4Array("uBoneMatrices", _boneUploadBuffer.AsSpan(0, count));

        foreach (var m in _gpuMeshes)
        {
            _shader.SetVector4("uBaseColor", isGhost ? ghostTint!.Value : m.BaseColor);
            _gl.BindVertexArray(m.Vao);
            _gl.DrawElements(PrimitiveType.Triangles, m.IndexCount, DrawElementsType.UnsignedInt, null);
        }

        _gl.BindVertexArray(0);

        if (wireframe)
            _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);

        if (isGhost) _gl.DepthMask(true);
    }

    public void Dispose()
    {
        foreach (var m in _gpuMeshes) m.Dispose();
        _gpuMeshes.Clear();
        _shader.Dispose();
    }
}
