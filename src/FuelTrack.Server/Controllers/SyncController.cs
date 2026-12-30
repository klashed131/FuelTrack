using System.Text.Json;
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
/// Offline-first sync. The phone stores everything locally and pushes it here whenever it has
/// office Wi-Fi or internet. Every record carries an Id made on the phone, so pushing the same
/// data twice is safe (it is updated, never duplicated).
/// </summary>
[ApiController]
[Authorize]
[Route("api/sync")]
[RequestSizeLimit(50_000_000)]
public class SyncController(
    AppDbContext db, TripProcessor tripProcessor, ReceiptProcessor receiptProcessor,
    SettingsService settings, FileStorage files, AuditService audit) : ControllerBase
{
    /// <summary>Phone's position while a trip is running (about once a minute). Not stored in the database.</summary>
    [HttpPost("live")]
    public IActionResult Live([FromBody] LivePing p, [FromServices] LivePositions live)
    {
        if (p.Stop) live.Clear(User.UserId());
        else live.Set(new LivePosition(User.UserId(), p.TripId, p.Lat, p.Lng, p.SpeedKmh, DateTime.UtcNow));
        return NoContent();
    }

    [HttpPost("push")]
    public async Task<ActionResult<SyncPushResult>> Push(SyncPush push, CancellationToken ct)
    {
        var me = User.UserId();
        var errors = new List<string>();
        // v0.15: plus the Tarahum cars this person has had (taken with Take car), so their trips and bills are accepted
        var myVehicles = await db.Vehicles.Where(v => v.EmployeeId == me).Select(v => v.Id)
            .Union(db.VehicleCustodies.Where(c => c.EmployeeId == me).Select(c => c.VehicleId)).Distinct().ToListAsync(ct);
        var myCards = await db.FuelCards.Where(c => c.AssignedEmployeeId == me).Select(c => c.Id).ToListAsync(ct);

        // 1. Odometer readings first (trips refer to them)
        int readings = 0;
        foreach (var r in push.OdometerReadings ?? new())
        {
            if (!myVehicles.Contains(r.VehicleId)) { errors.Add($"Reading {r.Id}: vehicle not yours"); continue; }
            var e = await db.OdometerReadings.FirstOrDefaultAsync(x => x.Id == r.Id, ct);
            if (e is not null && e.EmployeeId != me) { errors.Add($"Reading {r.Id}: not yours"); continue; }
            if (e is null) { e = new OdometerReading { Id = r.Id, EmployeeId = me }; db.OdometerReadings.Add(e); }
            e.VehicleId = r.VehicleId; e.TripId = r.TripId; e.Kind = r.Kind; e.CapturedUtc = r.CapturedUtc;
            e.Lat = r.Lat; e.Lng = r.Lng; e.OcrValueKm = r.OcrValueKm; e.OcrConfidence = r.OcrConfidence;
            e.OcrCandidatesJson = r.OcrTexts is null ? null : JsonSerializer.Serialize(r.OcrTexts, SettingsService.Json);
            e.ExpectedValueKm = r.ExpectedValueKm; e.ConfirmedValueKm = r.ConfirmedValueKm;
            e.WasEdited = r.OcrValueKm is null || Math.Abs(r.OcrValueKm.Value - r.ConfirmedValueKm) > 0.5;
            if (files.Exists("odometer", e.Id)) e.PhotoPath = FileStorage.RelativePath("odometer", e.Id);
            e.UpdatedUtc = DateTime.UtcNow;
            readings++;
        }

        // 2. Trips
        int trips = 0;
        var finishedTrips = new List<Trip>();
        foreach (var t in push.Trips ?? new())
        {
            if (!myVehicles.Contains(t.VehicleId)) { errors.Add($"Trip {t.Id}: vehicle not yours"); continue; }
            var e = await db.Trips.FirstOrDefaultAsync(x => x.Id == t.Id, ct);
            if (e is not null && e.EmployeeId != me) { errors.Add($"Trip {t.Id}: not yours"); continue; }
            if (e is not null && e.ReviewStatus == ReviewStatus.Reviewed) continue; // locked after review
            if (e is null) { e = new Trip { Id = t.Id, EmployeeId = me }; db.Trips.Add(e); }
            e.VehicleId = t.VehicleId; e.Purpose = t.Purpose; e.ClientOrProject = t.ClientOrProject; e.Status = t.Status;
            e.StartUtc = t.StartUtc; e.EndUtc = t.EndUtc; e.StartLat = t.StartLat; e.StartLng = t.StartLng; e.StartPlace = t.StartPlace;
            e.EndLat = t.EndLat; e.EndLng = t.EndLng; e.EndPlace = t.EndPlace;
            e.StartOdometerReadingId = t.StartOdometerReadingId; e.EndOdometerReadingId = t.EndOdometerReadingId;
            e.IdleAlertsCount = t.IdleAlertsCount; e.MockLocationDetected = e.MockLocationDetected || t.MockLocationDetected;
            e.IsPersonal = t.IsPersonal; e.StartedFromHome = t.StartedFromHome; e.EndedAtHome = t.EndedAtHome;
            e.AwayChoice = t.AwayChoice is "ToTarahum" or "WorkPlace" or "NotWork" ? t.AwayChoice : null;
            if (!string.IsNullOrWhiteSpace(t.Destination)) e.Destination = t.Destination.Trim();
            e.UpdatedUtc = DateTime.UtcNow;
            if (t.Status is TripStatus.Completed or TripStatus.AutoEnded) finishedTrips.Add(e);
            trips++;
        }
        await db.SaveChangesAsync(ct);

        // 3. Stops
        int stops = 0;
        var myTripIds = (push.Stops ?? new()).Select(s => s.TripId)
            .Concat((push.GpsPoints ?? new()).Select(p => p.TripId)).Distinct().ToList();
        var ownedTrips = await db.Trips.Where(t => myTripIds.Contains(t.Id) && t.EmployeeId == me).Select(t => t.Id).ToListAsync(ct);
        foreach (var s in push.Stops ?? new())
        {
            if (!ownedTrips.Contains(s.TripId)) continue;
            var e = await db.TripStops.FirstOrDefaultAsync(x => x.Id == s.Id, ct);
            if (e is null) { e = new TripStop { Id = s.Id, TripId = s.TripId }; db.TripStops.Add(e); }
            e.Lat = s.Lat; e.Lng = s.Lng; e.PlaceName = s.PlaceName; e.ArrivedUtc = s.ArrivedUtc; e.LeftUtc = s.LeftUtc; e.Note = s.Note;
            stops++;
        }

        // 4. GPS points (bulk; skip ones already stored)
        int points = 0;
        foreach (var grp in (push.GpsPoints ?? new()).Where(p => ownedTrips.Contains(p.TripId)).GroupBy(p => p.TripId))
        {
            var times = grp.Select(p => p.T).ToList();
            var existing = (await db.GpsPoints.Where(p => p.TripId == grp.Key && times.Contains(p.TimestampUtc))
                .Select(p => p.TimestampUtc).ToListAsync(ct)).ToHashSet();
            foreach (var p in grp.DistinctBy(p => p.T).Where(p => !existing.Contains(p.T)))
            {
                db.GpsPoints.Add(new GpsPoint
                {
                    TripId = p.TripId, TimestampUtc = p.T, Lat = p.Lat, Lng = p.Lng,
                    AccuracyM = p.Acc, SpeedKmh = p.Speed, IsMock = p.Mock
                });
                points++;
            }
        }

        // v0.17.1: a finished trip whose GPS points (or stops) arrive in a later upload - long trips, weak signal, roaming - is
        // calculated again now, instead of keeping the empty result it got when it arrived without them
        var lateIds = (push.GpsPoints ?? new()).Select(p => p.TripId).Concat((push.Stops ?? new()).Select(x => x.TripId))
            .Where(ownedTrips.Contains).Distinct().Where(id => finishedTrips.All(f => f.Id != id)).ToList();
        if (lateIds.Count > 0)
            finishedTrips.AddRange(await db.Trips.Where(t => lateIds.Contains(t.Id) && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)
                && t.ReviewStatus != ReviewStatus.Reviewed).ToListAsync(ct));

        // 5. Receipts
        int receiptCount = 0;
        var newReceipts = new List<FuelReceipt>();
        foreach (var r in push.Receipts ?? new())
        {
            if (!myVehicles.Contains(r.VehicleId)) { errors.Add($"Receipt {r.Id}: vehicle not yours"); continue; }
            if (r.FuelCardId is Guid c && !myCards.Contains(c)) { errors.Add($"Receipt {r.Id}: card not assigned to you"); continue; }
            var e = await db.FuelReceipts.FirstOrDefaultAsync(x => x.Id == r.Id, ct);
            if (e is not null && e.EmployeeId != me) { errors.Add($"Receipt {r.Id}: not yours"); continue; }
            if (e is not null && e.Status != ReceiptStatus.Submitted) continue; // locked after review
            if (e is null) { e = new FuelReceipt { Id = r.Id, EmployeeId = me }; db.FuelReceipts.Add(e); }
            e.VehicleId = r.VehicleId;
            e.FuelCardId = r.FuelCardId ?? (myCards.Count == 1 ? (Guid?)myCards[0] : null);
            e.ReceiptNumber = r.ReceiptNumber?.Trim(); e.StationName = r.StationName?.Trim(); e.ReceiptUtc = r.ReceiptUtc;
            e.FuelGrade = r.FuelGrade; e.Litres = r.Litres; e.PricePerLitre = r.PricePerLitre; e.TotalAed = r.TotalAed;
            e.IsFullTank = r.IsFullTank; e.OdometerKm = r.OdometerKm; e.UploadLat = r.UploadLat; e.UploadLng = r.UploadLng;
            e.OcrRawText = r.OcrRawText; e.WasEdited = r.WasEdited;
            // v0.12 (point 38): paid from the employee's own pocket; not linked to the Tarahum card
            e.IsPersonal = r.IsPersonal;
            if (e.IsPersonal) e.FuelCardId = null;
            if (files.Exists("receipt", e.Id)) e.PhotoPath = FileStorage.RelativePath("receipt", e.Id);
            e.UpdatedUtc = DateTime.UtcNow;
            newReceipts.Add(e);
            receiptCount++;
        }
        await db.SaveChangesAsync(ct);

        // 6. Calculate + flag
        var tripResults = new List<TripResultDto>();
        foreach (var t in finishedTrips)
        {
            List<Flag> flags;
            try { flags = await tripProcessor.ProcessAsync(t, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {   // v0.13.5: the trip is saved; its calculation is retried later instead of blocking the upload
                errors.Add($"Trip {t.Id}: saved, calculation will be retried ({ex.GetBaseException().Message})");
                db.ChangeTracker.Clear();
                await HttpContext.RequestServices.GetRequiredService<ProblemLog>().ReportAsync($"trip-calc:{t.Id}", "Trips",
                    $"Trip {t.StartUtc.AddHours(4):dd MMM HH:mm} could not be calculated", ProblemLog.Detail(ex), $"#/trips?id={t.Id}", "Error");   // v0.15
                continue;
            }
            tripResults.Add(new TripResultDto(t.Id, t.FinalDistanceKm, t.DistanceSource, t.EstimatedLitres, t.EstimatedCostAed, t.ReviewStatus,
                flags.Select(f => new FlagDto(f.Id, f.Code, f.Severity, f.Message, f.Status, f.TripId, f.ReceiptId, f.CreatedUtc)).ToList()));
        }
        foreach (var r in newReceipts)
        {
            try { await receiptProcessor.ProcessAsync(r, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {   // v0.13.5: the bill is saved; its checks are retried later instead of blocking the upload
                errors.Add($"Bill {r.Id}: saved, checks will be retried ({ex.GetBaseException().Message})");
                db.ChangeTracker.Clear();
            }
        }

        // 7. Device record
        var dev = await db.DeviceSyncs.FirstOrDefaultAsync(d => d.EmployeeId == me && d.DeviceId == push.DeviceId, ct);
        if (dev is null) { dev = new DeviceSync { EmployeeId = me, DeviceId = push.DeviceId }; db.DeviceSyncs.Add(dev); }
        dev.Platform = push.Platform; dev.AppVersion = push.AppVersion; dev.LastSyncUtc = DateTime.UtcNow;

        audit.Log(me, "SyncPush", "Sync", push.DeviceId, $"trips {trips}, points {points}, readings {readings}, receipts {receiptCount}");
        await db.SaveChangesAsync(ct);

        // Tell the employee (and their manager) that the data arrived and was checked
        var syncMessage = (string?)null;
        if (finishedTrips.Count > 0 || newReceipts.Count > 0)
        {
            var s = await settings.GetAsync();
            var tripIdsDone = finishedTrips.Select(t => t.Id).ToList();
            var receiptIdsDone = newReceipts.Select(r => r.Id).ToList();
            var toCheck = await db.Flags.CountAsync(f => f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info &&
                ((f.TripId != null && tripIdsDone.Contains(f.TripId.Value)) || (f.ReceiptId != null && receiptIdsDone.Contains(f.ReceiptId.Value))), ct);
            var km = finishedTrips.Sum(t => t.FinalDistanceKm ?? 0);
            var parts = new List<string>();
            if (finishedTrips.Count > 0) parts.Add($"{finishedTrips.Count} trip{(finishedTrips.Count == 1 ? "" : "s")} ({km:0.#} km)");
            if (newReceipts.Count > 0) parts.Add($"{newReceipts.Count} fuel bill{(newReceipts.Count == 1 ? "" : "s")}");
            syncMessage = $"Received {string.Join(" and ", parts)}. " + (toCheck == 0 ? "Everything checked OK." : $"{toCheck} item{(toCheck == 1 ? "" : "s")} need checking.");
            audit.Notify(me, null, "Data received", syncMessage);
            var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == me, ct);
            if (s.NotifyManagersOnSync && emp.ManagerId is Guid mgr)
                audit.Notify(mgr, null, $"{emp.FullName} synced", syncMessage, toCheck > 0 ? $"/findings?emp={me}" : $"/driver/{me}");
            await db.SaveChangesAsync(ct);
        }

        // Photos the server still doesn't have → the phone uploads them next
        var readingIds = (push.OdometerReadings ?? new()).Select(r => r.Id);
        var receiptIds = (push.Receipts ?? new()).Select(r => r.Id);
        var needed = readingIds.Where(id => !files.Exists("odometer", id))
            .Concat(receiptIds.Where(id => !files.Exists("receipt", id))).ToList();

        return new SyncPushResult(DateTime.UtcNow, trips, stops, points, readings, receiptCount, tripResults, needed, errors, syncMessage);
    }

    [HttpGet("pull")]
    public async Task<ActionResult<SyncPull>> Pull(CancellationToken ct)
    {
        var me = User.UserId();
        var s = await settings.GetAsync();
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == me, ct);

        var vehicles = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.EmployeeId == me
                || db.VehicleCustodies.Any(c => c.VehicleId == v.Id && c.EmployeeId == me && c.ReturnedUtc == null)))   // v0.15: a Tarahum car taken now
            .Select(v => new VehicleDto(v.Id, v.PlateNumber, v.Make, v.Model, v.Year, v.FuelGrade, v.TankCapacityLitres,
                v.RatedLPer100Km, v.LearnedLPer100Km, v.LastOdometerKm, v.OdometerDisplayType, v.OdometerDigitCount,
                v.OdoRegionX, v.OdoRegionY, v.OdoRegionW, v.OdoRegionH, v.OdometerReferencePhoto != null,
                Math.Round(v.RatedLPer100Km * v.CityFactor, 2),
                v.FigureSourceNote ?? (v.StartingFigureSource == "catalog" ? "Maker's figure from the car list" : v.StartingFigureSource == "engine size" ? "Estimate from engine size" : null),
                v.CityFactor, v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool" ? v.Ownership : "Personal"))
            .ToListAsync(ct);

        var cards = new List<CardDto>();
        foreach (var c in await db.FuelCards.AsNoTracking().Where(c => c.AssignedEmployeeId == me && c.IsActive).ToListAsync(ct))
        {
            var topUps = await db.CardTopUps.Where(t => t.FuelCardId == c.Id).SumAsync(t => (decimal?)t.AmountAed, ct) ?? 0;
            var spent = await db.FuelReceipts.Where(r => r.FuelCardId == c.Id && r.Status != ReceiptStatus.Rejected && !r.IsPersonal).SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;
            cards.Add(new CardDto(c.Id, c.Provider, c.CardLast4, c.Label, c.StandardTopUpAed, Math.Max(0, topUps - spent)));
        }

        var month = PriceService.UaeMonth(DateTime.UtcNow);
        var priceRows = await db.FuelPrices.AsNoTracking().Where(p => p.Month <= month)
            .OrderByDescending(p => p.Month).Take(12).ToListAsync(ct);
        var current = priceRows.GroupBy(p => p.Grade).Select(g => g.First()).Select(p => new PriceDto(p.Month, p.Grade, p.PriceAed)).ToList();

        var since = DateTime.UtcNow.AddDays(-30);
        var recent = await db.Trips.AsNoTracking().Where(t => t.EmployeeId == me && t.StartUtc >= since)
            .OrderByDescending(t => t.StartUtc).Take(100).ToListAsync(ct);
        var recentIds = recent.Select(t => t.Id).ToList();
        var flags = await db.Flags.AsNoTracking().Where(f => f.TripId != null && recentIds.Contains(f.TripId.Value)).ToListAsync(ct);
        var tripDtos = recent.Select(t => new TripResultDto(t.Id, t.FinalDistanceKm, t.DistanceSource, t.EstimatedLitres, t.EstimatedCostAed, t.ReviewStatus,
            flags.Where(f => f.TripId == t.Id).Select(f => new FlagDto(f.Id, f.Code, f.Severity, f.Message, f.Status, f.TripId, f.ReceiptId, f.CreatedUtc)).ToList())).ToList();

        var notes = await db.Notifications.AsNoTracking().Where(n => n.RecipientId == me && !n.IsRead)
            .OrderByDescending(n => n.CreatedUtc).Take(50)
            .Select(n => new NotificationDto(n.Id, n.Title, n.Body, n.Link, n.IsRead, n.CreatedUtc)).ToListAsync(ct);

        return new SyncPull(DateTime.UtcNow,
            new MeDto(emp.Id, emp.EmployeeNo, emp.FullName, emp.Role, emp.Department, emp.MustChangePassword, emp.IsDriver, emp.IsSuperUser || emp.Role == UserRole.Developer, emp.LocationConsentUtc, emp.FleetRole, emp.IsVehicleInspector),
            vehicles, cards, current, new AppConfigDto(s.IdleAlertMinutes, s.OdometerGpsTolerancePct, s.ServerAddresses),
            tripDtos, notes);
    }
}
