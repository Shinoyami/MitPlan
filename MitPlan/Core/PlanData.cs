using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MitPlan.Core;

/// <summary>A fight: its phases, cactbot-style timeline and mitigation entries. Times are timeline seconds.</summary>
public sealed class PlanData
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public uint Cfc { get; set; }
    public uint Territory { get; set; }
    public int Level { get; set; } = 100;
    public List<Phase> Phases { get; set; } = [];
    public List<TimelineRow> Timeline { get; set; } = [];
    public List<Entry> Entries { get; set; } = [];
    /// <summary>Stretches of the timeline that stand for the same moments of the fight, in another order.</summary>
    public List<Branch> Branches { get; set; } = [];

    /// <summary>What to subtract from a time to show it as time into the phase.</summary>
    public double Origin(int phase, double t) => Phases[phase].Start + (BranchAt(t)?.Shift ?? 0);

    public Branch? BranchAt(double t) => Branches.FirstOrDefault(x => t >= x.Start && t <= x.End);

    public int PhaseAt(double t)
    {
        var found = 0;
        for (var i = 1; i < Phases.Count; i++)
            if (t >= Phases[i].Start)
                found = i;
        return found;
    }

    public double PhaseEnd(int phase) => phase + 1 < Phases.Count ? Phases[phase + 1].Start : double.MaxValue;

    /// <summary>The sheet has its own column for this slot.</summary>
    public bool HasSlot(string slot) => Entries.Any(x => x.Who.Slots.Contains(slot));
}

public sealed class Branch
{
    public string Name { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
    public double Shift { get; set; }
}

public sealed class Phase
{
    public string Name { get; set; } = "";
    public double Start { get; set; }
    /// <summary>Clock value to assume the moment the previous phase ends, when the gap between them is fixed.</summary>
    public double? AfterPrev { get; set; }
    /// <summary>Clock value the moment this phase's boss dies, for phases that go on after that (Pure of Heart, tank LB).</summary>
    public double? AfterKill { get; set; }
}

public enum SyncType
{
    None,
    /// <summary>An enemy starts casting.</summary>
    Cast,
    /// <summary>An enemy ability resolves.</summary>
    Ability,
    /// <summary>NPC speech bubble line (NpcYell row).</summary>
    Yell,
    /// <summary>Boss dialogue (InstanceContentTextData row).</summary>
    Dialogue,
    Status,
    /// <summary>An object with this base id appears.</summary>
    Spawn,
    /// <summary>The enemy with this base id becomes targetable. The surest sign that a phase has begun.</summary>
    Target,
}

public sealed class TimelineRow
{
    public double T { get; set; }
    public string Name { get; set; } = "";
    public double Dur { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SyncType Type { get; set; }
    /// <summary>Hexadecimal game ids, any of which matches.</summary>
    public string[] Ids { get; set; } = [];
    public double Before { get; set; }
    public double After { get; set; }
    public double? Jump { get; set; }
    /// <summary>Jump when the clock arrives here even if nothing was seen.</summary>
    public bool Force { get; set; }

    private HashSet<uint>? parsed;
    public bool Matches(uint id) => (parsed ??= [.. Ids.Select(x => Convert.ToUInt32(x, 16))]).Contains(id);

    [JsonIgnore] public bool Hidden => Name.StartsWith("--", StringComparison.Ordinal) || Name.Length == 0;
    [JsonIgnore] public bool Untargetable => Name.Contains("untargetable", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool Targetable => !Untargetable && Name.Contains("targetable", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Who an entry is for. Every filled-in condition has to hold.</summary>
public sealed class Audience
{
    public string[] Slots { get; set; } = [];
    public string[] Jobs { get; set; } = [];
    /// <summary>Co-tank job.</summary>
    public string[] Co { get; set; } = [];
    /// <summary>Tank priority list: this entry belongs to whichever of the two tanks comes first in it.</summary>
    public string[] Prio { get; set; } = [];

    public bool Matches(Player p)
    {
        if (Slots.Length > 0 && !Slots.Contains(p.Slot))
            return false;
        if (Jobs.Length > 0 && !Jobs.Contains(p.Job))
            return false;
        if (Co.Length > 0 && !Co.Contains(p.CoTank))
            return false;
        if (Prio.Length == 0)
            return true;
        int me = Array.IndexOf(Prio, p.Job), other = Array.IndexOf(Prio, p.CoTank);
        return me >= 0 && (other < 0 || me < other);
    }

    public Audience Clone() => new() { Slots = [.. Slots], Jobs = [.. Jobs], Co = [.. Co], Prio = [.. Prio] };

    public override string ToString()
    {
        var parts = new List<string>();
        if (Slots.Length > 0) parts.Add(string.Join("/", Slots));
        if (Jobs.Length > 0) parts.Add(string.Join("/", Jobs));
        if (Prio.Length > 0) parts.Add(string.Join(">", Prio));
        if (Co.Length > 0) parts.Add("with " + string.Join("/", Co));
        return parts.Count == 0 ? "Anyone" : string.Join(" ", parts);
    }
}

/// <summary>One skill for one hit (or one run of hits).</summary>
public sealed class Entry
{
    public string Id { get; set; } = "";
    public int Phase { get; set; }
    /// <summary>First hit to cover.</summary>
    public double T { get; set; }
    /// <summary>Last hit to cover.</summary>
    public double End { get; set; }
    public string Mech { get; set; } = "";
    public string Skill { get; set; } = "";
    public Audience Who { get; set; } = new();
    public string Note { get; set; } = "";
    /// <summary>Should still be running from the previous press: extends that press, never asks for a new one.</summary>
    public bool Carry { get; set; }
    /// <summary>Only for whoever the fight picks, so it says nothing about the skill being used up.</summary>
    public bool Maybe { get; set; }
    /// <summary>"tank" (any tank pair) or "duo" (one tank pair).</summary>
    public string Set { get; set; } = "";
    public string Src { get; set; } = "";

    public Entry Clone()
    {
        var copy = (Entry)MemberwiseClone();
        copy.Who = Who.Clone();
        return copy;
    }
}

/// <summary>The player's changes to a built-in plan, kept apart so plan updates do not wipe them.</summary>
public sealed class PlanEdits
{
    public Dictionary<string, Entry> Changed { get; set; } = [];
    public HashSet<string> Removed { get; set; } = [];
    public List<Entry> Added { get; set; } = [];

    [JsonIgnore] public bool Any => Changed.Count + Removed.Count + Added.Count > 0;

    public PlanData Apply(PlanData plan) => new()
    {
        Id = plan.Id, Name = plan.Name, Cfc = plan.Cfc, Territory = plan.Territory, Level = plan.Level,
        Phases = plan.Phases, Timeline = plan.Timeline, Branches = plan.Branches,
        Entries =
        [
            .. plan.Entries.Where(x => !Removed.Contains(x.Id)).Select(x => Changed.GetValueOrDefault(x.Id) ?? x)
                .Concat(Added).OrderBy(x => x.T).ThenBy(x => x.Skill, StringComparer.Ordinal),
        ],
    };

    /// <summary>Stores an edited copy of an entry.</summary>
    public void Set(Entry entry)
    {
        var i = Added.FindIndex(x => x.Id == entry.Id);
        if (i >= 0)
            Added[i] = entry;
        else
            Changed[entry.Id] = entry;
    }

    public void Remove(string id)
    {
        if (Added.RemoveAll(x => x.Id == id) == 0)
            Removed.Add(id);
        Changed.Remove(id);
    }
}
