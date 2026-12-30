using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Rigging;
using AnimationEditor.IO;
using AnimationEditor.IO.Fbx;
using AnimationEditor.IO.Gltf;
using AnimationEditor.IO.Project;
using AnimationEditor.IO.Unity;
using Xunit;
using Xunit.Abstractions;

namespace AnimationEditor.Tests;

public class CodecRoundTripTests
{
    private readonly ITestOutputHelper _output;

    public CodecRoundTripTests(ITestOutputHelper output) => _output = output;

    private static string FindSampleFbx(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Fbx", fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return Path.Combine(@"C:\Git\AnimationEditor\Fbx", fileName);
    }

    [Fact]
    public void UnityAnim_RoundTrip_PreservesCoordinatesCurvesAndEvents()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        clip.Name = "Hero_Idle_Test";
        clip.Loop = true;
        clip.SampleRate = 60f;
        clip.Events.Add(new AnimationEventMarker
        {
            Time = 0.5f,
            FunctionName = "OnFootstep",
            StringParameter = "LeftFoot",
            FloatParameter = 0.75f,
            IntParameter = 2
        });

        string tmpPath = Path.Combine(Path.GetTempPath(), $"anim_test_{Guid.NewGuid():N}.anim");
        try
        {
            var codec = new UnityAnimCodec();
            codec.Export(rig, clip, tmpPath);

            string yaml = File.ReadAllText(tmpPath);
            Assert.Contains("%YAML 1.1", yaml);
            Assert.Contains("m_Name: Hero_Idle_Test", yaml);
            Assert.Contains("m_LoopTime: 1", yaml);
            Assert.Contains("functionName: OnFootstep", yaml);

            var imported = codec.Import(tmpPath);
            Assert.Single(imported.Clips);
            var back = imported.Clips[0];

            Assert.Equal("Hero_Idle_Test", back.Name);
            Assert.Equal(60f, back.SampleRate, 2);
            Assert.True(back.Loop);
            Assert.Single(back.Events);
            Assert.Equal("OnFootstep", back.Events[0].FunctionName);
            Assert.Equal("LeftFoot", back.Events[0].StringParameter);
            Assert.Equal(0.75f, back.Events[0].FloatParameter, 3);
            Assert.Equal(2, back.Events[0].IntParameter);

            // Compare evaluated 3D world bone positions across multiple timestamps
            var poseOrig = new PoseState(rig.Bones.Count);
            var poseBack = new PoseState(rig.Bones.Count);
            foreach (float t in new[] { 0f, 0.45f, 1.0f, 1.75f, 2.0f })
            {
                PoseEvaluator.Evaluate(rig, clip, t, poseOrig);
                PoseEvaluator.Evaluate(rig, back, t, poseBack);

                for (int b = 0; b < rig.Bones.Count; b++)
                {
                    float dist = Vector3.Distance(poseOrig.WorldMatrices[b].Translation, poseBack.WorldMatrices[b].Translation);
                    Assert.InRange(dist, 0f, 0.005f);
                }
            }
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void GltfGlb_RoundTrip_PreservesSkeletonAndAnimatedPoses()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        string tmpPath = Path.Combine(Path.GetTempPath(), $"glb_test_{Guid.NewGuid():N}.glb");

        try
        {
            var exporter = new GltfExporter();
            exporter.Export(rig, clip, tmpPath);
            Assert.True(File.Exists(tmpPath));

            var importer = new GltfImporter();
            var reimported = importer.Import(tmpPath);
            Assert.NotNull(reimported.Rig);
            Assert.Single(reimported.Clips);
            Assert.Equal(rig.Bones.Count, reimported.Rig!.Bones.Count);

            var poseOrig = new PoseState(rig.Bones.Count);
            var poseBack = new PoseState(reimported.Rig.Bones.Count);

            foreach (float t in new[] { 0f, 0.5f, 1.0f, 1.5f })
            {
                PoseEvaluator.Evaluate(rig, clip, t, poseOrig);
                PoseEvaluator.Evaluate(reimported.Rig, reimported.Clips[0], t, poseBack);

                for (int b = 0; b < rig.Bones.Count; b++)
                {
                    int matchIdx = reimported.Rig.ResolveBoneIndex(rig.Bones[b].Name);
                    Assert.True(matchIdx >= 0);
                    float dist = Vector3.Distance(poseOrig.WorldMatrices[b].Translation, poseBack.WorldMatrices[matchIdx].Translation);
                    Assert.InRange(dist, 0f, 0.01f);
                }
            }
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void FbxExport_RoundTrip_ReimportsThroughAssimpCleanly()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        string tmpPath = Path.Combine(Path.GetTempPath(), $"fbx_test_{Guid.NewGuid():N}.fbx");

        try
        {
            var exporter = new FbxExporter();
            exporter.Export(rig, clip, tmpPath);
            Assert.True(File.Exists(tmpPath));

            var importer = new FbxImporter();
            var reimported = importer.Import(tmpPath);
            Assert.NotNull(reimported.Rig);
            Assert.NotEmpty(reimported.Clips);

            var backRig = reimported.Rig!;
            var backClip = reimported.Clips[0];
            Assert.InRange(MathF.Abs(backClip.Duration - clip.Duration), 0f, 0.05f);

            var poseOrig = new PoseState(rig.Bones.Count);
            var poseBack = new PoseState(backRig.Bones.Count);

            foreach (float t in new[] { 0f, 0.5f, 1.0f, 1.5f })
            {
                PoseEvaluator.Evaluate(rig, clip, t, poseOrig);
                PoseEvaluator.Evaluate(backRig, backClip, t, poseBack);

                for (int b = 0; b < rig.Bones.Count; b++)
                {
                    int matchIdx = backRig.ResolveBoneIndex(rig.Bones[b].Name);
                    Assert.True(matchIdx >= 0, $"Missing bone '{rig.Bones[b].Name}' after FBX round-trip");
                    float dist = Vector3.Distance(poseOrig.WorldMatrices[b].Translation, poseBack.WorldMatrices[matchIdx].Translation);
                    Assert.InRange(dist, 0f, 0.02f);
                }
            }

            _output.WriteLine($"FBX round-trip verified: {backRig.Bones.Count} bones, duration={backClip.Duration:F2}s");
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void RealSampleFbx_ExportsToAllThreeFormats_AndReimports()
    {
        string samplePath = FindSampleFbx("Humanoid@WalkForwardUnarmed.FBX");
        if (!File.Exists(samplePath)) return;

        var importSvc = new AssetImportService();
        var exportSvc = new AssetExportService();

        var loaded = importSvc.Import(samplePath);
        var rig = loaded.Rig!;
        var clip = loaded.Clips[0];

        string baseTmp = Path.Combine(Path.GetTempPath(), $"walk_rt_{Guid.NewGuid():N}");
        string animPath = baseTmp + ".anim";
        string glbPath = baseTmp + ".glb";
        string fbxPath = baseTmp + ".fbx";
        string projPath = baseTmp + ".animproj";

        try
        {
            // 1. Unity .anim
            exportSvc.Export(rig, clip, animPath);
            var reAnim = importSvc.Import(animPath);
            Assert.Single(reAnim.Clips);
            Assert.Equal(clip.Tracks.Count, reAnim.Clips[0].Tracks.Count);

            // 2. glTF / GLB
            exportSvc.Export(rig, clip, glbPath);
            var reGlb = importSvc.Import(glbPath);
            Assert.NotNull(reGlb.Rig);
            Assert.Single(reGlb.Clips);
            Assert.Equal(rig.Bones.Count, reGlb.Rig!.Bones.Count);

            // 3. FBX
            exportSvc.Export(rig, clip, fbxPath);
            var reFbx = importSvc.Import(fbxPath);
            Assert.NotNull(reFbx.Rig);
            Assert.NotEmpty(reFbx.Clips);

            // 4. .animproj
            AnimProjectCodec.Save(projPath, rig, loaded.Clips, 0);
            var (projRig, projClips, activeIdx) = AnimProjectCodec.Load(projPath);
            Assert.Equal(rig.Bones.Count, projRig.Bones.Count);
            Assert.Single(projClips);
            Assert.Equal(0, activeIdx);

            _output.WriteLine($"WalkForwardUnarmed exported cleanly: .anim={new FileInfo(animPath).Length / 1024}KB, " +
                              $".glb={new FileInfo(glbPath).Length / 1024}KB, .fbx={new FileInfo(fbxPath).Length / 1024}KB, " +
                              $".animproj={new FileInfo(projPath).Length / 1024}KB");
        }
        finally
        {
            foreach (var f in new[] { animPath, glbPath, fbxPath, projPath })
                if (File.Exists(f)) File.Delete(f);
        }
    }

    [Fact]
    public void FbxEulerXYZ_MatchesMatrixMultiplicationOrder()
    {
        var q = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.55f, -0.35f, 0.92f));
        var eulerDeg = FbxExporter.QuaternionToFbxEulerXYZDegrees(q);
        var reconstructed = Matrix4x4.CreateRotationX(eulerDeg.X * CoordinateSpace.Deg2Rad)
                          * Matrix4x4.CreateRotationY(eulerDeg.Y * CoordinateSpace.Deg2Rad)
                          * Matrix4x4.CreateRotationZ(eulerDeg.Z * CoordinateSpace.Deg2Rad);
        var expected = Matrix4x4.CreateFromQuaternion(q);

        Assert.InRange(MathF.Abs(reconstructed.M11 - expected.M11), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M12 - expected.M12), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M13 - expected.M13), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M21 - expected.M21), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M22 - expected.M22), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M23 - expected.M23), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M31 - expected.M31), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M32 - expected.M32), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(reconstructed.M33 - expected.M33), 0f, 1e-4f);
    }
}
