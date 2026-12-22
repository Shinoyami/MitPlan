using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class RecorderImportTests
{
    private const string Recording = """
        { "Id": "recorded-x", "Name": "Some fight", "ContentFinderConditionId": 5,
          "Phases": [ { "Name": "P1", "StartSeconds": 0 }, { "Name": "P2", "StartSeconds": 100 } ],
          "SyncTriggers": [ { "EventType": 0, "EventId": 171, "TimelineSeconds": 100, "Name": "P2 Roar", "ResultPhase": "P2" } ],
          "Timeline": [
            { "Id": "a", "TimeSeconds": 110, "Skill": "Shake It Off", "Note": "P2 | Boss: Roar", "TargetJob": "Any Job", "TargetRole": "MT", "TargetCoTankJob": "Any Tank" },
            { "Id": "b", "TimeSeconds": 112, "Skill": "Stand still", "Note": "P2 | Boss: Roar", "TargetJob": "Any Job", "TargetRole": "Shield Healer (H2)" } ],
          "EncounterTimeline": [ { "TimeSeconds": 100.2, "Name": "Roar", "EventType": 0, "EventIds": [171], "WindowBeforeSeconds": 20, "WindowAfterSeconds": 20 } ] }
        """;

    [Fact]
    public void A_recording_becomes_a_working_plan()
    {
        var plan = RecorderImport.Read(Recording, Files.Book, 100)!;
        Assert.Equal("shake", plan.Entries[0].Skill);
        Assert.Equal("Boss: Roar", plan.Entries[0].Mech);
        Assert.Equal(["SCH", "SGE"], plan.Entries[1].Who.Jobs);
        Assert.Equal(("text", "Stand still"), (plan.Entries[1].Skill, plan.Entries[1].Note));

        var clock = new FightClock(plan);
        clock.Start(0);
        clock.OnCast(171, 3, 60); // phase 1 died 40 seconds early
        Assert.Equal(1, clock.Phase);
        Assert.Equal(100.2, clock.Time(60), 3);
        Assert.Equal("Stand still", Assert.Single(Schedule.Build(plan, Files.Book, new Player("SCH", "H", "WAR"))).Name);
    }

    [Theory, InlineData("nope"), InlineData("{}"), InlineData("[]"), InlineData("null")]
    public void Anything_else_is_refused(string json) => Assert.Null(RecorderImport.Read(json, Files.Book, 100));
}
