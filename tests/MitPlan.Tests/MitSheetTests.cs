using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

/// <summary>MitPlan's own sheet must bring back exactly what was put into it.</summary>
public class MitSheetTests
{
    public static TheoryData<string> Fights()
    {
        var data = new TheoryData<string>();
        foreach (var id in Files.Ids)
            data.Add(id);
        return data;
    }

    private static PlanData Trip(PlanData plan, List<string> problems)
    {
        using var file = new MemoryStream(new MitSheet(plan, Files.Book).ToFile());
        var book = Workbook.Read(file);
        Assert.True(MitSheet.IsOwn(book));
        return MitSheet.Read(book, Files.Book, problems);
    }

    [Theory]
    [MemberData(nameof(Fights))]
    public void EveryPlayerPressesTheSameAfterARoundTrip(string id)
    {
        var plan = Files.Plan(id);
        var problems = new List<string>();
        var back = Trip(plan, problems);
        Assert.Empty(problems);
        Assert.Equal(plan.Phases.Select(x => (x.Name, x.Start, x.AfterPrev, x.AfterKill)), back.Phases.Select(x => (x.Name, x.Start, x.AfterPrev, x.AfterKill)));
        Assert.Equal(JsonSerializer.Serialize(plan.Timeline.Where(x => x.Type != SyncType.None).OrderBy(x => x.T).ThenBy(x => x.Name), PlanData.Json),
            JsonSerializer.Serialize(back.Timeline.Where(x => x.Type != SyncType.None).OrderBy(x => x.T).ThenBy(x => x.Name), PlanData.Json));
        foreach (var job in Jobs.All)
            foreach (var slot in Jobs.Slots(job).Where(x => x is not ("FR" or "FC") || plan.HasSlot(x)))
                foreach (var co in Jobs.IsTank(job) ? Jobs.Tanks.Where(x => x != job) : ["WAR"])
                {
                    List<string> want = Presses(plan, new Player(job, slot, co)), got = Presses(back, new Player(job, slot, co));
                    Assert.True(want.SequenceEqual(got), "want " + string.Join("\n", want.Except(got)) + "\ngot " + string.Join("\n", got.Except(want)));
                }
    }

    private static List<string> Presses(PlanData plan, Player player) =>
    [
        .. Schedule.Build(plan, Files.Book, player).Select(x => FormattableString.Invariant(
            $"{player} {x.Phase} {x.Skill.Key} {x.ShowAt:0.0} {x.Hit:0.0} {x.LastHit:0.0} {x.OnCooldown} {string.Join("+", x.Covers.Select(c => c.T.ToString("0.0") + string.Join(' ', c.Mech.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) + c.Carry + c.Maybe).Order().Distinct())}")).Order(),
    ];

    private static PlanData Small() => new()
    {
        Id = "custom-1", Name = "Test & <Fight>", Cfc = 1100, Phases = [new Phase { Name = "P1" }, new Phase { Name = "P2", Start = 600 }],
        Timeline = [new TimelineRow { T = 20, Name = "Raidwide" }, new TimelineRow { T = 610.5, Name = "Buster", Dur = 4, Type = SyncType.Ability, Ids = ["B4D7"], Before = 5, After = 5 }],
    };

    [Fact]
    public void AnEmptySheetHasTheTimelineAndAllJobs()
    {
        using var file = new MemoryStream(new MitSheet(Small(), Files.Book).ToFile());
        var book = Workbook.Read(file);
        Assert.Equal(["Party mits", "Personal mits"], book.Tabs.Where(x => !x.Hidden).Select(x => x.Name));
        var party = book.Tabs[0];
        Assert.Equal("Test & <Fight>", party.Text(1, 1));
        Assert.Equal(Jobs.All, Enumerable.Range(5, Jobs.All.Length).Select(x => party.Text(3, x)));
        Assert.Equal(("0:20", "Raidwide"), (party.Text(5, 2), party.Text(5, 4)));
        Assert.Equal(("P2", "10:00"), (party.Text(6, 1), party.Text(6, 2)));
        Assert.Equal(("0:10.5", "0:14.5", "Buster"), (party.Text(7, 2), party.Text(7, 3), party.Text(7, 4)));
    }

    [Theory]
    [InlineData("WAR", "Reprisal", "reprisal", "", "")]
    [InlineData("WAR", "reprisal (MT): early", "reprisal", "MT", "early")]
    [InlineData("WAR", "Damnation (OT)", "vengeance", "OT", "")]
    [InlineData("WAR", "Vengeance", "vengeance", "", "")]
    [InlineData("DRK", "The Blackest Night (on co-tank)", "tbn_b", "", "")]
    [InlineData("DRK", "The Blackest Night", "tbn", "", "")]
    [InlineData("SAM", "Feint (D2, after the stack)", "feint", "M2", "after the stack")]
    [InlineData("SCH", "Spreadlo (Deployment): big one", "spreadlo", "", "big one")]
    [InlineData("SCH", "Text: Stand in the middle", "text", "", "Stand in the middle")]
    [InlineData("WAR", "rep + shake", "reprisal,shake", "", "")]
    [InlineData("PLD", "Party Mit", "veil", "", "")]
    public void ReadsCells(string job, string text, string skills, string slots, string note)
    {
        var unknown = new List<string>();
        var found = new MitSheet(Small(), Files.Book).Parse(text, job, unknown);
        Assert.Empty(unknown);
        Assert.Equal(skills, string.Join(",", found.Select(x => x.Skill)));
        Assert.Equal((slots, note), (string.Join(",", found[0].Slots), found[0].Note));
    }

    [Theory]
    [InlineData("WAR", "Feint")]
    [InlineData("WAR", "Reprizzle")]
    [InlineData("SAM", "Reprisal")]
    public void SaysWhatItCannotRead(string job, string text)
    {
        var unknown = new List<string>();
        Assert.Empty(new MitSheet(Small(), Files.Book).Parse(text, job, unknown));
        Assert.Equal([text], unknown);
    }

    [Fact]
    public void ChangingACellLeavesTheOthersAlone()
    {
        var plan = Small();
        plan.Entries.Add(new Entry { Id = "a", T = 20, End = 20, Mech = "Raidwide", Skill = "feint", Who = new Audience { Slots = ["M1"] } });
        var sheet = new MitSheet(plan, Files.Book);
        var line = sheet.Lines()[0];
        sheet.Set(line, "WAR", false, [new SheetPress("reprisal") { Slots = ["MT"] }]);
        sheet.Set(line, "WAR", true, [new SheetPress("rampart")]);
        sheet.Set(line, "SAM", false, []);
        plan.Entries = sheet.Entries();
        List<string> For(string job, string slot) => [.. Schedule.Build(plan, Files.Book, new Player(job, slot, "PLD")).Select(x => x.Skill.Key).Order()];
        Assert.Equal(["rampart", "reprisal"], For("WAR", "MT"));
        Assert.Equal(["rampart"], For("WAR", "OT"));
        Assert.Equal(["feint"], For("NIN", "M1"));
        Assert.Empty(For("NIN", "M2"));
        Assert.Empty(For("SAM", "M1"));
    }

    [Fact]
    public void MovingARowTakesItsMitigationAlong()
    {
        var plan = Small();
        plan.Entries.Add(new Entry { Id = "a", T = 610.5, End = 614.5, Mech = "Buster", Skill = "rampart", Who = new Audience { Slots = ["MT"] } });
        var sheet = new MitSheet(plan, Files.Book);
        sheet.Move(sheet.Lines()[1], new SheetLine(620, 620, "Big Buster"));
        sheet.Move(null, new SheetLine(30, 32, "New"));
        sheet.Move(sheet.Lines()[0], null);
        plan.Entries = sheet.Entries();
        PlanEditing.Tidy(plan);
        Assert.Equal([(30.0, "New", 2.0), (620, "Big Buster", 0)], plan.Timeline.Select(x => (x.T, x.Name, x.Dur)));
        Assert.Equal("B4D7", plan.Timeline[1].Ids[0]);
        Assert.All(plan.Entries, x => Assert.Equal((620.0, "Big Buster", 1), (x.T, x.Mech, x.Phase)));
        Assert.Equal(2, new MitSheet(plan, Files.Book).Lines().Count);
    }

    [Fact]
    public void ASheetFilledInByHandKeepsWhatCorrectsTheClock()
    {
        var old = Small();
        var read = new PlanData { Phases = [.. old.Phases], Timeline = [new TimelineRow { T = 33, Name = "By hand" }] };
        var problems = new List<string>();
        PlanEditing.KeepSyncs(read, old, problems);
        Assert.Empty(problems);
        var sync = Assert.Single(read.Timeline, x => x.Type == SyncType.Ability);
        Assert.Equal((610.5, "B4D7", true), (sync.T, sync.Ids[0], sync.Hidden));
        // The sheet decides what is shown, and the fight as it was stays untouched for going back.
        Assert.Equal(["By hand"], read.Timeline.Where(x => !x.Hidden).Select(x => x.Name));
        Assert.False(old.Timeline[1].Hidden);
        read = new PlanData { Phases = [new Phase { Name = "P9", Start = 77 }] };
        PlanEditing.KeepSyncs(read, old, problems);
        Assert.Contains("P9", Assert.Single(problems));
    }

    [Fact]
    public void ASheetFilledInByHandFollowsTheFightsPhases()
    {
        var old = Small();
        old.Phases[1].Name = "P2: Second Boss";
        var read = new PlanData
        {
            Phases = [new Phase { Name = "P1" }, new Phase { Name = "P2", Start = 180 }],
            Timeline = [new TimelineRow { T = 30, Name = "A" }, new TimelineRow { T = 200, Name = "B" }],
            Entries = [new Entry { Id = "a", T = 30, End = 30, Skill = "reprisal" }, new Entry { Id = "b", T = 200, End = 204, Skill = "reprisal" }],
        };
        var problems = new List<string>();
        PlanEditing.KeepSyncs(read, old, problems);
        Assert.Empty(problems);
        Assert.Equal([0.0, 600], read.Phases.Select(x => x.Start));
        Assert.Equal([("A", 30.0), ("B", 620)], read.Timeline.Where(x => !x.Hidden).Select(x => (x.Name, x.T)));
        Assert.Equal([(30.0, 30.0), (620, 624)], read.Entries.Select(x => (x.T, x.End)));

        // A phase without mits does not have to be in the sheet, but its place must be free.
        read = new PlanData { Phases = [new Phase { Name = "P1" }], Timeline = [new TimelineRow { T = 30, Name = "A" }] };
        PlanEditing.KeepSyncs(read, old, problems);
        Assert.Empty(problems);
        Assert.Equal(2, read.Phases.Count);
        read = new PlanData { Phases = [new Phase { Name = "P1" }], Timeline = [new TimelineRow { T = 700, Name = "A" }] };
        PlanEditing.KeepSyncs(read, old, problems);
        Assert.Contains("P2: Second Boss of this fight is not in the sheet", Assert.Single(problems));
    }

    [Theory]
    // Each job gets its own button, by its current name.
    [InlineData("MT", "Invul", "WAR:Holmgang PLD:Hallowed Ground DRK:Living Dead GNB:Superbolide")]
    [InlineData("MT", "invuln (Hallowed)", "WAR:Holmgang PLD:Hallowed Ground DRK:Living Dead GNB:Superbolide")]
    [InlineData("MT", "Big CD (120s CD)", "WAR:Damnation PLD:Guardian DRK:Shadowed Vigil GNB:Great Nebula")]
    [InlineData("OT", "120", "WAR:Damnation PLD:Guardian DRK:Shadowed Vigil GNB:Great Nebula")]
    [InlineData("OT", "40% mit: on the 2nd hit, then swap", "WAR:Damnation:on the 2nd hit, then swap PLD:Guardian:on the 2nd hit, then swap DRK:Shadowed Vigil:on the 2nd hit, then swap GNB:Great Nebula:on the 2nd hit, then swap")]
    [InlineData("MT", "90s", "WAR:Thrill of Battle PLD:Bulwark DRK:Dark Mind GNB:Camouflage")]
    [InlineData("MT", "Short", "WAR:Bloodwhetting PLD:Holy Sheltron DRK:The Blackest Night GNB:Heart of Corundum")]
    [InlineData("MT", "TBN on OT", "WAR:Nascent Flash PLD:Intervention DRK:The Blackest Night (on co-tank) GNB:Heart of Corundum (on co-tank)")]
    [InlineData("OT", "TBN (OT)", "WAR:Bloodwhetting PLD:Holy Sheltron DRK:The Blackest Night GNB:Heart of Corundum")]
    [InlineData("MT", "Buddy HoC (GNB)", "GNB:Heart of Corundum (on co-tank)")]
    [InlineData("MT", "HG", "WAR:Holmgang PLD:Hallowed Ground DRK:Living Dead GNB:Superbolide")]
    [InlineData("MT", "Big (with PLD)", "WAR:Damnation:with PLD PLD:Guardian:with PLD DRK:Shadowed Vigil:with PLD GNB:Great Nebula:with PLD")]
    [InlineData("MT", "Superbollide", "WAR:Holmgang PLD:Hallowed Ground DRK:Living Dead GNB:Superbolide")]
    [InlineData("Shield Healer", "Spreadlo", "SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Shield Healer", "Adlo + Deployment Tactics", "SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Shield Healer", "Adloquium\nDeployment Tactics", "SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Shield Healer", "Spreadlo (Adlo + Deploy)", "SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Shield Healer", "Recitation + Adlo + Deploy (SCH)", "SCH:Recitation SCH:Spreadlo (Deployment)")]
    [InlineData("Shield Healer", "Adlo", "SCH:Adloquium SGE:Eukrasian Diagnosis")]
    [InlineData("Shield Healer", "GCD Shield", "SCH:Concitation SGE:Eukrasian Prognosis")]
    [InlineData("Shield Healer", "Bubble", "SCH:Sacred Soil SGE:Kerachole")]
    [InlineData("Shield Healer", "Soil/Kera", "SCH:Sacred Soil SGE:Kerachole")]
    [InlineData("Shield Healer", "Zoe + E.Prog", "SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Regen Healer", "Temp + Neutral", "WHM:Temperance AST:Neutral Sect")]
    [InlineData("Regen Healer", "Tempurance", "WHM:Temperance AST:Neutral Sect")]
    [InlineData("Shield Healer", "Pnuema\nhttps://example.com/a?b=c", "SCH:Expedient SGE:Pneuma")]
    [InlineData("Regen Healer", "LB3", "WHM:Healer LB3 AST:Healer LB3")]
    [InlineData("Physical Ranged", "90s", "BRD:Troubadour MCH:Tactician DNC:Shield Samba")]
    [InlineData("Caster", "Addle + Extras", "BLM:Addle SMN:Addle RDM:Addle RDM:Magick Barrier PCT:Addle PCT:Tempera Grassa")]
    // Another job's skill stands for the own one of the same group.
    [InlineData("MT", "Divine Veil", "WAR:Shake It Off PLD:Divine Veil DRK:Dark Missionary GNB:Heart of Light")]
    [InlineData("MT", "Divine Veil (PLD)", "PLD:Divine Veil")]
    [InlineData("MT", "Divine Veil (PLD/WAR, active): late", "WAR:Shake It Off:late PLD:Divine Veil:late")]
    [InlineData("MT", "Shake: early\nVeil: late", "WAR:Shake It Off:early PLD:Divine Veil:late DRK:Dark Missionary:early GNB:Heart of Light:early")]
    [InlineData("OT", "Camo + Rampart", "WAR:Thrill of Battle WAR:Rampart PLD:Bulwark PLD:Rampart DRK:Dark Mind DRK:Rampart GNB:Camouflage GNB:Rampart")]
    [InlineData("OT", "Vengeance", "WAR:Damnation PLD:Guardian DRK:Shadowed Vigil GNB:Great Nebula")]
    [InlineData("OT", "TBN: first hit\nTBN: second hit", "WAR:Bloodwhetting:first hit WAR:Bloodwhetting:second hit PLD:Holy Sheltron:first hit PLD:Holy Sheltron:second hit DRK:The Blackest Night:first hit DRK:The Blackest Night:second hit GNB:Heart of Corundum:first hit GNB:Heart of Corundum:second hit")]
    [InlineData("MT", "Passage of Arms", "PLD:Passage of Arms")]
    [InlineData("Physical Ranged", "Tactician", "BRD:Troubadour MCH:Tactician DNC:Shield Samba")]
    [InlineData("WAR", "Bloodwhetting", "WAR:Bloodwhetting")]
    [InlineData("Shield Healer", "Soil + Expedient", "SCH:Sacred Soil SCH:Expedient SGE:Kerachole SGE:Holos")]
    [InlineData("Shield Healer", "Holos: early", "SCH:Expedient:early SGE:Holos:early")]
    [InlineData("Shield Healer", "Soil + Expedient\nKera", "SCH:Sacred Soil SCH:Expedient SGE:Kerachole SGE:Holos")]
    [InlineData("Shield Healer", "Soil + Illumination / Kera + Holos", "SCH:Sacred Soil SCH:Fey Illumination SGE:Kerachole SGE:Holos")]
    [InlineData("Shield Healer", "Soil + Dissipation / Kera + Panhaima", "SCH:Sacred Soil SCH:Dissipation SGE:Kerachole SGE:Panhaima")]
    [InlineData("Shield Healer", "Expedient + Fey Illum", "SCH:Expedient SCH:Fey Illumination SGE:Holos")]
    [InlineData("Shield Healer", "Soil: first\nSoil: second", "SCH:Sacred Soil:first SCH:Sacred Soil:second SGE:Kerachole:first SGE:Kerachole:second")]
    [InlineData("Shield Healer", "Haima", "SCH:Excogitation SGE:Haima")]
    [InlineData("Shield Healer", "Reci + Spreadlo", "SCH:Recitation SCH:Spreadlo (Deployment) SGE:Zoe + Eukrasian Prognosis")]
    [InlineData("Regen Healer", "Benediction", "WHM:Benediction AST:Synastry AST:Essential Dignity AST:Benefic II")]
    [InlineData("Regen Healer", "Horoscope", "WHM:Plenary Indulgence AST:Horoscope")]
    [InlineData("Shield Healer", "Sacred Soil (SCH)", "SCH:Sacred Soil")]
    [InlineData("Shield Healer", "Dissipation", "SCH:Dissipation SGE:Philosophia")]
    [InlineData("Regen Healer", "Collective Unconscious", "WHM:Plenary Indulgence AST:Collective Unconscious")]
    [InlineData("Regen Healer", "Bell", "WHM:Liturgy of the Bell AST:Macrocosmos")]
    [InlineData("SCH", "Sacred Soil", "SCH:Sacred Soil")]
    public void KnowsWhatPeopleCallTheirSkills(string column, string text, string expected)
    {
        var (plan, problems) = ReadCell("Personal mits", column, text);
        Assert.Empty(problems);
        Assert.Equal(expected.Split(' ').Order(), Said(plan).Split(' ').Order());
    }

    [Theory]
    [InlineData("Party mits", "90s", "WAR:Shake It Off PLD:Divine Veil DRK:Dark Missionary GNB:Heart of Light")]
    [InlineData("Party mits", "Rep + 90s Party Mit", "WAR:Reprisal WAR:Shake It Off PLD:Reprisal PLD:Divine Veil DRK:Reprisal DRK:Dark Missionary GNB:Reprisal GNB:Heart of Light")]
    public void TheTabTellsWhichCooldownIsMeant(string tab, string text, string expected) =>
        Assert.Equal(expected.Split(' ').Order(), Said(ReadCell(tab, "MT", text).Plan).Split(' ').Order());

    [Theory]
    [InlineData("MT", "Rep + Feint", "Feint")]
    [InlineData("MT", "Rep + Banana", "Banana")]
    [InlineData("MT", "no invuln", "no invuln")]
    [InlineData("M1", "Shake", "Shake It Off")]
    public void SaysWhatNobodyInTheColumnHas(string column, string text, string what) =>
        Assert.Equal($"Party mits E3: {column} has no \"{what}\".", Assert.Single(ReadCell("Party mits", column, text).Problems));

    private static (PlanData Plan, List<string> Problems) ReadCell(string name, string column, string text)
    {
        var file = new Workbook();
        foreach (var tabName in new[] { "Party mits", "Personal mits" })
        {
            var tab = new Tab { Name = tabName };
            string[][] rows = [["Phase", "Time", "Last hit", "Mechanic", column], ["P1", "0:00"], ["", "0:10", "", "Hit", tabName == name ? text : ""]];
            for (var r = 0; r < rows.Length; r++)
                for (var c = 0; c < rows[r].Length; c++)
                    if (rows[r][c].Length > 0)
                        tab.Cells[(r + 1, c + 1)] = new Cell(rows[r][c], null);
            file.Tabs.Add(tab);
        }
        var problems = new List<string>();
        return (MitSheet.Read(file, Files.Book, problems), problems);
    }

    private static string Said(PlanData plan) => string.Join(" ", plan.Entries.SelectMany(e => e.Who.Jobs.Select(j => (Job: j, Entry: e))).OrderBy(x => Array.IndexOf(Jobs.All, x.Job))
        .Select(x => $"{x.Job}:{Files.Book.Resolve(x.Entry.Skill, x.Job, 100).Single().Name}{(Files.Book.Find(x.Entry.Skill)!.Buddy && x.Entry.Skill.EndsWith("_b") ? " (on co-tank)" : "")}{(x.Entry.Who.Co.Length > 0 ? ":with " + string.Join("/", x.Entry.Who.Co) : "")}{(x.Entry.Note.Length > 0 ? ":" + x.Entry.Note : "")}"));

    [Fact]
    public void ReadsColumnsForRoles()
    {
        var tab = new Tab { Name = "Party mits" };
        string[][] rows =
        [
            ["Phase", "Time", "Last hit", "Mechanic", "MT\n(PLD, WAR)", "OT", "Regen Healer\n(WHM, AST)", "Shield Healer (SCH, SGE)", "M1", "M2", "Physical Ranged", "Caster"],
            ["P1", "0:00"],
            ["", "0:10", "", "Shared", "Reprisal", "Reprisal", "Temperance", "Sacred Soil (active): stay in", "Feint", "", "Troubadour", "Addle"],
            ["", "0:20", "", "Split", "Shake It Off\nReprisal (WAR/PLD, with DRK)", "Party Mit", "", "", "", "Feint", "", ""],
            ["", "0:30", "", "Wrong", "Feint", "", "Sacred Soil", "", "", "", "Addle", "Feint (DRG)"],
        ];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                if (rows[r][c].Length > 0)
                    tab.Cells[(r + 1, c + 1)] = new Cell(rows[r][c], null);
        var file = new Workbook();
        file.Tabs.Add(tab);
        var problems = new List<string>();
        var plan = MitSheet.Read(file, Files.Book, problems);
        string For(string job, string slot, string co, double t) => string.Join(",", Schedule.EntriesFor(plan, Files.Book, new Player(job, slot, co)).Where(x => x.T == t).Select(x => x.Skill).Order());

        Assert.Equal(("reprisal", "reprisal"), (For("GNB", "MT", "WAR", 10), For("WAR", "OT", "GNB", 10)));
        Assert.Equal(("temperance", "neutral", "soil", "kerachole"), (For("WHM", "H", "", 10), For("AST", "H", "", 10), For("SCH", "H", "", 10), For("SGE", "H", "", 10)));
        Assert.Equal(("feint", "", "", "feint"), (For("NIN", "M1", "", 10), For("NIN", "M2", "", 10), For("NIN", "M1", "", 20), For("NIN", "M2", "", 20)));
        Assert.Equal(("troubadour", "tactician", "addle"), (For("BRD", "R1", "", 10), For("MCH", "R1", "", 10), For("PCT", "R2", "", 10)));
        Assert.Equal(("reprisal,shake", "shake", "reprisal,veil", "heartoflight"), (For("WAR", "MT", "DRK", 20), For("WAR", "MT", "PLD", 20), For("PLD", "MT", "DRK", 20), For("GNB", "MT", "DRK", 20)));
        Assert.Equal(("shake", "missionary"), (For("WAR", "OT", "DRK", 20), For("DRK", "OT", "WAR", 20)));
        Assert.Contains(plan.Entries, x => x is { Skill: "soil", Carry: true, Note: "stay in" });
        Assert.Equal(["Party mits E5: MT has no \"Feint\".", "Party mits G5: Regen Healer has no \"Sacred Soil\".", "Party mits K5: Physical Ranged has no \"Addle\".", "Party mits L5: Caster has no \"Feint (DRG)\"."], problems);
    }

    [Fact]
    public void WhatWasTypedInGoogleComesBack()
    {
        // The way Google exports it: a typed 1:22 is a number, and new rows are anywhere.
        var tab = new Tab { Name = "Party mits" };
        void Put(int row, int column, string text, double? number = null) => tab.Cells[(row, column)] = new Cell(text, number);
        string[] header = ["Phase", "Time", "Last hit", "Mechanic", "WAR", "SCH"];
        for (var i = 0; i < header.Length; i++)
            Put(3, i + 1, header[i]);
        Put(4, 1, "P1"); Put(4, 2, "0:00");
        Put(5, 2, "0.0569", 82 / 1440.0); Put(5, 4, "New one"); Put(5, 5, "Reprisal\nShake It Off");
        Put(6, 1, "P2"); Put(6, 2, "10:00");
        Put(7, 2, "0:10.5"); Put(7, 3, "0:14.5"); Put(7, 4, "Buster"); Put(7, 6, "Sacred Soil\nNonsense");
        Put(8, 4, "No time"); Put(8, 5, "Reprisal");
        var file = new Workbook();
        file.Tabs.Add(tab);
        var problems = new List<string>();
        var plan = MitSheet.Read(file, Files.Book, problems);
        Assert.Equal([(82.0, 82.0, "reprisal"), (82, 82, "shake"), (610.5, 614.5, "soil")], plan.Entries.Select(x => (x.T, x.End, x.Skill)));
        Assert.Equal(["New one", "Buster"], plan.Timeline.Select(x => x.Name));
        Assert.Equal(1, plan.Entries[^1].Phase);
        Assert.Equal(["Party mits row 8: \"No time\" has no time such as 1:22, so it was left out.", "Party mits F7: SCH has no \"Nonsense\"."], problems);
    }

    [Fact]
    public void AMechanicDeletedFromTheSheetIsGoneUnlessItCorrectsTheClock()
    {
        var plan = Small();
        using var file = new MemoryStream(new MitSheet(plan, Files.Book).ToFile());
        var book = Workbook.Read(file);
        foreach (var tab in book.Tabs.Where(x => !x.Hidden))
            foreach (var cell in tab.Cells.Keys.Where(x => x.Row is 5 or 7).ToList())
                tab.Cells.Remove(cell);
        Assert.Equal(["Buster"], MitSheet.Read(book, Files.Book, []).Timeline.Select(x => x.Name));
    }

    [Fact]
    public void EveryHealerSkillHasACounterpart()
    {
        foreach (var (a, b) in new[] { ("WHM", "AST"), ("AST", "WHM"), ("SCH", "SGE"), ("SGE", "SCH") })
            foreach (var skill in Files.Book.All.Where(x => x.UsableBy(a) && !x.UsableBy(b) && !x.Text && x.Generic.Count == 0))
            {
                var other = Files.Book.Equivalents(skill.Key, a, b);
                Assert.True(other.Length > 0, $"{a} {skill.Key}");
                Assert.All(other, x => Assert.True(Files.Book.Resolve(x, b, 100).Any(), $"{a} {skill.Key} -> {x}"));
            }
    }
}
