using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Editing;

public enum CurveChannelKind
{
    PosX, PosY, PosZ,
    RotX, RotY, RotZ, RotW,
    ScaleX, ScaleY, ScaleZ
}

public readonly record struct KeyRef(string BonePath, CurveChannelKind Channel, int KeyIndex);

/// <summary>
/// Engine-agnostic keyframe and clip editing operations shared by Dope Sheet, Curve Editor, and 3D Viewport posing.
/// </summary>
public static class ClipEditorOps
{
    public static AnimationCurve GetCurve(BoneTrack track, CurveChannelKind channel) => channel switch
    {
        CurveChannelKind.PosX => track.PosX,
        CurveChannelKind.PosY => track.PosY,
        CurveChannelKind.PosZ => track.PosZ,
        CurveChannelKind.RotX => track.RotX,
        CurveChannelKind.RotY => track.RotY,
        CurveChannelKind.RotZ => track.RotZ,
        CurveChannelKind.RotW => track.RotW,
        CurveChannelKind.ScaleX => track.ScaleX,
        CurveChannelKind.ScaleY => track.ScaleY,
        CurveChannelKind.ScaleZ => track.ScaleZ,
        _ => track.PosX
    };

    public static readonly CurveChannelKind[] AllChannels =
    [
        CurveChannelKind.PosX, CurveChannelKind.PosY, CurveChannelKind.PosZ,
        CurveChannelKind.RotX, CurveChannelKind.RotY, CurveChannelKind.RotZ, CurveChannelKind.RotW,
        CurveChannelKind.ScaleX, CurveChannelKind.ScaleY, CurveChannelKind.ScaleZ
    ];

    public static AnimationClip CreateNewClip(string name, float duration = 2.0f, float sampleRate = 30f)
    {
        return new AnimationClip
        {
            Name = name,
            Duration = MathF.Max(0.1f, duration),
            SampleRate = MathF.Max(1f, sampleRate),
            Loop = true
        };
    }

    public static void KeyBoneTransform(
        AnimationClip clip,
        BoneNode bone,
        float time,
        Vector3 localPos,
        Quaternion localRot,
        Vector3 localScale,
        TangentMode mode = TangentMode.Auto)
    {
        var track = clip.GetOrCreateTrack(bone.Path);
        track.AddPositionKey(time, localPos, mode);
        track.AddRotationKey(time, Quaternion.Normalize(localRot), mode);
        track.AddScaleKey(time, localScale, mode);
        track.EnsureQuaternionContinuity();
        RecomputeTrackTangents(track);
        if (time > clip.Duration) clip.Duration = time;
    }

    public static void KeyBonePosition(AnimationClip clip, BoneNode bone, float time, Vector3 localPos, TangentMode mode = TangentMode.Auto)
    {
        var track = clip.GetOrCreateTrack(bone.Path);
        track.AddPositionKey(time, localPos, mode);
        track.PosX.RecomputeTangents();
        track.PosY.RecomputeTangents();
        track.PosZ.RecomputeTangents();
        if (time > clip.Duration) clip.Duration = time;
    }

    public static void KeyBoneRotation(AnimationClip clip, BoneNode bone, float time, Quaternion localRot, TangentMode mode = TangentMode.Auto)
    {
        var track = clip.GetOrCreateTrack(bone.Path);
        track.AddRotationKey(time, Quaternion.Normalize(localRot), mode);
        track.EnsureQuaternionContinuity();
        track.RotX.RecomputeTangents();
        track.RotY.RecomputeTangents();
        track.RotZ.RecomputeTangents();
        track.RotW.RecomputeTangents();
        if (time > clip.Duration) clip.Duration = time;
    }

    public static void KeyBoneScale(AnimationClip clip, BoneNode bone, float time, Vector3 localScale, TangentMode mode = TangentMode.Auto)
    {
        var track = clip.GetOrCreateTrack(bone.Path);
        track.AddScaleKey(time, localScale, mode);
        track.ScaleX.RecomputeTangents();
        track.ScaleY.RecomputeTangents();
        track.ScaleZ.RecomputeTangents();
        if (time > clip.Duration) clip.Duration = time;
    }

    public static void RecomputeTrackTangents(BoneTrack track)
    {
        track.PosX.RecomputeTangents();
        track.PosY.RecomputeTangents();
        track.PosZ.RecomputeTangents();
        track.RotX.RecomputeTangents();
        track.RotY.RecomputeTangents();
        track.RotZ.RecomputeTangents();
        track.RotW.RecomputeTangents();
        track.ScaleX.RecomputeTangents();
        track.ScaleY.RecomputeTangents();
        track.ScaleZ.RecomputeTangents();
    }

    /// <summary>
    /// Collects distinct keyframe timestamps present on any channel of a track.
    /// </summary>
    public static List<float> GetTrackDistinctTimes(BoneTrack track)
    {
        var raw = new List<float>();
        foreach (var ch in AllChannels)
        {
            var c = GetCurve(track, ch);
            for (int i = 0; i < c.Count; i++) raw.Add(c[i].Time);
        }
        raw.Sort();
        var unique = new List<float>(raw.Count);
        foreach (float t in raw)
        {
            if (unique.Count == 0 || MathF.Abs(t - unique[^1]) > 1e-4f)
                unique.Add(t);
        }
        return unique;
    }

    /// <summary>
    /// Shifts all keys on a bone track matching a set of timestamps by deltaTime (clamped >= 0).
    /// </summary>
    public static void RetimeTrackKeys(BoneTrack track, IReadOnlyList<float> originalTimes, float deltaTime, float snapFps = 0f)
    {
        foreach (var ch in AllChannels)
        {
            var c = GetCurve(track, ch);
            if (c.IsEmpty) continue;
            bool modified = false;
            for (int i = 0; i < c.Count; i++)
            {
                var k = c[i];
                if (MatchesAnyTime(k.Time, originalTimes))
                {
                    float newTime = MathF.Max(0f, k.Time + deltaTime);
                    if (snapFps > 0f) newTime = MathF.Round(newTime * snapFps) / snapFps;
                    k.Time = newTime;
                    c[i] = k;
                    modified = true;
                }
            }
            if (modified)
            {
                c.SortKeys();
                c.RecomputeTangents();
            }
        }
        track.EnsureQuaternionContinuity();
    }

    /// <summary>
    /// Deletes all keys on a bone track matching any timestamp in timesToDelete.
    /// </summary>
    public static void DeleteTrackKeysAtTimes(BoneTrack track, IReadOnlyList<float> timesToDelete)
    {
        foreach (var ch in AllChannels)
        {
            var c = GetCurve(track, ch);
            for (int i = c.Count - 1; i >= 0; i--)
            {
                if (MatchesAnyTime(c[i].Time, timesToDelete))
                    c.RemoveKeyAt(i);
            }
            c.RecomputeTangents();
        }
        track.EnsureQuaternionContinuity();
    }

    private static bool MatchesAnyTime(float t, IReadOnlyList<float> targets)
    {
        for (int i = 0; i < targets.Count; i++)
        {
            if (MathF.Abs(t - targets[i]) <= 1e-4f) return true;
        }
        return false;
    }
}
