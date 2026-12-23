using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>A mechanic, one row of the sheet. Times are timeline seconds.</summary>
public readonly record struct SheetLine(double T, double End, string Mech);

/// <summary>One skill in a cell of the sheet.</summary>
public sealed record SheetPress(string Skill)
{
    /// <summary>Only in these party slots. Empty: whoever plays the job.</summary>
    public string[] Slots { get; init; } = [];
    /// <summary>Only with these co-tanks.</summary>
    public string[] Co { get; init; } = [];
    public string Note { get; init; } = "";
    public bool Carry { get; init; }
    public bool Maybe { get; init; }
    /// <summary>One press of a shield that is meant to last from the row above it that has the same skill.</summary>
    public bool Same { get; init; }

    public bool Equals(SheetPress? x) => x != null && (Skill, Note, Carry, Maybe, Same) == (x.Skill, x.Note, x.Carry, x.Maybe, x.Same) && Slots.SequenceEqual(x.Slots) && Co.SequenceEqual(x.Co);
    public override int GetHashCode() => HashCode.Combine(Skill, Note, Carry, Maybe, Same, Slots.Length, Co.Length);
}

/// <summary>
/// MitPlan's own sheet: a row for every mechanic, a column for every job, one tab for party mits and one for personal ones.
/// The app shows it as a grid, and the same sheet goes to Google and comes back without any guessing.
/// </summary>
public sealed class MitSheet
{
    public const string PartyTab = "Party mits", PersonalTab = "Personal mits", DataTab = "MitPlan data";
    private const string DataMark = "MitPlan data 1";
    private const int HeaderRow = 3, FirstJob = 5;
    private static readonly string[] Header = ["Phase", "Time", "Last hit", "Mechanic"];
    private static readonly (string Slot, string Tag)[] Tags =
        [("MT", "MT"), ("OT", "OT"), ("M1", "D1"), ("M2", "D2"), ("R1", "D3"), ("R2", "D4"), ("FR", "extra ranged"), ("FC", "extra caster")];

    private readonly SkillBook book;
    private readonly PlanData plan;

    /// <summary>What each job presses at each mechanic.</summary>
    public Dictionary<(SheetLine Line, string Job), List<SheetPress>> Cells { get; } = [];

    public MitSheet(PlanData plan, SkillBook book)
    {
        (this.plan, this.book) = (plan, book);
        foreach (var job in Jobs.All)
            Collect(job);
    }

    // ------------------------------------------------------------------------------------------------ plan -> sheet

    /// <summary>Works out what every seat this job can have would press, and writes down only what differs between seats.</summary>
    private void Collect(string job)
    {
        // Without columns of their own, the extra ranged and caster read their job's column like anybody else.
        var slots = Jobs.Slots(job).Where(x => x is not ("FR" or "FC") || plan.HasSlot(x)).ToArray();
        string[] others = Jobs.IsTank(job) ? [.. Jobs.Tanks.Where(x => x != job)] : [""];
        var found = new List<(Entry Entry, string Skill, HashSet<(string, string)> Seats)>();
        foreach (var slot in slots)
            foreach (var co in others)
                foreach (var e in Schedule.EntriesFor(plan, book, new Player(job, slot, co)))
                    foreach (var skill in book.Resolve(e.Skill, job, plan.Level))
                    {
                        var at = found.FindIndex(x => x.Entry.Id == e.Id && x.Skill == skill.Key && x.Entry.T == e.T);
                        if (at < 0)
                            found.Add((e, skill.Key, [(slot, co)]));
                        else
                            found[at].Seats.Add((slot, co));
                    }
        var earlier = new List<(string Skill, string Src, string[] Slots)>();
        foreach (var (e, skill, seats) in found.OrderBy(x => x.Entry.T))
        {
            var line = Line(e.T, e.End, e.Mech);
            // Seats that share the same co-tanks can be written as one: "(MT, with PLD)".
            foreach (var part in slots.Select(s => (Slot: s, Co: others.Where(c => seats.Contains((s, c))).ToArray())).Where(x => x.Co.Length > 0).GroupBy(x => string.Join("/", x.Co)))
            {
                string[] where = [.. part.Select(x => x.Slot)];
                var same = book.Find(skill)!.Consume && e.Src.Length > 0 && earlier.FindLast(x => x.Skill == skill && x.Slots.Intersect(where).Any()).Src == e.Src;
                earlier.Add((skill, e.Src, where));
                Put(line, job, new SheetPress(skill)
                {
                    Slots = where.Length == slots.Length ? [] : where, Co = part.First().Co.Length == others.Length ? [] : part.First().Co,
                    Note = Regex.Replace(e.Note, @"\s+", " ").Trim(), Carry = e.Carry, Maybe = e.Maybe, Same = same,
                });
            }
        }
    }

    private static SheetLine Line(double t, double end, string mech) => new(Math.Round(t, 1), Math.Max(Math.Round(t, 1), Math.Round(end, 1)), Regex.Replace(mech, @"\s+", " ").Trim());

    private void Put(SheetLine line, string job, SheetPress press)
    {
        if (!Cells.TryGetValue((line, job), out var cell))
            Cells[(line, job)] = cell = [];
        // "Reprisal (MT)" and "Reprisal (OT)" are simply "Reprisal".
        var at = cell.FindIndex(x => x.Equals(press with { Slots = x.Slots }));
        if (at < 0)
        {
            cell.Add(press);
            return;
        }
        if (cell[at].Slots.Length == 0 || press.Slots.Length == 0)
        {
            cell[at] = press with { Slots = [] };
            return;
        }
        string[] seats = [.. Jobs.Slots(job).Where(x => cell[at].Slots.Contains(x) || press.Slots.Contains(x))];
        cell[at] = press with { Slots = seats.Length == Jobs.Slots(job).Count(x => x is not ("FR" or "FC") || plan.HasSlot(x)) ? [] : seats };
    }

    /// <summary>Every row in order: what has mitigation, and the rest of the timeline.</summary>
    public List<SheetLine> Lines()
    {
        var used = Cells.Where(x => x.Value.Count > 0).Select(x => x.Key.Line).ToHashSet();
        var times = used.Select(x => x.T).ToHashSet();
        return [.. used.Concat(plan.Timeline.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable).Select(x => Line(x.T, x.T + x.Dur, x.Name)).Where(x => !times.Contains(x.T)))
            .Distinct().OrderBy(x => x.T).ThenBy(x => x.End).ThenBy(x => x.Mech, StringComparer.Ordinal)];
    }

    public IEnumerable<SheetPress> Cell(SheetLine line, string job, bool personal) =>
        Cells.TryGetValue((line, job), out var cell) ? cell.Where(x => IsPersonal(x) == personal) : [];

    public bool IsPersonal(SheetPress press) => book.Find(press.Skill)?.Personal == true;

    /// <summary>Replaces one cell of one tab.</summary>
    public void Set(SheetLine line, string job, bool personal, IEnumerable<SheetPress> presses)
    {
        var other = Cells.GetValueOrDefault((line, job), []).Where(x => IsPersonal(x) != personal).ToList();
        Cells[(line, job)] = [.. other, .. presses];
    }

    /// <summary>Changes a mechanic, on the timeline and for all jobs. No <paramref name="from"/> adds one, no <paramref name="to"/> deletes it.</summary>
    public void Move(SheetLine? from, SheetLine? to)
    {
        var rows = from is { } a ? plan.Timeline.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable && Math.Round(x.T, 1) == a.T).ToList() : [];
        // Two mechanics can share a moment; the name tells which one is meant.
        if (rows.Any(x => x.Name == from!.Value.Mech))
            rows.RemoveAll(x => x.Name != from!.Value.Mech);
        if (from is { } old)
            foreach (var (key, cell) in Cells.Where(x => x.Key.Line == old).ToList())
            {
                Cells.Remove(key);
                if (to is { } line)
                    foreach (var press in cell)
                        Put(line, key.Job, press);
            }
        if (to is not { } now)
            plan.Timeline.RemoveAll(rows.Contains);
        else if (rows.Count == 0)
            plan.Timeline.Add(new TimelineRow { T = now.T, Name = now.Mech, Dur = Math.Round(now.End - now.T, 1) });
        else
            (rows[0].T, rows[0].Name, rows[0].Dur) = (now.T, now.Mech, Math.Round(now.End - now.T, 1));
    }

    /// <summary>The skills a job can put into a tab.</summary>
    public static List<Skill> Choices(SkillBook book, string job, int level, bool personal) =>
        [.. book.All.Where(x => x.Generic.Count == 0 && x.Personal == personal).SelectMany(x => book.Resolve(x.Key, job, level))];

    /// <summary>Jobs with a button for this tab, or with something in it.</summary>
    public string[] Columns(bool personal) =>
        [.. Jobs.All.Where(j => Choices(book, j, plan.Level, personal).Any(x => !x.Def.Text) || Cells.Any(x => x.Key.Job == j && x.Value.Any(p => IsPersonal(p) == personal)))];

    // ------------------------------------------------------------------------------------------------ sheet -> plan

    /// <summary>The mitigation of the sheet as plan entries. Jobs with the same press share one.</summary>
    public List<Entry> Entries()
    {
        var made = new List<(SheetLine Line, SheetPress Press, string Src, List<string> Jobs)>();
        var last = new Dictionary<(string Job, string Skill), List<(string Src, string[] Slots)>>();
        foreach (var ((line, job), cell) in Cells.OrderBy(x => x.Key.Line.T).ThenBy(x => Array.IndexOf(Jobs.All, x.Key.Job)))
            foreach (var p in cell)
            {
                var before = last.TryGetValue((job, p.Skill), out var list) ? list : last[(job, p.Skill)] = [];
                var own = string.Create(CultureInfo.InvariantCulture, $"{(IsPersonal(p) ? PersonalTab : PartyTab)} {line.T} {p.Skill} {string.Join("/", p.Slots)}").Trim();
                var src = p.Same ? before.FindLast(x => x.Slots.Length == 0 || p.Slots.Length == 0 || x.Slots.Intersect(p.Slots).Any()).Src ?? own : own;
                before.Add((src, p.Slots));
                var twin = made.FindIndex(x => x.Line == line && x.Press.Equals(p) && x.Src == src && !x.Jobs.Contains(job) && Jobs.Group(x.Jobs[0]) == Jobs.Group(job));
                if (twin >= 0)
                    made[twin].Jobs.Add(job);
                else
                    made.Add((line, p, src, [job]));
            }
        return
        [
            .. made.Select(x => new Entry
            {
                Id = "g" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{x.Line.T}|{x.Line.End}|{x.Line.Mech}|{Write(x.Press, x.Jobs[0])}|{x.Jobs[0]}"))))[..16].ToLowerInvariant(),
                T = x.Line.T, End = x.Line.End, Mech = x.Line.Mech, Phase = plan.PhaseAt(x.Line.T), Skill = x.Press.Skill, Note = x.Press.Note, Carry = x.Press.Carry, Maybe = x.Press.Maybe, Src = x.Src,
                Who = new Audience { Jobs = [.. x.Jobs], Slots = x.Press.Slots, Co = x.Press.Co },
            }).DistinctBy(x => x.Id),
        ];
    }

    // ------------------------------------------------------------------------------------------------ cell text

    /// <summary>"Shake It Off (OT, with PLD): after the stack"</summary>
    public string Write(SheetPress p, string job)
    {
        var def = book.Find(p.Skill)!;
        var name = def.Key is "text" ? "Text" : book.Resolve(p.Skill, job, plan.Level).FirstOrDefault()?.Name ?? def.Name;
        var tags = new List<string>();
        if (def.Buddy && book.All.Any(x => !x.Buddy && x.Name == def.Name))
            tags.Add("on co-tank");
        tags.AddRange(p.Slots.Select(x => Tags.First(t => t.Slot == x).Tag));
        if (p.Co.Length > 0)
            tags.Add("with " + string.Join("/", p.Co));
        if (p.Carry)
            tags.Add("active");
        if (p.Same)
            tags.Add("same press");
        if (p.Maybe)
            tags.Add("if picked");
        return name + (tags.Count > 0 ? $" ({string.Join(", ", tags)})" : "") + (p.Note.Length > 0 ? $": {p.Note}" : "");
    }

    private readonly Dictionary<(string Job, bool Personal), SheetCells> readers = [];

    /// <summary>Reads a cell, one skill a line. What makes no sense or this job does not have ends up in <paramref name="unknown"/>.</summary>
    /// <param name="slot">The tank slot the column is for, so that "TBN on OT" can be told from "TBN".</param>
    public List<SheetPress> Parse(string text, string job, List<string> unknown, bool personal = false, string slot = "")
    {
        var found = new List<SheetPress>();
        var mine = book.All.Where(x => x.Generic.Count == 0).SelectMany(d => book.Resolve(d.Key, job, plan.Level).Take(1).SelectMany(s => d.Name.Split(" / ").Append(d.Name).Append(s.Name).Append(d.Key == "text" ? "Text" : d.Name)
            .Select(n => (Name: n, Def: d)))).Distinct().OrderByDescending(x => x.Name.Length).ThenBy(x => x.Def.Buddy).ToList();
        foreach (var raw in text.Split('\n'))
        {
            // Links to videos are no skills.
            var line = Regex.Replace(raw, @"https?://\S+", "").Trim().TrimStart('-', '•', '*').Trim();
            if (line.Length == 0)
                continue;
            var (name, def) = mine.FirstOrDefault(x => line.StartsWith(x.Name, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(line[x.Name.Length..], @"^\s*($|\(|:)"));
            if (def is null)
            {
                Nickname(line);
                continue;
            }
            var rest = line[name.Length..].Trim();
            var press = new SheetPress(def.Key);
            if (Regex.Match(rest, @"^\(([^()]*)\)\s*") is { Success: true } tags)
            {
                var notes = new List<string>();
                foreach (var tag in tags.Groups[1].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
                    press = Buddy(press, tag) ?? Tagged(press, tag, job) ?? Add(press, tag);
                rest = rest[tags.Length..];
                press = press with { Note = string.Join(", ", notes) };

                SheetPress Add(SheetPress p, string note)
                {
                    notes.Add(note);
                    return p;
                }
            }
            rest = rest.TrimStart(':', ' ').Trim();
            press = press with { Note = string.Join("; ", new[] { press.Note, rest }.Where(x => x.Length > 0)) };
            if (!found.Contains(press))
                found.Add(press);
        }
        return found;

        // "Rep + Shake", "Invul", "Big CD": the way people write in any other sheet.
        void Nickname(string line)
        {
            if (!readers.TryGetValue((job, personal), out var cells))
                readers[(job, personal)] = cells = new SheetCells(book, job, !personal);
            var note = "";
            var (skills, loose) = cells.Parse(line);
            // What follows a colon is a note, and may have commas or skills in it.
            if (Regex.Match(line, @"^((?:[^:()]|\([^()]*\))+):\s*(.+)$") is { Success: true } cut && !Regex.IsMatch(cut.Groups[1].Value, @"^buddy mit(igation)?$", RegexOptions.IgnoreCase) &&
                cells.Parse(cut.Groups[1].Value) is { Skills.Count: > 0, Loose.Count: 0 } first)
                ((skills, loose), note) = (first, cut.Groups[2].Value.Trim());
            unknown.AddRange(loose.Where(x => x.Trim().Length > 0));
            if (skills.Count == 0 && loose.Count == 0)
                unknown.Add(line);
            foreach (var x in skills.Where(x => x.Jobs.Length == 0 || x.Jobs.Contains(job)))
            {
                var mine = book.Resolve(x.Skill, job, plan.Level).ToList();
                if (mine.Count == 0)
                    unknown.Add(book.Find(x.Skill)!.Name);
                foreach (var skill in mine)
                {
                    var press = new SheetPress(skill.Key) { Carry = x.Carry };
                    var tags = Regex.Match(x.Note, @"^\(([^()]*)\)\s*");
                    var notes = new List<string>();
                    foreach (var tag in (tags.Success ? tags.Groups[1].Value : x.Note).Split(',').Select(t => t.Trim()).Where(t => t.Length > 0))
                    {
                        if ((Buddy(press, tag) ?? Tagged(press, tag, job)) is { } known)
                            press = known;
                        else
                            notes.Add(tag);
                    }
                    press = press with { Note = string.Join("; ", new[] { string.Join(", ", notes), tags.Success ? x.Note[tags.Length..].TrimStart(':', ' ') : "", note }.Where(t => t.Length > 0)) };
                    if (!found.Contains(press))
                        found.Add(press);
                }
            }
        }

        // "TBN on OT" in the MT column, "HoC (co-tank)"
        SheetPress? Buddy(SheetPress p, string tag)
        {
            if (!Jobs.IsTank(job) || Regex.Match(tag, @"^(?:(?:on|to|for|->|→)\s*)?(?:the )?(co-?tank|other tank|buddy|partner|mt|ot)$", RegexOptions.IgnoreCase) is not { Success: true } to)
                return null;
            var whom = to.Groups[1].Value.ToUpperInvariant();
            if (whom == slot)
                return p;
            // In a job's own column "(OT)" is the seat of whoever presses it.
            if (whom is "MT" or "OT" && slot.Length == 0)
                return null;
            return book.Find(p.Skill)!.Buddy ? p : SheetCells.ForBuddy(p.Skill) is { } other && book.Resolve(other, job, plan.Level).Any() ? p with { Skill = other } : null;
        }
    }

    private SheetPress? Tagged(SheetPress p, string tag, string job)
    {
        if (Tags.FirstOrDefault(x => x.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase) || x.Slot.Equals(tag, StringComparison.OrdinalIgnoreCase)) is { Slot: not null } slot && Jobs.Slots(job).Contains(slot.Slot))
            return p with { Slots = [.. Jobs.Slots(job).Where(x => x == slot.Slot || p.Slots.Contains(x))] };
        if (Regex.Match(tag, @"^with ([a-z/ ]+)$", RegexOptions.IgnoreCase) is { Success: true } co)
        {
            var with = co.Groups[1].Value.ToUpperInvariant().Split(['/', ' '], StringSplitOptions.RemoveEmptyEntries);
            return with.All(Jobs.IsTank) ? p with { Co = [.. Jobs.Tanks.Where(with.Contains)] } : null;
        }
        return tag.ToLowerInvariant() switch
        {
            "active" => p with { Carry = true },
            "same press" => p with { Same = true },
            "if picked" => p with { Maybe = true },
            "on co-tank" => p.Skill.EndsWith("_b", StringComparison.Ordinal) ? p : book.Find(p.Skill + "_b") is { } b ? p with { Skill = b.Key } : null,
            _ => null,
        };
    }

    // ------------------------------------------------------------------------------------------------ file

    public byte[] ToFile()
    {
        var lines = Lines();
        return WorkbookWriter.Write([Tab(false), Tab(true), Data()]);

        WriteTab Tab(bool personal)
        {
            var jobs = Columns(personal);
            var tab = new WriteTab(personal ? PersonalTab : PartyTab) { FrozenRows = HeaderRow, FrozenColumns = Header.Length, Widths = [90, 60, 60, 220, .. jobs.Select(_ => 170)] };
            tab.Add(1, 1, plan.Name, CellLook.Title);
            tab.Add(2, 1, $"Duty ID {plan.Cfc}. Times count from the start of the phase. Write one skill per line, such as: Reprisal   or   Reprisal (MT): a note", CellLook.Hint);
            for (var i = 0; i < Header.Length; i++)
                tab.Add(HeaderRow, i + 1, Header[i], CellLook.Header);
            for (var i = 0; i < jobs.Length; i++)
                tab.Add(HeaderRow, FirstJob + i, jobs[i], Jobs.Group(jobs[i]) switch { "TANK" => CellLook.Tank, "HEALER" => CellLook.Healer, _ => CellLook.Dps });
            var row = HeaderRow + 1;
            for (var p = 0; p < plan.Phases.Count; p++)
            {
                var start = plan.Phases[p].Start;
                tab.Add(row, 1, plan.Phases[p].Name.Trim() is { Length: > 0 } name ? name : $"P{p + 1}", CellLook.Phase);
                tab.Add(row, 2, Clock(start), CellLook.Phase);
                for (var c = 3; c < FirstJob + jobs.Length; c++)
                    tab.Add(row, c, c == 4 ? "start of the phase, from the pull" : "", CellLook.Phase);
                row++;
                foreach (var line in lines.Where(x => plan.PhaseAt(x.T) == p))
                {
                    tab.Add(row, 2, Clock(line.T - start), CellLook.Text);
                    if (line.End > line.T)
                        tab.Add(row, 3, Clock(line.End - start), CellLook.Text);
                    tab.Add(row, 4, line.Mech, CellLook.Text);
                    for (var i = 0; i < jobs.Length; i++)
                        tab.Add(row, FirstJob + i, string.Join("\n", Cell(line, jobs[i], personal).Select(x => Write(x, jobs[i]))), CellLook.Text);
                    row++;
                }
            }
            return tab;
        }

        // What keeps the clock right is no business of the person filling in the sheet, but has to survive the trip.
        WriteTab Data()
        {
            var tab = new WriteTab(DataTab) { Hidden = true };
            tab.Add(1, 1, DataMark, CellLook.Text);
            tab.Add(2, 1, JsonSerializer.Serialize(new PlanData { Name = plan.Name, Cfc = plan.Cfc, Territory = plan.Territory, Level = plan.Level, Phases = plan.Phases, Branches = plan.Branches }, PlanData.Json), CellLook.Text);
            for (var i = 0; i < plan.Timeline.Count; i++)
                tab.Add(3 + i, 1, JsonSerializer.Serialize(plan.Timeline[i], PlanData.Json), CellLook.Text);
            return tab;
        }
    }

    /// <summary>The file is one of MitPlan's own sheets.</summary>
    public static bool IsOwn(Workbook file) => file.Tabs.Any(x => x.Name == PartyTab && HeaderAt(x) > 0);

    private static int HeaderAt(Tab tab) =>
        Enumerable.Range(1, 12).FirstOrDefault(r => Header.Select((h, i) => tab.Text(r, i + 1).Equals(h, StringComparison.OrdinalIgnoreCase)).All(x => x));

    /// <summary>Reads one of MitPlan's own sheets back.</summary>
    /// <param name="problems">Cells that could not be understood, in words for the player.</param>
    /// <param name="level">The level of the fight, unless the sheet itself says.</param>
    public static PlanData Read(Workbook file, SkillBook book, List<string> problems, int level = 100)
    {
        var plan = new PlanData { Level = level };
        if (file.Tabs.FirstOrDefault(x => x.Name == DataTab) is { } data && data.Text(1, 1) == DataMark)
            try
            {
                plan = JsonSerializer.Deserialize<PlanData>(data.Text(2, 1), PlanData.Json) ?? plan;
                for (var row = 3; data.Text(row, 1) is { Length: > 0 } text; row++)
                    if (JsonSerializer.Deserialize<TimelineRow>(text, PlanData.Json) is { } x)
                    {
                        x.Matches(0); // throws on ids that are not hexadecimal
                        plan.Timeline.Add(x);
                    }
            }
            catch (Exception e) when (e is JsonException or FormatException or ArgumentException or OverflowException)
            {
                problems.Add("The hidden timeline tab is damaged, so what keeps the clock right in the fight is missing.");
                plan.Timeline.Clear();
            }
        if (plan.Name.Length == 0)
            plan.Name = file.Tabs.First(x => x.Name == PartyTab).Text(1, 1);
        var rows = new List<(SheetLine Line, string Job, string Text, string Where, bool Personal)>();
        var lines = new HashSet<SheetLine>();
        var phases = new List<Phase>();
        foreach (var tab in file.Tabs.Where(x => x.Name is PartyTab or PersonalTab).OrderBy(x => x.Name != PartyTab))
        {
            var header = HeaderAt(tab);
            if (header == 0)
            {
                problems.Add($"{tab.Name}: the row with Phase, Time, Last hit and Mechanic is missing.");
                continue;
            }
            var jobs = tab.Cells.Where(x => x.Key.Row == header && x.Key.Column >= FirstJob && Column(x.Value.Text).Jobs.Length > 0).ToDictionary(x => x.Key.Column, x => Role(x.Value.Text));
            double start = 0;
            foreach (var row in tab.Cells.Keys.Select(x => x.Row).Where(x => x > header).Distinct().Order())
            {
                var where = $"{tab.Name} row {row}";
                var given = Time(tab, row, 2);
                if (tab.Text(row, 1) is { Length: > 0 } phase)
                {
                    if (given is null)
                    {
                        problems.Add($"{where}: the phase \"{phase}\" needs a start time.");
                        continue;
                    }
                    start = given.Value;
                    if (tab.Name == PartyTab && phases.All(x => x.Start != start))
                        phases.Add(plan.Phases.FirstOrDefault(x => x.Name == phase && Math.Abs(x.Start - start) < 0.06) ?? new Phase { Name = phase, Start = start });
                    continue;
                }
                var mech = tab.Text(row, 4);
                var filled = jobs.Where(x => tab.Text(row, x.Key).Length > 0).ToList();
                if (given is null)
                {
                    if (mech.Length > 0 || filled.Count > 0)
                        problems.Add($"{where}: \"{mech}\" has no time such as 1:22, so it was left out.");
                    continue;
                }
                var line = Line(start + given.Value, start + (Time(tab, row, 3) ?? given.Value), mech);
                lines.Add(line);
                rows.AddRange(filled.Select(x => (line, x.Value, tab.Text(row, x.Key), $"{tab.Name} {Tab.Address(row, x.Key)}", tab.Name == PersonalTab)));
            }
        }
        if (phases.Count > 0)
            plan.Phases = phases;
        PlanEditing.Tidy(plan);
        // Mechanics that were added to or deleted from the sheet. Rows that correct the clock stay.
        var times = lines.Select(x => x.T).ToHashSet();
        plan.Timeline.RemoveAll(x => !x.Hidden && !x.Targetable && !x.Untargetable && x.Type == SyncType.None && x.Jump is null && !times.Contains(Math.Round(x.T, 1)));
        var known = plan.Timeline.Where(x => !x.Hidden).Select(x => Math.Round(x.T, 1)).ToHashSet();
        plan.Timeline.AddRange(lines.Where(x => x.Mech.Length > 0 && !known.Contains(x.T)).DistinctBy(x => x.T).Select(x => new TimelineRow { T = x.T, Name = x.Mech, Dur = Math.Round(x.End - x.T, 1) }));

        var sheet = new MitSheet(plan, book);
        foreach (var (line, job, text, where, personal) in rows)
        {
            var (who, slot) = Column(job);
            var said = new List<Dictionary<string, List<SheetPress>>>();
            foreach (var one in text.Split('\n').Where(x => x.Trim().Length > 0))
            {
                // "Reprisal (WAR)" under a role is only for that job.
                var (only, words) = who.Length > 1 ? OnlyJobs(one, who) : (who, one);
                List<string>? unknown = null;
                said.Add([]);
                foreach (var x in only)
                {
                    var missing = new List<string>();
                    said[^1][x] = sheet.Parse(words, x, missing, personal, slot is "MT" or "OT" ? slot : "");
                    // It only is a problem if nobody in this column knows it.
                    unknown = unknown is null ? missing : [.. unknown.Intersect(missing)];
                }
                problems.AddRange((unknown ?? [one.Trim()]).Distinct().Select(x => $"{where}: {job} has no \"{x}\"."));
            }
            // "Adlo" and "Deployment Tactics" in lines of their own are one shield on everybody too.
            if (Regex.IsMatch(text, @"\bdeploy", RegexOptions.IgnoreCase) && !text.Contains("spread", StringComparison.OrdinalIgnoreCase) && said.Any(x => x.GetValueOrDefault("SCH", []).Any(p => p.Skill == "spreadlo")))
                foreach (var x in said)
                    x.GetValueOrDefault("SCH", []).RemoveAll(p => p.Skill == "adlo");
            Translate(said, who, plan.Level, book);
            foreach (var (x, press) in said.SelectMany(x => x).SelectMany(x => x.Value.Select(p => (x.Key, p))))
                sheet.Put(line, x, slot.Length > 0 ? press with { Slots = [slot] } : press);
        }
        plan.Entries = sheet.Entries();
        PlanEditing.Tidy(plan);
        return plan;
    }

    /// <summary>The column without the jobs listed under it: "MT (PLD, WAR)" is "MT".</summary>
    private static string Role(string header) => Regex.Replace(Regex.Replace(header, @"\([^()]*\)", " "), @"\s+", " ").Trim();

    /// <summary>Whom a column is for: one job, or everybody who can have a role, whatever jobs are listed under it. No jobs if it is something else.</summary>
    private static (string[] Jobs, string Slot) Column(string header) => Role(header).ToUpperInvariant() switch
    {
        "MT" => (Jobs.Tanks, "MT"),
        "OT" => (Jobs.Tanks, "OT"),
        "REGEN HEALER" or "H1" => (["WHM", "AST"], ""),
        "SHIELD HEALER" or "H2" => (["SCH", "SGE"], ""),
        "M1" or "D1" => (Jobs.Melee, "M1"),
        "M2" or "D2" => (Jobs.Melee, "M2"),
        "PHYSICAL RANGED" or "PHYS RANGED" or "D3" => (Jobs.Ranged, ""),
        "CASTER" or "D4" => (Jobs.Casters, ""),
        var x => (Jobs.All.Contains(x) ? [x] : [], ""),
    };

    /// <summary>
    /// "Divine Veil" under a role is Shake It Off for a warrior: jobs without the skill get their own one of the same group.
    /// Unless the cell also names what they should press, as in "Divine Veil / Shake It Off".
    /// </summary>
    /// <param name="said">What each job read, line by line. Only has the jobs the line is for.</param>
    private static void Translate(List<Dictionary<string, List<SheetPress>>> said, string[] who, int level, SkillBook book)
    {
        var added = new List<(List<SheetPress> To, SheetPress Press)>();
        foreach (var job in who)
        {
            List<string> Named(string x) => [.. said.SelectMany(line => line.GetValueOrDefault(x, [])).Select(p => p.Skill)];
            var own = Named(job);
            // Healers' kits differ more. If one has something that nothing in the cell matches, as in "Soil + Dissipation / Kera + Holos", both were written out.
            if (Jobs.Group(job) == "HEALER" && who.Where(x => x != job).Any(o => Named(o) is { Count: > 0 } theirs && own.Any(p => !book.Find(p)!.UsableBy(o) && !theirs.Any(q => book.AreEquivalent(p, job, q, o)))))
                continue;
            // Several skills can stand for the same one of this job. The first is enough.
            var from = new Dictionary<string, string>();
            foreach (var line in said.Where(x => x.ContainsKey(job)))
                foreach (var other in who.Where(x => x != job && line.ContainsKey(x)))
                    foreach (var press in line[other].Where(p => !own.Any(o => o == p.Skill || book.AreEquivalent(o, job, p.Skill, other))))
                        foreach (var mine in book.Equivalents(press.Skill, other, job).Where(x => book.Resolve(x, job, level).Any()))
                            if (from.TryAdd(mine, $"{other} {press.Skill}") || from[mine] == $"{other} {press.Skill}")
                                added.Add((line[job], press with { Skill = mine }));
        }
        foreach (var (to, press) in added)
            if (!to.Contains(press))
                to.Add(press);
    }

    /// <summary>Takes a job out of the brackets: "Reprisal (WAR, active)" is "Reprisal (active)" for WAR.</summary>
    private static (string[] Jobs, string Text) OnlyJobs(string text, string[] all)
    {
        // Some names have brackets of their own: "Spreadlo (Deployment)".
        foreach (Match tags in Regex.Matches(text, @"\(([^()]*)\)"))
        {
            var parts = tags.Groups[1].Value.Split(',').Select(x => x.Trim()).ToList();
            var named = parts.Where(x => x.Split('/').All(j => Jobs.All.Contains(j.Trim().ToUpperInvariant()))).ToList();
            if (named.Count == 0)
                continue;
            var jobs = named.SelectMany(x => x.Split('/')).Select(x => x.Trim().ToUpperInvariant()).ToHashSet();
            var rest = string.Join(", ", parts.Except(named));
            return ([.. all.Where(jobs.Contains)], text.Remove(tags.Index, tags.Length).Insert(tags.Index, rest.Length > 0 ? $"({rest})" : ""));
        }
        return (all, text);
    }

    private static double? Time(Tab tab, int row, int column)
    {
        if (!tab.Cells.TryGetValue((row, column), out var cell))
            return null;
        if (cell.Number is { } day)
        {
            // Google turns a typed 1:22 into an hour and 22 minutes.
            var seconds = Math.Round(day * 86400, 1);
            return seconds < 0 ? null : seconds % 60 == 0 ? seconds / 60 : seconds;
        }
        var m = Regex.Match(cell.Text.Trim().Replace(',', '.'), @"^(\d{1,3}):([0-5]?\d(?:\.\d+)?)$");
        return m.Success ? Math.Round(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), 1) : null;
    }

    internal static string Clock(double seconds)
    {
        var tenths = (long)Math.Round(Math.Max(0, seconds) * 10);
        return string.Create(CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths / 10 % 60:00}{(tenths % 10 == 0 ? "" : "." + tenths % 10)}");
    }
}
