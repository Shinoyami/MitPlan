using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MitPlan.Core;

/// <summary>One row of Data/skills.json.</summary>
public sealed class SkillDef
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"party" or "personal": which section of the overlay it belongs to.</summary>
    public string Kind { get; set; } = "party";
    /// <summary>Job or role group names. Empty means anyone.</summary>
    public string[] Jobs { get; set; } = [];
    /// <summary>[minimum level, action id, duration in seconds] in ascending level order.</summary>
    public double[][] Lv { get; set; } = [];
    /// <summary>Per job, the skills a sheet token such as "Party Mit" or "Kitchen Sink" stands for.</summary>
    public Dictionary<string, string[]> Generic { get; set; } = [];
    /// <summary>The effect is used up by the first hit, so one press never covers later hits.</summary>
    public bool Consume { get; set; }
    /// <summary>Placed on the co-tank.</summary>
    public bool Buddy { get; set; }
    public bool Heal { get; set; }
    public bool Text { get; set; }
    public double Recast { get; set; }
    public int Charges { get; set; }
    public uint Icon { get; set; }
    public string[] Alias { get; set; } = [];

    [JsonIgnore] public bool Personal => Kind == "personal";

    public bool UsableBy(string job) => Jobs.Length == 0 || Jobs.Contains(job) || Jobs.Contains(Core.Jobs.Group(job));
}

/// <summary>A skill as it works for one job at one level.</summary>
public sealed record Skill(SkillDef Def, uint ActionId, double Duration)
{
    public string Key => Def.Key;
    /// <summary>"Vengeance / Damnation" style names are cut to the upgrade this level has.</summary>
    public string Name { get; } = PickName(Def, ActionId);

    private static string PickName(SkillDef def, uint id)
    {
        var parts = def.Name.Split(" / ");
        return parts.Length == 1 || def.Lv.Length < 2 ? def.Name : Array.FindIndex(def.Lv, x => (uint)x[1] == id) == 0 ? parts[0] : parts[1];
    }
}

public sealed class SkillBook
{
    private readonly Dictionary<string, SkillDef> byKey;

    public SkillBook(string json)
    {
        All = JsonSerializer.Deserialize<List<SkillDef>>(json, PlanData.Json)!;
        byKey = All.ToDictionary(x => x.Key);
    }

    public IReadOnlyList<SkillDef> All { get; }

    public SkillDef? Find(string key) => byKey.GetValueOrDefault(key);

    /// <summary>Expands a plan's skill into the buttons this job actually has at this level.</summary>
    public IEnumerable<Skill> Resolve(string key, string job, int level)
    {
        if (!byKey.TryGetValue(key, out var def))
            yield break;
        if (def.Generic.Count > 0)
        {
            foreach (var skill in def.Generic.GetValueOrDefault(job, []).SelectMany(x => Resolve(x, job, level)))
                yield return skill;
            yield break;
        }
        if (!def.UsableBy(job))
            yield break;
        if (def.Text)
        {
            yield return new Skill(def, def.Icon, 0);
            yield break;
        }
        var row = def.Lv.LastOrDefault(x => x[0] <= level);
        if (row != null)
            yield return new Skill(def, (uint)row[1], row[2]);
    }

    /// <summary>What another job uses for the same thing: Divine Veil is Shake It Off for a warrior. Empty if there is nothing.</summary>
    public string[] Equivalents(string key, string from, string to)
    {
        // Every tank's invulnerability and the like: groups that also have a name of their own.
        if (All.FirstOrDefault(x => x.Key != "kitchensink" && x.Generic.GetValueOrDefault(from, []).Contains(key)) is { } group)
            return [.. group.Generic.GetValueOrDefault(to, []).Take(1)];
        return HealerSwaps.TryGetValue((from, to), out var swaps) ? swaps.GetValueOrDefault(key, []) : [];
    }

    public bool AreEquivalent(string a, string jobA, string b, string jobB) => Equivalents(a, jobA, jobB).Contains(b) || Equivalents(b, jobB, jobA).Contains(a);

    /// <summary>
    /// Healer skills, from what the sheets of the built-in plans have side by side at the same mechanic, and otherwise from what the skills do.
    /// The kits differ, so two skills can share a counterpart: a sage has only Holos for both Expedient and Fey Illumination.
    /// </summary>
    private static readonly Dictionary<(string From, string To), Dictionary<string, string[]>> HealerSwaps = new()
    {
        [("WHM", "AST")] = Swaps("temperance=neutral caress=sunsign plenary=collective bell=macrocosmos aquaveil=exaltation benison=intersection asylum=earthlystar assize=opposition medica=helios " +
                                 "tetra=dignity regen=aspbenefic benediction=synastry+dignity+benefic2 cure3=helios rapture=helios"),
        [("AST", "WHM")] = Swaps("neutral=temperance sunsign=caress collective=plenary macrocosmos=bell exaltation=aquaveil intersection=benison earthlystar=asylum opposition=assize helios=medica " +
                                 "dignity=tetra aspbenefic=regen synastry=benediction benefic2=benediction horoscope=plenary detonate=assize cards=aquaveil"),
        [("SCH", "SGE")] = Swaps("soil=kerachole succor=eukprog spreadlo=zoeshield adlo=eukdiag expedient=holos seraph=panhaima seraphism=philosophia whisperingdawn=physis indom=ixochole excog=haima " +
                                 "protraction=krasis lustrate=druochole feyillumination=holos feyblessing=physis consolation=ixochole aetherpact=soteria recitation=zoeshield dissipation=philosophia"),
        [("SGE", "SCH")] = Swaps("kerachole=soil eukprog=succor zoeshield=spreadlo eukdiag=adlo holos=expedient panhaima=seraph philosophia=seraphism physis=whisperingdawn ixochole=indom haima=excog " +
                                 "krasis=protraction druochole=lustrate taurochole=excog soteria=aetherpact kardia=aetherpact pneuma=expedient"),
    };

    private static Dictionary<string, string[]> Swaps(string text) => text.Split(' ').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1].Split('+'));

    /// <summary>Finds the skill a free text such as "Party Mit" or "Shake It Off" names.</summary>
    public SkillDef? Match(string text)
    {
        var low = text.Trim().ToLowerInvariant();
        return All.FirstOrDefault(x => x.Key == low || x.Name.Equals(low, StringComparison.OrdinalIgnoreCase)) ??
               All.SelectMany(d => d.Alias.Select(a => (d, a)))
                   .Where(x => low.StartsWith(x.a, StringComparison.Ordinal) && (low.Length == x.a.Length || !char.IsLetterOrDigit(low[x.a.Length])))
                   .OrderByDescending(x => x.a.Length).Select(x => x.d).FirstOrDefault();
    }
}
