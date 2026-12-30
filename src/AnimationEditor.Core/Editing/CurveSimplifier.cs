using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Editing;

/// <summary>
/// Ramer-Douglas-Peucker keyframe simplification / curve decimation that reduces dense baked 30/60 FPS tracks
/// into sparse editable Bezier keyframes within a configurable error tolerance.
/// </summary>
public static class CurveSimplifier
{
    public static (int BeforeKeys, int AfterKeys) SimplifyClip(
        AnimationClip clip,
        float posTolerance = 0.005f,
        float rotTolerance = 0.004f,
        float scaleTolerance = 0.005f)
    {
        int before = 0, after = 0;
        foreach (var track in clip.Tracks)
        {
            var (b, a) = SimplifyTrack(track, posTolerance, rotTolerance, scaleTolerance);
            before += b;
            after += a;
        }
        return (before, after);
    }

    public static (int BeforeKeys, int AfterKeys) SimplifyTrack(
        BoneTrack track,
        float posTolerance = 0.005f,
        float rotTolerance = 0.004f,
        float scaleTolerance = 0.005f)
    {
        int before = 0, after = 0;
        (int b, int a) Run(AnimationCurve c, float tol)
        {
            int b0 = c.Count;
            SimplifyCurve(c, tol);
            return (b0, c.Count);
        }

        foreach (var c in new[] { track.PosX, track.PosY, track.PosZ }) { var r = Run(c, posTolerance); before += r.b; after += r.a; }
        foreach (var c in new[] { track.RotX, track.RotY, track.RotZ, track.RotW }) { var r = Run(c, rotTolerance); before += r.b; after += r.a; }
        foreach (var c in new[] { track.ScaleX, track.ScaleY, track.ScaleZ }) { var r = Run(c, scaleTolerance); before += r.b; after += r.a; }

        track.EnsureQuaternionContinuity();
        return (before, after);
    }

    public static void SimplifyCurve(AnimationCurve curve, float tolerance)
    {
        int n = curve.Count;
        if (n <= 2) return;

        var keys = new Keyframe[n];
        for (int i = 0; i < n; i++) keys[i] = curve[i];

        var keep = new bool[n];
        keep[0] = true;
        keep[n - 1] = true;

        RdpRecurse(keys, 0, n - 1, MathF.Max(1e-6f, tolerance), keep);

        var reduced = new List<Keyframe>(n);
        for (int i = 0; i < n; i++)
        {
            if (keep[i])
            {
                var k = keys[i];
                k.Mode = TangentMode.Auto;
                k.Weighted = false;
                reduced.Add(k);
            }
        }

        curve.Clear();
        curve.AddKeysSortedUnsafe(reduced);
        curve.RecomputeTangents();
    }

    private static void RdpRecurse(Keyframe[] keys, int start, int end, float tolerance, bool[] keep)
    {
        if (end <= start + 1) return;

        float t0 = keys[start].Time;
        float v0 = keys[start].Value;
        float t1 = keys[end].Time;
        float v1 = keys[end].Value;
        float dt = t1 - t0;

        float maxErr = -1f;
        int maxIdx = -1;

        for (int i = start + 1; i < end; i++)
        {
            float alpha = dt > 1e-6f ? (keys[i].Time - t0) / dt : 0f;
            float interp = v0 + (v1 - v0) * alpha;
            float err = MathF.Abs(keys[i].Value - interp);
            if (err > maxErr)
            {
                maxErr = err;
                maxIdx = i;
            }
        }

        if (maxErr > tolerance && maxIdx > start)
        {
            keep[maxIdx] = true;
            RdpRecurse(keys, start, maxIdx, tolerance, keep);
            RdpRecurse(keys, maxIdx, end, tolerance, keep);
        }
    }
}
