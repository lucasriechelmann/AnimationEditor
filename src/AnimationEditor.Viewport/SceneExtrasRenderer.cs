using System.Numerics;
using System.Runtime.InteropServices;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct LineVertex(Vector3 Position, Vector4 Color);

/// <summary>
/// Renders stylized articulated mannequin bodies (for skeleton-only rigs), attached weapon/shield proxy props,
/// translucent active 3D hitboxes, 3D bone motion trails, root-motion floor paths, and foot-slide warning rings.
/// </summary>
public sealed class SceneExtrasRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly ShaderProgram _litShader;
    private readonly ShaderProgram _lineShader;

    private readonly uint _boxVao, _boxVbo, _boxEbo;
    private readonly uint _boxIdxCount;

    private readonly uint _cylVao, _cylVbo, _cylEbo;
    private readonly uint _cylIdxCount;

    private readonly uint _sphVao, _sphVbo, _sphEbo;
    private readonly uint _sphIdxCount;

    private readonly uint _lineVao, _lineVbo;
    private int _lineVboCapacity = 8192;
    private readonly List<LineVertex> _lineBatch = new(2048);

    private const string LitVS = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uModel;
        uniform mat4 uView;
        uniform mat4 uProj;
        out vec3 vNormal;
        out vec3 vWorldPos;
        void main() {
            vec4 w = uModel * vec4(aPos, 1.0);
            vWorldPos = w.xyz;
            vNormal = normalize(mat3(uModel) * aNormal);
            gl_Position = uProj * uView * w;
        }
        """;

    private const string LitFS = """
        #version 330 core
        in vec3 vNormal;
        in vec3 vWorldPos;
        out vec4 FragColor;
        uniform vec4 uColor;
        uniform vec3 uCameraPos;
        void main() {
            vec3 N = normalize(vNormal);
            vec3 V = normalize(uCameraPos - vWorldPos);
            vec3 L1 = normalize(vec3(0.55, 0.85, 0.65));
            vec3 L2 = normalize(vec3(-0.65, 0.35, -0.5));
            float diff = max(dot(N, L1), 0.0) * 0.70 + max(dot(N, L2), 0.0) * 0.28;
            float rim = pow(1.0 - max(dot(N, V), 0.0), 2.5) * 0.22;
            float hemi = mix(0.26, 0.50, N.y * 0.5 + 0.5);
            vec3 lit = uColor.rgb * (hemi + diff) + vec3(rim * 0.65);
            FragColor = vec4(lit, uColor.a);
        }
        """;

    private const string LineVS = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uViewProj;
        out vec4 vColor;
        void main() {
            vColor = aColor;
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string LineFS = """
        #version 330 core
        in vec4 vColor;
        out vec4 FragColor;
        void main() {
            FragColor = vColor;
        }
        """;

    public unsafe SceneExtrasRenderer(GL gl)
    {
        _gl = gl;
        _litShader = new ShaderProgram(gl, LitVS, LitFS);
        _lineShader = new ShaderProgram(gl, LineVS, LineFS);

        var box = PrimitiveMeshBuilder.CreateBox();
        (_boxVao, _boxVbo, _boxEbo) = UploadLitMesh(box.Vertices, box.Indices);
        _boxIdxCount = (uint)box.Indices.Length;

        var cyl = PrimitiveMeshBuilder.CreateCylinder();
        (_cylVao, _cylVbo, _cylEbo) = UploadLitMesh(cyl.Vertices, cyl.Indices);
        _cylIdxCount = (uint)cyl.Indices.Length;

        var sph = PrimitiveMeshBuilder.CreateSphere();
        (_sphVao, _sphVbo, _sphEbo) = UploadLitMesh(sph.Vertices, sph.Indices);
        _sphIdxCount = (uint)sph.Indices.Length;

        _lineVao = _gl.GenVertexArray();
        _lineVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_lineVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_lineVboCapacity * Marshal.SizeOf<LineVertex>()), null, BufferUsageARB.StreamDraw);
        uint lStride = (uint)Marshal.SizeOf<LineVertex>();
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, lStride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, lStride, (void*)12);
        _gl.BindVertexArray(0);
    }

    private unsafe (uint vao, uint vbo, uint ebo) UploadLitMesh(SimpleVertex[] verts, uint[] inds)
    {
        uint vao = _gl.GenVertexArray();
        uint vbo = _gl.GenBuffer();
        uint ebo = _gl.GenBuffer();
        _gl.BindVertexArray(vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (SimpleVertex* ptr = verts)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(verts.Length * Marshal.SizeOf<SimpleVertex>()), ptr, BufferUsageARB.StaticDraw);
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

    /// <summary>
    /// Renders an auto-fitted stylized articulated mannequin proxy over any skeleton (ideal for skeleton-only FBXs).
    /// </summary>
    public unsafe void RenderMannequinProxy(Rig rig, PoseState pose, in Matrix4x4 view, in Matrix4x4 proj, Vector3 camPos)
    {
        if (rig.Bones.Count == 0) return;

        _gl.Enable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.Blend);
        _gl.DepthMask(true);

        _litShader.Use();
        _litShader.SetMatrix4("uView", view);
        _litShader.SetMatrix4("uProj", proj);
        _litShader.SetVector3("uCameraPos", camPos);

        Vector4 torsoCol = new(0.46f, 0.52f, 0.60f, 1f);
        Vector4 limbCol = new(0.64f, 0.69f, 0.76f, 1f);
        Vector4 jointCol = new(0.28f, 0.34f, 0.42f, 1f);
        Vector4 headCol = new(0.76f, 0.80f, 0.86f, 1f);

        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var bone = rig.Bones[i];
            if (bone.ParentIndex < 0) continue;
            string n = bone.Name;

            // Skip finger micro-bones and root container connectors in mannequin mode so silhouette stays clean
            if (n.Contains("Finger", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Thumb", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Index", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Middle", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Ring", StringComparison.OrdinalIgnoreCase)
                || n.Contains("Pinky", StringComparison.OrdinalIgnoreCase))
                continue;

            Vector3 start = pose.WorldMatrices[bone.ParentIndex].Translation;
            Vector3 end = pose.WorldMatrices[i].Translation;
            float len = Vector3.Distance(start, end);
            if (len < 0.02f) continue;

            if (bone.ParentIndex <= 1 && (rig.Bones[bone.ParentIndex].Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase)
                || rig.Bones[bone.ParentIndex].Name.Equals("root", StringComparison.OrdinalIgnoreCase)) && len > 0.35f)
                continue;

            float radius = DetermineLimbRadius(n, len);
            Vector4 color = IsTorsoBone(n) ? torsoCol : limbCol;

            var model = BuildSegmentTransform(start, end, len, radius);
            DrawLitPrimitive(_cylVao, _cylIdxCount, model, color);

            // Joint cap sphere
            DrawLitPrimitive(_sphVao, _sphIdxCount, Matrix4x4.CreateScale(radius * 1.05f) * Matrix4x4.CreateTranslation(start), jointCol);
            DrawLitPrimitive(_sphVao, _sphIdxCount, Matrix4x4.CreateScale(radius * 0.92f) * Matrix4x4.CreateTranslation(end), jointCol);

            // Stylized Head capsule
            if (n.Contains("Head", StringComparison.OrdinalIgnoreCase) && !n.Contains("Top", StringComparison.OrdinalIgnoreCase))
            {
                Vector3 headCenter = end + Vector3.UnitY * 0.09f;
                var headMat = Matrix4x4.CreateScale(0.095f, 0.115f, 0.105f) * Matrix4x4.CreateTranslation(headCenter);
                DrawLitPrimitive(_sphVao, _sphIdxCount, headMat, headCol);
            }
        }
    }

    /// <summary>
    /// Renders attached proxy weapons/shields/props mounted to bones.
    /// </summary>
    public void RenderProps(Rig rig, PoseState pose, IReadOnlyList<PropAttachment> props, in Matrix4x4 view, in Matrix4x4 proj, Vector3 camPos)
    {
        if (props.Count == 0) return;

        _gl.Enable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.Blend);
        _litShader.Use();
        _litShader.SetMatrix4("uView", view);
        _litShader.SetMatrix4("uProj", proj);
        _litShader.SetVector3("uCameraPos", camPos);

        foreach (var prop in props)
        {
            if (!prop.Visible) continue;
            int bi = rig.ResolveBoneIndex(prop.BonePath);
            if (bi < 0 || bi >= pose.BoneCount) continue;

            var localMat = Matrix4x4.CreateScale(prop.Scale)
                         * Matrix4x4.CreateFromQuaternion(CoordinateSpace.EulerDegreesToQuaternion(prop.LocalEulerDegrees))
                         * Matrix4x4.CreateTranslation(prop.LocalOffset);
            var world = localMat * pose.WorldMatrices[bi];

            switch (prop.Kind)
            {
                case ProxyPropKind.Sword:
                    DrawSwordMesh(world, bladeLen: 0.78f, bladeWidth: 0.045f);
                    break;
                case ProxyPropKind.TwoHandSword:
                    DrawSwordMesh(world, bladeLen: 1.15f, bladeWidth: 0.06f);
                    break;
                case ProxyPropKind.Shield:
                    DrawLitPrimitive(_cylVao, _cylIdxCount, Matrix4x4.CreateScale(0.28f, 0.04f, 0.28f) * Matrix4x4.CreateRotationX(MathF.PI * 0.5f) * world, new Vector4(0.55f, 0.44f, 0.30f, 1f));
                    DrawLitPrimitive(_sphVao, _sphIdxCount, Matrix4x4.CreateScale(0.08f, 0.08f, 0.05f) * world, new Vector4(0.75f, 0.78f, 0.84f, 1f));
                    break;
                case ProxyPropKind.Staff:
                    DrawLitPrimitive(_cylVao, _cylIdxCount, Matrix4x4.CreateScale(0.022f, 1.65f, 0.022f) * Matrix4x4.CreateTranslation(0f, -0.55f, 0f) * world, new Vector4(0.45f, 0.30f, 0.18f, 1f));
                    DrawLitPrimitive(_sphVao, _sphIdxCount, Matrix4x4.CreateScale(0.075f) * Matrix4x4.CreateTranslation(0f, 1.12f, 0f) * world, new Vector4(0.32f, 0.85f, 1.0f, 1f));
                    break;
                default:
                    DrawLitPrimitive(_boxVao, _boxIdxCount, Matrix4x4.CreateScale(0.22f) * world, new Vector4(0.85f, 0.60f, 0.25f, 1f));
                    break;
            }
        }
    }

    private void DrawSwordMesh(in Matrix4x4 world, float bladeLen, float bladeWidth)
    {
        // Grip
        DrawLitPrimitive(_cylVao, _cylIdxCount, Matrix4x4.CreateScale(0.018f, 0.24f, 0.018f) * Matrix4x4.CreateTranslation(0f, -0.18f, 0f) * world, new Vector4(0.28f, 0.20f, 0.14f, 1f));
        // Crossguard
        DrawLitPrimitive(_boxVao, _boxIdxCount, Matrix4x4.CreateScale(0.22f, 0.028f, 0.038f) * Matrix4x4.CreateTranslation(0f, 0.06f, 0f) * world, new Vector4(0.78f, 0.66f, 0.28f, 1f));
        // Blade
        DrawLitPrimitive(_boxVao, _boxIdxCount, Matrix4x4.CreateScale(bladeWidth, bladeLen, 0.014f) * Matrix4x4.CreateTranslation(0f, 0.07f + bladeLen * 0.5f, 0f) * world, new Vector4(0.82f, 0.86f, 0.92f, 1f));
    }

    /// <summary>
    /// Renders translucent 3D bone-attached hitbox/hurtbox volumes that illuminate during their active frame window.
    /// </summary>
    public void RenderHitboxes(Rig rig, PoseState pose, IReadOnlyList<HitboxVolume> hitboxes, float currentTime, in Matrix4x4 view, in Matrix4x4 proj, Vector3 camPos)
    {
        if (hitboxes.Count == 0) return;

        _gl.Enable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.DepthMask(false);

        _litShader.Use();
        _litShader.SetMatrix4("uView", view);
        _litShader.SetMatrix4("uProj", proj);
        _litShader.SetVector3("uCameraPos", camPos);

        foreach (var hb in hitboxes)
        {
            int bi = rig.ResolveBoneIndex(hb.BonePath);
            if (bi < 0 || bi >= pose.BoneCount) continue;

            bool active = hb.IsActiveAt(currentTime);
            Vector4 col = hb.IsHurtbox
                ? (active ? new Vector4(0.22f, 0.88f, 0.42f, 0.38f) : new Vector4(0.22f, 0.88f, 0.42f, 0.08f))
                : (active ? new Vector4(0.98f, 0.22f, 0.22f, 0.44f) : new Vector4(0.98f, 0.55f, 0.22f, 0.08f));

            var local = Matrix4x4.CreateScale(hb.Size) * Matrix4x4.CreateTranslation(hb.LocalOffset);
            var world = local * pose.WorldMatrices[bi];

            if (hb.Shape == HitboxShape.Sphere)
                DrawLitPrimitive(_sphVao, _sphIdxCount, world, col);
            else if (hb.Shape == HitboxShape.Capsule)
                DrawLitPrimitive(_cylVao, _cylIdxCount, Matrix4x4.CreateTranslation(0f, -0.5f, 0f) * world, col);
            else
                DrawLitPrimitive(_boxVao, _boxIdxCount, world, col);
        }

        _gl.DepthMask(true);
    }

    /// <summary>
    /// Renders 3D Motion Trails (for selected bone), Root Motion floor path, and Foot-Slide warning rings.
    /// </summary>
    public unsafe void RenderDebugLines(
        Rig? rig,
        AnimationClip? clip,
        PoseEvaluationOptions evalOptions,
        float currentTime,
        int selectedBoneIndex,
        bool showMotionTrail,
        bool showRootMotionPath,
        IReadOnlyList<FootSlideFrame>? footSlideFrames,
        in Matrix4x4 view,
        in Matrix4x4 proj)
    {
        if (rig == null || clip == null || clip.Duration <= 1e-4f) return;

        _lineBatch.Clear();

        // 1. 3D Bone Motion Trail / Arc
        if (showMotionTrail && selectedBoneIndex >= 0 && selectedBoneIndex < rig.Bones.Count)
        {
            float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
            int samples = Math.Clamp((int)MathF.Ceiling(clip.Duration * fps), 6, 150);
            var tempPose = new PoseState(rig.Bones.Count);
            Vector3 prevPt = Vector3.Zero;

            for (int i = 0; i <= samples; i++)
            {
                float u = i / (float)samples;
                float t = clip.Duration * u;
                PoseEvaluator.Evaluate(rig, clip, t, tempPose, evalOptions);
                Vector3 pt = tempPose.WorldMatrices[selectedBoneIndex].Translation;

                var col = Vector4.Lerp(new Vector4(0.18f, 0.85f, 1.0f, 0.95f), new Vector4(1.0f, 0.55f, 0.18f, 0.95f), u);
                if (i > 0)
                {
                    _lineBatch.Add(new LineVertex(prevPt, col));
                    _lineBatch.Add(new LineVertex(pt, col));
                }

                // Small frame tick cross along the arc
                float tick = 0.012f;
                var tickCol = MathF.Abs(t - currentTime) < (0.7f / fps)
                    ? new Vector4(1f, 0.95f, 0.2f, 1f)
                    : col;
                _lineBatch.Add(new LineVertex(pt - Vector3.UnitY * tick, tickCol));
                _lineBatch.Add(new LineVertex(pt + Vector3.UnitY * tick, tickCol));

                prevPt = pt;
            }
        }

        // 2. Root Motion Floor Path
        if (showRootMotionPath)
        {
            var path = MotionAnalysisTools.SampleRootMotionPath(rig, clip, 90);
            for (int i = 1; i < path.Count; i++)
            {
                var p0 = path[i - 1].Position;
                var p1 = path[i].Position;
                float speedNorm = Math.Clamp(path[i].HorizontalSpeed / 3.0f, 0f, 1f);
                var col = Vector4.Lerp(new Vector4(0.25f, 0.88f, 0.52f, 0.9f), new Vector4(1.0f, 0.38f, 0.22f, 0.95f), speedNorm);
                _lineBatch.Add(new LineVertex(p0, col));
                _lineBatch.Add(new LineVertex(p1, col));
            }
        }

        // 3. Foot-Slide Floor Warning Rings
        if (footSlideFrames != null && footSlideFrames.Count > 0)
        {
            foreach (var f in footSlideFrames)
            {
                if (!f.IsSliding) continue;
                bool isNow = MathF.Abs(f.Time - currentTime) < 0.04f;
                var ringCol = isNow ? new Vector4(1f, 0.15f, 0.15f, 1f) : new Vector4(1f, 0.32f, 0.22f, 0.55f);
                AddFloorCircle(new Vector3(f.FootPos.X, 0.015f, f.FootPos.Z), isNow ? 0.11f : 0.06f, ringCol, 14);
            }
        }

        if (_lineBatch.Count == 0) return;

        // Upload & draw batched lines
        _gl.Enable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        _gl.BindVertexArray(_lineVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        if (_lineBatch.Count > _lineVboCapacity)
        {
            _lineVboCapacity = _lineBatch.Count + 1024;
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_lineVboCapacity * Marshal.SizeOf<LineVertex>()), null, BufferUsageARB.StreamDraw);
        }

        var span = CollectionsMarshal.AsSpan(_lineBatch);
        fixed (LineVertex* ptr = span)
            _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(span.Length * Marshal.SizeOf<LineVertex>()), ptr);

        _lineShader.Use();
        _lineShader.SetMatrix4("uViewProj", view * proj);
        _gl.DrawArrays(PrimitiveType.Lines, 0, (uint)_lineBatch.Count);
        _gl.BindVertexArray(0);
    }

    private void AddFloorCircle(Vector3 center, float radius, Vector4 color, int segments)
    {
        for (int i = 0; i < segments; i++)
        {
            float a0 = (i / (float)segments) * MathF.PI * 2f;
            float a1 = ((i + 1) / (float)segments) * MathF.PI * 2f;
            var p0 = center + new Vector3(MathF.Cos(a0) * radius, 0f, MathF.Sin(a0) * radius);
            var p1 = center + new Vector3(MathF.Cos(a1) * radius, 0f, MathF.Sin(a1) * radius);
            _lineBatch.Add(new LineVertex(p0, color));
            _lineBatch.Add(new LineVertex(p1, color));
        }
    }

    private unsafe void DrawLitPrimitive(uint vao, uint indexCount, in Matrix4x4 model, Vector4 color)
    {
        _litShader.SetMatrix4("uModel", model);
        _litShader.SetVector4("uColor", color);
        _gl.BindVertexArray(vao);
        _gl.DrawElements(PrimitiveType.Triangles, indexCount, DrawElementsType.UnsignedInt, null);
        _gl.BindVertexArray(0);
    }

    private static Matrix4x4 BuildSegmentTransform(Vector3 start, Vector3 end, float length, float radius)
    {
        Vector3 up = (end - start) / length;
        Vector3 refAxis = MathF.Abs(up.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        Vector3 right = Vector3.Normalize(Vector3.Cross(refAxis, up));
        Vector3 forward = Vector3.Cross(up, right);

        return new Matrix4x4(
            right.X * radius, right.Y * radius, right.Z * radius, 0f,
            up.X * length, up.Y * length, up.Z * length, 0f,
            forward.X * radius, forward.Y * radius, forward.Z * radius, 0f,
            start.X, start.Y, start.Z, 1f);
    }

    private static bool IsTorsoBone(string n)
        => n.Contains("Spine", StringComparison.OrdinalIgnoreCase)
        || n.Contains("Chest", StringComparison.OrdinalIgnoreCase)
        || n.Contains("Pelvis", StringComparison.OrdinalIgnoreCase)
        || n.Contains("Hips", StringComparison.OrdinalIgnoreCase);

    private static float DetermineLimbRadius(string n, float length)
    {
        if (n.Contains("Chest", StringComparison.OrdinalIgnoreCase) || n.Contains("Spine2", StringComparison.OrdinalIgnoreCase))
            return 0.115f;
        if (n.Contains("Spine", StringComparison.OrdinalIgnoreCase) || n.Contains("Pelvis", StringComparison.OrdinalIgnoreCase) || n.Contains("Hips", StringComparison.OrdinalIgnoreCase))
            return 0.095f;
        if (n.Contains("Thigh", StringComparison.OrdinalIgnoreCase) || n.Contains("UpperLeg", StringComparison.OrdinalIgnoreCase))
            return 0.068f;
        if (n.Contains("Calf", StringComparison.OrdinalIgnoreCase) || n.Contains("LowerLeg", StringComparison.OrdinalIgnoreCase))
            return 0.052f;
        if (n.Contains("UpperArm", StringComparison.OrdinalIgnoreCase) || n.Contains("Clavicle", StringComparison.OrdinalIgnoreCase))
            return 0.048f;
        if (n.Contains("Forearm", StringComparison.OrdinalIgnoreCase))
            return 0.040f;
        if (n.Contains("Foot", StringComparison.OrdinalIgnoreCase) || n.Contains("Toe", StringComparison.OrdinalIgnoreCase))
            return 0.042f;
        return Math.Clamp(length * 0.16f, 0.025f, 0.065f);
    }

    public void Dispose()
    {
        _gl.DeleteVertexArray(_boxVao); _gl.DeleteBuffer(_boxVbo); _gl.DeleteBuffer(_boxEbo);
        _gl.DeleteVertexArray(_cylVao); _gl.DeleteBuffer(_cylVbo); _gl.DeleteBuffer(_cylEbo);
        _gl.DeleteVertexArray(_sphVao); _gl.DeleteBuffer(_sphVbo); _gl.DeleteBuffer(_sphEbo);
        _gl.DeleteVertexArray(_lineVao); _gl.DeleteBuffer(_lineVbo);
        _litShader.Dispose();
        _lineShader.Dispose();
    }
}
