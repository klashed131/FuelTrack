using System.IO.Compression;
using System.Text;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Ocr;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Contracts;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/reports")]
public class ReportsController(ReportService reports, AccessService access) : ControllerBase
{
    /// <summary>Monthly driver summary in plain language + figures. month = yyyy-MM (UAE time), default this month.</summary>
    [HttpGet("driver/{employeeId:guid}")]
    public async Task<IActionResult> Driver(Guid employeeId, [FromQuery] string? month, CancellationToken ct)
    {
        if (!await access.CanViewAsync(User, employeeId)) return NotFound();
        var (from, to, label) = MonthRange(month);
        var (summary, stats) = await reports.DriverAsync(employeeId, from, to, label, ct);
        return Ok(new { summary.Status, summary.Text, summary.Cautions, stats });
    }

    /// <summary>Card balance and fuel usage for every card you can see (staff: own; manager: team; office: all).</summary>
    [HttpGet("cards")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Cards([FromServices] CardStatusService cards, CancellationToken ct) =>
        Ok(await cards.ForAsync(access.VisibleEmployeeIds(User), ct));

    /// <summary>
    /// Reports section: one table for any period and person.
    /// type = summary | trips | bills | findings | topups | cards; from/to in UTC; employeeId optional; status filters findings / top-ups.
    /// Only people the user may see are included (staff: own; manager: team; office: everyone).
    /// </summary>
    [HttpGet("table")]
    public async Task<IActionResult> Table([FromServices] AppDbContext db, [FromServices] CardStatusService cards, [FromServices] FuelAccountService fuel,
        [FromQuery] string type, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? employeeId,
        [FromQuery] string? status, [FromQuery] string? department, CancellationToken ct)
    {
        var f = from ?? DateTime.UtcNow.AddDays(-30);
        var t = to ?? DateTime.UtcNow;
        var ids = access.VisibleEmployeeIds(User);
        if (employeeId is Guid one) ids = ids.Where(x => x == one);
        if (!string.IsNullOrWhiteSpace(department)) { var dep = department; ids = ids.Where(x => db.Employees.Any(e => e.Id == x && e.Department == dep)); }
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => new { e.FullName, e.EmployeeNo, e.Department, e.JobTitle }, ct);
        string N(Guid id) => names.TryGetValue(id, out var n) ? n.FullName : "";
        string No(Guid id) => names.TryGetValue(id, out var n) ? n.EmployeeNo : "";

        switch ((type ?? "summary").ToLowerInvariant())
        {
            case "trips":
                return Ok(await db.Trips.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.StartUtc >= f && x.StartUtc < t && x.EndUtc != null)
                    .OrderByDescending(x => x.StartUtc)
                    .Select(x => new
                    {
                        x.Id, x.EmployeeId, Employee = x.Employee!.FullName, x.Employee.EmployeeNo, Plate = x.Vehicle!.PlateNumber, x.StartUtc, x.EndUtc,
                        x.StartPlace, x.EndPlace, x.Purpose, Km = x.FinalDistanceKm, x.DistanceSource, Litres = x.EstimatedLitres, CostAed = x.EstimatedCostAed,
                        x.MaxSpeedKmh, x.OverSpeedMinutes, x.ReviewStatus, x.Status, AddedLater = x.IsManual,
                        OpenFlags = db.Flags.Count(fl => fl.TripId == x.Id && fl.Status == FlagStatus.Open && fl.Severity != FlagSeverity.Info)
                    }).Take(5000).ToListAsync(ct));

            case "bills":
                return Ok(await BillAuditAsync(db, ids, f, t, ct));

            case "usage":
            {
                // Work vs personal use: total km from the odometer (trips + bills), work km from approved trips,
                // fuel bought on the card vs fuel the work trips needed.
                var empIds = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.IsDriver).Select(e => e.Id).ToListAsync(ct);
                var tr = await db.Trips.AsNoTracking().Where(x => empIds.Contains(x.EmployeeId) && x.Status != TripStatus.Cancelled && x.StartUtc < t)
                    .Select(x => new { x.EmployeeId, x.VehicleId, x.StartUtc, x.Status, x.StartOdometerKm, x.EndOdometerKm, x.FinalDistanceKm, x.EstimatedCostAed, x.IsManual })
                    .ToListAsync(ct);
                var bl = await db.FuelReceipts.AsNoTracking().Where(x => empIds.Contains(x.EmployeeId) && x.Status != ReceiptStatus.Rejected && !x.IsPersonal && x.ReceiptUtc < t)
                    .Select(x => new { x.EmployeeId, x.VehicleId, x.ReceiptUtc, x.OdometerKm, x.TotalAed, x.Litres }).ToListAsync(ct);
                var rows = new List<(decimal diff, object row)>();
                foreach (var id in empIds)
                {
                    var myTrips = tr.Where(x => x.EmployeeId == id).ToList();
                    var myBills = bl.Where(x => x.EmployeeId == id).ToList();
                    double totalKm = 0; var enough = false;
                    foreach (var veh in myTrips.Select(x => x.VehicleId).Concat(myBills.Select(x => x.VehicleId)).Distinct())
                    {
                        var points = myTrips.Where(x => x.VehicleId == veh)
                            .SelectMany(x => new[] { (x.StartUtc, x.StartOdometerKm), (x.StartUtc.AddMinutes(1), x.EndOdometerKm) })
                            .Concat(myBills.Where(x => x.VehicleId == veh).Select(x => (x.ReceiptUtc, x.OdometerKm)))
                            .Where(p => p.Item2 is > 0).Select(p => (utc: p.Item1, km: p.Item2!.Value)).OrderBy(p => p.utc).ToList();
                        var before = points.LastOrDefault(p => p.utc < f);
                        var inside = points.Where(p => p.utc >= f).ToList();
                        if (before.km > 0) inside.Insert(0, before);
                        if (inside.Count >= 2) { totalKm += Math.Max(0, inside.Max(p => p.km) - inside.Min(p => p.km)); enough = true; }
                    }
                    var period = myTrips.Where(x => x.StartUtc >= f).ToList();
                    var workKm = period.Where(x => x.Status is TripStatus.Completed or TripStatus.AutoEnded).Sum(x => x.FinalDistanceKm ?? 0);
                    var pendingKm = period.Where(x => x.Status == TripStatus.PendingApproval).Sum(x => x.FinalDistanceKm ?? 0);
                    var addedLater = period.Count(x => x.IsManual);
                    var needed = period.Where(x => x.Status is TripStatus.Completed or TripStatus.AutoEnded).Sum(x => x.EstimatedCostAed ?? 0);
                    var bought = myBills.Where(x => x.ReceiptUtc >= f).Sum(x => x.TotalAed);
                    if (period.Count == 0 && bought == 0) continue;
                    var personalKm = enough ? Math.Max(0, totalKm - workKm - pendingKm) : (double?)null;
                    rows.Add((bought - needed, new
                    {
                        EmployeeId = id, Employee = N(id), EmployeeNo = No(id),
                        TotalKm = enough ? Math.Round(totalKm, 0) : (double?)null,
                        WorkKm = Math.Round(workKm, 1), PendingKm = Math.Round(pendingKm, 1), PersonalKm = personalKm is double pk ? Math.Round(pk, 0) : (double?)null,
                        WorkSharePct = enough && totalKm > 0 ? Math.Round(Math.Min(100, workKm / totalKm * 100), 0) : (double?)null,
                        AddedLater = addedLater,
                        FuelBoughtAed = bought, FuelForWorkAed = Math.Round(needed, 2), DifferenceAed = Math.Round(bought - needed, 2),
                        Note = !enough ? "Not enough odometer readings in this period"
                             : bought > needed * 1.15m && bought - needed > 20 ? "Card fuel is more than the work trips needed"
                             : "OK"
                    }));
                }
                return Ok(rows.OrderByDescending(r => r.diff).Select(r => r.row));
            }

            case "findings":
            {
                var q = db.Flags.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.CreatedUtc >= f && x.CreatedUtc < t);
                q = (status ?? "").ToLowerInvariant() switch
                {
                    "open" => q.Where(x => x.Status == FlagStatus.Open && x.Severity != FlagSeverity.Info),
                    "ok" or "resolved" => q.Where(x => x.Status != FlagStatus.Open),
                    "notes" => q.Where(x => x.Severity == FlagSeverity.Info),
                    "critical" => q.Where(x => x.Severity == FlagSeverity.Critical),
                    _ => q
                };
                var rows = await q.OrderByDescending(x => x.CreatedUtc)
                    .Select(x => new { x.Id, x.EmployeeId, x.CreatedUtc, x.Code, x.Severity, x.Message, x.Status, x.ResolutionNote, x.TripId, x.ReceiptId, x.TopUpRequestId })
                    .Take(5000).ToListAsync(ct);
                return Ok(rows.Select(x => new { x.Id, x.EmployeeId, Employee = N(x.EmployeeId), EmployeeNo = No(x.EmployeeId), x.CreatedUtc, x.Code, x.Severity, x.Message, x.Status, x.ResolutionNote, x.TripId, x.ReceiptId, x.TopUpRequestId }));
            }

            case "topups":
            {
                var q = db.TopUpRequests.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.CreatedUtc >= f && x.CreatedUtc < t);
                if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TopUpStatus>(status, true, out var st)) q = q.Where(x => x.Status == st);
                var reqs = await q.OrderByDescending(x => x.CreatedUtc).Select(x => new
                {
                    x.Id, x.EmployeeId, x.CreatedUtc, x.RequestedAmountAed, x.Status, x.VariancePct, x.RequiresJustification, x.Justification,
                    x.ManagerById, x.ManagerUtc, x.ProcurementManagerById, x.ProcurementManagerUtc, x.DecidedUtc, x.DecisionNote,
                    Card = db.FuelCards.Where(c => c.Id == x.FuelCardId).Select(c => c.CardLast4).FirstOrDefault(),
                    Loaded = db.CardTopUps.Where(c => c.TopUpRequestId == x.Id).Sum(c => (decimal?)c.AmountAed),
                    LoadedUtc = db.CardTopUps.Where(c => c.TopUpRequestId == x.Id).Max(c => (DateTime?)c.TopUpUtc)
                }).Take(5000).ToListAsync(ct);
                var manual = await db.CardTopUps.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.TopUpRequestId == null && x.TopUpUtc >= f && x.TopUpUtc < t)
                    .Select(x => new { x.Id, x.EmployeeId, x.TopUpUtc, x.AmountAed, x.Notes, Card = x.FuelCard!.CardLast4 }).ToListAsync(ct);
                var people = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName }).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
                string P(Guid? id) => id is Guid g && people.TryGetValue(g, out var n) ? n : "";
                var list = reqs.Select(x => new
                {
                    x.Id, x.EmployeeId, Employee = N(x.EmployeeId), EmployeeNo = No(x.EmployeeId), DateUtc = x.CreatedUtc, x.Card, RequestedAed = (decimal?)x.RequestedAmountAed,
                    LoadedAed = x.Loaded, x.LoadedUtc, Status = x.Status.ToString(), x.VariancePct, x.RequiresJustification,
                    ManagerApproval = x.ManagerUtc == null ? "" : P(x.ManagerById), x.ManagerUtc,
                    ProcurementApproval = x.ProcurementManagerUtc == null ? "" : P(x.ProcurementManagerById), x.ProcurementManagerUtc, Note = x.DecisionNote ?? x.Justification
                }).ToList();
                if (string.IsNullOrWhiteSpace(status))
                    list.AddRange(manual.Select(x => new
                    {
                        x.Id, x.EmployeeId, Employee = N(x.EmployeeId), EmployeeNo = No(x.EmployeeId), DateUtc = x.TopUpUtc, x.Card, RequestedAed = (decimal?)null,
                        LoadedAed = (decimal?)x.AmountAed, LoadedUtc = (DateTime?)x.TopUpUtc, Status = "ManualLoad", VariancePct = (double?)null, RequiresJustification = false,
                        ManagerApproval = "", ManagerUtc = (DateTime?)null, ProcurementApproval = "", ProcurementManagerUtc = (DateTime?)null, Note = x.Notes
                    }));
                return Ok(list.OrderByDescending(x => x.DateUtc));
            }

            case "cards":
                return Ok(await cards.ForAsync(ids, ct));

            default: // summary per person
            {
                var trips = await db.Trips.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.StartUtc >= f && x.StartUtc < t && x.EndUtc != null)
                    .GroupBy(x => x.EmployeeId)
                    .Select(g => new { g.Key, N = g.Count(), Km = g.Sum(x => x.FinalDistanceKm ?? 0), L = g.Sum(x => x.EstimatedLitres ?? 0), Aed = g.Sum(x => x.EstimatedCostAed ?? 0), MaxSpeed = g.Max(x => x.MaxSpeedKmh) })
                    .ToDictionaryAsync(x => x.Key, ct);
                var bills = await db.FuelReceipts.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.ReceiptUtc >= f && x.ReceiptUtc < t && x.Status != ReceiptStatus.Rejected && !x.IsPersonal)
                    .GroupBy(x => x.EmployeeId).Select(g => new { g.Key, N = g.Count(), L = g.Sum(x => x.Litres), Aed = g.Sum(x => x.TotalAed) })
                    .ToDictionaryAsync(x => x.Key, ct);
                var tops = await db.CardTopUps.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.TopUpUtc >= f && x.TopUpUtc < t)
                    .GroupBy(x => x.EmployeeId).Select(g => new { g.Key, N = g.Count(), Aed = g.Sum(x => x.AmountAed) }).ToDictionaryAsync(x => x.Key, ct);
                var flags = await db.Flags.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.CreatedUtc >= f && x.CreatedUtc < t && x.Severity != FlagSeverity.Info)
                    .GroupBy(x => x.EmployeeId).Select(g => new { g.Key, Open = g.Count(x => x.Status == FlagStatus.Open), Ok = g.Count(x => x.Status != FlagStatus.Open), Critical = g.Count(x => x.Severity == FlagSeverity.Critical) })
                    .ToDictionaryAsync(x => x.Key, ct);
                var accounts = await fuel.ForEmployeesAsync(names.Keys.ToList(), f, t, ct);
                var rows = names.Select(kv =>
                {
                    var acc = accounts.GetValueOrDefault(kv.Key);
                    trips.TryGetValue(kv.Key, out var tr); bills.TryGetValue(kv.Key, out var bi);
                    tops.TryGetValue(kv.Key, out var to); flags.TryGetValue(kv.Key, out var fl);
                    var need = tr?.Aed ?? 0; var spent = bi?.Aed ?? 0;
                    return new
                    {
                        EmployeeId = kv.Key, Employee = kv.Value.FullName, kv.Value.EmployeeNo, kv.Value.Department, kv.Value.JobTitle,
                        Trips = tr?.N ?? 0, Km = Math.Round(tr?.Km ?? 0, 1), TripLitres = Math.Round(tr?.L ?? 0, 1), TripsCostAed = need,
                        Bills = bi?.N ?? 0, BillLitres = Math.Round(bi?.L ?? 0, 1), BillsAed = spent,
                        TopUps = to?.N ?? 0, TopUpsAed = to?.Aed ?? 0,
                        DifferenceAed = acc?.NonWorkAed ?? 0, NonWorkLitres = acc?.NonWorkLitres ?? 0, FuelInCarLitres = acc?.InCarLitres, WorkKmLeft = acc?.WorkKmLeft,
                        VariancePct = acc is { FilledLitres: > 0 } ? (double?)Math.Round(acc.NonWorkLitres / acc.FilledLitres * 100, 0) : null,
                        MaxSpeedKmh = tr?.MaxSpeed, OpenFindings = fl?.Open ?? 0, ResolvedFindings = fl?.Ok ?? 0, CriticalFindings = fl?.Critical ?? 0,
                        Result = (fl?.Critical ?? 0) > 0 ? "Needs attention" : (fl?.Open ?? 0) > 0 ? "Review recommended" : (tr is null && bi is null && to is null) ? "No activity" : "All clear"
                    };
                }).OrderBy(x => x.Result == "No activity").ThenByDescending(x => x.OpenFindings).ThenBy(x => x.Employee).ToList();
                return Ok(rows);
            }
        }
    }

    /// <summary>One row of the fuel bill audit: what was submitted, what the photo says (OCR), the official price and every rule check.</summary>
    public record BillAudit(Guid Id, Guid EmployeeId, string Employee, string EmployeeNo, string? Department, DateTime ReceiptUtc, string? Station,
        string? ReceiptNumber, string? Card, string? Plate, FuelGrade? FuelGrade, double Litres, decimal PricePerLitre, decimal TotalAed,
        decimal? OfficialPrice, decimal? PriceDiffAed, bool IsFullTank, double? TankLitres, double? OcrLitres, decimal? OcrTotalAed,
        string OcrCheck, string Checks, string Result, ReceiptStatus Status, bool HasPhoto, bool WasEdited)
    {
        public ReceiptRead? Photo { get; init; }
    }

    private async Task<List<BillAudit>> BillAuditAsync(AppDbContext db, IQueryable<Guid> ids, DateTime f, DateTime t, CancellationToken ct)
    {
        var raw = await db.FuelReceipts.AsNoTracking().Where(x => ids.Contains(x.EmployeeId) && x.ReceiptUtc >= f && x.ReceiptUtc < t)
            .OrderBy(x => x.ReceiptUtc)
            .Select(x => new
            {
                x.Id, x.EmployeeId, x.ReceiptUtc, x.StationName, x.ReceiptNumber, x.FuelGrade, x.Litres, x.PricePerLitre, x.TotalAed, x.IsFullTank,
                x.OcrRawText, x.WasEdited, x.Status, x.PhotoPath,
                Emp = db.Employees.Where(e => e.Id == x.EmployeeId).Select(e => new { e.FullName, e.EmployeeNo, e.Department }).FirstOrDefault(),
                Card = db.FuelCards.Where(c => c.Id == x.FuelCardId).Select(c => c.CardLast4).FirstOrDefault(),
                Car = db.Vehicles.Where(v => v.Id == x.VehicleId).Select(v => new { v.PlateNumber, v.TankCapacityLitres }).FirstOrDefault(),
                Flags = db.Flags.Where(fl => fl.ReceiptId == x.Id).Select(fl => new { fl.Severity, fl.Message, fl.Status }).ToList()
            }).Take(5000).ToListAsync(ct);
        var prices = await db.FuelPrices.AsNoTracking().ToListAsync(ct);
        decimal? Official(DateTime utc, FuelGrade? g)
        {
            if (g is null) return null;
            var m = PriceService.UaeMonth(utc);
            return prices.Where(p => p.Grade == g && p.Month <= m).OrderByDescending(p => p.Month).Select(p => (decimal?)p.PriceAed).FirstOrDefault();
        }
        return raw.Select(x =>
        {
            var o = ReceiptText.Read(x.OcrRawText);
            var off = Official(x.ReceiptUtc, x.FuelGrade);
            string ocr;
            if (string.IsNullOrWhiteSpace(x.OcrRawText)) ocr = x.PhotoPath is null ? "No photo" : "Photo not readable";
            else if (o.TotalAed is null && o.Litres is null) ocr = "Photo not readable";
            else
            {
                var totOk = o.TotalAed is null || Math.Abs(o.TotalAed.Value - x.TotalAed) <= 0.5m;
                var litOk = o.Litres is null || Math.Abs(o.Litres.Value - x.Litres) <= 0.3;
                ocr = totOk && litOk ? "Matches photo" : "Differs from photo";
            }
            var real = x.Flags.Where(fl => fl.Severity != FlagSeverity.Info).ToList();
            var checks = real.Count == 0 ? "All checks passed" : string.Join(" | ", real.Select(fl => (fl.Status == FlagStatus.Open ? "" : "[resolved] ") + fl.Message));
            var result = x.Status == ReceiptStatus.Rejected ? "Rejected"
                : real.Any(fl => fl.Status == FlagStatus.Open) || ocr == "Differs from photo" ? "Check"
                : "OK";
            return new BillAudit(x.Id, x.EmployeeId, x.Emp?.FullName ?? "", x.Emp?.EmployeeNo ?? "", x.Emp?.Department, x.ReceiptUtc, x.StationName,
                x.ReceiptNumber, x.Card, x.Car?.PlateNumber, x.FuelGrade, x.Litres, x.PricePerLitre, x.TotalAed,
                off, off is null ? null : Math.Round((x.PricePerLitre - off.Value) * (decimal)x.Litres, 2), x.IsFullTank, x.Car?.TankCapacityLitres,
                o.Litres, o.TotalAed, ocr, checks, result, x.Status, x.PhotoPath is not null, x.WasEdited) { Photo = o };
        }).ToList();
    }

    /// <summary>
    /// Accounts / audit pack for fuel bills: a zip with every bill photo (named date_employee_receipt), the register
    /// as an Excel-ready CSV and a printable audit report (OCR vs submitted, official price, rule checks, totals per person).
    /// </summary>
    [HttpGet("bills-pack")]
    public async Task<IActionResult> BillsPack([FromServices] AppDbContext db, [FromServices] FileStorage files, [FromServices] AuditService audit,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? employeeId, CancellationToken ct)
    {
        var f = from ?? DateTime.UtcNow.AddDays(-30);
        var t = to ?? DateTime.UtcNow;
        var ids = access.VisibleEmployeeIds(User);
        if (employeeId is Guid one) ids = ids.Where(x => x == one);
        var rows = await BillAuditAsync(db, ids, f, t, ct);
        static string Safe(string? s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"[^A-Za-z0-9\-]+", "-").Trim('-');
        static string L(DateTime utc) => utc.AddHours(4).ToString("yyyy-MM-dd HH:mm");
        static string Csv(object? v) { var s = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? ""; return s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
        static string? XlText(string? v) => string.IsNullOrEmpty(v) ? v : "=\"" + v + "\"";   // long numbers stay exact in Excel
        static string H(object? v) => System.Net.WebUtility.HtmlEncode(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "");

        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            var photoNames = new Dictionary<Guid, string>();
            foreach (var r in rows.Where(r => r.HasPhoto))
            {
                var path = files.FullPath(FileStorage.RelativePath("receipt", r.Id));
                if (!System.IO.File.Exists(path)) continue;
                var name = $"receipts/{r.ReceiptUtc.AddHours(4):yyyy-MM-dd}_{Safe(r.EmployeeNo)}_{(Safe(r.ReceiptNumber) is { Length: > 0 } rn ? rn : r.Id.ToString("N")[..8])}.jpg";
                photoNames[r.Id] = name;
                zip.CreateEntryFromFile(path, name, System.IO.Compression.CompressionLevel.Fastest);
            }

            var csv = new StringBuilder();
            csv.AppendLine("Date (UAE),Employee ID,Employee,Department,Card,Car,Station,Receipt No,Fuel,Litres,Price AED/L,Total AED,Official AED/L,Price difference AED,Full tank,Tank L,OCR litres,OCR total AED,Photo check,Rule checks,Result,Status,Photo file,Plate on receipt,Sale transaction,Payment transaction,Auth code,Site,Pump,Customer on receipt,Amount before VAT,VAT AED,Payment method");
            foreach (var r in rows)
                csv.AppendLine(string.Join(",", new object?[] { L(r.ReceiptUtc), r.EmployeeNo, r.Employee, r.Department, r.Card is null ? "" : "••" + r.Card, r.Plate, r.Station, r.ReceiptNumber,
                    r.FuelGrade, r.Litres, r.PricePerLitre, r.TotalAed, r.OfficialPrice, r.PriceDiffAed, r.IsFullTank ? "Yes" : "No", r.TankLitres, r.OcrLitres, r.OcrTotalAed,
                    r.OcrCheck, r.Checks, r.Result, r.Status, photoNames.GetValueOrDefault(r.Id),
                    r.Photo?.Plate, XlText(r.Photo?.ReceiptNumber), XlText(r.Photo?.PaymentTransaction), r.Photo?.AuthCode, r.Photo?.SiteNo, r.Photo?.PumpNo,
                    r.Photo?.CustomerName, r.Photo?.AmountExVatAed, r.Photo?.VatAed, r.Photo?.PaymentMethod }.Select(Csv)));
            var ce = zip.CreateEntry("Fuel bills register.csv");
            await using (var w = new StreamWriter(ce.Open(), new UTF8Encoding(true))) await w.WriteAsync(csv.ToString());

            var people = rows.GroupBy(r => new { r.EmployeeNo, r.Employee }).OrderBy(g => g.Key.Employee).ToList();
            var html = new StringBuilder();
            html.Append($@"<!DOCTYPE html><html><head><meta charset=""utf-8""><title>Fuel bills audit report</title><style>
body{{font-family:Segoe UI,Arial,sans-serif;color:#0d1733;margin:28px;font-size:12.5px}}h1{{margin:0;font-size:22px}}h2{{font-size:15px;margin:26px 0 8px;border-bottom:2px solid #c4a47a;padding-bottom:4px}}
.muted{{color:#5b6787}}table{{border-collapse:collapse;width:100%}}th,td{{border:1px solid #dfe5f0;padding:5px 7px;text-align:left;vertical-align:top}}th{{background:#f3f5fa;font-size:11px;text-transform:uppercase;letter-spacing:.04em}}
.n{{text-align:right;white-space:nowrap}}.ok{{color:#047857;font-weight:600}}.chk{{color:#b45309;font-weight:600}}.rej{{color:#dc2626;font-weight:600}}.tiles{{display:flex;gap:12px;margin:14px 0}}
.tile{{border:1px solid #dfe5f0;border-radius:10px;padding:10px 14px;min-width:120px}}.tile b{{display:block;font-size:18px}}img{{max-width:90px;max-height:90px;border-radius:4px}}@media print{{a{{color:inherit;text-decoration:none}}}}
</style></head><body>
<div style=""display:flex;justify-content:space-between;align-items:flex-end""><div><div class=""muted"">Tarahum Charity Foundation · FuelTrack</div><h1>Fuel bills audit report</h1>
<div class=""muted"">Period: {f.AddHours(4):d MMM yyyy} – {t.AddHours(4).AddMinutes(-1):d MMM yyyy} · Generated {DateTime.UtcNow.AddHours(4):d MMM yyyy HH:mm} by {H(User.Identity?.Name)}</div></div></div>
<div class=""tiles""><div class=""tile"">Bills<b>{rows.Count}</b></div><div class=""tile"">Litres<b>{rows.Sum(r => r.Litres):0.0}</b></div><div class=""tile"">Total AED<b>{rows.Where(r => r.Status != ReceiptStatus.Rejected).Sum(r => r.TotalAed):N2}</b></div>
<div class=""tile"">OK<b class=""ok"">{rows.Count(r => r.Result == "OK")}</b></div><div class=""tile"">To check<b class=""chk"">{rows.Count(r => r.Result == "Check")}</b></div><div class=""tile"">Rejected<b class=""rej"">{rows.Count(r => r.Result == "Rejected")}</b></div></div>
<h2>Summary per employee</h2><table><tr><th>Employee</th><th>ID</th><th class=""n"">Bills</th><th class=""n"">Litres</th><th class=""n"">Total AED</th><th class=""n"">Paid above official price AED</th><th class=""n"">To check</th></tr>");
            foreach (var g in people)
                html.Append($"<tr><td>{H(g.Key.Employee)}</td><td>{H(g.Key.EmployeeNo)}</td><td class=n>{g.Count()}</td><td class=n>{g.Sum(r => r.Litres):0.0}</td><td class=n>{g.Where(r => r.Status != ReceiptStatus.Rejected).Sum(r => r.TotalAed):N2}</td><td class=n>{g.Sum(r => Math.Max(0, r.PriceDiffAed ?? 0)):N2}</td><td class=n>{g.Count(r => r.Result != "OK")}</td></tr>");
            html.Append("</table><h2>All bills</h2><table><tr><th>Date</th><th>Employee</th><th>Station / receipt</th><th>Fuel</th><th class=n>Litres</th><th class=n>AED/L<br>(official)</th><th class=n>Total AED</th><th>Photo (OCR)</th><th>Rule checks</th><th>Result</th><th>Photo</th></tr>");
            foreach (var r in rows)
            {
                var cls = r.Result == "OK" ? "ok" : r.Result == "Rejected" ? "rej" : "chk";
                var img = photoNames.TryGetValue(r.Id, out var pn) ? $"<a href=\"{pn}\"><img src=\"{pn}\"></a>" : "<span class=muted>none</span>";
                html.Append($"<tr><td>{L(r.ReceiptUtc)}</td><td>{H(r.Employee)}<div class=muted>{H(r.EmployeeNo)}{(r.Card is null ? "" : " · card ••" + H(r.Card))}</div></td><td>{H(r.Station)}<div class=muted>{H(r.ReceiptNumber)}</div></td><td>{H(r.FuelGrade)}</td>" +
                    $"<td class=n>{r.Litres:0.00}</td><td class=n>{r.PricePerLitre:0.00}<div class=muted>{(r.OfficialPrice is null ? "—" : r.OfficialPrice.Value.ToString("0.00"))}</div></td><td class=n><b>{r.TotalAed:N2}</b></td>" +
                    $"<td>{H(r.OcrCheck)}{(r.OcrTotalAed is null ? "" : $"<div class=muted>read {r.OcrLitres:0.00} L · {r.OcrTotalAed:0.00} AED</div>")}</td><td>{H(r.Checks)}</td><td class={cls}>{H(r.Result)}</td><td>{img}</td></tr>");
            }
            html.Append("</table><p class=muted style=\"margin-top:18px\">Checks: litres within the car's tank size, price per litre vs the official UAE price for that month, litres × price = total, duplicate receipt number or photo, fuel grade vs the car, fuel bought without work trips around it. \"Photo (OCR)\" compares the numbers read from the receipt photo with what was submitted. © " + DateTime.UtcNow.Year + " Faraz Moula. All rights reserved.</p></body></html>");
            var he = zip.CreateEntry("Audit report (open in browser, print to PDF).html");
            await using (var w = new StreamWriter(he.Open(), new UTF8Encoding(false))) await w.WriteAsync(html.ToString());
        }
        var fileName = $"FuelTrack bills {f.AddHours(4):yyyy-MM-dd} to {t.AddHours(4).AddMinutes(-1):yyyy-MM-dd}.zip";
        audit.Log(User.UserId(), "BillsPackDownloaded", "FuelReceipt", null, fileName);
        await db.SaveChangesAsync(ct);
        return File(ms.ToArray(), "application/zip", fileName);
    }

    /// <summary>
    /// "My team" for managers (and everyone for procurement/admin): card balance and usage, last trip and where it ended,
    /// live position while driving, and open findings. Direct reports are marked.
    /// </summary>
    [HttpGet("team")]
    public async Task<IActionResult> Team([FromServices] AppDbContext db, [FromServices] CardStatusService cards,
        [FromServices] LivePositions live, CancellationToken ct)
    {
        var me = User.UserId();
        var ids = access.VisibleEmployeeIds(User);
        var people = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.Id != me && e.IsActive)
            .Select(e => new { e.Id, e.EmployeeNo, e.FullName, e.JobTitle, e.Department, e.IsDriver, Direct = e.ManagerId == me })
            .ToListAsync(ct);
        var cardList = await cards.ForAsync(ids, ct);
        var since = DateTime.UtcNow.AddDays(-62);
        var trips = await db.Trips.AsNoTracking().Where(t => ids.Contains(t.EmployeeId) && t.StartUtc >= since && t.EndUtc != null)
            .Select(t => new { t.Id, t.EmployeeId, t.StartUtc, t.EndUtc, t.StartPlace, t.EndPlace, t.EndLat, t.EndLng, t.StartLat, t.StartLng, t.FinalDistanceKm, t.EstimatedCostAed })
            .ToListAsync(ct);
        var open = await db.Flags.AsNoTracking().Where(f => ids.Contains(f.EmployeeId) && f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info)
            .GroupBy(f => f.EmployeeId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var monthStart = new DateTime(DateTime.UtcNow.AddHours(4).Year, DateTime.UtcNow.AddHours(4).Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
        var result = people.Select(p =>
        {
            var mine = trips.Where(t => t.EmployeeId == p.Id).OrderByDescending(t => t.StartUtc).ToList();
            var last = mine.FirstOrDefault();
            var lp = live.Get(p.Id);
            return new
            {
                p.Id, p.EmployeeNo, p.FullName, p.JobTitle, p.Department, p.IsDriver, p.Direct,
                Cards = cardList.Where(c => c.EmployeeId == p.Id).ToList(),
                MonthTrips = mine.Count(t => t.StartUtc >= monthStart),
                MonthKm = Math.Round(mine.Where(t => t.StartUtc >= monthStart).Sum(t => t.FinalDistanceKm ?? 0), 1),
                MonthCostAed = mine.Where(t => t.StartUtc >= monthStart).Sum(t => t.EstimatedCostAed ?? 0),
                OpenFindings = open.TryGetValue(p.Id, out var n) ? n : 0,
                LastTrip = last == null ? null : new { last.Id, last.StartUtc, last.EndUtc, last.StartPlace, last.EndPlace, last.FinalDistanceKm,
                    Lat = last.EndLat ?? last.StartLat, Lng = last.EndLng ?? last.StartLng },
                Live = lp == null ? null : new { lp.Lat, lp.Lng, lp.SpeedKmh, lp.Utc, lp.TripId },
            };
        })
        .OrderByDescending(x => x.Live != null).ThenByDescending(x => x.Direct).ThenByDescending(x => x.Cards.Count > 0 || x.MonthTrips > 0).ThenBy(x => x.FullName)
        .ToList();
        return Ok(result);
    }

    /// <summary>All drivers for the month, most findings first.</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] string? month, CancellationToken ct)
    {
        var (from, to, label) = MonthRange(month);
        var rows = await reports.OverviewAsync(access.VisibleEmployeeIds(User), from, to, ct);
        return Ok(new
        {
            period = label,
            totals = new
            {
                drivers = rows.Count,
                trips = rows.Sum(r => r.Trips),
                km = Math.Round(rows.Sum(r => r.Km), 1),
                expectedCostAed = rows.Sum(r => r.ExpectedCostAed),
                receiptsAed = rows.Sum(r => r.ReceiptsAed),
                topUpsAed = rows.Sum(r => r.TopUpsAed),
                needsAttention = rows.Count(r => r.Status == "Needs attention"),
                reviewRecommended = rows.Count(r => r.Status == "Review recommended")
            },
            rows
        });
    }

    /// <summary>CSV exports (open in Excel). type = trips | receipts</summary>
    [HttpGet("export/{type}")]
    public async Task<IActionResult> Export(string type, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var f = from ?? DateTime.UtcNow.AddDays(-30);
        var t = to ?? DateTime.UtcNow.AddDays(1);
        var visible = access.VisibleEmployeeIds(User);
        var csv = type switch
        {
            "trips" => await reports.TripsCsvAsync(visible, f, t, ct),
            "receipts" => await reports.ReceiptsCsvAsync(visible, f, t, ct),
            _ => null
        };
        if (csv is null) return NotFound();
        // UTF-8 with BOM so Excel shows Arabic names correctly
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return File(bytes, "text/csv", $"fueltrack-{type}-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
    }

    public static (DateTime fromUtc, DateTime toUtc, string label) MonthRange(string? month)
    {
        var local = DateTime.UtcNow.AddHours(4);
        var start = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month + "-01", "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var m))
            start = new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        // UAE midnight = 20:00 UTC the day before
        return (start.AddHours(-4), start.AddMonths(1).AddHours(-4), start.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
    }
}

[ApiController]
[Authorize]
[Route("api/notifications")]
public class NotificationsController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var items = await (await MineAsync(ct)).AsNoTracking()
            .OrderByDescending(n => n.CreatedUtc).Take(100)
            .Select(n => new NotificationDto(n.Id, n.Title, n.Body, n.Link, n.IsRead, n.CreatedUtc)).ToListAsync(ct);
        return Ok(items);
    }

    /// <summary>v0.15.6: the notifications this person sees (less those they cleared).</summary>
    private async Task<IQueryable<Notification>> MineAsync(CancellationToken ct)
    {
        var me = User.UserId();
        var role = User.EffectiveRole();
        var key = $"Notif.ClearedBefore.{me}";
        var cleared = await db.AppSettings.AsNoTracking().Where(x => x.Key == key).Select(x => x.Value).FirstOrDefaultAsync(ct);
        var before = DateTime.TryParse(cleared, null, System.Globalization.DateTimeStyles.RoundtripKind, out var c) ? c : DateTime.MinValue;
        return db.Notifications.Where(n => n.CreatedUtc > before).Where(n => n.RecipientId == me || (n.RecipientId == null && n.TargetRole == role) ||
                        (n.RecipientId == null && role == UserRole.Developer && n.TargetRole == UserRole.Admin) ||
                        (n.RecipientId == null && (role == UserRole.Admin || role == UserRole.Developer) && (n.TargetRole == UserRole.Finance || n.TargetRole == UserRole.Procurement || n.TargetRole == UserRole.ProcurementManager)));
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        foreach (var n in await (await MineAsync(ct)).Where(n => !n.IsRead).ToListAsync(ct)) { n.IsRead = true; n.ReadUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Clears the list for this person only (others who get the same notices still see theirs).</summary>
    [HttpPost("clear")]
    public async Task<IActionResult> Clear(CancellationToken ct)
    {
        var key = $"Notif.ClearedBefore.{User.UserId()}";
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        var now = DateTime.UtcNow.ToString("o");
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = now }); else row.Value = now;
        foreach (var n in await db.Notifications.Where(n => n.RecipientId == User.UserId() && !n.IsRead).ToListAsync(ct)) n.IsRead = true;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return NotFound();
        if (!n.IsRead) n.ReadUtc = DateTime.UtcNow;   // v0.16
        n.IsRead = true;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize(Policy = Policies.FinanceOrAdmin)]
[Route("api/admin")]
public class AdminController(AppDbContext db, IPasswordHasher<Employee> hasher, SettingsService settings, PriceService prices,
    AuditService audit, FuelPriceUpdater priceUpdater, DemoDataService demo, ConsumptionService consumption, TripProcessor tripProcessor) : ControllerBase
{
    // ----- Employees (all 50+ staff; IsDriver marks those using the app) -----
    [HttpGet("employees")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Employees(CancellationToken ct) => Ok(await db.Employees.AsNoTracking()
        .OrderBy(e => e.FullName)
        .Select(e => new
        {
            e.Id, e.EmployeeNo, e.FullName, e.Email, e.Phone, e.Department, e.JobTitle, e.Role, e.IsSuperUser, e.ManagerId, e.IsDriver, e.IsActive, e.NoCarForWork, FleetRole = e.FleetRole.ToString(), e.IsVehicleInspector, licenceExpiry = e.LicenceExpiry == null ? null : e.LicenceExpiry.Value.ToString("yyyy-MM-dd"),
            Signed = db.AgreementSignatures.Any(s => s.EmployeeId == e.Id),
            LockedUntilUtc = e.LockedUntilUtc > DateTime.UtcNow ? e.LockedUntilUtc : null, e.LocationConsentUtc,
            Vehicles = e.Vehicles.Count(v => v.IsActive),
            LastSyncUtc = db.DeviceSyncs.Where(d => d.EmployeeId == e.Id).Max(d => (DateTime?)d.LastSyncUtc)
        }).ToListAsync(ct));

    [HttpPost("employees")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CreateEmployee(EmployeeUpsert req, CancellationToken ct)
    {
        if ((req.Role == UserRole.Developer || req.IsSuperUser == true) && !User.IsInRole(nameof(UserRole.Developer)))
            return StatusCode(403, new { message = "Only a developer (super user) can give developer access." });
        if (await db.Employees.AnyAsync(e => e.EmployeeNo == req.EmployeeNo.Trim(), ct))
            return Conflict(new { message = "Employee number already exists." });
        // v0.20.2: the first password is TCF@ + first name unless one is typed; it must be changed at the first sign-in
        var first = string.IsNullOrWhiteSpace(req.NewPassword) ? FirstPassword(req.FullName) : req.NewPassword;
        if (first.Length < 8) return BadRequest(new { message = "A first password needs at least 8 characters. Leave it empty to use TCF@ + first name." });
        var e = new Employee();
        Apply(e, req);
        e.PasswordHash = hasher.HashPassword(e, first);
        e.MustChangePassword = true;
        db.Employees.Add(e);
        audit.Log(User.UserId(), "EmployeeCreated", nameof(Employee), e.Id, e.EmployeeNo);
        await db.SaveChangesAsync(ct);
        return Ok(new { e.Id, firstPassword = first });
    }

    [HttpPut("employees/{id:guid}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> UpdateEmployee(Guid id, EmployeeUpsert req, CancellationToken ct)
    {
        var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        var dev = User.IsInRole(nameof(UserRole.Developer));
        if ((req.Role == UserRole.Developer || e.Role == UserRole.Developer || e.IsSuperUser || (req.IsSuperUser ?? false) != e.IsSuperUser && req.IsSuperUser is not null) && !dev)
            return StatusCode(403, new { message = "Only a developer (super user) can change a developer account or give developer access." });
        if (req.ManagerId == id) return BadRequest(new { message = "An employee cannot be their own manager." });
        Apply(e, req);
        if (string.Equals(e.EmployeeNo, "admin", StringComparison.OrdinalIgnoreCase))
        { e.Role = UserRole.Developer; e.IsSuperUser = true; e.IsActive = true; }   // the built-in admin always keeps full access
        if (e.LockedUntilUtc != null || e.FailedLogins > 0)
        {
            e.LockedUntilUtc = null; e.FailedLogins = 0;   // saving the employee unlocks the account
            audit.Log(User.UserId(), "AccountUnlocked", nameof(Employee), id);
        }
        if (!string.IsNullOrWhiteSpace(req.NewPassword))
        {
            e.PasswordHash = hasher.HashPassword(e, req.NewPassword);
            e.MustChangePassword = true;
        }
        audit.Log(User.UserId(), "EmployeeUpdated", nameof(Employee), id);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>
    /// Imports the HR employee list: adds new staff (a random first password each, shown once to the admin, must be changed at first login),
    /// updates existing ones by employee number, links each person to their direct manager (by name) and sets
    /// approval roles: managers of anyone become Manager; the named procurement manager / procurement specialist get those roles.
    /// </summary>
    /// <summary>A random first password, easy to read out and type (no 0/O or 1/l/I), e.g. "Tr-K7MX-4829". v0.13.2: replaces the
    /// old "Tarahum@" + first name rule, which anyone could guess once the code is public.</summary>
    public static string FirstPassword() => FirstPassword(null);
    /// <summary>v0.20.2 (Faraz Moula's rule, 1 Jan 2027): every first or reset password is "TCF@" + the first name (e.g. TCF@Faraz).
    /// It works only until the first sign-in, when the person must choose their own password.</summary>
    public static string FirstPassword(string? fullName)
    {
        var first = (fullName ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        first = new string(first.Where(char.IsLetter).ToArray());
        if (first.Length == 0) first = "Staff";
        return "TCF@" + char.ToUpperInvariant(first[0]) + first[1..].ToLowerInvariant();
    }

    /// <summary>Staff who have not yet changed a first password made with the old rule ("Tarahum@" + first name).</summary>
    private async Task<List<Employee>> OldFirstPasswordsAsync(CancellationToken ct)
    {
        var list = new List<Employee>();
        foreach (var e in await db.Employees.Where(e => e.MustChangePassword && e.IsActive && e.EmployeeNo != "admin").ToListAsync(ct))
        {
            var first = e.FullName.Trim().Split(' ')[0];
            if (first.Length == 0) continue;
            first = char.ToUpperInvariant(first[0]) + first[1..].ToLowerInvariant();
            if (!string.IsNullOrEmpty(e.PasswordHash) && hasher.VerifyHashedPassword(e, e.PasswordHash, "Tarahum@" + first) != PasswordVerificationResult.Failed)
                list.Add(e);
        }
        return list;
    }

    [HttpGet("employees/old-first-passwords")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CountOldFirstPasswords(CancellationToken ct) => Ok(new { count = (await OldFirstPasswordsAsync(ct)).Count });

    /// <summary>Gives every person still on an old guessable first password a new random one; the list is returned once (not stored).</summary>
    [HttpPost("employees/old-first-passwords/replace")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> ReplaceOldFirstPasswords(CancellationToken ct)
    {
        var list = await OldFirstPasswordsAsync(ct);
        var result = new List<object>();
        foreach (var e in list)
        {
            var pw = FirstPassword(e.FullName);
            e.PasswordHash = hasher.HashPassword(e, pw);
            e.MustChangePassword = true;
            e.UpdatedUtc = DateTime.UtcNow;
            result.Add(new { no = e.EmployeeNo, name = e.FullName, firstPassword = pw });
        }
        audit.Log(User.UserId(), "FirstPasswordsReplaced", nameof(Employee), null, $"{result.Count} staff given new random first passwords");
        await db.SaveChangesAsync(ct);
        return Ok(new { count = result.Count, newPasswords = result });
    }

    [HttpPost("employees/import")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> ImportEmployees(EmployeeImport req, CancellationToken ct)
    {
        static string Norm(string? s) => System.Text.RegularExpressions.Regex.Replace((s ?? "").Trim().ToUpperInvariant(), @"\s+", " ");
        var rows = req.Rows.Where(r => !string.IsNullOrWhiteSpace(r.EmployeeNo) && !string.IsNullOrWhiteSpace(r.FullName))
                           .GroupBy(r => r.EmployeeNo.Trim().ToUpperInvariant()).Select(g => g.Last()).ToList();
        if (rows.Count == 0) return BadRequest(new { message = "No employees found in the file (needed columns: Employee ID and Employee Name)." });

        var nos = rows.Select(r => r.EmployeeNo.Trim()).ToList();
        var existing = await db.Employees.Where(e => nos.Contains(e.EmployeeNo)).ToDictionaryAsync(e => e.EmployeeNo.ToUpperInvariant(), ct);
        int created = 0, updated = 0;
        var newPasswords = new List<object>();
        var byNo = new Dictionary<string, Employee>();
        foreach (var r in rows)
        {
            var no = r.EmployeeNo.Trim();
            var name = System.Text.RegularExpressions.Regex.Replace(r.FullName.Trim(), @"\s+", " ");
            if (!existing.TryGetValue(no.ToUpperInvariant(), out var e))
            {
                var pw = FirstPassword(name);
                e = new Employee { EmployeeNo = no, FullName = name, Role = UserRole.Employee, IsActive = true, IsDriver = false, MustChangePassword = true };
                e.PasswordHash = hasher.HashPassword(e, pw);
                db.Employees.Add(e);
                created++;
                newPasswords.Add(new { no, name, firstPassword = pw });
            }
            else updated++;
            e.FullName = name;
            if (!string.IsNullOrWhiteSpace(r.Department)) e.Department = r.Department.Trim();
            if (!string.IsNullOrWhiteSpace(r.JobTitle)) e.JobTitle = r.JobTitle.Trim();
            if (!string.IsNullOrWhiteSpace(r.Email)) e.Email = r.Email.Trim();
            e.IsActive = true;
            e.UpdatedUtc = DateTime.UtcNow;
            byNo[no.ToUpperInvariant()] = e;
        }

        // Direct managers (matched by name, inside the file first, then among existing staff)
        var byName = byNo.Values.GroupBy(e => Norm(e.FullName)).ToDictionary(g => g.Key, g => g.First());
        var others = await db.Employees.Where(e => !nos.Contains(e.EmployeeNo)).ToListAsync(ct);
        foreach (var o in others) byName.TryAdd(Norm(o.FullName), o);
        var notFound = new List<string>();
        var managers = new HashSet<Employee>();
        foreach (var r in rows)
        {
            var e = byNo[r.EmployeeNo.Trim().ToUpperInvariant()];
            var mn = Norm(r.ManagerName);
            if (mn.Length == 0) { e.ManagerId = null; continue; }
            if (!byName.TryGetValue(mn, out var m)) { notFound.Add($"{e.EmployeeNo}: manager '{r.ManagerName?.Trim()}' not found"); continue; }
            if (m == e) { e.ManagerId = null; continue; }   // top of the organisation (manages themselves)
            e.ManagerId = m.Id; e.Manager = m;
            managers.Add(m);
        }

        // Approval roles
        static bool Special(UserRole r) => r is UserRole.Admin or UserRole.Developer or UserRole.Finance or UserRole.Procurement or UserRole.ProcurementManager;
        foreach (var m in managers) if (!Special(m.Role) && !m.IsSuperUser) m.Role = UserRole.Manager;
        if (!string.IsNullOrWhiteSpace(req.ProcurementManagerNo) && byNo.TryGetValue(req.ProcurementManagerNo.Trim().ToUpperInvariant(), out var pm) && pm.Role != UserRole.Developer)
            pm.Role = UserRole.ProcurementManager;
        if (!string.IsNullOrWhiteSpace(req.ProcurementNo) && byNo.TryGetValue(req.ProcurementNo.Trim().ToUpperInvariant(), out var pr) && pr.Role != UserRole.Developer)
            pr.Role = UserRole.Procurement;

        audit.Log(User.UserId(), "EmployeesImported", nameof(Employee), null, $"{created} new, {updated} updated");
        await db.SaveChangesAsync(ct);
        return Ok(new { created, updated, managers = managers.Count, notFound, newPasswords });
    }

    private static void Apply(Employee e, EmployeeUpsert r)
    {
        e.EmployeeNo = r.EmployeeNo.Trim(); e.FullName = r.FullName.Trim(); e.Email = r.Email; e.Phone = r.Phone;
        e.Department = r.Department; e.Role = r.Role; e.ManagerId = r.ManagerId; e.IsDriver = r.IsDriver; e.IsActive = r.IsActive;
        if (r.JobTitle is not null) e.JobTitle = string.IsNullOrWhiteSpace(r.JobTitle) ? null : r.JobTitle.Trim();
        if (r.IsSuperUser is bool su) e.IsSuperUser = su;
        if (r.NoCarForWork is bool nc) e.NoCarForWork = nc;
        if (r.FleetRole is FleetRole fr) e.FleetRole = fr;
        if (r.IsVehicleInspector is bool vi) e.IsVehicleInspector = vi;   // v0.16.1
        if (r.LicenceExpiry is not null) e.LicenceExpiry = DateOnly.TryParse(r.LicenceExpiry, out var le) ? le : null;   // v0.17.3
        e.UpdatedUtc = DateTime.UtcNow;
    }

    // ----- Vehicles -----
    [HttpGet("vehicles")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Vehicles(CancellationToken ct) => Ok(await db.Vehicles.AsNoTracking()
        .OrderBy(v => v.PlateNumber)
        .Select(v => new
        {
            v.Id, v.EmployeeId, Owner = v.Employee!.FullName, v.PlateNumber, v.Make, v.Model, v.Year, v.FuelGrade, v.TankCapacityLitres,
            v.RatedLPer100Km, v.CityFactor, v.LearnedLPer100Km, v.LastOdometerKm, v.OdometerDisplayType, v.OdometerDigitCount,
            HasOdometerProfile = v.OdoRegionW > 0, v.IsActive, v.TrackerImei,   // v0.17.49
            // v0.12: the figure every calculation uses, where it comes from, and the bills' check
            FigureLPer100Km = Math.Round(v.RatedLPer100Km * v.CityFactor, 2), v.StartingFigureSource, v.FigureSourceNote, v.MeasuredLPer100Km, v.MeasuredKm,
            // v0.15: car type, the owner on the registration card, who has a Tarahum car now
            ownership = v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool" ? v.Ownership : "Personal", v.RegisteredOwner,
            holder = db.VehicleCustodies.Where(c => c.VehicleId == v.Id && c.ReturnedUtc == null).OrderByDescending(c => c.TakenUtc)
                .Select(c => db.Employees.Where(e => e.Id == c.EmployeeId).Select(e => e.FullName).FirstOrDefault()).FirstOrDefault()
        }).ToListAsync(ct));

    /// <summary>Add a car for an employee (the employee can also add their own car from the app).</summary>
    [HttpPost("vehicles")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CreateVehicle(AdminVehicleUpsert req, CancellationToken ct)
    {
        if (req.EmployeeId is Guid reqEmp && !await db.Employees.AnyAsync(e => e.Id == reqEmp, ct)) return BadRequest(new { message = "Choose an employee." });   // v0.17.55: may be empty
        if (string.IsNullOrWhiteSpace(req.PlateNumber)) return BadRequest(new { message = "Plate number is required." });
        if (await Services.Plates.FindAsync(db, req.PlateNumber, null, ct) is { } dupP) return Conflict(new { message = Services.Plates.Message(dupP), existingId = dupP.Id });
        var v = new Vehicle();
        if (ApplyVehicle(v, req) is string err) return BadRequest(new { message = err });
        await consumption.RefreshAsync(v, ct);
        db.Vehicles.Add(v);
        audit.Log(User.UserId(), "VehicleAdded", nameof(Vehicle), v.Id, v.PlateNumber);
        await db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    [HttpPut("vehicles/{id:guid}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> UpdateVehicle(Guid id, AdminVehicleUpsert req, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (req.EmployeeId is Guid reqEmp && !await db.Employees.AnyAsync(e => e.Id == reqEmp, ct)) return BadRequest(new { message = "Choose an employee." });   // v0.17.55: may be empty
        if (await Services.Plates.FindAsync(db, req.PlateNumber, id, ct) is { } dupP) return Conflict(new { message = Services.Plates.Message(dupP), existingId = dupP.Id });
        var before = FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(v);
        if (ApplyVehicle(v, req) is string err) return BadRequest(new { message = err });
        await consumption.RefreshAsync(v, ct);
        audit.Log(User.UserId(), "VehicleUpdated", nameof(Vehicle), id);
        // v0.12 (point 35): a changed figure re-calculates the car's trips from the date given, and the change is logged
        var after = FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(v);
        var redone = 0;
        if (Math.Abs(after - before) > 0.005)
        {
            var fromLocal = DateOnly.TryParseExact(req.FigureFrom ?? "", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var fd)
                ? fd : new DateOnly(DateTime.UtcNow.AddHours(4).Year, DateTime.UtcNow.AddHours(4).Month, 1);
            var fromUtc = fromLocal.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
            audit.Log(User.UserId(), "FuelFigureChanged", nameof(Vehicle), id,
                $"{v.PlateNumber}: {before:0.00} → {after:0.00} L/100 km from {fromLocal:yyyy-MM-dd}. Source: {v.FigureSourceNote}");
            await db.SaveChangesAsync(ct);
            var ids = await db.Trips.Where(t => t.VehicleId == id && t.StartUtc >= fromUtc && t.EndUtc != null &&
                (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)).OrderBy(t => t.StartUtc).Select(t => t.Id).ToListAsync(ct);
            foreach (var tid in ids) { await tripProcessor.ProcessAsync(await db.Trips.FirstAsync(t => t.Id == tid, ct), ct); redone++; }
        }
        await db.SaveChangesAsync(ct);
        return Ok(new { recalculatedTrips = redone });
    }

    /// <summary>Returns an error message, or null. v0.12 (point 32): the maker's figure can be set by hand only with its source;
    /// the UAE driving factor is the same for every car (Settings), so a per-car factor is no longer taken.</summary>
    private string? ApplyVehicle(Vehicle v, AdminVehicleUpsert r)
    {
        r = r with { Make = r.Make ?? "", Model = r.Model ?? "", PlateNumber = r.PlateNumber ?? "" };
        var super = User.IsSuper();   // v0.17.55: a super user is never stopped (the change is still logged)
        var figureChanged = Math.Abs(v.RatedLPer100Km - r.RatedLPer100Km) > 0.05;
        var newModel = v.Make != r.Make.Trim() || v.Model != r.Model.Trim();   // a new model takes its figure from the car list
        if (figureChanged && !newModel && !super && v.PlateNumber.Length > 0 && string.IsNullOrWhiteSpace(r.FigureSource))
            return "Say where the maker's figure comes from (for example the maker's specification sheet), so the figure can't be questioned.";
        v.EmployeeId = r.EmployeeId;
        if (r.Ownership is "Personal" or "TarahumAssigned" or "TarahumPool") v.Ownership = r.Ownership;   // v0.15
        v.PlateNumber = r.PlateNumber.Trim().ToUpperInvariant();
        var modelChanged = v.Make != r.Make.Trim() || v.Model != r.Model.Trim();
        v.Make = r.Make.Trim(); v.Model = r.Model.Trim(); v.Year = r.Year; v.FuelGrade = r.FuelGrade;
        v.TankCapacityLitres = Math.Clamp(r.TankCapacityLitres, 20, 200);
        if (figureChanged && (!string.IsNullOrWhiteSpace(r.FigureSource) || super))
        {
            v.RatedLPer100Km = Math.Clamp(r.RatedLPer100Km, 3, 30);
            v.StartingFigureSource = "manual";
            v.FigureSourceNote = $"Maker's figure set by the office: {(string.IsNullOrWhiteSpace(r.FigureSource) ? "super user" : r.FigureSource.Trim())}";
        }
        else if (modelChanged && v.StartingFigureSource != "manual") v.StartingFigureSource = null;
        if (r.OdometerDigitCount is int d) v.OdometerDigitCount = Math.Clamp(d, 4, 7);
        v.IsActive = r.IsActive;
        v.UpdatedUtc = DateTime.UtcNow;
        return null;
    }

    // ----- Fuel cards -----
    [HttpGet("cards")]
    public async Task<IActionResult> Cards(CancellationToken ct) => Ok(await db.FuelCards.AsNoTracking()
        .Select(c => new
        {
            c.Id, c.Provider, c.CardLast4, c.Label, c.AssignedEmployeeId, AssignedTo = c.AssignedEmployee == null ? null : c.AssignedEmployee.FullName,
            c.StandardTopUpAed, c.IsActive,
            TopUpsAed = db.CardTopUps.Where(t => t.FuelCardId == c.Id).Sum(t => (decimal?)t.AmountAed) ?? 0,
            SpentAed = db.FuelReceipts.Where(r => r.FuelCardId == c.Id && r.Status != ReceiptStatus.Rejected && !r.IsPersonal).Sum(r => (decimal?)r.TotalAed) ?? 0,
            LastTopUpUtc = db.CardTopUps.Where(t => t.FuelCardId == c.Id).Max(t => (DateTime?)t.TopUpUtc)
        }).ToListAsync(ct));

    [HttpPost("cards")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CreateCard(CardUpsert req, CancellationToken ct)
    {
        if (req.CardLast4.Length != 4 || !req.CardLast4.All(char.IsDigit))
            return BadRequest(new { message = "Enter only the last 4 digits of the card." });
        var c = new FuelCard();
        ApplyCard(c, req);
        db.FuelCards.Add(c);
        audit.Log(User.UserId(), "CardCreated", nameof(FuelCard), c.Id, $"••{c.CardLast4}");
        await db.SaveChangesAsync(ct);
        return Ok(new { c.Id });
    }

    [HttpPut("cards/{id:guid}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> UpdateCard(Guid id, CardUpsert req, CancellationToken ct)
    {
        var c = await db.FuelCards.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var previous = c.AssignedEmployeeId;
        ApplyCard(c, req);
        audit.Log(User.UserId(), "CardUpdated", nameof(FuelCard), id,
            previous != c.AssignedEmployeeId ? $"Reassigned {previous} → {c.AssignedEmployeeId}" : null);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Record a top-up made outside the request flow (e.g. the first 500 AED load).</summary>
    [HttpPost("cards/{id:guid}/topups")]
    public async Task<IActionResult> ManualTopUp(Guid id, ManualTopUp req, CancellationToken ct)
    {
        var c = await db.FuelCards.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.AssignedEmployeeId is null) return BadRequest(new { message = "Assign the card to an employee first." });
        if (req.AmountAed <= 0) return BadRequest(new { message = "Amount must be more than 0." });
        db.CardTopUps.Add(new CardTopUp
        {
            FuelCardId = id, EmployeeId = c.AssignedEmployeeId.Value, AmountAed = req.AmountAed,
            TopUpUtc = req.TopUpUtc ?? DateTime.UtcNow, RecordedById = User.UserId(), Notes = req.Notes
        });
        audit.Log(User.UserId(), "ManualTopUp", nameof(FuelCard), id, $"{req.AmountAed} AED");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void ApplyCard(FuelCard c, CardUpsert r)
    {
        c.CardLast4 = r.CardLast4; c.Label = r.Label; c.AssignedEmployeeId = r.AssignedEmployeeId;
        c.StandardTopUpAed = r.StandardTopUpAed > 0 ? r.StandardTopUpAed : 500m; c.IsActive = r.IsActive;
        c.Provider = string.IsNullOrWhiteSpace(r.Provider) ? "ENOC" : r.Provider; c.UpdatedUtc = DateTime.UtcNow;
    }

    // ----- Fuel prices -----
    [HttpGet("prices")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Prices(CancellationToken ct) => Ok(await db.FuelPrices.AsNoTracking()
        .OrderByDescending(p => p.Month).ThenBy(p => p.Grade).Take(200).ToListAsync(ct));

    [HttpPost("prices")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> SetPrice(PriceSet req, CancellationToken ct)
    {
        if (req.PriceAed is < 1m or > 10m) return BadRequest(new { message = "Price looks wrong (expected 1–10 AED/L)." });
        var month = new DateOnly(req.Year, req.Month, 1);
        await prices.SetAsync(month, req.Grade, req.PriceAed, PriceSource.Manual, null);
        audit.Log(User.UserId(), "FuelPriceSet", nameof(FuelPrice), $"{req.Year}-{req.Month:00}", $"{req.Grade}={req.PriceAed}");
        await db.SaveChangesAsync(ct);
        var updated = await FuelPriceUpdater.RecalculateMonthAsync(HttpContext.RequestServices, month, ct);
        return Ok(new { recalculated = updated });
    }

    /// <summary>Run the automatic price search now (this month, and next month from the 27th).</summary>
    [HttpPost("prices/check-now")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CheckPricesNow(CancellationToken ct) => Ok(await priceUpdater.CheckAsync(ct));

    /// <summary>Prices found online that still need a one-click confirmation.</summary>
    [HttpGet("prices/suggestions")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> PriceSuggestions() => Ok(await FuelPriceUpdater.SuggestionsAsync(db));

    [HttpPost("prices/confirm/{month}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> ConfirmPrices(string month, Dictionary<FuelGrade, decimal> prices, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", out var m)) return BadRequest(new { message = "Month must be yyyy-MM." });
        if (prices.Count == 0 || prices.Values.Any(v => v is < 1m or > 10m)) return BadRequest(new { message = "Prices look wrong (expected 1–10 AED/L)." });
        await priceUpdater.ConfirmAsync(HttpContext.RequestServices, m, prices, ct);
        audit.Log(User.UserId(), "FuelPricesConfirmed", nameof(FuelPrice), month, FuelPriceUpdater.Describe(prices));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ----- Daily backup -----
    public record BackupSettingsRequest(string? CopyFolder);

    [HttpGet("backup")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> GetBackup([FromServices] BackupService backup, CancellationToken ct)
    {
        var kv = await db.AppSettings.AsNoTracking().Where(s => s.Key.StartsWith("Backup.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var files = Directory.Exists(backup.DailyFolder)
            ? new DirectoryInfo(backup.DailyFolder).GetFiles("FuelTrack-*.bak").OrderByDescending(f => f.Name).Take(14)
                .Select(f => new { name = f.Name, sizeMb = Math.Round(f.Length / 1024.0 / 1024.0, 1), utc = f.LastWriteTimeUtc }).ToList<object>()
            : new List<object>();
        return Ok(new
        {
            folder = backup.DailyFolder,
            copyFolder = kv.GetValueOrDefault(BackupService.KeyCopyFolder),
            lastUtc = kv.GetValueOrDefault(BackupService.KeyLastUtc),
            lastOkUtc = kv.GetValueOrDefault(BackupService.KeyLastOk),
            lastResult = kv.GetValueOrDefault(BackupService.KeyLastResult),
            files
        });
    }

    [HttpPut("backup")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> SetBackup(BackupSettingsRequest req, CancellationToken ct)
    {
        var folder = (req.CopyFolder?.Trim() ?? "").Trim('"');
        // v0.15.4: a OneDrive / Google Drive web link can't be written to; the folder that app syncs on the server PC is needed
        if (folder.StartsWith("http", StringComparison.OrdinalIgnoreCase) || folder.Contains("1drv.ms") || folder.Contains("onedrive.live") || folder.Contains("sharepoint.com") || folder.Contains("drive.google"))
            return BadRequest(new { message = "That is a web link. The backup needs the OneDrive folder on the server PC itself, for example C:\\Users\\<name>\\OneDrive\\Tarahum Backup. Pick one of the OneDrive folders listed under the box, or open File Explorer on the server PC, right-click the OneDrive folder > Copy as path, and paste it here." });
        if (folder.Length > 0)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var test = Path.Combine(folder, ".fueltrack-write-test");
                await System.IO.File.WriteAllTextAsync(test, "ok", ct);
                System.IO.File.Delete(test);
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = $"The server cannot write to that folder: {ex.Message} Use a folder the server PC can reach (e.g. D:\\Backups or \\\\fileserver\\share\\FuelTrack)." });
            }
        }
        var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == BackupService.KeyCopyFolder, ct);
        if (s is null) db.AppSettings.Add(new AppSetting { Key = BackupService.KeyCopyFolder, Value = folder });
        else s.Value = folder;
        audit.Log(User.UserId(), "BackupFolderSet", "Backup", null, folder);
        await db.SaveChangesAsync(ct);
        if (folder.Length == 0) return NoContent();
        // v0.15.4: a copy goes into the folder straight away, so it can be seen working (before, only at the nightly backup)
        var backup = HttpContext.RequestServices.GetRequiredService<BackupService>();
        var problems = HttpContext.RequestServices.GetRequiredService<ProblemLog>();
        var (ok, msg) = await backup.RunAsync(ct);
        if (ok) { await problems.ResolveAsync("backup-offsite"); await problems.ResolveAsync("backup-old"); }
        return Ok(new { ok, message = ok ? $"Saved. A backup was made now and copied to {folder}." : msg });
    }

    /// <summary>v0.15.4: OneDrive / Google Drive folders found on the server PC, to pick from instead of typing a path.</summary>
    [HttpGet("backup/folders")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public IActionResult BackupFolders()
    {
        var found = new List<string>();
        try
        {
            var usersRoot = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
            if (Directory.Exists(usersRoot))
                foreach (var u in Directory.GetDirectories(usersRoot))
                {
                    try
                    {
                        foreach (var d in Directory.GetDirectories(u))
                        {
                            var n = Path.GetFileName(d);
                            if (n.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) || n.Equals("Google Drive", StringComparison.OrdinalIgnoreCase) || n.Equals("My Drive", StringComparison.OrdinalIgnoreCase))
                                found.Add(Path.Combine(d, "Tarahum Logistics backup"));
                        }
                    }
                    catch { }
                }
            foreach (var drv in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType != DriveType.CDRom))
            {
                try { foreach (var d in Directory.GetDirectories(drv.RootDirectory.FullName, "My Drive")) found.Add(Path.Combine(d, "Tarahum Logistics backup")); }
                catch { }
            }
        }
        catch { }
        return Ok(found.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    [HttpPost("backup/run")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> RunBackup([FromServices] BackupService backup, CancellationToken ct)
    {
        var (ok, message) = await backup.RunAsync(ct);
        return ok ? Ok(new { message }) : BadRequest(new { message });
    }

    // ----- Rules / thresholds -----
    [HttpGet("settings")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<RuleSettings> GetSettings() => await settings.GetAsync();

    [HttpPut("settings")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> SaveSettings(RuleSettings s)
    {
        await settings.SaveAsync(s);
        audit.Log(User.UserId(), "SettingsChanged", "RuleSettings");
        await db.SaveChangesAsync();
        return NoContent();
    }

    // ----- Demo data (to try the dashboard before the mobile app exists) -----
    [HttpGet("demo-data")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> DemoStatus() => Ok(new { exists = await demo.ExistsAsync() });

    [HttpPost("demo-data")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> CreateDemo(CancellationToken ct) => Ok(new { message = await demo.CreateAsync(User.UserId(), ct) });

    [HttpDelete("demo-data")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> RemoveDemo(CancellationToken ct) => Ok(new { message = await demo.RemoveAsync(User.UserId(), ct) });

    // ----- Devices & audit -----
    [HttpGet("devices")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> Devices(CancellationToken ct) => Ok(await db.DeviceSyncs.AsNoTracking()
        .Join(db.Employees, d => d.EmployeeId, e => e.Id, (d, e) => new { e.FullName, e.EmployeeNo, d.DeviceId, d.Platform, d.AppVersion, d.LastSyncUtc })
        .OrderBy(d => d.LastSyncUtc).ToListAsync(ct));

    [HttpGet("audit")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> Audit([FromQuery] int take = 200, CancellationToken ct = default) => Ok(await db.AuditLogs.AsNoTracking()
        .OrderByDescending(a => a.Utc).Take(Math.Clamp(take, 1, 2000)).ToListAsync(ct));
}
