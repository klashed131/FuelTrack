// The car's real consumption: its own ENOC bills ÷ its own odometer km (v0.9.7 rules).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class ConsumptionService(AppDbContext db, SettingsService settings, IWebHostEnvironment env)
{
    /// <summary>The car's odometer line: trip readings that were trusted for the trip distance, plus odometers on bills.</summary>
    public async Task<List<OdoPoint>> OdometerLineAsync(Guid vehicleId, CancellationToken ct = default)
    {
        var trips = await db.Trips.AsNoTracking()
            .Where(t => t.VehicleId == vehicleId && t.Status != TripStatus.Cancelled && t.StartOdometerKm != null && t.EndOdometerKm != null
                        && t.DistanceSource == DistanceSource.Odometer)
            .Select(t => new { t.StartUtc, t.EndUtc, t.StartOdometerKm, t.EndOdometerKm }).ToListAsync(ct);
        var pts = new List<OdoPoint>();
        foreach (var t in trips)
        {
            pts.Add(new OdoPoint(t.StartUtc, t.StartOdometerKm!.Value));
            pts.Add(new OdoPoint(t.EndUtc ?? t.StartUtc, t.EndOdometerKm!.Value));
        }
        var bills = await db.FuelReceipts.AsNoTracking()
            .Where(r => r.VehicleId == vehicleId && r.OdometerKm != null && r.OdometerKm > 0 && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.ReceiptUtc, r.OdometerKm }).ToListAsync(ct);
        pts.AddRange(bills.Select(b => new OdoPoint(b.ReceiptUtc, b.OdometerKm!.Value)));
        return UsageModel.CleanOdometer(pts);
    }

    /// <summary>
    /// v0.12 (points 32, 33): the car's figure = the maker's combined figure from the one car list × the UAE driving factor in
    /// the policy, unless the office set the maker's figure by hand with its source ("manual"). Then re-measures the car from
    /// its bills (all bills, Tarahum's and personal) - a check only, never the figure used.
    /// </summary>
    public async Task RefreshAsync(Vehicle v, CancellationToken ct = default)
    {
        var rules = await settings.GetAsync();
        v.CityFactor = rules.UaeDrivingFactor;
        if (v.StartingFigureSource != "manual")
        {
            var web = env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (CarCatalog.Find(web, v.Make, v.Model) is { } cat)
            {
                v.RatedLPer100Km = cat.L100; v.StartingFigureSource = "catalog";
                v.FigureSourceNote = $"Tarahum car list: {cat.Make} {cat.Name}, maker's combined figure {cat.L100:0.0} L/100 km";
            }
            else if (v.EngineLitres is double e and > 0)
            {
                v.RatedLPer100Km = Math.Round(UsageModel.ForEngine(e, v.Cylinders) / rules.UaeDrivingFactor, 1); v.StartingFigureSource = "engine size";
                v.FigureSourceNote = $"Not in the car list: estimated from a {e:0.0} L engine. The office can enter the maker's figure.";
            }
        }
        var s = await settings.GetAsync();
        var line = await OdometerLineAsync(v.Id, ct);
        var since = DateTime.UtcNow.AddDays(-180);
        var bills = await db.FuelReceipts.AsNoTracking()
            .Where(r => r.VehicleId == v.Id && r.Status != ReceiptStatus.Rejected && r.ReceiptUtc >= since)   // personal bills included: every litre the car burned
            .Select(r => new BillPoint(r.ReceiptUtc, r.Litres)).ToListAsync(ct);
        var m = UsageModel.Measure(line, bills, s.MinKmToMeasure);
        v.MeasuredLPer100Km = m?.LPer100Km;
        v.MeasuredKm = m?.Km;
        v.MeasuredLitres = m?.Litres;
        v.MeasuredFromUtc = m?.FromUtc;
        v.MeasuredToUtc = m?.ToUtc;
    }
}
