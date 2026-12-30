using System.Numerics;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Evaluation;

public sealed class PoseState
{
    public int BoneCount { get; }
    public Vector3[] LocalPositions { get; }
    public Quaternion[] LocalRotations { get; }
    public Vector3[] LocalScales { get; }
    public Matrix4x4[] LocalMatrices { get; }
    public Matrix4x4[] WorldMatrices { get; }
    public Matrix4x4[] SkinMatrices { get; }

    public PoseState(int boneCount)
    {
        BoneCount = boneCount;
        LocalPositions = new Vector3[boneCount];
        LocalRotations = new Quaternion[boneCount];
        LocalScales = new Vector3[boneCount];
        LocalMatrices = new Matrix4x4[boneCount];
        WorldMatrices = new Matrix4x4[boneCount];
        SkinMatrices = new Matrix4x4[boneCount];
    }

    public void CopyFrom(PoseState other)
    {
        int count = System.Math.Min(BoneCount, other.BoneCount);
        Array.Copy(other.LocalPositions, LocalPositions, count);
        Array.Copy(other.LocalRotations, LocalRotations, count);
        Array.Copy(other.LocalScales, LocalScales, count);
        Array.Copy(other.LocalMatrices, LocalMatrices, count);
        Array.Copy(other.WorldMatrices, WorldMatrices, count);
        Array.Copy(other.SkinMatrices, SkinMatrices, count);
    }
}

public readonly record struct PoseEvaluationOptions(
    bool LockRootMotionXZ = false,
    bool LockRootMotionY = false);

/// <summary>
/// Evaluates an AnimationClip onto a Rig at time t without per-frame heap allocations.
/// </summary>
public static class PoseEvaluator
{
    public static void Evaluate(
        Rig rig,
        AnimationClip? clip,
        float time,
        PoseState output,
        PoseEvaluationOptions options = default)
    {
        int boneCount = rig.Bones.Count;
        if (output.BoneCount < boneCount)
            throw new ArgumentException("PoseState buffer is smaller than rig bone count.", nameof(output));

        // 1. Initialize from bind pose
        for (int i = 0; i < boneCount; i++)
        {
            var b = rig.Bones[i];
            output.LocalPositions[i] = b.LocalBindPosition;
            output.LocalRotations[i] = b.LocalBindRotation;
            output.LocalScales[i] = b.LocalBindScale;
        }

        // 2. Sample animation tracks onto matching bones
        if (clip != null)
        {
            float sampleTime = clip.Duration > 1e-6f
                ? System.Math.Clamp(time, 0f, clip.Duration)
                : 0f;

            foreach (var track in clip.Tracks)
            {
                int boneIdx = rig.ResolveBoneIndex(track.BonePath);
                if (boneIdx < 0 || boneIdx >= boneCount) continue;

                var bind = rig.Bones[boneIdx];
                if (track.HasPosition)
                    output.LocalPositions[boneIdx] = track.EvaluatePosition(sampleTime, bind.LocalBindPosition);
                if (track.HasRotation)
                    output.LocalRotations[boneIdx] = track.EvaluateRotation(sampleTime, bind.LocalBindRotation);
                if (track.HasScale)
                    output.LocalScales[boneIdx] = track.EvaluateScale(sampleTime, bind.LocalBindScale);

                // Root motion lock: pin root-motion bone's horizontal (or vertical) translation to frame-0 position
                if (boneIdx == rig.RootMotionBoneIndex && (options.LockRootMotionXZ || options.LockRootMotionY) && track.HasPosition)
                {
                    var p0 = track.EvaluatePosition(0f, bind.LocalBindPosition);
                    var p = output.LocalPositions[boneIdx];
                    if (options.LockRootMotionXZ)
                    {
                        p.X = p0.X;
                        p.Z = p0.Z;
                    }
                    if (options.LockRootMotionY)
                    {
                        p.Y = p0.Y;
                    }
                    output.LocalPositions[boneIdx] = p;
                }
            }
        }

        // 3. Forward kinematics (bones are topologically ordered: parentIndex < index)
        ComputeMatrices(rig, output);
    }

    public static void ComputeMatrices(Rig rig, PoseState pose)
    {
        int boneCount = rig.Bones.Count;
        for (int i = 0; i < boneCount; i++)
        {
            var bone = rig.Bones[i];
            var local = Matrix4x4.CreateScale(pose.LocalScales[i])
                      * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(pose.LocalRotations[i]))
                      * Matrix4x4.CreateTranslation(pose.LocalPositions[i]);
            pose.LocalMatrices[i] = local;

            int parent = bone.ParentIndex;
            pose.WorldMatrices[i] = (parent >= 0 && parent < i)
                ? local * pose.WorldMatrices[parent]
                : local;

            pose.SkinMatrices[i] = bone.InverseBindMatrix * pose.WorldMatrices[i];
        }
    }
}
