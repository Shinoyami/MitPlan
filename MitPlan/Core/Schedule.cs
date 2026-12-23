using System;
using System.Collections.Generic;
using System.Linq;

namespace MitPlan.Core;

/// <summary>One button press that covers one or more hits.</summary>
public sealed class Press
{
    public required Skill Skill { get; init; }
    public required int Phase { get; init; }
    public required List<Entry> Covers { get; init; }
    /// <summary>When the overlay starts asking for it.</summary>
    public double ShowAt { get; init; }
    /// <summary>First hit it has to be up for.</summary>
    public double Hit { get; init; }
    public double LastHit { get; init; }
    /// <summary>An earlier press in the same phase still has this on cooldown, so it is listed but never called out.</summary>
    public bool OnCooldown { get; set; }

    public string Id => $"{Covers[0].Id}/{Skill.Key}";
    public string Name => Skill.Key == "text" && Covers[0].Note.Length > 0 ? Covers[0].Note : Skill.Name;
    public string Mechanics => string.Join(", ", Covers.Select(x => x.Mech).Distinct());
    public string Notes => string.Join("; ", Covers.Select(x => x.Note).Where(x => x.Length > 0).Distinct());
}

/// <summary>Everything one player presses in a fight.</summary>
public static class Schedule
{
    /// <param name="maxLead">Longest time a press is shown before the first hit when nothing forces a later press.</param>
    public static List<Press> Build(PlanData plan, SkillBook book, Player player, double maxLead = 10)
    {
        var mine = EntriesFor(plan, book, player);
        var presses = new List<Press>();
        var perSkill = mine.SelectMany(e => book.Resolve(e.Skill, player.Job, plan.Level).Select(s => (Entry: e, Skill: s)))
            .GroupBy(x => (x.Entry.Phase, x.Skill.Key, Text: x.Skill.Key == "text" ? x.Entry.Note : ""));
        foreach (var group in perSkill)
        {
            List<Entry> run = [];
            var skill = group.First().Skill;
            foreach (var e in group.Select(x => x.Entry).OrderBy(x => x.T).ThenBy(x => x.Carry))
            {
                if (run.Count > 0 && Covered(plan, skill, run, e))
                {
                    run.Add(e);
                    continue;
                }
                // Nothing of ours is still running, and a carried-over effect is not a new press.
                if (e.Carry)
                    continue;
                if (run.Count > 0)
                    presses.Add(Make(skill, run, maxLead));
                run = [e];
            }
            if (run.Count > 0)
                presses.Add(Make(skill, run, maxLead));
        }
        MarkCooldowns(plan, presses);
        return [.. presses.OrderBy(x => x.ShowAt).ThenBy(x => x.Hit).ThenBy(x => x.Skill.Key, StringComparer.Ordinal)];
    }

    /// <summary>The plan entries that apply to this player, before generic names are turned into buttons.</summary>
    public static List<Entry> EntriesFor(PlanData plan, SkillBook book, Player player)
    {
        // Sheets without a fake-melee column: the extra caster stands in for the second melee, with Addle for Feint.
        var standIn = player.Slot == "FC" && !plan.HasSlot("FC");
        var seat = standIn ? player with { Slot = "M2" } : player;
        var mine = new List<Entry>();
        foreach (var e in plan.Entries.Where(x => x.Who.Matches(seat)))
        {
            var use = e;
            if (standIn && e.Skill == "feint")
            {
                use = e.Clone();
                use.Skill = "addle";
            }
            if (book.Resolve(use.Skill, player.Job, plan.Level).Any())
                mine.Add(use);
        }
        // A plan for any tank pair wins over a plan for this pair, phase by phase.
        var omni = mine.Where(x => x.Set == "tank").Select(x => x.Phase).ToHashSet();
        mine.RemoveAll(x => x.Set == "duo" && omni.Contains(x.Phase));
        return mine;
    }

    private static bool Covered(PlanData plan, Skill skill, List<Entry> run, Entry next)
    {
        var first = run[0].T;
        if (next.T == first)
            return true;
        if (skill.Duration <= 0)
            return false;
        // A shield is gone after one hit, unless the sheet itself stretches one cell over both.
        if (skill.Def.Consume && run[0].Src != next.Src)
            return false;
        if (Alternatives(plan, first, next.T))
            return false;
        // One press covers both when it can be up before the first hit and last to the final one.
        return next.End - skill.Duration <= first - Reaction;
    }

    private static void MarkCooldowns(PlanData plan, List<Press> presses)
    {
        foreach (var group in presses.Where(x => x.Skill.Def.Recast > 0).GroupBy(x => (x.Phase, x.Skill.Key)))
        {
            var charges = Math.Max(1, group.First().Skill.Def.Charges);
            var used = new List<Press>();
            foreach (var press in group.Where(x => !x.Covers.All(y => y.Maybe)).OrderBy(x => x.Hit))
            {
                var blocker = used.Count >= charges ? used[^charges] : null;
                press.OnCooldown = blocker != null && !Alternatives(plan, blocker.Hit, press.Hit) &&
                                   blocker.ShowAt + press.Skill.Def.Recast > press.Hit + Reaction;
                if (!press.OnCooldown)
                    used.Add(press);
            }
        }
    }

    /// <summary>Times on different sides of a forced jump are branches of the fight, not a sequence.</summary>
    private static bool Alternatives(PlanData plan, double a, double b) =>
        plan.Timeline.Any(x => x.Force && x.T >= a && x.T < b);

    /// <summary>Time to react to a press before the first hit lands.</summary>
    private const double Reaction = 1;

    private static Press Make(Skill skill, List<Entry> run, double maxLead)
    {
        double hit = run[0].T, last = run.Max(x => x.End), d = skill.Duration;
        // Never so early that it runs out before the hit, whatever the setting says.
        var lead = d > 0 ? Math.Min(maxLead, d * 2 / 3) : Math.Min(maxLead, 5);
        var earliest = d > 0 && !skill.Def.Consume ? last - d : hit - lead;
        // A run of hits longer than the effect cannot be covered whole: start just before the first hit.
        var show = earliest > hit - Reaction ? hit - Math.Min(lead, 3) : Math.Max(earliest, hit - lead);
        return new Press { Skill = skill, Phase = run[0].Phase, Covers = run, ShowAt = show, Hit = hit, LastHit = last };
    }
}
