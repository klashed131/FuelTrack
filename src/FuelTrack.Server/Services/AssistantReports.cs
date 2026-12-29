// v0.17.16 (agreed with Faraz Moula, 27 Dec 2026): reports Tarahum AI can make in the chat. The AI only chooses WHICH report,
// the dates, the sorting and a filter word; the numbers always come from these queries, limited to what the person may see.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Claims;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class AssistantReports(AppDbContext db, AccessService access, FleetVehicleService fleetVehicles, SpeedService speed)
{
    /// <summary>The reports the AI may choose from (key: what it is). Shown to the AI in its prompt.</summary>
    public static readonly string[] Kinds =
    {
        "fuel-by-person: per staff member: trips, work km, personal km, fuel bills (AED, litres), card top-ups (AED)",
        "trips: staff trips one per row: date, person, km, work or personal, estimated AED, status",
        "topups: top-up requests: date, person, amount, status",
        "findings: open findings (flags) on trips and bills: date, person, severity, finding",
        "fleet-drivers: per fleet driver (supervisors/admins): working days, km, donors collected, not available, fuel AED, fines",
        "donors: donor collections one per row (supervisors/admins): date, donor, area, status, driver, items",
        "fines: road fines (supervisors/admins): date, plate, violation, AED, driver, status",
        "speeding: per fleet driver (supervisors/admins): top speed, minutes above the road speed limit, minutes over 120 km/h, harsh braking, sudden starts, night driving - use for any speeding / safe driving / driving behaviour report",
        "vehicle-costs: fleet van costs (supervisors/admins): fuel, maintenance, renewals, other, km, AED per km",
        "todo: the supervisors' open to-do items (supervisors/admins)",
    };

    public record Request(string Kind, string? From, string? To, string? SortBy, bool Desc, string? Filter, int? Top, string? Title);
    public record Table(string Title, string Subtitle, List<string> Columns, List<List<object?>> Rows, string? Note);

    static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    static DateTime U(DateOnly d) => d.ToDateTime(TimeOnly.MinValue).AddHours(-4);

    public async Task<Table?> RunAsync(ClaimsPrincipal user, Request r, CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == user.UserId(), ct);
        var to = DateOnly.TryParse(r.To, out var t) ? t : Today();
        var from = DateOnly.TryParse(r.From, out var f) ? f : new DateOnly(to.Year, to.Month, 1);
        if (from > to) (from, to) = (to, from);
        if (to.DayNumber - from.DayNumber > 400) from = to.AddDays(-400);
        var fu = U(from); var tu = U(to.AddDays(1));
        var fleetOk = me.FleetRole == FleetRole.Supervisor || me.IsSuperUser || me.Role is UserRole.Admin or UserRole.Developer or UserRole.ProcurementManager or UserRole.Manager;
        var visible = await access.VisibleEmployeeIds(user).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        string N(Guid? id) => id is Guid g ? names.GetValueOrDefault(g) ?? "" : "";
        var period = $"{from:d MMM yyyy} – {to:d MMM yyyy}";
        Table? tb = null;
        var kind = (r.Kind ?? "").Trim().ToLowerInvariant();
        if (kind.StartsWith("fleet") || kind is "donors" or "fines" or "vehicle-costs" or "todo" or "speeding")
            if (!fleetOk) return new Table("Not available", "", new() { "Note" }, new() { new() { "This report is for fleet supervisors and admins." } }, null);

        switch (kind)
        {
            case "fuel-by-person":
            {
                var trips = await db.Trips.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.StartUtc >= fu && x.StartUtc < tu && x.Status != TripStatus.Cancelled)
                    .Select(x => new { x.EmployeeId, x.IsPersonal, x.FinalDistanceKm, x.OfficialKm, x.PersonalKm }).ToListAsync(ct);
                var bills = await db.FuelReceipts.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.ReceiptUtc >= fu && x.ReceiptUtc < tu)
                    .Select(x => new { x.EmployeeId, x.TotalAed, x.Litres }).ToListAsync(ct);
                var tops = await db.CardTopUps.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.TopUpUtc >= fu && x.TopUpUtc < tu)
                    .Select(x => new { x.EmployeeId, x.AmountAed }).ToListAsync(ct);
                var ids = trips.Select(x => x.EmployeeId).Concat(bills.Select(x => x.EmployeeId)).Concat(tops.Select(x => x.EmployeeId)).Distinct();
                tb = new Table("Fuel by person", period, new() { "Person", "Trips", "Work km", "Personal km", "Fuel bills AED", "Fuel bills L", "Top-ups AED" },
                    ids.Select(id =>
                    {
                        var tr = trips.Where(x => x.EmployeeId == id).ToList();
                        var work = tr.Sum(x => x.OfficialKm ?? (x.IsPersonal ? 0 : x.FinalDistanceKm ?? 0));
                        var pers = tr.Sum(x => x.PersonalKm ?? (x.IsPersonal ? x.FinalDistanceKm ?? 0 : 0));
                        var b = bills.Where(x => x.EmployeeId == id).ToList();
                        return new List<object?> { N(id), tr.Count, Math.Round(work), Math.Round(pers), Math.Round(b.Sum(x => x.TotalAed), 2), Math.Round(b.Sum(x => x.Litres), 1),
                            Math.Round(tops.Where(x => x.EmployeeId == id).Sum(x => x.AmountAed), 2) };
                    }).ToList(), null);
                break;
            }
            case "trips":
            {
                var l = await db.Trips.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.StartUtc >= fu && x.StartUtc < tu && x.Status != TripStatus.Cancelled)
                    .OrderByDescending(x => x.StartUtc).Take(1500).ToListAsync(ct);
                tb = new Table("Trips", period, new() { "Date", "Person", "From", "To", "Km", "Type", "Est. AED", "Status" },
                    l.Select(x => new List<object?> { x.StartUtc.AddHours(4).ToString("yyyy-MM-dd HH:mm"), N(x.EmployeeId), x.StartPlace, x.EndPlace, x.FinalDistanceKm is double k ? Math.Round(k, 1) : null,
                        x.IsPersonal ? "Personal" : "Work", x.EstimatedCostAed is decimal c ? Math.Round(c, 2) : null, x.Status.ToString() }).ToList(), null);
                break;
            }
            case "topups":
            {
                var l = await db.TopUpRequests.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.CreatedUtc >= fu && x.CreatedUtc < tu).OrderByDescending(x => x.CreatedUtc).Take(1000).ToListAsync(ct);
                tb = new Table("Top-up requests", period, new() { "Date", "Person", "Kind", "Amount AED", "Status" },
                    l.Select(x => new List<object?> { x.CreatedUtc.AddHours(4).ToString("yyyy-MM-dd"), N(x.EmployeeId), x.Kind.ToString(), Math.Round(x.RequestedAmountAed, 2), x.Status.ToString() }).ToList(), null);
                break;
            }
            case "findings":
            {
                var l = await db.Flags.AsNoTracking().Where(x => visible.Contains(x.EmployeeId) && x.Status == FlagStatus.Open && x.CreatedUtc >= fu && x.CreatedUtc < tu)
                    .OrderByDescending(x => x.Severity).ThenByDescending(x => x.CreatedUtc).Take(1000).ToListAsync(ct);
                tb = new Table("Open findings", period, new() { "Date", "Person", "Severity", "Finding" },
                    l.Select(x => new List<object?> { x.CreatedUtc.AddHours(4).ToString("yyyy-MM-dd"), N(x.EmployeeId), x.Severity.ToString(), x.Message }).ToList(), null);
                break;
            }
            case "fleet-drivers":
            {
                // v0.17.17: the day's km as the drivers' scores work it out (a misread odometer photo no longer gives a million km)
                var days = (await db.FleetDays.AsNoTracking().Where(x => x.StartUtc >= fu && x.StartUtc < tu).ToListAsync(ct))
                    .Select(x => new { x.DriverId, Km = FuelTrack.Core.Calc.FleetCalc.DayKm(x.StartOdometerKm, x.EndOdometerKm, x.AiStartKm, x.AiEndKm, x.GpsKm, x.StartUtc, x.EndUtc, x.TrackerKm).Km, x.FuelCostAed }).ToList();
                var jobs = await db.FleetJobs.AsNoTracking().Where(x => x.Date >= from && x.Date <= to && x.DriverId != null).Select(x => new { x.DriverId, x.Status }).ToListAsync(ct);
                var fines = await db.FleetFines.AsNoTracking().Where(x => x.DriverId != null && x.Status == "Confirmed" && x.OccurredUtc >= fu && x.OccurredUtc < tu).Select(x => new { x.DriverId, x.AmountAed }).ToListAsync(ct);
                tb = new Table("Fleet drivers", period, new() { "Driver", "Days", "Km", "Collected", "Not available", "Fuel AED", "Fines", "Fines AED" },
                    days.Select(x => x.DriverId).Distinct().Select(id =>
                    {
                        var d = days.Where(x => x.DriverId == id).ToList();
                        var km = d.Sum(x => x.Km);
                        var fi = fines.Where(x => x.DriverId == id).ToList();
                        return new List<object?> { N(id), d.Count, Math.Round(km), jobs.Count(x => x.DriverId == id && x.Status == FleetJobStatus.Collected),
                            jobs.Count(x => x.DriverId == id && x.Status == FleetJobStatus.NotAvailable), Math.Round(d.Sum(x => x.FuelCostAed ?? 0), 2), fi.Count, Math.Round(fi.Sum(x => x.AmountAed ?? 0), 2) };
                    }).ToList(), null);
                break;
            }
            case "speeding":
            {
                var l = await new FuelTrack.Server.Controllers.FleetInsightsController(db, speed).SpeedingAsync(from, to, ct);
                tb = new Table("Driver speeding and driving", period, new() { "Driver", "Days", "Km", "Top speed km/h", "Minutes over road limit", "Minutes over 120 km/h", "Over limit per 100 km", "Harsh braking", "Sudden starts", "Night minutes" },
                    l.Select(x => new List<object?> { N(x.DriverId), x.Days, x.Km, x.TopKmh is double tk ? Math.Round(tk) : null, x.OverLimitMin, x.Over120Min,
                        x.Km > 5 ? Math.Round(x.OverLimitMin * 100 / x.Km, 1) : null, x.HarshBrakes, x.HarshAccels, x.NightMin }).OrderByDescending(r => r[4] is double d ? d : 0).ToList(),
                    "Road limits come from TomTom when its key is set; otherwise 100 km/h is used for vans.");
                break;
            }
            case "donors":
            {
                var l = await db.FleetJobs.AsNoTracking().Where(x => x.Date >= from && x.Date <= to).OrderByDescending(x => x.Date).ThenBy(x => x.Sequence).Take(2000).ToListAsync(ct);
                tb = new Table("Donor collections", period, new() { "Date", "Donor", "Phone", "Address", "Status", "Driver", "Items" },
                    l.Select(x => new List<object?> { x.Date.ToString("yyyy-MM-dd"), x.DonorName, x.DonorPhone, x.Address, x.Status.ToString(), N(x.DriverId), x.Items }).ToList(), null);
                break;
            }
            case "fines":
            {
                var l = await db.FleetFines.AsNoTracking().Where(x => (x.OccurredUtc ?? x.CreatedUtc) >= fu && (x.OccurredUtc ?? x.CreatedUtc) < tu).OrderByDescending(x => x.OccurredUtc).Take(1000).ToListAsync(ct);
                tb = new Table("Road fines", period, new() { "Date", "Plate", "Violation", "Place", "AED", "Black points", "Driver", "Status" },
                    l.Select(x => new List<object?> { x.OccurredUtc?.AddHours(4).ToString("yyyy-MM-dd HH:mm"), x.PlateText, x.Violation, x.Place, x.AmountAed, x.BlackPoints,
                        N(x.DriverId ?? x.SuggestedDriverId), x.Status }).ToList(), null);
                break;
            }
            case "vehicle-costs":
            {
                var rows = new List<List<object?>>();
                foreach (var v in await db.FleetVehicles.AsNoTracking().Where(x => x.IsActive).ToListAsync(ct))
                {
                    var c = await fleetVehicles.CostsAsync(v, from, to, ct);
                    var total = c.Fuel + c.Maintenance + c.Renewals + c.Other;
                    rows.Add(new() { v.PlateNo, v.Make ?? v.Type, Math.Round(c.Fuel), Math.Round(c.Maintenance), Math.Round(c.Renewals), Math.Round(c.Other), Math.Round(total), Math.Round(c.Km),
                        c.Km > 0 ? Math.Round(total / (decimal)c.Km, 2) : null });
                }
                tb = new Table("Fleet van costs", period, new() { "Plate", "Vehicle", "Fuel AED", "Maintenance AED", "Renewals AED", "Other AED", "Total AED", "Km", "AED per km" }, rows, null);
                break;
            }
            case "todo":
            {
                var l = await db.SupervisorTasks.AsNoTracking().Where(x => !x.Done).OrderBy(x => x.DueDate).ToListAsync(ct);
                tb = new Table("Open to-do items", $"as of {Today():d MMM yyyy}", new() { "Due", "Kind", "Item" },
                    l.Select(x => new List<object?> { x.DueDate?.ToString("yyyy-MM-dd"), x.Kind, x.Title }).ToList(), null);
                break;
            }
            default: return null;
        }
        // filter word, sorting and top N, as the person asked
        if (!string.IsNullOrWhiteSpace(r.Filter))
        {
            var w = r.Filter.Trim();
            tb.Rows.RemoveAll(row => !row.Any(c => c?.ToString()?.Contains(w, StringComparison.OrdinalIgnoreCase) == true));
        }
        var si = r.SortBy is null ? -1 : tb.Columns.FindIndex(c => c.Equals(r.SortBy, StringComparison.OrdinalIgnoreCase));
        if (si < 0 && r.SortBy is not null) si = tb.Columns.FindIndex(c => c.Contains(r.SortBy, StringComparison.OrdinalIgnoreCase));
        if (si >= 0)
        {
            int Cmp(List<object?> a, List<object?> b)
            {
                var x = a[si]; var y = b[si];
                if (x is null && y is null) return 0; if (x is null) return 1; if (y is null) return -1;
                var c = x is IConvertible && y is IConvertible && double.TryParse(x.ToString(), out var dx) && double.TryParse(y.ToString(), out var dy)
                    ? dx.CompareTo(dy) : string.Compare(x.ToString(), y.ToString(), StringComparison.OrdinalIgnoreCase);
                return r.Desc ? -c : c;
            }
            tb.Rows.Sort(Cmp);
        }
        if (r.Top is > 0 && tb.Rows.Count > r.Top) tb.Rows.RemoveRange(r.Top.Value, tb.Rows.Count - r.Top.Value);
        return tb with { Title = string.IsNullOrWhiteSpace(r.Title) ? tb.Title : r.Title.Trim() };
    }
}
