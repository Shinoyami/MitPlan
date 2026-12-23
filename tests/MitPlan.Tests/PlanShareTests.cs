using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class PlanShareTests
{
    public static TheoryData<string> Ids => [.. Files.Ids];

    [Theory]
    [MemberData(nameof(Ids))]
    public void EveryPlanFitsInAPostAndComesBackTheSame(string id)
    {
        var plan = Files.Plan(id);
        // Spaces around a name are not kept.
        plan.Timeline.ForEach(x => x.Name = x.Name.Trim());
        var text = PlanShare.Write(plan);
        Assert.True(text.Length < PlanShare.MaxText, $"{text.Length}");
        var back = PlanShare.Read(text, Files.Book)!;
        Assert.Equal((plan.Name, plan.Cfc, plan.Level, plan.Phases.Count), (back.Name, back.Cfc, back.Level, back.Phases.Count));
        Assert.Equal(plan.Timeline.OrderBy(x => x.T).Select(x => JsonSerializer.Serialize(x, PlanData.Json)), back.Timeline.Select(x => JsonSerializer.Serialize(x, PlanData.Json)));
        Assert.Equal(plan.Entries.Select(x => (x.Id, x.T, x.Skill, x.Who.ToString())).Order(), back.Entries.Select(x => (x.Id, x.T, x.Skill, x.Who.ToString())).Order());
        Assert.Equal("", back.Id);
        Assert.NotNull(PlanShare.Read(JsonSerializer.Serialize(plan, PlanData.Json), Files.Book));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("MITPLAN1:")]
    [InlineData("MITPLAN1:!!!")]
    [InlineData("MITPLAN1:aGVsbG8=")]
    [InlineData("""{"name":"A"}""")]
    [InlineData("""{"name":"","phases":[{"name":"P1"}]}""")]
    [InlineData("""{"name":"A","phases":null}""")]
    [InlineData("""{"name":"A","phases":[null]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"timeline":null}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"timeline":[{"t":1,"name":"x","type":"Cast","ids":["zz"]}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"timeline":[{"t":1,"name":"x","type":"Bogus"}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"entries":[{"id":"a","t":-5,"skill":"reprisal"}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"entries":[{"id":"a","t":1e300,"skill":"reprisal"}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"entries":[{"id":"a","t":5,"skill":"reprisal","who":null}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"entries":[{"id":"a","t":5,"skill":"reprisal","who":{"slots":null}}]}""")]
    [InlineData("""{"name":"A","phases":[{"name":"P1"}],"entries":[{"id":"a","t":5,"skill":null}]}""")]
    public void AnythingElseIsRefused(string? text) => Assert.Null(PlanShare.Read(text, Files.Book));

    [Fact]
    public void ATextThatUnpacksToTooMuchIsRefused()
    {
        using var to = new MemoryStream();
        using (var zip = new GZipStream(to, CompressionLevel.SmallestSize))
            zip.Write(new byte[50_000_000]);
        Assert.Null(PlanShare.Read(PlanShare.Mark + Convert.ToBase64String(to.ToArray()), Files.Book));
    }

    [Fact]
    public void AStrangersPlanIsTidiedUp()
    {
        var plan = PlanShare.Read("""
            {"name":" A\u0007 ","cfc":5,"level":900,"phases":[{"name":"P2","start":100},{"name":"P1"}],
             "entries":[{"id":"a","t":5,"end":5,"skill":"reprisal"},{"id":"a","t":105,"end":105,"skill":"reprisal"},{"id":"b","t":5,"skill":"not a skill"}]}
            """, Files.Book)!;
        Assert.Equal(("A", 100), (plan.Name, plan.Level));
        Assert.Equal(["P1", "P2"], plan.Phases.Select(x => x.Name));
        Assert.Equal([0, 1], plan.Entries.Select(x => x.Phase));
        Assert.Equal(2, plan.Entries.Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public void TheListHasTheBestLikedThenTheNewestFirst()
    {
        var list = PlanShare.ReadList("""
            {"version":1,"plans":[
              {"id":1,"name":"Changed last","author":"a","cfc":5,"updated":"2026-12-25","official":true},
              {"id":2,"name":"Old","author":"b","cfc":5,"updated":"2026-12-20"},
              {"id":3,"name":"New","author":"c","cfc":5,"phases":2,"mits":7,"about":"hi","updated":"2026-12-23"},
              {"id":5,"name":"Disliked","author":"d","cfc":5,"updated":"2026-12-26","up":1,"down":3},
              {"id":6,"name":"Liked","author":"d","cfc":5,"updated":"2026-12-01","up":4,"down":1},
              {"id":0,"name":"No id","cfc":5},{"id":4,"name":" ","cfc":5}]}
            """);
        Assert.Equal(["Liked", "Changed last", "New", "Old", "Disliked"], list.Select(x => x.Name));
        Assert.Equal((4, 1), (list[0].Up, list[0].Down));
        Assert.Equal(new CommunityPlan(3, "New", "c", 5, 2, 7, "hi", "2026-12-23"), list[2]);
        Assert.Equal(("", true), (list[1].About, list[1].Official));
    }

    [Fact]
    public void TheListCanBeSorted()
    {
        CommunityPlan P(int id, int up, int down, int downloads, string updated) => new(id, "x", "", 5, 1, 1, "", updated, false, up, down, downloads);
        CommunityPlan[] plans = [P(1, 5, 9, 3, "2026-12-01"), P(2, 4, 0, 3, "2026-12-02"), P(3, 0, 0, 40, "2026-12-03"), P(4, 0, 1, 0, "2026-12-04")];
        int[] By(PlanOrder x) => [.. PlanShare.Sort(plans, x).Select(y => y.Id)];
        Assert.Equal([2, 3, 4, 1], By(PlanOrder.BestLiked));
        Assert.Equal([1, 2, 3, 4], By(PlanOrder.Upvotes));
        Assert.Equal([3, 2, 1, 4], By(PlanOrder.Downloads));
        Assert.Equal([4, 3, 2, 1], By(PlanOrder.Newest));
        Assert.Equal(7, PlanShare.ReadList("""{"plans":[{"id":1,"name":"A","cfc":5,"downloads":7}]}""")[0].Downloads);
    }
}
