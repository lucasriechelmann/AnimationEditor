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
