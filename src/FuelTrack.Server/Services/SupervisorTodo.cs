// v0.17.3 (agreed with Faraz Moula, 26 Dec 2026): the fleet supervisors' to-do list. Items are made by the system:
//  - vehicle documents (registration, insurance, permits) and drivers' licences running out (30 days before)
//  - service (date or km) and oil change (the km read from the workshop bill) coming up
//  - the monthly ENOC VIP statement (last month's, by the 5th)
//  - the weekly fines and Salik check (RTA / Dubai Police), by Wednesday
//  - planning tomorrow's donors (by 3 pm; the admin is told at 5 pm)
// Each item is reminded 30, 7 and 1 day before and every day once overdue, closes by itself when the upload or record is
// made, and the admin is told when it is 3 days overdue. (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class SupervisorTodo(IServiceScopeFactory scopes, ILogger<SupervisorTodo> log) : BackgroundService
{
    public static DateTime DubaiNow => DateTime.UtcNow.AddHours(4);
    public static DateOnly Today => DateOnly.FromDateTime(DubaiNow);
    public static bool WorkDay(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    public static DateOnly NextWorkDay(DateOnly d) { var x = d.AddDays(1); while (!WorkDay(x)) x = x.AddDays(1); return x; }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RefreshAsync(scopes, stop); ProblemLog.Current?.Resolve("todo-refresh"); }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                log.LogWarning(ex, "Supervisor to-do");
                // v0.17.14 (audit): shown on the Problems page, so a to-do list that stopped updating is noticed
                ProblemLog.Current?.Report("todo-refresh", "To-do", "The supervisors' to-do list could not be updated", ProblemLog.Detail(ex), "#/fleet?t=todo");
            }
            await Task.Delay(TimeSpan.FromMinutes(15), stop);
        }
    }

    record Want(string Key, string Kind, string Title, string Body, string Link, Guid? VehicleId = null, Guid? EmployeeId = null, DateOnly? Due = null, double? DueKm = null, double? NowKm = null);

    /// <summary>Makes, updates, closes and reminds the to-do items. Also run straight after an upload (so it closes at once).</summary>
    /// <summary>v0.17.27: vehicle work goes to the primary inspector; the rest to the other supervisors.</summary>
    public static readonly HashSet<string> CareKinds = new() { "Document", "Service", "Oil", "Inspection", "Fix", "Papers", "Enoc", "Fines" };
    public static List<Guid> AssigneesOf(string kind, FuelTrack.Core.Rules.RuleSettings r, List<Guid> sups)
    {
        if (CareKinds.Contains(kind) && r.PrimaryInspectorId is Guid p && sups.Contains(p)) return new() { p };
        var rest = r.PrimaryInspectorId is Guid pi ? sups.Where(x => x != pi).ToList() : sups;
        return rest.Count > 0 ? rest : sups;
    }

    public static async Task RefreshAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var vehicles = scope.ServiceProvider.GetRequiredService<FleetVehicleService>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var today = Today; var now = DubaiNow;
        var want = new List<Want>();

        // 1. documents and service (the existing renewals list, 30 days ahead)
        foreach (var r in await vehicles.RenewalsAsync(30, ct))
        {
            var isService = r.What == "Service";
            var key = $"{(isService ? "svc" : "doc")}:{r.VehicleId}:{r.What}:{r.Due?.ToString("yyyy-MM-dd") ?? r.DueKm?.ToString("0")}";
            var what = r.What == "Registration" ? "Registration (Mulkiya)" : r.What;
            var when = r.Due is DateOnly d ? (d < today ? $"ran out on {d:dd MMM yyyy}" : $"runs out on {d:dd MMM yyyy}") : $"is due at {r.DueKm:N0} km";
            if (isService) when = r.Due is DateOnly d2 ? $"is due on {d2:dd MMM yyyy}" : $"is due at {r.DueKm:N0} km";
            var nowKm = await db.FleetVehicles.AsNoTracking().Where(x => x.Id == r.VehicleId).Select(x => x.LastOdometerKm).FirstOrDefaultAsync(ct)
                ?? await db.Vehicles.AsNoTracking().Where(x => x.Id == r.VehicleId).Select(x => x.LastOdometerKm).FirstOrDefaultAsync(ct);   // v0.17.15: Tarahum cars too
            want.Add(new Want(key, isService ? "Service" : "Document", $"{r.PlateNo}: {what}", $"{what} for {r.PlateNo} {when}. " +
                (isService ? "Book the service and upload the workshop bill in Vehicle care." : "Renew it and upload the new paper in Vehicle care (Upload bills)."),
                $"#/care/{r.VehicleId}", r.VehicleId, null, r.Due, r.DueKm, nowKm));
        }
        // 2. oil change (km read from the bill)
        // v0.17.15: fleet vans and Tarahum cars
        var oilCars = (await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive && (v.OilNextKm != null || v.OilNextDate != null)).ToListAsync(ct)).Select(v => ((IServicedVehicle)v, v.PlateNo))
            .Concat((await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool") && (v.OilNextKm != null || v.OilNextDate != null)).ToListAsync(ct))
                .Select(v => ((IServicedVehicle)v, v.PlateNumber)));
        foreach (var (v, plateNo) in oilCars)
        {
            var byKm = v.OilNextKm is double nk && v.LastOdometerKm is double lk && lk >= nk - 500;
            var byDate = v.OilNextDate is DateOnly nd && nd <= today.AddDays(14);
            if (!byKm && !byDate) continue;
            var key = $"oil:{v.Id}:{v.OilNextKm?.ToString("0") ?? v.OilNextDate?.ToString("yyyy-MM-dd")}";
            var left = v.OilNextKm is double n2 && v.LastOdometerKm is double l2 ? n2 - l2 : (double?)null;
            want.Add(new Want(key, "Oil", $"{plateNo}: oil change", $"Oil change for {plateNo} " +
                (left is double kmLeft ? (kmLeft <= 0 ? $"is {-kmLeft:N0} km overdue (due at {v.OilNextKm:N0} km, now {v.LastOdometerKm:N0} km)." : $"is due in {kmLeft:N0} km (at {v.OilNextKm:N0} km).") : $"is due on {v.OilNextDate:dd MMM yyyy}.") +
                $" Taken from: {v.OilNextSource ?? "the last bill"}. Upload the workshop bill in Vehicle care afterwards.", $"#/care/{v.Id}", v.Id, null, v.OilNextDate, v.OilNextKm, v.LastOdometerKm));
        }
        // 2b. v0.17.15 (agreed 26 Dec 2026): weekly inspection and checklist due, and checklist issues not fixed yet (vans and Tarahum cars)
        var fleetRefs = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new { v.Id, Plate = v.PlateNo }).ToListAsync(ct);
        var carRefs = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")).Select(v => new { v.Id, Plate = v.PlateNumber }).ToListAsync(ct);
        var careAll = fleetRefs.Concat(carRefs).ToList();
        var careIds = careAll.Select(v => v.Id).ToList();
        var nextI = await db.VehicleInspections.AsNoTracking().Where(i => careIds.Contains(i.VehicleId) && i.Status == "Done").GroupBy(i => i.VehicleId).Select(g => new { g.Key, Next = g.Max(i => i.NextDate) }).ToDictionaryAsync(x => x.Key, x => x.Next, ct);
        var nextC = await db.VehicleChecks.AsNoTracking().Where(c => careIds.Contains(c.VehicleId)).GroupBy(c => c.VehicleId).Select(g => new { g.Key, Next = g.Max(c => c.NextDate) }).ToDictionaryAsync(x => x.Key, x => x.Next, ct);
        foreach (var v in careAll)
        {
            var ni = nextI.GetValueOrDefault(v.Id); var nc = nextC.GetValueOrDefault(v.Id);
            var iDue = ni is null || ni <= today; var cDue = nc is null || nc <= today;
            if (!iDue && !cDue) continue;
            var dues = new[] { iDue ? ni : null, cDue ? nc : null }.Where(d => d is not null).Select(d => d!.Value).ToList();
            DateOnly? first = dues.Count > 0 ? dues.Min() : null;
            var what = iDue && cDue ? "weekly inspection and checklist" : iDue ? "weekly inspection" : "weekly checklist";
            want.Add(new Want($"insp:{v.Id}:{first?.ToString("yyyy-MM-dd") ?? "never"}", "Inspection", $"{v.Plate}: {what}",
                $"The {what} for {v.Plate} {(first is DateOnly f ? (f < today ? $"was due on {f:dd MMM}" : "is due today") : "has never been done")}. Open the vehicle in Vehicle care and start it.",
                $"#/care/{v.Id}", v.Id, null, first ?? today));
        }
        // 2c. v0.17.26 (agreed 28 Dec 2026): the required papers and details of each vehicle (mulkiya, insurance and 7 details)
        var reads = 0;
        foreach (var v in careAll)
        {
            var (md, mdoc) = await VehiclePapers.MissingAsync(db, v.Id, ct);
            // v0.17.28: papers already uploaded are read by Tarahum AI first (2 vehicles a round), so only what is really missing is asked for
            if (md.Count > 0 && reads < 2)
            {
                try
                {
                    var care = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<FuelTrack.Server.Controllers.VehicleCareController>(scope.ServiceProvider);
                    var (_, _, n) = await care.ReadStoredPapersAsync(v.Id, ct);
                    if (n > 0) { reads++; (md, mdoc) = await VehiclePapers.MissingAsync(db, v.Id, ct); }
                }
                catch { }
            }
            if (md.Count == 0 && mdoc.Count == 0) continue;
            var what = string.Join(", ", mdoc.Select(x => x + " (document)").Concat(md));
            want.Add(new Want($"papers:{v.Id}", "Papers", $"{v.Plate}: papers missing",
                $"Missing for {v.Plate}: {what}. Open the vehicle in Vehicle care > Papers and upload the mulkiya or insurance - Tarahum AI reads and fills the details - or type them.",
                $"#/care/{v.Id}", v.Id, null, today));
        }
        var plateOf = careAll.ToDictionary(v => v.Id, v => v.Plate);
        foreach (var c in await db.VehicleChecks.AsNoTracking().Where(c => c.OpenIssues > 0 && careIds.Contains(c.VehicleId)).ToListAsync(ct))
        {
            var plate = plateOf.GetValueOrDefault(c.VehicleId) ?? c.Plate;
            want.Add(new Want($"fix:{c.Id}", "Fix", $"{plate}: {c.OpenIssues} checklist {(c.OpenIssues == 1 ? "item" : "items")} to fix",
                $"The checklist of {c.Date:dd MMM} for {plate} found {c.OpenIssues} {(c.OpenIssues == 1 ? "item" : "items")} missing or not OK" +
                (string.IsNullOrWhiteSpace(c.CorrectiveAction) ? "." : $". Corrective action: {c.CorrectiveAction}.") + " Mark each one fixed on the vehicle in Vehicle care.",
                $"#/care/{c.VehicleId}", c.VehicleId, null, c.Date.AddDays(7)));
        }
        // 3. drivers' licences
        foreach (var e in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.LicenceExpiry != null && e.LicenceExpiry <= today.AddDays(30)).ToListAsync(ct))
            want.Add(new Want($"lic:{e.Id}:{e.LicenceExpiry:yyyy-MM-dd}", "Licence", $"{e.FullName}: driving licence", $"{e.FullName}'s driving licence " +
                (e.LicenceExpiry < today ? $"ran out on {e.LicenceExpiry:dd MMM yyyy}" : $"runs out on {e.LicenceExpiry:dd MMM yyyy}") + ". Ask for the renewed licence and update the date on the employee.", "#/employees", null, e.Id, e.LicenceExpiry));
        // 4. ENOC statement: last month's, from the 1st, due the 5th
        var lastMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        want.Add(new Want($"enoc:{lastMonth:yyyy-MM}", "Enoc", $"ENOC statement for {lastMonth:MMMM yyyy}", $"Upload the ENOC VIP statement for {lastMonth:MMMM yyyy} (Fleet > Vehicles & costs > Upload ENOC VIP statement). It checks every fill against the trips.",
            "#/fleet?t=vehicles", Due: new DateOnly(today.Year, today.Month, 5)));
        // 5. fines and Salik: each week, by Wednesday
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        want.Add(new Want($"fines:{monday:yyyy-MM-dd}", "Fines", $"Fines and Salik check (week of {monday:dd MMM})", "Check RTA and Dubai Police fines and Salik for all Tarahum vehicles. Upload any fine (Fleet > Drivers > Fines); if there is nothing new, tick \"Checked, nothing new\".",
            "#/fleet?t=drivers&v=fines", Due: monday.AddDays(2)));
        // 6. plan the next working day's donors, from 3 pm
        if (WorkDay(today) && now.Hour >= 15)
        {
            var next = NextWorkDay(today);
            want.Add(new Want($"plan:{next:yyyy-MM-dd}", "Plan", $"Plan the donors for {next:dddd d MMM}", $"No donors are planned for {next:dddd d MMM} yet. Plan the day; Nearby donors suggests donors close to the route.",
                $"#/fleet?t=schedule&near={next:yyyy-MM-dd}", Due: today));
        }

        var keys = want.Select(w => w.Key).ToList();
        var existing = await db.SupervisorTasks.Where(t => keys.Contains(t.Key) || !t.Done).ToListAsync(ct);
        foreach (var w in want)
        {
            var t = existing.FirstOrDefault(x => x.Key == w.Key);
            if (t is null)
            {
                t = new SupervisorTask { Key = w.Key, Kind = w.Kind };
                db.SupervisorTasks.Add(t); existing.Add(t);
            }
            if (t.Done) continue;
            t.Title = w.Title; t.Body = w.Body; t.Link = w.Link; t.VehicleId = w.VehicleId; t.EmployeeId = w.EmployeeId; t.DueDate = w.Due; t.DueKm = w.DueKm; t.NowKm = w.NowKm;
        }
        await db.SaveChangesAsync(ct);

        // close what is done (by itself)
        foreach (var t in existing.Where(t => !t.Done))
        {
            string? why = null;
            switch (t.Kind)
            {
                case "Document" or "Service" or "Licence" or "Oil" or "Inspection" or "Fix" or "Papers":
                    if (!keys.Contains(t.Key)) why = t.Kind switch { "Papers" => "All papers and details filled", "Licence" => "New licence date entered", "Oil" => "Oil change bill uploaded", "Service" => "Service bill uploaded",
                        "Inspection" => "Inspection / checklist done", "Fix" => "Fixed", _ => "Renewed: new paper uploaded" };
                    break;
                case "Enoc":
                    var m = DateOnly.ParseExact(t.Key[5..] + "-01", "yyyy-MM-dd");
                    var from = m.ToDateTime(TimeOnly.MinValue).AddHours(-4); var to = m.AddMonths(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
                    if (await db.FleetFuelFills.AnyAsync(f => f.Utc >= to.AddDays(-4) && f.Utc < to, ct)) why = "ENOC statement uploaded";
                    break;
                case "Fines":
                    var wk = DateOnly.ParseExact(t.Key[6..], "yyyy-MM-dd").ToDateTime(TimeOnly.MinValue).AddHours(-4);
                    if (await db.FleetFines.AnyAsync(f => f.CreatedUtc >= wk, ct)) why = "Fines uploaded this week";
                    break;
                case "Plan":
                    var day = DateOnly.ParseExact(t.Key[5..], "yyyy-MM-dd");
                    if (await db.FleetJobs.AnyAsync(j => j.Date == day && j.Status != FleetJobStatus.Cancelled, ct)) why = "Donors planned";
                    else if (day <= today)
                    {
                        // v0.17.15 (agreed 26 Dec 2026): kept as Missed, and the admin is told, instead of looking done
                        why = "Missed: the day came with no donors planned";
                        audit.Notify(null, UserRole.Admin, "Missed: " + t.Title, $"Nobody planned the donors for {day:dddd d MMM}. The day started with no donors planned.", "#/todo");
                    }
                    break;
            }
            if (why is not null) { t.Done = true; t.DoneUtc = DateTime.UtcNow; t.DoneNote = why; t.UpdatedUtc = DateTime.UtcNow; }
        }
        await db.SaveChangesAsync(ct);

        // reminders: 30, 7, 1 day before, on the day and every day overdue; the admin at 3 days overdue (planning: at 5 pm)
        var supRows = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var sups = supRows.Select(x => x.Id).ToList();
        var supName = supRows.ToDictionary(x => x.Id, x => x.FullName);
        var rules = await new SettingsService(db).GetAsync();
        foreach (var t in existing.Where(t => !t.Done))
        {
            var stages = (t.RemindedStages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            string? stage = null; var overdueDays = 0;
            var kmOver = t.DueKm is double dk && t.NowKm is double nk2 && nk2 >= dk;
            if (t.DueDate is DateOnly due && !(t.Kind is "Oil" or "Service" && t.DueKm is not null))
            {
                var left = due.DayNumber - today.DayNumber;
                overdueDays = Math.Max(0, -left);
                stage = left < 0 ? "od:" + today.ToString("yyyy-MM-dd") : left == 0 ? "0" : left <= 1 ? "1" : left <= 7 ? "7" : left <= 30 ? "30" : null;
                if (t.Kind == "Plan") stage = "plan";
                if (t.Kind is "Inspection" or "Fix" && stage is not null) stage = stage.StartsWith("od:") || stage == "0" ? "due" : null;   // v0.17.15: told once, not every day
                if (t.Kind == "Papers") { stage = "wk:" + today.AddDays(-(((int)today.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd"); overdueDays = 0; }   // v0.17.26: once a week until filled
            }
            else if (t.DueKm is not null)
            {
                var first = stages.FirstOrDefault(x => x.StartsWith("kmdue@"));
                if (kmOver && first is null) { first = "kmdue@" + today.ToString("yyyy-MM-dd"); stages.Add(first); }
                overdueDays = first is null ? 0 : today.DayNumber - DateOnly.ParseExact(first[6..], "yyyy-MM-dd").DayNumber;
                stage = kmOver ? "od:" + today.ToString("yyyy-MM-dd") : "soon";
            }
            if (stage is not null && !stages.Contains(stage))
            {
                if (!(stage.StartsWith("od:") && now.Hour < 8))   // overdue reminders from 8 am
                {
                    foreach (var s in AssigneesOf(t.Kind, rules, sups)) audit.Notify(s, null, "To-do: " + t.Title, t.Body ?? t.Title, "#/todo");
                    if (sups.Count == 0) audit.Notify(null, UserRole.Admin, "To-do: " + t.Title, t.Body ?? t.Title, "#/todo");
                    stages.Add(stage);
                }
            }
            // v0.17.27: late tasks go to the head of supervisors first (3 days / 5 pm), then to the admin (5 days / 7 pm)
            var head = rules.HeadNow;   // v0.17.32: whoever acts for the head while he is on leave
            var toHead = t.Kind == "Plan" ? now.Hour >= 17 : overdueDays >= 3;
            var toAdmin = head is null ? toHead : t.Kind == "Plan" ? now.Hour >= 19 : overdueDays >= 5;
            var hs = (t.RemindedStages ?? "").Contains("head!") || stages.Contains("head!");
            if (toHead && head is Guid hid && !hs)
            {
                audit.Notify(hid, null, (t.Kind == "Plan" ? "Not planned yet: " : "Overdue 3 days: ") + t.Title, (t.Body ?? t.Title) + $" (for {string.Join(", ", AssigneesOf(t.Kind, rules, sups).Select(x => supName.GetValueOrDefault(x) ?? ""))})", "#/todo");
                stages.Add("head!");
            }
            if (toAdmin && t.EscalatedUtc is null)
            {
                audit.Notify(null, UserRole.Admin, (t.Kind == "Plan" ? "Not planned yet: " : head is null ? "Overdue 3 days: " : "Overdue 5 days: ") + t.Title, t.Body ?? t.Title, "#/todo");
                t.EscalatedUtc = DateTime.UtcNow;
            }
            t.RemindedStages = string.Join(",", stages);
        }
        await db.SaveChangesAsync(ct);

        // v0.17.31 (agreed 28 Dec 2026): items collected but not received at the warehouse. 5 pm the same day to the warehouse receiver
        // (and backup); 9 am the next morning again, also to the head of supervisors; still open after 2 days, the admin too.
        if (now.Hour >= 9)
        {
            try
            {
                var since = today.AddDays(-60);
                var openW = await (from i in db.FleetItems.AsNoTracking()
                                   join j in db.FleetJobs.AsNoTracking() on i.JobId equals j.Id
                                   where j.Status == FleetJobStatus.Collected && j.Date >= since && j.Date <= today && i.Condition != ItemCondition.Rejected && i.ReceiveStatus == null
                                   select new { j.Date, i.Count }).ToListAsync(ct);
                var receivers = new[] { rules.WarehouseReceiverId, rules.WarehouseBackupId }.OfType<Guid>().Distinct().ToList();
                if (receivers.Count == 0) receivers = sups.ToList();   // nobody chosen yet: every supervisor
                const string link = "#/fleet?t=warehouse&v=receive";
                async Task Once(string key, Func<Task> send)
                {
                    if (await db.AppSettings.AnyAsync(x => x.Key == key, ct)) return;
                    await send();
                    db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
                    await db.SaveChangesAsync(ct);
                }
                var todays = openW.Where(x => x.Date == today).ToList();
                if (now.Hour >= 17 && todays.Count > 0)
                    await Once($"WH.Remind.{today:yyyy-MM-dd}.pm", () =>
                    {
                        foreach (var id in receivers) audit.Notify(id, null, "Warehouse: items not received yet",
                            $"{todays.Sum(x => x.Count)} items collected today are not received at the warehouse yet. Check each one (received, missing or damaged) and finish the receiving list.", link);
                        return Task.CompletedTask;
                    });
                var older = openW.Where(x => x.Date < today).ToList();
                if (now.Hour >= 9 && older.Count > 0)
                    await Once($"WH.Remind.{today:yyyy-MM-dd}.am", () =>
                    {
                        var oldest = older.Min(x => x.Date);
                        var body = $"{older.Sum(x => x.Count)} collected items are still not received at the warehouse (oldest from {oldest:d MMM}). Please finish the receiving list today.";
                        foreach (var id in receivers) audit.Notify(id, null, "Warehouse receiving overdue", body, link);
                        if (rules.HeadNow is Guid hd && !receivers.Contains(hd)) audit.Notify(hd, null, "Warehouse receiving overdue", body, link);
                        var late2 = older.Where(x => x.Date <= today.AddDays(-2)).ToList();
                        if (late2.Count > 0) audit.Notify(null, UserRole.Admin, "Warehouse receiving 2+ days late",
                            $"{late2.Sum(x => x.Count)} items collected 2 or more days ago are still not received at the warehouse.", link);
                        return Task.CompletedTask;
                    });
            }
            catch (Exception ex) { ProblemLog.Current?.Report("wh-remind", "Warehouse", "Warehouse receiving reminders failed", ex.Message); }
        }

        // v0.17.29 (agreed 28 Dec 2026): Thursday weekly collections report for the admin and the head of supervisors
        if (now.DayOfWeek == DayOfWeek.Thursday && now.Hour >= 15)
        {
            var wkey = "Weekly.Collections." + today.ToString("yyyy-MM-dd");
            if (!await db.AppSettings.AnyAsync(x => x.Key == wkey, ct))
            {
                try
                {
                    var cv = new CostValueService(db);
                    var (n, p, f0, _) = await cv.WeekAsync(today, ct);
                    string Ch(decimal a, decimal b) => CostValueService.Change(a, b);
                    var body = $"{f0:d MMM} – {today:d MMM}: {n.DonorsCollected} donors collected ({Ch(n.DonorsCollected, p.DonorsCollected)} vs last week), {n.DonorsNot} not collected, " +
                               $"{n.ItemsCollected:N0} items ({Ch(n.ItemsCollected, p.ItemsCollected)}), {n.ItemsRejected} rejected. Donations about {n.ValueAed:N0} AED ({Ch(n.ValueAed, p.ValueAed)}), " +
                               $"cost {n.CostAed:N0} AED (fuel {n.FuelAed:N0}, maintenance {n.MaintenanceAed:N0}, papers {n.RenewalsAed:N0}). Open the report for the details and the PDF.";
                    var link = $"#/fleet?t=reports&k=weekly&to={today:yyyy-MM-dd}";
                    audit.Notify(null, UserRole.Admin, "Weekly collections report", body, link);
                    if (rules.HeadNow is Guid hd) audit.Notify(hd, null, "Weekly collections report", body, link);
                    db.AppSettings.Add(new AppSetting { Key = wkey, Value = DateTime.UtcNow.ToString("o") });
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex) { ProblemLog.Current?.Report("weekly-report", "Reports", "Weekly collections report could not be made", ex.Message); }
            }
        }
        // v0.17.27 (agreed 28 Dec 2026): Thursday afternoon summary for the head of supervisors, to arrange the work with the team by Monday
        if (rules.HeadNow is Guid headId && now.DayOfWeek == DayOfWeek.Thursday && now.Hour >= 14)
        {
            var key = "Head.Weekly." + today.ToString("yyyy-MM-dd");
            if (!await db.AppSettings.AnyAsync(x => x.Key == key, ct))
            {
                var open = await db.SupervisorTasks.AsNoTracking().Where(t => !t.Done).ToListAsync(ct);
                var weekAgo = DateTime.UtcNow.AddDays(-7);
                var doneWeek = await db.SupervisorTasks.AsNoTracking().Where(t => t.Done && t.DoneUtc >= weekAgo).ToListAsync(ct);
                bool Late(SupervisorTask t) => t.DueKm is double dk && t.NowKm is double nk ? nk >= dk : t.DueDate < today;
                var nextMon = today.AddDays(4);
                var lines = new List<string> { $"This week: {doneWeek.Count(t => !(t.DoneNote ?? "").StartsWith("Missed"))} tasks done, {doneWeek.Count(t => (t.DoneNote ?? "").StartsWith("Missed"))} missed. Open now: {open.Count}, of them {open.Count(Late)} overdue." };
                foreach (var id in sups)
                {
                    var mineOpen = open.Where(t => AssigneesOf(t.Kind, rules, sups).Contains(id)).ToList();
                    if (mineOpen.Count == 0) continue;
                    var late = mineOpen.Where(Late).Select(t => t.Title).Take(4).ToList();
                    lines.Add($"{supName[id]}: {mineOpen.Count} open, {mineOpen.Count(Late)} overdue{(late.Count > 0 ? " (" + string.Join("; ", late) + ")" : "")}.");
                }
                var soon = open.Where(t => t.DueDate is DateOnly d && d >= today && d <= nextMon).Select(t => t.Title).Take(6).ToList();
                if (soon.Count > 0) lines.Add("Due by Monday: " + string.Join("; ", soon) + ".");
                audit.Notify(headId, null, "Weekly summary for the team", string.Join("\n", lines), "#/fleet?t=todo");
                db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
