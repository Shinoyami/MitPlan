using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>The player's own timelines: mitigation read from a sheet, phases, and the duty they are for, which can be picked last.</summary>
public sealed class CustomTab(Session session, Configuration config, Action save, Downloads downloads, PullRecorder recorder, Icons icons,
    Func<Duty?> currentDuty, Func<string, List<Duty>> findDuties, Func<uint, Duty?> duty, TimelineWindow timeline)
{
    /// <summary>The timeline shown here. It may be another one than the plan that is playing.</summary>
    private string opened = "";
    private int drawn;
    private bool asked;
    private string message = "", search = "", link = "", rowTime = "", rowName = "", typed = "";
    private string about = "", newName = "";
    private Task<int>? upload;
    private UploadedPlan uploading = new();
    private int? changing;
    private bool bad, changingDuty, openSheet;
    private List<Duty> found = [];
    private Task<(List<SheetTable> Tables, PlanData? Own, List<string> Problems)>? sheet;
    private readonly GitHubPicker cactbot = GitHubPicker.Cactbot(downloads), bossMod = GitHubPicker.BossMod(downloads);
    private Task<List<TimelineRow>>? download;
    private Task<(List<PresetPhase> Phases, bool Forked)>? module;
    private Task<PullLog>? loading;
    private List<SavedPull>? pulls;
    private (uint Cfc, int Saved) pullsOf;
    private List<SheetTable> tables = [];
    private string tablesFor = "", sheetFor = "";
    private FileDialogManager? dialog;
    private int placed;
    private TimelineRow? editing;
    private readonly NamePopup naming = new(config);
    private readonly DeletePopup deleting = new();
    private Duty? chosen;
    private bool unchosen;
    private SheetGrid? grid;
    private PlanData? before, readInto;
    private List<string> unread = [];

    public void Draw()
    {
        // Coming back to this tab always begins at the list, unless another tab asked for a plan.
        var frame = ImGui.GetFrameCount();
        if (frame - drawn > 1 && !asked)
        {
            opened = "";
            Say("");
        }
        (drawn, asked) = (frame, false);
        Finish();
        FinishUpload();
        DrawLogging();
        ImGui.Separator();
        if (Opened is null)
            DrawNew();
        else if (ImGui.Button("Back to my plans"))
        {
            opened = "";
            Say("");
        }
        if (message.Length > 0)
            Widgets.Text(bad ? Widgets.Now : Widgets.Good, message);
        if (Opened is { } plan)
            DrawFight(plan);
        else
            DrawMine();
        dialog?.Draw();
        naming.Draw();
        deleting.Draw();
    }

    private PlanData? Opened => config.CustomPlans.FirstOrDefault(x => x.Id == opened);

    /// <summary>Shows a timeline here. It is also selected for playing, unless that would take away the plan of the duty the player is in.</summary>
    private void Open(PlanData plan)
    {
        (opened, changingDuty, asked) = (plan.Id, false, true);
        var here = currentDuty()?.Cfc ?? 0;
        if (session.Clock.State == ClockState.Stopped && (session.ForDuty(here) is null || plan.Cfc == here))
            session.Select(plan.Id);
    }

    /// <summary>Takes in a plan from another list and shows it.</summary>
    public void Add(PlanData plan, string said)
    {
        plan.Id = "custom-" + Guid.NewGuid().ToString("N");
        session.AddCustom(plan, false);
        Open(plan);
        Say(said);
    }

    /// <summary>Shows the player's own copy of a plan they uploaded.</summary>
    /// <returns>False if there is none any more.</returns>
    public bool ShowUploaded(int id)
    {
        if (config.CustomPlans.FirstOrDefault(x => x.Id == config.Uploads.GetValueOrDefault(id)?.Plan) is not { } plan)
            return false;
        Open(plan);
        Say("Change it here, then press \"Update my uploaded plan\".");
        return true;
    }

    /// <param name="row">In a row of the list, where the buttons are small.</param>
    private void DrawUpload(PlanData plan, bool row)
    {
        var mine = config.Uploads.FirstOrDefault(x => x.Value.Plan == plan.Id);
        var change = mine.Value != null;
        var problem = plan.Cfc == 0 ? "Pick the fight first." : plan.Entries.Count == 0 ? "This plan has no mits yet." : "";
        ImGui.BeginDisabled(problem.Length > 0 || upload != null);
        var text = upload != null && uploading.Plan == plan.Id ? "Uploading..." : row ? change ? "Update my upload" : "Upload to community" : change ? "Update my uploaded plan" : "Upload to community plans";
        if (row ? ImGui.SmallButton(text) : ImGui.Button(text))
        {
            about = mine.Value?.About ?? "";
            ImGui.OpenPopup("##upload");
        }
        ImGui.EndDisabled();
        if (problem.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(problem);
        ImGui.SetNextWindowSize(new Vector2(Widgets.Px(430), 0));
        if (!ImGui.BeginPopup("##upload"))
            return;
        Widgets.Header(change ? "Update my uploaded plan" : "Upload to community plans");
        Widgets.Wrapped(change
            ? "This replaces your plan in Community Mit Plan with the one you have here. Its votes stay."
            : $"\"{plan.Name}\" will be public for everyone in Community Mit Plan. You can upload one plan a day for each fight, and change it whenever you want.");
        var name = config.UploadName;
        ImGui.SetNextItemWidth(Widgets.Px(260));
        if (ImGui.InputTextWithHint("Your name", "Optional", ref name, 40))
            config.UploadName = name;
        if (ImGui.IsItemDeactivatedAfterEdit())
            save();
        Widgets.Tip("Everybody can see it. Leave it empty to upload as Anonymous.");
        ImGui.SetNextItemWidth(Widgets.Px(260));
        ImGui.InputTextWithHint("About it", "Optional, such as which strat", ref about, 300);
        if (ImGui.Button(change ? "Update" : "Upload"))
        {
            var data = PlanShare.Write(plan);
            if (data.Length > PlanShare.MaxText)
                Say("This plan is too big to upload.", true);
            else
            {
                // Saved first: without the key the plan could not be changed later.
                save();
                (uploading, changing) = (new UploadedPlan { Plan = plan.Id, About = about.Trim() }, change ? mine.Key : null);
                upload = downloads.Upload(config.CommunityKey, data, name.Trim(), about.Trim(), duty(plan.Cfc)?.Name ?? "", changing);
                Say("");
            }
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void FinishUpload()
    {
        if (upload is not { IsCompleted: true } done)
            return;
        upload = null;
        if (done.IsCompletedSuccessfully)
        {
            config.Uploads[done.Result] = uploading;
            save();
            Say(changing != null ? "Updated. The community list shows it in about a minute." : "Uploaded. It is in Community Mit Plan in about a minute.");
            return;
        }
        // It was taken off the list, so it can be uploaded as a new one.
        if (changing is { } id && done.Exception?.GetBaseException() is HttpRequestException { StatusCode: HttpStatusCode.Gone or HttpStatusCode.NotFound })
        {
            config.Uploads.Remove(id);
            save();
        }
        Say((changing != null ? "The plan was not updated. " : "The plan was not uploaded. ") + Problem(done), true);
    }

    private PlanData New(string name)
    {
        var plan = new PlanData
        {
            Id = "custom-" + Guid.NewGuid().ToString("N"), Name = name, Level = 100,
            Phases = [new Phase { Name = "P1" }],
        };
        session.AddCustom(plan, false);
        Open(plan);
        openSheet = true;
        return plan;
    }

    private void Say(string text, bool problem = false) => (message, bad) = (text, problem);

    private void Changed(PlanData plan)
    {
        session.CustomChanged(plan);
        editing = null;
    }

    public void DrawLogging()
    {
        if (ImGui.Button(config.Logging ? "Stop logging" : "Start logging"))
        {
            config.Logging = !config.Logging;
            save();
        }
        Widgets.Tip("While this is on, MitPlan writes down what the enemies do in every pull inside a duty. A pull can then become a timeline, or sync your plan. Players are not logged. The IDs of the fights you enter are always saved, also while this is off.");
        ImGui.SameLine();
        if (recorder.Current is { } length)
            Widgets.Text(Widgets.Good, $"Logging this pull: {Widgets.Clock(Math.Floor(length))}");
        else
            Widgets.Text(config.Logging ? Widgets.Good : Widgets.Dim, config.Logging ? "Logging is on. Your pulls are saved." : "Logging is off. Pulls are not saved, only the IDs of the fights you enter.");
    }

    private void DrawNew()
    {
        ImGui.SetNextItemWidth(Widgets.Px(420));
        var enter = ImGui.InputTextWithHint("##new", "Write the name of your new plan", ref newName, 80, ImGuiInputTextFlags.EnterReturnsTrue);
        var name = newName.Trim();
        ImGui.SameLine();
        ImGui.BeginDisabled(name.Length == 0);
        var made = ImGui.Button("New plan");
        ImGui.EndDisabled();
        if (name.Length == 0 || !made && !enter)
            return;
        New(name);
        newName = "";
        Say($"Made {name}.");
    }

    private const string PriorityTip = "Uses this plan when you enter its fight. Without a plan with priority, the official one is used. Only one plan for each fight can have it.";

    private void DrawMine()
    {
        if (config.CustomPlans.Count == 0)
            return;
        Widgets.Header("My plans");
        // One line of buttons if the window is wide enough for it, or else two.
        var style = ImGui.GetStyle();
        float Wide(params string[] texts) => texts.Sum(x => ImGui.CalcTextSize(x).X + style.FramePadding.X * 2) + style.ItemSpacing.X * (texts.Length - 1);
        var (first, second) = (Wide("Remove priority", "Edit", "Delete"), Wide("Make a copy", "Upload to community"));
        var one = first + second + style.ItemSpacing.X;
        var split = ImGui.GetContentRegionAvail().X < one + Widgets.Px(330);
        if (!ImGui.BeginTable("##mine", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Plan", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Fight", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Phases", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(55));
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, split ? Math.Max(first, second) : one);
        ImGui.TableHeadersRow();
        foreach (var plan in config.CustomPlans.ToList())
        {
            ImGui.PushID(plan.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var (current, priority) = (plan.Id == session.Plan.Id, session.HasPriority(plan));
            ImGui.PushStyleColor(ImGuiCol.Text, current ? Widgets.Good : Vector4.One);
            Widgets.Wrapped(Named(plan) + (priority ? "  (priority)" : "") + (current ? "  (current)" : ""));
            ImGui.PopStyleColor();
            ImGui.TableNextColumn();
            if (plan.Cfc == 0)
                Widgets.Text(Widgets.Now, "No fight ID");
            else
                Widgets.Wrapped(duty(plan.Cfc)?.Name ?? $"Duty {plan.Cfc}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(plan.Phases.Count.ToString());
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(plan.Cfc == 0);
            if (ImGui.SmallButton(priority ? "Remove priority" : "Use as priority"))
                GivePriority(plan, !priority);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(plan.Cfc == 0 ? "Press Edit and select a fight ID first." : PriorityTip);
            ImGui.SameLine();
            if (ImGui.SmallButton("Edit"))
            {
                Open(plan);
                Say("");
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Delete"))
                AskDelete(plan);
            if (!split)
                ImGui.SameLine();
            if (ImGui.SmallButton("Make a copy"))
                AskCopy(plan);
            ImGui.SameLine();
            DrawUpload(plan, true);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static string Named(PlanData plan) => string.IsNullOrWhiteSpace(plan.Name) ? "(no name)" : plan.Name;

    private void GivePriority(PlanData plan, bool on)
    {
        session.SetPriority(plan, on);
        var used = session.ForDuty(plan.Cfc)!;
        // Already inside: it counts right away.
        if (currentDuty()?.Cfc == plan.Cfc && session.Clock.State == ClockState.Stopped)
            session.Select(used.Id);
        Say($"{Named(used)} is used when you enter {duty(plan.Cfc)?.Name ?? "this fight"}.");
    }

    private void AskCopy(PlanData plan) => naming.AskCopy(Named(plan), name => Add(session.CopyOf(plan.Id, name), $"Saved {name}. This is the copy."));

    private void AskDelete(PlanData plan)
    {
        var shared = config.Uploads.Any(x => x.Value.Plan == plan.Id);
        deleting.Ask($"Delete {Named(plan)}?", "This cannot be undone." + (shared ? "\nThe plan you uploaded stays in Community Mit Plan. You can delete it there." : ""), () =>
        {
            session.DeleteCustom(plan.Id);
            opened = "";
            Say($"Deleted {Named(plan)}.");
        });
    }

    /// <summary>Picks the duty of a plan from the saved ones, or from all by name or ID. It counts once it is saved.</summary>
    private void DrawDuty(PlanData plan)
    {
        var here = currentDuty();
        ImGui.SetNextItemWidth(Widgets.Px(420));
        if (ImGui.InputTextWithHint("##duty", "Search all fights by name or ID", ref search, 80))
            found = findDuties(search);
        var text = search.Trim();
        var saved = config.SeenDuties.Where(x => x.Cfc != here?.Cfc && (text.Length == 0 || x.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || x.Cfc.ToString().StartsWith(text, StringComparison.Ordinal))).ToList();
        var others = text.Length == 0 ? [] : found.Where(x => x.Cfc != here?.Cfc && saved.All(y => y.Cfc != x.Cfc)).ToList();
        if (ImGui.BeginChild("##duties", new Vector2(Widgets.Px(520), ImGui.GetTextLineHeightWithSpacing() * 9), true))
        {
            if (here != null)
                Row(here, "  (you are here)");
            foreach (var x in saved)
                Row(x, "");
            foreach (var x in others)
                Row(x, "  (not entered yet)");
            if (here is null && saved.Count + others.Count == 0)
                Widgets.Wrapped(text.Length == 0 ? "No saved fights yet. Every fight you enter from now on is saved here. You can also search for one above." : "No fight has that name or ID.");
        }
        ImGui.EndChild();
        if (ImGui.Button("Save"))
        {
            if (chosen is { } duty)
            {
                Use(duty);
                return;
            }
            unchosen = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            changingDuty = false;
        ImGui.SameLine();
        if (chosen != null)
            ImGui.TextUnformatted($"{chosen.Name} (ID {chosen.Cfc})");
        else
            Widgets.Text(unchosen ? Widgets.Now : Widgets.Dim, unchosen ? "No fight ID is selected. Click one in the list first." : "Click a fight in the list, then press Save.");

        void Row(Duty duty, string note)
        {
            if (ImGui.Selectable($"{duty.Cfc}  {duty.Name}{note}##{duty.Cfc}", chosen?.Cfc == duty.Cfc))
                (chosen, unchosen) = (duty, false);
        }

        void Use(Duty duty)
        {
            // It keeps its priority, unless another plan has it there.
            var priority = session.HasPriority(plan);
            session.SetPriority(plan, false);
            (plan.Cfc, plan.Territory, plan.Level) = (duty.Cfc, duty.Territory, duty.Level);
            var undo = ReferenceEquals(readInto, plan);
            Changed(plan);
            if (priority && session.ForDuty(duty.Cfc) is { } other && !session.HasPriority(other))
                session.SetPriority(plan, true);
            var now = config.CustomPlans.First(x => x.Id == plan.Id);
            if (undo)
                readInto = now;
            Open(now);
            Say(session.ForDuty(duty.Cfc) is { } used && used.Id != now.Id ? $"This plan is for {duty.Name}. Tick Priority to use it there instead of {used.Name}." : $"This plan is for {duty.Name}. It is used when you enter it.");
        }
    }

    private void DrawFight(PlanData plan)
    {
        var name = plan.Name;
        ImGui.SetNextItemWidth(Widgets.Px(420));
        if (ImGui.InputText("Name", ref name, 120))
            plan.Name = name;
        if (ImGui.IsItemDeactivatedAfterEdit())
            Changed(plan);
        if (plan.Cfc == 0)
            Widgets.Text(Widgets.Now, "Select a fight ID for this plan. If your fight is not available, enter it once and try again.");
        else
            ImGui.TextUnformatted($"Duty ID {plan.Cfc}{(plan.Territory > 0 ? $", zone ID {plan.Territory}" : "")}, level {plan.Level}");
        if (plan.Cfc != 0)
            ImGui.SameLine();
        if (ImGui.SmallButton(plan.Cfc == 0 ? "Select the fight ID" : "Change the fight ID"))
            (changingDuty, chosen, unchosen, search, found) = (!changingDuty, null, false, "", []);
        if (plan.Cfc != 0)
        {
            ImGui.SameLine();
            var priority = session.HasPriority(plan);
            if (ImGui.Checkbox("Priority", ref priority))
                GivePriority(plan, priority);
            Widgets.Tip(PriorityTip);
        }
        if (changingDuty)
            DrawDuty(plan);
        if (ImGui.Button("Open timeline"))
            timeline.Show(plan);
        Widgets.Tip("Opens what the enemies did in a logged pull. Every line has a Sync button, to pick the part of this plan it belongs to.");
        ImGui.SameLine();
        if (ImGui.Button("Make a copy"))
            AskCopy(plan);
        ImGui.SameLine();
        if (ImGui.Button("Delete"))
            AskDelete(plan);
        ImGui.SameLine();
        DrawUpload(plan, false);
        if (plan.Id != session.Plan.Id)
        {
            ImGui.SameLine();
            if (ImGui.Button("Use as current plan"))
                session.Select(plan.Id);
        }

        if (!ImGui.BeginTabBar("##custom"))
            return;
        if (ImGui.BeginTabItem("Mit sheet", openSheet ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            DrawSheet(plan);
            ImGui.EndTabItem();
        }
        openSheet = false;
        grid ??= new SheetGrid(session, icons, Changed, timeline);
        foreach (var personal in new[] { false, true })
            if (ImGui.BeginTabItem(personal ? MitSheet.PersonalTab : MitSheet.PartyTab))
            {
                grid.Draw(plan, personal);
                ImGui.EndTabItem();
            }
        if (ImGui.BeginTabItem("Timeline"))
        {
            DrawTimeline(plan);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Phases"))
        {
            DrawPhases(plan);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    // ------------------------------------------------------------------------------------------------ timeline

    private void DrawTimeline(PlanData plan)
    {
        if (ImGui.Button("Paste a timeline"))
            Replace(plan, CactbotTimeline.Read(ImGui.GetClipboardText() ?? ""), "The clipboard");
        Widgets.Tip("Lines such as 0:45 Raidwide, or a cactbot timeline. It takes the place of the timeline below.");
        if (DrawPulls(plan))
            return;
        var busy = download != null || module != null ? "Downloading..." : null;
        if (cactbot.Draw(230, busy) is { } file)
            download = downloads.CactbotTimeline(file.Path);
        Widgets.Tip("The timelines cactbot has on GitHub. They also keep the clock right during the fight.");
        ImGui.SameLine();
        if (bossMod.Draw(230, busy) is { } fight)
            module = downloads.BossModFight(fight.Path);
        Widgets.Tip("The timings BossMod Reborn has on GitHub. They have the mechanics, but nothing that keeps the clock right, so what your plan has for that stays.");
        if (download is { IsCompleted: true } done)
        {
            download = null;
            if (done.IsCompletedSuccessfully)
                Replace(plan, done.Result, "That timeline");
            else
                Say("Could not get the timeline: " + Problem(done), true);
            return;
        }

        if (module is { IsCompleted: true } read)
        {
            module = null;
            if (read.IsCompletedSuccessfully)
                TakeModule(plan, read.Result.Phases, read.Result.Forked);
            else
                Say("Could not get the timeline: " + Problem(read), true);
            return;
        }

        ImGui.SetNextItemWidth(Widgets.Px(80));
        ImGui.InputTextWithHint("##time", "m:ss", ref rowTime, 12);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Widgets.Px(260));
        ImGui.InputTextWithHint("##name", "Mechanic", ref rowName, 100);
        ImGui.SameLine();
        var ok = Widgets.TryClock(rowTime, out var at) && rowTime.Trim().Length > 0 && rowName.Trim().Length > 0;
        ImGui.BeginDisabled(!ok);
        if (ImGui.Button("Add"))
        {
            plan.Timeline.Add(new TimelineRow { T = at, Name = rowName.Trim() });
            (rowTime, rowName) = ("", "");
            Changed(plan);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        Widgets.Text(Widgets.Dim, "Times count from the pull.");

        if (editing != null && !plan.Timeline.Contains(editing))
            editing = null;
        if (editing is { } row)
            DrawRow(plan, row);
        if (!ImGui.BeginTable("##timeline", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(70));
        ImGui.TableSetupColumn("Mechanic", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Corrects the clock", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(100));
        ImGui.TableHeadersRow();
        for (var i = 0; i < plan.Timeline.Count; i++)
        {
            var x = plan.Timeline[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Widgets.Clock(x.T));
            ImGui.TableNextColumn();
            Widgets.Text(x.Hidden ? Widgets.Dim : Vector4.One, x.Name);
            ImGui.TableNextColumn();
            if (x.Type != SyncType.None)
                Widgets.Text(Widgets.Dim, $"{Kind(x.Type)} {string.Join(", ", x.Ids.Take(3))}{(x.Ids.Length > 3 ? "..." : "")}");
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Edit"))
                editing = x;
            ImGui.SameLine();
            if (ImGui.SmallButton("Delete"))
            {
                plan.Timeline.Remove(x);
                Changed(plan);
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>Offers the logged pulls of this duty. True if one of them just replaced the timeline.</summary>
    private bool DrawPulls(PlanData plan)
    {
        if (pulls is null || pullsOf != (plan.Cfc, recorder.Saved))
            (pulls, pullsOf) = (recorder.List(plan.Cfc), (plan.Cfc, recorder.Saved));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Widgets.Px(230));
        if (ImGui.BeginCombo("##pulls", loading != null ? "Reading..." : pulls.Count == 0 ? "No logged pulls yet" : "Use a logged pull..."))
        {
            if (pulls.Count == 0)
                Widgets.Text(Widgets.Dim, plan.Cfc == 0 ? "Pick the fight first. Pulls are saved for each fight." : "Start logging at the top, then pull the boss.");
            foreach (var x in pulls.OrderByDescending(x => x.Length))
                if (ImGui.Selectable($"{Widgets.Clock(x.Length)} long, {x.Started:d MMM HH:mm}##{x.Path}"))
                    loading = PullRecorder.Load(x);
            ImGui.EndCombo();
        }
        Widgets.Tip("Makes the timeline and phases from what the boss did. If you already added your sheet, your mechanics and mits stay, and the pull only keeps the clock right. Longest first, because it saw the most.");
        if (loading is not { IsCompleted: true } done)
            return false;
        loading = null;
        if (!done.IsCompletedSuccessfully)
        {
            Say("Could not read the log: " + Problem(done), true);
            return false;
        }
        var (phases, rows) = done.Result.Timeline();
        if (rows.All(x => x.Hidden))
        {
            Say("Nothing happened in that pull.", true);
            return false;
        }
        // A sheet that was there first keeps its rows.
        if (plan.Entries.Count > 0 && !PlanEditing.HasClock(plan))
        {
            var problems = new List<string>();
            PlanEditing.KeepSyncs(plan, new PlanData { Phases = phases, Timeline = rows }, problems);
            Changed(plan);
            Say(string.Join("\n", problems.Prepend("Your mechanics and mits stay. The pull now keeps the clock right.")), problems.Count > 0);
            return true;
        }
        (plan.Phases, plan.Timeline) = (phases, rows);
        Changed(plan);
        Say($"Made {rows.Count(x => !x.Hidden)} mechanics and {phases.Count} phase{(phases.Count == 1 ? "" : "s")} from the log. Delete the rows that need no mitigation.");
        return true;
    }

    private void TakeModule(PlanData plan, List<PresetPhase> phases, bool forked)
    {
        if (phases.Count == 0)
        {
            Say("BMR has no timings for this fight yet, so nothing was changed.", true);
            return;
        }
        var problems = new List<string>();
        PlanEditing.UseMechanics(plan, phases, problems);
        Changed(plan);
        problems.Insert(0, $"Took {plan.Timeline.Count(x => !x.Hidden && !x.Targetable && !x.Untargetable)} mechanics from BMR. " + (PlanEditing.HasClock(plan)
            ? "What corrects the clock in your plan stays."
            : "They do not correct the clock, so it only counts from the pull and from each phase's boss."));
        Say(string.Join("\n", problems.Append(GitHubPicker.BossModNote(phases.Count, forked))), problems.Count > 1);
    }

    private void Replace(PlanData plan, List<TimelineRow> rows, string what)
    {
        if (rows.Count == 0)
        {
            Say(what + " holds no timeline lines.", true);
            return;
        }
        PlanEditing.ReplaceTimeline(plan, rows);
        var synced = rows.Count(x => x.Type != SyncType.None);
        Changed(plan);
        Say($"{rows.Count} timeline rows, {synced} of them correct the clock." + (synced == 0 ? " Without any, the clock only counts from the pull and from each phase's boss." : ""));
    }

    private static string Kind(SyncType type) => type switch
    {
        SyncType.None => "Nothing", SyncType.Cast => "Cast starts", SyncType.Ability => "Ability hits", SyncType.Target => "Can be targeted", SyncType.Spawn => "Appears", _ => type.ToString(),
    };

    private void DrawRow(PlanData plan, TimelineRow row)
    {
        var changed = false;
        ImGui.PushID("row");
        ImGui.Separator();
        double? t = row.T;
        if (TimeBox("Time", ref t, 0, 80) && t is { } time)
            (row.T, changed) = (time, true);
        ImGui.SameLine();
        double? end = row.T + row.Dur;
        if (TimeBox("Last hit", ref end, 0, 80))
            (row.Dur, changed) = (Math.Max(0, (end ?? row.T) - row.T), true);
        ImGui.SameLine();
        var name = row.Name;
        ImGui.SetNextItemWidth(Widgets.Px(260));
        if (ImGui.InputText("Mechanic", ref name, 100))
            row.Name = name;
        changed |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(Widgets.Px(130));
        if (ImGui.BeginCombo("Corrects the clock when", Kind(row.Type)))
        {
            foreach (var type in new[] { SyncType.None, SyncType.Cast, SyncType.Ability, SyncType.Status, SyncType.Target })
                if (ImGui.Selectable(Kind(type), type == row.Type))
                {
                    row.Type = type;
                    if (type != SyncType.None && row.Before + row.After == 0)
                        (row.Before, row.After) = (5, 5);
                    changed = true;
                }
            ImGui.EndCombo();
        }
        if (row.Type != SyncType.None)
        {
            ImGui.SameLine();
            if (IdBox("IDs", row.Ids, out var ids))
            {
                // A new row: the old one remembers the ids it had.
                var copy = new TimelineRow { T = row.T, Name = row.Name, Dur = row.Dur, Type = row.Type, Ids = ids, Before = row.Before, After = row.After, Jump = row.Jump, Force = row.Force };
                plan.Timeline[plan.Timeline.IndexOf(row)] = copy;
                changed = true;
            }
            Widgets.Tip("Action, status or enemy ids in hexadecimal, as cactbot and BossMod write them. Several are separated by commas.");
            float before = (float)row.Before, after = (float)row.After;
            ImGui.SetNextItemWidth(Widgets.Px(80));
            if (ImGui.InputFloat("s early", ref before, 0, 0, "%.1f"))
                row.Before = Math.Clamp(before, 0, 5000);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Widgets.Px(80));
            if (ImGui.InputFloat("s late", ref after, 0, 0, "%.1f"))
                row.After = Math.Clamp(after, 0, 5000);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
            Widgets.Tip("How far off the clock may be for this to still count.");
        }
        if (ImGui.Button("Done"))
            editing = null;
        ImGui.Separator();
        ImGui.PopID();
        if (!changed)
            return;
        var keep = editing;
        Changed(plan);
        editing = keep != null && plan.Timeline.Contains(keep) ? keep : null;
    }

    // ------------------------------------------------------------------------------------------------ phases

    private void DrawPhases(PlanData plan)
    {
        Widgets.Wrapped("Every phase has its own clock, which starts when its boss can be targeted. Pull the fight once and the enemies you met can be picked here. Do not pick one that also shows up earlier in the fight.");
        if (ImGui.Button("Add a phase"))
        {
            var last = Math.Max(plan.Phases[^1].Start, plan.Timeline.Count > 0 ? plan.Timeline[^1].T : 0);
            plan.Phases.Add(new Phase { Name = $"P{plan.Phases.Count + 1}", Start = Math.Ceiling((last + 60) / 10) * 10 });
            Changed(plan);
            return;
        }
        ImGui.SameLine();
        var starts = CactbotTimeline.PhaseStarts(plan.Timeline).Where(x => plan.Phases.All(p => Math.Abs(p.Start - x) > 30)).ToList();
        ImGui.BeginDisabled(starts.Count == 0);
        if (ImGui.Button("Add one after every long gap"))
        {
            foreach (var x in starts)
                plan.Phases.Add(new Phase { Name = "", Start = x });
            PlanEditing.Tidy(plan);
            for (var i = 0; i < plan.Phases.Count; i++)
                if (plan.Phases[i].Name.Length == 0)
                    plan.Phases[i].Name = $"P{i + 1}";
            Changed(plan);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("cactbot leaves gaps of a minute or more between most phases, but not all. Check the result.");

        if (!ImGui.BeginTable("##phases", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Starts at", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(90));
        ImGui.TableSetupColumn("Boss", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(60));
        ImGui.TableHeadersRow();
        for (var i = 0; i < plan.Phases.Count; i++)
        {
            var p = plan.Phases[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var name = p.Name;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##name", ref name, 60))
                p.Name = name;
            var changed = ImGui.IsItemDeactivatedAfterEdit();
            ImGui.TableNextColumn();
            if (i == 0)
                Widgets.Text(Widgets.Dim, "the pull");
            else
            {
                double? start = p.Start;
                if (TimeBox("##start", ref start, 0, 80) && start is > 0)
                {
                    PlanEditing.MovePhase(plan, i, start.Value);
                    changed = true;
                }
            }
            ImGui.TableNextColumn();
            if (i > 0)
                changed |= DrawBoss(plan, i);
            ImGui.TableNextColumn();
            if (i > 0 && ImGui.SmallButton("Delete"))
            {
                PlanEditing.RemovePhase(plan, i);
                changed = true;
            }
            ImGui.PopID();
            if (changed)
            {
                Changed(plan);
                break;
            }
        }
        ImGui.EndTable();
    }

    private bool DrawBoss(PlanData plan, int phase)
    {
        var ids = PlanEditing.BossOf(plan, phase)?.Ids ?? [];
        var changed = false;
        ImGui.SetNextItemWidth(Widgets.Px(190));
        var known = string.Join(", ", ids.Select(x => uint.TryParse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? session.Bosses.GetValueOrDefault(n, x) : x));
        if (ImGui.BeginCombo("##boss", ids.Length == 0 ? "None" : known))
        {
            if (ImGui.Selectable("None", ids.Length == 0))
                changed = Set([]);
            foreach (var (id, name) in session.Bosses.OrderBy(x => x.Value).ToList())
                if (ImGui.Selectable($"{name}  ({id:X})", ids.Contains(id.ToString("X"))))
                    changed = Set([id.ToString("X")]);
            if (session.Bosses.Count == 0)
                Widgets.Text(Widgets.Dim, "No enemies met yet in this session.");
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (IdBox("ID", ids, out var written))
            changed = Set(written);
        return changed;

        bool Set(string[] to)
        {
            PlanEditing.SetBoss(plan, phase, to);
            return true;
        }
    }

    // ------------------------------------------------------------------------------------------------ sheet

    /// <param name="plan">Null to make a new timeline once the sheet was read.</param>
    private void Start(PlanData plan, Task<(List<SheetTable> Tables, PlanData? Own, List<string> Problems)> reading)
    {
        (sheet, sheetFor, tables) = (reading, plan.Id, []);
        Say("");
    }

    /// <summary>Takes a sheet that was read, for the fight it was meant for, even if another one is open by now.</summary>
    private void Finish()
    {
        if (sheet is not { IsCompleted: true } done)
            return;
        sheet = null;
        // It may have been deleted in the meantime.
        if (config.CustomPlans.FirstOrDefault(x => x.Id == sheetFor) is not { } plan)
            return;
        if (!done.IsCompletedSuccessfully)
            Say("The sheet could not be read: " + Problem(done), true);
        else if (done.Result.Own is { } own)
        {
            if (own.Entries.Count == 0 && own.Timeline.Count == 0)
                Say(done.Result.Problems.FirstOrDefault() ?? "That sheet is still empty, so nothing was changed.", true);
            else
                Take(plan, own, done.Result.Problems);
        }
        else
        {
            (tables, tablesFor) = (done.Result.Tables, "");
            if (tables.Count == 0)
                Say("No mitigation was found in that sheet. It needs the layout of the preset, or a table with role columns (MT, OT, D1, Scholar...).", true);
        }
    }

    /// <summary>Puts a sheet in MitPlan's own layout into the fight, which keeps its name and duty.</summary>
    private void Take(PlanData plan, PlanData read, List<string> problems)
    {
        before = new PlanData { Phases = plan.Phases, Timeline = plan.Timeline, Branches = plan.Branches, Entries = plan.Entries };
        var mechanics = read.Timeline.Count(x => !x.Hidden);
        PlanEditing.KeepSyncs(read, plan, problems);
        unread = problems;
        Fill(plan, read);
        readInto = config.CustomPlans.FirstOrDefault(x => x.Id == plan.Id);
        Say($"Filled {plan.Name} from the sheet: {mechanics} mechanic{(mechanics == 1 ? "" : "s")} and {read.Entries.Count} mitigation{(read.Entries.Count == 1 ? "" : "s")}." + (problems.Count > 0 ? $" {problems.Count} things could not be read." : ""), problems.Count > 0);
    }

    private void Fill(PlanData plan, PlanData from)
    {
        (plan.Phases, plan.Timeline, plan.Branches, plan.Entries) = (from.Phases, from.Timeline, from.Branches, from.Entries);
        Changed(plan);
    }

    private void DrawSheet(PlanData plan)
    {
        Widgets.Header("1. Fill in the preset");
        if (ImGui.Button("Open the preset"))
            Dalamud.Utility.Util.OpenLink(Downloads.Preset);
        ImGui.SameLine();
        if (ImGui.Button("Copy its link"))
            ImGui.SetClipboardText(Downloads.Preset);
        Widgets.Wrapped("- Open the preset, then choose File > Make a copy. Work in your copy.\n" +
                        "- Write the time and name of each mechanic, and the mits under each role. Fill in both the Party mits and the Personal mits tab.\n" +
                        "- Times count from the start of the phase. Its \"How to\" and \"Skills\" tabs show what you can write.");

        Widgets.Header("2. Add your sheet");
        ImGui.BeginDisabled(sheet != null);
        ImGui.SetNextItemWidth(Widgets.Px(460));
        ImGui.InputTextWithHint("##link", "Paste the link of your copy", ref link, 400);
        ImGui.SameLine();
        ImGui.BeginDisabled(Downloads.SheetUrl(link) is null);
        if (ImGui.Button("Read the link"))
        {
            if (Downloads.SheetUrl(link) == Downloads.SheetUrl(Downloads.Preset))
                Say("That is the empty preset. Paste the link of your own copy.", true);
            else
                Start(plan, downloads.Sheet(link, session.Book, plan.Level));
        }
        ImGui.EndDisabled();
        Widgets.Wrapped("In Google Sheets, press Share and set General access to \"Anyone with the link\", or MitPlan cannot read it.");
        if (ImGui.Button("Choose a file from my PC..."))
        {
            dialog ??= new FileDialogManager();
            var id = plan.Id;
            dialog.OpenFileDialog("Choose your mit sheet", "Excel sheet{.xlsx}", (ok, path) =>
            {
                if (ok && sheet is null && config.CustomPlans.FirstOrDefault(x => x.Id == id) is { } to)
                    Start(to, Downloads.SheetFile(path, session.Book, to.Level));
            });
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        Widgets.Text(Widgets.Dim, "In Google Sheets: File > Download > Microsoft Excel (.xlsx)");
        if (sheet != null)
            Widgets.Text(Widgets.Dim, "Reading the sheet...");
        // Every change makes a new plan object. After one, going back would lose it.
        if (before != null && ReferenceEquals(readInto, plan))
        {
            if (ImGui.Button("Undo reading the sheet"))
            {
                Fill(plan, before);
                (before, unread) = (null, []);
                Say("The plan is as it was before.");
                return;
            }
            foreach (var x in unread.Take(30))
                Widgets.Text(Widgets.Now, x);
            if (unread.Count > 30)
                Widgets.Text(Widgets.Now, $"...and {unread.Count - 30} more.");
        }
        if (tables.Count == 0)
            return;
        Widgets.Header("3. Match the times");
        Widgets.Wrapped("This sheet does not have the layout of the preset, so its rows have to be matched to the timeline.");
        // Times depend on the fight, so they are matched again when another one is open.
        if (tablesFor != plan.Id)
        {
            (tablesFor, placed) = (plan.Id, 0);
            foreach (var t in tables)
                t.Use = false;
        }
        // One table a frame, so that a big sheet does not freeze the game.
        if (placed < tables.Count)
        {
            SheetImport.Place(tables[placed++], plan);
            Widgets.Text(Widgets.Dim, $"Matching times, {placed} of {tables.Count}...");
            return;
        }
        if (plan.Timeline.Count == 0)
            Widgets.Text(Widgets.Soon, "This fight has no timeline, so only the times written in the sheet can be used. Add a timeline first if you can.");

        var ready = tables.Where(x => x.Use && x.Rows.Any(r => r.T != null)).ToList();
        var missing = tables.Where(x => x.Use).Sum(x => x.Rows.Count(r => r.T is null));
        ImGui.BeginDisabled(ready.Count == 0);
        if (ImGui.Button("Add the ticked tables to the plan"))
        {
            var added = SheetImport.Apply(ready, plan, session.Book);
            Changed(plan);
            Say($"Added {added} mitigations. They are in the Current Plan tab." + (missing > 0 ? $" {missing} rows without a time were left out." : ""));
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Match the times again"))
            placed = 0;
        Widgets.Tip("After changing the timeline or phases. Times and phases you corrected here are matched anew too.");
        ImGui.SameLine();
        Widgets.Text(missing > 0 ? Widgets.Now : Widgets.Dim, missing > 0 ? $"{missing} rows need a time" : "Tick the tables you want and check their times.");

        if (ImGui.BeginChild("##tables"))
            for (var i = 0; i < tables.Count; i++)
            {
                ImGui.PushID(i);
                var t = tables[i];
                var use = t.Use;
                if (ImGui.Checkbox("##use", ref use))
                    t.Use = use;
                ImGui.SameLine();
                var count = t.Rows.Count(x => x.T != null);
                if (ImGui.CollapsingHeader($"{t.Name}  ({count} of {t.Rows.Count} rows have a time)###table"))
                    DrawTable(plan, t);
                ImGui.PopID();
            }
        ImGui.EndChild();
    }

    private void DrawTable(PlanData plan, SheetTable table)
    {
        var phase = table.Phase;
        ImGui.SetNextItemWidth(Widgets.Px(200));
        if (ImGui.BeginCombo("Phase", phase < 0 ? "Whole fight" : plan.Phases[phase].Name))
        {
            for (var i = -1; i < plan.Phases.Count; i++)
                if (ImGui.Selectable($"{(i < 0 ? "Whole fight" : plan.Phases[i].Name)}##{i}", i == phase))
                {
                    table.Phase = i;
                    SheetImport.Match(table, plan);
                }
            ImGui.EndCombo();
        }
        if (ImGui.TreeNode("Columns"))
        {
            foreach (var c in table.Columns)
            {
                var who = c.Who;
                if (Widgets.Pick($"{c.Header}##{c.Column}", [.. SheetImport.Audiences.Select(x => x.Id)], ref who, x => SheetImport.Audiences.First(a => a.Id == x).Name, 200))
                    c.Who = who;
            }
            ImGui.TreePop();
        }
        double from = table.Phase < 0 ? 0 : plan.Phases[table.Phase].Start, to = table.Phase < 0 ? double.MaxValue : plan.PhaseEnd(table.Phase);
        if (!ImGui.BeginTable("##rows", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("In the sheet", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("First hit", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(80));
        ImGui.TableSetupColumn("Last hit", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(80));
        ImGui.TableSetupColumn("On the timeline", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableHeadersRow();
        foreach (var r in table.Rows)
        {
            ImGui.PushID(r.First);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Widgets.Text(r.T is null ? Widgets.Now : r.Unsure ? Widgets.Soon : Vector4.One, r.Label);
            Widgets.Tip(r.T is null ? "Nothing on the timeline has this name. Type a time or pick the mechanic, or it is left out." : r.Unsure ? "A guess. Please check it." : "Matched by name.");
            ImGui.TableNextColumn();
            var first = r.T;
            if (TimeBox("##first", ref first, from, 70))
            {
                var length = r.T is { } was ? r.End - was : 0;
                (r.T, r.End, r.Unsure) = (first, (first ?? 0) + length, false);
            }
            ImGui.TableNextColumn();
            double? last = r.T is null ? null : r.End;
            if (TimeBox("##last", ref last, from, 70) && r.T is { } start)
                r.End = Math.Max(start, last ?? start);
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            var at = plan.Timeline.FirstOrDefault(x => !x.Hidden && x.T == r.T);
            if (ImGui.BeginCombo("##event", at?.Name ?? (r.T is null ? "Pick..." : "")))
            {
                if (ImGui.Selectable("Leave out", r.T is null))
                    r.T = null;
                foreach (var x in plan.Timeline.Where(x => !x.Hidden && x.T >= from && x.T < to))
                    if (ImGui.Selectable($"{Widgets.Clock(x.T - from)}  {x.Name}##{x.T}", x == at))
                        (r.T, r.End, r.Unsure) = (x.T, x.T + x.Dur, false);
                ImGui.EndCombo();
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    // ------------------------------------------------------------------------------------------------ inputs

    /// <summary>A time shown from <paramref name="from"/> on. True once a new valid time was typed; empty means none.</summary>
    private bool TimeBox(string label, ref double? value, double from, float width)
    {
        var text = value is { } v ? Widgets.Clock(v - from) : "";
        ImGui.SetNextItemWidth(Widgets.Px(width));
        if (ImGui.InputTextWithHint(label, "m:ss", ref text, 12))
            typed = text;
        if (!ImGui.IsItemDeactivatedAfterEdit())
            return false;
        if (typed.Trim().Length == 0)
        {
            value = null;
            return true;
        }
        if (!Widgets.TryClock(typed, out var seconds))
            return false;
        value = from + seconds;
        return true;
    }

    private bool IdBox(string label, string[] ids, out string[] changed)
    {
        var text = string.Join(", ", ids);
        changed = ids;
        ImGui.SetNextItemWidth(Widgets.Px(130));
        if (ImGui.InputTextWithHint(label, "hex", ref text, 200))
            typed = text;
        if (!ImGui.IsItemDeactivatedAfterEdit())
            return false;
        var parts = typed.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? x[2..] : x).ToArray();
        if (parts.Any(x => !uint.TryParse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)))
        {
            Say("IDs are hexadecimal numbers, such as B4D7.", true);
            return false;
        }
        changed = [.. parts.Select(x => x.ToUpperInvariant())];
        return true;
    }

    private static string Problem(Task task) => task.Exception?.GetBaseException() switch
    {
        null => "it was stopped.",
        TaskCanceledException => "it took too long.",
        { } e => e.Message,
    };
}
