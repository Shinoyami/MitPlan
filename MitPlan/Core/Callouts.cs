using System;
using System.Collections.Generic;
using System.Linq;

namespace MitPlan.Core;

/// <summary>Decides which presses are on screen, and forgets the ones already done.</summary>
public sealed class Callouts
{
    private readonly HashSet<string> done = [];
    public IReadOnlyList<Press> Presses { get; private set; } = [];

    public void Load(IReadOnlyList<Press> presses)
    {
        Presses = [.. presses.Where(x => !x.OnCooldown)];
        done.RemoveWhere(x => presses.All(p => p.Id != x));
    }

    public void Reset() => done.Clear();

    public bool IsDone(Press press) => done.Contains(press.Id);

    /// <summary>The clock jumped back, so presses from there on count again.</summary>
    public void Rewind(double t)
    {
        foreach (var p in Presses.Where(x => x.Hit >= t))
            done.Remove(p.Id);
    }

    /// <summary>The player used an action. Returns the press it ticked off, if any.</summary>
    public Press? Used(uint actionId, int phase, double t)
    {
        // A press made a little before the overlay asks still counts when it is the one coming up.
        var press = Presses.FirstOrDefault(x => x.Phase == phase && !x.Skill.Def.Text && x.Skill.ActionId == actionId && !IsDone(x) &&
                                                t >= x.ShowAt - 8 && t <= x.LastHit);
        if (press != null)
            done.Add(press.Id);
        return press;
    }

    /// <summary>What to press now. A press leaves once its hit has landed.</summary>
    public List<Press> Active(FightClock clock, double now)
    {
        var t = clock.Time(now);
        return clock.State != ClockState.Running ? []
            : [.. Presses.Where(x => x.Phase == clock.Phase && !IsDone(x) && t >= x.ShowAt && t < x.Hit).OrderBy(x => x.Hit)];
    }

    public List<Press> Upcoming(FightClock clock, double now, double within, int count)
    {
        if (clock.State == ClockState.Transition)
            return NextPhaseOpeners(clock, count);
        var t = clock.Time(now);
        return clock.State != ClockState.Running ? []
            : [.. Presses.Where(x => x.Phase == clock.Phase && !IsDone(x) && x.ShowAt > t && x.ShowAt <= t + within).Take(count)];
    }

    /// <summary>While the next phase has not started, what it opens with.</summary>
    private List<Press> NextPhaseOpeners(FightClock clock, int count) =>
        [.. Presses.Where(x => x.Phase == clock.Phase + 1).Take(count)];
}
