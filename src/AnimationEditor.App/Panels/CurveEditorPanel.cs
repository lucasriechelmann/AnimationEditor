using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// GPU-drawn interactive Bezier Curve / Graph Editor with draggable keyframes, In/Out tangent handles,
/// channel visibility filters, tangent mode presets, and Undo/Redo batching.
/// </summary>
public sealed class CurveEditorPanel
{
    private enum DragTargetKind { None, Keyframe, InHandle, OutHandle }

    private int _propertyGroup = 1; // 0 = Position, 1 = Rotation, 2 = Scale
    private bool _rotationEulerDegreesView = true;
    private readonly bool[] _axisEnabled = [true, true, true, true];
    private int _selectedEulerAxis = -1;
    private int _selectedEulerKeyIdx = -1;

    private float _viewMinVal = -1.2f;
    private float _viewMaxVal = 1.2f;
    private bool _autoFitPending = true;
    private string _lastTrackPath = string.Empty;

    private CurveChannelKind? _selectedChannel;
    private int _selectedKeyIdx = -1;

    private DragTargetKind _dragKind = DragTargetKind.None;
    private bool _panning;
    private bool _scrubbing;
    private Vector2 _dragStartMouse;
    private float _panStartTMin, _panStartTMax, _panStartVMin, _panStartVMax;

    private static readonly Vector4[] AxisColors =
    [
        new(0.95f, 0.34f, 0.34f, 1f), // X = Red
        new(0.36f, 0.88f, 0.44f, 1f), // Y = Green
        new(0.34f, 0.64f, 0.98f, 1f), // Z = Blue
        new(0.78f, 0.48f, 0.96f, 1f)  // W = Purple
    ];

    public void DrawContent(EditorState state)
    {
        var clip = state.ActiveClip;
        var rig = state.ActiveRig;
        if (clip == null)
        {
            ImGui.TextDisabled("No active animation clip.");
            return;
        }

        // Resolve active bone track (selected bone or first animated track)
        BoneTrack? track = null;
        string displayBone = "(None)";
        if (rig != null && state.SelectedBoneIndex >= 0 && state.SelectedBoneIndex < rig.Bones.Count)
        {
            var bone = rig.Bones[state.SelectedBoneIndex];
            displayBone = bone.Name;
            track = clip.FindTrack(bone.Path);
        }
        if (track == null && clip.Tracks.Count > 0)
        {
            track = clip.Tracks[0];
            displayBone = track.BonePath.Contains('/') ? track.BonePath[(track.BonePath.LastIndexOf('/') + 1)..] : track.BonePath;
        }

        if (track == null)
        {
            ImGui.TextDisabled($"Bone '{displayBone}' has no keyframes yet. Click 'Key Bone (K)' to start animating.");
            return;
        }

        if (!string.Equals(_lastTrackPath, track.BonePath, StringComparison.Ordinal))
        {
            _lastTrackPath = track.BonePath;
            _selectedChannel = null;
            _selectedKeyIdx = -1;
            _selectedEulerAxis = -1;
            _selectedEulerKeyIdx = -1;
            _autoFitPending = true;
        }

        if (_propertyGroup == 1 && _rotationEulerDegreesView)
        {
            var eulerPoints = ExtractUnwrappedEulerKeys(track);
            if (_autoFitPending)
            {
                FitEulerValueRange(eulerPoints);
                _autoFitPending = false;
            }
            DrawToolbar(state, clip, track, displayBone, GetVisibleChannels(), eulerPoints);
            ImGui.Separator();
            DrawEulerRotationGraph(state, clip, track, eulerPoints);
            return;
        }

        var visibleChannels = GetVisibleChannels();
        if (_autoFitPending)
        {
            FitValueRange(track, visibleChannels);
            _autoFitPending = false;
        }

        DrawToolbar(state, clip, track, displayBone, visibleChannels, null);
        ImGui.Separator();
        DrawGraphCanvas(state, clip, track, visibleChannels);
    }

    private void DrawToolbar(
        EditorState state,
        AnimationClip clip,
        BoneTrack track,
        string displayBone,
        List<(CurveChannelKind Channel, int AxisIdx, string Label)> visibleChannels,
        List<(float Time, Vector3 EulerDeg)>? eulerPoints)
    {
        ImGui.TextColored(new Vector4(1f, 0.82f, 0.35f, 1f), displayBone);
        ImGui.SameLine();

        ImGui.SetNextItemWidth(92f);
        if (ImGui.Combo("##PropGroup", ref _propertyGroup, "Position\0Rotation\0Scale\0"))
        {
            _selectedChannel = null;
            _selectedKeyIdx = -1;
            _selectedEulerAxis = -1;
            _selectedEulerKeyIdx = -1;
            _autoFitPending = true;
        }

        if (_propertyGroup == 1)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(_rotationEulerDegreesView ? "Euler (deg)" : "Quat (XYZW)"))
            {
                _rotationEulerDegreesView = !_rotationEulerDegreesView;
                _autoFitPending = true;
            }
        }

        bool isEuler = _propertyGroup == 1 && _rotationEulerDegreesView;
        string[] axisLabels = (_propertyGroup == 1 && !isEuler) ? ["X", "Y", "Z", "W"] : ["X", "Y", "Z"];
        for (int i = 0; i < axisLabels.Length; i++)
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, AxisColors[i]);
            bool en = _axisEnabled[i];
            if (ImGui.Checkbox($"{axisLabels[i]}##ax_{i}", ref en)) _axisEnabled[i] = en;
            ImGui.PopStyleColor();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();

        if (ImGui.Button("Fit Curves (F)"))
        {
            state.FrameTimelineToActiveClip();
            if (isEuler && eulerPoints != null) FitEulerValueRange(eulerPoints);
            else FitValueRange(track, visibleChannels);
        }

        // Tangent mode preset buttons for selected keyframe (Quat / Pos / Scale mode)
        bool hasSelectedKey = !isEuler && _selectedChannel.HasValue && _selectedKeyIdx >= 0;
        ImGui.SameLine();
        ImGui.TextDisabled("Tangent:");
        ImGui.BeginDisabled(!hasSelectedKey);

        foreach (var mode in new[] { TangentMode.Auto, TangentMode.Linear, TangentMode.Flat, TangentMode.Free, TangentMode.Broken, TangentMode.Stepped })
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(mode.ToString()))
            {
                ApplyTangentMode(state, clip, track, mode);
            }
        }
        ImGui.EndDisabled();
    }

    private static List<(float Time, Vector3 EulerDeg)> ExtractUnwrappedEulerKeys(BoneTrack track)
    {
        var times = ClipEditorOps.GetPropertyDistinctTimes(track, 1);
        var list = new List<(float, Vector3)>(times.Count);
        Vector3 prev = Vector3.Zero;
        for (int i = 0; i < times.Count; i++)
        {
            var q = track.EvaluateRotation(times[i], Quaternion.Identity);
            var e = CoordinateSpace.QuaternionToEulerDegrees(q);
            if (i > 0) e = CoordinateSpace.UnwrapEulerDegrees(e, prev);
            list.Add((times[i], e));
            prev = e;
        }
        return list;
    }

    private void FitEulerValueRange(List<(float Time, Vector3 EulerDeg)> pts)
    {
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        foreach (var (_, e) in pts)
        {
            if (_axisEnabled[0]) { min = MathF.Min(min, e.X); max = MathF.Max(max, e.X); }
            if (_axisEnabled[1]) { min = MathF.Min(min, e.Y); max = MathF.Max(max, e.Y); }
            if (_axisEnabled[2]) { min = MathF.Min(min, e.Z); max = MathF.Max(max, e.Z); }
        }
        if (!float.IsFinite(min) || !float.IsFinite(max)) { _viewMinVal = -180f; _viewMaxVal = 180f; return; }
        float pad = MathF.Max(15f, (max - min) * 0.2f);
        _viewMinVal = min - pad;
        _viewMaxVal = max + pad;
    }

    private void DrawEulerRotationGraph(EditorState state, AnimationClip clip, BoneTrack track, List<(float Time, Vector3 EulerDeg)> pts)
    {
        Vector2 avail = ImGui.GetContentRegionAvail();
        float w = MathF.Max(200f, avail.X);
        float h = MathF.Max(110f, avail.Y);
        const float leftAxisW = 58f;
        const float rulerH = 22f;

        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 plotOrigin = new(origin.X + leftAxisW, origin.Y + rulerH);
        Vector2 plotSize = new(MathF.Max(100f, w - leftAxisW), MathF.Max(80f, h - rulerH));

        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##EulerCurveCanvas", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var mouse = io.MousePos;

        float tMin = state.ViewStartTime;
        float tMax = state.ViewEndTime;
        float tSpan = MathF.Max(0.05f, tMax - tMin);
        float vSpan = MathF.Max(1f, _viewMaxVal - _viewMinVal);

        float TimeToX(float t) => plotOrigin.X + ((t - tMin) / tSpan) * plotSize.X;
        float XToTime(float x) => tMin + ((x - plotOrigin.X) / plotSize.X) * tSpan;
        float ValToY(float v) => plotOrigin.Y + plotSize.Y - ((v - _viewMinVal) / vSpan) * plotSize.Y;
        float YToVal(float y) => _viewMinVal + ((plotOrigin.Y + plotSize.Y - y) / plotSize.Y) * vSpan;

        if (hovered && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F))
        {
            state.FrameTimelineToActiveClip();
            FitEulerValueRange(pts);
        }

        if (hovered && MathF.Abs(io.MouseWheel) > 1e-4f)
        {
            float factor = MathF.Pow(0.86f, io.MouseWheel);
            if (!io.KeyShift)
            {
                float mt = XToTime(mouse.X);
                float newTSpan = Math.Clamp(tSpan * factor, 0.05f, 120f);
                float rx = Math.Clamp((mouse.X - plotOrigin.X) / plotSize.X, 0f, 1f);
                state.ViewStartTime = mt - rx * newTSpan;
                state.ViewEndTime = state.ViewStartTime + newTSpan;
            }
            if (io.KeyShift || io.KeyAlt)
            {
                float mv = YToVal(mouse.Y);
                float newVSpan = Math.Clamp(vSpan * factor, 5f, 2000f);
                float ry = Math.Clamp((plotOrigin.Y + plotSize.Y - mouse.Y) / plotSize.Y, 0f, 1f);
                _viewMinVal = mv - ry * newVSpan;
                _viewMaxVal = _viewMinVal + newVSpan;
            }
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            _panning = true;
            _dragStartMouse = mouse;
            _panStartTMin = state.ViewStartTime; _panStartTMax = state.ViewEndTime;
            _panStartVMin = _viewMinVal; _panStartVMax = _viewMaxVal;
        }
        if (_panning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                state.ViewStartTime = _panStartTMin - ((mouse.X - _dragStartMouse.X) / plotSize.X) * (_panStartTMax - _panStartTMin);
                state.ViewEndTime = state.ViewStartTime + (_panStartTMax - _panStartTMin);
                _viewMinVal = _panStartVMin + ((mouse.Y - _dragStartMouse.Y) / plotSize.Y) * (_panStartVMax - _panStartVMin);
                _viewMaxVal = _viewMinVal + (_panStartVMax - _panStartVMin);
            }
            else _panning = false;
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (mouse.Y <= plotOrigin.Y && mouse.X >= plotOrigin.X)
            {
                _scrubbing = true;
                state.IsPlaying = false;
            }
            else
            {
                float bestD = 10f;
                int bestAx = -1, bestIdx = -1;
                for (int i = 0; i < pts.Count; i++)
                {
                    float kx = TimeToX(pts[i].Time);
                    for (int ax = 0; ax < 3; ax++)
                    {
                        if (!_axisEnabled[ax]) continue;
                        float v = ax == 0 ? pts[i].EulerDeg.X : ax == 1 ? pts[i].EulerDeg.Y : pts[i].EulerDeg.Z;
                        float d = Vector2.Distance(mouse, new Vector2(kx, ValToY(v)));
                        if (d < bestD) { bestD = d; bestAx = ax; bestIdx = i; }
                    }
                }
                _selectedEulerAxis = bestAx;
                _selectedEulerKeyIdx = bestIdx;
                if (bestAx >= 0 && bestIdx >= 0)
                {
                    _dragKind = DragTargetKind.Keyframe;
                    state.History.BeginClipTransaction(clip, "Edit Euler Rotation Key");
                }
            }
        }

        if (_scrubbing)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                state.CurrentTime = state.SnapTimeIfEnabled(Math.Clamp(XToTime(mouse.X), 0f, MathF.Max(0.01f, clip.Duration)));
                state.EvaluateCurrentPose();
            }
            else _scrubbing = false;
        }

        if (_dragKind == DragTargetKind.Keyframe && _selectedEulerAxis >= 0 && _selectedEulerKeyIdx >= 0 && _selectedEulerKeyIdx < pts.Count)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var (t, euler) = pts[_selectedEulerKeyIdx];
                float newDeg = YToVal(mouse.Y);
                if (_selectedEulerAxis == 0) euler.X = newDeg;
                else if (_selectedEulerAxis == 1) euler.Y = newDeg;
                else euler.Z = newDeg;

                Quaternion qNew = CoordinateSpace.EulerDegreesToQuaternion(euler);
                track.AddRotationKey(t, qNew, TangentMode.Auto);
                track.EnsureQuaternionContinuity();
                ClipEditorOps.RecomputeTrackTangents(track);
                state.EvaluateCurrentPose();
                pts = ExtractUnwrappedEulerKeys(track);
            }
            else
            {
                _dragKind = DragTargetKind.None;
                state.History.CommitClipTransaction();
            }
        }

        var draw = ImGui.GetWindowDrawList();
        uint bgCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.075f, 0.085f, 0.105f, 1f));
        uint rulerBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.125f, 0.14f, 0.17f, 1f));
        uint gridCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.22f, 0.25f, 0.30f, 0.42f));
        uint zeroAxisCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.42f, 0.46f, 0.54f, 0.65f));
        uint borderCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.27f, 0.33f, 1f));
        uint textCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.75f, 0.80f, 0.88f, 1f));
        uint selCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.82f, 0.22f, 1f));
        uint playheadCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.36f, 0.30f, 1f));

        draw.AddRectFilled(origin, origin + new Vector2(w, h), bgCol);
        draw.AddRectFilled(origin, origin + new Vector2(w, rulerH), rulerBg);
        draw.AddRectFilled(origin, origin + new Vector2(leftAxisW, h), rulerBg);

        draw.PushClipRect(plotOrigin, plotOrigin + plotSize, true);

        float valStep = ChooseNiceStep(vSpan, plotSize.Y / 45f);
        float firstVal = MathF.Floor(_viewMinVal / valStep) * valStep;
        for (float v = firstVal; v <= _viewMaxVal; v += valStep)
            draw.AddLine(new Vector2(plotOrigin.X, ValToY(v)), new Vector2(plotOrigin.X + plotSize.X, ValToY(v)), MathF.Abs(v) < 0.01f ? zeroAxisCol : gridCol);

        float timeStep = ChooseNiceStep(tSpan, plotSize.X / 90f);
        float firstTime = MathF.Floor(tMin / timeStep) * timeStep;
        for (float t = firstTime; t <= tMax; t += timeStep)
            draw.AddLine(new Vector2(TimeToX(t), plotOrigin.Y), new Vector2(TimeToX(t), plotOrigin.Y + plotSize.Y), gridCol);

        for (int ax = 0; ax < 3; ax++)
        {
            if (!_axisEnabled[ax]) continue;
            uint col = ImGui.ColorConvertFloat4ToU32(AxisColors[ax]);
            for (int i = 1; i < pts.Count; i++)
            {
                float v0 = ax == 0 ? pts[i - 1].EulerDeg.X : ax == 1 ? pts[i - 1].EulerDeg.Y : pts[i - 1].EulerDeg.Z;
                float v1 = ax == 0 ? pts[i].EulerDeg.X : ax == 1 ? pts[i].EulerDeg.Y : pts[i].EulerDeg.Z;
                draw.AddLine(new Vector2(TimeToX(pts[i - 1].Time), ValToY(v0)), new Vector2(TimeToX(pts[i].Time), ValToY(v1)), col, 2.0f);
            }
            for (int i = 0; i < pts.Count; i++)
            {
                float v = ax == 0 ? pts[i].EulerDeg.X : ax == 1 ? pts[i].EulerDeg.Y : pts[i].EulerDeg.Z;
                var pt = new Vector2(TimeToX(pts[i].Time), ValToY(v));
                if (pt.X < plotOrigin.X - 8f || pt.X > plotOrigin.X + plotSize.X + 8f) continue;
                bool sel = _selectedEulerAxis == ax && _selectedEulerKeyIdx == i;
                draw.AddCircleFilled(pt, sel ? 5.5f : 3.6f, sel ? selCol : col);
            }
        }

        float px = TimeToX(state.CurrentTime);
        if (px >= plotOrigin.X && px <= plotOrigin.X + plotSize.X)
            draw.AddLine(new Vector2(px, plotOrigin.Y), new Vector2(px, plotOrigin.Y + plotSize.Y), playheadCol, 2f);

        draw.PopClipRect();

        for (float v = firstVal; v <= _viewMaxVal; v += valStep)
        {
            float gy = ValToY(v);
            if (gy >= plotOrigin.Y && gy <= plotOrigin.Y + plotSize.Y - 12f)
                draw.AddText(new Vector2(origin.X + 4f, gy - 7f), textCol, $"{v:F0} deg");
        }
        float fpsVal = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        for (float t = firstTime; t <= tMax; t += timeStep)
        {
            float gx = TimeToX(t);
            if (gx >= plotOrigin.X && gx <= plotOrigin.X + plotSize.X - 30f)
                draw.AddText(new Vector2(gx + 3f, origin.Y + 3f), textCol, $"{(int)MathF.Round(t * fpsVal)}f");
        }

        draw.AddRect(origin, origin + new Vector2(w, h), borderCol);
    }

    private void DrawGraphCanvas(
        EditorState state,
        AnimationClip clip,
        BoneTrack track,
        List<(CurveChannelKind Channel, int AxisIdx, string Label)> visibleChannels)
    {
        Vector2 avail = ImGui.GetContentRegionAvail();
        float w = MathF.Max(200f, avail.X);
        float h = MathF.Max(110f, avail.Y);
        const float leftAxisW = 54f;
        const float rulerH = 22f;

        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 plotOrigin = new(origin.X + leftAxisW, origin.Y + rulerH);
        Vector2 plotSize = new(MathF.Max(100f, w - leftAxisW), MathF.Max(80f, h - rulerH));

        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##CurveCanvas", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var mouse = io.MousePos;

        float tMin = state.ViewStartTime;
        float tMax = state.ViewEndTime;
        float tSpan = MathF.Max(0.05f, tMax - tMin);
        float vSpan = MathF.Max(0.01f, _viewMaxVal - _viewMinVal);

        float TimeToX(float t) => plotOrigin.X + ((t - tMin) / tSpan) * plotSize.X;
        float XToTime(float x) => tMin + ((x - plotOrigin.X) / plotSize.X) * tSpan;
        float ValToY(float v) => plotOrigin.Y + plotSize.Y - ((v - _viewMinVal) / vSpan) * plotSize.Y;
        float YToVal(float y) => _viewMinVal + ((plotOrigin.Y + plotSize.Y - y) / plotSize.Y) * vSpan;

        // Keyboard 'F' fits curves when focused
        if (hovered && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F))
        {
            state.FrameTimelineToActiveClip();
            FitValueRange(track, visibleChannels);
        }

        // Scroll zoom: X by default, Y with Shift, Both with Alt
        if (hovered && MathF.Abs(io.MouseWheel) > 1e-4f)
        {
            float factor = MathF.Pow(0.86f, io.MouseWheel);
            if (!io.KeyShift)
            {
                float mt = XToTime(mouse.X);
                float newTSpan = Math.Clamp(tSpan * factor, 0.05f, 120f);
                float rx = Math.Clamp((mouse.X - plotOrigin.X) / plotSize.X, 0f, 1f);
                state.ViewStartTime = mt - rx * newTSpan;
                state.ViewEndTime = state.ViewStartTime + newTSpan;
            }
            if (io.KeyShift || io.KeyAlt)
            {
                float mv = YToVal(mouse.Y);
                float newVSpan = Math.Clamp(vSpan * factor, 0.02f, 2000f);
                float ry = Math.Clamp((plotOrigin.Y + plotSize.Y - mouse.Y) / plotSize.Y, 0f, 1f);
                _viewMinVal = mv - ry * newVSpan;
                _viewMaxVal = _viewMinVal + newVSpan;
            }
        }

        // Middle-drag pan (X and Y)
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            _panning = true;
            _dragStartMouse = mouse;
            _panStartTMin = state.ViewStartTime;
            _panStartTMax = state.ViewEndTime;
            _panStartVMin = _viewMinVal;
            _panStartVMax = _viewMaxVal;
        }
        if (_panning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                float dt = -((mouse.X - _dragStartMouse.X) / plotSize.X) * (_panStartTMax - _panStartTMin);
                float dv = ((mouse.Y - _dragStartMouse.Y) / plotSize.Y) * (_panStartVMax - _panStartVMin);
                state.ViewStartTime = _panStartTMin + dt;
                state.ViewEndTime = _panStartTMax + dt;
                _viewMinVal = _panStartVMin + dv;
                _viewMaxVal = _panStartVMax + dv;
            }
            else _panning = false;
        }

        // Left-click: Ruler scrub, tangent handle hit, or keyframe hit
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (mouse.Y <= plotOrigin.Y && mouse.X >= plotOrigin.X)
            {
                _scrubbing = true;
                state.IsPlaying = false;
            }
            else
            {
                // 1. Check active keyframe tangent handles first
                bool hitHandle = false;
                if (_selectedChannel.HasValue && _selectedKeyIdx >= 0)
                {
                    var selCurve = ClipEditorOps.GetCurve(track, _selectedChannel.Value);
                    if (_selectedKeyIdx < selCurve.Count)
                    {
                        var (inPos, outPos) = ComputeHandleScreenPositions(selCurve, _selectedKeyIdx, TimeToX, ValToY);
                        if (inPos.HasValue && Vector2.Distance(mouse, inPos.Value) <= 9f)
                        {
                            _dragKind = DragTargetKind.InHandle;
                            state.History.BeginClipTransaction(clip, "Edit In Tangent");
                            hitHandle = true;
                        }
                        else if (outPos.HasValue && Vector2.Distance(mouse, outPos.Value) <= 9f)
                        {
                            _dragKind = DragTargetKind.OutHandle;
                            state.History.BeginClipTransaction(clip, "Edit Out Tangent");
                            hitHandle = true;
                        }
                    }
                }

                // 2. Hit-test keyframe dots across visible channels
                if (!hitHandle)
                {
                    float bestDist = 10f;
                    CurveChannelKind? bestCh = null;
                    int bestIdx = -1;

                    foreach (var (ch, _, _) in visibleChannels)
                    {
                        var c = ClipEditorOps.GetCurve(track, ch);
                        for (int i = 0; i < c.Count; i++)
                        {
                            var pt = new Vector2(TimeToX(c[i].Time), ValToY(c[i].Value));
                            float d = Vector2.Distance(mouse, pt);
                            if (d < bestDist)
                            {
                                bestDist = d;
                                bestCh = ch;
                                bestIdx = i;
                            }
                        }
                    }

                    _selectedChannel = bestCh;
                    _selectedKeyIdx = bestIdx;
                    if (bestCh.HasValue && bestIdx >= 0)
                    {
                        _dragKind = DragTargetKind.Keyframe;
                        state.History.BeginClipTransaction(clip, "Move Keyframe");
                    }
                }
            }
        }

        // Scrub playhead
        if (_scrubbing)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                float t = Math.Clamp(XToTime(mouse.X), 0f, MathF.Max(0.01f, clip.Duration));
                state.CurrentTime = state.SnapTimeIfEnabled(t);
                state.EvaluateCurrentPose();
            }
            else _scrubbing = false;
        }

        // Process active keyframe or Bezier handle drag
        if (_dragKind != DragTargetKind.None && _selectedChannel.HasValue && _selectedKeyIdx >= 0)
        {
            var curve = ClipEditorOps.GetCurve(track, _selectedChannel.Value);
            if (_selectedKeyIdx < curve.Count && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var k = curve[_selectedKeyIdx];
                if (_dragKind == DragTargetKind.Keyframe)
                {
                    float newTime = MathF.Max(0f, XToTime(mouse.X));
                    if (state.SnapToFrame)
                    {
                        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
                        newTime = MathF.Round(newTime * fps) / fps;
                    }
                    // Prevent crossing neighbor keyframe times during drag
                    if (_selectedKeyIdx > 0) newTime = MathF.Max(newTime, curve[_selectedKeyIdx - 1].Time + 0.001f);
                    if (_selectedKeyIdx < curve.Count - 1) newTime = MathF.Min(newTime, curve[_selectedKeyIdx + 1].Time - 0.001f);

                    k.Time = newTime;
                    k.Value = YToVal(mouse.Y);
                    curve[_selectedKeyIdx] = k;
                    curve.RecomputeTangents();
                    if (newTime > clip.Duration) clip.Duration = newTime;
                }
                else if (_dragKind == DragTargetKind.InHandle && _selectedKeyIdx > 0)
                {
                    float dtPrev = MathF.Max(1e-4f, k.Time - curve[_selectedKeyIdx - 1].Time);
                    float handleT = Math.Clamp(XToTime(mouse.X), curve[_selectedKeyIdx - 1].Time, k.Time - 1e-4f);
                    float handleV = YToVal(mouse.Y);
                    float dx = MathF.Max(1e-4f, k.Time - handleT);
                    float slope = (k.Value - handleV) / dx;
                    float weight = Math.Clamp(dx / dtPrev, 0.02f, 0.98f);

                    if (k.Mode != TangentMode.Broken)
                    {
                        k.Mode = TangentMode.Free;
                        k.OutTangent = slope;
                    }
                    k.InTangent = slope;
                    k.InWeight = weight;
                    k.Weighted = true;
                    curve[_selectedKeyIdx] = k;
                }
                else if (_dragKind == DragTargetKind.OutHandle && _selectedKeyIdx < curve.Count - 1)
                {
                    float dtNext = MathF.Max(1e-4f, curve[_selectedKeyIdx + 1].Time - k.Time);
                    float handleT = Math.Clamp(XToTime(mouse.X), k.Time + 1e-4f, curve[_selectedKeyIdx + 1].Time);
                    float handleV = YToVal(mouse.Y);
                    float dx = MathF.Max(1e-4f, handleT - k.Time);
                    float slope = (handleV - k.Value) / dx;
                    float weight = Math.Clamp(dx / dtNext, 0.02f, 0.98f);

                    if (k.Mode != TangentMode.Broken)
                    {
                        k.Mode = TangentMode.Free;
                        k.InTangent = slope;
                    }
                    k.OutTangent = slope;
                    k.OutWeight = weight;
                    k.Weighted = true;
                    curve[_selectedKeyIdx] = k;
                }

                state.EvaluateCurrentPose();
            }
            else
            {
                _dragKind = DragTargetKind.None;
                state.History.CommitClipTransaction();
            }
        }

        // Render Graph Canvas
        var draw = ImGui.GetWindowDrawList();
        uint bgCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.075f, 0.085f, 0.105f, 1f));
        uint rulerBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.125f, 0.14f, 0.17f, 1f));
        uint gridCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.22f, 0.25f, 0.30f, 0.42f));
        uint zeroAxisCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.42f, 0.46f, 0.54f, 0.65f));
        uint borderCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.27f, 0.33f, 1f));
        uint textCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.75f, 0.80f, 0.88f, 1f));
        uint selCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.82f, 0.22f, 1f));
        uint handleCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.40f, 0.92f, 1.0f, 1f));
        uint playheadCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.36f, 0.30f, 1f));

        draw.AddRectFilled(origin, origin + new Vector2(w, h), bgCol);
        draw.AddRectFilled(origin, origin + new Vector2(w, rulerH), rulerBg);
        draw.AddRectFilled(origin, origin + new Vector2(leftAxisW, h), rulerBg);

        draw.PushClipRect(plotOrigin, plotOrigin + plotSize, true);

        // Horizontal value grid lines
        float valStep = ChooseNiceStep(vSpan, plotSize.Y / 45f);
        float firstVal = MathF.Floor(_viewMinVal / valStep) * valStep;
        for (float v = firstVal; v <= _viewMaxVal; v += valStep)
        {
            float gy = ValToY(v);
            bool isZero = MathF.Abs(v) < valStep * 0.01f;
            draw.AddLine(new Vector2(plotOrigin.X, gy), new Vector2(plotOrigin.X + plotSize.X, gy), isZero ? zeroAxisCol : gridCol);
        }

        // Vertical time grid lines
        float timeStep = ChooseNiceStep(tSpan, plotSize.X / 90f);
        float firstTime = MathF.Floor(tMin / timeStep) * timeStep;
        for (float t = firstTime; t <= tMax; t += timeStep)
        {
            float gx = TimeToX(t);
            draw.AddLine(new Vector2(gx, plotOrigin.Y), new Vector2(gx, plotOrigin.Y + plotSize.Y), gridCol);
        }

        // Draw curves & keyframe nodes
        foreach (var (ch, axisIdx, _) in visibleChannels)
        {
            var curve = ClipEditorOps.GetCurve(track, ch);
            if (curve.Count == 0) continue;

            uint col = ImGui.ColorConvertFloat4ToU32(AxisColors[axisIdx]);

            // Sample polyline smoothly across each segment
            for (int seg = 0; seg < curve.Count - 1; seg++)
            {
                float t0 = curve[seg].Time;
                float t1 = curve[seg + 1].Time;
                if (t1 < tMin || t0 > tMax) continue;

                const int subSteps = 20;
                Vector2 prevPt = new(TimeToX(t0), ValToY(curve[seg].Value));
                for (int s = 1; s <= subSteps; s++)
                {
                    float st = t0 + (t1 - t0) * (s / (float)subSteps);
                    float sv = curve.Evaluate(st);
                    var nextPt = new Vector2(TimeToX(st), ValToY(sv));
                    draw.AddLine(prevPt, nextPt, col, 2.0f);
                    prevPt = nextPt;
                }
            }

            // Keyframe circles
            for (int i = 0; i < curve.Count; i++)
            {
                var pt = new Vector2(TimeToX(curve[i].Time), ValToY(curve[i].Value));
                if (pt.X < plotOrigin.X - 10f || pt.X > plotOrigin.X + plotSize.X + 10f) continue;

                bool isSel = _selectedChannel == ch && _selectedKeyIdx == i;
                draw.AddCircleFilled(pt, isSel ? 5.5f : 3.8f, isSel ? selCol : col);
                if (isSel) draw.AddCircle(pt, 7.2f, selCol, 12, 1.5f);
            }
        }

        // Draw Bezier In/Out tangent handles for selected keyframe
        if (_selectedChannel.HasValue && _selectedKeyIdx >= 0)
        {
            var selCurve = ClipEditorOps.GetCurve(track, _selectedChannel.Value);
            if (_selectedKeyIdx < selCurve.Count)
            {
                var kPt = new Vector2(TimeToX(selCurve[_selectedKeyIdx].Time), ValToY(selCurve[_selectedKeyIdx].Value));
                var (inPos, outPos) = ComputeHandleScreenPositions(selCurve, _selectedKeyIdx, TimeToX, ValToY);

                if (inPos.HasValue)
                {
                    draw.AddLine(kPt, inPos.Value, handleCol, 1.5f);
                    draw.AddCircleFilled(inPos.Value, 5.0f, handleCol);
                }
                if (outPos.HasValue)
                {
                    draw.AddLine(kPt, outPos.Value, handleCol, 1.5f);
                    draw.AddCircleFilled(outPos.Value, 5.0f, handleCol);
                }
            }
        }

        // Playhead
        float px = TimeToX(state.CurrentTime);
        if (px >= plotOrigin.X && px <= plotOrigin.X + plotSize.X)
            draw.AddLine(new Vector2(px, plotOrigin.Y), new Vector2(px, plotOrigin.Y + plotSize.Y), playheadCol, 2f);

        draw.PopClipRect();

        // Axis labels (left Y labels & top time labels)
        for (float v = firstVal; v <= _viewMaxVal; v += valStep)
        {
            float gy = ValToY(v);
            if (gy >= plotOrigin.Y && gy <= plotOrigin.Y + plotSize.Y - 12f)
                draw.AddText(new Vector2(origin.X + 4f, gy - 7f), textCol, $"{v:F2}");
        }
        float fpsVal = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        for (float t = firstTime; t <= tMax; t += timeStep)
        {
            float gx = TimeToX(t);
            if (gx >= plotOrigin.X && gx <= plotOrigin.X + plotSize.X - 30f)
                draw.AddText(new Vector2(gx + 3f, origin.Y + 3f), textCol, $"{(int)MathF.Round(t * fpsVal)}f");
        }

        draw.AddRect(origin, origin + new Vector2(w, h), borderCol);
    }

    private static (Vector2? InHandle, Vector2? OutHandle) ComputeHandleScreenPositions(
        AnimationCurve curve,
        int keyIdx,
        Func<float, float> timeToX,
        Func<float, float> valToY)
    {
        var k = curve[keyIdx];
        Vector2? inHandle = null;
        Vector2? outHandle = null;

        if (keyIdx > 0)
        {
            float dt = MathF.Max(1e-4f, k.Time - curve[keyIdx - 1].Time);
            float w = k.Weighted ? Math.Clamp(k.InWeight, 0.05f, 0.95f) : (1f / 3f);
            float dx = dt * w;
            float hx = timeToX(k.Time - dx);
            float hy = valToY(k.Value - k.InTangent * dx);
            inHandle = new Vector2(hx, hy);
        }

        if (keyIdx < curve.Count - 1)
        {
            float dt = MathF.Max(1e-4f, curve[keyIdx + 1].Time - k.Time);
            float w = k.Weighted ? Math.Clamp(k.OutWeight, 0.05f, 0.95f) : (1f / 3f);
            float dx = dt * w;
            float hx = timeToX(k.Time + dx);
            float hy = valToY(k.Value + k.OutTangent * dx);
            outHandle = new Vector2(hx, hy);
        }

        return (inHandle, outHandle);
    }

    private void ApplyTangentMode(EditorState state, AnimationClip clip, BoneTrack track, TangentMode mode)
    {
        if (!_selectedChannel.HasValue || _selectedKeyIdx < 0) return;
        var ch = _selectedChannel.Value;
        int idx = _selectedKeyIdx;

        state.History.RecordClipEdit(clip, $"Set Tangent {mode}", () =>
        {
            var curve = ClipEditorOps.GetCurve(track, ch);
            if (idx >= curve.Count) return;
            var k = curve[idx];
            k.Mode = mode;
            if (mode == TangentMode.Stepped)
                k.OutTangent = float.PositiveInfinity;
            else if (float.IsInfinity(k.OutTangent))
                k.OutTangent = 0f;
            curve[idx] = k;
            curve.RecomputeTangents();
        });
        state.EvaluateCurrentPose();
    }

    private List<(CurveChannelKind Channel, int AxisIdx, string Label)> GetVisibleChannels()
    {
        var list = new List<(CurveChannelKind, int, string)>();
        if (_propertyGroup == 0)
        {
            if (_axisEnabled[0]) list.Add((CurveChannelKind.PosX, 0, "Pos.X"));
            if (_axisEnabled[1]) list.Add((CurveChannelKind.PosY, 1, "Pos.Y"));
            if (_axisEnabled[2]) list.Add((CurveChannelKind.PosZ, 2, "Pos.Z"));
        }
        else if (_propertyGroup == 1)
        {
            if (_axisEnabled[0]) list.Add((CurveChannelKind.RotX, 0, "Rot.X"));
            if (_axisEnabled[1]) list.Add((CurveChannelKind.RotY, 1, "Rot.Y"));
            if (_axisEnabled[2]) list.Add((CurveChannelKind.RotZ, 2, "Rot.Z"));
            if (_axisEnabled[3]) list.Add((CurveChannelKind.RotW, 3, "Rot.W"));
        }
        else
        {
            if (_axisEnabled[0]) list.Add((CurveChannelKind.ScaleX, 0, "Scale.X"));
            if (_axisEnabled[1]) list.Add((CurveChannelKind.ScaleY, 1, "Scale.Y"));
            if (_axisEnabled[2]) list.Add((CurveChannelKind.ScaleZ, 2, "Scale.Z"));
        }
        return list;
    }

    private void FitValueRange(BoneTrack track, List<(CurveChannelKind Channel, int AxisIdx, string Label)> channels)
    {
        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        foreach (var (ch, _, _) in channels)
        {
            var c = ClipEditorOps.GetCurve(track, ch);
            for (int i = 0; i < c.Count; i++)
            {
                min = MathF.Min(min, c[i].Value);
                max = MathF.Max(max, c[i].Value);
            }
        }

        if (!float.IsFinite(min) || !float.IsFinite(max))
        {
            _viewMinVal = -1.2f;
            _viewMaxVal = 1.2f;
            return;
        }

        float pad = MathF.Max(0.15f, (max - min) * 0.2f);
        _viewMinVal = min - pad;
        _viewMaxVal = max + pad;
    }

    private static float ChooseNiceStep(float span, float targetTicks)
    {
        float raw = span / MathF.Max(2f, targetTicks);
        float mag = MathF.Pow(10f, MathF.Floor(MathF.Log10(MathF.Max(raw, 1e-5f))));
        float norm = raw / mag;
        float step = norm < 1.5f ? 1f : norm < 3.5f ? 2f : norm < 7.5f ? 5f : 10f;
        return step * mag;
    }
}
