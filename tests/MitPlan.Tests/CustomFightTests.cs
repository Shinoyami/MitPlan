using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

/// <summary>Fights the player builds: reading timelines and mitigation sheets.</summary>
public class CustomFightTests
{
    private static readonly SkillBook Book = Files.Book;

    private static PlanData Plan(string timeline, params (string Name, double Start)[] phases)
    {
        var plan = new PlanData { Id = "custom-1", Name = "Test", Level = 100 };
        plan.Phases.AddRange(phases.Select(x => new Phase { Name = x.Name, Start = x.Start }));
        PlanEditing.Tidy(plan);
        PlanEditing.ReplaceTimeline(plan, CactbotTimeline.Read(timeline));
        return plan;
    }

    private static Tab Sheet(string cells, string merges = "", string sheetName = "Tab")
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Add("xl/workbook.xml", $"<workbook {main} xmlns:r=\"{rel}\"><sheets><sheet name=\"{sheetName}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            var rows = cells.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => x.Split('=', 2))
                .GroupBy(x => int.Parse(new string([.. x[0].Where(char.IsDigit)])))
                .Select(r => $"<row r=\"{r.Key}\">{string.Concat(r.Select(c => $"<c r=\"{c[0]}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(c[1])}</t></is></c>"))}</row>");
            var merged = merges.Length == 0 ? "" : $"<mergeCells>{string.Concat(merges.Split(' ').Select(x => $"<mergeCell ref=\"{x}\"/>"))}</mergeCells>";
            Add("xl/worksheets/sheet1.xml", $"<worksheet {main}><sheetData>{string.Concat(rows)}</sheetData>{merged}</worksheet>");
        }
        file.Position = 0;
        return Workbook.Read(file).Tabs.Single();
    }

    [Fact]
    public void ReadsCactbotLines()
    {
        var rows = CactbotTimeline.Read("""
            hideall "--sync--"
            0.0 "--sync--" InCombat { inGameCombat: "1" } window 0,1
            12.5 "Raidwide" Ability { id: "B4B[89]", source: "Boss" } window 10,20
            20.0 "Stack x2" duration 4 #Ability { id: "AAAA", source: "Boss" }
            30.0 "Order" StartsUsing { id: ["18(0C|10)", "FFF"], source: "Boss" } window 10 jump "second"
            500.0 label "second"
            # 40.0 "Gone"
            10500.0 "Enrage" Ability { id: "1", source: "Boss" }
            """);
        var raidwide = rows.Single(x => x.Name == "Raidwide");
        Assert.Equal((SyncType.Ability, 10.0, 20.0, "B4B8,B4B9"), (raidwide.Type, raidwide.Before, raidwide.After, string.Join(",", raidwide.Ids)));
        var stack = rows.Single(x => x.Name == "Stack x2");
        Assert.Equal((SyncType.None, 4.0), (stack.Type, stack.Dur));
        var order = rows.Single(x => x.Name == "Order");
        Assert.Equal((SyncType.Cast, 5.0, 500.0, "180C,1810,FFF"), (order.Type, order.Before, order.Jump, string.Join(",", order.Ids)));
        Assert.DoesNotContain(rows, x => x.Name is "Gone" or "Enrage");
    }

    [Fact]
    public void ReadsPlainLines()
    {
        var rows = CactbotTimeline.Read("0:45.5 Raidwide\n1:02 - 1:09 Tank buster\nsome remark\n");
        Assert.Equal([(45.5, 0.0, "Raidwide"), (62.0, 7.0, "Tank buster")], rows.Select(x => (x.T, x.Dur, x.Name)));
    }

    [Theory]
    [InlineData("Reprisal", "reprisal")]
    [InlineData("Feint\nAddle", "feint,addle")]
    [InlineData("Shake it Off", "shake")]
    [InlineData("Expedience", "expedient")]
    public void KnowsNicknames(string cell, string skills) =>
        Assert.Equal(skills, string.Join(",", new SheetCells(Book).Parse(cell).Item1.Select(x => x.Skill)));

    [Fact]
    public void NegatedSkillsAreNotPresses() => Assert.DoesNotContain(new SheetCells(Book).Parse("if not Buddy Mit").Item1, x => x.Skill == "buddy");

    private const string Table = """
        A1=Phase 2: Second Boss
        B2=Tank 1
        C2=Tank 2
        D2=Scholar
        E2=Melee 1
        A3=Big Raidwide
        B3=Reprisal
        D3=Sacred Soil
        A4=Spreads
        E4=Feint
        A5=Big Raidwyde 2
        B5=Reprisal
        """;

    private const string Two = "10 \"Big Raidwide\"\n1005 \"--targetable--\"\n1010 \"Big Raidwide\"\n1030 \"Spread\"\n1050 \"Big Raidwide\"";

    private static SheetTable Ready(Tab tab, PlanData plan)
    {
        var table = SheetImport.Tables(tab).Single();
        SheetImport.Place(table, plan);
        return table;
    }

    [Fact]
    public void PutsRowsOnTheTimelineOfTheirPhase()
    {
        var table = Ready(Sheet(Table), Plan(Two, ("P1: First Boss", 0), ("P2: Second Boss", 1000)));
        Assert.Equal(1, table.Phase);
        Assert.Equal([1010.0, 1030, 1050], table.Rows.Select(x => x.T!.Value));
    }

    [Fact]
    public void ATableGoesWhereItsMechanicsAre()
    {
        // The sheet's phase 2 is still in the first phase of this plan.
        var plan = Plan(Two + "\n2010 \"Something Else\"", ("P1", 0), ("P2", 2000));
        var table = SheetImport.Tables(Sheet(Table)).Single();
        SheetImport.Place(table, plan);
        Assert.Equal(0, table.Phase);
        Assert.All(table.Rows, x => Assert.NotNull(x.T));
    }

    [Fact]
    public void ACellSharedByBothTanksIsForBoth()
    {
        var plan = Plan(Two, ("P1", 0), ("P2: Second Boss", 1000));
        SheetImport.Apply([Ready(Sheet(Table, "B3:C3"), plan)], plan, Book);
        var both = plan.Entries.Single(x => x.Skill == "reprisal" && x.T == 1010);
        Assert.Equal(["MT", "OT"], both.Who.Slots);
        Assert.Equal(["MT"], plan.Entries.Single(x => x.Skill == "reprisal" && x.T == 1050).Who.Slots);
        Assert.Equal(1, both.Phase);
    }

    [Fact]
    public void ReadingASheetAgainReplacesWhatItAdded()
    {
        var plan = Plan(Two, ("P1", 0), ("P2: Second Boss", 1000));
        var own = new Entry { Id = "u1", T = 1010, End = 1010, Skill = "rampart", Who = new Audience { Slots = ["MT"] } };
        plan.Entries.Add(own);
        var first = SheetImport.Apply([Ready(Sheet(Table), plan)], plan, Book);
        var second = SheetImport.Apply([Ready(Sheet(Table), plan)], plan, Book);
        Assert.Equal((4, 4, 5), (first, second, plan.Entries.Count));
        Assert.Contains(own, plan.Entries);
    }

    [Fact]
    public void WithoutATimelineTheSheetsOwnTimesAreUsed()
    {
        var plan = Plan("", ("P1", 0));
        var table = Ready(Sheet("B1=Time\nC1=MT\nD1=OT\nA2=Raidwide\nB2=0:42-1:01\nC2=Reprisal\nA3=Buster\nB3=1:30\nD3=Rampart"), plan);
        SheetImport.Apply([table], plan, Book);
        Assert.Equal([(42.0, 61.0), (90, 90)], plan.Entries.Select(x => (x.T, x.End)));
        Assert.Equal(["Raidwide", "Buster"], plan.Timeline.Select(x => x.Name));
    }

    [Fact]
    public void APickedBossStartsItsPhase()
    {
        var plan = Plan(Two, ("P1", 0), ("P2", 1000));
        PlanEditing.SetBoss(plan, 1, ["4A2B"]);
        Assert.Equal(1005, PlanEditing.BossOf(plan, 1)!.T);
        PlanEditing.ReplaceTimeline(plan, CactbotTimeline.Read(Two));
        PlanEditing.Tidy(plan);
        var clock = new FightClock(plan);
        clock.Start(0);
        clock.Tick(200);
        Assert.Equal(0, clock.Phase);
        clock.OnSignal(SyncType.Target, 0x4A2B, 200);
        Assert.Equal((1, 1005.0), (clock.Phase, clock.Time(200)));
        PlanEditing.SetBoss(plan, 1, []);
        Assert.Null(PlanEditing.BossOf(plan, 1));
    }

    [Fact]
    public void MovingAPhaseTakesItsBossAndEntriesAlong()
    {
        var plan = Plan(Two, ("P1", 0), ("P2", 1000));
        PlanEditing.SetBoss(plan, 1, ["1"]);
        plan.Entries.Add(new Entry { Id = "a", T = 1030, End = 1030, Skill = "feint" });
        PlanEditing.MovePhase(plan, 1, 1040);
        PlanEditing.Tidy(plan);
        Assert.Equal(1040, PlanEditing.BossOf(plan, 1)!.T);
        Assert.Equal(0, plan.Entries.Single().Phase);
        PlanEditing.RemovePhase(plan, 1);
        Assert.DoesNotContain(plan.Timeline, x => x.Type == SyncType.Target);
    }

    private static PlanData TwoPhases() => new()
    {
        Phases = [new Phase { Name = "P1" }, new Phase { Name = "P2", Start = 600 }],
        Timeline = [new TimelineRow { T = 620, Name = "Hit", Type = SyncType.Ability, Ids = ["A1"], Before = 5, After = 5 }],
    };

    [Fact]
    public void ARunningClockKeepsItsPlaceWhenThePlanIsEdited()
    {
        var plan = TwoPhases();
        var clock = new FightClock(plan);
        clock.Start(1000, 600);
        clock.Tick(1010);
        Assert.Equal((1, 610.0), (clock.Phase, clock.Time(1010)));

        // The phase moves in place, as the Phases tab does it.
        plan.Phases[1].Start = 700;
        clock.Use(plan);
        Assert.Equal((1, 710.0), (clock.Phase, clock.Time(1010)));

        // A sheet brings its own phases, matched by name, with one more in front.
        var read = new PlanData { Phases = [new Phase { Name = "P1" }, new Phase { Name = "P1.5", Start = 300 }, new Phase { Name = "P2", Start = 900 }] };
        clock.Use(read);
        Assert.Equal((2, 910.0), (clock.Phase, clock.Time(1010)));
        clock.Tick(1011);
        Assert.Equal((2, 911.0, ClockState.Running), (clock.Phase, clock.Time(1011), clock.State));

        // The phase is deleted.
        read.Phases.RemoveAt(2);
        clock.Use(read);
        Assert.Equal((1, 911.0), (clock.Phase, clock.Time(1011)));
        clock.Tick(1012);
    }

    [Fact]
    public void RowsAddedDuringTheFightCorrectTheClock()
    {
        var clock = new FightClock(new PlanData { Phases = [new Phase { Name = "P1" }] });
        clock.Start(0);
        clock.Tick(10);
        clock.Use(new PlanData { Phases = [new Phase { Name = "P1" }], Timeline = [new TimelineRow { T = 12, Name = "Hit", Type = SyncType.Ability, Ids = ["A1"], Before = 5, After = 5 }] });
        clock.OnAbility(0xA1, 10);
        Assert.Equal(12, clock.Time(10));
    }

    [Fact]
    public void DeletingTheNextPhaseDuringATransitionDoesNotBreakTheClock()
    {
        var plan = TwoPhases();
        plan.Phases[1].AfterPrev = null;
        var clock = new FightClock(plan);
        clock.Start(0);
        clock.Tick(5, new Enemies(true, true));
        clock.Tick(6, new Enemies(false, false));
        clock.Tick(8, new Enemies(false, false));
        Assert.Equal(ClockState.Transition, clock.State);
        plan.Phases.RemoveAt(1);
        clock.Use(plan);
        clock.Tick(9, new Enemies(false, false));
        Assert.Equal((ClockState.Running, 0), (clock.State, clock.Phase));
    }

    [Fact]
    public void EditingAStoppedClockDoesNotStartIt()
    {
        var clock = new FightClock(TwoPhases());
        clock.Use(new PlanData { Phases = [new Phase { Name = "P1" }] });
        Assert.Equal((ClockState.Stopped, 0.0), (clock.State, clock.Time(5)));
    }
}
