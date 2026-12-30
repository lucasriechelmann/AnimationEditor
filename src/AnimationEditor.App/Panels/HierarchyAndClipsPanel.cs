using System.Numerics;
using AnimationEditor.Core.Model;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Displays loaded Animation Clips for one-click switching plus a searchable Bone Hierarchy tree.
/// </summary>
public sealed class HierarchyAndClipsPanel
{
    private string _searchBuf = string.Empty;

    public void Draw(EditorState state, Action onAppendClipClicked)
    {
        if (ImGui.Begin("Clips & Hierarchy"))
        {
            DrawClipsSection(state, onAppendClipClicked);
            ImGui.Separator();
            DrawBoneHierarchySection(state);
        }
        ImGui.End();
    }

    private static void DrawClipsSection(EditorState state, Action onAppendClipClicked)
    {
        ImGui.TextUnformatted($"Animation Clips ({state.Clips.Count})");
        if (ImGui.SmallButton("+ New"))
            state.CreateNewClip();
        ImGui.SameLine();
        if (ImGui.SmallButton("Dup") && state.ActiveClip != null)
            state.DuplicateActiveClip();
        ImGui.SameLine();
        if (ImGui.SmallButton("+ Append"))
            onAppendClipClicked();

        float listHeight = Math.Clamp(state.Clips.Count * 24f + 16f, 64f, 180f);
        if (ImGui.BeginChild("##ClipsList", new Vector2(0, listHeight), ImGuiChildFlags.Borders))
        {
            if (state.Clips.Count == 0)
            {
                ImGui.TextDisabled("No clips loaded. Drop an FBX/GLB file here.");
            }
            else
            {
                for (int i = 0; i < state.Clips.Count; i++)
                {
                    var clip = state.Clips[i];
                    bool selected = i == state.ActiveClipIndex;
                    string label = $"{clip.Name}  ({clip.Duration:F2}s @ {clip.SampleRate:F0}fps)##clip_{i}";
                    if (ImGui.Selectable(label, selected))
                    {
                        state.SelectClip(i);
                    }
                }
            }
        }
        ImGui.EndChild();
    }

    private void DrawBoneHierarchySection(EditorState state)
    {
        var rig = state.ActiveRig;
        ImGui.TextUnformatted(rig != null ? $"Skeleton ({rig.Bones.Count} bones)" : "Skeleton (None)");

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##BoneSearch", "Filter bones...", ref _searchBuf, 128);
        state.BoneSearchFilter = _searchBuf;

        if (ImGui.BeginChild("##BoneTree", Vector2.Zero, ImGuiChildFlags.Borders))
        {
            if (rig == null || rig.Bones.Count == 0)
            {
                ImGui.TextDisabled("No skeleton loaded.");
            }
            else if (!string.IsNullOrWhiteSpace(_searchBuf))
            {
                // Flat filtered list
                for (int i = 0; i < rig.Bones.Count; i++)
                {
                    var b = rig.Bones[i];
                    if (!b.Name.Contains(_searchBuf, StringComparison.OrdinalIgnoreCase)) continue;
                    bool sel = i == state.SelectedBoneIndex;
                    if (ImGui.Selectable($"{b.Name}##flat_{i}", sel))
                        state.SelectedBoneIndex = i;
                }
            }
            else
            {
                // Recursive hierarchy from root nodes
                for (int i = 0; i < rig.Bones.Count; i++)
                {
                    if (rig.Bones[i].ParentIndex < 0)
                        DrawBoneNodeRecursive(state, rig, i);
                }
            }
        }
        ImGui.EndChild();
    }

    private static void DrawBoneNodeRecursive(EditorState state, Rig rig, int boneIdx)
    {
        var bone = rig.Bones[boneIdx];
        bool isSelected = state.SelectedBoneIndex == boneIdx;
        bool isLeaf = bone.Children.Count == 0;
        bool hasTrack = state.ActiveClip?.FindTrack(bone.Path) != null;

        ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (isLeaf) flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
        if (isSelected) flags |= ImGuiTreeNodeFlags.Selected;
        if (boneIdx < 4) flags |= ImGuiTreeNodeFlags.DefaultOpen;

        if (boneIdx == rig.RootMotionBoneIndex)
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.42f, 0.86f, 1.0f, 1.0f));
        else if (!hasTrack && state.ActiveClip != null)
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.62f, 0.65f, 0.72f, 1.0f));
        else
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.92f, 0.94f, 0.98f, 1.0f));

        string suffix = boneIdx == rig.RootMotionBoneIndex ? " [Root]" : "";
        bool open = ImGui.TreeNodeEx($"{bone.Name}{suffix}##bone_{boneIdx}", flags);
        ImGui.PopStyleColor();

        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
        {
            state.SelectedBoneIndex = boneIdx;
        }

        if (open && !isLeaf)
        {
            foreach (int childIdx in bone.Children)
                DrawBoneNodeRecursive(state, rig, childIdx);
            ImGui.TreePop();
        }
    }
}
