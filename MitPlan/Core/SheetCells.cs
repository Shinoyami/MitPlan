using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

/// <summary>One skill named in a sheet cell.</summary>
public sealed record CellSkill(string Skill, string Note, string[] Jobs, bool Carry);

/// <summary>
/// Reads what people write in mitigation sheets: "Reprisal + Party Mit*", "(Soil Active)", "➔ Kerachole", "Buddy Mit: TBN",
/// "2nd GCD Soil". The built-in plans were made with the same rules (tools/mitplan-data/build_data.py).
/// </summary>
/// <param name="job">Whose cells these are, if that is known. Then it also knows the job's abbreviations and forgives typos.</param>
/// <param name="party">The cells are about party mits, so a tank's "90s" is Shake It Off rather than Thrill of Battle.</param>
public sealed class SheetCells(SkillBook book, string job = "", bool party = false)
{
    private const string Job = "(?:WAR|PLD|DRK|GNB|MNK|DRG|NIN|SAM|RPR|VPR|BRD|MCH|DNC|BLM|SMN|RDM|PCT|WHM|AST|SCH|SGE)";
    /// <summary>Lines that explain rather than list presses.</summary>
    private static readonly Regex Prose = new("^(if |use |you |press |be careful|free |note|save |hold aggro|delegate|first hit|second hit|earliest|see |do not|discuss|standard is|assist |place |carry over|drk should|can |after |before |late in|then |top to|hold |give |ot will|mt will)", RegexOptions.IgnoreCase);
    private static readonly Dictionary<string, string> ToBuddy = new()
    {
        ["tbn"] = "tbn_b", ["oblation"] = "oblation_b", ["hoc"] = "hoc_b", ["aurora"] = "aurora_b", ["bloodwhetting"] = "nascent", ["sheltron"] = "intervention", ["short"] = "buddy",
    };
    /// <summary>Sheets with a "MT (WARRIOR Example)" column mean the same kind of button on any tank.</summary>
    private static readonly Dictionary<string, string> ToGeneric = new()
    {
        ["thrill"] = "extra", ["camouflage"] = "extra", ["vengeance"] = "big", ["nebula"] = "big", ["bloodwhetting"] = "short", ["hoc"] = "short",
        ["shake"] = "partymit", ["heartoflight"] = "partymit", ["holmgang"] = "invuln", ["superbolide"] = "invuln", ["hoc_b"] = "buddy", ["nascent"] = "buddy",
    };
    /// <summary>Nicknames seen in sheets that are too loose to be searched for elsewhere.</summary>
    private static readonly (string, string)[] More =
    [
        ("whispering", "whisperingdawn"), ("whisp", "whisperingdawn"), ("wisp", "whisperingdawn"), ("blessing", "feyblessing"), ("expedience", "expedient"),
        ("every single remaining mitigation", "everything"), ("everything remaining", "everything"), ("every remaining mit", "everything"), ("whatevers left", "everything"),
        ("invul", "invuln"), ("invulns", "invuln"), ("invulnerable", "invuln"), ("immunity", "invuln"), ("tank invuln", "invuln"),
        ("big cd", "big"), ("big cooldown", "big"), ("big mit", "big"), ("big personal", "big"), ("120 cd", "big"), ("120s cd", "big"), ("120s cooldown", "big"), ("120s mit", "big"),
        ("2min cd", "big"), ("2 min cd", "big"), ("2m cd", "big"), ("2 minute", "big"), ("2-minute", "big"), ("40% cd", "big"), ("40% cooldown", "big"), ("40% mit", "big"), ("30% cd", "big"), ("30% cooldown", "big"), ("30% mit", "big"),
        ("90s cd", "extra"), ("90s cooldown", "extra"), ("90 cd", "extra"), ("small cd", "short"), ("25s cd", "short"), ("short cooldown", "short"), ("buddy cd", "buddy"), ("co-tank mit", "buddy"), ("cotank mit", "buddy"),
        ("raid mit", "partymit"), ("raidwide mit", "partymit"), ("group mit", "partymit"), ("90s party", "partymit"), ("90s raid mit", "partymit"), ("party cd", "partymit"), ("party cooldown", "partymit"),
        ("adlo deploy", "spreadlo"), ("adlo deployment", "spreadlo"), ("adlo spread", "spreadlo"), ("deployed adlo", "spreadlo"), ("deploy adlo", "spreadlo"), ("spread adlo", "spreadlo"), ("spread lo", "spreadlo"), ("crit spread", "spreadlo"),
    ];

    /// <summary>What people in one group or job call their skills. A name can mean something else for others: a scholar's shield is Concitation, a sage's is Eukrasian Prognosis.</summary>
    private static readonly Dictionary<string, string> Own = new()
    {
        ["TANK"] = "ramp=rampart;120=big;90=extra;25=short;inv=invuln;ks=kitchensink;all mits=kitchensink;all cds=kitchensink;all cooldowns=kitchensink;everything=kitchensink;lb=tanklb3;al=armslength;arms=armslength;anti-kb=armslength;kb immune=armslength;voke=provoke;party=partymit",
        ["HEALER"] = "lb3=healerlb3;lb=healerlb3;limit break=healerlb3;limit break 3=healerlb3;all cds=everything;all mits=everything",
        ["MELEE"] = "mit=feint;role mit=feint;al=armslength;arms=armslength;sw=secondwind;bb=bloodbath",
        ["RANGED"] = "mit=partymit;90s=partymit;90s cd=partymit;party=partymit;al=armslength;arms=armslength;sw=secondwind",
        ["CASTER"] = "mit=addle;role mit=addle",
        ["WAR"] = "sio=shake;tob=thrill;veng=vengeance;damn=vengeance;ri=bloodwhetting;blood=bloodwhetting;nf=nascent;holm=holmgang;eq=equilibrium",
        ["PLD"] = "dv=veil;poa=wings;pass=wings;hg=hallowed;hs=sheltron;holy shelt=sheltron;shelt=sheltron;sent=sentinel;inter=intervention;bul=bulwark",
        ["DRK"] = "dark miss=missionary;miss=missionary;mish=missionary;ld=livingdead;obl=oblation;sw=shadowwall;sv=shadowwall;vigil=shadowwall;blackest night=tbn",
        ["GNB"] = "neb=nebula;corundum=hoc;aur=aurora",
        ["WHM"] = "bubble=asylum;lotb=bell;lily bell=bell;pi=plenary;aqua=aquaveil;bene=benediction;dc=caress;db=benison;med3=medica;medica 3=medica;medica 2=medica;cure 3=cure3;c3=cure3;ar=rapture",
        ["AST"] = "bubble=collective;ns=neutral;ss=sunsign;exalt=exaltation;ci=intersection;co=opposition;es=earthlystar;aspected=aspbenefic",
        ["SCH"] = "bubble=soil;ss=soil;expe=expedient;exped=expedient;exp=expedient;fi=feyillumination;fb=feyblessing;wd=whisperingdawn;whispering=whisperingdawn;concit=succor;aoe shield=succor;gcd shields=succor;prot=protraction;dt=spreadlo;recit=recitation",
        ["SGE"] = "bubble=kerachole;shield=eukprog;shields=eukprog;gcd shield=eukprog;gcd shields=eukprog;aoe shield=eukprog;ep=eukprog;ep2=eukprog;e prog=eukprog;euk prog=eukprog;euk. prog=eukprog;euk diag=eukdiag;e diag=eukdiag;ker=kerachole;pan=panhaima;philo=philosophia;zoe+eprog=zoeshield",
        ["BRD"] = "troub=troubadour;nm=minne", ["MCH"] = "tact=tactician;tac=tactician", ["DNC"] = "ss=samba;waltz=waltz",
        ["RDM"] = "mb=barrier;magick=barrier", ["PCT"] = "temp=tempera;grassa=tempera;tg=tempera", ["SMN"] = "aegis=radiantaegis", ["BLM"] = "ward=manaward",
        ["MNK"] = "roe=riddleofearth", ["NIN"] = "shade=shadeshift", ["RPR"] = "crest=arcanecrest",
    };

    private readonly (string Alias, string Key, bool Own)[] aliases =
    [
        .. (job.Length == 0 ? [] : (party && Jobs.IsTank(job) ? "90s=partymit;90s cd=partymit;90s mit=partymit;" : "").Split(';').Concat(Own.GetValueOrDefault(job, "").Split(';')).Concat(Own.GetValueOrDefault(Jobs.Group(job), "").Split(';')))
            .Select(x => x.Split('=')).Where(x => x.Length == 2).Select(x => (x[0], x[1], true))
            .Concat(book.All.SelectMany(s => s.Alias.Select(a => (a, s.Key, false)))).Concat(More.Select(x => (x.Item1, x.Item2, false))).Where(x => book.Find(x.Item2) != null)
            .OrderByDescending(x => x.Item1.Length),
    ];
    private readonly (string Name, string Key)[] spelled = job.Length == 0 ? [] :
        [.. book.All.Where(x => !x.Buddy && !x.Text && (x.Generic.Count > 0 ? x.Generic.ContainsKey(job) : x.UsableBy(job))).SelectMany(x => x.Name.Split(" / ").Concat(x.Alias).Select(n => (n.ToLowerInvariant(), x.Key))).Where(x => x.Item1.Length >= 5).Distinct()];

    /// <summary>The skill a text starts with, and the rest of the text.</summary>
    public string? Find(string token, out string rest)
    {
        var low = token.ToLowerInvariant();
        foreach (var (alias, key, own) in aliases)
            if (low.StartsWith(alias, StringComparison.Ordinal) && (low.Length == alias.Length || !char.IsLetterOrDigit(low[alias.Length])) &&
                // Short ones are easily part of a sentence.
                (!own || alias.Length > 4 || low[alias.Length..].TrimStart(' ', '.') is "" or ['(', ..] || Regex.IsMatch(low[alias.Length..], $@"^\s*(cds?|x\d|\d|(on|to) {Target})\b")))
            {
                rest = token[alias.Length..].Trim(' ', '-', ':', '.', ',');
                return key;
            }
        rest = token;
        return null;
    }

    /// <param name="generic">The column names one tank's skills as an example for all tanks.</param>
    /// <param name="gcd">What a bare "GCD" means in this column, if anything.</param>
    public (List<CellSkill> Skills, List<string> Loose) Parse(string text, bool generic = false, string? gcd = null)
    {
        var items = new List<CellSkill>();
        var loose = new List<string>();
        text = Regex.Replace(text.Replace('’', '\'').Replace("\r", ""), "[¹²³⁴⁵⁶⁷⁸⁹]", "");
        text = text.Replace("Unconsious", "Unconscious").Replace("Expediant", "Expedient");
        text = Regex.Replace(text, @"collective\s*\n\s*uncon", "Collective Uncon", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"celestial\s*\n\s*opp", "Celestial Opp", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\([^()]*\)", m => Regex.Replace(m.Value, @"\s*\n\s*", " "));
        text = Regex.Replace(text, @"\s*\n\s*(\([^()]*\))", " $1");
        string[] starJobs = [];
        if (Regex.Match(text, $@"\*If ({Job}) or ({Job})") is { Success: true } star)
            (starJobs, text) = ([star.Groups[1].Value, star.Groups[2].Value], text.Replace(star.Value, ""));
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (Regex.IsMatch(line, @"^\([^()]*active\)$", RegexOptions.IgnoreCase)) // still running from the row before
                line = "➔ " + Regex.Replace(line[1..^1], @"\s*active", "", RegexOptions.IgnoreCase);
            else if (Regex.IsMatch(line, @"^\([^()^]+\)$") && Find(line[1..^1], out _) != null) // "(Party Mit)": optional
                line = line[1..^1] + " (optional)";
            line = Regex.Replace(line, @"^\d\w\w GCD (.+)$", "$1 (use on the 2nd GCD)");
            var carryAll = line.Contains("active)", StringComparison.OrdinalIgnoreCase);
            if (line.StartsWith('➔'))
                (carryAll, line) = (true, line.TrimStart('➔', ' '));
            if (Prose.IsMatch(line))
            {
                loose.Add(line);
                continue;
            }
            var buddy = false;
            string[] parts = Regex.IsMatch(line, @"^mch\s*/\s*rdm\s*/\s*pct$", RegexOptions.IgnoreCase) ? [line]
                : [.. Regex.Split(line, @"\s*(?:\+|,|&|/(?![^()]*\)))\s*(?![^()]*\))").Where(x => x.Trim().Length > 0)];
            foreach (var one in parts)
            {
                var part = one.Trim();
                if (Regex.Match(part, @"^buddy mit(?:igation)?\s*:\s*(.*)$", RegexOptions.IgnoreCase) is { Success: true } to)
                {
                    (buddy, part) = (true, to.Groups[1].Value.Trim());
                    if (part.Length == 0)
                    {
                        items.Add(new CellSkill("buddy", "", [], carryAll));
                        continue;
                    }
                }
                var carry = carryAll;
                if (part.StartsWith('➔'))
                    (carry, part) = (true, part.TrimStart('➔', ' '));
                part = part.TrimStart('*', '-', ' ');
                var jobs = part.EndsWith('*') ? starJobs : [];
                part = Regex.Replace(part, @"^\(([^()]*\?)\)", "");
                foreach (Match p in Regex.Matches(part, @"\(([^)]*)\)"))
                    if (Regex.IsMatch(p.Groups[1].Value.Trim(), $@"^{Job}(\s*/\s*{Job})*( MT| OT)?$"))
                    {
                        jobs = [.. Regex.Matches(p.Groups[1].Value, Job).Select(x => x.Value)];
                        part = part.Replace(p.Value, "").Trim();
                    }
                part = Regex.Replace(part, @"\s*\(active\)", "", RegexOptions.IgnoreCase);
                var spread = job.Length > 0 && Regex.Match(part, @"^buddy\s+(?!mit|cd)(.+)$", RegexOptions.IgnoreCase) is { Success: true } b ? b.Groups[1].Value : null;
                var key = Find(spread ?? part, out var rest) ?? Loosely(part, gcd, out rest) ?? Misspelled(part, out rest);
                if (key != null && spread != null)
                    key = ToBuddy.GetValueOrDefault(key, key);
                if (key is null)
                {
                    loose.Add(part);
                    continue;
                }
                if (buddy)
                    key = ToBuddy.GetValueOrDefault(key, key);
                if (generic)
                    key = ToGeneric.GetValueOrDefault(key, key);
                rest = rest.Trim().Trim('*').Trim();
                if (job.Length > 0)
                    rest = Same(key, rest);
                if (Regex.IsMatch(rest, @"^\([^()]*\)$"))
                    rest = rest[1..^1];
                items.Add(new CellSkill(key, rest, jobs, carry));
            }
        }
        if (job.Length > 0)
        {
            // One button after the other, but one shield on everybody.
            Join("adlo", "spreadlo", @"\bdeploy|\bdt\b");
            Join("eukprog", "zoeshield", @"\bzoe\b(?!\s*shield)");
        }
        // A later explanatory line often repeats a skill from the list: keep one press, collect its note.
        var merged = new List<CellSkill>();
        foreach (var i in items)
        {
            var at = merged.FindIndex(x => x.Skill == i.Skill && x.Jobs.SequenceEqual(i.Jobs));
            if (at < 0)
                merged.Add(i);
            else
                merged[at] = merged[at] with
                {
                    Note = i.Note.Length > 0 && !merged[at].Note.Contains(i.Note, StringComparison.Ordinal) ? string.Join("; ", new[] { merged[at].Note, i.Note }.Where(x => x.Length > 0)) : merged[at].Note,
                    Carry = merged[at].Carry && i.Carry,
                };
        }
        return (merged, loose);

        void Join(string part, string whole, string words)
        {
            if (Regex.IsMatch(text, words, RegexOptions.IgnoreCase) && items.Any(x => x.Skill == whole) && items.FindIndex(x => x.Skill == part) is >= 0 and var at)
                items.RemoveAt(at);
        }
    }

    private const string Target = "(?:co-?tank|other tank|buddy|partner|mt|ot)";

    /// <summary>The skill's version for the other tank, if it has one.</summary>
    public static string? ForBuddy(string key) => ToBuddy.GetValueOrDefault(key);

    /// <summary>Drops what only says the same again: "Big CD (120s)", "Invuln (Hallowed Ground)", "Spreadlo (Adlo + Deployment)".</summary>
    private string Same(string key, string rest)
    {
        rest = Regex.Replace(rest, @"^(cds?|cooldown|mits?|mitigation)\b\.?\s*", "", RegexOptions.IgnoreCase);
        return Regex.Replace(rest, @"^\(([^()]*)\)\s*", m => Regex.Split(m.Groups[1].Value, @"\s*[+/&]\s*").All(x => Find(x, out var more) is { } same && more.Trim().ToLowerInvariant() is "" or "cd" or "cooldown" &&
            (same == key || book.Find(key)!.Generic.Count > 0 || key == "spreadlo" && same == "adlo")) ? "" : m.Value);
    }

    /// <summary>One letter wrong, two in long names, and only if a single skill of this job is that close.</summary>
    private string? Misspelled(string part, out string rest)
    {
        var name = Regex.Match(part, @"^[^(:]*").Value.Trim().ToLowerInvariant();
        rest = part[Math.Min(part.Length, part.IndexOf('(') is >= 0 and var i ? i : part.Length)..];
        if (name.Length < 5 || spelled.Length == 0)
            return null;
        string[] close = [.. spelled.Where(x => (Distance(x.Name, name) <= (x.Name.Length >= 9 ? 2 : 1) || Swapped(x.Name, name))).Select(x => x.Key).Distinct()];
        return close.Length == 1 ? close[0] : null;
    }

    /// <summary>"Pnuema": two letters next to each other the wrong way round.</summary>
    private static bool Swapped(string a, string b) =>
        a.Length == b.Length && Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToList() is [var i, var j] && j == i + 1 && a[i] == b[j] && a[j] == b[i];

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2)
            return 9;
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

    /// <summary>"reci-spreadlo", "fish crit spreadlo", "1st set Reprisal": words in front of a skill.</summary>
    private string? Loosely(string part, string? gcd, out string rest)
    {
        rest = part;
        if (gcd != null && Regex.Match(part, @"^GCD\b(.*)$", RegexOptions.IgnoreCase) is { Success: true } bare)
        {
            rest = bare.Groups[1].Value;
            return gcd;
        }
        if (Regex.IsMatch(part, @"\b(not|no|don't|dont|instead|without)\b", RegexOptions.IgnoreCase))
            return null;
        var words = Regex.Matches(part, @"[^\s-]+");
        for (var i = 1; i < words.Count && i <= 3; i++)
            if (Find(part[words[i].Index..], out var after) is { } key && (after.Length == 0 || after[0] == '(' || i == 1 && part[words[i].Index - 1] == '-'))
            {
                rest = (part[..words[i].Index].TrimEnd(' ', '-') + " " + after).Trim();
                return key;
            }
        return null;
    }
}
