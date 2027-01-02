// v0.22.1 (agreed with Faraz Moula, 2 Jan 2027): Tarahum Nexus Server - the watchdog on the server computer
// (C:\TarahumNexus\Server, a separate program) checks every part every 30 seconds and repairs what was agreed. Here:
//   - its live status, timeline and charts for the Nexus Server monitor (admins and super users)
//   - its messages: each admin and super user gets them in the Nexus bell and on the phone; problems show as the red banner
//   - "make the Logistics backup now" when the backup is overdue
//   - pause repairs for a while (from the monitor)
// The watchdog talks only from this computer and with its own key (C:\TarahumNexus\Server\key.txt).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController, Route("api/nexus-server")]
public class NexusServerController(AppDbContext db, IConfiguration config, BackupService backup, ILogger<NexusServerController> log) : ControllerBase
{
    private string Home => config["NexusServer:Home"] ?? @"C:\TarahumNexus\Server";
    private string StateDir => Path.Combine(Home, "state");

    private bool MaySee() => User.IsAdmin() || User.SeesEveryone();

    /// <summary>The watchdog itself: from this computer (not through the website tunnel) and with its key.</summary>
    private bool FromWatchdog(string? key)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        if (ip is null || !System.Net.IPAddress.IsLoopback(ip)) return false;
        if (Request.Headers.ContainsKey("CF-Ray") || Request.Headers.ContainsKey("CF-Connecting-IP") || Request.Headers.ContainsKey("X-Forwarded-For")) return false;
        try
        {
            var real = System.IO.File.ReadAllText(Path.Combine(Home, "key.txt")).Trim();
            return !string.IsNullOrEmpty(real) && !string.IsNullOrEmpty(key) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(real), Encoding.UTF8.GetBytes(key.Trim()));
        }
        catch { return false; }
    }

    private static List<JsonElement> Lines(string file, int take)
    {
        var list = new List<JsonElement>();
        if (!System.IO.File.Exists(file)) return list;
        foreach (var l in System.IO.File.ReadLines(file).Reverse().Take(take))
        {
            try { list.Add(JsonDocument.Parse(l).RootElement.Clone()); } catch { }
        }
        list.Reverse();
        return list;
    }

    [Authorize, HttpGet("status")]
    public IActionResult Status()
    {
        if (!MaySee()) return Forbid();
        var file = Path.Combine(StateDir, "status.json");
        if (!System.IO.File.Exists(file)) return Ok(new { installed = false });
        JsonElement status;
        try { using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); status = JsonDocument.Parse(fs).RootElement.Clone(); }
        catch (Exception ex) { return Ok(new { installed = true, error = ex.Message }); }
        var at = status.TryGetProperty("at", out var a) && DateTime.TryParse(a.GetString(), out var t) ? t : DateTime.MinValue;
        var stale = (DateTime.Now - at).TotalSeconds > 150;   // the watchdog writes every 30 seconds
        var hist = Lines(Path.Combine(StateDir, "history.jsonl"), 2400);
        var step = Math.Max(1, hist.Count / 288);   // about 288 points on the charts
        return Ok(new
        {
            installed = true, stale, status,
            events = Lines(Path.Combine(StateDir, "events.jsonl"), 80),
            history = hist.Where((_, i) => i % step == 0 || i == hist.Count - 1),
        });
    }

    public record PauseIn(int Minutes);
    [Authorize, HttpPost("pause")]
    public IActionResult Pause([FromBody] PauseIn r)
    {
        if (!User.IsAdmin()) return Forbid();
        var f = Path.Combine(Home, "pause");
        if (r.Minutes <= 0) { if (System.IO.File.Exists(f)) System.IO.File.Delete(f); return Ok(new { paused = false }); }
        System.IO.File.WriteAllText(f, DateTime.Now.AddMinutes(Math.Min(r.Minutes, 24 * 60)).ToString("yyyy-MM-ddTHH:mm:ss"));
        return Ok(new { paused = true });
    }

    public record EventIn(string? Key, string? At, string? Level, string? Part, string? Title, string? Text, bool? Fixed);
    [AllowAnonymous, HttpPost("event")]
    public async Task<IActionResult> Event([FromBody] EventIn e, CancellationToken ct)
    {
        if (!FromWatchdog(e.Key)) return NotFound();
        var part = (e.Part ?? "server").Trim(); var title = (e.Title ?? "Nexus Server").Trim(); var text = (e.Text ?? "").Trim();
        var key = "nexus-" + part;
        switch (e.Level)
        {
            case "problem": await (ProblemLog.Current?.ReportAsync(key, "Nexus Server", title, text, "/nexus#server", "Warning") ?? Task.CompletedTask); break;
            case "failed": await (ProblemLog.Current?.ReportAsync(key, "Nexus Server", title, text, "/nexus#server", "Error") ?? Task.CompletedTask); break;
            case "ok": case "fixed": ProblemLog.Current?.Resolve(key); break;
        }
        // the bell and the phone: each admin and super user (a problem once an hour per part; fixes and the daily summary always)
        var since = DateTime.UtcNow.AddHours(-1);
        var noisy = e.Level == "problem" && await db.Notifications.AnyAsync(n => n.Title == "⚠ " + title && n.CreatedUtc >= since, ct);
        if (!noisy && e.Level is "problem" or "failed" or "fixed" or "summary")
        {
            var icon = e.Level switch { "fixed" => "✅ ", "summary" => "🛰 ", _ => "⚠ " };
            var people = await db.Employees.AsNoTracking().Where(x => x.IsActive && (x.IsSuperUser || x.Role == UserRole.Admin || x.Role == UserRole.Developer)).Select(x => x.Id).ToListAsync(ct);
            foreach (var id in people)
                db.Notifications.Add(new Notification { RecipientId = id, Title = icon + title, Body = text, Link = "/nexus#server" });
            await db.SaveChangesAsync(ct);
        }
        return Ok(new { ok = true });
    }

    public record KeyIn(string? Key);
    [AllowAnonymous, HttpPost("backup-now")]
    public async Task<IActionResult> BackupNow([FromBody] KeyIn r, CancellationToken ct)
    {
        if (!FromWatchdog(r.Key)) return NotFound();
        var (ok, msg) = await backup.RunAsync(ct);
        log.LogInformation("Nexus Server asked for a backup: {Ok} {Msg}", ok, msg);
        return ok ? Ok(new { ok, msg }) : StatusCode(500, new { ok, msg });
    }
}
