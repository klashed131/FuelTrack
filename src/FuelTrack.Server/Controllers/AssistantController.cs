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
public class AssistantController(AppDbContext db, AiService ai, FuelStatementService statements, IServiceProvider sp) : ControllerBase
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
    public record Ask(string Question, List<Turn>? History, string? Lang);

    [HttpPost("chat")]
    public async Task<IActionResult> Chat(Ask r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Question) || r.Question.Length > 2000) return BadRequest(new { message = "Type a question (up to 2000 characters)." });
        var ar = r.Lang == "ar";
        var context = await ContextAsync(ar, ct);
        var history = (r.History ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Text)).Select(x => new AiService.ChatTurn(x.Role, x.Text)).ToList();
        var a = await ai.ChatAsync(context, history, r.Question.Trim(), ar, Screens, ct);
        if (a is null) return Ok(new { answer = ar ? "تراحم AI غير متاح الآن. حاول بعد قليل." : "Tarahum AI is not available right now. Please try again in a moment.", followUps = Array.Empty<string>(), screens = Array.Empty<string>() });
        return Ok(new { answer = a.Answer, followUps = a.FollowUps, screens = a.Screens });
    }

    // v0.17.2: the person's facts take several seconds to work out (performance this and last month, team figures), so they are
    // kept for 10 minutes per person and language, and worked out already when the chat opens (starters) - questions then
    // only wait for the AI itself
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Utc, Task<string> Text)> contexts = new();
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
            var mine = await perf.ForAsync(me, null, null, ct);
            sb.AppendLine($"MY PERFORMANCE THIS MONTH ({mine.Role}): {Line(mine)}");
            var last = DateTime.UtcNow.AddHours(4).AddMonths(-1);
            var prev = await perf.ForAsync(me, new DateOnly(last.Year, last.Month, 1).ToString("yyyy-MM-dd"), new DateOnly(last.Year, last.Month, 1).AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd"), ct);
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
                if (User.IsAdmin() || User.Role() == UserRole.Manager)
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
    public async Task<IActionResult> Starters([FromQuery] string? lang, CancellationToken ct)
    {
        var ar = lang == "ar";
        try { await ContextAsync(ar, ct); } catch { }   // v0.17.2: ready before the first question
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var perf = ActivatorUtilities.CreateInstance<PerformanceController>(sp);
        perf.ControllerContext = ControllerContext;
        var q = new List<string>();
        try
        {
            var p = await perf.ForAsync(me, null, null, ct);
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

    private static string Line(PerformanceController.MyPerf p) =>
        $"score {(p.Score?.ToString() ?? "none")} ({p.Rating}){(p.Rank is int rk ? $", rank {rk} of {p.Of}" : "")}. Parts: " +
        string.Join("; ", p.Parts.Select(x => $"{x.Label} {x.Points?.ToString() ?? "no data"}/100 (weight {x.Weight}%, {x.Meaning})")) +
        ". Indicators: " + string.Join("; ", p.Indicators.Select(i => $"{i.Label} {i.Value}{(i.Team is null ? "" : $" ({i.Team})")}")) +
        ". Summary: " + string.Join(" ", p.Summary) + " Tips: " + string.Join(" ", p.Tips);
}
