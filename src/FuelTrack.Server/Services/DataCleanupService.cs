using System.Text.RegularExpressions;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>v0.14.2: "Clean data" for the developer: remove test donors (with their visits, pictures, items and voice notes),
/// set fuel card balances, and the go-live "Fresh start" that backs everything up and then deletes all collection and fuel
/// history. Staff, cars (with fuel rates), fuel cards, places, prices, settings and keys are kept.</summary>
public class DataCleanupService(AppDbContext db, FileStorage files, AuditService audit, IConfiguration config, ILogger<DataCleanupService> log)
{
    private static readonly Regex TestWords = new(@"\b(test|testing|demo|dummy|sample|trial)\b|تجربة|تجربه|اختبار|تيست", RegexOptions.IgnoreCase);

    public static string KeyOf(FleetJob j) => FleetCalc.DonorKey(j.DonorPhone, j.DonorName) ?? "job:" + j.Id.ToString("N");

    public record DonorRow(string Key, string Name, string? Phone, string? Address, int Visits, int Items, int Photos,
        DateOnly First, DateOnly Last, bool LooksTest);

    public async Task<List<DonorRow>> DonorsAsync(CancellationToken ct)
    {
        var jobs = await db.FleetJobs.AsNoTracking()
            .Select(j => new { j.Id, j.DonorName, j.DonorPhone, j.Address, j.Notes, j.Items, j.Date, j.OutcomePhotoPath }).ToListAsync(ct);
        var items = await db.FleetItems.AsNoTracking().GroupBy(i => i.JobId)
            .Select(g => new { g.Key, N = g.Count(), P = g.Select(i => i.PhotoId).Distinct().Count() }).ToListAsync(ct);
        var byJob = items.ToDictionary(x => x.Key);
        return jobs.GroupBy(j => FleetCalc.DonorKey(j.DonorPhone, j.DonorName) ?? "job:" + j.Id.ToString("N"))
            .Select(g =>
            {
                var last = g.OrderByDescending(j => j.Date).First();
                var n = g.Sum(j => byJob.TryGetValue(j.Id, out var x) ? x.N : 0);
                var p = g.Sum(j => (byJob.TryGetValue(j.Id, out var x) ? x.P : 0) + (j.OutcomePhotoPath != null ? 1 : 0));
                var test = g.Any(j => TestWords.IsMatch(j.DonorName ?? "") || TestWords.IsMatch(j.Notes ?? "") || TestWords.IsMatch(j.Address ?? ""));
                return new DonorRow(g.Key, last.DonorName, last.DonorPhone, last.Address, g.Count(), n, p,
                    g.Min(j => j.Date), g.Max(j => j.Date), test);
            })
            .OrderByDescending(r => r.LooksTest).ThenByDescending(r => r.Last).ToList();
    }

    /// <summary>Deletes these donors: every visit, item, picture, voice note and call log, and the saved map pin.</summary>
    public async Task<string> DeleteDonorsAsync(IReadOnlyCollection<string> keys, Guid actorId, CancellationToken ct)
    {
        var want = keys.ToHashSet();
        var all = await db.FleetJobs.AsNoTracking().Select(j => new { j.Id, j.DonorName, j.DonorPhone, j.OutcomePhotoPath }).ToListAsync(ct);
        var jobs = all.Where(j => want.Contains(FleetCalc.DonorKey(j.DonorPhone, j.DonorName) ?? "job:" + j.Id.ToString("N"))).ToList();
        if (jobs.Count == 0) return "Nothing to delete.";
        var jobIds = jobs.Select(j => j.Id).ToList();
        var paths = new List<string>();
        var n = 0;

        db.ChangeTracker.Clear();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
        paths.Clear(); n = 0;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var chunk in jobIds.Chunk(500))
        {
            var ids = chunk.ToList();
            var items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).Select(i => new { i.Id, i.PhotoPath }).ToListAsync(ct);
            var itemIds = items.Select(i => i.Id).ToList();
            paths.AddRange(items.Where(i => i.PhotoPath != null).Select(i => files.FullPath(i.PhotoPath!)));
            var voices = await db.VoiceNotes.AsNoTracking().Where(v => (v.JobId != null && ids.Contains(v.JobId.Value)) || (v.ItemId != null && itemIds.Contains(v.ItemId.Value)))
                .Select(v => v.AudioPath).ToListAsync(ct);
            paths.AddRange(voices.Select(a => files.Under("voice", a)));

            await db.VoiceNotes.Where(v => (v.JobId != null && ids.Contains(v.JobId.Value)) || (v.ItemId != null && itemIds.Contains(v.ItemId.Value))).ExecuteDeleteAsync(ct);
            foreach (var x in await db.FleetItems.Where(i => i.DupOfId != null && itemIds.Contains(i.DupOfId.Value)).ToListAsync(ct)) x.DupOfId = null;
            await db.FleetItems.Where(i => ids.Contains(i.JobId)).ExecuteDeleteAsync(ct);
            await db.FleetCalls.Where(c => ids.Contains(c.JobId)).ExecuteDeleteAsync(ct);
            foreach (var x in await db.FleetStops.Where(s => s.JobId != null && ids.Contains(s.JobId.Value)).ToListAsync(ct)) x.JobId = null;
            foreach (var x in await db.FleetJobs.Where(j => j.DuplicateOfId != null && ids.Contains(j.DuplicateOfId.Value) && !ids.Contains(j.Id)).ToListAsync(ct)) x.DuplicateOfId = null;
            await db.SaveChangesAsync(ct);
            n += await db.FleetJobs.Where(j => ids.Contains(j.Id)).ExecuteDeleteAsync(ct);
        }
        var realKeys = want.Where(k => !k.StartsWith("job:")).ToList();
        await db.FleetDonorPins.Where(p => realKeys.Contains(p.DonorKey)).ExecuteDeleteAsync(ct);
        audit.Log(actorId, "TestDonorsDeleted", "FleetJob", null, $"{want.Count} donor(s), {n} visit(s)");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        });

        paths.AddRange(jobs.Where(j => j.OutcomePhotoPath != null).Select(j => files.FullPath(j.OutcomePhotoPath!)));
        var removed = paths.Distinct().Count(TryDelete);
        return $"Deleted {want.Count} donor{(want.Count == 1 ? "" : "s")} with {n} visit{(n == 1 ? "" : "s")} and {removed} picture/voice file{(removed == 1 ? "" : "s")}.";
    }

    // ----- fuel card balances -----

    public async Task<List<object>> CardsAsync(CancellationToken ct)
    {
        var cards = await db.FuelCards.AsNoTracking().Where(c => c.IsActive)
            .Select(c => new { c.Id, c.Provider, c.CardLast4, c.Label, c.AssignedEmployeeId, Holder = c.AssignedEmployee != null ? c.AssignedEmployee.FullName : null }).ToListAsync(ct);
        var list = new List<object>();
        foreach (var c in cards.OrderBy(c => c.Holder ?? "~"))
            list.Add(new { c.Id, c.Provider, c.CardLast4, c.Label, c.Holder, balanceAed = await BalanceAsync(c.Id, c.AssignedEmployeeId, ct) });
        return list;
    }

    /// <summary>The same figure the app shows: everything loaded on the card minus its fuel bills.</summary>
    private async Task<decimal> BalanceAsync(Guid cardId, Guid? emp, CancellationToken ct)
    {
        var loaded = await db.CardTopUps.Where(t => t.FuelCardId == cardId).SumAsync(t => (decimal?)t.AmountAed, ct) ?? 0;
        var bills = await db.FuelReceipts.Where(r => r.Status != ReceiptStatus.Rejected && !r.IsPersonal &&
            (r.FuelCardId == cardId || (emp != null && r.FuelCardId == null && r.EmployeeId == emp))).SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;
        return Math.Max(0, loaded - bills);
    }

    /// <summary>Sets each card to the real balance by adding one "balance set" entry for the difference.</summary>
    public async Task<string> SetBalancesAsync(IEnumerable<(Guid cardId, decimal balance)> rows, Guid actorId, CancellationToken ct)
    {
        var n = 0;
        foreach (var (cardId, target) in rows)
        {
            var c = await db.FuelCards.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cardId, ct);
            if (c is null || target < 0) continue;
            var diff = target - await BalanceAsync(c.Id, c.AssignedEmployeeId, ct);
            if (Math.Abs(diff) < 0.01m) continue;
            db.CardTopUps.Add(new CardTopUp { FuelCardId = c.Id, EmployeeId = c.AssignedEmployeeId ?? actorId, AmountAed = Math.Round(diff, 2),
                TopUpUtc = DateTime.UtcNow, RecordedById = actorId, Notes = $"Balance set to {target:0.00} AED (Clean data)" });
            audit.Log(actorId, "CardBalanceSet", "FuelCard", c.Id, $"{target:0.00} AED");
            n++;
        }
        await db.SaveChangesAsync(ct);
        return n == 0 ? "No balance changed." : $"Balance set on {n} card{(n == 1 ? "" : "s")}.";
    }

    // ----- fresh start -----

    public async Task<object> CountsAsync(CancellationToken ct) => new
    {
        donors = (await DonorsAsync(ct)).Count,
        visits = await db.FleetJobs.CountAsync(ct),
        items = await db.FleetItems.CountAsync(ct),
        days = await db.FleetDays.CountAsync(ct),
        trips = await db.Trips.CountAsync(ct),
        bills = await db.FuelReceipts.CountAsync(ct),
        topUps = await db.TopUpRequests.CountAsync(ct),
        readings = await db.OdometerReadings.CountAsync(ct),
        fines = await db.FleetFines.CountAsync(ct),
    };

    /// <summary>Backs up the database and the files, then deletes all collection and fuel history.</summary>
    public async Task<string> FreshStartAsync(Guid actorId, CancellationToken ct)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
        var folder = Path.Combine(config["Backup:Folder"] ?? @"C:\FuelTrack\backups", "fresh-start-" + stamp);
        Directory.CreateDirectory(folder);

        // 1) database backup (SQL writes to its own folder, then we copy it here). Nothing is deleted if this fails.
        var dbName = db.Database.GetDbConnection().Database;
        string sqlDir;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            using var cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))";
            sqlDir = (await cmd.ExecuteScalarAsync(ct)) as string ?? folder;
        }
        finally { await db.Database.CloseConnectionAsync(); }
        var bakName = $"FuelTrack-before-fresh-start-{stamp}.bak";
        var sqlFile = Path.Combine(sqlDir, bakName);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));
#pragma warning disable EF1002 // database name and path are not user input
        await db.Database.ExecuteSqlRawAsync(
            $"BACKUP DATABASE [{dbName.Replace("]", "]]")}] TO DISK = N'{sqlFile.Replace("'", "''")}' WITH INIT, COPY_ONLY, CHECKSUM", ct);
#pragma warning restore EF1002
        var bak = Path.Combine(folder, bakName);
        if (!string.Equals(Path.GetFullPath(sqlFile), Path.GetFullPath(bak), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sqlFile, bak, true);
            try { File.Delete(sqlFile); } catch { }
        }
        if (!File.Exists(bak) || new FileInfo(bak).Length == 0) throw new InvalidOperationException("The database backup could not be made, so nothing was deleted.");

        // 2) copy the files that will be deleted
        var dirs = new[]
        {
            files.Under("photos", "odometer"), files.Under("photos", "receipt"), files.Under("photos", "fleet"), files.Under("photos", "fleetitem"),
            files.Under("documents", "topups"), files.Under("documents", "fines"), files.Under("voice"), files.Under("reports", "collections"),
        };
        var root = files.Under();
        var copied = 0;
        foreach (var d in dirs.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(folder, "files", Path.GetRelativePath(root, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, true); copied++;
            }

        // 3) delete (one transaction: all or nothing)
        var before = await CountsAsync(ct);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));
        db.ChangeTracker.Clear();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // collections (fleet)
            await db.FleetCalls.ExecuteDeleteAsync(ct);
            await db.VoiceNotes.ExecuteDeleteAsync(ct);
            await db.FleetItems.ExecuteDeleteAsync(ct);
            await db.FleetHelperRatings.ExecuteDeleteAsync(ct);
            await db.FleetReports.ExecuteDeleteAsync(ct);
            await db.FleetStops.ExecuteDeleteAsync(ct);
            await db.FleetPoints.ExecuteDeleteAsync(ct);
            await db.FleetDutyPoints.ExecuteDeleteAsync(ct);
            await db.FleetFines.ExecuteDeleteAsync(ct);
            await db.FleetJobs.ExecuteDeleteAsync(ct);
            await db.FleetUnloads.ExecuteDeleteAsync(ct);
            await db.FleetDays.ExecuteDeleteAsync(ct);
            await db.FleetDonorPins.ExecuteDeleteAsync(ct);
            await db.FleetFuelFills.ExecuteDeleteAsync(ct);
            // fuel (staff cars and cards)
            await db.GpsPoints.ExecuteDeleteAsync(ct);
            await db.TripStops.ExecuteDeleteAsync(ct);
            await db.Flags.ExecuteDeleteAsync(ct);
            await db.FuelSettlements.ExecuteDeleteAsync(ct);
            await db.CardTopUps.ExecuteDeleteAsync(ct);
            await db.Notifications.ExecuteDeleteAsync(ct);
            await db.OdometerReadings.ExecuteDeleteAsync(ct);
            await db.FuelReceipts.ExecuteDeleteAsync(ct);
            await db.Trips.ExecuteDeleteAsync(ct);
            await db.TopUpRequests.ExecuteDeleteAsync(ct);
            await db.AllowanceApprovals.ExecuteDeleteAsync(ct);
            // v0.15
            await db.VehicleCustodies.ExecuteDeleteAsync(ct);
            await db.TrackerPoints.ExecuteDeleteAsync(ct);
            await db.TrackerImports.ExecuteDeleteAsync(ct);
            await db.SystemProblems.ExecuteDeleteAsync(ct);
            // the fuel statement starts again from the next odometer reading
            var start = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == "FuelRules.v2.StartUtc", ct);
            if (start is null) db.AppSettings.Add(new AppSetting { Key = "FuelRules.v2.StartUtc", Value = DateTime.UtcNow.ToString("o") });
            else start.Value = DateTime.UtcNow.ToString("o");
            audit.Log(actorId, "FreshStart", "System", null, $"Backup: {folder}");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        // 4) remove the files (they are in the backup)
        foreach (var d in dirs.Where(Directory.Exists))
            try { Directory.Delete(d, true); } catch (Exception ex) { log.LogWarning(ex, "Fresh start: could not remove {Dir}", d); }

        log.LogWarning("Fresh start done by {Actor}. Backup in {Folder}", actorId, folder);
        return $"Fresh start done. Backup saved in {folder} (database and {copied} file{(copied == 1 ? "" : "s")}). Now enter each fuel card's real balance.";
    }

    private static bool TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.Delete(path); return true; } } catch { }
        return false;
    }
}
