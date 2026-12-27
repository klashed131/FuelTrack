// Named places and home (v0.11): puts "Dubai Radio" or "Home" on trips instead of coordinates,
// suggests places a person keeps going to, and works out time spent at a place between two trips.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class PlacesService(AppDbContext db)
{
    public const double HomeRadiusM = 200, SameSpotM = 300;
    private List<Place>? _places;
    private FuelTrack.Core.Rules.RuleSettings? _rules;
    public const string OfficeName = "Tarahum office";

    public async Task<List<Place>> AllAsync(CancellationToken ct = default) =>
        _places ??= await db.Places.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);

    /// <summary>"Home" (when the person saved one and is within 200 m), else the nearest named place within its radius.</summary>
    public async Task<string?> NameAsync(double? lat, double? lng, double? homeLat, double? homeLng, CancellationToken ct = default)
    {
        if (lat is not double la || lng is not double lo) return null;
        // v0.17.21: anywhere within the office radius (500 m) is the Tarahum office
        _rules ??= await new SettingsService(db).GetAsync();
        if (_rules.AtOffice(la, lo)) return OfficeName;
        if (homeLat is double hl && homeLng is double hg && GeoMath.HaversineKm(la, lo, hl, hg) * 1000 <= HomeRadiusM) return "Home";
        return (await AllAsync(ct))
            .Select(p => (p, d: GeoMath.HaversineKm(la, lo, p.Lat, p.Lng) * 1000))
            .Where(x => x.d <= x.p.RadiusM).OrderBy(x => x.d).Select(x => x.p.Name).FirstOrDefault();
    }

    /// <summary>Spots where this person started or ended 3+ trips (last 90 days) that have no name yet.</summary>
    public async Task<List<(double Lat, double Lng, int Visits)>> SuggestAsync(Employee me, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.AddDays(-90);
        var ends = await db.Trips.AsNoTracking().Where(t => t.EmployeeId == me.Id && t.StartUtc >= since && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.StartLat, t.StartLng, t.EndLat, t.EndLng }).ToListAsync(ct);
        var pts = ends.SelectMany(e => new[] { ((double?)e.StartLat, (double?)e.StartLng), (e.EndLat, e.EndLng) })
            .Where(p => p.Item1 is double a && p.Item2 is double b && (a != 0 || b != 0)).Select(p => (Lat: p.Item1!.Value, Lng: p.Item2!.Value)).ToList();
        var places = await AllAsync(ct);
        var clusters = new List<(double Lat, double Lng, int Visits)>();
        foreach (var p in pts)
        {
            var i = clusters.FindIndex(c => GeoMath.HaversineKm(c.Lat, c.Lng, p.Lat, p.Lng) * 1000 <= 150);
            if (i < 0) clusters.Add((p.Lat, p.Lng, 1));
            else { var c = clusters[i]; clusters[i] = ((c.Lat * c.Visits + p.Lat) / (c.Visits + 1), (c.Lng * c.Visits + p.Lng) / (c.Visits + 1), c.Visits + 1); }
        }
        var rules = _rules ??= await new SettingsService(db).GetAsync();
        return clusters.Where(c => c.Visits >= 3
                && NoPlaceNear(places, c) && !rules.AtOffice(c.Lat, c.Lng) && !(me.HomeLat is double hl && me.HomeLng is double hg && GeoMath.HaversineKm(c.Lat, c.Lng, hl, hg) * 1000 <= HomeRadiusM))
            .OrderByDescending(c => c.Visits).Take(3).ToList();

        static bool NoPlaceNear(List<Place> places, (double Lat, double Lng, int Visits) c) =>
            !places.Any(p => GeoMath.HaversineKm(c.Lat, c.Lng, p.Lat, p.Lng) * 1000 <= Math.Max(p.RadiusM, 150));
    }

    public record Stay(double Minutes, string? Place);

    /// <summary>Time between the end of the previous trip and the start of each trip, when both are at the same spot
    /// (within 300 m, gap under 24 h). Shown only; not counted as work time.</summary>
    public async Task<Dictionary<Guid, Stay>> StaysBeforeAsync(IReadOnlyCollection<(Guid Id, Guid EmployeeId, DateTime StartUtc, double StartLat, double StartLng)> trips, CancellationToken ct = default)
    {
        var res = new Dictionary<Guid, Stay>();
        if (trips.Count == 0) return res;
        var emps = trips.Select(t => t.EmployeeId).Distinct().ToList();
        var from = trips.Min(t => t.StartUtc).AddHours(-24);
        var to = trips.Max(t => t.StartUtc);
        var prev = await db.Trips.AsNoTracking()
            .Where(t => emps.Contains(t.EmployeeId) && t.EndUtc != null && t.EndUtc >= from && t.EndUtc <= to && t.EndLat != null && t.Status != TripStatus.Cancelled)
            .Select(t => new { t.Id, t.EmployeeId, EndUtc = t.EndUtc!.Value, EndLat = t.EndLat!.Value, EndLng = t.EndLng!.Value, t.EndPlace }).ToListAsync(ct);
        foreach (var t in trips)
        {
            var p = prev.Where(x => x.EmployeeId == t.EmployeeId && x.Id != t.Id && x.EndUtc <= t.StartUtc).MaxBy(x => x.EndUtc);
            if (p is null || (t.StartUtc - p.EndUtc).TotalHours > 24) continue;
            if (GeoMath.HaversineKm(p.EndLat, p.EndLng, t.StartLat, t.StartLng) * 1000 > SameSpotM) continue;
            var mins = Math.Round((t.StartUtc - p.EndUtc).TotalMinutes);
            if (mins >= 1) res[t.Id] = new Stay(mins, p.EndPlace);
        }
        return res;
    }
}
