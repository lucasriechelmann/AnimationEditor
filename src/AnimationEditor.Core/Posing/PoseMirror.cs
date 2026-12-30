using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Posing;

public sealed class PoseSnapshot
{
    public string Name { get; set; } = "Saved Pose";
    public Vector3[] LocalPositions { get; init; } = Array.Empty<Vector3>();
    public Quaternion[] LocalRotations { get; init; } = Array.Empty<Quaternion>();
    public Vector3[] LocalScales { get; init; } = Array.Empty<Vector3>();

    public static PoseSnapshot Capture(string name, PoseState pose) => new()
    {
        Name = name,
        LocalPositions = (Vector3[])pose.LocalPositions.Clone(),
        LocalRotations = (Quaternion[])pose.LocalRotations.Clone(),
        LocalScales = (Vector3[])pose.LocalScales.Clone()
    };

    public void Apply(Rig rig, PoseState targetPose, float blendWeight = 1.0f)
    {
        int n = System.Math.Min(targetPose.BoneCount, LocalPositions.Length);
        float w = System.Math.Clamp(blendWeight, 0f, 1f);
        for (int i = 0; i < n; i++)
        {
            targetPose.LocalPositions[i] = Vector3.Lerp(targetPose.LocalPositions[i], LocalPositions[i], w);
            targetPose.LocalRotations[i] = Quaternion.Slerp(targetPose.LocalRotations[i], LocalRotations[i], w);
            targetPose.LocalScales[i] = Vector3.Lerp(targetPose.LocalScales[i], LocalScales[i], w);
        }
        PoseEvaluator.ComputeMatrices(rig, targetPose);
    }
}

public enum MirrorDirection
{
    FlipBothSides,
    LeftToRight,
    RightToLeft
}

/// <summary>
/// Auto-detects Left/Right bone symmetry across Unity/Unreal/Mixamo/Blender naming conventions and performs
/// rig-independent bind-pose-relative world-space X-axis pose mirroring and flipping.
/// </summary>
public static class PoseMirror
{
    public enum BoneSide { Center, Left, Right }

    public static BoneSide DetectSide(string boneName)
    {
        if (boneName.Contains("Left", StringComparison.OrdinalIgnoreCase)
            || boneName.Contains(" L ", StringComparison.Ordinal)
            || boneName.Contains(" l ", StringComparison.Ordinal)
            || boneName.EndsWith(" L", StringComparison.Ordinal)
            || boneName.EndsWith("_l", StringComparison.OrdinalIgnoreCase)
            || boneName.EndsWith(".l", StringComparison.OrdinalIgnoreCase)
            || boneName.StartsWith("l_", StringComparison.OrdinalIgnoreCase)
            || boneName.Contains("_l_", StringComparison.OrdinalIgnoreCase))
            return BoneSide.Left;

        if (boneName.Contains("Right", StringComparison.OrdinalIgnoreCase)
            || boneName.Contains(" R ", StringComparison.Ordinal)
            || boneName.Contains(" r ", StringComparison.Ordinal)
            || boneName.EndsWith(" R", StringComparison.Ordinal)
            || boneName.EndsWith("_r", StringComparison.OrdinalIgnoreCase)
            || boneName.EndsWith(".r", StringComparison.OrdinalIgnoreCase)
            || boneName.StartsWith("r_", StringComparison.OrdinalIgnoreCase)
            || boneName.Contains("_r_", StringComparison.OrdinalIgnoreCase))
            return BoneSide.Right;

        return BoneSide.Center;
    }

    /// <summary>
    /// Builds a symmetry map where map[i] is the mirror partner bone index (or i itself for center bones).
    /// </summary>
    public static int[] BuildSymmetryMap(Rig rig)
    {
        int n = rig.Bones.Count;
        var map = new int[n];
        for (int i = 0; i < n; i++) map[i] = i;

        for (int i = 0; i < n; i++)
        {
            string name = rig.Bones[i].Name;
            string? opposite = GetOppositeBoneName(name);
            if (opposite != null)
            {
                int partner = rig.ResolveBoneIndex(opposite);
                if (partner >= 0) map[i] = partner;
            }
        }
        return map;
    }

    public static string? GetOppositeBoneName(string name)
    {
        // Order from most specific to suffix/prefix
        (string a, string b)[] pairs =
        [
            ("Left", "Right"),
            ("left", "right"),
            ("LEFT", "RIGHT"),
            (" L ", " R "),
            (" l ", " r "),
            ("_l_", "_r_"),
            ("_L_", "_R_")
        ];

        foreach (var (a, b) in pairs)
        {
            if (name.Contains(a, StringComparison.Ordinal))
                return name.Replace(a, b, StringComparison.Ordinal);
            if (name.Contains(b, StringComparison.Ordinal))
                return name.Replace(b, a, StringComparison.Ordinal);
        }

        (string sufA, string sufB)[] suffixes = [(" L", " R"), ("_l", "_r"), ("_L", "_R"), (".l", ".r"), (".L", ".R")];
        foreach (var (sa, sb) in suffixes)
        {
            if (name.EndsWith(sa, StringComparison.Ordinal))
                return name[..^sa.Length] + sb;
            if (name.EndsWith(sb, StringComparison.Ordinal))
                return name[..^sb.Length] + sa;
        }

        (string preA, string preB)[] prefixes = [("l_", "r_"), ("L_", "R_")];
        foreach (var (pa, pb) in prefixes)
        {
            if (name.StartsWith(pa, StringComparison.Ordinal))
                return pb + name[pa.Length..];
            if (name.StartsWith(pb, StringComparison.Ordinal))
                return pa + name[pb.Length..];
        }

        return null;
    }

    /// <summary>
    /// Mirrors or flips the pose across the X = 0 YZ symmetry plane using bind-pose-relative world-space deltas,
    /// ensuring accurate symmetry even when left and right bones have asymmetric local roll axes.
    /// </summary>
    public static void ApplyMirror(Rig rig, PoseState pose, MirrorDirection direction)
    {
        int n = rig.Bones.Count;
        if (n == 0) return;

        PoseEvaluator.ComputeMatrices(rig, pose);

        // 1. Compute bind-pose world transforms
        var bindPose = new PoseState(n);
        PoseEvaluator.Evaluate(rig, null, 0f, bindPose);

        // 2. Capture current world-space rotation & position deltas relative to bind pose
        var srcWorldRotDelta = new Quaternion[n];
        var srcWorldPosDelta = new Vector3[n];
        var srcScale = new Vector3[n];

        for (int i = 0; i < n; i++)
        {
            Quaternion bindWorldRot = IkSolver.ExtractRotation(bindPose.WorldMatrices[i]);
            Quaternion curWorldRot = IkSolver.ExtractRotation(pose.WorldMatrices[i]);
            // Hamilton q: curWorld = delta * bindWorld => delta = curWorld * Inv(bindWorld)
            srcWorldRotDelta[i] = Quaternion.Normalize(curWorldRot * Quaternion.Inverse(bindWorldRot));
            srcWorldPosDelta[i] = pose.WorldMatrices[i].Translation - bindPose.WorldMatrices[i].Translation;
            srcScale[i] = pose.LocalScales[i];
        }

        // 3. Build symmetry map and reconstruct mirrored world transforms top-down
        var symMap = BuildSymmetryMap(rig);
        var targetWorldRot = new Quaternion[n];
        var targetWorldPos = new Vector3[n];

        for (int i = 0; i < n; i++)
        {
            var side = DetectSide(rig.Bones[i].Name);
            bool shouldOverwrite = direction switch
            {
                MirrorDirection.FlipBothSides => true,
                MirrorDirection.LeftToRight => side == BoneSide.Right,
                MirrorDirection.RightToLeft => side == BoneSide.Left,
                _ => true
            };

            if (!shouldOverwrite)
            {
                targetWorldRot[i] = IkSolver.ExtractRotation(pose.WorldMatrices[i]);
                targetWorldPos[i] = pose.WorldMatrices[i].Translation;
                continue;
            }

            int srcIdx = symMap[i];
            Quaternion mirDeltaRot = MirrorQuaternionX(srcWorldRotDelta[srcIdx]);
            Vector3 mirDeltaPos = new(-srcWorldPosDelta[srcIdx].X, srcWorldPosDelta[srcIdx].Y, srcWorldPosDelta[srcIdx].Z);

            Quaternion bindWorldRot = IkSolver.ExtractRotation(bindPose.WorldMatrices[i]);
            targetWorldRot[i] = Quaternion.Normalize(mirDeltaRot * bindWorldRot);
            targetWorldPos[i] = bindPose.WorldMatrices[i].Translation + mirDeltaPos;
            pose.LocalScales[i] = srcScale[srcIdx];
        }

        // 4. Convert target world transforms back to local space top-down
        var reconstructedWorld = new Matrix4x4[n];
        for (int i = 0; i < n; i++)
        {
            int p = rig.Bones[i].ParentIndex;
            if (p >= 0 && p < i)
            {
                Quaternion parentWorldRot = IkSolver.ExtractRotation(reconstructedWorld[p]);
                // M(local) * M(parentWorld) = M(targetWorld) => parentWorld * local = targetWorld
                pose.LocalRotations[i] = Quaternion.Normalize(Quaternion.Inverse(parentWorldRot) * targetWorldRot[i]);

                if (Matrix4x4.Invert(reconstructedWorld[p], out var invParent))
                    pose.LocalPositions[i] = Vector3.Transform(targetWorldPos[i], invParent);
            }
            else
            {
                pose.LocalRotations[i] = targetWorldRot[i];
                pose.LocalPositions[i] = targetWorldPos[i];
            }

            var local = Matrix4x4.CreateScale(pose.LocalScales[i])
                      * Matrix4x4.CreateFromQuaternion(pose.LocalRotations[i])
                      * Matrix4x4.CreateTranslation(pose.LocalPositions[i]);
            reconstructedWorld[i] = (p >= 0 && p < i) ? local * reconstructedWorld[p] : local;
        }

        PoseEvaluator.ComputeMatrices(rig, pose);
    }

    /// <summary>
    /// Reflects a rotation quaternion across the YZ plane (X -> -X): (x, -y, -z, w).
    /// </summary>
    public static Quaternion MirrorQuaternionX(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        return new Quaternion(q.X, -q.Y, -q.Z, q.W);
    }
}
