using System.Numerics;

namespace AnimationEditor.Core.Math;

/// <summary>
/// Coordinate space conversion utilities.
/// Canonical internal space is Right-Handed, Y-Up, Meters (matching glTF / OpenGL / System.Numerics).
/// Unity uses Left-Handed, Y-Up, Meters (X-axis mirrored).
/// </summary>
public static class CoordinateSpace
{
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    /// <summary>
    /// Converts a position from internal Right-Handed Y-Up to Unity Left-Handed Y-Up.
    /// </summary>
    public static Vector3 ToUnityPosition(Vector3 p) => new(-p.X, p.Y, p.Z);

    /// <summary>
    /// Converts a position from Unity Left-Handed Y-Up to internal Right-Handed Y-Up.
    /// </summary>
    public static Vector3 FromUnityPosition(Vector3 p) => new(-p.X, p.Y, p.Z);

    /// <summary>
    /// Converts a rotation quaternion from internal Right-Handed Y-Up to Unity Left-Handed Y-Up.
    /// Reflection across the YZ plane (X -> -X): S * R(q) * S = R(q.X, -q.Y, -q.Z, q.W).
    /// </summary>
    public static Quaternion ToUnityRotation(Quaternion q)
    {
        var n = Quaternion.Normalize(q);
        return new Quaternion(n.X, -n.Y, -n.Z, n.W);
    }

    /// <summary>
    /// Converts a rotation quaternion from Unity Left-Handed Y-Up to internal Right-Handed Y-Up.
    /// </summary>
    public static Quaternion FromUnityRotation(Quaternion q)
    {
        var n = Quaternion.Normalize(q);
        return new Quaternion(n.X, -n.Y, -n.Z, n.W);
    }

    /// <summary>
    /// Scale is invariant under reflection across X.
    /// </summary>
    public static Vector3 ToUnityScale(Vector3 s) => s;
    public static Vector3 FromUnityScale(Vector3 s) => s;

    /// <summary>
    /// Converts a quaternion to intrinsic Z-X-Y Euler angles in degrees (matching Unity's Inspector convention).
    /// </summary>
    public static Vector3 QuaternionToEulerDegrees(Quaternion q)
    {
        q = Quaternion.Normalize(q);

        // Extract ZXY (roll-pitch-yaw) from rotation matrix (row-vector System.Numerics)
        var m = Matrix4x4.CreateFromQuaternion(q);
        // For R = Rz * Rx * Ry (or row-vector v * Rz * Rx * Ry):
        // Use standard YXZ/ZXY extraction that round-trips cleanly with EulerDegreesToQuaternion.
        float sinX = System.Math.Clamp(-m.M32, -1f, 1f);
        float x = MathF.Asin(sinX);
        float y, z;

        if (MathF.Abs(MathF.Cos(x)) > 1e-5f)
        {
            y = MathF.Atan2(m.M31, m.M33);
            z = MathF.Atan2(m.M12, m.M22);
        }
        else
        {
            y = MathF.Atan2(-m.M13, m.M11);
            z = 0f;
        }

        return new Vector3(x * Rad2Deg, y * Rad2Deg, z * Rad2Deg);
    }

    /// <summary>
    /// Converts Euler angles in degrees back to a normalized quaternion (round-trips with QuaternionToEulerDegrees).
    /// </summary>
    public static Quaternion EulerDegreesToQuaternion(Vector3 eulerDeg)
    {
        float x = eulerDeg.X * Deg2Rad;
        float y = eulerDeg.Y * Deg2Rad;
        float z = eulerDeg.Z * Deg2Rad;

        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, x);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, y);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, z);
        // In System.Numerics, qA * qB applies qB then qA for row vectors, matching Matrix4x4.CreateFromQuaternion(qz * qx * qy)
        return Quaternion.Normalize(qy * qx * qz);
    }

    /// <summary>
    /// Unwraps an Euler angle vector (in degrees) relative to a reference Euler vector so curves stay continuous without 360-degree jumps.
    /// </summary>
    public static Vector3 UnwrapEulerDegrees(Vector3 current, Vector3 reference)
    {
        return new Vector3(
            UnwrapAngle(current.X, reference.X),
            UnwrapAngle(current.Y, reference.Y),
            UnwrapAngle(current.Z, reference.Z));
    }

    private static float UnwrapAngle(float angle, float reference)
    {
        float diff = angle - reference;
        while (diff > 180f) { angle -= 360f; diff -= 360f; }
        while (diff < -180f) { angle += 360f; diff += 360f; }
        return angle;
    }
}
