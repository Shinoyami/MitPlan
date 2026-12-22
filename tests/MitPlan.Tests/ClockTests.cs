using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class ClockTests
{
    private static PlanData Plan() => new()
    {
        Phases = [new Phase { Name = "P1" }, new Phase { Name = "P2", Start = 200 }, new Phase { Name = "P3", Start = 400, AfterPrev = 405 }],
        Timeline =
        [
            new() { T = 20, Name = "Hit", Type = SyncType.Ability, Ids = ["A1"], Before = 2.5, After = 2.5 },
            new() { T = 60, Name = "--untargetable--" },
            new() { T = 70, Name = "--targetable--" },
            new() { T = 210, Name = "Opener", Type = SyncType.Ability, Ids = ["B1"], Before = 210, After = 5 },
            new() { T = 215, Name = "--targetable--" },
            new() { T = 300, Name = "Loop", Type = SyncType.Ability, Ids = ["B2"], Before = 2.5, After = 2.5, Jump = 220, Force = true },
            new() { T = 410, Name = "Third", Type = SyncType.Cast, Ids = ["C1"], Before = 200, After = 5 },
        ],
    };

    private static readonly Enemies Up = new(true, false), Gone = new(false, false);

    private static FightClock Started()
    {
        var clock = new FightClock(Plan());
        clock.Start(1000);
        clock.Tick(1000, Up);
        return clock;
    }

    [Fact]
    public void An_ability_corrects_drift()
    {
        var clock = Started();
        clock.OnAbility(0xA1, 1021.5);
        Assert.Equal(20, clock.Time(1021.5), 3);
    }

    [Fact]
    public void A_repeat_outside_its_window_is_ignored()
    {
        var clock = Started();
        clock.OnAbility(0xA1, 1040);
        Assert.Equal(40, clock.Time(1040), 3);
    }

    [Fact]
    public void A_cast_bar_is_enough_to_know_when_it_resolves()
    {
        var clock = Started();
        clock.OnCast(0xB1, 5, 1100);
        Assert.Equal(205, clock.Time(1100), 3);
        Assert.Equal(1, clock.Phase);
    }

    [Fact]
    public void A_fast_kill_ends_the_phase_and_the_next_one_starts_on_its_own_time()
    {
        var clock = Started();
        clock.Tick(1100, Up);
        clock.Tick(1101, Gone);
        Assert.Equal(ClockState.Running, clock.State);
        clock.Tick(1102.5, Gone);
        Assert.Equal(ClockState.Transition, clock.State);
        Assert.Equal(0, clock.Phase);
        clock.OnAbility(0xB1, 1110);
        Assert.Equal((1, ClockState.Running), (clock.Phase, clock.State));
        Assert.Equal(210, clock.Time(1110), 3);
    }

    [Fact]
    public void A_new_boss_at_full_health_starts_the_next_phase()
    {
        var clock = Started();
        clock.Tick(1101, Gone);
        clock.Tick(1103, Gone);
        clock.Tick(1108, new Enemies(true, true));
        Assert.Equal(1, clock.Phase);
        Assert.Equal(215, clock.Time(1108), 3);
    }

    [Fact]
    public void A_scripted_absence_is_not_a_phase_end()
    {
        var clock = Started();
        for (var t = 1058.0; t < 1070; t += 0.5)
            clock.Tick(t, Gone);
        Assert.Equal(ClockState.Running, clock.State);
    }

    [Fact]
    public void The_same_boss_returning_resumes_the_phase()
    {
        var clock = Started();
        clock.Tick(1100, Gone);
        clock.Tick(1102, Gone);
        clock.Tick(1105, Up);
        Assert.Equal((0, ClockState.Running), (clock.Phase, clock.State));
        Assert.Equal(105, clock.Time(1105), 3);
    }

    [Fact]
    public void A_fixed_gap_lets_the_next_phase_count_down_early()
    {
        var clock = Started();
        clock.OnAbility(0xB1, 1050);
        clock.Tick(1080, Up);
        clock.Tick(1081, Gone);
        clock.Tick(1083, Gone);
        Assert.True(clock.Estimated);
        Assert.Equal(2, clock.Phase);
        Assert.Equal(407, clock.Time(1083), 3);
        clock.OnCast(0xC1, 4, 1084);
        Assert.False(clock.Estimated);
        Assert.Equal(410, clock.Time(1084), 3);
    }

    [Fact]
    public void An_estimated_phase_start_is_taken_back_when_the_old_boss_returns()
    {
        var clock = Started();
        clock.OnAbility(0xB1, 1050);
        clock.Tick(1080, Up);
        clock.Tick(1081, Gone);
        clock.Tick(1083, Gone);
        Assert.Equal(2, clock.Phase);
        clock.Tick(1085, Up);
        Assert.Equal((1, false), (clock.Phase, clock.Estimated));
        Assert.Equal(245, clock.Time(1085), 3);
    }

    [Fact]
    public void A_forced_jump_happens_without_a_signal_and_reports_going_back()
    {
        var clock = Started();
        double? back = null;
        clock.WentBack += t => back = t;
        clock.OnAbility(0xB1, 1010);
        clock.Tick(1099.9);
        clock.Tick(1100.5);
        Assert.Equal(220.5, clock.Time(1100.5), 3);
        Assert.NotNull(back);
    }
}
