using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class PlanDataTests
{
    public static TheoryData<string> Fights => [.. Files.Ids];

    [Theory, MemberData(nameof(Fights))]
    public void Entries_are_well_formed(string id)
    {
        var plan = Files.Plan(id);
        Assert.Equal(plan.Entries.Count, plan.Entries.Select(x => x.Id).Distinct().Count());
        foreach (var e in plan.Entries)
        {
            Assert.NotNull(Files.Book.Find(e.Skill));
            Assert.True(e.End >= e.T, e.Id);
            Assert.Equal(plan.PhaseAt(e.T), e.Phase);
            Assert.True(e.End < plan.PhaseEnd(e.Phase), $"{e.Mech} runs into the next phase");
        }
    }

    [Theory, MemberData(nameof(Fights))]
    public void Every_job_has_something_to_press(string id)
    {
        var plan = Files.Plan(id);
        foreach (var job in Jobs.All)
        foreach (var slot in Jobs.Slots(job).Where(x => x is not ("FR" or "FC")))
        foreach (var co in Jobs.IsTank(job) ? Jobs.Tanks.Where(x => x != job) : ["WAR"])
            // The sheet for these three leaves the pure healer column empty.
            Assert.True(Schedule.Build(plan, Files.Book, new Player(job, slot, co)).Count >= (job is "WHM" or "AST" && id is "m9s" or "m10s" or "m11s" ? 1 : 5), $"{job} {slot} {co}");
    }

    [Theory, MemberData(nameof(Fights))]
    public void Every_tank_pair_has_personal_mitigation(string id)
    {
        var plan = Files.Plan(id);
        foreach (var job in Jobs.Tanks)
        foreach (var co in Jobs.Tanks.Where(x => x != job))
        foreach (var slot in Jobs.Slots(job))
            Assert.True(Schedule.Build(plan, Files.Book, new Player(job, slot, co)).Count(x => x.Skill.Def.Personal) >= 5, $"{job} {slot} {co}");
    }

    [Theory, MemberData(nameof(Fights))]
    public void Presses_are_shown_before_the_hit_and_last_until_it(string id)
    {
        var plan = Files.Plan(id);
        foreach (var job in Jobs.All)
        foreach (var p in Schedule.Build(plan, Files.Book, new Player(job, Jobs.Slots(job)[0], job == "WAR" ? "DRK" : "WAR")))
        {
            Assert.True(p.ShowAt < p.Hit, p.Id);
            if (p.Skill.Duration > 0)
                Assert.True(p.ShowAt + p.Skill.Duration >= p.Hit, p.Id);
        }
    }
}
