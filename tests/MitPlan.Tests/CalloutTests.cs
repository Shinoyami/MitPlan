using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class CalloutTests
{
    private const uint Reprisal = 7535;

    private static (FightClock Clock, Callouts Callouts) Fight(string id, Player player)
    {
        var plan = Files.Plan(id);
        var callouts = new Callouts();
        callouts.Load(Schedule.Build(plan, Files.Book, player));
        var clock = new FightClock(plan);
        clock.WentBack += callouts.Rewind;
        clock.Start(0);
        return (clock, callouts);
    }

    [Fact]
    public void A_callout_shows_in_its_window_and_goes_once_pressed()
    {
        var (clock, callouts) = Fight("fru", new Player("GNB", "MT", "WAR"));
        bool Shown(double t) => callouts.Active(clock, t).Any(x => x.Skill.Key == "reprisal");
        Assert.False(Shown(4));
        Assert.True(Shown(5));
        Assert.True(Shown(14.5));
        // The hit lands at 14.6.
        Assert.False(Shown(14.6));
        Assert.NotNull(callouts.Used(Reprisal, clock.Phase, 6));
        Assert.False(Shown(7));
    }

    [Fact]
    public void Nothing_from_the_old_phase_is_called_out_after_it_ended()
    {
        var (clock, callouts) = Fight("uwu", new Player("GNB", "MT", "WAR"));
        clock.Tick(0, new Enemies(true, false));
        clock.Tick(95, new Enemies(true, false));
        clock.Tick(96, new Enemies(false, false));
        clock.Tick(98, new Enemies(false, false));
        Assert.Equal(ClockState.Transition, clock.State);
        Assert.Empty(callouts.Active(clock, 98));
        Assert.All(callouts.Upcoming(clock, 98, 20, 3), x => Assert.Equal(1, x.Phase));
        clock.OnCast(0x2B5F, 3, 105); // Ifrit's opening cast
        Assert.Equal((ClockState.Running, 1), (clock.State, clock.Phase));
        Assert.Equal(300, clock.Time(105), 3);
    }

    [Fact]
    public void Going_back_in_the_timeline_calls_presses_out_again()
    {
        var callouts = new Callouts();
        callouts.Load(Schedule.Build(Files.Plan("fru"), Files.Book, new Player("GNB", "MT", "WAR")));
        var press = callouts.Used(Reprisal, 0, 6)!;
        Assert.True(callouts.IsDone(press));
        callouts.Rewind(0);
        Assert.False(callouts.IsDone(press));
    }
}
