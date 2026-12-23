using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>MitPlan's own sheet as a grid: a row for every mechanic, a column for every job.</summary>
public sealed class SheetGrid(Session session, Icons icons, Action<PlanData> changed, TimelineWindow timeline)
{
    private static readonly string[] Groups = ["All jobs", "My job", "TANK", "HEALER", "MELEE", "RANGED", "CASTER"];

    private MitSheet? sheet;
    private PlanData? sheetOf;
    private List<SheetLine> lines = [];
    private readonly Dictionary<(SheetLine, string, bool), string> texts = [];
    private readonly string[]?[] columns = new string[]?[2];

    private string group = Groups[0], time = "", last = "", mechanic = "", note = "", problem = "";
    private bool filled;
    private (SheetLine Line, string Job)? cell;
    private SheetLine? row;
    private int phase, shown;
    /// <summary>The plan in which the player is picking where a new phase begins.</summary>
    private string separating = "";

    public void Draw(PlanData plan, bool personal)
    {
        // Every change makes a new plan object.
        if (!ReferenceEquals(sheetOf, plan))
        {
            (sheet, sheetOf) = (new MitSheet(plan, session.Book), plan);
            lines = sheet.Lines();
            texts.Clear();
            (columns[0], columns[1]) = (sheet.Columns(false), sheet.Columns(true));
        }
        Widgets.Pick("##group", Groups, ref group, x => x switch { "TANK" => "Tanks", "HEALER" => "Healers", "MELEE" => "Melee", "RANGED" => "Phys ranged", "CASTER" => "Casters", _ => x }, 130);
        ImGui.SameLine();
        ImGui.Checkbox("Only rows with mitigation", ref filled);
        ImGui.SameLine();
        Widgets.Text(Widgets.Dim, "Click a cell to change it. Everything is saved right away.");

        string[] jobs = [.. columns[personal ? 1 : 0]!.Where(x => group == Groups[0] || (group == Groups[1] ? x == session.Player.Job : Jobs.Group(x) == group))];
        if (jobs.Length == 0)
        {
            Widgets.Text(Widgets.Dim, "Nothing for this job here.");
            return;
        }
        var open = "";
        DrawTabs(plan);
        var p = shown;
        if (ImGui.Button("Add a mechanic"))
            (phase, row, time, last, mechanic, problem, open) = (p, null, "", "", "", "", "row");
        Widgets.Tip("Adds a row to this phase.");
        ImGui.SameLine();
        var pick = separating == plan.Id;
        if (ImGui.Button(pick ? "Cancel" : "Separate phase"))
            separating = pick ? "" : plan.Id;
        if (!pick)
            Widgets.Tip("Makes a new phase from a part of this one. You pick the mechanic it begins with, and everything below goes with it.");
        if (pick)
        {
            ImGui.SameLine();
            Widgets.Text(Widgets.Soon, "Click the mechanic the new phase begins with. It and everything below it move.");
        }
        if (ImGui.BeginTable("##sheet", 2 + jobs.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupScrollFreeze(2, 1);
            ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(62));
            ImGui.TableSetupColumn("Mechanic", ImGuiTableColumnFlags.WidthFixed, Widgets.Px(190));
            foreach (var job in jobs)
                ImGui.TableSetupColumn(job, ImGuiTableColumnFlags.WidthFixed, Widgets.Px(150));
            ImGui.TableHeadersRow();
            // There is nothing to separate the first one from.
            var top = double.NaN;
            foreach (var line in lines.Where(x => plan.PhaseAt(x.T) == p))
            {
                if (double.IsNaN(top))
                    top = line.T;
                if (!filled || jobs.Any(x => Text(line, x, personal).Length > 0))
                    if (pick)
                        DrawPick(plan, line, jobs, personal, plan.Phases[p].Start, line.T > top);
                    else
                        DrawLine(plan, line, jobs, personal, plan.Phases[p].Start, ref open);
            }
            ImGui.EndTable();
        }
        if (open.Length > 0)
            ImGui.OpenPopup("##" + open);
        ImGui.SetNextWindowSizeConstraints(new Vector2(Widgets.Px(330), 0), new Vector2(Widgets.Px(560), Widgets.Px(620)));
        if (ImGui.BeginPopup("##cell"))
        {
            DrawCell(plan, personal);
            ImGui.EndPopup();
        }
        if (ImGui.BeginPopup("##row"))
        {
            DrawRow(plan);
            ImGui.EndPopup();
        }
    }

    private void DrawTabs(PlanData plan)
    {
        var made = timeline.TakeSeparated(plan);
        if (ImGui.BeginTabBar("##phases", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            for (var i = 0; i < plan.Phases.Count; i++)
                if (ImGui.BeginTabItem($"{plan.Phases[i].Name}##phase{i}", i == made ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                {
                    shown = i;
                    ImGui.EndTabItem();
                }
            ImGui.EndTabBar();
        }
        shown = Math.Min(made ?? shown, plan.Phases.Count - 1);
    }

    private string Text(SheetLine line, string job, bool personal)
    {
        if (!texts.TryGetValue((line, job, personal), out var text))
            texts[(line, job, personal)] = text = string.Join("\n", sheet!.Cell(line, job, personal).Select(x => sheet.Write(x, job)));
        return text;
    }

    /// <summary>The same row while the beginning of a new phase is picked: all of it is one button.</summary>
    private void DrawPick(PlanData plan, SheetLine line, string[] jobs, bool personal, double start, bool can)
    {
        ImGui.PushID(HashCode.Combine(line));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.BeginDisabled(!can);
        string[] cells = [.. jobs.Select(x => Text(line, x, personal))];
        var height = Math.Max(ImGui.GetTextLineHeight(), cells.Max(x => x.Length == 0 ? 0 : ImGui.CalcTextSize(x).Y));
        if (ImGui.Selectable(Widgets.Clock(line.T - start), false, ImGuiSelectableFlags.SpanAllColumns, new Vector2(0, height)))
        {
            separating = "";
            timeline.Separate(plan, line.T, line.Mech);
        }
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(line.Mech);
        foreach (var text in cells)
            if (ImGui.TableNextColumn())
                ImGui.TextUnformatted(text);
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    private void DrawLine(PlanData plan, SheetLine line, string[] jobs, bool personal, double start, ref string open)
    {
        ImGui.PushID(HashCode.Combine(line));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(Widgets.Clock(line.T - start));
        ImGui.TableNextColumn();
        if (ImGui.Selectable(line.Mech + "##mech"))
        {
            (phase, row, mechanic, problem, open) = (plan.PhaseAt(line.T), line, line.Mech, "", "row");
            (time, last) = (Widgets.Clock(line.T - start), line.End > line.T ? Widgets.Clock(line.End - start) : "");
        }
        Widgets.Tip((line.End > line.T ? $"Until {Widgets.Clock(line.End - start)}. " : "") + "Click to change or delete this row.");
        foreach (var job in jobs)
        {
            if (!ImGui.TableNextColumn())
                continue;
            var text = Text(line, job, personal);
            if (ImGui.Selectable($"{text}##{job}", false, ImGuiSelectableFlags.None, new Vector2(0, text.Length == 0 ? ImGui.GetTextLineHeight() : ImGui.CalcTextSize(text).Y)))
                (cell, note, open) = ((line, job), "", "cell");
            if (text.Length > 0 && ImGui.IsItemHovered() && ImGui.CalcTextSize(text).X > ImGui.GetColumnWidth())
                Widgets.Tip(text);
        }
        ImGui.PopID();
    }

    // ------------------------------------------------------------------------------------------------ one cell

    private void DrawCell(PlanData plan, bool personal)
    {
        if (cell is not { } at)
            return;
        var (line, job) = at;
        Widgets.Text(Widgets.Soon, $"{job}: {line.Mech}");
        var presses = sheet!.Cell(line, job, personal).ToList();
        var edit = false;
        for (var i = 0; i < presses.Count; i++)
        {
            ImGui.PushID(i);
            var next = DrawPress(presses[i], job, out var delete);
            ImGui.PopID();
            if (delete)
            {
                presses.RemoveAt(i);
                edit = true;
                break;
            }
            if (next is null)
                continue;
            presses[i] = next;
            edit = true;
        }
        Widgets.Header("Add");
        foreach (var skill in MitSheet.Choices(session.Book, job, plan.Level, personal))
        {
            ImGui.Image(icons.Of(skill), new Vector2(ImGui.GetTextLineHeight()));
            ImGui.SameLine();
            var name = skill.Name + (skill.Def.Buddy ? " (on co-tank)" : "");
            if (!ImGui.Selectable($"{name}##{skill.Key}", presses.Any(x => x.Skill == skill.Key), ImGuiSelectableFlags.DontClosePopups))
                continue;
            if (!presses.Contains(new SheetPress(skill.Key)))
                presses.Add(new SheetPress(skill.Key));
            edit = true;
        }
        if (!edit)
            return;
        sheet.Set(line, job, personal, presses);
        Apply(plan);
    }

    private SheetPress? DrawPress(SheetPress press, string job, out bool delete)
    {
        SheetPress? next = null;
        var def = session.Book.Find(press.Skill)!;
        ImGui.TextUnformatted(sheet!.Write(press with { Slots = [], Co = [], Note = "", Carry = false, Same = false, Maybe = false }, job));
        ImGui.SameLine();
        delete = ImGui.SmallButton("Remove");
        var slots = Jobs.Slots(job);
        if (slots.Length > 1)
        {
            var picked = Ticks(slots, press.Slots, x => x switch { "M1" => "D1", "M2" => "D2", "R1" => "D3", "R2" => "D4", "FR" or "FC" => "Extra", _ => x });
            if (picked != null)
                next = press with { Slots = picked };
        }
        if (Jobs.IsTank(job))
        {
            ImGui.SameLine();
            Widgets.Text(Widgets.Dim, "with");
            ImGui.SameLine();
            if (Ticks([.. Jobs.Tanks.Where(x => x != job)], press.Co, x => x) is { } co)
                next = (next ?? press) with { Co = co };
        }
        var carry = press.Carry;
        if (ImGui.Checkbox("Still active from before", ref carry))
            next = (next ?? press) with { Carry = carry };
        if (def.Consume)
        {
            ImGui.SameLine();
            var same = press.Same;
            if (ImGui.Checkbox("Same press as the row before", ref same))
                next = (next ?? press) with { Same = same };
        }
        var text = press.Note;
        ImGui.SetNextItemWidth(Widgets.Px(300));
        if (ImGui.InputTextWithHint("##note", def.Key == "text" ? "What to show" : "Note", ref text, 300))
            note = text;
        if (ImGui.IsItemDeactivatedAfterEdit())
            next = (next ?? press) with { Note = note.Trim() };
        ImGui.Separator();
        return next;
    }

    /// <summary>All ticked means the same as none: it is for everybody. Null if nothing was clicked.</summary>
    private static string[]? Ticks(string[] all, string[] picked, Func<string, string> name)
    {
        string[]? result = null;
        for (var i = 0; i < all.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            var on = picked.Length == 0 || picked.Contains(all[i]);
            if (!ImGui.Checkbox(name(all[i]), ref on))
                continue;
            string[] now = [.. all.Where(x => x == all[i] ? on : picked.Length == 0 || picked.Contains(x))];
            result = now.Length == all.Length ? [] : now.Length == 0 ? null : now;
        }
        return result;
    }

    // ------------------------------------------------------------------------------------------------ one row

    private void DrawRow(PlanData plan)
    {
        phase = Math.Min(phase, plan.Phases.Count - 1);
        Widgets.Text(Widgets.Soon, $"{(row is null ? "New mechanic" : "Mechanic")} in {plan.Phases[phase].Name}");
        ImGui.SetNextItemWidth(Widgets.Px(80));
        ImGui.InputTextWithHint("Time", "m:ss", ref time, 12);
        Widgets.Tip("Counts from the start of the phase.");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Widgets.Px(80));
        ImGui.InputTextWithHint("Last hit", "m:ss", ref last, 12);
        Widgets.Tip("Only for mechanics that hit several times.");
        ImGui.SetNextItemWidth(Widgets.Px(260));
        ImGui.InputText("Mechanic", ref mechanic, 100);
        if (ImGui.Button("Save"))
        {
            double end = 0;
            var ok = time.Trim().Length > 0 && Widgets.TryClock(time, out _) && (last.Trim().Length == 0 || Widgets.TryClock(last, out end));
            Widgets.TryClock(time, out var at);
            var start = plan.Phases[phase].Start;
            if (!ok || mechanic.Trim().Length == 0)
                problem = "It needs a name and a time such as 1:22.";
            else if (start + at >= plan.PhaseEnd(phase))
                problem = $"This phase is only {Widgets.Clock(plan.PhaseEnd(phase) - start)} long.";
            else
            {
                sheet!.Move(row, new SheetLine(Math.Round(start + at, 1), Math.Round(start + Math.Max(at, last.Trim().Length == 0 ? at : end), 1), mechanic.Trim()));
                Apply(plan);
                ImGui.CloseCurrentPopup();
            }
        }
        if (row != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Delete row"))
            {
                sheet!.Move(row, null);
                Apply(plan);
                ImGui.CloseCurrentPopup();
            }
            Widgets.Tip("Also deletes the mitigation in it.");
        }
        if (problem.Length > 0)
            Widgets.Text(Widgets.Now, problem);
    }

    private void Apply(PlanData plan)
    {
        plan.Entries = sheet!.Entries();
        changed(plan);
    }
}
