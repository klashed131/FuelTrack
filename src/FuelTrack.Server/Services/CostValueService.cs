// v0.17.29 (agreed with Faraz Moula, 28 Dec 2026): what collecting costs against what is collected, by day, week or month,
// and the Thursday weekly collections report (this week against the week before) for the admin and the head of supervisors.
// Costs: fuel (ENOC VIP statement when uploaded for that van and month, otherwise the working days' estimate, plus petrol bills
// paid another way), maintenance and repairs (service, repair, tyres, accident, car wash) on their bill date, and registration,
// insurance and permits spread evenly over the days they cover. Donations: the estimated value of the items collected.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class CostValueService(AppDbContext db)
{
    public record Bucket(string Key, string Label, DateOnly From, DateOnly To, int Visits, int DonorsCollected, int DonorsNot, int ItemsCollected, int ItemsRejected,
        decimal ValueAed, decimal FuelAed, decimal MaintenanceAed, decimal RenewalsAed)
    {
        public decimal CostAed => FuelAed + MaintenanceAed + RenewalsAed;
        public decimal NetAed => ValueAed - CostAed;
        public decimal? ValuePerAed => CostAed > 0 ? Math.Round(ValueAed / CostAed, 1) : null;
        public decimal? CostPerDonor => DonorsCollected > 0 ? Math.Round(CostAed / DonorsCollected, 1) : null;
    }

    private static readonly VehicleRecordKind[] Maint = { VehicleRecordKind.Service, VehicleRecordKind.Repair, VehicleRecordKind.Tyres, VehicleRecordKind.Accident, VehicleRecordKind.CarWash };
    private static readonly VehicleRecordKind[] Renew = { VehicleRecordKind.Registration, VehicleRecordKind.Insurance, VehicleRecordKind.Permit };

    /// <summary>The week starts on Saturday (Tarahum's working week).</summary>
    public static DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 1) % 7));

    public async Task<List<Bucket>> BucketsAsync(DateOnly f, DateOnly t, string by, CancellationToken ct = default)
    {
        by = by is "week" or "month" ? by : "day";
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var fleetIds = await db.FleetVehicles.AsNoTracking().Select(v => v.Id).ToListAsync(ct);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= f && j.Date <= t && j.ArchivedUtc == null && j.Status != FleetJobStatus.Pending)
            .Select(j => new { j.Id, j.Date, j.Status }).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = new List<(Guid JobId, ItemCondition Cond, int Count, decimal? Unit)>();
        foreach (var part in jobIds.Chunk(1500))
            items.AddRange((await db.FleetItems.AsNoTracking().Where(i => part.Contains(i.JobId)).Select(i => new { i.JobId, i.Condition, i.Count, i.UnitValueLowAed }).ToListAsync(ct))
                .Select(i => (i.JobId, i.Condition, i.Count, i.UnitValueLowAed)));
        var dateOf = jobs.ToDictionary(j => j.Id, j => j.Date);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu).Select(d => new { d.VehicleId, d.StartUtc, d.FuelCostAed }).ToListAsync(ct);
        var fills = await db.FleetFuelFills.AsNoTracking().Where(x => x.Utc >= fu && x.Utc < tu && x.VehicleId != null).Select(x => new { x.VehicleId, x.Utc, x.AmountAed }).ToListAsync(ct);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleKind == "fleet" && r.Confirmed && r.CostAed != null && fleetIds.Contains(r.VehicleId)
            && r.Date <= t && r.Date >= f.AddYears(-3)).Select(r => new { r.VehicleId, r.Kind, r.Date, r.ExpiryDate, r.CostAed }).ToListAsync(ct);

        static DateOnly Uae(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(4));
        // fuel per date: a van-month with statement fills uses the fills, otherwise the working days' estimate
        var fuel = new Dictionary<DateOnly, decimal>();
        void AddFuel(DateOnly d, decimal a) => fuel[d] = (fuel.TryGetValue(d, out var x) ? x : 0) + a;
        var withFills = fills.Select(x => (x.VehicleId!.Value, Uae(x.Utc).Year, Uae(x.Utc).Month)).ToHashSet();
        foreach (var x in fills) AddFuel(Uae(x.Utc), x.AmountAed);
        foreach (var d in days) { var dd = Uae(d.StartUtc); if (!withFills.Contains((d.VehicleId, dd.Year, dd.Month))) AddFuel(dd, d.FuelCostAed ?? 0); }
        foreach (var b in recs.Where(r => r.Kind == VehicleRecordKind.Fuel && r.Date >= f))
            if (!fills.Any(x => x.VehicleId == b.VehicleId && Uae(x.Utc) == b.Date && Math.Abs(x.AmountAed - b.CostAed!.Value) <= 1)) AddFuel(b.Date, b.CostAed!.Value);
        var maint = recs.Where(r => Maint.Contains(r.Kind) && r.Date >= f).ToList();
        // a renewal's cost per day over the days it covers (to its expiry, or a year)
        var renew = recs.Where(r => Renew.Contains(r.Kind)).Select(r =>
        {
            var end = r.ExpiryDate is DateOnly e && e > r.Date ? e : r.Date.AddYears(1);
            var n = Math.Max(1, end.DayNumber - r.Date.DayNumber);
            return (From: r.Date, To: end.AddDays(-1), PerDay: r.CostAed!.Value / n);
        }).Where(r => r.To >= f).ToList();

        var list = new List<Bucket>();
        var cur = by == "week" ? WeekStart(f) : by == "month" ? new DateOnly(f.Year, f.Month, 1) : f;
        while (cur <= t)
        {
            var next = by == "week" ? cur.AddDays(7) : by == "month" ? cur.AddMonths(1) : cur.AddDays(1);
            var a = cur < f ? f : cur; var b = next.AddDays(-1) > t ? t : next.AddDays(-1);
            var bj = jobs.Where(j => j.Date >= a && j.Date <= b).ToList();
            var bset = bj.Select(j => j.Id).ToHashSet();
            var bi = items.Where(i => bset.Contains(i.JobId)).ToList();
            var good = bi.Where(i => i.Cond != ItemCondition.Rejected).ToList();
            decimal ren = 0;
            foreach (var r in renew) { var o1 = r.From > a ? r.From : a; var o2 = r.To < b ? r.To : b; if (o2 >= o1) ren += r.PerDay * (o2.DayNumber - o1.DayNumber + 1); }
            var label = by == "week" ? $"{a:d MMM} – {b:d MMM}" : by == "month" ? cur.ToString("MMM yyyy") : a.ToString("ddd d MMM");
            list.Add(new Bucket(a.ToString("yyyy-MM-dd"), label, a, b, bj.Count, bj.Count(j => j.Status == FleetJobStatus.Collected),
                bj.Count(j => j.Status is FleetJobStatus.NotAvailable or FleetJobStatus.Rejected or FleetJobStatus.Cancelled or FleetJobStatus.Rescheduled),
                good.Sum(i => i.Count), bi.Where(i => i.Cond == ItemCondition.Rejected).Sum(i => i.Count),
                Math.Round(good.Sum(i => FleetCalc.ReportValue(i.Cond, i.Count, i.Unit))),
                Math.Round(fuel.Where(x => x.Key >= a && x.Key <= b).Sum(x => x.Value)),
                Math.Round(maint.Where(r => r.Date >= a && r.Date <= b).Sum(r => r.CostAed!.Value)),
                Math.Round(ren)));
            cur = next;
        }
        // a day with no work and no cost is left out of a day-by-day list
        return by == "day" ? list.Where(x => x.Visits > 0 || x.CostAed > 0).ToList() : list;
    }

    public static Bucket Total(List<Bucket> l, DateOnly f, DateOnly t) => new("total", "Total", f, t, l.Sum(x => x.Visits), l.Sum(x => x.DonorsCollected), l.Sum(x => x.DonorsNot),
        l.Sum(x => x.ItemsCollected), l.Sum(x => x.ItemsRejected), l.Sum(x => x.ValueAed), l.Sum(x => x.FuelAed), l.Sum(x => x.MaintenanceAed), l.Sum(x => x.RenewalsAed));

    static string A(decimal x) => x.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The cost against donations report as a document (page, PDF, Excel).</summary>
    public async Task<DocModel> CostModelAsync(DateOnly f, DateOnly t, string by, bool ar, CancellationToken ct = default)
    {
        string L(string en, string a) => ar ? a : en;
        var rows = await BucketsAsync(f, t, by, ct);
        var tot = Total(rows, f, t);
        var tiles = new List<DocTile>
        {
            new(L("Donations collected", "قيمة التبرعات"), A(tot.ValueAed) + " AED", L("estimated value", "قيمة تقديرية"), true),
            new(L("Spent to collect", "تكلفة الجمع"), A(tot.CostAed) + " AED", $"{L("fuel", "وقود")} {A(tot.FuelAed)} · {L("maintenance", "صيانة")} {A(tot.MaintenanceAed)} · {L("papers", "ترخيص وتأمين")} {A(tot.RenewalsAed)}"),
            new(L("Difference", "الفرق"), A(tot.NetAed) + " AED", tot.ValuePerAed is decimal v ? $"{v:0.#} AED {L("collected for every 1 AED spent", "تبرعات مقابل كل درهم")}" : null),
            new(L("Cost per donor collected", "التكلفة لكل متبرع"), tot.CostPerDonor is decimal c ? A(c) + " AED" : "—", $"{tot.DonorsCollected} {L("donors", "متبرع")}"),
        };
        var cols = new List<DocCol> { new(by == "month" ? L("Month", "الشهر") : by == "week" ? L("Week", "الأسبوع") : L("Day", "اليوم")), new(L("Donors collected", "متبرعون تم الجمع منهم"), "int"),
            new(L("Not collected", "لم يُجمع"), "int"), new(L("Items", "الأغراض"), "int"), new(L("Donations AED", "التبرعات درهم"), "aed"), new(L("Fuel", "الوقود"), "aed"),
            new(L("Maintenance", "الصيانة"), "aed"), new(L("Registration & insurance", "الترخيص والتأمين"), "aed"), new(L("Cost AED", "التكلفة درهم"), "aed"),
            new(L("Difference AED", "الفرق درهم"), "aed"), new(L("AED per 1 AED spent", "مقابل كل درهم"), "dec1") };
        DocRow R(Bucket b, string? style = null) => new(new object?[] { b.Label, b.DonorsCollected, b.DonorsNot, b.ItemsCollected, b.ValueAed, b.FuelAed, b.MaintenanceAed, b.RenewalsAed, b.CostAed, b.NetAed, b.ValuePerAed }
            .Select(DocRender.V).ToList(), style);
        var table = rows.Select(b => R(b)).ToList(); table.Add(R(tot with { Label = L("Total", "المجموع") }, "total"));
        var max = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(x => Math.Max(x.ValueAed, x.CostAed)));
        var bars = rows.TakeLast(16).Select(b => new DocBar(b.Label, $"{A(b.ValueAed)} / {A(b.CostAed)} AED", (double)(b.ValueAed / max * 100), (double)(b.CostAed / max * 100),
            b.NetAed >= 0 ? "good" : "bad", b.ValuePerAed is decimal v ? $"{v:0.#}×" : null)).ToList();
        var secs = new List<DocSection>
        {
            new(L("Donations against cost", "التبرعات مقابل التكلفة"), L("Bar: estimated value of the donations. Grey mark: what it cost to collect them.", "الشريط: القيمة التقديرية للتبرعات. العلامة الرمادية: تكلفة جمعها."), Bars: bars),
            new(by == "month" ? L("Month by month", "شهراً بشهر") : by == "week" ? L("Week by week", "أسبوعاً بأسبوع") : L("Day by day", "يوماً بيوم"), Columns: cols, Rows: table),
        };
        return new DocModel(L("Cost against donations", "التكلفة مقابل التبرعات"), $"{f:d MMM yyyy} – {t:d MMM yyyy}", ar ? "ar" : "en", tiles, secs,
            L("Fuel from the ENOC VIP statement when uploaded, otherwise estimated from the working days. Registration, insurance and permits are spread over the days they cover. Donation values are low-end estimates of UAE second-hand prices.",
              "الوقود من كشف ENOC VIP عند رفعه، وإلا يُقدّر من أيام العمل. الترخيص والتأمين والتصاريح موزعة على الأيام التي تغطيها. قيم التبرعات تقديرية بأقل أسعار المستعمل في الإمارات."),
            $"Cost against donations {f:yyyy-MM-dd} to {t:yyyy-MM-dd}");
    }

    /// <summary>This week (Saturday to the given day) against the same days of the week before.</summary>
    public async Task<(Bucket Now, Bucket Prev, DateOnly From, DateOnly To)> WeekAsync(DateOnly upTo, CancellationToken ct = default)
    {
        var f = WeekStart(upTo); var pf = f.AddDays(-7); var pt = upTo.AddDays(-7);
        var now = Total(await BucketsAsync(f, upTo, "day", ct), f, upTo);
        var prev = Total(await BucketsAsync(pf, pt, "day", ct), pf, pt);
        return (now, prev, f, upTo);
    }

    public static string Change(decimal now, decimal prev, bool ar = false)
    {
        if (prev == 0) return now == 0 ? (ar ? "بلا تغيير" : "no change") : (ar ? "جديد" : "new");
        var p = (now - prev) / prev * 100;
        return p == 0 ? (ar ? "بلا تغيير" : "no change") : $"{(p > 0 ? "▲" : "▼")} {Math.Abs(p):0}%";
    }

    public async Task<DocModel> WeeklyModelAsync(DateOnly upTo, bool ar, CancellationToken ct = default)
    {
        string L(string en, string a) => ar ? a : en;
        var (n, p, f, t) = await WeekAsync(upTo, ct);
        var rows = new List<DocRow>();
        void Add(string label, decimal a, decimal b, bool lowerBetter = false) => rows.Add(new(new object?[] { label, a, b, Change(a, b, ar) }.Select(DocRender.V).ToList(),
            a == b ? null : (a > b) != lowerBetter ? null : "muted"));
        Add(L("Donor visits", "زيارات المتبرعين"), n.Visits, p.Visits);
        Add(L("Donors collected", "متبرعون تم الجمع منهم"), n.DonorsCollected, p.DonorsCollected);
        Add(L("Donors not collected (not available, rejected, cancelled, rescheduled)", "متبرعون لم يُجمع منهم (غير متاح، مرفوض، ملغى، مؤجل)"), n.DonorsNot, p.DonorsNot, true);
        Add(L("Items collected", "الأغراض المجموعة"), n.ItemsCollected, p.ItemsCollected);
        Add(L("Items rejected", "الأغراض المرفوضة"), n.ItemsRejected, p.ItemsRejected, true);
        Add(L("Donations value AED", "قيمة التبرعات درهم"), n.ValueAed, p.ValueAed);
        Add(L("Fuel AED", "الوقود درهم"), n.FuelAed, p.FuelAed, true);
        Add(L("Maintenance AED", "الصيانة درهم"), n.MaintenanceAed, p.MaintenanceAed, true);
        Add(L("Registration & insurance AED", "الترخيص والتأمين درهم"), n.RenewalsAed, p.RenewalsAed, true);
        Add(L("Total cost AED", "إجمالي التكلفة درهم"), n.CostAed, p.CostAed, true);
        Add(L("Difference AED (donations − cost)", "الفرق درهم (التبرعات − التكلفة)"), n.NetAed, p.NetAed);
        var tiles = new List<DocTile>
        {
            new(L("Donors collected", "متبرعون"), n.DonorsCollected.ToString(), $"{Change(n.DonorsCollected, p.DonorsCollected, ar)} {L("vs last week", "عن الأسبوع الماضي")}", true),
            new(L("Items collected", "الأغراض"), A(n.ItemsCollected), $"{Change(n.ItemsCollected, p.ItemsCollected, ar)} · {n.ItemsRejected} {L("rejected", "مرفوض")}"),
            new(L("Donations", "التبرعات"), A(n.ValueAed) + " AED", Change(n.ValueAed, p.ValueAed, ar)),
            new(L("Cost", "التكلفة"), A(n.CostAed) + " AED", n.ValuePerAed is decimal v ? $"{v:0.#} AED {L("per 1 AED spent", "لكل درهم")}" : Change(n.CostAed, p.CostAed, ar)),
        };
        var daily = await BucketsAsync(f, t, "day", ct);
        var dcols = new List<DocCol> { new(L("Day", "اليوم")), new(L("Donors collected", "تم الجمع"), "int"), new(L("Not collected", "لم يُجمع"), "int"), new(L("Items", "الأغراض"), "int"),
            new(L("Rejected items", "مرفوضة"), "int"), new(L("Donations AED", "التبرعات"), "aed"), new(L("Cost AED", "التكلفة"), "aed") };
        var drows = daily.Select(b => new DocRow(new object?[] { b.Label, b.DonorsCollected, b.DonorsNot, b.ItemsCollected, b.ItemsRejected, b.ValueAed, b.CostAed }.Select(DocRender.V).ToList())).ToList();
        return new DocModel(L("Weekly collections report", "تقرير الجمع الأسبوعي"), $"{f:d MMM} – {t:d MMM yyyy} · {L("compared with", "مقارنة بـ")} {p.From:d MMM} – {p.To:d MMM}", ar ? "ar" : "en", tiles,
            new List<DocSection>
            {
                new(L("This week against last week", "هذا الأسبوع مقابل الأسبوع الماضي"), Columns: new() { new(""), new(L("This week", "هذا الأسبوع"), "aed"), new(L("Last week", "الأسبوع الماضي"), "aed"), new(L("Change", "التغيير")) }, Rows: rows),
                new(L("Day by day", "يوماً بيوم"), Columns: dcols, Rows: drows),
            },
            L("Last week is the same days (Saturday to Thursday) of the week before. Costs as in the Cost against donations report.", "الأسبوع الماضي هو نفس الأيام (السبت إلى الخميس) من الأسبوع السابق. التكاليف كما في تقرير التكلفة مقابل التبرعات."),
            $"Weekly collections report {t:yyyy-MM-dd}");
    }
}
