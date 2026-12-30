// Fleet collections (v0.12): legs and their estimates, Nearby, donor pins, spoken notes and item photos.
// Agreed points 1-17, 30 and 31 of "Tarahum Logistics: fleet collections proposal" (19 Dec 2026).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FleetCollectionService(AppDbContext db, RouteService routes, PriceService prices, SettingsService settings, AiService ai,
    FileStorage files, ILogger<FleetCollectionService> log)
{
    // ------------------------------------------------------------------ fuel for a working day and for a leg
    public static FuelGrade GradeOf(FleetVehicle? v) => v?.Fuel == FleetFuel.Diesel ? FuelGrade.Diesel : v?.PetrolGrade ?? FuelGrade.Special95;

    /// <summary>
    /// Litres and cost of a working day: odometer km when they make sense, otherwise GPS km, × the vehicle's L/100 km ×
    /// the month's price for its own fuel. (How the L/100 km figure is set is point 37, waiting for Faraz's yes.)
    /// </summary>
    public async Task RecalcDayFuelAsync(FleetDay day, CancellationToken ct = default)
    {
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == day.VehicleId, ct);
        // v0.13.6: only the km driven that day (its own out / in readings checked against the hours out and the GPS track)
        var useKm = FleetCalc.DayKm(day.StartOdometerKm, day.EndOdometerKm, day.AiStartKm, day.AiEndKm, day.GpsKm, day.StartUtc, day.EndUtc, day.TrackerKm).Km;
        var lp100 = await FigureAsync(v, ct);
        day.Litres = Math.Round(useKm * lp100 / 100, 1);
        var price = await prices.GetAsync(day.StartUtc, GradeOf(v));
        day.FuelCostAed = price is decimal pr ? Math.Round((decimal)day.Litres.Value * pr, 2) : null;
    }

    /// <summary>Point 37: VIP-statement measured figure, else maker's figure × UAE factor, else the office's figure, else the type's.</summary>
    private async Task<double> FigureAsync(FleetVehicle? v, CancellationToken ct)
    {
        var s = await settings.GetAsync();
        return FleetCalc.FleetLPer100Km(v?.MeasuredLPer100Km, v?.OfficialLPer100Km, s.UaeDrivingFactor, v?.LPer100Km, v?.Type);
    }

    /// <summary>v0.14.4: L/100 km and fuel price for a fleet van (for Play the day and unload trips).</summary>
    public async Task<(double lPer100, decimal? price, string? plate)> FuelRateAsync(Guid vehicleId, DateTime utc, CancellationToken ct = default)
    {
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vehicleId, ct);
        return (await FigureAsync(v, ct), await prices.GetAsync(utc, GradeOf(v)), v?.PlateNo);
    }

    // ------------------------------------------------------------------ v0.14.4: back to the office to unload (van full)
    public static FleetUnload? OpenUnload(IEnumerable<FleetUnload> u) => u.Where(x => x.DoneUtc == null && x.CancelledUtc == null).OrderByDescending(x => x.StartUtc).FirstOrDefault();

    public async Task<FleetUnload?> OpenUnloadAsync(Guid dayId, CancellationToken ct = default) =>
        await db.FleetUnloads.Where(x => x.DayId == dayId && x.DoneUtc == null && x.CancelledUtc == null).OrderByDescending(x => x.StartUtc).FirstOrDefaultAsync(ct);

    /// <summary>Starts the drive back to the office: road km and minutes with traffic, and the donor legs are paused.</summary>
    public async Task<FleetUnload> StartUnloadAsync(FleetDay day, string reason, Guid? afterJobId, CancellationToken ct = default)
    {
        var u = new FleetUnload { DayId = day.Id, Reason = reason == "VehicleFull" ? "VehicleFull" : "Button", AfterJobId = afterJobId,
            StartUtc = DateTime.UtcNow, StartLat = day.LastLat, StartLng = day.LastLng };
        var s = await settings.GetAsync();
        if (day.LastLat is double la && day.LastLng is double lo)
        {
            var k = await ai.GetSettingsAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var leg = await routes.LegAsync(la, lo, s.OfficeLat, s.OfficeLng, k.GoogleMapsApiKey, cts.Token, tomTomKey: k.TomTomApiKey);
                u.PlannedKm = leg.Km ?? Math.Round(GeoMath.HaversineKm(la, lo, s.OfficeLat, s.OfficeLng) * 1.3, 1);
                u.PlannedMinutes = leg.Minutes; u.RouteSource = leg.Km is null ? null : leg.Source;
            }
            catch { u.PlannedKm = Math.Round(GeoMath.HaversineKm(la, lo, s.OfficeLat, s.OfficeLng) * 1.3, 1); }
        }
        db.FleetUnloads.Add(u);
        foreach (var j in await db.FleetJobs.Where(j => j.DayId == day.Id && j.Status == FleetJobStatus.Pending).ToListAsync(ct))
        { j.LegStartUtc = null; j.LegPlannedKm = null; j.LegPlannedMinutes = null; j.LegRouteSource = null; j.LegFuelAed = null; j.EtaUtc = null; }
        return u;
    }

    /// <summary>Unloaded: km actually driven to the office and its fuel; the next donor's drive starts from the office.</summary>
    public async Task FinishUnloadAsync(FleetDay day, FleetUnload u, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        u.ArrivedUtc ??= now; u.DoneUtc = now; u.UpdatedUtc = now;
        u.ActualKm = await GpsKmAsync(day.Id, u.StartUtc, u.ArrivedUtc.Value, ct);
        var (l100, price, _) = await FuelRateAsync(day.VehicleId, u.StartUtc, ct);
        var km = u.ActualKm > 0 ? u.ActualKm.Value : u.PlannedKm ?? 0;
        if (price is decimal p) u.FuelAed = FleetCalc.LegFuel(km, l100, p).CostAed;
        await db.SaveChangesAsync(ct);
        var s = await settings.GetAsync();
        await StartNextLegAsync(day, s.OfficeLat, s.OfficeLng, ct);
    }

    /// <summary>The van reached the office (within 300 m): marked Arrived without a tap.</summary>
    public async Task CheckUnloadArrivedAsync(FleetDay day, IEnumerable<(DateTime utc, double lat, double lng)> pts, CancellationToken ct = default)
    {
        var u = await OpenUnloadAsync(day.Id, ct);
        if (u is null || u.ArrivedUtc != null) return;
        var s = await settings.GetAsync();
        var hit = pts.Where(p => p.utc > u.StartUtc.AddMinutes(1) && GeoMath.HaversineKm(p.lat, p.lng, s.OfficeLat, s.OfficeLng) * 1000 <= s.OfficeRadiusM)
            .OrderBy(p => p.utc).FirstOrDefault();
        if (hit == default) return;
        u.ArrivedUtc = DateTime.SpecifyKind(hit.utc, DateTimeKind.Utc); u.ArrivedAuto = true; u.UpdatedUtc = DateTime.UtcNow;
    }

    /// <summary>v0.12 fix: fleet days of a month are re-priced when that month's fuel price is saved (staff trips already were).</summary>
    public async Task<int> RecalcMonthAsync(DateOnly month, CancellationToken ct = default)
    {
        var from = new DateTime(month.Year, month.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
        var to = from.AddMonths(1);
        var days = await db.FleetDays.Where(d => d.StartUtc >= from && d.StartUtc < to && d.Status == FleetDayStatus.Completed).ToListAsync(ct);
        foreach (var d in days) await RecalcDayFuelAsync(d, ct);
        var jobs = await db.FleetJobs.Where(j => j.LegStartUtc >= from && j.LegStartUtc < to && j.LegPlannedKm != null).ToListAsync(ct);
        foreach (var j in jobs.Where(j => j.VehicleId is not null))
        {
            var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == j.VehicleId, ct);
            if (await prices.GetAsync(j.LegStartUtc!.Value, GradeOf(v)) is decimal p)
                j.LegFuelAed = FleetCalc.LegFuel(j.LegPlannedKm!.Value, await FigureAsync(v, ct), p).CostAed;
        }
        await db.SaveChangesAsync(ct);
        return days.Count;
    }

    // ------------------------------------------------------------------ legs
    /// <summary>The stop the team is on or driving to: the first one without an outcome, in the day's order.</summary>
    public static FleetJob? Current(IEnumerable<FleetJob> jobs) =>
        jobs.Where(j => j.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading)
            .OrderBy(j => j.Status == FleetJobStatus.Pending ? 1 : 0).ThenBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).FirstOrDefault();

    /// <summary>v0.17.28: every donor still to visit, with road km and minutes (with traffic) from where the van is now, nearest first.</summary>
    public record NextOption(Guid Id, string DonorName, string? Address, double? Km, double? Minutes, bool Road, bool Current);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, List<NextOption> List)> optCache = new();
    public async Task<List<NextOption>> NextOptionsAsync(FleetDay day, CancellationToken ct = default)
    {
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == day.Id && j.Status == FleetJobStatus.Pending).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var cur = jobs.FirstOrDefault()?.Id;
        var cfg = await settings.GetAsync();
        double fl = day.LastLat ?? cfg.OfficeLat, fg = day.LastLng ?? cfg.OfficeLng;
        var key = $"{day.Id}:{Math.Round(fl, 3)}:{Math.Round(fg, 3)}:{string.Join(",", jobs.Select(j => j.Id))}";
        if (optCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(3)) return hit.List;
        var aiK = await ai.GetSettingsAsync(ct);
        var list = new List<NextOption>();
        var byLine = jobs.OrderBy(j => j.Lat is double la && j.Lng is double lo ? GeoMath.HaversineKm(fl, fg, la, lo) : double.MaxValue).ToList();
        var road = 0;
        foreach (var j in byLine)
        {
            if (j.Lat is not double la || j.Lng is not double lo) { list.Add(new NextOption(j.Id, j.DonorName, j.Address, null, null, false, j.Id == cur)); continue; }
            double km = Math.Round(GeoMath.HaversineKm(fl, fg, la, lo) * 1.3, 1), min = Math.Max(1, Math.Round(km / 38 * 60)); var isRoad = false;
            if (road < 6)
            {
                road++;
                try
                {
                    using var c2 = CancellationTokenSource.CreateLinkedTokenSource(ct); c2.CancelAfter(TimeSpan.FromSeconds(6));
                    var lg = await routes.LegAsync(fl, fg, la, lo, aiK.GoogleMapsApiKey, c2.Token, tomTomKey: aiK.TomTomApiKey);
                    if (lg.Km is double rk) { km = Math.Round(rk, 1); isRoad = true; }
                    if (lg.Minutes is double rm) min = Math.Max(1, Math.Round(rm));
                }
                catch { }
            }
            list.Add(new NextOption(j.Id, j.DonorName, j.Address, km, min, isRoad, j.Id == cur));
        }
        list = list.OrderBy(o => o.Minutes ?? double.MaxValue).ToList();
        if (optCache.Count > 200) optCache.Clear();
        optCache[key] = (DateTime.UtcNow, list);
        return list;
    }

    /// <summary>Starts the next leg from (lat, lng): distance, drive time and fuel cost to the next stop (point 6).</summary>
    public async Task StartNextLegAsync(FleetDay day, double? fromLat, double? fromLng, CancellationToken ct = default, bool nearest = true)
    {
        if (await OpenUnloadAsync(day.Id, ct) is not null) return;   // v0.14.4: driving back to unload first
        var jobs = await db.FleetJobs.Where(j => j.DayId == day.Id).ToListAsync(ct);
        // v0.17.28 (agreed 28 Dec 2026): after each stop the nearest donor still to visit (road time from where the van is) becomes the
        // next stop; the driver can still choose another ("Go here next")
        if (nearest && !jobs.Any(j => j.Status is FleetJobStatus.Arrived or FleetJobStatus.Loading))
        {
            var cfg = await settings.GetAsync();
            double fl = fromLat ?? cfg.OfficeLat, fg = fromLng ?? cfg.OfficeLng;
            var pend = jobs.Where(j => j.Status == FleetJobStatus.Pending && j.Lat != null && j.Lng != null).ToList();
            if (pend.Count >= 2)
            {
                var near = pend.OrderBy(j => GeoMath.HaversineKm(fl, fg, j.Lat!.Value, j.Lng!.Value)).Take(4).ToList();
                var aiK = await ai.GetSettingsAsync(ct);
                var best = near[0]; double bestMin = double.MaxValue;
                foreach (var j in near)
                {
                    double min;
                    try
                    {
                        using var c2 = CancellationTokenSource.CreateLinkedTokenSource(ct); c2.CancelAfter(TimeSpan.FromSeconds(6));
                        var lg = await routes.LegAsync(fl, fg, j.Lat!.Value, j.Lng!.Value, aiK.GoogleMapsApiKey, c2.Token, tomTomKey: aiK.TomTomApiKey);
                        min = lg.Minutes ?? GeoMath.HaversineKm(fl, fg, j.Lat!.Value, j.Lng!.Value) * 1.3 / 38 * 60;
                    }
                    catch { min = GeoMath.HaversineKm(fl, fg, j.Lat!.Value, j.Lng!.Value) * 1.3 / 38 * 60; }
                    if (min < bestMin) { bestMin = min; best = j; }
                }
                var first = jobs.Where(j => j.Status == FleetJobStatus.Pending).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).First();
                if (first.Id != best.Id) { (first.Sequence, best.Sequence) = (best.Sequence, first.Sequence); if (first.Sequence == best.Sequence) best.Sequence = first.Sequence - 1; }
            }
        }
        var next = Current(jobs);
        if (next is null || next.Status != FleetJobStatus.Pending) return;
        next.LegStartUtc = DateTime.UtcNow;
        var s = await settings.GetAsync();
        double la = fromLat ?? s.OfficeLat, lo = fromLng ?? s.OfficeLng;
        if (next.Lat is double tLat && next.Lng is double tLng)
        {
            var aiS = await ai.GetSettingsAsync(ct);
            var key = aiS.GoogleMapsApiKey;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var leg = await routes.LegAsync(la, lo, tLat, tLng, key, cts.Token, tomTomKey: aiS.TomTomApiKey);
                next.LegPlannedKm = leg.Km ?? Math.Round(GeoMath.HaversineKm(la, lo, tLat, tLng) * 1.3, 1);   // road ≈ 1.3 × straight line
                next.LegPlannedMinutes = leg.Minutes;
                next.LegRouteSource = leg.Km is null ? null : leg.Source;
            }
            catch { next.LegPlannedKm = Math.Round(GeoMath.HaversineKm(la, lo, tLat, tLng) * 1.3, 1); }
            var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == day.VehicleId, ct);
            if (await prices.GetAsync(DateTime.UtcNow, GradeOf(v)) is decimal p && next.LegPlannedKm is double km)
                next.LegFuelAed = FleetCalc.LegFuel(km, await FigureAsync(v, ct), p).CostAed;
        }
    }

    /// <summary>GPS km driven between two moments of a day (the actual length of a leg).</summary>
    public async Task<double> GpsKmAsync(Guid dayId, DateTime from, DateTime to, CancellationToken ct = default)
    {
        var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == dayId && p.Utc >= from && p.Utc <= to && (p.AccuracyM == null || p.AccuracyM <= 60))
            .OrderBy(p => p.Utc).ToListAsync(ct);
        double km = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var d = GeoMath.HaversineKm(pts[i - 1].Lat, pts[i - 1].Lng, pts[i].Lat, pts[i].Lng);
            var h = (pts[i].Utc - pts[i - 1].Utc).TotalHours;
            if (h > 0 && d / h > 160) continue;
            km += d;
        }
        return Math.Round(km, 1);
    }

    /// <summary>Marks the current stop Nearby the first time the van is within ~500 m of the pin (point 7). No tap needed.</summary>
    public async Task CheckNearbyAsync(FleetDay day, double lat, double lng, CancellationToken ct = default)
    {
        var job = await db.FleetJobs.Where(j => j.DayId == day.Id && j.Status == FleetJobStatus.Pending && j.NearbyUtc == null && j.Lat != null)
            .ToListAsync(ct);
        foreach (var j in job.Where(j => FleetCalc.IsNearby(lat, lng, j.Lat, j.Lng))) j.NearbyUtc = DateTime.UtcNow;
    }

    // ------------------------------------------------------------------ donor pins
    /// <summary>Saves where the van really stopped for this donor, so the pin is right next time (point 7).</summary>
    public async Task SavePinAsync(FleetJob job, CancellationToken ct = default)
    {
        if (job.ArrivedLat is not double la || job.ArrivedLng is not double lo) return;
        var key = FleetCalc.DonorKey(job.DonorPhone, job.DonorName);
        if (key is null) return;
        var pin = await db.FleetDonorPins.FirstOrDefaultAsync(p => p.DonorKey == key, ct);
        if (pin is null) db.FleetDonorPins.Add(new FleetDonorPin { DonorKey = key, Lat = la, Lng = lo });
        else { pin.Lat = la; pin.Lng = lo; pin.Utc = DateTime.UtcNow; }
    }

    /// <summary>A new collection for a donor visited before uses the corrected pin when the planned one is more than 150 m off.</summary>
    public async Task ApplyPinAsync(FleetJob job, CancellationToken ct = default)
    {
        var key = FleetCalc.DonorKey(job.DonorPhone, job.DonorName);
        if (key is null) return;
        var pin = await db.FleetDonorPins.AsNoTracking().FirstOrDefaultAsync(p => p.DonorKey == key, ct);
        if (pin is null) return;
        if (job.Lat is double a && job.Lng is double b && GeoMath.HaversineKm(a, b, pin.Lat, pin.Lng) * 1000 < 150) return;
        job.Lat = pin.Lat; job.Lng = pin.Lng; job.PinCorrected = true; job.PinApprox = false;
    }

    // ------------------------------------------------------------------ spoken notes (point 31)
    /// <summary>
    /// Recording → text (Urdu, Arabic or English) → English and Arabic, and the reason from the list for rejections.
    /// When the AI is not set up the recording is kept and done later by the housekeeping job.
    /// </summary>
    public async Task ProcessVoiceAsync(VoiceNote note, CancellationToken ct = default)
    {
        if (note.Done) return;
        var full = files.Under("voice", note.AudioPath);
        if (!File.Exists(full)) return;
        var tr = await ai.VoiceToTextAsync(await File.ReadAllBytesAsync(full, ct), Path.GetFileName(full), ct);
        if (tr is null || string.IsNullOrWhiteSpace(tr.En)) return;
        note.Original = tr.Original ?? tr.En;
        note.Language = tr.Language;
        note.TextEn = tr.En;
        note.TextAr = tr.Ar;
        note.Reason = FleetCalc.MatchReason(note.TextEn + " " + note.Original);
        note.HintJson = tr.HintJson;
        note.Done = true;
        note.UpdatedUtc = DateTime.UtcNow;
        await ApplyVoiceAsync(note, ct);
    }

    /// <summary>Puts the note's text on the stop or item it belongs to.</summary>
    public async Task ApplyVoiceAsync(VoiceNote note, CancellationToken ct = default)
    {
        if (!note.Done) return;
        if (note.ItemId is Guid iid && await db.FleetItems.FirstOrDefaultAsync(i => i.Id == iid, ct) is { } item)
        {
            item.RejectNote = note.TextEn; item.RejectNoteAr = note.TextAr;
            if (item.Condition == ItemCondition.Rejected && note.Reason is RejectReason r && (item.RejectReason is RejectReason.None or RejectReason.Other))
                item.RejectReason = r;
            item.UpdatedUtc = DateTime.UtcNow;
        }
        else if (note.JobId is Guid jid && await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == jid, ct) is { } job && job.OutcomeVoiceId == note.Id)
        {
            job.OutcomeNote = note.TextEn; job.OutcomeNoteAr = note.TextAr;
            if (job.Status == FleetJobStatus.Rejected && note.Reason is RejectReason r && job.RejectReason is RejectReason.None or RejectReason.Other)
                job.RejectReason = r;
            job.UpdatedUtc = DateTime.UtcNow;
        }
    }

    // ------------------------------------------------------------------ item photos (points 11-17, 30)
    /// <summary>
    /// Saves an item photo and asks the AI what is in it: one unconfirmed group per category, with the AI's count, condition
    /// score, suggested condition (Rejected below 65) and the value range for one item. The driver confirms or corrects.
    /// When the AI is not set up, one empty group is returned for the driver to fill in by tapping.
    /// </summary>
    public async Task<List<FleetItem>> AnalysePhotoAsync(FleetJob job, Guid photoId, byte[] jpeg, Guid byId, CancellationToken ct = default, string? focus = null, string? live = null)
    {
        // the same photo sent twice (weak signal) returns what was made the first time
        var have = await db.FleetItems.Where(i => i.PhotoId == photoId).ToListAsync(ct);
        if (have.Count > 0) return have;
        var groups = await ai.IdentifyItemsAsync(jpeg, ct, focus, live);
        // v0.13.29 (agreed 21 Dec 2026): Tarahum AI answered but could not name anything - the photo is not kept
        if (groups is { Count: 0 }) return new List<FleetItem>();
        using var ms = new MemoryStream(jpeg);
        var path = (await files.SaveAsync("fleetitem", photoId, ms)).path;
        var items = new List<FleetItem>();
        if (groups is null)
        {
            // Tarahum AI could not be reached (no internet, limit, no credit): the photo waits and is read automatically later
            items.Add(new FleetItem { Id = Guid.NewGuid(), JobId = job.Id, DayId = job.DayId, PhotoId = photoId, PhotoPath = path, Category = "Item",
                Count = 1, Condition = ItemCondition.Good, ByEmployeeId = byId });
        }
        else
        {
            foreach (var g in groups)
            {
                var cond = FleetCalc.SuggestCondition(g.Score);
                var item = new FleetItem
                {
                    Id = Guid.NewGuid(), JobId = job.Id, DayId = job.DayId, PhotoId = photoId, PhotoPath = path,
                    Category = Trim(g.Category, 100), CategoryAr = Trim(g.CategoryAr, 100), Description = Trim(g.Description, 300),
                    DescriptionAr = Trim(g.DescriptionAr, 300), Brand = Trim(g.Brand, 100), Size = Trim(g.Size, 100),
                    Count = g.Count, AiCount = g.Count, AiScore = g.Score, Condition = cond, ByEmployeeId = byId,
                    AiJson = System.Text.Json.JsonSerializer.Serialize(g),
                };
                if (cond == ItemCondition.Rejected) item.RejectReason = FleetCalc.MatchReason(g.ConditionNote) is var r && r != RejectReason.Other ? r : RejectReason.NotFitToDistribute;
                SetElectrical(item, g.Electrical);
                SetValue(item);
                items.Add(item);
            }
        }
        SetCrops(items);
        db.FleetItems.AddRange(items);
        return items;
    }

    /// <summary>v0.15.2: items that share one photo each get the part of the photo they are in (from Tarahum AI's box).</summary>
    public static void SetCrops(List<FleetItem> items)
    {
        if (items.Count < 2) { foreach (var i in items) i.CropBox = null; return; }
        foreach (var i in items)
        {
            if (i.AiJson is null) continue;
            try
            {
                var g = System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(i.AiJson);
                i.CropBox = g?.Box is { Length: 4 } b ? string.Join(",", b) : null;
            }
            catch { }
        }
    }

    /// <summary>Reads again the day's photos: those not recognised, or (all = true) every photo whose items nobody has
    /// confirmed or changed by hand. Three photos are read at the same time.</summary>
    public async Task<(int Done, int Failed)> RecogniseAgainAsync(Guid dayId, bool all = false, CancellationToken ct = default)
    {
        var items = await db.FleetItems.Where(i => i.DayId == dayId && i.PhotoPath != null).ToListAsync(ct);
        var photos = new List<(List<FleetItem> Items, byte[] Bytes)>();
        int failed = 0;
        foreach (var photo in items.GroupBy(i => i.PhotoId))
        {
            var list = photo.ToList();
            var unrecognised = list.All(i => i.AiJson == null);
            // v0.13.25: a photo Tarahum AI never read is always read when asked (a count the team typed is kept); before, such a
            // photo was skipped as "checked by hand" while the page still said "not recognised"
            var handTouched = !unrecognised && list.Any(i => i.ValueEditedByUser || (i.Confirmed && i.AiJson != null));
            if (handTouched || (!all && !unrecognised)) continue;
            var full = files.FullPath(list[0].PhotoPath!);
            if (!File.Exists(full)) { failed++; continue; }
            photos.Add((list, await File.ReadAllBytesAsync(full, ct)));
        }
        if (photos.Count == 0) return (0, failed);
        await ai.GetSettingsAsync(ct);   // read once before the parallel calls
        using var gate = new SemaphoreSlim(3);
        var results = await Task.WhenAll(photos.Select(async p =>
        {
            await gate.WaitAsync(ct);
            try { return await ai.IdentifyItemsAsync(p.Bytes, ct); } finally { gate.Release(); }
        }));
        int done = 0;
        for (var n = 0; n < photos.Count; n++)
        {
            var groups = results[n];
            var list = photos[n].Items;
            if (groups is null || groups.Count == 0) { failed++; continue; }
            ReplaceWithGroups(list, groups);
            done++;
        }
        return (done, failed);
    }

    // ------------------------------------------------------------------ v0.13.54: live traffic for phones without Apple Maps
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> etaAsked = new();
    /// <summary>When the driver's phone sends no traffic time (Android) and a TomTom or Google key is saved, the server asks
    /// for the time from the van to the donor he is driving to, at most once a minute.</summary>
    public async Task ServerEtaAsync(FleetDay d, FleetJob job, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (job.Status != FleetJobStatus.Pending || job.Lat is not double tl || job.Lng is not double tg || d.LastLat is not double vl || d.LastLng is not double vg) return;
        if (job.EtaUtc is DateTime eu && (now - eu).TotalSeconds < 90) return;          // the iPhone answered recently
        if (etaAsked.TryGetValue(job.Id, out var asked) && (now - asked).TotalSeconds < 60) return;
        var k = await ai.GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(k.TomTomApiKey) && string.IsNullOrWhiteSpace(k.GoogleMapsApiKey)) return;
        etaAsked[job.Id] = now;
        var leg = await routes.LegAsync(vl, vg, tl, tg, k.GoogleMapsApiKey, ct, tomTomKey: k.TomTomApiKey);
        if (leg.Km is null || leg.Minutes is null || leg.Source == "OpenStreetMap") return;
        var row = await db.FleetJobs.FirstOrDefaultAsync(x => x.Id == job.Id, ct);
        if (row is null) return;
        row.EtaKm = job.EtaKm = leg.Km; row.EtaMinutes = job.EtaMinutes = leg.Minutes; row.EtaUtc = job.EtaUtc = now;
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ v0.13.49: the same item photographed twice
    private static readonly HashSet<string> DupStop = new(StringComparer.OrdinalIgnoreCase)
    { "with", "and", "the", "for", "kids", "kid", "set", "approx", "used", "about", "donated", "mixed", "assorted", "item", "items", "one", "two", "from", "inside", "piece", "pieces" };
    private static string DupCat(string? c)
    {
        var x = new string((c ?? "").ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (x == "clothing") x = "clothes";
        return x.EndsWith("es") && x.Length > 4 && x != "clothes" && x != "shoes" ? x[..^2] : x.EndsWith('s') && x.Length > 3 ? x[..^1] : x;
    }
    private static HashSet<string> DupWords(FleetItem i) => System.Text.RegularExpressions.Regex.Matches(((i.Category ?? "") + " " + (i.Description ?? "")).ToLowerInvariant(), "[a-z]{3,}")
        .Select(m => m.Value.TrimEnd('s')).Where(w => !DupStop.Contains(w)).ToHashSet();
    public static bool LooksSame(FleetItem a, FleetItem b)
    {
        if (a.PhotoId == b.PhotoId || a.Category == "Item" || b.Category == "Item") return false;
        string ca = DupCat(a.Category), cb = DupCat(b.Category);
        if (ca.Length == 0 || !(ca == cb || ca.Contains(cb) || cb.Contains(ca))) return false;
        var wa = DupWords(a); var wb = DupWords(b);
        if (wa.Count == 0 || wb.Count == 0) return true;
        var sim = (double)wa.Intersect(wb).Count() / wa.Union(wb).Count();
        var sameBrand = a.Brand is { Length: > 0 } ba && !ba.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) && string.Equals(ba, b.Brand, StringComparison.OrdinalIgnoreCase);
        return sim >= 0.34 || sameBrand;
    }

    /// <summary>Marks an item that looks like an item already on another photo of the same donor, for the team to confirm.</summary>
    public async Task FlagDuplicatesAsync(Guid jobId, CancellationToken ct = default)
    {
        var items = await db.FleetItems.Where(i => i.JobId == jobId).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        foreach (var it in items)
        {
            if (it.DupChecked || it.AiJson == null) { it.DupOfId = null; continue; }
            if (it.DupOfId is Guid d && items.Any(o => o.Id == d)) continue;
            it.DupOfId = items.TakeWhile(o => o.Id != it.Id).FirstOrDefault(o => o.DupOfId == null && LooksSame(o, it))?.Id;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>v0.13.50: items Tarahum AI marked "Rejected" by itself (nobody confirmed it) go back to accepted, flagged red.</summary>
    public async Task<int> UndoAiRejectsAsync(CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.AddDays(-60);
        var list = await db.FleetItems.Where(i => i.Condition == ItemCondition.Rejected && !i.Confirmed && !i.ValueEditedByUser
            && i.AiJson != null && i.RejectNote == null && i.CreatedUtc > since).ToListAsync(ct);
        foreach (var i in list)
        {
            i.Condition = ItemCondition.Good; i.RejectReason = RejectReason.None;
            if (i.WorkingStatus == "NotWorking" && !i.NotWorkingFoundLater) i.WorkingStatus = "NotTested";
            SetValue(i);
        }
        await db.SaveChangesAsync(ct);
        return list.Count;
    }

    /// <summary>The photo's waiting items are replaced by what Tarahum AI recognised on it.</summary>
    public void ReplaceWithGroups(List<FleetItem> list, List<ItemGroup> groups)
    {
        {
            var first = list[0];
            // the team typed how many there are on an unread photo: that count is kept when Tarahum AI sees one group
            var teamCount = list.All(i => i.AiJson == null) && list.Count == 1 && list[0].Count != 1 ? list[0].Count : (int?)null;
            db.FleetItems.RemoveRange(list);
            var made = new List<FleetItem>();
            foreach (var g in groups)
            {
                var cond = FleetCalc.SuggestCondition(g.Score);
                var item = new FleetItem
                {
                    Id = Guid.NewGuid(), JobId = first.JobId, DayId = first.DayId, PhotoId = first.PhotoId, PhotoPath = first.PhotoPath,
                    Category = Trim(g.Category, 100), CategoryAr = Trim(g.CategoryAr, 100), Description = Trim(g.Description, 300),
                    DescriptionAr = Trim(g.DescriptionAr, 300), Brand = Trim(g.Brand, 100), Size = Trim(g.Size, 100),
                    Count = teamCount is int tc && groups.Count == 1 ? tc : g.Count, AiCount = g.Count, AiScore = g.Score, Condition = cond, ByEmployeeId = first.ByEmployeeId,
                    AiJson = System.Text.Json.JsonSerializer.Serialize(g),
                };
                if (cond == ItemCondition.Rejected) item.RejectReason = FleetCalc.MatchReason(g.ConditionNote) is var r && r != RejectReason.Other ? r : RejectReason.NotFitToDistribute;
                SetElectrical(item, g.Electrical);
                SetValue(item);
                db.FleetItems.Add(item);
                made.Add(item);
            }
            SetCrops(made);
        }
    }

    /// <summary>
    /// v0.13.29 (agreed 21 Dec 2026): photos whose items are not recognised yet are read by Tarahum AI by itself (runs only when
    /// such photos exist). A photo it cannot recognise 3 times is marked "could not be recognised" and never scanned again.
    /// When Tarahum AI cannot be reached (limit, no credit, no internet) the try is not counted.
    /// </summary>
    public async Task<int> AutoRecogniseAsync(CancellationToken ct)
    {
        var waiting = await db.FleetItems.Where(i => i.AiJson == null && !i.AiGaveUp && i.PhotoPath != null && !i.ValueEditedByUser).ToListAsync(ct);
        if (waiting.Count == 0) return 0;
        var done = 0;
        var days = new HashSet<Guid>();
        foreach (var photo in waiting.GroupBy(i => i.PhotoId).OrderBy(g => g.Min(i => i.AiTries)).Take(6))
        {
            var list = photo.ToList();
            var full = files.FullPath(list[0].PhotoPath!);
            if (!File.Exists(full)) { foreach (var i in list) { i.AiGaveUp = true; } continue; }
            var groups = await ai.IdentifyItemsAsync(await File.ReadAllBytesAsync(full, ct), ct);
            if (groups is null) break;                                     // Tarahum AI not reachable now: later, try not counted
            if (groups.Count == 0)
            {
                foreach (var i in list) { i.AiTries++; if (i.AiTries >= 3) i.AiGaveUp = true; }
                await db.SaveChangesAsync(ct);
                continue;
            }
            ReplaceWithGroups(list, groups);
            await db.SaveChangesAsync(ct);
            await FlagDuplicatesAsync(list[0].JobId, ct);
            if (list[0].DayId is Guid d) days.Add(d);
            done++;
        }
        return done;
    }

    /// <summary>Value of one item for its condition, from the typical second-hand range the AI found (kept in AiJson).</summary>
    /// <summary>Charity valuation share set by the admin (Settings → Tarahum AI), 1 = 100 %.</summary>
    public static decimal ValueShare { get; set; } = 1m;

    /// <summary>Kinds of item that need electricity (asked "Does it work?").</summary>
    private static readonly string[] ElectricalWords = { "tv", "television", "fridge", "refrigerator", "freezer", "washing", "dryer", "dishwasher",
        "cooker", "oven", "microwave", "air condition", "ac unit", "fan", "heater", "laptop", "computer", "monitor", "printer", "electronic",
        "vacuum", "iron", "kettle", "blender", "mixer", "water dispenser", "cooler", "speaker", "lamp", "phone", "tablet", "console", "radio" };
    public static bool LooksElectrical(string? category) =>
        category is not null && ElectricalWords.Any(w => category.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets the "Does it work?" state for a new item: electrical items start as "not tested" (value 0 until tested).</summary>
    public static void SetElectrical(FleetItem item, bool? fromAi)
    {
        item.IsElectrical = fromAi ?? LooksElectrical(item.Category);
        item.WorkingStatus = item.IsElectrical ? "NotTested" : null;
    }

    public static void SetValue(FleetItem item, decimal? typicalLow, decimal? typicalHigh)
    {
        if (item.ValueEditedByUser) return;
        // rejected, or electrical and not tested yet / not working: no value (agreed 20 Dec 2026)
        if (item.Condition == ItemCondition.Rejected || (item.IsElectrical && item.WorkingStatus != "Works"))
        { item.UnitValueLowAed = 0; item.UnitValueHighAed = 0; return; }
        if (typicalLow is decimal lo && typicalHigh is decimal hi)
        {
            var (l, h) = FleetCalc.UnitValue(lo, hi, item.Condition);
            item.UnitValueLowAed = Math.Round(l * ValueShare, 0); item.UnitValueHighAed = Math.Round(h * ValueShare, 0);
        }
    }

    /// <summary>The typical second-hand range the AI gave for this item (to re-value it when the condition changes).</summary>
    /// <summary>
    /// v0.13.7 (20 Dec 2026): Tarahum AI finds the item's original new price in the UAE and judges what this item is worth in
    /// its condition. When the team changes the condition, the value moves with it. The admin's "Value of donated items (%)"
    /// applies on top. Items read before 0.13.7 keep the second-hand range until their photos are read again.
    /// </summary>
    public static void SetValue(FleetItem item)
    {
        if (item.ValueEditedByUser) return;
        ItemGroup? g = null;
        try { if (!string.IsNullOrEmpty(item.AiJson)) g = System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(item.AiJson); } catch { }
        if (g?.ValueAed is decimal v && v > 0 && item.Condition != ItemCondition.Rejected && !(item.IsElectrical && item.WorkingStatus != "Works"))
        {
            static double Mid(ItemCondition c) { var (l, h) = FleetCalc.ConditionShare(c); return (l + h) / 2; }
            var seen = Enum.TryParse<ItemCondition>(g.ValueCondition, out var vc) ? vc : FleetCalc.SuggestCondition(g.Score);
            var f = seen == ItemCondition.Rejected || Mid(seen) == 0 ? 1m : (decimal)(Mid(item.Condition) / Mid(seen));
            var hi = g.ValueHighAed is decimal h && h >= v ? h : v;
            if (g.NewPriceAed is decimal np && np > 0) { v = Math.Min(v * f, np); hi = Math.Min(hi * f, np); } else { v *= f; hi *= f; }
            // v0.13.32 (21 Dec 2026): never more than such a used item really sells for - by kind, and the second-hand market seen
            var (cap, share) = UsedCap(item, g);
            if (cap is decimal c && c > 0) { v = Math.Min(v, c); hi = Math.Min(hi, Math.Max(c, v)); }
            if (share is decimal sh && g.NewPriceAed is decimal np2 && np2 > 0) { v = Math.Min(v, np2 * sh); hi = Math.Max(v, Math.Min(hi, np2 * sh)); }
            item.UnitValueLowAed = Math.Round(v * ValueShare, 0); item.UnitValueHighAed = Math.Round(Math.Max(v, hi) * ValueShare, 0);
            return;
        }
        var (tl, th) = TypicalRange(item);
        SetValue(item, tl, th);
    }

    private static readonly string[] DecorWords = { "artificial", "plant", "tree", "flower", "vase", "frame", "painting", "ornament",
        "decor", "candle", "cushion", "curtain", "figurine" };
    private static readonly string[] SoftWords = { "cloth", "shirt", "dress", "abaya", "shoe", "bag", "toy", "book", "jacket", "trouser" };
    private static readonly string[] FurnWords = { "sofa", "couch", "chair", "table", "bed", "mattress", "wardrobe", "cupboard",
        "cabinet", "desk", "shelf", "drawer", "dresser", "rug", "carpet", "bench", "stool", "ottoman", "console", "furniture" };
    /// <summary>v0.13.32: the most one used piece of this kind is worth: an AED cap (artificial plants, the used market seen) and a share of the new price.</summary>
    public static (decimal? Cap, decimal? Share) UsedCap(FleetItem item, ItemGroup g)
    {
        decimal? market = g.UsedHighAed ?? g.TypicalHighAed;
        if (item.IsElectrical) return (market, null);
        var text = $"{item.Category} {item.Description}".ToLowerInvariant();
        bool Has(string[] w) => w.Any(text.Contains);
        if (Has(DecorWords) && !Has(FurnWords))
        {
            decimal? plantCap = null;
            if (text.Contains("artificial") || text.Contains("plant") || text.Contains("tree") || text.Contains("flower"))
            {
                var m = System.Text.RegularExpressions.Regex.Match($"{text} {item.Size}".ToLowerInvariant(), @"(\d+(?:\.\d+)?)\s*(cm|m)\b");
                var cm = m.Success ? decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * (m.Groups[2].Value == "m" ? 100 : 1) : (decimal?)null;
                plantCap = cm is null ? 60 : cm < 60 ? 25 : cm <= 120 ? 50 : 100;
            }
            return (MinOf(market, plantCap), 0.30m);
        }
        if (Has(FurnWords)) return (market, 0.45m);
        if (Has(SoftWords)) return (market, 0.35m);
        return (market, null);
    }
    private static decimal? MinOf(decimal? a, decimal? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);

    /// <summary>v0.13.10: today's UAE prices found online are added to the item's reading and its value worked out again.</summary>
    public static void ApplyPriceCheck(FleetItem item, PriceCheck p)
    {
        ItemGroup? g = null;
        try { if (!string.IsNullOrEmpty(item.AiJson)) g = System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(item.AiJson); } catch { }
        g ??= new ItemGroup(item.Category, item.CategoryAr, item.Description, item.DescriptionAr, item.Brand, item.Size, item.Count, item.AiScore, null, null, null, null);
        // never below the real used market for its condition
        var value = p.ValueAed ?? g.ValueAed;
        if (value is decimal v && p.UsedLowAed is decimal ul && v < ul && item.Condition is ItemCondition.New or ItemCondition.Excellent) value = ul;
        g = g with
        {
            NewPriceAed = p.NewPriceAed ?? g.NewPriceAed, ValueAed = value, ValueHighAed = p.ValueHighAed ?? p.UsedHighAed ?? g.ValueHighAed,
            UsedLowAed = p.UsedLowAed, UsedHighAed = p.UsedHighAed, PriceNote = string.IsNullOrWhiteSpace(p.Model) ? p.Note ?? g.PriceNote : $"{p.Model}: {p.Note}", PriceChecked = true,
            ValueCondition = item.Condition.ToString(),
        };
        item.AiJson = System.Text.Json.JsonSerializer.Serialize(g);
        // v0.13.12: the brand and real product name found online are written on the item (name stays the category)
        if (!string.IsNullOrWhiteSpace(p.Brand) && (string.IsNullOrWhiteSpace(item.Brand) || item.Brand.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || item.Brand.Contains("(likely)")))
            item.Brand = Trim(p.Brand + (p.Exact ? "" : " (likely)"), 100);
        if (!string.IsNullOrWhiteSpace(p.ProductName))
        {
            item.Description = Trim((p.Exact ? "" : "Closest match: ") + p.ProductName, 300);
            item.DescriptionAr = null;
        }
        SetValue(item);
    }

    /// <summary>The original new price Tarahum AI found for the item (0.13.7 and later), for showing next to its value.</summary>
    public static decimal? NewPrice(string? aiJson)
    {
        try { return string.IsNullOrEmpty(aiJson) ? null : System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(aiJson)?.NewPriceAed; } catch { return null; }
    }

    public static (decimal? Low, decimal? High) TypicalRange(FleetItem item)
    {
        if (string.IsNullOrEmpty(item.AiJson)) return (null, null);
        try
        {
            var g = System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(item.AiJson);
            return (g?.TypicalLowAed, g?.TypicalHighAed);
        }
        catch { return (null, null); }
    }

    private static string? Trim(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    // ------------------------------------------------------------------ housekeeping (daily)
    /// <summary>Item and outcome photos are kept 3 years, then deleted (the item records and counts stay). Vehicle documents stay.</summary>
    public async Task<int> DeleteOldPhotosAsync(CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddYears(-3);
        var n = 0;
        foreach (var i in await db.FleetItems.Where(i => i.CreatedUtc < cutoff && i.PhotoPath != null).Take(2000).ToListAsync(ct))
        {
            TryDelete(files.FullPath(i.PhotoPath!)); i.PhotoPath = null; n++;
        }
        foreach (var j in await db.FleetJobs.Where(j => j.CreatedUtc < cutoff && j.OutcomePhotoPath != null).Take(2000).ToListAsync(ct))
        {
            TryDelete(files.FullPath(j.OutcomePhotoPath!)); j.OutcomePhotoPath = null; n++;
        }
        await db.SaveChangesAsync(ct);
        return n;
    }

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) { log.LogWarning(ex, "Could not delete {Path}", path); }
    }
}
