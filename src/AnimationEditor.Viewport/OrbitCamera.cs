using System.Numerics;

namespace AnimationEditor.Viewport;

/// <summary>
/// Unity-style Scene View camera supporting Alt+Left orbit, Right-drag look/orbit, RMB+WASD/QE fly, Middle-drag pan, scroll zoom, and F-key framing.
/// </summary>
public sealed class OrbitCamera
{
    public Vector3 Target { get; set; } = new(0f, 0.9f, 0f);
    public float Distance { get; set; } = 3.2f;
    public float Yaw { get; set; } = 0.35f;   // Radians around Y
    public float Pitch { get; set; } = 0.22f; // Radians above horizon
    public float FovDegrees { get; set; } = 45f;
    public float NearPlane { get; set; } = 0.02f;
    public float FarPlane { get; set; } = 200f;

    public Vector3 Position
    {
        get
        {
            float cosPitch = MathF.Cos(Pitch);
            var offset = new Vector3(
                MathF.Sin(Yaw) * cosPitch,
                MathF.Sin(Pitch),
                MathF.Cos(Yaw) * cosPitch) * Distance;
            return Target + offset;
        }
    }

    public Vector3 Forward => Vector3.Normalize(Target - Position);
    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitY));
    public Vector3 Up => Vector3.Normalize(Vector3.Cross(Right, Forward));

    public Matrix4x4 GetViewMatrix() => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    public Matrix4x4 GetProjectionMatrix(float aspect)
    {
        float safeAspect = MathF.Max(aspect, 0.01f);
        return Matrix4x4.CreatePerspectiveFieldOfView(FovDegrees * (MathF.PI / 180f), safeAspect, NearPlane, FarPlane);
    }

    public void Orbit(float deltaX, float deltaY, float sensitivity = 0.006f)
    {
        Yaw -= deltaX * sensitivity;
        Pitch = Math.Clamp(Pitch + deltaY * sensitivity, -1.52f, 1.52f);
    }

    /// <summary>
    /// Unity Scene-View right-mouse free look: rotates around the camera eye position instead of pivot.
    /// </summary>
    public void FreeLook(float deltaX, float deltaY, float sensitivity = 0.0045f)
    {
        Vector3 eye = Position;
        Yaw -= deltaX * sensitivity;
        Pitch = Math.Clamp(Pitch + deltaY * sensitivity, -1.52f, 1.52f);

        float cosPitch = MathF.Cos(Pitch);
        var offset = new Vector3(
            MathF.Sin(Yaw) * cosPitch,
            MathF.Sin(Pitch),
            MathF.Cos(Yaw) * cosPitch) * Distance;
        Target = eye - offset;
    }

    public void Fly(float forwardInput, float rightInput, float upInput, float dt, bool fast)
    {
        float speed = MathF.Max(1.5f, Distance * 0.9f) * (fast ? 2.5f : 1.0f);
        Vector3 delta = (Forward * forwardInput + Right * rightInput + Vector3.UnitY * upInput) * (speed * dt);
        Target += delta;
    }

    public void Pan(float deltaX, float deltaY)
    {
        float scale = Distance * 0.0014f;
        Target -= Right * (deltaX * scale);
        Target += Up * (deltaY * scale);
    }

    public void Zoom(float scrollDelta)
    {
        float factor = MathF.Pow(0.88f, scrollDelta);
        Distance = Math.Clamp(Distance * factor, 0.25f, 80f);
    }

    public void FrameBounds(Vector3 center, float radius)
    {
        Target = center;
        float halfFov = (FovDegrees * 0.5f) * (MathF.PI / 180f);
        Distance = Math.Clamp((MathF.Max(radius, 0.35f) / MathF.Sin(halfFov)) * 1.15f, 0.6f, 50f);
    }

    public void SetPresetFront() { Yaw = 0f; Pitch = 0.08f; }
    public void SetPresetSide() { Yaw = MathF.PI * 0.5f; Pitch = 0.08f; }
    public void SetPresetBack() { Yaw = MathF.PI; Pitch = 0.08f; }
    public void SetPresetTop() { Yaw = 0f; Pitch = 1.50f; }
    public void SetPresetPerspective() { Yaw = 0.42f; Pitch = 0.24f; }

    /// <summary>
    /// Converts normalized viewport coordinates ([0,1]x[0,1], top-left origin) into a world-space ray.
    /// </summary>
    public (Vector3 Origin, Vector3 Direction) ScreenPointToRay(float u, float v, float aspect)
    {
        float ndcX = u * 2f - 1f;
        float ndcY = 1f - v * 2f;

        var viewProj = GetViewMatrix() * GetProjectionMatrix(aspect);
        if (!Matrix4x4.Invert(viewProj, out var invViewProj))
            return (Position, Forward);

        var nearClip = Vector4.Transform(new Vector4(ndcX, ndcY, -1f, 1f), invViewProj);
        var farClip = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), invViewProj);

        var nearWorld = new Vector3(nearClip.X, nearClip.Y, nearClip.Z) / nearClip.W;
        var farWorld = new Vector3(farClip.X, farClip.Y, farClip.Z) / farClip.W;
        return (nearWorld, Vector3.Normalize(farWorld - nearWorld));
    }
}
