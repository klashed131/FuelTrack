// First sign-in (agreement, car + registration card, tour), fuel reimbursement claims and the vehicle-use allowance.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Ocr;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/onboarding")]
public class OnboardingController(AppDbContext db, AgreementService agreements, AuditService audit) : ControllerBase
{
    public record NoCarRequest(bool NoCar);
    public record TourRequest(string Where);

    private string Lang => (Request.Headers["X-Lang"].ToString() == "ar" || Request.Query["lang"] == "ar") ? "ar" : "en";

    /// <summary>What the user still has to do before using FuelTrack: sign the agreement, register the car, see the tour.</summary>
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var v = await agreements.CurrentAsync(ct);
        var signed = await agreements.SignatureForAsync(me.Id, v.VersionNo, ct);
        var applies = AgreementService.AppliesTo(me);
        var car = await db.Vehicles.AsNoTracking().Where(x => x.EmployeeId == me.Id && x.IsActive).OrderByDescending(x => x.UpdatedUtc)
            .Select(x => new { x.Id, x.PlateNumber, x.Make, x.Model, x.Year, x.FuelGrade, hasRegistrationCard = x.RegistrationCardPath != null })
            .FirstOrDefaultAsync(ct);
        var card = await db.FuelCards.AsNoTracking().Where(c => c.AssignedEmployeeId == me.Id && c.IsActive).Select(c => c.CardLast4).FirstOrDefaultAsync(ct);
        var needsAgreement = applies && signed is null;
        return Ok(new
        {
            needsAgreement,
            needsCar = applies && !me.NoCarForWork && (car is null || !car.hasRegistrationCard),
            noCarForWork = me.NoCarForWork,
            car,
            tourAppDone = me.TourAppDoneUtc != null,
            tourWebDone = me.TourWebDoneUtc != null,
            signature = signed is null ? null : new { signed.Id, signed.ReferenceNo, signed.SignedUtc, signed.VersionNo },
            agreement = !needsAgreement ? null : new
            {
                v.VersionNo,
                title = Lang == "ar" ? AgreementService.FormTitleAr : AgreementService.FormTitleEn,
                body = Lang == "ar" ? v.BodyAr : v.BodyEn,
                statements = AgreementService.Statements(v, Lang, card),
                language = Lang,
                employee = new { me.FullName, me.EmployeeNo, me.JobTitle, me.Department },
                cardLast4 = card,
            }
        });
    }

    [HttpPost("sign")]
    public async Task<IActionResult> Sign(SignRequest req, CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        try
        {
            var ip = Request.Headers["CF-Connecting-IP"].FirstOrDefault() ?? HttpContext.Connection.RemoteIpAddress?.ToString();
            var sig = await agreements.SignAsync(me, req, ip, ct);
            return Ok(new { sig.Id, sig.ReferenceNo, sig.SignedUtc });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("no-car")]
    public async Task<IActionResult> NoCar(NoCarRequest req, CancellationToken ct)
    {
        var me = await db.Employees.FirstAsync(e => e.Id == User.UserId(), ct);
        me.NoCarForWork = req.NoCar;
        audit.Log(me.Id, req.NoCar ? "NoCarForWork" : "UsesCarForWork", nameof(Employee), me.Id);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("tour")]
    public async Task<IActionResult> Tour(TourRequest req, CancellationToken ct)
    {
        var me = await db.Employees.FirstAsync(e => e.Id == User.UserId(), ct);
        if (req.Where == "web") me.TourWebDoneUtc = DateTime.UtcNow; else me.TourAppDoneUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>The signed official form (PDF when the server could make one, otherwise the printable page).</summary>
    [HttpGet("signatures/{id:guid}/form")]
    public async Task<IActionResult> Form(Guid id, [FromQuery] string? format, [FromServices] AccessService access, CancellationToken ct)
    {
        var sig = await db.AgreementSignatures.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (sig is null) return NotFound();
        if (sig.EmployeeId != User.UserId() && !User.IsAdmin() && !await access.CanViewAsync(User, sig.EmployeeId)) return NotFound();
        if (format != "html" && sig.PdfPath is string pdf && System.IO.File.Exists(pdf))
            return PhysicalFile(pdf, "application/pdf", $"{sig.ReferenceNo}.pdf");
        if (!System.IO.File.Exists(sig.FormPath)) return NotFound();
        return PhysicalFile(sig.FormPath, "text/html; charset=utf-8");
    }

    /// <summary>v0.13.27: the signed agreement as a PDF, printed now if it was never printed (or the printer failed before).</summary>
    [HttpGet("signatures/{id:guid}/pdf")]
    public async Task<IActionResult> FormPdf(Guid id, [FromServices] AccessService access, CancellationToken ct)
    {
        var sig = await db.AgreementSignatures.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (sig is null) return NotFound();
        if (sig.EmployeeId != User.UserId() && !User.IsAdmin() && !await access.CanViewAsync(User, sig.EmployeeId)) return NotFound();
        if (sig.PdfPath is not string pdf || !System.IO.File.Exists(pdf))
        {
            if (!System.IO.File.Exists(sig.FormPath)) return NotFound();
            pdf = Path.ChangeExtension(sig.FormPath, ".pdf");
            if (!await FuelTrack.Server.Services.PdfPrinter.PrintAsync(sig.FormPath, pdf, null, ct))
                return StatusCode(503, new { message = "The PDF could not be made on the server. " + (FuelTrack.Server.Services.PdfPrinter.LastError ?? "") });
            sig.PdfPath = pdf; await db.SaveChangesAsync(ct);
        }
        return PhysicalFile(pdf, "application/pdf", $"{sig.ReferenceNo}.pdf");
    }

    // One-time links so the phone app can open a signed form in the phone's browser (no sign-in there)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Guid Id, DateTime Until)> FormLinks = new();

    /// <summary>A link to the signed form valid for 10 minutes, for the employee (or anyone allowed to see it).</summary>
    [HttpPost("signatures/{id:guid}/link")]
    public async Task<IActionResult> FormLink(Guid id, [FromServices] AccessService access, CancellationToken ct)
    {
        var sig = await db.AgreementSignatures.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (sig is null) return NotFound();
        if (sig.EmployeeId != User.UserId() && !User.IsAdmin() && !await access.CanViewAsync(User, sig.EmployeeId)) return NotFound();
        foreach (var old in FormLinks.Where(k => k.Value.Until < DateTime.UtcNow).Select(k => k.Key).ToList()) FormLinks.TryRemove(old, out _);
        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        FormLinks[token] = (id, DateTime.UtcNow.AddMinutes(10));
        return Ok(new { path = $"/api/onboarding/form/{token}" });
    }

    [AllowAnonymous]
    [HttpGet("form/{token}")]
    public async Task<IActionResult> FormByLink(string token, CancellationToken ct)
    {
        if (!FormLinks.TryGetValue(token, out var l) || l.Until < DateTime.UtcNow) return Content("This link has expired. Open the agreement again from the FuelTrack app.", "text/plain; charset=utf-8");
        var sig = await db.AgreementSignatures.AsNoTracking().FirstOrDefaultAsync(x => x.Id == l.Id, ct);
        if (sig is null) return NotFound();
        if (sig.PdfPath is string pdf && System.IO.File.Exists(pdf)) return PhysicalFile(pdf, "application/pdf");   // shown in the browser, not downloaded
        if (!System.IO.File.Exists(sig.FormPath)) return NotFound();
        return PhysicalFile(sig.FormPath, "text/html; charset=utf-8");
    }

    [HttpGet("signatures/mine")]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        Ok(await db.AgreementSignatures.AsNoTracking().Where(x => x.EmployeeId == User.UserId()).OrderByDescending(x => x.SignedUtc)
            .Select(x => new { x.Id, x.ReferenceNo, x.VersionNo, x.SignedUtc, x.Language, hasPdf = x.PdfPath != null, x.HrAckUtc }).ToListAsync(ct));

    // ---------- HR / admin ----------
    [HttpGet("signatures")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> All(CancellationToken ct)
    {
        var v = await agreements.CurrentAsync(ct);
        var sigs = await db.AgreementSignatures.AsNoTracking().OrderByDescending(x => x.SignedUtc).ToListAsync(ct);
        var emps = await db.Employees.AsNoTracking().Where(e => e.IsActive).ToListAsync(ct);
        return Ok(new
        {
            currentVersion = v.VersionNo, v.PublishedUtc,
            people = emps.Where(AgreementService.AppliesTo).Select(e =>
            {
                var s = sigs.FirstOrDefault(x => x.EmployeeId == e.Id && x.VersionNo == v.VersionNo);
                return new
                {
                    e.Id, e.FullName, e.EmployeeNo, e.Department, signed = s != null,
                    signature = s is null ? null : new { s.Id, s.ReferenceNo, s.SignedUtc, s.Language, s.HrAckUtc, hasPdf = s.PdfPath != null },
                    previous = sigs.Where(x => x.EmployeeId == e.Id && x.VersionNo != v.VersionNo).Select(x => new { x.Id, x.ReferenceNo, x.VersionNo, x.SignedUtc }).ToList()
                };
            }).OrderBy(p => p.signed).ThenBy(p => p.FullName)
        });
    }

    [HttpPost("signatures/{id:guid}/ack")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Ack(Guid id, CancellationToken ct)
    {
        var sig = await db.AgreementSignatures.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (sig is null) return NotFound();
        if (sig.EmployeeId == User.UserId() && !User.IsSuper()) return BadRequest(new { message = "Another person must verify your own agreement." });
        await agreements.AcknowledgeAsync(sig, User.UserId(), ct);
        return NoContent();
    }

    public record PublishRequest(string BodyEn, string BodyAr, string StatementsEn, string StatementsAr);

    /// <summary>v0.15: the wording to add for work-hours location (Tarahum cars) and drive reminders, to review and publish.</summary>
    [HttpGet("agreement/location-update")]
    [Authorize(Policy = Policies.AdminOnly)]
    public IActionResult LocationUpdate() => Ok(new
    {
        clauseEn = AgreementService.Clause71AEn, clauseAr = AgreementService.Clause71AAr,
        statementEn = AgreementService.Statement71AEn, statementAr = AgreementService.Statement71AAr,
    });

    [HttpGet("agreement")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Agreement(CancellationToken ct)
    {
        var v = await agreements.CurrentAsync(ct);
        return Ok(new { v.VersionNo, v.PublishedUtc, v.BodyEn, v.BodyAr, v.StatementsEn, v.StatementsAr });
    }

    /// <summary>Publishes a new version: everyone is asked to sign it at their next sign-in.</summary>
    [HttpPost("agreement")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Publish(PublishRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.BodyEn) || string.IsNullOrWhiteSpace(req.BodyAr) ||
            string.IsNullOrWhiteSpace(req.StatementsEn) || string.IsNullOrWhiteSpace(req.StatementsAr))
            return BadRequest(new { message = "Fill in the agreement text and the statements in both languages." });
        var cur = await agreements.CurrentAsync(ct);
        cur.IsCurrent = false;
        var v = new AgreementVersion
        {
            VersionNo = cur.VersionNo + 1, Title = cur.Title, BodyEn = req.BodyEn.Trim(), BodyAr = req.BodyAr.Trim(),
            StatementsEn = req.StatementsEn.Trim(), StatementsAr = req.StatementsAr.Trim(),
            PublishedUtc = DateTime.UtcNow, PublishedById = User.UserId(), IsCurrent = true
        };
        db.AgreementVersions.Add(v);
        // v0.15: a version with clause 7.1A (location in work hours / Tarahum cars, motion-only reminders) turns those on for the people who sign it
        if (v.BodyEn.Contains("7.1A"))
        {
            var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == AgreementService.WorkHoursKey, ct);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = AgreementService.WorkHoursKey, Value = v.VersionNo.ToString() });
            else row.Value = v.VersionNo.ToString();
        }
        audit.Log(User.UserId(), "AgreementPublished", nameof(AgreementVersion), v.Id, $"v{v.VersionNo}");
        audit.Notify(null, UserRole.Employee, "New agreement version",
            $"Version {v.VersionNo}.0 of the staff agreement was published. Please read and sign it when you next open FuelTrack.", "/");
        await db.SaveChangesAsync(ct);
        return Ok(new { v.VersionNo });
    }
}

[ApiController]
[Authorize]
[Route("api/vehicles")]
public class VehicleDocumentsController(AppDbContext db, FileStorage files, AuditService audit, AccessService access) : ControllerBase
{
    public record RegistrationCardUpload(string Photo, string? OcrText);

    /// <summary>Photo of the car's registration card (Mulkiya). Checks the plate number appears on it when the text could be read.</summary>
    [HttpPost("{id:guid}/registration-card")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Upload(Guid id, RegistrationCardUpload req, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (v.EmployeeId != User.UserId() && !User.IsAdmin()) return Forbid();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(req.Photo.Contains(',') ? req.Photo[(req.Photo.IndexOf(',') + 1)..] : req.Photo); }
        catch { return BadRequest(new { message = "The photo could not be read. Please take it again." }); }
        if (bytes.Length < 5_000) return BadRequest(new { message = "The photo is too small. Please take a clear photo of the registration card." });
        var plateMatch = true;
        if (!string.IsNullOrWhiteSpace(req.OcrText))
        {
            var num = ReceiptText.PlateKey(v.PlateNumber).Split(' ').Last();
            var digits = new string(req.OcrText.Where(char.IsDigit).ToArray());
            plateMatch = num.Length == 0 || req.OcrText.Contains(num) || digits.Contains(num);
        }
        var dir = files.Under("documents", "vehicles", v.Id.ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"registration-{DateTime.UtcNow:yyyyMMddHHmmss}.jpg");
        await System.IO.File.WriteAllBytesAsync(path, bytes, ct);
        v.RegistrationCardPath = path; v.RegistrationCardUtc = DateTime.UtcNow; v.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "RegistrationCardUploaded", nameof(Vehicle), v.Id, plateMatch ? "plate found on card" : "plate NOT found on card");
        if (!plateMatch && v.EmployeeId is Guid vEmp)
            db.Flags.Add(new Flag
            {
                EmployeeId = vEmp, Code = FlagCode.ReceiptVehicleMismatch, Severity = FlagSeverity.Warning, Status = FlagStatus.Open,
                Message = $"The plate {v.PlateNumber} could not be found on the uploaded registration card. Please check the card photo."
            });
        await db.SaveChangesAsync(ct);
        return Ok(new { plateMatch });
    }

    [HttpGet("{id:guid}/registration-card")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v?.RegistrationCardPath is null || !System.IO.File.Exists(v.RegistrationCardPath)) return NotFound();
        if (v.EmployeeId != User.UserId() && !(v.EmployeeId is Guid ve ? await access.CanViewAsync(User, ve) : User.IsInRole("Admin") || User.IsInRole("SuperAdmin"))) return NotFound();
        return PhysicalFile(v.RegistrationCardPath, "image/jpeg");
    }
}

[ApiController]
[Authorize]
[Route("api/reimbursements")]
public class ReimbursementsController(AppDbContext db, TopUpService topUps, AgreementService agreements, FileStorage files, AuditService audit) : ControllerBase
{
    public record ClaimRequest(Guid? ClientId, DateTime ReceiptUtc, string? Station, string? ReceiptNumber, double? Litres, decimal? PricePerLitre,
        decimal TotalAed, string? FuelGrade, string? Plate, string? OcrText, string Reason, bool AcceptTerms, string Photo, string Signature);

    public const int MaxDays = 30;

    /// <summary>Claim for fuel paid with the employee's own money. Goes through the top-up approval chain.</summary>
    [HttpPost]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Claim(ClaimRequest req, CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var v = await agreements.CurrentAsync(ct);
        if (AgreementService.AppliesTo(me) && await agreements.SignatureForAsync(me.Id, v.VersionNo, ct) is null)
            return BadRequest(new { message = "Please sign the staff agreement first." });
        if (req.ClientId is Guid cid && await db.TopUpRequests.AnyAsync(t => t.Id == cid, ct)) return Ok(new { id = cid });

        var car = await db.Vehicles.AsNoTracking().Where(x => x.EmployeeId == me.Id && x.IsActive).OrderByDescending(x => x.UpdatedUtc).FirstOrDefaultAsync(ct);
        if (car is null) return BadRequest(new { message = "Register your car first." });
        var card = await db.FuelCards.AsNoTracking().FirstOrDefaultAsync(c => c.AssignedEmployeeId == me.Id && c.IsActive, ct);
        if (card is null) return BadRequest(new { message = "You have no Tarahum fuel card, so fuel reimbursement does not apply." });
        if (!req.AcceptTerms) return BadRequest(new { message = "Please accept the reimbursement terms." });
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 5) return BadRequest(new { message = "Please give the reason the fuel card was not used." });
        if (req.TotalAed <= 0 || req.TotalAed > 1500) return BadRequest(new { message = "Enter the total amount on the fuel invoice." });
        var receiptUtc = DateTime.SpecifyKind(req.ReceiptUtc.ToUniversalTime(), DateTimeKind.Utc);
        if (receiptUtc > DateTime.UtcNow.AddHours(1)) return BadRequest(new { message = "The invoice date can't be in the future." });
        if (receiptUtc < DateTime.UtcNow.AddDays(-MaxDays))
            return BadRequest(new { message = $"Fuel invoices older than {MaxDays} days can't be claimed." });
        var plateOnBill = ReceiptText.PlateKey(req.Plate).Split(' ').Last();
        var plateCar = ReceiptText.PlateKey(car.PlateNumber).Split(' ').Last();
        if (string.IsNullOrWhiteSpace(plateOnBill))
            return BadRequest(new { message = "The plate number must be on the fuel invoice. Invoices without the plate number are not accepted." });
        if (plateOnBill != plateCar)
            return BadRequest(new { message = $"The plate on the invoice ({req.Plate}) does not match your registered car ({car.PlateNumber})." });
        var no = req.ReceiptNumber?.Trim();
        if (!string.IsNullOrEmpty(no) && (await db.TopUpRequests.AnyAsync(t => t.Kind == RequestKind.Reimbursement && t.ClaimReceiptNumber == no && t.Status != TopUpStatus.Rejected, ct)
                                         || await db.FuelReceipts.AnyAsync(r => r.ReceiptNumber == no, ct)))
            return BadRequest(new { message = "This fuel invoice has already been submitted." });
        byte[] photo, sign;
        try { photo = B64(req.Photo); sign = B64(req.Signature); }
        catch { return BadRequest(new { message = "The photo or signature could not be read." }); }
        if (photo.Length < 5_000) return BadRequest(new { message = "Add a clear photo of the fuel invoice." });
        if (sign.Length < 200) return BadRequest(new { message = "Please sign the claim." });

        var since = DateTime.UtcNow.AddMonths(-12);
        var history = await db.TopUpRequests.AsNoTracking()
            .Where(t => t.EmployeeId == me.Id && t.Kind == RequestKind.Reimbursement && t.CreatedUtc >= since && t.Status != TopUpStatus.Rejected)
            .Select(t => t.RequestedAmountAed).ToListAsync(ct);
        var (j, x, periodStart) = await topUps.BuildAsync(me.Id, card, ct);
        var req2 = new TopUpRequest
        {
            Id = req.ClientId ?? Guid.NewGuid(), Kind = RequestKind.Reimbursement, EmployeeId = me.Id, FuelCardId = card.Id,
            RequestedAmountAed = Math.Round(req.TotalAed, 2), PeriodStartUtc = periodStart, PeriodEndUtc = DateTime.UtcNow,
            LastTopUpAed = x.LastTopUpAed, ReceiptsTotalAed = x.ReceiptsSinceAed, ReceiptsLitres = x.ReceiptsSinceLitres,
            TripsCount = x.TripsSinceCount, TripsKm = x.TripsSinceKm, ExpectedLitres = x.ExpectedLitres, ExpectedCostAed = x.ExpectedCostAed,
            VariancePct = j.VariancePct, EstimatedCardBalanceAed = j.EstimatedCardBalanceAed, OpenFlagsCount = x.OpenFlags,
            Justification = req.Reason.Trim(), JustifiedUtc = DateTime.UtcNow,
            ClaimVehicleId = car.Id, ClaimReceiptUtc = receiptUtc, ClaimStation = req.Station?.Trim(), ClaimReceiptNumber = no,
            ClaimLitres = req.Litres, ClaimPricePerLitre = req.PricePerLitre, ClaimFuelGrade = req.FuelGrade, ClaimPlate = req.Plate?.Trim(),
            ClaimPlateMatches = true, ClaimOcrText = req.OcrText?.Length > 8000 ? req.OcrText[..8000] : req.OcrText,
            ClaimReason = req.Reason.Trim(), ClaimTermsAcceptedUtc = DateTime.UtcNow,
            ClaimHistoryCount = history.Count, ClaimHistoryAed = history.Sum(),
        };
        req2.SummaryText = $"Fuel paid personally: {req2.RequestedAmountAed:0.00} AED on {receiptUtc.AddHours(4):d MMM yyyy, HH:mm}" +
                           $"{(string.IsNullOrWhiteSpace(req2.ClaimStation) ? "" : " at " + req2.ClaimStation)} for {car.PlateNumber}. " +
                           (history.Count == 0 ? "First claim in 12 months." : $"{history.Count} earlier claim{(history.Count == 1 ? "" : "s")} in 12 months ({history.Sum():0} AED).");
        db.TopUpRequests.Add(req2);
        await files.SaveDocAsync(req2.Id, "Fuel invoice.jpg", new MemoryStream(photo));
        await files.SaveDocAsync(req2.Id, "Employee signature.png", new MemoryStream(sign));
        await topUps.SendToFirstStageAsync(req2, ct);
        if (history.Count + 1 >= 3)
            db.Flags.Add(new Flag
            {
                EmployeeId = me.Id, Code = FlagCode.ReceiptDetailsMismatch, Severity = FlagSeverity.Warning, Status = FlagStatus.Open,
                Message = $"{history.Count + 1} fuel reimbursement claims in 12 months. Top-ups are not being requested in time."
            });
        audit.Log(me.Id, "ReimbursementClaimed", nameof(TopUpRequest), req2.Id, $"{req2.RequestedAmountAed} AED, invoice {no}");
        await db.SaveChangesAsync(ct);
        return Ok(new { id = req2.Id });
    }

    private static byte[] B64(string s) => Convert.FromBase64String(s.Contains(',') ? s[(s.IndexOf(',') + 1)..] : s);

    public record PaidRequest(string? Note);

    /// <summary>Procurement sends the fully approved claim to payroll (paid with the next salary).</summary>
    [HttpPost("{id:guid}/processed")]
    public async Task<IActionResult> Processed(Guid id, PaidRequest req, CancellationToken ct)
    {
        var r = await db.TopUpRequests.FirstOrDefaultAsync(x => x.Id == id && x.Kind == RequestKind.Reimbursement, ct);
        if (r is null) return NotFound();
        if (r.Status != TopUpStatus.Approved) return BadRequest(new { message = "Only fully approved claims can be processed." });
        var (can, why) = await topUps.CanActAsync(r, User.UserId(), User.EffectiveRole(), ct);
        if (!can) return BadRequest(new { message = why });
        r.Status = TopUpStatus.ToppedUp; r.ReimbursedById = User.UserId(); r.ReimbursedUtc = DateTime.UtcNow; r.ReimbursedNote = req.Note; r.UpdatedUtc = DateTime.UtcNow;
        audit.Notify(r.EmployeeId, null, "Fuel reimbursement processed", $"Your claim of {r.RequestedAmountAed:0.00} AED will be paid with your next salary.", $"/topups/{r.Id}");
        audit.Notify(null, UserRole.Finance, "Fuel reimbursement to pay", $"A fuel reimbursement of {r.RequestedAmountAed:0.00} AED is ready to pay with the next salary.", $"/topups/{r.Id}");
        audit.Log(User.UserId(), "ReimbursementProcessed", nameof(TopUpRequest), r.Id, req.Note);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize]
[Route("api/allowance")]
public class AllowanceController(AppDbContext db, AccessService access, AuditService audit, AgreementService agreements) : ControllerBase
{
    public const decimal PerTrip = 10m;
    public const double MinKm = 10;
    public const int MaxPerDay = 4;

    public record ApproveRequest(Guid EmployeeId, string Month, string? Note);
    public record PaidRequest(string Month, List<Guid>? EmployeeIds);

    private static (DateTime start, DateTime end) MonthRange(string month)
    {
        var d = DateTime.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var startLocal = new DateTime(d.Year, d.Month, 1);
        return (startLocal.AddHours(-4), startLocal.AddMonths(1).AddHours(-4));   // UAE time
    }

    public record TripCheck(Guid Id, Guid EmployeeId, DateTime StartUtc, double Km, string? Purpose, bool Manual,
        string State, string Reason, string? PaidMonth);   // State: eligible | waiting | not_eligible | paid

    /// <summary>
    /// Checks every recorded trip of these employees (all past trips, not only this month) against the allowance rules
    /// and gives each one a state and a plain reason. Eligible = completed or approved missed trip, at least 10 km,
    /// no open finding, max 4 paid trips a day, employee has signed the agreement (earlier trips count once signed).
    /// </summary>
    private async Task<List<TripCheck>> CheckTripsAsync(List<Guid> employeeIds, DateTime? fromUtc, DateTime endUtc, CancellationToken ct)
    {
        var signed = await db.AgreementSignatures.AsNoTracking().Where(s => employeeIds.Contains(s.EmployeeId))
            .Select(s => s.EmployeeId).Distinct().ToListAsync(ct);
        var trips = await db.Trips.AsNoTracking()
            .Where(t => employeeIds.Contains(t.EmployeeId) && t.StartUtc < endUtc && t.Status != TripStatus.Active)
            .Select(t => new { t.Id, t.EmployeeId, t.StartUtc, t.Status, km = t.FinalDistanceKm ?? 0, t.Purpose, t.IsManual, t.AllowanceMonth,
                open = db.Flags.Any(f => f.TripId == t.Id && f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info),
                // v0.15 (agreed 24 Dec 2026): no allowance for trips in a Tarahum car
                tarahumCar = db.Vehicles.Any(v => v.Id == t.VehicleId && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")) })
            .OrderBy(t => t.StartUtc).ToListAsync(ct);
        var list = new List<TripCheck>();
        foreach (var day in trips.GroupBy(t => (t.EmployeeId, t.StartUtc.AddHours(4).Date)))
        {
            var counted = 0;
            foreach (var t in day)
            {
                string state, reason;
                if (t.AllowanceMonth is not null) { state = "paid"; reason = $"Approved in {t.AllowanceMonth}"; counted++; }
                else if (t.tarahumCar) { state = "not_eligible"; reason = "Tarahum car: no allowance"; }
                else if (t.Status == TripStatus.Cancelled) { state = "not_eligible"; reason = t.IsManual ? "Missed trip not approved by the manager" : "Trip cancelled"; }
                else if (t.Status == TripStatus.PendingApproval) { state = "waiting"; reason = "Missed trip waiting for manager approval"; }
                else if (t.km < MinKm) { state = "not_eligible"; reason = $"Shorter than {MinKm:0} km ({t.km:0.0} km)"; }
                else if (t.open) { state = "waiting"; reason = "Open finding: paid once it is resolved"; }
                else if (counted >= MaxPerDay) { state = "not_eligible"; reason = $"More than {MaxPerDay} trips that day"; }
                else if (!signed.Contains(t.EmployeeId)) { state = "waiting"; reason = "Agreement not signed yet: counted once signed"; }
                else { state = "eligible"; reason = "Eligible"; counted++; }
                list.Add(new TripCheck(t.Id, t.EmployeeId, t.StartUtc, t.km, t.Purpose, t.IsManual, state, reason, t.AllowanceMonth));
            }
        }
        return fromUtc is DateTime f ? list.Where(x => x.StartUtc >= f).ToList() : list;
    }

    /// <summary>Eligible, unpaid trips up to the end of the month (older months included) and the number waiting.</summary>
    private async Task<Dictionary<Guid, (List<Guid> trips, int waiting)>> QualifyingAsync(List<Guid> employeeIds, DateTime endUtc, CancellationToken ct)
    {
        var all = await CheckTripsAsync(employeeIds, null, endUtc, ct);
        return all.GroupBy(x => x.EmployeeId).ToDictionary(g => g.Key,
            g => (g.Where(x => x.State == "eligible").Select(x => x.Id).ToList(), g.Count(x => x.State == "waiting")));
    }

    /// <summary>Every trip of one employee in a month with its allowance state and reason.</summary>
    [HttpGet("trips")]
    public async Task<IActionResult> Trips([FromQuery] Guid? employeeId, [FromQuery] string? month, CancellationToken ct)
    {
        var id = employeeId ?? User.UserId();
        if (id != User.UserId() && !await access.CanViewAsync(User, id)) return NotFound();
        var m = string.IsNullOrWhiteSpace(month) ? DateTime.UtcNow.AddHours(4).ToString("yyyy-MM") : month!;
        var (start, end) = MonthRange(m);
        var all = await CheckTripsAsync(new List<Guid> { id }, null, end, ct);
        var inMonth = all.Where(x => x.StartUtc >= start).OrderByDescending(x => x.StartUtc).ToList();
        var olderUnpaid = all.Where(x => x.StartUtc < start && x.State == "eligible").OrderByDescending(x => x.StartUtc).ToList();
        object Row(TripCheck x) => new { x.Id, x.StartUtc, km = Math.Round(x.Km, 1), x.Purpose, manual = x.Manual, state = x.State, reason = x.Reason,
            amountAed = x.State is "eligible" or "paid" ? PerTrip : 0m };
        return Ok(new
        {
            month = m, perTripAed = PerTrip,
            eligible = inMonth.Count(x => x.State == "eligible") + olderUnpaid.Count, waiting = inMonth.Count(x => x.State == "waiting"),
            notEligible = inMonth.Count(x => x.State == "not_eligible"), paid = inMonth.Count(x => x.State == "paid"),
            trips = inMonth.Select(Row), olderUnpaid = olderUnpaid.Select(Row),
        });
    }

    /// <summary>Allowance for a month for everyone the user can see (or just themselves).</summary>
    [HttpGet]
    public async Task<IActionResult> Month([FromQuery] string? month, CancellationToken ct)
    {
        var m = string.IsNullOrWhiteSpace(month) ? DateTime.UtcNow.AddHours(4).ToString("yyyy-MM") : month!;
        var (mStart, end) = MonthRange(m);
        var ids = await access.VisibleEmployeeIds(User).ToListAsync(ct);
        var people = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.IsActive && (e.IsDriver || db.Trips.Any(t => t.EmployeeId == e.Id)))
            .Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Department, e.ManagerId }).ToListAsync(ct);
        var pids = people.Select(p => p.Id).ToList();
        var checks = await CheckTripsAsync(pids, null, end, ct);
        var q = checks.GroupBy(x => x.EmployeeId).ToDictionary(g => g.Key,
            g => (g.Where(x => x.State == "eligible").Select(x => x.Id).ToList(), g.Count(x => x.State == "waiting" && x.StartUtc >= mStart)));
        var notEligible = checks.Where(x => x.State == "not_eligible" && x.StartUtc >= mStart).GroupBy(x => x.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
        var approvals = await db.AllowanceApprovals.AsNoTracking().Where(a => a.Month == m && pids.Contains(a.EmployeeId)).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName }).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var me = User.UserId();
        var rows = new List<object>();
        foreach (var p in people)
        {
            var (trips, waiting) = q.GetValueOrDefault(p.Id, (new List<Guid>(), 0));
            var a = approvals.FirstOrDefault(x => x.EmployeeId == p.Id);
            var ne = notEligible.GetValueOrDefault(p.Id);
            if (a is null && trips.Count == 0 && waiting == 0 && ne == 0) continue;
            rows.Add(new
            {
                employeeId = p.Id, employee = p.FullName, employeeNo = p.EmployeeNo, department = p.Department,
                trips = a?.Trips ?? trips.Count, amountAed = a?.AmountAed ?? trips.Count * PerTrip, waiting, notEligible = ne,
                approved = a is null ? null : new { by = names.GetValueOrDefault(a.ApprovedById), utc = a.ApprovedUtc, a.Note,
                    paidUtc = a.PaidUtc, paidBy = a.PaidById is Guid pb ? names.GetValueOrDefault(pb) : null },
                canApprove = a is null && trips.Count > 0 && (p.Id != me || User.IsSuper()) && await access.CanApproveAsync(User, p.Id),
            });
        }
        return Ok(new { month = m, perTripAed = PerTrip, rows });
    }

    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var me = User.UserId();
        var m = DateTime.UtcNow.AddHours(4).ToString("yyyy-MM");
        var (_, end) = MonthRange(m);
        var q = await QualifyingAsync(new List<Guid> { me }, end, ct);
        var (trips, waiting) = q.GetValueOrDefault(me, (new List<Guid>(), 0));
        var recent = await db.AllowanceApprovals.AsNoTracking().Where(a => a.EmployeeId == me).OrderByDescending(a => a.Month).Take(6)
            .Select(a => new { a.Month, a.Trips, a.AmountAed, a.ApprovedUtc, a.PaidUtc }).ToListAsync(ct);
        return Ok(new { month = m, perTripAed = PerTrip, trips = trips.Count, amountAed = trips.Count * PerTrip, waiting, recent });
    }

    [HttpPost("approve")]
    public async Task<IActionResult> Approve(ApproveRequest req, CancellationToken ct)
    {
        if (req.EmployeeId == User.UserId() && !User.IsSuper()) return BadRequest(new { message = "You cannot approve your own allowance." });
        if (req.EmployeeId == User.UserId()) req = req with { Note = (req.Note ?? "") + " (own allowance, approved by super user)" };
        if (!await access.CanApproveAsync(User, req.EmployeeId)) return Forbid();
        if (await db.AllowanceApprovals.AnyAsync(a => a.EmployeeId == req.EmployeeId && a.Month == req.Month, ct))
            return BadRequest(new { message = "This month is already approved." });
        var (_, end) = MonthRange(req.Month);
        var q = await QualifyingAsync(new List<Guid> { req.EmployeeId }, end, ct);
        var (tripIds, _) = q.GetValueOrDefault(req.EmployeeId, (new List<Guid>(), 0));
        if (tripIds.Count == 0) return BadRequest(new { message = "There are no qualifying trips to approve." });
        var a = new AllowanceApproval
        {
            EmployeeId = req.EmployeeId, Month = req.Month, Trips = tripIds.Count, AmountAed = tripIds.Count * PerTrip,
            ApprovedById = User.UserId(), ApprovedUtc = DateTime.UtcNow, Note = req.Note
        };
        db.AllowanceApprovals.Add(a);
        foreach (var t in await db.Trips.Where(t => tripIds.Contains(t.Id)).ToListAsync(ct)) t.AllowanceMonth = req.Month;
        audit.Log(User.UserId(), "AllowanceApproved", nameof(AllowanceApproval), a.Id, $"{req.Month}: {a.Trips} trips, {a.AmountAed} AED");
        audit.Notify(req.EmployeeId, null, "Vehicle allowance approved", $"Your vehicle-use allowance for {req.Month}: {a.Trips} trips, {a.AmountAed:0} AED, to be paid with your salary.", "/");
        audit.Notify(null, UserRole.Finance, "Vehicle allowance to pay", $"Vehicle-use allowance approved for {req.Month}: {a.AmountAed:0} AED.", "/reports");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("paid")]
    [Authorize(Policy = Policies.FinanceOrAdmin)]
    public async Task<IActionResult> Paid(PaidRequest req, CancellationToken ct)
    {
        var q = db.AllowanceApprovals.Where(a => a.Month == req.Month && a.PaidUtc == null);
        if (req.EmployeeIds is { Count: > 0 } list) q = q.Where(a => list.Contains(a.EmployeeId));
        var items = await q.ToListAsync(ct);
        foreach (var a in items) { a.PaidUtc = DateTime.UtcNow; a.PaidById = User.UserId(); }
        audit.Log(User.UserId(), "AllowancePaid", nameof(AllowanceApproval), null, $"{req.Month}: {items.Count} employees");
        await db.SaveChangesAsync(ct);
        return Ok(new { count = items.Count });
    }
}

[ApiController]
[Authorize]
[Route("api/fuel-account")]
public class FuelAccountController(FuelAccountService fuel, AccessService access) : ControllerBase
{
    /// <summary>Tarahum fuel in the employee's car now, and this month's figures.</summary>
    [HttpGet("{employeeId:guid?}")]
    public async Task<IActionResult> Get(Guid? employeeId, CancellationToken ct)
    {
        var id = employeeId ?? User.UserId();
        if (id != User.UserId() && !await access.CanViewAsync(User, id)) return NotFound();
        var local = DateTime.UtcNow.AddHours(4);
        var monthStart = new DateTime(local.Year, local.Month, 1).AddHours(-4);
        var a = await fuel.ForEmployeeAsync(id, monthStart, null, ct);
        return a is null ? Ok(new { hasCar = false }) : Ok(new { hasCar = true, account = a });
    }
}
