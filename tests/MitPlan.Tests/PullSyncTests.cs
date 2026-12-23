using System;
using System.Collections.Generic;
using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

/// <summary>A plan written by hand, synced with a logged pull.</summary>
public class PullSyncTests
{
    /// <param name="kill">When the first boss dies.</param>
    private static PullLog Pull(double kill = 100) => new()
    {
        Cfc = 1100, Length = 200,
        Events =
        [
            new(0, LogKind.Target, 0x10, "First Boss", 1, 1000),
            new(10, LogKind.Cast, 0xA1, "Raidwide", 1), new(15, LogKind.Ability, 0xA1, "Raidwide", 1), new(15.1, LogKind.Ability, 0xA2, "Raidwide", 7),
            new(30, LogKind.Target, 0x11, "Add", 2, 10), new(35, LogKind.Gone, 0x11, "", 2),
            new(40, LogKind.Ability, 0xB1, "Buster", 1), new(42, LogKind.Ability, 0xB1, "Buster", 1),
            new(60, LogKind.Cast, 0xA1, "Raidwide", 1), new(65, LogKind.Ability, 0xA1, "Raidwide", 1),
            new(70, LogKind.Gone, 0x10, "", 1), new(80, LogKind.Target, 0x10, "First Boss", 1, 1000),
            new(kill, LogKind.Gone, 0x10, "", 1), new(kill + 10, LogKind.Target, 0x12, "Second Boss", 3, 2000),
            new(kill + 15, LogKind.Cast, 0xD1, "Big Raidwide", 3), new(kill + 20, LogKind.Ability, 0xD1, "Big Raidwide", 3),
        ],
    };

    /// <summary>Its times are a little off, and it calls things by other names.</summary>
    private static PlanData Plan() => new()
    {
        Phases = [new() { Name = "P1" }, new() { Name = "P2", Start = 120 }],
        Timeline = [new() { T = 17, Name = "Raidwide 1" }, new() { T = 41, Name = "TB" }, new() { T = 68, Name = "raidwide" }, new() { T = 131, Name = "Ouch" }],
        Entries = [new() { Id = "a", T = 17, End = 17, Skill = "reprisal" }, new() { Id = "b", T = 131, End = 131, Skill = "reprisal" }],
    };

    private static (PullSync Pull, PlanData Plan) Open()
    {
        var (pull, plan) = (new PullSync(Pull()), Plan());
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
        return (pull, plan);
    }

    private static TimelineRow? Guess(PlanData plan, Moment m) => PullSync.Guess(PullSync.Mechanics(plan, m), m);

    private static Moment Of(PullSync pull, string name, int which = 0) => pull.Moments.Where(x => x.Name == name).ElementAt(which);

    private static void Do(PullSync pull, PlanData plan, Func<string?> what)
    {
        Assert.Null(what());
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
    }

    [Fact]
    public void ListsWhatHappened()
    {
        var (pull, _) = Open();
        Assert.Equal([(0, "First Boss"), (10, "Raidwide"), (30, "Add"), (40, "Buster"), (60, "Raidwide"), (70, ""), (80, "First Boss"), (100, ""), (110, "Second Boss"), (115.0, "Big Raidwide")],
            pull.Moments.Select(x => (x.T, x.Name)));
        Assert.Equal((15, 15), (Of(pull, "Raidwide").Hit, Of(pull, "Raidwide").Clock));
        Assert.Equal([0xA1u, 0xA2u], Of(pull, "Raidwide").Ids.Order());
        Assert.Equal((40, 42.0), (Of(pull, "Buster").Hit, Of(pull, "Buster").Last));
    }

    [Fact]
    public void GuessesTheMechanic()
    {
        var (pull, plan) = Open();
        Assert.Equal("Raidwide 1", Guess(plan, Of(pull, "Raidwide"))?.Name);
        Assert.Equal("TB", Guess(plan, Of(pull, "Buster"))?.Name);
        Assert.Equal("raidwide", Guess(plan, Of(pull, "Raidwide", 1))?.Name);
        Assert.Null(Guess(plan, Of(pull, "Big Raidwide")));
    }

    [Fact]
    public void ASyncedActionPutsTheClockAtItsMechanic()
    {
        var (pull, plan) = Open();
        Do(pull, plan, () => pull.Sync(plan, Of(pull, "Raidwide"), plan.Timeline[0]));
        Assert.Equal(("Raidwide 1", 17, SyncType.Ability, "A1,A2"), (plan.Timeline[0].Name, plan.Timeline[0].T, plan.Timeline[0].Type, string.Join(",", plan.Timeline[0].Ids)));
        Assert.Same(plan.Timeline[0], Of(pull, "Raidwide").Row);
        // The rest of the pull moves along.
        Assert.Equal(42, Of(pull, "Buster").Clock, 0.2);
        Assert.Null(Of(pull, "Raidwide", 1).Row);
        PullSync.Remove(plan, plan.Timeline[0]);
        pull.Follow(plan);
        Assert.Equal((SyncType.None, "Raidwide 1"), (plan.Timeline[0].Type, plan.Timeline[0].Name));
        Assert.Null(Of(pull, "Raidwide").Row);
    }

    [Fact]
    public void AnActionWithoutAMechanicOnlyKeepsTheClockRight()
    {
        var (pull, plan) = Open();
        Do(pull, plan, () => pull.Sync(plan, Of(pull, "Buster"), null));
        Assert.True(Of(pull, "Buster").Row!.Hidden);
        Do(pull, plan, () => pull.Sync(plan, Of(pull, "Buster"), null, true));
        Assert.Equal((40, "Buster", 2.0), (Of(pull, "Buster").Row!.T, Of(pull, "Buster").Row!.Name, Of(pull, "Buster").Row!.Dur));
        Assert.Equal(5, plan.Timeline.Count);
        Do(pull, plan, () => pull.Sync(plan, Of(pull, "Buster"), plan.Timeline.Single(x => x.Name == "TB")));
        // What was made a mechanic stays one, it may have mits by now.
        Assert.Equal(["Raidwide 1", "Buster", "TB", "raidwide", "Ouch"], plan.Timeline.Select(x => x.Name));
        Assert.Equal(SyncType.None, plan.Timeline[1].Type);
    }

    [Fact]
    public void AMechanicTooFarFromItsActionIsRefused()
    {
        var (pull, plan) = Open();
        Assert.Contains("used again", pull.Sync(plan, Of(pull, "Raidwide"), plan.Timeline[2]));
        Assert.All(plan.Timeline, x => Assert.Equal(SyncType.None, x.Type));
    }

    [Theory]
    [InlineData("Second Boss", 60)]
    [InlineData("Second Boss", 100)]
    [InlineData("Second Boss", 150)] // much slower than in the log
    [InlineData("Big Raidwide", 60)]
    [InlineData("Big Raidwide", 150)]
    public void APhaseBeginsInOtherPullsToo(string with, double kill)
    {
        var (pull, plan) = Open();
        Do(pull, plan, () => pull.StartPhase(plan, Of(pull, with), 1));
        var second = plan.Phases[1].Start;
        Assert.True(second >= 160, $"{second}");
        // Its mechanics and mits moved with it.
        Assert.Equal((second + 11, second + 11, 1), (plan.Timeline.Single(x => x.Name == "Ouch").T, plan.Entries[1].T, plan.Entries[1].Phase));
        Assert.Equal(17, plan.Entries[0].T);
        Assert.Equal(1, Of(pull, with).Starts);
        Assert.Equal(["P1", "P2"], plan.Phases.Select(x => x.Name));

        var log = Pull(kill);
        if (kill < 80)
            log.Events.RemoveAll(x => x.T is >= 60 and <= 80 && x.Id is 0xA1 or 0x10 && x.T is > 0 and not 60);
        var other = new PullSync(log);
        other.Follow(plan);
        Assert.Equal(1, Of(other, with).Starts);
        Assert.Equal(with == "Second Boss" ? second + 10 : second + 5, Of(other, "Big Raidwide").Row?.T ?? Of(other, "Big Raidwide").Clock, 1);
    }

    [Fact]
    public void APhaseCanBeRecognisedByALaterMechanic()
    {
        var (pull, plan) = Open();
        plan.Timeline[3].Name = "big raidwide!";
        Do(pull, plan, () => pull.StartPhase(plan, Of(pull, "Big Raidwide"), 1));
        Assert.Equal(11, Of(pull, "Big Raidwide").Row!.T - plan.Phases[1].Start, 1);
    }

    [Fact]
    public void ANewPhaseTakesWhatComesAfterIt()
    {
        var (pull, plan) = Open();
        plan.Phases.RemoveAt(1);
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
        Do(pull, plan, () => pull.StartPhase(plan, Of(pull, "Second Boss"), null));
        Assert.Equal(["P1", "P2: Second Boss"], plan.Phases.Select(x => x.Name));
        Assert.Equal(21, plan.Entries[1].T - plan.Phases[1].Start, 1);
        Assert.Equal(1, plan.Entries[1].Phase);
        // The boss was only away for a moment in the first phase.
        Assert.Equal([70, 80], plan.Timeline.Where(x => x.T < 100 && x.Hidden).Select(x => x.T));
        var at = plan.Phases[1].Start;
        // Doing it again changes nothing.
        Do(pull, plan, () => pull.StartPhase(plan, Of(pull, "Second Boss"), 1));
        Assert.Equal((at, 2), (plan.Phases[1].Start, plan.Phases.Count));
        Assert.Single(plan.Timeline, x => x.Type == SyncType.Target);
    }

    [Fact]
    public void ThePullAndRepeatedActionsDoNotBeginAPhase()
    {
        var (pull, plan) = Open();
        Assert.NotNull(pull.StartPhase(plan, Of(pull, "First Boss"), 1));
        Assert.NotNull(pull.StartPhase(plan, Of(pull, "Raidwide", 1), 1));
        Assert.NotNull(pull.StartPhase(plan, pull.Moments.First(x => x.Kind == MomentKind.Away), 1));
        Assert.NotNull(pull.StartPhase(plan, Of(pull, "Second Boss"), 0));
    }

    [Fact]
    public void SeveralHitsDoNotSetTheClockBack()
    {
        var clock = new FightClock(new PlanData { Phases = [new() { Name = "P1" }], Timeline = [new() { T = 40, Name = "Buster", Type = SyncType.Ability, Ids = ["B1"], Before = 10, After = 10 }] });
        clock.Start(0);
        foreach (var at in new[] { 38.0, 40, 42 })
            clock.OnAbility(0xB1, at);
        Assert.Equal(44, clock.Time(42), 1);
        clock.OnAbility(0xB1, 47);
        Assert.Equal(40, clock.Time(47), 1);
    }

    [Fact]
    public void AMitWithoutAMechanicCanBePicked()
    {
        var (pull, plan) = Open();
        plan.Timeline.Clear();
        plan.Entries.Add(new() { Id = "c", T = 41, End = 43, Mech = "TB", Skill = "reprisal" });
        pull.Follow(plan);
        Assert.Equal(["", "TB"], PullSync.Mechanics(plan, Of(pull, "Buster")).Select(x => x.Name == "Mitigation" ? "" : x.Name));
        Assert.Empty(plan.Timeline);
        Do(pull, plan, () => pull.Sync(plan, Of(pull, "Buster"), Guess(plan, Of(pull, "Buster"))));
        Assert.Equal((41, 2, "TB", SyncType.Ability), (plan.Timeline[0].T, plan.Timeline[0].Dur, plan.Timeline[0].Name, plan.Timeline[0].Type));
    }

    private static (PullSync, PlanData) OnePhase()
    {
        // The second boss appears at 2:10, its first hit is at 2:20. The plan has it 3 seconds late.
        var pull = new PullSync(new PullLog
        {
            Events =
            [
                new(0, LogKind.Target, 0x1, "First", 1, 100), new(30, LogKind.Ability, 0xA1, "Smash", 1), new(100, LogKind.Ability, 0xA1, "Smash", 1),
                new(120, LogKind.Gone, 0x1, "First", 1), new(130, LogKind.Target, 0x2, "Second", 2, 100),
                new(135, LogKind.Cast, 0xB0, "Quake", 2), new(140, LogKind.Ability, 0xB1, "Quake", 2), new(200, LogKind.Ability, 0xC1, "Doom", 2),
            ],
        });
        var plan = new PlanData
        {
            Phases = [new() { Name = "P1" }, new() { Name = "P2: Last", Start = 400 }],
            Timeline = [new() { T = 30, Name = "Smash" }, new() { T = 101, Name = "Smash" }, new() { T = 143, Name = "Quake" }, new() { T = 203, Name = "Doom" }, new() { T = 420, Name = "End" }],
            Entries = [new() { Id = "a", T = 101, End = 101, Skill = "reprisal" }, new() { Id = "b", T = 143, End = 143, Skill = "reprisal" }, new() { Id = "c", T = 203, End = 203, Skill = "feint" }],
        };
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
        return (pull, plan);
    }

    [Theory]
    [InlineData("Second", 13)]
    [InlineData("Quake", 5)]
    public void AMechanicAndAllBelowItBecomeAPhase(string with, double first)
    {
        var (pull, plan) = OnePhase();
        Do(pull, plan, () => pull.Separate(plan, 143, "Quake", Of(pull, with)));
        Assert.Equal(3, plan.Phases.Count);
        Assert.Equal((with == "Second" ? "P2: Second" : "P2", "P3: Last"), (plan.Phases[1].Name, plan.Phases[2].Name));
        Assert.Equal([0, 1, 1], plan.Entries.Select(x => x.Phase));
        Assert.Equal(101, plan.Entries[0].T);
        Assert.Equal(first, plan.Entries[1].T - plan.Phases[1].Start, 1);
        Assert.Equal(60, plan.Entries[2].T - plan.Entries[1].T, 1);
        Assert.Equal(20, plan.Timeline.Single(x => x.Name == "End").T - plan.Phases[2].Start, 1);
        Assert.Equal(1, Of(pull, with).Starts);
        // The clock of the new phase runs along with the pull.
        Assert.Equal(1, Of(pull, "Doom").Phase);
        Assert.InRange(Of(pull, "Doom").Clock - plan.Entries[2].T, -3.1, 0.1);
    }

    [Fact]
    public void APhaseBeginsWithTheNewBossMostLikely()
    {
        var (pull, plan) = OnePhase();
        var openings = pull.Openings(plan, 143);
        Assert.Equal("Second", pull.Opening(plan, openings, 143, "Quake")?.Name);
        Assert.True(pull.Repeats(plan, Of(pull, "Smash", 1)));
        Assert.NotNull(pull.Separate(plan, 143, "Quake", Of(pull, "Smash", 1)));
        Assert.Equal(2, plan.Phases.Count);
        Assert.Equal("P2: Last", plan.Phases[1].Name);
        Assert.Equal([30, 101, 143, 203, 420], plan.Timeline.Select(x => x.T));
    }

    [Fact]
    public void WhatIsAboveStaysInTheOldPhase()
    {
        // The boss appears before this mit by the pull, but the player wants the phase to begin below it.
        var (pull, plan) = OnePhase();
        plan.Entries.Add(new() { Id = "d", T = 138, End = 138, Skill = "feint" });
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
        Do(pull, plan, () => pull.Separate(plan, 143, "Quake", Of(pull, "Second")));
        Assert.Equal((138, 0), (plan.Entries.Single(x => x.Id == "d").T, plan.Entries.Single(x => x.Id == "d").Phase));
        Assert.Equal(1, plan.Entries.Single(x => x.Id == "b").Phase);
    }

    [Fact]
    public void TheSameCastOnlyCountsForTheMechanicItIsCloseTo()
    {
        // The same buster at 2:30 and 4:30, and once more later than the log goes.
        var pull = new PullSync(new PullLog { Events = [new(150, LogKind.Ability, 0xB1, "Buster", 1), new(270, LogKind.Ability, 0xB1, "Buster", 1), new(300, LogKind.Ability, 0xC1, "End", 1)] });
        var plan = new PlanData { Phases = [new() { Name = "P1" }], Timeline = [new() { T = 150, Name = "TB" }, new() { T = 268, Name = "TB 2" }] };
        pull.Follow(plan);
        Do(pull, plan, () => pull.Sync(plan, pull.Moments[0], plan.Timeline[0]));
        Do(pull, plan, () => pull.Sync(plan, pull.Moments[1], plan.Timeline[1]));
        foreach (var (at, to) in new[] { (145.0, 150.0), (160, 150), (200, 200), (245, 268), (275, 268), (420, 420) })
        {
            var clock = new FightClock(plan);
            clock.Start(0);
            clock.OnAbility(0xB1, at);
            Assert.Equal(to, clock.Time(at), 1);
        }
        Assert.All(plan.Timeline, x => Assert.True(x.Before <= 120 && x.After <= 120));
    }

    [Fact]
    public void MoreThanTwoMinutesAwayIsNoMatch()
    {
        var pull = new PullSync(new PullLog { Events = [new(30, LogKind.Ability, 0xB1, "Buster", 1), new(400, LogKind.Ability, 0xC1, "End", 1)] });
        var plan = new PlanData { Phases = [new() { Name = "P1" }], Timeline = [new() { T = 155, Name = "TB" }, new() { T = 149, Name = "TB" }] };
        PlanEditing.Tidy(plan);
        pull.Follow(plan);
        Assert.Equal([149], PullSync.Mechanics(plan, pull.Moments[0]).Select(x => x.T));
        Assert.NotNull(pull.Sync(plan, pull.Moments[0], plan.Timeline[1]));
        Assert.Null(pull.Sync(plan, pull.Moments[0], plan.Timeline[0]));
    }

    [Fact]
    public void AnEmptyLogIsFine()
    {
        var pull = new PullSync(new PullLog());
        pull.Follow(Plan());
        Assert.Empty(pull.Moments);
    }
}
