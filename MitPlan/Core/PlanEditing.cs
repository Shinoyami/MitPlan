using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>Changes to the phases and timeline of a player's own fight.</summary>
public static class PlanEditing
{
    private const string BossRow = "--targetable--";

    /// <summary>Sorts everything and works out again which phase each entry is in.</summary>
    public static void Tidy(PlanData plan)
    {
        if (plan.Phases.Count == 0)
            plan.Phases.Add(new Phase { Name = "P1" });
        plan.Phases.Sort((a, b) => a.Start.CompareTo(b.Start));
        plan.Phases[0].Start = 0;
        plan.Timeline = [.. plan.Timeline.OrderBy(x => x.T)];
        foreach (var e in plan.Entries)
        {
            e.Phase = plan.PhaseAt(e.T);
            // A hit cannot run on into the next phase.
            if (e.End < e.T || e.End >= plan.PhaseEnd(e.Phase))
                e.End = e.T;
        }
        plan.Entries = [.. plan.Entries.OrderBy(x => x.T).ThenBy(x => x.Skill, StringComparer.Ordinal)];
    }

    /// <summary>Puts a new timeline in place of the old one. The bosses picked for the phases stay.</summary>
    public static void ReplaceTimeline(PlanData plan, IEnumerable<TimelineRow> rows)
    {
        var bosses = Enumerable.Range(1, plan.Phases.Count - 1).Select(i => (Phase: i, Row: BossOf(plan, i))).Where(x => x.Row != null).ToList();
        plan.Timeline = [.. rows];
        foreach (var (phase, row) in bosses)
            SetBoss(plan, phase, row!.Ids);
    }

    public static TimelineRow? BossOf(PlanData plan, int phase) =>
        plan.Timeline.FirstOrDefault(x => x.Type == SyncType.Target && x.T >= plan.Phases[phase].Start && x.T < plan.PhaseEnd(phase));

    /// <summary>The phase starts as soon as one of these enemies can be targeted. No ids: nothing to wait for.</summary>
    public static void SetBoss(PlanData plan, int phase, IReadOnlyCollection<string> ids)
    {
        if (BossOf(plan, phase) is { } old)
            plan.Timeline.Remove(old);
        if (ids.Count == 0)
            return;
        // If the timeline says when the boss can be targeted, that is the moment to sync to.
        var at = plan.Timeline.FirstOrDefault(x => x.Targetable && x.Type == SyncType.None && x.T >= plan.Phases[phase].Start && x.T < plan.PhaseEnd(phase))?.T ?? plan.Phases[phase].Start;
        plan.Timeline.Add(new TimelineRow
        {
            T = at, Name = BossRow, Type = SyncType.Target, Ids = [.. ids], After = 10,
            Before = Math.Max(10, at - (phase > 0 ? plan.Phases[phase - 1].Start : 0)),
        });
    }

    /// <summary>Moves the start of a phase, and the boss that opens it along with it.</summary>
    public static void MovePhase(PlanData plan, int phase, double start)
    {
        var boss = BossOf(plan, phase);
        if (boss != null)
            plan.Timeline.Remove(boss);
        var moved = plan.Phases[phase];
        moved.Start = start;
        plan.Phases.Sort((a, b) => a.Start.CompareTo(b.Start));
        if (boss != null)
            SetBoss(plan, plan.Phases.IndexOf(moved), boss.Ids);
    }

    /// <summary>Moves everything from a time on to later. Phases have to be far enough apart that a slow kill does not run into the next one.</summary>
    public static void MoveFrom(PlanData plan, double from, double by)
    {
        double Moved(double t) => t >= from ? Math.Round(t + by, 1) : t;
        foreach (var x in plan.Phases)
            (x.Start, x.AfterPrev, x.AfterKill) = (Moved(x.Start), x.AfterPrev is { } a ? Moved(a) : null, x.AfterKill is { } b ? Moved(b) : null);
        foreach (var x in plan.Timeline)
            (x.T, x.Jump) = (Moved(x.T), x.Jump is { } to ? Moved(to) : null);
        foreach (var x in plan.Entries)
            (x.T, x.End) = (Moved(x.T), Moved(x.End));
        foreach (var x in plan.Branches)
            (x.Start, x.End) = (Moved(x.Start), Moved(x.End));
    }

    public static void RemovePhase(PlanData plan, int phase)
    {
        if (BossOf(plan, phase) is { } boss)
            plan.Timeline.Remove(boss);
        plan.Phases.RemoveAt(phase);
    }

    /// <summary>
    /// Shows the mechanics of a timeline that does not know what corrects the clock. A plan without mits and syncs gets its phases too. In any other one the
    /// phases and what corrects the clock stay, and the mechanics move to where the plan has their phase.
    /// </summary>
    public static void UseMechanics(PlanData plan, IReadOnlyList<PresetPhase> from, List<string> problems)
    {
        if (plan.Entries.Count == 0 && !HasClock(plan))
        {
            plan.Phases = [.. from.Select(x => new Phase { Name = x.Name, Start = x.Start })];
            plan.Timeline = [.. from.SelectMany(x => x.Rows).Select(x => Row(x.T, x.End, x.Mech))];
            return;
        }
        var rows = plan.Timeline.Where(Clock).Select(Quiet).ToList();
        var (late, move) = (0, 0d);
        for (var i = 0; i < from.Count; i++)
        {
            var known = i < plan.Phases.Count;
            // Without a phase to go by they follow the last one that is known.
            move = known ? plan.Phases[i].Start - from[i].Start : move;
            foreach (var x in from[i].Rows)
                if (known && x.T + move >= plan.PhaseEnd(i))
                    late++;
                else
                    rows.Add(Row(x.T + move, x.End + move, x.Mech));
        }
        plan.Timeline = [.. rows.OrderBy(x => x.T)];
        if (from.Count > plan.Phases.Count)
            problems.Add($"Your plan has {plan.Phases.Count} phase{(plan.Phases.Count == 1 ? "" : "s")} and this timeline has {from.Count}, so the times from {from[plan.Phases.Count].Name} on may be off. Add the phases in the Phases tab and pick it again.");
        if (late > 0)
            problems.Add($"{late} mechanic{(late == 1 ? " was" : "s were")} left out, because the next phase of your plan begins before {(late == 1 ? "it" : "them")}.");

        static TimelineRow Row(double t, double end, string name) => new() { T = Math.Round(t, 1), Dur = Math.Round(Math.Max(0, end - t), 1), Name = name };
    }

    /// <summary>The same row, but it is only there for the clock.</summary>
    private static TimelineRow Quiet(TimelineRow x) => x.Hidden || x.Targetable || x.Untargetable ? x
        : new TimelineRow { T = x.T, Name = "--" + x.Name, Dur = x.Dur, Type = x.Type, Ids = x.Ids, Before = x.Before, After = x.After, Jump = x.Jump, Force = x.Force };

    /// <summary>The timeline has rows that correct the clock, or that say when the boss is there.</summary>
    public static bool HasClock(PlanData plan) => plan.Timeline.Any(Clock);

    private static bool Clock(TimelineRow x) => x.Type != SyncType.None || x.Jump != null || x.Hidden || x.Targetable || x.Untargetable;

    /// <summary>
    /// A sheet filled in by hand knows nothing of what corrects the clock, so that is taken from the fight it is read into. The mechanics
    /// shown are those of the sheet. Its phases are moved to where the fight has them, because on the timeline they are further apart than in a pull.
    /// </summary>
    public static void KeepSyncs(PlanData read, PlanData old, List<string> problems)
    {
        if (HasClock(read) || !HasClock(old))
            return;
        var moves = new double[read.Phases.Count];
        for (var i = 0; i < moves.Length; i++)
            if (old.Phases.FirstOrDefault(x => Number(x.Name) is { Length: > 0 } n ? n == Number(read.Phases[i].Name) : x.Name.Trim().Equals(read.Phases[i].Name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } there)
                moves[i] = there.Start - read.Phases[i].Start;
            else if (old.Phases.All(x => Math.Abs(x.Start - read.Phases[i].Start) > 0.05))
                problems.Add($"{read.Phases[i].Name} is not a phase of this fight, so the clock may be off there. The Phases tab shows which ones it has.");
        foreach (var x in read.Entries)
        {
            var move = moves[read.PhaseAt(x.T)];
            (x.T, x.End) = (Math.Round(x.T + move, 1), Math.Round(x.End + move, 1));
        }
        foreach (var x in read.Timeline)
            x.T = Math.Round(x.T + moves[read.PhaseAt(x.T)], 1);
        read.Phases = [.. read.Phases.Select((x, i) => new Phase { Name = x.Name, Start = Math.Round(x.Start + moves[i], 1) }).OrderBy(x => x.Start)];

        // Phases the sheet leaves out still happen.
        var last = read.Timeline.Select(x => x.T).Concat(read.Entries.Select(x => x.End)).DefaultIfEmpty(0).Max();
        foreach (var x in old.Phases.Where(x => read.Phases.All(y => Math.Abs(x.Start - y.Start) > 0.05)))
            if (x.Start >= last)
                read.Phases.Add(x);
            else
                problems.Add($"{x.Name} of this fight is not in the sheet, but there are mechanics later than its start. Add a row for that phase above them.");
        read.Phases = [.. read.Phases.OrderBy(x => x.Start)];

        var shown = read.Timeline.Count > 0;
        read.Timeline =
        [
            .. old.Timeline.Where(Clock).Select(x => shown ? Quiet(x) : x)
                .Concat(read.Timeline).OrderBy(x => x.T),
        ];

        // "P2: Second Boss" and "P2" are the same phase.
        static string Number(string name) => Regex.Match(name, @"^\s*(?:p|phase)\s*(\d+(?:\.\d+)?)\b", RegexOptions.IgnoreCase).Groups[1].Value;
    }
}
