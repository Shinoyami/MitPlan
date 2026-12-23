using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace MitPlan.Core;

public enum LogKind
{
    /// <summary>An enemy starts casting.</summary>
    Cast,
    /// <summary>An enemy ability resolves.</summary>
    Ability,
    /// <summary>An enemy can be targeted from now on.</summary>
    Target,
    /// <summary>An enemy can no longer be targeted.</summary>
    Gone,
}

/// <summary>Something an enemy did. Players are never written down.</summary>
/// <param name="T">Seconds since the pull.</param>
/// <param name="Id">Action id, or the enemy's base id for <see cref="LogKind.Target"/> and <see cref="LogKind.Gone"/>.</param>
/// <param name="Actor">Which enemy, as long as this pull lasts.</param>
/// <param name="Hp">Its maximum HP, for <see cref="LogKind.Target"/>.</param>
public sealed record LogEvent(double T, [property: JsonConverter(typeof(JsonStringEnumConverter))] LogKind Kind, uint Id, string Name, ulong Actor, uint Hp = 0);

/// <summary>One pull as MitPlan logged it.</summary>
public sealed class PullLog
{
    /// <summary>Nothing to hit for this long: the boss is really away.</summary>
    private const double Away = 3;

    public uint Cfc { get; set; }
    public string Duty { get; set; } = "";
    public DateTime Started { get; set; }
    public double Length { get; set; }
    public List<LogEvent> Events { get; set; } = [];

    /// <summary>
    /// Turns the pull into phases and a timeline that corrects the clock by the abilities it saw. A new phase starts when nothing
    /// was left to hit and then a big enemy appears that was not there before.
    /// </summary>
    public (List<Phase> Phases, List<TimelineRow> Rows) Timeline()
    {
        var (phases, rows, _) = Build();
        return (phases, rows);
    }

    /// <summary>
    /// The pull as rows for the preset sheet: Phase, Time, Last hit and Mechanic. The first row is the one of P1, which the preset has right below its header.
    /// </summary>
    public (string Text, int Mechanics) ForPreset()
    {
        var (phases, rows, starts) = Build();
        var plan = new PlanData { Phases = phases };
        var lines = new List<string>();
        var count = 0;
        for (var i = 0; i < phases.Count; i++)
        {
            // In the sheet a phase starts when it did in the pull, without the space Timeline leaves for slow kills.
            Add(phases[i].Name, MitSheet.Clock(starts[i]), "", "start of the phase, from the pull");
            foreach (var x in rows.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable && plan.PhaseAt(x.T) == i))
            {
                Add("", MitSheet.Clock(x.T - phases[i].Start), x.Dur > 0 ? MitSheet.Clock(x.T + x.Dur - phases[i].Start) : "", x.Name);
                count++;
            }
        }
        return (string.Join("\r\n", lines), count);

        // A quote or a tab in a name would end up in another cell.
        void Add(params string[] cells) => lines.Add(string.Join('\t', cells.Select(x => Regex.Replace(x, "[\\s\"]+", " ").Trim())));
    }

    private (List<Phase> Phases, List<TimelineRow> Rows, List<double> Starts) Build()
    {
        var events = Events.OrderBy(x => x.T).ToList();
        var phases = new List<Phase> { new() { Name = "P1" } };
        // Where each phase begins in the pull, and where on the timeline.
        var starts = new List<(double Real, double At, uint Boss)> { (0, 0, 0) };
        var rows = new List<TimelineRow>();
        var standing = new HashSet<ulong>();
        var known = new HashSet<uint>();
        double gone = 0;
        uint most = 0;
        double At(double t) => Math.Round(t - starts[^1].Real + starts[^1].At, 1);
        foreach (var e in events.Where(x => x.Kind is LogKind.Target or LogKind.Gone))
        {
            if (e.Kind == LogKind.Gone)
            {
                if (standing.Remove(e.Actor) && standing.Count == 0)
                    gone = e.T;
                continue;
            }
            if (standing.Count == 0 && known.Count > 0 && e.T - gone >= Away)
            {
                rows.Add(new TimelineRow { T = At(gone), Name = "--untargetable--" });
                if (!known.Contains(e.Id) && e.Hp >= most * 0.3)
                {
                    // Far enough apart that a slow kill does not run into the next phase, the way cactbot does it.
                    starts.Add((e.T, Math.Ceiling((At(e.T) + 120) / 100) * 100, e.Id));
                    phases.Add(new Phase { Name = e.Name.Length > 0 ? $"P{starts.Count}: {e.Name}" : $"P{starts.Count}", Start = starts[^1].At });
                }
                rows.Add(new TimelineRow { T = At(e.T), Name = "--targetable--" });
            }
            standing.Add(e.Actor);
            known.Add(e.Id);
            most = Math.Max(most, e.Hp);
        }

        var hits = new List<TimelineRow>();
        foreach (var e in events.Where(x => x.Kind == LogKind.Ability && x.Name.Length > 0))
        {
            var start = starts.FindLast(x => x.Real <= e.T);
            var t = Math.Round(e.T - start.Real + start.At, 1);
            // Several targets, helpers or quick repeats are one mechanic.
            if (hits.FindLast(x => x.Name == e.Name) is { } last && t - last.T - last.Dur is >= 0 and <= 3.5)
            {
                last.Dur = Math.Round(t - last.T, 1);
                // Only what hits first says when the mechanic began.
                if (last.Dur < 0.3 && !last.Ids.Contains(e.Id.ToString("X")))
                    last.Ids = [.. last.Ids, e.Id.ToString("X")];
                continue;
            }
            hits.Add(new TimelineRow { T = t, Name = e.Name, Type = SyncType.Ability, Ids = [e.Id.ToString("X")] });
        }
        foreach (var x in hits)
        {
            // Trust it over half the way to the next time the same ability is used.
            var gap = hits.Where(y => y != x && y.Ids.Intersect(x.Ids).Any()).Select(y => Math.Max(0, Math.Abs(y.T - x.T) - Math.Min(x.Dur, y.Dur))).DefaultIfEmpty(99).Min();
            (x.Before, x.After) = (Math.Round(Math.Clamp(gap / 2 - 1, 1, 30), 1), Math.Round(Math.Clamp(gap / 2 - 1, 1, 20), 1));
        }
        rows.AddRange(hits);

        var plan = new PlanData { Phases = phases, Timeline = [.. rows.OrderBy(x => x.T)] };
        for (var i = 1; i < starts.Count; i++)
            PlanEditing.SetBoss(plan, i, [starts[i].Boss.ToString("X")]);
        return (phases, [.. plan.Timeline.OrderBy(x => x.T)], [.. starts.Select(x => x.Real)]);
    }
}
