using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>Every logged pull of every fight, and the timelines cactbot and BossMod Reborn have, to copy into the preset sheet.</summary>
public sealed class TimelinesTab(PullRecorder recorder, Downloads downloads, Func<uint, Duty?> duty, Action drawLogging)
{
    private List<(SavedPull Pull, string Fight)> pulls = [];
    private int? listed;
    private string search = "", message = "", cactbotSearch = "", bossModSearch = "";
    private bool bad;
    private Task<List<(string Name, string Path)>>? cactbot, bossMod;
    private (string Fight, Task<Copied> Work)? copying;

    /// <summary>What goes into the clipboard, and what there is to know about it.</summary>
    private sealed record Copied(string Text, int Mechanics, string Note);

    public void Draw()
    {
        TakeCopy();
        if (listed != recorder.Saved)
            (pulls, listed) = ([.. recorder.List().Select(x => (x, duty(x.Cfc)?.Name ?? $"Duty {x.Cfc}"))], recorder.Saved);
        drawLogging();
        ImGui.Separator();
        Widgets.Header("How to use a timeline in the preset");
        Widgets.Wrapped("1. Press Copy on a recorded timeline, or pick one from GitHub, which copies it.\n" +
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
        {
            ImGui.PushStyleColor(ImGuiCol.Text, bad ? Widgets.Now : Widgets.Good);
            Widgets.Wrapped(message);
            ImGui.PopStyleColor();
        }
        Widgets.Header("Timelines from GitHub");
        if (Pick("cactbot", "Search, such as r9s", ref cactbot, ref cactbotSearch) is { } file)
            copying = (file.Name, Cactbot(file.Path));
        ImGui.SameLine();
        if (Pick("BMR", "Search, such as m9s or fru", ref bossMod, ref bossModSearch) is { } module)
            copying = (module.Name[(module.Name.LastIndexOf('/') + 1)..].Trim(), BossMod(module.Path));
        Widgets.Header("Recorded timelines");
        if (pulls.Count == 0)
        {
            Widgets.Wrapped("No recorded timelines yet. Press \"Start logging\" and pull a boss. Every pull longer than 10 seconds shows up here once it is over.");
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
                copying = (fight, Recorded(pull));
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>A list that is only fetched once it is opened. Gives the file that was clicked.</summary>
    private (string Name, string Path)? Pick(string source, string hint, ref Task<List<(string Name, string Path)>>? files, ref string filter)
    {
        (string, string)? picked = null;
        ImGui.SetNextItemWidth(Widgets.Px(300));
        ImGui.BeginDisabled(copying != null);
        if (ImGui.BeginCombo($"##{source}", copying != null ? "Copying..." : $"Pick from {source} GitHub...", ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.IsWindowAppearing())
            {
                filter = "";
                ImGui.SetKeyboardFocusHere();
                // Another try, if the last one did not work.
                if (files is null or { IsCompleted: true, IsCompletedSuccessfully: false })
                    files = source == "BMR" ? downloads.BossModFiles() : CactbotFiles();
            }
            ImGui.InputTextWithHint("##filter", hint, ref filter, 60);
            if (files is { IsCompletedSuccessfully: true })
            {
                var text = filter;
                foreach (var file in files.Result.Where(x => BossModTimeline.Finds(x.Name, text)))
                    if (ImGui.Selectable(file.Name))
                        picked = file;
            }
            else if (files is { IsCompleted: true })
                Widgets.Text(Widgets.Now, "Could not reach GitHub: " + files.Exception?.GetBaseException().Message);
            else
                Widgets.Text(Widgets.Dim, "Reading the list...");
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        return picked;
    }

    private async Task<List<(string Name, string Path)>> CactbotFiles() => [.. (await downloads.CactbotFiles()).Select(x => (x, x))];

    private static async Task<Copied> Recorded(SavedPull pull)
    {
        var (text, mechanics) = (await PullRecorder.Load(pull)).ForPreset();
        return new Copied(text, mechanics, "The enemies did nothing in that pull, so there is nothing to copy.");
    }

    private async Task<Copied> Cactbot(string file)
    {
        var phases = PresetText.FromCactbot(await downloads.CactbotText(file));
        return new Copied(PresetText.Write(phases), phases.Sum(x => x.Rows.Count), "Cactbot has no mechanics in this timeline.");
    }

    private async Task<Copied> BossMod(string path)
    {
        var (phases, forked) = await downloads.BossModFight(path);
        var count = phases.Sum(x => x.Rows.Count);
        var note = count == 0 ? "BMR has no timings for this fight yet." : (forked ? "\nThis fight can go in more than one order. This is the first one BMR has." : "") +
            "\nBMR's times can be some seconds off late in a phase, so check them in a pull." + (phases.Count > 1 ? " It does not know when a phase begins, so the start of each phase is a guess." : "");
        return new Copied(PresetText.Write(phases), count, note);
    }

    private void TakeCopy()
    {
        if (copying is not { Work.IsCompleted: true } done)
            return;
        copying = null;
        if (!done.Work.IsCompletedSuccessfully)
        {
            (message, bad) = ($"Could not copy {done.Fight}: {done.Work.Exception?.GetBaseException().Message}", true);
            return;
        }
        var (text, mechanics, note) = done.Work.Result;
        if (mechanics == 0)
        {
            (message, bad) = (note, true);
            return;
        }
        ImGui.SetClipboardText(text);
        (message, bad) = ($"Copied {mechanics} mechanic{(mechanics == 1 ? "" : "s")} of {done.Fight}. Now click the first cell below \"Phase\" in the preset and paste.", false);
        if (note.StartsWith('\n'))
            message += note;
    }
}
