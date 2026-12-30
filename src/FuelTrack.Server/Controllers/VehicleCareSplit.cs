// v0.17.34 (agreed with Faraz Moula, 28 Dec 2026): many bills scanned into one file.
//   1. The portal turns each page of the PDF into a picture and sends them (split/read): Tarahum AI finds every document, its
//      pages (also when scanned out of order), plate(s), date, supplier, cost lines by kind, and what a person must check.
//   2. The person checks one card per bill (corrects, or submits as it is); the portal makes one PDF per bill from the pages and
//      sends them with the final details (split/save). A bill for several vehicles is split between them (equal, editable); one
//      bill with an oil change and a car wash becomes a Service and a CarWash record; estimates are kept but not counted until
//      approved; supporting papers (insurance schedule, test certificate) are kept with no cost of their own.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

public partial class VehicleCareController
{
    // ---------------------------------------------------------------- v0.17.56: long uploads run in the background
    // Cloudflare stops waiting for an answer after 100 seconds (error 524). The portal now sends ?async=1: the files are taken,
    // the work runs in the background with the same user, and the portal asks every few seconds until the answer is ready.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTime Utc, bool Done, int Status, object? Value)> Jobs = new();

    static async Task<List<IFormFile>> MemFiles(List<IFormFile> list, CancellationToken ct)
    {
        var outp = new List<IFormFile>();
        foreach (var f in list)
        {
            var ms = new MemoryStream();
            await f.CopyToAsync(ms, ct);
            ms.Position = 0;
            outp.Add(new FormFile(ms, 0, ms.Length, f.Name, f.FileName) { Headers = new HeaderDictionary(), ContentType = f.ContentType ?? "" });
        }
        return outp;
    }

    IActionResult StartJob(Func<VehicleCareController, Task<IActionResult>> work)
    {
        var scopes = HttpContext.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var user = User;
        var id = Guid.NewGuid();
        foreach (var old in Jobs.Where(j => j.Value.Utc < DateTime.UtcNow.AddHours(-3)).Select(j => j.Key).ToList()) Jobs.TryRemove(old, out _);
        Jobs[id] = (DateTime.UtcNow, false, 0, null);
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                var c = ActivatorUtilities.CreateInstance<VehicleCareController>(scope.ServiceProvider);
                c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user, RequestServices = scope.ServiceProvider } };
                var r = await work(c);
                var (st, val) = r switch
                {
                    ObjectResult o => (o.StatusCode ?? 200, o.Value),
                    StatusCodeResult sc => (sc.StatusCode, (object?)null),
                    ForbidResult => (403, new { message = "Not allowed." }),
                    _ => (200, (object?)null),
                };
                Jobs[id] = (DateTime.UtcNow, true, st, val);
            }
            catch (Exception ex) { Jobs[id] = (DateTime.UtcNow, true, 500, new { message = "Tarahum AI could not finish: " + ex.Message }); }
        });
        return Ok(new { jobId = id });
    }

    /// <summary>The answer of a background upload: { done:false } while it runs, then { done:true, status, result }.</summary>
    [HttpGet("bills/jobs/{id:guid}")]
    public IActionResult Job(Guid id)
    {
        if (!Jobs.TryGetValue(id, out var j)) return NotFound(new { message = "This upload is no longer known (the server was restarted). Upload it again." });
        if (!j.Done) return Ok(new { done = false });
        return Ok(new { done = true, status = j.Status, result = j.Value });
    }

    /// <summary>Reads the pages (pictures, in order) of one scan with many bills.</summary>
    [HttpPost("bills/split/read")]
    [RequestSizeLimit(150_000_000)]
    public async Task<IActionResult> SplitRead([FromForm(Name = "pages")] List<IFormFile> pages, CancellationToken ct)
    {
        // v0.17.56: many pages take Tarahum AI longer than the internet link waits (100 s, error 524): read in the background
        if (Request.Query["async"] == "1") { var mem = await MemFiles(pages, ct); return StartJob(c => c.SplitRead(mem, CancellationToken.None)); }
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (pages.Count == 0 || pages.Count > 60) return BadRequest(new { message = "Send 1 to 60 pages." });
        var imgs = new List<(byte[] Data, string Mime)>();
        foreach (var p in pages) { using var ms = new MemoryStream(); await p.CopyToAsync(ms, ct); imgs.Add((ms.ToArray(), string.IsNullOrWhiteSpace(p.ContentType) ? "image/jpeg" : p.ContentType)); }
        var all = await VehiclesAsync(ct);
        var docs = await ai.SplitBillsAsync(imgs, all.Select(v => v.Plate).ToList(), ct);
        if (docs is null) return StatusCode(503, new { message = "Tarahum AI could not read the pages right now. Try again in a minute, or upload the bills one by one." });
        var today = Today();
        var outp = new List<object>();
        foreach (var (d, i) in docs.Select((d, i) => (d, i)))
        {
            var b = d.Bill;
            var vehicles = d.Plates.Select(p => (asked: p, v: Match(all, p))).ToList();
            var date = D(b.Date);
            var dup = b.InvoiceNo is string inv && inv.Length >= 3 && await db.FleetVehicleRecords.AsNoTracking().AnyAsync(r => r.ReferenceNo == inv && r.Workshop == b.Supplier, ct);
            var checks = new List<string>(d.Warnings);
            if (vehicles.Count == 0) checks.Insert(0, "No plate on this bill - choose the vehicle.");
            foreach (var x in vehicles.Where(x => x.v is null)) checks.Insert(0, $"Plate {x.asked} is not one of Tarahum's vehicles.");
            if (date is null) checks.Add("No date found - add the date.");
            else if (date > today) checks.Add("The date is in the future - check it.");
            else if (date < today.AddYears(-3)) checks.Add("The date is more than 3 years ago - check it.");
            if (dup) checks.Add($"Invoice {b.InvoiceNo} from {b.Supplier} is already saved.");
            // the same bill twice in this scan (e.g. two copies of a battery bill, one without the plate)
            var twin = docs.Take(i).Select((x, k) => (x, k)).FirstOrDefault(t => !t.x.Supporting && t.x.Bill.TotalAed != null && t.x.Bill.TotalAed == b.TotalAed && t.x.Bill.Date == b.Date
                && string.Equals(t.x.Bill.Supplier, b.Supplier, StringComparison.OrdinalIgnoreCase));
            if (!d.Supporting && twin.x is not null) checks.Add($"Same supplier, date and amount as #{twin.k + 1} - a second copy or a second item? Tick 'Do not save' if it is a copy.");
            var status = dup ? "duplicate" : vehicles.Count == 0 ? "noPlate" : vehicles.Any(x => x.v is null) ? "otherPlate" : checks.Count > 0 ? "check" : "ok";
            // lines by kind (VAT included); when they do not add up to the total, they are scaled to it
            var lines = b.Lines.Select(l => { var parts = l.Category.Split('|'); return new { description = l.Description, category = parts[0], kind = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : b.Kind ?? "Other", amountAed = l.AmountAed }; }).ToList();
            var sum = lines.Sum(l => l.amountAed ?? 0);
            var total = b.TotalAed ?? (sum > 0 ? sum : null);
            var byKind = lines.Where(l => l.amountAed != null).GroupBy(l => l.kind).Select(g => new { kind = g.Key, amountAed = sum > 0 && total is decimal t ? Math.Round(g.Sum(l => l.amountAed!.Value) * t / sum, 2) : g.Sum(l => l.amountAed!.Value) }).ToList();
            if (byKind.Count == 0 && total is decimal tt) byKind.Add(new { kind = b.Kind ?? "Other", amountAed = tt });
            if (d.Supporting) byKind.Clear();   // no cost of its own (counted on the bill it goes with)
            if (!d.Supporting && !d.IsEstimate && total is null) checks.Add("No amount found - type the amount, or tick 'Supporting paper' if it has no cost.");
            outp.Add(new
            {
                index = i, pages = d.Pages, status, checks, isEstimate = d.IsEstimate, supporting = d.Supporting, supportsDoc = d.SupportsDoc,
                vehicles = vehicles.Select(x => new { asked = x.asked, vehicleId = x.v?.Id, plate = x.v?.Plate }),
                date = date?.ToString("yyyy-MM-dd"), b.Supplier, b.InvoiceNo, b.OdometerKm, totalAed = total, kind = b.Kind ?? "Other", title = b.Title ?? "Bill", b.Notes, b.ExpiryDate,
                b.OilChange, b.NextServiceKm, b.NextServiceDate, lines, byKind,
            });
        }
        return Ok(new { docs = outp, vehicles = all.Select(v => new { v.Id, v.Plate, v.Name }) });
    }

    public record SplitVeh(Guid VehicleId, decimal SharePct);
    public record SplitPart(string Kind, decimal AmountAed);
    public record SplitLine(string Description, string Category, string Kind, decimal? AmountAed);
    public record SplitSave(int Index, List<SplitVeh> Vehicles, List<SplitPart> Parts, string? Date, string? Supplier, string? InvoiceNo, double? OdometerKm,
        string Title, string? Notes, string? ExpiryDate, bool IsEstimate, bool Supporting, int? SupportsDoc, List<string>? Checks, List<SplitLine>? Lines,
        bool OilChange, double? NextServiceKm, string? NextServiceDate, bool Confirm);

    /// <summary>Saves the checked bills: one PDF per bill (doc0, doc1, ... in the form) and their details (json).</summary>
    [HttpPost("bills/split/save")]
    [RequestSizeLimit(150_000_000)]
    public async Task<IActionResult> SplitSaveAll([FromForm] string json, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var list = JsonSerializer.Deserialize<List<SplitSave>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new();
        var all = await VehiclesAsync(ct);
        var groups = list.ToDictionary(x => x.Index, _ => Guid.NewGuid());
        var saved = 0; var waiting = 0; var touched = new HashSet<Guid>();
        foreach (var d in list)
        {
            var group = d.Supporting && d.SupportsDoc is int sd && groups.TryGetValue(sd, out var g0) ? g0 : groups[d.Index];
            // the bill's own PDF, stored once and shared by all its parts
            string? rel = null, hash = null, name = null;
            if (Request.Form.Files.GetFile("doc" + d.Index) is { } f)
            {
                using var ms = new MemoryStream(); await f.CopyToAsync(ms, ct);
                var bytes = ms.ToArray();
                hash = Convert.ToHexString(SHA256.HashData(bytes))[..32];
                name = $"{(d.Title.Length > 60 ? d.Title[..60] : d.Title)} {d.Date}.pdf";
                rel = Path.Combine("bills", Today().ToString("yyyyMM"), Guid.NewGuid().ToString("N") + ".pdf");
                var full = files.Under("documents", "vehicles", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
            }
            var vehs = d.Vehicles.Where(v => all.Any(a => a.Id == v.VehicleId)).ToList();
            var shareTot = vehs.Sum(v => v.SharePct);
            // shares are % of the bill; what is not given to a known vehicle (another plate) waits for a check with no vehicle
            var targets = vehs.Count > 0 ? vehs.Select(v => (v: all.First(a => a.Id == v.VehicleId), share: shareTot > 100.5m || shareTot <= 0 ? (shareTot > 0 ? v.SharePct / shareTot : 1m / vehs.Count) : v.SharePct / 100m)).ToList()
                : new List<(Ref v, decimal share)> { (null!, 1m) };
            var left = 1m - targets.Sum(x => x.share);
            if (vehs.Count > 0 && left > 0.005m) targets.Add((null!, left));
            var parts = d.Parts.Count > 0 ? d.Parts : new List<SplitPart> { new("Other", 0) };
            foreach (var (v, share) in targets)
                foreach (var p in parts)
                {
                    var kind = Enum.TryParse<VehicleRecordKind>(p.Kind, true, out var k) ? k : VehicleRecordKind.Other;
                    var amount = Math.Round(p.AmountAed * share, 2);
                    var lines = (d.Lines ?? new()).Where(l => string.Equals(l.Kind, p.Kind, StringComparison.OrdinalIgnoreCase) || parts.Count == 1)
                        .Select(l => new AiService.BillLine(l.Description, l.Category, l.AmountAed is decimal a ? Math.Round(a * share, 2) : null)).ToList();
                    var read = new AiService.BillRead(v?.Plate, null, d.Date, d.Supplier, d.InvoiceNo, d.OdometerKm, amount, kind.ToString(), d.Title, d.Notes, d.ExpiryDate, lines,
                        d.OilChange && kind == VehicleRecordKind.Service, d.NextServiceKm, d.NextServiceDate);
                    var rec = new FleetVehicleRecord
                    {
                        VehicleId = v?.Id ?? Guid.Empty, VehicleKind = v?.Kind ?? "fleet", CreatedById = me.Id, FileHash = hash, PlateOnDocument = string.Join(", ", d.Vehicles.Count == 0 ? new List<string>() : targets.Where(x => x.v != null).Select(x => x.v.Plate)),
                        Kind = kind, Date = D(d.Date) ?? Today(), Title = (parts.Count > 1 ? $"{d.Title} – {kind}" : d.Title) is var t && t.Length > 200 ? t[..200] : t,
                        Details = d.Notes, Workshop = d.Supplier, OdometerKm = d.OdometerKm, ReferenceNo = d.InvoiceNo, ExpiryDate = D(d.ExpiryDate),
                        CostAed = d.IsEstimate || d.Supporting ? null : amount, EstimateAed = d.IsEstimate ? amount : null, Supporting = d.Supporting,
                        SharePct = targets.Count > 1 ? Math.Round(share * 100, 1) : null, BillGroupId = group,
                        Warnings = d.Checks is { Count: > 0 } ? string.Join("\n", d.Checks) : null, AiJson = JsonSerializer.Serialize(read),
                        DocumentPath = rel, DocumentName = name, Confirmed = d.Confirm && v is not null,
                    };
                    db.FleetVehicleRecords.Add(rec);
                    if (rec.Confirmed) { await ApplyConfirmedAsync(rec, ct); saved++; } else waiting++;
                    if (v is not null) touched.Add(v.Id);
                }
        }
        audit.Log(me.Id, "VehicleBillsSplit", nameof(FleetVehicleRecord), null, $"{list.Count} bills: {saved} saved, {waiting} waiting");
        await db.SaveChangesAsync(ct);
        foreach (var id in touched) await db.AppSettings.Where(x => x.Key == "Veh.Advice." + id).ExecuteDeleteAsync(ct);   // the advice is made again with these bills
        PerfCache.Clear();
        return Ok(new { saved, waiting, bills = list.Count });
    }

    /// <summary>Everything about one bill (for the details window): its lines, the other parts of the same bill and what to check.</summary>
    [HttpGet("records/{id:guid}/details")]
    public async Task<IActionResult> RecordDetails(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var r = await db.FleetVehicleRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        var all = (await VehiclesAsync(ct)).ToDictionary(v => v.Id);
        AiService.BillRead? read = null;
        try { read = r.AiJson is null ? null : JsonSerializer.Deserialize<AiService.BillRead>(r.AiJson); } catch { }
        var siblings = r.BillGroupId is Guid g ? await db.FleetVehicleRecords.AsNoTracking().Where(x => x.BillGroupId == g && x.Id != r.Id).ToListAsync(ct) : new();
        return Ok(new
        {
            r.Id, r.VehicleId, plate = all.GetValueOrDefault(r.VehicleId)?.Plate, vehicleName = all.GetValueOrDefault(r.VehicleId)?.Name, kind = r.Kind.ToString(), date = r.Date.ToString("yyyy-MM-dd"),
            r.Title, r.Details, r.Workshop, r.CostAed, r.EstimateAed, r.Supporting, r.SharePct, r.OdometerKm, r.ReferenceNo, expiry = r.ExpiryDate?.ToString("yyyy-MM-dd"),
            r.Confirmed, r.PlateOnDocument, warnings = (r.Warnings ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries), hasFile = r.DocumentPath != null, r.DocumentName,
            lines = read?.Lines ?? new(), oilChange = read?.OilChange == true, nextServiceKm = read?.NextServiceKm,
            parts = siblings.Select(x => new { x.Id, plate = all.GetValueOrDefault(x.VehicleId)?.Plate, kind = x.Kind.ToString(), x.Title, x.CostAed, x.EstimateAed, x.Supporting, x.SharePct }),
        });
    }

    /// <summary>An estimate was approved or the work was paid: its amount now counts in the vehicle's cost.</summary>
    [HttpPost("records/{id:guid}/approve-estimate")]
    public async Task<IActionResult> ApproveEstimate(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var r = await db.FleetVehicleRecords.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || r.EstimateAed is null) return NotFound();
        r.CostAed = r.EstimateAed; r.Confirmed = r.VehicleId != Guid.Empty; r.UpdatedUtc = DateTime.UtcNow;
        r.Warnings = string.Join("\n", (r.Warnings ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.Contains("stimate")).Append($"Estimate approved by {me.FullName} on {Today():d MMM yyyy}"));
        audit.Log(me.Id, "VehicleEstimateApproved", nameof(FleetVehicleRecord), r.Id, $"{r.Title} {r.EstimateAed}");
        await db.SaveChangesAsync(ct);
        await db.AppSettings.Where(x => x.Key == "Veh.Advice." + r.VehicleId).ExecuteDeleteAsync(ct);
        PerfCache.Clear();
        return Ok(new { approved = true });
    }
}
