// Branded reports (v0.12, points 18-21 and 27): the day's collection report and the vehicle cost and history report.
// Tarahum logo top right and the watermark in the middle of every page, in Arabic or English.
// Saved as PDF on the Tarahum server (printed by Microsoft Edge / Chrome in the background, which every Windows server has);
// when no browser is found the HTML page is saved instead and can be printed to PDF from any browser.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FleetReportService(AppDbContext db, FileStorage files, IWebHostEnvironment env, ILogger<FleetReportService> log, AiService ai)
{
    private string WebRoot => env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");

    // ------------------------------------------------------------------ the page shell
    public static string Shell(string webRoot, bool ar, string title, string subtitle, string body)
    {
        static string DataUri(string root, string rel) { var p = Path.Combine(root, rel); return File.Exists(p) ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(p)) : ""; }
        var logo = DataUri(webRoot, "img/logo.png");
        var emblem = DataUri(webRoot, "img/emblem.png");
        string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        return $$"""
<!DOCTYPE html>
<html lang="{{(ar ? "ar" : "en")}}" dir="{{(ar ? "rtl" : "ltr")}}" translate="no" class="notranslate">
<head><meta charset="utf-8"><title>{{E(title)}}</title>
<style>
@page { size: A4; margin: 14mm 12mm 16mm; }
* { box-sizing: border-box; }
body { font-family: "Segoe UI", "Noto Naskh Arabic", Arial, sans-serif; color: #0f1f3d; font-size: 10pt; line-height: 1.45; margin: 0; }
.wm { position: fixed; top: 50%; left: 50%; width: 60%; transform: translate(-50%, -50%); opacity: .07; z-index: -1; }
/* logo always top right, in every language */
.head { display: flex; direction: ltr; flex-direction: row-reverse; align-items: center; justify-content: space-between; border-bottom: 3px solid #c4a46b; padding-bottom: 8px; margin-bottom: 10px; }
.head img { height: 58px; }
.head .t { text-align: left; }
h1 { font-size: 15pt; margin: 0; color: #0b3a78; }
.sub { color: #44506a; font-size: 9.5pt; }
h2 { font-size: 11.5pt; margin: 14px 0 4px; color: #0b3a78; page-break-after: avoid; }
table { width: 100%; border-collapse: collapse; margin: 4px 0 8px; font-size: 9pt; }
th, td { border: 1px solid #c9d2e3; padding: 4px 6px; text-align: start; vertical-align: top; }
th { background: #eef3fb; }
td.n, th.n { text-align: end; white-space: nowrap; }
.stop { border: 1px solid #c9d2e3; border-radius: 6px; padding: 8px 10px; margin: 8px 0; page-break-inside: avoid; }
.stop .h { display: flex; justify-content: space-between; font-weight: 700; }
.items { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 6px; }
.item { width: 31%; border: 1px solid #e1e6ef; border-radius: 6px; padding: 4px; font-size: 8.5pt; page-break-inside: avoid; }
.item img { width: 100%; height: 110px; object-fit: cover; border-radius: 4px; }
.rej { color: #b42318; }
.aichip { display: inline-block; padding: 0 6px; border-radius: 8px; font-size: 7.5pt; font-weight: 700; color: #fff; background: #5b3fd6; vertical-align: middle; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
.ainote { margin: 6px 0; padding: 5px 8px; border: 1px solid #c7d2fe; background: #f5f3ff; border-radius: 6px; font-size: 8.5pt; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
.ar { font-family: "Noto Naskh Arabic", "Segoe UI", Arial, sans-serif; color: #44506a; unicode-bidi: isolate; }
.tiles { display: flex; gap: 8px; flex-wrap: wrap; margin: 6px 0; }
.tile { flex: 1; min-width: 120px; border: 1px solid #c9d2e3; border-radius: 6px; padding: 6px 8px; }
.tile b { display: block; font-size: 13pt; color: #0b3a78; }
.note { font-size: 8.5pt; color: #44506a; margin-top: 4px; }
.foot { margin-top: 10px; font-size: 8pt; color: #6a7590; border-top: 1px solid #c9d2e3; padding-top: 5px; }
.print { position: fixed; top: 10px; inset-inline-end: 10px; padding: 8px 14px; background: #0b3a78; color: #fff; border: 0; border-radius: 6px; cursor: pointer; }
@media print { .print { display: none; } }
</style></head>
<body>
{{(emblem.Length > 0 ? $"<img class=\"wm\" src=\"{emblem}\" alt=\"\">" : "")}}
<button class="print" onclick="window.print()">{{(ar ? "طباعة / حفظ PDF" : "Print / Save as PDF · طباعة / حفظ PDF")}}</button>
<div class="head">{{(logo.Length > 0 ? $"<img src=\"{logo}\" alt=\"Tarahum\">" : "<b>Tarahum Charity Foundation</b>")}}<div class="t" dir="{{(ar ? "rtl" : "ltr")}}"><h1>{{E(title)}}</h1><div class="sub">{{E(subtitle)}}</div></div></div>
{{body}}
<div class="foot">{{(ar ? "تراحم الخيرية · نظام تراحم للخدمات اللوجستية · © فراز مولا، جميع الحقوق محفوظة" : "Tarahum Charity Foundation · Tarahum Logistics · © Faraz Moula, all rights reserved · <span dir=\"rtl\">مؤسسة تراحم الخيرية · © فراز مولا، جميع الحقوق محفوظة</span>")}}</div>
</body></html>
""";
    }

    private static string E(string? t) => WebUtility.HtmlEncode(t ?? "");
    private static string Local(DateTime? utc) => utc is DateTime u ? u.AddHours(4).ToString("HH:mm", CultureInfo.InvariantCulture) : "—";
    private static string Min(double? m) => m is double v ? (v >= 60 ? $"{(int)v / 60}h {(int)v % 60:00}m" : $"{v:0} min") : "—";
    private static string Aed(decimal v) => v.ToString("N0", CultureInfo.InvariantCulture);

    private static readonly Dictionary<string, string> Ar = new()
    {
        ["Collection report"] = "تقرير جمع التبرعات", ["Driver"] = "السائق", ["Helpers"] = "المساعدون", ["Vehicle"] = "المركبة",
        ["Time out → in"] = "وقت الخروج ← العودة", ["Km"] = "كم", ["Stops"] = "المحطات", ["Collected"] = "تم الجمع", ["Rejected"] = "مرفوض",
        ["Items collected"] = "الأغراض المجمّعة", ["Items rejected"] = "الأغراض المرفوضة", ["Estimated value of in-kind donations collected"] = "القيمة التقديرية للتبرعات العينية المجمّعة",
        ["Estimates: Tarahum AI finds each item's original new price in the UAE and values it for its condition. Electrical items count only once tested as working."] = "تقديرات: يجد ذكاء تراحم الاصطناعي السعر الأصلي الجديد لكل مادة في الإمارات ويقدّر قيمتها حسب حالتها. الأجهزة الكهربائية تُحتسب فقط بعد التأكد من أنها تعمل.",
        ["Arrived"] = "الوصول", ["Waiting"] = "الانتظار", ["Loading"] = "التحميل", ["Drive"] = "القيادة", ["Calls"] = "المكالمات",
        ["Contact"] = "رقم التواصل", ["Location"] = "الموقع", ["Outcome"] = "النتيجة", ["Value (estimate)"] = "القيمة (تقديرية)", ["Reason"] = "السبب",
        ["New"] = "جديد", ["Excellent"] = "ممتاز", ["Good"] = "جيد", ["Damaged"] = "تالف", ["TooOld"] = "قديم جداً", ["NotFitToDistribute"] = "غير مناسب", ["Other"] = "أخرى",
        ["NotAvailable"] = "غير متوفر", ["NotWorking"] = "لا يعمل", ["Works"] = "يعمل (تم الاختبار)", ["NotTested"] = "لم يُختبر (القيمة 0 حتى الاختبار)", ["Rescheduled"] = "أُعيدت جدولته", ["Cancelled"] = "ملغى", ["Pending"] = "مخطط", ["Day totals"] = "إجماليات اليوم",
        ["Unplanned stops"] = "توقفات غير مخططة", ["Fuel (estimate)"] = "الوقود (تقديري)",
    };

    // ------------------------------------------------------------------ the day's collection report (points 18, 19, 21)
    private static readonly Dictionary<string, string> EnName = new()
    {
        ["NotAvailable"] = "Not available", ["TooOld"] = "Too old", ["NotFitToDistribute"] = "Not suitable", ["NotWorking"] = "Not working",
        ["Works"] = "Works (tested)", ["NotTested"] = "Not tested (value 0 until tested)",
    };

    /// <summary>One report in English and Arabic together (agreed 20 Dec 2026): every label and every note in both languages.</summary>
    public async Task<string> DayHtmlAsync(Guid dayId, CancellationToken ct = default)
    {
        const bool ar = false;
        static string L(string en)
        {
            var e = EnName.GetValueOrDefault(en, en);
            return Ar.TryGetValue(en, out var a) ? $"{e} <span class=\"ar\" dir=\"rtl\" lang=\"ar\">/ {a}</span>" : e;
        }
        static string Both(string? en, string? arT) =>
            string.IsNullOrWhiteSpace(arT) || arT == en ? E(en) : $"{E(en)} <span class=\"ar\" dir=\"rtl\" lang=\"ar\">/ {E(arT)}</span>";
        var d = await db.FleetDays.AsNoTracking().FirstAsync(x => x.Id == dayId, ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var ids = new[] { d.DriverId, d.Helper1Id ?? Guid.Empty, d.Helper2Id ?? Guid.Empty };
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == d.Id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId)).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        var stops = await db.FleetStops.AsNoTracking().Where(s => s.DayId == d.Id && s.JobId == null).ToListAsync(ct);

        var sb = new StringBuilder();
        string a1, a2;
        var helpers = string.Join(", ", new[] { d.Helper1Id, d.Helper2Id }.Where(h => h is not null).Select(h => names.GetValueOrDefault(h!.Value)));
        var km = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc).Km;
        var collected = items.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count);
        var rejected = items.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count);
        var value = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
        if (!string.IsNullOrWhiteSpace(d.AiSummaryEn))
            sb.Append($"<div class=\"ainote\"><span class=\"aichip\">✦ Tarahum AI</span> <b>Summary</b> {E(d.AiSummaryEn)} <span class=\"ar\" dir=\"rtl\" lang=\"ar\">/ <b>ملخص</b> {E(d.AiSummaryAr)}</span></div>");
        static string Odo(string? st, double? km) => st switch
        {
            "Match" => "✦ Tarahum AI ✓", "Differs" => $"✦ Tarahum AI reads {km:N0}", "Suspicious" => "✦ Tarahum AI: photo of a screen?", _ => "",
        };
        a1 = Odo(d.AiStartStatus, d.AiStartKm); a2 = Odo(d.AiEndStatus, d.AiEndKm);
        sb.Append($"<table><tr><th>{L("Driver")}</th><td>{E(names.GetValueOrDefault(d.DriverId))}</td><th>{L("Helpers")}</th><td>{E(helpers)}</td></tr>");
        sb.Append($"<tr><th>{L("Vehicle")}</th><td>{E(v?.PlateNo)} {E(v?.Name)}</td><th>{L("Time out → in")}</th><td>{Local(d.StartUtc)} → {Local(d.EndUtc)}</td></tr>");
        sb.Append($"<tr><th>{L("Km")}</th><td>{d.StartOdometerKm:0} <small>{a1}</small> → {(d.EndOdometerKm is double en ? en.ToString("0") : "…")} <small>{a2}</small> ({km:0.#} km)</td><th>{L("Fuel (estimate)")}</th><td>{d.Litres:0.#} L · {d.FuelCostAed:0.00} AED</td></tr></table>");
        sb.Append("<div class=\"tiles\">");
        sb.Append($"<div class=\"tile\">{L("Stops")}<b>{jobs.Count(j => j.Status == FleetJobStatus.Collected)} / {jobs.Count}</b>{L("Collected")}</div>");
        sb.Append($"<div class=\"tile\">{L("Items collected")}<b>{collected}</b></div>");
        sb.Append($"<div class=\"tile\">{L("Items rejected")}<b>{rejected}</b></div>");
        sb.Append($"<div class=\"tile\">{L("Estimated value of in-kind donations collected")}<b>{Aed(value)} AED</b></div></div>");
        sb.Append($"<div class=\"note\">{L("Estimates: Tarahum AI finds each item's original new price in the UAE and values it for its condition. Electrical items count only once tested as working.")}</div>");
        if (items.Any(i => i.AiJson != null) || jobs.Any(j => j.OutcomeVoiceId != null))
            sb.Append("<div class=\"ainote\"><span class=\"aichip\">✦ Tarahum AI</span> Item types, counts, condition and values were read from the photos by Tarahum AI, and spoken notes were turned into text and translated by Tarahum AI. " +
                      "<span class=\"ar\" dir=\"rtl\" lang=\"ar\">/ قرأ ذكاء تراحم الاصطناعي أنواع الأغراض وأعدادها وحالتها وقيمها من الصور، وحوّل الملاحظات الصوتية إلى نص وترجمها.</span></div>");

        var n = 0;
        foreach (var j in jobs)
        {
            n++;
            var t = FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc);
            var mine = items.Where(i => i.JobId == j.Id).ToList();
            var noteHtml = string.IsNullOrWhiteSpace(j.OutcomeNote) ? "" : Both(j.OutcomeNote, j.OutcomeNoteAr);
            sb.Append($"<div class=\"stop\"><div class=\"h\"><span>{n}. {E(j.DonorName)}</span><span>{L(j.Status.ToString())}{(j.RejectReason != RejectReason.None ? " · " + L(j.RejectReason.ToString()) : "")}</span></div>");
            sb.Append($"<div>{L("Contact")}: <bdi dir=\"ltr\">{E(j.DonorPhone)}</bdi> · {L("Location")}: {E(j.Address)} {(j.ArrivedLat is double la ? $"({la:0.00000}, {j.ArrivedLng:0.00000})" : j.Lat is double pl ? $"({pl:0.00000}, {j.Lng:0.00000})" : "")}</div>");
            sb.Append($"<div>{L("Arrived")} {Local(j.ArrivedUtc)} · {L("Drive")} {Min(t.DriveMinutes)} · {L("Waiting")} {Min(t.WaitingMinutes)} · {L("Loading")} {Min(t.LoadingMinutes)} · {L("Calls")} {j.CallCount}</div>");
            if (noteHtml.Length > 0) sb.Append($"<div class=\"note\">{(j.OutcomeVoiceId != null ? "<span class=\"aichip\">✦ Tarahum AI</span> " : "")}{noteHtml}</div>");
            if (mine.Count > 0)
            {
                sb.Append("<div class=\"items\">");
                foreach (var i in mine)
                {
                    var img = i.PhotoPath is string pp && File.Exists(files.FullPath(pp)) ? $"<img src=\"data:image/jpeg;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(files.FullPath(pp), ct))}\">" : "";
                    var catHtml = Both(i.Category, i.CategoryAr);
                    var descHtml = Both(i.Description, i.DescriptionAr);
                    var cls = i.Condition == ItemCondition.Rejected ? " rej" : "";
                    var val = i.Condition == ItemCondition.Rejected ? $"{L("Reason")}: {L(i.RejectReason.ToString())}{(string.IsNullOrWhiteSpace(i.RejectNote) ? "" : " – " + Both(i.RejectNote, i.RejectNoteAr))}"
                        : $"{L("Value (estimate)")}: {Aed(FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed))} AED";
                    sb.Append($"<div class=\"item{cls}\">{img}<b>{i.Count} × {catHtml}</b>{(i.AiJson != null ? " <span class=\"aichip\">✦ Tarahum AI</span>" : "")}<br>{descHtml}{(i.Size is null ? "" : " · " + E(i.Size))}{(i.Brand is "Unknown" or null ? "" : " · " + E(i.Brand))}<br>{L(i.Condition.ToString())}{(i.AiScore is int sc ? $" ({sc}/100)" : "")}{(i.IsElectrical && i.WorkingStatus is string ws && i.Condition != ItemCondition.Rejected ? " · " + L(ws) : "")}{(i.NotWorkingFoundLater ? " · found not working after collection" : "")}<br>{val}</div>");
                }
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        if (stops.Count > 0)
            sb.Append($"<h2>{L("Unplanned stops")}</h2><table>{string.Join("", stops.OrderBy(s => s.FromUtc).Select(s => $"<tr><td>{Local(s.FromUtc)}–{Local(s.ToUtc)}</td><td class=\"n\">{Min(s.Minutes)}</td><td>{s.Lat:0.00000}, {s.Lng:0.00000}</td></tr>"))}</table>");

        var title = "Collection report / تقرير جمع التبرعات";
        var sub = $"{d.StartUtc.AddHours(4):dd MMM yyyy} · {v?.PlateNo} · {names.GetValueOrDefault(d.DriverId)}";
        return Shell(WebRoot, ar, title, sub, sb.ToString());
    }

    /// <summary>Tarahum AI's 2-3 sentence summary of the day, from the day's figures (one short request; skipped if the AI is off).</summary>
    private async Task SummariseWithAiAsync(Guid dayId, CancellationToken ct)
    {
        try
        {
            if (!await ai.VisionReadyAsync(ct)) return;
            var d = await db.FleetDays.FirstAsync(x => x.Id == dayId, ct);
            var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == dayId).ToListAsync(ct);
            var ids = jobs.Select(j => j.Id).ToList();
            var items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).ToListAsync(ct);
            var other = await db.FleetStops.AsNoTracking().Where(x => x.DayId == dayId && x.JobId == null).ToListAsync(ct);
            var facts = System.Text.Json.JsonSerializer.Serialize(new
            {
                hours = Math.Round(((d.EndUtc ?? DateTime.UtcNow) - d.StartUtc).TotalHours, 1),
                km = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc).Km,
                stops = jobs.Select(j => new { donor = j.DonorName, outcome = j.Status.ToString(), note = j.OutcomeNote,
                    waitingMin = FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc).WaitingMinutes }),
                items = items.GroupBy(i => new { i.Category, rejected = i.Condition == ItemCondition.Rejected })
                    .Select(g => new { g.Key.Category, g.Key.rejected, count = g.Sum(i => i.Count) }),
                valueAed = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
                stopsNotAtDonors = other.Select(o => new { minutes = Math.Round(o.Minutes) }),
                odometerCheck = new { outPhoto = d.AiStartStatus, inPhoto = d.AiEndStatus },
            });
            if (await ai.DaySummaryAsync(facts, ct) is (string en, string arT)) { d.AiSummaryEn = en; d.AiSummaryAr = arT; }
        }
        catch (Exception ex) { log.LogWarning(ex, "Tarahum AI day summary failed"); }
    }

    /// <summary>The day's one report, made (or made again after a change) automatically. Earlier copies are replaced,
    /// so there is always exactly one current report per working day.</summary>
    public async Task<FleetReport?> RefreshAsync(Guid dayId, CancellationToken ct = default)
    {
        try
        {
            var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == dayId, ct);
            if (d is null || d.Status != FleetDayStatus.Completed) return null;
            var old = await db.FleetReports.Where(r => r.DayId == dayId).ToListAsync(ct);
            foreach (var r in old) { try { if (File.Exists(r.Path)) File.Delete(r.Path); } catch { } }
            db.FleetReports.RemoveRange(old);
            await SummariseWithAiAsync(dayId, ct);
            await db.SaveChangesAsync(ct);
            return await SaveDayReportAsync(dayId, d.DriverId, ct);
        }
        catch (Exception ex) { log.LogWarning(ex, "Making the day report failed"); return null; }
    }

    /// <summary>Generates the day's report and saves it under date / vehicle / driver (point 19).</summary>
    public async Task<FleetReport> SaveDayReportAsync(Guid dayId, Guid byId, CancellationToken ct = default)
    {
        var d = await db.FleetDays.AsNoTracking().FirstAsync(x => x.Id == dayId, ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var driver = await db.Employees.AsNoTracking().Where(e => e.Id == d.DriverId).Select(e => e.FullName).FirstOrDefaultAsync(ct) ?? "driver";
        var html = await DayHtmlAsync(dayId, ct);
        var local = d.StartUtc.AddHours(4);
        var safe = string.Concat($"{local:yyyy-MM-dd} {v?.PlateNo} {driver} Collection report".Select(c => char.IsLetterOrDigit(c) || c is '-' or ' ' ? c : '_')).Trim();
        var dir = files.Under("reports", "collections", local.ToString("yyyy"), local.ToString("MM"));
        Directory.CreateDirectory(dir);
        var htmlPath = Path.Combine(dir, safe + ".html");
        await File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8, ct);
        var pdfPath = Path.Combine(dir, safe + ".pdf");
        var isPdf = await PrintPdfAsync(htmlPath, pdfPath, ct);
        var rep = new FleetReport { DayId = dayId, Language = "both", Path = isPdf ? pdfPath : htmlPath, IsPdf = isPdf, ByEmployeeId = byId };
        db.FleetReports.Add(rep);
        await db.SaveChangesAsync(ct);
        return rep;
    }

    /// <summary>Prints an HTML file to PDF with Microsoft Edge or Google Chrome in the background. False when neither is installed.</summary>
    public async Task<bool> PrintPdfAsync(string htmlPath, string pdfPath, CancellationToken ct = default)
    {
        var candidates = new[]
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            "/usr/bin/chromium", "/usr/bin/google-chrome", "/usr/bin/microsoft-edge",
        };
        var exe = candidates.FirstOrDefault(File.Exists);
        if (exe is null) return false;
        try
        {
            var userDir = files.Under("reports", ".browser");
            Directory.CreateDirectory(userDir);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer", $"--user-data-dir={userDir}",
                         $"--print-to-pdf={pdfPath}", new Uri(htmlPath).AbsoluteUri })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            await p.WaitForExitAsync(cts.Token);
            return File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 1000;
        }
        catch (Exception ex) { log.LogWarning(ex, "Printing the report to PDF failed"); return false; }
    }

    // ------------------------------------------------------------------ reports over time (point 20)
    public record Filter(DateOnly From, DateOnly To, Guid? VehicleId, Guid? DriverId, string? Area);

    private async Task<(List<FleetJob> Jobs, List<FleetItem> Items)> LoadAsync(Filter f, CancellationToken ct)
    {
        var q = db.FleetJobs.AsNoTracking().Where(j => j.Date >= f.From && j.Date <= f.To && j.Status != FleetJobStatus.Pending);
        if (f.VehicleId is Guid vid) q = q.Where(j => j.VehicleId == vid);
        if (f.DriverId is Guid drv) q = q.Where(j => j.DriverId == drv);
        if (!string.IsNullOrWhiteSpace(f.Area)) q = q.Where(j => j.Address != null && j.Address.Contains(f.Area));
        var jobs = await q.ToListAsync(ct);
        var ids = jobs.Select(j => j.Id).ToList();
        var items = ids.Count == 0 ? new List<FleetItem>() : await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).ToListAsync(ct);
        return (jobs, items);
    }

    private static string DonorOf(FleetJob j) => FleetCalc.DonorKey(j.DonorPhone, j.DonorName) ?? j.DonorName;

    public async Task<object> SummaryAsync(Filter f, CancellationToken ct = default)
    {
        var (jobs, items) = await LoadAsync(f, ct);
        var good = items.Where(i => i.Condition != ItemCondition.Rejected).ToList();
        var byDonor = jobs.GroupBy(DonorOf).Select(g =>
        {
            var jid = g.Select(j => j.Id).ToHashSet();
            var mine = good.Where(i => jid.Contains(i.JobId)).ToList();
            var last = g.OrderByDescending(j => j.Date).First();
            return new
            {
                donor = last.DonorName, phone = last.DonorPhone, visits = g.Count(), collections = g.Count(j => j.Status == FleetJobStatus.Collected),
                items = mine.Sum(i => i.Count), valueLowAed = mine.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
            };
        }).ToList();
        var byType = good.GroupBy(i => i.Category.Trim().ToLowerInvariant()).Select(g => new
        {
            category = g.First().Category, categoryAr = g.First().CategoryAr, count = g.Sum(i => i.Count),
            donors = g.Select(i => DonorOf(jobs.First(j => j.Id == i.JobId))).Distinct().Count(),
            valueLowAed = g.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
        }).OrderByDescending(x => x.count).ToList();
        var total = good.Sum(i => i.Count);
        return new
        {
            from = f.From.ToString("yyyy-MM-dd"), to = f.To.ToString("yyyy-MM-dd"),
            title = "Estimated value of in-kind donations collected",
            valueNote = "Values are estimates at the low end of typical UAE second-hand prices for each item's condition.",
            stops = jobs.Count, collections = jobs.Count(j => j.Status == FleetJobStatus.Collected),
            locations = jobs.Select(j => (j.ArrivedLat ?? j.Lat, j.ArrivedLng ?? j.Lng)).Where(p => p.Item1 is not null).Select(p => new { lat = p.Item1, lng = p.Item2 }).Distinct().ToList(),
            areas = jobs.Where(j => !string.IsNullOrWhiteSpace(j.Address)).GroupBy(j => j.Address!.Split(',').Last().Trim()).Select(g => new { area = g.Key, stops = g.Count() })
                .OrderByDescending(x => x.stops).Take(20).ToList(),
            itemsCollected = total, itemsRejected = items.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count),
            valueLowAed = good.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
            byType = byType.Select(t => new { t.category, t.categoryAr, t.count, t.donors, t.valueLowAed, sharePct = total > 0 ? Math.Round(100.0 * t.count / total, 1) : 0 }),
            topDonors = byDonor.OrderByDescending(x => x.valueLowAed).ThenByDescending(x => x.items).Take(10),
            regularDonors = byDonor.Where(x => x.collections >= 2).OrderByDescending(x => x.collections).Take(20),
        };
    }

    /// <summary>Rejected items by reason, item type, donor and date (point 20).</summary>
    public async Task<object> RejectedAsync(Filter f, CancellationToken ct = default)
    {
        var (jobs, items) = await LoadAsync(f, ct);
        var rej = items.Where(i => i.Condition == ItemCondition.Rejected).ToList();
        var jobOf = jobs.ToDictionary(j => j.Id);
        return new
        {
            total = rej.Sum(i => i.Count),
            byReason = rej.GroupBy(i => i.RejectReason).Select(g => new { reason = g.Key.ToString(), count = g.Sum(i => i.Count) }).OrderByDescending(x => x.count),
            byType = rej.GroupBy(i => i.Category.Trim().ToLowerInvariant()).Select(g => new { category = g.First().Category, categoryAr = g.First().CategoryAr, count = g.Sum(i => i.Count) }).OrderByDescending(x => x.count),
            byDonor = rej.GroupBy(i => DonorOf(jobOf[i.JobId])).Select(g => new { donor = jobOf[g.First().JobId].DonorName, count = g.Sum(i => i.Count) }).OrderByDescending(x => x.count).Take(20),
            rows = rej.OrderByDescending(i => jobOf[i.JobId].Date).Take(500).Select(i => new
            {
                i.Id, date = jobOf[i.JobId].Date.ToString("yyyy-MM-dd"), donor = jobOf[i.JobId].DonorName, i.Category, i.CategoryAr, i.Description, i.Count,
                reason = i.RejectReason.ToString(), i.RejectNote, i.RejectNoteAr, hasPhoto = i.PhotoPath != null, i.AiScore,
            }),
        };
    }
}
