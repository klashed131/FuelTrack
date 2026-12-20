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
public class FleetItemsController(AppDbContext db, FileStorage files, FleetCollectionService fleet, AiService ai, AuditService audit) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;

    /// <summary>Driver, a helper of that day, or the office.</summary>
    private async Task<bool> MayWorkOnAsync(Employee me, FleetJob job, CancellationToken ct) =>
        IsOffice(me) || job.DriverId == me.Id ||
        (job.DayId is Guid d && await db.FleetDays.AsNoTracking().AnyAsync(x => x.Id == d && (x.Helper1Id == me.Id || x.Helper2Id == me.Id), ct));

    public static object ItemDto(FleetItem i) => new
    {
        i.Id, i.JobId, i.PhotoId, hasPhoto = i.PhotoPath != null, i.Category, i.CategoryAr, i.Description, i.DescriptionAr, i.Brand, i.Size,
        i.Count, i.AiCount, condition = i.Condition.ToString(), i.AiScore, suggestReject = i.AiScore is int s && s < FleetCalc.MinCollectScore,
        rejectReason = i.RejectReason == RejectReason.None ? null : i.RejectReason.ToString(), i.RejectNote, i.RejectNoteAr,
        i.UnitValueLowAed, i.UnitValueHighAed, valueLowAed = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed),
        i.ValueEditedByUser, i.Confirmed, i.CreatedUtc,
    };

    // ------------------------------------------------------------------ item photo → groups to confirm
    /// <summary>
    /// One photo of items at a stop. photoId is made on the phone, so a photo sent twice on a weak signal is stored once.
    /// Returns the groups the AI found (or one empty group when the AI is not set up) for the driver to confirm.
    /// </summary>
    [HttpPost("jobs/{id:guid}/items/photo")]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Photo(Guid id, [FromForm] Guid photoId, IFormFile photo, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        using var ms = new MemoryStream();
        await photo.CopyToAsync(ms, ct);
        if (job.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived)
        { job.ArrivedUtc ??= DateTime.UtcNow; job.LoadingUtc ??= DateTime.UtcNow; job.Status = FleetJobStatus.Loading; }   // photos mean loading has started
        var items = await fleet.AnalysePhotoAsync(job, photoId == Guid.Empty ? Guid.NewGuid() : photoId, ms.ToArray(), me.Id, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { aiReady = await ai.VisionReadyAsync(ct), items = items.Select(ItemDto) });
    }

    [HttpGet("jobs/{id:guid}/items")]
    public async Task<IActionResult> List(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        var items = await db.FleetItems.AsNoTracking().Where(i => i.JobId == id).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        return Ok(items.Select(ItemDto));
    }

    public record ItemUpdate(int? Count, string? Condition, string? RejectReason, string? Category, string? Description,
        decimal? UnitValueLowAed, decimal? UnitValueHighAed, Guid? VoiceId, bool? Confirmed);

    /// <summary>The driver confirms or corrects a group with taps (count ±, condition, reason). The office can also edit values.</summary>
    [HttpPut("items/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ItemUpdate r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var item = await db.FleetItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        var job = item is null ? null : await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == item.JobId, ct);
        if (item is null || job is null || !await MayWorkOnAsync(me, job, ct)) return NotFound();
        if (r.Count is int c) item.Count = Math.Clamp(c, 0, 100000);
        if (Enum.TryParse<ItemCondition>(r.Condition, true, out var cond)) item.Condition = cond;
        if (item.Condition == ItemCondition.Rejected)
        {
            if (Enum.TryParse<RejectReason>(r.RejectReason, true, out var rr)) item.RejectReason = rr;
            else if (item.RejectReason == RejectReason.None) item.RejectReason = RejectReason.Other;
        }
        else { item.RejectReason = RejectReason.None; }
        if (!string.IsNullOrWhiteSpace(r.Category)) { item.Category = r.Category.Trim(); item.CategoryAr = null; }
        if (r.Description is not null) { item.Description = r.Description.Trim(); item.DescriptionAr = null; }
        if (r.UnitValueLowAed is decimal lo)
        {
            item.UnitValueLowAed = Math.Max(0, lo); item.UnitValueHighAed = Math.Max(item.UnitValueLowAed.Value, r.UnitValueHighAed ?? lo);
            item.ValueEditedByUser = true;
        }
        else if (!item.ValueEditedByUser)
        {
            var (tl, th) = FleetCollectionService.TypicalRange(item);
            FleetCollectionService.SetValue(item, tl, th);   // condition changed: value follows the condition table
        }
        if (r.VoiceId is Guid vid && await db.VoiceNotes.FirstOrDefaultAsync(v => v.Id == vid, ct) is { } voice)
        {
            voice.ItemId = item.Id;
            if (voice.Done) await fleet.ApplyVoiceAsync(voice, ct);
        }
        if (r.Confirmed is bool ok) item.Confirmed = ok;
        item.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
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
        var item = new FleetItem
        {
            Id = Guid.NewGuid(), JobId = job.Id, DayId = job.DayId, PhotoId = Guid.Empty, Category = string.IsNullOrWhiteSpace(r.Category) ? "Item" : r.Category.Trim(),
            Count = Math.Max(1, r.Count), Condition = Enum.TryParse<ItemCondition>(r.Condition, true, out var c) ? c : ItemCondition.Good, Confirmed = true, ByEmployeeId = me.Id,
        };
        if (item.Condition == ItemCondition.Rejected) item.RejectReason = RejectReason.Other;
        db.FleetItems.Add(item);
        await db.SaveChangesAsync(ct);
        return Ok(ItemDto(item));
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
        await fleet.ProcessVoiceAsync(note, ct);
        await db.SaveChangesAsync(ct);
        return Ok(VoiceDto(note, note.Done ? null : AiService.LastTranscribeError));
    }

    [HttpGet("voice/{id:guid}")]
    public async Task<IActionResult> GetVoice(Guid id, CancellationToken ct)
    {
        var note = await db.VoiceNotes.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        return note is null ? NotFound() : Ok(VoiceDto(note));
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
        sttReady = why != "no key",
        message = v.Done ? null : why switch
        {
            "no key" => "Voice note saved, but speech-to-text is not switched on yet: an admin adds the free Gemini key in the portal (Settings → AI services).",
            null => "Voice note saved. The text will appear shortly.",
            _ => $"Voice note saved, but it could not be turned into text: {why}. It will be tried again later.",
        },
    };
}
