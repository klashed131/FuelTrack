// v0.17.71 (agreed with Faraz Moula, 31 Dec 2026): every existing piece gets its code, section, fingerprint and fair value.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class StockCodeBackfill(IServiceScopeFactory scopes, ILogger<StockCodeBackfill> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stop);
        try { await ReSectionAsync(stop); } catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Stock sections"); }
        for (var round = 0; round < 200 && !stop.IsCancellationRequested; round++)
        {
            int n;
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var items = await db.FleetItems.IgnoreQueryFilters().Where(i => i.Code == null || i.Section == null)
                    .OrderBy(i => i.CreatedUtc).Take(500).ToListAsync(stop);
                n = items.Count;
                foreach (var i in items) { AppDbContext.StockFix(i); if (string.IsNullOrEmpty(i.Code)) i.Code = StockCatalog.Code(i.Category, i.Description, db.NextCodeNumber()); }
                if (n > 0) await db.SaveChangesAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Stock codes"); AppDbContext.ResetCodeNumbers(); return; }
            if (n > 0) log.LogInformation("Gave {N} stock pieces their code, section and fair value", n);
            if (n < 500) return;
            await Task.Delay(500, stop);
        }
    }

    // v0.17.74: shoes such as flats, pumps and loafers were filed under furniture - sections are worked out again once,
    // and a code with the wrong section letters keeps its number with the right letters (FUR-FLA-00695 -> CLO-FLA-00695)
    const string Rev = "2";
    async Task ReSectionAsync(CancellationToken stop)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var flag = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "Stock.SectionRev", stop);
        if (flag?.Value == Rev) return;
        var items = await db.FleetItems.IgnoreQueryFilters().Where(i => i.Code != null).ToListAsync(stop);
        var fixedN = 0;
        foreach (var i in items)
        {
            var sec = StockCatalog.Section(i.Category, i.Description);
            if (i.Section == sec) continue;
            i.Section = sec;
            var want = StockCatalog.SectionCode(sec);
            if (i.Code!.Length > 4 && !i.Code.StartsWith(want + "-")) i.Code = want + i.Code[3..];
            fixedN++;
        }
        if (flag is null) db.AppSettings.Add(new FuelTrack.Core.Domain.AppSetting { Key = "Stock.SectionRev", Value = Rev }); else flag.Value = Rev;
        await db.SaveChangesAsync(stop);
        if (fixedN > 0) log.LogInformation("Moved {N} stock pieces to their right section", fixedN);
    }
}
