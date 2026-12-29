// Reads the first sheet of an Excel file (.xlsx) or a CSV file into rows of text, with no extra library (v0.12).
// Used for the supervisor's upload of the day's donors.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace FuelTrack.Server.Services;

/// <summary>v0.17.45: a problem with the uploaded file itself - shown to the person as a plain message, not a server error.</summary>
public class SheetFormatException(string message) : Exception(message) { }

public static class SheetReader
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>v0.17.45: any spreadsheet file people actually upload. Real .xlsx (zip), "Excel" files that are really an HTML
    /// table or text (many systems - ENOC, trackers - export these as .xls), and CSV/tab text all work. An old binary
    /// Excel 97-2003 file gets a clear message instead of a server error.</summary>
    public static List<string[]> ReadAny(Stream stream, string? fileName)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var b = ms.ToArray();
        if (b.Length == 0) throw new SheetFormatException("The file is empty.");
        if (b.Length >= 4 && b[0] == 0x50 && b[1] == 0x4B) { ms.Position = 0; return ReadZip(ms); }
        if (b.Length >= 8 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0)
            throw new SheetFormatException("This is an old Excel 97-2003 (.xls) file. Open it in Excel, choose File → Save As → Excel Workbook (.xlsx), and upload that file.");
        var text = DecodeText(b);
        if (text.IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0) return ReadHtmlTable(text);
        if (text.Contains('\0')) throw new SheetFormatException("This file is not a spreadsheet Tarahum Logistics can read. Save it as Excel Workbook (.xlsx) or CSV and upload again.");
        return ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes(text)));
    }

    public static List<string[]> ReadXlsx(Stream stream) => ReadAny(stream, null);

    static string DecodeText(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 4 && b[1] == 0 && b[3] == 0) return Encoding.Unicode.GetString(b);
        return Encoding.UTF8.GetString(b).TrimStart('\uFEFF');
    }

    /// <summary>The first (largest) HTML table: one row per &lt;tr&gt;, one cell per &lt;td&gt;/&lt;th&gt;.</summary>
    static List<string[]> ReadHtmlTable(string html)
    {
        var tables = System.Text.RegularExpressions.Regex.Matches(html, "<table[\\s\\S]*?</table>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var best = tables.Select(t => t.Value).OrderByDescending(t => System.Text.RegularExpressions.Regex.Matches(t, "<tr", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count).FirstOrDefault() ?? html;
        var rows = new List<string[]>();
        foreach (System.Text.RegularExpressions.Match tr in System.Text.RegularExpressions.Regex.Matches(best, "<tr[^>]*>([\\s\\S]*?)</tr>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            var cells = System.Text.RegularExpressions.Regex.Matches(tr.Groups[1].Value, "<t[dh][^>]*>([\\s\\S]*?)</t[dh]>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                .Select(m => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ")).Replace('\u00A0', ' ').Trim()).ToArray();
            if (cells.Length > 0) rows.Add(cells);
        }
        if (rows.Count == 0) throw new SheetFormatException("No table was found in this file. Save it as Excel Workbook (.xlsx) and upload again.");
        return rows;
    }

    static List<string[]> ReadZip(MemoryStream ms)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(ms, ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new SheetFormatException("This Excel file is damaged or incomplete. Open it in Excel, save it again as .xlsx and upload that file."); }
        using var _ = zip;
        if (zip.GetEntry("xl/workbook.xml") is null) throw new SheetFormatException("This is not an Excel workbook (it may be a Word file or another zip). Upload the .xlsx statement or report.");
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
        // v0.13.38: the ways staff write a date: 23/12/2026, 23/12/26, 23-Dec-2026, 23 Dec, Dec 23, 2026, 23/12, Wednesday,
        // today / tomorrow (English and Arabic), Arabic digits, with or without a time. A date without a year is the next such day.
        s = new string(s.Select(ch => ch is >= '\u0660' and <= '\u0669' ? (char)('0' + ch - '\u0660') : ch is >= '\u06F0' and <= '\u06F9' ? (char)('0' + ch - '\u06F0') : ch).ToArray());
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+\d{1,2}:\d{2}(:\d{2})?(\s*[ap]\.?m\.?)?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim().TrimEnd(',');
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(\d)(st|nd|rd|th)\b", "$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var low = s.ToLowerInvariant();
        if (low is "today" or "اليوم") return today;
        if (low is "tomorrow" or "غدا" or "غداً" or "بكرة" or "بكره") return today.AddDays(1);
        if (Enum.TryParse<DayOfWeek>(low, true, out var dow) && !int.TryParse(low, out _))
        { var k = ((int)dow - (int)today.DayOfWeek + 7) % 7; return today.AddDays(k == 0 ? 7 : k); }
        var formats = new[] { "yyyy-MM-dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "d.M.yyyy", "d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "yyyy/MM/dd",
            "d/M/yy", "d-M-yy", "d.M.yy", "d-MMM-yyyy", "d-MMM-yy", "d MMM yy", "MMM d yyyy", "MMM d, yyyy", "MMMM d, yyyy", "MMMM d yyyy",
            "dddd d MMMM yyyy", "dddd, d MMMM yyyy", "ddd d MMM yyyy", "ddd, d MMM yyyy", "yyyy-MM-ddTHH:mm:ss" };
        if (DateOnly.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return d;
        // month first (12/23/2026), only when the day can't be a month
        if (DateOnly.TryParseExact(s, new[] { "M/d/yyyy", "MM/dd/yyyy", "M/d/yy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var us) && us.Day > 12) return us;
        // no year: 23/12, 23-12, 23 Dec, Dec 23
        foreach (var f in new[] { "d/M", "d-M", "d.M", "d MMM", "d MMMM", "MMM d", "MMMM d", "d-MMM" })
            if (DateTime.TryParseExact(s, f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var nd))
            {
                var c = new DateOnly(today.Year, nd.Month, nd.Day);
                return c < today.AddDays(-30) ? c.AddYears(1) : c;
            }
        return null;
    }
}
