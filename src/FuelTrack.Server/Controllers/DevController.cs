// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): the developer Tarahum AI - super user only. Start a job, watch its steps live,
// see the changes, and Apply them (only after his OK). (c) 2027 Faraz Moula. All rights reserved.
using System.Text.Json;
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
[Route("api/dev")]
public class DevController(AppDbContext db, DevAgent agent, AuditService audit) : ControllerBase
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    async Task<bool> SuperAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.IsActive && (NexusAccess.IsSystemAdmin(me) || me.IsSuperUser || me.Role == UserRole.Developer);
    }

    public record Start(string Task, List<string>? Before);
    [HttpPost("tasks")]
    public async Task<IActionResult> Create(Start r, CancellationToken ct)
    {
        if (!await SuperAsync(ct)) return Forbid();
        var task = (r.Task ?? "").Trim();
        if (task.Length < 3 || task.Length > 12000) return BadRequest(new { message = "Tell Tarahum AI what to do (up to 12,000 characters)." });
        // earlier developer talk in this chat, so "continue" and "also…" work
        if (r.Before is { Count: > 0 }) task = "Earlier in this conversation:\n" + string.Join("\n", r.Before.TakeLast(6).Select(x => x.Length > 3000 ? x[..3000] : x)) + "\n\nNow: " + task;
        var t = new DevTask { ById = User.UserId(), Task = task };
        db.DevTasks.Add(t);
        audit.Log(User.UserId(), "DevAiStarted", nameof(DevTask), t.Id.ToString(), r.Task.Length > 200 ? r.Task[..200] : r.Task);
        await db.SaveChangesAsync(ct);
        await agent.StartAsync(t.Id);
        return Ok(new { t.Id });
    }

    [HttpGet("tasks/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        if (!await SuperAsync(ct)) return Forbid();
        var t = await db.DevTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        var steps = JsonSerializer.Deserialize<List<DevAgent.Step>>(t.StepsJson, J) ?? new();
        var changes = JsonSerializer.Deserialize<List<DevAgent.Change>>(t.ChangesJson, J) ?? new();
        return Ok(new
        {
            t.Id, t.Status, t.Answer, t.Tested, t.TestLog, t.Diff, t.UpdatedUtc,
            steps = steps.Select(s => new { s.Say, s.Tool, s.Args, result = s.Result.Length > 1500 ? s.Result[..1500] + " …" : s.Result }),
            changes = changes.Select(c => new { c.App, c.Path }).Distinct(),
            canApply = changes.Count > 0 && t.Tested && t.Status == "Done",
        });
    }

    [HttpPost("tasks/{id:guid}/apply")]
    public async Task<IActionResult> Apply(Guid id, CancellationToken ct)
    {
        if (!await SuperAsync(ct)) return Forbid();
        var t = await db.DevTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (t.Status != "Done") return BadRequest(new { message = "This job is not ready to apply." });
        audit.Log(User.UserId(), "DevAiApplied", nameof(DevTask), t.Id.ToString(), t.ChangesJson.Length > 400 ? t.ChangesJson[..400] : t.ChangesJson);
        var msg = await agent.ApplyAsync(db, t, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { message = msg, t.Status });
    }

    /// <summary>Puts back the files from before the change (BMS at once; Logistics with "FuelTrack Go Back" on the server desktop).</summary>
    [HttpPost("tasks/{id:guid}/undo")]
    public async Task<IActionResult> Undo(Guid id, CancellationToken ct)
    {
        if (!await SuperAsync(ct)) return Forbid();
        var t = await db.DevTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t?.AppliedRef is null) return BadRequest(new { message = "This change was not applied." });
        var said = new List<string>();
        foreach (var part in t.AppliedRef.Split(';'))
        {
            if (part.StartsWith("bms:"))
            {
                var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/dev/undo", new { stamp = part[4..] }, ct);
                said.Add(code == 200 && body.Contains("true") ? "Tarahum BMS: the earlier files are back (BMS restarts for a few seconds)." : "Tarahum BMS could not undo: " + NexusGateway.BmsMessage(body));
            }
            else if (part.StartsWith("logistics:"))
                said.Add("Tarahum Logistics: run \"FuelTrack Go Back\" on the server's desktop to put back the version from before this change.");
        }
        t.Status = "Undone"; t.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "DevAiUndone", nameof(DevTask), t.Id.ToString(), t.AppliedRef);
        await db.SaveChangesAsync(ct);
        return Ok(new { message = string.Join("\n", said) });
    }

    [HttpGet("tasks")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!await SuperAsync(ct)) return Forbid();
        return Ok(await db.DevTasks.AsNoTracking().OrderByDescending(x => x.CreatedUtc).Take(30)
            .Select(x => new { x.Id, task = x.Task.Length > 160 ? x.Task.Substring(0, 160) : x.Task, x.Status, x.Tested, x.CreatedUtc, x.UpdatedUtc }).ToListAsync(ct));
    }
}
