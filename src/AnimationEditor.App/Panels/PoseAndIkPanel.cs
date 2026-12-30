using System.Numerics;
using AnimationEditor.Core.Posing;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Studio panel for 2-Bone/FABRIK IK Pinning, IK-to-FK Baking, Pose Mirroring/Flipping, and Pose Library blending.
/// </summary>
public sealed class PoseAndIkPanel
{
    private int _fabrikChainLength = 4;
    private string _newPoseName = string.Empty;
    private float _poseBlendWeight = 1.0f;

    public void Draw(EditorState state)
    {
        if (ImGui.Begin("Pose & IK"))
        {
            DrawIkSection(state);
            ImGui.Separator();
            DrawPoseMirrorSection(state);
            ImGui.Separator();
            DrawPoseLibrarySection(state);
        }
        ImGui.End();
    }

    private void DrawIkSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Inverse Kinematics (IK)", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var rig = state.ActiveRig;
        string selBoneName = (rig != null && state.SelectedBoneIndex >= 0 && state.SelectedBoneIndex < rig.Bones.Count)
            ? rig.Bones[state.SelectedBoneIndex].Name
            : "(Select Hand/Foot Bone)";

        ImGui.TextDisabled($"Target Bone: {selBoneName}");

        if (ImGui.Button("+ 2-Bone IK Pin"))
            state.AddIkPinForSelectedBone(IkSolverType.TwoBone, 3);
        ImGui.SameLine();
        if (ImGui.Button("+ FABRIK Chain"))
            state.AddIkPinForSelectedBone(IkSolverType.Fabrik, _fabrikChainLength);

        ImGui.SetNextItemWidth(120f);
        ImGui.SliderInt("FABRIK Joints", ref _fabrikChainLength, 3, 8);

        bool liveIk = state.SolveIkLiveOnPlayback;
        if (ImGui.Checkbox("Keep IK Pinned During Scrub/Playback", ref liveIk))
        {
            state.SolveIkLiveOnPlayback = liveIk;
            state.EvaluateCurrentPose();
        }

        if (state.IkPins.Count > 0)
        {
            ImGui.Spacing();
            for (int i = 0; i < state.IkPins.Count; i++)
            {
                var pin = state.IkPins[i];
                bool isSel = i == state.SelectedIkPinIndex;

                ImGui.PushID(i);
                bool enabled = pin.Enabled;
                if (ImGui.Checkbox("##en", ref enabled))
                {
                    pin.Enabled = enabled;
                    state.EvaluateCurrentPose();
                }
                ImGui.SameLine();

                if (ImGui.Selectable(pin.Name, isSel && !state.EditingIkPole, ImGuiSelectableFlags.None, new Vector2(135f, 0f)))
                {
                    state.SelectedIkPinIndex = i;
                    state.EditingIkPole = false;
                    state.GizmoTool = GizmoToolMode.Translate;
                }

                if (pin.UsePoleTarget)
                {
                    ImGui.SameLine();
                    if (isSel && state.EditingIkPole) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.85f, 0.35f, 0.72f, 1f));
                    if (ImGui.SmallButton("Pole"))
                    {
                        state.SelectedIkPinIndex = i;
                        state.EditingIkPole = true;
                        state.GizmoTool = GizmoToolMode.Translate;
                    }
                    if (isSel && state.EditingIkPole) ImGui.PopStyleColor();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("X"))
                {
                    state.IkPins.RemoveAt(i);
                    if (state.SelectedIkPinIndex == i) state.SelectedIkPinIndex = -1;
                    else if (state.SelectedIkPinIndex > i) state.SelectedIkPinIndex--;
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }

            ImGui.Spacing();
            if (ImGui.Button("Bake Active IK -> FK Keys"))
                state.BakeActiveIkPinsToFk();
            ImGui.SameLine();
            if (ImGui.Button("Clear All Pins"))
            {
                state.IkPins.Clear();
                state.SelectedIkPinIndex = -1;
                state.EvaluateCurrentPose();
            }
        }
        else
        {
            ImGui.TextDisabled("Tip: Click a hand or foot bone, then add a 2-Bone IK Pin.");
        }
    }

    private static void DrawPoseMirrorSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Pose Utilities & Mirroring", ImGuiTreeNodeFlags.DefaultOpen)) return;

        if (ImGui.Button("Mirror L -> R")) state.ApplyPoseMirror(MirrorDirection.LeftToRight);
        ImGui.SameLine();
        if (ImGui.Button("Mirror R -> L")) state.ApplyPoseMirror(MirrorDirection.RightToLeft);
        ImGui.SameLine();
        if (ImGui.Button("Flip L <-> R")) state.ApplyPoseMirror(MirrorDirection.FlipBothSides);

        if (ImGui.Button("Copy Pose")) state.CopyCurrentPose();
        ImGui.SameLine();
        ImGui.BeginDisabled(state.CopiedPose == null);
        if (ImGui.Button("Paste Pose")) state.PasteCopiedPose(1.0f);
        ImGui.EndDisabled();

        if (ImGui.Button("Key All Bones")) state.KeyAllBones();
        ImGui.SameLine();
        if (ImGui.Button("Reset Bind Pose")) state.ResetAllBonesToBind();
    }

    private void DrawPoseLibrarySection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Pose Library", ImGuiTreeNodeFlags.DefaultOpen)) return;

        ImGui.SetNextItemWidth(150f);
        ImGui.InputTextWithHint("##PoseName", "Pose name...", ref _newPoseName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Save Pose"))
        {
            state.SavePoseToLibrary(_newPoseName);
            _newPoseName = string.Empty;
        }

        ImGui.SetNextItemWidth(150f);
        ImGui.SliderFloat("Blend", ref _poseBlendWeight, 0.05f, 1.0f, "%.0f%%");

        if (state.PoseLibrary.Count == 0)
        {
            ImGui.TextDisabled("Save poses here to blend/reuse across frames.");
        }
        else
        {
            for (int i = 0; i < state.PoseLibrary.Count; i++)
            {
                var snap = state.PoseLibrary[i];
                ImGui.PushID(i);
                if (ImGui.Button($"Apply##ap_{i}"))
                    state.ApplyLibraryPose(snap, _poseBlendWeight);
                ImGui.SameLine();
                ImGui.TextUnformatted(snap.Name);
                ImGui.SameLine();
                if (ImGui.SmallButton("X"))
                {
                    state.PoseLibrary.RemoveAt(i);
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }
        }
    }
}
