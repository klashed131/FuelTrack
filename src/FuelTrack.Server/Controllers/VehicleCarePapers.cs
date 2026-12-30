// v0.17.26 (agreed with Faraz Moula, 28 Dec 2026): the vehicle's papers and documents viewer.
// Upload the registration card (Mulkiya) or the insurance: Tarahum AI reads it and fills the required details (a detail that already
// holds a different value is shown to confirm, never overwritten). The viewer shows which required documents are there and which are
// missing, and every document uploaded for the vehicle (bills, fuel, maintenance, others). (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

public partial class VehicleCareController
{
    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    /// <summary>A spelling slip (e.g. "Center" for Canter): at most 2 letters different.</summary>
    static bool Near(string? a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return true;
        a = a.Trim().ToLowerInvariant(); b = b.Trim().ToLowerInvariant();
        if (Math.Abs(a.Length - b.Length) > 2) return false;
        var dp = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) dp[0, j] = j;
        for (var i = 1; i <= a.Length; i++) for (var j = 1; j <= b.Length; j++)
            dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return dp[a.Length, b.Length] <= 2;
    }
    static string? Up(string? s) => Clean(s)?.Replace(" ", "").ToUpperInvariant();

    [HttpGet("vehicles/{id:guid}/papers")]
    public async Task<IActionResult> Papers(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var sv = await ServicedAsync(id, ct);
        if (sv is null) return NotFound();
        var d = await VehiclePapers.GetAsync(db, id, ct);
        var (missing, missingDocs) = await VehiclePapers.MissingAsync(db, id, ct);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id && r.DocumentPath != null).OrderByDescending(r => r.Date).ThenByDescending(r => r.Id).Take(400)
            .Select(r => new { r.Id, kind = r.Kind.ToString(), date = r.Date.ToString("yyyy-MM-dd"), expiry = r.ExpiryDate, r.Title, r.DocumentName, r.CostAed, r.Workshop, r.Confirmed, r.DocumentPath }).ToListAsync(ct);
        object? Latest(VehicleRecordKind k) => recs.Where(r => r.kind == k.ToString()).Select(r => new { r.Id, r.date, expiry = r.expiry?.ToString("yyyy-MM-dd"), r.DocumentName }).FirstOrDefault();
        var (make, model, year) = sv switch { FleetVehicle f => (f.Make, f.Model, f.Year), Vehicle c => (c.Make, c.Model, c.Year), _ => (null, null, (int?)null) };
        return Ok(new
        {
            details = d, make, model, year,
            registrationExpiry = sv.RegistrationExpiry?.ToString("yyyy-MM-dd"), insuranceExpiry = sv.InsuranceExpiry?.ToString("yyyy-MM-dd"),
            required = new[] { new { key = "mulkiya", label = "Registration card (Mulkiya)", doc = Latest(VehicleRecordKind.Registration) }, new { key = "insurance", label = "Insurance", doc = Latest(VehicleRecordKind.Insurance) } },
            missing, missingDocs,
            documents = recs.Select(r => new { r.Id, r.kind, r.date, expiry = r.expiry?.ToString("yyyy-MM-dd"), r.Title, name = r.DocumentName, r.CostAed, supplier = r.Workshop, r.Confirmed,
                type = Path.GetExtension(r.DocumentPath!).ToLowerInvariant().TrimStart('.') }),
            canEdit = IsOffice(me),
            unread = await UnreadPapersAsync(id, sv, ct),
        });
    }

    async Task<int> UnreadPapersAsync(Guid id, IServicedVehicle sv, CancellationToken ct)
    {
        var ids = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id && r.DocumentPath != null && (r.Kind == VehicleRecordKind.Registration || r.Kind == VehicleRecordKind.Insurance)).Select(r => r.Id).ToListAsync(ct);
        var keys = ids.Select(x => "Veh.PapersRead." + x).ToList();
        if (sv is Vehicle c && !string.IsNullOrWhiteSpace(c.RegistrationCardPath)) keys.Add("Veh.PapersRead." + c.Id + ".card");
        var done = await db.AppSettings.AsNoTracking().CountAsync(x => keys.Contains(x.Key), ct);
        return keys.Count - done;
    }

    /// <summary>Upload a registration card (Mulkiya), an insurance paper or another document for this vehicle. Both sides may be separate files.</summary>
    [HttpPost("vehicles/{id:guid}/papers")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> PapersUpload(Guid id, [FromForm] string kind, [FromForm(Name = "files")] List<IFormFile> uploads, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var sv = await ServicedAsync(id, ct);
        if (sv is null) return NotFound();
        if (uploads.Count == 0) return BadRequest(new { message = "Choose a photo or PDF." });
        var vk = sv is FleetVehicle ? "fleet" : "car";
        var d = await VehiclePapers.GetAsync(db, id, ct);
        var filled = new List<string>(); var conflicts = new List<object>();
        string? readType = null;
        foreach (var file in uploads.Take(6))
        {
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" or ".heic" => "image/jpeg", _ => "" };
            if (mime.Length == 0) return BadRequest(new { message = "Upload a PDF or a photo (JPG, PNG)." });
            using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes))[..32];
            var read = kind is "mulkiya" or "insurance" ? await ai.ReadPapersAsync(bytes, mime, ct) : null;
            readType ??= read?.DocType;
            var recKind = kind == "mulkiya" || read?.DocType == "mulkiya" ? VehicleRecordKind.Registration
                : kind == "insurance" || read?.DocType == "insurance" ? VehicleRecordKind.Insurance : VehicleRecordKind.Other;
            var rec = new FleetVehicleRecord
            {
                VehicleId = id, VehicleKind = vk, CreatedById = me.Id, Confirmed = true, FileHash = hash, Kind = recKind, Date = Today(), DocumentName = file.FileName,
                Title = recKind == VehicleRecordKind.Registration ? "Registration card (Mulkiya)" : recKind == VehicleRecordKind.Insurance ? "Insurance" + (Clean(read?.Insurer) is string ins ? " – " + ins : "") : Path.GetFileNameWithoutExtension(file.FileName),
                ExpiryDate = D(recKind == VehicleRecordKind.Registration ? read?.RegistrationExpiry : read?.InsuranceExpiry),
                ReferenceNo = recKind == VehicleRecordKind.Insurance ? read?.PolicyNo : read?.TcNo, PlateOnDocument = read?.PlateNo,
                AiJson = read is null ? null : JsonSerializer.Serialize(read),
            };
            var rel = Path.Combine(id.ToString("N"), rec.Id.ToString("N") + ext);
            var full = files.Under("documents", "vehicles", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
            rec.DocumentPath = rel;
            db.FleetVehicleRecords.Add(rec);
            if (kind is "mulkiya" or "insurance") db.AppSettings.Add(new AppSetting { Key = "Veh.PapersRead." + rec.Id, Value = DateTime.UtcNow.ToString("o") });
            if (read is null) continue;

            d = Apply(sv, d, read, filled, conflicts);
        }
        await VehiclePapers.SetAsync(db, id, d, ct);
        audit.Log(me.Id, "VehiclePapersUploaded", "Vehicle", id, $"{kind}: {uploads.Count} file(s); filled {string.Join(", ", filled.Distinct())}");
        await db.SaveChangesAsync(ct);
        var (missing, missingDocs) = await VehiclePapers.MissingAsync(db, id, ct);
        return Ok(new { filled = filled.Distinct(), conflicts, missing, missingDocs, read = readType is not null });
    }

    public record PapersEdit(Dictionary<string, string?> Values);

    /// <summary>Save details typed by hand or confirmed from a paper (a value read from a paper that differed).</summary>
    [HttpPut("vehicles/{id:guid}/papers")]
    public async Task<IActionResult> PapersSave(Guid id, PapersEdit x, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var sv = await ServicedAsync(id, ct);
        if (sv is null) return NotFound();
        var d = await VehiclePapers.GetAsync(db, id, ct);
        string? V(string k) => x.Values.TryGetValue(k, out var v) ? Clean(v) : null;
        bool Has(string k) => x.Values.ContainsKey(k);
        if (Has("plateCode")) d = d with { PlateCode = V("plateCode")?.ToUpperInvariant() };
        if (Has("plateNo")) d = d with { PlateNo = V("plateNo") };
        if (Has("emirate")) d = d with { Emirate = V("emirate") };
        if (Has("engineNo")) d = d with { EngineNo = Up(V("engineNo")) };
        if (Has("chassisNo")) d = d with { ChassisNo = Up(V("chassisNo")) };
        if (Has("firstRegistration")) d = d with { FirstRegistration = V("firstRegistration") };
        if (Has("insurer")) d = d with { Insurer = V("insurer") };
        if (Has("policyNo")) d = d with { PolicyNo = V("policyNo") };
        if (Has("colour")) d = d with { Colour = V("colour") };
        if (Has("registrationExpiry")) sv.RegistrationExpiry = D(V("registrationExpiry"));
        if (Has("insuranceExpiry")) sv.InsuranceExpiry = D(V("insuranceExpiry"));
        if (sv is FleetVehicle fv) { if (V("make") is string mk) fv.Make = mk; if (V("model") is string md) fv.Model = md; if (int.TryParse(V("year"), out var y)) fv.Year = y; }
        if (sv is Vehicle c) { if (V("make") is string mk) c.Make = mk; if (V("model") is string md) c.Model = md; if (int.TryParse(V("year"), out var y)) c.Year = y; }
        await VehiclePapers.SetAsync(db, id, d, ct);
        audit.Log(me.Id, "VehiclePapersEdited", "Vehicle", id, string.Join(", ", x.Values.Keys));
        await db.SaveChangesAsync(ct);
        return await Papers(id, ct);
    }

    /// <summary>Fills empty details from a reading; a different value is listed to confirm (never overwritten).</summary>
    PapersDetails Apply(IServicedVehicle sv, PapersDetails d, AiService.PapersReading read, List<string> filled, List<object> conflicts)
    {
            // fill what is empty; show what differs
        void Take(string label, string? have, string? got, Func<string, PapersDetails> set)
        {
            if (Clean(got) is not string g) return;
            if (Clean(have) is null) { d = set(g); filled.Add(label); }
            else if (!string.Equals(Up(have), Up(g), StringComparison.Ordinal)) conflicts.Add(new { field = label, current = have, read = g });
        }
        Take("Plate code", d.PlateCode, read.PlateCode, g => d with { PlateCode = g.ToUpperInvariant() });
        Take("Plate number", d.PlateNo, read.PlateNo, g => d with { PlateNo = g });
        Take("Emirate", d.Emirate, read.Emirate, g => d with { Emirate = g });
        Take("Engine number", d.EngineNo, Up(read.EngineNo), g => d with { EngineNo = g });
        Take("Chassis number", d.ChassisNo, Up(read.ChassisNo), g => d with { ChassisNo = g });
        Take("First registration date", d.FirstRegistration, read.FirstRegistration, g => d with { FirstRegistration = g });
        Take("Insurer name", d.Insurer, read.Insurer, g => d with { Insurer = g });
        Take("Policy number", d.PolicyNo, read.PolicyNo, g => d with { PolicyNo = g });
        Take("Insurance type", d.InsuranceType, read.InsuranceType, g => d with { InsuranceType = g });
        Take("T.C. number", d.TcNo, read.TcNo, g => d with { TcNo = g });
        Take("Owner", d.Owner, read.Owner, g => d with { Owner = g });
        Take("Colour", d.Colour, read.Colour, g => d with { Colour = g });
        Take("Origin", d.Origin, read.Origin, g => d with { Origin = g });
        if (read.Seats is int st && d.Seats is null) d = d with { Seats = st };
        if (read.EmptyWeightKg is double ew && d.EmptyWeightKg is null) d = d with { EmptyWeightKg = ew };
        if (read.GrossWeightKg is double gw && d.GrossWeightKg is null) d = d with { GrossWeightKg = gw };

        // dates on the vehicle itself: a newer paper replaces an older date (that is a renewal), an older one is shown
        void Date(string label, DateOnly? have, string? got, Action<DateOnly> set)
        {
            if (D(got) is not DateOnly g) return;
            if (have is null || g > have) { set(g); filled.Add(label); }
            else if (g < have) conflicts.Add(new { field = label, current = have?.ToString("yyyy-MM-dd"), read = g.ToString("yyyy-MM-dd") });
        }
        Date("Registration expiry", sv.RegistrationExpiry, read.RegistrationExpiry, g => sv.RegistrationExpiry = g);
        Date("Insurance expiry", sv.InsuranceExpiry, read.InsuranceExpiry, g => sv.InsuranceExpiry = g);

        // make, model, year: fill when empty; a different value is shown (e.g. "Center" read as Canter)
        if (sv is FleetVehicle fv)
        {
            if (Clean(read.Make) is string mk) { if (Clean(fv.Make) is null) { fv.Make = mk; filled.Add("Make"); } else if (!mk.Equals(fv.Make, StringComparison.OrdinalIgnoreCase)) conflicts.Add(new { field = "Make", current = fv.Make, read = mk }); }
            if (Clean(read.Model) is string md) { if (Clean(fv.Model) is null || Near(fv.Model, md)) { if (!md.Equals(fv.Model)) { fv.Model = md; filled.Add("Model"); } } else if (!md.Equals(fv.Model, StringComparison.OrdinalIgnoreCase)) conflicts.Add(new { field = "Model", current = fv.Model, read = md }); }
            if (read.Year is int yr) { if (fv.Year is null) { fv.Year = yr; filled.Add("Year"); } else if (fv.Year != yr) conflicts.Add(new { field = "Year", current = fv.Year.ToString(), read = yr.ToString() }); }
        }
        else if (sv is Vehicle car)
        {
            if (Clean(read.Make) is string mk) { if (Clean(car.Make) is null) { car.Make = mk; filled.Add("Make"); } else if (!mk.Equals(car.Make, StringComparison.OrdinalIgnoreCase)) conflicts.Add(new { field = "Make", current = car.Make, read = mk }); }
            if (Clean(read.Model) is string md) { if (Clean(car.Model) is null || Near(car.Model, md)) { if (!md.Equals(car.Model)) { car.Model = md; filled.Add("Model"); } } else if (!md.Equals(car.Model, StringComparison.OrdinalIgnoreCase)) conflicts.Add(new { field = "Model", current = car.Model, read = md }); }
            if (read.Year is int yr) { if (car.Year is null) { car.Year = yr; filled.Add("Year"); } else if (car.Year != yr) conflicts.Add(new { field = "Year", current = car.Year.ToString(), read = yr.ToString() }); }
        }
                return d;
    }

    /// <summary>v0.17.28: reads the mulkiya / insurance already uploaded (before this feature, or by phone) and fills the empty details by itself.</summary>
    [HttpPost("vehicles/{id:guid}/papers/read")]
    public async Task<IActionResult> PapersRead(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var (filled, conflicts, read) = await ReadStoredPapersAsync(id, ct);
        var (missing, missingDocs) = await VehiclePapers.MissingAsync(db, id, ct);
        return Ok(new { filled, conflicts, missing, missingDocs, read });
    }

    internal async Task<(List<string> Filled, List<object> Conflicts, int Read)> ReadStoredPapersAsync(Guid id, CancellationToken ct)
    {
        var filled = new List<string>(); var conflicts = new List<object>(); var n = 0;
        var sv = await ServicedAsync(id, ct);
        if (sv is null) return (filled, conflicts, 0);
        var d = await VehiclePapers.GetAsync(db, id, ct);
        var docs = await db.FleetVehicleRecords.Where(r => r.VehicleId == id && r.DocumentPath != null && (r.Kind == VehicleRecordKind.Registration || r.Kind == VehicleRecordKind.Insurance))
            .OrderByDescending(r => r.Date).Take(6).ToListAsync(ct);
        var paths = docs.Select(r => (r.Id, Path: files.Under("documents", "vehicles", r.DocumentPath!), Rec: (FleetVehicleRecord?)r)).ToList();
        if (sv is Vehicle car && !string.IsNullOrWhiteSpace(car.RegistrationCardPath)) paths.Add((car.Id, car.RegistrationCardPath!, null));   // the card photo from the car setup
        foreach (var (rid, full, rec) in paths)
        {
            var flag = "Veh.PapersRead." + rid + (rec is null ? ".card" : "");
            if (await db.AppSettings.AnyAsync(x => x.Key == flag, ct)) continue;
            if (!System.IO.File.Exists(full)) continue;
            var ext = Path.GetExtension(full).ToLowerInvariant();
            var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
            var read = await ai.ReadPapersAsync(await System.IO.File.ReadAllBytesAsync(full, ct), mime, ct);
            db.AppSettings.Add(new AppSetting { Key = flag, Value = DateTime.UtcNow.ToString("o") });
            if (read is null) continue;
            n++;
            d = Apply(sv, d, read, filled, conflicts);
            if (rec is not null)
            {
                rec.ExpiryDate ??= D(rec.Kind == VehicleRecordKind.Registration ? read.RegistrationExpiry : read.InsuranceExpiry);
                rec.AiJson ??= JsonSerializer.Serialize(read);
            }
        }
        await VehiclePapers.SetAsync(db, id, d, ct);
        await db.SaveChangesAsync(ct);
        return (filled.Distinct().ToList(), conflicts, n);
    }
}
