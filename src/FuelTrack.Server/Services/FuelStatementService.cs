// v0.14.0 (agreed with Faraz Moula, 24 Dec 2026): the staff fuel statement.
//   Odometer km − recorded work km = personal km. Personal km × the car's consumption − own fuel − already paid back
//   = Tarahum fuel the employee owes. Fuel bought that the km can't explain (more than the driving needed plus one tank)
//   goes to review. The statement starts fresh from the day this version is installed (older months stay as they were).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FuelStatementService(AppDbContext db, PriceService prices, IServiceProvider sp)
{
    private const string StartKey = "FuelRules.v2.StartUtc";

    /// <summary>The day the new rules started (set once, the first time a statement is asked for).</summary>
    public async Task<DateTime> RulesStartAsync(CancellationToken ct = default)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == StartKey, ct);
        if (row is not null && DateTime.TryParse(row.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)) return d;
        var now = DateTime.UtcNow;
        db.AppSettings.Add(new AppSetting { Key = StartKey, Value = now.ToString("o") });
        await db.SaveChangesAsync(ct);
        return now;
    }

    // v0.17.4 (agreed with Faraz Moula, 26 Dec 2026): ONE fuel card everywhere (app home, My trips, portal, office), one
    // calculation from the odometer, per calendar month with last month's balance carried over, and a plain sentence.
    public record Statement(FuelStatementResult Result, Guid? VehicleId, string? Plate, DateTime RulesStartUtc, DateTime? FromUtc,
        double? StartOdometerKm, double? LatestOdometerKm, DateTime? LatestUtc, List<string> Lines,
        string? Month = null, double BroughtLitres = 0, decimal CardAed = 0, int WorkPending = 0, string? SentenceEn = null, string? SentenceAr = null);

    static DateTime MonthStartUtc(int y, int m) => new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);   // Dubai midnight

    public Task<Statement> ForEmployeeAsync(Guid employeeId, CancellationToken ct = default) => MonthAsync(employeeId, null, ct);

    /// <summary>The statement of one month (default: this month), with the balance brought from the month before.</summary>
    public async Task<Statement> MonthAsync(Guid employeeId, string? month, CancellationToken ct = default)
    {
        var start = await RulesStartAsync(ct);
        // v0.15: the employee's own car; Tarahum cars (assigned / pool) are counted by who had them (CarCustodyService)
        var car = await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId == employeeId && v.IsActive && v.Ownership != "TarahumAssigned" && v.Ownership != "TarahumPool")
            .OrderByDescending(v => v.UpdatedUtc).FirstOrDefaultAsync(ct);
        if (car is null && await sp.GetRequiredService<CarCustodyService>().StatementAsync(employeeId, ct) is Statement tarahum)
            return tarahum with { SentenceEn = Sentence(tarahum.Result, 0, null, false), SentenceAr = Sentence(tarahum.Result, 0, null, true) };
        if (car is null)
            return new Statement(FuelStatement.Compute(new FuelStatementInput(start, null, null, null, 0, 9, "provisional", 0, 0, 0, 60, 0)),
                null, null, start, null, null, null, null, new() { "No car is registered for you yet." });

        // odometer readings: trips and fills (photos read by Tarahum AI), plus the odometer typed on fuel bills
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => r.VehicleId == car.Id && r.CapturedUtc >= start && r.ConfirmedValueKm > 0)
            .Select(r => new { Utc = r.CapturedUtc, Km = r.ConfirmedValueKm }).ToListAsync(ct);
        var billOdo = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc >= start && r.OdometerKm != null && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { Utc = r.ReceiptUtc, Km = r.OdometerKm!.Value }).ToListAsync(ct);
        var all = readings.Concat(billOdo).OrderBy(r => r.Utc).ToList();
        // a reading far below the first one (a mis-read) or impossibly far ahead is ignored
        var first = all.FirstOrDefault();
        var clean = (first is null ? all : all.Where(r => r.Km >= first.Km - 1 && r.Km <= first.Km + Math.Max(2000, (r.Utc - first.Utc).TotalDays * 1500)).ToList())
            .Select(r => (r.Utc, r.Km)).ToList();
        // readings only go forward (a lower one later is a mis-read)
        var line = new List<(DateTime Utc, double Km)>();
        foreach (var r in clean) if (line.Count == 0 || r.Km >= line[^1].Km) line.Add(r);

        // price: what the card paid on average in the last 90 days, else this month's official price
        var since = DateTime.UtcNow.AddDays(-90);
        var recent = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && !r.IsPersonal && r.ReceiptUtc >= since && r.Litres > 0 && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Litres, r.TotalAed }).ToListAsync(ct);
        decimal price = recent.Sum(r => r.Litres) > 0 ? Math.Round(recent.Sum(r => r.TotalAed) / (decimal)recent.Sum(r => r.Litres), 2)
            : await prices.GetAsync(DateTime.UtcNow, car.FuelGrade) ?? 2.9m;
        var rateSource = car.MeasuredLPer100Km != null ? "measured" : car.LearnedLPer100Km != null ? "full tank" : "provisional";
        var l100 = FuelCalculator.EffectiveLPer100Km(car);

        var dubaiNow = DateTime.UtcNow.AddHours(4);
        var target = month is not null && DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", out var tm) ? (tm.Year, tm.Month) : (dubaiNow.Year, dubaiNow.Month);
        var startDubai = start.AddHours(4);
        var (y, mo) = (startDubai.Year, startDubai.Month);
        double brought = 0;   // + still owed from earlier, − own fuel not used yet
        Statement? result = null;
        while (true)
        {
            var mStart = MonthStartUtc(y, mo); var mEnd = mStart.AddMonths(1).AddHours(0);
            mEnd = MonthStartUtc(mo == 12 ? y + 1 : y, mo == 12 ? 1 : mo + 1);
            var from = mStart < start ? start : mStart;
            var to = mEnd > DateTime.UtcNow ? DateTime.UtcNow : mEnd;
            // the km of the month: from the last reading before it (so no km fall between months) to the last one in it
            var a = line.Where(r => r.Utc < from).Select(r => ((DateTime, double)?)r).LastOrDefault() ?? line.Where(r => r.Utc >= from && r.Utc < to).Select(r => ((DateTime, double)?)r).FirstOrDefault();
            var b = line.Where(r => r.Utc >= from && r.Utc < to).Select(r => ((DateTime, double)?)r).LastOrDefault();
            double work = 0; int pending = 0;
            if (a is { } aa && b is { } bb && bb.Item1 > aa.Item1)
            {
                var wt = await db.Trips.AsNoTracking().Where(t => t.VehicleId == car.Id && !t.IsPersonal && t.StartUtc >= aa.Item1.AddMinutes(-2) && t.StartUtc <= bb.Item1
                        && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)).Select(t => new { t.OfficialKm, t.FinalDistanceKm }).ToListAsync(ct);
                work = wt.Sum(t => t.OfficialKm ?? t.FinalDistanceKm ?? 0);
                pending = wt.Count(t => t.FinalDistanceKm == null);
            }
            var billFrom = from == start ? (line.FirstOrDefault().Utc == default ? start : line.First().Utc).AddMinutes(30) : from;
            var bills = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc > billFrom && r.ReceiptUtc < to && r.Status != ReceiptStatus.Rejected)
                .Select(r => new { r.Litres, r.IsPersonal, r.TotalAed }).ToListAsync(ct);
            var settled = await db.FuelSettlements.AsNoTracking().Where(x => x.EmployeeId == employeeId && x.Utc >= from && x.Utc < to).SumAsync(x => (double?)x.Litres, ct) ?? 0;
            var input = new FuelStatementInput(from, a?.Item2, b?.Item2, b?.Item1, work, l100, rateSource,
                bills.Where(x => !x.IsPersonal).Sum(x => x.Litres), bills.Where(x => x.IsPersonal).Sum(x => x.Litres), settled - brought, car.TankCapacityLitres, price);
            var res = FuelStatement.Compute(input);
            // the settled line shows only what was paid back this month; the balance from before is its own line
            res = res with { SettledLitres = Math.Round(settled, 1) };
            if (!res.Started)
            {
                var owed = Math.Max(0, brought);
                res = res with { OwedLitres = Math.Round(owed, 1), OwedAed = Math.Round((decimal)owed * price, 2), CreditLitres = Math.Round(Math.Max(0, -brought), 1),
                    Status = owed > 0.5 ? "Owes" : "NotStarted" };
            }
            var label = $"{y:0000}-{mo:00}";
            var cardAed = bills.Where(x => !x.IsPersonal).Sum(x => x.TotalAed);
            result = new Statement(res, car.Id, car.PlateNumber, start, a?.Item1, a?.Item2, b?.Item2, b?.Item1, Lines(res), label, Math.Round(brought, 1), cardAed, pending,
                Sentence(res, brought, label, false), Sentence(res, brought, label, true));
            if ((y, mo) == target || (y > target.Item1 || (y == target.Item1 && mo >= target.Item2))) break;
            brought = res.OwedLitres > 0 ? res.OwedLitres : -res.CreditLitres;
            (y, mo) = mo == 12 ? (y + 1, 1) : (y, mo + 1);
            if (MonthStartUtc(y, mo) > DateTime.UtcNow) break;
        }
        return result!;
    }

    /// <summary>The whole card in one plain sentence (what anyone can read out to explain it).</summary>
    public static string Sentence(FuelStatementResult r, double brought, string? month, bool ar)
    {
        DateTime? mn = month is null ? null : new DateTime(int.Parse(month[..4]), int.Parse(month[5..]), 1);
        var monthEn = mn is null ? "So far" : "In " + mn.Value.ToString("MMMM", System.Globalization.CultureInfo.InvariantCulture);
        var monthAr = mn is null ? "حتى الآن" : "في " + mn.Value.ToString("MMMM", new System.Globalization.CultureInfo("ar-AE"));
        if (!r.Started)
            return ar ? $"{monthAr} لا توجد قراءة عداد بعد. التقط صورة للعداد (رحلة أو فاتورة وقود) للبدء." + (brought > 0.5 ? $" من الشهر الماضي: عليك {brought:0.#} لتر." : "")
                      : $"{monthEn} there is no odometer photo yet. Take one (a trip or a fuel bill) to start." + (brought > 0.5 ? $" From last month you still owe {brought:0.#} L." : "");
        string fmt(double v) => v.ToString("#,##0");
        if (ar)
        {
            var t = $"{monthAr} قدت {fmt(r.DrivenKm)} كم. ";
            t += r.WorkKm > 0.5 ? $"منها {fmt(r.WorkKm)} كم عمل لتراحم، والباقي {fmt(r.PersonalKm)} كم شخصي. " : $"لم يكن منها عمل لتراحم، فكلها {fmt(r.PersonalKm)} كم شخصي. ";
            t += $"سيارتك تستهلك حوالي {r.LPer100Km:0.#} لتر لكل 100 كم، أي {r.PersonalLitres:0.#} لتر للكيلومترات الشخصية. ";
            if (Math.Abs(brought) > 0.5) t += brought > 0 ? $"ومن الشهر الماضي {brought:0.#} لتر. " : $"ولديك من الشهر الماضي {-brought:0.#} لتر من وقودك. ";
            if (r.OwnLitres + r.SettledLitres > 0.5) t += $"دفعت بنفسك أو سددت {r.OwnLitres + r.SettledLitres:0.#} لتر. ";
            t += r.OwedLitres > 0.5 ? $"لذلك عليك لتراحم {r.OwedLitres:0.#} لتر ({r.OwedAed:0.00} درهم)." : "لذلك لا شيء عليك.";
            return t;
        }
        var e = $"{monthEn} you drove {fmt(r.DrivenKm)} km. ";
        e += r.WorkKm > 0.5 ? $"{fmt(r.WorkKm)} km were Tarahum work, so {fmt(r.PersonalKm)} km are personal. " : $"None of it was Tarahum work, so all {fmt(r.PersonalKm)} km are personal. ";
        e += $"Your car uses about {r.LPer100Km:0.#} L per 100 km, so that is {r.PersonalLitres:0.#} L. ";
        if (Math.Abs(brought) > 0.5) e += brought > 0 ? $"{brought:0.#} L were still owed from last month. " : $"{-brought:0.#} L of your own fuel came from last month. ";
        if (r.OwnLitres + r.SettledLitres > 0.5) e += $"You already covered {r.OwnLitres + r.SettledLitres:0.#} L. ";
        e += r.OwedLitres > 0.5 ? $"So you owe Tarahum {r.OwedLitres:0.#} L ({r.OwedAed:0.00} AED)." : "So you owe nothing.";
        return e;
    }

    /// <summary>The statement in plain sentences (English; the app and portal translate them).</summary>
    public static List<string> Lines(FuelStatementResult r)
    {
        var l = new List<string>();
        if (!r.Started) { l.Add("Your statement starts with your next odometer photo (a trip or a fuel bill)."); return l; }
        l.Add($"You drove {r.DrivenKm:0} km: {r.WorkKm:0} km recorded as work, {r.PersonalKm:0} km personal.");
        l.Add($"Personal km need {r.PersonalLitres:0.#} L ({r.LPer100Km:0.#} L per 100 km).");
        if (r.OwnLitres > 0) l.Add($"Your own fuel bills: {r.OwnLitres:0.#} L.");
        if (r.SettledLitres > 0) l.Add($"Already paid back: {r.SettledLitres:0.#} L.");
        if (r.OwedLitres > 0.5) l.Add($"You owe Tarahum {r.OwedLitres:0.#} L ({r.OwedAed:0.00} AED). It will be taken off your next top-up, or fill with your own fuel.");
        else l.Add(r.CreditLitres > 0.5 ? $"All settled. {r.CreditLitres:0.#} L of your own fuel is still unused." : "All settled.");
        if (r.NeedsReview) l.Add($"{r.UnexplainedLitres:0.#} L of fuel bought is more than your km and one full tank can explain. Your next top-up needs an explanation.");
        return l;
    }
}
