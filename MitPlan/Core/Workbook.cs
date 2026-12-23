using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace MitPlan.Core;

/// <summary>The cells of an .xlsx file, which is what Google Sheets exports. Reads nothing but text, merges and comments.</summary>
public sealed class Workbook
{
    private const long MaxPart = 120_000_000;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
        Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

    public List<Tab> Tabs { get; } = [];

    public static Workbook Read(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var book = Part(zip, "xl/workbook.xml") ?? throw new InvalidDataException("not a spreadsheet");
        var links = Links(zip, "xl/workbook.xml");
        var strings = Part(zip, "xl/sharedStrings.xml")?.Root!.Elements(Main + "si").Select(Text).ToList() ?? [];
        var result = new Workbook();
        foreach (var s in book.Root!.Element(Main + "sheets")!.Elements(Main + "sheet"))
        {
            if (!links.TryGetValue((string?)s.Attribute(Rel + "id") ?? "", out var target) || Part(zip, target.Path) is not { } xml)
                continue;
            var tab = new Tab { Name = (string?)s.Attribute("name") ?? "", Hidden = (string?)s.Attribute("state") is "hidden" or "veryHidden" };
            foreach (var c in xml.Descendants(Main + "c"))
                if (Address((string?)c.Attribute("r")) is var (row, column) && Value(c, strings) is { Length: > 0 } text)
                    tab.Cells[(row, column)] = new Cell(text, (string?)c.Attribute("t") is null or "n" &&
                        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null);
            foreach (var m in xml.Descendants(Main + "mergeCell"))
            {
                var ends = ((string?)m.Attribute("ref") ?? "").Split(':');
                if (ends.Length == 2 && Address(ends[0]) is var (r0, c0) && Address(ends[1]) is var (r1, c1))
                    tab.Merges[(r0, c0)] = (r1, c1);
            }
            foreach (var comments in Links(zip, target.Path).Values.Where(x => x.Type.EndsWith("/comments", StringComparison.Ordinal)))
                foreach (var c in Part(zip, comments.Path)?.Descendants(Main + "comment") ?? [])
                    if (Address((string?)c.Attribute("ref")) is var (row, column) && c.Element(Main + "text") is { } text)
                        tab.Comments[(row, column)] = Text(text);
            result.Tabs.Add(tab);
        }
        return result;
    }

    private static string? Value(XElement c, List<string> strings)
    {
        if ((string?)c.Attribute("t") == "inlineStr")
            return c.Element(Main + "is") is { } inline ? Text(inline) : null;
        var v = (string?)c.Element(Main + "v");
        return (string?)c.Attribute("t") != "s" ? v
            : int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < strings.Count ? strings[i] : null;
    }

    // Phonetic guides sit next to the text and are not part of it.
    private static string Text(XElement e) => string.Concat(e.Descendants(Main + "t").Where(x => x.Parent!.Name != Main + "rPh").Select(x => x.Value));

    private static (int Row, int Column)? Address(string? a)
    {
        int column = 0, i = 0;
        a ??= "";
        for (; i < a.Length && char.IsAsciiLetterUpper(a[i]) && i < 4; i++)
            column = column * 26 + a[i] - 'A' + 1;
        return column > 0 && int.TryParse(a.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row) ? (row, column) : null;
    }

    private static Dictionary<string, (string Path, string Type)> Links(ZipArchive zip, string of)
    {
        var folder = of[..of.LastIndexOf('/')];
        var found = new Dictionary<string, (string, string)>();
        foreach (var r in Part(zip, $"{folder}/_rels/{of[(folder.Length + 1)..]}.rels")?.Root!.Elements(Pkg + "Relationship") ?? [])
        {
            var target = (string?)r.Attribute("Target") ?? "";
            var parts = new List<string>(target.StartsWith('/') ? [] : folder.Split('/'));
            foreach (var p in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
                if (p != "..")
                    parts.Add(p);
                else if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
            found[(string?)r.Attribute("Id") ?? ""] = (string.Join('/', parts), (string?)r.Attribute("Type") ?? "");
        }
        return found;
    }

    private static XDocument? Part(ZipArchive zip, string path)
    {
        if (zip.GetEntry(path) is not { } entry)
            return null;
        if (entry.Length > MaxPart)
            throw new InvalidDataException("the sheet is too large");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPart });
        return XDocument.Load(reader);
    }
}

public readonly record struct Cell(string Text, double? Number);

public sealed class Tab
{
    public string Name { get; init; } = "";
    public bool Hidden { get; init; }
    public Dictionary<(int Row, int Column), Cell> Cells { get; } = [];
    /// <summary>First cell of a merged area -> its last cell.</summary>
    public Dictionary<(int Row, int Column), (int Row, int Column)> Merges { get; } = [];
    public Dictionary<(int Row, int Column), string> Comments { get; } = [];

    public string Text(int row, int column) => Cells.TryGetValue((row, column), out var c) ? c.Text.Trim() : "";
    public (int Row, int Column) EndOf(int row, int column) => Merges.GetValueOrDefault((row, column), (row, column));

    public static string Address(int row, int column)
    {
        var letters = "";
        for (; column > 0; column = (column - 1) / 26)
            letters = (char)('A' + (column - 1) % 26) + letters;
        return letters + row;
    }
}
