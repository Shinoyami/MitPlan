using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>Every logged pull of every fight, to copy into the preset sheet.</summary>
public sealed class TimelinesTab(PullRecorder recorder, Func<uint, Duty?> duty, Action drawLogging)
{
    private List<(SavedPull Pull, string Fight)> pulls = [];
    private int? listed;
    private string search = "", message = "";
    private bool bad;
    private (SavedPull Pull, string Fight, Task<PullLog> Log)? copying;

    public void Draw()
    {
        TakeCopy();
        if (listed != recorder.Saved)
            (pulls, listed) = ([.. recorder.List().Select(x => (x, duty(x.Cfc)?.Name ?? $"Duty {x.Cfc}"))], recorder.Saved);
        drawLogging();
        ImGui.Separator();
        Widgets.Header("How to use a timeline in the preset");
        Widgets.Wrapped("1. Press Copy on a timeline.\n" +
                        "2. In your copy of the preset, click the first cell below \"Phase\" (A4, the one that says P1).\n" +
                        "3. Paste with Ctrl+V. It fills in Phase, Time, Last hit and Mechanic, so you only have to add the mits.");
        if (ImGui.Button("Open the preset"))
            Dalamud.Utility.Util.OpenLink(Downloads.Preset);
        ImGui.SameLine();
        if (ImGui.Button("Open the folder"))
        {
            Directory.CreateDirectory(recorder.Folder);
            Dalamud.Utility.Util.OpenLink(recorder.Folder);
        }
        Widgets.Tip("Timelines are saved on your PC, the last 60 of each fight.");
        if (message.Length > 0)
            Widgets.Text(bad ? Widgets.Now : Widgets.Good, message);
        Widgets.Header("Timelines");
        if (pulls.Count == 0)
        {
            Widgets.Wrapped("No timelines yet. Press \"Start logging\" and pull a boss. Every pull longer than 10 seconds shows up here once it is over.");
            return;
        }
        ImGui.SetNextItemWidth(Widgets.Px(300));
        ImGui.InputTextWithHint("##search", "Search fight", ref search, 80);
        if (!ImGui.BeginTable("##timelines", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Fight", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Recorded", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(130));
        ImGui.TableSetupColumn("Length", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(60));
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(60));
        ImGui.TableHeadersRow();
        foreach (var (pull, fight) in pulls.Where(x => x.Fight.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            ImGui.PushID(pull.Path);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Widgets.Wrapped(fight);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{pull.Started:d MMM yyyy HH:mm}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Widgets.Clock(pull.Length));
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(copying != null);
            if (ImGui.SmallButton("Copy"))
                copying = (pull, fight, PullRecorder.Load(pull));
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void TakeCopy()
    {
        if (copying is not { Log.IsCompleted: true } done)
            return;
        copying = null;
        if (!done.Log.IsCompletedSuccessfully)
        {
            (message, bad) = ("Could not read this timeline: " + done.Log.Exception?.GetBaseException().Message, true);
            return;
        }
        var (text, mechanics) = done.Log.Result.ForPreset();
        if (mechanics == 0)
        {
            (message, bad) = ("The enemies did nothing in that pull, so there is nothing to copy.", true);
            return;
        }
        ImGui.SetClipboardText(text);
        (message, bad) = ($"Copied {mechanics} mechanic{(mechanics == 1 ? "" : "s")} of {done.Fight}. Now click the first cell below \"Phase\" in the preset and paste.", false);
    }
}
