// v0.16 (agreed with Faraz Moula, 25 Dec 2026): Tarahum AI chat for every staff member, in the app and the portal. It
// answers like a normal AI, knows how the software works, answers about Tarahum only from the admin's About Tarahum page,
// and knows the person's own figures (supervisors: their drivers and helpers; admins and managers: everyone). It explains
// and opens screens; it does not act by itself. (c) 2026 Faraz Moula. All rights reserved.
using System.Text;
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
[Route("api/assistant")]
public partial class AssistantController(AppDbContext db, AiService ai, FuelStatementService statements, IServiceProvider sp, AssistantReports reports, AccessService access, AuditService audit) : ControllerBase
{
    /// <summary>Screens Tarahum AI can point to. The app and the portal open them.</summary>
    public static readonly string[] Screens =
    {
        "home: start page", "trips: my trips", "fuel-bills: fuel bills", "topups: fuel card top-up requests", "allowance: vehicle allowance",
        "statement: my fuel statement (what I owe or have unused)", "my-performance: my performance and tips", "leaderboard: top drivers, helpers and supervisors of the month",
        "fleet: fleet today (supervisors)", "fleet-donors: donors and planning (supervisors)", "fleet-drivers: drivers and helpers performance (supervisors)",
        "warehouse: warehouse receiving and stock", "car: my car / Tarahum car custody", "help: help and FAQs", "settings: settings",
        "problems: problems page (admins)", "notifications: notifications",
    };

    public record Turn(string Role, string Text);
    public record AskFile(string Name, string Mime, string Data);
    public record Ask(string Question, List<Turn>? History, string? Lang, string? Page = null, string? Record = null, List<AskFile>? Files = null);

    [HttpPost("chat")]
    public async Task<IActionResult> Chat(Ask r, CancellationToken ct)
    {
        // v0.17.32: up to 3 photos or PDFs (documents, donor lists); a pasted list may be long
        var files = new List<(byte[] Data, string Mime)>();
        foreach (var f in (r.Files ?? new()).Take(3))
        {
            try { var b = Convert.FromBase64String(f.Data); if (b.Length <= 12_000_000 && (f.Mime.StartsWith("image/") || f.Mime == "application/pdf")) files.Add((b, f.Mime)); } catch { }
        }
        var question = string.IsNullOrWhiteSpace(r.Question) && files.Count > 0 ? "Read the attached file and tell me what it is." : r.Question ?? "";
        if (string.IsNullOrWhiteSpace(question) || question.Length > 8000) return BadRequest(new { message = "Type a question (up to 8000 characters)." });
        var ar = r.Lang == "ar";
        var context = await ContextAsync(ar, ct);
        var work = new WorkService(db);
        if (await work.AiFactsAsync(User.UserId(), ct) is string wf) context += "\n" + wf;   // fresh, not cached
        var history = (r.History ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Text)).Select(x => new AiService.ChatTurn(x.Role, x.Text)).ToList();
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        // v0.19.0 (asked by Faraz Moula): for the super user Tarahum AI is a full assistant - developer helper, problem checker and
        // adviser for both apps. It changes nothing by itself: it may suggest one of a few safe actions, done only after he presses OK.
        var superUser = NexusAccess.IsSystemAdmin(me) || me.IsSuperUser || me.Role == UserRole.Developer;
        if (superUser) context += "\n" + await DevContextAsync(ct);
        var anyone = CanNotifyAnyone(me);
        var office = me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
        var a = await ai.ChatAsync(context, history, question.Trim(), ar, Screens.Concat(BmsScreens).ToArray(), ct, await PageContextAsync(r.Page, r.Record, ct), AssistantReports.Kinds, anyone, files.ToArray(), office);
        if (a is null) return Ok(new { answer = ar ? "تراحم AI غير متاح الآن. حاول بعد قليل." : "Tarahum AI is not available right now. Please try again in a moment.", followUps = Array.Empty<string>(), screens = Array.Empty<string>() });
        // v0.17.16: the report is made from the real data (only what this person may see); the notification is a draft until Send
        AssistantReports.Table? table = null;
        if (a.Report is { } rq)
            try { table = await reports.RunAsync(User, new AssistantReports.Request(rq.Kind, rq.From, rq.To, rq.SortBy, rq.Desc, rq.Filter, rq.Top, rq.Title), ct); } catch { }
        object? draft = null;
        if (a.Notify is { } nq)
        {
            var to = await RecipientsAsync(me, nq.To, ct);
            draft = new { title = nq.Title, text = nq.Text, to = to.Select(x => new { id = x.Id, name = x.Name }), asked = nq.To };
        }
        // v0.17.32: the day's work is saved at once; reminders and notes too; a donor list and a document wait for one tap
        object? workSaved = null, reminder = null, donors = null, file = null;
        if (a.Work is { } w)
        {
            var d = DateOnly.TryParse(w.Date, out var wd) && wd <= WorkService.Today() && wd >= WorkService.Today().AddDays(-7) ? wd : WorkService.Today();
            var n = await work.SaveAsync(me.Id, d, w.Values, w.Note, "ai", me.Id, ct);
            if (n > 0) workSaved = new { date = d.ToString("yyyy-MM-dd"), kpis = (await work.DayAsync(me.Id, d, ct)).Where(k => w.Values.ContainsKey(k.Key) || k.Key == "calls" && (w.Values.ContainsKey("calls_accepted") || w.Values.ContainsKey("calls_rejected"))) };
        }
        if (a.Reminder is { } rm)
        {
            DateTime? at = DateTime.TryParse(rm.At, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local) ? DateTime.SpecifyKind(local.AddHours(-4), DateTimeKind.Utc) : null;
            if (at < DateTime.UtcNow) at = DateTime.UtcNow.AddMinutes(1);
            string? onId = null, onName = rm.OnName;
            if (rm.OnKind == "vehicle" && !string.IsNullOrWhiteSpace(rm.OnName))
            {
                var digits = new string(rm.OnName.Where(char.IsDigit).ToArray());
                var v = digits.Length >= 3 ? (await db.FleetVehicles.AsNoTracking().Select(x => new { x.Id, x.PlateNo }).ToListAsync(ct)).FirstOrDefault(x => new string(x.PlateNo.Where(char.IsDigit).ToArray()) == digits) : null;
                if (v is not null) { onId = v.Id.ToString(); onName = v.PlateNo; }
            }
            if (rm.OnKind == "donor" && !string.IsNullOrWhiteSpace(rm.OnName))
            {
                var nm = rm.OnName.Trim();
                var j = await db.FleetJobs.AsNoTracking().Where(x => x.DonorName.Contains(nm) && x.Date >= WorkService.Today().AddDays(-30)).OrderByDescending(x => x.Date).FirstOrDefaultAsync(ct);
                if (j is not null) { onId = j.Id.ToString(); onName = j.DonorName; }
            }
            var note = new WorkNote { EmployeeId = me.Id, Text = rm.Text.Trim(), RemindUtc = at, OnKind = rm.OnKind is "donor" or "vehicle" ? rm.OnKind : null, OnId = onId, OnName = onName };
            db.WorkNotes.Add(note);
            await db.SaveChangesAsync(ct);
            reminder = new { note.Id, note.Text, remindUtc = note.RemindUtc, note.OnKind, note.OnName };
        }
        if (a.Donors is { } dn && office)
        {
            Guid? driverId = null; string? driverName = null;
            if (!string.IsNullOrWhiteSpace(dn.Driver))
            {
                var words = dn.Driver.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var drv = (await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Driver).Select(e => new { e.Id, e.FullName }).ToListAsync(ct))
                    .FirstOrDefault(e => words.All(x => e.FullName.ToLowerInvariant().Contains(x)));
                driverId = drv?.Id; driverName = drv?.FullName;
            }
            var date = DateOnly.TryParse(dn.Date, out var dd) ? dd : WorkService.Today().AddDays(1);
            donors = new { date = date.ToString("yyyy-MM-dd"), driverId, driverName, asked = dn.Driver, list = dn.List };
        }
        if (a.File is { } fl)
        {
            Guid? vid = null; string? plate = null;
            var digits = new string((fl.Plate ?? "").Where(char.IsDigit).ToArray());
            if (digits.Length >= 3)
            {
                var v = (await db.FleetVehicles.AsNoTracking().Select(x => new { x.Id, x.PlateNo }).ToListAsync(ct)).FirstOrDefault(x => new string(x.PlateNo.Where(char.IsDigit).ToArray()) == digits);
                vid = v?.Id; plate = v?.PlateNo;
            }
            file = new { kind = fl.Kind, plateRead = fl.Plate, vehicleId = vid, plate, summary = fl.Summary, canFile = office };
        }
        var answer = a.Answer ?? "";
        var actions = new List<object>();
        if (superUser)
        {
            var openIds = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).Select(p => new { p.Id, p.Title }).ToListAsync(ct);
            foreach (System.Text.RegularExpressions.Match x in System.Text.RegularExpressions.Regex.Matches(answer, @"\[ACTION:(check_now|resolve_all|resolve):?([0-9a-fA-F]{0,32})\]"))
            {
                var kind = x.Groups[1].Value; var code = x.Groups[2].Value.ToLowerInvariant();
                string? id = null, title = null;
                if (kind == "resolve")
                {
                    var hit = code.Length >= 6 ? openIds.FirstOrDefault(p => p.Id.ToString("N").StartsWith(code)) : null;
                    if (hit is null) continue;
                    id = hit.Id.ToString(); title = hit.Title;
                }
                if (!actions.Any(y => y.ToString() == new { kind, id, title }.ToString())) actions.Add(new { kind, id, title });
            }
        }
        answer = System.Text.RegularExpressions.Regex.Replace(answer, @"\s*\[ACTION:[^\]]*\]", "").Trim();
        return Ok(new { answer, followUps = a.FollowUps, screens = a.Screens, table, notify = draft, work = workSaved, reminder, donors, file, actions });
    }

    // ------------------------------------------------------------------ v0.17.16 (agreed 27 Dec 2026): notifications, voice, page awareness
    static bool CanNotifyAnyone(Employee me) => me.FleetRole == FleetRole.Supervisor || me.IsSuperUser
        || me.Role is UserRole.Admin or UserRole.Developer or UserRole.Manager or UserRole.ProcurementManager or UserRole.Finance;

    async Task<List<(Guid Id, string Name)>> RecipientsAsync(Employee me, List<string> asked, CancellationToken ct)
    {
        var all = await db.Employees.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.FullName, e.FleetRole, e.ManagerId }).ToListAsync(ct);
        var outp = new List<(Guid, string)>();
        void Add(Guid id, string n) { if (id != me.Id && !outp.Any(x => x.Item1 == id)) outp.Add((id, n)); }
        var anyone = CanNotifyAnyone(me);
        foreach (var raw in asked)
        {
            var w = raw.Trim().ToLowerInvariant();
            if (w.Contains("manager") || w.Contains("مدير")) { if (me.ManagerId is Guid m && all.FirstOrDefault(x => x.Id == m) is { } mm) Add(mm.Id, mm.FullName); continue; }
            if (!anyone) continue;
            if (w.Contains("all driver") || w == "drivers") { foreach (var x in all.Where(x => x.FleetRole == FleetRole.Driver)) Add(x.Id, x.FullName); continue; }
            if (w.Contains("all helper") || w == "helpers") { foreach (var x in all.Where(x => x.FleetRole == FleetRole.Helper)) Add(x.Id, x.FullName); continue; }
            if (w.Contains("all supervisor") || w == "supervisors") { foreach (var x in all.Where(x => x.FleetRole == FleetRole.Supervisor)) Add(x.Id, x.FullName); continue; }
            if (w.Contains("all staff") || w.Contains("everyone") || w.Contains("الجميع")) { foreach (var x in all) Add(x.Id, x.FullName); continue; }
            if (w.Contains("my team") || w.Contains("فريقي")) { foreach (var x in all.Where(x => x.ManagerId == me.Id)) Add(x.Id, x.FullName); continue; }
            // a name: every word typed must be in the person's name (best: exact, then all words, then first word)
            var parts = w.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hit = all.Where(x => x.FullName.ToLowerInvariant() == w).ToList();
            if (hit.Count == 0) hit = all.Where(x => parts.All(p => x.FullName.ToLowerInvariant().Contains(p))).ToList();
            if (hit.Count == 0 && parts.Length > 0) hit = all.Where(x => x.FullName.ToLowerInvariant().Split(' ').Contains(parts[0])).ToList();
            foreach (var x in hit.Take(3)) Add(x.Id, x.FullName);
        }
        return outp;
    }

    public record SendNote(List<Guid> To, string Title, string Text);

    /// <summary>Sends the notification Tarahum AI drafted - only after the person pressed Send, only to people they may notify.</summary>
    [HttpPost("notify")]
    public async Task<IActionResult> Notify(SendNote r, CancellationToken ct)
    {
        if (r.To is not { Count: > 0 } || string.IsNullOrWhiteSpace(r.Text)) return BadRequest(new { message = "Choose who gets it and write the message." });
        if (r.To.Count > 300 || r.Text.Length > 1500) return BadRequest(new { message = "Too many people or too long." });
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var ok = CanNotifyAnyone(me) ? r.To : r.To.Where(id => id == me.ManagerId).ToList();
        if (ok.Count == 0) return BadRequest(new { message = "You can send messages only to your own manager." });
        foreach (var id in ok.Distinct()) audit.Notify(id, null, (r.Title ?? "Message").Trim(), $"{r.Text.Trim()}\n— {me.FullName} (sent with Tarahum AI)");
        audit.Log(me.Id, "AiNotificationSent", "Employee", me.Id, $"{ok.Count} people: {r.Title}");
        await db.SaveChangesAsync(ct);
        return Ok(new { sent = ok.Count });
    }

    public record SpeakReq(string Text, string? Voice);

    /// <summary>v0.17.17: an answer read aloud in a natural voice (WAV). 204 when no natural voice is available (the device voice is used).</summary>
    [HttpPost("speak")]
    public async Task<IActionResult> Speak(SpeakReq r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Text)) return BadRequest(new { message = "Nothing to read." });
        var wav = await ai.SpeakAsync(r.Text.Trim(), r.Voice, ct);
        return wav is null ? NoContent() : File(wav, "audio/wav");
    }

    [HttpGet("voices")]
    public IActionResult Voices([FromQuery] string? lang) => Ok(AiService.Voices.Select(v => new { name = v.Name, label = lang == "ar" ? v.Ar : v.En }));

    /// <summary>A spoken question → its words (any language), to send to the chat.</summary>
    [HttpPost("voice")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> Voice(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { message = "No recording." });
        using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct);
        var mime = (file.ContentType ?? "").Split(';')[0].Trim();
        if (string.IsNullOrEmpty(mime) || mime == "application/octet-stream") mime = file.FileName.EndsWith(".m4a") || file.FileName.EndsWith(".mp4") ? "audio/mp4" : file.FileName.EndsWith(".wav") ? "audio/wav" : "audio/webm";
        var t = await ai.ChatVoiceAsync(ms.ToArray(), mime, ct);
        if (t is null) return BadRequest(new { message = "Tarahum AI could not hear any words. Try again a little closer to the microphone." });
        return Ok(new { text = t.Value.Text, lang = t.Value.Lang });
    }

    /// <summary>What is on the person's screen: the page and tab, and the record open there (only if they may see it).</summary>
    async Task<string?> PageContextAsync(string? page, string? record, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(page)) return null;
        if (page.Trim().StartsWith("bms", StringComparison.OrdinalIgnoreCase) || page.Trim().StartsWith("nexus", StringComparison.OrdinalIgnoreCase)) return await HostPageAsync(page.Trim(), record, ct);   // v0.20.0
        var sb = new StringBuilder($"The person is on the portal/app page \"{page.Trim()}\". ");
        try
        {
            var parts = (record ?? "").Split(':', 2);
            if (parts.Length == 2 && Guid.TryParse(parts[1], out var id))
            {
                var vis = access.VisibleEmployeeIds(User);
                switch (parts[0])
                {
                    case "topup":
                        if (await db.TopUpRequests.AsNoTracking().Include(t => t.Employee).FirstOrDefaultAsync(t => t.Id == id && vis.Contains(t.EmployeeId), ct) is { } t)
                            sb.Append($"Open record: top-up request by {t.Employee?.FullName}, {t.RequestedAmountAed:0} AED requested on {t.CreatedUtc.AddHours(4):d MMM}, status {t.Status}. " +
                                $"Amount to load by the rules {TopUpService.LoadAed(t):0} AED" + (t.SettleMethod == "ReduceTopUp" && t.OwedAed is decimal o ? $" (requested − {o:0.##} AED Tarahum fuel used for personal km)" : "") +
                                $". Since the last top-up: fuel bills {t.ReceiptsTotalAed:0.##} AED / {t.ReceiptsLitres:0.#} L, {t.TripsCount} trips {t.TripsKm:0} km, expected {t.ExpectedCostAed:0.##} AED, " +
                                $"variance {t.VariancePct?.ToString("0") ?? "–"}%, estimated card balance {t.EstimatedCardBalanceAed:0.##} AED, {t.OpenFlagsCount} open findings. " +
                                (t.AiRecommendation is null ? "" : $"Tarahum AI review: {t.AiRecommendation} ({t.AiConfidence}): {(t.AiReasons ?? "").Replace('\n', ' ')}. ") +
                                (string.IsNullOrWhiteSpace(t.Justification) ? "" : $"Employee's explanation: {t.Justification}. ") +
                                "Approvers can approve less than the rule amount; only an admin or super user can approve more, with a reason.");
                        break;
                    case "trip":
                        if (await db.Trips.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && vis.Contains(t.EmployeeId), ct) is { } tr)
                            sb.Append($"Open record: trip on {tr.StartUtc.AddHours(4):d MMM HH:mm} from {tr.StartPlace} to {tr.EndPlace}, {tr.FinalDistanceKm?.ToString("0.#") ?? "no"} km " +
                                $"({tr.DistanceSource}), {(tr.IsPersonal ? "personal" : "work")}, estimated {tr.EstimatedCostAed?.ToString("0.##") ?? "–"} AED, status {tr.Status}. Odometer {tr.StartOdometerKm} → {tr.EndOdometerKm}, GPS {tr.GpsDistanceKm?.ToString("0.#")} km.");
                        break;
                    case "vehicle":
                        if (await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct) is { } fv)
                            sb.Append($"Open record: fleet vehicle {fv.PlateNo} {fv.Make} {fv.Model} {fv.Year}, odometer {fv.LastOdometerKm:N0} km, registration until {fv.RegistrationExpiry}, insurance until {fv.InsuranceExpiry}, next oil {fv.OilNextKm:N0} km, next service {fv.NextServiceDate} {fv.NextServiceKm:N0} km.");
                        else if (await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct) is { } cv)
                            sb.Append($"Open record: Tarahum car {cv.PlateNumber} {cv.Make} {cv.Model}, odometer {cv.LastOdometerKm:N0} km, registration until {cv.RegistrationExpiry}, insurance until {cv.InsuranceExpiry}, next oil {cv.OilNextKm:N0} km.");
                        break;
                }
            }
        }
        catch { }
        return sb.ToString();
    }

    // v0.17.2: the person's facts take several seconds to work out (performance this and last month, team figures), so they are
    // kept for 10 minutes per person and language, and worked out already when the chat opens (starters) - questions then
    // only wait for the AI itself
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Utc, Task<string> Text)> contexts = new();
    /// <summary>v0.19.0: what the super user's Tarahum AI knows about the health of both apps (fresh for every question).</summary>
    async Task<string> DevContextAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SUPER USER MODE. You are talking to the super user and developer of the Tarahum software (Tarahum Nexus, Tarahum Logistics, Tarahum BMS).");
        sb.AppendLine("Be a full assistant for him: answer any question he asks (general knowledge, writing, code, planning, anything), and be his developer helper: check the problems below, explain the likely cause in plain words, and give exact steps to fix them (which screen, which button, which upgrade).");
        sb.AppendLine("You cannot change anything yourself. When one of these actions would help, put it at the very end of your answer on its own line, exactly like this, and he decides: [ACTION:check_now] (run the health check of both apps now), [ACTION:resolve:<problem code>] (mark one problem resolved; the code is the first column), [ACTION:resolve_all] (mark all open problems resolved). Suggest an action only when it really helps. Never say an action was done.");
        sb.AppendLine("For any change to the code, a bug to fix or a feature to build in either app, tell him to switch on 🛠 Developer mode (the 🛠 button at the top of this chat) and ask there: the developer Tarahum AI then reads and changes the code of both apps, test-builds it, and installs it only after he presses Apply.");
        sb.AppendLine($"Tarahum Logistics version: {typeof(AssistantController).Assembly.GetName().Version}.");
        var open = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).OrderByDescending(p => p.Severity == "Error").ThenByDescending(p => p.LastUtc).Take(25).ToListAsync(ct);
        sb.AppendLine(open.Count == 0 ? "Open problems: none." : "Open problems (code | severity | area | title | detail | times | last seen, Dubai time):");
        foreach (var p in open)
            sb.AppendLine($"{p.Id.ToString("N")[..8]} | {p.Severity} | {p.Area} | {p.Title} | {(p.Detail ?? "").Replace("\n", " / ")[..Math.Min((p.Detail ?? "").Length, 300)]} | {p.Count} | {p.LastUtc.AddHours(4):dd MMM HH:mm}");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(5));
            var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/health", null, cts.Token);
            sb.AppendLine(code == 200 ? "Tarahum BMS health now (JSON): " + (body.Length > 2500 ? body[..2500] : body) : $"Tarahum BMS did not answer the health check ({(code == 0 ? body : code.ToString())}).");
        }
        catch { sb.AppendLine("Tarahum BMS did not answer the health check in time."); }
        return sb.ToString();
    }

    async Task<string> ContextAsync(bool ar, CancellationToken ct)
    {
        var k = $"{User.UserId()}|{(ar ? "ar" : "en")}";
        if (contexts.TryGetValue(k, out var c) && DateTime.UtcNow - c.Utc < TimeSpan.FromMinutes(10))
        {
            try { return await c.Text; } catch { contexts.TryRemove(k, out _); }
        }
        var t = BuildContextAsync(ar, ct);
        contexts[k] = (DateTime.UtcNow, t);
        foreach (var old in contexts.Where(x => DateTime.UtcNow - x.Value.Utc > TimeSpan.FromMinutes(30)).Select(x => x.Key).ToList()) contexts.TryRemove(old, out _);
        try { return await t; } catch { contexts.TryRemove(k, out _); throw; }
    }

    async Task<string> BuildContextAsync(bool ar, CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var perf = ActivatorUtilities.CreateInstance<PerformanceController>(sp);
        perf.ControllerContext = ControllerContext;
        var sb = new StringBuilder();
        sb.AppendLine($"TODAY: {DateTime.UtcNow.AddHours(4):dddd d MMMM yyyy, HH:mm} (Dubai time).");
        sb.AppendLine($"STAFF MEMBER: {me.FullName}, employee no {me.EmployeeNo}, role {User.Role()}{(me.FleetRole != FleetRole.None ? ", fleet role " + me.FleetRole : "")}{(string.IsNullOrWhiteSpace(me.Department) ? "" : ", department " + me.Department)}.");
        // About Tarahum (admin's text)
        var about = await db.AppSettings.AsNoTracking().Where(x => x.Key == PerformanceController.AboutEnKey || x.Key == PerformanceController.AboutArKey).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        var aboutText = (ar ? about.GetValueOrDefault(PerformanceController.AboutArKey) : null) ?? about.GetValueOrDefault(PerformanceController.AboutEnKey) ?? about.GetValueOrDefault(PerformanceController.AboutArKey);
        sb.AppendLine("ABOUT TARAHUM (written by the admin; the only source for facts about the foundation):");
        sb.AppendLine(string.IsNullOrWhiteSpace(aboutText) ? "(not written yet)" : aboutText);
        sb.AppendLine("GUIDE (how the software works):");
        sb.AppendLine(HelpGuide.Text);
        // the person's own figures
        try
        {
            var mine = await perf.MineAsync(me, null, null, ct);
            sb.AppendLine($"MY PERFORMANCE THIS MONTH ({mine.Role}): {Line(mine)}");
            var last = DateTime.UtcNow.AddHours(4).AddMonths(-1);
            var prev = await perf.MineAsync(me, new DateOnly(last.Year, last.Month, 1).ToString("yyyy-MM-dd"), new DateOnly(last.Year, last.Month, 1).AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd"), ct);
            sb.AppendLine($"MY PERFORMANCE LAST MONTH: {Line(prev)}");
        }
        catch (Exception) { sb.AppendLine("MY PERFORMANCE: not available right now."); }
        try
        {
            var st = await statements.ForEmployeeAsync(me.Id, ct);
            var res = st.Result;
            if (res.Started)
                sb.AppendLine($"MY FUEL STATEMENT: car {st.Plate}; driven {res.DrivenKm:0} km (work {res.WorkKm:0}, personal {res.PersonalKm:0}); owes Tarahum {res.OwedLitres:0.#} L ({res.OwedAed:0.00} AED); unused own fuel {res.CreditLitres:0.#} L; status {res.Status}.");
        }
        catch (Exception) { }
        // supervisors: their drivers and helpers; admins and managers: everyone
        var office = me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
        if (office)
        {
            try
            {
                var ins = ActivatorUtilities.CreateInstance<FleetInsightsController>(sp);
                var (f, t) = FleetInsightsController.Period(null, null);
                var drivers = await ins.AllAsync(f, t, ct);
                var helpers = await ins.HelpersAsync(f, t, ct);
                sb.AppendLine("TEAM THIS MONTH (the asker may see these):");
                foreach (var d in drivers.Where(d => d.Days > 0).OrderByDescending(d => d.Score))
                    sb.AppendLine($"- Driver {d.Name}: score {d.Score}, days {d.Days}, on time {d.OnTime}/{d.Timed}, collected {d.Collected}/{d.Assigned}, km {d.Km:0}, speeding {d.OverLimitMin:0.#} min, top {d.TopKmh:0} km/h, fines {d.Fines}");
                foreach (var h in helpers.Where(h => h.Days > 0).OrderByDescending(h => h.Score))
                    sb.AppendLine($"- Helper {h.Name}: score {h.Score}, days {h.Days}/{h.WorkingDays}, loading {(h.SpeedPct is null ? "being estimated" : $"{h.ActualMin:0} min for {h.ExpectedMin:0} expected")}, {h.Kg:0} kg, taken apart {h.TakenApart}");
                var rulesH = await new SettingsService(db).GetAsync();   // v0.17.29: the head of supervisors sees his team too
                if (User.IsAdmin() || User.Role() == UserRole.Manager || rulesH.IsHeadNow(me.Id))
                    foreach (var s in await perf.SupervisorsAsync(f, t, ct))
                        sb.AppendLine($"- Supervisor {s.Name}: score {s.Score}; " + string.Join(", ", s.Parts.Select(p => $"{p.Label} {p.Points?.ToString() ?? "-"}")));
            }
            catch (Exception) { }
            // v0.17.15 (agreed 26 Dec 2026): the supervisors' open to-do items, so "what is pending?" can be answered
            try
            {
                var open = await db.SupervisorTasks.AsNoTracking().Where(t => !t.Done).OrderBy(t => t.DueDate).Take(60).ToListAsync(ct);
                var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
                sb.AppendLine($"OPEN TO-DO ITEMS ({open.Count}; papers, licences, oil, service, inspections, checklist fixes, ENOC statement, fines check, planning):");
                foreach (var t in open)
                    sb.AppendLine($"- [{t.Kind}] {t.Title}" + (t.DueDate is DateOnly d ? (d < today ? $" — overdue since {d:d MMM}" : $" — due {d:d MMM}") : "") +
                        (t.DueKm is double km ? $" — due at {km:N0} km (now {t.NowKm:N0} km)" : "") + (t.EscalatedUtc is not null ? " — admin told" : ""));
                var missed = await db.SupervisorTasks.AsNoTracking().Where(t => t.Done && t.DoneNote != null && t.DoneNote.StartsWith("Missed") && t.DoneUtc > DateTime.UtcNow.AddDays(-14)).ToListAsync(ct);
                foreach (var t in missed) sb.AppendLine($"- MISSED: {t.Title}");
            }
            catch (Exception) { }
        }
        return sb.ToString();
    }

    /// <summary>v0.16.2: first questions to offer, made for this person (role, weakest part of the score, open items).</summary>
    [HttpGet("starters")]
    public async Task<IActionResult> Starters([FromQuery] string? lang, CancellationToken ct, [FromQuery] string? page = null)
    {
        var ar = lang == "ar";
        // v0.17.16 (agreed 27 Dec 2026): questions about the page the person is on, plus one general one
        if (PageStarters(page, ar) is { Count: > 0 } ps)
        {
            _ = ContextAsync(ar, CancellationToken.None);
            ps.Add(ar ? "كيف أدائي هذا الشهر؟" : "How am I doing this month?");
            return Ok(ps.Distinct().Take(4));
        }
        try { await ContextAsync(ar, ct); } catch { }   // v0.17.2: ready before the first question
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var perf = ActivatorUtilities.CreateInstance<PerformanceController>(sp);
        perf.ControllerContext = ControllerContext;
        var q = new List<string>();
        try
        {
            var p = await perf.MineAsync(me, null, null, ct);
            q.Add(ar ? "كيف أدائي هذا الشهر؟" : "How am I doing this month?");
            var weak = p.Parts.Where(x => x.Points is not null).OrderBy(x => x.Points).FirstOrDefault();
            if (weak is not null && weak.Points < 85)
                q.Add(weak.Key switch
                {
                    "onTime" => ar ? "لماذا تأخرت عن بعض المتبرعين وكيف أصل في الوقت؟" : "Why was I late at donors, and how do I get there on time?",
                    "driving" => ar ? "ما الذي خفّض درجة القيادة الآمنة لدي؟" : "What lowered my safe driving score?",
                    "fuel" => ar ? "كيف أوفّر الوقود في المركبة؟" : "How can I use less fuel in the van?",
                    "collected" => ar ? "لماذا لم يتم الاستلام من بعض المتبرعين؟" : "Why were some donors not collected?",
                    "loading" => ar ? "أي زيارة استغرق تحميلها أطول وقت؟" : "Which visit took the longest to load, and why?",
                    "effort" => ar ? "كيف أرفع حجم عمل التحميل لدي؟" : "How can I do more loading work?",
                    "attendance" => ar ? "كم يوماً غبت هذا الشهر؟" : "How many days did I miss this month?",
                    "rating" => ar ? "ماذا قال السائقون في تقييمي؟" : "What did the drivers say in my ratings?",
                    "planning" => ar ? "كيف أخطط لليوم بشكل أفضل؟" : "How do I plan the drivers' day better?",
                    "response" => ar ? "ما التنبيهات التي تأخرت في فتحها؟" : "Which alerts did I open late?",
                    "followup" => ar ? "ما المهام المتابعة المفتوحة لدي؟" : "What follow-up is still open for me?",
                    _ => ar ? $"كيف أحسّن {weak.Label}؟" : $"How do I improve {weak.Label.ToLowerInvariant()}?",
                });
            if (p.Role == "Supervisor") q.Add(ar ? "أي سائق يحتاج مساعدة هذا الأسبوع؟" : "Which driver needs help this week?");
            if (p.Role == "Staff")
            {
                q.Add(ar ? "كم أدين لتراحم في الوقود؟" : "Do I owe Tarahum any fuel?");
                q.Add(ar ? "كيف أطالب بوقود دفعته بنفسي؟" : "How do I claim fuel I paid myself?");
            }
            if (p.Role is "Driver" or "Helper") q.Add(ar ? "من هم الأفضل هذا الشهر؟" : "Who is in the top this month?");
        }
        catch { q.Add(ar ? "كيف أدائي هذا الشهر؟" : "How am I doing this month?"); }
        q.Add(ar ? "ما هي مؤسسة تراحم الخيرية؟" : "What is Tarahum Charity Foundation?");
        return Ok(q.Distinct().Take(4));
    }

    static List<string> PageStarters(string? page, bool ar)
    {
        if (HostStarters((page ?? "").Trim(), ar) is { } hs) return hs;   // v0.20.0: BMS and Nexus pages
        var p = (page ?? "").Trim().TrimStart('#', '/').ToLowerInvariant();
        var tab = p.Contains("t=") ? p[(p.IndexOf("t=") + 2)..].Split('&')[0] : "";
        var root = p.Split('?', '/')[0];
        (string, string)[] L(params (string En, string Ar)[] x) => x;
        var q = root switch
        {
            "topups" => L(("Should I approve this request?", "هل أوافق على هذا الطلب؟"), ("How was the amount to load worked out?", "كيف حُسب المبلغ المطلوب تعبئته؟"), ("Explain the open findings in this request", "اشرح الملاحظات المفتوحة في هذا الطلب")),
            "trips" or "trip" => L(("Why does this trip show these km?", "لماذا تظهر هذه الكيلومترات في الرحلة؟"), ("Make a report of my trips this month", "أعدّ تقريراً برحلاتي هذا الشهر"), ("Which trips have findings?", "أي الرحلات عليها ملاحظات؟")),
            "fuel-bills" => L(("Which fuel bills need a check?", "أي فواتير الوقود تحتاج مراجعة؟"), ("Total fuel bills this month by person", "مجموع فواتير الوقود هذا الشهر لكل شخص")),
            "findings" => L(("Explain the critical findings", "اشرح الملاحظات الحرجة"), ("Report of open findings by person", "تقرير الملاحظات المفتوحة لكل شخص")),
            "reports" => L(("Fuel by person this month, sorted by fuel bills", "الوقود لكل شخص هذا الشهر مرتباً حسب الفواتير"), ("Top-up requests this month", "طلبات التعبئة هذا الشهر")),
            "care" => L(("Is this vehicle worth keeping?", "هل تستحق هذه المركبة الإبقاء عليها؟"), ("What is due for this vehicle (papers, oil, service)?", "ما المستحق لهذه المركبة (الأوراق، الزيت، الصيانة)؟"), ("Fleet van costs this year, highest first", "تكاليف مركبات الأسطول هذا العام، الأعلى أولاً")),
            "performance" => L(("How can I improve my score this month?", "كيف أحسّن درجتي هذا الشهر؟"), ("Which part of my score is weakest?", "أي جزء من درجتي هو الأضعف؟")),
            "fleet" => tab switch
            {
                "todo" => L(("What is pending on the to-do list?", "ما المهام المعلقة؟"), ("Which items are overdue?", "أي المهام متأخرة؟"), ("Remind all supervisors to plan tomorrow", "ذكّر جميع المشرفين بتخطيط الغد")),
                "drivers" => L(("Fleet drivers this month, most donors collected first", "سائقو الأسطول هذا الشهر، الأكثر استلاماً أولاً"), ("Which driver needs help this week?", "أي سائق يحتاج مساعدة هذا الأسبوع؟"), ("Road fines this month", "المخالفات المرورية هذا الشهر")),
                "schedule" or "donors" => L(("Which donors are near tomorrow's plan?", "أي المتبرعين قريبون من خطة الغد؟"), ("Donor collections this week", "استلامات المتبرعين هذا الأسبوع"), ("Which donors were not available this month?", "أي المتبرعين لم يكونوا متاحين هذا الشهر؟")),
                "vehicles" => L(("Fleet van costs this year, highest AED per km first", "تكاليف مركبات الأسطول هذا العام، الأعلى لكل كم أولاً"), ("Which papers run out soon?", "أي الأوراق تنتهي قريباً؟")),
                "warehouse" => L(("What arrived in the warehouse today?", "ما الذي وصل إلى المستودع اليوم؟"), ("How do I confirm items received?", "كيف أؤكد استلام الأغراض؟")),
                _ => L(("How is the fleet doing today?", "كيف حال الأسطول اليوم؟"), ("What is pending on the to-do list?", "ما المهام المعلقة؟"), ("Fleet drivers this month, most donors collected first", "سائقو الأسطول هذا الشهر، الأكثر استلاماً أولاً")),
            },
            "employees" => L(("Whose driving licence runs out soon?", "من تنتهي رخصة قيادته قريباً؟"), ("How do I add a new employee?", "كيف أضيف موظفاً جديداً؟")),
            "allowance" => L(("How is the vehicle allowance worked out?", "كيف يُحسب بدل المركبة؟")),
            "settings" or "problems" => L(("What does this problem mean and how do I fix it?", "ماذا تعني هذه المشكلة وكيف أصلحها؟")),
            "overview" => L(("What needs my attention today?", "ما الذي يحتاج انتباهي اليوم؟"), ("Fuel by person this month, sorted by fuel bills", "الوقود لكل شخص هذا الشهر مرتباً حسب الفواتير"), ("Top-up requests waiting for approval", "طلبات التعبئة بانتظار الاعتماد")),
            "receipts" or "bills" => L(("Which fuel bills need a check?", "أي فواتير الوقود تحتاج مراجعة؟"), ("Total fuel bills this month by person", "مجموع فواتير الوقود هذا الشهر لكل شخص")),
            "cars" => L(("Which Tarahum cars have papers running out?", "أي سيارات تراحم تنتهي أوراقها قريباً؟"), ("How do I import vehicles from Excel?", "كيف أستورد المركبات من Excel؟")),
            "cards" or "prices" => L(("How are fuel prices used in the calculations?", "كيف تُستخدم أسعار الوقود في الحسابات؟")),
            "me" or "" or "home" => L(("Do I owe Tarahum any fuel?", "هل أدين لتراحم بأي وقود؟"), ("Make a report of my trips this month", "أعدّ تقريراً برحلاتي هذا الشهر")),
            _ => Array.Empty<(string, string)>(),
        };
        return q.Select(x => ar ? x.Item2 : x.Item1).ToList();
    }

    private static string Line(PerformanceController.MyPerf p) =>
        $"score {(p.Score?.ToString() ?? "none")} ({p.Rating}){(p.Rank is int rk ? $", rank {rk} of {p.Of}" : "")}. Parts: " +
        string.Join("; ", p.Parts.Select(x => $"{x.Label} {x.Points?.ToString() ?? "no data"}/100 (weight {x.Weight}%, {x.Meaning})")) +
        ". Indicators: " + string.Join("; ", p.Indicators.Select(i => $"{i.Label} {i.Value}{(i.Team is null ? "" : $" ({i.Team})")}")) +
        ". Summary: " + string.Join(" ", p.Summary) + " Tips: " + string.Join(" ", p.Tips);
}
