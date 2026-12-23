using System.Linq;
using MitPlan.Core;
using Xunit;

namespace MitPlan.Tests;

public class GitHubTimelineTests
{
    [Fact]
    public void WritesCactbotTimelinesForThePreset()
    {
        var phases = PresetText.FromCactbot("""
            0.0 "--sync--" InCombat { inGameCombat: "1" } window 0,1
            10.4 "Killer Voice" Ability { id: "B384", source: "Vamp Fatale" }
            20 "Hits" Ability { id: "B375" } duration 4
            40 "Bats" Ability { id: "B375" }
            43 "Bats" Ability { id: "B375" }
            50 "--untargetable--"
            1000 "Second" Ability { id: "B376" }
            """);
        Assert.Equal("P1\t0:00\t\tstart of the phase, from the pull\r\n\t0:10.4\t\tKiller Voice\r\n\t0:20\t0:24\tHits\r\n\t0:40\t0:43\tBats", string.Join("\r\n", PresetText.Write(phases).Split("\r\n").Take(4)));
        Assert.Equal(2, phases.Count);
        Assert.Equal("Second", Assert.Single(phases[1].Rows).Mech);
    }
}
