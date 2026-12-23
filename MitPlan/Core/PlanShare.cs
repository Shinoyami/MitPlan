using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MitPlan.Core;

/// <summary>A plan in the community list.</summary>
public sealed record CommunityPlan(int Id, string Name, string Author, uint Cfc, int Phases, int Mits, string About, string Updated, bool Official = false, int Up = 0, int Down = 0, int Downloads = 0);

public enum PlanOrder { BestLiked, Upvotes, Downloads, Newest }

/// <summary>Plans as text to hand around, and the checks for plans that come from somebody else.</summary>
public static class PlanShare
{
    public const string Mark = "MITPLAN1:";
    /// <summary>GitHub takes 65,536 characters in one post.</summary>
    public const int MaxText = 60_000;
    private const int MaxJson = 3_000_000, MaxRows = 5000, MaxPhases = 40;
    private const double MaxTime = 36_000;

    /// <summary>Short enough to post: the json, compressed.</summary>
    public static string Write(PlanData plan)
    {
        var copy = new PlanData
        {
            Name = plan.Name, Cfc = plan.Cfc, Territory = plan.Territory, Level = plan.Level,
            Phases = plan.Phases, Timeline = plan.Timeline, Branches = plan.Branches, Entries = plan.Entries,
        };
        using var to = new MemoryStream();
        using (var zip = new GZipStream(to, CompressionLevel.SmallestSize))
            zip.Write(JsonSerializer.SerializeToUtf8Bytes(copy, PlanData.Json));
        return Mark + Convert.ToBase64String(to.ToArray());
    }

    /// <summary>Reads a plan from <see cref="Write"/> or as plain json. Null if it is not a plan that can be used.</summary>
    public static PlanData? Read(string? text, SkillBook book)
    {
        try
        {
            text = (text ?? "").Trim();
            if (text.StartsWith(Mark, StringComparison.Ordinal))
                text = Unpack(text[Mark.Length..]);
            return text.Length <= MaxJson && JsonSerializer.Deserialize<PlanData>(text, PlanData.Json) is { } plan && Check(plan, book) ? plan : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException or NullReferenceException or OverflowException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private static string Unpack(string text)
    {
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
        using var to = new MemoryStream();
        var part = new byte[81920];
        // A small text can unpack to gigabytes.
        for (int n; (n = zip.Read(part)) > 0;)
        {
            to.Write(part, 0, n);
            if (to.Length > MaxJson)
                throw new InvalidDataException();
        }
        return Encoding.UTF8.GetString(to.GetBuffer(), 0, (int)to.Length);
    }

    private static bool Check(PlanData plan, SkillBook book)
    {
        plan.Name = Line(plan.Name, 120);
        if (plan.Name.Length == 0 || plan.Phases is not { Count: > 0 and <= MaxPhases } || plan.Timeline.Count > MaxRows || plan.Entries.Count > MaxRows || plan.Branches.Count > MaxPhases)
            return false;
        if (plan.Phases.Any(x => !Time(x.Start) || !Time(x.AfterPrev ?? 0) || !Time(x.AfterKill ?? 0)) || plan.Branches.Any(x => !Time(x.Start) || !Time(x.End)) ||
            plan.Timeline.Any(x => !Time(x.T) || !Time(x.Dur) || !Time(x.Before) || !Time(x.After) || !Time(x.Jump ?? 0)) || plan.Entries.Any(x => !Time(x.T) || !Time(x.End)))
            return false;
        plan.Level = Math.Clamp(plan.Level, 1, 100);
        foreach (var x in plan.Phases)
            x.Name = Line(x.Name, 60);
        foreach (var x in plan.Branches)
            x.Name = Line(x.Name, 60);
        foreach (var x in plan.Timeline)
        {
            x.Name = Line(x.Name, 200);
            x.Matches(0); // throws on ids that are not hexadecimal
        }
        plan.Entries.RemoveAll(x => book.Find(x.Skill) is null);
        var ids = new HashSet<string>();
        foreach (var x in plan.Entries)
        {
            (x.Mech, x.Note, x.Src) = (Line(x.Mech, 200), Line(x.Note, 500), Line(x.Src, 200));
            _ = x.Who.Slots.Length + x.Who.Jobs.Length + x.Who.Co.Length + x.Who.Prio.Length;
            if (string.IsNullOrEmpty(x.Id) || x.Id.Length > 100 || !ids.Add(x.Id))
                ids.Add(x.Id = "u" + Guid.NewGuid().ToString("N"));
        }
        PlanEditing.Tidy(plan);
        return true;
    }

    private static bool Time(double t) => t is >= 0 and <= MaxTime;

    private static string Line(string? text, int length)
    {
        var line = string.Concat((text ?? "").Where(x => !char.IsControl(x) || x == '\n')).Trim();
        return line.Length <= length ? line : line[..length];
    }

    /// <summary>The community list. Rows that make no sense are left out.</summary>
    public static List<CommunityPlan> ReadList(string json)
    {
        using var all = JsonDocument.Parse(json);
        var plans = new List<CommunityPlan>();
        foreach (var x in all.RootElement.GetProperty("plans").EnumerateArray())
            if (x.Deserialize<CommunityPlan>(PlanData.Json) is { Id: > 0, Cfc: > 0 } plan && !string.IsNullOrWhiteSpace(plan.Name))
                plans.Add(plan with { Name = Line(plan.Name, 120), Author = Line(plan.Author, 40), About = Line(plan.About, 300), Updated = Line(plan.Updated, 10) });
        return Sort(plans, PlanOrder.BestLiked);
    }

    /// <summary>The most of it first. Where that is the same, the best liked and then the newest.</summary>
    public static List<CommunityPlan> Sort(IEnumerable<CommunityPlan> plans, PlanOrder order) =>
        [.. plans.OrderByDescending(x => order switch { PlanOrder.Upvotes => x.Up, PlanOrder.Downloads => x.Downloads, _ => 0 })
            .ThenByDescending(x => order == PlanOrder.Newest ? x.Updated : "", StringComparer.Ordinal)
            .ThenByDescending(x => x.Up - x.Down).ThenByDescending(x => x.Updated, StringComparer.Ordinal).ThenByDescending(x => x.Id)];
}
