using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Prices;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record PriceFinding(string Source, string Url, Dictionary<FuelGrade, decimal> Prices);
public record PriceSuggestion(string Month, Dictionary<FuelGrade, decimal> Prices, List<string> Sources, DateTime FoundUtc);
public record PriceCheckResult(string Month, bool Complete, string Message);

/// <summary>
/// Keeps the official UAE fuel prices up to date automatically.
///
/// The UAE Fuel Price Committee announces next month's prices on the last day of each month, and the
/// national news outlets publish them. This service:
///   1. searches the news for "UAE fuel prices &lt;Month Year&gt;" (plus any pages listed in FuelPrices:SourceUrls)
///   2. reads only articles from trusted outlets that name that exact month
///   3. saves the prices automatically ONLY when at least two independent outlets agree exactly
///   4. otherwise keeps them as a suggestion and asks the Admin to confirm with one click
///   5. re-calculates the month's trips and bills once the price is known
/// It checks every 6 hours, and every hour around the change of month (from the 27th to the 2nd).
/// </summary>
public class FuelPriceUpdater(IServiceScopeFactory scopes, IHttpClientFactory httpFactory, IConfiguration config, ILogger<FuelPriceUpdater> log)
    : BackgroundService
{
    private static readonly string[] DefaultTrusted =
    {
        "khaleejtimes.com", "gulfnews.com", "thenationalnews.com", "gulfbusiness.com", "emirates247.com",
        "arabianbusiness.com", "wam.ae", "gulftoday.ae", "zawya.com", "adnocdistribution.ae", "enoc.com", "moei.gov.ae"
    };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await CheckAsync(stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Fuel price check failed"); ProblemLog.Current?.Report("fuel-price-check", "Fuel prices", "The monthly fuel price check failed", ProblemLog.Detail(ex), "#/prices"); }   // v0.17.14 (audit)
            var day = DateTime.UtcNow.AddHours(4).Day;
            var nearChange = day >= 27 || day <= 2;
            await Task.Delay(nearChange ? TimeSpan.FromHours(1) : TimeSpan.FromHours(Math.Max(1, config.GetValue("FuelPrices:CheckEveryHours", 6))), stop);
        }
    }

    /// <summary>Checks this month (if missing) and next month (from the 27th). Returns one result per month checked.</summary>
    public async Task<List<PriceCheckResult>> CheckAsync(CancellationToken ct)
    {
        var results = new List<PriceCheckResult>();
        var local = DateTime.UtcNow.AddHours(4);
        var months = new List<DateOnly> { new(local.Year, local.Month, 1) };
        if (local.Day >= 27) months.Add(new DateOnly(local.Year, local.Month, 1).AddMonths(1));

        foreach (var month in months)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var have = await db.FuelPrices.Where(p => p.Month == month).Select(p => p.Grade).ToListAsync(ct);
            var label = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            if (have.Contains(FuelGrade.Special95) && have.Contains(FuelGrade.Super98) && have.Contains(FuelGrade.EPlus91)
                && !await SuspectAsync(db, month, ct))
            {
                results.Add(new PriceCheckResult(label, true, $"{label}: prices already saved."));
                continue;
            }
            results.Add(await FetchMonthAsync(scope.ServiceProvider, month, ct));
        }
        return results;
    }

    private async Task<PriceCheckResult> FetchMonthAsync(IServiceProvider sp, DateOnly month, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var audit = sp.GetRequiredService<AuditService>();
        var label = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        var findings = await GatherAsync(month, ct);

        // One vote per outlet; find a price set shared by at least two outlets
        var byOutlet = findings.GroupBy(f => f.Source).Select(g => g.First()).ToList();
        var agreed = byOutlet
            .GroupBy(f => $"{f.Prices[FuelGrade.Super98]}|{f.Prices[FuelGrade.Special95]}|{f.Prices[FuelGrade.EPlus91]}")
            .OrderByDescending(g => g.Count()).FirstOrDefault();

        // v0.22.0 (2 Jan 2027): January 2027 was saved with December's prices (preview articles repeat last month's prices).
        // Prices exactly the same as last month are never saved by themselves - the admin is asked to confirm them.
        var prev = await db.FuelPrices.AsNoTracking().Where(p => p.Month == month.AddMonths(-1)).ToDictionaryAsync(p => p.Grade, p => p.PriceAed, ct);
        bool SameAsLast(Dictionary<FuelGrade, decimal> x) => new[] { FuelGrade.Super98, FuelGrade.Special95, FuelGrade.EPlus91 }.All(g => prev.TryGetValue(g, out var v) && x.TryGetValue(g, out var n) && v == n);
        if (agreed is not null && agreed.Count() >= 2 && !SameAsLast(agreed.First().Prices))
        {
            var prices = new Dictionary<FuelGrade, decimal>(agreed.First().Prices);
            var diesel = agreed.Where(f => f.Prices.ContainsKey(FuelGrade.Diesel)).GroupBy(f => f.Prices[FuelGrade.Diesel])
                               .OrderByDescending(g => g.Count()).FirstOrDefault();
            if (diesel is not null) prices[FuelGrade.Diesel] = diesel.Key; else prices.Remove(FuelGrade.Diesel);
            var sources = agreed.Select(f => f.Source).ToList();
            await SaveAsync(sp, month, prices, PriceSource.Auto, string.Join(", ", agreed.Select(f => f.Url).Take(3)), ct);
            audit.Notify(null, UserRole.Admin, $"Fuel prices for {label} saved automatically",
                $"{Describe(prices)}. Confirmed by {sources.Count} sources: {string.Join(", ", sources)}.", "/prices");
            await db.SaveChangesAsync(ct);
            log.LogInformation("Fuel prices for {Month} saved from {Sources}", label, string.Join(", ", sources));
            return new PriceCheckResult(label, true, $"{label}: saved automatically ({Describe(prices)}), confirmed by {string.Join(", ", sources)}.");
        }

        // Not confirmed: keep the best guess as a suggestion and ask the admin
        if (byOutlet.Count > 0)
        {
            var best = agreed is not null ? agreed.First() : byOutlet[0];
            var sug = new PriceSuggestion(month.ToString("yyyy-MM"), best.Prices, byOutlet.Select(f => $"{f.Source}: {Describe(f.Prices)}").ToList(), DateTime.UtcNow);
            await SetSettingAsync(db, "price-suggestion:" + sug.Month, JsonSerializer.Serialize(sug, SettingsService.Json));
            await NotifyOnceAsync(db, audit, $"Please confirm fuel prices for {label}",
                $"Found {Describe(best.Prices)} but could not confirm it from two sources. Open Fuel prices to confirm or correct.", ct);
            await db.SaveChangesAsync(ct);
            return new PriceCheckResult(label, false, $"{label}: found prices in only one source — please confirm them on this page.");
        }

        // Nothing found yet. Only warn once the month has actually started.
        var local = DateTime.UtcNow.AddHours(4);
        if (new DateOnly(local.Year, local.Month, 1) >= month && local.Day >= 2)
        {
            await NotifyOnceAsync(db, audit, $"Fuel prices missing for {label}",
                "The new monthly prices could not be found online yet. Calculations use last month's price until they are saved. You can enter them on the Fuel prices page.", ct);
            await db.SaveChangesAsync(ct);
        }
        return new PriceCheckResult(label, false, $"{label}: not announced or not found online yet.");
    }

    /// <summary>v0.22.0: prices saved automatically that are exactly last month's are checked again (self-repair).</summary>
    private static async Task<bool> SuspectAsync(AppDbContext db, DateOnly month, CancellationToken ct)
    {
        var now = await db.FuelPrices.AsNoTracking().Where(p => p.Month == month).ToListAsync(ct);
        if (!now.Any(p => p.Source == PriceSource.Auto)) return false;
        var prev = await db.FuelPrices.AsNoTracking().Where(p => p.Month == month.AddMonths(-1)).ToDictionaryAsync(p => p.Grade, p => p.PriceAed, ct);
        return new[] { FuelGrade.Super98, FuelGrade.Special95, FuelGrade.EPlus91 }.All(g => prev.TryGetValue(g, out var v) && now.Any(p => p.Grade == g && p.PriceAed == v));
    }

    /// <summary>Admin confirmed a suggestion (or typed prices).</summary>
    public async Task ConfirmAsync(IServiceProvider sp, DateOnly month, Dictionary<FuelGrade, decimal> prices, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        await SaveAsync(sp, month, prices, PriceSource.Manual, "confirmed by admin", ct);
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "price-suggestion:" + month.ToString("yyyy-MM"), ct);
        if (row is not null) db.AppSettings.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public static async Task<List<PriceSuggestion>> SuggestionsAsync(AppDbContext db) =>
        (await db.AppSettings.AsNoTracking().Where(x => x.Key.StartsWith("price-suggestion:")).ToListAsync())
        .Select(x => JsonSerializer.Deserialize<PriceSuggestion>(x.Value, SettingsService.Json)!).Where(x => x is not null).ToList();

    /// <summary>Saves prices and re-calculates that month's trips and bills so every figure uses the official price.</summary>
    private async Task SaveAsync(IServiceProvider sp, DateOnly month, Dictionary<FuelGrade, decimal> prices, PriceSource source, string? url, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var priceSvc = sp.GetRequiredService<PriceService>();
        foreach (var (grade, price) in prices) await priceSvc.SetAsync(month, grade, price, source, url);
        sp.GetRequiredService<AuditService>().Log(null, "FuelPricesSaved", nameof(FuelPrice), month.ToString("yyyy-MM"), $"{Describe(prices)} ({source})");
        await db.SaveChangesAsync(ct);
        await RecalculateMonthAsync(sp, month, ct);
    }

    public static async Task<int> RecalculateMonthAsync(IServiceProvider sp, DateOnly month, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var trips = sp.GetRequiredService<TripProcessor>();
        var receipts = sp.GetRequiredService<ReceiptProcessor>();
        var from = new DateTime(month.Year, month.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
        var to = from.AddMonths(1);
        var tripList = await db.Trips.Where(t => t.StartUtc >= from && t.StartUtc < to &&
            (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded) && t.ReviewStatus != ReviewStatus.Reviewed).ToListAsync(ct);
        foreach (var t in tripList) await trips.ProcessAsync(t, ct);
        var billList = await db.FuelReceipts.Where(r => r.ReceiptUtc >= from && r.ReceiptUtc < to && r.Status == ReceiptStatus.Submitted).ToListAsync(ct);
        foreach (var r in billList) await receipts.ProcessAsync(r, ct);
        await db.SaveChangesAsync(ct);
        // v0.12 fix: fleet working days (vans and pickups) are re-priced too
        await sp.GetRequiredService<FleetCollectionService>().RecalcMonthAsync(month, ct);
        return tripList.Count + billList.Count;
    }

    // ------------------------------------------------------------------ discovery

    private async Task<List<PriceFinding>> GatherAsync(DateOnly month, CancellationToken ct)
    {
        var label = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        var trusted = config.GetSection("FuelPrices:TrustedDomains").Get<string[]>() is { Length: > 0 } t ? t : DefaultTrusted;
        var http = httpFactory.CreateClient("prices");
        var urls = new List<string>(config.GetSection("FuelPrices:SourceUrls").Get<string[]>() ?? Array.Empty<string>());

        foreach (var q in new[] { $"UAE fuel prices {label}", $"UAE petrol prices {label} announced" })
        {
            try
            {
                var rss = await http.GetStringAsync("https://www.bing.com/news/search?format=rss&q=" + Uri.EscapeDataString(q), ct);
                urls.AddRange(ExtractRssLinks(rss));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning("News search failed: {Error}", ex.Message); }
        }

        var monthSlug = month.ToString("MMMM", CultureInfo.InvariantCulture).ToLowerInvariant();
        var candidates = urls.Where(u => Uri.TryCreate(u, UriKind.Absolute, out _))
            .Select(u => new Uri(u))
            .Where(u => trusted.Any(d => u.Host.Equals(d, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
            .Where(u => u.AbsolutePath.ToLowerInvariant().Contains(monthSlug) || urls.Count <= 3)
            // v0.22.0: previews ("will fuel become cheaper in January?", forecasts) repeat last month's prices - not used
            .Where(u => !Regex.IsMatch(u.AbsolutePath.ToLowerInvariant(), @"(^|[-/])(will|forecast|forecasts|expected|expect|predict|prediction|could|likely|ahead|preview|what-to-expect)([-/.]|$)"))
            .DistinctBy(u => u.GetLeftPart(UriPartial.Path))
            .Take(10).ToList();

        var findings = new List<PriceFinding>();
        foreach (var u in candidates)
        {
            try
            {
                var html = await http.GetStringAsync(u, ct);
                var text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
                if (!text.Contains(label, StringComparison.OrdinalIgnoreCase)) continue;   // must be about this exact month
                var prices = FuelPriceParser.Parse(MainPart(text, label));
                if (!FuelPriceParser.IsSensible(prices)) continue;   // v0.22.0: the grades must fit together (no typos)
                var outlet = trusted.First(d => u.Host.EndsWith(d, StringComparison.OrdinalIgnoreCase));
                findings.Add(new PriceFinding(outlet, u.ToString(), prices));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogDebug("Could not read {Url}: {Error}", u, ex.Message); }
        }
        return findings;
    }

    /// <summary>Start reading at the first mention of the month, so older prices higher on the page are skipped.</summary>
    private static string MainPart(string text, string label)
    {
        var i = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
        return i <= 0 ? text : text[i..];
    }

    private static IEnumerable<string> ExtractRssLinks(string rss)
    {
        foreach (Match m in Regex.Matches(rss, @"<link>(.*?)</link>", RegexOptions.Singleline))
        {
            var link = WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            var real = Regex.Match(link, @"[?&]url=([^&]+)");
            yield return real.Success ? Uri.UnescapeDataString(real.Groups[1].Value) : link;
        }
    }

    private static async Task SetSettingAsync(AppDbContext db, string key, string value)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value }); else row.Value = value;
    }

    private static async Task NotifyOnceAsync(AppDbContext db, AuditService audit, string title, string body, CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddHours(-20);
        if (!await db.Notifications.AnyAsync(n => n.TargetRole == UserRole.Admin && n.Title == title && n.CreatedUtc >= since, ct))
            audit.Notify(null, UserRole.Admin, title, body, "/prices");
    }

    public static string Describe(Dictionary<FuelGrade, decimal> p) =>
        string.Join(", ", p.OrderBy(kv => kv.Key == FuelGrade.Diesel ? 9 : -(int)kv.Key).Select(kv => $"{FlagRules.Name(kv.Key)} {kv.Value:0.00}"));
}
