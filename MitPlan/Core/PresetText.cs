using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>A phase of a timeline for the preset sheet. Times count from the pull.</summary>
public sealed record PresetPhase(string Name, double Start, List<(double T, double End, string Mech)> Rows);

/// <summary>A timeline as text that can be pasted into the preset sheet: Phase, Time, Last hit and Mechanic.</summary>
public static class PresetText
{
    /// <summary>The first row is the one of the first phase, which the preset has right below its header.</summary>
    public static string Write(IEnumerable<PresetPhase> phases)
    {
        var lines = new List<string>();
        foreach (var phase in phases)
        {
            Add(phase.Name, MitSheet.Clock(phase.Start), "", "start of the phase, from the pull");
            foreach (var (t, end, mech) in phase.Rows)
                Add("", MitSheet.Clock(t - phase.Start), end > t ? MitSheet.Clock(end - phase.Start) : "", mech);
        }
        return string.Join("\r\n", lines);

        // A quote or a tab in a name would end up in another cell.
        void Add(params string[] cells) => lines.Add(string.Join('\t', cells.Select(x => Regex.Replace(x, "[\\s\"]+", " ").Trim())));
    }

    /// <summary>A cactbot timeline, with a phase after every long gap.</summary>
    public static List<PresetPhase> FromCactbot(string text)
    {
        var rows = CactbotTimeline.Read(text);
        var phases = new List<PresetPhase> { new("P1", 0, []) };
        foreach (var start in CactbotTimeline.PhaseStarts(rows).Where(x => x > 0))
            phases.Add(new PresetPhase(string.Create(CultureInfo.InvariantCulture, $"P{phases.Count + 1}"), start, []));
        foreach (var x in rows.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable))
        {
            var mine = phases.FindLast(p => p.Start <= x.T)!.Rows;
            var end = Math.Round(x.T + x.Dur, 1);
            // Quick repeats are one mechanic with a last hit.
            var last = mine.FindLastIndex(r => r.Mech == x.Name);
            if (last >= 0 && x.T - mine[last].End is >= 0 and <= 3.5)
                mine[last] = mine[last] with { End = Math.Max(end, mine[last].End) };
            else
                mine.Add((x.T, end, x.Name));
        }
        return [.. phases.Where((p, i) => i == 0 || p.Rows.Count > 0)];
    }
}
