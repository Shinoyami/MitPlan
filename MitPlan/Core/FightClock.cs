using System;
using System.Collections.Generic;
using System.Linq;

namespace MitPlan.Core;

public enum ClockState
{
    Stopped,
    Running,
    /// <summary>The boss of the current phase is gone and the next phase has not shown itself yet.</summary>
    Transition,
}

/// <summary>What the enemies look like this frame.</summary>
/// <param name="AnyTargetable">At least one hostile enemy can be targeted.</param>
/// <param name="FreshBoss">A boss that was not targetable before is, at full health.</param>
/// <param name="Standing">A finished boss, held at 1 HP, can still be targeted. Fixed gaps count from when it leaves.</param>
public readonly record struct Enemies(bool AnyTargetable, bool FreshBoss, bool Standing = false);

/// <summary>
/// Follows a fight along its timeline. Every known enemy cast, ability, line of dialogue, status or object
/// corrects the clock, so each phase runs on its own time no matter how fast the previous one was killed.
/// </summary>
public sealed class FightClock(PlanData plan)
{
    private const double ScriptedMargin = 4, GoneFor = 1, BackwardsReset = 5, OpenerWindow = 100, LateOpener = 60;

    private double origin;
    private double last;
    private double? goneSince;
    /// <summary>Since when nothing can be targeted, not even a finished boss held at 1 HP.</summary>
    private double? leftSince;
    private bool sawEnemy;
    private (TimelineRow Row, uint Id, double At)? predictedJump;
    private (TimelineRow? Row, double At) lastHit;
    /// <summary>Where the old phase was, in case an estimated start of the next one turns out wrong.</summary>
    private (double Origin, int Phase)? resume;
    /// <summary>The current phase as it was entered. The plan may be edited since.</summary>
    private (Phase Is, string Name, double Start)? current;

    public PlanData Plan => plan;
    public ClockState State { get; private set; }
    public int Phase { get; private set; }
    /// <summary>In a transition: the time is only an estimate until the next phase shows itself.</summary>
    public bool Estimated { get; private set; }
    public string LastSync { get; private set; } = "";
    /// <summary>The clock went back in time (a looping phase or a branch), to this value.</summary>
    public event Action<double>? WentBack;
    public event Action<string>? Log;

    public double Time(double now) => State == ClockState.Stopped ? 0 : Math.Max(0, now - origin);

    public void Start(double now, double at = 0)
    {
        origin = now - at;
        last = at;
        Phase = plan.PhaseAt(at);
        Remember();
        State = ClockState.Running;
        goneSince = null;
        predictedJump = null;
        resume = null;
        lastHit = default;
        sawEnemy = Estimated = false;
        LastSync = "";
        Log?.Invoke($"start at {at:0.0}");
    }

    /// <summary>The plan was edited. A running clock keeps its place: the same time into the same phase.</summary>
    public void Use(PlanData next)
    {
        plan = next;
        if (State == ClockState.Stopped || current is not { } was)
            return;
        var at = plan.Phases.FindIndex(x => ReferenceEquals(x, was.Is));
        if (at < 0)
            at = plan.Phases.FindIndex(x => x.Name == was.Name);
        var shift = at < 0 ? 0 : plan.Phases[at].Start - was.Start;
        // The phase is gone, so the time decides which one it belongs to now.
        if (at < 0)
            at = plan.PhaseAt(last);
        if (shift != 0 || at != Phase)
            (resume, predictedJump) = (null, null);
        origin -= shift;
        last += shift;
        Phase = at;
        Remember();
        if (State == ClockState.Transition && Phase + 1 >= plan.Phases.Count)
            State = ClockState.Running;
    }

    private void Remember() => current = (plan.Phases[Phase], plan.Phases[Phase].Name, plan.Phases[Phase].Start);

    public void Stop()
    {
        if (State != ClockState.Stopped)
            Log?.Invoke("stop");
        State = ClockState.Stopped;
        Phase = 0;
        Estimated = false;
    }

    /// <summary>An enemy started a cast that takes <paramref name="castTime"/> seconds.</summary>
    public void OnCast(uint id, double castTime, double now)
    {
        if (State == ClockState.Stopped)
            return;
        var t = Time(now);
        if (Best(SyncType.Cast, id, t) is { } cast)
        {
            Sync(cast, cast.Jump ?? cast.T, now, "cast");
            return;
        }
        // The timeline only knows when this resolves. The cast bar already tells us that moment.
        if (castTime > 0 && Best(SyncType.Ability, id, t + castTime) is { } ability)
        {
            if (ability.Jump is { } jump)
            {
                Sync(ability, jump - castTime, now, "cast", plan.PhaseAt(jump));
                predictedJump = (ability, id, now + castTime);
            }
            else
                Sync(ability, ability.T - castTime, now, "cast", plan.PhaseAt(ability.T));
        }
    }

    public void OnAbility(uint id, double now)
    {
        if (State == ClockState.Stopped)
            return;
        if (predictedJump is { } p && p.Id == id && Math.Abs(now - p.At) < 3)
        {
            predictedJump = null;
            Sync(p.Row, p.Row.Jump!.Value, now, "ability");
            return;
        }
        if (Best(SyncType.Ability, id, Time(now)) is not { } row)
            return;
        // The next hits of the same mechanic do not set the clock back to its first one.
        var again = lastHit.Row == row && now - lastHit.At < 3.5;
        lastHit = (row, now);
        if (!again)
            Sync(row, row.Jump ?? row.T, now, "ability");
    }

    public void OnSignal(SyncType type, uint id, double now)
    {
        if (State != ClockState.Stopped && Best(type, id, Time(now)) is { } row)
            Sync(row, row.Jump ?? row.T, now, type.ToString().ToLowerInvariant());
    }

    /// <summary>Call every frame. <paramref name="enemies"/> is null when nothing is known about them.</summary>
    public void Tick(double now, Enemies? enemies = null)
    {
        if (State == ClockState.Stopped)
            return;
        var t = Time(now);
        if (State == ClockState.Running && !Estimated)
        {
            var row = plan.Timeline.FirstOrDefault(x => x is { Force: true, Jump: not null } && x.T > last && x.T <= t);
            if (row != null)
                Set(row.Jump!.Value + t - row.T, now, $"scripted jump at {row.T:0.0}");
            else if (plan.PhaseAt(t) > Phase)
                EnterPhase(plan.PhaseAt(t));
        }
        last = Time(now);
        if (enemies is { } e)
            Watch(e, now);
    }

    private void Watch(Enemies e, double now)
    {
        leftSince = e.AnyTargetable || e.Standing ? null : leftSince ?? now;
        if (e.AnyTargetable)
        {
            goneSince = null;
            sawEnemy = true;
            if (Estimated && resume is { } old)
            {
                resume = null;
                if (!e.FreshBoss)
                {
                    Estimated = false;
                    Set(now - old.Origin, now, "phase resumed", old.Phase);
                }
                return;
            }
            if (State != ClockState.Transition)
                return;
            if (e.FreshBoss && NextPhaseTargetable() is { } row)
                Set(row.T, now, "next boss targetable", Phase + 1);
            else if (!e.FreshBoss && !Estimated)
            {
                // The same boss came back: the phase was not over after all.
                State = ClockState.Running;
                Log?.Invoke("phase resumed");
            }
            return;
        }
        if (State == ClockState.Transition)
            Estimate(now);
        if (!sawEnemy || State != ClockState.Running || Estimated)
            return;
        goneSince ??= now;
        if (now - goneSince < GoneFor || ScriptedAbsence(Time(now)))
            return;
        if (plan.Phases[Phase].AfterKill is { } rest && Time(now) < rest)
        {
            if (leftSince is not { } left)
                return;
            Set(rest + now - left, now, "bosses dead", Phase);
            goneSince = null;
            sawEnemy = false;
            return;
        }
        if (Phase + 1 >= plan.Phases.Count)
            return;
        State = ClockState.Transition;
        Log?.Invoke($"{plan.Phases[Phase].Name} ended at {Time(goneSince.Value):0.0}");
        Estimate(now);
    }

    private void Estimate(double now)
    {
        if (leftSince is not { } gone || plan.Phases[Phase + 1].AfterPrev is not { } start)
            return;
        // The gap before the next phase is fixed, so its first mitigation can already be counted down.
        resume = (origin, Phase);
        Set(start + now - gone, now, "phase end", Phase + 1);
        Estimated = true;
    }

    /// <summary>The timeline itself says the boss is away around now.</summary>
    private bool ScriptedAbsence(double t)
    {
        var away = false;
        foreach (var x in plan.Timeline)
        {
            if (x.T > t + ScriptedMargin)
                break;
            // Coming back counts only once we are past the margin, going away counts early.
            if (x.Untargetable)
                away = true;
            else if (x.Targetable && x.T < t - ScriptedMargin && !(x.T < plan.Phases[Phase].Start))
                away = false;
        }
        // Before the phase's boss first appears nothing can have ended.
        var first = plan.Timeline.FirstOrDefault(x => x.Targetable && x.T >= plan.Phases[Phase].Start && x.T < plan.PhaseEnd(Phase));
        return away || (first != null && Phase > 0 && t < first.T + ScriptedMargin);
    }

    private TimelineRow? NextPhaseTargetable() => plan.Timeline.FirstOrDefault(x =>
        x.Targetable && x.T >= plan.Phases[Phase + 1].Start && x.T < plan.PhaseEnd(Phase + 1));

    /// <summary>The row that corrects the clock if this is seen when it shows <paramref name="t"/>.</summary>
    public TimelineRow? Best(SyncType type, uint id, double t) => plan.Timeline
        .Where(x => x.Type == type && t >= x.T - x.Before && t <= x.T + Late(x) && x.Matches(id))
        .OrderBy(x => Math.Abs(x.T - t)).FirstOrDefault();

    /// <summary>An estimated start may run ahead of the fight, so what really opens the phase is accepted late.</summary>
    private double Late(TimelineRow x) =>
        Estimated && x.Before >= OpenerWindow && plan.PhaseAt(x.T) == Phase ? Math.Max(x.After, LateOpener) : x.After;

    private void Sync(TimelineRow row, double t, double now, string how, int? phase = null)
    {
        LastSync = row.Hidden ? "sync" : row.Name;
        Estimated = false;
        State = ClockState.Running;
        goneSince = null;
        predictedJump = null;
        resume = null;
        Set(t, now, $"{how} {row.Name}", phase);
    }

    private void Set(double t, double now, string why, int? phase = null)
    {
        var before = Time(now);
        origin = now - t;
        last = t;
        if (Math.Abs(before - t) > 0.75)
            Log?.Invoke($"{before:0.0} -> {t:0.0} ({why})");
        var next = phase ?? plan.PhaseAt(t);
        if (next != Phase)
            EnterPhase(next);
        State = ClockState.Running;
        if (t < before - BackwardsReset)
            WentBack?.Invoke(t);
    }

    private void EnterPhase(int phase)
    {
        Phase = phase;
        Remember();
        goneSince = null;
        sawEnemy = false;
        Log?.Invoke($"phase {plan.Phases[phase].Name}");
    }
}
