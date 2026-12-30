using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Posing;

namespace AnimationEditor.Core.Retargeting;

/// <summary>
/// Maps bone names across heterogeneous skeletons (Mixamo, Unity Humanoid, 3ds Max Biped, UE5 Mannequin, Blender)
/// and retargets animations via bind-pose-relative world-space delta transfer.
/// </summary>
public static class SkeletonRetargeter
{
    // Canonical semantic bone groups for automatic cross-rig matching
    private static readonly (string Canonical, string[] Aliases)[] CanonicalMap =
    [
        ("Hips", ["hips", "pelvis", "bip01 pelvis", "humanoid_ pelvis", "root_pelvis"]),
        ("Spine", ["spine", "spine_01", "spine1", "humanoid_ spine"]),
        ("Spine1", ["spine1", "spine_02", "chest", "humanoid_ spine1"]),
        ("Spine2", ["spine2", "spine_03", "upperchest", "humanoid_ spine2"]),
        ("Neck", ["neck", "neck_01", "humanoid_ neck"]),
        ("Head", ["head", "humanoid_ head"]),
        ("LeftShoulder", ["leftshoulder", "clavicle_l", "l_clavicle", "humanoid_ l clavicle", "shoulder_l"]),
        ("LeftUpperArm", ["leftupperarm", "leftarm", "upperarm_l", "l_upperarm", "humanoid_ l upperarm", "arm_l"]),
        ("LeftForeArm", ["leftforearm", "leftlowerarm", "lowerarm_l", "forearm_l", "humanoid_ l forearm"]),
        ("LeftHand", ["lefthand", "hand_l", "l_hand", "humanoid_ l hand"]),
        ("RightShoulder", ["rightshoulder", "clavicle_r", "r_clavicle", "humanoid_ r clavicle", "shoulder_r"]),
        ("RightUpperArm", ["rightupperarm", "rightarm", "upperarm_r", "r_upperarm", "humanoid_ r upperarm", "arm_r"]),
        ("RightForeArm", ["rightforearm", "rightlowerarm", "lowerarm_r", "forearm_r", "humanoid_ r forearm"]),
        ("RightHand", ["righthand", "hand_r", "r_hand", "humanoid_ r hand"]),
        ("LeftUpperLeg", ["leftupperleg", "leftupleg", "thigh_l", "l_thigh", "humanoid_ l thigh"]),
        ("LeftLowerLeg", ["leftlowerleg", "leftleg", "calf_l", "shin_l", "humanoid_ l calf"]),
        ("LeftFoot", ["leftfoot", "foot_l", "l_foot", "humanoid_ l foot"]),
        ("LeftToe", ["lefttoebase", "lefttoe", "ball_l", "toe_l", "humanoid_ l toe0"]),
        ("RightUpperLeg", ["rightupperleg", "rightupleg", "thigh_r", "r_thigh", "humanoid_ r thigh"]),
        ("RightLowerLeg", ["rightlowerleg", "rightleg", "calf_r", "shin_r", "humanoid_ r calf"]),
        ("RightFoot", ["rightfoot", "foot_r", "r_foot", "humanoid_ r foot"]),
        ("RightToe", ["righttoebase", "righttoe", "ball_r", "toe_r", "humanoid_ r toe0"])
    ];

    /// <summary>
    /// Automatically builds a bone index mapping (targetBoneIndex -> sourceBoneIndex) between any two rigs.
    /// </summary>
    public static Dictionary<int, int> AutoBuildBoneMap(Rig sourceRig, Rig targetRig)
    {
        var map = new Dictionary<int, int>();

        // 1. Direct name match first
        for (int ti = 0; ti < targetRig.Bones.Count; ti++)
        {
            int direct = sourceRig.ResolveBoneIndex(targetRig.Bones[ti].Name);
            if (direct >= 0) map[ti] = direct;
        }

        // 2. Semantic canonical matching for unmapped bones
        var sourceByCanonical = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int si = 0; si < sourceRig.Bones.Count; si++)
        {
            string? canon = ClassifyBone(sourceRig.Bones[si].Name);
            if (canon != null) sourceByCanonical.TryAdd(canon, si);
        }

        for (int ti = 0; ti < targetRig.Bones.Count; ti++)
        {
            if (map.ContainsKey(ti)) continue;
            string? canon = ClassifyBone(targetRig.Bones[ti].Name);
            if (canon != null && sourceByCanonical.TryGetValue(canon, out int si))
            {
                map[ti] = si;
            }
        }

        return map;
    }

    public static string? ClassifyBone(string boneName)
    {
        string norm = NormalizeBoneName(boneName);
        foreach (var (canon, aliases) in CanonicalMap)
        {
            foreach (var alias in aliases)
            {
                if (norm == NormalizeBoneName(alias))
                    return canon;
            }
        }
        return null;
    }

    private static string NormalizeBoneName(string name)
    {
        string stripped = Rig.StripNamespace(name).Trim();
        return stripped.ToLowerInvariant().Replace("  ", " ");
    }

    /// <summary>
    /// Retargets sourceClip from sourceRig onto targetRig using bind-pose-relative world rotation deltas
    /// (plus height-scaled root/pelvis translation transfer).
    /// </summary>
    public static AnimationClip RetargetClip(
        Rig sourceRig,
        AnimationClip sourceClip,
        Rig targetRig,
        IReadOnlyDictionary<int, int> targetToSourceMap,
        string? newClipName = null)
    {
        float fps = sourceClip.SampleRate > 1f ? sourceClip.SampleRate : 30f;
        int frames = System.Math.Max(2, (int)MathF.Ceiling(sourceClip.Duration * fps));

        var result = new AnimationClip
        {
            Name = newClipName ?? $"{sourceClip.Name}_Retargeted",
            Duration = sourceClip.Duration,
            SampleRate = fps,
            Loop = sourceClip.Loop
        };

        var srcBind = new PoseState(sourceRig.Bones.Count);
        var dstBind = new PoseState(targetRig.Bones.Count);
        PoseEvaluator.Evaluate(sourceRig, null, 0f, srcBind);
        PoseEvaluator.Evaluate(targetRig, null, 0f, dstBind);

        float srcHeight = MathF.Max(0.2f, sourceRig.BoundsMax.Y - sourceRig.BoundsMin.Y);
        float dstHeight = MathF.Max(0.2f, targetRig.BoundsMax.Y - targetRig.BoundsMin.Y);
        float heightScale = dstHeight / srcHeight;

        var srcPose = new PoseState(sourceRig.Bones.Count);
        var dstPose = new PoseState(targetRig.Bones.Count);

        for (int f = 0; f <= frames; f++)
        {
            float t = MathF.Min(sourceClip.Duration, f / fps);
            PoseEvaluator.Evaluate(sourceRig, sourceClip, t, srcPose);
            PoseEvaluator.Evaluate(targetRig, null, 0f, dstPose);

            // Reconstruct target bones top-down so parent world rotations stay exact
            for (int ti = 0; ti < targetRig.Bones.Count; ti++)
            {
                if (!targetToSourceMap.TryGetValue(ti, out int si) || si < 0 || si >= sourceRig.Bones.Count)
                {
                    RecomputeSingleBoneWorld(targetRig, dstPose, ti);
                    continue;
                }

                // World-space rotation delta from source bind pose -> apply onto target bind pose
                Quaternion srcBindWorld = IkSolver.ExtractRotation(srcBind.WorldMatrices[si]);
                Quaternion srcCurWorld = IkSolver.ExtractRotation(srcPose.WorldMatrices[si]);
                Quaternion worldDelta = Quaternion.Normalize(srcCurWorld * Quaternion.Inverse(srcBindWorld));

                Quaternion dstBindWorld = IkSolver.ExtractRotation(dstBind.WorldMatrices[ti]);
                Quaternion dstTargetWorld = Quaternion.Normalize(worldDelta * dstBindWorld);

                int p = targetRig.Bones[ti].ParentIndex;
                if (p >= 0 && p < ti)
                {
                    Quaternion parentWorld = IkSolver.ExtractRotation(dstPose.WorldMatrices[p]);
                    dstPose.LocalRotations[ti] = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * dstTargetWorld);
                }
                else
                {
                    dstPose.LocalRotations[ti] = dstTargetWorld;
                }

                // Transfer scaled translation delta for Root / Hips / Pelvis bones
                if (ti == targetRig.RootMotionBoneIndex || ClassifyBone(targetRig.Bones[ti].Name) == "Hips")
                {
                    Vector3 srcPosDelta = srcPose.WorldMatrices[si].Translation - srcBind.WorldMatrices[si].Translation;
                    Vector3 desiredWorldPos = dstBind.WorldMatrices[ti].Translation + srcPosDelta * heightScale;
                    if (p >= 0 && p < ti && Matrix4x4.Invert(dstPose.WorldMatrices[p], out var invParent))
                        dstPose.LocalPositions[ti] = Vector3.Transform(desiredWorldPos, invParent);
                    else
                        dstPose.LocalPositions[ti] = desiredWorldPos;

                    ClipEditorOps.KeyBonePosition(result, targetRig.Bones[ti], t, dstPose.LocalPositions[ti], TangentMode.Linear);
                }

                RecomputeSingleBoneWorld(targetRig, dstPose, ti);
                ClipEditorOps.KeyBoneRotation(result, targetRig.Bones[ti], t, dstPose.LocalRotations[ti], TangentMode.Linear);
            }
        }

        foreach (var track in result.Tracks)
            track.EnsureQuaternionContinuity();

        result.RecalculateDuration();
        return result;
    }

    private static void RecomputeSingleBoneWorld(Rig rig, PoseState pose, int i)
    {
        var local = Matrix4x4.CreateScale(pose.LocalScales[i])
                  * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(pose.LocalRotations[i]))
                  * Matrix4x4.CreateTranslation(pose.LocalPositions[i]);
        pose.LocalMatrices[i] = local;
        int p = rig.Bones[i].ParentIndex;
        pose.WorldMatrices[i] = (p >= 0 && p < i) ? local * pose.WorldMatrices[p] : local;
    }
}
