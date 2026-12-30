// Tarahum Logistics - v0.13.27 (agreed 21 Dec 2026): one report for any period (week, month, year or any dates), for everyone,
// one driver, one vehicle or one area. The user ticks the sections: everything in one report, or only what is needed.
// Items are counted, never pictured: the same items are merged into one line with their quantity and value, grouped as
// electronics and appliances, furniture, clothes and textiles, toys, kitchen and household, other - always in this order.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public partial class FleetReportService
{
    public static readonly string[] PeriodSections = { "summary", "items", "rejected", "requests", "donors", "drivers", "vehicles", "days" };

    // ------------------------------------------------------------------ item groups
    public static readonly (string Key, string En, string Ar)[] Groups =
    {
        ("electronics", "Electronics and appliances", "الأجهزة الإلكترونية والكهربائية"),
        ("furniture", "Furniture", "الأثاث"),
        ("clothes", "Clothes and textiles", "الملابس والمنسوجات"),
        ("toys", "Toys", "الألعاب"),
        ("household", "Kitchen and household", "أدوات المطبخ والمنزل"),
        ("other", "Other", "أخرى"),
    };
    private static readonly string[] FurnitureWords = { "sofa", "couch", "bed", "mattress", "wardrobe", "cupboard", "cabinet", "table", "chair", "desk", "shelf", "shelves",
        "drawer", "dresser", "bookcase", "stool", "bench", "bunk", "cot", "crib", "sideboard", "stand", "ottoman", "recliner", "majlis", "furniture", "dressing", "headboard", "armchair", "closet" };
    private static readonly string[] ElectronicWords = { "tv", "television", "fridge", "refrigerator", "freezer", "washing", "washer", "dryer", "microwave", "oven", "cooker", "stove",
        "air condition", "a/c", "fan", "heater", "laptop", "computer", "monitor", "printer", "phone", "tablet", "vacuum", "iron", "kettle", "blender", "mixer", "toaster",
        "speaker", "radio", "dishwasher", "dispenser", "cooler", "camera", "router", "console", "playstation", "xbox", "electric", "appliance", "hob", "grill", "juicer", "projector" };
    private static readonly string[] ClothesWords = { "cloth", "shirt", "dress", "abaya", "kandura", "trouser", "pant", "jacket", "coat", "shoe", "sandal", "blanket", "bedsheet",
        "sheet", "pillow", "cushion", "curtain", "towel", "textile", "linen", "scarf", "garment", "uniform", "sweater", "jeans", "duvet", "quilt" };
    private static readonly string[] ToyWords = { "toy", "doll", "game", "bicycle", "bike", "scooter", "puzzle", "lego", "ball", "teddy", "play", "tricycle", "stroller", "pram" };
    private static readonly string[] HouseholdWords = { "plate", "dish", "pot", "pan", "cup", "glass", "cutlery", "kitchen", "utensil", "carpet", "rug", "lamp", "mirror", "decor",
        "vase", "basket", "box", "container", "suitcase", "luggage", "bag", "bucket", "tray", "jug", "bottle", "frame", "clock", "mat", "hanger", "cookware", "spoon", "knife", "bowl" };

    /// <summary>v0.13.33 (21 Dec 2026): one name for the same kind of item, so reports show it once with its total count
    /// ("Artificial Plant", "Artificial Flowers", "Artificial Tree", "Potted Plant" are one line). Pattern, English, Arabic, group.</summary>
    private static readonly (string Re, string En, string Ar, string Group)[] Families =
    {
        (@"artificial|fake plant|faux|\bplants?\b|flowers?|\btrees?\b|bonsai|foliage|greenery", "Artificial plants and flowers", "نباتات وزهور صناعية", "household"),
        (@"\btoys?\b|plush|teddy|\bdolls?\b|stuffed", "Toys", "ألعاب", "toys"),
        (@"clothes|clothing|garments?|\bshirts?\b|\bdress(es)?\b|abaya|kandura", "Clothes", "ملابس", "clothes"),
        (@"monitor|computer screen", "Computer monitor", "شاشة كمبيوتر", "electronics"),
        (@"\btv\b|television", "TV", "تلفزيون", "electronics"),
        (@"\bsafes?\b|safe box|strongbox", "Safe", "خزنة", "household"),
        (@"flasks?|thermos", "Flasks and thermoses", "ترامس", "household"),
        (@"vases?\b", "Vases", "مزهريات", "household"),
        (@"\bdecor|decoration|ornament", "Decor", "ديكور", "household"),
        (@"suitcases?|luggage|trolley bag", "Suitcases", "حقائب سفر", "household"),
        (@"vacuum", "Vacuum cleaner", "مكنسة كهربائية", "electronics"),
        (@"\bsofas?\b|couch|sectional", "Sofa", "كنبة", "furniture"),
    };

    /// <summary>The one name (and group) an item is shown under in reports; items of the same kind share it.</summary>
    public static (string Key, string En, string? Ar, string Group) Canon(FleetItem i)
    {
        var name = (i.Category ?? "").Trim();
        var low = name.ToLowerInvariant();
        // a "TV stand", "plant stand" or "monitor bracket" is furniture, not the thing it holds
        var holder = System.Text.RegularExpressions.Regex.IsMatch(low, @"\b(stands?|tables?|shel(f|ves)|cabinets?|racks?|units?|mounts?|brackets?|holders?|pots? only)\b");
        foreach (var f in Families)
            if ((!holder || f.Group == "furniture") && System.Text.RegularExpressions.Regex.IsMatch(low, f.Re)) return (f.En.ToLowerInvariant(), f.En, f.Ar, f.Group);
        // singular / plural and spacing do not make a different item ("Container" and "Containers")
        var key = System.Text.RegularExpressions.Regex.Replace(low, @"[^a-z0-9\u0600-\u06FF]+", " ").Trim();
        key = System.Text.RegularExpressions.Regex.Replace(key, @"(?<=[a-z]{3})(es|s)\b", "");
        if (key.Length == 0) key = low;
        return (key, name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : name, i.CategoryAr, GroupOf(i));
    }

    /// <summary>Which of the six groups an item belongs to (an electrical item is always an appliance).</summary>
    public static string GroupOf(FleetItem i)
    {
        if (i.IsElectrical) return "electronics";
        var t = " " + (i.Category + " " + i.Description).ToLowerInvariant() + " ";
        bool Has(string[] w) => w.Any(x => x.Length <= 3 ? System.Text.RegularExpressions.Regex.IsMatch(t, $"[^a-z]{System.Text.RegularExpressions.Regex.Escape(x)}s?[^a-z]") : t.Contains(x));
        var cat = " " + i.Category.ToLowerInvariant() + " ";
        bool CatHas(string[] w) => w.Any(x => x.Length <= 3 ? System.Text.RegularExpressions.Regex.IsMatch(cat, $"[^a-z]{System.Text.RegularExpressions.Regex.Escape(x)}s?[^a-z]") : cat.Contains(x));
        // the item's own name decides first, then its description
        foreach (var (words, g) in new[] { (FurnitureWords, "furniture"), (ElectronicWords, "electronics"), (ClothesWords, "clothes"), (ToyWords, "toys"), (HouseholdWords, "household") })
            if (CatHas(words)) return g;
        foreach (var (words, g) in new[] { (ElectronicWords, "electronics"), (FurnitureWords, "furniture"), (ClothesWords, "clothes"), (ToyWords, "toys"), (HouseholdWords, "household") })
            if (Has(words)) return g;
        return "other";
    }

    private static readonly Dictionary<string, string> ArP = new()
    {
        ["Collections report"] = "تقرير التبرعات العينية", ["Summary"] = "الملخص", ["Working days"] = "أيام العمل", ["Donors visited"] = "زيارات المتبرعين",
        ["Donors collected"] = "تم الجمع منهم", ["Items collected"] = "المواد المستلمة", ["Rejected items"] = "المواد المرفوضة", ["Estimated value"] = "القيمة التقديرية",
        ["Distance"] = "المسافة", ["Fuel"] = "الوقود", ["Cost per collection"] = "تكلفة الاستلام الواحد", ["Areas"] = "المناطق",
        ["Item"] = "المادة", ["Qty"] = "العدد", ["Not tested"] = "لم يُختبر", ["Donors"] = "المتبرعون", ["Value AED"] = "القيمة (درهم)", ["Subtotal"] = "المجموع الفرعي",
        ["Total"] = "الإجمالي", ["Reason"] = "السبب", ["Donation requests not collected"] = "طلبات التبرع التي لم تُجمع", ["Date"] = "التاريخ", ["Donor"] = "المتبرع",
        ["Area"] = "المنطقة", ["Driver"] = "السائق", ["Outcome"] = "النتيجة", ["Note"] = "ملاحظة", ["Donors and locations"] = "المتبرعون والمواقع", ["Visits"] = "الزيارات",
        ["Collected"] = "تم الجمع", ["Items"] = "المواد", ["Drivers"] = "السائقون", ["Days"] = "الأيام", ["Km"] = "كم", ["Avg waiting min"] = "متوسط الانتظار (د)",
        ["Avg loading min"] = "متوسط التحميل (د)", ["Vehicles and trips"] = "المركبات والرحلات", ["Vehicle"] = "المركبة", ["Fuel L"] = "الوقود (لتر)", ["Fuel AED"] = "الوقود (درهم)",
        ["Collections"] = "الاستلامات", ["Fuel per collection AED"] = "الوقود لكل استلام (درهم)", ["Day by day"] = "يوماً بيوم", ["Out – in"] = "الخروج – العودة",
        ["Rejected"] = "مرفوض", ["NotAvailable"] = "غير متوفر", ["Rescheduled"] = "أُعيدت جدولته", ["Cancelled"] = "ملغى", ["Damaged"] = "تالف", ["TooOld"] = "قديم جداً",
        ["NotFitToDistribute"] = "غير مناسب للتوزيع", ["NotWorking"] = "لا يعمل", ["Other"] = "سبب آخر", ["All drivers"] = "جميع السائقين", ["Everyone"] = "الجميع",
        ["Values are estimates: Tarahum AI finds each item's new price in the UAE and values it for its condition. Electrical items count only once tested as working."] =
            "القيم تقديرية: يحدد ذكاء تراحم سعر كل مادة جديدة في الإمارات ويقدّر قيمتها حسب حالتها. تُحتسب الأجهزة الكهربائية فقط بعد التأكد من أنها تعمل.",
        ["Rejected donors"] = "متبرعون مرفوضون", ["Not available"] = "غير متوفر", ["By area"] = "حسب المنطقة", ["Working day"] = "يوم العمل",
    };
    private static readonly Dictionary<string, string> EnP = new()
    {
        ["NotAvailable"] = "Not available", ["TooOld"] = "Too old", ["NotFitToDistribute"] = "Not suitable to give", ["NotWorking"] = "Not working", ["Other"] = "Other reason",
    };

    public static string AreaOf(string? address) => string.IsNullOrWhiteSpace(address) ? "—"
        : address!.Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0 && !char.IsDigit(x[0])) ?? address!;

    /// <summary>The period report as a document (page, PDF or Excel).</summary>
    public async Task<DocModel> PeriodModelAsync(DateOnly from, DateOnly to, Guid? driverId, Guid? vehicleId, string? area, ICollection<string> sections, string lang, CancellationToken ct = default)
    {
        var ar = lang == "ar";
        string L(string en) => ar ? ArP.GetValueOrDefault(en, en) : EnP.GetValueOrDefault(en, en);
        string Pick(string? en, string? a) => ar && !string.IsNullOrWhiteSpace(a) ? a! : en ?? "";
        var inv = CultureInfo.InvariantCulture;
        bool On(string s) => sections.Count == 0 || sections.Contains(s);

        // the working days in the period (by Dubai date), then their donors and items
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var dq = db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu);
        if (driverId is Guid dr) dq = dq.Where(d => d.DriverId == dr);
        if (vehicleId is Guid vh) dq = dq.Where(d => d.VehicleId == vh);
        var days = await dq.OrderBy(d => d.StartUtc).ToListAsync(ct);
        var dayIds = days.Select(d => d.Id).ToList();
        // donors: every visit with an outcome in the period (also those closed without a working day, e.g. cancelled by the office)
        var jq = db.FleetJobs.AsNoTracking().Where(j => j.Date >= from && j.Date <= to && j.Status != FleetJobStatus.Pending);
        if (driverId is Guid dr2) jq = jq.Where(j => j.DriverId == dr2);
        var jobs = await jq.ToListAsync(ct);
        if (vehicleId is not null) jobs = jobs.Where(j => j.DayId is Guid x && dayIds.Contains(x)).ToList();
        if (!string.IsNullOrWhiteSpace(area)) jobs = jobs.Where(j => (j.Address ?? "").Contains(area!, StringComparison.OrdinalIgnoreCase)).ToList();
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = jobIds.Count == 0 ? new List<FleetItem>() : await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId)).ToListAsync(ct);
        var people = days.Select(d => d.DriverId).Concat(jobs.Where(j => j.DriverId != null).Select(j => j.DriverId!.Value)).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => people.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var vIds = days.Select(d => d.VehicleId).Distinct().ToList();
        var vans = await db.FleetVehicles.AsNoTracking().Where(v => vIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var jobDay = days.ToDictionary(d => d.Id);

        var good = items.Where(i => i.Condition != ItemCondition.Rejected).ToList();
        var bad = items.Where(i => i.Condition == ItemCondition.Rejected).ToList();
        var collectedJobs = jobs.Where(j => j.Status == FleetJobStatus.Collected).ToList();
        var value = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
        double km = 0; decimal fuel = 0;
        foreach (var d in days)
        {
            km += FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km;
            fuel += d.FuelCostAed ?? 0;
        }
        var areas = jobs.Select(j => AreaOf(j.Address)).Where(a => a != "—").Distinct(StringComparer.OrdinalIgnoreCase).Count();

        var who = new List<string>();
        if (driverId is Guid d3) who.Add(names.GetValueOrDefault(d3) ?? "");
        if (vehicleId is Guid v3) who.Add(vans.GetValueOrDefault(v3)?.PlateNo ?? "");
        if (!string.IsNullOrWhiteSpace(area)) who.Add(area!);
        var period = from == to ? Fd(from) : $"{Fd(from)} – {Fd(to)}";
        string Fd(DateOnly x) => x.ToString(ar ? "d MMMM yyyy" : "d MMM yyyy", ar ? new CultureInfo("ar-AE") : inv);
        var subtitle = period + " · " + (who.Count > 0 ? string.Join(" · ", who) : L("Everyone"));

        var tiles = new List<DocTile>
        {
            new(L("Working days"), days.Count.ToString(inv)),
            new(L("Donors collected"), $"{collectedJobs.Count} / {jobs.Count}", $"{areas} {L("Areas").ToLowerInvariant()}"),
            new(L("Items collected"), good.Sum(i => i.Count).ToString("N0", inv), $"{bad.Sum(i => i.Count)} {L("Rejected").ToLowerInvariant()}"),
            new(L("Distance"), $"{km.ToString("N0", inv)} {(ar ? "كم" : "km")}", $"{L("Fuel")} {fuel.ToString("N0", inv)} {(ar ? "درهم" : "AED")}"),
            new(L("Estimated value"), $"{value.ToString("N0", inv)} {(ar ? "درهم" : "AED")}", collectedJobs.Count > 0 ? $"{L("Cost per collection")} {(fuel / collectedJobs.Count).ToString("N0", inv)}" : null, true),
        };
        var secs = new List<DocSection>();

        if (On("summary"))
        {
            var byStatus = jobs.GroupBy(j => j.Status).ToDictionary(g => g.Key, g => g.Count());
            secs.Add(new DocSection(L("Summary"), Columns: new() { new(ar ? "البند" : "What"), new(ar ? "العدد" : "Count", "int") }, Rows: new()
            {
                DocRender.Row(L("Working days"), days.Count), DocRender.Row(L("Donors visited"), jobs.Count),
                DocRender.Row(L("Collected"), byStatus.GetValueOrDefault(FleetJobStatus.Collected)),
                DocRender.Row(L("Rejected"), byStatus.GetValueOrDefault(FleetJobStatus.Rejected)),
                DocRender.Row(L("NotAvailable"), byStatus.GetValueOrDefault(FleetJobStatus.NotAvailable)),
                DocRender.Row(L("Rescheduled"), byStatus.GetValueOrDefault(FleetJobStatus.Rescheduled)),
                DocRender.Row(L("Cancelled"), byStatus.GetValueOrDefault(FleetJobStatus.Cancelled)),
                DocRender.Row(L("Areas"), areas),
                DocRender.Row(L("Items collected"), good.Sum(i => i.Count)), DocRender.Row(L("Rejected items"), bad.Sum(i => i.Count)),
                DocRender.Row(L("Estimated value") + (ar ? " (درهم)" : " (AED)"), (double)value),
                DocRender.Row(L("Distance") + (ar ? " (كم)" : " (km)"), Math.Round(km)),
                DocRender.Row(L("Fuel AED"), (double)Math.Round(fuel)),
            }));
        }

        // merged item lines, grouped in the fixed order with subtotals and a grand total
        List<DocRow> Merged(List<FleetItem> list, bool rejected)
        {
            var rows = new List<DocRow>();
            int tq = 0; decimal tv = 0; int tn = 0;
            // v0.13.33: the same kind of item is one line in one group (it was split by name spelling and by group)
            var lines = list.GroupBy(i => Canon(i).Key).Select(g =>
            {
                var c = g.Select(Canon).ToList();
                var fixedGroup = Families.Any(f => f.En.Equals(c[0].En, StringComparison.Ordinal));
                var grp = fixedGroup ? c[0].Group : g.GroupBy(GroupOf).OrderByDescending(x => x.Sum(i => i.Count)).First().Key;
                var en = fixedGroup ? c[0].En : g.GroupBy(i => Canon(i).En).OrderByDescending(x => x.Sum(i => i.Count)).First().Key;
                var arN = fixedGroup ? c[0].Ar : g.Select(i => i.CategoryAr).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return (Group: grp, Name: Pick(en, arN).Trim(), Items: g.ToList());
            }).ToList();
            foreach (var (key, en, arG) in Groups)
            {
                var inG = lines.Where(l => l.Group == key).ToList();
                if (inG.Count == 0) continue;
                rows.Add(DocRender.RowS("group", ar ? arG : en));
                int gq = 0; decimal gv = 0; int gn = 0;
                foreach (var line in inG.OrderByDescending(l => l.Items.Sum(i => i.Count)))
                {
                    var g = line.Items;
                    var name = line.Name;
                    if (name.Length > 0) name = char.ToUpper(name[0]) + name[1..];
                    var q = g.Sum(i => i.Count);
                    var donors = g.Select(i => i.JobId).Distinct().Count();
                    if (rejected)
                    {
                        var why = string.Join(", ", g.GroupBy(i => i.RejectReason).OrderByDescending(x => x.Sum(i => i.Count)).Select(x => $"{L(x.Key == RejectReason.None ? "Other" : x.Key.ToString())} {x.Sum(i => i.Count)}"));
                        rows.Add(DocRender.Row(name, q, why, donors));
                    }
                    else
                    {
                        var nt = g.Where(i => i.IsElectrical && i.WorkingStatus is null or "NotTested").Sum(i => i.Count);
                        var v = g.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed));
                        rows.Add(DocRender.Row(name, q, nt > 0 ? nt : null, donors, (double)v));
                        gv += v; gn += nt;
                    }
                    gq += q;
                }
                rows.Add(rejected ? DocRender.RowS("subtotal", L("Subtotal"), gq, null, null) : DocRender.RowS("subtotal", L("Subtotal"), gq, gn > 0 ? gn : null, null, (double)gv));
                tq += gq; tv += gv; tn += gn;
            }
            if (rows.Count > 0) rows.Add(rejected ? DocRender.RowS("total", L("Total"), tq, null, null) : DocRender.RowS("total", L("Total"), tq, tn > 0 ? tn : null, null, (double)tv));
            return rows;
        }
        if (On("items"))
            secs.Add(new DocSection(L("Items collected"), Columns: new() { new(L("Item")), new(L("Qty"), "int"), new(L("Not tested"), "int"), new(L("Donors"), "int"), new(L("Value AED"), "aed") },
                Rows: Merged(good, false)));
        if (On("rejected"))
            secs.Add(new DocSection(L("Rejected items"), Columns: new() { new(L("Item")), new(L("Qty"), "int"), new(L("Reason")), new(L("Donors"), "int") }, Rows: Merged(bad, true)));
        if (On("requests"))
        {
            var notDone = jobs.Where(j => j.Status is FleetJobStatus.Rejected or FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled or FleetJobStatus.Cancelled)
                .OrderBy(j => j.Date).ThenBy(j => j.DonorName).ToList();
            var counts = string.Join(" · ", notDone.GroupBy(j => j.Status).Select(g => $"{L(g.Key.ToString())}: {g.Count()}"));
            secs.Add(new DocSection(L("Donation requests not collected"), Text: notDone.Count > 0 ? counts : null,
                Columns: new() { new(L("Date")), new(L("Donor")), new(L("Area")), new(L("Driver")), new(L("Outcome")), new(L("Note")) },
                Rows: notDone.Select(j => DocRender.Row(Fd(j.Date), j.DonorName, AreaOf(j.Address), j.DriverId is Guid x ? names.GetValueOrDefault(x) : "",
                    L(j.Status.ToString()), string.Join(" – ", new[] { j.RejectReason != RejectReason.None ? L(j.RejectReason.ToString()) : "", Pick(j.OutcomeNote, j.OutcomeNoteAr) }.Where(s => s.Length > 0)))).ToList()));
        }
        if (On("donors"))
        {
            var rows = jobs.GroupBy(j => FleetCalc.DonorKey(j.DonorPhone, j.DonorName) ?? j.DonorName).Select(g =>
            {
                var ids = g.Select(j => j.Id).ToHashSet();
                var its = items.Where(i => ids.Contains(i.JobId)).ToList();
                return new { Name = g.First().DonorName, Area = AreaOf(g.First().Address), Visits = g.Count(), Got = g.Count(j => j.Status == FleetJobStatus.Collected),
                    Items = its.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count), Value = its.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)) };
            }).OrderByDescending(x => x.Value).ToList();
            secs.Add(new DocSection(L("Donors and locations"), Columns: new() { new(L("Donor")), new(L("Area")), new(L("Visits"), "int"), new(L("Collected"), "int"), new(L("Items"), "int"), new(L("Value AED"), "aed") },
                Rows: rows.Select(x => DocRender.Row(x.Name, x.Area, x.Visits, x.Got, x.Items, (double)x.Value)).ToList()));
            var byArea = jobs.GroupBy(j => AreaOf(j.Address), StringComparer.OrdinalIgnoreCase).Select(g =>
            {
                var ids = g.Select(j => j.Id).ToHashSet();
                var its = items.Where(i => ids.Contains(i.JobId)).ToList();
                return DocRender.Row(g.Key, g.Count(), g.Count(j => j.Status == FleetJobStatus.Collected), its.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count),
                    (double)its.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)));
            }).OrderByDescending(r => r.Cells[1]?.GetInt32() ?? 0).ToList();
            secs.Add(new DocSection(L("By area"), Columns: new() { new(L("Area")), new(L("Visits"), "int"), new(L("Collected"), "int"), new(L("Items"), "int"), new(L("Value AED"), "aed") }, Rows: byArea));
        }
        if (On("drivers"))
        {
            var rows = days.GroupBy(d => d.DriverId).Select(g =>
            {
                var ids = g.Select(d => d.Id).ToHashSet();
                var js = jobs.Where(j => j.DayId is Guid x && ids.Contains(x)).ToList();
                var jids = js.Select(j => j.Id).ToHashSet();
                var its = items.Where(i => jids.Contains(i.JobId)).ToList();
                var t = js.Where(j => j.Status == FleetJobStatus.Collected).Select(j => FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc)).ToList();
                return DocRender.Row(names.GetValueOrDefault(g.Key) ?? "—", g.Count(), js.Count, js.Count(j => j.Status == FleetJobStatus.Collected),
                    its.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count), (double)its.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
                    Math.Round(g.Sum(d => FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km), 1),
                    t.Count > 0 ? Math.Round(t.Average(x => x.WaitingMinutes ?? 0)) : null, t.Count > 0 ? Math.Round(t.Average(x => x.LoadingMinutes ?? 0)) : null);
            }).ToList();
            secs.Add(new DocSection(L("Drivers"), Columns: new() { new(L("Driver")), new(L("Days"), "int"), new(L("Donors visited"), "int"), new(L("Collected"), "int"), new(L("Items"), "int"),
                new(L("Value AED"), "aed"), new(L("Km"), "dec1"), new(L("Avg waiting min"), "int"), new(L("Avg loading min"), "int") }, Rows: rows));
        }
        if (On("vehicles"))
        {
            var rows = days.GroupBy(d => d.VehicleId).Select(g =>
            {
                var v = vans.GetValueOrDefault(g.Key);
                var ids = g.Select(d => d.Id).ToHashSet();
                var col = jobs.Count(j => j.DayId is Guid x && ids.Contains(x) && j.Status == FleetJobStatus.Collected);
                var f = g.Sum(d => d.FuelCostAed ?? 0);
                return DocRender.Row($"{v?.PlateNo} {v?.Name}".Trim(), g.Count(),
                    Math.Round(g.Sum(d => FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km), 1),
                    Math.Round(g.Sum(d => d.Litres ?? 0), 1), (double)f, col, col > 0 ? (double)(f / col) : null);
            }).ToList();
            secs.Add(new DocSection(L("Vehicles and trips"), Columns: new() { new(L("Vehicle")), new(L("Days"), "int"), new(L("Km"), "dec1"), new(L("Fuel L"), "dec1"), new(L("Fuel AED"), "aed"),
                new(L("Collections"), "int"), new(L("Fuel per collection AED"), "aed") }, Rows: rows));
        }
        if (On("days"))
        {
            var rows = days.Select(d =>
            {
                var js = jobs.Where(j => j.DayId == d.Id).ToList();
                var jids = js.Select(j => j.Id).ToHashSet();
                var its = items.Where(i => jids.Contains(i.JobId)).ToList();
                var v = vans.GetValueOrDefault(d.VehicleId);
                return DocRender.Row(Fd(DateOnly.FromDateTime(d.StartUtc.AddHours(4))), names.GetValueOrDefault(d.DriverId) ?? "—", v?.PlateNo ?? "",
                    $"{Local(d.StartUtc)} – {(d.EndUtc is null ? "…" : Local(d.EndUtc))}",
                    Math.Round(FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km, 1),
                    $"{js.Count(j => j.Status == FleetJobStatus.Collected)} / {js.Count}", its.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count),
                    its.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count), (double)its.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)));
            }).ToList();
            secs.Add(new DocSection(L("Day by day"), Columns: new() { new(L("Date")), new(L("Driver")), new(L("Vehicle")), new(L("Out – in")), new(L("Km"), "dec1"),
                new(L("Donors collected")), new(L("Items"), "int"), new(L("Rejected"), "int"), new(L("Value AED"), "aed") }, Rows: rows));
        }
        var title = L("Collections report");
        var file = DocRender.SafeName($"{title} {from:yyyy-MM-dd} to {to:yyyy-MM-dd} {string.Join(" ", who)}");
        return new DocModel(title, subtitle, lang, tiles, secs,
            L("Values are estimates: Tarahum AI finds each item's new price in the UAE and values it for its condition. Electrical items count only once tested as working."), file);
    }

    /// <summary>The day's collection report as data, for Excel: same content as the page, without photos.</summary>
    public async Task<DocModel> DayModelAsync(Guid dayId, string lang, CancellationToken ct = default)
    {
        var d = await db.FleetDays.AsNoTracking().FirstAsync(x => x.Id == dayId, ct);
        var date = DateOnly.FromDateTime(d.StartUtc.AddHours(4));
        var m = await PeriodModelAsync(date, date, d.DriverId, d.VehicleId, null, new[] { "items", "rejected", "requests", "donors" }, lang, ct);
        var ar = lang == "ar";
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == dayId).OrderBy(j => j.Sequence).ToListAsync(ct);
        var ids = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).OrderBy(i => i.CreatedUtc).ToListAsync(ct);
        string Pick(string? en, string? a) => ar && !string.IsNullOrWhiteSpace(a) ? a! : en ?? "";
        var rows = new List<DocRow>();
        foreach (var j in jobs.Where(j => j.Status == FleetJobStatus.Collected))
        {
            rows.Add(DocRender.RowS("group", $"{j.DonorName} · {AreaOf(j.Address)} · {Local(j.ArrivedUtc)}"));
            foreach (var i in items.Where(i => i.JobId == j.Id))
                rows.Add(DocRender.Row(Pick(i.Category, i.CategoryAr), i.Brand is null or "Unknown" ? "" : i.Brand, Pick(i.Description, i.DescriptionAr).Replace("Closest match:", "").Trim(), i.Count,
                    i.Condition == ItemCondition.Rejected ? (ar ? "مرفوض" : "Rejected") : i.Condition.ToString() + (i.IsElectrical ? " · " + (i.WorkingStatus == "Works" ? (ar ? "يعمل" : "works") : i.WorkingStatus == "NotWorking" ? (ar ? "لا يعمل" : "not working") : (ar ? "لم يُختبر" : "not tested")) : ""),
                    i.Condition == ItemCondition.Rejected ? null : (double)FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)));
        }
        m.Sections.Insert(0, new DocSection(ar ? "المواد حسب المتبرع" : "Items by donor",
            Columns: new() { new(ar ? "المادة" : "Item"), new(ar ? "العلامة" : "Brand"), new(ar ? "التفاصيل" : "Detail"), new(ar ? "العدد" : "Qty", "int"), new(ar ? "الحالة" : "Condition"), new(ar ? "القيمة (درهم)" : "Value AED", "aed") }, Rows: rows));
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var name = await db.Employees.AsNoTracking().Where(e => e.Id == d.DriverId).Select(e => e.FullName).FirstOrDefaultAsync(ct);
        return m with { Title = ar ? "تقرير جمع التبرعات" : "Collection report", FileName = DocRender.SafeName($"Collection report {date:yyyy-MM-dd} {v?.PlateNo} {name}") };
    }
}
