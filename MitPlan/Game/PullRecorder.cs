using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using MitPlan.Core;
using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;

namespace MitPlan.Game;

/// <summary>A saved pull. The file name tells what the list has to show.</summary>
public sealed record SavedPull(string Path, uint Cfc, DateTime Started, double Length);

/// <summary>While logging is on, writes down what the enemies do in every pull inside a duty. Off unless the player starts it.</summary>
public sealed class PullRecorder : IDisposable
{
    private const double CombatGrace = 12;
    private const int Keep = 60, MaxEvents = 60_000;

    private readonly Configuration config;
    private readonly Session session;
    private readonly CombatWatcher watcher;
    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IDutyState dutyState;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Func<Duty?> currentDuty;
    private readonly string folder;

    private readonly Dictionary<ulong, uint> casting = [];
    private readonly Dictionary<ulong, uint> targetable = [];
    private readonly HashSet<ulong> seen = [];
    private PullLog? pull;
    private double began;
    private double? dropped;
    private bool waitForCalm;

    public PullRecorder(Configuration config, Session session, CombatWatcher watcher, IFramework framework, ICondition condition, IObjectTable objects,
        IDutyState dutyState, IDataManager data, IPluginLog log, string folder, Func<Duty?> currentDuty)
    {
        (this.config, this.session, this.watcher, this.framework, this.condition, this.objects) = (config, session, watcher, framework, condition, objects);
        (this.dutyState, this.data, this.log, this.folder, this.currentDuty) = (dutyState, data, log, folder, currentDuty);
        watcher.EnemyActed += OnEnemyActed;
        framework.Update += OnUpdate;
        dutyState.DutyWiped += OnReset;
        dutyState.DutyRecommenced += OnReset;
        dutyState.DutyCompleted += OnReset;
    }

    /// <summary>Counts up whenever a pull was saved.</summary>
    public int Saved { get; private set; }
    public string Folder => folder;
    /// <summary>Length of the pull being logged right now.</summary>
    public double? Current => pull is null ? null : session.Now - began;

    public void Dispose()
    {
        dutyState.DutyCompleted -= OnReset;
        dutyState.DutyRecommenced -= OnReset;
        dutyState.DutyWiped -= OnReset;
        framework.Update -= OnUpdate;
        watcher.EnemyActed -= OnEnemyActed;
        Finish();
    }

    private void OnReset(IDutyStateEventArgs _)
    {
        Finish();
        waitForCalm = true;
    }

    private void OnUpdate(IFramework _)
    {
        if (!config.Logging && pull is null)
            return;
        try
        {
            Update();
        }
        catch (Exception e)
        {
            log.Error(e, "MitPlan could not log this frame");
        }
    }

    private void Update()
    {
        var fighting = condition[ConditionFlag.InCombat];
        waitForCalm &= fighting;
        var now = session.Now;
        if (pull is null)
        {
            if (!fighting || waitForCalm || currentDuty() is not { } here)
                return;
            pull = new PullLog { Cfc = here.Cfc, Duty = here.Name, Started = DateTime.Now };
            (began, dropped) = (now, null);
            casting.Clear();
            targetable.Clear();
        }
        // Combat can drop for a moment while every enemy is gone.
        dropped = fighting ? null : dropped ?? now;
        if (!config.Logging || now - dropped > CombatGrace || !condition[ConditionFlag.BoundByDuty])
        {
            Finish();
            // Stopped in the middle of a pull: starting again must not log half of one as a whole.
            waitForCalm = fighting;
            return;
        }

        seen.Clear();
        foreach (var o in objects)
        {
            if (o is not IBattleNpc npc || npc.BattleNpcKind is BattleNpcSubKind.Pet or BattleNpcSubKind.Buddy or BattleNpcSubKind.NpcPartyMember)
                continue;
            var id = npc.GameObjectId;
            seen.Add(id);
            if (!npc.IsCasting || npc.CastActionId == 0)
                casting.Remove(id);
            else if (!casting.TryGetValue(id, out var known) || known != npc.CastActionId)
            {
                casting[id] = npc.CastActionId;
                Write(LogKind.Cast, npc.CastActionId, ActionName(npc.CastActionId), id);
            }
            var up = npc.BattleNpcKind == BattleNpcSubKind.Combatant && npc.IsTargetable && !npc.IsDead && npc.CurrentHp > 1;
            if (up && targetable.TryAdd(id, npc.BaseId))
            {
                Write(LogKind.Target, npc.BaseId, npc.Name.TextValue, id, npc.MaxHp);
                if (npc.Name.TextValue.Length > 0 && session.Bosses.Count < 60)
                    session.Bosses[npc.BaseId] = npc.Name.TextValue;
            }
            else if (!up && targetable.Remove(id, out var gone))
                Write(LogKind.Gone, gone, "", id);
        }
        foreach (var id in targetable.Keys.Where(x => !seen.Contains(x)).ToList())
            if (targetable.Remove(id, out var gone))
                Write(LogKind.Gone, gone, "", id);
        foreach (var id in casting.Keys.Where(x => !seen.Contains(x)).ToList())
            casting.Remove(id);
    }

    private void OnEnemyActed(uint action, uint caster)
    {
        if (pull != null && ActionName(action) is { Length: > 0 } name)
            Write(LogKind.Ability, action, name, caster);
    }

    /// <summary>Empty for auto-attacks and actions without a name.</summary>
    private string ActionName(uint id) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id) is { } row && row.ActionCategory.RowId != 1 ? row.Name.ExtractText() : "";

    private void Write(LogKind kind, uint id, string name, ulong actor, uint hp = 0)
    {
        if (pull!.Events.Count < MaxEvents)
            pull.Events.Add(new LogEvent(Math.Round(session.Now - began, 2), kind, id, name, actor, hp));
    }

    /// <summary>Saves the pull, unless it was too short to be of use.</summary>
    private void Finish()
    {
        if (pull is not { } done)
            return;
        pull = null;
        done.Length = Math.Round((dropped ?? session.Now) - began, 1);
        if (done.Length < 10 || done.Events.Count == 0)
            return;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{done.Cfc}_{done.Started:yyyyMMdd-HHmmss}_{(int)done.Length}.json")), JsonSerializer.Serialize(done, PlanData.Json));
            foreach (var old in List(done.Cfc).Skip(Keep))
                File.Delete(old.Path);
            Saved++;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Error(e, "MitPlan could not save the log of this pull");
        }
    }

    /// <summary>The saved pulls of a duty, or of all of them, newest first.</summary>
    public List<SavedPull> List(uint? cfc = null)
    {
        if (!Directory.Exists(folder))
            return [];
        var found = new List<SavedPull>();
        foreach (var path in Directory.EnumerateFiles(folder, $"{(cfc is { } only ? only.ToString(CultureInfo.InvariantCulture) : "*")}_*.json"))
        {
            var parts = Path.GetFileNameWithoutExtension(path).Split('_');
            if (parts.Length == 3 && uint.TryParse(parts[0], out var id) && DateTime.TryParseExact(parts[1], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && int.TryParse(parts[2], out var length))
                found.Add(new SavedPull(path, id, at, length));
        }
        return [.. found.OrderByDescending(x => x.Started)];
    }

    public static Task<PullLog> Load(SavedPull saved) => Task.Run(() =>
        JsonSerializer.Deserialize<PullLog>(File.ReadAllText(saved.Path), PlanData.Json) ?? throw new InvalidDataException("The log is empty."));
}
