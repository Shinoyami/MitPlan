using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MitPlan.Core;

public enum MomentKind
{
    /// <summary>An enemy uses an ability, with or without a cast.</summary>
    Action,
    /// <summary>An enemy can be targeted.</summary>
    Appears,
    /// <summary>Nothing is left to hit for a while.</summary>
    Away,
}

/// <summary>Something that happened in a logged pull, and where the clock of a plan was at that moment.</summary>
public sealed class Moment
{
    public MomentKind Kind { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Seconds since the pull.</summary>
    public double T { get; init; }
    /// <summary>When it hit, for an action that did.</summary>
    public double? Hit { get; set; }
    /// <summary>Its last hit, or when there was something to target again.</summary>
    public double Last { get; set; }
    public bool Cast { get; init; }
    public HashSet<uint> CastIds { get; } = [];
    /// <summary>What hits, or the enemy that appears.</summary>
    public HashSet<uint> Ids { get; } = [];

    /// <summary>What the clock shows when it hits, or appears, before it corrects anything.</summary>
    public double Clock { get; set; }
    /// <summary>The phase the clock is in just before.</summary>
    public int Phase { get; set; }
    /// <summary>The row of the plan it corrects the clock with.</summary>
    public TimelineRow? Row { get; set; }
    /// <summary>The phase that begins with it.</summary>
    public int? Starts { get; set; }

    internal double Lead => Hit is { } hit ? hit - T : 0;
    internal IEnumerable<uint> AllIds => CastIds.Concat(Ids);
}

/// <summary>
/// Lays a logged pull next to a plan, so that the player can say which action belongs to which mechanic. The pull is played through the
/// same clock as in the fight, so what is shown here is what will happen there.
/// </summary>
public sealed class PullSync
{
    /// <summary>Hidden row that begins a phase with an action.</summary>
    private const string Opener = "--phase--";
    /// <summary>Several targets, helpers or quick repeats are one action.</summary>
    private const double Together = 3.5;
    private const double Away = 3, LongestCast = 30;
    /// <summary>An action can only be a mechanic this close to it, in seconds.</summary>
    public const double Farthest = 120;

    private readonly List<LogEvent> events;
    private readonly Dictionary<LogEvent, Moment> of = new(ReferenceEqualityComparer.Instance);

    public List<Moment> Moments { get; } = [];

    public PullSync(PullLog log)
    {
        events = [.. log.Events.OrderBy(x => x.T)];
        var standing = new HashSet<ulong>();
        foreach (var e in events)
            switch (e.Kind)
            {
                case LogKind.Cast when e.Name.Length > 0:
                    if (Moments.FindLast(x => x.Kind == MomentKind.Action && x.Name == e.Name) is not { Cast: true } same || e.T - same.T > Together || same.Hit != null)
                        Moments.Add(same = new Moment { Kind = MomentKind.Action, Name = e.Name, T = e.T, Last = e.T, Cast = true });
                    same.CastIds.Add(e.Id);
                    of[e] = same;
                    break;
                case LogKind.Ability when e.Name.Length > 0:
                    var hit = Moments.Find(x => x is { Cast: true, Hit: null } && x.CastIds.Contains(e.Id) && e.T - x.T <= LongestCast) ??
                        Moments.FindLast(x => x.Kind == MomentKind.Action && x.Name == e.Name);
                    if (hit is null || (hit.Hit is null ? e.T - hit.T > LongestCast : e.T - hit.Last > Together))
                        Moments.Add(hit = new Moment { Kind = MomentKind.Action, Name = e.Name, T = e.T });
                    hit.Hit ??= e.T;
                    hit.Last = e.T;
                    // Only what hits first says when it began.
                    if (e.T - hit.Hit < 0.3)
                        hit.Ids.Add(e.Id);
                    of[e] = hit;
                    break;
                case LogKind.Target:
                    if (standing.Count == 0 && Moments.FindLast(x => x.Kind == MomentKind.Away) is { } away && away.Last == away.T)
                    {
                        away.Last = e.T;
                        if (e.T - away.T < Away)
                            Moments.Remove(away);
                    }
                    standing.Add(e.Actor);
                    if (Moments.FindLast(x => x.Kind == MomentKind.Appears && x.Ids.Contains(e.Id)) is not { } there || e.T - there.T > Together)
                        Moments.Add(there = new Moment { Kind = MomentKind.Appears, Name = e.Name, T = e.T, Last = e.T });
                    there.Ids.Add(e.Id);
                    of[e] = there;
                    break;
                case LogKind.Gone:
                    if (standing.Remove(e.Actor) && standing.Count == 0)
                        Moments.Add(new Moment { Kind = MomentKind.Away, T = e.T, Last = e.T });
                    break;
            }
        Moments = [.. Moments.OrderBy(x => x.T)];
    }

    /// <summary>Plays the pull through the clock of the plan.</summary>
    public void Follow(PlanData plan)
    {
        var clock = new FightClock(plan);
        clock.Start(0);
        foreach (var x in Moments)
            (x.Clock, x.Phase, x.Row, x.Starts) = (-1, 0, null, null);
        var standing = new HashSet<ulong>();
        var known = new HashSet<uint>();
        double now = 0;
        uint most = 0;
        foreach (var e in events)
        {
            for (; now + 0.25 < e.T; now += 0.25)
                clock.Tick(now, new Enemies(standing.Count > 0, false));
            now = Math.Max(now, e.T);
            clock.Tick(now, new Enemies(standing.Count > 0, false));
            var (t, phase, m) = (clock.Time(now), clock.Phase, of.GetValueOrDefault(e));
            if (m is { Clock: < 0 })
                (m.Clock, m.Phase) = (t + m.Lead, phase);
            switch (e.Kind)
            {
                case LogKind.Cast:
                    var lead = m?.Hit is { } hit && hit > now ? hit - now : 0;
                    if (m != null)
                        m.Row ??= clock.Best(SyncType.Cast, e.Id, t) ?? (lead > 0 ? clock.Best(SyncType.Ability, e.Id, t + lead) : null);
                    clock.OnCast(e.Id, lead, now);
                    break;
                case LogKind.Ability:
                    if (m != null)
                        m.Row ??= clock.Best(SyncType.Ability, e.Id, t);
                    clock.OnAbility(e.Id, now);
                    break;
                case LogKind.Target:
                    if (m != null)
                        m.Row ??= clock.Best(SyncType.Target, e.Id, t);
                    clock.OnSignal(SyncType.Target, e.Id, now);
                    standing.Add(e.Actor);
                    clock.Tick(now, new Enemies(true, known.Add(e.Id) && e.Hp >= most / 2));
                    most = Math.Max(most, e.Hp);
                    break;
                case LogKind.Gone:
                    standing.Remove(e.Actor);
                    break;
            }
            if (m != null && clock.Phase > phase)
                m.Starts = clock.Phase;
        }
        // Nothing of its own happens when the boss leaves, so it goes by what is around it.
        foreach (var x in Moments.Where(x => x.Clock < 0))
        {
            var last = Moments.FindLast(y => y.T <= x.T && y.Clock >= 0);
            (x.Clock, x.Phase) = last is null ? (x.T, 0) : (After(last) + x.T - (last.Hit ?? last.T), last.Starts ?? last.Phase);
        }
    }

    /// <summary>What the clock shows just after a moment.</summary>
    private static double After(Moment x) => x.Row is { } row ? row.Jump ?? row.T : x.Clock;

    /// <summary>The one of them this most likely is: the closest one with its name, or else one at almost the same time.</summary>
    public static TimelineRow? Guess(IEnumerable<TimelineRow> mechanics, Moment m)
    {
        var near = mechanics.Where(x => x.Type == SyncType.None).OrderBy(x => Math.Abs(x.T - m.Clock)).ToList();
        return near.FirstOrDefault(x => Math.Abs(x.T - m.Clock) <= 20 && Alike(x.Name, m.Name)) ?? near.FirstOrDefault(x => Math.Abs(x.T - m.Clock) <= 4);
    }

    /// <summary>
    /// The parts of the plan it could be: those close to it in the same phase. Mits without a mechanic get a row of their own,
    /// which is not in the plan until it is synced.
    /// </summary>
    public static List<TimelineRow> Mechanics(PlanData plan, Moment m)
    {
        if (m.Hit is null)
            return [];
        var rows = plan.Timeline.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable).ToList();
        foreach (var x in plan.Entries)
            if (!rows.Any(y => Math.Abs(y.T - x.T) < 0.06))
                rows.Add(new TimelineRow { T = x.T, Name = x.Mech.Trim().Length > 0 ? x.Mech.Trim() : "Mitigation", Dur = Math.Round(Math.Max(0, x.End - x.T), 1) });
        var phase = m.Starts ?? m.Phase;
        return [.. rows.Where(x => plan.PhaseAt(x.T) == phase && Math.Abs(x.T - m.Clock) <= Farthest).OrderBy(x => x.T)];
    }

    private static bool Alike(string a, string b)
    {
        (a, b) = (Plain(a), Plain(b));
        return a.Length > 2 && b.Length > 2 && (a.Contains(b) || b.Contains(a));
        static string Plain(string x) => string.Concat(x.Where(char.IsLetter)).ToLowerInvariant();
    }

    /// <summary>From now on this action corrects the clock.</summary>
    /// <param name="to">The mechanic it is. Null: it has none, and the clock should show then what it did in this pull.</param>
    /// <param name="mechanic">Without a mechanic: make one of it.</param>
    /// <returns>Why it is not possible, or null.</returns>
    public string? Sync(PlanData plan, Moment m, TimelineRow? to, bool mechanic = false)
    {
        if (m.Kind != MomentKind.Action)
            return "Only an action can be a mechanic.";
        var at = to?.T ?? Math.Round(m.Clock, 1);
        var others = Moments.Where(x => x != m && x.Kind == MomentKind.Action && x.AllIds.Intersect(m.AllIds).Any()).Select(x => x.Clock - m.Clock).ToList();
        // After the end of the log it may well be used again.
        var unseen = Math.Max(40, events[^1].T - m.T);
        double next = others.Where(x => x > 0).DefaultIfEmpty(unseen).Min(), before = others.Where(x => x <= 0).Select(x => -x).DefaultIfEmpty(Farthest * 2).Min(), off = at - m.Clock;
        if (Math.Abs(off) > Farthest)
            return "That mechanic is more than 2 minutes away from this action.";
        if (off > next / 2 || -off > before / 2)
            return $"{m.Name} is used again too close to it, so MitPlan could not tell which one it sees. Correct the time of the mechanic first, or sync another action.";
        // Trusted over half the way to the next time the same action is used, and at least as far as the plan was off. Half a
        // minute is enough: bosses pick some actions at random, and a wider net caught the wrong ones in other pulls.
        var phase = plan.PhaseAt(at);
        double early = Math.Clamp(before / 2 - 1, 0.5, 30) + Math.Max(0, off), late = Math.Clamp(next / 2 - 1, 0.5, 20) + Math.Max(0, -off);
        var row = new TimelineRow
        {
            T = at, Name = to?.Name ?? (mechanic ? m.Name : $"--{m.Name}--"), Dur = to?.Dur ?? (mechanic ? Math.Round(m.Last - (m.Hit ?? m.Last), 1) : 0),
            Type = m.Hit != null ? SyncType.Ability : SyncType.Cast, Ids = Hex(m.Hit != null ? m.Ids : m.CastIds),
            Before = Math.Round(Math.Min(early, Math.Min(Farthest, at - plan.Phases[phase].Start + 2)), 1), After = Math.Round(Math.Min(late, Math.Min(Farthest, plan.PhaseEnd(phase) - at)), 1),
            Jump = to?.Jump, Force = to?.Force ?? false,
        };
        if (m.Row is { } old && old != to)
            Remove(plan, old);
        if (to is null)
        {
            plan.Timeline.Add(row);
            return null;
        }
        // One mechanic can have several actions, such as fire or ice.
        if (to.Type == row.Type && !to.Ids.Any(x => row.Ids.Contains(x, StringComparer.OrdinalIgnoreCase)))
            (row.Ids, row.Before, row.After) = ([.. to.Ids, .. row.Ids], Math.Max(to.Before, row.Before), Math.Max(to.After, row.After));
        if (plan.Timeline.IndexOf(to) is >= 0 and var place)
            plan.Timeline[place] = row;
        else
            plan.Timeline.Add(row);
        return null;
    }

    /// <summary>From now on this begins a phase.</summary>
    /// <param name="phase">Which one, or null for a new one that begins here.</param>
    /// <returns>Why it is not possible, or null.</returns>
    public string? StartPhase(PlanData plan, Moment m, int? phase)
    {
        if (m.Kind == MomentKind.Away)
            return "A phase begins with something that appears or acts.";
        if (phase is { } p && (p <= 0 || p >= plan.Phases.Count))
            return "The first phase begins with the pull.";
        return Try(plan, () => Begin(plan, m, phase));
    }

    /// <summary>This mechanic and everything after it in its phase become a new phase, which begins with this moment.</summary>
    /// <returns>Why it is not possible, or null.</returns>
    public string? Separate(PlanData plan, double from, string name, Moment m) =>
        m.Kind == MomentKind.Away || m.Phase != plan.PhaseAt(from) || Math.Abs(m.Clock - from) > Farthest
            ? "Pick something close to the mechanic the phase begins with."
            : Try(plan, () => Begin(plan, m, null, (from, name)));

    /// <summary>What a new phase could begin with, if this is its first mechanic: everything within 2 minutes that does not begin one already.</summary>
    public List<Moment> Openings(PlanData plan, double from) =>
        [.. Moments.Where(x => x.Kind != MomentKind.Away && x.Starts is null && x.Clock - x.Lead >= 1 && x.Phase == plan.PhaseAt(from) && Math.Abs(x.Clock - from) <= Farthest)];

    /// <summary>The most likely one: the boss that appears shortly before it, or else the mechanic itself.</summary>
    public Moment? Opening(PlanData plan, IEnumerable<Moment> openings, double from, string name)
    {
        var near = openings.Where(x => !Repeats(plan, x)).OrderBy(x => Math.Abs(x.Clock - from)).ToList();
        return near.Find(x => x.Kind == MomentKind.Appears && x.Clock > from - 45 && x.Clock < from + 5) ??
            near.Find(x => IsFirst(x, from, name)) ?? near.Find(x => x.Kind == MomentKind.Action && Math.Abs(x.Clock - from) <= 4);
    }

    /// <summary>An action the boss also used earlier in the phase cannot say that a new one begins.</summary>
    public bool Repeats(PlanData plan, Moment m) => m.Kind == MomentKind.Action && Earlier(m) >= plan.Phases[m.Phase].Start;

    private double? Earlier(Moment m) =>
        Moments.Where(x => x.T < m.T && x.Kind == m.Kind && x.AllIds.Intersect(m.AllIds).Any()).Select(x => (double?)x.Clock).LastOrDefault();

    /// <summary>This action is the first mechanic itself, not something before it.</summary>
    private static bool IsFirst(Moment m, double from, string name) => m.Kind == MomentKind.Action && Math.Abs(m.Clock - from) <= 20 && Alike(m.Name, name);

    private string? Try(PlanData plan, Func<string?> change)
    {
        var before = plan.Timeline.ToList();
        var problem = change();
        if (problem != null)
        {
            plan.Timeline = before;
            Follow(plan);
        }
        return problem;
    }

    private string? Begin(PlanData plan, Moment m, int? phase, (double T, string Name)? split = null)
    {
        // Where the clock is without this sync. If it is being changed, it was right in the phase before.
        if (m.Row != null)
        {
            Remove(plan, m.Row);
            Follow(plan);
        }
        var begin = m.Clock - m.Lead;
        if (begin < 1)
            return "This is the beginning of the pull.";
        var same = Earlier(m);
        if (Repeats(plan, m))
            return $"{m.Name} was also used earlier in {plan.Phases[m.Phase].Name}, so it does not say that a phase begins. Pick an action or enemy that is new.";
        var lead = m.Lead;
        if (split is { } first)
        {
            // What is before the mechanic stays in the old phase, whatever the pull says. The times of a plan can be a little off.
            var old = plan.Phases[plan.PhaseAt(first.T)].Start;
            var last = plan.Timeline.Where(x => !x.Hidden && !x.Targetable && !x.Untargetable).Select(x => x.T).Concat(plan.Entries.Select(x => x.T))
                .Where(x => x >= old && x < first.T - 0.05).DefaultIfEmpty(old).Max();
            var its = IsFirst(m, first.T, first.Name);
            begin = Math.Clamp(its ? first.T - lead : begin, Math.Min(last + 0.1, first.T), first.T);
            if (its)
                lead = first.T - begin;
        }
        if (phase is not { } i)
        {
            i = plan.PhaseAt(begin) + 1;
            if (plan.Phases.Any(x => Math.Abs(x.Start - begin) < 1))
                return "A phase already begins here.";
            // "P3: Boss" is the fourth from now on.
            for (var j = plan.Phases.Count - 1; j >= i; j--)
                plan.Phases[j].Name = Regex.Replace(plan.Phases[j].Name, $@"^P{j + 1}(?!\d|\.)", $"P{j + 2}");
            var next = new Phase { Name = $"P{i + 1}{(m.Kind == MomentKind.Appears && m.Name.Length > 0 ? ": " + m.Name : "")}", Start = Math.Round(begin, 1) };
            plan.Phases.Insert(i, next);
        }
        foreach (var x in plan.Timeline.Where(x => x.Name == Opener && plan.PhaseAt(x.T) == i).ToList())
            plan.Timeline.Remove(x);
        PlanEditing.SetBoss(plan, i, []);

        var start = plan.Phases[i].Start;
        var room = Math.Max(begin, plan.Timeline.Where(x => x.T < start && x.T >= plan.Phases[i - 1].Start).Select(x => x.T).DefaultIfEmpty(0).Max());
        if (start < room + 60)
        {
            PlanEditing.MoveFrom(plan, start, Math.Ceiling((room + 120) / 100) * 100 - start);
            start = plan.Phases[i].Start;
        }
        // Everything since the phase before began, but not the last time the same enemy appeared.
        var reach = start - Math.Max(plan.Phases[i - 1].Start, same is { } earlier ? earlier + 5 : 0);
        if (m.Kind == MomentKind.Appears)
        {
            PlanEditing.SetBoss(plan, i, Hex(m.Ids));
            PlanEditing.BossOf(plan, i)!.Before = Math.Round(Math.Max(10, reach), 1);
        }
        else
        {
            // The first action seen in a phase need not be its first moment: the plan may have it later.
            var known = plan.Timeline.FirstOrDefault(x => !x.Hidden && x.T >= start && x.T < plan.PhaseEnd(i) && x.T <= start + 90 && Alike(x.Name, m.Name));
            var at = phase != null && known != null ? known.T : Math.Round(start + lead, 1);
            plan.Timeline.Add(new TimelineRow
            {
                T = at, Name = Opener, Type = m.Hit != null ? SyncType.Ability : SyncType.Cast, Ids = Hex(m.Hit != null ? m.Ids : m.CastIds),
                Before = Math.Round(reach + at - start, 1), After = 10,
            });
        }
        // The boss only leaves for a moment there. That does not end the phase.
        foreach (var x in Moments.Where(x => x.Kind == MomentKind.Away && x.Last > x.T && x.Last < m.T - 1 && x.Phase == i - 1))
            if (!plan.Timeline.Any(y => y.Untargetable && Math.Abs(y.T - x.Clock) < 10))
            {
                plan.Timeline.Add(new TimelineRow { T = Math.Round(x.Clock, 1), Name = "--untargetable--" });
                plan.Timeline.Add(new TimelineRow { T = Math.Round(x.Clock + x.Last - x.T, 1), Name = "--targetable--" });
            }
        return null;
    }

    /// <summary>This corrects the clock no longer. The mechanic stays.</summary>
    public static void Remove(PlanData plan, TimelineRow row)
    {
        var at = plan.Timeline.IndexOf(row);
        if (at < 0)
            return;
        if (row.Hidden)
            plan.Timeline.RemoveAt(at);
        else
            plan.Timeline[at] = new TimelineRow { T = row.T, Name = row.Name, Dur = row.Dur };
    }

    private static string[] Hex(IEnumerable<uint> ids) => [.. ids.Order().Select(x => x.ToString("X"))];
}
