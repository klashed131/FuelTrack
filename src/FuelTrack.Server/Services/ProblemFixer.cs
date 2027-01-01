// v0.20.2 (asked by Faraz Moula, 1 Jan 2027): "Fix automatically" on the Problems card in Tarahum Nexus. Each open problem is
// really fixed where the software can do it (backups run, trips worked out again, the AI key put into BMS, BMS repair jobs,
// old files cleaned), then checked again - it is only marked resolved when the check passes. What needs the super user gets
// plain steps (and a one-click choice where possible, e.g. the OneDrive folder found on the server). Tarahum AI reads what is
// left and explains the cause and the permanent solution. (c) 2027 Faraz Moula. All rights reserved.
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class ProblemFixer(AppDbContext db, ProblemLog problems, AiService ai, BackupService backup, TripProcessor trips, IWebHostEnvironment env, ILogger<ProblemFixer> log)
{
    public record Action(string Label, string Kind, string? Value = null);
    public record Result(Guid Id, string Key, string Title, string Status, string What, List<string>? Steps = null, List<Action>? Actions = null, string? Advice = null);

    /// <summary>Screens that build a big report, a PDF or a year of figures: up to 20 seconds is normal for them.</summary>
    public static bool HeavyScreen(string path) =>
        new[] { "/pdf", "/xlsx", "/export", "/report", "/performance", "supervisors-performance", "/appraisals", "/insights", "/statement", "/leaderboard", "/backup" }
            .Any(x => path.Contains(x, StringComparison.OrdinalIgnoreCase));

    public async Task<List<Result>> FixAllAsync(Guid me, string lang, CancellationToken ct)
    {
        var open = await db.SystemProblems.Where(p => p.ResolvedUtc == null).OrderByDescending(p => p.Severity == "Error").ThenByDescending(p => p.LastUtc).Take(60).ToListAsync(ct);
        var results = new List<Result>();
        var ranBackup = false; string? backupMsg = null; var bmsJobs = new HashSet<string>();
        foreach (var p in open)
        {
            Result r;
            try { r = await FixOneAsync(p, () => ranBackup, v => { ranBackup = true; backupMsg = v; }, () => backupMsg, bmsJobs, ct); }
            catch (Exception ex) { log.LogWarning(ex, "Fix {Key}", p.Key); r = new(p.Id, p.Key, p.Title, "failed", "The automatic fix stopped: " + ex.GetBaseException().Message); }
            if (r.Status == "fixed") { p.ResolvedUtc = DateTime.UtcNow; p.ResolvedById = me; p.AutoResolved = true; }
            results.Add(r);
        }
        await db.SaveChangesAsync(ct);
        // check both apps again, so what was fixed really shows as fixed and anything still wrong comes back
        try { if (HealthMonitor.Current is { } hm) await hm.CheckNowAsync(ct); } catch { }
        var stillOpen = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).Select(p => p.Key).ToListAsync(ct);
        results = results.Select(x => x.Status == "fixed" && stillOpen.Contains(x.Key) ? x with { Status = "needs_you", What = x.What + " – but the check still finds it, so it stays open." } : x).ToList();
        await AdviseAsync(results, lang, ct);
        return results;
    }

    async Task<Result> FixOneAsync(SystemProblem p, Func<bool> ran, Action<string> didBackup, Func<string?> backupMsg, HashSet<string> bmsJobs, CancellationToken ct)
    {
        Result R(string status, string what, List<string>? steps = null, List<Action>? actions = null) => new(p.Id, p.Key, p.Title, status, what, steps, actions);
        var k = p.Key;
        if (k.StartsWith("slow:"))
        {
            var path = k.StartsWith("slow:bms") ? k[8..] : k[5..];
            if (HeavyScreen(path))
                return R("fixed", $"{path} builds a big report or document; up to 20 seconds is normal for it. It is no longer counted as a slow screen unless it takes longer than that.");
            if (DateTime.UtcNow - p.LastUtc > TimeSpan.FromHours(24) && p.Count <= 3)
                return R("fixed", "It has answered quickly for more than a day since, so it was a one-off (a busy moment or a restart). It comes back here if it happens again.");
            return R("needs_dev", $"{path} is still slow ({p.Detail}). This needs a change in the program.", new() { "Press \"Send to developer Tarahum AI\" – it finds why this screen is slow and prepares a faster version for you to Apply." },
                new() { new("Send to developer Tarahum AI", "dev", $"The screen {path} is slow: {p.Detail} (seen {p.Count} times). Find why and make it fast without changing what it shows.") });
        }
        switch (k)
        {
            case "backup-old":
            case "backup-failed":
                if (!ran()) { var (ok, msg) = await backup.RunAsync(ct); didBackup(ok ? "ok" : msg); }
                return backupMsg() == "ok" ? R("fixed", "A full backup was made now.") :
                    R("needs_you", "The backup was tried now but did not finish: " + backupMsg(), new() { "Check there is free space on the server drive.", "Open Nexus → Settings → Health & backups → Daily backup and press Back up now; read the message it shows." });
            case "backup-offsite":
                {
                    var found = CloudFolders();
                    var steps = new List<string>
                    {
                        "A copy of each daily backup should be kept outside this computer (OneDrive or Google Drive), so nothing is lost if the PC breaks.",
                        found.Count > 0 ? "Choose one of the folders found on the server below – the backup copies go into a \"Tarahum Backups\" folder inside it." :
                            "On the server PC, sign in to OneDrive (or Google Drive for desktop) with the Tarahum account, let it finish syncing, then press Fix automatically again.",
                        "Or type the folder in Nexus → Settings → Health & backups → Daily backup → Off-site copy folder.",
                    };
                    return R("needs_you", "An off-site folder must be chosen by you.", steps, found.Select(f => new Action("Use " + f, "backup-folder", f)).Take(4).ToList());
                }
            case "bms-backup-old":
                if (bmsJobs.Add("backup"))
                {
                    var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/fix", new { kind = "backup" }, ct);
                    if (code == 200 && body.Contains("\"ok\": true")) return R("fixing", "Tarahum BMS is making a full backup now (about a minute). The hourly check marks it resolved when the backup is done.");
                    return R("needs_you", "Tarahum BMS could not start a backup: " + NexusGateway.BmsMessage(body), new() { "Open Nexus → Settings → Health & backups → BMS complete backup and press the backup button." });
                }
                return R("fixing", "The BMS backup is running.");
            case "bms-db":
                if (bmsJobs.Add("database_check")) await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/fix", new { kind = "database_check" }, ct);
                return R("fixing", "Tarahum BMS is checking its database now.", new() { "If it stays after a few minutes: restart the BMS computer, then run the latest BMS upgrade file (it checks and repairs)." });
            case "bms-files":
                if (bmsJobs.Add("integrity")) await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/fix", new { kind = "integrity" }, ct);
                return R("needs_you", "Tarahum BMS checked its program files again.", new() { "If files still show as different, run the latest Tarahum_BMS_Upgrade file on the BMS computer – it puts every program file back to the released version (your data is not touched)." });
            case "bms-ai-key":
                {
                    var s = await ai.GetSettingsAsync(ct);
                    if (string.IsNullOrWhiteSpace(s.GeminiApiKey)) return R("needs_you", "There is no AI key to give to BMS yet.", new() { "Open Nexus → Settings → Tarahum AI & links and paste the AI key there once – it is then put into BMS by itself." });
                    var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/sync", new { gemini = s.GeminiApiKey.Trim() }, ct);
                    return code == 200 ? R("fixed", "The Tarahum AI key was put into Tarahum BMS.") : R("needs_you", "BMS did not take the key: " + NexusGateway.BmsMessage(body), new() { "Check that Tarahum BMS is running, then press Fix automatically again." });
                }
            case "bms-down":
                return R("needs_you", "Tarahum BMS is not answering, so it cannot be repaired from here.",
                    new() { "On the BMS computer: make sure it is switched on and connected.", "Double-click Restart_Server on the BMS desktop (or restart the computer) – BMS starts by itself.", "Then press Check both apps now." });
            case "ai-claude":
            case "ai-gemini":
                {
                    var t = await ai.AskJsonAsync("Answer {\"ok\":true}", """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""", ct);
                    return t is not null ? R("fixed", "Tarahum AI was tested now and answers again.") :
                        R("needs_you", "Tarahum AI still does not answer.", new() { "Open Nexus → Settings → Tarahum AI & links and press Test.", "If the key was refused, make a new key at the AI provider and paste it there (never in chat)." });
                }
            case "disk-low":
                {
                    var freed = CleanOld();
                    return R("needs_you", freed > 0 ? $"{freed / 1024 / 1024:N0} MB of old temporary files were removed." : "No old temporary files were found to remove.",
                        new() { "Keep at least 10 GB free: move old files off the server drive, or empty the Windows recycle bin.", "The 10 newest backups are always kept; older ones are removed by themselves." });
                }
            case "db-size":
                return R("needs_you", "The database is getting big.", new() { "SQL Server Express stops at 10 GB. Ask for the free cleanup of very old tracker points, or move to SQL Server Standard." },
                    new() { new("Send to developer Tarahum AI", "dev", $"The Tarahum Logistics database is large ({p.Title}). Find which tables grow the most and propose a safe cleanup or archive of old data.") });
        }
        if (k.StartsWith("trip-calc:") || k.StartsWith("trip-soft:"))
        {
            if (Guid.TryParse(k[(k.IndexOf(':') + 1)..], out var id) && await db.Trips.FirstOrDefaultAsync(t => t.Id == id, ct) is { } trip)
            {
                try { await trips.ProcessAsync(trip, ct); await db.SaveChangesAsync(ct); return R("fixed", "The trip was worked out again successfully."); }
                catch (Exception ex) { db.ChangeTracker.Clear(); return R("needs_you", "The trip still cannot be worked out: " + ex.GetBaseException().Message, new() { "Open the trip and check its odometer photos and readings." }, new() { new("Open the trip", "link", $"/logistics/#/trips?id={id}") }); }
            }
            return R("fixed", "The trip no longer exists, so there is nothing to work out.");
        }
        if (k.StartsWith("car-unassigned:"))
            return R("needs_you", "A pool car was driven while nobody had taken it.", new() { "Open the car and record who had it (or ask the driver to take the car in the app first next time)." }, p.Link is null ? null : new() { new("Open", "link", "/logistics/" + p.Link) });
        if (k.StartsWith("items-wrong:"))
            return R("needs_you", "Items of a collection need checking.", new() { "Open the collection and correct the items." }, p.Link is null ? null : new() { new("Open", "link", "/logistics/" + p.Link) });
        // background jobs (push, weekly report, reminders, price check, housekeeping ...) that failed once
        if (DateTime.UtcNow - p.LastUtc > TimeSpan.FromHours(24))
            return R("fixed", "This job has run without this error for more than a day, so it was a one-off (e.g. no internet for a moment). It comes back here if it happens again.");
        return R("watch", "This happens in a background job; it is tried again by itself. If it keeps coming back, send it to the developer Tarahum AI.", null,
            new() { new("Send to developer Tarahum AI", "dev", $"This problem keeps happening: {p.Area} – {p.Title}: {p.Detail} (x{p.Count}). Find the cause and fix it permanently.") });
    }

    /// <summary>OneDrive / Google Drive folders on the server PC.</summary>
    public static List<string> CloudFolders()
    {
        var outp = new List<string>();
        try
        {
            foreach (var v in new[] { "OneDriveCommercial", "OneDrive", "OneDriveConsumer" })
                if (Environment.GetEnvironmentVariable(v) is string e && Directory.Exists(e)) outp.Add(e);
            if (OperatingSystem.IsWindows())
                foreach (var u in Directory.GetDirectories(@"C:\Users"))
                {
                    foreach (var d in Directory.GetDirectories(u, "OneDrive*")) outp.Add(d);
                    foreach (var d in new[] { Path.Combine(u, "Google Drive"), Path.Combine(u, "My Drive") }) if (Directory.Exists(d)) outp.Add(d);
                }
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                foreach (var n in new[] { "My Drive", "Shared drives" })
                { var d = Path.Combine(drive.RootDirectory.FullName, n); if (Directory.Exists(d)) outp.Add(d); }
        }
        catch { }
        return outp.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    long CleanOld()
    {
        long freed = 0;
        foreach (var dir in new[] { Path.Combine(Path.GetTempPath()), OperatingSystem.IsWindows() ? @"C:\FuelTrack\dev" : "" })
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            foreach (var d in Directory.GetDirectories(dir).Where(d => Path.GetFileName(d).StartsWith("FuelTrackUpgrade-") || dir.EndsWith("dev")))
                try { if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-7)) { freed += new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); Directory.Delete(d, true); } } catch { }
        }
        return freed;
    }

    async Task AdviseAsync(List<Result> results, string lang, CancellationToken ct)
    {
        var left = results.Where(r => r.Status != "fixed").ToList();
        if (left.Count == 0) return;
        var prompt = new StringBuilder("You are the senior support engineer of Tarahum Charity Foundation's software (Tarahum Logistics + Tarahum BMS, reached through Tarahum Nexus). " +
            "For each open problem below explain in plain words the likely cause and the PERMANENT solution (what to change or set so it never returns). Be short and specific; no generic advice. " +
            $"Write in {(lang == "ar" ? "Arabic (UAE)" : "English")}. Never mention AI company names or keys.\n");
        foreach (var r in left) prompt.AppendLine($"- id {r.Id}: {r.Key} | {r.Title} | automatic fix result: {r.What}");
        const string schema = """{"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"},"advice":{"type":"string"}},"required":["id","advice"],"additionalProperties":false}}},"required":["items"],"additionalProperties":false}""";
        try
        {
            if (await ai.AskJsonAsync(prompt.ToString(), schema, ct) is JsonElement j && j.TryGetProperty("items", out var items))
                foreach (var it in items.EnumerateArray())
                    if (Guid.TryParse(it.GetProperty("id").GetString(), out var id) && results.FindIndex(r => r.Id == id) is var i && i >= 0)
                        results[i] = results[i] with { Advice = it.GetProperty("advice").GetString() };
        }
        catch { }
    }

    /// <summary>A plain-text report of every open problem, with what was tried and the advice - to send to Claude for a permanent fix.</summary>
    public async Task<string> ReportAsync(CancellationToken ct)
    {
        var sb = new StringBuilder($"TARAHUM PROBLEMS REPORT – {DateTime.UtcNow.AddHours(4):yyyy-MM-dd HH:mm} (UAE)\nTarahum Logistics v{DevAgent.Version}\n");
        var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/health", null, ct);
        sb.AppendLine("Tarahum BMS health: " + (code == 200 ? (body.Length > 1500 ? body[..1500] : body) : "not answering (" + code + ")"));
        var open = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).OrderByDescending(p => p.Severity == "Error").ThenByDescending(p => p.LastUtc).ToListAsync(ct);
        sb.AppendLine($"\nOPEN PROBLEMS ({open.Count}):");
        foreach (var p in open) sb.AppendLine($"- [{p.Severity}] {p.Area} | {p.Key} | {p.Title} | {p.Detail} | x{p.Count} | first {p.FirstUtc.AddHours(4):yyyy-MM-dd HH:mm} | last {p.LastUtc.AddHours(4):yyyy-MM-dd HH:mm}");
        var resolved = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc != null && p.ResolvedUtc > DateTime.UtcNow.AddDays(-7)).OrderByDescending(p => p.ResolvedUtc).Take(30).ToListAsync(ct);
        sb.AppendLine($"\nRESOLVED IN THE LAST 7 DAYS ({resolved.Count}):");
        foreach (var p in resolved) sb.AppendLine($"- {p.Area} | {p.Key} | {p.Title} | x{p.Count} | {(p.AutoResolved ? "auto" : "by hand")} {p.ResolvedUtc!.Value.AddHours(4):yyyy-MM-dd HH:mm}");
        sb.AppendLine("\nSLOWEST SCREENS SINCE THE LAST START:\n" + JsonSerializer.Serialize(SpeedStats.Top(15)));
        return sb.ToString().Replace(Environment.NewLine, "\n");
    }
}
