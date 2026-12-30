using System.Numerics;
using AnimationEditor.Core.Commands;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Rigging;
using Xunit;

namespace AnimationEditor.Tests;

public class EditingAndHistoryTests
{
    [Fact]
    public void CommandHistory_UndoRedo_RestoresClipStateAccurately()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var history = new CommandHistory();
        var hips = rig.Bones[rig.RootMotionBoneIndex];

        int origCount = clip.FindTrack(hips.Path)!.PosY.Count;
        float origVal = clip.FindTrack(hips.Path)!.PosY.Evaluate(0.5f);

        history.RecordClipEdit(clip, "Key Hips Jump", () =>
        {
            ClipEditorOps.KeyBonePosition(clip, hips, 0.5f, new Vector3(0f, 1.85f, 0f), TangentMode.Linear);
        });

        Assert.True(history.CanUndo);
        Assert.Equal(origCount + 1, clip.FindTrack(hips.Path)!.PosY.Count);
        Assert.Equal(1.85f, clip.FindTrack(hips.Path)!.PosY.Evaluate(0.5f), 3);

        Assert.True(history.Undo());
        Assert.Equal(origCount, clip.FindTrack(hips.Path)!.PosY.Count);
        Assert.Equal(origVal, clip.FindTrack(hips.Path)!.PosY.Evaluate(0.5f), 3);

        Assert.True(history.Redo());
        Assert.Equal(1.85f, clip.FindTrack(hips.Path)!.PosY.Evaluate(0.5f), 3);
    }

    [Fact]
    public void RetimeAndDeleteKeys_UpdatesTrackCleanly()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        var hips = rig.Bones[rig.RootMotionBoneIndex];
        var track = clip.FindTrack(hips.Path)!;

        // Shift key at t=1.0s to t=1.5s
        ClipEditorOps.RetimeTrackKeys(track, [1.0f], 0.5f);
        var times = ClipEditorOps.GetTrackDistinctTimes(track);
        Assert.Contains(times, t => MathF.Abs(t - 1.5f) < 1e-3f);
        Assert.DoesNotContain(times, t => MathF.Abs(t - 1.0f) < 1e-3f);

        // Delete key at t=1.5s
        ClipEditorOps.DeleteTrackKeysAtTimes(track, [1.5f]);
        var afterDel = ClipEditorOps.GetTrackDistinctTimes(track);
        Assert.DoesNotContain(afterDel, t => MathF.Abs(t - 1.5f) < 1e-3f);
    }
}
