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

/// <summary>Fetches Google Sheets and cactbot timelines, only when the player asks for one.</summary>
public sealed class Downloads : IDisposable
{
    private const int MaxSize = 60_000_000;
    /// <summary>The empty sheet players copy and fill in.</summary>
    public const string Preset = "https://docs.google.com/spreadsheets/d/1QbOP9eVYx2NPoiG_qFn-ni-81Uwux69X4tbCo4HBERs/";
    private const string Cactbot = "https://raw.githubusercontent.com/OverlayPlugin/cactbot/main/ui/raidboss/data/";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaxSize };
    private readonly CancellationTokenSource stop = new();

    public Downloads() => http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Dalamud)");

    public void Dispose()
    {
        stop.Cancel();
        http.Dispose();
        stop.Dispose();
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
    {
        var json = await http.GetStringAsync("https://api.github.com/repos/OverlayPlugin/cactbot/git/trees/main?recursive=1", stop.Token);
        using var tree = JsonDocument.Parse(json);
        return tree.RootElement.GetProperty("tree").EnumerateArray().Select(x => x.GetProperty("path").GetString() ?? "")
            .Where(x => x.StartsWith("ui/raidboss/data/", StringComparison.Ordinal) && x.EndsWith(".txt", StringComparison.Ordinal) && x.Count(c => c == '/') > 3)
            .Select(x => x["ui/raidboss/data/".Length..^4]).OrderDescending(StringComparer.Ordinal).ToList();
    });

    public Task<List<TimelineRow>> CactbotTimeline(string file) => Task.Run(async () =>
        Core.CactbotTimeline.Read(await http.GetStringAsync(Cactbot + string.Join('/', file.Split('/').Select(Uri.EscapeDataString)) + ".txt", stop.Token)));
}
