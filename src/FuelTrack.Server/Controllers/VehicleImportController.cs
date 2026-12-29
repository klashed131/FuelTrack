// v0.17.16 (asked by Faraz Moula, 27 Dec 2026): add Tarahum's vehicles from an Excel list - vans and pickups go to the fleet with
// the section that uses them (or the person they are given to), company cars go to Tarahum cars assigned to their person.
// Preview first (nothing is saved), then Import; a plate already in the system is updated, never added twice.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/fleet/vehicles/import")]
public class VehicleImportController(AppDbContext db, AuditService audit) : ControllerBase
{
    public record Person(Guid Id, string Name, double Score);
    public record Row(int Line, string Kind, string Plate, string Name, string? Make, string? Model, int? Year, string Type, string? Section,
        Guid? AssignedId, string? AssignedText, List<Person> Candidates, bool Active, string Action, Guid? ExistingId, string? Note);

    async Task<bool> OfficeAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.FleetRole == FleetRole.Supervisor || me.IsSuperUser || me.Role is UserRole.Admin or UserRole.Developer or UserRole.ProcurementManager;
    }

    static string Key(string? p) => Regex.Replace((p ?? "").ToUpperInvariant(), "[^A-Z0-9]", "");
    static string PlateDigits(string? p) => Regex.Replace(p ?? "", "[^0-9]", "");
    static readonly HashSet<string> Titles = new() { "dr", "mr", "mrs", "ms", "eng", "sheikh" };
    static List<string> Tokens(string s) => Regex.Split(s.ToLowerInvariant(), "[^a-z\u0600-\u06ff]+").Where(t => t.Length > 1 && !Titles.Contains(t)).ToList();
    static bool Same(string a, string b) => a == b || (a.Length >= 4 && b.Length >= 4 && a[..3] == b[..3] && Math.Abs(a.Length - b.Length) <= 1
        && a.Zip(b).Count(x => x.First != x.Second) <= 1);   // Ahmed / Ahmad, Muhammed / Muhammad

    static List<Person> Match(string? text, List<(Guid Id, string Name)> people)
    {
        var t = Tokens(text ?? "");
        if (t.Count == 0) return new();
        return people.Select(p => { var pt = Tokens(p.Name); var hit = t.Count(x => pt.Any(y => Same(x, y))); return new Person(p.Id, p.Name, Math.Round((double)hit / t.Count, 2)); })
            .Where(p => p.Score >= 0.5).OrderByDescending(p => p.Score).Take(4).ToList();
    }

    [HttpPost("preview")]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Preview(IFormFile file, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        if (file is null || file.Length == 0) return BadRequest(new { message = "Choose the Excel file." });
        List<string[]> sheet;
        await using (var st = file.OpenReadStream())
            sheet = file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? SheetReader.ReadCsv(st) : SheetReader.ReadXlsx(st);
        var people = (await db.Employees.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.FullName }).ToListAsync(ct)).Select(e => (e.Id, e.FullName)).ToList();
        var fleet = (await db.FleetVehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNo }).ToListAsync(ct)).Select(v => (v.Id, v.PlateNo)).ToList();
        var cars = (await db.Vehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNumber }).ToListAsync(ct)).Select(v => (v.Id, v.PlateNumber)).ToList();
        var rows = Parse(sheet, people, fleet, cars);
        return Ok(new { rows, people = people.OrderBy(p => p.Item2).Select(p => new { id = p.Item1, name = p.Item2 }) });
    }

    /// <summary>The vehicle rows of the sheet (section titles and header rows are understood, blank lines skipped).</summary>
    public static List<Row> Parse(List<string[]> sheet, List<(Guid Id, string Name)> people, List<(Guid Id, string PlateNo)> fleet, List<(Guid Id, string PlateNumber)> cars)
    {

        var rows = new List<Row>();
        string section = "", kindNow = "fleet", typeNow = "Van";
        int cType = 1, cPlate = 2, cYear = 3, cUse = 4, cStatus = 5, cKind = -1;
        for (var i = 0; i < sheet.Count; i++)
        {
            var r = sheet[i].Select(x => (x ?? "").Trim()).ToArray();
            string C(int k) => k >= 0 && k < r.Length ? r[k] : "";
            var filled = r.Count(x => x.Length > 0);
            if (filled == 0) continue;
            // a header row ("Plate No#", "Model No#", "Purpose of Use" / "Assigned to", "Status")
            var plateCol = Array.FindIndex(r, x => x.Contains("plate", StringComparison.OrdinalIgnoreCase));
            if (plateCol >= 0)
            {
                cPlate = plateCol;
                cYear = Array.FindIndex(r, x => Regex.IsMatch(x, "model|year", RegexOptions.IgnoreCase));
                cUse = Array.FindIndex(r, x => Regex.IsMatch(x, "purpose|assigned|section|department|use", RegexOptions.IgnoreCase));
                cStatus = Array.FindIndex(r, x => x.Contains("status", StringComparison.OrdinalIgnoreCase));
                var t = Array.FindIndex(r, x => Regex.IsMatch(x, "type|make", RegexOptions.IgnoreCase));
                if (t >= 0) cType = t; else if (plateCol > 1) cType = plateCol - 1;
                cKind = Array.FindIndex(r, x => Regex.IsMatch(x, "^(kind|category|group)$", RegexOptions.IgnoreCase));
                if (r.Any(x => x.Contains("assigned", StringComparison.OrdinalIgnoreCase))) kindNow = "car";
                if (r[0].Length > 0 && !Regex.IsMatch(r[0], "^no", RegexOptions.IgnoreCase) && filled > 2 && plateCol > 0 && !Regex.IsMatch(r[0], "plate|vehicle|kind", RegexOptions.IgnoreCase)) NewSection(r[0]);
                continue;
            }
            // a section title ("High Roof Van", "3 Ton Pickup", "Company Private vehicles") or the sheet's title
            if (filled == 1 && r[0].Length > 0 && !int.TryParse(r[0], out _))
            {
                if (!Regex.IsMatch(r[0], @"\b20\d\d\b") || Regex.IsMatch(r[0], "van|pickup|car|private|truck", RegexOptions.IgnoreCase)) NewSection(r[0]);
                continue;
            }
            var typeText = C(cType); var plate = C(cPlate);
            if (typeText.Length == 0 && plate.Length == 0) continue;
            var kind = cKind >= 0 && C(cKind).Length > 0 ? (Regex.IsMatch(C(cKind), "car|private|company", RegexOptions.IgnoreCase) ? "car" : "fleet") : kindNow;
            int? year = int.TryParse(Regex.Match(C(cYear), @"\d{4}").Value, out var y) && y > 1980 && y < 2100 ? y : null;
            var use = C(cUse);
            var active = !Regex.IsMatch(C(cStatus), "not|inactive|sold|scrap", RegexOptions.IgnoreCase);
            var (make, model) = SplitMake(typeText);
            var type = kind == "car" ? "Car" : Regex.IsMatch(typeText + " " + section, "pickup|ton", RegexOptions.IgnoreCase) ? "Pickup"
                : Regex.IsMatch(typeText + " " + section, "van|hiace|roof", RegexOptions.IgnoreCase) ? "Van" : Regex.IsMatch(typeText, "truck", RegexOptions.IgnoreCase) ? "Truck" : typeNow;
            var cands = Match(use, people);
            Guid? assigned = cands.Count > 0 && cands[0].Score >= 0.75 && (cands.Count == 1 || cands[1].Score < cands[0].Score) ? cands[0].Id : null;
            string? sec = kind == "fleet" && assigned is null ? (use.Length > 0 ? use : Clean(section)) : null;
            Guid? existing = null; string action = "new"; string? note = null;
            if (Key(plate).Length < 3) { action = "skip"; note = "No plate number: type it to import this vehicle."; }
            else
            {
                existing = fleet.Where(v => Key(v.PlateNo) == Key(plate) || (PlateDigits(v.PlateNo).Length >= 4 && PlateDigits(v.PlateNo) == PlateDigits(plate))).Select(v => (Guid?)v.Id).FirstOrDefault()
                    ?? cars.Where(v => Key(v.PlateNumber) == Key(plate) || (PlateDigits(v.PlateNumber).Length >= 4 && PlateDigits(v.PlateNumber) == PlateDigits(plate))).Select(v => (Guid?)v.Id).FirstOrDefault();
                if (existing is not null) { action = "update"; note = "Already in the system: its details are updated."; }
            }
            if (kind == "car" && assigned is null && use.Length > 0) note = (note is null ? "" : note + " ") + "Choose the person it is assigned to.";
            rows.Add(new Row(i + 1, kind, plate, typeText, make, model, year, type, sec, assigned, use.Length > 0 ? use : null, cands, active, action, existing, note));
        }
        return rows;

        void NewSection(string t)
        {
            section = t;
            if (Regex.IsMatch(t, "private|company|car|staff", RegexOptions.IgnoreCase)) kindNow = "car";
            else { kindNow = "fleet"; typeNow = Regex.IsMatch(t, "pickup|ton", RegexOptions.IgnoreCase) ? "Pickup" : Regex.IsMatch(t, "truck", RegexOptions.IgnoreCase) ? "Truck" : "Van"; }
        }
    }

    static string? Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static (string? Make, string? Model) SplitMake(string t)
    {
        t = Regex.Replace(t, @"\s*\(.*?\)", "").Trim();
        var m = Regex.Match(t, @"^([A-Za-z]+)[\s\-]+(.+)$");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value.Trim()) : (t.Length > 0 ? t : null, null);
    }

    public record ApplyRow(string Kind, string Plate, string Name, string? Make, string? Model, int? Year, string? Type, string? Section, Guid? AssignedId, bool Active, bool Include);
    public record ApplyReq(List<ApplyRow> Rows);

    [HttpPost("apply")]
    public async Task<IActionResult> Apply(ApplyReq req, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var me = User.UserId();
        int added = 0, updated = 0, skipped = 0;
        var fleet = await db.FleetVehicles.ToListAsync(ct);
        var cars = await db.Vehicles.ToListAsync(ct);
        foreach (var r in req.Rows ?? new())
        {
            if (!r.Include || Key(r.Plate).Length < 3) { skipped++; continue; }
            var plate = r.Plate.Trim();
            // v0.17.43: one plate (code + number) is one vehicle, whatever the separators or emirate written
            FleetVehicle? fv = fleet.FirstOrDefault(v => Key(v.PlateNo) == Key(plate) || Services.Plates.Same(v.PlateNo, plate));
            Vehicle? cv = fv is null ? cars.FirstOrDefault(v => Key(v.PlateNumber) == Key(plate) || Services.Plates.Same(v.PlateNumber, plate)) : null;
            if (r.Kind == "car")
            {
                if (fv is not null) { skipped++; continue; }   // a fleet van with that plate: left as it is
                var isNew = cv is null;
                cv ??= new Vehicle { PlateNumber = plate, EmployeeId = r.AssignedId ?? me, StartingFigureSource = "Excel import: fuel use not known yet - check it in Cars" };
                cv.Make = r.Make ?? cv.Make; cv.Model = r.Model ?? (cv.Model.Length > 0 ? cv.Model : r.Name); cv.Year = r.Year ?? cv.Year;
                cv.Ownership = r.AssignedId is Guid ? "TarahumAssigned" : "TarahumPool";
                if (r.AssignedId is Guid a) cv.EmployeeId = a;
                cv.RegisteredOwner ??= "Tarahum Charity Foundation";
                cv.IsActive = r.Active; cv.UpdatedUtc = DateTime.UtcNow;
                if (isNew) { db.Vehicles.Add(cv); cars.Add(cv); added++; } else updated++;
            }
            else
            {
                if (cv is not null && fv is null) { skipped++; continue; }   // already a Tarahum car with that plate
                var isNew = fv is null;
                fv ??= new FleetVehicle { PlateNo = plate };
                fv.Name = string.IsNullOrWhiteSpace(r.Name) ? fv.Name : r.Name.Trim(); fv.Make = r.Make ?? fv.Make; fv.Model = r.Model ?? fv.Model; fv.Year = r.Year ?? fv.Year;
                fv.Type = string.IsNullOrWhiteSpace(r.Type) ? fv.Type : r.Type!;
                fv.Section = r.Section; fv.AssignedToId = r.AssignedId; fv.IsActive = r.Active; fv.UpdatedUtc = DateTime.UtcNow;
                if (isNew) { db.FleetVehicles.Add(fv); fleet.Add(fv); added++; } else updated++;
            }
        }
        await db.SaveChangesAsync(ct);
        audit.Log(me, "VehiclesImported", "FleetVehicle", null, $"{added} added, {updated} updated, {skipped} skipped");
        await db.SaveChangesAsync(ct);
        return Ok(new { added, updated, skipped });
    }

    /// <summary>An empty Excel list in the same layout, for adding vehicles later.</summary>
    [HttpGet("template")]
    public IActionResult Template()
    {
        var csv = "Kind,Vehicle type,Plate No#,Model No#,Purpose of Use / Assigned to,Status\n" +
                  "Fleet,Toyota-Hiace High Roof,H-12345,2024,In-Kind Donation,Active\n" +
                  "Car,Nissan Sunny,G-12345,2024,Full name of the staff member,Active\n";
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", "Tarahum vehicles - template.csv");
    }
}
