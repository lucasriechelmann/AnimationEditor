using AnimationEditor.Core.Evaluation;
using AnimationEditor.IO;
using Xunit;
using Xunit.Abstractions;

namespace AnimationEditor.Tests;

public class FbxSampleImportTests
{
    private readonly ITestOutputHelper _output;

    public FbxSampleImportTests(ITestOutputHelper output) => _output = output;

    private static string FindFbxDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Fbx");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return @"C:\Git\AnimationEditor\Fbx";
    }

    [Theory]
    [InlineData("Humanoid@2HitCombo2HandMelee.fbx")]
    [InlineData("Humanoid@IdleLookAroundUnarmed.FBX")]
    [InlineData("Humanoid@WalkForwardUnarmed.FBX")]
    public void SampleFbx_ImportsRigAndClipsAndEvaluatesCleanly(string fileName)
    {
        string path = Path.Combine(FindFbxDirectory(), fileName);
        if (!File.Exists(path)) return;

        var importer = new AssetImportService();
        var result = importer.Import(path);

        Assert.NotNull(result.Rig);
        Assert.NotEmpty(result.Rig!.Bones);
        Assert.NotEmpty(result.Clips);

        var clip = result.Clips[0];
        Assert.True(clip.Duration > 0f);
        Assert.NotEmpty(clip.Tracks);

        _output.WriteLine($"{fileName}: Bones={result.Rig.Bones.Count}, Meshes={result.Rig.Meshes.Count}, " +
                          $"Clip='{clip.Name}', Duration={clip.Duration:F2}s, FPS={clip.SampleRate:F1}, Tracks={clip.Tracks.Count}, " +
                          $"Bounds=({result.Rig.BoundsMin} -> {result.Rig.BoundsMax}), RootBone={result.Rig.Bones[result.Rig.RootMotionBoneIndex].Name}");
        foreach (var w in result.Warnings)
            _output.WriteLine($"  Warning: {w}");

        // Sample every 10% of the clip and verify all bone matrices are finite
        var pose = new PoseState(result.Rig.Bones.Count);
        var bindPose = new PoseState(result.Rig.Bones.Count);
        PoseEvaluator.Evaluate(result.Rig, null, 0f, bindPose);
        PoseEvaluator.Evaluate(result.Rig, clip, 0f, pose);
        for (int b = 0; b < Math.Min(10, result.Rig.Bones.Count); b++)
        {
            var bn = result.Rig.Bones[b];
            var bp = bindPose.WorldMatrices[b].Translation;
            var ap = pose.WorldMatrices[b].Translation;
            var tr = clip.FindTrack(bn.Path);
            string trInfo = tr != null
                ? $"P={tr.HasPosition}({tr.EvaluatePosition(0, bn.LocalBindPosition).X:F2},{tr.EvaluatePosition(0, bn.LocalBindPosition).Y:F2},{tr.EvaluatePosition(0, bn.LocalBindPosition).Z:F2}),R={tr.HasRotation}({tr.EvaluateRotation(0, bn.LocalBindRotation).X:F2},{tr.EvaluateRotation(0, bn.LocalBindRotation).Y:F2},{tr.EvaluateRotation(0, bn.LocalBindRotation).Z:F2},{tr.EvaluateRotation(0, bn.LocalBindRotation).W:F2})"
                : "none";
            _output.WriteLine($"  [{b}] {bn.Name} (p={bn.ParentIndex}) BindW=({bp.X:F2},{bp.Y:F2},{bp.Z:F2}) Anim0W=({ap.X:F2},{ap.Y:F2},{ap.Z:F2}) BindQ=({bn.LocalBindRotation.X:F2},{bn.LocalBindRotation.Y:F2},{bn.LocalBindRotation.Z:F2},{bn.LocalBindRotation.W:F2}) Track={trInfo}");
        }

        // Verify animation stands upright on frame 0 (Head Y is well above Pelvis/Feet Y, not lying flat on Z)
        int headIdx = result.Rig.ResolveBoneIndex("humanoid_ Head");
        int pelvisIdx = result.Rig.ResolveBoneIndex("humanoid_ Pelvis");
        if (headIdx >= 0 && pelvisIdx >= 0)
        {
            var headPos = pose.WorldMatrices[headIdx].Translation;
            var pelvisPos = pose.WorldMatrices[pelvisIdx].Translation;
            Assert.True(headPos.Y > 1.2f, $"Expected standing character Head.Y > 1.2m, got {headPos}");
            Assert.True(headPos.Y > pelvisPos.Y + 0.4f, $"Expected Head.Y ({headPos.Y:F2}) above Pelvis.Y ({pelvisPos.Y:F2})");
        }

        for (int step = 0; step <= 10; step++)
        {
            float t = clip.Duration * (step / 10f);
            PoseEvaluator.Evaluate(result.Rig, clip, t, pose, new PoseEvaluationOptions(LockRootMotionXZ: true));

            for (int b = 0; b < result.Rig.Bones.Count; b++)
            {
                var pos = pose.WorldMatrices[b].Translation;
                Assert.False(float.IsNaN(pos.X) || float.IsNaN(pos.Y) || float.IsNaN(pos.Z), $"NaN world pos on bone {b}");
                Assert.False(float.IsInfinity(pos.X) || float.IsInfinity(pos.Y) || float.IsInfinity(pos.Z), $"Inf world pos on bone {b}");
            }
        }
    }
}
