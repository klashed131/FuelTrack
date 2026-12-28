// v0.15 (agreed with Faraz Moula, 24 Dec 2026): warehouse receiving and the donated stock.
//   After unloading, the warehouse team confirms what really arrived (received / missing / damaged, and how many).
//   Received items become stock; they leave the stock as distributed (to whom) or disposed. The list exports for Tarahum BMS.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/warehouse")]
public class WarehouseController(AppDbContext db, Services.AuditService audit) : ControllerBase
{
    private async Task<bool> OfficeAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager || User.SeesEveryone();
    }

    private static object Item(FleetItem i, FleetJob j, string? driver) => new
    {
        i.Id, i.JobId, i.PhotoId, i.CropBox, hasPhoto = i.PhotoPath != null, i.Category, i.CategoryAr, i.Description, i.DescriptionAr, i.Count,
        condition = i.Condition.ToString(), valueLowAed = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed),
        i.ReceiveStatus, i.ReceivedCount, i.ReceivedUtc, i.ReceiveNote, i.StockStatus, i.StockLocation, i.StockOutUtc, i.StockOutTo, i.StockOutNote,
        donor = j.DonorName, donorPhone = j.DonorPhone, date = j.Date.ToString("yyyy-MM-dd"), driver, i.IsElectrical, i.WorkingStatus,
    };

    /// <summary>Collected items of one date (by working day and donor), with what the warehouse has checked in.</summary>
    /// <summary>v0.17.31 (agreed 28 Dec 2026): with no date, every collected item not checked yet, from every date, oldest first.</summary>
    [HttpGet("receiving")]
    public async Task<IActionResult> Receiving([FromQuery] string? date, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var pending = !DateOnly.TryParse(date, out var x);
        var d = pending ? today : x;
        List<FleetJob> jobs;
        List<FleetItem> items;
        if (pending)
        {
            var since = today.AddDays(-180);
            var open = await (from i in db.FleetItems.AsNoTracking()
                              join j in db.FleetJobs.AsNoTracking() on i.JobId equals j.Id
                              where j.Status == FleetJobStatus.Collected && j.Date >= since && j.Date <= today && i.Condition != ItemCondition.Rejected && i.ReceiveStatus == null
                              select i).ToListAsync(ct);
            var jid = open.Select(i => i.JobId).Distinct().ToList();
            jobs = await db.FleetJobs.AsNoTracking().Where(j => jid.Contains(j.Id)).ToListAsync(ct);
            items = open;
        }
        else
        {
            jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Date == d && j.Status == FleetJobStatus.Collected).ToListAsync(ct);
            var ids = jobs.Select(j => j.Id).ToList();
            items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId) && i.Condition != ItemCondition.Rejected).ToListAsync(ct);
        }
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var groups = jobs.OrderBy(j => j.Date).ThenBy(j => j.DoneUtc).ThenBy(j => j.DriverId).Select(j => new
        {
            jobId = j.Id, date = j.Date.ToString("yyyy-MM-dd"), daysWaiting = today.DayNumber - j.Date.DayNumber, donor = j.DonorName, j.Address,
            driver = j.DriverId is Guid g ? names.GetValueOrDefault(g) : null, j.DoneUtc, j.DayId,
            items = items.Where(i => i.JobId == j.Id).Select(i => Item(i, j, null)),
        }).Where(g => g.items.Any()).ToList();
        var r = await new Services.SettingsService(db).GetAsync();
        var meId = User.UserId();
        var canDelete = User.IsAdmin() || meId == r.HeadSupervisorId || meId == r.WarehouseReceiverId || meId == r.WarehouseBackupId;
        return Ok(new { date = d.ToString("yyyy-MM-dd"), pending, canDelete, groups,
            total = items.Sum(i => i.Count), received = items.Where(i => i.ReceiveStatus == "Received").Sum(i => i.ReceivedCount ?? i.Count),
            open = items.Count(i => i.ReceiveStatus == null), missing = items.Where(i => i.ReceiveStatus == "Missing").Sum(i => i.Count - (i.ReceivedCount ?? 0)),
            damaged = items.Count(i => i.ReceiveStatus == "Damaged") });
    }

    public record ReceiveRequest(List<Guid> ItemIds, string Status, int? Count, string? Note, string? Location);

    [HttpPost("receive")]
    public async Task<IActionResult> Receive([FromBody] ReceiveRequest r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        if (r.Status is not ("Received" or "Missing" or "Damaged" or "Undo")) return BadRequest(new { message = "Unknown status." });
        var items = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id)).ToListAsync(ct);
        foreach (var i in items)
        {
            if (r.Status == "Undo") { i.ReceiveStatus = null; i.ReceivedCount = null; i.ReceivedUtc = null; i.ReceivedById = null; i.StockStatus = null; continue; }
            i.ReceiveStatus = r.Status; i.ReceivedUtc = DateTime.UtcNow; i.ReceivedById = User.UserId(); i.ReceiveNote = r.Note?.Trim();
            i.ReceivedCount = r.Status == "Missing" ? Math.Clamp(r.Count ?? 0, 0, i.Count) : Math.Clamp(r.Count ?? i.Count, 0, i.Count);
            i.StockStatus = r.Status == "Missing" && i.ReceivedCount == 0 ? null : "InStock";
            if (!string.IsNullOrWhiteSpace(r.Location)) i.StockLocation = r.Location.Trim();
            i.UpdatedUtc = DateTime.UtcNow;
        }
        audit.Log(User.UserId(), "WarehouseReceive", nameof(FleetItem), null, $"{items.Count} item(s): {r.Status}");
        await db.SaveChangesAsync(ct);
        return Ok(new { changed = items.Count });
    }

    public record DeleteRequest(List<Guid> ItemIds, string? Reason, string? Confirm);

    /// <summary>v0.17.31 (asked 28 Dec 2026): items that never arrived (not checked, or missing) are deleted, with a reason and the
    /// typed word DELETE. A copy of each item is kept (AppSettings "Deleted.Items.*") and the delete is in the audit log.</summary>
    [HttpPost("delete")]
    public async Task<IActionResult> DeleteItems([FromBody] DeleteRequest r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var rules = await new Services.SettingsService(db).GetAsync();
        var meId = User.UserId();
        if (!(User.IsAdmin() || meId == rules.HeadSupervisorId || meId == rules.WarehouseReceiverId || meId == rules.WarehouseBackupId))
            return StatusCode(403, new { message = "Only the warehouse receiver, the head of supervisors or an admin can delete items." });
        if (!string.Equals(r.Confirm?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type DELETE to confirm." });
        if (string.IsNullOrWhiteSpace(r.Reason)) return BadRequest(new { message = "Write why the items are deleted." });
        var items = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id)).ToListAsync(ct);
        if (items.Any(i => i.ReceiveStatus is "Received" or "Damaged")) return BadRequest(new { message = "Received items are in stock: give them out or dispose of them from Stock instead." });
        var jobIds = items.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        var copy = System.Text.Json.JsonSerializer.Serialize(new { byId = meId, utc = DateTime.UtcNow, reason = r.Reason.Trim(), items = items.Select(i => new
        {
            item = i, donor = jobs.GetValueOrDefault(i.JobId)?.DonorName, date = jobs.GetValueOrDefault(i.JobId)?.Date.ToString("yyyy-MM-dd"),
        }) });
        db.AppSettings.Add(new AppSetting { Key = $"Deleted.Items.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}", Value = copy });
        db.FleetItems.RemoveRange(items);
        audit.Log(meId, "WarehouseItemsDeleted", nameof(FleetItem), null, $"{items.Count} item(s) deleted: {r.Reason.Trim()} — " +
            string.Join("; ", items.Take(20).Select(i => $"{i.Count} × {i.Category} ({jobs.GetValueOrDefault(i.JobId)?.DonorName})")));
        await db.SaveChangesAsync(ct);
        Services.PerfCache.Clear();
        var scopes = HttpContext.RequestServices.GetRequiredService<IServiceScopeFactory>();
        foreach (var dayId in jobs.Values.Select(j => j.DayId).OfType<Guid>().Distinct()) Services.FleetReportService.RefreshLater(scopes, dayId);   // the day's report without them
        return Ok(new { deleted = items.Count });
    }

    /// <summary>The donated stock (received and not given out), or everything with a status.</summary>
    [HttpGet("stock")]
    public async Task<IActionResult> Stock([FromQuery] string? status, [FromQuery] string? q, [FromQuery] string? category, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var st = string.IsNullOrWhiteSpace(status) ? "InStock" : status;
        var items = await db.FleetItems.AsNoTracking().Where(i => st == "All" ? i.StockStatus != null : i.StockStatus == st)
            .OrderByDescending(i => i.ReceivedUtc).Take(3000).ToListAsync(ct);
        var jobIds = items.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var rows = items.Where(i => jobs.ContainsKey(i.JobId)).Select(i => (i, j: jobs[i.JobId]))
            .Where(x => string.IsNullOrWhiteSpace(category) || x.i.Category == category)
            .Where(x => string.IsNullOrWhiteSpace(q) || $"{x.i.Category} {x.i.Description} {x.j.DonorName} {x.i.StockLocation}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(x => Item(x.i, x.j, x.j.DriverId is Guid g ? names.GetValueOrDefault(g) : null)).ToList();
        var cats = items.GroupBy(i => i.Category).Select(g => new { category = g.Key, count = g.Sum(i => i.ReceivedCount ?? i.Count) }).OrderByDescending(x => x.count).ToList();
        return Ok(new { rows, categories = cats, count = items.Sum(i => i.ReceivedCount ?? i.Count),
            valueAed = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.ReceivedCount ?? i.Count, i.UnitValueLowAed)) });
    }

    public record OutRequest(List<Guid> ItemIds, string Status, string? To, string? Note);

    /// <summary>Items leave the stock: given to a beneficiary / programme (Distributed) or thrown away (Disposed).</summary>
    [HttpPost("stock/out")]
    public async Task<IActionResult> Out([FromBody] OutRequest r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        if (r.Status is not ("Distributed" or "Disposed" or "InStock")) return BadRequest(new { message = "Unknown status." });
        if (r.Status == "Distributed" && string.IsNullOrWhiteSpace(r.To)) return BadRequest(new { message = "Say who received the items (beneficiary, programme or BMS number)." });
        var items = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id) && i.StockStatus != null).ToListAsync(ct);
        foreach (var i in items)
        {
            i.StockStatus = r.Status;
            if (r.Status == "InStock") { i.StockOutUtc = null; i.StockOutTo = null; i.StockOutNote = null; i.StockOutById = null; }
            else { i.StockOutUtc = DateTime.UtcNow; i.StockOutTo = r.To?.Trim(); i.StockOutNote = r.Note?.Trim(); i.StockOutById = User.UserId(); }
            i.UpdatedUtc = DateTime.UtcNow;
        }
        audit.Log(User.UserId(), "WarehouseStockOut", nameof(FleetItem), null, $"{items.Count} item(s): {r.Status} {r.To}");
        await db.SaveChangesAsync(ct);
        return Ok(new { changed = items.Count });
    }

    /// <summary>The stock list as a CSV file (opens in Excel; for Tarahum BMS).</summary>
    [HttpGet("stock/export")]
    public async Task<IActionResult> Export([FromQuery] string? status, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var st = string.IsNullOrWhiteSpace(status) ? "All" : status;
        var items = await db.FleetItems.AsNoTracking().Where(i => st == "All" ? i.StockStatus != null : i.StockStatus == st).OrderBy(i => i.ReceivedUtc).ToListAsync(ct);
        var jobIds = items.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        static string C(object? v) { var s = v?.ToString() ?? ""; return s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s; }
        var sb = new StringBuilder("Item id,Received (Dubai),Category,Description,Count,Condition,Value AED,Donor,Donor phone,Collected on,Location,Status,Given to / note,Out date\n");
        foreach (var i in items)
        {
            var j = jobs.GetValueOrDefault(i.JobId);
            sb.AppendLine(string.Join(",", C(i.Id), C(i.ReceivedUtc?.AddHours(4).ToString("yyyy-MM-dd HH:mm")), C(i.Category), C(i.Description), C(i.ReceivedCount ?? i.Count),
                C(i.Condition), C(FleetCalc.ReportValue(i.Condition, i.ReceivedCount ?? i.Count, i.UnitValueLowAed)), C(j?.DonorName), C(j?.DonorPhone), C(j?.Date.ToString("yyyy-MM-dd")),
                C(i.StockLocation), C(i.StockStatus), C(string.Join(" - ", new[] { i.StockOutTo, i.StockOutNote }.Where(x => !string.IsNullOrWhiteSpace(x)))), C(i.StockOutUtc?.AddHours(4).ToString("yyyy-MM-dd"))));
        }
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"Tarahum donated stock {DateTime.UtcNow.AddHours(4):yyyy-MM-dd}.csv");
    }
}
