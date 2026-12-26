// Fleet collections (v0.12): item photos with AI counts, condition and value (points 11-17, 30),
// and spoken notes that are saved in English and shown in Arabic (point 31).
// The driver never types: counts are confirmed with taps, notes are spoken.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/fleet")]
public class FleetItemsController(AppDbContext db, FileStorage files, FleetCollectionService fleet, AiService ai, AuditService audit, FleetReportService reports, IServiceScopeFactory scopes, ILogger<FleetItemsController> log) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;

    /// <summary>Driver, a helper of that day, or the office.</summary>
    /// <summary>The office always; the driver and helpers of that day while it runs and, after it ends, until midnight
    /// of the same day (same-day corrections, agreed 20 Dec 2026).</summary>
    private async Task<bool> MayWorkOnAsync(Employee me, FleetJob job, CancellationToken ct)
    {
        if (IsOffice(me)) return true;
        var day = job.DayId is Guid d ? await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d, ct) : null;
        var crew = job.DriverId == me.Id || (day is not null && (day.DriverId == me.Id || day.Helper1Id == me.Id || day.Helper2Id == me.Id));
        if (!crew) return false;
        // v0.13.30: the crew can correct a finished day on that day and the next day (then only the office)
        return day is null || day.Status == FleetDayStatus.Active || day.StartUtc.AddHours(4).Date >= DateTime.UtcNow.AddHours(4).Date.AddDays(-1);
    }

    /// <summary>After a same-day correction the day's one report is made again.</summary>
    private async Task AfterChangeAsync(Guid? dayId, CancellationToken ct)
    {
        if (dayId is Guid d && await db.FleetDays.AsNoTracking().AnyAsync(x => x.Id == d && x.Status == FleetDayStatus.Completed, ct))
            FleetReportService.RefreshLater(scopes, d);
    }

    /// <summary>Categories the driver picks from (no typing), with Arabic.</summary>
    public static readonly (string En, string Ar)[] Categories =
    {
        ("Sofa", "كنبة"), ("Chair", "كرسي"), ("Table", "طاولة"), ("Bed", "سرير"), ("Mattress", "مرتبة"), ("Cupboard", "خزانة"),
        ("Wardrobe", "دولاب"), ("TV", "تلفزيون"), ("Fridge", "ثلاجة"), ("Washing machine", "غسالة"), ("Cooker", "طباخ"),
        ("Microwave", "ميكروويف"), ("Air conditioner", "مكيف"), ("Fan", "مروحة"), ("Carpet", "سجادة"), ("Curtains", "ستائر"),
        ("Clothes", "ملابس"), ("Shoes", "أحذية"), ("Bags", "حقائب"), ("Toys", "ألعاب"), ("Books", "كتب"), ("Kitchen items", "أدوات مطبخ"),
        ("Plates", "صحون"), ("Cups", "أكواب"), ("Electronics", "أجهزة إلكترونية"), ("Bicycle", "دراجة"), ("Boxes", "صناديق"), ("Other", "أخرى"),
    };
    public static string? CategoryAr(string en) => Categories.FirstOrDefault(c => string.Equals(c.En, en, StringComparison.OrdinalIgnoreCase)).Ar;

    [HttpGet("items/categories")]
    public IActionResult ListCategories() => Ok(Categories.Select(c => new { en = c.En, ar = c.Ar }));

    private static string? PriceNoteOf(string? json)
    {
        try { return json is null ? null : System.Text.Json.JsonSerializer.Deserialize<ItemGroup>(json)?.PriceNote; } catch { return null; }
    }

    /// <summary>v0.15: why a photo can't go under this donor (null = fine). Uses when and where the phone took it, so photos sent
    /// later (no connection at the time) are judged by the moment they were taken.</summary>
    private async Task<string?> WrongDonorAsync(FleetJob job, string? capUtc, double? capLat, double? capLng, CancellationToken ct)
    {
        if (!DateTime.TryParse(capUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) return null;   // older app: no check
        if (job.DayId is Guid day)
        {
            var other = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == day && j.Id != job.Id && j.ArrivedUtc != null && j.ArrivedUtc <= at
                    && (j.DoneUtc == null || j.DoneUtc >= at.AddMinutes(-2)) && (j.Status == FleetJobStatus.Arrived || j.Status == FleetJobStatus.Loading || j.DoneUtc != null))
                .OrderByDescending(j => j.ArrivedUtc).FirstOrDefaultAsync(ct);
            if (other is not null && (job.ArrivedUtc is null || job.ArrivedUtc > at))
                return $"This photo was taken at {at.AddHours(4):HH:mm}, while the team was at {other.DonorName}. Open {other.DonorName} to add its items.";
        }
        if (capLat is double la && capLng is double lo && job.Lat is double jl && job.Lng is double jg && !job.PinApprox)
        {
            var km = GeoMath.HaversineKm(la, lo, jl, jg);
            if (km > 0.6) return $"This photo was taken {km:0.0} km away from {job.DonorName}. Item photos can only be taken at the donor.";
        }
        return null;
    }

    public record MoveItems(List<Guid> ItemIds, Guid ToJobId);

    /// <summary>v0.15 (agreed 24 Dec 2026): the office moves items saved under the wrong donor to the right one.
    /// Items on the same photo move together.</summary>
    [HttpPost("items/move")]
    public async Task<IActionResult> Move([FromBody] MoveItems r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var to = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == r.ToJobId, ct);
        if (to is null) return NotFound(new { message = "The donor was not found." });
        var picked = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id)).ToListAsync(ct);
        if (picked.Count == 0) return BadRequest(new { message = "Tick at least one item." });
        var photos = picked.Where(i => i.PhotoId != Guid.Empty).Select(i => i.PhotoId).Distinct().ToList();
        var all = await db.FleetItems.Where(i => r.ItemIds.Contains(i.Id) || (photos.Contains(i.PhotoId) && i.PhotoId != Guid.Empty)).ToListAsync(ct);
        var fromJobs = all.Select(i => i.JobId).Distinct().ToList();
        foreach (var i in all) { i.JobId = to.Id; i.DayId = to.DayId; i.DupOfId = null; i.DupChecked = false; i.UpdatedUtc = DateTime.UtcNow; }
        if (to.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived) { to.Status = FleetJobStatus.Loading; to.ArrivedUtc ??= DateTime.UtcNow; to.LoadingUtc ??= DateTime.UtcNow; }
        audit.Log(me.Id, "FleetItemsMoved", nameof(FleetJob), to.Id, $"{all.Count} item(s) moved to {to.DonorName}");
        await db.SaveChangesAsync(ct);
        foreach (var j in fromJobs.Append(to.Id).Distinct()) await fleet.FlagDuplicatesAsync(j, ct);
        await AfterChangeAsync(to.DayId, ct);
        foreach (var d in await db.FleetJobs.AsNoTracking().Where(j => fromJobs.Contains(j.Id) && j.DayId != to.DayId).Select(j => j.DayId).Distinct().ToListAsync(ct))
            await AfterChangeAsync(d, ct);
        return Ok(new { moved = all.Count, to = to.DonorName });
    }

    public static object ItemDto(FleetItem i) => new
    {
        i.Id, i.JobId, i.PhotoId, i.CropBox, hasPhoto = i.PhotoPath != null, i.Category, i.CategoryAr, i.Description, i.DescriptionAr, i.Brand, i.Size,
        i.Count, i.AiCount, condition = i.Condition.ToString(), i.AiScore, suggestReject = i.AiScore is int s && s < FleetCalc.MinCollectScore,
        rejectReason = i.RejectReason == RejectReason.None ? null : i.RejectReason.ToString(), i.RejectNote, i.RejectNoteAr,
        i.UnitValueLowAed, i.UnitValueHighAed, valueLowAed = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed),
        newPriceAed = FleetCollectionService.NewPrice(i.AiJson),
        priceChecked = i.AiJson != null && i.AiJson.Contains("\"PriceChecked\":true"),
        priceNote = PriceNoteOf(i.AiJson),
        i.ValueEditedByUser, i.Confirmed, i.CreatedUtc, i.IsElectrical, i.WorkingStatus, i.NotWorkingFoundLater,
        byAi = i.AiJson != null, aiModel = AiModelOf(i.AiJson),
        waiting = i.AiJson == null && !i.AiGaveUp && i.PhotoPath != null && !i.ValueEditedByUser, i.AiTries, i.AiGaveUp,
        i.DupOfId,
    };

    private static string? AiModelOf(string? json)
    {
        if (json is null) return null;
        try { using var d = System.Text.Json.JsonDocument.Parse(json); return d.RootElement.TryGetProperty("Model", out var m) ? m.GetString() : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ item photo → groups to confirm
    /// <summary>
    /// One photo of items at a stop. photoId is made on the phone, so a photo sent twice on a weak signal is stored once.
    /// Returns the groups the AI found (or one empty group when the AI is not set up) for the driver to confirm.
    /// </summary>
    [HttpPost("jobs/{id:guid}/items/photo")]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Photo(Guid id, [FromForm] Guid photoId, IFormFile photo, CancellationToken ct, [FromForm] string? focus = null, [FromForm] string? live = null,
        IFormFile? thumb = null, [FromForm] string? capUtc = null, [FromForm] double? capLat = null, [FromForm] double? capLng = null)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        // v0.15 (agreed 24 Dec 2026): item photos are saved only under the donor the team was really at when the photo was taken
        if (!IsOffice(me) && await WrongDonorAsync(job, capUtc, capLat, capLng, ct) is string why)
        {
            await HttpContext.RequestServices.GetRequiredService<ProblemLog>().ReportAsync($"items-wrong:{job.Id}", "Fleet",
                $"Item photo refused for {job.DonorName}", $"{me.FullName}: {why}", job.DayId is Guid dd ? $"#/fleet?t=drivers&day={dd}" : null);
            return StatusCode(409, new { message = why });
        }
        using var ms = new MemoryStream();
        await photo.CopyToAsync(ms, ct);
        if (job.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived)
        { job.ArrivedUtc ??= DateTime.UtcNow; job.LoadingUtc ??= DateTime.UtcNow; job.Status = FleetJobStatus.Loading; }   // photos mean loading has started
        var pid = photoId == Guid.Empty ? Guid.NewGuid() : photoId;
        var items = await fleet.AnalysePhotoAsync(job, pid, ms.ToArray(), me.Id, ct, focus, live);
        // v0.15: the small preview made on the phone, kept next to the photo (lists load it instead of the full photo)
        if (thumb is { Length: > 0 and < 400_000 } && items.FirstOrDefault()?.PhotoPath is string pp)
            try { await using var f = System.IO.File.Create(Thumbnails.PathFor(files.FullPath(pp))); await thumb.CopyToAsync(f, ct); } catch { }
        await db.SaveChangesAsync(ct);
        await fleet.FlagDuplicatesAsync(job.Id, ct);
        await AfterChangeAsync(job.DayId, ct);
        var recognised = items.Any(i => i.AiJson != null);
        // v0.13.29: nothing recognisable on the photo → nothing saved; Tarahum AI not reachable → the photo waits and is read automatically
        return Ok(new { aiReady = await ai.VisionReadyAsync(ct), recognised, notRecognised = items.Count == 0,
            aiMessage = items.Count == 0 ? "Not recognised – move closer or try another angle. The photo was not saved."
                : recognised ? null : "Tarahum AI is not reachable right now. The photo is kept and will be recognised automatically.",
            items = items.Select(ItemDto) });
    }

    /// <summary>Reads again the photos whose items were not recognised (e.g. taken before the AI key was added).
    /// Items the team already changed by hand are kept.</summary>
    [HttpPost("days/{dayId:guid}/items/recognise")]
    public async Task<IActionResult> Recognise(Guid dayId, [FromQuery] bool all, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == dayId, ct);
        if (day is null || (!IsOffice(me) && day.DriverId != me.Id)) return NotFound();
        if (!await ai.VisionReadyAsync(ct)) return BadRequest(new { message = "Add the free Gemini key in Settings → AI services first." });
        // v0.13.10: reading every photo again (and so the prices) is for the super user only
        if (all && !User.IsSuper()) return BadRequest(new { message = "Only the super user can read all photos again." });
        var (done, failed) = await fleet.RecogniseAgainAsync(dayId, all, ct);
        await db.SaveChangesAsync(ct);
        foreach (var jid in await db.FleetItems.Where(i => i.DayId == dayId).Select(i => i.JobId).Distinct().ToListAsync(ct)) await fleet.FlagDuplicatesAsync(jid, ct);
        if (done > 0) await reports.RefreshAsync(dayId, ct);
        return Ok(new { done, failed, message = failed > 0 && done == 0 ? $"Not recognised: {AiService.LastGeminiError}" : done == 0 && failed == 0 ? "Nothing to read again: every photo is already recognised or was checked by hand." : $"{done} photo(s) read by Tarahum AI{(AiService.WorkingModel is string m ? $" ({m})" : "")}." });
    }

    [HttpGet("jobs/{id:guid}/items")]
    public async Task<IActionResult> List(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        await fleet.FlagDuplicatesAsync(id, ct);
        var items = await db.FleetItems.AsNoTracking().Where(i => i.JobId == id).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        return Ok(items.Select(ItemDto));
    }

    public record ItemUpdate(int? Count, string? Condition, string? RejectReason, string? Category, string? Description,
        decimal? UnitValueLowAed, decimal? UnitValueHighAed, Guid? VoiceId, bool? Confirmed,
        string? WorkingStatus = null, bool? FoundLater = null, bool? Accepted = null);

    /// <summary>The driver confirms or corrects a group with taps (count ±, condition, reason). The office can also edit values.</summary>
    [HttpPut("items/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ItemUpdate r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var item = await db.FleetItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        var job = item is null ? null : await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == item.JobId, ct);
        if (item is null || job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        if (!IsOffice(me) && (r.Category is not null || r.Description is not null))
            return BadRequest(new { message = "Item names come from Tarahum AI; the office can correct them in the portal." });
        // v0.13.10 (agreed 20 Dec 2026): items Tarahum AI recognised keep its name, details and price. Only an item it could not
        // identify gets a description and an estimated value from the team (0 when they don't know the price).
        var recognised = item.AiJson != null && item.Category != "Item";
        if (recognised && (!string.IsNullOrWhiteSpace(r.Category) || r.Description is not null || r.UnitValueLowAed is not null))
            return BadRequest(new { message = "Tarahum AI recognised this item, so its name, details and value can't be typed by hand. Change its condition, count or decision instead." });
        if (r.Count is int c) item.Count = Math.Clamp(c, 0, 100000);
        if (!string.IsNullOrWhiteSpace(r.Category)) { item.Category = r.Category.Trim(); item.CategoryAr = CategoryAr(item.Category); if (item.AiJson is null) FleetCollectionService.SetElectrical(item, null); }
        if (Enum.TryParse<ItemCondition>(r.Condition, true, out var cond)) item.Condition = cond;
        // Accepted / Rejected dropdown (v0.13.1): accepting a rejected item brings back the condition the photo suggested
        if (r.Accepted == true && item.Condition == ItemCondition.Rejected)
        { item.Condition = FleetCalc.SuggestCondition(item.AiScore) is var sc && sc != ItemCondition.Rejected ? sc : ItemCondition.Good; if (item.WorkingStatus == "NotWorking") item.WorkingStatus = "NotTested"; }
        if (r.Accepted == false) item.Condition = ItemCondition.Rejected;
        // "Does it work?" (electrical): not working = rejected with reason Not working; works / not tested = value follows
        if (r.WorkingStatus is "Works" or "NotWorking" or "NotTested")
        {
            item.IsElectrical = true;
            if (r.WorkingStatus != "NotTested" && item.WorkingStatus != r.WorkingStatus) item.TestedUtc = DateTime.UtcNow;   // v0.16
            item.WorkingStatus = r.WorkingStatus;
            if (r.WorkingStatus == "NotWorking")
            {
                item.Condition = ItemCondition.Rejected; item.RejectReason = RejectReason.NotWorking;
                item.NotWorkingFoundLater = r.FoundLater == true || item.NotWorkingFoundLater;
            }
            else if (item.Condition == ItemCondition.Rejected && item.RejectReason == RejectReason.NotWorking)
            { item.Condition = FleetCalc.SuggestCondition(item.AiScore) is var sc2 && sc2 != ItemCondition.Rejected ? sc2 : ItemCondition.Good; item.RejectReason = RejectReason.None; item.NotWorkingFoundLater = false; }
        }
        if (item.Condition == ItemCondition.Rejected)
        {
            if (Enum.TryParse<RejectReason>(r.RejectReason, true, out var rr)) { item.RejectReason = rr; if (rr == RejectReason.NotWorking) { item.IsElectrical = true; item.WorkingStatus = "NotWorking"; } }
            else if (item.RejectReason == RejectReason.None) item.RejectReason = RejectReason.Other;
        }
        else { item.RejectReason = RejectReason.None; }
        if (r.Description is not null) { item.Description = r.Description.Trim(); item.DescriptionAr = null; }
        if (r.UnitValueLowAed is decimal lo)
        {
            item.UnitValueLowAed = Math.Max(0, lo); item.UnitValueHighAed = Math.Max(item.UnitValueLowAed.Value, r.UnitValueHighAed ?? lo);
            item.ValueEditedByUser = true;
        }
        else if (!item.ValueEditedByUser)
        {
            FleetCollectionService.SetValue(item);   // condition changed: value follows the condition
        }
        if (r.VoiceId is Guid vid && await db.VoiceNotes.FirstOrDefaultAsync(v => v.Id == vid, ct) is { } voice)
        {
            voice.ItemId = item.Id;
            if (voice.Done) await fleet.ApplyVoiceAsync(voice, ct);
        }
        if (r.Confirmed is bool ok) item.Confirmed = ok;
        item.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(job.DayId, ct);
        return Ok(ItemDto(item));
    }

    public record AddItem(string Category, int Count, string? Condition);

    /// <summary>A group the AI missed (added with taps from a short list of categories).</summary>
    [HttpPost("jobs/{id:guid}/items")]
    public async Task<IActionResult> Add(Guid id, [FromBody] AddItem r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        // v0.13.29 (agreed 21 Dec 2026): drivers add items only by photo, named by Tarahum AI; the office can still add by hand
        if (!IsOffice(me)) return BadRequest(new { message = "Items are added by photo: Tarahum AI names them." });
        var item = new FleetItem
        {
            Id = Guid.NewGuid(), JobId = job.Id, DayId = job.DayId, PhotoId = Guid.Empty, Category = string.IsNullOrWhiteSpace(r.Category) ? "Item" : r.Category.Trim(),
            CategoryAr = string.IsNullOrWhiteSpace(r.Category) ? null : CategoryAr(r.Category.Trim()),
            Count = Math.Max(1, r.Count), Condition = Enum.TryParse<ItemCondition>(r.Condition, true, out var c) ? c : ItemCondition.Good, Confirmed = true, ByEmployeeId = me.Id,
        };
        if (item.Condition == ItemCondition.Rejected) item.RejectReason = RejectReason.Other;
        FleetCollectionService.SetElectrical(item, null);
        db.FleetItems.Add(item);
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(job.DayId, ct);
        return Ok(ItemDto(item));
    }

    public record DupAnswer(bool Same);
    /// <summary>v0.13.49: the team answers "is this the same item as the one on the other photo?" Same = this entry is removed;
    /// not the same = both are kept (two of them) and it is not asked again.</summary>
    [HttpPost("items/{id:guid}/duplicate")]
    public async Task<IActionResult> Duplicate(Guid id, [FromBody] DupAnswer r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var item = await db.FleetItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        var job = item is null ? null : await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == item.JobId, ct);
        if (item is null || job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        if (r.Same)
        {
            db.FleetItems.Remove(item);
            audit.Log(me.Id, "FleetItemDuplicateRemoved", nameof(FleetItem), item.Id, $"{item.Count} × {item.Category} (same as {item.DupOfId})");
        }
        else { item.DupChecked = true; item.DupOfId = null; item.Confirmed = true; }
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(job.DayId, ct);
        var items = await db.FleetItems.AsNoTracking().Where(i => i.JobId == job.Id).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        return Ok(items.Select(ItemDto));
    }

    [HttpDelete("items/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var item = await db.FleetItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        var job = item is null ? null : await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == item.JobId, ct);
        if (item is null || job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        db.FleetItems.Remove(item);
        audit.Log(me.Id, "FleetItemRemoved", nameof(FleetItem), item.Id, $"{item.Count} × {item.Category}");
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(job.DayId, ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ spoken notes
    /// <summary>
    /// A note spoken by holding the button. Saved first; turned into English and Arabic text right away when the AI is set up
    /// (otherwise later, by the daily housekeeping). voiceId is made on the phone so a resend is stored once.
    /// </summary>
    [HttpPost("voice")]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Voice([FromForm] Guid voiceId, [FromForm] Guid? jobId, [FromForm] Guid? itemId, IFormFile audio, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var note = await db.VoiceNotes.FirstOrDefaultAsync(v => v.Id == voiceId, ct);
        if (note is null)
        {
            var ext = Path.GetExtension(audio.FileName).ToLowerInvariant() is ".wav" ? ".wav" : ".m4a";
            var n = voiceId.ToString("N");
            var rel = Path.Combine(n[..2], n + ext);
            var full = files.Under("voice", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await using (var fs = System.IO.File.Create(full)) await audio.CopyToAsync(fs, ct);
            note = new VoiceNote { Id = voiceId, JobId = jobId, ItemId = itemId, ByEmployeeId = me.Id, AudioPath = rel };
            db.VoiceNotes.Add(note);
            await db.SaveChangesAsync(ct);
        }
        // the phone waits at most ~25 s; if Tarahum AI needs longer, it finishes in the background and the text is added then
        string? why = null;
        try
        {
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quick.CancelAfter(TimeSpan.FromSeconds(25));
            await fleet.ProcessVoiceAsync(note, quick.Token);
            await db.SaveChangesAsync(ct);
            why = note.Done ? null : AiService.LastTranscribeError;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { why = null; }
        if (!note.Done && why != "no key") FinishVoiceLater(note.Id);
        return Ok(VoiceDto(note, note.Done ? null : why));
    }

    /// <summary>Keeps trying a voice note in the background (now, after 1 minute, after 5 minutes) until it has its text.</summary>
    private void FinishVoiceLater(Guid id) => _ = Task.Run(async () =>
    {
        foreach (var wait in new[] { 0, 60, 300 })
        {
            try
            {
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                using var scope = scopes.CreateScope();
                var sdb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var sfleet = scope.ServiceProvider.GetRequiredService<FleetCollectionService>();
                var n = await sdb.VoiceNotes.FirstOrDefaultAsync(v => v.Id == id);
                if (n is null || n.Done) return;
                await sfleet.ProcessVoiceAsync(n);
                await sdb.SaveChangesAsync();
                if (n.Done)
                {
                    var dayId = n.JobId is Guid j ? await sdb.FleetJobs.Where(x => x.Id == j).Select(x => x.DayId).FirstOrDefaultAsync() : null;
                    if (dayId is Guid d && await sdb.FleetDays.AnyAsync(x => x.Id == d && x.Status == FleetDayStatus.Completed))
                        await scope.ServiceProvider.GetRequiredService<FleetReportService>().RefreshAsync(d);
                    return;
                }
            }
            catch (Exception ex) { log.LogWarning(ex, "Voice note {Id} could not be finished", id); }
        }
    });

    /// <summary>Settings → Tarahum AI: voice notes still without text, and a button to turn them into text now (shows the real reason if it fails).</summary>
    [HttpGet("voice/waiting")]
    public async Task<IActionResult> VoiceWaiting(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        return Ok(new { waiting = await db.VoiceNotes.CountAsync(v => !v.Done && v.CreatedUtc > DateTime.UtcNow.AddDays(-30), ct) });
    }

    [HttpPost("voice/retry")]
    public async Task<IActionResult> VoiceRetry(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var list = await db.VoiceNotes.Where(v => !v.Done && v.CreatedUtc > DateTime.UtcNow.AddDays(-30)).OrderByDescending(v => v.CreatedUtc).Take(10).ToListAsync(ct);
        var done = 0;
        foreach (var n in list)
        {
            await fleet.ProcessVoiceAsync(n, ct);
            await db.SaveChangesAsync(ct);
            if (n.Done) done++;
            else break;   // the same reason would stop the rest: show it
        }
        var left = await db.VoiceNotes.CountAsync(v => !v.Done && v.CreatedUtc > DateTime.UtcNow.AddDays(-30), ct);
        return Ok(new { done, left, message = list.Count == 0 ? "No voice notes are waiting."
            : done == list.Count ? $"{done} voice note(s) turned into text by Tarahum AI."
            : $"{done} turned into text; {left} still waiting. Reason: {AiService.LastTranscribeError ?? "the recording could not be read"}." });
    }

    [HttpGet("voice/{id:guid}")]
    public async Task<IActionResult> GetVoice(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);   // v0.17.14 (audit): same check as the recording itself
        var note = await db.VoiceNotes.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        return note is null || (note.ByEmployeeId != me.Id && !IsOffice(me)) ? NotFound() : Ok(VoiceDto(note));
    }

    /// <summary>The original recording (kept with the record).</summary>
    [HttpGet("voice/{id:guid}/audio")]
    public async Task<IActionResult> Audio(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var note = await db.VoiceNotes.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (note is null || (note.ByEmployeeId != me.Id && !IsOffice(me))) return NotFound();
        var full = files.Under("voice", note.AudioPath);
        return System.IO.File.Exists(full) ? PhysicalFile(full, note.AudioPath.EndsWith(".wav") ? "audio/wav" : "audio/mp4") : NotFound();
    }

    private static object VoiceDto(VoiceNote v, string? why = null) => new
    {
        v.Id, v.Done, v.Language, v.Original, v.TextEn, v.TextAr, reason = v.Reason?.ToString(),
        hint = v.HintJson is null ? (System.Text.Json.JsonElement?)null : System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(v.HintJson),
        sttReady = why != "no key",
        message = v.Done ? null : why switch
        {
            "no key" => "Voice note saved, but Tarahum AI is not switched on yet: an admin adds the free Gemini key in the portal (Settings → Tarahum AI).",
            null => "Voice note saved. The text will appear shortly.",
            _ => $"Voice note saved, but it could not be turned into text: {why}. It will be tried again later.",
        },
    };
}
