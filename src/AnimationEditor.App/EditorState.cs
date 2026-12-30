using System.Numerics;
using AnimationEditor.App.Platform;
using AnimationEditor.Core.Commands;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using AnimationEditor.Core.Posing;
using AnimationEditor.Core.Rigging;
using AnimationEditor.IO;
using AnimationEditor.IO.Project;
using AnimationEditor.Viewport;

namespace AnimationEditor.App;

public enum PlaybackLoopMode
{
    Loop,
    Once,
    PingPong
}

public enum GizmoToolMode
{
    Select,
    Translate,
    Rotate,
    Scale
}

public enum GizmoCoordinateSpace
{
    Local,
    World
}

/// <summary>
/// Central application state for active rig, loaded clips, playback controls, selection, and viewport options.
/// </summary>
public sealed class EditorState
{
    private readonly AssetImportService _importer = new();
    private readonly AssetExportService _exporter = new();
    private int _pingPongDirection = 1;

    public string? LastProjectPath { get; private set; }
    public string? LastExportPath { get; private set; }
    public UserPreferences Preferences { get; } = UserPreferences.Load();

    public CommandHistory History { get; } = new();
    public bool AutoKeyEnabled { get; set; } = false;
    public bool SnapToFrame { get; set; } = true;
    public TangentMode DefaultTangentMode { get; set; } = TangentMode.Auto;

    // Shared timeline viewport window (seconds) kept in sync between Dope Sheet and Curve Editor
    public float ViewStartTime { get; set; } = 0f;
    public float ViewEndTime { get; set; } = 2.0f;

    // Posing, Gizmo, IK & Pose Library state
    public GizmoToolMode GizmoTool { get; set; } = GizmoToolMode.Rotate;
    public GizmoCoordinateSpace GizmoSpace { get; set; } = GizmoCoordinateSpace.Local;
    public List<IkPin> IkPins { get; } = new();
    public int SelectedIkPinIndex { get; set; } = -1;
    public bool EditingIkPole { get; set; } = false;
    public bool SolveIkLiveOnPlayback { get; set; } = true;

    public PoseSnapshot? CopiedPose { get; set; }
    public List<PoseSnapshot> PoseLibrary { get; } = new();

    // Props, Foot-Slide Analysis, and Clip Crossfade Transition Sequencer
    public List<PropAttachment> AttachedProps { get; } = new();
    public List<FootSlideFrame> LastFootSlideAnalysis { get; } = new();
    public int AnalyzedFootBoneIndex { get; set; } = -1;

    public List<TransitionSegment> TransitionQueue { get; } = new();
    public bool IsPlayingTransitionSequence { get; set; } = false;
    public int TransitionCurrentSegment { get; set; } = 0;
    public float TransitionSegmentTime { get; set; } = 0f;

    public Rig? ActiveRig { get; private set; }
    public PoseState? CurrentPose { get; private set; }
    public List<AnimationClip> Clips { get; } = new();
    public int ActiveClipIndex { get; set; } = -1;

    public AnimationClip? ActiveClip =>
        ActiveClipIndex >= 0 && ActiveClipIndex < Clips.Count ? Clips[ActiveClipIndex] : null;

    public int SelectedBoneIndex { get; set; } = -1;
    public string BoneSearchFilter { get; set; } = string.Empty;

    // Playback state
    public bool IsPlaying { get; set; } = true;
    public float CurrentTime { get; set; } = 0f;
    public float PlaybackSpeed { get; set; } = 1.0f;
    public PlaybackLoopMode LoopMode { get; set; } = PlaybackLoopMode.Loop;
    public bool LockRootMotionXZ { get; set; } = true;
    public bool LockRootMotionY { get; set; } = false;

    public ViewportRenderOptions RenderOptions { get; } = new();

    public string StatusMessage { get; set; } = "Ready";
    public List<string> RecentWarnings { get; } = new();

    public event Action<Rig?>? RigChanged;

    public PoseEvaluationOptions EvaluationOptions => new(LockRootMotionXZ, LockRootMotionY);

    public void LoadInitialSampleOrDefault()
    {
        // Auto-load sample FBX directory if present so the user sees their animations immediately!
        string? fbxDir = FindSampleFbxDirectory();
        if (fbxDir != null)
        {
            var files = Directory.EnumerateFiles(fbxDir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (files.Length > 0)
            {
                try
                {
                    LoadAssetAsNewRig(files[0]);
                    for (int i = 1; i < files.Length; i++)
                    {
                        AppendClipsFromFile(files[i]);
                    }
                    StatusMessage = $"Auto-loaded {files.Length} sample FBX files from {fbxDir}";
                    return;
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Sample load warning: {ex.Message}";
                }
            }
        }

        LoadProceduralDefault();
    }

    public void LoadProceduralDefault()
    {
        var (rig, clip) = ProceduralRigFactory.CreateDefaultHumanoid();
        ActiveRig = rig;
        CurrentPose = new PoseState(rig.Bones.Count);
        Clips.Clear();
        Clips.Add(clip);
        ActiveClipIndex = 0;
        SelectedBoneIndex = rig.RootMotionBoneIndex;
        CurrentTime = 0f;
        IsPlaying = true;
        EvaluateCurrentPose();
        RigChanged?.Invoke(ActiveRig);
        StatusMessage = "Loaded procedural default humanoid rig.";
    }

    public void LoadAssetAsNewRig(string filePath)
    {
        if (Path.GetExtension(filePath).Equals(".animproj", StringComparison.OrdinalIgnoreCase))
        {
            LoadProject(filePath);
            return;
        }

        var result = _importer.Import(filePath);
        if (result.Rig == null || result.Rig.Bones.Count == 0)
            throw new InvalidDataException($"No skeleton or rig found in '{Path.GetFileName(filePath)}'.");

        ActiveRig = result.Rig;
        CurrentPose = new PoseState(ActiveRig.Bones.Count);
        Clips.Clear();
        Clips.AddRange(result.Clips);
        ActiveClipIndex = Clips.Count > 0 ? 0 : -1;
        SelectedBoneIndex = ActiveRig.RootMotionBoneIndex;
        CurrentTime = 0f;
        _pingPongDirection = 1;
        IkPins.Clear();
        SelectedIkPinIndex = -1;
        PoseLibrary.Clear();
        AttachedProps.Clear();
        LastFootSlideAnalysis.Clear();
        TransitionQueue.Clear();
        IsPlayingTransitionSequence = false;
        History.Clear();
        FrameTimelineToActiveClip();
        RecentWarnings.Clear();
        RecentWarnings.AddRange(result.Warnings);

        EvaluateCurrentPose();
        RigChanged?.Invoke(ActiveRig);
        Preferences.AddRecentFile(filePath);
        StatusMessage = $"Loaded rig '{ActiveRig.Name}' ({ActiveRig.Bones.Count} bones, {ActiveRig.Meshes.Count} meshes, {Clips.Count} clip(s))";
    }

    public void AppendClipsFromFile(string filePath)
    {
        if (ActiveRig == null)
        {
            LoadAssetAsNewRig(filePath);
            return;
        }

        var result = _importer.Import(filePath);
        if (result.Clips.Count == 0)
        {
            StatusMessage = $"No animation clips found in '{Path.GetFileName(filePath)}'.";
            return;
        }

        int firstNewIdx = Clips.Count;
        foreach (var clip in result.Clips)
        {
            Clips.Add(clip);
        }

        ActiveClipIndex = firstNewIdx;
        CurrentTime = 0f;
        _pingPongDirection = 1;
        EvaluateCurrentPose();
        StatusMessage = $"Appended {result.Clips.Count} clip(s) from '{Path.GetFileName(filePath)}'.";
    }

    public void SaveProject(string filePath)
    {
        if (ActiveRig == null) throw new InvalidOperationException("No active rig to save.");
        AnimProjectCodec.Save(filePath, ActiveRig, Clips, ActiveClipIndex);
        LastProjectPath = filePath;
        Preferences.AddRecentFile(filePath);
        StatusMessage = $"Saved project '{Path.GetFileName(filePath)}'.";
    }

    public void LoadProject(string filePath)
    {
        var (rig, clips, activeIdx) = AnimProjectCodec.Load(filePath);
        ActiveRig = rig;
        CurrentPose = new PoseState(rig.Bones.Count);
        Clips.Clear();
        Clips.AddRange(clips);
        ActiveClipIndex = activeIdx >= 0 && activeIdx < Clips.Count ? activeIdx : (Clips.Count > 0 ? 0 : -1);
        SelectedBoneIndex = rig.RootMotionBoneIndex;
        CurrentTime = 0f;
        LastProjectPath = filePath;
        EvaluateCurrentPose();
        RigChanged?.Invoke(ActiveRig);
        Preferences.AddRecentFile(filePath);
        StatusMessage = $"Loaded project '{Path.GetFileName(filePath)}' ({rig.Bones.Count} bones, {Clips.Count} clip(s)).";
    }

    public void ExportActiveClip(string filePath)
    {
        if (ActiveRig == null || ActiveClip == null)
            throw new InvalidOperationException("Load a rig and animation clip before exporting.");

        _exporter.Export(ActiveRig, ActiveClip, filePath);
        LastExportPath = filePath;
        StatusMessage = $"Exported '{ActiveClip.Name}' -> {Path.GetFileName(filePath)}";
    }

    public void QuickReExport()
    {
        if (string.IsNullOrEmpty(LastExportPath))
        {
            StatusMessage = "No previous export target yet. Use File -> Export first.";
            return;
        }
        ExportActiveClip(LastExportPath);
    }

    public void SelectClip(int index)
    {
        if (index < 0 || index >= Clips.Count) return;
        ActiveClipIndex = index;
        CurrentTime = 0f;
        _pingPongDirection = 1;
        FrameTimelineToActiveClip();
        EvaluateCurrentPose();
    }

    public void FrameTimelineToActiveClip()
    {
        float dur = ActiveClip != null && ActiveClip.Duration > 0.05f ? ActiveClip.Duration : 2.0f;
        ViewStartTime = -dur * 0.02f;
        ViewEndTime = dur * 1.04f;
    }

    public void CreateNewClip(string? name = null, float duration = 2.0f, float fps = 30f)
    {
        string clipName = name ?? $"NewClip_{Clips.Count + 1}";
        var clip = ClipEditorOps.CreateNewClip(clipName, duration, fps);
        Clips.Add(clip);
        ActiveClipIndex = Clips.Count - 1;
        CurrentTime = 0f;
        IsPlaying = false;
        History.Clear();
        FrameTimelineToActiveClip();
        EvaluateCurrentPose();
        StatusMessage = $"Created new empty clip '{clip.Name}' ({duration:F1}s @ {fps:F0}fps).";
    }

    public void DuplicateActiveClip()
    {
        if (ActiveClip == null) return;
        var clone = ActiveClip.Clone();
        clone.Name = $"{ActiveClip.Name}_Copy";
        Clips.Add(clone);
        ActiveClipIndex = Clips.Count - 1;
        CurrentTime = 0f;
        FrameTimelineToActiveClip();
        EvaluateCurrentPose();
        StatusMessage = $"Duplicated clip -> '{clone.Name}'.";
    }

    public void KeySelectedBone()
    {
        if (ActiveRig == null || ActiveClip == null || CurrentPose == null) return;
        if (SelectedBoneIndex < 0 || SelectedBoneIndex >= ActiveRig.Bones.Count) return;

        int idx = SelectedBoneIndex;
        var bone = ActiveRig.Bones[idx];
        float t = SnapTimeIfEnabled(CurrentTime);
        var pos = CurrentPose.LocalPositions[idx];
        var rot = CurrentPose.LocalRotations[idx];
        var scale = CurrentPose.LocalScales[idx];

        History.RecordClipEdit(ActiveClip, $"Key {bone.Name} @ {t:F2}s", () =>
        {
            ClipEditorOps.KeyBoneTransform(ActiveClip, bone, t, pos, rot, scale, DefaultTangentMode);
        });
        EvaluateCurrentPose();
        StatusMessage = $"Keyed '{bone.Name}' at {t:F3}s";
    }

    public void SetBoneLocalTransformLive(int boneIndex, Vector3 pos, Quaternion rot, Vector3 scale, bool recordKeyIfAutoKey = true)
    {
        if (ActiveRig == null || CurrentPose == null || boneIndex < 0 || boneIndex >= ActiveRig.Bones.Count) return;

        CurrentPose.LocalPositions[boneIndex] = pos;
        CurrentPose.LocalRotations[boneIndex] = Quaternion.Normalize(rot);
        CurrentPose.LocalScales[boneIndex] = scale;
        PoseEvaluator.ComputeMatrices(ActiveRig, CurrentPose);

        if (recordKeyIfAutoKey && AutoKeyEnabled && ActiveClip != null)
        {
            float t = SnapTimeIfEnabled(CurrentTime);
            ClipEditorOps.KeyBoneTransform(ActiveClip, ActiveRig.Bones[boneIndex], t, pos, rot, scale, DefaultTangentMode);
        }
    }

    public float SnapTimeIfEnabled(float t)
    {
        if (!SnapToFrame || ActiveClip == null) return MathF.Max(0f, t);
        float fps = ActiveClip.SampleRate > 1f ? ActiveClip.SampleRate : 30f;
        return MathF.Max(0f, MathF.Round(t * fps) / fps);
    }

    public void Undo()
    {
        if (History.Undo())
        {
            EvaluateCurrentPose();
            StatusMessage = "Undo";
        }
    }

    public void Redo()
    {
        if (History.Redo())
        {
            EvaluateCurrentPose();
            StatusMessage = "Redo";
        }
    }

    public void StepFrame(int deltaFrames)
    {
        var clip = ActiveClip;
        if (clip == null || clip.Duration <= 1e-5f) return;

        IsPlaying = false;
        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
        float step = deltaFrames / fps;
        float next = CurrentTime + step;
        if (LoopMode == PlaybackLoopMode.Loop)
        {
            next %= clip.Duration;
            if (next < 0f) next += clip.Duration;
        }
        else
        {
            next = Math.Clamp(next, 0f, clip.Duration);
        }
        CurrentTime = next;
        EvaluateCurrentPose();
    }

    public void UpdatePlayback(float dt)
    {
        if (IsPlayingTransitionSequence && ActiveRig != null && CurrentPose != null && TransitionQueue.Count >= 2)
        {
            UpdateTransitionSequencePlayback(dt);
            return;
        }

        var clip = ActiveClip;
        if (IsPlaying && clip != null && clip.Duration > 1e-5f)
        {
            float delta = dt * PlaybackSpeed * (LoopMode == PlaybackLoopMode.PingPong ? _pingPongDirection : 1);
            CurrentTime += delta;

            switch (LoopMode)
            {
                case PlaybackLoopMode.Loop:
                    CurrentTime %= clip.Duration;
                    if (CurrentTime < 0f) CurrentTime += clip.Duration;
                    break;

                case PlaybackLoopMode.Once:
                    if (CurrentTime >= clip.Duration)
                    {
                        CurrentTime = clip.Duration;
                        IsPlaying = false;
                    }
                    else if (CurrentTime < 0f)
                    {
                        CurrentTime = 0f;
                        IsPlaying = false;
                    }
                    break;

                case PlaybackLoopMode.PingPong:
                    if (CurrentTime >= clip.Duration)
                    {
                        CurrentTime = clip.Duration;
                        _pingPongDirection = -1;
                    }
                    else if (CurrentTime <= 0f)
                    {
                        CurrentTime = 0f;
                        _pingPongDirection = 1;
                    }
                    break;
            }

            EvaluateCurrentPose();
        }
    }

    public void EvaluateCurrentPose()
    {
        if (ActiveRig == null || CurrentPose == null) return;
        PoseEvaluator.Evaluate(ActiveRig, ActiveClip, CurrentTime, CurrentPose, EvaluationOptions);
        if (SolveIkLiveOnPlayback && IkPins.Count > 0)
        {
            foreach (var pin in IkPins)
            {
                if (pin.Enabled) IkSolver.SolvePin(ActiveRig, CurrentPose, pin);
            }
        }
    }

    public void AddIkPinForSelectedBone(IkSolverType solverType, int chainLength = 3)
    {
        if (ActiveRig == null || CurrentPose == null) return;
        if (SelectedBoneIndex < 0 || SelectedBoneIndex >= ActiveRig.Bones.Count)
        {
            StatusMessage = "Select a limb end bone (e.g., Hand or Foot) before adding an IK Pin.";
            return;
        }

        var bone = ActiveRig.Bones[SelectedBoneIndex];
        if (bone.ParentIndex < 0 || ActiveRig.Bones[bone.ParentIndex].ParentIndex < 0)
        {
            StatusMessage = $"Bone '{bone.Name}' needs at least 2 parent bones for IK.";
            return;
        }

        var pin = new IkPin
        {
            Name = $"{bone.Name} ({solverType})",
            SolverType = solverType,
            EndBoneIndex = SelectedBoneIndex,
            ChainLength = Math.Clamp(chainLength, 3, 10),
            TargetPosition = CurrentPose.WorldMatrices[SelectedBoneIndex].Translation,
            PolePosition = IkSolver.ComputeDefaultPolePosition(ActiveRig, CurrentPose, SelectedBoneIndex),
            UsePoleTarget = solverType == IkSolverType.TwoBone,
            Enabled = true
        };
        IkPins.Add(pin);
        SelectedIkPinIndex = IkPins.Count - 1;
        EditingIkPole = false;
        GizmoTool = GizmoToolMode.Translate;
        StatusMessage = $"Added {solverType} IK Pin on '{bone.Name}'. Drag gizmo to pose!";
    }

    public void SolveSingleIkPinLive(IkPin pin)
    {
        if (ActiveRig == null || CurrentPose == null) return;
        int[] modified = IkSolver.SolvePin(ActiveRig, CurrentPose, pin);
        if (AutoKeyEnabled && ActiveClip != null)
        {
            float t = SnapTimeIfEnabled(CurrentTime);
            foreach (int bi in modified)
            {
                ClipEditorOps.KeyBoneRotation(ActiveClip, ActiveRig.Bones[bi], t, CurrentPose.LocalRotations[bi], DefaultTangentMode);
            }
        }
    }

    public void BakeActiveIkPinsToFk()
    {
        if (ActiveRig == null || ActiveClip == null || IkPins.Count == 0) return;
        History.RecordClipEdit(ActiveClip, "Bake IK Pins to FK", () =>
        {
            IkSolver.BakePinsToFk(ActiveRig, ActiveClip, IkPins, EvaluationOptions, DefaultTangentMode);
        });
        foreach (var pin in IkPins) pin.Enabled = false;
        EvaluateCurrentPose();
        StatusMessage = "Baked active IK pins into FK keyframes across clip.";
    }

    public void ApplyPoseMirror(MirrorDirection direction)
    {
        if (ActiveRig == null || CurrentPose == null) return;
        PoseMirror.ApplyMirror(ActiveRig, CurrentPose, direction);
        if (AutoKeyEnabled && ActiveClip != null)
        {
            KeyAllBones();
        }
        StatusMessage = $"Applied Pose Mirror ({direction}).";
    }

    public void KeyAllBones()
    {
        if (ActiveRig == null || ActiveClip == null || CurrentPose == null) return;
        float t = SnapTimeIfEnabled(CurrentTime);
        History.RecordClipEdit(ActiveClip, $"Key All Bones @ {t:F2}s", () =>
        {
            for (int i = 0; i < ActiveRig.Bones.Count; i++)
            {
                if (i == 0 && ActiveRig.Bones[0].Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase)) continue;
                ClipEditorOps.KeyBoneTransform(
                    ActiveClip,
                    ActiveRig.Bones[i],
                    t,
                    CurrentPose.LocalPositions[i],
                    CurrentPose.LocalRotations[i],
                    CurrentPose.LocalScales[i],
                    DefaultTangentMode);
            }
        });
        StatusMessage = $"Keyed all bones at {t:F3}s";
    }

    public void ResetAllBonesToBind()
    {
        if (ActiveRig == null || CurrentPose == null) return;
        PoseEvaluator.Evaluate(ActiveRig, null, 0f, CurrentPose);
        if (AutoKeyEnabled && ActiveClip != null) KeyAllBones();
        StatusMessage = "Reset pose to Bind Pose.";
    }

    public void CopyCurrentPose()
    {
        if (CurrentPose == null) return;
        CopiedPose = PoseSnapshot.Capture("Clipboard Pose", CurrentPose);
        StatusMessage = "Copied current pose to clipboard.";
    }

    public void PasteCopiedPose(float blend = 1.0f)
    {
        if (ActiveRig == null || CurrentPose == null || CopiedPose == null) return;
        CopiedPose.Apply(ActiveRig, CurrentPose, blend);
        if (AutoKeyEnabled && ActiveClip != null) KeyAllBones();
        StatusMessage = "Pasted pose from clipboard.";
    }

    public void SavePoseToLibrary(string name)
    {
        if (CurrentPose == null) return;
        string finalName = string.IsNullOrWhiteSpace(name) ? $"Pose {PoseLibrary.Count + 1}" : name.Trim();
        PoseLibrary.Add(PoseSnapshot.Capture(finalName, CurrentPose));
        StatusMessage = $"Saved '{finalName}' to Pose Library.";
    }

    public void ApplyLibraryPose(PoseSnapshot snapshot, float blend = 1.0f)
    {
        if (ActiveRig == null || CurrentPose == null) return;
        snapshot.Apply(ActiveRig, CurrentPose, blend);
        if (AutoKeyEnabled && ActiveClip != null) KeyAllBones();
        StatusMessage = $"Applied pose '{snapshot.Name}' ({blend * 100f:F0}%).";
    }

    private void UpdateTransitionSequencePlayback(float dt)
    {
        if (ActiveRig == null || CurrentPose == null || TransitionQueue.Count == 0)
        {
            IsPlayingTransitionSequence = false;
            return;
        }

        TransitionCurrentSegment %= TransitionQueue.Count;
        var curSeg = TransitionQueue[TransitionCurrentSegment];
        var nextSeg = TransitionQueue[(TransitionCurrentSegment + 1) % TransitionQueue.Count];
        if (curSeg.ClipIndex < 0 || curSeg.ClipIndex >= Clips.Count || nextSeg.ClipIndex < 0 || nextSeg.ClipIndex >= Clips.Count)
        {
            IsPlayingTransitionSequence = false;
            return;
        }

        var clipA = Clips[curSeg.ClipIndex];
        var clipB = Clips[nextSeg.ClipIndex];
        float durA = MathF.Max(0.1f, clipA.Duration);
        float fadeDur = Math.Clamp(curSeg.CrossfadeDuration, 0.02f, durA * 0.5f);

        TransitionSegmentTime += dt * PlaybackSpeed;
        if (TransitionSegmentTime >= durA)
        {
            TransitionSegmentTime -= durA;
            TransitionCurrentSegment = (TransitionCurrentSegment + 1) % TransitionQueue.Count;
            curSeg = TransitionQueue[TransitionCurrentSegment];
            nextSeg = TransitionQueue[(TransitionCurrentSegment + 1) % TransitionQueue.Count];
            clipA = Clips[curSeg.ClipIndex];
            clipB = Clips[nextSeg.ClipIndex];
            durA = MathF.Max(0.1f, clipA.Duration);
            fadeDur = Math.Clamp(curSeg.CrossfadeDuration, 0.02f, durA * 0.5f);
        }

        float fadeStart = durA - fadeDur;
        if (TransitionSegmentTime >= fadeStart)
        {
            float alpha = (TransitionSegmentTime - fadeStart) / fadeDur;
            float timeB = Math.Clamp(TransitionSegmentTime - fadeStart, 0f, clipB.Duration);
            ClipBlender.EvaluateCrossfade(ActiveRig, clipA, TransitionSegmentTime, clipB, timeB, alpha, CurrentPose, EvaluationOptions);
        }
        else
        {
            PoseEvaluator.Evaluate(ActiveRig, clipA, TransitionSegmentTime, CurrentPose, EvaluationOptions);
        }

        ActiveClipIndex = curSeg.ClipIndex;
        CurrentTime = TransitionSegmentTime;
    }

    public int CountMatchedTracks(AnimationClip clip)
    {
        if (ActiveRig == null) return 0;
        int matched = 0;
        foreach (var t in clip.Tracks)
        {
            if (ActiveRig.ResolveBoneIndex(t.BonePath) >= 0) matched++;
        }
        return matched;
    }

    private static string? FindSampleFbxDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Fbx");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        string cwd = Path.Combine(Directory.GetCurrentDirectory(), "Fbx");
        return Directory.Exists(cwd) ? cwd : null;
    }
}
