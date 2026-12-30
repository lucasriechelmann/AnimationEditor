using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Evaluation;

public sealed class TransitionSegment
{
    public int ClipIndex { get; set; }
    public float CrossfadeDuration { get; set; } = 0.25f;
}

/// <summary>
/// Evaluates smooth crossfades between two animation clips (simulating Unity Animator transitions)
/// and drives multi-clip transition sequences.
/// </summary>
public static class ClipBlender
{
    public static void EvaluateCrossfade(
        Rig rig,
        AnimationClip clipA,
        float timeA,
        AnimationClip clipB,
        float timeB,
        float blendAlpha,
        PoseState output,
        PoseEvaluationOptions options = default)
    {
        float w = System.Math.Clamp(blendAlpha, 0f, 1f);
        if (w <= 1e-4f)
        {
            PoseEvaluator.Evaluate(rig, clipA, timeA, output, options);
            return;
        }
        if (w >= 1f - 1e-4f)
        {
            PoseEvaluator.Evaluate(rig, clipB, timeB, output, options);
            return;
        }

        // Smoothstep easing for natural Unity-style crossfade
        float smooth = w * w * (3f - 2f * w);
        var poseA = new PoseState(rig.Bones.Count);
        var poseB = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, clipA, timeA, poseA, options);
        PoseEvaluator.Evaluate(rig, clipB, timeB, poseB, options);

        for (int i = 0; i < rig.Bones.Count; i++)
        {
            output.LocalPositions[i] = Vector3.Lerp(poseA.LocalPositions[i], poseB.LocalPositions[i], smooth);
            output.LocalRotations[i] = Quaternion.Slerp(poseA.LocalRotations[i], poseB.LocalRotations[i], smooth);
            output.LocalScales[i] = Vector3.Lerp(poseA.LocalScales[i], poseB.LocalScales[i], smooth);
        }

        PoseEvaluator.ComputeMatrices(rig, output);
    }
}
