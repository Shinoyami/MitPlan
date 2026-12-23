using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>The callouts, and the optional mechanic timeline.</summary>
public sealed class Overlay(Session session, Configuration config, Icons icons, Speaker speaker, Func<Skill, float> cooldown, Action save)
{
    private readonly HashSet<string> announced = [];

    /// <summary>Shows sample callouts so the overlay can be placed and styled.</summary>
    public bool Preview { get; set; }

    public void Draw()
    {
        var now = session.Now;
        var clock = session.Clock;
        var active = session.Callouts.Active(clock, now);
        Announce(active);
        if (config.ShowOverlay)
            DrawCallouts(active, now);
        if (config.ShowTimeline)
            DrawTimeline(now);
    }

    private void Announce(List<Press> active)
    {
        // A press that is no longer on screen may be announced again after a wipe or a loop.
        announced.IntersectWith(active.Select(x => x.Id));
        var fresh = active.Where(x => announced.Add(x.Id)).Select(x => x.Skill.Def.Buddy ? x.Name + " on co-tank" : x.Name).Distinct().ToList();
        if (fresh.Count == 0)
            return;
        var skills = string.Join(", ", fresh);
        switch (config.Audio)
        {
            case AlertAudio.Sound: Speaker.Beep(); break;
            case AlertAudio.SpeakSkill: speaker.Say(skills); break;
            case AlertAudio.SpeakCustom:
                speaker.Say(config.SpeakText.Replace("{skills}", skills, StringComparison.OrdinalIgnoreCase)
                    .Replace("{skill}", skills, StringComparison.OrdinalIgnoreCase));
                break;
        }
    }

    private void DrawCallouts(List<Press> active, double now)
    {
        var clock = session.Clock;
        var t = clock.Time(now);
        var upcoming = session.Callouts.Upcoming(clock, now, config.UpcomingSeconds, config.UpcomingCount);
        if (Preview && clock.State == ClockState.Stopped)
        {
            var sample = session.Callouts.Presses.Where(x => !x.Skill.Def.Text).ToList();
            active = [.. sample.Where(x => !x.Skill.Def.Personal).Take(2), .. sample.Where(x => x.Skill.Def.Personal).Take(1)];
            upcoming = [.. sample.Except(active).Take(config.UpcomingCount)];
            t = active.Count > 0 ? active.Min(x => x.Hit) - 4 : 0;
        }
        var transition = clock.State == ClockState.Transition;
        if (active.Count == 0 && upcoming.Count == 0 && !transition)
            return;

        ImGui.SetNextWindowPos(new Vector2(700, 300), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(config.Background);
        if (ImGui.Begin("MitPlan##MitPlanCallouts", Flags()))
        {
            ImGui.SetWindowFontScale(config.TextScale);
            if (transition)
                Widgets.Text(Widgets.Good, $"{session.Plan.Phases[clock.Phase].Name} over. Next: {session.Plan.Phases[clock.Phase + 1].Name}");
            Section("Party", [.. active.Where(x => !x.Skill.Def.Personal)], t);
            Section("Personal", [.. active.Where(x => x.Skill.Def.Personal)], t);
            if (upcoming.Count > 0)
            {
                if (active.Count > 0)
                    ImGui.Separator();
                foreach (var press in upcoming)
                    DrawUpcoming(press, transition ? null : press.ShowAt - t);
            }
            ImGui.SetWindowFontScale(1);
        }
        ImGui.End();
    }

    private void Section(string title, List<Press> presses, double t)
    {
        if (presses.Count == 0)
            return;
        // Only tanks have two kinds of mitigation to tell apart.
        if (Jobs.IsTank(session.Player.Job))
            Widgets.Text(Widgets.Dim, title);
        foreach (var press in presses)
            DrawPress(press, t);
    }

    private void DrawPress(Press press, double t)
    {
        var left = press.Hit - t;
        var name = Name(press);
        var notes = config.ShowDescription && config.ShowNotes && press.Skill.Key != "text" ? press.Notes : "";
        var words = name.Length > 0 || config.ShowCountdown || config.ShowDescription;
        if (config.ShowIcon)
        {
            ImGui.Image(icons.Of(press.Skill), new Vector2(config.IconSize, config.IconSize) * config.TextScale);
            Highlight(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (cooldown(press.Skill) is > 0.5f and var wait)
                CooldownText(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), wait);
            if (!words)
                return;
            ImGui.SameLine();
        }
        ImGui.BeginGroup();
        if (name.Length > 0)
            Widgets.Text(config.TextColor, name);
        if (config.ShowCountdown)
        {
            if (name.Length > 0)
                ImGui.SameLine();
            // Custom text is not always something to use.
            Widgets.Text(left <= 5 ? Widgets.Soon : config.TextColor, $"{(press.Skill.Def.Text ? "now" : "use now")} {left:0.0}");
        }
        if (config.ShowDescription)
            Widgets.Text(name.Length > 0 ? Widgets.Dim : config.TextColor, Short(press.Mechanics, 60));
        if (notes.Length > 0)
            Widgets.Text(Widgets.Dim, Short(notes, 80));
        ImGui.EndGroup();
    }

    private void DrawUpcoming(Press press, double? wait)
    {
        var name = Name(press);
        // With neither icon nor name, the mechanic is all there is to tell presses apart.
        var mechanic = config.ShowDescription && (wait is null || (!config.ShowIcon && name.Length == 0)) ? Short(press.Mechanics, 40) : "";
        var text = string.Join("  ", new[]
        {
            name, mechanic.Length > 0 && name.Length > 0 ? "for " + mechanic : mechanic, config.ShowCountdown && wait is { } s ? $"in {Math.Ceiling(s):0}" : "",
        }.Where(x => x.Length > 0));
        if (config.ShowIcon)
        {
            ImGui.Image(icons.Of(press.Skill), new Vector2(20, 20) * config.TextScale);
            if (text.Length > 0)
                ImGui.SameLine();
        }
        if (text.Length > 0)
            Widgets.Text(Widgets.Dim, text);
    }

    /// <summary>With names off, only what the icon cannot tell: custom text, and that it goes on the co-tank.</summary>
    private string Name(Press press)
    {
        var target = press.Skill.Def.Buddy ? $"> {session.Player.CoTank}" : "";
        return config.ShowName || press.Skill.Def.Text ? $"{press.Name} {target}".TrimEnd() : config.ShowIcon ? target : "";
    }

    private void DrawTimeline(double now)
    {
        var clock = session.Clock;
        if (clock.State == ClockState.Stopped && !Preview)
            return;
        var t = clock.State == ClockState.Stopped ? 0 : clock.Time(now);
        var plan = session.Plan;
        var end = plan.PhaseEnd(clock.Phase);
        var rows = plan.Timeline.Where(x => !x.Hidden && x.T >= t - 2 && x.T < end && x.T <= t + 40).Take(config.TimelineRows).ToList();
        ImGui.SetNextWindowPos(new Vector2(1050, 300), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(config.TimelineBackground);
        if (ImGui.Begin("MitPlan timeline##MitPlanTimeline", Flags()))
        {
            Widgets.Text(Widgets.Dim, $"{plan.Phases[clock.Phase].Name}  {Widgets.Clock(t - plan.Origin(clock.Phase, t))}" +
                                           (clock.State == ClockState.Transition ? "  (phase over)" : clock.Estimated ? "  (estimated)" : ""));
            if (clock.State != ClockState.Transition && ImGui.BeginTable("##rows", 2, ImGuiTableFlags.SizingFixedFit))
            {
                foreach (var row in rows)
                {
                    var left = row.T - t;
                    var color = left <= 0 ? Widgets.Now : left <= 5 ? Widgets.Soon : Vector4.One;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    Widgets.Text(color, left <= 0 ? "NOW" : $"{left:0.0}");
                    ImGui.TableNextColumn();
                    Widgets.Text(color, row.Name);
                }
                ImGui.EndTable();
            }
        }
        ImGui.End();
    }

    public void ToggleTimeline()
    {
        config.ShowTimeline = !config.ShowTimeline;
        save();
    }

    private ImGuiWindowFlags Flags() => ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse |
                                        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoScrollbar |
                                        (config.LockOverlay ? ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs : 0);

    private static void CooldownText(Vector2 min, Vector2 max, float seconds)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.65f)));
        var text = $"{seconds:0}";
        var size = ImGui.CalcTextSize(text);
        draw.AddText((min + max - size) / 2, ImGui.GetColorU32(Widgets.Now), text);
    }

    private static void Highlight(Vector2 min, Vector2 max)
    {
        var pulse = 0.65f + 0.35f * MathF.Sin((float)ImGui.GetTime() * 5);
        ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(new Vector4(1, 0.8f, 0.15f, pulse)), 3, ImDrawFlags.None, 2.5f);
    }

    private static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 3)] + "...";
}
