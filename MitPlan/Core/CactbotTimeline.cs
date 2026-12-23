using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>
/// Reads a timeline as text: cactbot's format (45.3 "Raidwide" Ability { id: "A1B2", source: "Boss" } window 10,10)
/// or plain lines such as "0:45.3 Raidwide".
/// </summary>
public static class CactbotTimeline
{
    private static readonly Dictionary<string, (SyncType Type, string Field)> Kinds = new()
    {
        ["Ability"] = (SyncType.Ability, "id"), ["StartsUsing"] = (SyncType.Cast, "id"), ["NpcYell"] = (SyncType.Yell, "npcYellId"),
        ["BattleTalk2"] = (SyncType.Dialogue, "instanceContentTextId"), ["GainsEffect"] = (SyncType.Status, "effectId"),
    };

    public static List<TimelineRow> Read(string text)
    {
        var rows = new List<TimelineRow>();
        var labels = new Dictionary<string, double>();
        var jumps = new List<(TimelineRow Row, string Label)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var m = Regex.Match(line, @"^(?:(\d+):)?(\d+(?:\.\d+)?)(?:\s*[-–]\s*(?:(\d+):)?(\d+(?:\.\d+)?))?\s+(.+)$");
            if (!m.Success)
                continue;
            var t = Seconds(m.Groups[1].Value, m.Groups[2].Value);
            var rest = m.Groups[5].Value.Trim();
            if (Regex.Match(rest, "^label \"([^\"]+)\"") is { Success: true } label)
            {
                labels[label.Groups[1].Value] = t;
                continue;
            }
            var named = Regex.Match(rest, "^\"([^\"]*)\"\\s*(.*)$");
            if (!named.Success)
            {
                if (rest[0] == '"')
                    continue;
                var end = m.Groups[4].Success ? Seconds(m.Groups[3].Value, m.Groups[4].Value) : t;
                rows.Add(new TimelineRow { T = t, Name = rest.TrimStart('-', ' ', '\t'), Dur = Math.Max(0, end - t) });
                continue;
            }
            rest = named.Groups[2].Value;
            var row = new TimelineRow { T = t, Name = named.Groups[1].Value };
            if (Regex.Match(rest, @"\bduration (\d+(?:\.\d+)?)") is { Success: true } duration)
                row.Dur = Number(duration.Groups[1].Value);
            // A sync that is commented out in the file is not used there either.
            var comment = rest.IndexOf('#');
            if (comment >= 0)
                rest = rest[..comment];
            if (Regex.Match(rest, "\\b(force)?jump (?:\"([^\"]+)\"|(\\d+(?:\\.\\d+)?))") is { Success: true } jump)
            {
                row.Force = jump.Groups[1].Success;
                if (jump.Groups[2].Success)
                    jumps.Add((row, jump.Groups[2].Value));
                else
                    row.Jump = Number(jump.Groups[3].Value);
            }
            if (Regex.Match(rest, @"\b(Ability|StartsUsing|NpcYell|BattleTalk2|GainsEffect) \{(.*)\}") is { Success: true } sync)
            {
                var (type, field) = Kinds[sync.Groups[1].Value];
                var ids = Regex.Match(sync.Groups[2].Value, "\\b" + field + "\\s*:\\s*(\\[[^\\]]*\\](?=\\s*,|\\s*$)|\"[^\"]*\"|'[^']*')");
                row.Ids = [.. Regex.Matches(ids.Value, "[\"']([^\"']+)[\"']").SelectMany(x => Expand(x.Groups[1].Value)).Distinct().Order(StringComparer.Ordinal)];
                if (row.Ids.Length > 0)
                {
                    row.Type = type;
                    var window = Regex.Match(rest, @"\bwindow (\d+(?:\.\d+)?)(?:,(\d+(?:\.\d+)?))?");
                    row.Before = !window.Success ? 2.5 : window.Groups[2].Success ? Number(window.Groups[1].Value) : Number(window.Groups[1].Value) / 2;
                    row.After = window.Success && window.Groups[2].Success ? Number(window.Groups[2].Value) : row.Before;
                }
            }
            rows.Add(row);
        }
        foreach (var (row, label) in jumps)
            row.Jump = labels.TryGetValue(label, out var to) ? to : null;
        // Side timelines for enrages hold no mitigation, and a jump to 0 only resets cactbot itself.
        rows.RemoveAll(x => x.T >= 10000 || x.Jump >= 10000 || x.Jump == 0);
        return [.. rows.OrderBy(x => x.T)];
    }

    /// <summary>cactbot spreads the phases of a fight out over the clock: a long gap is most likely a new phase.</summary>
    public static List<double> PhaseStarts(IReadOnlyList<TimelineRow> rows)
    {
        var starts = new List<double>();
        for (var i = 1; i < rows.Count; i++)
            if (rows[i].T - rows[i - 1].T > 60)
                starts.Add(Math.Floor(rows[i].T));
        // Stretches that one moment can jump to are different orders within a phase, not phases of their own.
        int Stretch(double t) => starts.FindLastIndex(x => x <= t + 60);
        var jumps = rows.Where(x => x.Jump != null).Select(x => (x.T, From: Stretch(x.T - 60), To: Stretch(x.Jump!.Value))).Where(x => x.To > x.From).ToList();
        return [.. starts.Where((_, i) => !jumps.Any(a => a.To == i && jumps.Any(b => b.To != i && Math.Abs(a.T - b.T) <= 30)))];
    }

    /// <summary>Hexadecimal ids, with "B4B[89A]" and "18(0C|10)" written out.</summary>
    private static IEnumerable<string> Expand(string pattern)
    {
        if (Regex.Match(pattern, @"\((?:\?:)?([^()]*)\)") is { Success: true } group)
        {
            foreach (var id in group.Groups[1].Value.Split('|').SelectMany(x => Expand(pattern[..group.Index] + x + pattern[(group.Index + group.Length)..])).Take(256))
                yield return id;
            yield break;
        }
        List<string> done;
        foreach (var option in pattern.Trim('^', '$').Split('|'))
        {
            done = [""];
            for (var i = 0; i < option.Length; i++)
            {
                var set = option[i].ToString();
                if (option[i] == '[' && option.IndexOf(']', i) is > 0 and var close)
                {
                    set = Regex.Replace(option[(i + 1)..close], "(.)-(.)", x => string.Concat(
                        "0123456789ABCDEF".Where(c => c >= char.ToUpperInvariant(x.Groups[1].Value[0]) && c <= char.ToUpperInvariant(x.Groups[2].Value[0]))));
                    i = close;
                }
                done = [.. done.SelectMany(a => set.Select(b => a + b))];
                if (done.Count > 256)
                    break;
            }
            foreach (var id in done.Where(x => x.Length is > 0 and <= 8 && x.All(char.IsAsciiHexDigit)))
                yield return id.ToUpperInvariant();
        }
    }

    private static double Seconds(string minutes, string seconds) => (minutes.Length > 0 ? Number(minutes) * 60 : 0) + Number(seconds);
    private static double Number(string s) => double.Parse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}
