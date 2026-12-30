using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Retargeting;
using AnimationEditor.Core.Rigging;
using AnimationEditor.IO;
using AnimationEditor.IO.Project;
using AnimationEditor.IO.Unity;
using Xunit;
using Xunit.Abstractions;

namespace AnimationEditor.Tests;

public class AdvancedToolsTests
{
    private readonly ITestOutputHelper _output;

    public AdvancedToolsTests(ITestOutputHelper output) => _output = output;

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
    public void CurveSimplifier_ReducesDenseBakedCurveWithinTolerance()
    {
        var curve = new AnimationCurve();
        // 61 baked samples of a gentle sine wave
        for (int i = 0; i <= 60; i++)
        {
            float t = i / 30f;
            curve.AddKey(t, MathF.Sin(t * MathF.PI), TangentMode.Linear);
        }

        int before = curve.Count;
        CurveSimplifier.SimplifyCurve(curve, tolerance: 0.02f);
        int after = curve.Count;

        Assert.True(after < before / 2, $"Expected significant reduction, got {before} -> {after}");
        for (float t = 0f; t <= 2f; t += 0.05f)
        {
            float err = MathF.Abs(curve.Evaluate(t) - MathF.Sin(t * MathF.PI));
            Assert.InRange(err, 0f, 0.08f);
        }
    }

    [Fact]
    public void LoopMaker_MatchesEndPoseToStartPoseSeamlessly()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var hips = rig.Bones[rig.RootMotionBoneIndex];
        var track = clip.FindTrack(hips.Path)!;

        // Deliberately break loop end so t=2.0s differs sharply from t=0.0s
        track.AddPositionKey(2.0f, new Vector3(0.45f, 1.35f, -0.3f), TangentMode.Linear);
        track.AddRotationKey(2.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(25f, 40f, -15f)), TangentMode.Linear);

        LoopMaker.MakeClipLoopable(clip, blendFrames: 10);

        var p0 = track.EvaluatePosition(0f, Vector3.Zero);
        var pEnd = track.EvaluatePosition(clip.Duration, Vector3.Zero);
        Assert.InRange(Vector3.Distance(p0, pEnd), 0f, 0.002f);

        var q0 = track.EvaluateRotation(0f, Quaternion.Identity);
        var qEnd = track.EvaluateRotation(clip.Duration, Quaternion.Identity);
        Assert.True(MathF.Abs(Quaternion.Dot(q0, qEnd)) > 0.999f);
    }

    [Fact]
    public void MotionAnalysisTools_BakeInPlaceAndFootSlideDetectionWork()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var hips = rig.Bones[rig.RootMotionBoneIndex];
        var track = clip.FindTrack(hips.Path)!;
        // Slide hips forward 2 meters over 2 seconds
        track.PosZ.Clear();
        track.PosZ.AddKey(0f, 0f, TangentMode.Linear);
        track.PosZ.AddKey(2f, 2.0f, TangentMode.Linear);

        // Foot is near floor and sliding forward at 1.0 m/s
        int lFoot = rig.ResolveBoneIndex("LeftFoot");
        var slides = MotionAnalysisTools.AnalyzeFootSliding(rig, clip, lFoot, default, floorHeightThreshold: 0.25f, slideSpeedThreshold: 0.2f);
        Assert.True(slides.Count(s => s.IsSliding) > 10, "Expected sliding frames on planted translating foot.");

        // Bake in-place zeroes XZ displacement
        MotionAnalysisTools.BakeClipInPlace(rig, clip, lockXZ: true);
        Assert.InRange(MathF.Abs(track.PosZ.Evaluate(2f) - track.PosZ.Evaluate(0f)), 0f, 1e-4f);
    }

    [Fact]
    public void ClipBlender_CrossfadeMidpointInterpolatesBetweenTwoClips()
    {
        var (rig, clipA) = ProceduralRigFactory.CreateDefaultHumanoid();
        var clipB = clipA.Clone();
        var hips = rig.Bones[rig.RootMotionBoneIndex];
        clipB.FindTrack(hips.Path)!.PosY.Clear();
        clipB.FindTrack(hips.Path)!.PosY.AddKey(0f, 1.40f, TangentMode.Linear);
        clipB.FindTrack(hips.Path)!.PosY.AddKey(2f, 1.40f, TangentMode.Linear);

        var poseA = new PoseState(rig.Bones.Count);
        var poseB = new PoseState(rig.Bones.Count);
        var poseMid = new PoseState(rig.Bones.Count);

        PoseEvaluator.Evaluate(rig, clipA, 0f, poseA);
        PoseEvaluator.Evaluate(rig, clipB, 0f, poseB);
        ClipBlender.EvaluateCrossfade(rig, clipA, 0f, clipB, 0f, 0.5f, poseMid);

        float expectedY = 0.5f * (poseA.LocalPositions[rig.RootMotionBoneIndex].Y + poseB.LocalPositions[rig.RootMotionBoneIndex].Y);
        Assert.Equal(expectedY, poseMid.LocalPositions[rig.RootMotionBoneIndex].Y, 3);
    }

    [Fact]
    public void SkeletonRetargeter_MapsAndRetargetsBetweenDifferentHumanoids()
    {
        var (procRig, procClip) = ProceduralRigFactory.CreateDefaultHumanoid();
        string samplePath = FindSampleFbx("Humanoid@WalkForwardUnarmed.FBX");
        if (!File.Exists(samplePath)) return;

        var loaded = new AssetImportService().Import(samplePath);
        var sampleRig = loaded.Rig!;

        // Auto-map between Procedural Humanoid ("LeftUpperArm") and 3ds Max Biped ("humanoid_ L UpperArm")
        var map = SkeletonRetargeter.AutoBuildBoneMap(procRig, sampleRig);
        _output.WriteLine($"Cross-rig auto-map: {map.Count} bones mapped between Procedural Humanoid and 3ds Max Biped.");
        Assert.True(map.Count >= 16, $"Expected >= 16 semantically mapped bones, found {map.Count}");

        var retargeted = SkeletonRetargeter.RetargetClip(procRig, procClip, sampleRig, map);
        Assert.True(retargeted.Tracks.Count >= 16);
        Assert.Equal(procClip.Duration, retargeted.Duration, 2);

        // Verify retargeted clip evaluates cleanly with zero NaNs
        var pose = new PoseState(sampleRig.Bones.Count);
        PoseEvaluator.Evaluate(sampleRig, retargeted, 1.0f, pose);
        for (int i = 0; i < sampleRig.Bones.Count; i++)
        {
            var p = pose.WorldMatrices[i].Translation;
            Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z));
        }
    }

    [Fact]
    public void UnityAnimAndProjectCodecs_RoundTripFloatCurvesAndHitboxes()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var fc = new CustomFloatCurve { Name = "AttackWindow" };
        fc.Curve.AddKey(0.0f, 0.0f, TangentMode.Linear);
        fc.Curve.AddKey(0.5f, 1.0f, TangentMode.Linear);
        fc.Curve.AddKey(1.0f, 0.0f, TangentMode.Linear);
        clip.FloatCurves.Add(fc);

        clip.Hitboxes.Add(new HitboxVolume
        {
            Name = "SwordArc",
            BonePath = rig.Bones[rig.ResolveBoneIndex("RightHand")].Path,
            StartTime = 0.2f,
            EndTime = 0.7f
        });

        string tmpAnim = Path.Combine(Path.GetTempPath(), $"fc_test_{Guid.NewGuid():N}.anim");
        string tmpProj = Path.Combine(Path.GetTempPath(), $"fc_test_{Guid.NewGuid():N}.animproj");
        try
        {
            // Unity .anim m_FloatCurves round-trip
            var unity = new UnityAnimCodec();
            unity.Export(rig, clip, tmpAnim);
            var backAnim = unity.Import(tmpAnim).Clips[0];
            Assert.Single(backAnim.FloatCurves);
            Assert.Equal("AttackWindow", backAnim.FloatCurves[0].Name);
            Assert.Equal(1.0f, backAnim.FloatCurves[0].Curve.Evaluate(0.5f), 3);

            // .animproj FloatCurves + Hitboxes round-trip
            AnimProjectCodec.Save(tmpProj, rig, [clip], 0);
            var (_, projClips, _) = AnimProjectCodec.Load(tmpProj);
            Assert.Single(projClips[0].FloatCurves);
            Assert.Single(projClips[0].Hitboxes);
            Assert.Equal("SwordArc", projClips[0].Hitboxes[0].Name);
            Assert.True(projClips[0].Hitboxes[0].IsActiveAt(0.4f));
            Assert.False(projClips[0].Hitboxes[0].IsActiveAt(0.9f));
        }
        finally
        {
            if (File.Exists(tmpAnim)) File.Delete(tmpAnim);
            if (File.Exists(tmpProj)) File.Delete(tmpProj);
        }
    }
}
