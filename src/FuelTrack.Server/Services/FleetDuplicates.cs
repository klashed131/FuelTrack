// v0.13.42 (agreed 23 Dec 2026): duplicate donor requests.
// Same donor NAME and PHONE, never visited: the request with the most details (map, phone, address, items, driver) is kept,
// anything the others had that it lacks is copied into it, and the others are archived (deleted after 30 days).
// Same phone with another name, or same name with another phone: listed for an admin to decide.
// Visited requests (history, items, photos, reports) are never touched.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class FleetDuplicates
{
    public const int DeleteAfterDays = 30;
    public static string Name(string? s) => string.Join(' ', new string((s ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
        .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    /// <summary>The last 9 digits: 0501234567, +971 50 123 4567 and 501234567 are the same phone.</summary>
    public static string Phone(string? s) { var d = new string((s ?? "").Where(char.IsDigit).ToArray()); return d.Length > 9 ? d[^9..] : d; }
    public static int Completeness(FleetJob j) =>
        (j.Lat != null || !string.IsNullOrWhiteSpace(j.MapLink) ? 8 : 0) + (Phone(j.DonorPhone).Length >= 7 ? 4 : 0) +
        (!string.IsNullOrWhiteSpace(j.Address) ? 2 : 0) + (!string.IsNullOrWhiteSpace(j.Items) ? 2 : 0) + (j.DriverId != null ? 1 : 0) + (!string.IsNullOrWhiteSpace(j.Notes) ? 1 : 0);

    private static IQueryable<FleetJob> Open(AppDbContext db) => db.FleetJobs.Where(j => j.Status == FleetJobStatus.Pending && j.ArrivedUtc == null);

    /// <summary>Archives exact duplicates (same name and phone). Returns how many were archived.</summary>
    public static async Task<int> ArchiveExactAsync(AppDbContext db, CancellationToken ct)
    {
        var open = await Open(db).ToListAsync(ct);
        if (open.Count < 2) return 0;
        var ids = open.Select(j => j.Id).ToList();
        var withItems = (await db.FleetItems.Where(i => ids.Contains(i.JobId)).Select(i => i.JobId).Distinct().ToListAsync(ct)).ToHashSet();
        var n = 0;
        foreach (var g in open.Where(j => !withItems.Contains(j.Id) && Phone(j.DonorPhone).Length >= 7 && Name(j.DonorName).Length > 0)
                     .GroupBy(j => Name(j.DonorName) + "|" + Phone(j.DonorPhone)).Where(g => g.Count() > 1))
        {
            var keep = g.OrderByDescending(Completeness).ThenBy(j => j.Date).ThenBy(j => j.CreatedUtc).First();
            foreach (var o in g.Where(j => j.Id != keep.Id))
            {
                // what the kept one lacks comes from the duplicate
                if (keep.Lat == null && o.Lat != null) { keep.Lat = o.Lat; keep.Lng = o.Lng; }
                if (string.IsNullOrWhiteSpace(keep.MapLink)) keep.MapLink = o.MapLink;
                if (string.IsNullOrWhiteSpace(keep.Address)) keep.Address = o.Address;
                if (string.IsNullOrWhiteSpace(keep.Items)) keep.Items = o.Items;
                if (string.IsNullOrWhiteSpace(keep.Notes)) keep.Notes = o.Notes;
                keep.DriverId ??= o.DriverId;
                o.ArchivedUtc = DateTime.UtcNow; o.DuplicateOfId = keep.Id; o.DayId = null; o.UpdatedUtc = DateTime.UtcNow;
                o.ArchivedReason = $"Same donor and phone as the request of {keep.Date:d MMM} (kept the one with the full details).";
                n++;
            }
            keep.UpdatedUtc = DateTime.UtcNow;
        }
        if (n > 0) await db.SaveChangesAsync(ct);
        return n;
    }

    public record Pair(Guid A, Guid B, string Why);

    /// <summary>Same phone with another name, or same name with another phone (open requests): the admin decides.</summary>
    public static async Task<List<Pair>> PossibleAsync(AppDbContext db, CancellationToken ct)
    {
        var open = await Open(db).ToListAsync(ct);
        var ignored = await IgnoredAsync(db, ct);
        var pairs = new List<Pair>();
        string K(Guid a, Guid b) => string.CompareOrdinal(a.ToString(), b.ToString()) < 0 ? $"{a}|{b}" : $"{b}|{a}";
        for (var i = 0; i < open.Count; i++)
            for (var k = i + 1; k < open.Count; k++)
            {
                var a = open[i]; var b = open[k];
                var pa = Phone(a.DonorPhone); var pb = Phone(b.DonorPhone); var na = Name(a.DonorName); var nb = Name(b.DonorName);
                string? why = null;
                if (pa.Length >= 7 && pa == pb && na != nb) why = "Same phone, different name";
                else if (na.Length >= 3 && na == nb && pa != pb) why = "Same name, different phone";
                if (why != null && !ignored.Contains(K(a.Id, b.Id))) pairs.Add(new Pair(a.Id, b.Id, why));
            }
        return pairs;
    }

    private const string IgnoreKey = "Fleet.Duplicates.Ignored";
    public static async Task<HashSet<string>> IgnoredAsync(AppDbContext db, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(x => x.Key == IgnoreKey).Select(x => x.Value).FirstOrDefaultAsync(ct);
        return v is null ? new() : (JsonSerializer.Deserialize<HashSet<string>>(v) ?? new());
    }
    public static async Task IgnoreAsync(AppDbContext db, Guid a, Guid b, CancellationToken ct)
    {
        var set = await IgnoredAsync(db, ct);
        set.Add(string.CompareOrdinal(a.ToString(), b.ToString()) < 0 ? $"{a}|{b}" : $"{b}|{a}");
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == IgnoreKey, ct);
        if (row is null) db.AppSettings.Add(row = new AppSetting { Key = IgnoreKey });
        row.Value = JsonSerializer.Serialize(set);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Archived duplicates older than 30 days (never visited) are deleted.</summary>
    public static async Task<int> PurgeAsync(AppDbContext db, CancellationToken ct)
    {
        var cut = DateTime.UtcNow.AddDays(-DeleteAfterDays);
        var old = await db.FleetJobs.IgnoreQueryFilters().Where(j => j.ArchivedUtc != null && j.ArchivedUtc < cut && j.ArrivedUtc == null && j.Status == FleetJobStatus.Pending).ToListAsync(ct);
        if (old.Count == 0) return 0;
        var ids = old.Select(j => j.Id).ToList();
        if (await db.FleetItems.AnyAsync(i => ids.Contains(i.JobId), ct)) old = old.Where(j => !db.FleetItems.Any(i => i.JobId == j.Id)).ToList();
        db.FleetJobs.RemoveRange(old);
        await db.SaveChangesAsync(ct);
        return old.Count;
    }
}
