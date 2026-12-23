using System;
using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

/// <summary>Every phase of every fight starts on time, however early the boss before it died.</summary>
public class PhaseStartTests
{
    private static readonly Enemies Up = new(true, false), Gone = new(false, false);

    public static TheoryData<string, int, double> Kills()
    {
        var data = new TheoryData<string, int, double>();
        foreach (var id in Files.Ids)
            for (var i = 1; i < Files.Plan(id).Phases.Count; i++)
                foreach (var into in new[] { 0.2, 0.35, 0.6, 0.85 })
                    if (Boss(Files.Plan(id), i) != null && StillUp(Files.Plan(id), i, into))
                        data.Add(id, i, into);
        return data;
    }

    /// <summary>Some phases end by script or enrage before their nominal length, so the boss cannot be killed that late.</summary>
    private static bool StillUp(PlanData plan, int phase, double into)
    {
        var from = plan.Phases[phase - 1].Start;
        var clock = new FightClock(plan);
        clock.Start(0, from);
        for (var now = 0.0; now < (plan.Phases[phase].Start - from) * into; now += 0.1)
            clock.Tick(now, Up);
        return clock.Phase == phase - 1;
    }

    [Fact]
    public void Every_later_phase_is_covered()
    {
        foreach (var id in Files.Ids)
            for (var i = 1; i < Files.Plan(id).Phases.Count; i++)
                // Omega's fourth phase brings back the same body, so it relies on its own ability instead.
                Assert.True(Boss(Files.Plan(id), i) != null && StillUp(Files.Plan(id), i, 0.2) || (id, i) == ("top", 3), $"{id} {i}");
    }

    private static TimelineRow? Boss(PlanData plan, int phase) =>
        plan.Timeline.FirstOrDefault(x => x.Type == SyncType.Target && x.T >= plan.Phases[phase].Start && x.T < plan.PhaseEnd(phase));

    private static uint Id(TimelineRow row) => Convert.ToUInt32(row.Ids[0], 16);

    [Theory, MemberData(nameof(Kills))]
    public void The_next_boss_starts_its_phase(string id, int phase, double into)
    {
        var plan = Files.Plan(id);
        var from = plan.Phases[phase - 1].Start;
        var kill = from + (plan.Phases[phase].Start - from) * into;
        var clock = new FightClock(plan);
        clock.Start(0, from);
        double now = 0;
        void Run(double seconds, Enemies e)
        {
            for (var end = now + seconds; now < end; now += 0.1)
                clock.Tick(now, e);
        }

        Run(kill - from, Up);
        var boss = Boss(plan, phase)!;
        var gap = plan.Phases[phase].AfterPrev is { } start ? boss.T - start : 12;
        Run(gap, Gone);
        clock.OnSignal(SyncType.Target, Id(boss), now);
        clock.Tick(now, new Enemies(true, true));
        Assert.Equal((phase, ClockState.Running, false), (clock.Phase, clock.State, clock.Estimated));
        Assert.Equal(boss.T, clock.Time(now), 3);
        var at = now;
        Run(5, Up);
        Assert.Equal(boss.T + now - at, clock.Time(now), 3);
    }

    [Fact]
    public void Dsr_from_the_checkpoint_starts_in_phase_two()
    {
        var clock = new FightClock(Files.Plan("dsr"));
        clock.Start(0);
        clock.OnSignal(SyncType.Target, 0x313C, 0);
        clock.Tick(0, new Enemies(true, true));
        Assert.Equal("P2 Thordan", clock.Plan.Phases[clock.Phase].Name);
        clock.OnCast(0x63C8, 3, 8.4);
        Assert.Equal(550, clock.Time(8.4), 3);
    }

    [Fact]
    public void Dsr_from_the_start_stays_in_phase_one()
    {
        var clock = new FightClock(Files.Plan("dsr"));
        clock.Start(0);
        clock.OnSignal(SyncType.Target, 0x3139, 0);
        clock.OnSignal(SyncType.Target, 0x313A, 0);
        clock.Tick(0, new Enemies(true, true));
        Assert.Equal((0, 0.0), (clock.Phase, clock.Time(0)));
    }

    [Fact]
    public void Dsr_pure_of_heart_is_timed_from_the_knights_deaths()
    {
        var clock = new FightClock(Files.Plan("dsr"));
        clock.Start(0);
        for (var t = 0.0; t < 100; t += 0.1)
            clock.Tick(t, Up);
        for (var t = 100.0; t < 103; t += 0.1)
            clock.Tick(t, Gone);
        Assert.Equal((0, ClockState.Running), (clock.Phase, clock.State));
        Assert.Equal(495.9 + 3, clock.Time(103), 1);
    }

    [Fact]
    public void A_fixed_gap_counts_from_when_the_boss_leaves_not_from_one_hp()
    {
        var clock = new FightClock(Files.Plan("dsr"));
        clock.Start(0, 600);
        clock.Tick(20, Up);
        for (var t = 20.1; t < 30; t += 0.1)
            clock.Tick(t, new Enemies(false, false, true));
        Assert.Equal((1, ClockState.Transition), (clock.Phase, clock.State));
        clock.Tick(30, Gone);
        clock.Tick(32, Gone);
        Assert.Equal(2, clock.Phase);
        Assert.Equal(995.1, clock.Time(32), 3);
    }

    [Fact]
    public void An_opener_is_accepted_late_when_the_start_was_an_estimate()
    {
        var clock = new FightClock(Files.Plan("ucob"));
        clock.Start(0, 500);
        clock.Tick(0, Up);
        clock.Tick(50, Up);
        clock.Tick(50.1, Gone);
        clock.Tick(52, Gone);
        Assert.True(clock.Estimated);
        clock.OnAbility(0x26D1, 62);
        Assert.Equal(1005.3, clock.Time(62), 3);
    }

    [Fact]
    public void M9s_cells_follow_the_order_the_boss_casts()
    {
        var clock = new FightClock(Files.Plan("m9s"));
        clock.Start(0, 395);
        clock.OnCast(0xB39C, 5, 7.3);
        Assert.Equal(402.1, clock.Time(7.3), 3);
        clock.OnCast(0xB39D, 5, 14.4);
        Assert.Equal(409.2, clock.Time(14.4), 3);
        clock.OnCast(0xB39D, 5, 29.6);
        Assert.Equal(1424.4, clock.Time(29.6), 3);
        clock.OnCast(0xB39C, 5, 36.7);
        Assert.Equal(1431.5, clock.Time(36.7), 3);
        for (var t = 36.7; t < 45; t += 0.1)
            clock.Tick(t, Up);
        Assert.Equal(424.4 + 45 - 29.6, clock.Time(45), 3);
        clock.OnAbility(0xB3A0, 57);
        Assert.Equal(451.4, clock.Time(57), 3);
    }

    [Fact]
    public void M12s_from_the_checkpoint_starts_in_phase_two()
    {
        var clock = new FightClock(Files.Plan("m12s"));
        clock.Start(0);
        clock.OnSignal(SyncType.Target, 0x4B02, 0);
        clock.Tick(0, new Enemies(true, true));
        Assert.Equal(1, clock.Phase);
        clock.OnCast(0xB528, 5, 9);
        Assert.Equal(3010.7, clock.Time(9), 3);
    }

    [Fact]
    public void M12s_taken_for_phase_two_by_mistake_goes_back_on_the_first_cast()
    {
        var clock = new FightClock(Files.Plan("m12s"));
        clock.Start(0);
        clock.OnSignal(SyncType.Target, 0x4B02, 0);
        clock.OnCast(0xB4D7, 5, 10.6);
        Assert.Equal((0, 10.6), (clock.Phase, Math.Round(clock.Time(10.6), 3)));
    }
}
