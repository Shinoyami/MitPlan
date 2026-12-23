using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>One table of a mitigation sheet: who the columns are for and which mechanic each row is about.</summary>
public sealed class SheetTable
{
    public required Tab Tab { get; init; }
    /// <summary>The heading above the table, such as "P2: Thordan".</summary>
    public string Title { get; init; } = "";
    public List<SheetColumn> Columns { get; } = [];
    public List<SheetRow> Rows { get; } = [];
    /// <summary>Phase of the plan this table is about. -1: anywhere in the fight.</summary>
    public int Phase { get; set; } = -1;
    public bool Use { get; set; } = true;
    /// <summary>"tank", "duo" or "" as in <see cref="Entry.Set"/>.</summary>
    public string Set { get; init; } = "";
    public string Name => Title.Length > 0 && !Title.Equals(Tab.Name, StringComparison.OrdinalIgnoreCase) ? $"{Tab.Name}: {Title}" : Tab.Name;
}

public sealed class SheetColumn
{
    public required int Column { get; init; }
    public string Header { get; init; } = "";
    public string Who { get; set; } = "";
    public string[] Co { get; init; } = [];
    public bool Generic { get; init; }
}

public sealed class SheetRow
{
    public required int First { get; init; }
    public required int Last { get; init; }
    public string Label { get; init; } = "";
    /// <summary>Times the sheet itself gives, in seconds.</summary>
    public (double From, double To)? Given { get; init; }
    /// <summary>When it happens on the plan's timeline. Empty until something matches or the player fills it in.</summary>
    public double? T { get; set; }
    public double End { get; set; }
    /// <summary>The time is a guess: only the order or the sheet's own time spoke for it.</summary>
    public bool Unsure { get; set; }
}

/// <summary>Finds the tables in a mitigation sheet, puts their rows on a fight's timeline and turns them into plan entries.</summary>
public static class SheetImport
{
    /// <summary>What a column can be for: name, slots or jobs.</summary>
    public static readonly (string Id, string Name)[] Audiences =
    [
        ("", "Ignore"), ("MT", "MT"), ("OT", "OT"), ("MT+OT", "Both tanks"), ("WHM+AST", "Pure healer"), ("SCH+SGE", "Shield healer"),
        ("WHM", "White Mage"), ("AST", "Astrologian"), ("SCH", "Scholar"), ("SGE", "Sage"), ("M1", "D1 (melee 1)"), ("M2", "D2 (melee 2)"), ("M1+M2", "Both melee"),
        ("R1", "D3 (phys ranged)"), ("R2", "D4 (caster)"), ("FR", "Extra phys ranged"), ("FC", "Extra caster (fake melee)"), ("Any", "Anyone who has it"),
        ("WAR", "Warrior"), ("PLD", "Paladin"), ("DRK", "Dark Knight"), ("GNB", "Gunbreaker"),
    ];

    private static readonly (string Pattern, string Who)[] Headers =
    [
        (@"(tank ?1\b.*|mt|main ?tank|mt \(.*|t1)", "MT"), (@"(tank ?2\b.*|ot|off ?tank|ot \(.*|t2|st)", "OT"), (@"tanks?", "MT+OT"),
        (@"(white ?mage|whm)", "WHM"), (@"(astro(logian)?|ast)", "AST"), (@"(scholar|sch)", "SCH"), (@"(sage|sge)", "SGE"),
        (@"(pure|regen|pure ?healer|regen ?healer|h1|healer ?1)", "WHM+AST"), (@"(shield|shield ?healer|barrier|barrier ?healer|h2|healer ?2)", "SCH+SGE"),
        (@"(double|2nd|extra) ?(phys(ical)? ?|p)range(d)?", "FR"), (@"((double|2nd|extra) ?caster|fake ?melee( caster)?)", "FC"),
        (@"(melee ?1|m1|d1|dps ?1)", "M1"), (@"(melee ?2|m2|d2|dps ?2)", "M2"), (@"melees?", "M1+M2"),
        (@"(phys(ical)? ?ranged?|p-?ranged?|r1|d3|dps ?3|ranged( ?1)?)", "R1"), (@"(caster|magic(al)? ?ranged?|r2|d4|dps ?4|ranged ?2)", "R2"),
        (@"(extras?|others?)", "Any"), (@"(warrior|war)", "WAR"), (@"(paladin|pld)", "PLD"), (@"(dark ?knight|drk)", "DRK"), (@"(gunbreaker|gnb)", "GNB"),
    ];

    /// <summary>Scholar skills and the closest Sage ones, for sheets with one shield healer column.</summary>
    private static readonly Dictionary<string, string> Sage = new()
    {
        ["soil"] = "kerachole", ["spreadlo"] = "zoeshield", ["succor"] = "eukprog", ["expedient"] = "holos", ["seraph"] = "panhaima", ["consolation"] = "panhaima",
        ["seraphism"] = "philosophia", ["whisperingdawn"] = "physis", ["indom"] = "ixochole",
    };

    public static string WhoIs(string header)
    {
        var text = Clean(header.Split('(')[0].Length > 1 && !header.TrimStart().StartsWith('(') ? Regex.Replace(header, @"\n\(.*", "", RegexOptions.Singleline) : header).ToLowerInvariant();
        return Headers.FirstOrDefault(x => Regex.IsMatch(text, "^" + x.Pattern + "$")).Who ?? "";
    }

    public static List<SheetTable> Tables(Tab tab)
    {
        var headers = tab.Cells.GroupBy(x => x.Key.Row).OrderBy(x => x.Key)
            .Select(r => (Row: r.Key, Roles: r.OrderBy(x => x.Key.Column).Select(c => (c.Key.Column, c.Value.Text, Who: WhoIs(c.Value.Text))).Where(x => x.Who.Length > 0).ToList()))
            .Where(x => x.Roles.Count >= 2).ToList();
        var lastRow = tab.Cells.Count == 0 ? 0 : tab.Cells.Keys.Max(x => x.Row);
        var tables = new List<SheetTable>();
        for (var h = 0; h < headers.Count; h++)
        {
            var (row, roles) = headers[h];
            var end = h + 1 < headers.Count ? headers[h + 1].Row - 1 : lastRow;
            // A role that comes up a second time starts another table beside the first.
            var groups = new List<List<(int Column, string Text, string Who)>> { new() };
            foreach (var role in roles)
            {
                if (groups[^1].Any(x => x.Who == role.Who))
                    groups.Add([]);
                groups[^1].Add(role);
            }
            // Tank pairs side by side: WAR DRK, WAR GNB, PLD DRK...
            groups = [.. groups.SelectMany(g => g.Count > 2 && g.All(x => Jobs.IsTank(x.Who)) ? g.Chunk(2).Select(x => x.ToList()) : [g])];
            var from = 0;
            foreach (var group in groups.Where(x => x.Count >= 2))
            {
                if (Table(tab, row, end, from, group) is { } table)
                    tables.Add(table);
                from = group[^1].Column;
            }
        }
        return tables;
    }

    private static SheetTable? Table(Tab tab, int header, int end, int from, List<(int Column, string Text, string Who)> roles)
    {
        var first = roles[0].Column;
        var left = tab.Cells.Where(x => x.Key.Row > header && x.Key.Row <= end && x.Key.Column > from && x.Key.Column < first && x.Value.Text.Trim().Length > 0)
            .GroupBy(x => x.Key.Column).ToDictionary(x => x.Key, x => x.ToList());
        var times = left.Where(x => x.Value.Count(c => IsTime(c.Value)) * 2 > x.Value.Count).Select(x => x.Key).Order().ToList();
        // The mechanics are in the column with the most text that is not a time.
        var labels = left.Where(x => !times.Contains(x.Key)).OrderByDescending(x => x.Value.Count(c => c.Value.Text.Any(char.IsLetter))).ThenBy(x => x.Key).Select(x => x.Key).ToList();
        if (labels.Count == 0)
            return null;
        var tankPair = roles.Count == 2 && roles.All(x => Jobs.IsTank(x.Who));
        var onlyTanks = roles.All(x => x.Who is "MT" or "OT" or "MT+OT");
        var table = new SheetTable { Tab = tab, Title = TitleAbove(tab, header, from), Set = tankPair ? "duo" : onlyTanks ? "tank" : "" };
        foreach (var r in roles)
            table.Columns.Add(new SheetColumn
            {
                Column = r.Column, Header = Clean(r.Text), Who = r.Who, Co = tankPair ? [roles.First(x => x.Who != r.Who).Who] : [],
                Generic = r.Text.Contains("example", StringComparison.OrdinalIgnoreCase),
            });

        var starts = Enumerable.Range(header + 1, Math.Max(0, end - header)).Where(x => tab.Text(x, labels[0]).Length > 0).ToList();
        for (var i = 0; i < starts.Count; i++)
        {
            var row = starts[i];
            var label = tab.Text(row, labels[0]);
            if (Regex.IsMatch(label, @"^(notes?\b|legend|credits?)", RegexOptions.IgnoreCase))
                continue;
            var last = tab.EndOf(row, labels[0]).Row;
            // "Second line" rows without a label of their own still belong to the mechanic above.
            var limit = Math.Min(i + 1 < starts.Count ? starts[i + 1] - 1 : row + 2, end);
            // A cell across several roles down there is a heading or a remark.
            while (last < limit && last - row < 3 && roles.Any(x => tab.Text(last + 1, x.Column).Length > 0) &&
                   !roles.Any(x => tab.Text(last + 1, x.Column).Length > 0 && roles.Count(y => y.Column >= x.Column && y.Column <= tab.EndOf(last + 1, x.Column).Column) > 1))
                last++;
            if (!tab.Cells.Any(x => Overlaps(tab, x.Key, row, last, roles[0].Column, roles[^1].Column)))
                continue;
            table.Rows.Add(new SheetRow { First = row, Last = last, Label = Regex.Replace(Clean(label), "[⁰¹²³⁴⁵⁶⁷⁸⁹]", "").Trim(), Given = Given(tab, row, times) });
        }
        return table.Rows.Count > 0 ? table : null;
    }

    private static bool Overlaps(Tab tab, (int Row, int Column) cell, int first, int last, int left, int right)
    {
        var (row, column) = tab.EndOf(cell.Row, cell.Column);
        return cell.Row <= last && row >= first && cell.Column <= right && column >= left;
    }

    private static string TitleAbove(Tab tab, int header, int from)
    {
        for (var row = header - 1; row >= 1 && row >= header - 8; row--)
        {
            // A table that is already above us has its own title.
            var cells = tab.Cells.Where(x => x.Key.Row == row && x.Key.Column > from).OrderBy(x => x.Key.Column).Select(x => Clean(x.Value.Text)).ToList();
            if (cells.FirstOrDefault(x => Regex.IsMatch(x, @"^(p(hase)? ?\d|intermission|transition)", RegexOptions.IgnoreCase) && x.Length < 60) is { } title)
                return title;
            if (cells.Count(x => WhoIs(x).Length > 0) >= 2)
                break;
        }
        return "";
    }

    private static bool IsTime(Cell c) => c.Number is >= 0 and < 2 || Regex.IsMatch(c.Text.Trim(), @"^\d{1,2}:\d{2}(:\d{2})?(\.\d+)?\s*([-–~]\s*\d{1,2}:\d{2}(:\d{2})?(\.\d+)?)?$");

    private static (double, double)? Given(Tab tab, int row, List<int> columns)
    {
        foreach (var column in columns)
        {
            if (!tab.Cells.TryGetValue((row, column), out var cell))
                continue;
            // People type 3:41 for minutes and seconds, and the sheet stores hours and minutes.
            if (cell.Number is { } day)
            {
                var seconds = Math.Round(day * 86400);
                return seconds % 60 == 0 ? (seconds / 60, seconds / 60) : (seconds, seconds);
            }
            var parts = Regex.Split(cell.Text.Trim(), @"\s*[-–~]\s*").Select(Seconds).ToArray();
            if (parts.Length is 1 or 2 && parts.All(x => x != null))
                return (parts[0]!.Value, Math.Max(parts[0]!.Value, parts[^1]!.Value));
        }
        return null;
    }

    private static double? Seconds(string text)
    {
        var parts = text.Split(':');
        if (parts.Length is < 2 or > 3 || !parts.All(x => double.TryParse(x, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)))
            return null;
        var n = parts.Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return n.Length == 2 ? n[0] * 60 + n[1] : n[2] == 0 ? n[0] * 60 + n[1] : n[0] * 3600 + n[1] * 60 + n[2];
    }

    private static string Clean(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    // ------------------------------------------------------------------------------------------------ times

    /// <summary>The phase a table names: "P2: ..." or the boss's name.</summary>
    public static int GuessPhase(SheetTable table, PlanData plan)
    {
        foreach (var text in new[] { table.Title, table.Tab.Name })
        {
            // The boss's name says more than the number: sheets and timelines do not always count alike.
            var best = plan.Phases.Select((x, i) => (i, Score: Likeness(BossWords(text), BossWords(x.Name)))).OrderByDescending(x => x.Score).First();
            if (best.Score >= 0.7)
                return best.i;
            if (Regex.Match(text, @"\bp(?:hase)? ?(\d)\b", RegexOptions.IgnoreCase) is { Success: true } m)
            {
                var number = m.Groups[1].Value;
                var named = plan.Phases.FindIndex(x => Regex.IsMatch(x.Name, $@"\bp(hase)? ?{number}\b", RegexOptions.IgnoreCase));
                if (named >= 0)
                    return named;
            }
            if (best.Score >= 0.5)
                return best.i;
        }
        return plan.Phases.Count == 1 ? 0 : -1;
    }

    private static string[] BossWords(string name) => [.. Words(Regex.Replace(name, @"\bp(hase)? ?\d+\b", " ", RegexOptions.IgnoreCase)).Where(x => x != "phase")];

    /// <summary>
    /// Picks the phase of a table and matches its rows there. What the table is called only counts for so much:
    /// the player's phases may be cut differently from the sheet's, so the phase that has its mechanics wins.
    /// </summary>
    public static void Place(SheetTable table, PlanData plan)
    {
        var guess = GuessPhase(table, plan);
        var (best, score) = (guess, double.MinValue);
        foreach (var phase in Enumerable.Range(-1, plan.Phases.Count + 1).OrderBy(x => x != guess))
        {
            table.Phase = phase;
            // The whole fight always holds at least as much as one phase, so it has to be clearly better.
            var fit = Match(table, plan) + (phase == guess ? 1.5 : phase < 0 ? -1.5 : 0);
            if (fit > score)
                (best, score) = (phase, fit);
        }
        table.Phase = best;
        Match(table, plan);
    }

    /// <summary>Puts every row of a table on the timeline: by name, by order, and by the sheet's own times where it has any.</summary>
    /// <returns>How well it fits, about one point for every row found.</returns>
    public static double Match(SheetTable table, PlanData plan)
    {
        double from = table.Phase < 0 ? 0 : plan.Phases[table.Phase].Start, to = table.Phase < 0 ? double.MaxValue : plan.PhaseEnd(table.Phase);
        var events = plan.Timeline.Where(x => !x.Hidden && !x.Untargetable && !x.Targetable && x.T >= from && x.T < to).OrderBy(x => x.T).ToList();
        var words = events.Select(x => Words(x.Name)).ToList();
        var rows = table.Rows;
        foreach (var r in rows)
            (r.T, r.End, r.Unsure) = (null, 0, false);
        if (events.Count == 0)
        {
            foreach (var r in rows.Where(x => x.Given != null))
                (r.T, r.End) = (from + r.Given!.Value.From, from + r.Given.Value.To);
            return 0;
        }

        var like = rows.Select(r => Score(r.Label, events, words)).ToArray();
        var offset = Offset(rows, events, like);
        // Best path: rows and events both go forward in time.
        int n = rows.Count, m = events.Count;
        var best = new double[n + 1, m + 1];
        var take = new bool[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
            {
                var skip = Math.Max(best[i + 1, j], best[i, j + 1]);
                var score = like[i][j];
                if (offset is { } o && rows[i].Given is { } g)
                {
                    var away = Math.Max(0, Math.Max(g.From + o - events[j].T, events[j].T - g.To - o));
                    score = score < 0.3 || away > 12 ? 0 : score + 0.5 - away * 0.05;
                }
                // The same event may serve two rows ("Spread" and "Stack" of one hit), but at a small cost.
                var use = score <= 0 ? -1 : score + Math.Max(best[i + 1, j + 1], best[i + 1, j] - 0.4);
                take[i, j] = use >= skip && use > 0;
                best[i, j] = Math.Max(skip, use);
            }
        var at = new int[n];
        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (take[i, j])
            {
                at[i] = j;
                (rows[i].T, rows[i].End) = (events[j].T, events[j].T + events[j].Dur);
                rows[i].Unsure = like[i][j] < 0.7;
                var again = best[i + 1, j] - 0.4 > best[i + 1, j + 1];
                i++;
                if (!again)
                    j++;
            }
            else if (best[i + 1, j] >= best[i, j + 1])
                i++;
            else
                j++;
        }
        for (var i = 0; i < n; i++)
            Stretch(rows, i, at[i], events, words, offset);
        return best[0, 0];
    }

    /// <summary>What to add to the sheet's times to get the timeline's: the shift most well-named rows agree on.</summary>
    private static double? Offset(List<SheetRow> rows, List<TimelineRow> events, double[][] like)
    {
        var votes = new List<double>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Given is { } g)
                for (var j = 0; j < events.Count; j++)
                    if (like[i][j] >= 0.7)
                        votes.Add(events[j].T - g.From);
        if (votes.Count == 0)
            return null;
        var peak = votes.OrderByDescending(v => votes.Count(x => Math.Abs(x - v) <= 3)).ThenBy(Math.Abs).First();
        var near = votes.Where(x => Math.Abs(x - peak) <= 3).Order().ToList();
        return near.Count >= Math.Min(2, rows.Count(x => x.Given != null)) ? near[near.Count / 2] : null;
    }

    /// <summary>Extends a row over the repeats of its mechanic, and falls back on the sheet's time when no name fits.</summary>
    private static void Stretch(List<SheetRow> rows, int i, int at, List<TimelineRow> events, List<string[]> words, double? offset)
    {
        var r = rows[i];
        if (r.T is null)
        {
            if (offset is not { } o || r.Given is not { } g)
                return;
            var near = events.Where(x => Math.Abs(x.T - g.From - o) <= 2.5).OrderBy(x => Math.Abs(x.T - g.From - o)).FirstOrDefault();
            r.T = near?.T ?? Math.Round(g.From + o, 1);
            r.End = Math.Max(r.T.Value, Math.Round(g.To + o, 1));
            r.Unsure = true;
            return;
        }
        var until = rows.Skip(i + 1).FirstOrDefault(x => x.T > r.T)?.T ?? double.MaxValue;
        var hits = Regex.Match(r.Label, @"\(?\b(?:x(\d+)|(\d+)x)\b", RegexOptions.IgnoreCase) is { Success: true } count
            ? int.Parse(count.Groups[1].Success ? count.Groups[1].Value : count.Groups[2].Value, CultureInfo.InvariantCulture) : 99;
        for (var j = at + 1; j < events.Count && hits > 1 && events[j].T < until && events[j].T - r.End <= 5; j++)
            if (words[j].SequenceEqual(words[at]))
            {
                r.End = Math.Max(r.End, events[j].T);
                hits--;
            }
        // "Rain + Screech" lasts until the last of the mechanics it names.
        var parts = Regex.Split(Regex.Replace(r.Label, @"\([^)]*\)", " "), "[+>&/]").Select(Words).Where(x => x.Length > 0).ToList();
        if (parts.Count > 1)
            for (var j = at + 1; j < events.Count && events[j].T < until && events[j].T - r.End <= 15; j++)
                if (parts.Any(x => Likeness(x, words[j]) >= 0.7))
                    r.End = Math.Max(r.End, events[j].T);
        if (offset is { } shift && r.Given is { } given && given.To > given.From && given.To + shift < until)
            r.End = Math.Max(r.End, events.LastOrDefault(x => x.T >= r.T && x.T <= given.To + shift + 1)?.T ?? r.End);
        r.End = Math.Round(r.End, 1);
    }

    private static double[] Score(string label, List<TimelineRow> events, List<string[]> words)
    {
        // "A / B", "A + B" and "A > B" name several mechanics; any of them will do.
        var plain = Regex.Replace(label, @"\([^)]*\)|\[[^\]]*\]", " ");
        var options = Regex.Split(plain, @"[/+>&,]").Append(plain).Select(Words).Where(x => x.Length > 0).ToList();
        if (options.Count == 0)
            options.Add(Words(label));
        var number = Regex.Match(plain, @"(\d+)(st|nd|rd|th)?\s*$") is { Success: true } n ? int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture)
            : Regex.Match(plain, @"\b(\d)(?:st|nd|rd|th)\b") is { Success: true } o ? int.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var seen = new Dictionary<string, (int Count, double Last)>();
        var scores = new double[events.Count];
        for (var j = 0; j < events.Count; j++)
        {
            // Hits in quick succession are one occurrence of a mechanic.
            var key = string.Join(' ', words[j]);
            var (count, last) = seen.GetValueOrDefault(key, (0, -99));
            var again = events[j].T - last < 6;
            seen[key] = (again ? count : count + 1, events[j].T);
            var like = options.Select((x, k) => Likeness(x, words[j]) - (k == 0 || k == options.Count - 1 ? 0 : 0.05)).DefaultIfEmpty(0).Max();
            if (like < 0.5)
                continue;
            var own = Regex.Match(events[j].Name, @"(\d+)\s*$");
            var nth = own.Success ? int.Parse(own.Groups[1].Value.PadLeft(1), CultureInfo.InvariantCulture) : seen[key].Count;
            scores[j] = like + (number > 0 && number == nth ? 0.3 : 0) - (again ? 0.1 : 0);
        }
        return scores;
    }

    private static readonly HashSet<string> Filler = ["the", "of", "a", "and", "cast", "hit", "hits", "set", "st", "nd", "rd", "th", "ii", "iii", "iv", "x", "tb", "castbar", "in", "to", "s"];

    private static string[] Words(string text) =>
        [.. Regex.Matches(text.ToLowerInvariant().Replace("'", "").Replace("’", ""), "[a-z]+").Select(x => x.Value).Where(x => !Filler.Contains(x))];

    /// <summary>How well two names agree, 0 to 1. Forgives typos and plurals.</summary>
    private static double Likeness(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0)
            return 0;
        var same = a.Sum(x => b.Max(y => Close(x, y)));
        return 2 * same / (a.Length + b.Length) is var dice && same >= Math.Min(a.Length, b.Length) - 0.3 ? Math.Max(dice, 0.72) : 2 * same / (a.Length + b.Length);
    }

    private static double Close(string a, string b)
    {
        if (a == b)
            return 1;
        if (Math.Min(a.Length, b.Length) < 4)
            return 0;
        if (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
            return 0.9;
        var d = Distance(a, b);
        return d <= Math.Max(a.Length, b.Length) / 4 ? 0.9 : 0;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    // ------------------------------------------------------------------------------------------------ entries

    /// <summary>The presses in a table. Rows without a time are left out.</summary>
    public static List<Entry> Entries(SheetTable table, PlanData plan, SkillBook book)
    {
        var cells = new SheetCells(book);
        var entries = new List<Entry>();
        var tab = table.Tab;
        var rows = table.Rows.Where(x => x.T != null).ToList();
        if (rows.Count == 0)
            return entries;
        foreach (var ((row, column), cell) in tab.Cells.OrderBy(x => x.Key))
        {
            var (row1, column1) = tab.EndOf(row, column);
            var columns = table.Columns.Where(x => x.Who.Length > 0 && x.Column >= column && x.Column <= column1).ToList();
            var hit = rows.Where(x => x.First <= row1 && x.Last >= row).ToList();
            if (columns.Count == 0 || hit.Count == 0 || cell.Text.Trim().Length == 0)
                continue;
            var shield = columns.Any(x => x.Who is "SCH+SGE" or "SCH");
            var (skills, loose) = cells.Parse(cell.Text, columns[0].Generic, shield ? "succor" : columns[0].Who == "SGE" ? "eukprog" : null);
            if (tab.Comments.TryGetValue((row, column), out var comment))
                loose.Add(Clean(Regex.Split(comment, @"\n\s*-{2,}|\n\t-")[0]));
            if (skills.Count == 0 && loose.Count > 0 && !loose.All(x => Regex.IsMatch(x, @"^(\(.*\)|.*\)|\(.*)$")))
                skills.Add(new CellSkill("note", "", [], false));
            foreach (var r in hit)
                foreach (var c in columns)
                    foreach (var s in skills)
                    {
                        var note = string.Join("; ", loose.Prepend(s.Note).Where(x => x.Length > 0));
                        foreach (var (who, skill) in ForColumn(c, s))
                            entries.Add(new Entry
                            {
                                T = r.T!.Value, End = Math.Max(r.End, r.T.Value), Phase = plan.PhaseAt(r.T.Value), Mech = r.Label, Skill = skill, Who = who, Note = note,
                                Carry = s.Carry, Set = table.Set, Src = $"{tab.Name}!{Tab.Address(row, column)}",
                            });
                    }
        }
        // The same press listed for several columns, such as a cell shared by both tanks, becomes one entry.
        var merged = new List<Entry>();
        foreach (var e in entries)
        {
            var twin = merged.Find(x => x.T == e.T && x.End == e.End && x.Skill == e.Skill && x.Note == e.Note && x.Carry == e.Carry && x.Mech == e.Mech && x.Set == e.Set && x.Src == e.Src &&
                                        x.Who.Jobs.Length == 0 && e.Who.Jobs.Length == 0 && x.Who.Slots.Length > 0 && e.Who.Slots.Length > 0);
            if (twin != null)
                twin.Who.Slots = [.. twin.Who.Slots.Union(e.Who.Slots)];
            else
                merged.Add(e);
        }
        foreach (var e in merged)
            e.Id = "s" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{e.Src}|{e.Who}|{e.Skill}|{e.T.ToString(CultureInfo.InvariantCulture)}")))[..16].ToLowerInvariant();
        return [.. merged.DistinctBy(x => x.Id)];
    }

    /// <summary>Puts the tables into the plan. What an earlier import read from the same rows and columns is replaced.</summary>
    /// <returns>How many entries were added.</returns>
    public static int Apply(IReadOnlyList<SheetTable> tables, PlanData plan, SkillBook book)
    {
        var added = 0;
        foreach (var table in tables)
        {
            var cells = table.Tab.Cells.Keys.Where(x => table.Rows.Any(r => Overlaps(table.Tab, x, r.First, r.Last, table.Columns[0].Column, table.Columns[^1].Column)))
                .Select(x => $"{table.Tab.Name}!{Tab.Address(x.Row, x.Column)}").ToHashSet();
            plan.Entries.RemoveAll(x => cells.Contains(x.Src));
            var timed = table.Rows.Where(x => x.T != null).ToList();
            // Without a timeline the sheet's own rows are all there is to show.
            foreach (var phase in timed.Select(x => plan.PhaseAt(x.T!.Value)).Distinct().ToList())
                if (!plan.Timeline.Any(x => !x.Hidden && x.T >= plan.Phases[phase].Start && x.T < plan.PhaseEnd(phase)))
                    plan.Timeline.AddRange(timed.Where(x => plan.PhaseAt(x.T!.Value) == phase).Select(x => new TimelineRow { T = x.T!.Value, Name = x.Label, Dur = Math.Max(0, x.End - x.T!.Value) }));
            var entries = Entries(table, plan, book);
            plan.Entries.AddRange(entries);
            added += entries.Count;
        }
        PlanEditing.Tidy(plan);
        return added;
    }

    private static IEnumerable<(Audience Who, string Skill)> ForColumn(SheetColumn c, CellSkill s)
    {
        if (c.Who == "SCH+SGE")
        {
            var sage = Sage.GetValueOrDefault(s.Skill);
            if (sage is null)
                yield return (new Audience { Jobs = s.Jobs.Length > 0 ? s.Jobs : ["SCH", "SGE"] }, s.Skill);
            else
            {
                yield return (new Audience { Jobs = ["SCH"] }, s.Skill);
                yield return (new Audience { Jobs = ["SGE"] }, sage);
            }
            yield break;
        }
        var parts = c.Who == "Any" ? [] : c.Who.Split('+');
        var jobs = parts.All(Jobs.All.Contains) ? parts : [];
        yield return (new Audience { Slots = jobs.Length == 0 ? parts : [], Jobs = s.Jobs.Length > 0 ? s.Jobs : jobs, Co = c.Co },
            s.Skill == "succor" && c.Who == "SGE" ? "eukprog" : s.Skill);
    }
}
