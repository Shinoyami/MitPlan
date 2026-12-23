using System;
using System.Collections.Generic;
using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class GitHubTimelineTests
{
    private static string Module(string constructor, string methods) => $$"""
        namespace BossMod.Test;
        [ModuleInfo(1, 2)]
        class TestStates : StateMachineBuilder
        {
            private readonly Test _module;
            private readonly Dictionary<uint, (uint, Action<uint>)> none = [];
            public TestStates(Test module) : base(module)
            {
                _module = module;
                {{constructor}}
            }
            {{methods}}
            private void End(uint id) => SimpleState(id, 10000f, "???");
            private State Aoe(uint id, float delay, string name = "Raidwide") // a comment (
            {
                return Cast(id, AID.KillerVoice, delay, 4.5f, name)
                    .SetHint(StateMachine.StateHint.Raidwide);
            }
        }
        """;

    private static (double T, string Mech)[] Rows(string body)
    {
        var filler = string.Concat(Enumerable.Range(1, 5).Select(i => $"SimpleState(id, 1f, \"Filler {i}\");"));
        var (phases, _) = BossModTimeline.Read(Module("DeathPhase(default, Main);", $"private void Main(uint id) {{ {filler} {body} End(id); }}"));
        return [.. Assert.Single(phases).Rows.Skip(5).Select(x => (x.T, x.Mech))];
    }

    [Fact]
    public void AddsUpTheStepsOfTheModule() =>
        Assert.Equal([(10.5, "Raidwide (Killer Voice)"), (13.5, "Stack (Brutal Rain)"), (26, "Towers (Killer Voice)")], Rows("""
            Aoe(id + 0x10u, 1f);
            CastStart(id, AID.Nothing, 1f);
            ComponentCondition<BrutalRain>(id, 2f, static comp => comp.NumCasts > 0, "Stack").DeactivateOnExit<BrutalRain>();
            Targetable(id, false, 3f, "Disappear");
            ActorTargetable(id, () => _module.Boss(), true, 5f, "Appear").SetHint(StateMachine.StateHint.DowntimeEnd);
            Aoe(delay: 0f, name: "Towers", id: id);
            """));

    [Fact]
    public void RunsLoopsChoicesAndLists() =>
        Assert.Equal([(8, "Hit 1"), (12.5, "Hit 2"), (22.5, "Last")], Rows("""
            float[] delays = [3f, 4.5f];
            for (var i = 0u; i < 2u; ++i)
            {
                var number = i + 1u;
                ComponentCondition<X>(id, delays[i], i == 0 ? comp => comp.A : comp => comp.B, $"Hit {number}");
            }
            var time = 3 switch { 1 or 2 => 1f, 3 => 10f, _ => 100f };
            if (time > 50f)
                SimpleState(id, 1f, "Never");
            else
                SimpleState(id, time, "Last");
            """));

    [Fact]
    public void GivesEveryPhaseItsOwnStart()
    {
        var (phases, forked) = BossModTimeline.Read(Module("SimplePhase(1u, First, \"P1: Cat\").Raw.Update = () => true; DeathPhase(2u, Second);",
            "void First(uint id) { Aoe(id, 10f); Aoe(id, 20f, \"Two\"); End(id); } void Second(uint id) { Aoe(id, 5f); Aoe(id, 5f); Aoe(id, 5f); End(id); }"));
        Assert.False(forked);
        Assert.Equal([("P1: Cat", 0), ("P2", 40)], phases.Select(x => (x.Name, x.Start)));
        Assert.Equal("P1: Cat\t0:00\t\tstart of the phase, from the pull\r\n\t0:14.5\t\tRaidwide (Killer Voice)\r\n\t0:39\t\tTwo (Killer Voice)\r\n" +
                     "P2\t0:40\t\tstart of the phase, from the pull\r\n\t0:09.5\t\tRaidwide (Killer Voice)", string.Join("\r\n", PresetText.Write(phases).Split("\r\n").Take(5)));
    }

    [Fact]
    public void TakesTheFirstWayOfAFork()
    {
        var (phases, forked) = BossModTimeline.Read(Module("DeathPhase(0, Main);", """
            void Main(uint id)
            {
                Aoe(id, 1f); Aoe(id, 1f); Aoe(id, 1f); Aoe(id, 1f);
                var fork = new Dictionary<AID, (uint seqID, Action<uint> buildState)>
                {
                    [AID.Fire] = ((id >> 24) + 1u, FireFirst),
                    [AID.Ice] = ((id >> 24) + 2u, IceFirst)
                };
                CastStartFork(id, fork, 3f, "Fire -or- Ice");
            }
            void FireFirst(uint id) { SimpleState(id, 2f, "Fire"); End(id); }
            void IceFirst(uint id) { SimpleState(id, 2f, "Ice"); End(id); }
            """));
        Assert.True(forked);
        Assert.Equal(["Fire -or- Ice", "Fire"], phases[0].Rows.Skip(4).Select(x => x.Mech));
    }

    [Fact]
    public void SaysWhenAModuleHasNoTimesOrCannotBeRead()
    {
        Assert.Empty(BossModTimeline.Read(Module("TrivialPhase();", "")).Phases);
        Assert.Empty(BossModTimeline.Read(Module("DeathPhase(0, Main);", "void Main(uint id) { Aoe(id, 5f); SimpleState(id, 700f, \"Rest\"); Aoe(id, 5f); }")).Phases);
        Assert.Empty(BossModTimeline.Read("").Phases);
        Assert.Throws<FormatException>(() => Rows("SimpleState(id, _module.Unknown(), \"When?\");"));
        Assert.Throws<FormatException>(() => Rows("for (;true;) { Loop(id); } } void Loop(uint id) { Loop(id);"));
    }

    [Fact]
    public void ListsTheFilesWithATimeline()
    {
        var files = BossModTimeline.Files([("BossMod/Modules/Endwalker/Ultimate/TOP/TOPStates.cs", 40000), ("BossMod/Modules/Dawntrail/Savage/M09SVampFatale/M09SVampFataleStates.cs", 15000),
            ("BossMod/Modules/Dawntrail/Raid/M09NVampFatale/M09NVampFataleStates.cs", 800), ("BossMod/Modules/Dawntrail/Savage/M09SVampFatale/M09SVampFatale.cs", 9000)]);
        Assert.Equal(["Dawntrail / Savage / M09S Vamp Fatale", "Endwalker / Ultimate / TOP"], files.Select(x => x.Name));
        Assert.True(BossModTimeline.Finds(files[0].Name, "m9s"));
        Assert.True(BossModTimeline.Finds(files[0].Name, "M09S vamp"));
        Assert.True(BossModTimeline.Finds("07-dt/raid/r10s", "r10s"));
        Assert.False(BossModTimeline.Finds(files[1].Name, "m9s"));
    }

    [Fact]
    public void WritesCactbotTimelinesForThePreset()
    {
        var phases = PresetText.FromCactbot("""
            0.0 "--sync--" InCombat { inGameCombat: "1" } window 0,1
            10.4 "Killer Voice" Ability { id: "B384", source: "Vamp Fatale" }
            20 "Hits" Ability { id: "B375" } duration 4
            40 "Bats" Ability { id: "B375" }
            43 "Bats" Ability { id: "B375" }
            50 "--untargetable--"
            1000 "Second" Ability { id: "B376" }
            """);
        Assert.Equal("P1\t0:00\t\tstart of the phase, from the pull\r\n\t0:10.4\t\tKiller Voice\r\n\t0:20\t0:24\tHits\r\n\t0:40\t0:43\tBats", string.Join("\r\n", PresetText.Write(phases).Split("\r\n").Take(4)));
        Assert.Equal(2, phases.Count);
        Assert.Equal("Second", Assert.Single(phases[1].Rows).Mech);
    }

    [Fact]
    public void AnEmptyPlanTakesThePhasesToo()
    {
        var plan = new PlanData { Phases = [new() { Name = "P1" }] };
        PlanEditing.UseMechanics(plan, Two, []);
        Assert.Equal([("P1", 0), ("P2: Dog", 200)], plan.Phases.Select(x => (x.Name, x.Start)));
        Assert.Equal([(10, "Aoe"), (150, "Enrage"), (210, "Bite")], plan.Timeline.Select(x => (x.T, x.Name)));
    }

    [Fact]
    public void APlanKeepsItsPhasesMitsAndClock()
    {
        var plan = new PlanData
        {
            Phases = [new() { Name = "P1" }, new() { Name = "P2", Start = 140 }],
            Timeline = [new() { T = 10.2, Name = "Killer Voice", Type = SyncType.Ability, Ids = ["B384"], Before = 5, After = 5 }, new() { T = 30, Name = "Old one" },
                new() { T = 140, Name = "--targetable--", Type = SyncType.Target, Ids = ["1"] }],
            Entries = [new Entry { Id = "e", T = 150, End = 150, Mech = "Bite", Skill = "reprisal", Who = new() }],
        };
        var problems = new List<string>();
        PlanEditing.UseMechanics(plan, Two, problems);
        Assert.Equal([("P1", 0), ("P2", 140)], plan.Phases.Select(x => (x.Name, x.Start)));
        Assert.Equal([(10, "Aoe"), (10.2, "--Killer Voice"), (140, "--targetable--"), (150, "Bite")], plan.Timeline.Select(x => (x.T, x.Name)));
        Assert.Equal(150, Assert.Single(plan.Entries).T);
        Assert.StartsWith("1 mechanic was left out", Assert.Single(problems));

        // Doing it again changes nothing.
        PlanEditing.UseMechanics(plan, Two, []);
        Assert.Equal(4, plan.Timeline.Count);
    }

    [Fact]
    public void WarnsWhenThePlanHasFewerPhases()
    {
        var plan = new PlanData { Phases = [new() { Name = "P1" }], Entries = [new Entry { Id = "e", T = 10, End = 10, Mech = "Aoe", Skill = "reprisal", Who = new() }] };
        var problems = new List<string>();
        PlanEditing.UseMechanics(plan, Two, problems);
        Assert.Equal(3, plan.Timeline.Count);
        Assert.Contains("from P2: Dog on may be off", Assert.Single(problems));

        // Without mits, but with something that corrects the clock, that stays as well.
        plan.Entries.Clear();
        plan.Timeline = [new TimelineRow { T = 10, Name = "Aoe", Type = SyncType.Ability, Ids = ["1"] }];
        PlanEditing.UseMechanics(plan, Two, []);
        Assert.Equal("P1", Assert.Single(plan.Phases).Name);
        Assert.True(PlanEditing.HasClock(plan));
    }

    private static List<PresetPhase> Two => [new("P1", 0, [(10, 10, "Aoe"), (150, 150, "Enrage")]), new("P2: Dog", 200, [(210, 212, "Bite")])];
}
