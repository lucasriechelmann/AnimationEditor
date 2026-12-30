using System.Numerics;
using AnimationEditor.Core.Math;
using Xunit;

namespace AnimationEditor.Tests;

public class CoordinateSpaceTests
{
    [Fact]
    public void Position_RoundTrip_UnityConversion_IsExact()
    {
        var p = new Vector3(1.25f, -3.5f, 4.75f);
        var unity = CoordinateSpace.ToUnityPosition(p);
        Assert.Equal(new Vector3(-1.25f, -3.5f, 4.75f), unity);
        Assert.Equal(p, CoordinateSpace.FromUnityPosition(unity));
    }

    [Fact]
    public void Rotation_ToUnity_MatchesReflectionMatrixConjugation()
    {
        // Verify S * R(q) * S == R(ToUnityRotation(q)) for arbitrary 3D rotations
        var q = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.65f, -0.42f, 1.13f));
        var qUnity = CoordinateSpace.ToUnityRotation(q);

        var reflectX = Matrix4x4.CreateScale(-1f, 1f, 1f);
        var expected = reflectX * Matrix4x4.CreateFromQuaternion(q) * reflectX;
        var actual = Matrix4x4.CreateFromQuaternion(qUnity);

        AssertMatrixClose(expected, actual, 1e-5f);

        // Round-trip back
        var back = CoordinateSpace.FromUnityRotation(qUnity);
        Assert.True(MathF.Abs(Quaternion.Dot(q, back)) > 0.99999f);
    }

    [Fact]
    public void EulerDegrees_RoundTripsWithQuaternion()
    {
        var euler = new Vector3(25f, -40f, 15f);
        var q = CoordinateSpace.EulerDegreesToQuaternion(euler);
        var back = CoordinateSpace.QuaternionToEulerDegrees(q);

        Assert.InRange(MathF.Abs(back.X - euler.X), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(back.Y - euler.Y), 0f, 1e-3f);
        Assert.InRange(MathF.Abs(back.Z - euler.Z), 0f, 1e-3f);
    }

    private static void AssertMatrixClose(Matrix4x4 a, Matrix4x4 b, float tol)
    {
        Assert.InRange(MathF.Abs(a.M11 - b.M11), 0f, tol);
        Assert.InRange(MathF.Abs(a.M12 - b.M12), 0f, tol);
        Assert.InRange(MathF.Abs(a.M13 - b.M13), 0f, tol);
        Assert.InRange(MathF.Abs(a.M21 - b.M21), 0f, tol);
        Assert.InRange(MathF.Abs(a.M22 - b.M22), 0f, tol);
        Assert.InRange(MathF.Abs(a.M23 - b.M23), 0f, tol);
        Assert.InRange(MathF.Abs(a.M31 - b.M31), 0f, tol);
        Assert.InRange(MathF.Abs(a.M32 - b.M32), 0f, tol);
        Assert.InRange(MathF.Abs(a.M33 - b.M33), 0f, tol);
    }
}
