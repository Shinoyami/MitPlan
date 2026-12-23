using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public static class Files
{
    public static readonly string Dir = Path.Combine(System.AppContext.BaseDirectory, "Data");
    public static readonly SkillBook Book = new(File.ReadAllText(Path.Combine(Dir, "skills.json")));
    public static readonly string[] Ids = ["ucob", "uwu", "tea", "dsr", "top", "fru", "dmu", "m9s", "m10s", "m11s", "m12s"];
    public static PlanData Plan(string id) =>
        JsonSerializer.Deserialize<PlanData>(File.ReadAllText(Path.Combine(Dir, id + ".json")), PlanData.Json)!;
}

public class ScheduleTests
{
    private static PlanData Plan(int level, string skill, params (double T, double End, bool Carry)[] hits) => new()
    {
        Level = level,
        Phases = [new Phase { Name = "P1" }],
        Entries = [.. hits.Select((h, i) => new Entry { Id = "e" + i, T = h.T, End = h.End, Carry = h.Carry, Skill = skill, Mech = "Hit " + i, Src = "cell" + i })],
    };

    private static List<Press> Build(PlanData plan, Player? player = null) => Schedule.Build(plan, Files.Book, player ?? new Player("WAR", "MT", "DRK"));

    [Fact]
    public void Three_hits_inside_the_duration_become_one_press_timed_by_the_last()
    {
        // Reprisal at 2:00, 2:05 and 2:10 lasting 15 seconds: press at 1:55.
        var press = Assert.Single(Build(Plan(100, "reprisal", (120, 120, false), (125, 125, false), (130, 130, false))));
        Assert.Equal(115, press.ShowAt);
        Assert.Equal(3, press.Covers.Count);
    }

    [Fact]
    public void The_shorter_duration_below_level_98_is_used()
    {
        // 10 seconds at level 90, so the hit at 2:11 needs its own press.
        var presses = Build(Plan(90, "reprisal", (120, 120, false), (125, 125, false), (131, 131, false)));
        Assert.Equal(2, presses.Count);
        Assert.Equal(115, presses[0].ShowAt);
    }

    [Fact]
    public void A_hit_exactly_one_duration_later_is_a_new_press() =>
        Assert.Equal(2, Build(Plan(100, "reprisal", (120, 120, false), (135.1, 135.1, false))).Count);

    [Fact]
    public void A_shield_is_used_up_by_the_first_hit() =>
        Assert.Equal(2, Build(Plan(100, "shake", (120, 120, false), (125, 125, false))).Count);

    [Fact]
    public void A_carried_over_effect_delays_the_press_but_never_adds_one()
    {
        Assert.Equal(117, Assert.Single(Build(Plan(100, "reprisal", (120, 120, false), (132, 132, true)))).ShowAt);
        Assert.Single(Build(Plan(100, "reprisal", (120, 120, false), (150, 150, true))));
    }

    [Fact]
    public void Hits_longer_than_the_effect_are_shown_just_before_the_first() =>
        Assert.Equal(117, Assert.Single(Build(Plan(100, "reprisal", (120, 140, false)))).ShowAt);

    [Fact]
    public void A_press_that_is_still_on_cooldown_is_marked()
    {
        var presses = Build(Plan(100, "rampart", (100, 100, false), (150, 150, false), (190, 190, false)));
        Assert.Equal([false, true, false], presses.Select(x => x.OnCooldown));
    }

    [Fact]
    public void One_shield_cell_stretched_over_two_hits_is_one_press()
    {
        var plan = Plan(100, "shake", (120, 120, false), (130, 130, false));
        Assert.Equal(2, Build(plan).Count);
        plan.Entries[1].Src = plan.Entries[0].Src;
        Assert.Single(Build(plan));
    }

    [Fact]
    public void Kitchen_sink_becomes_the_buttons_of_the_job()
    {
        var keys = Build(Plan(100, "kitchensink", (120, 120, false)), new Player("GNB", "MT", "WAR")).Select(x => x.Skill.Key);
        Assert.Equal(["camouflage", "hoc", "nebula", "rampart"], keys.Order());
    }

    [Fact]
    public void Omnitank_entries_win_over_duo_entries()
    {
        var plan = Plan(100, "rampart", (50, 50, false), (120, 120, false));
        plan.Entries[0].Set = "duo";
        plan.Entries[1].Set = "tank";
        Assert.Equal(120, Assert.Single(Build(plan)).Hit);
        plan.Entries.RemoveAt(1);
        Assert.Equal(50, Assert.Single(Build(plan)).Hit);
    }

    [Fact]
    public void Tank_priority_depends_on_the_co_tank()
    {
        var who = new Audience { Prio = ["WAR", "DRK", "GNB", "PLD"] };
        Assert.True(who.Matches(new Player("DRK", "OT", "GNB")));
        Assert.False(who.Matches(new Player("DRK", "MT", "WAR")));
    }

    [Fact]
    public void Edits_survive_on_top_of_the_built_in_plan()
    {
        var plan = Plan(100, "reprisal", (120, 120, false), (200, 200, false));
        var edits = new PlanEdits();
        var changed = plan.Entries[0].Clone();
        changed.T = changed.End = 140;
        edits.Changed[changed.Id] = changed;
        edits.Removed.Add("e1");
        edits.Added.Add(new Entry { Id = "new", T = 300, End = 300, Skill = "rampart" });
        Assert.Equal([140, 300], edits.Apply(plan).Entries.Select(x => x.T));
        Assert.Equal(120, plan.Entries[0].T);
    }
}
