// Reads the first sheet of an Excel file (.xlsx) or a CSV file into rows of text, with no extra library (v0.12).
// Used for the supervisor's upload of the day's donors.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace FuelTrack.Server.Services;

public static class SheetReader
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static List<string[]> ReadXlsx(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        XDocument? Load(string name) => zip.GetEntry(name) is { } e ? XDocument.Load(e.Open()) : null;

        var shared = Load("xl/sharedStrings.xml")?.Root?.Elements(S + "si")
            .Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList() ?? new List<string>();
        // first sheet in the workbook's order
        var sheetPath = "xl/worksheets/sheet1.xml";
        var wb = Load("xl/workbook.xml");
        var rels = Load("xl/_rels/workbook.xml.rels");
        var first = wb?.Root?.Element(S + "sheets")?.Elements(S + "sheet").FirstOrDefault();
        var rid = first?.Attribute(R + "id")?.Value;
        var target = rels?.Root?.Elements(Pr + "Relationship").FirstOrDefault(r => r.Attribute("Id")?.Value == rid)?.Attribute("Target")?.Value;
        if (target is not null) sheetPath = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        var sheet = Load(sheetPath) ?? throw new InvalidDataException("This Excel file has no sheet.");

        var rows = new List<string[]>();
        foreach (var row in sheet.Descendants(S + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            foreach (var c in row.Elements(S + "c"))
            {
                var col = ColumnIndex(c.Attribute("r")?.Value ?? "");
                var type = c.Attribute("t")?.Value;
                var v = c.Element(S + "v")?.Value ?? "";
                var text = type switch
                {
                    "s" => int.TryParse(v, out var i) && i < shared.Count ? shared[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(S + "t").Select(t => t.Value)),
                    "b" => v == "1" ? "TRUE" : "FALSE",
                    _ => v,
                };
                cells[col < 0 ? cells.Count : col] = text;
            }
            if (cells.Count == 0) continue;
            var arr = new string[cells.Keys.Max() + 1];
            for (var i = 0; i < arr.Length; i++) arr[i] = cells.GetValueOrDefault(i, "");
            if (arr.Any(x => x.Trim().Length > 0)) rows.Add(arr);
        }
        return rows;
    }

    private static int ColumnIndex(string cellRef)
    {
        var n = 0;
        foreach (var ch in cellRef)
        {
            if (!char.IsLetter(ch)) break;
            n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return n - 1;
    }

    public static List<string[]> ReadCsv(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var sep = text.Split('\n').FirstOrDefault() is { } head && head.Count(c => c == ';') > head.Count(c => c == ',') ? ';' : ',';
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cell.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Any(x => x.Trim().Length > 0)) rows.Add(row.ToArray());
                row = new List<string>();
            }
            else cell.Append(ch);
        }
        row.Add(cell.ToString());
        if (row.Any(x => x.Trim().Length > 0)) rows.Add(row.ToArray());
        return rows;
    }

    /// <summary>A date written as 2026-12-20, 20/12/2026, 20-12-2026, 20 Dec 2026, or an Excel day number.</summary>
    public static DateOnly? ParseDate(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 30000 and < 80000)
            return DateOnly.FromDateTime(new DateTime(1899, 12, 30).AddDays(Math.Floor(serial)));
        var formats = new[] { "yyyy-MM-dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "d.M.yyyy", "d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "yyyy/MM/dd" };
        return DateOnly.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }
}
