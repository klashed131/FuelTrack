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
public class WarehouseController(AppDbContext db, Services.AuditService audit, Services.FileStorage files, Services.AiService ai) : ControllerBase
{
    private async Task<bool> OfficeAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager || User.SeesEveryone();
    }

    internal static HashSet<Guid> PilotIds = new();
    private static object Item(FleetItem i, FleetJob j, string? driver) => new
    {
        pilot = PilotIds.Contains(i.Id),
        i.Id, i.Code, i.Section, i.AddedBy, i.AddedSource, i.JobId, i.PhotoId, i.CropBox, hasPhoto = i.PhotoPath != null, i.Category, i.CategoryAr, i.Description, i.DescriptionAr, i.Count,
        condition = i.Condition.ToString(), valueLowAed = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed),
        i.ReceiveStatus, i.ReceivedCount, i.ReceivedUtc, i.ReceiveNote, i.StockStatus, i.StockLocation, i.StockOutUtc, i.StockOutTo, i.StockOutNote,
        donor = j.DonorName, donorPhone = j.DonorPhone, stockIn = j.Status == FleetJobStatus.StockIn, foundAtHandover = i.ReceiveNote == NexusStockController.FoundAtHandover, i.BmsSubmissionId, i.BmsHouseholdNo, i.BmsHouseholdName, date = j.Date.ToString("yyyy-MM-dd"), driver, i.IsElectrical, i.WorkingStatus,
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
        var canDelete = User.IsAdmin() || r.IsHeadNow(meId) || meId == r.WarehouseReceiverId || meId == r.WarehouseBackupId;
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
        if (!(User.IsAdmin() || rules.IsHeadNow(meId) || meId == rules.WarehouseReceiverId || meId == rules.WarehouseBackupId))
            return StatusCode(403, new { message = "Only the warehouse receiver, the head of supervisors or an admin can delete items." });
        if (!string.Equals(r.Confirm?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type DELETE to confirm." });
        if (string.IsNullOrWhiteSpace(r.Reason)) return BadRequest(new { message = "Write why the items are deleted." });
        var items = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id)).ToListAsync(ct);
        if (items.Any(i => i.ReceiveStatus is "Received" or "Damaged")) return BadRequest(new { message = "Received items are in stock: give them out or dispose of them from Stock instead." });
        var jobIds = items.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => jobIds.Contains(j.Id) && (j.ArchivedUtc == null || j.Status == FleetJobStatus.StockIn)).ToDictionaryAsync(j => j.Id, ct);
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
    public async Task<IActionResult> Stock([FromQuery] string? status, [FromQuery] string? q, [FromQuery] string? category, [FromQuery] string? section, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var st = string.IsNullOrWhiteSpace(status) ? "InStock" : status;
        var items = await db.FleetItems.AsNoTracking().Where(i => st == "All" ? i.StockStatus != null : i.StockStatus == st)
            .OrderByDescending(i => i.ReceivedUtc).Take(3000).ToListAsync(ct);
        PilotIds = Services.PilotState.On ? (await db.PilotChanges.AsNoTracking().Where(x => x.Kind == "Added").Select(x => x.EntityId).ToListAsync(ct)).ToHashSet() : new();
        var jobIds = items.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => jobIds.Contains(j.Id) && (j.ArchivedUtc == null || j.Status == FleetJobStatus.StockIn)).ToDictionaryAsync(j => j.Id, ct);
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var rows = items.Where(i => jobs.ContainsKey(i.JobId)).Select(i => (i, j: jobs[i.JobId]))
            .Where(x => string.IsNullOrWhiteSpace(category) || x.i.Category == category)
            .Where(x => string.IsNullOrWhiteSpace(section) || (x.i.Section ?? "furniture") == section)
            .Where(x => string.IsNullOrWhiteSpace(q) || $"{x.i.Code} {x.i.Category} {x.i.Description} {x.j.DonorName} {x.i.StockLocation} {x.i.AddedBy}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(x => Item(x.i, x.j, x.j.DriverId is Guid g ? names.GetValueOrDefault(g) : null)).ToList();
        var cats = items.GroupBy(i => i.Category).Select(g => new { category = g.Key, count = g.Sum(i => i.ReceivedCount ?? i.Count) }).OrderByDescending(x => x.count).ToList();
        return Ok(new { rows, categories = cats, count = items.Sum(i => i.ReceivedCount ?? i.Count),
            valueAed = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.ReceivedCount ?? i.Count, i.UnitValueLowAed)) });
    }

    /// <summary>v0.17.71: warehouse stock-in by staff (from Tarahum BMS → Warehouse stock-in).</summary>
    [HttpGet("stock/warehouse-staff")]
    public async Task<IActionResult> WarehouseStaff([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        return Ok(await NexusStockController.WarehousePerfAsync(db, from, to, ct));
    }

    /// <summary>v0.17.85: the warehouse staff chosen in Tarahum BMS and the Logistics employee each one is (linked by name, or here).</summary>
    [HttpGet("stock/warehouse-links")]
    public async Task<IActionResult> WarehouseLinks(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == NexusStockController.StaffKey, ct))?.Value;
        var staff = new List<(string Name, string? User)>();
        try { if (!string.IsNullOrEmpty(v)) foreach (var e in System.Text.Json.JsonDocument.Parse(v).RootElement.EnumerateArray()) staff.Add((e.GetProperty("name").GetString() ?? "", e.TryGetProperty("user", out var u) ? u.GetString() : null)); } catch { }
        var emps = await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        var rows = new List<object>();
        foreach (var x in staff)
        {
            var id = await NexusStockController.EmployeeOfAsync(db, x.Name, x.User, emps, ct);
            rows.Add(new { name = x.Name, user = x.User, employeeId = id, employee = id is Guid g ? emps.FirstOrDefault(e => e.Id == g)?.FullName : null });
        }
        return Ok(new { staff = rows, employees = emps.Select(e => new { e.Id, name = e.FullName }) });
    }

    public record LinkIn(string Name, Guid? EmployeeId);
    [HttpPost("stock/warehouse-links")]
    public async Task<IActionResult> SaveWarehouseLink([FromBody] LinkIn r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var links = await NexusStockController.LinksAsync(db, ct);
        var key = System.Text.RegularExpressions.Regex.Replace((r.Name ?? "").ToLowerInvariant(), "[^a-z0-9\u0600-\u06ff]+", " ").Trim();
        if (key.Length == 0) return BadRequest();
        if (r.EmployeeId is Guid id) links[key] = id; else links.Remove(key);
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == NexusStockController.LinksKey, ct);
        var json = System.Text.Json.JsonSerializer.Serialize(links);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = NexusStockController.LinksKey, Value = json }); else row.Value = json;
        foreach (var t in await db.WarehouseTallies.Where(x => x.StaffName == r.Name).ToListAsync(ct)) t.EmployeeId = r.EmployeeId;
        if (r.EmployeeId is Guid eid)
        {
            var role = await new Services.WorkService(db).SeedWarehouseAsync(ct);
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            if (!await db.JobAssignments.AnyAsync(a => a.EmployeeId == eid && a.JobRoleId == role.Id && (a.To == null || a.To >= today), ct))
                db.JobAssignments.Add(new JobAssignment { EmployeeId = eid, JobRoleId = role.Id, SharePct = 100, From = new DateOnly(2026, 12, 1), Note = NexusStockController.AutoNote });
        }
        await db.SaveChangesAsync(ct);
        Services.PerfCache.Clear();
        audit.Log(User.UserId(), "WarehouseStaffLink", nameof(Employee), r.EmployeeId, $"BMS warehouse staff '{r.Name}' linked");
        return Ok(new { ok = true });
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
        var jobs = await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => jobIds.Contains(j.Id) && (j.ArchivedUtc == null || j.Status == FleetJobStatus.StockIn)).ToDictionaryAsync(j => j.Id, ct);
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

    // ---------------- v0.17.64 (agreed 30 Dec 2026): stock that did not come through the vans, and received vs donated ----------------

    /// <summary>Tarahum AI suggests what the photo shows (category, description, count) for the stock-in form.</summary>
    [HttpPost("stock/in/read")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> StockInRead(IFormFile photo, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        using var ms = new MemoryStream(); await photo.CopyToAsync(ms, ct);
        var g = (await ai.IdentifyItemsAsync(ms.ToArray(), ct))?.FirstOrDefault();
        return g is null ? Ok(new { ok = false }) : Ok(new { ok = true, g.Category, g.Description, g.Count });
    }

    /// <summary>Adds stock from another source (bought, a bulk donation such as the CDA televisions, food boxes, gift cards).
    /// A photo is required: Tarahum BMS matches handed-out pieces by photo.</summary>
    [HttpPost("stock/in")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> StockIn([FromForm] string source, [FromForm] string category, [FromForm] string? description, [FromForm] int count,
        [FromForm] string? condition, [FromForm] string? place, [FromForm] string? note, [FromForm] int? pieces, IFormFile? photo, [FromForm] string? unit, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        if (string.IsNullOrWhiteSpace(source)) return BadRequest(new { message = "Say where the stock came from (supplier, donor or programme)." });
        if (string.IsNullOrWhiteSpace(category)) return BadRequest(new { message = "Say what the item is." });
        if (count < 1 || count > 100000) return BadRequest(new { message = "Enter how many (1 or more)." });
        if (photo is null || photo.Length < 1000) return BadRequest(new { message = "Add a photo of the item: Tarahum BMS uses it to recognise the item at handover." });
        var cond = Enum.TryParse<ItemCondition>(condition, true, out var c) && c != ItemCondition.Rejected ? c : ItemCondition.New;
        var me = User.UserId(); var now = DateTime.UtcNow;
        var job = new FleetJob { Date = DateOnly.FromDateTime(now.AddHours(4)), DonorName = source.Trim(), Status = FleetJobStatus.StockIn, Notes = note?.Trim(), CreatedById = me, Items = $"{count} × {category.Trim()}" };
        db.FleetJobs.Add(job);
        string rel; await using (var st = photo.OpenReadStream()) rel = (await files.SaveAsync("fleet", Guid.NewGuid(), st)).path;
        // "separate pieces": e.g. 10 televisions entered one by one so each can be traced; otherwise one line with a count (20 plates)
        var n = Math.Clamp(pieces ?? 1, 1, Math.Min(count, 200));
        var per = count / n; var extra = count % n;
        var photoId = Guid.NewGuid();
        for (var k = 0; k < n; k++)
        {
            var cnt = per + (k < extra ? 1 : 0);
            db.FleetItems.Add(new FleetItem
            {
                JobId = job.Id, PhotoPath = rel, PhotoId = photoId, Category = category.Trim(), Description = description?.Trim(), Count = cnt, Condition = cond,
                Confirmed = true, ByEmployeeId = me, ReceiveStatus = "Received", ReceivedCount = cnt, ReceivedUtc = now, ReceivedById = me,
                StockStatus = "InStock", StockLocation = place?.Trim(), ReceiveNote = "Stock in: " + source.Trim(), Unit = string.IsNullOrWhiteSpace(unit) || unit == "piece" ? null : unit.Trim(),
            });
        }
        audit.Log(me, "WarehouseStockIn", nameof(FleetItem), null, $"{count} × {category.Trim()} from {source.Trim()}");
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true, added = n });
    }

    /// <summary>Received vs donated for a period: by item type, by donor / source, and what is still in stock.</summary>
    [HttpGet("flow")]
    public async Task<IActionResult> Flow([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var f = DateOnly.TryParse(from, out var a) ? a : new DateOnly(today.Year, today.Month, 1);
        var t = DateOnly.TryParse(to, out var b) ? b : today;
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var all = await db.FleetItems.AsNoTracking().Where(i => i.StockStatus != null).ToListAsync(ct);
        // v0.17.66: pilot mode test records are not counted
        if (Services.PilotState.On) { var pil = (await db.PilotChanges.AsNoTracking().Where(x => x.Kind == "Added").Select(x => x.EntityId).ToListAsync(ct)).ToHashSet(); all = all.Where(i => !pil.Contains(i.Id)).ToList(); }
        var jids = all.Select(i => i.JobId).Distinct().ToList();
        var jobs = await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => jids.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        int N(FleetItem i) => i.ReceivedCount ?? i.Count;
        bool In(DateTime? u) => u >= fu && u < tu;
        var received = all.Where(i => In(i.ReceivedUtc)).ToList();
        var given = all.Where(i => i.StockStatus == "Distributed" && In(i.StockOutUtc)).ToList();
        var disposed = all.Where(i => i.StockStatus == "Disposed" && In(i.StockOutUtc)).ToList();
        var stock = all.Where(i => i.StockStatus == "InStock").ToList();
        var byType = all.Select(i => i.Category).Distinct().Select(cat => new
        {
            category = cat,
            received = received.Where(i => i.Category == cat).Sum(N),
            donated = given.Where(i => i.Category == cat).Sum(N),
            viaBms = given.Where(i => i.Category == cat && i.BmsSubmissionId != null).Sum(N),
            disposed = disposed.Where(i => i.Category == cat).Sum(N),
            inStock = stock.Where(i => i.Category == cat).Sum(N),
            avgDays = given.Where(i => i.Category == cat && i.ReceivedUtc != null).Select(i => (i.StockOutUtc!.Value - i.ReceivedUtc!.Value).TotalDays).DefaultIfEmpty().Average(),
        }).Where(x => x.received + x.donated + x.disposed + x.inStock > 0).OrderByDescending(x => x.received + x.donated).ToList();
        var bySource = received.Concat(given).GroupBy(i => jobs.GetValueOrDefault(i.JobId)?.DonorName ?? "—").Select(g => new
        {
            source = g.Key, stockIn = g.Any(i => jobs.GetValueOrDefault(i.JobId)?.Status == FleetJobStatus.StockIn),
            received = g.Where(i => In(i.ReceivedUtc)).Distinct().Sum(N), donated = g.Where(i => i.StockStatus == "Distributed" && In(i.StockOutUtc)).Distinct().Sum(N),
        }).OrderByDescending(x => x.received).Take(40).ToList();
        var oldest = stock.Where(i => i.ReceivedUtc != null).OrderBy(i => i.ReceivedUtc).Take(15).Select(i => new
        {
            i.Id, i.Category, i.Description, count = N(i), days = (int)(DateTime.UtcNow - i.ReceivedUtc!.Value).TotalDays, donor = jobs.GetValueOrDefault(i.JobId)?.DonorName, place = i.StockLocation,
        }).ToList();
        return Ok(new
        {
            from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"),
            received = received.Sum(N), donated = given.Sum(N), viaBms = given.Where(i => i.BmsSubmissionId != null).Sum(N), disposed = disposed.Sum(N), inStock = stock.Sum(N),
            families = given.Where(i => i.BmsHouseholdNo != null).Select(i => i.BmsHouseholdNo).Distinct().Count(),
            foundAtHandover = given.Where(i => i.ReceiveNote == NexusStockController.FoundAtHandover).Sum(N),
            valueDonatedAed = given.Sum(i => FleetCalc.ReportValue(i.Condition, N(i), i.UnitValueLowAed)),
            byType, bySource, oldest,
            bmsMatch = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Nexus.MatchReport", ct))?.Value,
        });
    }
}
