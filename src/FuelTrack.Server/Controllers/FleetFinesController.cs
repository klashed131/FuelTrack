// v0.13.41 (agreed 23 Dec 2026): road fines and helper ratings.
// Fines: the office uploads screenshots (Dubai Police / RTA); Tarahum AI reads every fine on them; the fine names no driver,
// so the system finds who had that van at that date and time and SUGGESTS him; the office confirms (or picks someone else),
// then it goes on the driver's record (score, appraisal, his app) and on the van's costs.
// Helper ratings: the driver rates each helper at the end of the day, the supervisor once a month.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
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
[Route("api/fleet")]
public class FleetFinesController(AppDbContext db, FileStorage files, AiService ai, AuditService audit) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private static string Norm(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    private static string Digits(string? s) => new string((s ?? "").Where(char.IsDigit).ToArray());

    [HttpPost("fines/read")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> Read(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var list = Request.Form.Files.ToList();
        if (list.Count == 0) return BadRequest(new { message = "Choose the fine screenshots." });
        var vans = await PlatesAsync(ct);   // v0.17.15: fleet vans and Tarahum cars
        var added = new List<FleetFine>(); var problems = new List<string>(); var dupes = 0;
        foreach (var file in list.Take(30))
        {
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg", _ => "" };
            if (mime.Length == 0) { problems.Add($"{file.FileName}: upload a photo or PDF."); continue; }
            using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct); var bytes = ms.ToArray();
            var rel = Path.Combine("fines", DateTime.UtcNow.ToString("yyyy-MM"), Guid.NewGuid().ToString("N") + ext);
            var full = files.Under("documents", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
            var read = await ai.ReadFinesAsync(bytes, mime, ct);
            if (read is null || read.Count == 0)
            {
                // kept anyway: the office types the details
                var f0 = new FleetFine { PhotoPath = rel, CreatedById = me.Id, SuggestionNote = "Tarahum AI could not read this screenshot. Type the details." };
                db.FleetFines.Add(f0); added.Add(f0); continue;
            }
            foreach (var r in read)
            {
                if (!string.IsNullOrWhiteSpace(r.FineNo) && await db.FleetFines.AnyAsync(x => x.FineNo == r.FineNo && x.Status != "Dismissed", ct)) { dupes++; continue; }
                var f = new FleetFine
                {
                    PhotoPath = rel, CreatedById = me.Id, FineNo = r.FineNo, Place = r.Place, Violation = r.Violation, AmountAed = r.AmountAed,
                    BlackPoints = r.BlackPoints ?? 0, PlateText = r.PlateNo, Source = r.Source, AiJson = System.Text.Json.JsonSerializer.Serialize(r),
                    OccurredUtc = When(r.DateTime),
                };
                f.VehicleId = MatchVan(vans, r.PlateNo)?.Id;
                await SuggestAsync(f, r.DateTime, ct);
                db.FleetFines.Add(f); added.Add(f);
            }
        }
        audit.Log(me.Id, "FleetFinesRead", nameof(FleetFine), null, $"{added.Count} fines read from {list.Count} files");
        await db.SaveChangesAsync(ct);
        return Ok(new { added = added.Count, duplicates = dupes, problems, fines = await DtosAsync(added, ct) });
    }

    private static DateTime? When(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string[] f = { "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd" };
        return DateTime.TryParseExact(s.Trim(), f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateTime.SpecifyKind(d.AddHours(-4), DateTimeKind.Utc) : null;
    }

    /// <summary>v0.17.15: a plate to match against: a fleet van, or a Tarahum car (pool or assigned to one person).</summary>
    public record PlateRef(Guid Id, string PlateNo, string Kind, string Name, Guid? AssignedTo);

    private async Task<List<PlateRef>> PlatesAsync(CancellationToken ct) =>
        (await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new PlateRef(v.Id, v.PlateNo, "fleet", v.Make ?? v.Type, null)).ToListAsync(ct))
        .Concat(await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool"))
            .Select(v => new PlateRef(v.Id, v.PlateNumber, "car", v.Make + " " + v.Model, v.Ownership == "TarahumAssigned" ? v.EmployeeId : null)).ToListAsync(ct)).ToList();

    private static PlateRef? MatchVan(List<PlateRef> vans, string? plate)
    {
        var d = Digits(plate);
        if (d.Length < 3) return null;
        var hits = vans.Where(v => Digits(v.PlateNo).Length >= 3 && (d.EndsWith(Digits(v.PlateNo)) || Digits(v.PlateNo).EndsWith(d))).ToList();
        return hits.Count == 1 ? hits[0] : hits.FirstOrDefault(v => Norm(plate).EndsWith(Norm(v.PlateNo)));
    }

    /// <summary>v0.17.15: vehicles and people the fine form can choose from (vans and Tarahum cars; fleet drivers and all staff).</summary>
    [HttpGet("fines/options")]
    public async Task<IActionResult> Options(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName)
            .Select(e => new { e.Id, e.FullName, fleetRole = e.FleetRole.ToString() }).ToListAsync(ct);
        return Ok(new { vehicles = (await PlatesAsync(ct)).OrderBy(v => v.Kind).ThenBy(v => v.PlateNo), people });
    }

    /// <summary>Who had the van then: the working day that covers the fine's time (or the only one that date).</summary>
    private async Task SuggestAsync(FleetFine f, string? raw, CancellationToken ct)
    {
        f.SuggestedDriverId = null; f.SuggestedDayId = null;
        if (f.VehicleId is null) { f.SuggestionNote = $"Plate \"{f.PlateText}\" is not one of Tarahum's vans or cars. Choose the vehicle and the driver."; return; }
        var hasTime = raw is not null && raw.Trim().Length > 10;
        DateOnly? date = f.OccurredUtc is DateTime u ? DateOnly.FromDateTime(u.AddHours(4)) : null;
        if (date is null) { f.SuggestionNote = "The date could not be read. Type it to find the driver."; return; }
        // v0.17.15 (agreed 26 Dec 2026): a Tarahum car: who held it then (take / return in the app), or the person it is assigned to
        if (await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == f.VehicleId, ct) is { } car)
        {
            var c0 = date.Value.ToDateTime(TimeOnly.MinValue).AddHours(-4); var c1 = c0.AddDays(1);
            var held = await db.VehicleCustodies.AsNoTracking().Where(c => c.VehicleId == car.Id && c.TakenUtc < c1 && (c.ReturnedUtc == null || c.ReturnedUtc > c0)).OrderBy(c => c.TakenUtc).ToListAsync(ct);
            var who = await db.Employees.AsNoTracking().Where(e => held.Select(h => h.EmployeeId).Contains(e.Id) || e.Id == car.EmployeeId).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
            VehicleCustody? h = null;
            if (hasTime) h = held.FirstOrDefault(c => c.TakenUtc.AddMinutes(-30) <= f.OccurredUtc && (c.ReturnedUtc ?? DateTime.UtcNow).AddMinutes(30) >= f.OccurredUtc);
            if (h is null && held.Select(c => c.EmployeeId).Distinct().Count() == 1) h = held[0];
            if (h is not null)
            {
                f.SuggestedDriverId = h.EmployeeId;
                f.SuggestionNote = $"{who.GetValueOrDefault(h.EmployeeId)} had this Tarahum car on {date:d MMM} (taken {h.TakenUtc.AddHours(4):HH:mm}" +
                    (h.ReturnedUtc is DateTime rt ? $", returned {rt.AddHours(4):HH:mm})" : ", not returned yet)") + (hasTime ? $"; the fine was at {f.OccurredUtc!.Value.AddHours(4):HH:mm}." : "; the fine shows no time.");
            }
            else if (held.Count > 1) f.SuggestionNote = $"Several people had this Tarahum car on {date:d MMM}: " + string.Join(", ", held.Select(c => who.GetValueOrDefault(c.EmployeeId))) + ". Choose the driver.";
            else if (car.Ownership == "TarahumAssigned" && car.EmployeeId is Guid mainId && who.ContainsKey(mainId))
            {
                f.SuggestedDriverId = car.EmployeeId;
                f.SuggestionNote = $"This Tarahum car is assigned to {who[car.EmployeeId!.Value]}. Nobody else took it in the app that day.";
            }
            else f.SuggestionNote = $"Nobody took this Tarahum car in the app on {date:d MMM}. Choose the driver.";
            return;
        }
        var d0 = date.Value.ToDateTime(TimeOnly.MinValue).AddHours(-4); var d1 = d0.AddDays(1);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == f.VehicleId && d.StartUtc < d1 && (d.EndUtc == null || d.EndUtc > d0)).OrderBy(d => d.StartUtc).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Where(e => days.Select(d => d.DriverId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        string Span(FleetDay d) => $"{d.StartUtc.AddHours(4):HH:mm}–{(d.EndUtc is DateTime e ? e.AddHours(4).ToString("HH:mm") : "still out")}";
        FleetDay? hit = null;
        if (hasTime) hit = days.FirstOrDefault(d => d.StartUtc.AddMinutes(-30) <= f.OccurredUtc && (d.EndUtc ?? DateTime.UtcNow).AddMinutes(30) >= f.OccurredUtc);
        if (hit is null && days.Select(d => d.DriverId).Distinct().Count() == 1) hit = days[0];
        if (hit is not null)
        {
            f.SuggestedDriverId = hit.DriverId; f.SuggestedDayId = hit.Id;
            f.SuggestionNote = $"{names.GetValueOrDefault(hit.DriverId)} had this van on {date:d MMM} ({Span(hit)})" + (hasTime ? $"; the fine was at {f.OccurredUtc!.Value.AddHours(4):HH:mm}." : "; the fine shows no time.");
        }
        else if (days.Count > 1) f.SuggestionNote = $"Several drivers used this van on {date:d MMM}: " + string.Join(", ", days.Select(d => $"{names.GetValueOrDefault(d.DriverId)} {Span(d)}")) + ". Choose the driver.";
        else f.SuggestionNote = $"Nobody started a working day with this van on {date:d MMM}. Choose the driver.";
    }

    private async Task<List<object>> DtosAsync(IEnumerable<FleetFine> list, CancellationToken ct)
    {
        var l = list.ToList();
        var ids = l.SelectMany(f => new[] { f.DriverId, f.SuggestedDriverId }).OfType<Guid>().Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var vids = l.Select(f => f.VehicleId).OfType<Guid>().Distinct().ToList();
        var plates = await db.FleetVehicles.AsNoTracking().Where(v => vids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        foreach (var c in await db.Vehicles.AsNoTracking().Where(v => vids.Contains(v.Id)).Select(v => new { v.Id, v.PlateNumber }).ToListAsync(ct)) plates.TryAdd(c.Id, c.PlateNumber);
        return l.Select(f => (object)new
        {
            f.Id, f.FineNo, occurred = f.OccurredUtc, f.Place, f.Violation, f.AmountAed, f.BlackPoints, f.PlateText, f.Source, f.Status, f.Notes,
            f.VehicleId, van = f.VehicleId is Guid v ? plates.GetValueOrDefault(v) : null,
            f.DriverId, driverName = f.DriverId is Guid d ? names.GetValueOrDefault(d) : null,
            f.SuggestedDriverId, suggestedName = f.SuggestedDriverId is Guid s ? names.GetValueOrDefault(s) : null, f.SuggestedDayId, f.SuggestionNote,
            hasPhoto = f.PhotoPath != null, f.CreatedUtc, f.ConfirmedUtc,
        }).ToList();
    }

    [HttpGet("fines")]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] Guid? driverId, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var q = db.FleetFines.AsNoTracking().AsQueryable();
        if (!IsOffice(me)) q = q.Where(f => f.DriverId == me.Id && f.Status == "Confirmed");
        else
        {
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(f => f.Status == status);
            if (driverId is Guid dv) q = q.Where(f => f.DriverId == dv);
        }
        if (DateOnly.TryParse(from, out var fd)) { var u = fd.ToDateTime(TimeOnly.MinValue).AddHours(-4); q = q.Where(f => (f.OccurredUtc ?? f.CreatedUtc) >= u); }
        if (DateOnly.TryParse(to, out var td)) { var u = td.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4); q = q.Where(f => (f.OccurredUtc ?? f.CreatedUtc) < u); }
        var list = await q.OrderByDescending(f => f.OccurredUtc ?? f.CreatedUtc).Take(500).ToListAsync(ct);
        return Ok(await DtosAsync(list, ct));
    }

    public record FineEdit(string? FineNo, string? Occurred, string? Place, string? Violation, decimal? AmountAed, int? BlackPoints, Guid? VehicleId, string? Notes);

    /// <summary>Correct what was read; a new van or date / time finds the driver again.</summary>
    [HttpPut("fines/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, [FromBody] FineEdit r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var f = await db.FleetFines.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        var again = r.VehicleId != f.VehicleId || r.Occurred != f.OccurredUtc?.AddHours(4).ToString("yyyy-MM-dd HH:mm");
        f.FineNo = r.FineNo; f.Place = r.Place; f.Violation = r.Violation; f.AmountAed = r.AmountAed; f.BlackPoints = r.BlackPoints ?? 0; f.VehicleId = r.VehicleId; f.Notes = r.Notes;
        f.OccurredUtc = When(r.Occurred?.Replace('T', ' ')); f.UpdatedUtc = DateTime.UtcNow;
        if (again && f.Status == "ToCheck") await SuggestAsync(f, r.Occurred?.Replace('T', ' '), ct);
        await db.SaveChangesAsync(ct);
        return Ok((await DtosAsync(new[] { f }, ct))[0]);
    }

    public record FineConfirm(Guid DriverId);

    [HttpPost("fines/{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id, [FromBody] FineConfirm r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var f = await db.FleetFines.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!await db.Employees.AnyAsync(e => e.Id == r.DriverId, ct)) return BadRequest(new { message = "Driver not found." });
        var was = f.DriverId;
        f.DriverId = r.DriverId; f.Status = "Confirmed"; f.ConfirmedById = me.Id; f.ConfirmedUtc = DateTime.UtcNow; f.UpdatedUtc = DateTime.UtcNow;
        // the van's costs: one "Fine" record per fine
        if (f.VehicleId is Guid v && f.AmountAed is decimal amt)
        {
            var refNo = f.FineNo ?? f.Id.ToString("N")[..10];
            var rec = await db.FleetVehicleRecords.FirstOrDefaultAsync(x => x.VehicleId == v && x.Kind == VehicleRecordKind.Fine && x.ReferenceNo == refNo, ct);
            if (rec is null) db.FleetVehicleRecords.Add(rec = new FleetVehicleRecord { VehicleId = v, Kind = VehicleRecordKind.Fine, ReferenceNo = refNo, CreatedById = me.Id,
                VehicleKind = await db.Vehicles.AnyAsync(x => x.Id == v, ct) ? "car" : "fleet" });   // v0.17.15
            rec.Date = DateOnly.FromDateTime((f.OccurredUtc ?? f.CreatedUtc).AddHours(4)); rec.CostAed = amt; rec.Confirmed = true;
            rec.Title = $"Fine: {f.Violation ?? "traffic fine"}"; rec.Details = $"{f.Source} · {f.Place} · {f.BlackPoints} black points";
        }
        var when = f.OccurredUtc?.AddHours(4).ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) ?? "";
        if (was != r.DriverId)
            audit.Notify(r.DriverId, null, "A road fine was added to your record",
                $"{f.Violation} · AED {f.AmountAed:N0}{(f.BlackPoints > 0 ? $" · {f.BlackPoints} black points" : "")} · {when} · {f.Place}", $"fine:{f.Id}");
        audit.Log(me.Id, "FleetFineConfirmed", nameof(FleetFine), f.Id, $"{f.FineNo} → {r.DriverId}");
        await db.SaveChangesAsync(ct);
        return Ok((await DtosAsync(new[] { f }, ct))[0]);
    }

    [HttpPost("fines/{id:guid}/dismiss")]
    public async Task<IActionResult> Dismiss(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var f = await db.FleetFines.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        f.Status = "Dismissed"; f.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, "FleetFineDismissed", nameof(FleetFine), f.Id, f.FineNo);
        await db.SaveChangesAsync(ct);
        return Ok();
    }

    [HttpGet("fines/{id:guid}/photo")]
    public async Task<IActionResult> Photo(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var f = await db.FleetFines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f?.PhotoPath is null) return NotFound();
        if (!IsOffice(me) && f.DriverId != me.Id) return Forbid();
        var full = files.Under("documents", f.PhotoPath);
        if (!System.IO.File.Exists(full)) return NotFound();
        var type = Path.GetExtension(full) switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
        return PhysicalFile(full, type);
    }

    // ================================================================== helper ratings
    public record Rate(Guid HelperId, int Rating, string? Note);

    /// <summary>The driver rates his helpers for the day (on that day or the next).</summary>
    [HttpPost("day/{id:guid}/helper-ratings")]
    public async Task<IActionResult> RateDay(Guid id, [FromBody] List<Rate> list, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (d.DriverId != me.Id && !IsOffice(me)) return Forbid();
        foreach (var r in list.Where(r => r.Rating is >= 1 and <= 3 && (r.HelperId == d.Helper1Id || r.HelperId == d.Helper2Id)))
        {
            var x = await db.FleetHelperRatings.FirstOrDefaultAsync(h => h.DayId == id && h.HelperId == r.HelperId && h.Source == "Driver", ct);
            if (x is null) db.FleetHelperRatings.Add(x = new FleetHelperRating { DayId = id, HelperId = r.HelperId, Source = "Driver" });
            x.RaterId = me.Id; x.Rating = r.Rating; x.Note = r.Note; x.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return Ok();
    }

    public record MonthRate(string Month, int Rating, string? Note);

    /// <summary>The supervisor's rating of a helper for a month.</summary>
    [HttpPost("helpers/{id:guid}/monthly-rating")]
    public async Task<IActionResult> RateMonth(Guid id, [FromBody] MonthRate r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (r.Rating is < 1 or > 3 || r.Month.Length != 7) return BadRequest(new { message = "Choose Good, OK or Poor." });
        var x = await db.FleetHelperRatings.FirstOrDefaultAsync(h => h.HelperId == id && h.Month == r.Month && h.Source == "Supervisor", ct);
        if (x is null) db.FleetHelperRatings.Add(x = new FleetHelperRating { HelperId = id, Month = r.Month, Source = "Supervisor" });
        x.RaterId = me.Id; x.Rating = r.Rating; x.Note = r.Note; x.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok();
    }
}
