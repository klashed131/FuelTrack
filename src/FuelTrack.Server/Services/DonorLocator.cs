// v0.13.45: finds the map position of donors whose map link has no coordinates in it (maps.app.goo.gl / goo.gl short
// links, WhatsApp shares, links with only a place name) or who only have an address. Runs on the server every minute
// and straight after a donor is added or imported. Order: the link itself -> follow the short link -> the address
// (OpenStreetMap search inside the UAE; marked "approximate" until the van's first visit corrects it).
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Controllers;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class DonorLocator(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<DonorLocator> log) : BackgroundService
{
    private static readonly SemaphoreSlim wake = new(0);
    /// <summary>Look for new donors now (after an import or a new request) instead of waiting for the next minute.</summary>
    public static void Kick() { if (wake.CurrentCount == 0) wake.Release(); }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Donor locator failed"); ProblemLog.Current?.Report("donor-locator", "Donors", "Donor map positions could not be worked out", ProblemLog.Detail(ex), "#/fleet?t=schedule"); }   // v0.17.14 (audit)
            await wake.WaitAsync(TimeSpan.FromMinutes(1), stop);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await OfficeAsync(db, ct);
        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4)).AddDays(-3);
        var retry = DateTime.UtcNow.AddHours(-6);
        var jobs = await db.FleetJobs.Where(j => j.Lat == null && j.Date >= from
                && ((j.MapLink != null && j.MapLink != "") || (j.Address != null && j.Address != ""))
                && (j.GeoTriedUtc == null || j.GeoTriedUtc < retry))
            .OrderBy(j => j.Date).Take(25).ToListAsync(ct);
        var cache = new Dictionary<string, (double, double, bool)?>();
        foreach (var j in jobs)
        {
            j.GeoTriedUtc = DateTime.UtcNow;
            var key = (j.MapLink ?? "") + "|" + (j.Address ?? "");
            if (!cache.TryGetValue(key, out var hit)) cache[key] = hit = await LocateAsync(j.MapLink, j.Address, ct);
            if (hit is { } h) { j.Lat = h.Item1; j.Lng = h.Item2; j.PinApprox = h.Item3; }
            await db.SaveChangesAsync(ct);
        }
        // the same donor on another day (or an earlier request) that already has a position lends it
        var still = await db.FleetJobs.Where(j => j.Lat == null && j.Date >= from && j.DonorPhone != null && j.DonorPhone != "").ToListAsync(ct);
        foreach (var j in still)
        {
            var p = Digits(j.DonorPhone);
            if (p.Length < 7) continue;
            var other = await db.FleetJobs.AsNoTracking().IgnoreQueryFilters()
                .Where(o => o.Lat != null && o.DonorPhone != null && o.DonorPhone.EndsWith(p.Substring(p.Length - 7)) && o.DonorName == j.DonorName)
                .OrderByDescending(o => o.PinCorrected).ThenByDescending(o => o.Date).FirstOrDefaultAsync(ct);
            if (other is not null) { j.Lat = other.Lat; j.Lng = other.Lng; j.PinApprox = other.PinApprox; j.PinCorrected = other.PinCorrected; }
        }
        await db.SaveChangesAsync(ct);
    }

    private static string Digits(string? s) => new((s ?? "").Where(char.IsDigit).ToArray());

    private static DateTime officeTried = DateTime.MinValue;
    /// <summary>v0.17.21: the office location is read from its Google Maps link (Settings) the first time and whenever the link changes.</summary>
    public async Task<bool> OfficeAsync(AppDbContext db, CancellationToken ct, bool force = false)
    {
        var svc = new SettingsService(db);
        var r = await svc.GetAsync();
        if (string.IsNullOrWhiteSpace(r.OfficeMapLink) || (r.OfficeLinkResolved == r.OfficeMapLink && !force)) return true;
        if (!force && DateTime.UtcNow - officeTried < TimeSpan.FromMinutes(30)) return false;
        officeTried = DateTime.UtcNow;
        var hit = await LocateAsync(r.OfficeMapLink, null, ct);
        if (hit is not { } h || h.Item3)
        {
            ProblemLog.Current?.Report("office-location", "Settings", "The office location could not be read from its Google Maps link",
                "Open Settings → Office location and paste the link again, or type the coordinates.", "#/settings");
            return false;
        }
        await svc.SaveAsync(r with { OfficeLat = Math.Round(h.Item1, 7), OfficeLng = Math.Round(h.Item2, 7), OfficeLinkResolved = r.OfficeMapLink });
        log.LogInformation("Office location set from its map link: {Lat},{Lng}", h.Item1, h.Item2);
        return true;
    }

    private static bool InUae(double la, double lo) => la is > 22 and < 27 && lo is > 51 and < 57;

    /// <summary>(lat, lng, approximate) or null.</summary>
    public async Task<(double, double, bool)?> LocateAsync(string? link, string? address, CancellationToken ct)
    {
        string? placeText = null;
        var url = Regex.Match(link ?? "", @"https?://\S+").Value;
        if (FleetController.MapLinkCoords(link) is { } c0) return (c0.lat, c0.lng, false);
        if (url.Length > 0)
        {
            try
            {
                var (pos, text) = await FollowAsync(url, ct);
                if (pos is { } p) return (p.Item1, p.Item2, false);
                placeText = text;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogInformation("Map link {Url} could not be opened: {Msg}", url, ex.Message); }
        }
        else if (!string.IsNullOrWhiteSpace(link) && !link.Contains("://")) placeText = link;   // a place name typed in the map column
        foreach (var q in new[] { placeText, address }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
            if (await SearchAsync(q!, ct) is { } s) return (s.Item1, s.Item2, true);
        return null;
    }

    private static readonly string[] bodyPats =
    {
        @"!3d(-?\d+\.\d+)!4d(-?\d+\.\d+)", @"@(-?\d+\.\d+),(-?\d+\.\d+),\d", @"center=(-?\d+\.\d+)(?:%2C|,)(-?\d+\.\d+)",
        @"ll=(-?\d+\.\d+)(?:%2C|,)(-?\d+\.\d+)", @"\[null,null,(2[2-6]\.\d+),(5[1-6]\.\d+)\]",
    };

    /// <summary>Opens a (short) map link hop by hop and reads the position from the addresses or from the page.</summary>
    private async Task<((double, double)?, string?)> FollowAsync(string url, CancellationToken ct)
    {
        var client = http.CreateClient("geo");
        string? text = null;
        for (var hop = 0; hop < 8; hop++)
        {
            if (FleetController.MapLinkCoords(url) is { } c && InUae(c.lat, c.lng)) return ((c.lat, c.lng), null);
            var u = new Uri(url);
            var qs = System.Web.HttpUtility.ParseQueryString(u.Query);
            // Google's cookie page carries the real address in "continue"
            if (qs["continue"] is { Length: > 0 } cont) { url = cont; continue; }
            var q = qs["q"] ?? qs["query"] ?? qs["daddr"] ?? qs["destination"];
            if (!string.IsNullOrWhiteSpace(q)) { if (FleetController.MapLinkCoords(q) is { } cq) return ((cq.lat, cq.lng), null); text ??= q; }
            var place = Regex.Match(u.AbsolutePath, @"/maps/(?:place|search)/([^/@]+)");
            if (place.Success) text ??= Uri.UnescapeDataString(place.Groups[1].Value.Replace('+', ' '));
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en");
            req.Headers.TryAddWithoutValidation("Cookie", "CONSENT=YES+");
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } loc) { url = new Uri(u, loc).ToString(); continue; }
            var body = await res.Content.ReadAsStringAsync(ct);
            if (body.Length > 600_000) body = body[..600_000];
            foreach (var p in bodyPats)
                foreach (Match m in Regex.Matches(body, p))
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                        && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) && InUae(la, lo))
                        return ((la, lo), null);
            // the page's own link (og:url / canonical) sometimes has the position
            var meta = Regex.Match(body, @"<meta[^>]+(?:og:url|itemprop=""url"")[^>]+content=""([^""]+)""");
            if (meta.Success && FleetController.MapLinkCoords(System.Net.WebUtility.HtmlDecode(meta.Groups[1].Value)) is { } cm && InUae(cm.lat, cm.lng)) return ((cm.lat, cm.lng), null);
            var title = Regex.Match(body, @"<meta[^>]+og:title[^>]+content=""([^""]+)""");
            if (title.Success) text ??= System.Net.WebUtility.HtmlDecode(title.Groups[1].Value);
            break;
        }
        return (null, text);
    }

    private static DateTime lastSearch = DateTime.MinValue;
    /// <summary>OpenStreetMap search inside the UAE (one request a second, as their rules ask).</summary>
    private async Task<(double, double)?> SearchAsync(string q, CancellationToken ct)
    {
        q = Regex.Replace(q, @"\s+", " ").Trim();
        if (q.Length < 3) return null;
        var client = http.CreateClient("geo");
        foreach (var attempt in new[] { q, q.Contains("dubai", StringComparison.OrdinalIgnoreCase) ? null : q + ", Dubai" }.Where(x => x != null))
        {
            var wait = lastSearch.AddSeconds(1.1) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            lastSearch = DateTime.UtcNow;
            using var req = new HttpRequestMessage(HttpMethod.Get,
                "https://nominatim.openstreetmap.org/search?format=json&limit=1&countrycodes=ae&q=" + Uri.EscapeDataString(attempt!));
            req.Headers.TryAddWithoutValidation("User-Agent", "TarahumLogistics/0.13 (tarahumdrive.com)");
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.GetArrayLength() == 0) continue;
            var r = doc.RootElement[0];
            if (double.TryParse(r.GetProperty("lat").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                && double.TryParse(r.GetProperty("lon").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) && InUae(la, lo))
                return (la, lo);
        }
        return null;
    }
}
