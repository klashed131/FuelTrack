// Tarahum AI checks (v0.13, agreed with Faraz Moula on 20 Dec 2026). Runs on the server every 2 minutes, so nobody waits:
//  - odometer photos (staff trips and fleet days): Tarahum AI reads the odometer itself; a different number or a photo of a
//    screen / printout becomes a finding for the office (the driver is never asked anything);
//  - fuel bills: Tarahum AI reads the bill; litres or total different from what was saved, or not a fuel receipt -> finding;
//  - car registration cards: plate different from the car's plate -> finding; a missing model year is filled in.
// When the free Gemini limit is reached the round stops and continues later. Nothing here blocks the app.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class AiChecksService(IServiceScopeFactory scopes, ILogger<AiChecksService> log) : BackgroundService
{
    private static DateTime lastDup = DateTime.MinValue;
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Tarahum AI checks failed"); }
            await Task.Delay(TimeSpan.FromMinutes(2), stop);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var ai = sp.GetRequiredService<AiService>();
        var files = sp.GetRequiredService<FileStorage>();
        await RevalueOnceAsync(sp, db, ct);
        if (!await db.AppSettings.AnyAsync(x => x.Key == "Maint.AiRejects.v0.13.50", ct))
        {
            await sp.GetRequiredService<FleetCollectionService>().UndoAiRejectsAsync(ct);
            db.AppSettings.Add(new AppSetting { Key = "Maint.AiRejects.v0.13.50", Value = DateTime.UtcNow.ToString("o") });
            await db.SaveChangesAsync(ct);
        }
        await RecalcFleetKmOnceAsync(sp, db, ct);
        // v0.14.5: trips whose calculation failed at upload (e.g. a lookup was down) are worked out again, every 10 minutes
        if (DateTime.UtcNow - lastTripRetry > TimeSpan.FromMinutes(10))
        {
            lastTripRetry = DateTime.UtcNow;
            await RetryTripsAsync(sp, db, ct);
        }
        if (!await db.AppSettings.AnyAsync(x => x.Key == "Maint.OdoAi.v0.13.7", ct))
        {
            foreach (var d in await db.FleetDays.Where(d => d.AiStartStatus == "Suspicious" || d.AiEndStatus == "Suspicious" || d.AiStartStatus == "Unreadable" || d.AiEndStatus == "Unreadable").ToListAsync(ct))
            {
                if (d.AiStartStatus is "Suspicious" or "Unreadable") d.AiStartStatus = null;
                if (d.AiEndStatus is "Suspicious" or "Unreadable") d.AiEndStatus = null;
            }
            db.AppSettings.Add(new AppSetting { Key = "Maint.OdoAi.v0.13.7", Value = DateTime.UtcNow.ToString("o") });
            await db.SaveChangesAsync(ct);
        }
        // v0.13.25: odometer photos flagged while only weaker free models answered are checked once more by the stronger model
        if (!await db.AppSettings.AnyAsync(x => x.Key == "Maint.OdoAi.v0.13.25", ct))
        {
            var recent = DateTime.UtcNow.AddDays(-14);
            foreach (var d in await db.FleetDays.Where(d => d.CreatedUtc > recent && (d.AiStartStatus == "Suspicious" || d.AiEndStatus == "Suspicious")).ToListAsync(ct))
            {
                if (d.AiStartStatus == "Suspicious") d.AiStartStatus = null;
                if (d.AiEndStatus == "Suspicious") d.AiEndStatus = null;
            }
            db.AppSettings.Add(new AppSetting { Key = "Maint.OdoAi.v0.13.25", Value = DateTime.UtcNow.ToString("o") });
            await db.SaveChangesAsync(ct);
        }
        // v0.13.42: duplicate donor requests archived, and archived ones older than 30 days deleted (once a day)
        if (DateTime.UtcNow - lastDup > TimeSpan.FromHours(20))
        {
            lastDup = DateTime.UtcNow;
            try { await FleetDuplicates.ArchiveExactAsync(db, ct); await FleetDuplicates.PurgeAsync(db, ct); }
            catch (Exception ex) { log.LogWarning(ex, "Duplicate donor clean-up failed"); }
        }
        // v0.13.32: item values of the last 30 days worked out again with the used-value limits (artificial plants were too high)
        if (!await db.AppSettings.AnyAsync(x => x.Key == "Maint.Revalue.v0.13.32", ct))
        {
            var from = DateTime.UtcNow.AddDays(-30);
            var dayIds = await db.FleetDays.Where(d => d.StartUtc > from).Select(d => d.Id).ToListAsync(ct);
            var items = await db.FleetItems.Where(i => i.AiJson != null && !i.ValueEditedByUser && i.DayId != null && dayIds.Contains(i.DayId.Value)).ToListAsync(ct);
            foreach (var i in items) FleetCollectionService.SetValue(i);
            db.AppSettings.Add(new AppSetting { Key = "Maint.Revalue.v0.13.32", Value = DateTime.UtcNow.ToString("o") });
            await db.SaveChangesAsync(ct);
            var rep = sp.GetRequiredService<FleetReportService>();
            foreach (var d in items.Select(i => i.DayId).OfType<Guid>().Distinct())
                if (await db.FleetDays.AnyAsync(x => x.Id == d && x.Status == FleetDayStatus.Completed, ct))
                    try { await rep.RefreshAsync(d, ct); } catch (Exception ex) { log.LogWarning(ex, "Report refresh after re-value failed"); }
        }
        if (!await ai.VisionReadyAsync(ct)) return;
        // v0.13.21: someone is using the live camera - these checks wait so the camera keeps the free Gemini limits
        if (DateTime.UtcNow < AiService.CameraActiveUntil) return;
        var since = DateTime.UtcNow.AddDays(-14);

        // 0. v0.13.29: item photos not recognised yet are read by themselves (only when there are any; 3 tries, then skipped for good)
        try
        {
            var fleet = sp.GetRequiredService<FleetCollectionService>();
            var dayIds = await db.FleetItems.Where(i => i.AiJson == null && !i.AiGaveUp && i.PhotoPath != null && !i.ValueEditedByUser)
                .Select(i => i.DayId).Distinct().ToListAsync(ct);
            if (dayIds.Count > 0 && await fleet.AutoRecogniseAsync(ct) > 0)
            {
                var rep = sp.GetRequiredService<FleetReportService>();
                foreach (var d in dayIds.OfType<Guid>())
                    if (await db.FleetDays.AnyAsync(x => x.Id == d && x.Status == FleetDayStatus.Completed, ct))
                        try { await rep.RefreshAsync(d, ct); } catch (Exception ex) { log.LogWarning(ex, "Report refresh after recognition failed"); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Automatic item recognition failed"); }

        // 1. staff odometer photos
        var readings = await db.OdometerReadings.Where(r => r.AiStatus == null && r.PhotoPath != null && r.CreatedUtc > since)
            .OrderByDescending(r => r.CreatedUtc).Take(8).ToListAsync(ct);
        foreach (var r in readings)
        {
            var bytes = Read(files, r.PhotoPath);
            if (bytes is null) { r.AiStatus = "Unreadable"; r.AiNote = "photo file missing"; continue; }
            var res = await ai.ReadOdometerAsync(bytes, null, ct);
            if (res is null) { await db.SaveChangesAsync(ct); return; }   // limit reached / AI not answering: later
            r.AiValueKm = res.Km; r.AiNote = res.Note;
            r.AiStatus = res.Status == "Read" ? (Math.Abs(res.Km!.Value - r.ConfirmedValueKm) <= 1 ? "Match" : "Differs") : res.Status;
            if (r.AiStatus is "Differs" or "Suspicious" or "NoOdometer")
                db.Flags.Add(new Flag
                {
                    EmployeeId = r.EmployeeId, TripId = r.TripId,
                    Code = r.AiStatus == "Differs" ? FlagCode.AiOdometerDiffers : FlagCode.AiPhotoSuspicious, Severity = FlagSeverity.Warning,
                    Message = r.AiStatus == "Differs"
                        ? $"Tarahum AI reads {res.Km:N0} km on the odometer photo ({r.Kind}); {r.ConfirmedValueKm:N0} km was saved. Check the photo."
                        : r.AiStatus == "NoOdometer"
                        ? $"Tarahum AI: the odometer photo ({r.Kind}) does not show an odometer; {r.ConfirmedValueKm:N0} km was typed by hand. {res.Note}"   // v0.15
                        : $"Tarahum AI: the odometer photo ({r.Kind}) looks like a photo of a screen or printout, not a real dashboard. {res.Note}",
                });
            await db.SaveChangesAsync(ct);
        }

        // 2. fleet day odometer photos (out / in)
        var days = await db.FleetDays.Where(d => d.StartUtc > since &&
                ((d.StartPhotoPath != null && d.AiStartStatus == null) || (d.EndPhotoPath != null && d.EndOdometerKm != null && d.AiEndStatus == null)))
            .OrderByDescending(d => d.StartUtc).Take(6).ToListAsync(ct);
        foreach (var d in days)
        {
            var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
            foreach (var start in new[] { true, false })
            {
                var path = start ? d.StartPhotoPath : d.EndPhotoPath;
                var saved = start ? d.StartOdometerKm : d.EndOdometerKm;
                if (path is null || saved is null || (start ? d.AiStartStatus : d.AiEndStatus) is not null) continue;
                var bytes = Read(files, path);
                string status; double? km = null; string? note = null;
                if (bytes is null) status = "Unreadable";
                else
                {
                    var res = await ai.ReadOdometerAsync(bytes, v?.OdometerDigitCount, ct);
                    if (res is null) { await db.SaveChangesAsync(ct); return; }
                    km = res.Km; note = res.Note;
                    status = res.Status == "Read" ? (Math.Abs(res.Km!.Value - saved.Value) <= 1 ? "Match" : "Differs") : res.Status;
                }
                if (start) { d.AiStartKm = km; d.AiStartStatus = status; } else { d.AiEndKm = km; d.AiEndStatus = status; }
                // v0.13.7: the day's km and fuel use Tarahum AI's reading when the saved numbers don't make sense together
                if (d.Status == FleetDayStatus.Completed) await sp.GetRequiredService<FleetCollectionService>().RecalcDayFuelAsync(d, ct);
                if (status is "Differs" or "Suspicious")
                    db.Flags.Add(new Flag
                    {
                        EmployeeId = d.DriverId, Code = status == "Differs" ? FlagCode.AiOdometerDiffers : FlagCode.AiPhotoSuspicious, Severity = FlagSeverity.Warning,
                        Message = status == "Differs"
                            ? $"Fleet {v?.PlateNo} {d.StartUtc.AddHours(4):dd MMM}: Tarahum AI reads {km:N0} km on the odometer photo {(start ? "out" : "in")}; {saved:N0} km was saved."
                            : $"Fleet {v?.PlateNo} {d.StartUtc.AddHours(4):dd MMM}: the odometer photo {(start ? "out" : "in")} looks like a photo of a screen or printout. {note}",
                    });
                await db.SaveChangesAsync(ct);
            }
        }

        // 3. fuel bills
        var bills = await db.FuelReceipts.Where(b => b.AiStatus == null && b.PhotoPath != null && b.CreatedUtc > since && b.Status != ReceiptStatus.Rejected)
            .OrderByDescending(b => b.CreatedUtc).Take(6).ToListAsync(ct);
        foreach (var b in bills)
        {
            var bytes = Read(files, b.PhotoPath);
            if (bytes is null) { b.AiStatus = "Unreadable"; continue; }
            var res = await ai.ReadFuelReceiptAsync(bytes, ct);
            if (res is null) { await db.SaveChangesAsync(ct); return; }
            b.AiJson = JsonSerializer.Serialize(res);
            var diffs = new List<string>();
            if (res.Litres is double l && b.Litres > 0 && Math.Abs(l - b.Litres) > Math.Max(0.2, b.Litres * 0.02)) diffs.Add($"litres {l:0.##} (saved {b.Litres:0.##})");
            if (res.TotalAed is decimal t && b.TotalAed > 0 && Math.Abs(t - b.TotalAed) > 1) diffs.Add($"total AED {t:0.00} (saved {b.TotalAed:0.00})");
            b.AiStatus = !res.IsFuelReceipt ? "NotFuelReceipt" : diffs.Count > 0 ? "Differs" : res.Litres is null && res.TotalAed is null ? "Unreadable" : "Match";
            if (b.AiStatus is "NotFuelReceipt" or "Differs")
                db.Flags.Add(new Flag
                {
                    EmployeeId = b.EmployeeId, ReceiptId = b.Id, Severity = FlagSeverity.Warning,
                    Code = b.AiStatus == "Differs" ? FlagCode.AiReceiptDiffers : FlagCode.AiNotFuelReceipt,
                    Message = b.AiStatus == "Differs" ? $"Tarahum AI reads on the bill photo: {string.Join(", ", diffs)}."
                        : $"Tarahum AI: this photo does not look like a fuel receipt. {res.Note}",
                });
            await db.SaveChangesAsync(ct);
        }

        // 4. car registration cards (once per card)
        var cars = await db.Vehicles.Where(v => v.RegistrationCardPath != null && v.RegistrationCardUtc > since).ToListAsync(ct);
        foreach (var car in cars)
        {
            var key = $"Ai.Registration.{car.Id}.{car.RegistrationCardUtc:yyyyMMddHHmmss}";
            if (await db.AppSettings.AnyAsync(x => x.Key == key, ct)) continue;
            byte[]? bytes = null;
            try { if (File.Exists(car.RegistrationCardPath)) bytes = await File.ReadAllBytesAsync(car.RegistrationCardPath!, ct); } catch { }
            bytes ??= Read(files, car.RegistrationCardPath);
            if (bytes is null) continue;
            var res = await ai.ReadRegistrationAsync(bytes, ct);
            if (res is null) return;
            static string Norm(string? p) => new string((p ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var plateOk = res.PlateNo is null || Norm(res.PlateNo).EndsWith(new string(Norm(car.PlateNumber).Where(char.IsDigit).ToArray()), StringComparison.Ordinal);
            if (!plateOk && car.EmployeeId is Guid e1)
                db.Flags.Add(new Flag
                {
                    EmployeeId = e1, Code = FlagCode.AiRegistrationDiffers, Severity = FlagSeverity.Warning,
                    Message = $"Tarahum AI reads plate {res.PlateNo} ({res.Make} {res.Model} {res.Year}) on the registration card; the car is saved as {car.PlateNumber}.",
                });
            if (car.Year is null && res.Year is int y && y > 1980 && y <= DateTime.UtcNow.Year + 1) car.Year = y;
            // v0.15 (agreed 24 Dec 2026): the owner on the Mulkiya against the car type chosen
            if (res.OwnedByTarahum is bool ownT)
            {
                car.RegisteredOwner = ownT ? "Tarahum" : "Other";
                var saysT = CarCustodyService.IsTarahum(car);
                if (ownT != saysT && car.EmployeeId is Guid e2)
                    db.Flags.Add(new Flag
                    {
                        EmployeeId = e2, Code = FlagCode.AiRegistrationDiffers, Severity = FlagSeverity.Warning,
                        Message = ownT ? $"Tarahum AI: the registration card of {car.PlateNumber} shows Tarahum as the owner, but the car is saved as a personal car."
                                       : $"Tarahum AI: {car.PlateNumber} is saved as a Tarahum car, but the registration card shows another owner.",
                    });
            }
            db.AppSettings.Add(new AppSetting { Key = key, Value = JsonSerializer.Serialize(res) });
            await db.SaveChangesAsync(ct);
        }

        if (DateTime.UtcNow < AiService.CameraActiveUntil) return;
        // 5. v0.13.10: item prices checked online (today's UAE new and used prices), a few at a time; reports refreshed
        await ai.GetSettingsAsync(ct);   // loads the valuation %
        var itemSince = DateTime.UtcNow.AddDays(-120);
        var toPrice = (await db.FleetItems.Where(i => i.CreatedUtc > itemSince && !i.ValueEditedByUser && i.AiJson != null
                && i.Condition != ItemCondition.Rejected && !i.AiJson.Contains("\"PriceChecked\":true"))
            .OrderByDescending(i => i.CreatedUtc).Take(4).ToListAsync(ct));
        var touchedDays = new HashSet<Guid>();
        foreach (var i in toPrice)
        {
            ItemGroup? g = null;
            try { g = JsonSerializer.Deserialize<ItemGroup>(i.AiJson!); } catch { }
            if (g is null || g.Category is "Item") continue;
            g = g with { Description = i.Description, Brand = i.Brand };
            var p = await ai.PriceCheckAsync(g, i.Condition.ToString(), i.AiScore, ct, Read(files, i.PhotoPath));
            if (p is null) { await db.SaveChangesAsync(ct); break; }
            FleetCollectionService.ApplyPriceCheck(i, p);
            if (i.DayId is Guid dd) touchedDays.Add(dd);
            await db.SaveChangesAsync(ct);
        }
        var reports = sp.GetRequiredService<FleetReportService>();
        foreach (var dd in touchedDays) await reports.RefreshAsync(dd, ct);
    }

    /// <summary>Once after upgrading to 0.13.3: item values recalculated with the fair-market shares (New 90%, Excellent 75%, Good 60%);
    /// electrical items not yet tested count 0 until tested. Items whose value was typed by hand are kept.</summary>
    private static async Task RevalueOnceAsync(IServiceProvider sp, AppDbContext db, CancellationToken ct)
    {
        const string key = "Maint.Revalue.v0.13.3";
        if (await db.AppSettings.AnyAsync(x => x.Key == key, ct)) return;
        await sp.GetRequiredService<AiService>().GetSettingsAsync(ct);   // loads the valuation %
        var since = DateTime.UtcNow.AddDays(-120);
        var items = await db.FleetItems.Where(i => i.CreatedUtc > since && !i.ValueEditedByUser).ToListAsync(ct);
        foreach (var i in items)
        {
            if (i.WorkingStatus is null)
            {
                bool? el = null;
                try { if (i.AiJson != null) el = JsonSerializer.Deserialize<ItemGroup>(i.AiJson)?.Electrical; } catch { }
                FleetCollectionService.SetElectrical(i, el);
            }
            FleetCollectionService.SetValue(i);
        }
        db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
        await db.SaveChangesAsync(ct);
        var reports = sp.GetRequiredService<FleetReportService>();
        foreach (var d in items.Where(i => i.DayId != null).Select(i => i.DayId!.Value).Distinct().Take(40))
            await reports.RefreshAsync(d, ct);
    }

    /// <summary>Once after upgrading to 0.13.6: km and fuel of every finished working day worked out again from that day's own
    /// readings only (impossible odometer readings fall back to Tarahum AI's photo reading or the GPS km); reports refreshed.</summary>
    private DateTime lastTripRetry = DateTime.MinValue;

    /// <summary>A finished trip with odometer readings but no odometer figures was never calculated: calculate it now.</summary>
    private async Task RetryTripsAsync(IServiceProvider sp, AppDbContext db, CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-60);
        var ids = await db.Trips.AsNoTracking()
            .Where(t => (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded) && t.StartUtc > since
                && t.ReviewStatus != ReviewStatus.Reviewed && t.StartOdometerReadingId != null && t.EndOdometerReadingId != null
                && (t.StartOdometerKm == null || t.EndOdometerKm == null))
            .OrderByDescending(t => t.StartUtc).Select(t => t.Id).Take(40).ToListAsync(ct);
        if (ids.Count == 0) return;
        var proc = sp.GetRequiredService<TripProcessor>();
        foreach (var id in ids)
        {
            try
            {
                var t = await db.Trips.FirstAsync(x => x.Id == id, ct);
                await proc.ProcessAsync(t, ct);
                await db.SaveChangesAsync(ct);
                await sp.GetRequiredService<ProblemLog>().ResolveAsync($"trip-calc:{id}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Trip {Id}: calculation failed again", id);
                await sp.GetRequiredService<ProblemLog>().ReportAsync($"trip-calc:{id}", "Trips", "A trip could not be calculated (retried every 10 minutes)",
                    ProblemLog.Detail(ex), $"#/trips?id={id}", "Error");
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task RecalcFleetKmOnceAsync(IServiceProvider sp, AppDbContext db, CancellationToken ct)
    {
        const string key = "Maint.FleetKm.v0.13.6";
        if (await db.AppSettings.AnyAsync(x => x.Key == key, ct)) return;
        var fleet = sp.GetRequiredService<FleetCollectionService>();
        var days = await db.FleetDays.Where(d => d.Status == FleetDayStatus.Completed).ToListAsync(ct);
        foreach (var d in days) await fleet.RecalcDayFuelAsync(d, ct);
        db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
        await db.SaveChangesAsync(ct);
        var vs = sp.GetRequiredService<FleetVehicleService>();
        foreach (var v in await db.FleetVehicles.ToListAsync(ct)) await vs.RemeasureAsync(v, ct);
        await db.SaveChangesAsync(ct);
        var reports = sp.GetRequiredService<FleetReportService>();
        foreach (var d in days.OrderByDescending(d => d.StartUtc).Take(60)) await reports.RefreshAsync(d.Id, ct);
    }

    private static byte[]? Read(FileStorage files, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.IsPathRooted(path) ? path : files.FullPath(path);
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }
        catch { return null; }
    }
}
