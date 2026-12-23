using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace MitPlan.Core;

/// <summary>How a cell looks. The order is that of the cell formats in the file.</summary>
public enum CellLook { Text, Title, Hint, Header, Tank, Healer, Dps, Phase }

public sealed class WriteTab(string name)
{
    public string Name { get; } = name;
    public bool Hidden { get; init; }
    public int FrozenRows { get; init; }
    public int FrozenColumns { get; init; }
    /// <summary>Column widths in pixels.</summary>
    public int[] Widths { get; init; } = [];
    public SortedDictionary<(int Row, int Column), (string Text, CellLook Look)> Cells { get; } = [];

    public void Add(int row, int column, string text, CellLook look)
    {
        if (text.Length > 0 || look != CellLook.Text)
            Cells[(row, column)] = (text, look);
    }
}

/// <summary>Writes an .xlsx file of plain text cells. All cells are text, so that Google does not turn 1:22 into a time of day.</summary>
public static class WorkbookWriter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        Pkg = "http://schemas.openxmlformats.org/package/2006/relationships", Types = "application/vnd.openxmlformats-officedocument.spreadsheetml";

    // Font, fill and alignment of each CellLook.
    private const string Styles = $"""
        <styleSheet xmlns="{Main}">
        <fonts count="4"><font><sz val="10"/><name val="Arial"/></font><font><b/><sz val="14"/><name val="Arial"/></font><font><i/><sz val="9"/><color rgb="FF666666"/><name val="Arial"/></font><font><b/><sz val="10"/><name val="Arial"/></font></fonts>
        <fills count="7"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
        <fill><patternFill patternType="solid"><fgColor rgb="FFD9D9D9"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFC9DAF8"/></patternFill></fill>
        <fill><patternFill patternType="solid"><fgColor rgb="FFD9EAD3"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFF4CCCC"/></patternFill></fill>
        <fill><patternFill patternType="solid"><fgColor rgb="FFFFF2CC"/></patternFill></fill></fills>
        <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
        <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
        <cellXfs count="8">
        <xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
        <xf numFmtId="49" fontId="1" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/>
        <xf numFmtId="49" fontId="2" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/>
        <xf numFmtId="49" fontId="3" fillId="2" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
        <xf numFmtId="49" fontId="3" fillId="3" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
        <xf numFmtId="49" fontId="3" fillId="4" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
        <xf numFmtId="49" fontId="3" fillId="5" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
        <xf numFmtId="49" fontId="3" fillId="6" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"/>
        </cellXfs>
        <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
        """;

    public static byte[] Write(IReadOnlyList<WriteTab> tabs)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            var each = Enumerable.Range(1, tabs.Count).ToList();
            Add(zip, "[Content_Types].xml", $"""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="{Types}.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="{Types}.styles+xml"/>{string.Concat(each.Select(i => $"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"{Types}.worksheet+xml\"/>"))}</Types>""");
            Add(zip, "_rels/.rels", $"""<Relationships xmlns="{Pkg}"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add(zip, "xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="{Pkg}">{string.Concat(each.Select(i => $"<Relationship Id=\"rId{i}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>"))}<Relationship Id="rId{tabs.Count + 1}" Type="{Rel}/styles" Target="styles.xml"/></Relationships>""");
            Add(zip, "xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets>{string.Concat(each.Select(i => $"<sheet name=\"{tabs[i - 1].Name}\" sheetId=\"{i}\"{(tabs[i - 1].Hidden ? " state=\"hidden\"" : "")} r:id=\"rId{i}\"/>"))}</sheets></workbook>""");
            Add(zip, "xl/styles.xml", Styles);
            foreach (var i in each)
            {
                using var stream = zip.CreateEntry($"xl/worksheets/sheet{i}.xml").Open();
                Sheet(stream, tabs[i - 1]);
            }
        }
        return file.ToArray();
    }

    private static void Add(ZipArchive zip, string path, string xml)
    {
        using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml);
    }

    private static void Sheet(Stream stream, WriteTab tab)
    {
        using var w = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CheckCharacters = false });
        w.WriteStartDocument(true);
        w.WriteStartElement("worksheet", Main);
        if (tab.FrozenRows > 0)
            w.WriteRaw($"<sheetViews><sheetView workbookViewId=\"0\"><pane xSplit=\"{tab.FrozenColumns}\" ySplit=\"{tab.FrozenRows}\" topLeftCell=\"{Tab.Address(tab.FrozenRows + 1, tab.FrozenColumns + 1)}\" activePane=\"bottomRight\" state=\"frozen\"/></sheetView></sheetViews>");
        if (tab.Widths.Length > 0)
            w.WriteRaw($"<cols>{string.Concat(tab.Widths.Select((x, i) => string.Create(CultureInfo.InvariantCulture, $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{x / 7.0:0.##}\" style=\"0\" customWidth=\"1\"/>")))}</cols>");
        w.WriteStartElement("sheetData", Main);
        foreach (var row in tab.Cells.GroupBy(x => x.Key.Row))
        {
            w.WriteStartElement("row", Main);
            w.WriteAttributeString("r", row.Key.ToString(CultureInfo.InvariantCulture));
            var height = row.Max(x => x.Value.Text.Count(c => c == '\n')) + 1;
            if (height > 1)
            {
                w.WriteAttributeString("ht", (height * 13 + 3).ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("customHeight", "1");
            }
            foreach (var ((r, c), (text, look)) in row)
            {
                w.WriteStartElement("c", Main);
                w.WriteAttributeString("r", Tab.Address(r, c));
                w.WriteAttributeString("s", ((int)look).ToString(CultureInfo.InvariantCulture));
                if (text.Length > 0)
                {
                    w.WriteAttributeString("t", "inlineStr");
                    w.WriteStartElement("is", Main);
                    w.WriteStartElement("t", Main);
                    w.WriteAttributeString("xml", "space", null, "preserve");
                    w.WriteString(string.Concat(text.Where(x => x is '\n' or >= ' ' && !char.IsSurrogate(x) && x < '\uFFFE' || char.IsSurrogate(x) && x < '\uFFFE')));
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndElement();
    }
}
