using System.Text.RegularExpressions;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>v0.17.43 (asked 29 Dec 2026): every vehicle has one unique plate (code + number). The same plate number with the
/// same code - or with no code written on one of them - is the same vehicle, always. Separators, spaces and the emirate
/// written in front (DXB, Dubai...) do not matter: "P_70738", "P-70738" and "DXB P 70738" are one vehicle.</summary>
public static class Plates
{
    static readonly string[] Emirates = { "DXB", "DUBAI", "AUH", "ABUDHABI", "SHJ", "SHARJAH", "AJM", "AJMAN", "RAK", "FUJ", "FUJAIRAH", "UAQ" };

    public static (string Code, string Number) Parse(string? plate)
    {
        var u = (plate ?? "").ToUpperInvariant().Replace("ABU DHABI", "ABUDHABI").Replace("RAS AL KHAIMAH", "RAK").Replace("UMM AL QUWAIN", "UAQ");
        var parts = Regex.Matches(u, "[A-Z]+|[0-9]+").Select(m => m.Value).Where(p => !Emirates.Contains(p)).ToList();
        var num = parts.Where(p => char.IsDigit(p[0])).OrderByDescending(p => p.Length).FirstOrDefault() ?? "";
        var code = parts.FirstOrDefault(p => !char.IsDigit(p[0]) && p.Length <= 3) ?? "";
        return (code, num.TrimStart('0'));
    }

    public static bool Same(string? a, string? b)
    {
        var (ca, na) = Parse(a); var (cb, nb) = Parse(b);
        if (na.Length < 2 || na != nb) return false;
        return ca.Length == 0 || cb.Length == 0 || ca == cb;
    }

    public record Hit(Guid Id, string Kind, string Plate, string Name);

    /// <summary>The vehicle (fleet or car) that already has this plate, other than [except].</summary>
    public static async Task<Hit?> FindAsync(AppDbContext db, string? plate, Guid? except, CancellationToken ct)
    {
        var (_, num) = Parse(plate);
        if (num.Length < 2) return null;
        var fleet = await db.FleetVehicles.AsNoTracking().Where(v => v.PlateNo.Contains(num)).Select(v => new { v.Id, v.PlateNo, v.Name, v.Type }).ToListAsync(ct);
        var f = fleet.FirstOrDefault(v => v.Id != except && Same(v.PlateNo, plate));
        if (f is not null) return new Hit(f.Id, "fleet", f.PlateNo, string.IsNullOrWhiteSpace(f.Name) ? f.Type : f.Name);
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.PlateNumber.Contains(num)).Select(v => new { v.Id, v.PlateNumber, v.Make, v.Model }).ToListAsync(ct);
        var c = cars.FirstOrDefault(v => v.Id != except && Same(v.PlateNumber, plate));
        return c is null ? null : new Hit(c.Id, "car", c.PlateNumber, $"{c.Make} {c.Model}".Trim());
    }

    public static string Message(Hit h) => $"Plate {h.Plate} is already in the system ({h.Name}). One plate is one vehicle - open that one instead of adding it again.";
}
