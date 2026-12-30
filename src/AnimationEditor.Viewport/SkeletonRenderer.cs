using System.Numerics;
using System.Runtime.InteropServices;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

/// <summary>
/// Renders lit 3D octahedral bones and joint spheres with left/right/center color coding, selection highlighting, X-ray mode, and ghosting.
/// </summary>
public sealed class SkeletonRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly ShaderProgram _shader;

    private readonly uint _boneVao, _boneVbo, _boneEbo;
    private readonly int _boneIndexCount;

    private readonly uint _sphereVao, _sphereVbo, _sphereEbo;
    private readonly int _sphereIndexCount;

    private const string VertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;

        uniform mat4 uModel;
        uniform mat4 uView;
        uniform mat4 uProj;

        out vec3 vWorldNormal;
        out vec3 vWorldPos;

        void main() {
            vec4 world = uModel * vec4(aPos, 1.0);
            vWorldPos = world.xyz;
            vWorldNormal = normalize(mat3(uModel) * aNormal);
            gl_Position = uProj * uView * world;
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec3 vWorldNormal;
        in vec3 vWorldPos;
        out vec4 FragColor;

        uniform vec4 uColor;
        uniform vec3 uCameraPos;

        void main() {
            vec3 N = normalize(vWorldNormal);
            vec3 V = normalize(uCameraPos - vWorldPos);
            vec3 L1 = normalize(vec3(0.55, 0.85, 0.65));
            vec3 L2 = normalize(vec3(-0.7, 0.35, -0.5));

            float diff1 = max(dot(N, L1), 0.0);
            float diff2 = max(dot(N, L2), 0.0) * 0.35;
            float rim = pow(1.0 - max(dot(N, V), 0.0), 2.5) * 0.25;
            float hemi = mix(0.28, 0.55, N.y * 0.5 + 0.5);

            vec3 lit = uColor.rgb * (hemi + diff1 * 0.72 + diff2) + vec3(rim);
            FragColor = vec4(lit, uColor.a);
        }
        """;

    public SkeletonRenderer(GL gl)
    {
        _gl = gl;
        _shader = new ShaderProgram(gl, VertexShader, FragmentShader);

        var bone = PrimitiveMeshBuilder.CreateOctahedralBone();
        (_boneVao, _boneVbo, _boneEbo) = UploadMesh(bone.Vertices, bone.Indices);
        _boneIndexCount = bone.Indices.Length;

        var sphere = PrimitiveMeshBuilder.CreateSphere();
        (_sphereVao, _sphereVbo, _sphereEbo) = UploadMesh(sphere.Vertices, sphere.Indices);
        _sphereIndexCount = sphere.Indices.Length;
    }

    private unsafe (uint vao, uint vbo, uint ebo) UploadMesh(SimpleVertex[] verts, uint[] inds)
    {
        uint vao = _gl.GenVertexArray();
        uint vbo = _gl.GenBuffer();
        uint ebo = _gl.GenBuffer();

        _gl.BindVertexArray(vao);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (SimpleVertex* ptr = verts)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(verts.Length * sizeof(SimpleVertex)), ptr, BufferUsageARB.StaticDraw);

        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (uint* ptr = inds)
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(inds.Length * sizeof(uint)), ptr, BufferUsageARB.StaticDraw);

        uint stride = (uint)Marshal.SizeOf<SimpleVertex>();
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)12);

        _gl.BindVertexArray(0);
        return (vao, vbo, ebo);
    }

    public unsafe void Render(
        Rig rig,
        PoseState pose,
        in Matrix4x4 view,
        in Matrix4x4 proj,
        Vector3 cameraPos,
        int selectedBoneIndex,
        bool xRay,
        Vector4? ghostTint = null)
    {
        if (rig.Bones.Count == 0) return;

        bool isGhost = ghostTint.HasValue;
        float jointRadius = Math.Clamp(rig.BoundsRadius * 0.022f, 0.010f, 0.035f);

        if (xRay && !isGhost)
            _gl.Disable(EnableCap.DepthTest);
        else
            _gl.Enable(EnableCap.DepthTest);

        if (isGhost)
        {
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            _gl.DepthMask(false);
        }

        _shader.Use();
        _shader.SetMatrix4("uView", view);
        _shader.SetMatrix4("uProj", proj);
        _shader.SetVector3("uCameraPos", cameraPos);

        // 1. Draw octahedral bone segments from parent -> child
        _gl.BindVertexArray(_boneVao);
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var bone = rig.Bones[i];
            if (bone.ParentIndex < 0) continue;

            // Skip synthetic Assimp pivot helper nodes in visual lines if zero-length
            Vector3 start = pose.WorldMatrices[bone.ParentIndex].Translation;
            Vector3 end = pose.WorldMatrices[i].Translation;
            Vector3 dir = end - start;
            float len = dir.Length();
            if (len < 1e-4f) continue;

            // Avoid drawing huge connector from world origin RootNode to Hips when parent is an unskinned container at origin
            if (bone.ParentIndex == 0 && rig.Bones[0].Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase) && len > 0.35f)
                continue;

            var model = BuildBoneTransform(start, end, len);
            Vector4 color = isGhost
                ? ghostTint!.Value
                : GetBoneColor(bone.Name, i == selectedBoneIndex || bone.ParentIndex == selectedBoneIndex);

            _shader.SetMatrix4("uModel", model);
            _shader.SetVector4("uColor", color);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)_boneIndexCount, DrawElementsType.UnsignedInt, null);
        }

        // 2. Draw joint spheres
        _gl.BindVertexArray(_sphereVao);
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var bone = rig.Bones[i];
            if (i == 0 && bone.Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase)) continue;

            Vector3 pos = pose.WorldMatrices[i].Translation;
            bool selected = i == selectedBoneIndex;
            float r = selected ? jointRadius * 1.45f : jointRadius;
            var model = Matrix4x4.CreateScale(r) * Matrix4x4.CreateTranslation(pos);

            Vector4 color = isGhost
                ? ghostTint!.Value
                : (selected
                    ? new Vector4(1.0f, 0.78f, 0.18f, 1.0f)
                    : GetBoneColor(bone.Name, false) * new Vector4(1.12f, 1.12f, 1.12f, 1f));

            _shader.SetMatrix4("uModel", model);
            _shader.SetVector4("uColor", color);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)_sphereIndexCount, DrawElementsType.UnsignedInt, null);
        }

        _gl.BindVertexArray(0);
        if (isGhost) _gl.DepthMask(true);
        _gl.Enable(EnableCap.DepthTest);
    }

    private static Matrix4x4 BuildBoneTransform(Vector3 start, Vector3 end, float length)
    {
        Vector3 up = (end - start) / length;
        Vector3 refAxis = MathF.Abs(up.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        Vector3 right = Vector3.Normalize(Vector3.Cross(refAxis, up));
        Vector3 forward = Vector3.Cross(up, right);

        // Scale Y by length and XZ proportional to clamped length so short fingers don't disappear and long spines stay sleek
        float thickness = Math.Clamp(length, 0.06f, 0.45f);

        return new Matrix4x4(
            right.X * thickness, right.Y * thickness, right.Z * thickness, 0f,
            up.X * length, up.Y * length, up.Z * length, 0f,
            forward.X * thickness, forward.Y * thickness, forward.Z * thickness, 0f,
            start.X, start.Y, start.Z, 1f);
    }

    private static Vector4 GetBoneColor(string name, bool selected)
    {
        if (selected) return new Vector4(1.0f, 0.75f, 0.18f, 1.0f);

        if (IsLeftName(name)) return new Vector4(0.32f, 0.68f, 0.96f, 1.0f);  // Cool cyan-blue (Left)
        if (IsRightName(name)) return new Vector4(0.94f, 0.48f, 0.36f, 1.0f); // Warm coral (Right)
        return new Vector4(0.76f, 0.80f, 0.86f, 1.0f);                        // Crisp silver (Center)
    }

    private static bool IsLeftName(string n)
        => n.Contains("Left", StringComparison.OrdinalIgnoreCase)
        || n.Contains(" L ", StringComparison.Ordinal)
        || n.EndsWith(" L", StringComparison.Ordinal)
        || n.EndsWith("_l", StringComparison.OrdinalIgnoreCase)
        || n.EndsWith(".l", StringComparison.OrdinalIgnoreCase)
        || n.Contains("_l_", StringComparison.OrdinalIgnoreCase);

    private static bool IsRightName(string n)
        => n.Contains("Right", StringComparison.OrdinalIgnoreCase)
        || n.Contains(" R ", StringComparison.Ordinal)
        || n.EndsWith(" R", StringComparison.Ordinal)
        || n.EndsWith("_r", StringComparison.OrdinalIgnoreCase)
        || n.EndsWith(".r", StringComparison.OrdinalIgnoreCase)
        || n.Contains("_r_", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _gl.DeleteVertexArray(_boneVao);
        _gl.DeleteBuffer(_boneVbo);
        _gl.DeleteBuffer(_boneEbo);
        _gl.DeleteVertexArray(_sphereVao);
        _gl.DeleteBuffer(_sphereVbo);
        _gl.DeleteBuffer(_sphereEbo);
        _shader.Dispose();
    }
}
