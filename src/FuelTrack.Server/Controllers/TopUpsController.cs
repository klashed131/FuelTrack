using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Contracts;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

/// <summary>
/// Top-up flow:  Staff → Direct manager → Procurement manager → Procurement processes (loads the card).
/// Any stage can ask the employee for more explanation / documents; the answer returns it to that stage.
/// </summary>
[ApiController]
[Authorize]
[Route("api/topups")]
public class TopUpsController(AppDbContext db, TopUpService topUps, AccessService access, SettingsService settings, FileStorage files, FuelStatementService statements, AuditService audit) : ControllerBase
{
    private static readonly TopUpStatus[] OpenStatuses =
        { TopUpStatus.PendingJustification, TopUpStatus.PendingApproval, TopUpStatus.InfoRequested, TopUpStatus.ManagerApproved, TopUpStatus.Approved };
    private static readonly string[] DocTypes = { ".jpg", ".jpeg", ".png", ".pdf", ".heic", ".webp" };

    /// <summary>My fuel cards: balance, usage since the last top-up, this month, and any open request (staff portal / app).</summary>
    [HttpGet("cards")]
    public async Task<IActionResult> MyCards([FromServices] CardStatusService cards, CancellationToken ct)
    {
        var me = User.UserId();
        var list = await cards.ForAsync(db.Employees.Where(e => e.Id == me).Select(e => e.Id), ct);
        var result = new List<object>();
        foreach (var c in list)
        {
            var open = await db.TopUpRequests.Where(t => t.FuelCardId == c.Id && OpenStatuses.Contains(t.Status))
                .Select(t => new { t.Id, t.Status, t.RequestedAmountAed, t.CreatedUtc }).FirstOrDefaultAsync(ct);
            result.Add(new { card = c, openRequest = open });
        }
        return Ok(result);
    }

    /// <summary>Shows the automatic check before submitting (exactly what the approver will see).</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(TopUpPreviewRequest req, CancellationToken ct)
    {
        var card = await MyCardAsync(req.FuelCardId, ct);
        if (card is null) return NotFound(new { message = "This card is not assigned to you." });
        var (j, input, since) = await topUps.BuildAsync(User.UserId(), card, ct);
        var st = await statements.ForEmployeeAsync(User.UserId(), ct);   // v0.14.0
        return Ok(new { justification = j, input, periodStartUtc = since, statement = new { st.Result, st.Lines, st.Plate, st.FromUtc, st.StartOdometerKm, st.LatestOdometerKm },
            needsExplanation = st.Result.Started ? st.Result.NeedsReview : j.RequiresJustification });
    }

    [HttpPost]
    public async Task<IActionResult> Submit(TopUpSubmit req, [FromServices] AgreementService agreements, CancellationToken ct)
    {
        if (await agreements.MustSignAsync(User.UserId(), ct)) return BadRequest(new { message = "Please sign the staff agreement first." });
        var card = await MyCardAsync(req.FuelCardId, ct);
        if (card is null) return NotFound(new { message = "This card is not assigned to you." });
        if (req.Id is Guid existing && await db.TopUpRequests.AnyAsync(t => t.Id == existing, ct))
            return Ok(await db.TopUpRequests.AsNoTracking().FirstAsync(t => t.Id == existing, ct)); // already received (offline retry)

        if (await db.TopUpRequests.AnyAsync(t => t.FuelCardId == card.Id && OpenStatuses.Contains(t.Status), ct))
            return Conflict(new { message = "There is already an open top-up request for this card." });

        var r = await topUps.SubmitAsync(User.UserId(), card, req.Amount, req.Justification, req.Id, ct, req.SettleMethod);
        await db.SaveChangesAsync(ct);
        return Ok(new { r.Id, r.Status, r.RequiresJustification, r.OwedAed, r.SettleMethod, loadAed = TopUpService.LoadAed(r) });
    }

    [HttpPost("{id:guid}/justify")]
    public async Task<IActionResult> Justify(Guid id, TopUpJustify req, CancellationToken ct)
    {
        var r = await db.TopUpRequests.FirstOrDefaultAsync(x => x.Id == id && x.EmployeeId == User.UserId(), ct);
        if (r is null) return NotFound();
        if (r.Status is not (TopUpStatus.PendingJustification or TopUpStatus.InfoRequested))
            return BadRequest(new { message = "This request is not waiting for an explanation." });
        if (string.IsNullOrWhiteSpace(req.Justification) || req.Justification.Trim().Length < 10)
            return BadRequest(new { message = "Please explain in a few words (at least 10 characters)." });
        await topUps.AddJustificationAsync(r, req.Justification, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Requests with the full check broken into clear parts (figures, reasons, explanation, findings, timeline).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] TopUpStatus? status, [FromQuery] Guid? employeeId, CancellationToken ct)
    {
        await topUps.RepairStuckAsync(ct);
        var s = await settings.GetAsync();
        var visible = access.VisibleEmployeeIds(User);
        var q = db.TopUpRequests.AsNoTracking().Where(t => visible.Contains(t.EmployeeId));
        if (status is TopUpStatus st) q = q.Where(t => t.Status == st);
        if (employeeId is Guid e) q = q.Where(t => t.EmployeeId == e);
        var items = await q.OrderByDescending(t => t.CreatedUtc).Take(200).ToListAsync(ct);

        var empIds = items.Select(i => i.EmployeeId).Distinct().ToList();
        var people = await db.Employees.AsNoTracking().Select(x => new { x.Id, x.FullName, x.EmployeeNo, x.Department }).ToDictionaryAsync(x => x.Id, ct);
        var cardIds = items.Select(i => i.FuelCardId).Distinct().ToList();
        var cards = await db.FuelCards.AsNoTracking().Where(c => cardIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.CardLast4, ct);
        var reqIds = items.Select(i => i.Id).ToList();
        var loads = await db.CardTopUps.AsNoTracking().Where(t => t.TopUpRequestId != null && reqIds.Contains(t.TopUpRequestId.Value)).ToListAsync(ct);
        var flags = await db.Flags.AsNoTracking()
            .Where(f => empIds.Contains(f.EmployeeId) && f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info)
            .OrderByDescending(f => f.Severity).ThenByDescending(f => f.CreatedUtc).ToListAsync(ct);

        string? Name(Guid? id) => id is Guid g && people.TryGetValue(g, out var p) ? p.FullName : null;
        var managers = await db.Employees.AsNoTracking().Where(x => empIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.ManagerId, ct);
        var claimCars = items.Where(i => i.ClaimVehicleId != null).Select(i => i.ClaimVehicleId!.Value).Distinct().ToList();
        var plates = await db.Vehicles.AsNoTracking().Where(v => claimCars.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNumber, ct);
        var yearAgo = DateTime.UtcNow.AddMonths(-12);
        var claimHistory = await db.TopUpRequests.AsNoTracking()
            .Where(t => empIds.Contains(t.EmployeeId) && t.Kind == RequestKind.Reimbursement && t.CreatedUtc >= yearAgo)
            .Select(t => new { t.Id, t.EmployeeId, t.CreatedUtc, t.RequestedAmountAed, t.Status, t.ClaimReason }).ToListAsync(ct);
        var me = User.UserId(); var role = User.EffectiveRole();
        var canAct = new Dictionary<Guid, bool>();
        foreach (var t in items) canAct[t.Id] = (await topUps.CanActAsync(t, me, role, ct)).can;

        return Ok(items.Select(t =>
        {
            var account = t.FuelInCarLitres != null && t.StatementJson == null;
            var extra = account ? t.NonWorkAed ?? 0 : t.ReceiptsTotalAed - t.ExpectedCostAed;
            var reasons = new List<object>();
            if (account && extra > s.MinVarianceAed)
                reasons.Add(new { kind = "overspend", text = $"About {t.NonWorkLitres:0.#} L of card fuel (≈ {extra:0} AED) since the last top-up seems to have been used for non-work driving (estimate)." });
            else if (!account && t.StatementJson == null && t.VariancePct > s.SpendVarianceThresholdPct && extra > s.MinVarianceAed)
                reasons.Add(new { kind = "overspend", text = $"Fuel bought is {extra:0} AED ({t.VariancePct:0}%) more than the logged trips need. The limit is {s.SpendVarianceThresholdPct:0}%." });
            if (!account && t.StatementJson == null && t.TripsCount == 0 && t.ReceiptsTotalAed > s.MinVarianceAed)
                reasons.Add(new { kind = "notrips", text = $"{t.ReceiptsTotalAed:0} AED of fuel was bought but no trips were logged." });
            if (t.LastTopUpAed > 0 && t.EstimatedCardBalanceAed > t.LastTopUpAed * (decimal)(s.EarlyTopUpRemainingPct / 100) && t.EstimatedCardBalanceAed > s.MinVarianceAed)
                reasons.Add(new { kind = "early", text = $"The card should still have about {t.EstimatedCardBalanceAed:0} AED from the last top-up." });
            if ((t.UnexplainedLitres ?? 0) > 0)
                reasons.Add(new { kind = "unexplained", text = $"{t.UnexplainedLitres:0.#} L of fuel bought is more than the km driven and one full tank can explain." });
            if ((t.OwedLitres ?? 0) > 0)
                reasons.Add(new { kind = "personal", text = $"{t.OwedLitres:0.#} L ({t.OwedAed:0.00} AED) of Tarahum fuel was used for personal km – " + (t.SettleMethod == "OwnFuel" ? "the staff member will cover it with own fuel." : $"taken off this top-up: load {TopUpService.LoadAed(t):0} AED.") });
            if (t.OpenFlagsCount > 0)
                reasons.Add(new { kind = "findings", text = $"{t.OpenFlagsCount} finding{(t.OpenFlagsCount == 1 ? "" : "s")} on trips or bills still need an explanation." });
            var load = loads.FirstOrDefault(l => l.TopUpRequestId == t.Id);
            var p = people.GetValueOrDefault(t.EmployeeId);
            // While waiting for the employee's reply, show the stage that asked as the current one
            var ownRequest = t.ProcurementManagerUtc == null && (t.ProcurementManagerNote ?? "").StartsWith("Requested by the procurement manager");
            var at = t.Status == TopUpStatus.InfoRequested ? t.InfoReturnStatus ?? TopUpStatus.PendingApproval : t.Status;
            var isClaim = t.Kind == RequestKind.Reimbursement;
            return new
            {
                kind = t.Kind.ToString(),
                claim = !isClaim ? null : new
                {
                    receiptUtc = t.ClaimReceiptUtc, station = t.ClaimStation, receiptNumber = t.ClaimReceiptNumber, litres = t.ClaimLitres,
                    pricePerLitre = t.ClaimPricePerLitre, fuelGrade = t.ClaimFuelGrade, plate = t.ClaimPlate,
                    registeredPlate = t.ClaimVehicleId is Guid cv ? plates.GetValueOrDefault(cv) : null, plateMatches = t.ClaimPlateMatches,
                    reason = t.ClaimReason, termsAcceptedUtc = t.ClaimTermsAcceptedUtc,
                    daysAfterPurchase = t.ClaimReceiptUtc is DateTime ru ? (int)Math.Floor((t.CreatedUtc - ru).TotalDays) : (int?)null,
                    historyCount = t.ClaimHistoryCount, historyAed = t.ClaimHistoryAed,
                    history = claimHistory.Where(h => h.EmployeeId == t.EmployeeId && h.Id != t.Id && h.CreatedUtc < t.CreatedUtc)
                        .OrderByDescending(h => h.CreatedUtc).Take(10)
                        .Select(h => new { h.Id, h.CreatedUtc, amountAed = h.RequestedAmountAed, status = h.Status.ToString(), reason = h.ClaimReason }),
                    processed = t.ReimbursedUtc is null ? null : new { by = Name(t.ReimbursedById), utc = t.ReimbursedUtc, note = t.ReimbursedNote },
                },
                t.Id, t.EmployeeId, employee = p?.FullName, employeeNo = p?.EmployeeNo, department = p?.Department,
                t.FuelCardId, cardLast4 = cards.GetValueOrDefault(t.FuelCardId),
                t.RequestedAmountAed, t.CreatedUtc, t.Status, t.PeriodStartUtc, t.PeriodEndUtc,
                figures = new
                {
                    t.LastTopUpAed, t.ReceiptsTotalAed, t.ReceiptsLitres, t.TripsCount, t.TripsKm, t.ExpectedLitres,
                    t.ExpectedCostAed, differenceAed = extra, t.VariancePct, t.EstimatedCardBalanceAed, t.OpenFlagsCount,
                    t.FuelInCarLitres, t.WorkKmLeft, t.NonWorkLitres, t.NonWorkAed
                },
                t.RequiresJustification, reasons, t.Justification,
                statement = t.StatementJson == null ? (System.Text.Json.JsonElement?)null : System.Text.Json.JsonDocument.Parse(t.StatementJson).RootElement,
                owed = t.OwedLitres == null ? null : new { litres = t.OwedLitres, aed = t.OwedAed, method = t.SettleMethod },
                loadAed = TopUpService.LoadAed(t),
                ai = t.AiReviewedUtc == null ? null : new { recommendation = t.AiRecommendation, confidence = t.AiConfidence,
                    reasons = (t.AiReasons ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries), askFor = t.AiAskFor, utc = t.AiReviewedUtc },
                findings = flags.Where(f => f.EmployeeId == t.EmployeeId).Take(6)
                    .Select(f => new { f.Id, f.Code, f.Severity, f.Message, f.TripId, f.ReceiptId, f.CreatedUtc }),
                stages = new object[]
                {
                    new { key = "submitted", label = "Submitted", who = p?.FullName, utc = (DateTime?)t.CreatedUtc, note = (string?)null, state = "done" },
                    new { key = "manager", label = "Direct manager", who = Name(t.ManagerById) ?? Name(managers.GetValueOrDefault(t.EmployeeId)), utc = t.ManagerUtc, note = t.ManagerNote,
                          state = t.ManagerUtc != null || t.ManagerNote != null ? "done" : at == TopUpStatus.PendingApproval ? "current" : "waiting" },
                    ownRequest
                        ? new { key = "procurementManager", label = "Procurement manager – not applicable (own request)",
                                who = Name(t.ManagerById) is string gm ? $"Approved by {gm}" : null, utc = t.ManagerUtc,
                                note = (string?)"The requester is the procurement manager, so the direct manager's approval is final.", state = "done" }
                        : new { key = "procurementManager", label = "Procurement manager", who = Name(t.ProcurementManagerById), utc = t.ProcurementManagerUtc, note = t.ProcurementManagerNote,
                          state = t.ProcurementManagerUtc != null ? "done" : at == TopUpStatus.ManagerApproved ? "current" : "waiting" },
                    isClaim
                        ? new { key = "processed", label = "Processed for payment with salary", who = Name(t.ReimbursedById), utc = t.ReimbursedUtc, note = t.ReimbursedNote,
                                state = t.ReimbursedUtc != null ? "done" : at == TopUpStatus.Approved ? "current" : "waiting" }
                        : new { key = "processed", label = "Processed by procurement", who = Name(load?.RecordedById), utc = load?.TopUpUtc, note = load?.Notes,
                          state = load != null ? "done" : at == TopUpStatus.Approved ? "current" : "waiting" },
                },
                infoRequest = t.InfoRequestedUtc is null ? null : new { by = Name(t.InfoRequestedById), utc = t.InfoRequestedUtc, note = t.InfoRequestNote, open = t.Status == TopUpStatus.InfoRequested },
                rejected = t.Status == TopUpStatus.Rejected ? new { by = Name(t.DecidedById), utc = t.DecidedUtc, note = t.DecisionNote } : null,
                loaded = load is null ? null : new { by = Name(load.RecordedById), utc = load.TopUpUtc, amountAed = load.AmountAed, notes = load.Notes },
                documents = files.ListDocs(t.Id),
                canAct = canAct[t.Id],
                isMine = t.EmployeeId == me,
                t.SummaryText
            };
        }));
    }

    /// <summary>Approve / reject / ask for more information at the current stage (direct manager, procurement manager, or procurement).</summary>
    [HttpPost("{id:guid}/decide")]
    public async Task<IActionResult> Decide(Guid id, TopUpActionRequest req, CancellationToken ct)
    {
        var r = await db.TopUpRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        var (can, why) = await topUps.CanActAsync(r, User.UserId(), User.EffectiveRole(), ct);
        if (!can) return BadRequest(new { message = why });
        if (!Enum.TryParse<TopUpService.Action>(req.Action, true, out var action))
            return BadRequest(new { message = "Action must be Approve, Reject or RequestInfo." });
        if (r.Status == TopUpStatus.Approved && action == TopUpService.Action.Approve)
            return BadRequest(new { message = "This request is fully approved — use 'Mark as processed' after loading the card." });
        if (action is TopUpService.Action.Reject or TopUpService.Action.RequestInfo && string.IsNullOrWhiteSpace(req.Note))
            return BadRequest(new { message = action == TopUpService.Action.Reject ? "Please give the reason for rejecting." : "Please write what the employee should explain or upload." });
        if (action == TopUpService.Action.Approve && r.RequiresJustification && string.IsNullOrWhiteSpace(r.Justification) && string.IsNullOrWhiteSpace(req.Note))
            return BadRequest(new { message = "This request is above the limits and has no explanation. Add a note explaining why you approve it." });

        // v0.17.16 (agreed with Faraz Moula, 27 Dec 2026): the amount approved is the amount to LOAD and cannot go above the rule
        // (requested − Tarahum fuel used for personal km). A manager can lower it; only an admin or super user can raise it, with a reason.
        decimal? storeAmount = null;
        if (action == TopUpService.Action.Approve && req.Amount is decimal a && a > 0)
        {
            var deduct = r.SettleMethod == "ReduceTopUp" ? r.OwedAed ?? 0 : 0;
            var rule = TopUpService.LoadAed(r);
            if (a > rule + 0.5m)
            {
                if (!CanOverride()) return BadRequest(new { message = RuleText(r, rule, deduct) + " Only an admin or super user can approve more." });
                if (string.IsNullOrWhiteSpace(req.Note)) return BadRequest(new { message = $"You are approving {a:0} AED, more than the {rule:0} AED the rules allow. Write the reason in the note." });
                audit.Log(User.UserId(), "TopUpOverRule", nameof(TopUpRequest), r.Id, $"approved {a:0} AED to load, rule {rule:0} AED: {req.Note!.Trim()}");
            }
            storeAmount = a + deduct;   // stored as the request amount, so the load = this − the personal fuel, as before (no double deduction)
        }
        await topUps.DecideAsync(r, User.UserId(), action, string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), storeAmount, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Procurement: the card has been loaded.</summary>
    [HttpPost("{id:guid}/loaded")]
    public async Task<IActionResult> Loaded(Guid id, TopUpLoaded req, CancellationToken ct)
    {
        var r = await db.TopUpRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (r.Status != TopUpStatus.Approved) return BadRequest(new { message = "Only fully approved requests can be processed." });
        if (r.Kind != RequestKind.TopUp) return BadRequest(new { message = "This is a fuel reimbursement: mark it processed instead of loading the card." });
        var (can, why) = await topUps.CanActAsync(r, User.UserId(), User.EffectiveRole(), ct);
        if (!can) return BadRequest(new { message = why });
        var amount = req.AmountAed is > 0 ? req.AmountAed.Value : TopUpService.LoadAed(r);
        var ruleLoad = TopUpService.LoadAed(r);
        if (amount > ruleLoad + 0.5m)   // v0.17.16: the card is loaded with the approved amount, not more
        {
            if (!CanOverride()) return BadRequest(new { message = $"The approved amount to load is {ruleLoad:0} AED. Only an admin or super user can load more." });
            if (string.IsNullOrWhiteSpace(req.Note)) return BadRequest(new { message = $"You are loading {amount:0} AED, more than the approved {ruleLoad:0} AED. Write the reason in the note." });
            audit.Log(User.UserId(), "TopUpOverRule", nameof(TopUpRequest), r.Id, $"loaded {amount:0} AED, approved {ruleLoad:0} AED: {req.Note!.Trim()}");
        }
        await topUps.CompleteAsync(r, User.UserId(), amount, req.Reference, req.Note, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private bool CanOverride() => User.IsInRole(nameof(UserRole.Admin)) || User.IsInRole(nameof(UserRole.Developer));   // Developer = super user

    private static string RuleText(TopUpRequest r, decimal rule, decimal deduct) => deduct > 0
        ? $"The most that can be approved is {rule:0} AED: requested {r.RequestedAmountAed:0} AED − {deduct:0.##} AED of Tarahum fuel used for personal km."
        : $"The most that can be approved is the requested {rule:0} AED.";

    // ----- Supporting documents (receipts, approvals, emails, photos) -----

    [HttpPost("{id:guid}/documents")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Upload(Guid id, IFormFile file, CancellationToken ct)
    {
        var r = await db.TopUpRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (r.EmployeeId != User.UserId() && !await access.CanViewAsync(User, r.EmployeeId)) return Forbid();
        if (r.Status is TopUpStatus.Rejected or TopUpStatus.ToppedUp) return BadRequest(new { message = "This request is closed." });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!DocTypes.Contains(ext)) return BadRequest(new { message = "Upload a photo (JPG, PNG, HEIC) or a PDF." });
        if (file.Length == 0 || file.Length > 15_000_000) return BadRequest(new { message = "File must be under 15 MB." });
        await files.SaveDocAsync(id, file.FileName, file.OpenReadStream());
        // v0.14.0: Tarahum AI reads the new document with the explanation
        if (r.StatementJson != null && (r.RequiresJustification || (r.UnexplainedLitres ?? 0) > 0))
        {
            var t = await db.TopUpRequests.FirstAsync(x => x.Id == id, ct);
            try { await topUps.ReviewAsync(t, ct); await db.SaveChangesAsync(ct); } catch { }
        }
        return NoContent();
    }

    /// <summary>v0.14.0: ask Tarahum AI to review the explanation and documents again (approvers).</summary>
    [HttpPost("{id:guid}/ai-review")]
    public async Task<IActionResult> AiReview(Guid id, CancellationToken ct)
    {
        var t = await db.TopUpRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!await access.CanViewAsync(User, t.EmployeeId)) return Forbid();
        await topUps.ReviewAsync(t, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { recommendation = t.AiRecommendation, confidence = t.AiConfidence, reasons = (t.AiReasons ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries), askFor = t.AiAskFor });
    }

    [HttpGet("{id:guid}/documents/{name}")]
    public async Task<IActionResult> Document(Guid id, string name, CancellationToken ct)
    {
        var r = await db.TopUpRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !await access.CanViewAsync(User, r.EmployeeId)) return NotFound();
        var path = files.DocPath(id, name);
        if (path is null) return NotFound();
        var type = Path.GetExtension(path).ToLowerInvariant() switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".heic" => "image/heic", _ => "image/jpeg" };
        return PhysicalFile(path, type, Path.GetFileName(path));
    }

    private Task<FuelCard?> MyCardAsync(Guid cardId, CancellationToken ct) =>
        db.FuelCards.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cardId && c.AssignedEmployeeId == User.UserId() && c.IsActive, ct);
}
