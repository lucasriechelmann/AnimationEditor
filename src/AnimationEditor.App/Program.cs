using System.Numerics;
using AnimationEditor.App;
using AnimationEditor.App.ImGuiHost;
using AnimationEditor.App.Panels;
using AnimationEditor.App.Platform;
using AnimationEditor.Viewport;
using Hexa.NET.ImGui;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

var options = WindowOptions.Default;
options.Size = new Vector2D<int>(1600, 960);
options.Title = "Animation Editor — Engine-Agnostic 3D Animation Studio (.NET 11)";
options.API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.ForwardCompatible, new APIVersion(3, 3));
options.VSync = true;

using var window = Window.Create(options);

GL? gl = null;
IInputContext? input = null;
ImGuiGlController? imgui = null;
ViewportRenderer? viewportRenderer = null;

var state = new EditorState();
var viewportPanel = new ViewportPanel();
var hierarchyPanel = new HierarchyAndClipsPanel();
var inspectorPanel = new InspectorPanel();
var poseAndIkPanel = new PoseAndIkPanel();
var dopeSheetPanel = new DopeSheetPanel();
var curveEditorPanel = new CurveEditorPanel();
var eventsPanel = new EventsPanel();
bool initialDockLayoutBuilt = false;

const string OpenAssetFilter = "All Supported (*.fbx;*.glb;*.gltf;*.dae;*.animproj)\0*.fbx;*.glb;*.gltf;*.dae;*.animproj\0FBX Files (*.fbx)\0*.fbx\0glTF / GLB (*.glb;*.gltf)\0*.glb;*.gltf\0Animation Project (*.animproj)\0*.animproj\0All Files (*.*)\0*.*\0\0";
const string AppendClipFilter = "Animation Clips (*.fbx;*.glb;*.gltf;*.anim)\0*.fbx;*.glb;*.gltf;*.anim\0Unity AnimationClip (*.anim)\0*.anim\0FBX Files (*.fbx)\0*.fbx\0glTF / GLB (*.glb;*.gltf)\0*.glb;*.gltf\0All Files (*.*)\0*.*\0\0";
const string ProjectSaveFilter = "Animation Project (*.animproj)\0*.animproj\0All Files (*.*)\0*.*\0\0";
const string UnityAnimFilter = "Unity AnimationClip (*.anim)\0*.anim\0All Files (*.*)\0*.*\0\0";
const string GltfExportFilter = "Binary glTF (*.glb)\0*.glb\0glTF JSON (*.gltf)\0*.gltf\0All Files (*.*)\0*.*\0\0";
const string FbxExportFilter = "FBX Animation (*.fbx)\0*.fbx\0All Files (*.*)\0*.*\0\0";

void OpenRigDialog()
{
    string? path = NativeFileDialog.OpenFile("Open Rig / Asset / Project", OpenAssetFilter);
    if (string.IsNullOrEmpty(path)) return;
    try
    {
        state.LoadAssetAsNewRig(path);
    }
    catch (Exception ex)
    {
        state.StatusMessage = $"Error opening file: {ex.Message}";
    }
}

void AppendClipDialog()
{
    string? path = NativeFileDialog.OpenFile("Append Animation Clip onto Active Rig", AppendClipFilter);
    if (string.IsNullOrEmpty(path)) return;
    try
    {
        state.AppendClipsFromFile(path);
    }
    catch (Exception ex)
    {
        state.StatusMessage = $"Error appending clip: {ex.Message}";
    }
}

void SaveProjectDialog()
{
    if (state.ActiveRig == null) return;
    string defaultName = $"{state.ActiveRig.Name}.animproj";
    string? path = NativeFileDialog.SaveFile("Save Animation Project", ProjectSaveFilter, "animproj", defaultName);
    if (string.IsNullOrEmpty(path)) return;
    try
    {
        state.SaveProject(path);
    }
    catch (Exception ex)
    {
        state.StatusMessage = $"Save failed: {ex.Message}";
    }
}

void ExportClipDialog(string title, string filter, string ext)
{
    if (state.ActiveRig == null || state.ActiveClip == null)
    {
        state.StatusMessage = "No active clip to export.";
        return;
    }
    string defaultName = $"{state.ActiveClip.Name}.{ext}";
    string? path = NativeFileDialog.SaveFile(title, filter, ext, defaultName);
    if (string.IsNullOrEmpty(path)) return;
    try
    {
        state.ExportActiveClip(path);
    }
    catch (Exception ex)
    {
        state.StatusMessage = $"Export failed: {ex.Message}";
    }
}

window.Load += () =>
{
    gl = window.CreateOpenGL();
    input = window.CreateInput();
    imgui = new ImGuiGlController(gl, window, input);
    viewportRenderer = new ViewportRenderer(gl);

    state.RigChanged += rig => viewportRenderer.SetRig(rig);
    state.LoadInitialSampleOrDefault();
};

window.FileDrop += paths =>
{
    if (paths == null || paths.Length == 0) return;
    try
    {
        foreach (var p in paths)
        {
            string ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext == ".animproj")
            {
                state.LoadProject(p);
            }
            else if (ext == ".anim")
            {
                state.AppendClipsFromFile(p);
            }
            else if (state.ActiveRig == null || state.ActiveRig.Name.Contains("Procedural"))
            {
                state.LoadAssetAsNewRig(p);
            }
            else
            {
                state.AppendClipsFromFile(p);
            }
        }
    }
    catch (Exception ex)
    {
        state.StatusMessage = $"Drop failed: {ex.Message}";
    }
};

window.Update += delta =>
{
    state.UpdatePlayback((float)delta);
};

window.Render += delta =>
{
    if (gl == null || imgui == null || viewportRenderer == null) return;

    float dt = (float)delta;
    gl.ClearColor(0.08f, 0.09f, 0.11f, 1.0f);
    gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

    imgui.NewFrame(dt);

    // Global keyboard shortcuts (when not typing in text fields)
    var io = ImGui.GetIO();
    if (!io.WantTextInput)
    {
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.O)) OpenRigDialog();
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.S))
        {
            if (!string.IsNullOrEmpty(state.LastProjectPath)) state.SaveProject(state.LastProjectPath);
            else SaveProjectDialog();
        }
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.E))
        {
            try { state.QuickReExport(); }
            catch (Exception ex) { state.StatusMessage = $"Re-export failed: {ex.Message}"; }
        }
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z)) state.Undo();
        if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Y)) state.Redo();
        if (ImGui.IsKeyPressed(ImGuiKey.K)) state.KeySelectedBone();
        if (ImGui.IsKeyPressed(ImGuiKey.Space)) state.IsPlaying = !state.IsPlaying;
        if (ImGui.IsKeyPressed(ImGuiKey.Comma)) state.StepFrame(-1);
        if (ImGui.IsKeyPressed(ImGuiKey.Period)) state.StepFrame(1);
    }

    // Main Menu Bar
    if (ImGui.BeginMainMenuBar())
    {
        if (ImGui.BeginMenu("File"))
        {
            if (ImGui.MenuItem("Open Rig / Project...", "Ctrl+O")) OpenRigDialog();
            if (ImGui.MenuItem("Append Clip (.fbx / .glb / .anim)...")) AppendClipDialog();
            ImGui.Separator();
            if (ImGui.MenuItem("Save Project (.animproj)...", "Ctrl+S", false, state.ActiveRig != null)) SaveProjectDialog();
            if (ImGui.BeginMenu("Export Active Clip", state.ActiveRig != null && state.ActiveClip != null))
            {
                if (ImGui.MenuItem("Unity AnimationClip (.anim)..."))
                    ExportClipDialog("Export Unity AnimationClip", UnityAnimFilter, "anim");
                if (ImGui.MenuItem("Universal glTF / GLB (.glb)..."))
                    ExportClipDialog("Export glTF / GLB Animation", GltfExportFilter, "glb");
                if (ImGui.MenuItem("FBX Animation (.fbx)..."))
                    ExportClipDialog("Export FBX Animation", FbxExportFilter, "fbx");
                ImGui.Separator();
                string quickLabel = !string.IsNullOrEmpty(state.LastExportPath)
                    ? $"Quick Re-Export ({Path.GetFileName(state.LastExportPath)})"
                    : "Quick Re-Export (none yet)";
                if (ImGui.MenuItem(quickLabel, "Ctrl+E", false, !string.IsNullOrEmpty(state.LastExportPath)))
                {
                    try { state.QuickReExport(); }
                    catch (Exception ex) { state.StatusMessage = $"Re-export failed: {ex.Message}"; }
                }
                ImGui.EndMenu();
            }
            ImGui.Separator();
            if (ImGui.MenuItem("Load Procedural Test Humanoid")) state.LoadProceduralDefault();
            ImGui.Separator();
            if (ImGui.MenuItem("Exit", "Alt+F4")) window.Close();
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Edit"))
        {
            if (ImGui.MenuItem($"Undo {state.History.NextUndoDescription ?? ""}", "Ctrl+Z", false, state.History.CanUndo))
                state.Undo();
            if (ImGui.MenuItem($"Redo {state.History.NextRedoDescription ?? ""}", "Ctrl+Y", false, state.History.CanRedo))
                state.Redo();
            ImGui.Separator();
            if (ImGui.MenuItem("New Empty Clip")) state.CreateNewClip();
            if (ImGui.MenuItem("Duplicate Active Clip", "", false, state.ActiveClip != null)) state.DuplicateActiveClip();
            if (ImGui.MenuItem("Insert Keyframe (Selected Bone)", "K", false, state.ActiveClip != null && state.SelectedBoneIndex >= 0))
                state.KeySelectedBone();
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Camera"))
        {
            if (ImGui.MenuItem("Frame Selection / Rig", "F")) ViewportPanel.FrameSelection(state, viewportRenderer);
            ImGui.Separator();
            if (ImGui.MenuItem("Perspective")) viewportRenderer.Camera.SetPresetPerspective();
            if (ImGui.MenuItem("Front")) viewportRenderer.Camera.SetPresetFront();
            if (ImGui.MenuItem("Side")) viewportRenderer.Camera.SetPresetSide();
            if (ImGui.MenuItem("Back")) viewportRenderer.Camera.SetPresetBack();
            if (ImGui.MenuItem("Top")) viewportRenderer.Camera.SetPresetTop();
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Playback"))
        {
            if (ImGui.MenuItem(state.IsPlaying ? "Pause" : "Play", "Space")) state.IsPlaying = !state.IsPlaying;
            if (ImGui.MenuItem("Previous Frame", ",")) state.StepFrame(-1);
            if (ImGui.MenuItem("Next Frame", ".")) state.StepFrame(1);
            ImGui.Separator();
            bool lockXZ = state.LockRootMotionXZ;
            if (ImGui.MenuItem("Lock Root Motion XZ", "", ref lockXZ))
            {
                state.LockRootMotionXZ = lockXZ;
                state.EvaluateCurrentPose();
            }
            bool ghost = state.RenderOptions.OnionSkinEnabled;
            if (ImGui.MenuItem("Onion Skinning / Ghosting", "", ref ghost))
                state.RenderOptions.OnionSkinEnabled = ghost;
            ImGui.EndMenu();
        }

        // Right-aligned status summary in menu bar
        string status = $"{state.StatusMessage}   |   {io.Framerate:F0} FPS";
        float textW = ImGui.CalcTextSize(status).X;
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX() + 20f, ImGui.GetWindowWidth() - textW - 14f));
        ImGui.TextDisabled(status);
        ImGui.EndMainMenuBar();
    }

    // Full-window DockSpace
    uint dockspaceId = ImGui.DockSpaceOverViewport(0, ImGui.GetMainViewport(), ImGuiDockNodeFlags.None);
    if (!initialDockLayoutBuilt)
    {
        initialDockLayoutBuilt = true;
        BuildDefaultDockLayout(dockspaceId);
    }

    // Draw Studio Panels
    viewportPanel.Draw(state, viewportRenderer, dt);
    hierarchyPanel.Draw(state, AppendClipDialog);
    inspectorPanel.Draw(state);
    poseAndIkPanel.Draw(state);

    if (ImGui.Begin("Timeline & Curves"))
    {
        if (ImGui.BeginTabBar("##TimelineTabs"))
        {
            if (ImGui.BeginTabItem("Dope Sheet"))
            {
                dopeSheetPanel.DrawContent(state);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Curve Editor"))
            {
                curveEditorPanel.DrawContent(state);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem($"Events ({state.ActiveClip?.Events.Count ?? 0})"))
            {
                eventsPanel.DrawContent(state);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
    }
    ImGui.End();

    imgui.Render();
};

window.Closing += () =>
{
    viewportRenderer?.Dispose();
    imgui?.Dispose();
    input?.Dispose();
    gl?.Dispose();
};

window.Run();

static unsafe void BuildDefaultDockLayout(uint dockspaceId)
{
    // Configure crisp initial studio split if no saved imgui.ini layout exists
    if (File.Exists("imgui.ini")) return;

    ImGuiP.DockBuilderRemoveNode(dockspaceId);
    ImGuiP.DockBuilderAddNode(dockspaceId, ImGuiDockNodeFlags.None);
    ImGuiP.DockBuilderSetNodeSize(dockspaceId, ImGui.GetMainViewport().Size);

    uint mainId = dockspaceId;
    uint bottomId = ImGuiP.DockBuilderSplitNode(mainId, ImGuiDir.Down, 0.24f, null, &mainId);
    uint leftId = ImGuiP.DockBuilderSplitNode(mainId, ImGuiDir.Left, 0.20f, null, &mainId);
    uint rightId = ImGuiP.DockBuilderSplitNode(mainId, ImGuiDir.Right, 0.22f, null, &mainId);

    ImGuiP.DockBuilderDockWindow("Clips & Hierarchy", leftId);
    ImGuiP.DockBuilderDockWindow("3D Viewport", mainId);
    ImGuiP.DockBuilderDockWindow("Inspector", rightId);
    ImGuiP.DockBuilderDockWindow("Pose & IK", rightId);
    ImGuiP.DockBuilderDockWindow("Timeline & Curves", bottomId);
    ImGuiP.DockBuilderFinish(dockspaceId);
}
