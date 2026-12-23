using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
using MitPlan.Core;
using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;

namespace MitPlan.Game;

/// <summary>Reads the fight from the game and hands it to the clock.</summary>
public sealed unsafe class CombatWatcher : IDisposable
{
    /// <summary>Combat can drop for a moment while every enemy is gone.</summary>
    private const double CombatGrace = 12;

    private readonly Session session;
    private readonly Configuration config;
    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IDutyState duty;
    private readonly IChatGui chat;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Hook<ActionEffectHandler.Delegates.Receive> hook;

    private readonly Dictionary<ulong, uint> casting = [];
    private readonly HashSet<ulong> targetable = [];
    private readonly HashSet<ulong> shown = [];
    private readonly HashSet<(ulong, uint)> statuses = [];
    private readonly HashSet<ulong> spawned = [];
    private readonly HashSet<ulong> seen = [];
    private uint bossHp;
    private double? combatDropped, combatBegan;
    private bool waitForCalm;

    private PlanData? textsFor;
    private readonly List<(SyncType Type, uint Id, string Text)> texts = [];
    private uint[] statusIds = [], spawnIds = [];

    public CombatWatcher(Session session, Configuration config, IFramework framework, ICondition condition, IObjectTable objects,
        IDutyState duty, IChatGui chat, IDataManager data, IGameInteropProvider interop, IPluginLog log)
    {
        (this.session, this.config, this.framework, this.condition, this.objects) = (session, config, framework, condition, objects);
        (this.duty, this.chat, this.data, this.log) = (duty, chat, data, log);
        hook = interop.HookFromAddress<ActionEffectHandler.Delegates.Receive>(ActionEffectHandler.Addresses.Receive.Value, OnActionEffect);
        hook.Enable();
        framework.Update += OnUpdate;
        chat.ChatMessage += OnChat;
        duty.DutyWiped += OnReset;
        duty.DutyRecommenced += OnReset;
        duty.DutyCompleted += OnReset;
    }

    public void Dispose()
    {
        duty.DutyCompleted -= OnReset;
        duty.DutyRecommenced -= OnReset;
        duty.DutyWiped -= OnReset;
        chat.ChatMessage -= OnChat;
        framework.Update -= OnUpdate;
        hook.Dispose();
    }

    /// <summary>An enemy ability resolved: action id, caster id. Also outside of fights that have a plan.</summary>
    public event Action<uint, uint>? EnemyActed;

    private bool Live => session.Clock.State != ClockState.Stopped && !session.Testing;

    private void OnReset(IDutyStateEventArgs args)
    {
        Stop();
        // The combat flag lingers after a wipe and must not start the next pull.
        waitForCalm = true;
    }

    private void Stop()
    {
        if (Live)
            session.StopCombat();
        combatDropped = null;
        Forget();
    }

    private void Forget()
    {
        casting.Clear();
        targetable.Clear();
        shown.Clear();
        statuses.Clear();
        spawned.Clear();
        bossHp = 0;
    }

    private void OnUpdate(IFramework _)
    {
        try
        {
            Update();
        }
        catch (Exception e)
        {
            log.Error(e, "MitPlan could not read this frame");
        }
    }

    private void Update()
    {
        var now = session.Now;
        // Only the duty the plan is for may start it; hunts and other fights must not.
        var here = session.Plan.Cfc != 0 && GameMain.Instance()->CurrentContentFinderConditionId == session.Plan.Cfc;
        var fighting = condition[ConditionFlag.InCombat];
        waitForCalm &= fighting;
        combatBegan = fighting ? combatBegan ?? now : null;
        if (here && fighting && !waitForCalm)
        {
            combatDropped = null;
            if (!Live)
            {
                Forget();
                session.StartCombat(now - combatBegan!.Value);
            }
        }
        else if (Live)
        {
            combatDropped ??= now;
            if (!here || now - combatDropped > CombatGrace)
                Stop();
        }

        if (Live)
            session.Clock.Tick(now, ReadEnemies(now));
        else
            session.Clock.Tick(now);
    }

    private Enemies ReadEnemies(double now)
    {
        LoadTexts();
        var any = false;
        var fresh = false;
        var standing = false;
        seen.Clear();
        foreach (var o in objects)
        {
            if (spawnIds.Length > 0 && spawnIds.Contains(o.BaseId) && spawned.Add(o.GameObjectId))
                session.Clock.OnSignal(SyncType.Spawn, o.BaseId, now);
            if (statusIds.Length > 0 && o is IBattleChara holder)
                ReadStatuses(holder, now);
            // Some mechanics are cast by invisible helpers, so casts are read from every NPC.
            if (o is not IBattleNpc npc || npc.BattleNpcKind is BattleNpcSubKind.Pet or BattleNpcSubKind.Buddy or BattleNpcSubKind.NpcPartyMember)
                continue;
            seen.Add(npc.GameObjectId);
            ReadCast(npc, now);

            var present = npc.IsTargetable && !npc.IsDead;
            if (!present)
                shown.Remove(npc.GameObjectId);
            else if (shown.Add(npc.GameObjectId))
                session.Clock.OnSignal(SyncType.Target, npc.BaseId, now);

            // A boss held at 1 HP is finished even though it is still standing there.
            var enemy = npc.BattleNpcKind == BattleNpcSubKind.Combatant && present;
            standing |= enemy;
            var up = enemy && npc.CurrentHp > 1;
            if (!up)
            {
                targetable.Remove(npc.GameObjectId);
                continue;
            }
            any = true;
            if (!targetable.Add(npc.GameObjectId))
                continue;
            if (npc.Name.TextValue is { Length: > 0 } name && session.Bosses.Count < 60)
                session.Bosses[npc.BaseId] = name;
            fresh |= npc.MaxHp >= bossHp / 2 && npc.CurrentHp >= npc.MaxHp * 0.99;
            bossHp = Math.Max(bossHp, npc.MaxHp);
        }
        // Forget enemies that left without going through "untargetable" first.
        targetable.IntersectWith(seen);
        shown.IntersectWith(seen);
        foreach (var gone in casting.Keys.Where(x => !seen.Contains(x)).ToList())
            casting.Remove(gone);
        return new Enemies(any, fresh, standing);
    }

    private void ReadCast(IBattleNpc npc, double now)
    {
        if (!npc.IsCasting || npc.CastActionId == 0)
        {
            casting.Remove(npc.GameObjectId);
            return;
        }
        if (casting.TryGetValue(npc.GameObjectId, out var known) && known == npc.CastActionId)
            return;
        casting[npc.GameObjectId] = npc.CastActionId;
        // The cast may have begun a few frames ago.
        session.Clock.OnCast(npc.CastActionId, Math.Max(0, npc.TotalCastTime - npc.CurrentCastTime), now);
    }

    private void ReadStatuses(IBattleChara who, double now)
    {
        foreach (var id in statusIds)
        {
            var has = false;
            foreach (var s in who.StatusList)
                has |= s.StatusId == id;
            if (!has)
                statuses.Remove((who.GameObjectId, id));
            else if (statuses.Add((who.GameObjectId, id)))
                session.Clock.OnSignal(SyncType.Status, id, now);
        }
    }

    private void OnActionEffect(uint casterId, Character* caster, System.Numerics.Vector3* position, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        hook.Original(casterId, caster, position, header, effects, targets);
        try
        {
            if (header->ActionType != (byte)ActionType.Action)
                return;
            var id = header->ActionId;
            // Player ids start with 1, NPC ids with 4.
            var enemy = casterId >> 28 == 4;
            if (enemy)
                EnemyActed?.Invoke(id, casterId);
            if (session.Clock.State == ClockState.Stopped)
                return;
            var now = session.Now;
            if (objects.LocalPlayer is { } me && me.EntityId == casterId)
            {
                if (config.HideWhenPressed)
                    session.Callouts.Used(id, session.Clock.Phase, session.Clock.Time(now));
            }
            else if (Live && enemy)
                session.Clock.OnAbility(id, now);
        }
        catch (Exception e)
        {
            log.Error(e, "MitPlan could not read an action");
        }
    }

    private void OnChat(IHandleableChatMessage message)
    {
        if (!Live || texts.Count == 0 || message.LogKind is not (XivChatType.NPCDialogue or XivChatType.NPCDialogueAnnouncements))
            return;
        var said = Letters(message.Message.TextValue);
        var now = session.Now;
        foreach (var (type, id, text) in texts)
            if (text.Length > 0 && said.Contains(text, StringComparison.Ordinal))
                session.Clock.OnSignal(type, id, now);
    }

    /// <summary>Looks up, in the client's language, the lines this fight's timeline listens for.</summary>
    private void LoadTexts()
    {
        var plan = session.Clock.Plan;
        if (ReferenceEquals(plan, textsFor))
            return;
        textsFor = plan;
        uint[] Ids(SyncType type) => [.. plan.Timeline.Where(x => x.Type == type).SelectMany(x => x.Ids).Select(x => Convert.ToUInt32(x, 16)).Distinct()];
        statusIds = Ids(SyncType.Status);
        spawnIds = Ids(SyncType.Spawn);
        texts.Clear();
        foreach (var id in Ids(SyncType.Yell))
            if (data.GetExcelSheet<NpcYell>().GetRowOrDefault(id) is { } row)
                texts.Add((SyncType.Yell, id, Letters(row.Text.ExtractText())));
        foreach (var id in Ids(SyncType.Dialogue))
            if (data.GetExcelSheet<InstanceContentTextData>().GetRowOrDefault(id) is { } row)
                texts.Add((SyncType.Dialogue, id, Letters(row.Text.ExtractText())));
    }

    /// <summary>Line breaks, soft hyphens and punctuation differ between the sheet and the chat log.</summary>
    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
