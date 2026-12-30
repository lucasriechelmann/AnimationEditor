using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Posing;

namespace AnimationEditor.Core.Editing;

public readonly record struct RootPathSample(float Time, Vector3 Position, float HorizontalSpeed);
public readonly record struct FootSlideFrame(int FrameIndex, float Time, Vector3 FootPos, float SlideSpeed, bool IsSliding);

/// <summary>
/// Root Motion path extraction, in-place baking, Pelvis-to-Root transfer, and Foot-Sliding analysis + IK lock.
/// </summary>
public static class MotionAnalysisTools
{
    public static List<RootPathSample> SampleRootMotionPath(Rig rig, AnimationClip clip, int maxSamples = 120)
    {
        var samples = new List<RootPathSample>();
        if (rig.Bones.Count == 0 || clip.Duration <= 1e-4f) return samples;

        int rootIdx = rig.RootMotionBoneIndex >= 0 ? rig.RootMotionBoneIndex : 0;
        // Prefer pelvis/hips if root bone doesn't actually translate
        int motionBone = DetectMovingRootOrPelvis(rig, clip, rootIdx);

        int count = System.Math.Clamp((int)MathF.Ceiling(clip.Duration * (clip.SampleRate > 1f ? clip.SampleRate : 30f)), 2, maxSamples);
        var pose = new PoseState(rig.Bones.Count);
        Vector3 prevPos = Vector3.Zero;
        float prevT = 0f;

        for (int i = 0; i <= count; i++)
        {
            float t = clip.Duration * (i / (float)count);
            PoseEvaluator.Evaluate(rig, clip, t, pose);
            Vector3 p = pose.WorldMatrices[motionBone].Translation;
            Vector3 floorPos = new(p.X, 0.01f, p.Z);

            float speed = 0f;
            if (i > 0 && (t - prevT) > 1e-5f)
            {
                float dx = floorPos.X - prevPos.X;
                float dz = floorPos.Z - prevPos.Z;
                speed = MathF.Sqrt(dx * dx + dz * dz) / (t - prevT);
            }

            samples.Add(new RootPathSample(t, floorPos, speed));
            prevPos = floorPos;
            prevT = t;
        }

        return samples;
    }

    public static void BakeClipInPlace(Rig rig, AnimationClip clip, bool lockXZ = true, bool lockY = false)
    {
        if (rig.Bones.Count == 0) return;
        int boneIdx = DetectMovingRootOrPelvis(rig, clip, rig.RootMotionBoneIndex >= 0 ? rig.RootMotionBoneIndex : 0);
        var bone = rig.Bones[boneIdx];
        var track = clip.FindTrack(bone.Path);
        if (track == null || !track.HasPosition) return;

        Vector3 p0 = track.EvaluatePosition(0f, bone.LocalBindPosition);
        if (lockXZ)
        {
            ClampCurveToConstant(track.PosX, p0.X);
            ClampCurveToConstant(track.PosZ, p0.Z);
        }
        if (lockY)
        {
            ClampCurveToConstant(track.PosY, p0.Y);
        }
    }

    /// <summary>
    /// Extracts horizontal XZ root motion from a Pelvis/Hips bone onto a dedicated Root bone (classic Unity Root Motion setup).
    /// </summary>
    public static void TransferPelvisMotionToRoot(Rig rig, AnimationClip clip, int pelvisIdx, int rootIdx)
    {
        if (pelvisIdx < 0 || rootIdx < 0 || pelvisIdx == rootIdx || pelvisIdx >= rig.Bones.Count || rootIdx >= rig.Bones.Count)
            return;

        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        int frames = System.Math.Max(2, (int)MathF.Ceiling(clip.Duration * fps));
        var pose = new PoseState(rig.Bones.Count);

        PoseEvaluator.Evaluate(rig, clip, 0f, pose);
        Vector3 pelvisStartWorld = pose.WorldMatrices[pelvisIdx].Translation;
        Vector3 rootStartWorld = pose.WorldMatrices[rootIdx].Translation;

        var rootTrack = clip.GetOrCreateTrack(rig.Bones[rootIdx].Path);
        var pelvisTrack = clip.GetOrCreateTrack(rig.Bones[pelvisIdx].Path);

        var rootKeys = new List<(float T, Vector3 Pos)>();
        var pelvisKeys = new List<(float T, Vector3 Pos)>();

        for (int f = 0; f <= frames; f++)
        {
            float t = MathF.Min(clip.Duration, f / fps);
            PoseEvaluator.Evaluate(rig, clip, t, pose);

            Vector3 pelvisWorld = pose.WorldMatrices[pelvisIdx].Translation;
            Vector3 deltaXZ = new(pelvisWorld.X - pelvisStartWorld.X, 0f, pelvisWorld.Z - pelvisStartWorld.Z);

            // Compute desired new root local position
            Vector3 newRootWorld = rootStartWorld + deltaXZ;
            int rootParent = rig.Bones[rootIdx].ParentIndex;
            Vector3 newRootLocal = (rootParent >= 0 && Matrix4x4.Invert(pose.WorldMatrices[rootParent], out var invRootParent))
                ? Vector3.Transform(newRootWorld, invRootParent)
                : newRootWorld;
            rootKeys.Add((t, newRootLocal));

            // Keep pelvis world position identical by shifting pelvis local position back by -deltaXZ
            Vector3 desiredPelvisWorld = new(pelvisStartWorld.X, pelvisWorld.Y, pelvisStartWorld.Z);
            // Temporarily set root world to compute pelvis parent matrix accurately
            pose.LocalPositions[rootIdx] = newRootLocal;
            PoseEvaluator.ComputeMatrices(rig, pose);

            int pelvisParent = rig.Bones[pelvisIdx].ParentIndex;
            Vector3 newPelvisLocal = (pelvisParent >= 0 && Matrix4x4.Invert(pose.WorldMatrices[pelvisParent], out var invPelvisParent))
                ? Vector3.Transform(desiredPelvisWorld, invPelvisParent)
                : desiredPelvisWorld;
            pelvisKeys.Add((t, newPelvisLocal));
        }

        rootTrack.PosX.Clear(); rootTrack.PosY.Clear(); rootTrack.PosZ.Clear();
        pelvisTrack.PosX.Clear(); pelvisTrack.PosY.Clear(); pelvisTrack.PosZ.Clear();

        foreach (var (t, p) in rootKeys) rootTrack.AddPositionKey(t, p, TangentMode.Auto);
        foreach (var (t, p) in pelvisKeys) pelvisTrack.AddPositionKey(t, p, TangentMode.Auto);
        ClipEditorOps.RecomputeTrackTangents(rootTrack);
        ClipEditorOps.RecomputeTrackTangents(pelvisTrack);
    }

    public static List<FootSlideFrame> AnalyzeFootSliding(
        Rig rig,
        AnimationClip clip,
        int footBoneIdx,
        PoseEvaluationOptions evalOptions,
        float floorHeightThreshold = 0.12f,
        float slideSpeedThreshold = 0.25f)
    {
        var results = new List<FootSlideFrame>();
        if (footBoneIdx < 0 || footBoneIdx >= rig.Bones.Count || clip.Duration <= 1e-4f) return results;

        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        int frames = System.Math.Max(1, (int)MathF.Round(clip.Duration * fps));
        var pose = new PoseState(rig.Bones.Count);
        Vector3 prevPos = Vector3.Zero;

        for (int f = 0; f <= frames; f++)
        {
            float t = MathF.Min(clip.Duration, f / fps);
            PoseEvaluator.Evaluate(rig, clip, t, pose, evalOptions);
            Vector3 pos = pose.WorldMatrices[footBoneIdx].Translation;

            float speed = 0f;
            if (f > 0)
            {
                float dx = pos.X - prevPos.X;
                float dz = pos.Z - prevPos.Z;
                speed = MathF.Sqrt(dx * dx + dz * dz) * fps;
            }

            bool planted = pos.Y <= floorHeightThreshold;
            bool sliding = planted && f > 0 && speed > slideSpeedThreshold;
            results.Add(new FootSlideFrame(f, t, pos, speed, sliding));
            prevPos = pos;
        }

        return results;
    }

    /// <summary>
    /// Locks planted foot segments in place using 2-Bone IK so feet stop sliding across the ground.
    /// </summary>
    public static int LockPlantedFootSegments(
        Rig rig,
        AnimationClip clip,
        int footBoneIdx,
        PoseEvaluationOptions evalOptions,
        float floorHeightThreshold = 0.12f,
        float slideSpeedThreshold = 0.25f)
    {
        var analysis = AnalyzeFootSliding(rig, clip, footBoneIdx, evalOptions, floorHeightThreshold, slideSpeedThreshold);
        if (analysis.Count < 2) return 0;

        var pose = new PoseState(rig.Bones.Count);
        int fixedFrames = 0;
        Vector3? anchorPos = null;

        for (int i = 0; i < analysis.Count; i++)
        {
            var sample = analysis[i];
            bool planted = sample.FootPos.Y <= floorHeightThreshold;

            if (!planted)
            {
                anchorPos = null;
                continue;
            }

            if (anchorPos == null)
            {
                anchorPos = sample.FootPos;
                continue;
            }

            if (sample.IsSliding)
            {
                PoseEvaluator.Evaluate(rig, clip, sample.Time, pose, evalOptions);
                var pole = IkSolver.ComputeDefaultPolePosition(rig, pose, footBoneIdx);
                var modified = IkSolver.SolveTwoBone(rig, pose, footBoneIdx, anchorPos.Value, pole);
                foreach (int bi in modified)
                    ClipEditorOps.KeyBoneRotation(clip, rig.Bones[bi], sample.Time, pose.LocalRotations[bi], TangentMode.Auto);
                fixedFrames++;
            }
        }

        return fixedFrames;
    }

    private static int DetectMovingRootOrPelvis(Rig rig, AnimationClip clip, int fallbackIdx)
    {
        var pose0 = new PoseState(rig.Bones.Count);
        var poseMid = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, clip, 0f, pose0);
        PoseEvaluator.Evaluate(rig, clip, clip.Duration * 0.5f, poseMid);

        // Check root bone first; if it barely moves, check Pelvis/Hips
        float rootMove = Vector3.Distance(pose0.WorldMatrices[fallbackIdx].Translation, poseMid.WorldMatrices[fallbackIdx].Translation);
        if (rootMove > 0.05f) return fallbackIdx;

        foreach (var candidate in new[] { "humanoid_ Pelvis", "Pelvis", "Hips", "humanoid_" })
        {
            int idx = rig.ResolveBoneIndex(candidate);
            if (idx >= 0)
            {
                float d = Vector3.Distance(pose0.WorldMatrices[idx].Translation, poseMid.WorldMatrices[idx].Translation);
                if (d > rootMove) return idx;
            }
        }
        return fallbackIdx;
    }

    private static void ClampCurveToConstant(AnimationCurve curve, float val)
    {
        for (int i = 0; i < curve.Count; i++)
        {
            var k = curve[i];
            k.Value = val;
            k.InTangent = 0f;
            k.OutTangent = 0f;
            curve[i] = k;
        }
    }
}
