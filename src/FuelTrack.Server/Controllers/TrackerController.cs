// v0.15 (agreed with Faraz Moula, 24 Dec 2026): import the vans' GPS tracker report (Falcon "playback" / "history" export,
// Excel or CSV). Two steps: upload (the columns are recognised and shown), then import with the columns confirmed.
// Until Falcon gives an API, this brings their data in. (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/tracker")]
public class TrackerController(AppDbContext db, Services.AuditService audit) : ControllerBase
{
    private static readonly ConcurrentDictionary<Guid, (DateTime utc, string name, List<string[]> rows)> Uploads = new();

    private async Task<bool> OfficeAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.SeesEveryone();
    }

    [HttpGet("imports")]
    public async Task<IActionResult> Imports(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        return Ok(await db.TrackerImports.AsNoTracking().OrderByDescending(i => i.CreatedUtc).Take(50).ToListAsync(ct));
    }

    /// <summary>Step 1: the file is read and its columns guessed.</summary>
    [HttpPost("upload")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        List<string[]> rows;
        try
        {
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            ms.Position = 0;
            rows = Services.SheetReader.ReadAny(ms, file.FileName);   // v0.17.45: .xlsx, HTML ".xls", CSV or tab text
        }
        catch (Exception ex) { return BadRequest(new { message = "The file could not be read: " + ex.Message + ". Export it from Falcon as Excel (.xlsx) or CSV." }); }
        // the header is the first row that names a latitude column
        var h = rows.FindIndex(r => r.Any(c => Norm(c).Contains("lat")));
        if (h < 0) return BadRequest(new { message = "No latitude / longitude columns were found. Export the report that lists positions (Playback / History)." });
        var header = rows[h];
        var data = rows.Skip(h + 1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        foreach (var k in Uploads.Where(u => DateTime.UtcNow - u.Value.utc > TimeSpan.FromHours(1)).Select(u => u.Key).ToList()) Uploads.TryRemove(k, out _);
        var id = Guid.NewGuid();
        Uploads[id] = (DateTime.UtcNow, file.FileName, new List<string[]> { header }.Concat(data).ToList());
        return Ok(new { token = id, columns = header, sample = data.Take(5), rows = data.Count, guess = Guess(header) });
    }

    public record ImportRequest(Guid Token, int? Time, int? Date, int Lat, int Lng, int? Speed, int? Odometer, int? Plate, string? PlateText, int UtcOffsetHours = 4);

    /// <summary>Step 2: the points are saved (a point already there for that van and second is skipped).</summary>
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportRequest r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        if (!Uploads.TryGetValue(r.Token, out var up)) return BadRequest(new { message = "The upload expired. Upload the file again." });
        var fixedPlate = Digits(r.PlateText);
        if (r.Plate is null && string.IsNullOrEmpty(fixedPlate)) return BadRequest(new { message = "Choose the plate column, or type the van's plate." });
        var imp = new TrackerImport { FileName = up.name, ById = User.UserId() };
        var pts = new List<TrackerPoint>();
        var bad = 0;
        foreach (var row in up.rows.Skip(1))
        {
            string Cell(int? i) => i is int k && k >= 0 && k < row.Length ? row[k] : "";
            var plate = r.Plate is int pc ? Digits(Cell(pc)) : fixedPlate;
            if (string.IsNullOrEmpty(plate)) plate = fixedPlate;
            var when = When(Cell(r.Date), Cell(r.Time));
            if (when is null || !Num(Cell(r.Lat), out var la) || !Num(Cell(r.Lng), out var lo) || Math.Abs(la) < 1 || Math.Abs(lo) < 1 || string.IsNullOrEmpty(plate)) { bad++; continue; }
            pts.Add(new TrackerPoint
            {
                Plate = plate!, Utc = DateTime.SpecifyKind(when.Value.AddHours(-r.UtcOffsetHours), DateTimeKind.Utc), Lat = la, Lng = lo, ImportId = imp.Id,
                SpeedKmh = Num(Cell(r.Speed), out var sp) ? sp : null, OdometerKm = Num(Cell(r.Odometer), out var od) && od > 0 ? od : null,
            });
        }
        if (pts.Count == 0) return BadRequest(new { message = $"No positions could be read ({bad} rows skipped). Check the date/time and latitude columns." });
        pts = pts.GroupBy(p => (p.Plate, p.Utc)).Select(g => g.First()).ToList();
        var plates = pts.Select(p => p.Plate).Distinct().ToList();
        var lo2 = pts.Min(p => p.Utc); var hi = pts.Max(p => p.Utc);
        var have = (await db.TrackerPoints.AsNoTracking().Where(p => plates.Contains(p.Plate) && p.Utc >= lo2 && p.Utc <= hi).Select(p => new { p.Plate, p.Utc }).ToListAsync(ct))
            .Select(x => (x.Plate, x.Utc)).ToHashSet();
        var add = pts.Where(p => !have.Contains((p.Plate, p.Utc))).ToList();
        imp.Points = add.Count; imp.Plates = string.Join(", ", plates); imp.FromUtc = lo2; imp.ToUtc = hi;
        db.TrackerImports.Add(imp);
        db.TrackerPoints.AddRange(add);
        audit.Log(User.UserId(), "TrackerImported", nameof(TrackerImport), imp.Id, $"{up.name}: {add.Count} points ({imp.Plates})");
        await db.SaveChangesAsync(ct);
        Uploads.TryRemove(r.Token, out _);
        return Ok(new { added = add.Count, skippedRows = bad, already = pts.Count - add.Count, plates, fromUtc = lo2, toUtc = hi });
    }

    // ------------------------------------------------------------------ reading files
    private static string Norm(string? s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    public static string? Digits(string? s) { var d = new string((s ?? "").Where(char.IsDigit).ToArray()); return d.Length >= 3 ? d.TrimStart('0') : null; }

    private static object Guess(string[] h)
    {
        int? F(params string[] keys) { for (var i = 0; i < h.Length; i++) { var n = Norm(h[i]); if (keys.Any(k => n.Contains(k))) return i; } return null; }
        var dt = F("datetime", "gpstime", "time", "timestamp");
        var date = F("date");
        if (dt == date) date = null;
        return new { time = dt ?? date, date = dt is null ? null : date, lat = F("latitude", "lat"), lng = F("longitude", "lng", "lon"),
            speed = F("speed"), odometer = F("odometer", "odo", "mileage", "distance"), plate = F("plate", "vehicle", "registration", "name") };
    }

    private static bool Num(string? s, out double v) =>
        double.TryParse((s ?? "").Replace(",", ".").Replace("km/h", "").Replace("km", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static readonly string[] Formats = ["dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm:ss", "d/M/yyyy H:mm", "dd-MM-yyyy HH:mm:ss", "dd-MM-yyyy HH:mm",
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss", "dd MMM yyyy HH:mm:ss", "dd-MMM-yyyy HH:mm:ss", "MM/dd/yyyy HH:mm:ss", "dd/MM/yyyy hh:mm:ss tt", "dd/MM/yyyy hh:mm tt"];

    /// <summary>Local (Dubai) date and time from one column or a date column and a time column (also Excel serial numbers).</summary>
    private static DateTime? When(string date, string time)
    {
        var text = string.IsNullOrWhiteSpace(date) ? time : $"{date.Split(' ')[0]} {time}";
        text = text.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var oa) && oa > 30000 && oa < 80000) return DateTime.FromOADate(oa);
        if (!string.IsNullOrWhiteSpace(date) && double.TryParse(date, NumberStyles.Float, CultureInfo.InvariantCulture, out var od) && od > 30000)
        {
            var d = DateTime.FromOADate(Math.Floor(od));
            if (double.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out var ot) && ot < 1) return d.AddDays(ot);
            if (TimeSpan.TryParse(time, CultureInfo.InvariantCulture, out var ts)) return d.Add(ts);
        }
        if (DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var x)) return x;
        return DateTime.TryParse(text, CultureInfo.GetCultureInfo("en-GB"), DateTimeStyles.AllowWhiteSpaces, out var y) ? y : null;
    }

    private static List<string[]> ReadCsv(Stream s)
    {
        using var r = new StreamReader(s, Encoding.UTF8, true);
        var all = r.ReadToEnd();
        var sep = all.Count(c => c == ';') > all.Count(c => c == ',') ? ';' : all.Count(c => c == '\t') > all.Count(c => c == ',') ? '\t' : ',';
        var rows = new List<string[]>(); var cur = new List<string>(); var sb = new StringBuilder(); var q = false;
        for (var i = 0; i < all.Length; i++)
        {
            var c = all[i];
            if (q) { if (c == '"') { if (i + 1 < all.Length && all[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); continue; }
            if (c == '"') q = true;
            else if (c == sep) { cur.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\n') { cur.Add(sb.ToString().TrimEnd('\r')); sb.Clear(); rows.Add(cur.ToArray()); cur.Clear(); }
            else sb.Append(c);
        }
        if (sb.Length > 0 || cur.Count > 0) { cur.Add(sb.ToString()); rows.Add(cur.ToArray()); }
        return rows;
    }

    /// <summary>The first sheet of an .xlsx file (no extra library: it is a zip of XML).</summary>
    private static List<string[]> ReadXlsx(Stream s)
    {
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = new List<string>();
        var ss = zip.GetEntry("xl/sharedStrings.xml");
        if (ss is not null)
            using (var st = ss.Open())
                shared = XDocument.Load(st).Root!.Elements(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToList();
        var sheet = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.FullName).First();
        using var sh = sheet.Open();
        var rows = new List<string[]>();
        foreach (var row in XDocument.Load(sh).Descendants(ns + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            foreach (var c in row.Elements(ns + "c"))
            {
                var refr = (string?)c.Attribute("r") ?? "";
                var col = 0; foreach (var ch in refr.TakeWhile(char.IsLetter)) col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
                var t = (string?)c.Attribute("t");
                var v = c.Element(ns + "v")?.Value ?? string.Concat(c.Descendants(ns + "t").Select(x => x.Value));
                if (t == "s" && int.TryParse(v, out var si) && si < shared.Count) v = shared[si];
                cells[Math.Max(0, col - 1)] = v;
            }
            var n = cells.Count == 0 ? 0 : cells.Keys.Max() + 1;
            rows.Add(Enumerable.Range(0, n).Select(i => cells.GetValueOrDefault(i) ?? "").ToArray());
        }
        return rows;
    }
}
