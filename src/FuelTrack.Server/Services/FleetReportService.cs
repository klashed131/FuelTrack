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

public partial class FleetReportService(AppDbContext db, FileStorage files, IWebHostEnvironment env, ILogger<FleetReportService> log, AiService ai)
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
.print { position: fixed; bottom: 14px; inset-inline-start: 14px; padding: 9px 16px; background: #0b3a78; color: #fff; border: 0; border-radius: 10px; cursor: pointer; font: 600 13px/1.2 system-ui, sans-serif; box-shadow: 0 6px 16px rgba(11,58,120,.3); z-index: 5; }   /* v0.17.28: bottom corner, away from the logo */
@media print { .print { display: none; } }
</style></head>
<body>
{{(emblem.Length > 0 ? $"<img class=\"wm\" src=\"{emblem}\" alt=\"\">" : "")}}
<button class="print" onclick="window.print()" id="ftPrint">{{(ar ? "طباعة / حفظ PDF" : "Print / Save as PDF · طباعة / حفظ PDF")}}</button><script>try{if(window.self!==window.top)document.getElementById('ftPrint').remove()}catch(e){}</script>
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

    // ------------------------------------------------------------------ v0.13.26: the day report, redesigned (agreed 21 Dec 2026)
    // One language at a time (English or Arabic, right to left), a clear page: headline numbers, a short plain summary with
    // what needs checking, one table per donor (photo, item, quantity, condition, value, donor total), the other donors in one
    // short table. Photos are shrunk inside the page before printing, so the PDF is small (about 1-3 MB instead of 25 MB).
    private static readonly Dictionary<string, string> Ar2 = new()
    {
        ["Collection report"] = "تقرير جمع التبرعات", ["Time out – in"] = "وقت الخروج – العودة", ["Distance"] = "المسافة",
        ["Donors collected"] = "متبرعون تم الجمع منهم", ["Items"] = "الأغراض", ["rejected"] = "مرفوض", ["Estimated value"] = "القيمة التقديرية",
        ["Driver"] = "السائق", ["Helpers"] = "المساعدون", ["Vehicle"] = "المركبة", ["Odometer"] = "العداد", ["Fuel (estimate)"] = "الوقود (تقديري)",
        ["To check"] = "للمراجعة", ["Photo"] = "الصورة", ["Item"] = "المادة", ["Qty"] = "العدد", ["Condition"] = "الحالة", ["Value AED"] = "القيمة (درهم)",
        ["Donor total"] = "إجمالي المتبرع", ["Arrived"] = "الوصول", ["waiting"] = "انتظار", ["loading"] = "تحميل", ["calls"] = "مكالمات",
        ["Driver's note"] = "ملاحظة السائق", ["Other donors"] = "متبرعون آخرون", ["Donor"] = "المتبرع", ["Outcome"] = "النتيجة", ["Note"] = "ملاحظة",
        ["Unexplained stops (10 min or more, van not moving)"] = "توقفات غير مبررة (10 دقائق أو أكثر دون حركة)", ["From – to"] = "من – إلى", ["Minutes"] = "الدقائق", ["Place"] = "المكان",
        ["New"] = "جديد", ["Excellent"] = "ممتاز", ["Good"] = "جيد", ["Rejected"] = "مرفوض", ["works"] = "يعمل", ["not tested yet"] = "لم يُختبر بعد",
        ["not working"] = "لا يعمل", ["Damaged"] = "تالف", ["TooOld"] = "قديم جداً", ["NotFitToDistribute"] = "غير مناسب للتوزيع", ["Other"] = "سبب آخر",
        ["NotWorking"] = "لا يعمل", ["Collected"] = "تم الجمع", ["NotAvailable"] = "غير متوفر", ["Rescheduled"] = "أُعيدت جدولته", ["Cancelled"] = "ملغى",
        ["Pending"] = "لم تتم الزيارة", ["Arrived_status"] = "في الموقع", ["Loading_status"] = "قيد التحميل", ["same photo"] = "نفس الصورة",
        ["Values are estimates: Tarahum AI finds each item's new price in the UAE and values it for its condition. Electrical items count only once tested as working."] =
            "القيم تقديرية: يحدد ذكاء تراحم سعر كل مادة جديدة في الإمارات ويقدّر قيمتها حسب حالتها. تُحتسب الأجهزة الكهربائية فقط بعد التأكد من أنها تعمل.",
        ["Item names, conditions and values were read from the photos by Tarahum AI."] = "قرأ ذكاء تراحم أسماء الأغراض وحالتها وقيمها من الصور.",
        ["out"] = "الخروج", ["in"] = "العودة", ["not yet"] = "لم تتم بعد",
    };

    private static readonly Dictionary<string, string> En2 = new()
    {
        ["TooOld"] = "Too old", ["NotFitToDistribute"] = "Not suitable to give", ["NotWorking"] = "Not working", ["Other"] = "Other reason",
        ["NotAvailable"] = "Not available", ["Pending"] = "Not visited", ["Arrived_status"] = "At the donor", ["Loading_status"] = "Loading",
    };

    /// <summary>The day's collection report as a page, in English ("en") or Arabic ("ar").</summary>
    public async Task<string> DayHtmlAsync(Guid dayId, CancellationToken ct = default, string lang = "en")
    {
        var ar = lang == "ar";
        string L(string en) => ar ? Ar2.GetValueOrDefault(en, En2.GetValueOrDefault(en, en)) : En2.GetValueOrDefault(en, en);
        string Pick(string? en, string? arT) => ar && !string.IsNullOrWhiteSpace(arT) ? arT! : en ?? "";
        string Num(double v, string f = "N0") => v.ToString(f, CultureInfo.InvariantCulture);
        string Dur(double? m) => m is not double v ? "—" : ar ? (v >= 60 ? $"{(int)v / 60} س {(int)v % 60} د" : $"{v:0} د") : (v >= 60 ? $"{(int)v / 60} h {(int)v % 60:00} min" : $"{v:0} min");

        var d = await db.FleetDays.AsNoTracking().FirstAsync(x => x.Id == dayId, ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var ids = new[] { d.DriverId, d.Helper1Id ?? Guid.Empty, d.Helper2Id ?? Guid.Empty };
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == d.Id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId)).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        var other = await db.FleetStops.AsNoTracking().Where(s => s.DayId == d.Id && s.Unexplained).OrderBy(s => s.FromUtc).ToListAsync(ct);

        var helpers = string.Join(", ", new[] { d.Helper1Id, d.Helper2Id }.Where(h => h is not null).Select(h => names.GetValueOrDefault(h!.Value)));
        var dk = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm);
        var good = items.Where(i => i.Condition != ItemCondition.Rejected).ToList();
        var collected = good.Sum(i => i.Count);
        var rejected = items.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count);
        var value = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
        var done = jobs.Where(j => j.Status == FleetJobStatus.Collected).ToList();
        var notDone = jobs.Where(j => j.Status != FleetJobStatus.Collected).ToList();
        var total = ((d.EndUtc ?? DateTime.UtcNow) - d.StartUtc).TotalMinutes;
        var untested = good.Where(i => i.IsElectrical && i.WorkingStatus is null or "NotTested").Sum(i => i.Count);
        var unloads = await db.FleetUnloads.AsNoTracking().Where(u => u.DayId == d.Id && u.CancelledUtc == null && u.DoneUtc != null).OrderBy(u => u.StartUtc).ToListAsync(ct);   // v0.14.4

        // a plain, short summary written from the figures (always right, never wordy)
        var sum = new StringBuilder();
        if (ar)
        {
            sum.Append($"تم الجمع من {done.Count} من أصل {jobs.Count} متبرعين خلال {Dur(total)} وبمسافة {Num(dk.Km, "0.#")} كم، ")
               .Append($"وجُمعت {collected} مادة بقيمة تقديرية {Aed(value)} درهم.");
            var resch = notDone.Count(j => j.Status == FleetJobStatus.Rescheduled); var rej = notDone.Count(j => j.Status == FleetJobStatus.Rejected);
            if (resch + rej > 0) sum.Append($" {(resch > 0 ? $"أُعيدت جدولة {resch}" : "")}{(resch > 0 && rej > 0 ? " و" : "")}{(rej > 0 ? $"رُفض {rej}" : "")}.");
            if (unloads.Count > 0) sum.Append($" عادت المركبة إلى المكتب للتفريغ {unloads.Count} مرة ({Num(unloads.Sum(u => u.ActualKm ?? u.PlannedKm ?? 0), "0.#")} كم، {Dur(unloads.Sum(u => (u.DoneUtc!.Value - u.StartUtc).TotalMinutes))}).");
        }
        else
        {
            sum.Append($"{done.Count} of {jobs.Count} donor{(jobs.Count == 1 ? "" : "s")} collected in {Dur(total)} over {Num(dk.Km, "0.#")} km: ")
               .Append($"{collected} item{(collected == 1 ? "" : "s")}, estimated at {Aed(value)} AED.");
            var resch = notDone.Count(j => j.Status == FleetJobStatus.Rescheduled); var rej = notDone.Count(j => j.Status == FleetJobStatus.Rejected);
            var parts = new List<string>();
            if (resch > 0) parts.Add($"{resch} rescheduled"); if (rej > 0) parts.Add($"{rej} rejected");
            var na = notDone.Count(j => j.Status is FleetJobStatus.NotAvailable or FleetJobStatus.Cancelled); if (na > 0) parts.Add($"{na} not available or cancelled");
            if (parts.Count > 0) sum.Append(" Other visits: ").Append(string.Join(", ", parts)).Append('.');
            if (unloads.Count > 0) sum.Append($" Went back to the office to unload {unloads.Count} time{(unloads.Count == 1 ? "" : "s")} ({Num(unloads.Sum(u => u.ActualKm ?? u.PlannedKm ?? 0), "0.#")} km, {Dur(unloads.Sum(u => (u.DoneUtc!.Value - u.StartUtc).TotalMinutes))}).");
        }
        var checks = new List<string>();
        if (dk.OdometerOk == false || d.AiStartStatus is "Suspicious" or "Differs" || d.AiEndStatus is "Suspicious" or "Differs")
            checks.Add(ar ? "قراءة العداد تحتاج إلى مراجعة الصورة" : "odometer reading – check the photo");
        if (untested > 0) checks.Add(ar ? $"{untested} جهاز لم يُختبر بعد (قيمته 0 حتى الاختبار)" : $"{untested} electrical item{(untested == 1 ? "" : "s")} not tested yet (value 0 until tested)");
        if (other.Count > 0) checks.Add(ar ? $"{other.Count} توقف غير مبرر ({Dur(other.Sum(o => o.Minutes))})" : $"{other.Count} unexplained stop{(other.Count == 1 ? "" : "s")} ({Dur(other.Sum(o => o.Minutes))})");

        var sb = new StringBuilder();
        string Tile(string label, string val, string? sub = null, bool hi = false) =>
            $"<div class=\"tile{(hi ? " hi" : "")}\"><div class=\"tl\">{E(label)}</div><div class=\"tv\">{val}</div>{(sub is null ? "" : $"<div class=\"ts\">{sub}</div>")}</div>";
        sb.Append("<div class=\"tiles\">");
        sb.Append(Tile(L("Time out – in"), $"{Local(d.StartUtc)} – {(d.EndUtc is null ? "…" : Local(d.EndUtc))}", E(Dur(total))));
        sb.Append(Tile(L("Distance"), $"{Num(dk.Km, "0.#")} {(ar ? "كم" : "km")}",
            $"{E(L("Odometer"))} <bdi dir=\"ltr\">{Num(d.StartOdometerKm)} → {(d.EndOdometerKm is double en ? Num(en) : "…")}</bdi>"));
        sb.Append(Tile(L("Donors collected"), $"{done.Count} / {jobs.Count}"));
        sb.Append(Tile(L("Items"), collected.ToString(CultureInfo.InvariantCulture), rejected > 0 ? $"{rejected} {E(L("rejected"))}" : null));
        sb.Append(Tile(L("Estimated value"), $"{Aed(value)} <small>{(ar ? "درهم" : "AED")}</small>", null, true));
        sb.Append("</div>");
        sb.Append($"<p class=\"sum\">{E(sum.ToString())}</p>");
        if (checks.Count > 0) sb.Append($"<div class=\"check\"><b>{E(L("To check"))}:</b> {E(string.Join(" · ", checks))}</div>");
        sb.Append($"<table class=\"crew\"><tr><th>{E(L("Driver"))}</th><td>{E(names.GetValueOrDefault(d.DriverId))}</td><th>{E(L("Helpers"))}</th><td>{E(helpers == "" ? "—" : helpers)}</td></tr>")
          .Append($"<tr><th>{E(L("Vehicle"))}</th><td><bdi>{E(v?.PlateNo)}</bdi> {E(v?.Name)}</td><th>{E(L("Fuel (estimate)"))}</th><td>{d.Litres:0.#} L · {d.FuelCostAed:0.00} {(ar ? "درهم" : "AED")}</td></tr></table>");

        var n = 0;
        foreach (var j in done)
        {
            n++;
            var t = FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc);
            var area = string.IsNullOrWhiteSpace(j.Address) ? "" : " · " + E(j.Address!.Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0 && !char.IsDigit(x[0])) ?? j.Address);
            sb.Append($"<div class=\"donor\"><h2>{n}. {E(j.DonorName)}<span>{area} · {E(L("Arrived"))} {Local(j.ArrivedUtc)} · {E(L("waiting"))} {E(Dur(t.WaitingMinutes))} · {E(L("loading"))} {E(Dur(t.LoadingMinutes))}</span></h2>");
            var note = Pick(j.OutcomeNote, j.OutcomeNoteAr);
            if (!string.IsNullOrWhiteSpace(note)) sb.Append($"<div class=\"note\"><b>{E(L("Driver's note"))}:</b> {E(note)}</div>");
            var mine = items.Where(i => i.JobId == j.Id).ToList();
            if (mine.Count > 0)
            {
                sb.Append($"<table class=\"items\"><thead><tr><th style=\"width:13%\">{E(L("Photo"))}</th><th style=\"width:39%\">{E(L("Item"))}</th><th class=\"n\" style=\"width:8%\">{E(L("Qty"))}</th><th style=\"width:24%\">{E(L("Condition"))}</th><th class=\"n\" style=\"width:16%\">{E(L("Value AED"))}</th></tr></thead><tbody>");
                var shown = new HashSet<Guid>();
                foreach (var i in mine)
                {
                    string img;
                    // the photo appears once: later items cut from the same photo say so (only when the photo really was shown)
                    // v0.15.2: an item cut out of a shared photo gets its own picture
                    if (i.PhotoPath is string pp && Thumbnails.ParseBox(i.CropBox) is not null && File.Exists(files.FullPath(pp))
                        && Thumbnails.ItemImage(files.FullPath(pp), i.CropBox, false) is var cp && cp != files.FullPath(pp))
                        img = $"<img class=\"ph\" src=\"data:image/jpeg;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(cp, ct))}\" alt=\"\">";
                    else if (i.PhotoPath is string pp2 && !shown.Contains(i.PhotoId) && File.Exists(files.FullPath(pp2)))
                    {
                        shown.Add(i.PhotoId);
                        img = $"<img class=\"ph\" src=\"data:image/jpeg;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(files.FullPath(pp2), ct))}\" alt=\"\">";
                    }
                    else img = i.PhotoPath is not null && shown.Contains(i.PhotoId) ? $"<span class=\"same\">{E(L("same photo"))}</span>" : "";
                    var name = Pick(i.Category, i.CategoryAr);
                    var desc = Pick(i.Description, i.DescriptionAr);
                    if (desc.StartsWith("Closest match:", StringComparison.OrdinalIgnoreCase)) desc = desc["Closest match:".Length..].Trim();
                    var brand = i.Brand is null or "Unknown" ? "" : i.Brand;
                    var detail = string.Join(" · ", new[] { desc, i.Size ?? "" }.Where(x => x.Length > 0 && !string.Equals(x, name, StringComparison.OrdinalIgnoreCase)));
                    string cond;
                    if (i.Condition == ItemCondition.Rejected)
                        cond = $"<span class=\"bad\">{E(L("Rejected"))}</span><div class=\"sm\">{E(L(i.RejectReason.ToString()))}{(string.IsNullOrWhiteSpace(i.RejectNote) ? "" : " – " + E(Pick(i.RejectNote, i.RejectNoteAr)))}</div>";
                    else
                    {
                        var work = !i.IsElectrical ? "" : i.WorkingStatus == "Works" ? L("works") : i.WorkingStatus == "NotWorking" ? L("not working") : L("not tested yet");
                        cond = $"{E(L(i.Condition.ToString()))}{(work == "" ? "" : $" · <span class=\"{(i.WorkingStatus == "Works" ? "ok" : "warn")}\">{E(work)}</span>")}";
                    }
                    var val = i.Condition == ItemCondition.Rejected ? "—" : Aed(FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
                    sb.Append($"<tr><td>{img}</td><td><b>{E(name)}</b>{(brand.Length > 0 ? $" <span class=\"brand\">{E(brand)}</span>" : "")}{(detail.Length > 0 ? $"<div class=\"sm\">{E(detail)}</div>" : "")}</td><td class=\"n\">{i.Count}</td><td>{cond}</td><td class=\"n\">{val}</td></tr>");
                }
                var dv = mine.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
                sb.Append($"</tbody><tfoot><tr><td></td><td>{E(L("Donor total"))}</td><td class=\"n\">{mine.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count)}</td><td></td><td class=\"n\">{Aed(dv)}</td></tr></tfoot></table>");
            }
            sb.Append("</div>");
        }
        if (notDone.Count > 0)
        {
            sb.Append($"<h2 class=\"sec\">{E(L("Other donors"))}</h2><table class=\"plain\"><thead><tr><th style=\"width:30%\">{E(L("Donor"))}</th><th style=\"width:22%\">{E(L("Outcome"))}</th><th style=\"width:48%\">{E(L("Note"))}</th></tr></thead><tbody>");
            foreach (var j in notDone)
            {
                var st = j.Status is FleetJobStatus.Arrived ? "Arrived_status" : j.Status is FleetJobStatus.Loading ? "Loading_status" : j.Status.ToString();
                var why = j.RejectReason != RejectReason.None ? L(j.RejectReason.ToString()) : "";
                var note = Pick(j.OutcomeNote, j.OutcomeNoteAr);
                sb.Append($"<tr><td><b>{E(j.DonorName)}</b></td><td>{E(L(st))}</td><td>{E(string.Join(" – ", new[] { why, note }.Where(x => !string.IsNullOrWhiteSpace(x))))}</td></tr>");
            }
            sb.Append("</tbody></table>");
        }
        if (other.Count > 0)
        {
            sb.Append($"<h2 class=\"sec\">{E(L("Unexplained stops (10 min or more, van not moving)"))}</h2><table class=\"plain\"><thead><tr><th style=\"width:30%\">{E(L("From – to"))}</th><th style=\"width:20%\">{E(L("Minutes"))}</th><th style=\"width:50%\">{E(L("Place"))}</th></tr></thead><tbody>");
            foreach (var s in other)
                sb.Append($"<tr><td><bdi dir=\"ltr\">{Local(s.FromUtc)} – {Local(s.ToUtc)}</bdi></td><td>{E(Dur(s.Minutes))}</td><td><a href=\"https://www.google.com/maps?q={s.Lat.ToString(CultureInfo.InvariantCulture)},{s.Lng.ToString(CultureInfo.InvariantCulture)}\"><bdi dir=\"ltr\">{s.Lat:0.0000}, {s.Lng:0.0000}</bdi></a></td></tr>");
            sb.Append("</tbody></table>");
        }
        sb.Append($"<div class=\"fine\">{E(L("Values are estimates: Tarahum AI finds each item's new price in the UAE and values it for its condition. Electrical items count only once tested as working."))}");
        if (items.Any(i => i.AiJson != null)) sb.Append($" {E(L("Item names, conditions and values were read from the photos by Tarahum AI."))}");
        sb.Append("</div>");

        var local = d.StartUtc.AddHours(4);
        var dateText = ar ? local.ToString("dddd d MMMM yyyy", new CultureInfo("ar-AE")) : local.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);
        var sub = $"{dateText} · {v?.PlateNo} · {names.GetValueOrDefault(d.DriverId)}";
        return Shell2(WebRoot, ar, L("Collection report"), sub, sb.ToString());
    }

    /// <summary>The page around the day report (Option C look: white, indigo, clear tables). Logo top right, watermark in the middle.</summary>
    public static string Shell2(string webRoot, bool ar, string title, string subtitle, string body)
    {
        static string DataUri(string root, string rel) { var p = Path.Combine(root, rel); return File.Exists(p) ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(p)) : ""; }
        var logo = DataUri(webRoot, "img/logo.png");
        var emblem = DataUri(webRoot, "img/emblem.png");
        return $$"""
<!DOCTYPE html>
<html lang="{{(ar ? "ar" : "en")}}" dir="{{(ar ? "rtl" : "ltr")}}" translate="no" class="notranslate">
<head><meta charset="utf-8"><title>{{E(title)}} · {{E(subtitle)}}</title>
<style>
@page { size: A4; margin: 12mm 12mm 14mm; }
* { box-sizing: border-box; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
body { font-family: "Segoe UI", {{(ar ? "\"Noto Naskh Arabic\", \"Segoe UI\"," : "")}} Arial, sans-serif; color: #0F172A; font-size: 10pt; line-height: 1.45; margin: 0; padding: 0 2px; }
.wm { position: fixed; top: 50%; left: 50%; width: 55%; transform: translate(-50%, -50%); opacity: .06; z-index: -1; }
@media screen { html { background: #EEF1F6; } body { max-width: 780px; margin: 18px auto; background: #fff; padding: 30px 34px 26px; border-radius: 14px; box-shadow: 0 10px 30px -12px rgba(15,23,42,.25); position: relative; isolation: isolate; } }
.head { display: flex; direction: ltr; flex-direction: row-reverse; align-items: center; justify-content: space-between; gap: 16px; padding-bottom: 10px; border-bottom: 3px solid #4F46E5; margin-bottom: 12px; }
.head img { height: 54px; }
.head .t { direction: {{(ar ? "rtl" : "ltr")}}; text-align: start; }
h1 { font-size: 17pt; margin: 0; font-weight: 800; }
.subt { color: #64748B; font-size: 9.5pt; margin-top: 2px; }
.tiles { display: grid; grid-template-columns: repeat(5, 1fr); gap: 7px; margin: 4px 0 10px; }
.tile { background: #F8FAFC; border: 1px solid #E2E8F0; border-radius: 9px; padding: 7px 9px; }
.tile.hi { background: #EEF2FF; border-color: #C7D2FE; }
.tl { font-size: 8pt; color: #64748B; }
.tv { font-size: 13pt; font-weight: 800; margin-top: 1px; }
.tile.hi .tv { color: #3730A3; }
.ts { font-size: 7.8pt; color: #64748B; }
.sum { margin: 0 0 6px; font-size: 10pt; }
.check { background: #FFF7ED; border: 1px solid #FED7AA; color: #9A3412; border-radius: 8px; padding: 6px 10px; font-size: 9pt; margin-bottom: 8px; }
table { width: 100%; border-collapse: collapse; font-size: 9pt; }
.crew { margin: 6px 0 12px; }
.crew th { text-align: start; color: #64748B; font-weight: 600; width: 13%; padding: 3px 6px 3px 0; white-space: nowrap; }
.crew td { padding: 3px 14px 3px 0; width: 37%; }
.donor { margin-top: 12px; }
h2 { font-size: 11.5pt; margin: 0 0 4px; font-weight: 800; page-break-after: avoid; }
h2 span { font-size: 8.5pt; font-weight: 400; color: #64748B; }
h2.sec { margin-top: 14px; }
.note { font-size: 8.8pt; color: #334155; background: #F8FAFC; border-radius: 6px; padding: 4px 8px; margin-bottom: 5px; }
.items th, .plain th { text-align: start; color: #64748B; font-weight: 600; font-size: 8pt; padding: 5px 6px; border-bottom: 1.5px solid #CBD5E1; }
.items td, .plain td { padding: 5px 6px; border-bottom: 1px solid #EEF1F6; vertical-align: middle; }
.items tr { page-break-inside: avoid; }
.items tfoot td { border-top: 1.5px solid #0F172A; border-bottom: none; font-weight: 800; }
th.n, td.n { text-align: end; white-space: nowrap; }
.ph { width: 74px; height: 56px; object-fit: cover; border-radius: 6px; display: block; }
.same { font-size: 7.5pt; color: #94A3B8; }
.sm { font-size: 8pt; color: #64748B; }
.brand { font-size: 7.5pt; color: #3730A3; background: #EEF2FF; border-radius: 8px; padding: 0 6px; }
.ok { color: #15803D; } .warn { color: #C2410C; } .bad { color: #B91C1C; font-weight: 700; }
.fine { margin-top: 14px; font-size: 7.8pt; color: #64748B; }
.foot { margin-top: 8px; font-size: 7.5pt; color: #94A3B8; border-top: 1px solid #E2E8F0; padding-top: 5px; }
a { color: #4338CA; text-decoration: none; }
</style></head>
<body>
{{(emblem.Length > 0 ? $"<img class=\"wm\" src=\"{emblem}\" alt=\"\">" : "")}}
<div class="head">{{(logo.Length > 0 ? $"<img src=\"{logo}\" alt=\"Tarahum\">" : "<b>Tarahum Charity Foundation</b>")}}<div class="t"><h1>{{E(title)}}</h1><div class="subt">{{E(subtitle)}}</div></div></div>
{{body}}
<div class="foot">{{(ar ? "مؤسسة تراحم الخيرية · تراحم لوجستيكس · © فراز مولا، جميع الحقوق محفوظة" : "Tarahum Charity Foundation · Tarahum Logistics · © Faraz Moula, all rights reserved")}}</div>
<script>
// shrink every item photo inside the page before it is printed, so the PDF stays small
document.querySelectorAll('img.ph').forEach(function (im) {
  function go() { try { var c = document.createElement('canvas'), w = 300, h = Math.round(w * im.naturalHeight / Math.max(1, im.naturalWidth));
    c.width = w; c.height = h; c.getContext('2d').drawImage(im, 0, 0, w, h); im.src = c.toDataURL('image/jpeg', 0.72); } catch (e) {} }
  if (im.complete && im.naturalWidth > 320) go(); else im.addEventListener('load', function once() { im.removeEventListener('load', once); if (im.naturalWidth > 320) go(); });
});
</script>
</body></html>
""";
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
            var other = await db.FleetStops.AsNoTracking().Where(x => x.DayId == dayId && x.Unexplained).ToListAsync(ct);
            var facts = System.Text.Json.JsonSerializer.Serialize(new
            {
                hours = Math.Round(((d.EndUtc ?? DateTime.UtcNow) - d.StartUtc).TotalHours, 1),
                km = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km,
                stops = jobs.Select(j => new { donor = j.DonorName, outcome = j.Status.ToString(), note = j.OutcomeNote,
                    waitingMin = FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc).WaitingMinutes }),
                items = items.GroupBy(i => new { Canon(i).En, rejected = i.Condition == ItemCondition.Rejected })
                    .Select(g => new { Category = g.Key.En, g.Key.rejected, count = g.Sum(i => i.Count) }),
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
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> later = new();
    /// <summary>v0.15.2: an item changed on a finished day: the day report is made again in the background, once, 20 seconds
    /// after the last change (before, every click waited for Tarahum AI's summary and the whole report).</summary>
    public static void RefreshLater(IServiceScopeFactory scopes, Guid dayId)
    {
        var due = DateTime.UtcNow.AddSeconds(20);
        var first = !later.ContainsKey(dayId);
        later[dayId] = due;
        if (!first) return;
        _ = Task.Run(async () =>
        {
            try
            {
                while (later.TryGetValue(dayId, out var at) && at > DateTime.UtcNow) await Task.Delay(at - DateTime.UtcNow + TimeSpan.FromMilliseconds(200));
                later.TryRemove(dayId, out _);
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<FleetReportService>().RefreshAsync(dayId);
            }
            catch { later.TryRemove(dayId, out _); }
        });
    }

    public async Task<FleetReport?> RefreshAsync(Guid dayId, CancellationToken ct = default, string lang = "en")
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
            return await SaveDayReportAsync(dayId, d.DriverId, ct, lang);
        }
        catch (Exception ex) { log.LogWarning(ex, "Making the day report failed"); return null; }
    }

    /// <summary>Generates the day's report and saves it under date / vehicle / driver (point 19).</summary>
    public async Task<FleetReport> SaveDayReportAsync(Guid dayId, Guid byId, CancellationToken ct = default, string lang = "en")
    {
        var d = await db.FleetDays.AsNoTracking().FirstAsync(x => x.Id == dayId, ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var driver = await db.Employees.AsNoTracking().Where(e => e.Id == d.DriverId).Select(e => e.FullName).FirstOrDefaultAsync(ct) ?? "driver";
        var html = await DayHtmlAsync(dayId, ct, lang);
        var local = d.StartUtc.AddHours(4);
        var safe = string.Concat($"{local:yyyy-MM-dd} {v?.PlateNo} {driver} Collection report {lang}".Select(c => char.IsLetterOrDigit(c) || c is '-' or ' ' ? c : '_')).Trim();
        var dir = files.Under("reports", "collections", local.ToString("yyyy"), local.ToString("MM"));
        Directory.CreateDirectory(dir);
        var htmlPath = Path.Combine(dir, safe + ".html");
        await File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8, ct);
        var pdfPath = Path.Combine(dir, safe + ".pdf");
        var isPdf = await PrintPdfAsync(htmlPath, pdfPath, ct);
        var rep = new FleetReport { DayId = dayId, Language = lang, Path = isPdf ? pdfPath : htmlPath, IsPdf = isPdf, ByEmployeeId = byId };
        db.FleetReports.Add(rep);
        await db.SaveChangesAsync(ct);
        return rep;
    }

    /// <summary>Prints an HTML file to PDF with Microsoft Edge or Google Chrome in the background. False when neither is installed.</summary>
    public Task<bool> PrintPdfAsync(string htmlPath, string pdfPath, CancellationToken ct = default) => PdfPrinter.PrintAsync(htmlPath, pdfPath, log, ct);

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
        var byType = good.GroupBy(i => Canon(i).Key).Select(g => new
        {
            category = Canon(g.First()).En, categoryAr = Canon(g.First()).Ar ?? g.First().CategoryAr, count = g.Sum(i => i.Count),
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
            byType = rej.GroupBy(i => Canon(i).Key).Select(g => new { category = Canon(g.First()).En, categoryAr = Canon(g.First()).Ar ?? g.First().CategoryAr, count = g.Sum(i => i.Count) }).OrderByDescending(x => x.count),
            byDonor = rej.GroupBy(i => DonorOf(jobOf[i.JobId])).Select(g => new { donor = jobOf[g.First().JobId].DonorName, count = g.Sum(i => i.Count) }).OrderByDescending(x => x.count).Take(20),
            rows = rej.OrderByDescending(i => jobOf[i.JobId].Date).Take(500).Select(i => new
            {
                i.Id, date = jobOf[i.JobId].Date.ToString("yyyy-MM-dd"), donor = jobOf[i.JobId].DonorName, i.Category, i.CategoryAr, i.Description, i.Count,
                reason = i.RejectReason.ToString(), i.RejectNote, i.RejectNoteAr, hasPhoto = i.PhotoPath != null, i.CropBox, i.AiScore,
            }),
        };
    }
}
