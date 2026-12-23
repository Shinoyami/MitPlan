using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>What the enemies did in a logged pull, with a button on every line to sync it with a part of the plan.</summary>
public sealed class TimelineWindow : Window
{
    private readonly Session session;
    private readonly Configuration config;
    private readonly PullRecorder recorder;

    private string planId = "";
    private List<SavedPull> pulls = [];
    private (uint Cfc, int Saved)? pullsOf;
    private SavedPull? picked;
    private Task<PullSync>? loading;
    private PullSync? pull;
    private PlanData? followed;
    private string message = "", search = "";
    private bool bad, onlyOpen;

    private Moment? asked;
    private List<TimelineRow> mechanics = [];
    private TimelineRow? likely;
    private bool scroll;

    public TimelineWindow(Session session, Configuration config, PullRecorder recorder)
        : base("MitPlan timeline##MitPlanTimeline")
    {
        (this.session, this.config, this.recorder) = (session, config, recorder);
        Size = new Vector2(720, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The first mechanic of the phase being made. Nothing changes until its beginning is picked.</summary>
    private (double T, string Name)? separating;
    private int? separated;
    private (PlanData Before, PlanData After)? undo;

    /// <summary>Opens the pull to pick what the new phase begins with.</summary>
    public void Separate(PlanData plan, double from, string name)
    {
        Show(plan);
        separating = (from, name);
        scroll = true;
    }

    /// <summary>The phase that was just made in this plan, once.</summary>
    public int? TakeSeparated(PlanData plan)
    {
        if (separated is not { } made || planId != plan.Id)
            return null;
        separated = null;
        return made;
    }

    public override void OnClose() => separating = null;

    public void Show(PlanData plan)
    {
        (separating, separated) = (null, null);
        if (planId != plan.Id)
            Say("");
        planId = plan.Id;
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        if (config.CustomPlans.FirstOrDefault(x => x.Id == planId) is not { } plan)
        {
            Widgets.Wrapped("This plan was deleted. Open the timeline of another one in My Plans.");
            return;
        }
        Widgets.Header(plan.Name);
        // The mechanic may be gone by now.
        if (separating is { } gone && !plan.Timeline.Any(x => Math.Abs(x.T - gone.T) < 0.06) && !plan.Entries.Any(x => Math.Abs(x.T - gone.T) < 0.06))
            separating = null;
        if (separating is { } first)
        {
            DrawSeparate(plan, first.T, first.Name);
            return;
        }
        if (!Find(plan))
        {
            Widgets.Wrapped(plan.Cfc == 0
                ? "Pick the fight first. Pulls are saved for each fight."
                : "No logged pulls of this fight yet. Turn on logging in My Plans and pull the boss. What the enemies did shows up here after the pull.");
            return;
        }
        Widgets.Wrapped("What the enemies did in a pull. Press Sync on a line and pick the part of your plan it belongs to. From then on the clock is set right whenever it happens. Start with what begins each phase.");
        DrawPulls();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Widgets.Px(170));
        ImGui.InputTextWithHint("##search", "Search", ref search, 60);
        ImGui.SameLine();
        ImGui.Checkbox("Only what is not synced", ref onlyOpen);
        if (message.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, bad ? Widgets.Now : Widgets.Good);
            Widgets.Wrapped(message);
            ImGui.PopStyleColor();
        }
        // Only as long as nothing else was changed.
        if (undo is { } last && ReferenceEquals(last.After, plan) && ImGui.Button("Undo separating the phase"))
        {
            undo = null;
            Say("The phase is part of the one before again.");
            session.CustomChanged(last.Before);
            return;
        }
        if (Ready(plan) is { } now)
            DrawMoments(plan, now);
    }

    // ------------------------------------------------------------------------------------------------ a new phase

    private void DrawSeparate(PlanData plan, double from, string name)
    {
        var phase = plan.PhaseAt(from);
        Widgets.Wrapped($"The new phase begins with {name} at {Into(plan, phase, from)} of {plan.Phases[phase].Name}. Pick the line it starts with. That is usually the new boss, or its first cast. Nothing changes until you pick one.");
        if (ImGui.Button("Cancel"))
        {
            separating = null;
            return;
        }
        if (!Find(plan))
        {
            Widgets.Wrapped(plan.Cfc == 0
                ? "Pick the fight of this plan first, and pull it once with logging on."
                : "No logged pulls of this fight yet, so there is nothing to pick. Turn on logging in My Plans, reach this phase once, and press Separate phase again.");
            return;
        }
        ImGui.SameLine();
        DrawPulls();
        if (message.Length > 0 && bad)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Widgets.Now);
            Widgets.Wrapped(message);
            ImGui.PopStyleColor();
        }
        if (Ready(plan) is not { } now)
            return;
        var openings = now.Openings(plan, from);
        if (openings.Count == 0)
        {
            Widgets.Wrapped("This pull has nothing within 2 minutes of that mechanic. Pick a longer pull, or separate the phases before it first.");
            return;
        }
        var likeliest = now.Opening(plan, openings, from, name);
        Moment? chosen = null;
        if (!ImGui.BeginTable("##openings", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(50));
        ImGui.TableSetupColumn("What happened", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(80));
        ImGui.TableHeadersRow();
        for (var i = 0; i < openings.Count; i++)
        {
            var x = openings[i];
            var repeats = now.Repeats(plan, x);
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Into(plan, x.Phase, x.Clock));
            ImGui.TableNextColumn();
            DrawWhat(x);
            ImGui.TableNextColumn();
            var off = x.Clock - from;
            Widgets.Text(x == likeliest ? Widgets.Soon : Widgets.Dim, repeats ? "also used earlier" :
                (x == likeliest ? "most likely, " : "") + (Math.Abs(off) < 0.5 ? "same time" : $"{Math.Abs(off):0}s {(off < 0 ? "before" : "after")}"));
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(repeats);
            if (ImGui.SmallButton("Starts here"))
                chosen = x;
            ImGui.EndDisabled();
            if (scroll && x == likeliest)
                ImGui.SetScrollHereY(0.5f);
            ImGui.PopID();
        }
        ImGui.EndTable();
        scroll = false;
        if (chosen is null)
            return;
        var before = JsonSerializer.Deserialize<PlanData>(JsonSerializer.Serialize(plan, PlanData.Json), PlanData.Json)!;
        if (now.Separate(plan, from, name, chosen) is { } problem)
        {
            Say(problem, true);
            return;
        }
        separating = null;
        separated = phase + 1;
        Say($"{plan.Phases[phase + 1].Name} starts with {(chosen.Name.Length > 0 ? chosen.Name : "this enemy")} now.");
        session.CustomChanged(plan);
        if (config.CustomPlans.Find(x => x.Id == plan.Id) is { } after)
            undo = (before, after);
    }

    /// <returns>False if there is no pull to show.</returns>
    private bool Find(PlanData plan)
    {
        if (pullsOf != (plan.Cfc, recorder.Saved))
        {
            if (pullsOf?.Cfc != plan.Cfc)
                (picked, pull, loading, message) = (null, null, null, "");
            pulls = [.. recorder.List(plan.Cfc).OrderByDescending(x => x.Length)];
            pullsOf = (plan.Cfc, recorder.Saved);
        }
        // The longest pull saw the most.
        if (picked is null && pulls.Count > 0)
            Open(pulls[0]);
        return pulls.Count > 0;
    }

    private static void DrawNone(PlanData plan) => Widgets.Wrapped(plan.Cfc == 0
        ? "Pick the fight first. Pulls are saved for each fight."
        : "No logged pulls of this fight yet. Turn on logging at the top and pull the boss. What the enemies did shows up here after the pull, with a Sync button for each action.");

    private void DrawPulls()
    {
        ImGui.SetNextItemWidth(Widgets.Px(230));
        if (!ImGui.BeginCombo("##pull", Name(picked!)))
            return;
        foreach (var x in pulls)
            if (ImGui.Selectable($"{Name(x)}##{x.Path}", x == picked))
                Open(x);
        ImGui.EndCombo();
    }

    /// <summary>The pull, played through the plan as it is now. Null while it is being read.</summary>
    private PullSync? Ready(PlanData plan)
    {
        if (loading is { IsCompleted: true } done)
        {
            loading = null;
            if (done.IsCompletedSuccessfully)
                (pull, followed) = (done.Result, null);
            else
                Say("Could not read the log: " + (done.Exception?.GetBaseException().Message ?? "it was stopped."), true);
        }
        if (loading != null)
            Widgets.Text(Widgets.Dim, "Reading...");
        // Any change to the plan makes a new object.
        if (pull != null && followed != plan)
        {
            pull.Follow(plan);
            followed = plan;
        }
        return pull;
    }

    private static string Name(SavedPull x) => $"{Widgets.Clock(x.Length)} long, {x.Started:d MMM HH:mm}";

    private void Open(SavedPull x)
    {
        (picked, pull, asked) = (x, null, null);
        loading = Task.Run(async () => new PullSync(await PullRecorder.Load(x)));
        Say("");
    }

    private void Say(string text, bool problem = false) => (message, bad) = (text, problem);

    private void DrawMoments(PlanData plan, PullSync pull)
    {
        var shown = pull.Moments.Where(x => (search.Trim().Length == 0 || x.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (!onlyOpen || (x.Row is null && x.Kind != MomentKind.Away))).ToList();
        if (!ImGui.BeginTable("##moments", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Pull", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(50));
        ImGui.TableSetupColumn("Plan", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(75));
        ImGui.TableSetupColumn("What happened", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("Synced with", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(70));
        ImGui.TableHeadersRow();
        for (var i = 0; i < shown.Count; i++)
        {
            var x = shown[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Widgets.Clock(Math.Floor(x.Hit ?? x.T)));
            ImGui.TableNextColumn();
            Widgets.Text(Widgets.Dim, $"P{x.Phase + 1} {Into(plan, x.Phase, x.Clock)}");
            ImGui.TableNextColumn();
            DrawWhat(x);
            ImGui.TableNextColumn();
            if (x.Starts is { } starts)
                Widgets.Text(Widgets.Good, $"{plan.Phases[starts].Name} starts");
            else if (x.Row is { } row)
                Widgets.Text(Widgets.Good, row.Hidden ? "The clock" : $"{row.Name} {Into(plan, plan.PhaseAt(row.T), row.T)}");
            ImGui.TableNextColumn();
            // The first enemy is the pull itself.
            var stop = false;
            if (x.Kind != MomentKind.Away && !(x.Kind == MomentKind.Appears && x.T < 1))
            {
                if (ImGui.SmallButton(x.Row != null ? "Change" : "Sync"))
                    Ask(plan, x);
                stop = DrawAsk(plan, pull, x);
            }
            ImGui.PopID();
            if (stop)
                break;
        }
        ImGui.EndTable();
    }

    private static string Into(PlanData plan, int phase, double t) => Widgets.Clock(Math.Max(0, Math.Floor(t - plan.Origin(phase, t))));

    private static void DrawWhat(Moment x)
    {
        var name = x.Name.Length > 0 ? x.Name : "An enemy";
        switch (x.Kind)
        {
            case MomentKind.Away:
                Widgets.Text(Widgets.Dim, x.Last > x.T ? $"No enemy to hit for {x.Last - x.T:0}s" : "No enemy left to hit");
                break;
            case MomentKind.Appears:
                Widgets.Text(Widgets.Soon, $"{name} can be targeted");
                break;
            default:
                ImGui.TextUnformatted(name);
                ImGui.SameLine();
                Widgets.Text(Widgets.Dim, x.Hit is null ? "cast, no hit seen" : x.Hit > x.T ? $"cast {x.Hit - x.T:0.0}s" : "no cast");
                break;
        }
    }

    private void Ask(PlanData plan, Moment x)
    {
        (asked, scroll) = (x, true);
        mechanics = PullSync.Mechanics(plan, x);
        likely = x.Row is { Hidden: false } row ? row : PullSync.Guess(mechanics, x);
        Say("");
        ImGui.OpenPopup("##sync");
    }

    /// <returns>True if the plan changed, so the list is no longer right.</returns>
    private bool DrawAsk(PlanData plan, PullSync pull, Moment x)
    {
        ImGui.SetNextWindowSize(new Vector2(Widgets.Px(520), 0));
        if (!ImGui.BeginPopup("##sync"))
            return false;
        if (asked != x)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return false;
        }
        var name = x.Name.Length > 0 ? x.Name : "this enemy";
        string? problem = null;
        var done = "";
        if (x.Kind == MomentKind.Action)
        {
            Widgets.Header($"Which part of your plan is {name}?");
            if (mechanics.Count == 0)
                Widgets.Wrapped($"There is nothing in {plan.Phases[x.Starts ?? x.Phase].Name} of your plan within 2 minutes of it. If a new phase has begun by now, sync the start of that phase first.");
            else if (DrawMechanics(plan, x) is { } row)
            {
                problem = pull.Sync(plan, x, row);
                done = $"{name} is synced with {row.Name} now.";
            }
            if (ImGui.Button("Add as a new mechanic"))
            {
                problem = pull.Sync(plan, x, null, true);
                done = $"{name} is in your plan now.";
            }
            ImGui.SameLine();
            if (ImGui.Button("Only correct the clock"))
            {
                problem = pull.Sync(plan, x, null);
                done = $"{name} keeps the clock right now.";
            }
            Widgets.Tip("For something that is not in your plan. The clock is set to where it was in this pull.");
        }
        Widgets.Header(x.Kind == MomentKind.Action ? "Or does a phase start with it?" : $"Which phase starts when {name} can be targeted?");
        for (var i = 1; i <= plan.Phases.Count; i++)
        {
            var isNew = i == plan.Phases.Count;
            if (ImGui.Button(isNew ? "A new phase" : $"{plan.Phases[i].Name}##{i}"))
            {
                done = $"{(isNew ? "The new phase" : plan.Phases[i].Name)} starts with {name} now.";
                problem = pull.StartPhase(plan, x, isNew ? null : i);
            }
            if (isNew)
                Widgets.Tip("Begins here, and takes over everything in your plan after this moment.");
        }
        if (x.Row is { } synced)
        {
            ImGui.Separator();
            if (ImGui.Button("Remove this sync"))
            {
                PullSync.Remove(plan, synced);
                done = "The sync is removed.";
            }
        }
        var close = done.Length > 0;
        if (close)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (!close)
            return false;
        if (problem != null)
            Say(problem, true);
        else
        {
            Say(done);
            session.CustomChanged(plan);
        }
        return true;
    }

    /// <returns>The one that was clicked.</returns>
    private TimelineRow? DrawMechanics(PlanData plan, Moment x)
    {
        TimelineRow? clicked = null;
        var height = Math.Min(mechanics.Count + 1, 12) * (ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2 + 1);
        if (!ImGui.BeginTable("##mechanics", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY, new Vector2(0, height)))
            return null;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(40));
        ImGui.TableSetupColumn("Mechanic", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Mits", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(90));
        ImGui.TableHeadersRow();
        for (var i = 0; i < mechanics.Count; i++)
        {
            var row = mechanics[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.Selectable(Into(plan, plan.PhaseAt(row.T), row.T), row == likely, ImGuiSelectableFlags.SpanAllColumns))
                clicked = row;
            if (scroll && row == likely)
                ImGui.SetScrollHereY(0.5f);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Name);
            ImGui.TableNextColumn();
            var mits = string.Join(", ", plan.Entries.Where(y => Math.Abs(y.T - row.T) < 0.06).Select(y => session.Book.Find(y.Skill) is { Text: false } def ? def.Name : y.Note).Where(y => y.Length > 0).Distinct());
            Widgets.Text(Widgets.Dim, mits);
            ImGui.TableNextColumn();
            if (row == x.Row)
                Widgets.Text(Widgets.Good, "synced");
            else if (row == likely)
                Widgets.Text(Widgets.Soon, "most likely");
            else if (row.Type != SyncType.None)
                Widgets.Text(Widgets.Dim, "has a sync");
            ImGui.PopID();
        }
        ImGui.EndTable();
        scroll = false;
        return clicked;
    }
}
