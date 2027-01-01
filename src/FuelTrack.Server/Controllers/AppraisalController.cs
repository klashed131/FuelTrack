// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): performance records and appraisals. A manager sees the monthly records of his
// people (both apps, every month since the first record), writes the appraisal on the standard form with Tarahum AI's help
// (scores from both apps, his 1-5 rating on 5 areas, strengths, improvements and goals) and downloads it as a Tarahum PDF
// (logo top right, watermark in the middle) to send to HR. (c) 2027 Faraz Moula. All rights reserved.
using System.Net;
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

[ApiController]
[Authorize]
[Route("api/appraisals")]
public class AppraisalController(AppDbContext db, AiService ai, AuditService audit, IWebHostEnvironment env, IServiceScopeFactory scopes) : ControllerBase
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    /// <summary>The 5 areas of the standard form.</summary>
    public static readonly (string Key, string En, string Ar, string Hint)[] Areas =
    {
        ("quality", "Quality of work", "جودة العمل", "accuracy, care, following the procedures"),
        ("productivity", "Productivity and targets", "الإنتاجية وتحقيق الأهداف", "amount of work against the targets in both apps"),
        ("reliability", "Attendance and reliability", "الحضور والالتزام", "attendance, punctuality, doing what was agreed"),
        ("teamwork", "Teamwork and communication", "العمل الجماعي والتواصل", "helping colleagues, beneficiaries and donors, clear reporting"),
        ("initiative", "Initiative and development", "المبادرة والتطوير", "ideas, learning, taking responsibility"),
    };

    async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    /// <summary>Who may appraise whom: the direct manager, and admins / super users / office roles who see everyone. Never oneself.</summary>
    async Task<bool> MayAsync(Guid emp, CancellationToken ct)
    {
        if (emp == User.UserId()) return false;
        if (User.SeesEveryone()) return true;
        return await db.Employees.AnyAsync(e => e.Id == emp && e.ManagerId == User.UserId(), ct);
    }
    IQueryable<Employee> MyPeople() => User.SeesEveryone()
        ? db.Employees.Where(e => e.IsActive && e.Id != User.UserId())
        : db.Employees.Where(e => e.IsActive && e.ManagerId == User.UserId());

    [HttpGet("people")]
    public async Task<IActionResult> People(CancellationToken ct)
    {
        var people = await MyPeople().AsNoTracking().OrderBy(e => e.FullName).Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Department, e.JobTitle }).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();
        var last = (await db.PerformanceMonths.AsNoTracking().Where(m => ids.Contains(m.EmployeeId)).Select(m => new { m.EmployeeId, m.Month, m.Score, m.Role }).ToListAsync(ct))
            .GroupBy(m => m.EmployeeId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Month).ToList());
        var apps = (await db.Appraisals.AsNoTracking().Where(a => ids.Contains(a.EmployeeId)).Select(a => new { a.EmployeeId, a.Id, a.Status, a.FromMonth, a.ToMonth, a.UpdatedUtc, a.Overall }).ToListAsync(ct))
            .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UpdatedUtc).First());
        return Ok(new
        {
            canAppraise = people.Count > 0,
            building = PerformanceRecords.Building > 0, lastBmsSync = PerformanceRecords.LastSyncUtc, bmsError = PerformanceRecords.LastSyncError,
            people = people.Select(p => new
            {
                p.Id, name = p.FullName, no = p.EmployeeNo, p.Department, p.JobTitle,
                months = last.TryGetValue(p.Id, out var l) ? l.Count : 0,
                latest = l?.FirstOrDefault(x => x.Score != null) is { } x ? new { x.Month, x.Score } : null,
                role = l?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Role))?.Role is string rl ? rl.Split('·')[0].Trim() : null,
                avg12 = l is null ? null : l.Take(12).Where(x => x.Score != null).Select(x => x.Score!.Value).DefaultIfEmpty(-1).Average() is var av && av >= 0 ? Math.Round(av) : (double?)null,
                appraisal = apps.TryGetValue(p.Id, out var a) ? new { a.Id, a.Status, a.FromMonth, a.ToMonth, a.Overall } : null,
            }),
        });
    }

    /// <summary>The monthly records of one person (made now if missing).</summary>
    [HttpGet("records/{emp:guid}")]
    public async Task<IActionResult> Records(Guid emp, CancellationToken ct)
    {
        if (!await MayAsync(emp, ct) && emp != User.UserId()) return Forbid();
        if (!await db.PerformanceMonths.AnyAsync(m => m.EmployeeId == emp, ct)) await PerformanceRecords.BuildAsync(scopes, false, ct, emp);
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == emp, ct);
        var rows = await db.PerformanceMonths.AsNoTracking().Where(m => m.EmployeeId == emp).OrderByDescending(m => m.Month).ToListAsync(ct);
        return Ok(new
        {
            person = new { e.Id, name = e.FullName, no = e.EmployeeNo, e.Department, e.JobTitle },
            months = rows.Select(r => new { r.Month, r.Score, r.Role, parts = JsonDocument.Parse(r.PartsJson).RootElement, facts = JsonDocument.Parse(r.FactsJson).RootElement, r.Final }),
            appraisals = await db.Appraisals.AsNoTracking().Where(a => a.EmployeeId == emp).OrderByDescending(a => a.UpdatedUtc)
                .Select(a => new { a.Id, a.FromMonth, a.ToMonth, a.Status, a.Overall, a.UpdatedUtc }).ToListAsync(ct),
        });
    }

    public record NewAppraisal(Guid EmployeeId, string FromMonth, string ToMonth);
    [HttpPost]
    public async Task<IActionResult> Create(NewAppraisal r, CancellationToken ct)
    {
        if (!await MayAsync(r.EmployeeId, ct)) return Forbid();
        if (!Month(r.FromMonth) || !Month(r.ToMonth) || string.CompareOrdinal(r.FromMonth, r.ToMonth) > 0) return BadRequest(new { message = "Choose the months of the period (from – to)." });
        await PerformanceRecords.BuildAsync(scopes, false, ct, r.EmployeeId);   // the running month up to today
        var a = new Appraisal { EmployeeId = r.EmployeeId, ManagerId = User.UserId(), FromMonth = r.FromMonth, ToMonth = r.ToMonth, ScoresJson = await SnapshotAsync(r.EmployeeId, r.FromMonth, r.ToMonth, ct) };
        db.Appraisals.Add(a);
        await db.SaveChangesAsync(ct);
        audit.Log(User.UserId(), "AppraisalStarted", nameof(Appraisal), a.Id.ToString(), $"{r.FromMonth} – {r.ToMonth}");
        await db.SaveChangesAsync(ct);
        return Ok(new { a.Id });
    }
    static bool Month(string? m) => m is { Length: 7 } && DateOnly.TryParse(m + "-01", out _);

    async Task<string> SnapshotAsync(Guid emp, string from, string to, CancellationToken ct)
    {
        var rows = await db.PerformanceMonths.AsNoTracking().Where(m => m.EmployeeId == emp && string.Compare(m.Month, from) >= 0 && string.Compare(m.Month, to) <= 0).OrderBy(m => m.Month).ToListAsync(ct);
        return JsonSerializer.Serialize(rows.Select(r => new { r.Month, r.Score, r.Role, parts = JsonDocument.Parse(r.PartsJson).RootElement, facts = JsonDocument.Parse(r.FactsJson).RootElement }), J);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var a = await db.Appraisals.AsNoTracking().Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct) && a.ManagerId != User.UserId()) return Forbid();
        var mgr = await db.Employees.AsNoTracking().Where(e => e.Id == a.ManagerId).Select(e => e.FullName).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            a.Id, a.Status, a.FromMonth, a.ToMonth, a.Overall, a.Strengths, a.Improvements, a.Goals, a.ManagerComments, a.UpdatedUtc, a.FinalUtc, a.Prepared,
            auto = AutoScores(a.ScoresJson).ToDictionary(x => x.Key, x => new { stars = x.Value.Stars, basis = x.Value.Basis, based = x.Value.Evidence }),
            person = new { a.Employee!.Id, name = a.Employee.FullName, no = a.Employee.EmployeeNo, a.Employee.Department, a.Employee.JobTitle }, manager = mgr,
            scores = JsonDocument.Parse(a.ScoresJson).RootElement, ratings = JsonDocument.Parse(a.RatingsJson).RootElement,
            areas = Areas.Select(x => new { key = x.Key, en = x.En, ar = x.Ar, hint = x.Hint }),
        });
    }

    /// <summary>One area: 1-5, the comment, whether the system scored it (Auto), whether the manager wrote the comment (Mine), the 0-100 basis.</summary>
    public record Rating(int? Score, string? Comment, bool? Auto = null, bool? Mine = null, int? Basis = null);
    public record Save(Dictionary<string, Rating>? Ratings, string? Strengths, string? Improvements, string? Goals, string? ManagerComments);
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, Save r, CancellationToken ct)
    {
        var a = await db.Appraisals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct)) return Forbid();
        if (a.Status == "Final") return BadRequest(new { message = "This appraisal is final. Start a new one to change it." });
        Apply(a, r);
        await db.SaveChangesAsync(ct);
        return Ok(new { a.Overall });
    }
    static void Apply(Appraisal a, Save r)
    {
        if (r.Ratings is not null)
        {
            var before = JsonSerializer.Deserialize<Dictionary<string, Rating>>(a.RatingsJson, J) ?? new();
            var clean = Areas.ToDictionary(x => x.Key, x =>
            {
                before.TryGetValue(x.Key, out var b);
                if (!r.Ratings.TryGetValue(x.Key, out var v)) return b ?? new Rating(null, null);
                var sc = v.Score is int s1 ? Math.Clamp(s1, 1, 5) : (int?)null;
                return new Rating(sc, Cut(v.Comment, 600), v.Auto ?? (b?.Auto == true && b.Score == sc), v.Mine ?? b?.Mine, b?.Basis);
            });
            a.RatingsJson = JsonSerializer.Serialize(clean, J);
            var scs = clean.Values.Where(v => v.Score != null).Select(v => (decimal)v.Score!.Value).ToList();
            a.Overall = scs.Count > 0 ? Math.Round(scs.Average(), 2) : null;
        }
        if (r.Strengths is not null) a.Strengths = Cut(r.Strengths, 3000);
        if (r.Improvements is not null) a.Improvements = Cut(r.Improvements, 3000);
        if (r.Goals is not null) a.Goals = Cut(r.Goals, 3000);
        if (r.ManagerComments is not null) a.ManagerComments = Cut(r.ManagerComments, 3000);
        a.UpdatedUtc = DateTime.UtcNow;
    }
    static string? Cut(string? s, int n) => s is null ? null : s.Trim().Length > n ? s.Trim()[..n] : s.Trim();

    // ------------------------------------------------------------------ v0.20.2 (asked by Faraz Moula, 1 Jan 2027): automatic
    // scoring. The system scores each of the 5 areas from the monthly records of both apps (the parts of the score that belong to
    // that area), and Tarahum AI writes comments that match each rating. The manager only checks and accepts; when he changes a
    // rating, the comment is written again to fit (unless he wrote it himself).
    static readonly (string Area, string[] Words)[] AreaWords =
    {
        ("quality", new[] { "care", "fuel", "driv", "fine", "accur", "complet", "inspect", "quality", "damage", "paper", "safe" }),
        ("productivity", new[] { "collect", "served", "beneficiar", "effort", "loading", "work done", "stock", "piece", "donors added", "calls", "items", "target", "received", "check" }),
        ("reliability", new[] { "time", "attend", "punctual", "response", "late", "absen", "same day", "ready", "area" }),
        ("teamwork", new[] { "rating", "rated", "helper", "team", "donor", "communic", "helped" }),
        ("initiative", new[] { "follow", "plan", "improv", "initiative", "idea", "learn" }),
    };
    public static int Stars(int basis) => basis >= 90 ? 5 : basis >= 80 ? 4 : basis >= 65 ? 3 : basis >= 50 ? 2 : 1;

    /// <summary>The system's rating of each area from the monthly records: (1-5, the 0-100 it is based on, what it is based on).</summary>
    public static Dictionary<string, (int? Stars, int? Basis, string Evidence)> AutoScores(string scoresJson)
    {
        using var d = JsonDocument.Parse(scoresJson);
        var months = d.RootElement.EnumerateArray().ToList();
        var overall = months.Where(m => m.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number).Select(m => m.GetProperty("score").GetDouble()).ToList();
        var outp = new Dictionary<string, (int?, int?, string)>();
        foreach (var (area, words) in AreaWords)
        {
            var pts = new List<(string Label, double Points)>();
            foreach (var m in months)
                if (m.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                    foreach (var p in parts.EnumerateArray())
                    {
                        var label = p.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "";
                        if (!p.TryGetProperty("points", out var v) || v.ValueKind != JsonValueKind.Number) continue;
                        if (words.Any(w => label.Contains(w, StringComparison.OrdinalIgnoreCase))) pts.Add((label, v.GetDouble()));
                    }
            if (pts.Count > 0)
            {
                var basis = (int)Math.Round(pts.Average(x => x.Points));
                outp[area] = (Stars(basis), basis, string.Join("; ", pts.GroupBy(x => x.Label).Select(g => $"{g.Key} {Math.Round(g.Average(x => x.Points))}")));
            }
            else if (overall.Count > 0)
            {
                var basis = (int)Math.Round(overall.Average());
                outp[area] = (Stars(basis), basis, $"overall monthly score {basis} (no separate figure for this area)");
            }
            else outp[area] = (null, null, "no records in this period");
        }
        return outp;
    }

    string Facts(Appraisal a) => $"Employee: {a.Employee!.FullName}, job title {a.Employee.JobTitle ?? "–"}, department {a.Employee.Department ?? "–"}. Period {a.FromMonth} to {a.ToMonth}.\n" +
        "Monthly records from Tarahum Logistics and Tarahum BMS (score out of 100, the parts of the score, and the BMS work counts):\n" + (a.ScoresJson.Length > 20000 ? a.ScoresJson[..20000] : a.ScoresJson);
    const string Tone = "Write like a fair, kind manager at Tarahum Charity Foundation (Dubai). Use ONLY the figures given; never invent numbers. No accusation. " +
        "A comment MUST match its rating: 5 = excellent, 4 = good, 3 = satisfactory with room to grow, 2 = below expectations - say clearly what must improve, 1 = serious concern. " +
        "Never praise an area rated 1-2 as strong, and never criticise an area rated 5.";

    public record AutoAsk(string? Notes, string? Lang, bool? Rescore);
    /// <summary>Scores every area from the records and lets Tarahum AI write the whole appraisal (it keeps what the manager wrote himself).</summary>
    [HttpPost("{id:guid}/auto")]
    public async Task<IActionResult> Auto(Guid id, AutoAsk r, CancellationToken ct)
    {
        var a = await db.Appraisals.Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct)) return Forbid();
        if (a.Status == "Final") return BadRequest(new { message = "Reopen the appraisal to change it." });
        var ar = r.Lang == "ar";
        var auto = AutoScores(a.ScoresJson);
        var old = JsonSerializer.Deserialize<Dictionary<string, Rating>>(a.RatingsJson, J) ?? new();
        var ratings = new Dictionary<string, Rating>();
        foreach (var x in Areas)
        {
            old.TryGetValue(x.Key, out var mine);
            var (st, basis, _) = auto[x.Key];
            // the manager's own rating stays unless he asks to score again
            var keepMine = mine?.Score is not null && mine.Auto != true && r.Rescore != true;
            ratings[x.Key] = new Rating(keepMine ? mine!.Score : st, mine?.Mine == true ? mine.Comment : null, !keepMine, mine?.Mine == true ? true : null, basis);
        }
        var prompt = new StringBuilder(Tone + "\n" + Facts(a) + "\n");
        prompt.AppendLine("The ratings are FIXED (do not change them). Write the comment for each area to explain exactly this rating from the figures:");
        foreach (var x in Areas)
            prompt.AppendLine($"- {x.Key} ({x.En}): rating {ratings[x.Key].Score?.ToString() ?? "none - no records"} / 5; based on {auto[x.Key].Evidence}" + (ratings[x.Key].Mine == true ? $"; the manager wrote his own comment: \"{ratings[x.Key].Comment}\" (return it unchanged)" : ""));
        if (!string.IsNullOrWhiteSpace(r.Notes)) prompt.AppendLine("The manager's own notes (take them into account): " + r.Notes.Trim());
        prompt.AppendLine($"Write in {(ar ? "Arabic (UAE, professional)" : "clear professional English")}. comments: one or two sentences each, naming real figures. " +
            "strengths: 3-5 lines starting with '- '. improvements: 2-4 lines starting with '- ' with how. goals: 3 SMART goals for the next period, lines starting with '- '. summary: 2-3 sentences for the manager's comments.");
        const string schema = """{"type":"object","properties":{"comments":{"type":"object","properties":{"quality":{"type":"string"},"productivity":{"type":"string"},"reliability":{"type":"string"},"teamwork":{"type":"string"},"initiative":{"type":"string"}},"required":["quality","productivity","reliability","teamwork","initiative"],"additionalProperties":false},"strengths":{"type":"string"},"improvements":{"type":"string"},"goals":{"type":"string"},"summary":{"type":"string"}},"required":["comments","strengths","improvements","goals","summary"],"additionalProperties":false}""";
        var res = await ai.AskJsonAsync(prompt.ToString(), schema, ct);
        if (res is not JsonElement j) return StatusCode(503, new { message = ar ? "تراحم AI غير متاح الآن. حاول بعد قليل." : "Tarahum AI is not available right now. Please try again in a moment." });
        string S(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        foreach (var x in Areas)
            if (ratings[x.Key].Mine != true && j.TryGetProperty("comments", out var cs) && cs.TryGetProperty(x.Key, out var c))
                ratings[x.Key] = ratings[x.Key] with { Comment = c.GetString() };
        a.RatingsJson = JsonSerializer.Serialize(ratings, J);
        var sc = ratings.Values.Where(v => v.Score != null).Select(v => (decimal)v.Score!.Value).ToList();
        a.Overall = sc.Count > 0 ? Math.Round(sc.Average(), 2) : null;
        a.Strengths = S("strengths"); a.Improvements = S("improvements"); a.Goals = S("goals");
        if (string.IsNullOrWhiteSpace(a.ManagerComments)) a.ManagerComments = S("summary");
        a.Prepared = true; a.TranslationsJson = "{}"; a.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    public record CommentAsk(string Area, int Score, string? Lang);
    /// <summary>The manager changed a rating: Tarahum AI writes that area's comment again to match it.</summary>
    [HttpPost("{id:guid}/comment")]
    public async Task<IActionResult> Comment(Guid id, CommentAsk r, CancellationToken ct)
    {
        var a = await db.Appraisals.Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct)) return Forbid();
        var area = Areas.FirstOrDefault(x => x.Key == r.Area);
        if (area.Key is null) return BadRequest();
        var score = Math.Clamp(r.Score, 1, 5);
        var auto = AutoScores(a.ScoresJson)[area.Key];
        var prompt = $"{Tone}\n{Facts(a)}\nArea: {area.En} ({area.Hint}). The records give {auto.Basis?.ToString() ?? "no figure"}/100 ({auto.Evidence}). The manager rates it {score} / 5. " +
            $"Write the comment (one or two sentences, real figures) that explains exactly this rating of {score}, in {(r.Lang == "ar" ? "Arabic (UAE, professional)" : "clear professional English")}.";
        var res = await ai.AskJsonAsync(prompt, """{"type":"object","properties":{"comment":{"type":"string"}},"required":["comment"],"additionalProperties":false}""", ct);
        if (res is not JsonElement j || !j.TryGetProperty("comment", out var c)) return StatusCode(503, new { message = "Tarahum AI is not available right now." });
        return Ok(new { comment = c.GetString(), auto = Stars(auto.Basis ?? 0) == score && auto.Basis is not null });
    }

    [HttpPost("{id:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
    {
        var a = await db.Appraisals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct) && a.ManagerId != User.UserId()) return Forbid();
        a.Status = "Draft"; a.FinalUtc = null; a.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "AppraisalReopened", nameof(Appraisal), a.Id.ToString(), $"{a.FromMonth} – {a.ToMonth}");
        await db.SaveChangesAsync(ct);
        return Ok(new { a.Status });
    }

    [HttpPost("{id:guid}/final")]
    public async Task<IActionResult> Final(Guid id, Save r, CancellationToken ct)
    {
        var a = await db.Appraisals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct)) return Forbid();
        if (a.Status != "Final") { Apply(a, r); a.Status = "Final"; a.FinalUtc = DateTime.UtcNow; }
        audit.Log(User.UserId(), "AppraisalFinal", nameof(Appraisal), a.Id.ToString(), $"{a.FromMonth} – {a.ToMonth}, overall {a.Overall}");
        await db.SaveChangesAsync(ct);
        return Ok(new { a.Status });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var a = await db.Appraisals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct)) return Forbid();
        db.Appraisals.Remove(a);
        audit.Log(User.UserId(), "AppraisalRemoved", nameof(Appraisal), id.ToString(), $"{a.FromMonth} – {a.ToMonth}");
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>The appraisal as a Tarahum PDF for HR (or the printable page when no browser can print on the server).</summary>
    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> Pdf(Guid id, [FromQuery] string? lang, [FromQuery] string? format, CancellationToken ct)
    {
        var a = await db.Appraisals.AsNoTracking().Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!await MayAsync(a.EmployeeId, ct) && a.ManagerId != User.UserId()) return Forbid();
        var mgr = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == a.ManagerId, ct);
        var ar = lang == "ar";
        a = await InLanguageAsync(a, ar ? "ar" : "en", ct);   // v0.20.2: the whole appraisal in the chosen language
        var roles = await db.JobRoles.AsNoTracking().Where(r => r.NameAr != null).ToDictionaryAsync(r => r.Name, r => r.NameAr!, ct);
        foreach (var (en, arName) in new[] { ("Driver", "سائق"), ("Helper", "مساعد"), ("Supervisor", "مشرف"), ("Manager", "مدير"), ("Staff", "موظف"), ("Warehouse stock-in", "استلام المستودع") }) roles.TryAdd(en, arName);
        string Role(string? r) => !ar || string.IsNullOrWhiteSpace(r) ? r ?? "" : string.Join(" · ", r.Split('·').Select(x => x.Trim()).Select(x => roles.TryGetValue(x, out var t) ? t : x));
        var html = Render(a, mgr?.FullName, ar, env.WebRootPath, Role);
        var name = $"Appraisal {a.Employee!.FullName} {a.FromMonth} to {a.ToMonth}".Replace('/', '-');
        if (format == "html") return Content(html, "text/html; charset=utf-8");
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, null, ct);
        if (pdf is null) return Content(html, "text/html; charset=utf-8");   // the page prints itself (Print / Save as PDF)
        return File(pdf, "application/pdf", name + ".pdf");
    }

    static bool IsArabic(string? t) { if (string.IsNullOrWhiteSpace(t)) return false; var letters = t.Count(char.IsLetter); return letters > 0 && t.Count(c => c >= '\u0600' && c <= '\u06FF') * 2 > letters; }
    /// <summary>The appraisal with all its written text in one language: text written in the other language is translated by
    /// Tarahum AI once and kept (made again only when the text changes).</summary>
    async Task<Appraisal> InLanguageAsync(Appraisal a, string lang, CancellationToken ct)
    {
        var ratings = JsonSerializer.Deserialize<Dictionary<string, Rating>>(a.RatingsJson, J) ?? new();
        var fields = new Dictionary<string, string?> { ["strengths"] = a.Strengths, ["improvements"] = a.Improvements, ["goals"] = a.Goals, ["managerComments"] = a.ManagerComments };
        foreach (var (k, v) in ratings) fields["c_" + k] = v.Comment;
        var need = fields.Where(f => !string.IsNullOrWhiteSpace(f.Value) && IsArabic(f.Value) != (lang == "ar")).ToDictionary(f => f.Key, f => f.Value!);
        if (need.Count == 0) return a;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(need)))).ToLowerInvariant()[..16];
        var all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(a.TranslationsJson ?? "{}", J) ?? new();
        if (!(all.TryGetValue(lang, out var t) && t.TryGetValue("_hash", out var h) && h == hash))
        {
            var props = string.Join(",", need.Keys.Select(k => $"\"{k}\":{{\"type\":\"string\"}}"));
            var schema = $"{{\"type\":\"object\",\"properties\":{{{props}}},\"required\":[{string.Join(",", need.Keys.Select(k => $"\"{k}\""))}],\"additionalProperties\":false}}";
            var res = await ai.AskJsonAsync($"Translate each value of this staff appraisal into {(lang == "ar" ? "professional Arabic as used in the UAE (keep numbers, months and names)" : "clear professional English")}. " +
                "Keep the meaning and the '- ' line starts exactly. Return the same keys.\n" + JsonSerializer.Serialize(need), schema, ct);
            if (res is not JsonElement j) return a;   // the original text is shown if the AI is not available
            t = need.Keys.ToDictionary(k => k, k => j.TryGetProperty(k, out var v) ? v.GetString() ?? need[k] : need[k]);
            t["_hash"] = hash; all[lang] = t;
            var row = await db.Appraisals.FirstAsync(x => x.Id == a.Id, ct);
            row.TranslationsJson = JsonSerializer.Serialize(all, J);
            await db.SaveChangesAsync(ct);
        }
        string? Pick(string k, string? v) => t!.TryGetValue(k, out var x) ? x : v;
        var copy = new Appraisal
        {
            Id = a.Id, Employee = a.Employee, EmployeeId = a.EmployeeId, ManagerId = a.ManagerId, FromMonth = a.FromMonth, ToMonth = a.ToMonth, Status = a.Status, ScoresJson = a.ScoresJson,
            Overall = a.Overall, FinalUtc = a.FinalUtc, Strengths = Pick("strengths", a.Strengths), Improvements = Pick("improvements", a.Improvements), Goals = Pick("goals", a.Goals),
            ManagerComments = Pick("managerComments", a.ManagerComments),
            RatingsJson = JsonSerializer.Serialize(ratings.ToDictionary(x => x.Key, x => x.Value with { Comment = Pick("c_" + x.Key, x.Value.Comment) }), J),
        };
        return copy;
    }

    static string DataUri(string root, string rel, string type) { var p = Path.Combine(root, rel); return System.IO.File.Exists(p) ? $"data:{type};base64,{Convert.ToBase64String(System.IO.File.ReadAllBytes(p))}" : ""; }

    public static string Render(Appraisal a, string? manager, bool ar, string webRoot, Func<string?, string>? role = null)
    {
        role ??= (x => x ?? "");
        string L(string en, string arText) => ar ? arText : en;
        string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        string Lines(string? t) => string.Join("", (t ?? "").Split('\n').Select(x => x.Trim().TrimStart('-', '•', '*').Trim()).Where(x => x.Length > 0).Select(x => $"<li>{E(x)}</li>"));
        var e = a.Employee!;
        var ratings = JsonSerializer.Deserialize<Dictionary<string, Rating>>(a.RatingsJson, J) ?? new();
        using var sdoc = JsonDocument.Parse(a.ScoresJson);
        var months = sdoc.RootElement.EnumerateArray().Select(m => new
        {
            Month = m.GetProperty("month").GetString(),
            Score = m.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : (int?)null,
            Role = m.TryGetProperty("role", out var r) ? r.GetString() : "",
            Facts = m.TryGetProperty("facts", out var f) ? f : default,
        }).ToList();
        int F(JsonElement f, string k) => f.ValueKind == JsonValueKind.Object && f.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        var scored = months.Where(m => m.Score != null).ToList();
        var avg = scored.Count > 0 ? Math.Round(scored.Average(m => m.Score!.Value)) : (double?)null;
        var served = months.Sum(m => F(m.Facts, "served")); var checks = months.Sum(m => F(m.Facts, "eligibilityChecks")); var reg = months.Sum(m => F(m.Facts, "registered"));
        string Stars(int? s) => s is int v ? new string('★', v) + new string('☆', 5 - v) + $" ({v}/5)" : "–";
        var logo = DataUri(webRoot, "img/logo.png", "image/png");
        var emblem = DataUri(webRoot, "img/emblem.png", "image/png");
        var areaRows = string.Join("", Areas.Select(x => { ratings.TryGetValue(x.Key, out var v); return $"<tr><th>{E(ar ? x.Ar : x.En)}</th><td class=\"st\">{Stars(v?.Score)}</td><td>{E(v?.Comment)}</td></tr>"; }));
        var monthRows = string.Join("", months.Select(m => $"<tr><td dir=\"ltr\">{E(m.Month)}</td><td>{(m.Score?.ToString() ?? "–")}</td><td>{E(role(m.Role))}</td><td>{F(m.Facts, "served")}</td><td>{F(m.Facts, "eligibilityChecks")}</td><td>{F(m.Facts, "registered")}</td></tr>"));
        return $$"""
<!DOCTYPE html>
<html lang="{{(ar ? "ar" : "en")}}" dir="{{(ar ? "rtl" : "ltr")}}" translate="no" class="notranslate">
<head><meta charset="utf-8"><title>{{E(L("Staff appraisal", "تقييم أداء الموظف"))}} · {{E(e.FullName)}}</title>
<style>
@page { size: A4; margin: 15mm 14mm 16mm; }
* { box-sizing: border-box; }
body { font-family: "Segoe UI", "Noto Naskh Arabic", Arial, sans-serif; color: #0f1f3d; font-size: 10.5pt; line-height: 1.5; margin: 0; }
.wm { position: fixed; top: 50%; left: 50%; width: 62%; transform: translate(-50%, -50%); opacity: .07; z-index: -1; }
.head { display: flex; direction: ltr; flex-direction: row-reverse; align-items: center; justify-content: space-between; border-bottom: 3px solid #c4a46b; padding-bottom: 8px; margin-bottom: 12px; }
.head img { height: 62px; }
.head .meta { text-align: left; font-size: 9pt; color: #44506a; }
h1 { font-size: 16pt; margin: 4px 0 2px; color: #0b3a78; }
h2 { font-size: 11.5pt; margin: 14px 0 4px; color: #0b3a78; page-break-after: avoid; }
table { width: 100%; border-collapse: collapse; margin: 6px 0; font-size: 9.5pt; page-break-inside: avoid; }
th, td { border: 1px solid #c9d2e3; padding: 5px 7px; text-align: start; vertical-align: top; }
th { background: #eef3fb; width: 26%; }
td.st { white-space: nowrap; color: #a8842f; width: 18%; direction: ltr; unicode-bidi: isolate; }
.kpis { display: flex; gap: 8px; margin: 8px 0; }
.kpis div { flex: 1; border: 1px solid #c9d2e3; border-radius: 8px; padding: 8px 10px; }
.kpis b { display: block; font-size: 15pt; color: #0b3a78; }
ul { margin: 4px 0; padding-inline-start: 18px; }
.box { border: 1px solid #c9d2e3; border-radius: 6px; padding: 8px 12px; margin-top: 8px; page-break-inside: avoid; }
.sign { display: flex; gap: 18px; margin-top: 18px; page-break-inside: avoid; }
.sign div { flex: 1; border-top: 1px solid #0f1f3d; padding-top: 4px; font-size: 9pt; }
.foot { margin-top: 10px; font-size: 8pt; color: #6a7590; border-top: 1px solid #c9d2e3; padding-top: 6px; }
.print { position: fixed; bottom: 14px; inset-inline-start: 14px; padding: 9px 16px; background: #0b3a78; color: #fff; border: 0; border-radius: 10px; cursor: pointer; font: 600 13px/1.2 system-ui, sans-serif; }
@media print { .print { display: none; } }
</style></head>
<body>
{{(emblem.Length > 0 ? $"<img class=\"wm\" src=\"{emblem}\" alt=\"\">" : "")}}
<button class="print" onclick="window.print()" id="ftPrint">{{L("Print / Save as PDF", "طباعة / حفظ PDF")}}</button><script>try{if(window.self!==window.top)document.getElementById('ftPrint').remove()}catch(e){}</script>
<div class="head">
  {{(logo.Length > 0 ? $"<img src=\"{logo}\" alt=\"Tarahum Charity Foundation\">" : "<b>Tarahum Charity Foundation</b>")}}
  <div class="meta">{{L("Period", "الفترة")}}: <b dir="ltr">{{E(a.FromMonth)}} – {{E(a.ToMonth)}}</b><br>{{L("Status", "الحالة")}}: {{(a.Status == "Final" ? L("Final", "نهائي") : L("Draft", "مسودة"))}}{{(a.FinalUtc is DateTime fu ? " · <span dir=\"ltr\">" + fu.AddHours(4).ToString("yyyy-MM-dd") + "</span>" : "")}}</div>
</div>
<h1>{{L("Staff performance appraisal", "تقييم أداء الموظف")}}</h1>
<table>
<tr><th>{{L("Employee", "الموظف")}}</th><td>{{E(e.FullName)}}</td><th>{{L("Employee no.", "الرقم الوظيفي")}}</th><td>{{E(e.EmployeeNo)}}</td></tr>
<tr><th>{{L("Job title", "المسمى الوظيفي")}}</th><td>{{E(e.JobTitle)}}</td><th>{{L("Department", "القسم")}}</th><td>{{E(e.Department)}}</td></tr>
<tr><th>{{L("Appraised by", "المقيِّم")}}</th><td colspan="3">{{E(manager)}}</td></tr>
</table>
<div class="kpis">
  <div>{{L("Average monthly score", "متوسط الدرجة الشهرية")}}<b><span dir="ltr">{{(avg?.ToString() ?? "–")}}{{(avg is null ? "" : " / 100")}}</span></b></div>
  <div>{{L("Overall rating", "التقييم العام")}}<b><span dir="ltr">{{(a.Overall?.ToString("0.0") ?? "–")}}{{(a.Overall is null ? "" : " / 5")}}</span></b></div>
  <div>{{L("Beneficiaries served (BMS)", "المستفيدون الذين تمت خدمتهم (BMS)")}}<b>{{served}}</b></div>
  <div>{{L("Eligibility checks (BMS)", "فحوصات الأهلية (BMS)")}}<b>{{checks}}</b></div>
</div>
<h2>{{L("Ratings", "التقييمات")}}</h2>
<table>{{areaRows}}</table>
<h2>{{L("Monthly records (Tarahum Logistics and Tarahum BMS)", "السجلات الشهرية (تراحم لوجستيكس وتراحم BMS)")}}</h2>
<table><tr><th style="width:auto">{{L("Month", "الشهر")}}</th><th style="width:auto">{{L("Score", "الدرجة")}}</th><th style="width:auto">{{L("Role", "الدور")}}</th><th style="width:auto">{{L("Served", "خدمة")}}</th><th style="width:auto">{{L("Checks", "فحوصات")}}</th><th style="width:auto">{{L("Registered", "تسجيل")}}</th></tr>{{(monthRows.Length > 0 ? monthRows : $"<tr><td colspan=\"6\">{L("No records in this period.", "لا توجد سجلات في هذه الفترة.")}</td></tr>")}}</table>
<div class="box"><h2>{{L("Strengths", "نقاط القوة")}}</h2><ul>{{Lines(a.Strengths)}}</ul></div>
<div class="box"><h2>{{L("Areas to improve", "مجالات التحسين")}}</h2><ul>{{Lines(a.Improvements)}}</ul></div>
<div class="box"><h2>{{L("Goals for the next period", "أهداف الفترة القادمة")}}</h2><ul>{{Lines(a.Goals)}}</ul></div>
<div class="box"><h2>{{L("Manager's comments", "ملاحظات المدير")}}</h2><p>{{E(a.ManagerComments).Replace("\n", "<br>")}}</p></div>
<div class="sign"><div>{{L("Employee signature", "توقيع الموظف")}}</div><div>{{L("Manager signature", "توقيع المدير")}}</div><div>{{L("HR", "الموارد البشرية")}}</div></div>
<div class="foot">{{L("Tarahum Charity Foundation · Staff appraisal made in Tarahum Nexus", "مؤسسة تراحم الخيرية · تقييم الأداء من تراحم نكسس")}} · {{DateTime.UtcNow.AddHours(4):yyyy-MM-dd}}</div>
</body></html>
""";
    }
}
