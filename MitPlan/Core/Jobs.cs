using System;
using System.Collections.Generic;
using System.Linq;

namespace MitPlan.Core;

public static class Jobs
{
    public static readonly string[] Tanks = ["WAR", "PLD", "DRK", "GNB"];
    public static readonly string[] Healers = ["WHM", "AST", "SCH", "SGE"];
    public static readonly string[] Melee = ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"];
    public static readonly string[] Ranged = ["BRD", "MCH", "DNC"];
    public static readonly string[] Casters = ["BLM", "SMN", "RDM", "PCT"];
    public static readonly string[] All = [.. Tanks, .. Healers, .. Melee, .. Ranged, .. Casters];

    public static bool IsTank(string job) => Tanks.Contains(job);

    public static string Group(string job) =>
        Tanks.Contains(job) ? "TANK" : Healers.Contains(job) ? "HEALER" : Melee.Contains(job) ? "MELEE"
        : Ranged.Contains(job) ? "RANGED" : Casters.Contains(job) ? "CASTER" : "";

    /// <summary>Party slots a job can take. FR and FC are the "double ranged" and "fake melee" columns some sheets have.</summary>
    public static string[] Slots(string job) => Group(job) switch
    {
        "TANK" => ["MT", "OT"],
        "HEALER" => ["H"],
        "MELEE" => ["M1", "M2"],
        "RANGED" => ["R1", "FR"],
        "CASTER" => ["R2", "FC"],
        _ => [],
    };

    public static string SlotName(string slot) => slot switch
    {
        "MT" => "MT (main tank)",
        "OT" => "OT (off tank)",
        "H" => "Healer",
        "M1" => "D1 (melee 1)",
        "M2" => "D2 (melee 2)",
        "R1" => "D3 (phys ranged)",
        "R2" => "D4 (caster)",
        "FR" => "Extra phys ranged (double ranged)",
        "FC" => "Extra caster (fake melee)",
        _ => slot,
    };
}

/// <summary>What the player picked in the popup.</summary>
public sealed record Player(string Job, string Slot, string CoTank)
{
    /// <summary>Corrects combinations that cannot exist, such as a healer in the MT slot.</summary>
    public Player Normalised()
    {
        var job = Jobs.All.Contains(Job) ? Job : "WAR";
        var slots = Jobs.Slots(job);
        var slot = slots.Contains(Slot) ? Slot : slots[0];
        var co = !Jobs.IsTank(job) ? CoTank
            : Jobs.IsTank(CoTank) && CoTank != job ? CoTank
            : Jobs.Tanks.First(x => x != job);
        return new Player(job, slot, co);
    }
}
