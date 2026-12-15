// The car's real consumption: its own ENOC bills ÷ its own odometer km (v0.9.7 rules).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class ConsumptionService(AppDbContext db, SettingsService settings)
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

    /// <summary>Sets the starting figure from the model / engine (if not set yet) and re-measures from bills.</summary>
    public async Task RefreshAsync(Vehicle v, CancellationToken ct = default)
    {
        if (v.StartingFigureSource is null or "model" or "engine size")
        {
            var start = UsageModel.StartingFigure(v.Make, v.Model, v.EngineLitres, v.Cylinders);
            if (start is { } st && st.L100 > 0) { v.RatedLPer100Km = st.L100; v.CityFactor = 1.0; v.StartingFigureSource = st.Source; }
        }
        var s = await settings.GetAsync();
        var line = await OdometerLineAsync(v.Id, ct);
        var since = DateTime.UtcNow.AddDays(-180);
        var bills = await db.FuelReceipts.AsNoTracking()
            .Where(r => r.VehicleId == v.Id && r.Status != ReceiptStatus.Rejected && r.ReceiptUtc >= since)
            .Select(r => new BillPoint(r.ReceiptUtc, r.Litres)).ToListAsync(ct);
        var m = UsageModel.Measure(line, bills, s.MinKmToMeasure);
        v.MeasuredLPer100Km = m?.LPer100Km;
        v.MeasuredKm = m?.Km;
        v.MeasuredLitres = m?.Litres;
        v.MeasuredFromUtc = m?.FromUtc;
        v.MeasuredToUtc = m?.ToUtc;
    }
}
