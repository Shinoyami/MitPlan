using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MitPlan.Core;

namespace MitPlan.Game;

/// <summary>A duty as the game lists it.</summary>
public sealed record Duty(uint Cfc, uint Territory, string Name, int Level);

/// <summary>Fetches Google Sheets, timelines of cactbot and BossMod Reborn and community plans, and sends plans and votes, only when the player asks for it.</summary>
public sealed class Downloads : IDisposable
{
    private const int MaxSize = 60_000_000;
    /// <summary>The empty sheet players copy and fill in.</summary>
    public const string Preset = "https://docs.google.com/spreadsheets/d/1QbOP9eVYx2NPoiG_qFn-ni-81Uwux69X4tbCo4HBERs/";
    private const string Cactbot = "https://raw.githubusercontent.com/OverlayPlugin/cactbot/main/ui/raidboss/data/";
    private const string BossMod = "https://raw.githubusercontent.com/FFXIV-CombatReborn/BossmodReborn/main/";
    private const string SharedFiles = "https://raw.githubusercontent.com/Shinoyami/MitPlanCommunity/main/";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaxSize };
    private readonly CancellationTokenSource stop = new();
    private string? service;

    public Downloads() => http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Dalamud)");

    public void Dispose()
    {
        stop.Cancel();
        http.Dispose();
        stop.Dispose();
    }

    /// <summary>The list with its votes. If the service is down, the list as GitHub has it, without votes.</summary>
    public Task<List<CommunityPlan>> Community() => Task.Run(async () => PlanShare.ReadList(await FromServiceOr("", "index.json")));

    /// <returns>Null if it is not a plan this version can use.</returns>
    public Task<PlanData?> CommunityPlan(int id, SkillBook book) => Task.Run(async () => PlanShare.Read(await FromServiceOr($"/{id}", $"plans/{id}.json"), book));

    /// <summary>Puts a plan in the community list, or changes one there. The exception says in words for the player what went wrong.</summary>
    /// <returns>Its number in the list.</returns>
    public Task<int> Upload(string key, string plan, string by, string about, string fight, int? change) => Task.Run(async () =>
        (await Send(change is { } id ? $"/{id}" : "", new { key, plan, by, about, fight })).GetProperty("id").GetInt32());

    /// <summary>Votes 1 or -1 for a plan, or 0 to take the vote back.</summary>
    /// <returns>All votes for it.</returns>
    public Task<(int Up, int Down)> Vote(string key, int id, int vote) => Task.Run(async () =>
    {
        var now = await Send($"/{id}/vote", new { key, vote });
        return (now.GetProperty("up").GetInt32(), now.GetProperty("down").GetInt32());
    });

    /// <summary>Takes a plan of this player off the community list.</summary>
    public Task Delete(string key, int id) => Task.Run(() => Send($"/{id}/delete", new { key }));

    /// <summary>Tells the service that this player made a copy of a plan. It counts everybody once.</summary>
    /// <returns>All downloads of it.</returns>
    public Task<int> Downloaded(string key, int id) => Task.Run(async () => (await Send($"/{id}/download", new { key })).GetProperty("downloads").GetInt32());

    /// <summary>Where the community service is. It is looked up, so that it can move without a new version of the plugin.</summary>
    private async Task<string> Service()
    {
        if (service != null)
            return service;
        using var where = JsonDocument.Parse(await http.GetStringAsync(SharedFiles + "service.json", stop.Token));
        if (!Uri.TryCreate(where.RootElement.GetProperty("plans").GetString(), UriKind.Absolute, out var found) || found.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The community service is closed at the moment.");
        return service = found.AbsoluteUri;
    }

    private async Task<string> FromServiceOr(string path, string file)
    {
        try
        {
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            quick.CancelAfter(TimeSpan.FromSeconds(15));
            return await http.GetStringAsync(await Service() + path, quick.Token);
        }
        catch (Exception) when (!stop.IsCancellationRequested)
        {
            return await http.GetStringAsync(SharedFiles + file, stop.Token);
        }
    }

    private async Task<JsonElement> Send(string path, object data)
    {
        using var body = new StringContent(JsonSerializer.Serialize(data), System.Text.Encoding.UTF8, "application/json");
        using var answer = await http.PostAsync(await Service() + path, body, stop.Token);
        JsonElement said = default;
        try
        {
            using var read = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop.Token));
            said = read.RootElement.Clone();
        }
        catch (JsonException)
        {
        }
        if (said.ValueKind != JsonValueKind.Object)
            throw new HttpRequestException($"The community service answered {(int)answer.StatusCode}.", null, answer.StatusCode);
        if (!answer.IsSuccessStatusCode)
            throw new HttpRequestException(said.TryGetProperty("message", out var why) ? why.GetString() : $"The community service answered {(int)answer.StatusCode}.", null, answer.StatusCode);
        return said;
    }

    /// <summary>The download address of a Google Sheet, or null if the link is not one.</summary>
    public static string? SheetUrl(string link)
    {
        if (Regex.Match(link, @"^\s*(?:https://)?docs\.google\.com/spreadsheets/(?:u/\d+/)?d/e/([\w-]{20,})") is { Success: true } published)
            return $"https://docs.google.com/spreadsheets/d/e/{published.Groups[1].Value}/pub?output=xlsx";
        return Regex.Match(link, @"^\s*(?:https://)?docs\.google\.com/spreadsheets/(?:u/\d+/)?d/([\w-]{20,})") is { Success: true } shared
            ? $"https://docs.google.com/spreadsheets/d/{shared.Groups[1].Value}/export?format=xlsx" : null;
    }

    /// <returns>The mitigation tables in the sheet, or the whole fight if it is one of MitPlan's own sheets.</returns>
    public Task<(List<SheetTable> Tables, PlanData? Own, List<string> Problems)> Sheet(string link, SkillBook book, int level)
    {
        var url = SheetUrl(link) ?? throw new ArgumentException("That is not a Google Sheets link.");
        return Task.Run(async () =>
        {
            using var answer = await http.GetAsync(url, stop.Token);
            if (answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound ||
                answer.IsSuccessStatusCode && answer.Content.Headers.ContentType?.MediaType == "text/html")
                throw new InvalidDataException("Google does not let me read that sheet. It has to be shared with anyone who has the link.");
            answer.EnsureSuccessStatusCode();
            using var file = new MemoryStream(await answer.Content.ReadAsByteArrayAsync(stop.Token));
            return Read(file, book, level);
        });
    }

    /// <summary>The same for a file on this computer.</summary>
    public static Task<(List<SheetTable> Tables, PlanData? Own, List<string> Problems)> SheetFile(string path, SkillBook book, int level) => Task.Run(() =>
    {
        // It may still be open in Excel.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > MaxSize)
            throw new InvalidDataException("That file is too big to be a mit sheet.");
        try
        {
            return Read(file, book, level);
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDataException("That is not a spreadsheet I can read. In Google Sheets, use File > Download > Microsoft Excel (.xlsx).", e);
        }
    });

    private static (List<SheetTable> Tables, PlanData? Own, List<string> Problems) Read(Stream file, SkillBook book, int level)
    {
        var sheet = Workbook.Read(file);
        var problems = new List<string>();
        return MitSheet.IsOwn(sheet) ? ([], MitSheet.Read(sheet, book, problems, level), problems)
            : (sheet.Tabs.Where(x => !x.Hidden).SelectMany(SheetImport.Tables).ToList(), null, problems);
    }

    /// <summary>The names of all timelines cactbot has, such as "07-dt/raid/r12s".</summary>
    public Task<List<string>> CactbotFiles() => Task.Run(async () =>
        (await Tree("OverlayPlugin/cactbot")).Select(x => x.Path)
            .Where(x => x.StartsWith("ui/raidboss/data/", StringComparison.Ordinal) && x.EndsWith(".txt", StringComparison.Ordinal) && x.Count(c => c == '/') > 3)
            .Select(x => x["ui/raidboss/data/".Length..^4]).OrderDescending(StringComparer.Ordinal).ToList());

    public Task<string> CactbotText(string file) => Task.Run(() => http.GetStringAsync(Cactbot + Escape(file) + ".txt", stop.Token));

    public Task<List<TimelineRow>> CactbotTimeline(string file) => Task.Run(async () => Core.CactbotTimeline.Read(await CactbotText(file)));

    /// <summary>The fights BossMod Reborn has timings for.</summary>
    public Task<List<(string Name, string Path)>> BossModFiles() => Task.Run(async () => BossModTimeline.Files(await Tree("FFXIV-CombatReborn/BossmodReborn")));

    public Task<(List<PresetPhase> Phases, bool Forked)> BossModFight(string path) => Task.Run(async () =>
        BossModTimeline.Read(await http.GetStringAsync(BossMod + Escape(path), stop.Token)));

    /// <summary>Every file of a repository on GitHub.</summary>
    private async Task<List<(string Path, long Size)>> Tree(string repository)
    {
        using var tree = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{repository}/git/trees/main?recursive=1", stop.Token));
        return [.. tree.RootElement.GetProperty("tree").EnumerateArray().Select(x => (x.GetProperty("path").GetString() ?? "", x.TryGetProperty("size", out var size) ? size.GetInt64() : 0))];
    }

    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
