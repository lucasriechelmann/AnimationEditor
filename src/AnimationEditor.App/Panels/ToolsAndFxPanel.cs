using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Studio panel housing Motion Polish (Simplify Keys, Make Loopable), Root Motion & Foot-Slide Fixer,
/// Stylized Mannequin & Proxy Weapons, 3D Hitboxes, and Custom Unity Gameplay Float Curves.
/// </summary>
public sealed class ToolsAndFxPanel
{
    private float _simplifyTolerance = 0.006f;
    private int _loopBlendFrames = 8;
    private bool _loopPreserveRootXZ = true;

    private float _footFloorHeight = 0.12f;
    private float _footSlideSpeed = 0.25f;

    private int _propKindIdx = 1; // TwoHandSword
    private string _newFloatCurveName = "AttackWindow";
    private float _newFloatKeyVal = 1.0f;

    public void Draw(EditorState state)
    {
        if (ImGui.Begin("Tools & FX"))
        {
            DrawPolishSection(state);
            ImGui.Separator();
            DrawRootMotionAndFootSlideSection(state);
            ImGui.Separator();
            DrawProxyPropsSection(state);
            ImGui.Separator();
            DrawHitboxesSection(state);
            ImGui.Separator();
            DrawFloatCurvesSection(state);
        }
        ImGui.End();
    }

    private void DrawPolishSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Motion Polish & Retiming", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var clip = state.ActiveClip;
        ImGui.BeginDisabled(clip == null);

        // Keyframe Simplifier
        ImGui.SetNextItemWidth(130f);
        ImGui.SliderFloat("Simplify Tol", ref _simplifyTolerance, 0.001f, 0.05f, "%.4f");
        ImGui.SameLine();
        if (ImGui.Button("Simplify Keys") && clip != null)
        {
            int before = 0, after = 0;
            state.History.RecordClipEdit(clip, "Simplify Baked Keyframes", () =>
            {
                (before, after) = CurveSimplifier.SimplifyClip(clip, _simplifyTolerance, _simplifyTolerance * 0.8f, _simplifyTolerance);
            });
            state.EvaluateCurrentPose();
            state.StatusMessage = $"Simplified clip: {before} -> {after} keys ({(before > 0 ? (100f * (before - after) / before) : 0f):F0}% reduced).";
        }

        // Seamless Loop Maker
        ImGui.SetNextItemWidth(130f);
        ImGui.SliderInt("Loop Blend (f)", ref _loopBlendFrames, 2, 30);
        ImGui.Checkbox("Preserve Root Forward XZ on Loop", ref _loopPreserveRootXZ);
        if (ImGui.Button("Make Clip Seamlessly Loopable") && clip != null)
        {
            string? rootPath = (state.ActiveRig != null && state.ActiveRig.RootMotionBoneIndex >= 0)
                ? state.ActiveRig.Bones[state.ActiveRig.RootMotionBoneIndex].Path
                : null;
            state.History.RecordClipEdit(clip, "Make Clip Loopable", () =>
            {
                LoopMaker.MakeClipLoopable(clip, _loopBlendFrames, _loopPreserveRootXZ, rootPath);
            });
            state.EvaluateCurrentPose();
            state.StatusMessage = $"Blended last {_loopBlendFrames} frames into Frame 0 for seamless looping.";
        }

        ImGui.EndDisabled();
    }

    private void DrawRootMotionAndFootSlideSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Root Motion & Foot Sliding", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var rig = state.ActiveRig;
        var clip = state.ActiveClip;

        bool showPath = state.RenderOptions.ShowRootMotionPath;
        if (ImGui.Checkbox("Show Root Motion Floor Path", ref showPath))
            state.RenderOptions.ShowRootMotionPath = showPath;

        bool showTrail = state.RenderOptions.ShowMotionTrail;
        if (ImGui.Checkbox("Show Selected Bone 3D Motion Trail", ref showTrail))
            state.RenderOptions.ShowMotionTrail = showTrail;

        ImGui.BeginDisabled(rig == null || clip == null);
        if (ImGui.Button("Bake In-Place (Zero XZ)") && rig != null && clip != null)
        {
            state.History.RecordClipEdit(clip, "Bake Root Motion In-Place", () =>
            {
                MotionAnalysisTools.BakeClipInPlace(rig, clip, lockXZ: true, lockY: false);
            });
            state.EvaluateCurrentPose();
            state.StatusMessage = "Baked clip root motion to in-place XZ.";
        }
        ImGui.SameLine();
        if (ImGui.Button("Pelvis XZ -> Root") && rig != null && clip != null)
        {
            int pelvis = rig.ResolveBoneIndex("humanoid_ Pelvis");
            if (pelvis < 0) pelvis = rig.ResolveBoneIndex("Pelvis");
            if (pelvis < 0) pelvis = rig.ResolveBoneIndex("Hips");
            int root = rig.ResolveBoneIndex("root");
            if (root < 0) root = rig.RootMotionBoneIndex;

            if (pelvis >= 0 && root >= 0 && pelvis != root)
            {
                state.History.RecordClipEdit(clip, "Transfer Pelvis XZ to Root", () =>
                {
                    MotionAnalysisTools.TransferPelvisMotionToRoot(rig, clip, pelvis, root);
                });
                state.EvaluateCurrentPose();
                state.StatusMessage = $"Transferred XZ motion from '{rig.Bones[pelvis].Name}' -> '{rig.Bones[root].Name}'.";
            }
            else
            {
                state.StatusMessage = "Need distinct Root and Pelvis/Hips bones for transfer.";
            }
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Foot-Slide Detector:");
        ImGui.SetNextItemWidth(115f);
        ImGui.SliderFloat("Floor Y (m)", ref _footFloorHeight, 0.02f, 0.35f, "%.2f");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(115f);
        ImGui.SliderFloat("Slide m/s", ref _footSlideSpeed, 0.05f, 1.5f, "%.2f");

        if (ImGui.Button("Analyze Selected Foot") && rig != null && clip != null)
        {
            int footIdx = state.SelectedBoneIndex;
            if (footIdx < 0) footIdx = rig.ResolveBoneIndex("humanoid_ L Foot");
            if (footIdx < 0) footIdx = rig.ResolveBoneIndex("LeftFoot");
            if (footIdx >= 0)
            {
                state.AnalyzedFootBoneIndex = footIdx;
                state.LastFootSlideAnalysis.Clear();
                state.LastFootSlideAnalysis.AddRange(
                    MotionAnalysisTools.AnalyzeFootSliding(rig, clip, footIdx, state.EvaluationOptions, _footFloorHeight, _footSlideSpeed));
                int slidingCount = state.LastFootSlideAnalysis.Count(f => f.IsSliding);
                state.StatusMessage = $"Foot '{rig.Bones[footIdx].Name}': {slidingCount} sliding frames detected.";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Lock Sliding via IK") && rig != null && clip != null && state.AnalyzedFootBoneIndex >= 0)
        {
            int fixedCount = 0;
            state.History.RecordClipEdit(clip, "Lock Sliding Foot via IK", () =>
            {
                fixedCount = MotionAnalysisTools.LockPlantedFootSegments(rig, clip, state.AnalyzedFootBoneIndex, state.EvaluationOptions, _footFloorHeight, _footSlideSpeed);
            });
            state.LastFootSlideAnalysis.Clear();
            state.LastFootSlideAnalysis.AddRange(
                MotionAnalysisTools.AnalyzeFootSliding(rig, clip, state.AnalyzedFootBoneIndex, state.EvaluationOptions, _footFloorHeight, _footSlideSpeed));
            state.EvaluateCurrentPose();
            state.StatusMessage = $"Locked {fixedCount} sliding foot frames via 2-Bone IK.";
        }

        if (state.LastFootSlideAnalysis.Count > 0)
        {
            int sliding = state.LastFootSlideAnalysis.Count(f => f.IsSliding);
            ImGui.TextColored(sliding > 0 ? new Vector4(1f, 0.45f, 0.35f, 1f) : new Vector4(0.35f, 0.9f, 0.5f, 1f),
                $"Detected {sliding} sliding frames (red rings in viewport).");
        }
        ImGui.EndDisabled();
    }

    private void DrawProxyPropsSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Mannequin Proxy & Weapon Props")) return;

        bool body = state.RenderOptions.ShowMannequinProxy;
        if (ImGui.Checkbox("Show Stylized Mannequin Body (Skeleton-Only Rigs)", ref body))
            state.RenderOptions.ShowMannequinProxy = body;

        var rig = state.ActiveRig;
        ImGui.SetNextItemWidth(130f);
        ImGui.Combo("##PropKind", ref _propKindIdx, "Sword\0Two-Hand Sword\0Shield\0Staff\0Box\0");
        ImGui.SameLine();
        if (ImGui.Button("+ Attach to Bone") && rig != null)
        {
            int bi = state.SelectedBoneIndex;
            if (bi < 0) bi = rig.ResolveBoneIndex("humanoid_ R Hand");
            if (bi < 0) bi = rig.ResolveBoneIndex("RightHand");
            if (bi >= 0)
            {
                var kind = (ProxyPropKind)_propKindIdx;
                state.AttachedProps.Add(new PropAttachment
                {
                    Name = $"{kind} ({rig.Bones[bi].Name})",
                    BonePath = rig.Bones[bi].Path,
                    Kind = kind,
                    LocalEulerDegrees = new Vector3(90f, 0f, 0f)
                });
                state.StatusMessage = $"Attached {kind} to '{rig.Bones[bi].Name}'.";
            }
        }

        for (int i = 0; i < state.AttachedProps.Count; i++)
        {
            var p = state.AttachedProps[i];
            ImGui.PushID($"prop_{i}");
            bool vis = p.Visible;
            if (ImGui.Checkbox("##vis", ref vis)) p.Visible = vis;
            ImGui.SameLine();
            ImGui.TextUnformatted(p.Name);
            ImGui.SameLine();
            if (ImGui.SmallButton("X")) { state.AttachedProps.RemoveAt(i); ImGui.PopID(); break; }

            var off = p.LocalOffset;
            if (ImGui.DragFloat3("Offset", ref off, 0.01f)) p.LocalOffset = off;
            var rot = p.LocalEulerDegrees;
            if (ImGui.DragFloat3("Rot (deg)", ref rot, 1f)) p.LocalEulerDegrees = rot;
            float sc = p.Scale;
            if (ImGui.DragFloat("Scale", ref sc, 0.02f, 0.1f, 5f)) p.Scale = sc;
            ImGui.PopID();
        }
    }

    private static void DrawHitboxesSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("3D Hitboxes & Active Windows")) return;

        var rig = state.ActiveRig;
        var clip = state.ActiveClip;
        bool showHb = state.RenderOptions.ShowHitboxes;
        if (ImGui.Checkbox("Show 3D Hitboxes", ref showHb)) state.RenderOptions.ShowHitboxes = showHb;

        if (rig == null || clip == null) return;

        if (ImGui.Button("+ Add Hitbox on Selected Bone"))
        {
            int bi = state.SelectedBoneIndex >= 0 ? state.SelectedBoneIndex : Math.Max(0, rig.ResolveBoneIndex("humanoid_ R Hand"));
            var bone = rig.Bones[bi];
            state.History.RecordClipEdit(clip, "Add Hitbox", () =>
            {
                clip.Hitboxes.Add(new HitboxVolume
                {
                    Name = $"Hitbox_{clip.Hitboxes.Count + 1}",
                    BonePath = bone.Path,
                    StartTime = Math.Clamp(state.CurrentTime, 0f, clip.Duration),
                    EndTime = Math.Clamp(state.CurrentTime + 0.35f, 0f, clip.Duration)
                });
            });
        }

        for (int i = 0; i < clip.Hitboxes.Count; i++)
        {
            var hb = clip.Hitboxes[i];
            ImGui.PushID($"hb_{i}");
            bool active = hb.IsActiveAt(state.CurrentTime);
            ImGui.TextColored(active ? new Vector4(1f, 0.32f, 0.32f, 1f) : new Vector4(0.65f, 0.7f, 0.78f, 1f),
                $"{hb.Name} [{hb.StartTime:F2}s - {hb.EndTime:F2}s] {(active ? "(ACTIVE)" : "")}");
            ImGui.SameLine();
            if (ImGui.SmallButton("X")) { clip.Hitboxes.RemoveAt(i); ImGui.PopID(); break; }

            float st = hb.StartTime, et = hb.EndTime;
            ImGui.SetNextItemWidth(85f);
            if (ImGui.DragFloat("Start", ref st, 0.01f, 0f, clip.Duration, "%.2fs")) hb.StartTime = st;
            ImGui.SameLine();
            ImGui.SetNextItemWidth(85f);
            if (ImGui.DragFloat("End", ref et, 0.01f, 0f, clip.Duration, "%.2fs")) hb.EndTime = et;

            var sz = hb.Size;
            if (ImGui.DragFloat3("Size", ref sz, 0.01f, 0.02f, 3f)) hb.Size = sz;
            var off = hb.LocalOffset;
            if (ImGui.DragFloat3("Offset", ref off, 0.01f)) hb.LocalOffset = off;
            bool hurt = hb.IsHurtbox;
            if (ImGui.Checkbox("Hurtbox (Green)", ref hurt)) hb.IsHurtbox = hurt;
            ImGui.PopID();
        }
    }

    private void DrawFloatCurvesSection(EditorState state)
    {
        if (!ImGui.CollapsingHeader("Unity Gameplay Float Curves (m_FloatCurves)")) return;

        var clip = state.ActiveClip;
        if (clip == null) return;

        ImGui.SetNextItemWidth(135f);
        ImGui.InputTextWithHint("##FcName", "Curve name...", ref _newFloatCurveName, 64);
        ImGui.SameLine();
        if (ImGui.Button("+ Add Curve"))
        {
            string name = string.IsNullOrWhiteSpace(_newFloatCurveName) ? $"CustomCurve_{clip.FloatCurves.Count + 1}" : _newFloatCurveName.Trim();
            state.History.RecordClipEdit(clip, $"Add Float Curve {name}", () =>
            {
                var fc = new CustomFloatCurve { Name = name };
                fc.Curve.AddKey(0f, 0f, TangentMode.Auto);
                fc.Curve.AddKey(clip.Duration, 0f, TangentMode.Auto);
                clip.FloatCurves.Add(fc);
            });
        }

        for (int i = 0; i < clip.FloatCurves.Count; i++)
        {
            var fc = clip.FloatCurves[i];
            ImGui.PushID($"fc_{i}");
            float curVal = fc.Curve.Evaluate(state.CurrentTime);
            ImGui.TextUnformatted($"{fc.Name}: {curVal:F2} ({fc.Curve.Count} keys)");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(65f);
            ImGui.DragFloat("##val", ref _newFloatKeyVal, 0.05f);
            ImGui.SameLine();
            if (ImGui.SmallButton($"Key @ {state.CurrentTime:F2}s"))
            {
                float t = state.SnapTimeIfEnabled(state.CurrentTime);
                float v = _newFloatKeyVal;
                state.History.RecordClipEdit(clip, $"Key {fc.Name}", () =>
                {
                    fc.Curve.AddKey(t, v, TangentMode.Auto);
                    fc.Curve.RecomputeTangents();
                });
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("X")) { clip.FloatCurves.RemoveAt(i); ImGui.PopID(); break; }
            ImGui.PopID();
        }
    }
}
