using System.Numerics;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Posing;
using AnimationEditor.Viewport;
using Hexa.NET.ImGui;
using Hexa.NET.ImGuizmo;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Interactive 3D viewport panel with Unity-style camera navigation, raycast bone picking,
/// ImGuizmo 3D bone & IK target manipulators (Q/W/E/R), and quick overlay HUD.
/// </summary>
public sealed class ViewportPanel
{
    private bool _isDraggingOrbit;
    private bool _isDraggingFreeLook;
    private bool _isDraggingPan;
    private Vector2 _lastMousePos;
    private bool _leftClickPending;
    private Vector2 _leftDownPos;
    private bool _wasGizmoUsing;

    public bool IsFocusedOrHovered { get; private set; }

    public unsafe void Draw(EditorState state, ViewportRenderer renderer, float dt)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.Begin("3D Viewport"))
        {
            var avail = ImGui.GetContentRegionAvail();
            int w = Math.Max(1, (int)avail.X);
            int h = Math.Max(1, (int)avail.Y);

            renderer.Resize(w, h);
            renderer.Render(
                state.ActiveRig,
                state.ActiveClip,
                state.CurrentPose,
                state.CurrentTime,
                state.EvaluationOptions,
                state.SelectedBoneIndex,
                state.RenderOptions,
                state.AttachedProps,
                state.LastFootSlideAnalysis);

            Vector2 imagePos = ImGui.GetCursorScreenPos();
            var texId = new ImTextureRef(null, new ImTextureID((nint)renderer.ColorTextureId));
            // Flip V (0,1 -> 1,0) because OpenGL framebuffer textures have bottom-left origin
            ImGui.Image(texId, new Vector2(w, h), new Vector2(0, 1), new Vector2(1, 0));

            bool hovered = ImGui.IsItemHovered();
            IsFocusedOrHovered = hovered || ImGui.IsWindowFocused();

            // Draw IK pin markers and ImGuizmo 3D manipulators on top of the viewport
            DrawIkOverlays(state, renderer, imagePos, w, h);
            DrawImGuizmo(state, renderer, imagePos, w, h);

            HandleUnityCameraAndPicking(state, renderer, imagePos, w, h, hovered, dt);
            DrawViewportOverlayHud(state, renderer, imagePos, w);
        }
        ImGui.End();
        ImGui.PopStyleVar();
    }

    private unsafe void DrawImGuizmo(EditorState state, ViewportRenderer renderer, Vector2 imagePos, int width, int height)
    {
        var rig = state.ActiveRig;
        var pose = state.CurrentPose;
        if (rig == null || pose == null || state.GizmoTool == GizmoToolMode.Select) return;

        float aspect = (float)width / Math.Max(1, height);
        Matrix4x4 view = renderer.Camera.GetViewMatrix();
        Matrix4x4 proj = renderer.Camera.GetProjectionMatrix(aspect);

        ImGuizmo.SetDrawlist();
        ImGuizmo.SetOrthographic(false);
        ImGuizmo.SetRect(imagePos.X, imagePos.Y, width, height);

        // Priority 1: Selected IK Pin target or pole vector
        if (state.SelectedIkPinIndex >= 0 && state.SelectedIkPinIndex < state.IkPins.Count)
        {
            var pin = state.IkPins[state.SelectedIkPinIndex];
            Vector3 worldPos = state.EditingIkPole ? pin.PolePosition : pin.TargetPosition;
            Matrix4x4 targetMat = Matrix4x4.CreateTranslation(worldPos);

            bool changed = ImGuizmo.Manipulate(
                ref view,
                ref proj,
                ImGuizmoOperation.Translate,
                ImGuizmoMode.World,
                ref targetMat);

            HandleGizmoUndoLifecycle(state, $"Drag IK {(state.EditingIkPole ? "Pole" : "Target")}");

            if (changed)
            {
                state.IsPlaying = false;
                if (state.EditingIkPole) pin.PolePosition = targetMat.Translation;
                else pin.TargetPosition = targetMat.Translation;
                state.SolveSingleIkPinLive(pin);
            }
            return;
        }

        // Priority 2: Selected FK Bone
        int boneIdx = state.SelectedBoneIndex;
        if (boneIdx < 0 || boneIdx >= rig.Bones.Count) return;

        ImGuizmoOperation op = state.GizmoTool switch
        {
            GizmoToolMode.Translate => ImGuizmoOperation.Translate,
            GizmoToolMode.Rotate => ImGuizmoOperation.Rotate,
            GizmoToolMode.Scale => ImGuizmoOperation.Scale,
            _ => ImGuizmoOperation.Rotate
        };
        ImGuizmoMode mode = state.GizmoSpace == GizmoCoordinateSpace.World ? ImGuizmoMode.World : ImGuizmoMode.Local;

        Matrix4x4 boneWorld = pose.WorldMatrices[boneIdx];
        bool boneChanged = ImGuizmo.Manipulate(ref view, ref proj, op, mode, ref boneWorld);

        HandleGizmoUndoLifecycle(state, $"Pose {rig.Bones[boneIdx].Name}");

        if (boneChanged)
        {
            state.IsPlaying = false;
            var bone = rig.Bones[boneIdx];
            Matrix4x4 newLocal = boneWorld;
            if (bone.ParentIndex >= 0 && Matrix4x4.Invert(pose.WorldMatrices[bone.ParentIndex], out var invParent))
            {
                newLocal = boneWorld * invParent;
            }

            if (Matrix4x4.Decompose(newLocal, out Vector3 scale, out Quaternion rot, out Vector3 pos))
            {
                // Preserve exact unmodified channels to prevent floating-point drift on Rotate/Translate
                if (state.GizmoTool == GizmoToolMode.Rotate)
                {
                    pos = pose.LocalPositions[boneIdx];
                    scale = pose.LocalScales[boneIdx];
                }
                else if (state.GizmoTool == GizmoToolMode.Translate)
                {
                    rot = pose.LocalRotations[boneIdx];
                    scale = pose.LocalScales[boneIdx];
                }
                else if (state.GizmoTool == GizmoToolMode.Scale)
                {
                    pos = pose.LocalPositions[boneIdx];
                    rot = pose.LocalRotations[boneIdx];
                }

                state.SetBoneLocalTransformLive(boneIdx, pos, rot, scale);

                // If active IK pins exist and user moved an ancestor (e.g. Hips/Pelvis), re-solve pinned limbs live!
                if (state.IkPins.Count > 0)
                {
                    foreach (var pin in state.IkPins)
                    {
                        if (pin.Enabled) state.SolveSingleIkPinLive(pin);
                    }
                }
            }
        }
    }

    private void HandleGizmoUndoLifecycle(EditorState state, string actionName)
    {
        bool isUsing = ImGuizmo.IsUsing();
        if (isUsing && !_wasGizmoUsing && state.AutoKeyEnabled && state.ActiveClip != null)
        {
            state.History.BeginClipTransaction(state.ActiveClip, actionName);
        }
        else if (!isUsing && _wasGizmoUsing && state.History.HasOpenTransaction)
        {
            state.History.CommitClipTransaction();
        }
        _wasGizmoUsing = isUsing;
    }

    private static void DrawIkOverlays(EditorState state, ViewportRenderer renderer, Vector2 imagePos, int width, int height)
    {
        if (state.IkPins.Count == 0 || state.ActiveRig == null || state.CurrentPose == null) return;

        float aspect = (float)width / Math.Max(1, height);
        Matrix4x4 viewProj = renderer.Camera.GetViewMatrix() * renderer.Camera.GetProjectionMatrix(aspect);
        var draw = ImGui.GetWindowDrawList();

        uint targetCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.22f, 0.95f, 0.85f, 1f));
        uint selectedCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.82f, 0.18f, 1f));
        uint poleCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.98f, 0.42f, 0.82f, 1f));

        for (int i = 0; i < state.IkPins.Count; i++)
        {
            var pin = state.IkPins[i];
            if (!pin.Enabled) continue;

            bool isSel = i == state.SelectedIkPinIndex;
            if (ProjectToScreen(pin.TargetPosition, viewProj, imagePos, width, height, out var tScreen))
            {
                uint c = (isSel && !state.EditingIkPole) ? selectedCol : targetCol;
                draw.AddCircle(tScreen, 9f, c, 16, 2.2f);
                draw.AddLine(tScreen - new Vector2(12, 0), tScreen + new Vector2(12, 0), c, 1.5f);
                draw.AddLine(tScreen - new Vector2(0, 12), tScreen + new Vector2(0, 12), c, 1.5f);
                draw.AddText(tScreen + new Vector2(11, -8), c, pin.Name);
            }

            if (pin.UsePoleTarget && ProjectToScreen(pin.PolePosition, viewProj, imagePos, width, height, out var pScreen))
            {
                uint c = (isSel && state.EditingIkPole) ? selectedCol : poleCol;
                draw.AddQuad(
                    pScreen + new Vector2(0, -7),
                    pScreen + new Vector2(7, 0),
                    pScreen + new Vector2(0, 7),
                    pScreen + new Vector2(-7, 0),
                    c, 2f);
                draw.AddText(pScreen + new Vector2(9, -7), c, "Pole");

                int midIdx = state.ActiveRig.Bones[pin.EndBoneIndex].ParentIndex;
                if (midIdx >= 0 && ProjectToScreen(state.CurrentPose.WorldMatrices[midIdx].Translation, viewProj, imagePos, width, height, out var midScreen))
                {
                    draw.AddLine(midScreen, pScreen, poleCol, 1.2f);
                }
            }
        }
    }

    private static bool ProjectToScreen(Vector3 world, in Matrix4x4 viewProj, Vector2 imagePos, int width, int height, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
        if (clip.W <= 1e-4f)
        {
            screen = Vector2.Zero;
            return false;
        }
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        if (ndc.Z < -1f || ndc.Z > 1f)
        {
            screen = Vector2.Zero;
            return false;
        }
        screen = new Vector2(
            imagePos.X + (ndc.X * 0.5f + 0.5f) * width,
            imagePos.Y + (0.5f - ndc.Y * 0.5f) * height);
        return true;
    }

    private void HandleUnityCameraAndPicking(
        EditorState state,
        ViewportRenderer renderer,
        Vector2 imagePos,
        int width,
        int height,
        bool hovered,
        float dt)
    {
        var io = ImGui.GetIO();
        var mousePos = io.MousePos;
        bool gizmoBlocking = ImGuizmo.IsOver() || ImGuizmo.IsUsing();

        // Unity Q/W/E/R gizmo mode hotkeys when not flying with Right Mouse Button
        if (IsFocusedOrHovered && !io.WantTextInput && !_isDraggingFreeLook && !ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Q)) state.GizmoTool = GizmoToolMode.Select;
            if (ImGui.IsKeyPressed(ImGuiKey.W)) state.GizmoTool = GizmoToolMode.Translate;
            if (ImGui.IsKeyPressed(ImGuiKey.E)) state.GizmoTool = GizmoToolMode.Rotate;
            if (ImGui.IsKeyPressed(ImGuiKey.R)) state.GizmoTool = GizmoToolMode.Scale;
            if (ImGui.IsKeyPressed(ImGuiKey.X))
                state.GizmoSpace = state.GizmoSpace == GizmoCoordinateSpace.Local ? GizmoCoordinateSpace.World : GizmoCoordinateSpace.Local;
        }

        // Begin drags only when cursor starts inside the viewport
        if (hovered)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                _isDraggingFreeLook = true;
                _lastMousePos = mousePos;
                ImGui.SetWindowFocus();
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
            {
                _isDraggingPan = true;
                _lastMousePos = mousePos;
                ImGui.SetWindowFocus();
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !gizmoBlocking)
            {
                ImGui.SetWindowFocus();
                if (io.KeyAlt)
                {
                    _isDraggingOrbit = true;
                    _lastMousePos = mousePos;
                }
                else
                {
                    _leftClickPending = true;
                    _leftDownPos = mousePos;
                }
            }

            if (MathF.Abs(io.MouseWheel) > 1e-4f)
            {
                renderer.Camera.Zoom(io.MouseWheel);
            }
        }

        Vector2 delta = mousePos - _lastMousePos;
        _lastMousePos = mousePos;

        if (_isDraggingOrbit)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                renderer.Camera.Orbit(delta.X, delta.Y);
            else
                _isDraggingOrbit = false;
        }

        if (_isDraggingFreeLook)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
            {
                if (io.KeyAlt)
                    renderer.Camera.Zoom(-delta.Y * 0.03f);
                else
                    renderer.Camera.FreeLook(delta.X, delta.Y);

                // Unity Scene-View RMB + WASD/QE flythrough
                float fwd = (ImGui.IsKeyDown(ImGuiKey.W) ? 1f : 0f) - (ImGui.IsKeyDown(ImGuiKey.S) ? 1f : 0f);
                float right = (ImGui.IsKeyDown(ImGuiKey.D) ? 1f : 0f) - (ImGui.IsKeyDown(ImGuiKey.A) ? 1f : 0f);
                float up = (ImGui.IsKeyDown(ImGuiKey.E) ? 1f : 0f) - (ImGui.IsKeyDown(ImGuiKey.Q) ? 1f : 0f);
                if (fwd != 0f || right != 0f || up != 0f)
                {
                    renderer.Camera.Fly(fwd, right, up, dt, io.KeyShift);
                }
            }
            else
            {
                _isDraggingFreeLook = false;
            }
        }

        if (_isDraggingPan)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                renderer.Camera.Pan(delta.X, delta.Y);
            else
                _isDraggingPan = false;
        }

        // Bone picking on clean left click (outside gizmo)
        if (_leftClickPending && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            _leftClickPending = false;
            if (!gizmoBlocking && Vector2.Distance(mousePos, _leftDownPos) < 5f && state.ActiveRig != null && state.CurrentPose != null)
            {
                float u = (mousePos.X - imagePos.X) / Math.Max(1, width);
                float v = (mousePos.Y - imagePos.Y) / Math.Max(1, height);
                if (u is >= 0f and <= 1f && v is >= 0f and <= 1f)
                {
                    int picked = renderer.PickBone(state.ActiveRig, state.CurrentPose, u, v);
                    if (picked >= 0)
                    {
                        state.SelectedBoneIndex = picked;
                        state.SelectedIkPinIndex = -1; // Switch gizmo back to selected FK bone
                    }
                }
            }
        }

        // Unity 'F' key frames selected bone or entire character
        if (IsFocusedOrHovered && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F))
        {
            FrameSelection(state, renderer);
        }
    }

    public static void FrameSelection(EditorState state, ViewportRenderer renderer)
    {
        if (state.ActiveRig == null) return;
        if (state.CurrentPose != null && state.SelectedBoneIndex >= 0 && state.SelectedBoneIndex < state.ActiveRig.Bones.Count)
        {
            var pos = state.CurrentPose.WorldMatrices[state.SelectedBoneIndex].Translation;
            renderer.Camera.FrameBounds(pos, MathF.Max(0.45f, state.ActiveRig.BoundsRadius * 0.45f));
        }
        else
        {
            renderer.Camera.FrameBounds(state.ActiveRig.BoundsCenter, state.ActiveRig.BoundsRadius);
        }
    }

    private static void DrawViewportOverlayHud(EditorState state, ViewportRenderer renderer, Vector2 imagePos, int width)
    {
        var opts = state.RenderOptions;
        ImGui.SetCursorScreenPos(imagePos + new Vector2(10f, 10f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.08f, 0.09f, 0.11f, 0.82f));

        // Top-left Gizmo Tool & Display HUD
        if (ImGui.BeginChild("##ViewportHudLeft", new Vector2(855f, 34f), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.SetCursorPosY(5f);
            DrawToolPill(state, "Q", GizmoToolMode.Select); ImGui.SameLine();
            DrawToolPill(state, "W Move", GizmoToolMode.Translate); ImGui.SameLine();
            DrawToolPill(state, "E Rot", GizmoToolMode.Rotate); ImGui.SameLine();
            DrawToolPill(state, "R Scale", GizmoToolMode.Scale); ImGui.SameLine();

            if (ImGui.SmallButton(state.GizmoSpace == GizmoCoordinateSpace.Local ? "Local" : "World"))
                state.GizmoSpace = state.GizmoSpace == GizmoCoordinateSpace.Local ? GizmoCoordinateSpace.World : GizmoCoordinateSpace.Local;

            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();

            bool grid = opts.ShowGrid;
            if (ImGui.Checkbox("Grid", ref grid)) opts.ShowGrid = grid;
            ImGui.SameLine();

            bool body = opts.ShowMannequinProxy;
            if (ImGui.Checkbox("Body", ref body)) opts.ShowMannequinProxy = body;
            ImGui.SameLine();

            bool skel = opts.ShowSkeleton;
            if (ImGui.Checkbox("Bones", ref skel)) opts.ShowSkeleton = skel;
            ImGui.SameLine();

            bool trail = opts.ShowMotionTrail;
            if (ImGui.Checkbox("Trail", ref trail)) opts.ShowMotionTrail = trail;
            ImGui.SameLine();

            bool ghost = opts.OnionSkinEnabled;
            if (ImGui.Checkbox("Ghost", ref ghost)) opts.OnionSkinEnabled = ghost;
            ImGui.SameLine();

            bool rootLock = state.LockRootMotionXZ;
            if (ImGui.Checkbox("Root XZ", ref rootLock))
            {
                state.LockRootMotionXZ = rootLock;
                state.EvaluateCurrentPose();
            }
        }
        ImGui.EndChild();

        // Top-right camera preset bar
        float rightWidth = 258f;
        if (width > 1150)
        {
            ImGui.SetCursorScreenPos(imagePos + new Vector2(width - rightWidth - 10f, 10f));
            if (ImGui.BeginChild("##ViewportHudRight", new Vector2(rightWidth, 34f), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                ImGui.SetCursorPosY(5f);
                if (ImGui.SmallButton("Persp")) renderer.Camera.SetPresetPerspective();
                ImGui.SameLine();
                if (ImGui.SmallButton("Front")) renderer.Camera.SetPresetFront();
                ImGui.SameLine();
                if (ImGui.SmallButton("Side")) renderer.Camera.SetPresetSide();
                ImGui.SameLine();
                if (ImGui.SmallButton("Top")) renderer.Camera.SetPresetTop();
                ImGui.SameLine();
                if (ImGui.SmallButton("Frame")) FrameSelection(state, renderer);
            }
            ImGui.EndChild();
        }

        ImGui.PopStyleColor();
    }

    private static void DrawToolPill(EditorState state, string label, GizmoToolMode mode)
    {
        bool active = state.GizmoTool == mode;
        if (active) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.50f, 0.82f, 1f));
        if (ImGui.SmallButton(label)) state.GizmoTool = mode;
        if (active) ImGui.PopStyleColor();
    }
}
