using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Editing;

/// <summary>
/// Makes any animation clip loop seamlessly by smoothly crossfading the tail frames toward frame 0's pose.
/// </summary>
public static class LoopMaker
{
    public static void MakeClipLoopable(AnimationClip clip, int blendFrames = 8, bool preserveRootForwardMotion = false, string? rootBonePath = null)
    {
        if (clip.Duration <= 1e-4f || clip.Tracks.Count == 0) return;

        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        float blendDuration = System.Math.Clamp(blendFrames / fps, 1f / fps, clip.Duration * 0.45f);
        float blendStart = clip.Duration - blendDuration;

        foreach (var track in clip.Tracks)
        {
            bool isRoot = preserveRootForwardMotion
                && !string.IsNullOrEmpty(rootBonePath)
                && string.Equals(track.BonePath, rootBonePath, StringComparison.OrdinalIgnoreCase);

            if (track.HasPosition)
            {
                Vector3 p0 = track.EvaluatePosition(0f, Vector3.Zero);
                Vector3 pEnd = track.EvaluatePosition(clip.Duration, p0);
                Vector3 delta = p0 - pEnd;
                if (isRoot) { delta.X = 0f; delta.Z = 0f; }

                ApplyPositionLoopBlend(track, blendStart, clip.Duration, delta, p0, isRoot);
            }

            if (track.HasRotation)
            {
                Quaternion q0 = track.EvaluateRotation(0f, Quaternion.Identity);
                Quaternion qEnd = track.EvaluateRotation(clip.Duration, q0);
                if (Quaternion.Dot(q0, qEnd) < 0f) q0 = new Quaternion(-q0.X, -q0.Y, -q0.Z, -q0.W);

                ApplyRotationLoopBlend(track, blendStart, clip.Duration, q0, qEnd, fps);
            }

            if (track.HasScale)
            {
                Vector3 s0 = track.EvaluateScale(0f, Vector3.One);
                Vector3 sEnd = track.EvaluateScale(clip.Duration, s0);
                Vector3 delta = s0 - sEnd;
                ApplyScaleLoopBlend(track, blendStart, clip.Duration, delta, s0);
            }

            track.EnsureQuaternionContinuity();
            ClipEditorOps.RecomputeTrackTangents(track);
        }

        clip.Loop = true;
    }

    private static void ApplyPositionLoopBlend(BoneTrack track, float blendStart, float duration, Vector3 delta, Vector3 p0, bool keepXZ)
    {
        float span = MathF.Max(1e-5f, duration - blendStart);
        BlendAxis(track.PosX, blendStart, duration, span, keepXZ ? 0f : delta.X, keepXZ ? track.PosX.Evaluate(duration) : p0.X);
        BlendAxis(track.PosY, blendStart, duration, span, delta.Y, p0.Y);
        BlendAxis(track.PosZ, blendStart, duration, span, keepXZ ? 0f : delta.Z, keepXZ ? track.PosZ.Evaluate(duration) : p0.Z);
    }

    private static void ApplyScaleLoopBlend(BoneTrack track, float blendStart, float duration, Vector3 delta, Vector3 s0)
    {
        float span = MathF.Max(1e-5f, duration - blendStart);
        BlendAxis(track.ScaleX, blendStart, duration, span, delta.X, s0.X);
        BlendAxis(track.ScaleY, blendStart, duration, span, delta.Y, s0.Y);
        BlendAxis(track.ScaleZ, blendStart, duration, span, delta.Z, s0.Z);
    }

    private static void BlendAxis(AnimationCurve curve, float blendStart, float duration, float span, float delta, float endValue)
    {
        if (curve.IsEmpty) return;

        // Ensure a key exists at blendStart and duration
        curve.AddKey(blendStart, curve.Evaluate(blendStart), TangentMode.Auto);
        curve.AddKey(duration, curve.Evaluate(duration), TangentMode.Auto);

        for (int i = 0; i < curve.Count; i++)
        {
            var k = curve[i];
            if (k.Time < blendStart) continue;
            float u = System.Math.Clamp((k.Time - blendStart) / span, 0f, 1f);
            float smooth = u * u * (3f - 2f * u);
            k.Value = (MathF.Abs(k.Time - duration) < 1e-4f) ? endValue : k.Value + delta * smooth;
            k.Mode = TangentMode.Auto;
            curve[i] = k;
        }
    }

    private static void ApplyRotationLoopBlend(BoneTrack track, float blendStart, float duration, Quaternion q0, Quaternion qEnd, float fps)
    {
        // Compute correction quaternion such that qCorrected(duration) == q0
        // In Hamilton multiplication: qCorr * qEnd = q0 => qCorr = q0 * Inv(qEnd)
        Quaternion qCorr = Quaternion.Normalize(q0 * Quaternion.Inverse(qEnd));

        // Ensure keys exist over the tail blend region
        float span = MathF.Max(1e-5f, duration - blendStart);
        int steps = System.Math.Max(2, (int)MathF.Ceiling(span * fps));
        var sampled = new List<(float T, Quaternion Q)>(steps + 1);
        for (int s = 0; s <= steps; s++)
        {
            float t = MathF.Min(duration, blendStart + span * (s / (float)steps));
            float u = s / (float)steps;
            float smooth = u * u * (3f - 2f * u);

            Quaternion cur = track.EvaluateRotation(t, q0);
            Quaternion partialCorr = Quaternion.Slerp(Quaternion.Identity, qCorr, smooth);
            Quaternion blended = (s == steps) ? q0 : Quaternion.Normalize(partialCorr * cur);
            sampled.Add((t, blended));
        }

        // Remove existing keys strictly inside (blendStart, duration] and replace with smooth blended tail
        foreach (var c in new[] { track.RotX, track.RotY, track.RotZ, track.RotW })
        {
            for (int i = c.Count - 1; i >= 0; i--)
                if (c[i].Time >= blendStart - 1e-5f) c.RemoveKeyAt(i);
        }

        foreach (var (t, q) in sampled)
            track.AddRotationKey(t, q, TangentMode.Auto);
    }
}
