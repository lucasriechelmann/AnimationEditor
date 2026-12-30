using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// GPU-drawn interactive Dope Sheet timeline with zoom/pan, marquee selection, keyframe retiming, and Undo/Redo batching.
/// </summary>
public sealed class DopeSheetPanel
{
    private readonly record struct DopeKeyId(string BonePath, float Time);

    private readonly HashSet<DopeKeyId> _selectedKeys = new();
    private bool _scrubbing;
    private bool _panning;
    private bool _draggingKeys;
    private bool _marqueeActive;
    private Vector2 _dragStartMouse;
    private Vector2 _marqueeEnd;
    private float _panStartViewMin;
    private float _panStartViewMax;
    private float _dragStartTime;
    private AnimationClip? _dragOriginSnapshot;
    private float _scrollY;

    public void DrawContent(EditorState state)
    {
        DrawTransportAndEditToolbar(state);
        ImGui.Separator();
        DrawDopeSheetBody(state);
    }

    private void DrawTransportAndEditToolbar(EditorState state)
    {
        var clip = state.ActiveClip;
        float duration = clip?.Duration ?? 1f;
        float fps = clip != null && clip.SampleRate > 1f ? clip.SampleRate : 30f;
        int curFrame = (int)MathF.Round(state.CurrentTime * fps);
        int totalFrames = Math.Max(1, (int)MathF.Round(duration * fps));

        if (ImGui.Button("|<")) { state.IsPlaying = false; state.CurrentTime = 0f; state.EvaluateCurrentPose(); }
        ImGui.SameLine();
        if (ImGui.Button("<")) state.StepFrame(-1);
        ImGui.SameLine();

        if (state.IsPlaying) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.52f, 0.34f, 1f));
        if (ImGui.Button(state.IsPlaying ? " Pause " : "  Play  ")) state.IsPlaying = !state.IsPlaying;
        if (state.IsPlaying) ImGui.PopStyleColor();

        ImGui.SameLine();
        if (ImGui.Button(">")) state.StepFrame(1);
        ImGui.SameLine();
        if (ImGui.Button(">|")) { state.IsPlaying = false; state.CurrentTime = duration; state.EvaluateCurrentPose(); }

        ImGui.SameLine();
        int loopIdx = (int)state.LoopMode;
        ImGui.SetNextItemWidth(88f);
        if (ImGui.Combo("##LoopMode", ref loopIdx, "Loop\0Once\0PingPong\0"))
            state.LoopMode = (PlaybackLoopMode)loopIdx;

        ImGui.SameLine();
        ImGui.SetNextItemWidth(95f);
        float speed = state.PlaybackSpeed;
        if (ImGui.SliderFloat("##Speed", ref speed, 0.1f, 2.0f, "%.2fx"))
            state.PlaybackSpeed = speed;

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();

        // Keying & editing tools
        if (state.AutoKeyEnabled) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.75f, 0.22f, 0.22f, 1f));
        if (ImGui.Button(state.AutoKeyEnabled ? "Auto-Key ON" : "Auto-Key"))
            state.AutoKeyEnabled = !state.AutoKeyEnabled;
        if (state.AutoKeyEnabled) ImGui.PopStyleColor();

        ImGui.SameLine();
        if (ImGui.Button("Key Bone (K)"))
            state.KeySelectedBone();

        ImGui.SameLine();
        bool snap = state.SnapToFrame;
        if (ImGui.Checkbox("Snap", ref snap)) state.SnapToFrame = snap;

        ImGui.SameLine();
        if (ImGui.Button("Fit")) state.FrameTimelineToActiveClip();

        ImGui.SameLine();
        ImGui.BeginDisabled(_selectedKeys.Count == 0 || clip == null);
        if (ImGui.Button($"Del Keys ({_selectedKeys.Count})"))
            DeleteSelectedKeys(state);
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(!state.History.CanUndo);
        if (ImGui.Button("Undo")) state.Undo();
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(!state.History.CanRedo);
        if (ImGui.Button("Redo")) state.Redo();
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.TextDisabled($"|  F {curFrame}/{totalFrames} ({state.CurrentTime:F2}s/{duration:F2}s)");
    }

    private void DrawDopeSheetBody(EditorState state)
    {
        var clip = state.ActiveClip;
        var rig = state.ActiveRig;
        if (clip == null)
        {
            ImGui.TextDisabled("No active clip. Create a new clip or load an FBX/GLB/anim file.");
            return;
        }

        if (state.ViewEndTime <= state.ViewStartTime + 0.01f)
            state.FrameTimelineToActiveClip();

        Vector2 avail = ImGui.GetContentRegionAvail();
        float totalW = MathF.Max(200f, avail.X);
        float totalH = MathF.Max(100f, avail.Y);

        const float leftColW = 200f;
        const float rulerH = 24f;
        const float rowH = 22f;
        float canvasW = MathF.Max(120f, totalW - leftColW);

        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 canvasOrigin = new(origin.X + leftColW, origin.Y);
        Vector2 canvasSize = new(canvasW, totalH);

        // Handle Delete key shortcut when focused
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows | ImGuiFocusedFlags.RootWindow)
            && !ImGui.GetIO().WantTextInput
            && ImGui.IsKeyPressed(ImGuiKey.Delete)
            && _selectedKeys.Count > 0)
        {
            DeleteSelectedKeys(state);
        }

        // Invisible canvas interaction area
        ImGui.SetCursorScreenPos(canvasOrigin);
        ImGui.InvisibleButton("##DopeCanvas", canvasSize);
        bool canvasHovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var mouse = io.MousePos;

        float viewStart = state.ViewStartTime;
        float viewEnd = state.ViewEndTime;
        float viewSpan = MathF.Max(0.05f, viewEnd - viewStart);

        float TimeToX(float t) => canvasOrigin.X + ((t - viewStart) / viewSpan) * canvasW;
        float XToTime(float x) => viewStart + ((x - canvasOrigin.X) / canvasW) * viewSpan;

        // Visible rows: Row 0 = Summary, Rows 1..N = Animated bone tracks
        int visibleTracks = clip.Tracks.Count;
        float contentHeight = (visibleTracks + 1) * rowH;
        float maxScrollY = MathF.Max(0f, contentHeight - (totalH - rulerH));

        // Zoom & vertical scroll inside canvas
        if (canvasHovered && MathF.Abs(io.MouseWheel) > 1e-4f)
        {
            if (io.KeyCtrl)
            {
                // Horizontal time zoom anchored at mouse cursor
                float mouseT = XToTime(mouse.X);
                float zoomFactor = MathF.Pow(0.85f, io.MouseWheel);
                float newSpan = Math.Clamp(viewSpan * zoomFactor, 0.08f, 120f);
                float ratio = (mouse.X - canvasOrigin.X) / canvasW;
                state.ViewStartTime = mouseT - ratio * newSpan;
                state.ViewEndTime = state.ViewStartTime + newSpan;
            }
            else
            {
                _scrollY = Math.Clamp(_scrollY - io.MouseWheel * rowH * 2.5f, 0f, maxScrollY);
            }
        }

        // Middle-drag horizontal pan
        if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            _panning = true;
            _dragStartMouse = mouse;
            _panStartViewMin = state.ViewStartTime;
            _panStartViewMax = state.ViewEndTime;
        }
        if (_panning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                float dt = -((mouse.X - _dragStartMouse.X) / canvasW) * (_panStartViewMax - _panStartViewMin);
                state.ViewStartTime = _panStartViewMin + dt;
                state.ViewEndTime = _panStartViewMax + dt;
            }
            else _panning = false;
        }

        // Left-click: ruler scrub, diamond hit-test, or marquee selection
        if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (mouse.Y <= canvasOrigin.Y + rulerH)
            {
                _scrubbing = true;
                state.IsPlaying = false;
            }
            else
            {
                var hit = HitTestDiamond(clip, canvasOrigin, rulerH, rowH, mouse, TimeToX);
                if (hit.HasValue)
                {
                    if (io.KeyCtrl)
                    {
                        if (!_selectedKeys.Remove(hit.Value)) _selectedKeys.Add(hit.Value);
                    }
                    else if (!_selectedKeys.Contains(hit.Value))
                    {
                        _selectedKeys.Clear();
                        _selectedKeys.Add(hit.Value);
                    }

                    // Begin keyframe retime drag
                    _draggingKeys = true;
                    _dragStartMouse = mouse;
                    _dragStartTime = XToTime(mouse.X);
                    _dragOriginSnapshot = clip.Clone();
                    state.History.BeginClipTransaction(clip, "Retime Dope Sheet Keys");
                }
                else
                {
                    if (!io.KeyCtrl) _selectedKeys.Clear();
                    _marqueeActive = true;
                    _dragStartMouse = mouse;
                    _marqueeEnd = mouse;
                }
            }
        }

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

        if (_draggingKeys && _dragOriginSnapshot != null)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                float curT = XToTime(mouse.X);
                float deltaT = curT - _dragStartTime;
                float snapFps = state.SnapToFrame ? (clip.SampleRate > 1f ? clip.SampleRate : 30f) : 0f;

                // Apply delta cleanly from drag start snapshot so repeated drag frames never drift
                clip.RestoreFrom(_dragOriginSnapshot);
                var grouped = _selectedKeys.GroupBy(k => k.BonePath);
                foreach (var g in grouped)
                {
                    var track = clip.FindTrack(g.Key);
                    if (track == null) continue;
                    var origTimes = g.Select(k => k.Time).ToList();
                    ClipEditorOps.RetimeTrackKeys(track, origTimes, deltaT, snapFps);
                }
                clip.RecalculateDuration();
                state.EvaluateCurrentPose();
            }
            else
            {
                // Update selected key timestamps to match final positions
                float finalDelta = XToTime(mouse.X) - _dragStartTime;
                float snapFps = state.SnapToFrame ? (clip.SampleRate > 1f ? clip.SampleRate : 30f) : 0f;
                var updated = new HashSet<DopeKeyId>();
                foreach (var k in _selectedKeys)
                {
                    float nt = MathF.Max(0f, k.Time + finalDelta);
                    if (snapFps > 0f) nt = MathF.Round(nt * snapFps) / snapFps;
                    updated.Add(new DopeKeyId(k.BonePath, nt));
                }
                _selectedKeys.Clear();
                foreach (var k in updated) _selectedKeys.Add(k);

                _draggingKeys = false;
                _dragOriginSnapshot = null;
                state.History.CommitClipTransaction();
            }
        }

        if (_marqueeActive)
        {
            _marqueeEnd = mouse;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                SelectKeysInMarquee(clip, canvasOrigin, rulerH, rowH, _dragStartMouse, _marqueeEnd, TimeToX);
                _marqueeActive = false;
            }
        }

        // Draw Left Track List + Right GPU Canvas
        var draw = ImGui.GetWindowDrawList();
        uint bgDark = ImGui.ColorConvertFloat4ToU32(new Vector4(0.08f, 0.09f, 0.11f, 1f));
        uint rowAlt = ImGui.ColorConvertFloat4ToU32(new Vector4(0.105f, 0.116f, 0.14f, 1f));
        uint rowSelBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.17f, 0.28f, 0.44f, 0.65f));
        uint rulerBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.13f, 0.145f, 0.175f, 1f));
        uint borderCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.27f, 0.33f, 1f));
        uint gridCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.22f, 0.25f, 0.30f, 0.45f));
        uint textCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.84f, 0.87f, 0.92f, 1f));
        uint dimText = ImGui.ColorConvertFloat4ToU32(new Vector4(0.58f, 0.62f, 0.70f, 1f));
        uint keyCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.36f, 0.75f, 1.0f, 0.92f));
        uint keySelCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.78f, 0.20f, 1.0f));
        uint summaryCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.55f, 0.85f, 0.65f, 0.9f));
        uint playheadCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.36f, 0.30f, 1f));

        // Background boxes
        draw.AddRectFilled(origin, origin + new Vector2(totalW, totalH), bgDark);
        draw.AddRectFilled(origin, origin + new Vector2(totalW, rulerH), rulerBg);
        draw.AddLine(new Vector2(canvasOrigin.X, origin.Y), new Vector2(canvasOrigin.X, origin.Y + totalH), borderCol);
        draw.AddText(origin + new Vector2(8f, 4f), textCol, $"Tracks ({clip.Tracks.Count})");

        // Clip region for scrollable tracks
        draw.PushClipRect(new Vector2(origin.X, origin.Y + rulerH), origin + new Vector2(totalW, totalH), true);

        // Draw time gridlines inside canvas
        float fpsVal = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        float stepSeconds = ChooseGridStepSeconds(viewSpan, canvasW);
        float firstGridT = MathF.Floor(viewStart / stepSeconds) * stepSeconds;
        for (float t = firstGridT; t <= viewEnd; t += stepSeconds)
        {
            float gx = TimeToX(t);
            if (gx >= canvasOrigin.X && gx <= canvasOrigin.X + canvasW)
                draw.AddLine(new Vector2(gx, origin.Y + rulerH), new Vector2(gx, origin.Y + totalH), gridCol);
        }

        // Shade outside [0, clip.Duration]
        float x0 = TimeToX(0f);
        float xEnd = TimeToX(clip.Duration);
        uint outRangeCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.25f));
        if (x0 > canvasOrigin.X)
            draw.AddRectFilled(new Vector2(canvasOrigin.X, origin.Y + rulerH), new Vector2(MathF.Min(x0, canvasOrigin.X + canvasW), origin.Y + totalH), outRangeCol);
        if (xEnd < canvasOrigin.X + canvasW)
            draw.AddRectFilled(new Vector2(MathF.Max(xEnd, canvasOrigin.X), origin.Y + rulerH), new Vector2(canvasOrigin.X + canvasW, origin.Y + totalH), outRangeCol);

        // Row 0: Clip Summary row
        float sumY = origin.Y + rulerH - _scrollY;
        draw.AddRectFilled(new Vector2(origin.X, sumY), new Vector2(origin.X + totalW, sumY + rowH), rowAlt);
        draw.AddText(new Vector2(origin.X + 8f, sumY + 3f), summaryCol, "Summary (All Bones)");

        // Draw per-track rows
        for (int i = 0; i < clip.Tracks.Count; i++)
        {
            float ry = origin.Y + rulerH + (i + 1) * rowH - _scrollY;
            if (ry + rowH < origin.Y + rulerH || ry > origin.Y + totalH) continue;

            var track = clip.Tracks[i];
            int boneIdx = rig?.ResolveBoneIndex(track.BonePath) ?? -1;
            bool isSelectedBone = boneIdx >= 0 && boneIdx == state.SelectedBoneIndex;

            if (isSelectedBone)
                draw.AddRectFilled(new Vector2(origin.X, ry), new Vector2(origin.X + totalW, ry + rowH), rowSelBg);
            else if (i % 2 == 1)
                draw.AddRectFilled(new Vector2(origin.X, ry), new Vector2(origin.X + totalW, ry + rowH), rowAlt);

            // Click track name on left column to select that bone
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)
                && mouse.X >= origin.X && mouse.X < canvasOrigin.X
                && mouse.Y >= MathF.Max(ry, origin.Y + rulerH) && mouse.Y < MathF.Min(ry + rowH, origin.Y + totalH))
            {
                if (boneIdx >= 0) state.SelectedBoneIndex = boneIdx;
            }

            string shortName = track.BonePath.Contains('/') ? track.BonePath[(track.BonePath.LastIndexOf('/') + 1)..] : track.BonePath;
            draw.AddText(new Vector2(origin.X + 10f, ry + 3f), isSelectedBone ? keySelCol : textCol, shortName);

            // Draw keyframe diamonds for this track
            var times = ClipEditorOps.GetTrackDistinctTimes(track);
            float cy = ry + rowH * 0.5f;
            const float r = 4.2f;

            foreach (float t in times)
            {
                float kx = TimeToX(t);
                if (kx < canvasOrigin.X - r || kx > canvasOrigin.X + canvasW + r) continue;

                bool sel = _selectedKeys.Contains(new DopeKeyId(track.BonePath, t));
                uint col = sel ? keySelCol : keyCol;
                draw.AddQuadFilled(
                    new Vector2(kx, cy - r),
                    new Vector2(kx + r, cy),
                    new Vector2(kx, cy + r),
                    new Vector2(kx - r, cy),
                    col);

                // Also mark on summary row
                if (sumY + rowH >= origin.Y + rulerH)
                {
                    float scy = sumY + rowH * 0.5f;
                    draw.AddRectFilled(new Vector2(kx - 1.5f, scy - 4f), new Vector2(kx + 1.5f, scy + 4f), summaryCol);
                }
            }
        }

        // Marquee rectangle overlay
        if (_marqueeActive)
        {
            var rMin = Vector2.Min(_dragStartMouse, _marqueeEnd);
            var rMax = Vector2.Max(_dragStartMouse, _marqueeEnd);
            draw.AddRectFilled(rMin, rMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.28f, 0.62f, 0.96f, 0.22f)));
            draw.AddRect(rMin, rMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.38f, 0.74f, 1.0f, 0.85f)));
        }

        draw.PopClipRect();

        // Draw Ruler ticks & labels on top
        draw.PushClipRect(canvasOrigin, canvasOrigin + new Vector2(canvasW, rulerH), true);
        for (float t = firstGridT; t <= viewEnd; t += stepSeconds)
        {
            float gx = TimeToX(t);
            if (gx < canvasOrigin.X || gx > canvasOrigin.X + canvasW) continue;
            draw.AddLine(new Vector2(gx, canvasOrigin.Y + 4f), new Vector2(gx, canvasOrigin.Y + rulerH), dimText);
            int frameNum = (int)MathF.Round(t * fpsVal);
            draw.AddText(new Vector2(gx + 3f, canvasOrigin.Y + 3f), textCol, $"{frameNum}f ({t:F2}s)");
        }
        draw.PopClipRect();

        // Playhead needle across ruler and tracks
        float px = TimeToX(state.CurrentTime);
        if (px >= canvasOrigin.X && px <= canvasOrigin.X + canvasW)
        {
            draw.AddLine(new Vector2(px, origin.Y), new Vector2(px, origin.Y + totalH), playheadCol, 2f);
            draw.AddTriangleFilled(
                new Vector2(px - 6f, origin.Y),
                new Vector2(px + 6f, origin.Y),
                new Vector2(px, origin.Y + 11f),
                playheadCol);
        }

        draw.AddRect(origin, origin + new Vector2(totalW, totalH), borderCol);
    }

    private DopeKeyId? HitTestDiamond(AnimationClip clip, Vector2 canvasOrigin, float rulerH, float rowH, Vector2 mouse, Func<float, float> timeToX)
    {
        for (int i = 0; i < clip.Tracks.Count; i++)
        {
            float cy = canvasOrigin.Y + rulerH + (i + 1) * rowH - _scrollY + rowH * 0.5f;
            if (MathF.Abs(mouse.Y - cy) > rowH * 0.5f) continue;

            var track = clip.Tracks[i];
            var times = ClipEditorOps.GetTrackDistinctTimes(track);
            foreach (float t in times)
            {
                float kx = timeToX(t);
                if (MathF.Abs(mouse.X - kx) <= 7f)
                    return new DopeKeyId(track.BonePath, t);
            }
        }
        return null;
    }

    private void SelectKeysInMarquee(
        AnimationClip clip,
        Vector2 canvasOrigin,
        float rulerH,
        float rowH,
        Vector2 p0,
        Vector2 p1,
        Func<float, float> timeToX)
    {
        var min = Vector2.Min(p0, p1);
        var max = Vector2.Max(p0, p1);
        if (Vector2.Distance(min, max) < 4f) return;

        for (int i = 0; i < clip.Tracks.Count; i++)
        {
            float cy = canvasOrigin.Y + rulerH + (i + 1) * rowH - _scrollY + rowH * 0.5f;
            if (cy < min.Y || cy > max.Y) continue;

            var track = clip.Tracks[i];
            foreach (float t in ClipEditorOps.GetTrackDistinctTimes(track))
            {
                float kx = timeToX(t);
                if (kx >= min.X && kx <= max.X)
                    _selectedKeys.Add(new DopeKeyId(track.BonePath, t));
            }
        }
    }

    private void DeleteSelectedKeys(EditorState state)
    {
        var clip = state.ActiveClip;
        if (clip == null || _selectedKeys.Count == 0) return;

        var grouped = _selectedKeys.GroupBy(k => k.BonePath).ToList();
        state.History.RecordClipEdit(clip, "Delete Dope Sheet Keys", () =>
        {
            foreach (var g in grouped)
            {
                var track = clip.FindTrack(g.Key);
                if (track == null) continue;
                ClipEditorOps.DeleteTrackKeysAtTimes(track, g.Select(x => x.Time).ToList());
            }
        });
        _selectedKeys.Clear();
        state.EvaluateCurrentPose();
    }

    private static float ChooseGridStepSeconds(float span, float widthPx)
    {
        float targetTicks = MathF.Max(3f, widthPx / 95f);
        float raw = span / targetTicks;
        float[] steps = [0.05f, 0.1f, 0.2f, 0.25f, 0.5f, 1f, 2f, 5f, 10f];
        foreach (float s in steps)
            if (s >= raw) return s;
        return 10f;
    }
}
