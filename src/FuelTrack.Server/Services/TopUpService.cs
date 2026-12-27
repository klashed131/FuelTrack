using FuelTrack.Core.Domain;
using FuelTrack.Core.Reports;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>
/// Top-up approval chain:
///   Staff submits ─► Direct manager ─► Procurement manager ─► Procurement processes (loads the card)
/// Any stage can send the request back to the employee for more explanation / documents; when the employee
/// answers, it returns to the same stage. Anyone in the chain can reject. Nobody can act on their own request.
/// </summary>
public class TopUpService(AppDbContext db, SettingsService settings, AuditService audit, FuelAccountService fuel, FuelStatementService statements, AiService ai, FileStorage files, ILogger<TopUpService> log)
{
    public enum Action { Approve, Reject, RequestInfo }

    /// <summary>Builds the automatic justification for a card (used for preview and on submit).</summary>
    public async Task<(TopUpJustification j, TopUpInput input, DateTime periodStart)> BuildAsync(Guid employeeId, FuelCard card, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        var employee = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == employeeId, ct);

        var lastTopUp = await db.CardTopUps.AsNoTracking().Where(t => t.FuelCardId == card.Id)
            .OrderByDescending(t => t.TopUpUtc).FirstOrDefaultAsync(ct);
        var since = lastTopUp?.TopUpUtc ?? DateTime.UtcNow.AddDays(-30);

        var receipts = db.FuelReceipts.AsNoTracking()
            .Where(r => r.Status != ReceiptStatus.Rejected && !r.IsPersonal &&
                        (r.FuelCardId == card.Id || (r.FuelCardId == null && r.EmployeeId == employeeId)));
        var receiptsSince = await receipts.Where(r => r.ReceiptUtc >= since)
            .Select(r => new { r.TotalAed, r.Litres }).ToListAsync(ct);

        var trips = await db.Trips.AsNoTracking()
            .Where(t => t.EmployeeId == employeeId && t.StartUtc >= since &&
                        (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .Select(t => new { t.FinalDistanceKm, t.EstimatedLitres, t.EstimatedCostAed }).ToListAsync(ct);

        var allTopUps = await db.CardTopUps.AsNoTracking().Where(t => t.FuelCardId == card.Id).SumAsync(t => (decimal?)t.AmountAed, ct) ?? 0;
        var allReceipts = await receipts.SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;
        var openFlags = await db.Flags.AsNoTracking().CountAsync(f =>
            f.EmployeeId == employeeId && f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info, ct);

        var input = new TopUpInput(
            employee.FullName, card.CardLast4,
            lastTopUp?.AmountAed ?? 0, lastTopUp?.TopUpUtc,
            allTopUps, allReceipts,
            receiptsSince.Sum(r => r.TotalAed), receiptsSince.Sum(r => r.Litres), receiptsSince.Count,
            trips.Count, trips.Sum(t => t.FinalDistanceKm ?? 0),
            trips.Sum(t => t.EstimatedLitres ?? 0), trips.Sum(t => t.EstimatedCostAed ?? 0),
            openFlags,
            await fuel.ForEmployeeAsync(employeeId, since, null, ct));

        return (TopUpJustifier.Build(input, s), input, since);
    }

    public async Task<TopUpRequest> SubmitAsync(Guid employeeId, FuelCard card, decimal amount, string? justification, Guid? clientId, CancellationToken ct = default, string? settleMethod = null)
    {
        var (j, x, since) = await BuildAsync(employeeId, card, ct);
        var st = await statements.ForEmployeeAsync(employeeId, ct);   // v0.14.0
        var hasText = !string.IsNullOrWhiteSpace(justification);
        var req = new TopUpRequest
        {
            Id = clientId ?? Guid.NewGuid(),
            EmployeeId = employeeId, FuelCardId = card.Id,
            RequestedAmountAed = amount > 0 ? amount : card.StandardTopUpAed,
            PeriodStartUtc = since, PeriodEndUtc = DateTime.UtcNow,
            LastTopUpAed = x.LastTopUpAed, ReceiptsTotalAed = x.ReceiptsSinceAed, ReceiptsLitres = x.ReceiptsSinceLitres,
            TripsCount = x.TripsSinceCount, TripsKm = x.TripsSinceKm, ExpectedLitres = x.ExpectedLitres,
            ExpectedCostAed = x.ExpectedCostAed, VariancePct = j.VariancePct, EstimatedCardBalanceAed = j.EstimatedCardBalanceAed,
            OpenFlagsCount = x.OpenFlags, RequiresJustification = j.RequiresJustification,
            FuelInCarLitres = x.Account?.InCarLitres, WorkKmLeft = x.Account?.WorkKmLeft, NonWorkLitres = x.Account?.NonWorkLitres, NonWorkAed = x.Account?.NonWorkAed,
            Justification = justification?.Trim(), JustifiedUtc = hasText ? DateTime.UtcNow : null, SummaryText = j.SummaryText,
        };
        // v0.14.0: odometer-based statement replaces the old "fuel in the car" estimate for the decision
        var r0 = st.Result;
        req.StatementJson = System.Text.Json.JsonSerializer.Serialize(new { result = r0, lines = st.Lines, st.FromUtc, st.StartOdometerKm, st.LatestOdometerKm, st.Plate });
        req.UnexplainedLitres = r0.NeedsReview ? r0.UnexplainedLitres : 0;
        if (r0.OwedLitres > 0.5)
        {
            req.OwedLitres = r0.OwedLitres; req.OwedAed = r0.OwedAed;
            req.SettleMethod = settleMethod == "OwnFuel" ? "OwnFuel" : "ReduceTopUp";
        }
        // once the odometer statement has started it decides alone (the old 'fuel in the car' estimate is no longer used)
        var needsText = r0.Started ? r0.NeedsReview : j.RequiresJustification;
        req.RequiresJustification = needsText;
        if (r0.NeedsReview)
            db.Flags.Add(new Flag { EmployeeId = employeeId, TopUpRequestId = req.Id, Code = FlagCode.FuelNotExplainedByKm, Severity = FlagSeverity.Critical,
                Message = $"{r0.UnexplainedLitres:0.#} L of fuel bought is more than the km driven and one full tank can explain." });
        if (r0.OwedLitres > 0.5)
            db.Flags.Add(new Flag { EmployeeId = employeeId, TopUpRequestId = req.Id, Code = FlagCode.PersonalFuelOwed, Severity = FlagSeverity.Info,
                Message = $"{r0.OwedLitres:0.#} L ({r0.OwedAed:0.00} AED) of Tarahum fuel used for {r0.PersonalKm:0} personal km - " +
                          (req.SettleMethod == "OwnFuel" ? "will be covered by own fuel." : "taken off this top-up.") });
        db.TopUpRequests.Add(req);

        if (needsText && !hasText)
        {
            req.Status = TopUpStatus.PendingJustification;
            Note(req, employeeId, null, "Explanation needed",
                "Your top-up request is above the limits. Please add an explanation (and documents if you have them) so it can go to your manager.", $"/topups/{req.Id}");
        }
        else
        {
            if (r0.NeedsReview) { try { await ReviewAsync(req, ct); } catch { } }   // v0.17.16: Tarahum AI reviews straight away, explanation or not
            await SendToFirstStageAsync(req, ct);
        }

        audit.Log(employeeId, "TopUpRequested", nameof(TopUpRequest), req.Id, $"{req.RequestedAmountAed} AED, variance {req.VariancePct}%");
        return req;
    }

    /// <summary>Employee answers (first explanation, or a request for more information).</summary>
    public async Task AddJustificationAsync(TopUpRequest req, string text, CancellationToken ct = default)
    {
        try { await ReviewAsync(req, ct, text); } catch { }
        var stamp = $"[{DateTime.UtcNow.AddHours(4):dd MMM HH:mm}] ";
        req.Justification = string.IsNullOrWhiteSpace(req.Justification) ? text.Trim() : req.Justification + "\n\n" + stamp + text.Trim();
        req.JustifiedUtc = DateTime.UtcNow;
        req.UpdatedUtc = DateTime.UtcNow;

        if (req.Status == TopUpStatus.InfoRequested && req.InfoReturnStatus is TopUpStatus back)
        {
            req.Status = back;
            if (req.InfoRequestedById is Guid asker)
                Note(req, asker, null, "Employee replied", $"An explanation was added to the top-up request. It is back with you.", $"/topups/{req.Id}");
        }
        else await SendToFirstStageAsync(req, ct);

        req.InfoReturnStatus = null;
        audit.Log(req.EmployeeId, "TopUpJustified", nameof(TopUpRequest), req.Id);
    }

    /// <summary>v0.14.0: what procurement should load = requested amount minus Tarahum fuel used for personal km (if taken off).</summary>
    public static decimal LoadAed(TopUpRequest r) => Math.Max(0, r.RequestedAmountAed - (r.SettleMethod == "ReduceTopUp" ? r.OwedAed ?? 0 : 0));

    /// <summary>v0.14.0: Tarahum AI reads the explanation and the documents and writes a recommendation for the approvers.</summary>
    public async Task ReviewAsync(TopUpRequest req, CancellationToken ct = default, string? textOverride = null)
    {
        if ((req.UnexplainedLitres ?? 0) <= 0 && (req.OwedLitres ?? 0) <= 0 && !req.RequiresJustification) return;
        var docs = new List<(byte[], string, string)>();
        foreach (var f in files.DocFiles(req.Id).TakeLast(6))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".heic" => "image/heic", _ => "image/jpeg" };
            var bytes = await File.ReadAllBytesAsync(f, ct);
            if (bytes.Length < 12_000_000) docs.Add((bytes, mime, Path.GetFileName(f)));
        }
        var emp = await db.Employees.AsNoTracking().Where(e => e.Id == req.EmployeeId).Select(e => e.FullName).FirstAsync(ct);
        var receipts = await db.FuelReceipts.AsNoTracking().Where(r => r.EmployeeId == req.EmployeeId && r.ReceiptUtc >= req.PeriodStartUtc && r.Status != ReceiptStatus.Rejected)
            .OrderBy(r => r.ReceiptUtc).Select(r => new { r.ReceiptUtc, r.Litres, r.TotalAed, r.StationName, r.IsPersonal, r.OdometerKm }).ToListAsync(ct);
        var trips = await db.Trips.AsNoTracking().Where(t => t.EmployeeId == req.EmployeeId && t.StartUtc >= req.PeriodStartUtc)
            .OrderBy(t => t.StartUtc).Select(t => new { t.StartUtc, t.FinalDistanceKm, t.IsPersonal, t.Purpose, t.StartPlace, t.EndPlace }).Take(60).ToListAsync(ct);
        var facts = $"""
            Staff member: {emp}. Request: {req.RequestedAmountAed:0} AED top-up, made {req.CreatedUtc.AddHours(4):dd MMM yyyy HH:mm} (Dubai).
            Statement: {req.StatementJson}
            Fuel bills since {req.PeriodStartUtc.AddHours(4):dd MMM}: {string.Join("; ", receipts.Select(r => $"{r.ReceiptUtc.AddHours(4):dd MMM HH:mm} {r.Litres:0.#} L {r.TotalAed:0} AED {(r.IsPersonal ? "own" : "card")} {r.StationName} odo {r.OdometerKm}"))}
            Trips since then: {string.Join("; ", trips.Select(t => $"{t.StartUtc.AddHours(4):dd MMM HH:mm} {t.FinalDistanceKm:0.#} km {(t.IsPersonal ? "personal" : "work")} {t.Purpose} {t.StartPlace} -> {t.EndPlace}"))}
            """;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(45));
            var r = await ai.ReviewFuelExplanationAsync(facts, textOverride ?? req.Justification ?? "", docs, cts.Token);
            if (r is null) return;
            req.AiRecommendation = r.Recommendation; req.AiConfidence = r.Confidence;
            req.AiReasons = string.Join("\n", r.Reasons); req.AiAskFor = r.AskFor; req.AiReviewedUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { log.LogWarning(ex, "Tarahum AI review of top-up {Id} failed", req.Id); }
    }

    /// <summary>Which stage is waiting, and can this user act on it?</summary>
    public async Task<(bool can, string? why)> CanActAsync(TopUpRequest req, Guid userId, UserRole role, CancellationToken ct = default)
    {
        if (req.EmployeeId == userId) return (false, "You cannot act on your own request.");
        var admin = role is UserRole.Admin or UserRole.Developer;
        switch (req.Status)
        {
            case TopUpStatus.PendingApproval:
                var mgr = await db.Employees.AsNoTracking().Where(e => e.Id == req.EmployeeId).Select(e => e.ManagerId).FirstAsync(ct);
                return (admin || mgr == userId, "Waiting for the employee's direct manager.");
            case TopUpStatus.ManagerApproved:
                return (admin || role == UserRole.ProcurementManager, "Waiting for the procurement manager.");
            case TopUpStatus.Approved:
                return (admin || role is UserRole.Procurement or UserRole.ProcurementManager, "Waiting for procurement to process.");
            default:
                return (false, "This request is not waiting for a decision.");
        }
    }

    /// <summary>Direct manager / procurement manager decision.</summary>
    public async Task DecideAsync(TopUpRequest req, Guid userId, Action action, string? note, decimal? amount, CancellationToken ct = default)
    {
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == req.EmployeeId, ct);
        var actor = await db.Employees.AsNoTracking().Where(e => e.Id == userId).Select(e => e.FullName).FirstAsync(ct);
        var stage = req.Status;
        req.UpdatedUtc = DateTime.UtcNow;

        if (action == Action.RequestInfo)
        {
            req.InfoReturnStatus = stage;
            req.InfoRequestedById = userId; req.InfoRequestedUtc = DateTime.UtcNow; req.InfoRequestNote = note;
            req.Status = TopUpStatus.InfoRequested;
            Note(req, req.EmployeeId, null, "More information needed",
                $"{actor} asks: {note ?? "please add more explanation or documents"}. Open the request to reply or upload documents.", $"/topups/{req.Id}");
            audit.Log(userId, "TopUpInfoRequested", nameof(TopUpRequest), req.Id, note);
            return;
        }

        if (action == Action.Reject)
        {
            req.Status = TopUpStatus.Rejected;
            req.DecidedById = userId; req.DecidedUtc = DateTime.UtcNow; req.DecisionNote = note;
            Note(req, req.EmployeeId, null, "Top-up rejected", $"{actor} rejected your top-up request.{(note is null ? "" : " Reason: " + note)}", $"/topups/{req.Id}");
            audit.Log(userId, "TopUpRejected", nameof(TopUpRequest), req.Id, note);
            return;
        }

        if (amount is > 0) req.RequestedAmountAed = amount.Value;
        var actorRole = await db.Employees.AsNoTracking().Where(e => e.Id == userId).Select(e => e.Role).FirstAsync(ct);
        if (stage == TopUpStatus.PendingApproval && actorRole is UserRole.ProcurementManager or UserRole.Admin or UserRole.Developer)
        {
            // The direct manager is also the procurement manager: one approval covers both steps.
            req.ManagerById = userId; req.ManagerUtc = DateTime.UtcNow; req.ManagerNote = note;
            req.ProcurementManagerById = userId; req.ProcurementManagerUtc = DateTime.UtcNow;
            req.ProcurementManagerNote = "Same person as the direct manager - approved in one step.";
            req.Status = TopUpStatus.Approved;
            req.DecidedById = userId; req.DecidedUtc = DateTime.UtcNow; req.DecisionNote = note;
            Note(req, req.EmployeeId, null, "Top-up approved", $"Your top-up of {req.RequestedAmountAed:0} AED is fully approved. Procurement will load your card.", $"/topups/{req.Id}");
            Note(req, null, UserRole.Procurement, "Top-up ready to process",
                $"{emp.FullName}: {req.RequestedAmountAed:0} AED fully approved. Please load the card and mark it as processed.", $"/topups/{req.Id}");
        }
        else if (stage == TopUpStatus.PendingApproval && !await OtherProcurementManagerAsync(req.EmployeeId, userId, ct))
        {
            // The requester is the procurement manager (nobody approves their own request): the direct manager's approval is final.
            req.ManagerById = userId; req.ManagerUtc = DateTime.UtcNow; req.ManagerNote = note;
            req.ProcurementManagerNote = "Requested by the procurement manager - the direct manager's approval is final.";
            req.Status = TopUpStatus.Approved;
            req.DecidedById = userId; req.DecidedUtc = DateTime.UtcNow; req.DecisionNote = note;
            Note(req, req.EmployeeId, null, "Top-up approved", $"Your top-up of {req.RequestedAmountAed:0} AED is fully approved. Procurement will load your card.", $"/topups/{req.Id}");
            Note(req, null, UserRole.Procurement, "Top-up ready to process",
                $"{emp.FullName}: {req.RequestedAmountAed:0} AED fully approved. Please load the card and mark it as processed.", $"/topups/{req.Id}");
        }
        else if (stage == TopUpStatus.PendingApproval && LoadAed(req) <= 100)
        {
            // v0.14.0 (agreed 24 Dec 2026): up to 100 AED the direct manager's approval is final
            req.ManagerById = userId; req.ManagerUtc = DateTime.UtcNow; req.ManagerNote = note;
            req.ProcurementManagerNote = "100 AED or less - the direct manager's approval is final.";
            req.Status = TopUpStatus.Approved;
            req.DecidedById = userId; req.DecidedUtc = DateTime.UtcNow; req.DecisionNote = note;
            Note(req, req.EmployeeId, null, "Top-up approved", $"Your top-up of {LoadAed(req):0} AED is approved. Procurement will load your card.", $"/topups/{req.Id}");
            Note(req, null, UserRole.Procurement, "Top-up ready to process",
                $"{emp.FullName}: load {LoadAed(req):0} AED (approved by {actor}). Please load the card and mark it as processed.", $"/topups/{req.Id}");
        }
        else if (stage == TopUpStatus.PendingApproval)
        {
            req.ManagerById = userId; req.ManagerUtc = DateTime.UtcNow; req.ManagerNote = note;
            req.Status = TopUpStatus.ManagerApproved;
            Note(req, req.EmployeeId, null, "Approved by your manager", $"{actor} approved your top-up. It is now with the procurement manager.", $"/topups/{req.Id}");
            Note(req, null, UserRole.ProcurementManager, "Top-up waiting for your approval",
                $"{emp.FullName}: {req.RequestedAmountAed:0} AED, approved by {actor}.", $"/topups/{req.Id}");
        }
        else if (stage == TopUpStatus.ManagerApproved)
        {
            req.ProcurementManagerById = userId; req.ProcurementManagerUtc = DateTime.UtcNow; req.ProcurementManagerNote = note;
            req.Status = TopUpStatus.Approved;
            req.DecidedById = userId; req.DecidedUtc = DateTime.UtcNow; req.DecisionNote = note;
            Note(req, req.EmployeeId, null, "Top-up approved", $"Your top-up of {req.RequestedAmountAed:0} AED is fully approved. Procurement will load your card.", $"/topups/{req.Id}");
            Note(req, null, UserRole.Procurement, "Top-up ready to process",
                $"{emp.FullName}: {req.RequestedAmountAed:0} AED fully approved. Please load the card and mark it as processed.", $"/topups/{req.Id}");
        }
        audit.Log(userId, "TopUpApproved", nameof(TopUpRequest), req.Id, $"stage {stage}: {note}");
    }

    /// <summary>Procurement has loaded the card: records the top-up on the card and closes the request.</summary>
    public async Task CompleteAsync(TopUpRequest req, Guid userId, decimal amount, string? reference, string? note, CancellationToken ct = default)
    {
        db.CardTopUps.Add(new CardTopUp
        {
            FuelCardId = req.FuelCardId, EmployeeId = req.EmployeeId, AmountAed = amount,
            TopUpUtc = DateTime.UtcNow, TopUpRequestId = req.Id, RecordedById = userId,
            Notes = string.Join(" · ", new[] { string.IsNullOrWhiteSpace(reference) ? null : $"Ref: {reference.Trim()}", note }.Where(x => !string.IsNullOrWhiteSpace(x)))
        });
        req.Status = TopUpStatus.ToppedUp;
        req.UpdatedUtc = DateTime.UtcNow;
        // v0.14.0: Tarahum fuel used for personal km, taken off this top-up, is now paid back
        if (req.SettleMethod == "ReduceTopUp" && req.OwedLitres is double owedL && owedL > 0)
        {
            var car = await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId == req.EmployeeId && v.IsActive).OrderByDescending(v => v.UpdatedUtc).Select(v => v.Id).FirstOrDefaultAsync(ct);
            db.FuelSettlements.Add(new FuelSettlement { EmployeeId = req.EmployeeId, VehicleId = car, Litres = owedL, Aed = req.OwedAed ?? 0,
                Method = "ReduceTopUp", TopUpRequestId = req.Id, ById = userId, Note = $"Taken off the top-up (requested {req.RequestedAmountAed:0} AED)" });
        }
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == req.EmployeeId, ct);
        audit.Notify(req.EmployeeId, null, "Card loaded", $"{amount:0} AED has been loaded on your fuel card.", $"/topups/{req.Id}");
        if (emp.ManagerId is Guid m) audit.Notify(m, null, "Card loaded", $"{emp.FullName}'s card was loaded with {amount:0} AED.", $"/topups/{req.Id}");
        audit.Log(userId, "TopUpProcessed", nameof(TopUpRequest), req.Id, $"{amount} AED {reference}");
    }

    /// <summary>Is there a procurement manager who is neither the requester nor the person approving now?</summary>
    private Task<bool> OtherProcurementManagerAsync(Guid requesterId, Guid? approverId, CancellationToken ct) =>
        db.Employees.AnyAsync(e => e.IsActive && e.Role == UserRole.ProcurementManager && e.Id != requesterId && e.Id != approverId, ct);

    /// <summary>
    /// Requests that can never move on (waiting for the procurement manager, but the requester is the only one)
    /// go straight to procurement. Runs whenever the request list is opened.
    /// </summary>
    public async Task<int> RepairStuckAsync(CancellationToken ct = default)
    {
        var waiting = await db.TopUpRequests.Where(r => r.Status == TopUpStatus.ManagerApproved).ToListAsync(ct);
        var n = 0;
        foreach (var r in waiting)
        {
            if (await OtherProcurementManagerAsync(r.EmployeeId, null, ct)) continue;
            var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == r.EmployeeId, ct);
            r.Status = TopUpStatus.Approved;
            r.ProcurementManagerNote = "Requested by the procurement manager - the direct manager's approval is final.";
            r.DecidedUtc = DateTime.UtcNow; r.UpdatedUtc = DateTime.UtcNow;
            Note(r, r.EmployeeId, null, "Top-up approved", $"Your top-up of {r.RequestedAmountAed:0} AED is fully approved. Procurement will load your card.", $"/topups/{r.Id}");
            Note(r, null, UserRole.Procurement, "Top-up ready to process",
                $"{emp.FullName}: {r.RequestedAmountAed:0} AED fully approved. Please load the card and mark it as processed.", $"/topups/{r.Id}");
            n++;
        }
        if (n > 0) await db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>Goes to the direct manager, or straight to the procurement manager if the employee has no manager.</summary>
    /// <summary>Notification wording follows the request kind (top-up or fuel reimbursement).</summary>
    private void Note(TopUpRequest req, Guid? to, UserRole? role, string title, string body, string? link = null)
    {
        if (req.Kind == RequestKind.Reimbursement) { title = Re(title); body = Re(body); }
        audit.Notify(to, role, title, body, link);
    }

    private static string Re(string s) => s
        .Replace("Procurement will load your card.", "It will be paid with your next salary.")
        .Replace("Top-up", "Fuel reimbursement").Replace("top-up request", "fuel reimbursement claim")
        .Replace("your top-up", "your fuel reimbursement").Replace("top-up", "fuel reimbursement")
        .Replace(" requests ", " claims ");

    public async Task SendToFirstStageAsync(TopUpRequest req, CancellationToken ct)
    {
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == req.EmployeeId, ct);
        var body = req.Kind == RequestKind.Reimbursement
            ? $"{emp.FullName} claims {req.RequestedAmountAed:0.00} AED for fuel paid personally ({req.ClaimHistoryCount} earlier claim{(req.ClaimHistoryCount == 1 ? "" : "s")} in the last 12 months)."
            : $"{emp.FullName} requests {req.RequestedAmountAed:0} AED. " +
              (req.RequiresJustification ? "Above limits — explanation provided, please review." : "Within limits.");
        if (emp.ManagerId is Guid m)
        {
            req.Status = TopUpStatus.PendingApproval;
            Note(req, m, null, "Top-up waiting for your approval", body, $"/topups/{req.Id}");
        }
        else
        {
            req.Status = TopUpStatus.ManagerApproved;
            req.ManagerNote = "No direct manager set — sent straight to the procurement manager.";
            Note(req, null, UserRole.ProcurementManager, "Top-up waiting for your approval", body, $"/topups/{req.Id}");
        }
    }
}
