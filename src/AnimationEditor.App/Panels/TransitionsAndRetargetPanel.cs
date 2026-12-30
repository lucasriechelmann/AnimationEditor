using System.Numerics;
using AnimationEditor.App.Platform;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Retargeting;
using AnimationEditor.IO;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Studio panel for Multi-Clip Crossfade Transition Previewing (Unity Animator transition testing)
/// and Cross-Skeleton Animation Retargeting (Mixamo / Unity / 3ds Max Biped / UE5 / Blender).
/// </summary>
public sealed class TransitionsAndRetargetPanel
{
    private readonly AssetImportService _importer = new();
    private int _addClipIdx;
    private float _addFadeDur = 0.25f;

    private Rig? _retargetSourceRig;
    private List<AnimationClip> _retargetSourceClips = new();
    private int _retargetSourceClipIdx;
    private Dictionary<int, int> _boneMap = new();

    private const string SourceFileFilter = "3D Animation Files (*.fbx;*.glb;*.gltf)\0*.fbx;*.glb;*.gltf\0All Files (*.*)\0*.*\0\0";

    public void Draw(EditorState state)
    {
        if (ImGui.Begin("Transitions & Retarget"))
        {
            DrawTransitionSequencer(state);
            ImGui.Separator();
            DrawSkeletonRetargeter(state);
        }
        ImGui.End();
    }

    private void DrawTransitionSequencer(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Clip Crossfade Previewer", ImGuiTreeNodeFlags.DefaultOpen)) return;

        if (state.Clips.Count < 2)
        {
            ImGui.TextDisabled("Load at least 2 clips to preview crossfade transitions.");
            return;
        }

        _addClipIdx = Math.Clamp(_addClipIdx, 0, state.Clips.Count - 1);
        string[] clipNames = state.Clips.Select(c => c.Name).ToArray();
        ImGui.SetNextItemWidth(160f);
        ImGui.Combo("Clip", ref _addClipIdx, clipNames, clipNames.Length);
        ImGui.SetNextItemWidth(100f);
        ImGui.DragFloat("Fade (s)", ref _addFadeDur, 0.02f, 0.05f, 1.0f, "%.2f");
        ImGui.SameLine();
        if (ImGui.Button("+ Add to Queue"))
        {
            state.TransitionQueue.Add(new TransitionSegment
            {
                ClipIndex = _addClipIdx,
                CrossfadeDuration = _addFadeDur
            });
        }

        if (ImGui.Button("Auto-Queue All Loaded Clips"))
        {
            state.TransitionQueue.Clear();
            for (int i = 0; i < state.Clips.Count; i++)
                state.TransitionQueue.Add(new TransitionSegment { ClipIndex = i, CrossfadeDuration = 0.25f });
        }

        if (state.TransitionQueue.Count > 0)
        {
            ImGui.Spacing();
            for (int i = 0; i < state.TransitionQueue.Count; i++)
            {
                var seg = state.TransitionQueue[i];
                string name = (seg.ClipIndex >= 0 && seg.ClipIndex < state.Clips.Count) ? state.Clips[seg.ClipIndex].Name : "(Missing)";
                bool playingNow = state.IsPlayingTransitionSequence && state.TransitionCurrentSegment == i;

                ImGui.PushID($"tseg_{i}");
                if (playingNow) ImGui.TextColored(new Vector4(0.35f, 0.92f, 0.55f, 1f), $"> {i + 1}. {name}");
                else ImGui.TextUnformatted($"  {i + 1}. {name}");

                ImGui.SameLine();
                float fd = seg.CrossfadeDuration;
                ImGui.SetNextItemWidth(65f);
                if (ImGui.DragFloat("##fd", ref fd, 0.02f, 0.05f, 1.0f, "%.2fs")) seg.CrossfadeDuration = fd;
                ImGui.SameLine();
                if (ImGui.SmallButton("X"))
                {
                    state.TransitionQueue.RemoveAt(i);
                    if (state.TransitionQueue.Count < 2) state.IsPlayingTransitionSequence = false;
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }

            ImGui.Spacing();
            ImGui.BeginDisabled(state.TransitionQueue.Count < 2);
            if (state.IsPlayingTransitionSequence) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.56f, 0.34f, 1f));
            if (ImGui.Button(state.IsPlayingTransitionSequence ? "Stop Sequence" : "Play Crossfade Sequence"))
            {
                state.IsPlayingTransitionSequence = !state.IsPlayingTransitionSequence;
                if (state.IsPlayingTransitionSequence)
                {
                    state.TransitionCurrentSegment = 0;
                    state.TransitionSegmentTime = 0f;
                    state.IsPlaying = true;
                }
            }
            if (state.IsPlayingTransitionSequence) ImGui.PopStyleColor();
            ImGui.EndDisabled();

            ImGui.SameLine();
            if (ImGui.Button("Clear Queue"))
            {
                state.IsPlayingTransitionSequence = false;
                state.TransitionQueue.Clear();
            }
        }
    }

    private void DrawSkeletonRetargeter(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Cross-Skeleton Retargeter", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var targetRig = state.ActiveRig;
        if (targetRig == null)
        {
            ImGui.TextDisabled("Load a target character rig first.");
            return;
        }

        if (ImGui.Button("Load Source Rig + Clip (.fbx / .glb)..."))
        {
            string? path = NativeFileDialog.OpenFile("Select Source Rig + Animation to Retarget", SourceFileFilter);
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    var res = _importer.Import(path);
                    if (res.Rig != null && res.Clips.Count > 0)
                    {
                        _retargetSourceRig = res.Rig;
                        _retargetSourceClips = res.Clips;
                        _retargetSourceClipIdx = 0;
                        _boneMap = SkeletonRetargeter.AutoBuildBoneMap(_retargetSourceRig, targetRig);
                        state.StatusMessage = $"Retarget source loaded: '{_retargetSourceRig.Name}' ({_boneMap.Count} bones auto-mapped).";
                    }
                    else
                    {
                        state.StatusMessage = "Source file must contain both a skeleton and an animation clip.";
                    }
                }
                catch (Exception ex)
                {
                    state.StatusMessage = $"Retarget load error: {ex.Message}";
                }
            }
        }

        if (_retargetSourceRig == null || _retargetSourceClips.Count == 0)
        {
            ImGui.TextDisabled("Transfer clips between different rigs (Mixamo, Unity, UE5, Biped).");
            return;
        }

        ImGui.TextUnformatted($"Source: {_retargetSourceRig.Name} ({_retargetSourceRig.Bones.Count} bones)");
        ImGui.TextColored(new Vector4(0.42f, 0.86f, 1f, 1f), $"Mapped Bones: {_boneMap.Count} / {targetRig.Bones.Count}");

        string[] srcNames = _retargetSourceClips.Select(c => c.Name).ToArray();
        ImGui.SetNextItemWidth(180f);
        ImGui.Combo("Source Clip", ref _retargetSourceClipIdx, srcNames, srcNames.Length);

        if (ImGui.Button("Retarget onto Active Rig"))
        {
            var srcClip = _retargetSourceClips[Math.Clamp(_retargetSourceClipIdx, 0, _retargetSourceClips.Count - 1)];
            var retargeted = SkeletonRetargeter.RetargetClip(_retargetSourceRig, srcClip, targetRig, _boneMap);
            state.Clips.Add(retargeted);
            state.SelectClip(state.Clips.Count - 1);
            state.StatusMessage = $"Retargeted '{srcClip.Name}' -> '{retargeted.Name}' ({_boneMap.Count} bones).";
        }
        ImGui.SameLine();
        if (ImGui.Button("Re-Auto-Map"))
        {
            _boneMap = SkeletonRetargeter.AutoBuildBoneMap(_retargetSourceRig, targetRig);
        }
    }
}
