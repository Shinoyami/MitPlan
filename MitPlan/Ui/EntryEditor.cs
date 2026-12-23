using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>Edits one mitigation of the selected plan.</summary>
public sealed class EntryEditor(Session session)
{
    private static readonly string[] AllSlots = ["MT", "OT", "M1", "M2", "R1", "R2", "FR", "FC"];

    private Entry? entry;
    private bool isNew, opened;
    private string from = "", to = "", search = "", planId = "";

    public void Open(Entry source, bool add)
    {
        entry = source.Clone();
        isNew = add;
        opened = true;
        search = "";
        planId = session.Plan.Id;
        SetTimes();
    }

    private double Start => session.Plan.Origin(entry!.Phase, entry.T);

    private void SetTimes()
    {
        from = Widgets.Clock(entry!.T - Start);
        to = entry.End > entry.T ? Widgets.Clock(entry.End - Start) : "";
    }

    public void Draw()
    {
        if (entry is null)
            return;
        // The fight was switched while the editor was open.
        if (planId != session.Plan.Id)
        {
            entry = null;
            return;
        }
        if (opened)
            ImGui.SetNextWindowFocus();
        opened = false;
        var open = true;
        if (ImGui.Begin((isNew ? "Add mitigation" : "Edit mitigation") + "###MitPlanEntry", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize))
            Fields(entry);
        ImGui.End();
        if (!open)
            entry = null;
    }

    private void Fields(Entry e)
    {
        var phases = session.Plan.Phases;
        ImGui.SetNextItemWidth(Widgets.Px(280));
        if (ImGui.BeginCombo("Phase", phases[e.Phase].Name))
        {
            for (var i = 0; i < phases.Count; i++)
                if (ImGui.Selectable($"{phases[i].Name}##{i}", i == e.Phase))
                {
                    var moved = phases[i].Start - Start;
                    (e.Phase, e.T, e.End) = (i, e.T + moved, e.End + moved);
                }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(Widgets.Px(280));
        if (ImGui.BeginCombo("From the timeline", "Pick a mechanic..."))
        {
            foreach (var row in session.Plan.Timeline.Where(x => !x.Hidden && x.T >= Start && x.T < session.Plan.PhaseEnd(e.Phase)))
                if (ImGui.Selectable($"{Widgets.Clock(row.T - Start)}  {row.Name}##{row.T}"))
                {
                    e.T = e.End = row.T;
                    e.Mech = row.Name;
                    SetTimes();
                }
            ImGui.EndCombo();
        }

        var mech = e.Mech;
        ImGui.SetNextItemWidth(Widgets.Px(280));
        if (ImGui.InputText("Mechanic", ref mech, 120))
            e.Mech = mech;
        ImGui.SetNextItemWidth(Widgets.Px(90));
        ImGui.InputText("Hit at (m:ss)", ref from, 12);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Widgets.Px(90));
        ImGui.InputText("Last hit", ref to, 12);
        Widgets.Tip("Only for mechanics that hit several times. Leave empty for a single hit.");

        ImGui.SetNextItemWidth(Widgets.Px(280));
        if (ImGui.BeginCombo("Skill", session.Book.Find(e.Skill)?.Name ?? e.Skill))
        {
            ImGui.InputTextWithHint("##search", "Search", ref search, 40);
            foreach (var s in session.Book.All.Where(x => x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                                          x.Alias.Any(a => a.Contains(search, StringComparison.OrdinalIgnoreCase))))
                if (ImGui.Selectable($"{s.Name}{(s.Buddy && s.Generic.Count == 0 ? " (on co-tank)" : "")}{(s.Jobs.Length > 0 ? $"  [{string.Join(", ", s.Jobs)}]" : "")}##{s.Key}", s.Key == e.Skill))
                    e.Skill = s.Key;
            ImGui.EndCombo();
        }

        var note = e.Note;
        ImGui.SetNextItemWidth(Widgets.Px(280));
        if (ImGui.InputText("Note", ref note, 300))
            e.Note = note;

        Widgets.Header("For");
        Widgets.Text(Widgets.Dim, "Nothing ticked means anyone who has the skill.");
        e.Who.Slots = Ticks("slot", AllSlots, e.Who.Slots, 8);
        e.Who.Jobs = Ticks("job", Jobs.All, e.Who.Jobs, 8);
        Widgets.Text(Widgets.Dim, "Only with this co-tank");
        e.Who.Co = Ticks("co", Jobs.Tanks, e.Who.Co, 8);
        if (e.Who.Prio.Length > 0)
        {
            Widgets.Text(Widgets.Dim, $"Goes to the first tank in {string.Join(" > ", e.Who.Prio)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove rule"))
                e.Who.Prio = [];
        }
        var carry = e.Carry;
        if (ImGui.Checkbox("Should still be running from the previous press", ref carry))
            e.Carry = carry;

        ImGui.Separator();
        var ok = Widgets.TryClock(from, out var a);
        var b = a;
        ok &= to.Trim().Length == 0 || Widgets.TryClock(to, out b);
        var limit = session.Plan.PhaseEnd(e.Phase);
        var problem = !ok ? "Write times as 1:22 or 1:22.5." : b < a ? "The last hit is before the first." :
            Start + b >= limit ? $"This phase is only {Widgets.Clock(limit - Start)} long." : "";
        ImGui.BeginDisabled(problem.Length > 0);
        if (ImGui.Button("Save", new Vector2(Widgets.Px(100), 0)))
        {
            // Only touch a time that was really edited: the text shows tenths, the plan may be finer.
            if (from != Widgets.Clock(e.T - Start))
                e.T = Start + a;
            e.End = to.Trim().Length == 0 ? e.T : to != Widgets.Clock(e.End - Start) ? Start + b : e.End;
            if (e.End < e.T)
                e.End = e.T;
            session.SaveEntry(e);
            entry = null;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(Widgets.Px(100), 0)))
            entry = null;
        if (!isNew)
        {
            ImGui.SameLine();
            if (ImGui.Button("Delete", new Vector2(Widgets.Px(100), 0)))
            {
                session.DeleteEntry(e.Id);
                entry = null;
            }
        }
        if (problem.Length > 0)
            Widgets.Text(Widgets.Now, problem);
    }

    private static string[] Ticks(string id, string[] all, string[] picked, int perRow)
    {
        ImGui.PushID(id);
        for (var i = 0; i < all.Length; i++)
        {
            if (i % perRow != 0)
                ImGui.SameLine(Widgets.Px(i % perRow * 62));
            var on = picked.Contains(all[i]);
            if (ImGui.Checkbox(all[i], ref on))
                picked = on ? [.. picked, all[i]] : [.. picked.Where(x => x != all[i])];
        }
        ImGui.PopID();
        return picked;
    }
}
