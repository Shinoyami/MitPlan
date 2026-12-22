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
