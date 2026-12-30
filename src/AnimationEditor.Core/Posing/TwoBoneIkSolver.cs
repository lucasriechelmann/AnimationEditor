using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Posing;

/// <summary>
/// Provides exact analytical 2-Bone IK (with pole vector aiming), multi-bone FABRIK IK, and IK-to-FK keyframe baking.
/// </summary>
public static class IkSolver
{
    /// <summary>
    /// Solves an IkPin directly onto the given PoseState and recomputes world/skin matrices.
    /// Returns the list of modified bone indices (so callers can key them when Auto-Keying).
    /// </summary>
    public static int[] SolvePin(Rig rig, PoseState pose, IkPin pin)
    {
        if (!pin.Enabled || pin.EndBoneIndex < 0 || pin.EndBoneIndex >= rig.Bones.Count)
            return Array.Empty<int>();

        return pin.SolverType == IkSolverType.TwoBone
            ? SolveTwoBone(rig, pose, pin.EndBoneIndex, pin.TargetPosition, pin.UsePoleTarget ? pin.PolePosition : null)
            : SolveFabrik(rig, pose, pin.EndBoneIndex, pin.ChainLength, pin.TargetPosition);
    }

    /// <summary>
    /// Analytical 2-Bone IK for Root -> Mid -> End chains (e.g., UpperArm -> ForeArm -> Hand or Thigh -> Calf -> Foot).
    /// </summary>
    public static int[] SolveTwoBone(Rig rig, PoseState pose, int endIdx, Vector3 targetWorldPos, Vector3? poleWorldPos = null)
    {
        if (endIdx < 0 || endIdx >= rig.Bones.Count) return Array.Empty<int>();
        int midIdx = rig.Bones[endIdx].ParentIndex;
        if (midIdx < 0) return Array.Empty<int>();
        int rootIdx = rig.Bones[midIdx].ParentIndex;
        if (rootIdx < 0) return Array.Empty<int>();

        PoseEvaluator.ComputeMatrices(rig, pose);

        Vector3 a = pose.WorldMatrices[rootIdx].Translation;
        Vector3 b = pose.WorldMatrices[midIdx].Translation;
        Vector3 c = pose.WorldMatrices[endIdx].Translation;

        float lenAB = Vector3.Distance(a, b);
        float lenBC = Vector3.Distance(b, c);
        if (lenAB < 1e-5f || lenBC < 1e-5f) return Array.Empty<int>();

        // 1. Law of cosines for exact desired interior angle at mid joint
        Vector3 toTarget = targetWorldPos - a;
        float rawDist = toTarget.Length();
        if (rawDist < 1e-5f) return Array.Empty<int>();

        float minReach = MathF.Abs(lenAB - lenBC) + 1e-4f;
        float maxReach = (lenAB + lenBC) - 1e-4f;
        float dist = System.Math.Clamp(rawDist, minReach, maxReach);

        float cosRootAngle = System.Math.Clamp((lenAB * lenAB + dist * dist - lenBC * lenBC) / (2f * lenAB * dist), -1f, 1f);
        float rootAngle = MathF.Acos(cosRootAngle);

        // 2. Compute bend plane normal using pole vector (or current bend plane if no pole given)
        Vector3 targetDir = toTarget / rawDist;
        Vector3 bendHint;
        if (poleWorldPos.HasValue)
        {
            bendHint = poleWorldPos.Value - a;
        }
        else
        {
            bendHint = (b - a) - Vector3.Dot(b - a, targetDir) * targetDir;
            if (bendHint.LengthSquared() < 1e-6f)
                bendHint = Vector3.UnitZ;
        }

        Vector3 bendNormal = Vector3.Cross(targetDir, bendHint);
        if (bendNormal.LengthSquared() < 1e-6f)
        {
            bendNormal = Vector3.Cross(targetDir, MathF.Abs(targetDir.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX);
        }
        bendNormal = Vector3.Normalize(bendNormal);

        // Desired world position of mid joint B' in the bend plane
        Vector3 perpInPlane = Vector3.Normalize(Vector3.Cross(bendNormal, targetDir));
        // Ensure perpInPlane points toward bendHint
        if (Vector3.Dot(perpInPlane, bendHint) < 0f) perpInPlane = -perpInPlane;

        Vector3 desiredDirAB = MathF.Cos(rootAngle) * targetDir + MathF.Sin(rootAngle) * perpInPlane;
        Vector3 desiredB = a + desiredDirAB * lenAB;
        Vector3 desiredDirBC = Vector3.Normalize((a + targetDir * dist) - desiredB);

        // 3. Rotate Root joint in world space so its AB vector aligns to desiredDirAB
        Vector3 curDirAB = Vector3.Normalize(b - a);
        Quaternion deltaRootWorld = FromToRotation(curDirAB, Vector3.Normalize(desiredDirAB));
        ApplyWorldRotationDelta(rig, pose, rootIdx, deltaRootWorld);

        // Recompute FK so mid joint reflects updated root rotation
        PoseEvaluator.ComputeMatrices(rig, pose);

        // 4. Rotate Mid joint in world space so its BC vector aligns to desiredDirBC
        Vector3 bUpdated = pose.WorldMatrices[midIdx].Translation;
        Vector3 cUpdated = pose.WorldMatrices[endIdx].Translation;
        Vector3 curDirBC = Vector3.Normalize(cUpdated - bUpdated);
        Quaternion deltaMidWorld = FromToRotation(curDirBC, desiredDirBC);
        ApplyWorldRotationDelta(rig, pose, midIdx, deltaMidWorld);

        PoseEvaluator.ComputeMatrices(rig, pose);
        return [rootIdx, midIdx];
    }

    /// <summary>
    /// Multi-bone FABRIK (Forward And Backward Reaching Inverse Kinematics) solver for chains of 2..N bones.
    /// </summary>
    public static int[] SolveFabrik(Rig rig, PoseState pose, int endIdx, int chainJointCount, Vector3 targetWorldPos, int iterations = 10)
    {
        if (endIdx < 0 || endIdx >= rig.Bones.Count) return Array.Empty<int>();
        chainJointCount = System.Math.Clamp(chainJointCount, 3, 12);

        // Collect chain from root -> ... -> end
        var revChain = new List<int>(chainJointCount);
        int cur = endIdx;
        while (cur >= 0 && revChain.Count < chainJointCount)
        {
            revChain.Add(cur);
            cur = rig.Bones[cur].ParentIndex;
        }
        if (revChain.Count < 3) return Array.Empty<int>();
        revChain.Reverse();

        int n = revChain.Count;
        PoseEvaluator.ComputeMatrices(rig, pose);

        var positions = new Vector3[n];
        var lengths = new float[n - 1];
        for (int i = 0; i < n; i++)
            positions[i] = pose.WorldMatrices[revChain[i]].Translation;
        for (int i = 0; i < n - 1; i++)
            lengths[i] = MathF.Max(1e-4f, Vector3.Distance(positions[i], positions[i + 1]));

        Vector3 rootAnchor = positions[0];

        // FABRIK forward & backward passes
        for (int iter = 0; iter < iterations; iter++)
        {
            if (Vector3.Distance(positions[n - 1], targetWorldPos) < 1e-4f) break;

            // Backward: pull end to target
            positions[n - 1] = targetWorldPos;
            for (int i = n - 2; i >= 0; i--)
            {
                Vector3 dir = positions[i] - positions[i + 1];
                float d = dir.Length();
                positions[i] = d > 1e-6f ? positions[i + 1] + (dir / d) * lengths[i] : positions[i + 1];
            }

            // Forward: re-pin root
            positions[0] = rootAnchor;
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 dir = positions[i + 1] - positions[i];
                float d = dir.Length();
                positions[i + 1] = d > 1e-6f ? positions[i] + (dir / d) * lengths[i] : positions[i];
            }
        }

        // Convert solved joint positions back into sequential bone rotations
        var modified = new int[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            int boneIdx = revChain[i];
            int childIdx = revChain[i + 1];
            modified[i] = boneIdx;

            Vector3 curP = pose.WorldMatrices[boneIdx].Translation;
            Vector3 curC = pose.WorldMatrices[childIdx].Translation;
            Vector3 curDir = curC - curP;
            Vector3 desDir = positions[i + 1] - curP;
            if (curDir.LengthSquared() < 1e-8f || desDir.LengthSquared() < 1e-8f) continue;

            Quaternion deltaWorld = FromToRotation(Vector3.Normalize(curDir), Vector3.Normalize(desDir));
            ApplyWorldRotationDelta(rig, pose, boneIdx, deltaWorld);
            PoseEvaluator.ComputeMatrices(rig, pose);
        }

        return modified;
    }

    /// <summary>
    /// Bakes all active IK pins into FK keyframes across every frame of the clip.
    /// </summary>
    public static void BakePinsToFk(
        Rig rig,
        AnimationClip clip,
        IReadOnlyList<IkPin> pins,
        PoseEvaluationOptions evalOptions,
        TangentMode tangentMode = TangentMode.Auto)
    {
        var activePins = pins.Where(p => p.Enabled).ToList();
        if (activePins.Count == 0 || clip.Duration <= 1e-5f) return;

        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        int totalFrames = System.Math.Max(1, (int)MathF.Round(clip.Duration * fps));
        var tempPose = new PoseState(rig.Bones.Count);

        for (int f = 0; f <= totalFrames; f++)
        {
            float t = MathF.Min(clip.Duration, f / fps);
            PoseEvaluator.Evaluate(rig, clip, t, tempPose, evalOptions);

            var modifiedBones = new HashSet<int>();
            foreach (var pin in activePins)
            {
                foreach (int bi in SolvePin(rig, tempPose, pin))
                    modifiedBones.Add(bi);
            }

            foreach (int bi in modifiedBones)
            {
                ClipEditorOps.KeyBoneRotation(clip, rig.Bones[bi], t, tempPose.LocalRotations[bi], tangentMode);
            }
        }
    }

    /// <summary>
    /// Suggests a natural initial pole vector position behind/in front of the mid joint for a new 2-bone IK pin.
    /// </summary>
    public static Vector3 ComputeDefaultPolePosition(Rig rig, PoseState pose, int endIdx)
    {
        int midIdx = rig.Bones[endIdx].ParentIndex;
        int rootIdx = midIdx >= 0 ? rig.Bones[midIdx].ParentIndex : -1;
        if (midIdx < 0 || rootIdx < 0) return pose.WorldMatrices[endIdx].Translation + Vector3.UnitZ * 0.5f;

        Vector3 a = pose.WorldMatrices[rootIdx].Translation;
        Vector3 b = pose.WorldMatrices[midIdx].Translation;
        Vector3 c = pose.WorldMatrices[endIdx].Translation;

        Vector3 midLine = 0.5f * (a + c);
        Vector3 bend = b - midLine;
        if (bend.LengthSquared() < 1e-4f)
        {
            // Default knee forward (+Z), elbow back (-Z)
            bool isLeg = rig.Bones[endIdx].Name.Contains("foot", StringComparison.OrdinalIgnoreCase)
                      || rig.Bones[endIdx].Name.Contains("ankle", StringComparison.OrdinalIgnoreCase);
            bend = isLeg ? Vector3.UnitZ : -Vector3.UnitZ;
        }
        return b + Vector3.Normalize(bend) * MathF.Max(0.35f, Vector3.Distance(a, c) * 0.65f);
    }

    private static void ApplyWorldRotationDelta(Rig rig, PoseState pose, int boneIdx, Quaternion deltaWorld)
    {
        // In System.Numerics, Matrix4x4.CreateFromQuaternion(qSecond * qFirst) == M(qFirst) * M(qSecond).
        // Therefore applying deltaWorld after worldRot is: newWorldRot = deltaWorld * worldRot.
        Quaternion worldRot = ExtractRotation(pose.WorldMatrices[boneIdx]);
        Quaternion newWorldRot = Quaternion.Normalize(deltaWorld * worldRot);

        int parentIdx = rig.Bones[boneIdx].ParentIndex;
        if (parentIdx >= 0)
        {
            // M(local) * M(parentWorld) = M(newWorld) => parentWorldRot * localRot = newWorldRot
            Quaternion parentWorldRot = ExtractRotation(pose.WorldMatrices[parentIdx]);
            pose.LocalRotations[boneIdx] = Quaternion.Normalize(Quaternion.Inverse(parentWorldRot) * newWorldRot);
        }
        else
        {
            pose.LocalRotations[boneIdx] = newWorldRot;
        }
    }

    public static Quaternion ExtractRotation(in Matrix4x4 m)
    {
        if (Matrix4x4.Decompose(m, out _, out var rot, out _))
            return Quaternion.Normalize(rot);
        return Quaternion.Identity;
    }

    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = System.Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 axis = Vector3.Normalize(Vector3.Cross(from, ortho));
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        float s = MathF.Sqrt((1f + dot) * 2f);
        float invS = 1f / s;
        return Quaternion.Normalize(new Quaternion(cross.X * invS, cross.Y * invS, cross.Z * invS, s * 0.5f));
    }
}
