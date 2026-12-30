using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Posing;
using AnimationEditor.Core.Rigging;
using AnimationEditor.IO;
using Xunit;
using Xunit.Abstractions;

namespace AnimationEditor.Tests;

public class IkAndMirrorTests
{
    private readonly ITestOutputHelper _output;

    public IkAndMirrorTests(ITestOutputHelper output) => _output = output;

    private static string FindSampleFbx(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Fbx", fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return Path.Combine("Fbx", fileName);
    }

    [Fact]
    public void TwoBoneIk_ReachesReachableTargetAndPreservesBoneLengths()
    {
        var (rig, _) = ProceduralRigFactory.CreateDefaultHumanoid();
        var pose = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, null, 0f, pose);

        int upperArm = rig.ResolveBoneIndex("LeftUpperArm");
        int foreArm = rig.ResolveBoneIndex("LeftForeArm");
        int hand = rig.ResolveBoneIndex("LeftHand");

        float origLen1 = Vector3.Distance(pose.WorldMatrices[upperArm].Translation, pose.WorldMatrices[foreArm].Translation);
        float origLen2 = Vector3.Distance(pose.WorldMatrices[foreArm].Translation, pose.WorldMatrices[hand].Translation);

        Vector3 shoulderPos = pose.WorldMatrices[upperArm].Translation;
        Vector3 target = shoulderPos + new Vector3(0.28f, -0.18f, 0.22f);
        Vector3 pole = shoulderPos + new Vector3(0.1f, -0.1f, -0.5f);

        int[] modified = IkSolver.SolveTwoBone(rig, pose, hand, target, pole);
        Assert.Equal(2, modified.Length);

        Vector3 solvedHand = pose.WorldMatrices[hand].Translation;
        float error = Vector3.Distance(solvedHand, target);
        Assert.InRange(error, 0f, 0.005f);

        // Verify limb lengths are unchanged
        float newLen1 = Vector3.Distance(pose.WorldMatrices[upperArm].Translation, pose.WorldMatrices[foreArm].Translation);
        float newLen2 = Vector3.Distance(pose.WorldMatrices[foreArm].Translation, pose.WorldMatrices[hand].Translation);
        Assert.InRange(MathF.Abs(newLen1 - origLen1), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(newLen2 - origLen2), 0f, 1e-4f);
    }

    [Fact]
    public void FabrikSolver_ReachesMultiBoneTarget()
    {
        var (rig, _) = ProceduralRigFactory.CreateDefaultHumanoid();
        var pose = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, null, 0f, pose);

        int hand = rig.ResolveBoneIndex("LeftHand");
        Vector3 startHand = pose.WorldMatrices[hand].Translation;
        Vector3 target = startHand + new Vector3(-0.18f, 0.20f, 0.25f);

        int[] modified = IkSolver.SolveFabrik(rig, pose, hand, chainJointCount: 4, target);
        Assert.Equal(3, modified.Length);

        float error = Vector3.Distance(pose.WorldMatrices[hand].Translation, target);
        Assert.InRange(error, 0f, 0.015f);
    }

    [Fact]
    public void PoseMirror_LeftToRight_ProducesSymmetricHandPositions()
    {
        var (rig, _) = ProceduralRigFactory.CreateDefaultHumanoid();
        var pose = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, null, 0f, pose);

        int lArm = rig.ResolveBoneIndex("LeftUpperArm");
        int lHand = rig.ResolveBoneIndex("LeftHand");
        int rHand = rig.ResolveBoneIndex("RightHand");

        // Pose left arm forward & up
        pose.LocalRotations[lArm] = CoordinateSpace.EulerDegreesToQuaternion(new Vector3(35f, 25f, -20f));
        PoseEvaluator.ComputeMatrices(rig, pose);

        PoseMirror.ApplyMirror(rig, pose, MirrorDirection.LeftToRight);

        Vector3 lPos = pose.WorldMatrices[lHand].Translation;
        Vector3 rPos = pose.WorldMatrices[rHand].Translation;

        Assert.InRange(MathF.Abs(lPos.X + rPos.X), 0f, 0.005f); // X mirrored
        Assert.InRange(MathF.Abs(lPos.Y - rPos.Y), 0f, 0.005f); // Y equal
        Assert.InRange(MathF.Abs(lPos.Z - rPos.Z), 0f, 0.005f); // Z equal
    }

    [Fact]
    public void PoseMirror_AutoDetectsSymmetryPairsOnSampleFbxRig()
    {
        string sample = FindSampleFbx("Humanoid@WalkForwardUnarmed.FBX");
        if (!File.Exists(sample)) return;

        var res = new AssetImportService().Import(sample);
        var rig = res.Rig!;
        var map = PoseMirror.BuildSymmetryMap(rig);

        int pairedCount = 0;
        for (int i = 0; i < map.Length; i++)
            if (map[i] != i) pairedCount++;

        _output.WriteLine($"Sample Humanoid rig: {pairedCount} asymmetric L/R paired bones detected out of {rig.Bones.Count} total.");
        _output.WriteLine("Bone names: " + string.Join(", ", rig.Bones.Select(b => b.Name)));
        Assert.True(pairedCount >= 20, $"Expected >= 20 paired L/R humanoid bones, found {pairedCount}.");
    }

    [Fact]
    public void BakePinsToFk_PinsHandAcrossAllFrames()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var pose = new PoseState(rig.Bones.Count);
        PoseEvaluator.Evaluate(rig, clip, 0f, pose);

        int hand = rig.ResolveBoneIndex("LeftHand");
        Vector3 pinnedTarget = pose.WorldMatrices[hand].Translation + new Vector3(-0.08f, 0.12f, 0.15f);

        var pin = new IkPin
        {
            Name = "Pin LeftHand",
            SolverType = IkSolverType.TwoBone,
            EndBoneIndex = hand,
            TargetPosition = pinnedTarget,
            PolePosition = IkSolver.ComputeDefaultPolePosition(rig, pose, hand),
            UsePoleTarget = true,
            Enabled = true
        };

        IkSolver.BakePinsToFk(rig, clip, [pin], default);

        // Verify hand stays pinned near target at midpoint of clip without running IK again!
        PoseEvaluator.Evaluate(rig, clip, 1.0f, pose);
        float err = Vector3.Distance(pose.WorldMatrices[hand].Translation, pinnedTarget);
        Assert.InRange(err, 0f, 0.02f);
    }
}
