using System.Numerics;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

/// <summary>
/// Renders an anti-aliased infinite XZ ground plane grid with X/Z axis highlights and smooth horizon fade.
/// </summary>
public sealed class GridRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly ShaderProgram _shader;
    private readonly uint _vao;

    private const string VertexShader = """
        #version 330 core
        out vec3 vNearPoint;
        out vec3 vFarPoint;
        uniform mat4 uInvViewProj;

        vec3 Unproject(float x, float y, float z) {
            vec4 p = uInvViewProj * vec4(x, y, z, 1.0);
            return p.xyz / p.w;
        }

        void main() {
            vec2 pos[6] = vec2[](
                vec2(-1.0, -1.0), vec2(1.0, -1.0), vec2(1.0, 1.0),
                vec2(-1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, 1.0)
            );
            vec2 p = pos[gl_VertexID];
            vNearPoint = Unproject(p.x, p.y, -1.0);
            vFarPoint  = Unproject(p.x, p.y,  1.0);
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec3 vNearPoint;
        in vec3 vFarPoint;
        out vec4 FragColor;

        uniform mat4 uViewProj;
        uniform vec3 uCameraPos;

        float GridLine(vec2 coord, float scale) {
            vec2 scaled = coord / scale;
            vec2 deriv = fwidth(scaled);
            vec2 grid = abs(fract(scaled - 0.5) - 0.5) / max(deriv, vec2(1e-4));
            float line = min(grid.x, grid.y);
            return 1.0 - min(line, 1.0);
        }

        void main() {
            float denom = vFarPoint.y - vNearPoint.y;
            if (abs(denom) < 1e-6) discard;
            float t = -vNearPoint.y / denom;
            if (t <= 0.0) discard;

            vec3 worldPos = vNearPoint + t * (vFarPoint - vNearPoint);

            // Compute depth for accurate intersection with characters/feet
            vec4 clipPos = uViewProj * vec4(worldPos, 1.0);
            float ndcDepth = clipPos.z / clipPos.w;
            gl_FragDepth = ndcDepth * 0.5 + 0.5;

            float dist = length(worldPos.xz - uCameraPos.xz);
            float fade = clamp(1.0 - dist / 28.0, 0.0, 1.0);
            fade *= fade;

            float minor = GridLine(worldPos.xz, 0.25) * 0.22;
            float major = GridLine(worldPos.xz, 1.0) * 0.45;
            vec3 color = vec3(0.45, 0.49, 0.56);
            float alpha = max(minor, major);

            // Axis highlights (X = Red, Z = Blue)
            vec2 axisDeriv = fwidth(worldPos.xz);
            float xAxis = 1.0 - min(abs(worldPos.z) / max(axisDeriv.y * 1.4, 1e-4), 1.0);
            float zAxis = 1.0 - min(abs(worldPos.x) / max(axisDeriv.x * 1.4, 1e-4), 1.0);

            if (xAxis > 0.01) {
                color = mix(color, vec3(0.88, 0.28, 0.32), xAxis);
                alpha = max(alpha, xAxis * 0.85);
            }
            if (zAxis > 0.01) {
                color = mix(color, vec3(0.28, 0.54, 0.92), zAxis);
                alpha = max(alpha, zAxis * 0.85);
            }

            alpha *= fade;
            if (alpha < 0.01) discard;
            FragColor = vec4(color, alpha);
        }
        """;

    public GridRenderer(GL gl)
    {
        _gl = gl;
        _shader = new ShaderProgram(gl, VertexShader, FragmentShader);
        _vao = _gl.GenVertexArray();
    }

    public void Render(in Matrix4x4 view, in Matrix4x4 proj, Vector3 cameraPos)
    {
        var viewProj = view * proj;
        if (!Matrix4x4.Invert(viewProj, out var invViewProj)) return;

        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthMask(false);

        _shader.Use();
        _shader.SetMatrix4("uViewProj", viewProj);
        _shader.SetMatrix4("uInvViewProj", invViewProj);
        _shader.SetVector3("uCameraPos", cameraPos);

        _gl.BindVertexArray(_vao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
        _gl.BindVertexArray(0);

        _gl.DepthMask(true);
    }

    public void Dispose()
    {
        _gl.DeleteVertexArray(_vao);
        _shader.Dispose();
    }
}
