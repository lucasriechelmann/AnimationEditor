using System.Numerics;
using AnimationEditor.Core.Math;

namespace AnimationEditor.Core.Model;

public sealed class BoneTrack
{
    public string BonePath { get; set; } = string.Empty;

    public AnimationCurve PosX { get; } = new();
    public AnimationCurve PosY { get; } = new();
    public AnimationCurve PosZ { get; } = new();

    public AnimationCurve RotX { get; } = new();
    public AnimationCurve RotY { get; } = new();
    public AnimationCurve RotZ { get; } = new();
    public AnimationCurve RotW { get; } = new();

    public AnimationCurve ScaleX { get; } = new();
    public AnimationCurve ScaleY { get; } = new();
    public AnimationCurve ScaleZ { get; } = new();

    public bool HasPosition => !PosX.IsEmpty || !PosY.IsEmpty || !PosZ.IsEmpty;
    public bool HasRotation => !RotX.IsEmpty || !RotY.IsEmpty || !RotZ.IsEmpty || !RotW.IsEmpty;
    public bool HasScale => !ScaleX.IsEmpty || !ScaleY.IsEmpty || !ScaleZ.IsEmpty;

    public void AddPositionKey(float time, Vector3 pos, TangentMode mode = TangentMode.Linear)
    {
        PosX.AddKey(time, pos.X, mode);
        PosY.AddKey(time, pos.Y, mode);
        PosZ.AddKey(time, pos.Z, mode);
    }

    public void AddRotationKey(float time, Quaternion rot, TangentMode mode = TangentMode.Linear)
    {
        rot = Quaternion.Normalize(rot);
        RotX.AddKey(time, rot.X, mode);
        RotY.AddKey(time, rot.Y, mode);
        RotZ.AddKey(time, rot.Z, mode);
        RotW.AddKey(time, rot.W, mode);
    }

    public void AddScaleKey(float time, Vector3 scale, TangentMode mode = TangentMode.Linear)
    {
        ScaleX.AddKey(time, scale.X, mode);
        ScaleY.AddKey(time, scale.Y, mode);
        ScaleZ.AddKey(time, scale.Z, mode);
    }

    public Vector3 EvaluatePosition(float time, Vector3 fallback)
    {
        if (!HasPosition) return fallback;
        return new Vector3(
            PosX.IsEmpty ? fallback.X : PosX.Evaluate(time),
            PosY.IsEmpty ? fallback.Y : PosY.Evaluate(time),
            PosZ.IsEmpty ? fallback.Z : PosZ.Evaluate(time));
    }

    public Quaternion EvaluateRotation(float time, Quaternion fallback)
    {
        if (!HasRotation) return fallback;

        // If all four quaternion curves share the same key count and linear mode, use true Slerp on the segment
        // Otherwise evaluate the Hermite curves and normalize (matches Unity's Quaternion curve evaluation).
        float x = RotX.IsEmpty ? fallback.X : RotX.Evaluate(time);
        float y = RotY.IsEmpty ? fallback.Y : RotY.Evaluate(time);
        float z = RotZ.IsEmpty ? fallback.Z : RotZ.Evaluate(time);
        float w = RotW.IsEmpty ? fallback.W : RotW.Evaluate(time);
        var q = new Quaternion(x, y, z, w);
        float lenSq = q.LengthSquared();
        return lenSq > 1e-10f ? Quaternion.Normalize(q) : fallback;
    }

    public Vector3 EvaluateScale(float time, Vector3 fallback)
    {
        if (!HasScale) return fallback;
        return new Vector3(
            ScaleX.IsEmpty ? fallback.X : ScaleX.Evaluate(time),
            ScaleY.IsEmpty ? fallback.Y : ScaleY.Evaluate(time),
            ScaleZ.IsEmpty ? fallback.Z : ScaleZ.Evaluate(time));
    }

    /// <summary>
    /// Ensures consecutive quaternion keyframes lie in the same hemisphere so curve interpolation always takes the shortest path.
    /// </summary>
    public void EnsureQuaternionContinuity()
    {
        int n = System.Math.Min(System.Math.Min(RotX.Count, RotY.Count), System.Math.Min(RotZ.Count, RotW.Count));
        if (n < 2) return;

        var prev = new Quaternion(RotX[0].Value, RotY[0].Value, RotZ[0].Value, RotW[0].Value);
        for (int i = 1; i < n; i++)
        {
            var curr = new Quaternion(RotX[i].Value, RotY[i].Value, RotZ[i].Value, RotW[i].Value);
            if (Quaternion.Dot(prev, curr) < 0f)
            {
                curr = new Quaternion(-curr.X, -curr.Y, -curr.Z, -curr.W);
                var kx = RotX[i]; kx.Value = curr.X; kx.InTangent = -kx.InTangent; kx.OutTangent = -kx.OutTangent; RotX[i] = kx;
                var ky = RotY[i]; ky.Value = curr.Y; ky.InTangent = -ky.InTangent; ky.OutTangent = -ky.OutTangent; RotY[i] = ky;
                var kz = RotZ[i]; kz.Value = curr.Z; kz.InTangent = -kz.InTangent; kz.OutTangent = -kz.OutTangent; RotZ[i] = kz;
                var kw = RotW[i]; kw.Value = curr.W; kw.InTangent = -kw.InTangent; kw.OutTangent = -kw.OutTangent; RotW[i] = kw;
            }
            prev = curr;
        }
    }

    public float GetMaxTime()
    {
        float max = 0f;
        if (!PosX.IsEmpty) max = MathF.Max(max, PosX.EndTime);
        if (!PosY.IsEmpty) max = MathF.Max(max, PosY.EndTime);
        if (!PosZ.IsEmpty) max = MathF.Max(max, PosZ.EndTime);
        if (!RotX.IsEmpty) max = MathF.Max(max, RotX.EndTime);
        if (!RotY.IsEmpty) max = MathF.Max(max, RotY.EndTime);
        if (!RotZ.IsEmpty) max = MathF.Max(max, RotZ.EndTime);
        if (!RotW.IsEmpty) max = MathF.Max(max, RotW.EndTime);
        if (!ScaleX.IsEmpty) max = MathF.Max(max, ScaleX.EndTime);
        if (!ScaleY.IsEmpty) max = MathF.Max(max, ScaleY.EndTime);
        if (!ScaleZ.IsEmpty) max = MathF.Max(max, ScaleZ.EndTime);
        return max;
    }

    public BoneTrack Clone()
    {
        var copy = new BoneTrack { BonePath = BonePath };
        CopyCurveInto(PosX, copy.PosX);
        CopyCurveInto(PosY, copy.PosY);
        CopyCurveInto(PosZ, copy.PosZ);
        CopyCurveInto(RotX, copy.RotX);
        CopyCurveInto(RotY, copy.RotY);
        CopyCurveInto(RotZ, copy.RotZ);
        CopyCurveInto(RotW, copy.RotW);
        CopyCurveInto(ScaleX, copy.ScaleX);
        CopyCurveInto(ScaleY, copy.ScaleY);
        CopyCurveInto(ScaleZ, copy.ScaleZ);
        return copy;
    }

    public void CopyFrom(BoneTrack source)
    {
        BonePath = source.BonePath;
        CopyCurveInto(source.PosX, PosX);
        CopyCurveInto(source.PosY, PosY);
        CopyCurveInto(source.PosZ, PosZ);
        CopyCurveInto(source.RotX, RotX);
        CopyCurveInto(source.RotY, RotY);
        CopyCurveInto(source.RotZ, RotZ);
        CopyCurveInto(source.RotW, RotW);
        CopyCurveInto(source.ScaleX, ScaleX);
        CopyCurveInto(source.ScaleY, ScaleY);
        CopyCurveInto(source.ScaleZ, ScaleZ);
    }

    private static void CopyCurveInto(AnimationCurve src, AnimationCurve dst)
    {
        dst.Clear();
        dst.AddKeysSortedUnsafe(src.Keys);
    }
}

public sealed class AnimationEventMarker
{
    public float Time { get; set; }
    public string FunctionName { get; set; } = string.Empty;
    public string StringParameter { get; set; } = string.Empty;
    public float FloatParameter { get; set; }
    public int IntParameter { get; set; }
}

/// <summary>
/// Custom gameplay float curve (exports directly to Unity .anim m_FloatCurves, e.g., AttackWindow, FootstepWeight).
/// </summary>
public sealed class CustomFloatCurve
{
    public string Name { get; set; } = "AttackWindow";
    public string Path { get; set; } = string.Empty;
    public AnimationCurve Curve { get; } = new();

    public CustomFloatCurve Clone()
    {
        var c = new CustomFloatCurve { Name = Name, Path = Path };
        c.Curve.AddKeysSortedUnsafe(Curve.Keys);
        return c;
    }
}

public enum HitboxShape
{
    Box,
    Sphere,
    Capsule
}

/// <summary>
/// Bone-attached 3D hitbox/hurtbox volume active during [StartTime, EndTime].
/// </summary>
public sealed class HitboxVolume
{
    public string Name { get; set; } = "WeaponHitbox";
    public string BonePath { get; set; } = string.Empty;
    public HitboxShape Shape { get; set; } = HitboxShape.Capsule;
    public Vector3 LocalOffset { get; set; } = new(0f, 0.35f, 0f);
    public Vector3 Size { get; set; } = new(0.14f, 0.65f, 0.14f);
    public float StartTime { get; set; } = 0.2f;
    public float EndTime { get; set; } = 0.6f;
    public bool IsHurtbox { get; set; } = false;

    public bool IsActiveAt(float t) => t >= StartTime && t <= EndTime;

    public HitboxVolume Clone() => new()
    {
        Name = Name,
        BonePath = BonePath,
        Shape = Shape,
        LocalOffset = LocalOffset,
        Size = Size,
        StartTime = StartTime,
        EndTime = EndTime,
        IsHurtbox = IsHurtbox
    };
}

public enum ProxyPropKind
{
    Sword,
    TwoHandSword,
    Shield,
    Staff,
    Box
}

/// <summary>
/// Visual proxy prop attached to a bone for previewing weapon/shield arcs.
/// </summary>
public sealed class PropAttachment
{
    public string Name { get; set; } = "Proxy Sword";
    public string BonePath { get; set; } = string.Empty;
    public ProxyPropKind Kind { get; set; } = ProxyPropKind.TwoHandSword;
    public Vector3 LocalOffset { get; set; } = Vector3.Zero;
    public Vector3 LocalEulerDegrees { get; set; } = Vector3.Zero;
    public float Scale { get; set; } = 1.0f;
    public bool Visible { get; set; } = true;
}

public sealed class AnimationClip
{
    public string Name { get; set; } = "New Clip";
    public string? SourcePath { get; set; }
    public float Duration { get; set; } = 1f;
    public float SampleRate { get; set; } = 30f;
    public bool Loop { get; set; } = true;

    public List<BoneTrack> Tracks { get; } = new();
    public List<AnimationEventMarker> Events { get; } = new();
    public List<CustomFloatCurve> FloatCurves { get; } = new();
    public List<HitboxVolume> Hitboxes { get; } = new();

    public BoneTrack GetOrCreateTrack(string bonePath)
    {
        foreach (var t in Tracks)
        {
            if (string.Equals(t.BonePath, bonePath, StringComparison.Ordinal))
                return t;
        }
        var created = new BoneTrack { BonePath = bonePath };
        Tracks.Add(created);
        return created;
    }

    public BoneTrack? FindTrack(string bonePath)
    {
        foreach (var t in Tracks)
        {
            if (string.Equals(t.BonePath, bonePath, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    public void RecalculateDuration()
    {
        float max = 0f;
        foreach (var track in Tracks)
        {
            max = MathF.Max(max, track.GetMaxTime());
        }
        if (max > 0f) Duration = max;
    }

    public AnimationClip Clone()
    {
        var copy = new AnimationClip
        {
            Name = Name,
            SourcePath = SourcePath,
            Duration = Duration,
            SampleRate = SampleRate,
            Loop = Loop
        };
        foreach (var t in Tracks) copy.Tracks.Add(t.Clone());
        foreach (var e in Events)
        {
            copy.Events.Add(new AnimationEventMarker
            {
                Time = e.Time,
                FunctionName = e.FunctionName,
                StringParameter = e.StringParameter,
                FloatParameter = e.FloatParameter,
                IntParameter = e.IntParameter
            });
        }
        foreach (var fc in FloatCurves) copy.FloatCurves.Add(fc.Clone());
        foreach (var hb in Hitboxes) copy.Hitboxes.Add(hb.Clone());
        return copy;
    }

    public void RestoreFrom(AnimationClip snapshot)
    {
        Name = snapshot.Name;
        Duration = snapshot.Duration;
        SampleRate = snapshot.SampleRate;
        Loop = snapshot.Loop;

        Tracks.Clear();
        foreach (var t in snapshot.Tracks) Tracks.Add(t.Clone());

        Events.Clear();
        foreach (var e in snapshot.Events)
        {
            Events.Add(new AnimationEventMarker
            {
                Time = e.Time,
                FunctionName = e.FunctionName,
                StringParameter = e.StringParameter,
                FloatParameter = e.FloatParameter,
                IntParameter = e.IntParameter
            });
        }

        FloatCurves.Clear();
        foreach (var fc in snapshot.FloatCurves) FloatCurves.Add(fc.Clone());

        Hitboxes.Clear();
        foreach (var hb in snapshot.Hitboxes) Hitboxes.Add(hb.Clone());
    }
}
