// v0.17.26 (agreed with Faraz Moula, 28 Dec 2026): the vehicle's papers - the registration card (Mulkiya) and the insurance are the
// only required documents, and these 7 details are the only required details: plate number with code (and emirate), registration
// expiry, insurance expiry, first registration date, engine number, chassis number and insurer. Tarahum AI reads them from the
// uploaded mulkiya / insurance (photo or PDF) and fills them in. Missing ones go on the supervisors' To-do list every week.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record PapersDetails
{
    public string? PlateCode { get; init; }
    public string? PlateNo { get; init; }
    public string? Emirate { get; init; }
    public string? FirstRegistration { get; init; }   // yyyy-MM-dd
    public string? EngineNo { get; init; }
    public string? ChassisNo { get; init; }
    public string? Insurer { get; init; }
    public string? PolicyNo { get; init; }
    public string? InsuranceType { get; init; }
    public string? TcNo { get; init; }
    public string? Owner { get; init; }
    public string? Colour { get; init; }
    public string? Origin { get; init; }
    public int? Seats { get; init; }
    public double? EmptyWeightKg { get; init; }
    public double? GrossWeightKg { get; init; }
}

public static class VehiclePapers
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static string Key(Guid id) => "Veh.Papers." + id;

    /// <summary>The 7 required details, with their labels (the same order everywhere).</summary>
    public static readonly (string Key, string Label)[] Required =
    {
        ("plate", "Plate number with code"), ("registrationExpiry", "Registration expiry"), ("insuranceExpiry", "Insurance expiry"),
        ("firstRegistration", "First registration date"), ("engineNo", "Engine number"), ("chassisNo", "Chassis number"), ("insurer", "Insurer name"),
    };

    public static async Task<PapersDetails> GetAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(x => x.Key == Key(id)).Select(x => x.Value).FirstOrDefaultAsync(ct);
        try { return v is null ? new PapersDetails() : JsonSerializer.Deserialize<PapersDetails>(v, J) ?? new PapersDetails(); } catch { return new PapersDetails(); }
    }

    public static async Task SetAsync(AppDbContext db, Guid id, PapersDetails d, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == Key(id), ct);
        var val = JsonSerializer.Serialize(d, J);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = Key(id), Value = val }); else row.Value = val;
    }

    /// <summary>Which of the 7 required details and the 2 required documents are still missing (labels).</summary>
    public static async Task<(List<string> Details, List<string> Docs)> MissingAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var d = await GetAsync(db, id, ct);
        IServicedVehicle? v = (IServicedVehicle?)await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        var miss = new List<string>();
        if (string.IsNullOrWhiteSpace(d.PlateNo) || string.IsNullOrWhiteSpace(d.PlateCode)) miss.Add("Plate number with code");
        if (v?.RegistrationExpiry is null) miss.Add("Registration expiry");
        if (v?.InsuranceExpiry is null) miss.Add("Insurance expiry");
        if (string.IsNullOrWhiteSpace(d.FirstRegistration)) miss.Add("First registration date");
        if (string.IsNullOrWhiteSpace(d.EngineNo)) miss.Add("Engine number");
        if (string.IsNullOrWhiteSpace(d.ChassisNo)) miss.Add("Chassis number");
        if (string.IsNullOrWhiteSpace(d.Insurer)) miss.Add("Insurer name");
        var kinds = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id && r.DocumentPath != null && (r.Kind == VehicleRecordKind.Registration || r.Kind == VehicleRecordKind.Insurance))
            .Select(r => r.Kind).Distinct().ToListAsync(ct);
        var docs = new List<string>();
        if (!kinds.Contains(VehicleRecordKind.Registration)) docs.Add("Registration card (Mulkiya)");
        if (!kinds.Contains(VehicleRecordKind.Insurance)) docs.Add("Insurance");
        return (miss, docs);
    }
}
