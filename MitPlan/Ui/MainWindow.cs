using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>Plan browser and editor, settings.</summary>
public sealed class MainWindow : Window
{
    private readonly Session session;
    private readonly Configuration config;
    private readonly Overlay overlay;
    private readonly Icons icons;
    private readonly Action save;
    private readonly Func<(uint Cfc, string Name, int Level)> currentDuty;
    private readonly EntryEditor editor;

    private bool onlyMine = true;
    private int phase;
    private string message = "";

    public MainWindow(Session session, Configuration config, Overlay overlay, Icons icons, Action save, Func<(uint, string, int)> currentDuty)
        : base("MitPlan##MitPlanMain")
    {
        (this.session, this.config, this.overlay, this.icons, this.save, this.currentDuty) = (session, config, overlay, icons, save, currentDuty);
        editor = new EntryEditor(session);
        Size = new Vector2(900, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnClose() => overlay.Preview = false;

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("##tabs"))
            return;
        if (ImGui.BeginTabItem("Plan"))
        {
            DrawPlan();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Settings"))
        {
            DrawSettings();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        editor.Draw();
    }

    private void DrawPlan()
    {
        var id = config.PlanId;
        var plans = session.Plans.ToDictionary(x => x.Id, x => x.Name);
        if (Widgets.Pick("Fight", [.. plans.Keys], ref id, x => plans.GetValueOrDefault(x, x), 380))
        {
            session.Select(id);
            phase = 0;
        }
        var player = session.Player;
        if (Widgets.PickPlayer(ref player, session.Plan))
            session.SetPlayer(player);
        phase = Math.Clamp(phase, 0, session.Plan.Phases.Count - 1);

        DrawTest();
        DrawFiles();
        ImGui.Separator();

        if (ImGui.BeginTabBar("##phases", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            for (var i = 0; i < session.Plan.Phases.Count; i++)
                if (ImGui.BeginTabItem($"{session.Plan.Phases[i].Name}##phase{i}"))
                {
                    phase = i;
                    ImGui.EndTabItem();
                }
            ImGui.EndTabBar();
        }
        ImGui.Checkbox("Only what I press", ref onlyMine);
        ImGui.SameLine();
        if (ImGui.Button("Add mitigation"))
            editor.Open(new Entry
            {
                Id = "u" + Guid.NewGuid().ToString("N"), Phase = phase, T = session.Plan.Phases[phase].Start, End = session.Plan.Phases[phase].Start,
                Skill = "reprisal", Who = new Audience { Slots = player.Slot == "H" ? [] : [player.Slot], Jobs = player.Slot == "H" ? [player.Job] : [] },
            }, true);
        ImGui.SameLine();
        Widgets.Text(Widgets.Dim, "Times count from the start of the phase.");

        if (onlyMine && Jobs.IsTank(player.Job))
        {
            if (ImGui.BeginTabBar("##kinds"))
            {
                if (ImGui.BeginTabItem("Party mits"))
                {
                    DrawMine(false);
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Personal mits"))
                {
                    DrawMine(true);
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        else if (onlyMine)
            DrawMine(null);
        else
            DrawEveryone();
    }

    private void DrawTest()
    {
        if (!session.Testing)
        {
            if (session.Clock.State == ClockState.Stopped && ImGui.Button("Test this phase"))
                session.StartTest(phase);
            Widgets.Tip("Plays the callouts of the open phase as if you were in the fight.");
            return;
        }
        if (ImGui.Button("Stop test"))
        {
            session.StopCombat();
            return;
        }
        ImGui.SameLine();
        if (ImGui.Button("+10 s"))
            session.SkipTest(10);
        ImGui.SameLine();
        ImGui.TextUnformatted($"{session.Plan.Phases[session.Clock.Phase].Name}  {Relative(session.Time, session.Clock.Phase)}");
    }

    private void DrawFiles()
    {
        ImGui.SameLine();
        if (ImGui.Button("Copy plan"))
        {
            ImGui.SetClipboardText(JsonSerializer.Serialize(session.Plan, PlanData.Json));
            message = "Plan copied to the clipboard.";
        }
        Widgets.Tip("Copies this plan, with your changes, so somebody else can paste it.");
        ImGui.SameLine();
        if (ImGui.Button("Paste plan"))
            message = Paste(ImGui.GetClipboardText());
        Widgets.Tip("Adds a plan somebody copied. It is kept as a separate custom plan.");
        ImGui.SameLine();
        if (ImGui.Button("New plan for this duty"))
        {
            var (cfc, name, level) = currentDuty();
            if (cfc == 0)
                message = "Enter the duty first.";
            else
                session.AddCustom(new PlanData { Id = "custom-" + Guid.NewGuid().ToString("N"), Name = name, Cfc = cfc, Level = level, Phases = [new Phase { Name = "P1" }] });
        }
        var hold = ImGui.GetIO().KeyCtrl;
        ImGui.SameLine();
        ImGui.BeginDisabled(!hold);
        if (session.IsBuiltIn(session.Plan.Id))
        {
            if (ImGui.Button("Undo all my changes"))
                session.ResetPlan();
        }
        else if (ImGui.Button("Delete this plan"))
        {
            session.DeleteCustom(session.Plan.Id);
            phase = 0;
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Hold Ctrl and click.");
        if (message.Length > 0)
            Widgets.Text(Widgets.Soon, message);
    }

    private string Paste(string text)
    {
        try
        {
            var plan = JsonSerializer.Deserialize<PlanData>(text, PlanData.Json);
            if (plan is not { Phases.Count: > 0 } || plan.Name.Length == 0)
                return "The clipboard does not hold a MitPlan plan.";
            foreach (var row in plan.Timeline)
                row.Matches(0); // throws on ids that are not hexadecimal
            foreach (var e in plan.Entries)
                e.Phase = plan.PhaseAt(e.T);
            plan.Entries.RemoveAll(x => session.Book.Find(x.Skill) is null);
            plan.Id = "custom-" + Guid.NewGuid().ToString("N");
            plan.Name += " (pasted)";
            session.AddCustom(plan);
            phase = 0;
            return $"Added {plan.Name} with {plan.Entries.Count} mitigations.";
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException or NullReferenceException or OverflowException)
        {
            return "The clipboard does not hold a MitPlan plan.";
        }
    }

    private void DrawMine(bool? personal)
    {
        var rows = session.Schedule.Where(x => x.Phase == phase && (personal is null || x.Skill.Def.Personal == personal))
            .OrderBy(x => x.ShowAt - session.Plan.Origin(phase, x.ShowAt)).ToList();
        if (rows.Count == 0)
        {
            Widgets.Text(Widgets.Dim, "Nothing to press here.");
            return;
        }
        if (!Table("##mine", "Press at", "Skill", "Covers", "Note", ""))
            return;
        foreach (var press in rows)
        {
            ImGui.PushID(press.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Relative(press.ShowAt, phase));
            ImGui.TableNextColumn();
            SkillCell(press.Skill, press.Name);
            if (press.OnCooldown)
            {
                ImGui.SameLine();
                Widgets.Text(Widgets.Now, "(on cooldown)");
                Widgets.Tip("An earlier press in this phase still has this on cooldown, so it is not called out.");
            }
            ImGui.TableNextColumn();
            foreach (var e in press.Covers)
            {
                ImGui.PushID(e.Id);
                if (ImGui.Selectable($"{Relative(e.T, phase)}  {e.Mech}{Order(e.T)}{(e.Carry ? "  (carried over)" : "")}"))
                    editor.Open(e, false);
                Widgets.Tip("Click to edit. " + e.Src);
                ImGui.PopID();
            }
            ImGui.TableNextColumn();
            Widgets.Wrapped(press.Skill.Key == "text" ? "" : press.Notes);
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Edit"))
                editor.Open(press.Covers[0], false);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawEveryone()
    {
        if (!Table("##all", "Hit", "Mechanic", "Skill", "For", "Note", ""))
            return;
        var edits = config.Edits.GetValueOrDefault(session.Plan.Id);
        foreach (var e in session.Plan.Entries.Where(x => x.Phase == phase).OrderBy(x => x.T - session.Plan.Origin(phase, x.T)))
        {
            ImGui.PushID(e.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Relative(e.T, phase));
            ImGui.TableNextColumn();
            Widgets.Wrapped(e.Mech + Order(e.T));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(session.Book.Find(e.Skill)?.Name ?? e.Skill);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(e.Who.ToString());
            ImGui.TableNextColumn();
            Widgets.Wrapped(e.Note);
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Edit"))
                editor.Open(e, false);
            if (edits?.Changed.ContainsKey(e.Id) == true)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Undo"))
                {
                    session.RestoreEntry(e.Id);
                    ImGui.PopID();
                    break;
                }
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static bool Table(string id, params string[] columns)
    {
        if (!ImGui.BeginTable(id, columns.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY))
            return false;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var name in columns)
            ImGui.TableSetupColumn(name, name is "Press at" or "Hit" or "" ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch,
                name is "Press at" or "Hit" ? Widgets.Px(60) : name.Length == 0 ? Widgets.Px(90) : 1);
        ImGui.TableHeadersRow();
        return true;
    }

    private void SkillCell(Skill skill, string name)
    {
        ImGui.Image(icons.Of(skill), new Vector2(20, 20));
        ImGui.SameLine();
        ImGui.TextUnformatted(name + (skill.Def.Buddy ? $" > {session.Player.CoTank}" : ""));
    }

    private string Order(double t) => session.Plan.BranchAt(t) is { } branch ? $"  ({branch.Name})" : "";

    private string Relative(double t, int p) => Widgets.Clock(t - session.Plan.Origin(p, t));

    private void DrawSettings()
    {
        var rebuild = false;
        var changed = false;
        Widgets.Header("Callouts");
        changed |= Check("Show callouts", config.ShowOverlay, x => config.ShowOverlay = x);
        var preview = overlay.Preview;
        if (ImGui.Checkbox("Show samples to place the windows", ref preview))
            overlay.Preview = preview;
        changed |= Check("Lock windows (clicks go through them)", config.LockOverlay, x => config.LockOverlay = x);
        rebuild |= Check("Personal mits", config.ShowPersonal, x => config.ShowPersonal = x);
        rebuild |= Check("Healing reminders (Assize, Earthly Star, Indomitability...)", config.ShowHealing, x => config.ShowHealing = x);
        changed |= Check("Hide a callout once I press it", config.HideWhenPressed, x => config.HideWhenPressed = x);
        rebuild |= Slider("Earliest callout before a single hit (s)", config.MaxLead, 3, 20, x => config.MaxLead = x);
        Widgets.Tip("When one press covers several hits, the callout waits until it lasts to the last one, whatever is set here.");
        changed |= Slider("Keep on screen after the hit (s)", config.Linger, 0, 10, x => config.Linger = x);
        changed |= Slider("Upcoming presses", config.UpcomingCount, 0, 10, x => config.UpcomingCount = (int)x);
        changed |= Slider("Upcoming looks ahead (s)", config.UpcomingSeconds, 5, 60, x => config.UpcomingSeconds = x);

        Widgets.Header("Look");
        ImGui.TextUnformatted("Show in a callout");
        // One of the three has to stay, or there would be nothing to see.
        var parts = (config.ShowIcon ? 1 : 0) + (config.ShowName ? 1 : 0) + (config.ShowDescription ? 1 : 0);
        changed |= Part("Skill icon", config.ShowIcon, parts, x => config.ShowIcon = x);
        ImGui.SameLine();
        changed |= Part("Skill name", config.ShowName, parts, x => config.ShowName = x);
        ImGui.SameLine();
        changed |= Part("Description", config.ShowDescription, parts, x => config.ShowDescription = x);
        Widgets.Tip("The mechanic the press is for.");
        ImGui.SameLine();
        changed |= Check("Countdown", config.ShowCountdown, x => config.ShowCountdown = x);
        if (config.ShowDescription)
            changed |= Check("Add the sheet's notes to the description", config.ShowNotes, x => config.ShowNotes = x);
        changed |= Slider("Icon size", config.IconSize, 16, 96, x => config.IconSize = x);
        changed |= Slider("Text size", config.TextScale, 0.5f, 3, x => config.TextScale = x);
        changed |= Slider("Background", config.Background, 0, 1, x => config.Background = x);
        var color = config.TextColor;
        if (ImGui.ColorEdit4("Text colour", ref color, ImGuiColorEditFlags.NoInputs))
            config.TextColor = color;
        changed |= ImGui.IsItemDeactivatedAfterEdit();

        Widgets.Header("Sound");
        var audio = config.Audio.ToString();
        if (Widgets.Pick("When a callout appears", Enum.GetNames<AlertAudio>(), ref audio, x => x switch
            {
                "Off" => "No sound", "Sound" => "Beep", "SpeakSkill" => "Say the skill", _ => "Say my text",
            }))
        {
            config.Audio = Enum.Parse<AlertAudio>(audio);
            changed = true;
        }
        if (config.Audio == AlertAudio.SpeakCustom)
        {
            var text = config.SpeakText;
            if (ImGui.InputText("Text ({skill} is the skill)", ref text, 200))
                config.SpeakText = text;
            changed |= ImGui.IsItemDeactivatedAfterEdit();
        }

        Widgets.Header("Fight");
        changed |= Check("Ask for job and role when entering a fight", config.PopupOnEnter, x => config.PopupOnEnter = x);
        changed |= Check("Show the mechanic timeline", config.ShowTimeline, x => config.ShowTimeline = x);
        changed |= Slider("Timeline rows", config.TimelineRows, 3, 20, x => config.TimelineRows = (int)x);
        changed |= Slider("Timeline background", config.TimelineBackground, 0, 1, x => config.TimelineBackground = x);

        ImGui.Spacing();
        Widgets.Text(Widgets.Dim, "Fight timelines are based on cactbot (Apache License 2.0).");
        if (rebuild)
            session.Rebuild();
        if (changed || rebuild)
            save();
    }

    private static bool Part(string label, bool value, int shown, Action<bool> set)
    {
        ImGui.BeginDisabled(value && shown == 1);
        var changed = Check(label, value, set);
        ImGui.EndDisabled();
        return changed;
    }

    private static bool Check(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value))
            return false;
        set(value);
        return true;
    }

    private static bool Slider(string label, float value, float min, float max, Action<float> set)
    {
        ImGui.SetNextItemWidth(Widgets.Px(220));
        if (ImGui.SliderFloat(label, ref value, min, max, max > 5 ? "%.0f" : "%.2f"))
            set(Math.Clamp(value, min, max));
        // Saved once the slider is let go, not on every frame of a drag.
        return ImGui.IsItemDeactivatedAfterEdit();
    }
}
