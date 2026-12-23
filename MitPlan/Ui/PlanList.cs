using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>All plans: the player's own, the ones that come with MitPlan, and the ones players shared.</summary>
public sealed class PlanList(Session session, Configuration config, Action save, CustomTab mine, Downloads downloads, Func<Duty?> currentDuty, Func<uint, Duty?> duty)
{
    private readonly NamePopup naming = new(config);
    private readonly DeletePopup deleting = new();
    private (CommunityPlan Plan, Task Done)? removing;
    private string copyName = "";
    private bool showMine, bad, onlyHere;
    private string message = "", search = "";
    private Task<List<CommunityPlan>>? list;
    private Task<PlanData?>? getting;
    private CommunityPlan? wanted;
    private Task<(int Up, int Down)>? voting;
    private (int Id, int Vote) voted;
    private (int Id, Task<int> All)? counting;
    private PlanOrder order;
    private readonly Dictionary<uint, string> duties = [];

    public void Draw()
    {
        Take();
        TakeVote();
        TakeCount();
        TakeRemoved();
        if (!ImGui.BeginTabBar("##plans"))
            return;
        if (ImGui.BeginTabItem("My Plans", showMine ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            mine.Draw();
            ImGui.EndTabItem();
        }
        showMine = false;
        if (ImGui.BeginTabItem("Official Mit Plan"))
        {
            DrawOfficial();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Community Mit Plan"))
        {
            DrawCommunity();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        naming.Draw();
        deleting.Draw();
    }

    private void Say(string text, bool problem = false) => (message, bad) = (text, problem);

    private void DrawMessage()
    {
        if (message.Length > 0)
            Widgets.Text(bad ? Widgets.Now : Widgets.Good, message);
    }

    private void ToMine(PlanData plan, string said)
    {
        mine.Add(plan, said);
        showMine = true;
        Say("");
    }

    // ------------------------------------------------------------------------------------------------ official

    private void DrawOfficial()
    {
        Widgets.Wrapped("The plans that come with MitPlan. The right one is chosen by itself when you enter its fight, unless one of My Plans has priority there. They cannot be changed. Make a copy to have your own version, which can.");
        DrawMessage();
        // Official plans added since this version came out. Without a connection the built-in ones are still there.
        list ??= Get();
        var more = list.IsCompletedSuccessfully ? list.Result.Where(x => x.Official).ToList() : [];
        if (more.Count > 0)
        {
            Widgets.Header("New");
            DrawShared("##new", more);
            Widgets.Header("Built in");
        }
        if (!Table("##official", ("Fight", 3), ("Phases", 0), ("Mits", 0), ("", 0)))
            return;
        foreach (var plan in session.Plans.Where(x => session.IsBuiltIn(x.Id)).ToList())
        {
            ImGui.PushID(plan.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var current = plan.Id == session.Plan.Id;
            Widgets.Text(current ? Widgets.Good : Vector4.One, plan.Name + (current ? "  (current)" : ""));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(plan.Phases.Count.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(plan.Entries.Count.ToString());
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(current);
            if (ImGui.SmallButton("Use"))
            {
                session.Select(plan.Id);
                Say($"{plan.Name} is the current plan now.");
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.SmallButton("Make a copy"))
                naming.AskCopy(plan.Name, name => ToMine(session.CopyOf(plan.Id, name), $"Saved {name}. You can change everything in it."));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    // ------------------------------------------------------------------------------------------------ community

    private void DrawCommunity()
    {
        list ??= Get();
        Widgets.Wrapped("Plans other players shared. Share your own with \"Upload to community plans\" in My Plans.");
        ImGui.SetNextItemWidth(Widgets.Px(300));
        ImGui.InputTextWithHint("##search", "Search fight, plan or player", ref search, 80);
        ImGui.SameLine();
        var here = currentDuty();
        ImGui.BeginDisabled(here is null);
        ImGui.Checkbox("Only the duty I am in", ref onlyHere);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!list.IsCompleted);
        if (ImGui.Button("Refresh"))
        {
            list = Get();
            Say("");
        }
        ImGui.EndDisabled();
        ImGui.SetNextItemWidth(Widgets.Px(160));
        if (ImGui.BeginCombo("Sort by", Name(order)))
        {
            foreach (var x in Enum.GetValues<PlanOrder>())
                if (ImGui.Selectable(Name(x), x == order) && x != order)
                {
                    order = x;
                    Sort();
                }
            ImGui.EndCombo();
        }
        DrawMessage();
        if (!list.IsCompleted)
        {
            Widgets.Text(Widgets.Dim, "Getting the list...");
            return;
        }
        if (!list.IsCompletedSuccessfully)
        {
            Widgets.Text(Widgets.Now, "Could not get the list: " + (list.Exception?.GetBaseException().Message ?? "it took too long."));
            return;
        }
        var plans = list.Result.Where(x => !x.Official && (!onlyHere || here is null || x.Cfc == here.Cfc) &&
            (Has(x.Name) || Has(x.Author) || Has(Fight(x.Cfc)))).ToList();
        if (plans.Count == 0)
        {
            Widgets.Text(Widgets.Dim, list.Result.All(x => x.Official) ? "Nobody has shared a plan yet." : "No plan matches.");
            return;
        }
        DrawShared("##community", plans);

        static string Name(PlanOrder x) => x switch { PlanOrder.BestLiked => "Best liked", PlanOrder.Downloads => "Most downloads", PlanOrder.Upvotes => "Most upvotes", _ => "Newest" };
        bool Has(string text) => text.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void DrawShared(string id, List<CommunityPlan> plans)
    {
        if (!Table(id, ("Fight", 2), ("Plan", 3), ("By", 1), ("Mits", 0), ("Changed", 0), ("Downloads", 0), ("Votes", 0), ("", 0)))
            return;
        foreach (var x in plans)
        {
            ImGui.PushID(x.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Widgets.Wrapped(Fight(x.Cfc));
            ImGui.TableNextColumn();
            Widgets.Wrapped(x.Name);
            Widgets.Tip($"{(x.About.Length > 0 ? x.About + "\n\n" : "")}{x.Phases} phase{(x.Phases == 1 ? "" : "s")}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(x.Author);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(x.Mits.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(x.Updated);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(x.Downloads.ToString());
            ImGui.TableNextColumn();
            DrawVotes(x);
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(getting != null || removing != null);
            var own = config.Uploads.ContainsKey(x.Id);
            if (own && ImGui.SmallButton("Edit"))
            {
                if (mine.ShowUploaded(x.Id))
                {
                    showMine = true;
                    Say("");
                }
                else
                    (wanted, copyName, getting) = (x, "", downloads.CommunityPlan(x.Id, session.Book));
            }
            if (own)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Delete"))
                    deleting.Ask($"Delete {x.Name} from Community Mit Plan?", "Its votes and downloads are lost, and nobody can copy it any more. Your own plan in My Plans stays.",
                        () => removing = (x, downloads.Delete(config.CommunityKey, x.Id)));
                ImGui.SameLine();
            }
            if (ImGui.SmallButton("Make a copy"))
                naming.AskCopy(own ? x.Name : $"{x.Name} by {x.Author}", name => (wanted, copyName, getting) = (x, name, downloads.CommunityPlan(x.Id, session.Book)));
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawVotes(CommunityPlan x)
    {
        var own = config.Uploads.ContainsKey(x.Id);
        var now = config.Votes.GetValueOrDefault(x.Id);
        ImGui.BeginDisabled(own || voting != null);
        Button("##up", ImGuiDir.Up, 1, x.Up, Widgets.Good);
        ImGui.SameLine();
        Button("##down", ImGuiDir.Down, -1, x.Down, Widgets.Now);
        ImGui.EndDisabled();

        void Button(string id, ImGuiDir arrow, int vote, int count, Vector4 color)
        {
            if (ImGui.ArrowButton(id, arrow))
            {
                // Pressing the same one again takes the vote back.
                voted = (x.Id, now == vote ? 0 : vote);
                save();
                voting = downloads.Vote(config.CommunityKey, x.Id, voted.Vote);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(own ? "You cannot vote for your own plan." : now == vote ? "Take your vote back" : vote > 0 ? "Upvote" : "Downvote");
            ImGui.SameLine(0, Widgets.Px(3));
            Widgets.Text(now == vote ? color : Vector4.One, count.ToString());
        }
    }

    private void TakeVote()
    {
        if (voting is not { IsCompleted: true } done)
            return;
        voting = null;
        if (!done.IsCompletedSuccessfully)
        {
            Say("Your vote did not count. " + (done.Exception?.GetBaseException().Message ?? "It took too long."), true);
            return;
        }
        if (voted.Vote == 0)
            config.Votes.Remove(voted.Id);
        else
            config.Votes[voted.Id] = voted.Vote;
        save();
        Say("");
        // The plan stays where it is until the next refresh.
        if (list is { IsCompletedSuccessfully: true } && list.Result.FindIndex(x => x.Id == voted.Id) is >= 0 and var i)
            list.Result[i] = list.Result[i] with { Up = done.Result.Up, Down = done.Result.Down };
    }

    /// <summary>Only when the player asks for it: plans do not move away under the mouse after a vote.</summary>
    private void Sort()
    {
        if (list is { IsCompletedSuccessfully: true })
            list = Task.FromResult(PlanShare.Sort(list.Result, order));
    }

    private async Task<List<CommunityPlan>> Get()
    {
        var by = order;
        return PlanShare.Sort(await downloads.Community(), by);
    }

    private void TakeRemoved()
    {
        if (removing is not { Done.IsCompleted: true } done)
            return;
        removing = null;
        if (!done.Done.IsCompletedSuccessfully)
        {
            Say("Could not delete it. " + (done.Done.Exception?.GetBaseException().Message ?? "It took too long."), true);
            return;
        }
        if (list is { IsCompletedSuccessfully: true })
            list.Result.RemoveAll(x => x.Id == done.Plan.Id);
        config.Uploads.Remove(done.Plan.Id);
        save();
        Say($"Deleted {done.Plan.Name} from the community plans.");
    }

    private void TakeCount()
    {
        if (counting is not { All.IsCompleted: true } done)
            return;
        counting = null;
        // It is only a number to look at, so nobody has to know if it did not work.
        if (done.All.IsCompletedSuccessfully)
        {
            if (list is { IsCompletedSuccessfully: true } && list.Result.FindIndex(x => x.Id == done.Id) is >= 0 and var i)
                list.Result[i] = list.Result[i] with { Downloads = done.All.Result };
        }
        else
            _ = done.All.Exception;
    }

    /// <summary>The name in the language of the game.</summary>
    private string Fight(uint cfc)
    {
        if (!duties.TryGetValue(cfc, out var name))
            duties[cfc] = name = duty(cfc)?.Name is { Length: > 0 } known ? known : $"Duty {cfc}";
        return name;
    }

    /// <summary>A shared plan has arrived.</summary>
    private void Take()
    {
        if (getting is not { IsCompleted: true } done || wanted is not { } x)
            return;
        (getting, wanted) = (null, null);
        if (!done.IsCompletedSuccessfully)
            Say("Could not get that plan: " + (done.Exception?.GetBaseException().Message ?? "it took too long."), true);
        else if (done.Result is not { } plan)
            Say("That plan cannot be read. It may need a newer MitPlan.", true);
        else
        {
            // Without a name it is not a copy, but the player's own upload that is gone from My Plans.
            var own = copyName.Length == 0;
            if (!own)
            {
                plan.Name = copyName;
                counting = (x.Id, downloads.Downloaded(config.CommunityKey, x.Id));
            }
            if (duty(plan.Cfc) is { } d)
                (plan.Territory, plan.Level) = (d.Territory, d.Level);
            ToMine(plan, own ? "Change it here, then press \"Update my uploaded plan\"." : $"Saved {plan.Name}. You can change everything in it.");
            if (own)
            {
                config.Uploads[x.Id] = new UploadedPlan { Plan = plan.Id, About = x.About };
                save();
            }
        }
    }

    private static bool Table(string id, params (string Name, float Weight)[] columns)
    {
        if (!ImGui.BeginTable(id, columns.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | (id == "##new" ? 0 : ImGuiTableFlags.ScrollY)))
            return false;
        if (id != "##new")
            ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var (name, weight) in columns)
            ImGui.TableSetupColumn(name, weight > 0 ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed, weight > 0 ? weight : Widgets.Px(name switch { "" => 200, "Changed" or "Downloads" => 75, "Votes" => 110, _ => 55 }));
        ImGui.TableHeadersRow();
        return true;
    }
}
