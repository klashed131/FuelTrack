// Fleet records and reports (v0.12): vehicle register details, maintenance and renewals, documents read by the AI,
// the vehicle timeline and cost report, market value, ENOC VIP statements, fleet reports, collection reports,
// and the admin's AI service settings.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using FuelTrack.Core.Calc;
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
public class FleetRecordsController(AppDbContext db, FileStorage files, AuditService audit, AiService ai, FleetVehicleService vehicles,
    FleetReportService reports, SettingsService settings) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    private static DateOnly? D(string? s) => DateOnly.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    // ================================================================== one vehicle
    [HttpGet("vehicles/{id:guid}")]
    public async Task<IActionResult> Vehicle(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        var year = Today().AddYears(-1).AddDays(1);
        var c = await vehicles.CostsAsync(v, year, Today(), ct);
        var s = await settings.GetAsync();
        return Ok(new
        {
            vehicle = new
            {
                v.Id, v.PlateNo, v.Name, v.Type, v.Make, v.Model, v.Year, status = v.Status.ToString(), fuel = v.Fuel.ToString(), petrolGrade = v.PetrolGrade?.ToString(),
                v.CapacityTons, v.CargoLengthM, v.CargoWidthM, v.CargoHeightM, v.VipTagNo, v.LPer100Km, v.OfficialLPer100Km, v.MeasuredLPer100Km, v.MeasuredKm, v.MeasuredLitres, v.MeasuredUtc,
                figure = FleetCalc.FleetLPer100Km(v.MeasuredLPer100Km, v.OfficialLPer100Km, s.UaeDrivingFactor, v.LPer100Km, v.Type),
                figureSource = FleetCalc.FleetFigureSource(v.MeasuredLPer100Km, v.OfficialLPer100Km, v.LPer100Km),
                v.OdometerDigitCount, v.OdometerDisplayType, v.LastOdometerKm, v.IsActive,
                acquiredDate = v.AcquiredDate?.ToString("yyyy-MM-dd"), v.PurchasePriceAed, registrationExpiry = v.RegistrationExpiry?.ToString("yyyy-MM-dd"),
                insuranceExpiry = v.InsuranceExpiry?.ToString("yyyy-MM-dd"), v.ServiceIntervalKm, v.ServiceIntervalMonths,
                v.OilLastKm, oilLastDate = v.OilLastDate?.ToString("yyyy-MM-dd"), v.OilNextKm, oilNextDate = v.OilNextDate?.ToString("yyyy-MM-dd"), v.OilNextSource,
                nextServiceDate = v.NextServiceDate?.ToString("yyyy-MM-dd"), v.NextServiceKm,
                v.MarketValueLowAed, v.MarketValueHighAed, v.MarketValueUtc, v.MarketValueNote,
            },
            lastYear = new { c.Fuel, c.Litres, c.Maintenance, c.Renewals, c.Other, total = c.Total, c.Km, perKm = c.PerKm, c.Collections, c.Days },
            renewals = (await vehicles.RenewalsAsync(60, ct)).Where(r => r.VehicleId == id),
            timeline = await vehicles.TimelineAsync(v, ct),
            aiReady = await ai.VisionReadyAsync(ct),
        });
    }

    public record RegisterUpdate(string? Make, string? Model, int? Year, string? Status, string? PetrolGrade, double? OfficialLPer100Km,
        string? AcquiredDate, decimal? PurchasePriceAed, string? RegistrationExpiry, string? InsuranceExpiry, int? ServiceIntervalKm,
        int? ServiceIntervalMonths, string? NextServiceDate, double? NextServiceKm, double? OilNextKm = null, bool? OilEdited = null);

    /// <summary>The register details of a vehicle (point 22); the basic fields stay in PUT vehicles/{id}.</summary>
    [HttpPut("vehicles/{id:guid}/register")]
    public async Task<IActionResult> Register(Guid id, [FromBody] RegisterUpdate r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        v.Make = r.Make?.Trim(); v.Model = r.Model?.Trim(); v.Year = r.Year is > 1950 and < 2100 ? r.Year : null;
        v.Status = Enum.TryParse<FleetVehicleStatus>(r.Status, true, out var st) ? st : v.Status;
        v.PetrolGrade = Enum.TryParse<FuelGrade>(r.PetrolGrade, true, out var g) && g != FuelGrade.Diesel ? g : null;
        var oldOfficial = v.OfficialLPer100Km;
        v.OfficialLPer100Km = r.OfficialLPer100Km is > 1 and < 60 ? r.OfficialLPer100Km : null;
        if (oldOfficial != v.OfficialLPer100Km) audit.Log(me.Id, "FleetFigureChanged", nameof(FleetVehicle), v.Id, $"maker's figure {oldOfficial} → {v.OfficialLPer100Km}");
        v.AcquiredDate = D(r.AcquiredDate); v.PurchasePriceAed = r.PurchasePriceAed;
        v.RegistrationExpiry = D(r.RegistrationExpiry); v.InsuranceExpiry = D(r.InsuranceExpiry);
        v.ServiceIntervalKm = r.ServiceIntervalKm is > 0 ? r.ServiceIntervalKm : null; v.ServiceIntervalMonths = r.ServiceIntervalMonths is > 0 ? r.ServiceIntervalMonths : null;
        v.NextServiceDate = D(r.NextServiceDate); v.NextServiceKm = r.NextServiceKm;
        if (r.OilEdited == true && r.OilNextKm != v.OilNextKm) { v.OilNextKm = r.OilNextKm is > 0 ? r.OilNextKm : null; v.OilNextSource = "entered by hand"; }   // v0.17.3
        v.IsActive = v.Status != FleetVehicleStatus.OffRoad || v.IsActive;
        v.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ================================================================== records (service, repair, renewal, permit…)
    public record RecordUpsert(string Kind, string Date, string Title, string? Details, string? Workshop, decimal? CostAed, double? OdometerKm,
        string? ExpiryDate, string? ReferenceNo, bool? Confirmed);

    [HttpPost("vehicles/{id:guid}/records")]
    public async Task<IActionResult> AddRecord(Guid id, [FromBody] RecordUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        var rec = new FleetVehicleRecord { VehicleId = id, CreatedById = me.Id };
        if (Apply(rec, r) is string err) return BadRequest(new { message = err });
        db.FleetVehicleRecords.Add(rec);
        FleetVehicleService.ApplyRecord(v, rec);
        await OilAsync(v, rec, ct);   // v0.17.3
        audit.Log(me.Id, "FleetRecordAdded", nameof(FleetVehicleRecord), rec.Id, $"{v.PlateNo}: {rec.Kind} {rec.Title}");
        await db.SaveChangesAsync(ct);
        return Ok(new { rec.Id });
    }

    /// <summary>v0.17.3: a service record that mentions the oil sets the next oil change (km on the bill, else as last time / 5,000 km).</summary>
    private async Task OilAsync(FleetVehicle v, FleetVehicleRecord rec, CancellationToken ct)
    {
        var text = $"{rec.Title} {rec.Details}".ToLowerInvariant();
        AiService.BillRead? read = null;
        if (rec.AiJson is not null) try { read = System.Text.Json.JsonSerializer.Deserialize<AiService.BillRead>(rec.AiJson); } catch { }
        var oil = read?.OilChange == true || (rec.Kind == VehicleRecordKind.Service && (text.Contains("oil") || text.Contains("زيت")));
        if (!oil) return;
        read = (read ?? new AiService.BillRead(null, null, null, null, null, rec.OdometerKm, null, null, null, null, null, new())) with { OilChange = true };
        var prev = await db.FleetVehicleRecords.AsNoTracking().Where(x => x.VehicleId == rec.VehicleId && x.Id != rec.Id && x.Confirmed && x.OdometerKm != null && x.Date <= rec.Date
            && (x.Kind == VehicleRecordKind.Service || (x.AiJson != null && x.AiJson.Contains("\"OilChange\":true")))).OrderByDescending(x => x.Date).Select(x => x.OdometerKm).FirstOrDefaultAsync(ct);
        FleetVehicleService.ApplyOil(v, rec, read, prev);
    }

    [HttpPut("records/{id:guid}")]
    public async Task<IActionResult> EditRecord(Guid id, [FromBody] RecordUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var rec = await db.FleetVehicleRecords.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return NotFound();
        if (Apply(rec, r) is string err) return BadRequest(new { message = err });
        rec.UpdatedUtc = DateTime.UtcNow;
        var v = await db.FleetVehicles.FirstAsync(x => x.Id == rec.VehicleId, ct);
        FleetVehicleService.ApplyRecord(v, rec);
        await OilAsync(v, rec, ct);   // v0.17.3
        audit.Log(me.Id, "FleetRecordEdited", nameof(FleetVehicleRecord), rec.Id, $"{v.PlateNo}: {rec.Kind} {rec.Title}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record DeleteMany(List<Guid> Ids, string? Confirm);

    /// <summary>v0.17.36 (asked 28 Dec 2026): delete several records at once (typed DELETE); a copy of each is kept and the delete is logged.</summary>
    [HttpPost("records/delete")]
    public async Task<IActionResult> DeleteRecords([FromBody] DeleteMany r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (!string.Equals(r.Confirm?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type DELETE to confirm." });
        var recs = await db.FleetVehicleRecords.Where(x => r.Ids.Contains(x.Id)).ToListAsync(ct);
        if (recs.Count == 0) return NotFound();
        db.AppSettings.Add(new AppSetting { Key = $"Deleted.Records.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}", Value = System.Text.Json.JsonSerializer.Serialize(new { byId = me.Id, utc = DateTime.UtcNow, recs }) });
        db.FleetVehicleRecords.RemoveRange(recs);   // the document files stay on the server
        audit.Log(me.Id, "FleetRecordsDeleted", nameof(FleetVehicleRecord), null, $"{recs.Count}: " + string.Join("; ", recs.Take(20).Select(x => $"{x.Kind} {x.Title} {x.Date} {x.CostAed}")));
        await db.SaveChangesAsync(ct);
        foreach (var vid in recs.Select(x => x.VehicleId).Distinct()) await db.AppSettings.Where(x => x.Key == "Veh.Advice." + vid).ExecuteDeleteAsync(ct);
        Services.PerfCache.Clear();
        return Ok(new { deleted = recs.Count });
    }

    [HttpDelete("records/{id:guid}")]
    public async Task<IActionResult> DeleteRecord(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var rec = await db.FleetVehicleRecords.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return NotFound();
        db.FleetVehicleRecords.Remove(rec);           // the document file stays on the server (vehicle documents are kept)
        audit.Log(me.Id, "FleetRecordDeleted", nameof(FleetVehicleRecord), rec.Id, $"{rec.Kind} {rec.Title} {rec.Date}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static string? Apply(FleetVehicleRecord rec, RecordUpsert r)
    {
        if (!Enum.TryParse<VehicleRecordKind>(r.Kind, true, out var k)) return "Choose what the record is.";
        if (D(r.Date) is not DateOnly date) return "The date is needed.";
        if (string.IsNullOrWhiteSpace(r.Title)) return "A short title is needed.";
        rec.Kind = k; rec.Date = date; rec.Title = r.Title.Trim(); rec.Details = r.Details?.Trim(); rec.Workshop = r.Workshop?.Trim();
        rec.CostAed = r.CostAed; rec.OdometerKm = r.OdometerKm; rec.ExpiryDate = D(r.ExpiryDate); rec.ReferenceNo = r.ReferenceNo?.Trim();
        rec.Confirmed = r.Confirmed ?? true;
        return null;
    }

    // ================================================================== documents read by the AI (point 25)
    /// <summary>
    /// Upload a vehicle document (new or old: registration card, insurance, invoice…). It is kept for the vehicle's life.
    /// The AI reads it into a record that waits for a person to confirm it (or an empty record when the AI is not set up).
    /// </summary>
    [HttpPost("vehicles/{id:guid}/documents")]
    [RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> Document(Guid id, IFormFile file, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg", _ => "" };
        if (mime.Length == 0) return BadRequest(new { message = "Upload a PDF or a photo (JPG, PNG)." });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var rec = new FleetVehicleRecord { VehicleId = id, CreatedById = me.Id, Confirmed = false, Kind = VehicleRecordKind.Other, Date = Today(), Title = Path.GetFileNameWithoutExtension(file.FileName) };
        var rel = Path.Combine(id.ToString("N"), rec.Id.ToString("N") + ext);
        var full = files.Under("documents", "vehicles", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
        rec.DocumentPath = rel; rec.DocumentName = file.FileName;
        var read = await ai.ReadDocumentAsync(bytes, mime, ct);
        if (read is not null)
        {
            rec.AiJson = System.Text.Json.JsonSerializer.Serialize(read);
            if (Enum.TryParse<VehicleRecordKind>(read.Kind, true, out var k)) rec.Kind = k;
            if (!string.IsNullOrWhiteSpace(read.Title)) rec.Title = read.Title.Length > 200 ? read.Title[..200] : read.Title;
            if (D(read.Date) is DateOnly dd) rec.Date = dd;
            rec.ExpiryDate = D(read.ExpiryDate); rec.ReferenceNo = read.ReferenceNo; rec.CostAed = read.CostAed; rec.OdometerKm = read.OdometerKm;
            rec.Workshop = read.Workshop; rec.Details = read.Details;
        }
        // v0.17.34: the same bill saved before (same vehicle, kind, date and amount, or the same reference) is flagged
        var dupOf = await db.FleetVehicleRecords.AsNoTracking().Where(x => x.VehicleId == rec.VehicleId && x.Kind == rec.Kind && x.Date == rec.Date
            && ((rec.CostAed != null && x.CostAed == rec.CostAed) || (rec.ReferenceNo != null && x.ReferenceNo == rec.ReferenceNo))).Select(x => x.Title).FirstOrDefaultAsync(ct);
        if (dupOf is not null) rec.Warnings = $"Looks like a bill already saved: {dupOf} ({rec.Date:d MMM yyyy}).";
        db.FleetVehicleRecords.Add(rec);
        audit.Log(me.Id, "FleetDocumentUploaded", nameof(FleetVehicleRecord), rec.Id, $"{v.PlateNo}: {file.FileName}");
        await db.SaveChangesAsync(ct);
        return Ok(new
        {
            rec.Id, read = read is not null, duplicateOf = dupOf, plateOnDocument = read?.PlateNo, plateMatches = read?.PlateNo is null || Norm(read.PlateNo).EndsWith(Norm(v.PlateNo)),
            record = new { kind = rec.Kind.ToString(), date = rec.Date.ToString("yyyy-MM-dd"), rec.Title, rec.Details, rec.Workshop, rec.CostAed, rec.OdometerKm,
                expiryDate = rec.ExpiryDate?.ToString("yyyy-MM-dd"), rec.ReferenceNo },
        });
    }

    private static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    [HttpGet("records/{id:guid}/document")]
    public async Task<IActionResult> DocumentFile(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var rec = await db.FleetVehicleRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec?.DocumentPath is null) return NotFound();
        var full = files.Under("documents", "vehicles", rec.DocumentPath);
        if (!System.IO.File.Exists(full)) return NotFound();
        var type = Path.GetExtension(full) switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
        return PhysicalFile(full, type, rec.DocumentName);
    }

    // ================================================================== market value (point 28)
    [HttpPost("vehicles/{id:guid}/market-value")]
    public async Task<IActionResult> MarketValue(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!await ai.VisionReadyAsync(ct)) return BadRequest(new { message = "The AI service is not set up yet (Settings → AI services)." });
        var (lo, hi, note) = await ai.MarketValueAsync($"{v.Make} {v.Model} {v.Name} ({v.Type}, {v.CapacityTons} t)".Trim(), v.Year, v.LastOdometerKm, v.Status.ToString(), ct);
        if (lo is null) return BadRequest(new { message = "The AI could not find enough prices for this vehicle. Try again later or add the make, model and year." });
        v.MarketValueLowAed = lo; v.MarketValueHighAed = hi ?? lo; v.MarketValueNote = note; v.MarketValueUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { v.MarketValueLowAed, v.MarketValueHighAed, v.MarketValueNote, v.MarketValueUtc });
    }

    // ================================================================== reports
    /// <summary>Cost and history report for one vehicle (point 27). Opens as a branded page that prints / saves as PDF.</summary>
    [HttpGet("vehicles/{id:guid}/report")]
    public async Task<IActionResult> VehicleReport(Guid id, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? lang, [FromQuery] string? format, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        var t = D(to) ?? Today();
        var f = D(from) ?? v.AcquiredDate ?? t.AddYears(-1).AddDays(1);
        var html = await vehicles.ReportHtmlAsync(v, f, t, lang == "ar", ct);
        return await HtmlResult(html, DocRender.SafeName($"Vehicle report {v.PlateNo} {f:yyyy-MM-dd} to {t:yyyy-MM-dd}"), format, lang, ct);
    }

    /// <summary>v0.13.27: a report page as it is (view), printed to PDF, or its tables as Excel.</summary>
    private async Task<IActionResult> HtmlResult(string html, string name, string? format, string? lang, CancellationToken ct)
    {
        if (format == "xlsx") return File(DocRender.Xlsx(DocRender.FromHtml(html, name, lang == "ar" ? "ar" : "en")), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        if (format != "pdf") return Content(html, "text/html; charset=utf-8");
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, null, ct);
        return pdf is null ? StatusCode(503, new { message = "The PDF could not be made on the server. " + (PdfPrinter.LastError ?? "") }) : File(pdf, "application/pdf", name + ".pdf");
    }

    [HttpGet("fleet-report")]
    public async Task<IActionResult> FleetReport([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var t = D(to) ?? Today();
        return Ok(await vehicles.FleetReportAsync(D(from) ?? new DateOnly(t.Year, 1, 1), t, ct));
    }

    [HttpGet("renewals")]
    public async Task<IActionResult> Renewals([FromQuery] int? days, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        return Ok(await vehicles.RenewalsAsync(days ?? 60, ct));
    }

    /// <summary>ENOC VIP statement upload (point 37): real litres per vehicle, used to measure each vehicle's fuel figure.</summary>
    /// <summary>v0.17.47: statement fills on no vehicle yet (their tag or plate matches none), grouped by tag - always visible until linked.</summary>
    [HttpGet("vip-statement/unlinked")]
    public async Task<IActionResult> VipUnlinked(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var f = await db.FleetFuelFills.AsNoTracking().Where(x => x.VehicleId == null).Select(x => new { x.TagNo, x.PlateNo, x.Utc, x.Litres, x.AmountAed }).ToListAsync(ct);
        return Ok(f.GroupBy(x => string.IsNullOrWhiteSpace(x.TagNo) ? (x.PlateNo ?? "") : x.TagNo!).Where(g => g.Key.Length > 0).Select(g => new
        {
            tag = g.Key, plate = g.Select(x => x.PlateNo).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)), fills = g.Count(),
            litres = Math.Round(g.Sum(x => x.Litres), 1), aed = g.Sum(x => x.AmountAed),
            from = g.Min(x => x.Utc).AddHours(4).ToString("yyyy-MM-dd"), to = g.Max(x => x.Utc).AddHours(4).ToString("yyyy-MM-dd"),
        }).OrderByDescending(x => x.aed));
    }

    public record VipAssign(string Tag, Guid VehicleId);

    /// <summary>v0.17.45: a statement tag on no vehicle - give it to its vehicle; every fill with that tag is linked at once.</summary>
    [HttpPost("vip-statement/assign")]
    public async Task<IActionResult> AssignVip([FromBody] VipAssign r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var n = await vehicles.AssignVipTagAsync(r.Tag, r.VehicleId, me.Id, ct);
        return Ok(new { linked = n });
    }

    [HttpPost("vip-statement")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> VipStatement(IFormFile file, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        await using var st = file.OpenReadStream();
        var rows = SheetReader.ReadAny(st, file.FileName);
        return Ok(await vehicles.ImportVipStatementAsync(rows, me.Id, ct));
    }

    // ---- collection reports (points 18-21)
    /// <summary>The day's report. It is made automatically when the day ends and again after any change, so this only
    /// returns the current one (it is made here only if it is missing, e.g. a day that ended before version 0.12.3).</summary>
    [HttpPost("days/{id:guid}/report")]
    public async Task<IActionResult> GenerateDayReport(Guid id, [FromQuery] string? lang, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
        // v0.13.26: one report per language (English made automatically, Arabic the first time someone asks for it)
        var l = lang == "ar" ? "ar" : "en";
        var rep = await db.FleetReports.AsNoTracking().Where(r => r.DayId == id && r.Language == l).OrderByDescending(r => r.CreatedUtc).FirstOrDefaultAsync(ct);
        // v0.13.27: a report saved as a page (when the PDF printer failed) is printed again
        if (rep is null || !rep.IsPdf || !System.IO.File.Exists(rep.Path))
        {
            if (d.Status != FleetDayStatus.Completed) return BadRequest(new { message = "The report is made when the working day ends." });
            rep = await reports.SaveDayReportAsync(id, me.Id, ct, l);
            if (!rep.IsPdf) return StatusCode(503, new { message = "The PDF could not be made on the server. " + (PdfPrinter.LastError ?? "") });
        }
        if (rep is null) return BadRequest(new { message = "The report is made when the working day ends." });
        return Ok(new { rep.Id, rep.IsPdf, rep.Language, rep.CreatedUtc });
    }

    [HttpGet("reports/{id:guid}/file")]
    public async Task<IActionResult> ReportFile(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var rep = await db.FleetReports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        var d = rep is null ? null : await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == rep.DayId, ct);
        if (rep is null || d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
        if (!System.IO.File.Exists(rep.Path)) return NotFound();
        return PhysicalFile(rep.Path, rep.IsPdf ? "application/pdf" : "text/html; charset=utf-8", Path.GetFileName(rep.Path), enableRangeProcessing: false);
    }

    /// <summary>The day's report as a page (to view or print without saving).</summary>
    [HttpGet("days/{id:guid}/report")]
    public async Task<IActionResult> ViewDayReport(Guid id, [FromQuery] string? lang, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
        return Content(await reports.DayHtmlAsync(id, ct, lang == "ar" ? "ar" : "en"), "text/html; charset=utf-8");
    }

    /// <summary>v0.13.27: the day's report as an Excel file.</summary>
    [HttpGet("days/{id:guid}/report/xlsx")]
    public async Task<IActionResult> DayReportXlsx(Guid id, [FromQuery] string? lang, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
        var m = await reports.DayModelAsync(id, lang == "ar" ? "ar" : "en", ct);
        return File(DocRender.Xlsx(m), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", (m.FileName ?? "Collection report") + ".xlsx");
    }

    /// <summary>v0.13.27 (agreed 21 Dec 2026): the period report - view (html), PDF or Excel - for any dates, everyone or one driver /
    /// vehicle / area, with the sections the user ticked.</summary>
    [HttpGet("period-report")]
    public async Task<IActionResult> PeriodReport([FromQuery] string? from, [FromQuery] string? to, [FromQuery] Guid? driverId, [FromQuery] Guid? vehicleId,
        [FromQuery] string? area, [FromQuery] string? sections, [FromQuery] string? lang, [FromQuery] string? format, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) driverId = me.Id;                               // a driver sees only their own work
        var t = D(to) ?? Today();
        var f = D(from) ?? new DateOnly(t.Year, t.Month, 1);
        if (f > t) (f, t) = (t, f);
        var secs = (sections ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => FleetReportService.PeriodSections.Contains(x)).ToHashSet();
        var m = await reports.PeriodModelAsync(f, t, driverId, vehicleId, area, secs, lang == "ar" ? "ar" : "en", ct);
        return await DocResult(m, format, ct);
    }

    private async Task<IActionResult> DocResult(DocModel m, string? format, CancellationToken ct)
    {
        var webRoot = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var name = m.FileName ?? DocRender.SafeName(m.Title);
        if (format == "xlsx") return File(DocRender.Xlsx(m), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        var html = DocRender.Html(m, webRoot);
        if (format != "pdf") return Content(html, "text/html; charset=utf-8");
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, null, ct);
        return pdf is null ? StatusCode(503, new { message = "The PDF could not be made on the server. " + (PdfPrinter.LastError ?? "") }) : File(pdf, "application/pdf", name + ".pdf");
    }

    // v0.17.29 (agreed 28 Dec 2026): what collecting cost against the donations collected, by day, week or month
    [HttpGet("reports/cost-value")]
    public async Task<IActionResult> CostValue([FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? by, [FromQuery] string? lang, [FromQuery] string? format, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var t = D(to) ?? Today(); var f = D(from) ?? new DateOnly(t.Year, t.Month, 1);
        if (f > t) (f, t) = (t, f);
        if (t.DayNumber - f.DayNumber > 800) f = t.AddDays(-800);
        var cv = HttpContext.RequestServices.GetRequiredService<CostValueService>();
        if (format is null or "json")
        {
            var rows = await cv.BucketsAsync(f, t, by ?? "day", ct);
            return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), rows, total = CostValueService.Total(rows, f, t) });
        }
        return await DocResult(await cv.CostModelAsync(f, t, by ?? "day", lang == "ar", ct), format == "html" ? null : format, ct);
    }

    /// <summary>v0.17.29: the weekly collections report (Saturday to the given day against the week before).</summary>
    [HttpGet("reports/weekly")]
    public async Task<IActionResult> Weekly([FromQuery] string? to, [FromQuery] string? lang, [FromQuery] string? format, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var cv = HttpContext.RequestServices.GetRequiredService<CostValueService>();
        return await DocResult(await cv.WeeklyModelAsync(D(to) ?? Today(), lang == "ar", ct), format, ct);
    }

    [HttpGet("reports/summary")]
    public async Task<IActionResult> Summary([FromQuery] string? from, [FromQuery] string? to, [FromQuery] Guid? vehicleId, [FromQuery] Guid? driverId, [FromQuery] string? area, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var t = D(to) ?? Today();
        return Ok(await reports.SummaryAsync(new FleetReportService.Filter(D(from) ?? new DateOnly(t.Year, t.Month, 1), t, vehicleId, driverId, area), ct));
    }

    [HttpGet("reports/rejected")]
    public async Task<IActionResult> Rejected([FromQuery] string? from, [FromQuery] string? to, [FromQuery] Guid? vehicleId, [FromQuery] Guid? driverId, [FromQuery] string? area, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var t = D(to) ?? Today();
        return Ok(await reports.RejectedAsync(new FleetReportService.Filter(D(from) ?? new DateOnly(t.Year, t.Month, 1), t, vehicleId, driverId, area), ct));
    }

    // ================================================================== AI service settings (admin)
    /// <summary>v0.17.81: a pasted key keeps only letters, digits, - and _ (copying from a web page can add invisible characters).</summary>
    public static string? CleanKey(string? k) => k is null ? null : new string(k.Where(ch => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_').ToArray());

    /// <summary>v0.17.81: asks Tripo3D directly whether the saved key is accepted (account balance), on both Tripo3D sites.</summary>
    [HttpPost("ai-settings/tripo-test")]
    public async Task<IActionResult> TripoTest([FromServices] IHttpClientFactory http, CancellationToken ct)
    {
        if (!User.IsAdmin()) return Forbid();
        var raw = (await ai.GetSettingsAsync(ct)).Tripo3dApiKey ?? "";
        if (raw.Trim().Length == 0) return BadRequest(new { message = "No Tripo3D key is saved." });
        var key = CleanKey(raw.Trim())!;
        var odd = raw.Trim().Length != key.Length ? $" ({raw.Trim().Length - key.Length} invisible character(s) were removed)" : "";
        var shown = key.Length > 10 ? $"{key[..6]}…{key[^4..]}" : "too short";
        var lines = new List<string> { $"Saved key: {shown}, {key.Length} characters{odd}." };
        var c = http.CreateClient("ai"); var ok = false;
        foreach (var (name, url) in new[] { ("International v3", "https://openapi.tripo3d.ai/v3/account/balance"), ("China v3", "https://openapi.tripo3d.com/v3/account/balance"),
                                            ("International v2", "https://api.tripo3d.ai/v2/openapi/user/balance") })
        {
            try
            {
                using var rq = new HttpRequestMessage(HttpMethod.Get, url);
                rq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(20));
                using var res = await c.SendAsync(rq, cts.Token);
                var body = await res.Content.ReadAsStringAsync(cts.Token);
                if (res.IsSuccessStatusCode) ok = true;
                lines.Add($"{name}: {(res.IsSuccessStatusCode ? "ACCEPTED" : "refused")} ({(int)res.StatusCode}) {(body.Length > 160 ? body[..160] : body)}");
            }
            catch (Exception ex) { lines.Add($"{name}: could not be reached ({ex.Message})"); }
        }
        if (raw != key) { var s = await ai.GetSettingsAsync(ct); await ai.SaveSettingsAsync(s with { Tripo3dApiKey = key }, ct); }   // the cleaned key is kept
        if (ok) Vehicle3DMaker.Poke();
        return Ok(new { ok, message = string.Join("\n", lines) });
    }

    [HttpGet("ai-settings")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> GetAi(CancellationToken ct)
    {
        var s = await ai.GetSettingsAsync(ct);
        static string? Mask(string? k) => string.IsNullOrWhiteSpace(k) ? null : (k.Length > 20 ? k[..Math.Min(10, k.Length)] : "") + "••••" + k[^Math.Min(4, k.Length)..];
        return Ok(new { anthropicKey = Mask(s.AnthropicApiKey), s.Model, openAiKey = Mask(s.OpenAiApiKey), s.TranscribeModel, googleMapsKey = Mask(s.GoogleMapsApiKey), tomTomKey = Mask(s.TomTomApiKey), tripoKey = Mask(s.Tripo3dApiKey), geminiKey = Mask(s.GeminiApiKey), s.GeminiModel, s.ValuePercent, s.LivePrices, s.Quality });
    }

    /// <summary>Settings → AI services → Test: does the saved key work?</summary>
    [HttpPost("ai-settings/test")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> TestAi(CancellationToken ct)
    {
        var (ok, message) = await ai.TestAsync(ct);
        return Ok(new { ok, message });
    }

    public record AiUpdate(string? AnthropicApiKey, string? Model, string? OpenAiApiKey, string? TranscribeModel, string? GoogleMapsApiKey, bool? ClearAnthropic, bool? ClearOpenAi, bool? ClearGoogle,
        string? GeminiApiKey = null, string? GeminiModel = null, bool? ClearGemini = null, int? ValuePercent = null, string? LivePrices = null, string? Quality = null, string? TomTomApiKey = null, bool? ClearTomTom = null, string? Tripo3dApiKey = null, bool? ClearTripo = null);

    /// <summary>Keys stay on the server and are never sent back in full. An empty field keeps the saved key.</summary>
    [HttpPut("ai-settings")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> SaveAi([FromBody] AiUpdate r, CancellationToken ct)
    {
        // v0.15.10: a Claude API key starts with sk-ant- and has no spaces (a wrong paste is caught here, not later)
        if (!string.IsNullOrWhiteSpace(r.AnthropicApiKey) && (!r.AnthropicApiKey.Trim().StartsWith("sk-ant-") || r.AnthropicApiKey.Trim().Any(char.IsWhiteSpace) || r.AnthropicApiKey.Trim().Length < 60))
            return BadRequest(new { message = $"That does not look like a Claude API key: it should start with sk-ant-, be about 100 characters long and have no spaces (this one starts with \"{new string(r.AnthropicApiKey.Trim().Take(7).ToArray())}\" and has {r.AnthropicApiKey.Trim().Length} characters). Use the Copy button in console.anthropic.com > API Keys." });
        if (!string.IsNullOrWhiteSpace(r.GeminiApiKey) && (r.GeminiApiKey.Trim().Length < 30 || r.GeminiApiKey.Trim().Any(char.IsWhiteSpace)))
            return BadRequest(new { message = "That does not look like a Gemini key (too short or has spaces). Copy it again from aistudio.google.com." });
        if (!string.IsNullOrWhiteSpace(r.Tripo3dApiKey) && (r.Tripo3dApiKey.Trim().Length < 20 || r.Tripo3dApiKey.Trim().Any(char.IsWhiteSpace)))
            return BadRequest(new { message = "That does not look like a Tripo3D key (too short or has spaces). Copy it again from platform.tripo3d.ai > API Keys." });
        var s = await ai.GetSettingsAsync(ct);
        static string? Pick(string? input, string? saved, bool? clear) => clear == true ? null : string.IsNullOrWhiteSpace(input) ? saved : input.Trim();
        s = s with
        {
            AnthropicApiKey = Pick(r.AnthropicApiKey, s.AnthropicApiKey, r.ClearAnthropic),
            OpenAiApiKey = Pick(r.OpenAiApiKey, s.OpenAiApiKey, r.ClearOpenAi),
            GoogleMapsApiKey = Pick(r.GoogleMapsApiKey, s.GoogleMapsApiKey, r.ClearGoogle),
            TomTomApiKey = Pick(r.TomTomApiKey, s.TomTomApiKey, r.ClearTomTom),
            Tripo3dApiKey = Pick(CleanKey(r.Tripo3dApiKey), s.Tripo3dApiKey, r.ClearTripo),
            GeminiApiKey = Pick(r.GeminiApiKey, s.GeminiApiKey, r.ClearGemini),
            GeminiModel = string.IsNullOrWhiteSpace(r.GeminiModel) ? s.GeminiModel : r.GeminiModel.Trim(),
            ValuePercent = r.ValuePercent is int vp ? Math.Clamp(vp, 10, 200) : s.ValuePercent,
            LivePrices = r.LivePrices is "auto" or "on" or "off" ? r.LivePrices : s.LivePrices,
            Quality = r.Quality is "smart" or "economy" or "balanced" or "best" ? r.Quality : s.Quality,
            Model = string.IsNullOrWhiteSpace(r.Model) ? s.Model : r.Model.Trim(),
            TranscribeModel = string.IsNullOrWhiteSpace(r.TranscribeModel) ? s.TranscribeModel : r.TranscribeModel.Trim(),
        };
        await ai.SaveSettingsAsync(s, ct);
        AiService.RetryClaudeNow();
        audit.Log(User.UserId(), "AiSettingsSaved", "Settings", null, "AI service settings changed");
        await db.SaveChangesAsync(ct);
        // v0.18.0 (Tarahum Nexus Settings): the same Google key is used by Tarahum BMS - saved there too
        string? bms = null;
        if (!string.IsNullOrWhiteSpace(r.GeminiApiKey) || r.ClearGemini == true)
        {
            var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/sync", new { gemini = r.ClearGemini == true ? "-" : r.GeminiApiKey!.Trim() }, ct);
            bms = code == 200 ? "saved" : (code == 0 ? "Tarahum BMS could not be reached: " + body : NexusGateway.BmsMessage(body));
        }
        return Ok(new { ok = true, bms });
    }
}
