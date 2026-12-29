// Vehicle and fleet records (v0.12, points 22-29 and 37): register, maintenance, renewals, documents read by AI,
// one dated timeline per vehicle, cost and history report, market value, fleet reports, and ENOC VIP statements.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Net;
using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FleetVehicleService(AppDbContext db, SettingsService settings, AuditService audit, IWebHostEnvironment env)
{
    // ------------------------------------------------------------------ figure used for fuel (point 37)
    public async Task<double> FigureAsync(FleetVehicle? v, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        return FleetCalc.FleetLPer100Km(v?.MeasuredLPer100Km, v?.OfficialLPer100Km, s.UaeDrivingFactor, v?.LPer100Km, v?.Type);
    }

    /// <summary>Measured L/100 km from VIP statement litres ÷ odometer km between the first and last fill (≥ 500 km).</summary>
    public async Task RemeasureAsync(FleetVehicle v, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        var since = DateTime.UtcNow.AddDays(-180);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == v.Id && d.StartUtc >= since.AddDays(-30)).ToListAsync(ct);
        var line = new List<OdoPoint>();
        foreach (var d in days)
        {
            // v0.13.6: only days whose own out / in readings make sense
            if (d.EndOdometerKm is not double e || d.EndUtc is not DateTime eu || !FleetCalc.DayKm(d.StartOdometerKm, e, null, null, d.GpsKm, d.StartUtc, eu).OdometerOk) continue;
            line.Add(new OdoPoint(d.StartUtc, d.StartOdometerKm)); line.Add(new OdoPoint(eu, e));
        }
        var clean = UsageModel.CleanOdometer(line);
        var fills = await db.FleetFuelFills.AsNoTracking().Where(f => f.VehicleId == v.Id && f.Utc >= since)
            .Select(f => new BillPoint(f.Utc, f.Litres)).ToListAsync(ct);
        var m = UsageModel.Measure(clean, fills, s.MinKmToMeasure);
        v.MeasuredLPer100Km = m?.LPer100Km; v.MeasuredKm = m?.Km; v.MeasuredLitres = m?.Litres; v.MeasuredUtc = m is null ? null : DateTime.UtcNow;
    }

    /// <summary>
    /// ENOC VIP statement (Excel or CSV): Date, Tag (or Plate), Litres (Quantity), Amount, Product. Rows are matched to vehicles
    /// by VIP tag number, then plate. The same row uploaded twice is stored once.
    /// </summary>
    public async Task<object> ImportVipStatementAsync(List<string[]> rows, Guid byId, CancellationToken ct = default)
    {
        if (rows.Count < 2) return new { added = 0, skipped = 0, unmatched = new List<string>(), message = "The file has no rows." };
        var head = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        int Col(params string[] names) => Array.FindIndex(head, h => names.Any(n => h.Contains(n)));
        int cDate = Col("date", "time", "التاريخ"), cTag = Col("tag", "rfid", "card", "البطاقة"), cPlate = Col("plate", "vehicle", "اللوحة"),
            cLitres = Col("litre", "liter", "qty", "quantity", "volume", "الكمية", "لتر"), cAmount = Col("amount", "aed", "total", "value", "المبلغ"),
            cProduct = Col("product", "fuel", "grade", "المنتج");
        if (cDate < 0 || cLitres < 0) return new { added = 0, skipped = 0, unmatched = new List<string>(), message = "Date and litres columns are needed." };
        var vehicles = await db.FleetVehicles.ToListAsync(ct);
        static string Key(string? x) => new string((x ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        int added = 0, skipped = 0;
        var unmatched = new HashSet<string>();
        var touched = new HashSet<Guid>();
        FleetVehicle? Match(string tag, string plate) =>
            vehicles.FirstOrDefault(x => tag.Length > 0 && Key(x.VipTagNo) == Key(tag))
            ?? vehicles.FirstOrDefault(x => plate.Length > 0 && (Key(x.PlateNo) == Key(plate) || Key(plate).EndsWith(Key(x.PlateNo)) && Key(x.PlateNo).Length >= 4));
        // v0.17.14 (audit): fills from earlier statements that matched no vehicle are linked now if the vehicle's tag or plate was added since
        var relinked = 0;
        foreach (var old in await db.FleetFuelFills.Where(f => f.VehicleId == null).ToListAsync(ct))
            if (Match(old.TagNo ?? "", old.PlateNo ?? "") is FleetVehicle ov) { old.VehicleId = ov.Id; touched.Add(ov.Id); relinked++; }
        for (var i = 1; i < rows.Count; i++)
        {
            string Cell(int c) => c >= 0 && c < rows[i].Length ? rows[i][c].Trim() : "";
            var dateText = Cell(cDate);
            DateTime local;
            if (SheetReader.ParseDate(dateText) is DateOnly dOnly) local = dOnly.ToDateTime(new TimeOnly(12, 0));
            else if (!DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)
                     && !DateTime.TryParse(dateText, CultureInfo.GetCultureInfo("en-GB"), DateTimeStyles.None, out local)) { skipped++; continue; }
            if (!double.TryParse(Cell(cLitres).Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var litres) || litres <= 0) { skipped++; continue; }
            decimal.TryParse(Cell(cAmount).Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount);
            var tag = Cell(cTag); var plate = Cell(cPlate);
            var v = Match(tag, plate);
            if (v is null) unmatched.Add(tag.Length > 0 ? tag : plate);
            var utc = DateTime.SpecifyKind(local.AddHours(-4), DateTimeKind.Utc);
            var key = $"{Key(tag)}|{Key(plate)}|{utc:yyyyMMddHHmm}|{litres:0.00}|{amount:0.00}";
            if (await db.FleetFuelFills.AnyAsync(f => f.ImportKey == key, ct)) { skipped++; continue; }
            db.FleetFuelFills.Add(new FleetFuelFill { VehicleId = v?.Id, TagNo = tag, PlateNo = plate, Utc = utc, Litres = litres, AmountAed = amount, Product = Cell(cProduct), ImportKey = key });
            if (v is not null) touched.Add(v.Id);
            added++;
        }
        await db.SaveChangesAsync(ct);
        foreach (var v in vehicles.Where(x => touched.Contains(x.Id))) await RemeasureAsync(v, ct);
        audit.Log(byId, "VipStatementImported", nameof(FleetFuelFill), null, $"{added} fills added, {skipped} skipped, {relinked} earlier fills linked");
        await db.SaveChangesAsync(ct);
        return new { added, skipped, relinked, unmatched = unmatched.Where(u => u.Length > 0).ToList() };
    }

    // ------------------------------------------------------------------ records and renewals
    /// <summary>A confirmed record moves the vehicle's renewal dates and next service forward (points 23, 24).</summary>
    public static void ApplyRecord(IServicedVehicle v, FleetVehicleRecord r)
    {
        if (!r.Confirmed) return;
        if (r.ExpiryDate is DateOnly exp)
        {
            if (r.Kind == VehicleRecordKind.Registration && (v.RegistrationExpiry is null || exp > v.RegistrationExpiry)) v.RegistrationExpiry = exp;
            if (r.Kind == VehicleRecordKind.Insurance && (v.InsuranceExpiry is null || exp > v.InsuranceExpiry)) v.InsuranceExpiry = exp;
        }
        if (r.Kind == VehicleRecordKind.Service)
        {
            if (v.ServiceIntervalMonths is int mo) { var next = r.Date.AddMonths(mo); if (v.NextServiceDate is null || next > v.NextServiceDate) v.NextServiceDate = next; }
            if (v.ServiceIntervalKm is int ikm && r.OdometerKm is double km) { var next = km + ikm; if (v.NextServiceKm is null || next > v.NextServiceKm) v.NextServiceKm = next; }
        }
        if (r.OdometerKm is double o && o > (v.LastOdometerKm ?? 0)) v.LastOdometerKm = o;
        if (r.Kind == VehicleRecordKind.Purchase && v is FleetVehicle fv)
        {
            fv.AcquiredDate ??= r.Date;
            if (r.CostAed is decimal c && fv.PurchasePriceAed is null) fv.PurchasePriceAed = c;
        }
    }

    /// <summary>v0.17.3 (agreed 26 Dec 2026): a confirmed workshop bill with an oil change sets the next oil change. The km written
    /// on the bill or sticker is used; when none is written, the gap between the last two oil changes (Tarahum uses 5,000 or
    /// 10,000 km), else 5,000 km to be safe.</summary>
    public static void ApplyOil(IServicedVehicle v, FleetVehicleRecord r, AiService.BillRead? read, double? prevOilKm)
    {
        if (!r.Confirmed || read is null || !read.OilChange) return;
        if (v.OilLastDate is DateOnly ld && r.Date < ld) return;   // an older bill does not move it back
        v.OilLastDate = r.Date; v.OilLastKm = r.OdometerKm ?? v.OilLastKm;
        if (read.NextServiceKm is double nk && r.OdometerKm is double ok && nk > ok && nk - ok <= 30000) { v.OilNextKm = nk; v.OilNextSource = "the km written on the bill"; }
        else if (read.NextServiceKm is double iv && iv >= 2000 && iv <= 20000 && r.OdometerKm is double ok2) { v.OilNextKm = ok2 + iv; v.OilNextSource = "the km written on the bill"; }
        else if (r.OdometerKm is double ok3)
        {
            var gap = prevOilKm is double p && ok3 - p is var g && g >= 3000 && g <= 20000 ? Math.Round(g / 1000) * 1000 : 5000;
            v.OilNextKm = ok3 + gap; v.OilNextSource = prevOilKm is null ? "5,000 km (no km on the bill)" : $"{gap:N0} km (as last time)";
        }
        v.OilNextDate = DateOnly.TryParse(read.NextServiceDate, out var nd) && nd > r.Date ? nd : null;
        v.UpdatedUtc = DateTime.UtcNow;
    }

    /// <summary>What runs out or is due soon: registration, insurance, permits (30 days) and services (date or km).</summary>
    public async Task<List<Renewal>> RenewalsAsync(int days, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var until = today.AddDays(days);
        var list = new List<Renewal>();
        // v0.17.15: Tarahum cars too
        var all = (await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).ToListAsync(ct)).Select(v => ((IServicedVehicle)v, v.PlateNo, "fleet"))
            .Concat((await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")).ToListAsync(ct))
                .Select(v => ((IServicedVehicle)v, v.PlateNumber, "car")));
        foreach (var (v, plateNo, kind) in all)
        {
            if (v.RegistrationExpiry is DateOnly r && r <= until) list.Add(new Renewal(v.Id, plateNo, "Registration", r, null, r < today, kind));
            if (v.InsuranceExpiry is DateOnly i && i <= until) list.Add(new Renewal(v.Id, plateNo, "Insurance", i, null, i < today, kind));
            if (v.NextServiceDate is DateOnly s && s <= until) list.Add(new Renewal(v.Id, plateNo, "Service", s, null, s < today, kind));
            if (v.NextServiceKm is double nk && v.LastOdometerKm is double lk && lk >= nk - 1000)
                list.Add(new Renewal(v.Id, plateNo, "Service", null, nk, lk >= nk, kind));
        }
        var permits = await db.FleetVehicleRecords.AsNoTracking()
            .Where(r => r.Kind == VehicleRecordKind.Permit && r.Confirmed && r.ExpiryDate != null && r.ExpiryDate <= until).ToListAsync(ct);
        var plates = await db.FleetVehicles.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        var carIds = new HashSet<Guid>();
        foreach (var c in await db.Vehicles.AsNoTracking().Where(v => v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool").Select(v => new { v.Id, v.PlateNumber }).ToListAsync(ct)) { plates.TryAdd(c.Id, c.PlateNumber); carIds.Add(c.Id); }
        foreach (var p in permits.GroupBy(p => (p.VehicleId, p.Title)).Select(g => g.MaxBy(x => x.ExpiryDate)!))
        {
            // a later permit with the same title means it was renewed
            if (await db.FleetVehicleRecords.AsNoTracking().AnyAsync(x => x.VehicleId == p.VehicleId && x.Kind == VehicleRecordKind.Permit && x.Title == p.Title && x.ExpiryDate > until, ct)) continue;
            list.Add(new Renewal(p.VehicleId, plates.GetValueOrDefault(p.VehicleId) ?? "", "Permit: " + p.Title, p.ExpiryDate, null, p.ExpiryDate < today, carIds.Contains(p.VehicleId) ? "car" : "fleet"));
        }
        return list.OrderBy(r => r.Due ?? DateOnly.MinValue).ToList();
    }

    public record Renewal(Guid VehicleId, string PlateNo, string What, DateOnly? Due, double? DueKm, bool Overdue, string Kind = "fleet");   // v0.17.15: Kind car = Tarahum car

    // ------------------------------------------------------------------ cost and history (points 26, 27, 29)
    public record Costs(decimal Fuel, double Litres, decimal Maintenance, decimal Renewals, decimal Other, double Km, int Collections, int Days)
    {
        public decimal Total => Fuel + Maintenance + Renewals + Other;
        public decimal? PerKm => Km > 0 ? Math.Round(Total / (decimal)Km, 2) : null;
    }

    public async Task<Costs> CostsAsync(FleetVehicle v, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
        var tu = to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == v.Id && d.StartUtc >= fu && d.StartUtc < tu && d.Status == FleetDayStatus.Completed).ToListAsync(ct);
        var fills = await db.FleetFuelFills.AsNoTracking().Where(f => f.VehicleId == v.Id && f.Utc >= fu && f.Utc < tu).ToListAsync(ct);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == v.Id && r.Confirmed && r.Date >= from && r.Date <= to && r.CostAed != null).ToListAsync(ct);
        // real fuel spend from VIP statements when uploaded for the period, otherwise the working days' estimate
        var fuel = fills.Count > 0 ? fills.Sum(f => f.AmountAed) : days.Sum(d => d.FuelCostAed ?? 0);
        // v0.17.15: petrol bills paid another way (not on the ENOC statement: no fill that day for the same amount) are added
        foreach (var b in recs.Where(r => r.Kind == VehicleRecordKind.Fuel && r.CostAed is decimal))
            if (!fills.Any(f => DateOnly.FromDateTime(f.Utc.AddHours(4)) == b.Date && Math.Abs(f.AmountAed - b.CostAed!.Value) <= 1)) fuel += b.CostAed!.Value;
        var litres = fills.Count > 0 ? fills.Sum(f => f.Litres) : days.Sum(d => d.Litres ?? 0);
        decimal Sum(params VehicleRecordKind[] k) => recs.Where(r => k.Contains(r.Kind)).Sum(r => r.CostAed ?? 0);
        var km = days.Sum(d => FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc).Km);
        var dayIds = days.Select(d => d.Id).ToList();
        var collections = await db.FleetJobs.AsNoTracking().CountAsync(j => j.DayId != null && dayIds.Contains(j.DayId.Value) && j.Status == FleetJobStatus.Collected, ct);
        return new Costs(fuel, Math.Round(litres, 1), Sum(VehicleRecordKind.Service, VehicleRecordKind.Repair, VehicleRecordKind.Tyres, VehicleRecordKind.Accident, VehicleRecordKind.CarWash),
            Sum(VehicleRecordKind.Registration, VehicleRecordKind.Insurance, VehicleRecordKind.Permit), Sum(VehicleRecordKind.Fine, VehicleRecordKind.Other),
            Math.Round(km, 0), collections, days.Count);
    }

    /// <summary>v0.17.42: costs of a Tarahum car or a staff private car (private: only what Tarahum pays - official trips - plus bills filed on it).</summary>
    public async Task<Costs> CarCostsAsync(Vehicle c, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
        var tu = to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1).AddHours(-4);
        var priv = c.Ownership is not ("TarahumAssigned" or "TarahumPool");
        var trips = await db.Trips.AsNoTracking().Where(t => t.VehicleId == c.Id && t.StartUtc >= fu && t.StartUtc < tu && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.EstimatedCostAed, t.FinalDistanceKm, t.IsPersonal, t.OfficialKm, t.OfficialCostAed }).ToListAsync(ct);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == c.Id && r.Confirmed && r.Date >= from && r.Date <= to && r.CostAed != null).ToListAsync(ct);
        var bills = recs.Where(r => r.Kind == VehicleRecordKind.Fuel).Sum(r => r.CostAed ?? 0);
        decimal fuel; double km;
        if (priv) { var off = trips.Where(t => !t.IsPersonal).ToList(); km = off.Sum(t => t.OfficialKm ?? t.FinalDistanceKm ?? 0); fuel = off.Sum(t => t.OfficialCostAed ?? t.EstimatedCostAed ?? 0) + bills; }
        else { km = trips.Sum(t => t.FinalDistanceKm ?? 0); fuel = bills > 0 ? bills : trips.Sum(t => t.EstimatedCostAed ?? 0); }
        decimal Sum(params VehicleRecordKind[] k) => recs.Where(r => k.Contains(r.Kind)).Sum(r => r.CostAed ?? 0);
        return new Costs(Math.Round(fuel, 2), 0, Sum(VehicleRecordKind.Service, VehicleRecordKind.Repair, VehicleRecordKind.Tyres, VehicleRecordKind.Accident, VehicleRecordKind.CarWash),
            Sum(VehicleRecordKind.Registration, VehicleRecordKind.Insurance, VehicleRecordKind.Permit), Sum(VehicleRecordKind.Fine, VehicleRecordKind.Other, VehicleRecordKind.Purchase),
            Math.Round(km, 0), 0, trips.Count);
    }

    /// <summary>Every dated event of the vehicle, newest first: records, documents and each month's fuel (point 26).</summary>
    public async Task<List<object>> TimelineAsync(FleetVehicle v, CancellationToken ct = default)
    {
        var list = new List<(DateOnly Date, object Row)>();
        foreach (var r in await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == v.Id).ToListAsync(ct))
            list.Add((r.Date, new { type = "record", r.Id, date = r.Date.ToString("yyyy-MM-dd"), kind = r.Kind.ToString(), r.Title, r.Details, r.Workshop, r.CostAed,
                r.OdometerKm, expiryDate = r.ExpiryDate?.ToString("yyyy-MM-dd"), r.ReferenceNo, hasDocument = r.DocumentPath != null, r.DocumentName, r.Confirmed, r.EstimateAed, r.Supporting, r.SharePct, warnings = r.Warnings }));
        var days = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == v.Id && d.Status == FleetDayStatus.Completed)
            .Select(d => new { d.StartUtc, d.EndUtc, d.Litres, d.FuelCostAed, d.GpsKm, d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm }).ToListAsync(ct);
        var fills = await db.FleetFuelFills.AsNoTracking().Where(f => f.VehicleId == v.Id).Select(f => new { f.Utc, f.Litres, f.AmountAed }).ToListAsync(ct);
        var months = days.Select(d => PriceService.UaeMonth(d.StartUtc)).Concat(fills.Select(f => PriceService.UaeMonth(f.Utc))).Distinct();
        foreach (var m in months)
        {
            var md = days.Where(d => PriceService.UaeMonth(d.StartUtc) == m).ToList();
            var mf = fills.Where(f => PriceService.UaeMonth(f.Utc) == m).ToList();
            list.Add((m.AddMonths(1).AddDays(-1), new
            {
                type = "fuel", date = m.ToString("yyyy-MM"), days = md.Count,
                km = Math.Round(md.Sum(d => FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc).Km)),
                litres = Math.Round(mf.Count > 0 ? mf.Sum(f => f.Litres) : md.Sum(d => d.Litres ?? 0), 1),
                costAed = mf.Count > 0 ? mf.Sum(f => f.AmountAed) : md.Sum(d => d.FuelCostAed ?? 0), fromStatement = mf.Count > 0,
            }));
        }
        if (v.AcquiredDate is DateOnly acq) list.Add((acq, new { type = "acquired", date = acq.ToString("yyyy-MM-dd"), v.PurchasePriceAed }));
        return list.OrderByDescending(x => x.Date).Select(x => x.Row).ToList();
    }

    /// <summary>Tarahum-branded cost and history report for one vehicle over any period (point 27).</summary>
    public async Task<string> ReportHtmlAsync(FleetVehicle v, DateOnly from, DateOnly to, bool ar, CancellationToken ct = default)
    {
        string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        string L(string en, string a) => ar ? a : en;
        string A(decimal x) => x.ToString("N0", CultureInfo.InvariantCulture);
        var c = await CostsAsync(v, from, to, ct);
        var lp = await FigureAsync(v, ct);
        var s = await settings.GetAsync();
        var years = Math.Max(1, (to.DayNumber - from.DayNumber + 1) / 365.0);
        var nextYear = c.Total / (decimal)years;      // the period's yearly average
        var timeline = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == v.Id && r.Confirmed).OrderByDescending(r => r.Date).ToListAsync(ct);
        var sb = new StringBuilder();
        sb.Append($"<table><tr><th>{L("Vehicle", "المركبة")}</th><td>{E(v.PlateNo)} · {E(v.Make)} {E(v.Model)} {v.Year} · {E(v.Type)}</td><th>{L("Fuel", "الوقود")}</th><td>{v.Fuel} · {lp:0.#} L/100 km ({FleetCalc.FleetFigureSource(v.MeasuredLPer100Km, v.OfficialLPer100Km, v.LPer100Km)})</td></tr>");
        sb.Append($"<tr><th>{L("Registration until", "التسجيل حتى")}</th><td>{v.RegistrationExpiry:dd MMM yyyy}</td><th>{L("Insurance until", "التأمين حتى")}</th><td>{v.InsuranceExpiry:dd MMM yyyy}</td></tr></table>");
        sb.Append("<div class=\"tiles\">");
        sb.Append($"<div class=\"tile\">{L("Total spend", "إجمالي الإنفاق")}<b>{A(c.Total)} AED</b></div>");
        sb.Append($"<div class=\"tile\">{L("Fuel", "الوقود")}<b>{A(c.Fuel)} AED</b>{c.Litres:0} L</div>");
        sb.Append($"<div class=\"tile\">{L("Maintenance", "الصيانة")}<b>{A(c.Maintenance)} AED</b></div>");
        sb.Append($"<div class=\"tile\">{L("Registration and insurance", "التسجيل والتأمين")}<b>{A(c.Renewals)} AED</b></div>");
        sb.Append($"<div class=\"tile\">{L("Cost per km", "التكلفة لكل كم")}<b>{(c.PerKm is decimal pk ? pk.ToString("0.00") : "—")} AED</b>{c.Km:N0} km</div>");
        sb.Append($"<div class=\"tile\">{L("Collections", "عمليات الجمع")}<b>{c.Collections}</b>{c.Days} {L("working days", "يوم عمل")}</div></div>");
        sb.Append($"<p>{L("Estimated running cost for the next year (this period's yearly average)", "التكلفة التشغيلية التقديرية للعام القادم (متوسط هذه الفترة السنوي)")}: <b>{A(nextYear)} AED</b></p>");
        if (v.MarketValueLowAed is decimal mv)
            sb.Append($"<p>{L("Current market value (estimate, low end)", "القيمة السوقية الحالية (تقديرية، الحد الأدنى)")}: <b>{A(mv)} AED</b> ({A(mv)}–{A(v.MarketValueHighAed ?? mv)} AED, {v.MarketValueUtc:dd MMM yyyy})</p>");
        sb.Append($"<h2>{L("Timeline", "السجل الزمني")}</h2><table><tr><th>{L("Date", "التاريخ")}</th><th>{L("What", "البند")}</th><th>{L("Details", "التفاصيل")}</th><th class=\"n\">km</th><th class=\"n\">AED</th></tr>");
        foreach (var r in timeline)
            sb.Append($"<tr><td>{r.Date:dd MMM yyyy}</td><td>{E(r.Kind.ToString())}: {E(r.Title)}</td><td>{E(r.Details)}{(r.ExpiryDate is DateOnly x ? $" · {L("until", "حتى")} {x:dd MMM yyyy}" : "")}{(r.Workshop is null ? "" : " · " + E(r.Workshop))}</td><td class=\"n\">{r.OdometerKm:N0}</td><td class=\"n\">{(r.CostAed is decimal cc ? A(cc) : "")}</td></tr>");
        if (v.AcquiredDate is DateOnly acq) sb.Append($"<tr><td>{acq:dd MMM yyyy}</td><td>{L("Acquired by Tarahum", "تاريخ امتلاك تراحم")}</td><td></td><td></td><td class=\"n\">{(v.PurchasePriceAed is decimal pp ? A(pp) : "")}</td></tr>");
        sb.Append("</table>");
        sb.Append($"<div class=\"note\">{L($"Fuel from ENOC VIP statements where uploaded, otherwise estimated from the working days. UAE driving factor {s.UaeDrivingFactor:0.00}.", $"الوقود من كشوف ENOC VIP عند رفعها، وإلا فهو تقديري من أيام العمل. معامل القيادة في الإمارات {s.UaeDrivingFactor:0.00}.")}</div>");
        var web = env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        return FleetReportService.Shell(web, ar, L("Vehicle cost and history report", "تقرير تكاليف وسجل المركبة"), $"{v.PlateNo} · {from:dd MMM yyyy} – {to:dd MMM yyyy}", sb.ToString());
    }

    /// <summary>Across all vehicles (point 29): renewals, overdue services, spend, fuel by month and the costliest to run.</summary>
    public async Task<object> FleetReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var rows = new List<object>();
        var costs = new List<(FleetVehicle V, Costs C)>();
        foreach (var v in await db.FleetVehicles.AsNoTracking().OrderBy(v => v.PlateNo).ToListAsync(ct))
            costs.Add((v, await CostsAsync(v, from, to, ct)));
        var fu = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
        var tu = to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu && d.Status == FleetDayStatus.Completed)
            .Select(d => new { d.VehicleId, d.StartUtc, d.FuelCostAed }).ToListAsync(ct);
        var fills = await db.FleetFuelFills.AsNoTracking().Where(f => f.Utc >= fu && f.Utc < tu && f.VehicleId != null).Select(f => new { f.VehicleId, f.Utc, f.AmountAed }).ToListAsync(ct);
        // v0.17.42 (agreed 29 Dec 2026): Tarahum cars and staff private cars are in the same list
        var carCosts = new List<(Vehicle V, Costs C)>();
        foreach (var c in await db.Vehicles.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.PlateNumber).ToListAsync(ct))
            carCosts.Add((c, await CarCostsAsync(c, from, to, ct)));
        var carOwners = await db.Employees.AsNoTracking().Where(e => carCosts.Select(x => x.V.EmployeeId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var fuelByMonth = costs.Select(x => new
        {
            vehicleId = x.V.Id, x.V.PlateNo,
            months = Enumerable.Range(0, Math.Max(1, (to.Year - from.Year) * 12 + to.Month - from.Month + 1)).Select(i => new DateOnly(from.Year, from.Month, 1).AddMonths(i)).Select(m =>
            {
                var f = fills.Where(z => z.VehicleId == x.V.Id && PriceService.UaeMonth(z.Utc) == m).ToList();
                return new { month = m.ToString("yyyy-MM"), costAed = f.Count > 0 ? f.Sum(z => z.AmountAed) : days.Where(d => d.VehicleId == x.V.Id && PriceService.UaeMonth(d.StartUtc) == m).Sum(d => d.FuelCostAed ?? 0) };
            }),
        });
        return new
        {
            renewals = await RenewalsAsync(60, ct),
            vehicles = costs.Select(x => new
            {
                x.V.Id, x.V.PlateNo, x.V.Name, x.V.Type, status = x.V.Status.ToString(), x.C.Fuel, x.C.Litres, x.C.Maintenance, x.C.Renewals, x.C.Other, total = x.C.Total,
                x.C.Km, perKm = x.C.PerKm, x.C.Collections, marketValueLowAed = x.V.MarketValueLowAed, kind = "fleet", owner = (string?)null,
            }).Concat(carCosts.Select(x => new
            {
                x.V.Id, PlateNo = x.V.PlateNumber, Name = $"{x.V.Make} {x.V.Model}".Trim(), Type = "Car", status = x.V.IsActive ? "" : "Inactive", x.C.Fuel, x.C.Litres, x.C.Maintenance, x.C.Renewals, x.C.Other, total = x.C.Total,
                x.C.Km, perKm = x.C.PerKm, x.C.Collections, marketValueLowAed = (decimal?)null, kind = x.V.Ownership is "TarahumAssigned" or "TarahumPool" ? "car" : "private", owner = carOwners.GetValueOrDefault(x.V.EmployeeId),
            })).OrderByDescending(x => x.total),
            fuelByMonth,
            byType = costs.GroupBy(x => x.V.Type).Select(g => new { type = g.Key, count = g.Count(), active = g.Count(x => x.V.IsActive) }),
        };
    }
}
