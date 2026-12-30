using System.Numerics;
using AnimationEditor.Core.Math;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Displays selected bone transforms, clip properties, onion-skin settings, and rig diagnostics.
/// </summary>
public sealed class InspectorPanel
{
    public void Draw(EditorState state)
    {
        if (ImGui.Begin("Inspector"))
        {
            DrawSelectedBoneSection(state);
            ImGui.Separator();
            DrawActiveClipSection(state);
            ImGui.Separator();
            DrawOnionSkinSettings(state);
            ImGui.Separator();
            DrawRigInfoSection(state);
        }
        ImGui.End();
    }

    private static void DrawSelectedBoneSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Selected Bone", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var rig = state.ActiveRig;
        var pose = state.CurrentPose;
        if (rig == null || pose == null || state.SelectedBoneIndex < 0 || state.SelectedBoneIndex >= rig.Bones.Count)
        {
            ImGui.TextDisabled("Click a bone in the Viewport or Hierarchy.");
            return;
        }

        int idx = state.SelectedBoneIndex;
        var bone = rig.Bones[idx];

        ImGui.TextUnformatted($"Name: {bone.Name}");
        ImGui.TextDisabled($"Path: {bone.Path}");
        ImGui.TextDisabled($"Parent: {(bone.ParentIndex >= 0 ? rig.Bones[bone.ParentIndex].Name : "(Root)")}");

        var localPos = pose.LocalPositions[idx];
        var localEuler = CoordinateSpace.QuaternionToEulerDegrees(pose.LocalRotations[idx]);
        var localScale = pose.LocalScales[idx];
        var worldPos = pose.WorldMatrices[idx].Translation;

        ImGui.Spacing();
        bool edited = false;
        if (ImGui.DragFloat3("Local Pos", ref localPos, 0.005f)) edited = true;
        if (ImGui.IsItemActivated() && state.AutoKeyEnabled && state.ActiveClip != null)
            state.History.BeginClipTransaction(state.ActiveClip, $"Edit {bone.Name} Pos");
        if (ImGui.IsItemDeactivatedAfterEdit() && state.History.HasOpenTransaction)
            state.History.CommitClipTransaction();

        if (ImGui.DragFloat3("Local Rot (deg)", ref localEuler, 0.5f)) edited = true;
        if (ImGui.IsItemActivated() && state.AutoKeyEnabled && state.ActiveClip != null)
            state.History.BeginClipTransaction(state.ActiveClip, $"Edit {bone.Name} Rot");
        if (ImGui.IsItemDeactivatedAfterEdit() && state.History.HasOpenTransaction)
            state.History.CommitClipTransaction();

        if (ImGui.DragFloat3("Local Scale", ref localScale, 0.01f)) edited = true;
        if (ImGui.IsItemActivated() && state.AutoKeyEnabled && state.ActiveClip != null)
            state.History.BeginClipTransaction(state.ActiveClip, $"Edit {bone.Name} Scale");
        if (ImGui.IsItemDeactivatedAfterEdit() && state.History.HasOpenTransaction)
            state.History.CommitClipTransaction();

        if (edited)
        {
            var q = CoordinateSpace.EulerDegreesToQuaternion(localEuler);
            state.SetBoneLocalTransformLive(idx, localPos, q, localScale);
        }

        ImGui.BeginDisabled();
        ImGui.DragFloat3("World Pos", ref worldPos, 0.01f);
        ImGui.EndDisabled();

        if (ImGui.Button("Key Bone (K)"))
            state.KeySelectedBone();
        ImGui.SameLine();
        if (ImGui.Button("Reset Bone to Bind"))
        {
            state.SetBoneLocalTransformLive(idx, bone.LocalBindPosition, bone.LocalBindRotation, bone.LocalBindScale);
        }

        if (idx != rig.RootMotionBoneIndex)
        {
            if (ImGui.Button("Use as Root Motion Bone"))
            {
                rig.RootMotionBoneIndex = idx;
                state.EvaluateCurrentPose();
            }
        }
        else
        {
            ImGui.TextColored(new Vector4(0.4f, 0.85f, 1f, 1f), "Active Root Motion Bone");
        }
    }

    private static void DrawActiveClipSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Active Clip", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var clip = state.ActiveClip;
        if (clip == null)
        {
            ImGui.TextDisabled("No active animation clip.");
            return;
        }

        string name = clip.Name;
        if (ImGui.InputText("Clip Name", ref name, 128)) clip.Name = name;

        float fps = clip.SampleRate;
        if (ImGui.DragFloat("Sample Rate (FPS)", ref fps, 1f, 1f, 240f, "%.1f"))
            clip.SampleRate = Math.Clamp(fps, 1f, 240f);

        bool loop = clip.Loop;
        if (ImGui.Checkbox("Clip Loop Flag", ref loop)) clip.Loop = loop;

        int matched = state.CountMatchedTracks(clip);
        ImGui.TextUnformatted($"Duration: {clip.Duration:F3} s  ({(int)MathF.Round(clip.Duration * clip.SampleRate)} frames)");
        ImGui.TextUnformatted($"Tracks: {clip.Tracks.Count} ({matched} matched to rig)");
    }

    private static void DrawOnionSkinSettings(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Onion Skinning / Ghosting", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var opts = state.RenderOptions;
        bool enabled = opts.OnionSkinEnabled;
        if (ImGui.Checkbox("Enable Ghosting", ref enabled)) opts.OnionSkinEnabled = enabled;

        int prev = opts.OnionSkinPrevCount;
        if (ImGui.SliderInt("Prev Ghosts (Cyan)", ref prev, 0, 5)) opts.OnionSkinPrevCount = prev;

        int next = opts.OnionSkinNextCount;
        if (ImGui.SliderInt("Next Ghosts (Amber)", ref next, 0, 5)) opts.OnionSkinNextCount = next;

        int step = opts.OnionSkinFrameStep;
        if (ImGui.SliderInt("Frame Step", ref step, 1, 15)) opts.OnionSkinFrameStep = step;
    }

    private static void DrawRigInfoSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Rig Diagnostics")) return;
        var rig = state.ActiveRig;
        if (rig == null)
        {
            ImGui.TextDisabled("No rig loaded.");
            return;
        }

        ImGui.TextUnformatted($"Rig: {rig.Name}");
        ImGui.TextUnformatted($"Bones: {rig.Bones.Count}   Meshes: {rig.Meshes.Count}");
        var size = rig.BoundsMax - rig.BoundsMin;
        ImGui.TextUnformatted($"Bounds Size: {size.X:F2} x {size.Y:F2} x {size.Z:F2} m");
        if (!string.IsNullOrEmpty(rig.SourcePath))
            ImGui.TextWrapped($"Source: {rig.SourcePath}");

        foreach (var w in state.RecentWarnings)
        {
            ImGui.TextColored(new Vector4(1.0f, 0.78f, 0.35f, 1.0f), w);
        }
    }
}
