using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Dalamud.Plugin.Services;
using MitPlan.Core;

namespace MitPlan.Game;

/// <summary>The selected plan and player, and the clock that runs them.</summary>
public sealed class Session
{
    private static readonly string[] BuiltIn = ["ucob", "uwu", "tea", "dsr", "top", "fru", "dmu", "m9s", "m10s", "m11s", "m12s"];

    private readonly Configuration config;
    private readonly Action save;
    private readonly IPluginLog log;
    private readonly Dictionary<string, PlanData> original = [];
    private double skipped;

    public Session(Configuration config, Action save, IPluginLog log)
    {
        (this.config, this.save, this.log) = (config, save, log);
        Book = new SkillBook(Resource("skills.json"));
        foreach (var id in BuiltIn)
            original[id] = JsonSerializer.Deserialize<PlanData>(Resource(id + ".json"), PlanData.Json)!;
        Plan = null!;
        Clock = null!;
        Select(config.PlanId);
    }

    public SkillBook Book { get; }
    /// <summary>The selected plan with the player's edits.</summary>
    public PlanData Plan { get; private set; }
    public FightClock Clock { get; private set; }
    public Callouts Callouts { get; } = new();
    /// <summary>All presses of this player, including the ones on cooldown.</summary>
    public List<Press> Schedule { get; private set; } = [];
    public bool Testing { get; private set; }
    public Player Player => config.Player;

    public IEnumerable<PlanData> Plans => BuiltIn.Select(x => original[x]).Concat(config.CustomPlans);
    public bool IsBuiltIn(string id) => original.ContainsKey(id);
    public PlanData? ForDuty(uint cfc) => cfc == 0 ? null
        : Plans.FirstOrDefault(x => x.Cfc == cfc && x.Id == config.PlanId) ?? Plans.FirstOrDefault(x => x.Cfc == cfc);

    public double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency + skipped;
    public double Time => Clock.Time(Now);

    public void Select(string id)
    {
        var plan = Plans.FirstOrDefault(x => x.Id == id) ?? original["dmu"];
        if (config.PlanId != plan.Id)
        {
            config.PlanId = plan.Id;
            save();
        }
        Testing = false;
        Clock = new FightClock(plan);
        Clock.WentBack += Callouts.Rewind;
        Clock.Log += x => log.Debug($"[{plan.Id}] {x}");
        Callouts.Reset();
        Rebuild();
    }

    public void SetPlayer(Player player)
    {
        config.SetPlayer(player);
        save();
        Rebuild();
    }

    /// <summary>Applies edits and settings to the schedule. The running clock is left alone.</summary>
    public void Rebuild()
    {
        var plan = Plans.First(x => x.Id == config.PlanId);
        Plan = config.Edits.TryGetValue(plan.Id, out var edits) ? edits.Apply(plan) : plan;
        Schedule = Core.Schedule.Build(Plan, Book, Player, config.MaxLead);
        Callouts.Load([.. Schedule.Where(x => (config.ShowPersonal || !x.Skill.Def.Personal) && (config.ShowHealing || !x.Skill.Def.Heal))]);
    }

    public PlanEdits EditsFor(string id)
    {
        if (!config.Edits.TryGetValue(id, out var edits))
            config.Edits[id] = edits = new PlanEdits();
        return edits;
    }

    public void SaveEntry(Entry entry)
    {
        entry.Phase = Plan.PhaseAt(entry.T);
        if (config.CustomPlans.FirstOrDefault(x => x.Id == Plan.Id) is { } custom)
        {
            custom.Entries.RemoveAll(x => x.Id == entry.Id);
            custom.Entries.Add(entry);
            Replace(custom);
        }
        else if (original[Plan.Id].Entries.Any(x => x.Id == entry.Id))
            EditsFor(Plan.Id).Set(entry);
        else
        {
            var edits = EditsFor(Plan.Id);
            edits.Added.RemoveAll(x => x.Id == entry.Id);
            edits.Added.Add(entry);
        }
        save();
        Rebuild();
    }

    public void DeleteEntry(string id)
    {
        if (config.CustomPlans.FirstOrDefault(x => x.Id == Plan.Id) is { } custom)
        {
            custom.Entries.RemoveAll(x => x.Id == id);
            Replace(custom);
        }
        else
            EditsFor(Plan.Id).Remove(id);
        save();
        Rebuild();
    }

    public void RestoreEntry(string id)
    {
        var edits = EditsFor(Plan.Id);
        edits.Changed.Remove(id);
        edits.Removed.Remove(id);
        save();
        Rebuild();
    }

    public void ResetPlan()
    {
        config.Edits.Remove(Plan.Id);
        save();
        Rebuild();
    }

    /// <summary>Enemies that could be targeted in the last pulls, to pick the boss of a phase from.</summary>
    public Dictionary<uint, string> Bosses { get; } = [];

    /// <summary>Call after changing a custom plan's phases, timeline or entries.</summary>
    public void CustomChanged(PlanData plan)
    {
        PlanEditing.Tidy(plan);
        if (!Replace(plan))
            return;
        save();
        Select(plan.Id);
    }

    /// <summary>A new object, so that everything reading the old plan starts over.</summary>
    private bool Replace(PlanData plan)
    {
        var at = config.CustomPlans.FindIndex(x => x.Id == plan.Id);
        if (at < 0)
            return false;
        config.CustomPlans[at] = new PlanData
        {
            Id = plan.Id, Name = plan.Name, Cfc = plan.Cfc, Territory = plan.Territory, Level = plan.Level,
            Phases = plan.Phases, Timeline = plan.Timeline, Branches = plan.Branches, Entries = plan.Entries,
        };
        return true;
    }

    public void AddCustom(PlanData plan)
    {
        if (IsBuiltIn(plan.Id))
            plan.Id = "custom-" + Guid.NewGuid().ToString("N");
        config.CustomPlans.RemoveAll(x => x.Id == plan.Id);
        config.CustomPlans.Add(plan);
        save();
        Select(plan.Id);
    }

    public void DeleteCustom(string id)
    {
        config.CustomPlans.RemoveAll(x => x.Id == id);
        save();
        Select("dmu");
    }

    public void StartCombat()
    {
        Testing = false;
        Callouts.Reset();
        Clock.Start(Now);
    }

    public void StopCombat()
    {
        Testing = false;
        Clock.Stop();
        Callouts.Reset();
    }

    /// <summary>Plays the plan outside of combat, from the start of a phase.</summary>
    public void StartTest(int phase)
    {
        Callouts.Reset();
        Clock.Start(Now, phase == 0 ? 0 : Plan.Phases[phase].Start);
        Testing = true;
    }

    public void SkipTest(double seconds) => skipped += seconds;

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MitPlan.Data." + name)
                           ?? throw new FileNotFoundException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
