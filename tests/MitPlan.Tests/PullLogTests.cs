using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

/// <summary>A timeline made from a logged pull.</summary>
public class PullLogTests
{
    private static PullLog Pull() => new()
    {
        Cfc = 1100, Length = 200,
        Events =
        [
            new(0, LogKind.Target, 0x10, "First Boss", 1, 1000), new(10, LogKind.Cast, 0xA1, "Raidwide", 1), new(15, LogKind.Ability, 0xA1, "Raidwide", 1), new(15.1, LogKind.Ability, 0xA2, "Raidwide", 7),
            new(30, LogKind.Target, 0x11, "Add", 2, 10), new(35, LogKind.Gone, 0x11, "", 2),
            new(40, LogKind.Ability, 0xB1, "Buster", 1), new(42, LogKind.Ability, 0xB1, "Buster", 1), new(44, LogKind.Ability, 0xB1, "Buster", 1),
            new(60, LogKind.Ability, 0xA1, "Raidwide", 1),
            // The boss jumps away and comes back: still the same phase.
            new(70, LogKind.Gone, 0x10, "", 1), new(80, LogKind.Target, 0x10, "First Boss", 1, 1000),
            new(100, LogKind.Gone, 0x10, "", 1), new(105, LogKind.Ability, 0xC1, "Transition", 9),
            new(110, LogKind.Target, 0x12, "Second Boss", 3, 2000), new(120, LogKind.Ability, 0xD1, "Big Raidwide", 3),
        ],
    };

    [Fact]
    public void FindsMechanicsAndPhases()
    {
        var (phases, rows) = Pull().Timeline();
        Assert.Equal([("P1", 0.0), ("P2: Second Boss", 300)], phases.Select(x => (x.Name, x.Start)));
        Assert.Equal([("Raidwide", 15.0, 0.1), ("Buster", 40, 4), ("Raidwide", 60, 0), ("Transition", 105, 0), ("Big Raidwide", 310, 0)],
            rows.Where(x => !x.Hidden).Select(x => (x.Name, x.T, x.Dur)));
        Assert.Equal("A1,A2", string.Join(",", rows.First(x => x.Name == "Raidwide").Ids));
        var boss = rows.Single(x => x.Type == SyncType.Target);
        Assert.Equal((300, "12", 300), (boss.T, boss.Ids[0], boss.Before));
    }

    [Theory]
    [InlineData(70)]
    [InlineData(110)]
    [InlineData(170)] // slower than in the log
    public void TheNextPullStartsItsSecondPhaseWhenTheBossIsThere(double at)
    {
        var (phases, rows) = Pull().Timeline();
        var clock = new FightClock(new PlanData { Phases = phases, Timeline = rows });
        clock.Start(0);
        for (var now = 0.0; now < at; now += 0.1)
            clock.Tick(now);
        Assert.Equal(0, clock.Phase);
        clock.OnSignal(SyncType.Target, 0x12, at);
        Assert.Equal(1, clock.Phase);
        Assert.Equal(305, clock.Time(at + 5), 1);
    }

    [Fact]
    public void ALateMechanicCorrectsTheClock()
    {
        var (phases, rows) = Pull().Timeline();
        var clock = new FightClock(new PlanData { Phases = phases, Timeline = rows });
        clock.Start(0);
        clock.Tick(19);
        clock.OnAbility(0xA1, 19);
        Assert.Equal(16, clock.Time(20), 1);
    }

    [Fact]
    public void CopiesIntoThePreset()
    {
        var pull = Pull();
        pull.Events.Add(new LogEvent(130.5, LogKind.Ability, 0xD2, "A \"quoted\"\tname", 3));
        var (text, mechanics) = pull.ForPreset();
        Assert.Equal(6, mechanics);
        Assert.Equal(
        [
            "P1\t0:00\t\tstart of the phase, from the pull", "\t0:15\t0:15.1\tRaidwide", "\t0:40\t0:44\tBuster", "\t1:00\t\tRaidwide", "\t1:45\t\tTransition",
            "P2: Second Boss\t1:50\t\tstart of the phase, from the pull", "\t0:10\t\tBig Raidwide", "\t0:20.5\t\tA quoted name",
        ], text.Split("\r\n"));

        // Pasted below the header of the preset, with one mit added, and read back.
        var tab = new WriteTab(MitSheet.PartyTab);
        string[] header = ["Phase", "Time", "Last hit", "Mechanic", "MT"];
        for (var i = 0; i < header.Length; i++)
            tab.Add(3, i + 1, header[i], CellLook.Header);
        var row = 4;
        foreach (var line in text.Split("\r\n"))
        {
            var cells = line.Split('\t');
            Assert.Equal(4, cells.Length);
            for (var i = 0; i < 4; i++)
                tab.Add(row, i + 1, cells[i], CellLook.Text);
            row++;
        }
        tab.Add(10, 5, "Reprisal", CellLook.Text);
        var problems = new List<string>();
        using var file = new MemoryStream(WorkbookWriter.Write([tab]));
        var plan = MitSheet.Read(Workbook.Read(file), Files.Book, problems);
        Assert.Empty(problems);
        Assert.Equal([("P1", 0.0), ("P2: Second Boss", 110)], plan.Phases.Select(x => (x.Name, x.Start)));
        Assert.Equal([15.0, 40, 60, 105, 120, 130.5], plan.Timeline.Select(x => x.T));
        Assert.Equal(120, plan.Entries.Select(x => x.T).Distinct().Single());

        // Once a pull keeps the clock right, the second phase moves to where that has it.
        var (phases, rows) = pull.Timeline();
        PlanEditing.KeepSyncs(plan, new PlanData { Phases = phases, Timeline = rows }, problems);
        Assert.Empty(problems);
        Assert.Equal(310, plan.Entries.Select(x => x.T).Distinct().Single());
    }

    [Fact]
    public void SurvivesTheFile()
    {
        var back = JsonSerializer.Deserialize<PullLog>(JsonSerializer.Serialize(Pull(), PlanData.Json), PlanData.Json)!;
        Assert.Equal(Pull().Events, back.Events);
    }
}
