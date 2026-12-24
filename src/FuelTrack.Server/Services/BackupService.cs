using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>
/// Automatic daily backup (02:00 server time):
///   1. full copy of the database  → C:\FuelTrack\backups\daily\FuelTrack-yyyy-MM-dd.bak (last 14 kept)
///   2. if a copy folder is set in Settings (shared drive / OneDrive folder), the .bak is copied there too
///      and the photos folder (odometers, receipts, documents) is mirrored there (new files only).
/// Admins get a notification if a backup fails.
/// </summary>
public class BackupService(IServiceScopeFactory scopes, IConfiguration config, ILogger<BackupService> log) : BackgroundService
{
    public const string KeyCopyFolder = "Backup.CopyFolder", KeyLastUtc = "Backup.LastUtc", KeyLastResult = "Backup.LastResult", KeyLastOk = "Backup.LastOk";
    private const int Keep = 14;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string DailyFolder => Path.Combine(config["Backup:Folder"] ?? @"C:\FuelTrack\backups", "daily");

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stop);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                // Run if today's backup hasn't been done and it's past 02:00 (or the PC was off at 02:00)
                var last = await LastUtcAsync(stop);
                var today2am = DateTime.Today.AddHours(2);
                if (DateTime.Now >= today2am && (last is null || last.Value.ToLocalTime() < today2am))
                    await RunAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError(ex, "Backup check failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15), stop);
        }
    }

    private async Task<DateTime?> LastUtcAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var v = await db.AppSettings.AsNoTracking().Where(s => s.Key == KeyLastUtc).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
    }

    /// <summary>Makes a backup now. Returns a short message for the admin.</summary>
    public async Task<(bool ok, string message)> RunAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct)) return (false, "A backup is already running.");
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
            var copyTo = await db.AppSettings.AsNoTracking().Where(s => s.Key == KeyCopyFolder).Select(s => s.Value).FirstOrDefaultAsync(ct);
            bool ok; string msg;
            try
            {
                msg = await BackupAsync(db, copyTo, ct);
                ok = true;
            }
            catch (Exception ex)
            {
                ok = false; msg = "Backup failed: " + ex.Message;
                log.LogError(ex, "Backup failed");
                audit.Notify(null, UserRole.Admin, "Daily backup failed", msg, "/settings");
                await scope.ServiceProvider.GetRequiredService<ProblemLog>().ReportAsync("backup-failed", "Backup", "The daily backup failed", msg, "#/settings", "Error");
            }
            await SetAsync(db, KeyLastUtc, DateTime.UtcNow.ToString("o"));
            await SetAsync(db, KeyLastResult, msg);
            if (ok) { await SetAsync(db, KeyLastOk, DateTime.UtcNow.ToString("o")); await scope.ServiceProvider.GetRequiredService<ProblemLog>().ResolveAsync("backup-failed"); }
            audit.Log(null, ok ? "BackupDone" : "BackupFailed", "Backup", null, msg);
            await db.SaveChangesAsync(ct);
            return (ok, msg);
        }
        finally { _gate.Release(); }
    }

    private async Task<string> BackupAsync(AppDbContext db, string? copyTo, CancellationToken ct)
    {
        Directory.CreateDirectory(DailyFolder);
        var dbName = db.Database.GetDbConnection().Database;
        var name = $"FuelTrack-{DateTime.Now:yyyy-MM-dd}.bak";

        // SQL Server writes the file itself, so it goes to SQL's own backup folder first (always writable by SQL),
        // then this service moves it into the FuelTrack backups folder.
        var conn = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        string sqlDir;
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))";
            sqlDir = (await cmd.ExecuteScalarAsync(ct)) as string ?? DailyFolder;
        }
        finally { await db.Database.CloseConnectionAsync(); }

        var sqlFile = Path.Combine(sqlDir, name);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
#pragma warning disable EF1002 // database name and path are not user input
        await db.Database.ExecuteSqlRawAsync(
            $"BACKUP DATABASE [{dbName.Replace("]", "]]")}] TO DISK = N'{sqlFile.Replace("'", "''")}' WITH INIT, COPY_ONLY, CHECKSUM", ct);
#pragma warning restore EF1002

        var dest = Path.Combine(DailyFolder, name);
        if (!string.Equals(Path.GetFullPath(sqlFile), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sqlFile, dest, true);
            try { File.Delete(sqlFile); } catch { /* SQL folder clean-up is optional */ }
        }
        var size = new FileInfo(dest).Length;

        foreach (var old in new DirectoryInfo(DailyFolder).GetFiles("FuelTrack-*.bak").OrderByDescending(f => f.Name).Skip(Keep))
            try { old.Delete(); } catch { }

        var msg = $"Database backed up ({size / 1024.0 / 1024.0:0.0} MB) to {dest}.";
        if (!string.IsNullOrWhiteSpace(copyTo))
        {
            var target = copyTo.Trim();
            var dbCopies = Path.Combine(target, "database");
            Directory.CreateDirectory(dbCopies);
            File.Copy(dest, Path.Combine(dbCopies, name), true);
            foreach (var old in new DirectoryInfo(dbCopies).GetFiles("FuelTrack-*.bak").OrderByDescending(f => f.Name).Skip(Keep))
                try { old.Delete(); } catch { }

            var photos = config["Storage:Root"] ?? @"C:\FuelTrackData";
            var copied = Directory.Exists(photos) ? Mirror(photos, Path.Combine(target, "files")) : 0;
            msg += $" Copied to {target} ({copied} new photo/document file{(copied == 1 ? "" : "s")}).";
        }
        else msg += " No copy folder is set - set one in Settings so a copy is kept off this PC.";
        return msg;
    }

    /// <summary>Copies files that are new or changed. Never deletes anything in the copy.</summary>
    private static int Mirror(string from, string to)
    {
        var n = 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, f);
            if (rel.StartsWith("tilecache", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("backups", StringComparison.OrdinalIgnoreCase)) continue;   // v0.15: map pictures are not data
            var dst = Path.Combine(to, rel);
            var src = new FileInfo(f);
            var d = new FileInfo(dst);
            if (d.Exists && d.Length == src.Length && d.LastWriteTimeUtc >= src.LastWriteTimeUtc) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, true);
            n++;
        }
        return n;
    }

    private static async Task SetAsync(AppDbContext db, string key, string value)
    {
        var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key);
        if (s is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value });
        else s.Value = value;
    }
}
