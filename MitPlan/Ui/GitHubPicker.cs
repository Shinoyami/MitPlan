using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>A list of the timelines a project has on GitHub. It is only fetched once it is opened.</summary>
public sealed class GitHubPicker(string source, string hint, Func<Task<List<(string Name, string Path)>>> list)
{
    private Task<List<(string Name, string Path)>>? files;
    private string search = "";

    public static GitHubPicker Cactbot(Downloads downloads) => new("cactbot", "Search, such as r9s", async () => [.. (await downloads.CactbotFiles()).Select(x => (x, x))]);

    public static GitHubPicker BossMod(Downloads downloads) => new("BMR", "Search, such as m9s or fru", downloads.BossModFiles);

    /// <summary>What to know about a timeline of BMR.</summary>
    public static string BossModNote(int phases, bool forked) => (forked ? "This fight can go in more than one order. This is the first one BMR has.\n" : "") +
        "BMR's times can be some seconds off late in a phase, so check them in a pull." + (phases > 1 ? " It does not know when a phase begins, so the start of each phase is a guess." : "");

    /// <summary>Gives the timeline that was clicked.</summary>
    public (string Name, string Path)? Draw(float width, string? busy)
    {
        (string, string)? picked = null;
        ImGui.SetNextItemWidth(Widgets.Px(width));
        ImGui.BeginDisabled(busy != null);
        if (ImGui.BeginCombo($"##{source}", busy ?? $"Pick from {source} GitHub...", ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.IsWindowAppearing())
            {
                search = "";
                ImGui.SetKeyboardFocusHere();
                // Another try, if the last one did not work.
                if (files is null or { IsCompleted: true, IsCompletedSuccessfully: false })
                    files = list();
            }
            ImGui.InputTextWithHint("##filter", hint, ref search, 60);
            if (files is { IsCompletedSuccessfully: true })
            {
                foreach (var file in files.Result.Where(x => BossModTimeline.Finds(x.Name, search)))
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
}
