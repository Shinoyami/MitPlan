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
        KeepOldEdits();
        Plan = null!;
        Clock = null!;
        Select(config.PlanId);
    }

    public SkillBook Book { get; }
    /// <summary>The selected plan.</summary>
    public PlanData Plan { get; private set; }
    public FightClock Clock { get; private set; }
    public Callouts Callouts { get; } = new();
    /// <summary>All presses of this player, including the ones on cooldown.</summary>
    public List<Press> Schedule { get; private set; } = [];
    public bool Testing { get; private set; }
    public Player Player => config.Player;

    public IEnumerable<PlanData> Plans => BuiltIn.Select(x => original[x]).Concat(config.CustomPlans);
    public bool IsBuiltIn(string id) => original.ContainsKey(id);
    /// <summary>The plan to use on entering a duty: the player's own if it has priority, or else the official one. Without either, the one used last.</summary>
    public PlanData? ForDuty(uint cfc)
    {
        if (cfc == 0)
            return null;
        var plans = Plans.Where(x => x.Cfc == cfc).ToList();
        return plans.Find(x => x.Id == config.Priority.GetValueOrDefault(cfc)) ?? plans.Find(x => IsBuiltIn(x.Id))
            ?? plans.Find(x => x.Id == config.Chosen.GetValueOrDefault(cfc)) ?? plans.FirstOrDefault();
    }

    public bool HasPriority(PlanData plan) => plan.Cfc != 0 && config.Priority.GetValueOrDefault(plan.Cfc) == plan.Id;

    /// <summary>One plan for each duty can have priority, so this takes it from any other.</summary>
    public void SetPriority(PlanData plan, bool on)
    {
        if (on && plan.Cfc != 0)
            config.Priority[plan.Cfc] = plan.Id;
        else if (HasPriority(plan))
            config.Priority.Remove(plan.Cfc);
        save();
    }

    public double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency + skipped;
    public double Time => Clock.Time(Now);

    public void Select(string id)
    {
        var plan = Plans.FirstOrDefault(x => x.Id == id) ?? original["dmu"];
        if (config.PlanId != plan.Id || plan.Cfc != 0 && config.Chosen.GetValueOrDefault(plan.Cfc) != plan.Id)
        {
            config.PlanId = plan.Id;
            if (plan.Cfc != 0)
                config.Chosen[plan.Cfc] = plan.Id;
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

    /// <summary>Applies the plan and the settings to the schedule.</summary>
    public void Rebuild()
    {
        Plan = Plans.First(x => x.Id == config.PlanId);
        // A clock that is running keeps its place, so a plan can be edited during the fight.
        Clock.Use(Plan);
        Schedule = Core.Schedule.Build(Plan, Book, Player, config.MaxLead);
        Callouts.Load([.. Schedule.Where(x => (config.ShowPersonal || !x.Skill.Def.Personal) && (config.ShowHealing || !x.Skill.Def.Heal))]);
    }

    /// <summary>Official plans could be changed once. Those changes become a plan of the player's own, which is used where the changed one was.</summary>
    private void KeepOldEdits()
    {
        if (config.Edits.Count == 0)
            return;
        foreach (var (id, edits) in config.Edits.Where(x => x.Value is { Any: true } && IsBuiltIn(x.Key)).ToList())
        {
            var copy = Copy(edits.Apply(original[id]), $"{original[id].Name} (my changes)");
            config.CustomPlans.Add(copy);
            if (config.PlanId == id)
                config.PlanId = copy.Id;
            if (config.Chosen.GetValueOrDefault(copy.Cfc, id) == id)
                config.Priority.TryAdd(copy.Cfc, copy.Id);
        }
        config.Edits.Clear();
        save();
    }

    /// <summary>A copy of a plan that shares nothing with it.</summary>
    public PlanData CopyOf(string id, string name) => Copy(Plans.First(x => x.Id == id), name);

    private static PlanData Copy(PlanData plan, string name)
    {
        var copy = JsonSerializer.Deserialize<PlanData>(JsonSerializer.Serialize(plan, PlanData.Json), PlanData.Json)!;
        (copy.Id, copy.Name) = ("custom-" + Guid.NewGuid().ToString("N"), name);
        return copy;
    }

    /// <summary>Official plans stay as they are. Only the player's own can be changed.</summary>
    public void SaveEntry(Entry entry)
    {
        if (config.CustomPlans.FirstOrDefault(x => x.Id == Plan.Id) is not { } custom)
            return;
        entry.Phase = Plan.PhaseAt(entry.T);
        custom.Entries.RemoveAll(x => x.Id == entry.Id);
        custom.Entries.Add(entry);
        Replace(custom);
        save();
        Rebuild();
    }

    public void DeleteEntry(string id)
    {
        if (config.CustomPlans.FirstOrDefault(x => x.Id == Plan.Id) is not { } custom)
            return;
        custom.Entries.RemoveAll(x => x.Id == id);
        Replace(custom);
        save();
        Rebuild();
    }

    /// <summary>Enemies that could be targeted in the last pulls, to pick the boss of a phase from.</summary>
    public Dictionary<uint, string> Bosses { get; } = [];

    /// <summary>Call after changing a custom plan's phases, timeline or entries. It does not have to be the selected one.</summary>
    public void CustomChanged(PlanData plan)
    {
        PlanEditing.Tidy(plan);
        if (!Replace(plan))
            return;
        save();
        if (plan.Id == config.PlanId)
            Rebuild();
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

    /// <param name="select">Off to leave the selected plan alone. That also happens while its clock runs.</param>
    public void AddCustom(PlanData plan, bool select = true)
    {
        if (IsBuiltIn(plan.Id))
            plan.Id = "custom-" + Guid.NewGuid().ToString("N");
        config.CustomPlans.RemoveAll(x => x.Id == plan.Id);
        config.CustomPlans.Add(plan);
        save();
        if (select && Clock.State == ClockState.Stopped)
            Select(plan.Id);
    }

    public void DeleteCustom(string id)
    {
        foreach (var x in config.Priority.Where(x => x.Value == id).ToList())
            config.Priority.Remove(x.Key);
        config.CustomPlans.RemoveAll(x => x.Id == id);
        save();
        if (config.PlanId == id)
            Select("dmu");
    }

    /// <param name="since">How long the fight has been going, if the plan was only picked during it.</param>
    public void StartCombat(double since = 0)
    {
        Testing = false;
        Callouts.Reset();
        Clock.Start(Now, since);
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
