using AnimationEditor.Core.Model;
using Hexa.NET.ImGui;

namespace AnimationEditor.App.Panels;

/// <summary>
/// Manages Animation Events / Markers on the active clip (exports directly to Unity .anim m_Events and .animproj).
/// </summary>
public sealed class EventsPanel
{
    private string _newFuncName = "OnFootstep";
    private string _newStringParam = string.Empty;
    private float _newFloatParam;
    private int _newIntParam;

    public void DrawContent(EditorState state)
    {
        var clip = state.ActiveClip;
        if (clip == null)
        {
            ImGui.TextDisabled("No active animation clip.");
            return;
        }

        ImGui.SetNextItemWidth(140f);
        ImGui.InputTextWithHint("##EvFunc", "Function name", ref _newFuncName, 96);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        ImGui.InputTextWithHint("##EvStr", "String param", ref _newStringParam, 96);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(65f);
        ImGui.DragFloat("Float", ref _newFloatParam, 0.05f);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(55f);
        ImGui.DragInt("Int", ref _newIntParam, 1);
        ImGui.SameLine();

        if (ImGui.Button($"+ Add Event @ {state.CurrentTime:F2}s"))
        {
            float t = state.SnapTimeIfEnabled(state.CurrentTime);
            string fn = string.IsNullOrWhiteSpace(_newFuncName) ? "OnEvent" : _newFuncName.Trim();
            string sp = _newStringParam;
            float fp = _newFloatParam;
            int ip = _newIntParam;
            state.History.RecordClipEdit(clip, $"Add Event {fn}", () =>
            {
                clip.Events.Add(new AnimationEventMarker
                {
                    Time = t,
                    FunctionName = fn,
                    StringParameter = sp,
                    FloatParameter = fp,
                    IntParameter = ip
                });
                clip.Events.Sort((a, b) => a.Time.CompareTo(b.Time));
            });
            state.StatusMessage = $"Added event '{fn}' at {t:F2}s";
        }

        ImGui.Separator();

        if (clip.Events.Count == 0)
        {
            ImGui.TextDisabled("No animation events yet. Events export natively to Unity .anim m_Events.");
            return;
        }

        if (ImGui.BeginTable("##EventsTable", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY))
        {
            ImGui.TableSetupColumn("Time (s)", ImGuiTableColumnFlags.WidthFixed, 90f);
            ImGui.TableSetupColumn("Function Name", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("String Param", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Float", ImGuiTableColumnFlags.WidthFixed, 75f);
            ImGui.TableSetupColumn("Int", ImGuiTableColumnFlags.WidthFixed, 65f);
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 95f);
            ImGui.TableHeadersRow();

            for (int i = 0; i < clip.Events.Count; i++)
            {
                var ev = clip.Events[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                float t = ev.Time;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat("##t", ref t, 0.01f, 0f, MathF.Max(0.1f, clip.Duration), "%.3f"))
                    ev.Time = Math.Clamp(t, 0f, clip.Duration);

                ImGui.TableNextColumn();
                string fn = ev.FunctionName;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##fn", ref fn, 96)) ev.FunctionName = fn;

                ImGui.TableNextColumn();
                string sp = ev.StringParameter;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##sp", ref sp, 96)) ev.StringParameter = sp;

                ImGui.TableNextColumn();
                float fp = ev.FloatParameter;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragFloat("##fp", ref fp, 0.05f)) ev.FloatParameter = fp;

                ImGui.TableNextColumn();
                int ip = ev.IntParameter;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.DragInt("##ip", ref ip, 1)) ev.IntParameter = ip;

                ImGui.TableNextColumn();
                if (ImGui.SmallButton("Go"))
                {
                    state.IsPlaying = false;
                    state.CurrentTime = ev.Time;
                    state.EvaluateCurrentPose();
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("Del"))
                {
                    int removeIdx = i;
                    state.History.RecordClipEdit(clip, "Delete Event", () => clip.Events.RemoveAt(removeIdx));
                    ImGui.PopID();
                    break;
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }
    }
}
