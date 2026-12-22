using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MitPlan.Core;

/// <summary>Turns the JSON that MitPlanRecorder exports into a plan.</summary>
public static class RecorderImport
{
    private sealed record Fight(string? Id, string? Name, uint ContentFinderConditionId, List<FightPhase>? Phases,
        List<Trigger>? SyncTriggers, List<Item>? Timeline, List<Event>? EncounterTimeline);
    private sealed record FightPhase(string? Name, double StartSeconds);
    private sealed record Trigger(int EventType, uint EventId, double TimelineSeconds, string? Name, string? ResultPhase);
    private sealed record Item(string? Id, double TimeSeconds, string? Skill, string? Note, string? TargetJob, string? TargetRole, string? TargetCoTankJob);
    private sealed record Event(double TimeSeconds, double DurationSeconds, string? Name, int? EventType, List<uint>? EventIds,
        double WindowBeforeSeconds, double WindowAfterSeconds);

    public static PlanData? Read(string json, SkillBook book, int level)
    {
        Fight? f;
        try
        {
            f = JsonSerializer.Deserialize<Fight>(json, PlanData.Json);
        }
        catch (JsonException)
        {
            return null;
        }
        if (f is null || string.IsNullOrWhiteSpace(f.Name) || (f.Timeline is null && f.EncounterTimeline is null))
            return null;

        var plan = new PlanData
        {
            Id = string.IsNullOrWhiteSpace(f.Id) ? "recorded-" + Guid.NewGuid().ToString("N") : f.Id,
            Name = f.Name,
            Cfc = f.ContentFinderConditionId,
            Level = level,
            Phases = [.. (f.Phases ?? []).OrderBy(x => x.StartSeconds).Select(x => new Phase { Name = x.Name ?? "Phase", Start = x.StartSeconds })],
            Timeline = [.. (f.EncounterTimeline ?? []).Select(x => new TimelineRow
            {
                T = x.TimeSeconds, Name = x.Name ?? "", Dur = x.DurationSeconds, Before = x.WindowBeforeSeconds, After = x.WindowAfterSeconds,
                Type = Kind(x.EventType, x.EventIds), Ids = [.. (x.EventIds ?? []).Select(i => i.ToString("X"))],
            })],
        };
        if (plan.Phases.Count == 0)
            plan.Phases.Add(new Phase { Name = "P1" });
        plan.Phases[0].Start = 0;

        // The cast that opens a phase may come at any time after the previous phase began.
        foreach (var t in (f.SyncTriggers ?? []).Where(x => !string.IsNullOrEmpty(x.ResultPhase)))
        {
            var kind = t.EventType == 0 ? SyncType.Cast : SyncType.Ability;
            var row = plan.Timeline.FirstOrDefault(x => x.Type == kind && x.Matches(t.EventId) && Math.Abs(x.T - t.TimelineSeconds) <= 1);
            if (row is null)
                plan.Timeline.Add(row = new TimelineRow { T = t.TimelineSeconds, Name = t.Name ?? "", Type = kind, Ids = [t.EventId.ToString("X")], After = 20 });
            var phase = plan.PhaseAt(row.T + 1);
            row.Before = Math.Max(row.Before, row.T - (phase > 0 ? plan.Phases[phase - 1].Start : 0));
        }
        plan.Timeline.Sort((a, b) => a.T.CompareTo(b.T));

        foreach (var x in f.Timeline ?? [])
        {
            if (string.IsNullOrWhiteSpace(x.Skill))
                continue;
            var def = book.Match(x.Skill);
            var mech = (x.Note ?? "").Split('|', 2)[^1].Trim();
            plan.Entries.Add(new Entry
            {
                Id = string.IsNullOrWhiteSpace(x.Id) ? Guid.NewGuid().ToString("N") : x.Id, T = x.TimeSeconds, End = x.TimeSeconds, Phase = plan.PhaseAt(x.TimeSeconds),
                Mech = mech, Skill = def?.Key ?? "text", Note = def is null ? x.Skill.Trim() : "", Src = "recorder " + x.Id, Who = Target(x),
            });
        }
        return plan;
    }

    private static SyncType Kind(int? type, List<uint>? ids) =>
        ids is not { Count: > 0 } ? SyncType.None : type switch { 0 => SyncType.Cast, 1 => SyncType.Ability, 2 => SyncType.Status, _ => SyncType.None };

    private static Audience Target(Item x)
    {
        var who = new Audience();
        if (Jobs.All.Contains(x.TargetJob))
            who.Jobs = [x.TargetJob!];
        if (Jobs.IsTank(x.TargetCoTankJob ?? ""))
            who.Co = [x.TargetCoTankJob!];
        var role = x.TargetRole ?? "";
        if (role is "MT" or "OT")
            who.Slots = [role];
        else if (role.Contains("D1")) who.Slots = ["M1"];
        else if (role.Contains("D2")) who.Slots = ["M2"];
        else if (role.Contains("D3")) who.Slots = ["R1"];
        else if (role.Contains("D4")) who.Slots = ["R2"];
        else if (who.Jobs.Length == 0 && role.Contains("H1")) who.Jobs = ["WHM", "AST"];
        else if (who.Jobs.Length == 0 && role.Contains("H2")) who.Jobs = ["SCH", "SGE"];
        return who;
    }
}
