// v0.17.49 (agreed with Faraz Moula, 29 Dec 2026): Falcon GPS tracker link.
// Every 5 minutes (v0.17.78) the server pulls Falcon's "Travel Summary" custom API (POST JSON: start_date_time, end_date_time, imei_nos)
// for every vehicle with a tracker IMEI: (1) today's figures per vehicle (FalconDay), (2) each van's working day from its start
// to its end (FleetDay.Tracker*): the tracker km is the day's official km, the odometer photos are checked against it,
// the vehicle's last odometer is kept up to date, and speeding / idling go into driver performance.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FalconSync(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<FalconSync> log) : BackgroundService
{
    public const string KeyTravelUrl = "Falcon.TravelUrl", KeySpeedUrl = "Falcon.SpeedUrl", KeyLastOk = "Falcon.LastOkUtc", KeyLastError = "Falcon.LastError",
        KeyPerImei = "Falcon.PerImei", KeyBackfill = "Falcon.BackfillDone",
        KeyLiveUrl = "Falcon.LiveUrl", KeyStopsUrl = "Falcon.StopsUrl", KeyEcoUrl = "Falcon.EcoUrl", KeyInactiveUrl = "Falcon.InactiveUrl", KeyEcoSince = "Falcon.EcoSince",
        // v0.17.76 (31 Dec 2026, given by Falcon): log in with the Falcon username and password, then send the token in "Authorization"
        KeyUser = "Falcon.Username", KeyPass = "Falcon.Password", KeyTokenUrl = "Falcon.TokenUrl";
    public const string DefaultTokenUrl = "http://3.110.178.189/ReportServices/config/usertoken";
    static string? token; static DateTime tokenUntil; static string? tokenFor; static int headerForm;
    static readonly SemaphoreSlim TokenGate = new(1, 1);
    public static void ForgetToken() { token = null; tokenUntil = DateTime.MinValue; }
    public static string? LastLoginAnswer { get; private set; }

    /// <summary>The Falcon login token (kept 50 minutes, a new one when Falcon refuses it). Null when no username is saved.</summary>
    public async Task<string?> TokenAsync(bool fresh, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        async Task<string?> Get(string k) => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == k, ct))?.Value?.Trim();
        var user = await Get(KeyUser); var pass = await Get(KeyPass);
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass)) return null;
        var url = await Get(KeyTokenUrl); if (string.IsNullOrEmpty(url)) url = DefaultTokenUrl;
        var who = user + "|" + pass.GetHashCode();
        await TokenGate.WaitAsync(ct);
        try
        {
            if (!fresh && token is not null && tokenFor == who && DateTime.UtcNow < tokenUntil) return token;
            var client = http.CreateClient("falcon"); client.Timeout = TimeSpan.FromSeconds(40);
            using var res = await client.PostAsync(url, new StringContent(JsonSerializer.Serialize(new { username = user, password = pass }), Encoding.UTF8, "application/json"), ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            LastLoginAnswer = $"{(int)res.StatusCode}: {(text.Length > 300 ? text[..300] : text)}";
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Falcon login refused ({(int)res.StatusCode}): {text[..Math.Min(200, text.Length)]}");
            var t = ReadToken(text) ?? throw new InvalidOperationException("Falcon login answered, but no token was found in: " + text[..Math.Min(200, text.Length)]);
            token = t; tokenFor = who; tokenUntil = DateTime.UtcNow.AddMinutes(50);
            return token;
        }
        finally { TokenGate.Release(); }
    }

    /// <summary>The token from Falcon's login answer, whatever its shape (token, access_token, data.token, a plain text answer...).</summary>
    static string? ReadToken(string text)
    {
        var tx = text.Trim();
        if (tx.Length == 0) return null;
        if (tx[0] is not '{' and not '[' and not '"') return tx.Length < 4000 && !tx.Contains(' ') ? tx : null;
        try
        {
            using var doc = JsonDocument.Parse(tx);
            string? Find(JsonElement e, int depth)
            {
                if (depth > 4) return null;
                if (e.ValueKind == JsonValueKind.String) return depth > 0 ? e.GetString() : e.GetString();
                if (e.ValueKind != JsonValueKind.Object) return null;
                foreach (var name in new[] { "token", "access_token", "accessToken", "auth_token", "authToken", "user_token", "usertoken", "jwt", "Token" })
                    if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString();
                foreach (var name in new[] { "data", "result", "response", "Data" })
                    if (e.TryGetProperty(name, out var v)) { var f = Find(v, depth + 1); if (!string.IsNullOrWhiteSpace(f)) return f; }
                return null;
            }
            return Find(doc.RootElement, 0)?.Trim();
        }
        catch { return null; }
    }
    /// <summary>The addresses Tarahum's Falcon account gave for each custom API (29 Dec 2026) - used until others are saved.</summary>
    public static readonly Dictionary<string, string> Defaults = new()
    {
        [KeyTravelUrl] = "http://3.110.178.189/ReportServices/customapi/travelsummaryreport?user_api_config_id=321",
        [KeySpeedUrl] = "http://3.110.178.189/ReportServices/customapi/speedvsdistancereport?user_api_config_id=322",
        [KeyLiveUrl] = "http://3.110.178.189/ReportServices/customapi/objectstatusreport?user_api_config_id=323",
        [KeyStopsUrl] = "http://3.110.178.189/ReportServices/customapi/stoppagedetail?user_api_config_id=324",
        [KeyEcoUrl] = "http://3.110.178.189/ReportServices/customapi/driverratingdetail?user_api_config_id=325",
        [KeyInactiveUrl] = "http://3.110.178.189/ReportServices/customapi/inactivesummary?user_api_config_id=326",
    };
    public static async Task<string?> UrlAsync(AppDbContext db, string key, CancellationToken ct)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct))?.Value?.Trim();
        if (v == "-") return null;                    // switched off on purpose
        return string.IsNullOrEmpty(v) ? Defaults.GetValueOrDefault(key) : v;
    }
    static TaskCompletionSource poke = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static void Poke() => poke.TrySetResult();
    static int travelRound, stopsTurn, ecoTurn;
    /// <summary>v0.17.83: Falcon's frequency per report (Falcon › Customize APIs › Frequency, now 00:02:00). If Falcon lowers it, save the new
    /// number of seconds in Settings › Falcon and Logistics asks that often (live positions every N seconds).</summary>
    public static int FrequencySec = 120;
    static double GapSec => FrequencySec + 3;
    static readonly TimeSpan Every = TimeSpan.FromSeconds(130);   // v0.17.78: just over Falcon's 2 minutes per report   // v0.17.78: every 5 minutes (Falcon refuses calls that come too often)
    static DateTime Dubai(DateTime utc) => utc.AddHours(4);
    static string F(DateTime dubai) => dubai.AddMinutes(FalconUtcOffsetMin - 240).ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);   // a Dubai time written in Falcon's time

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(50), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Falcon"); await SetAsync(KeyLastError, $"{DateTime.UtcNow:O} {ex.Message}", stop); }
            poke = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(Math.Max(10, FrequencySec + 8)), stop), poke.Task);   // Collect now starts the next round at once
        }
    }

    async Task SetAsync(string key, string value, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value }); else row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    public record Summary(string Imei, string? Plate, double RunningKm, double? StartOdo, double? EndOdo, DateTime? FirstOnUtc, DateTime? LastOffUtc,
        double RunMin, double IdleMin, double StopMin, double? MaxKmh, double? AvgKmh, int Speeding, int IdleCount, string? StartPlace, string? EndPlace);

    /// <summary>v0.17.77: every Falcon report call - with the login token (each header form tried once if Falcon refuses it).</summary>
    // v0.17.78 (31 Dec 2026): Falcon refuses calls that come too often ("Frequent Call Not Allow"). Each report keeps a gap
    // between its calls; when Falcon still says "too often" the gap is doubled (up to 5 minutes) and the call waits and tries again.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Last, double GapSec)> Pace = new();
    static readonly SemaphoreSlim PaceGate = new(1, 1);
    static string ReportOf(string url) { var q = url.IndexOf('?'); return q > 0 ? url[..q] : url; }
    public static bool TooOften(string text) => text.Contains("Frequent Call", StringComparison.OrdinalIgnoreCase) || text.Contains("too many", StringComparison.OrdinalIgnoreCase);
    /// <summary>Falcon allows each report once every 2 minutes (set in Falcon › Customize APIs: Frequency 00:02:00).
    /// A call that would come too soon is not sent: it waits for the next round.</summary>
    public sealed class LaterException() : Exception("Falcon allows each report once every 2 minutes - this part follows in the next round.");
    async Task<(int Code, string Text)> PostAsync(string url, string json, CancellationToken ct)
    {
        await PaceGate.WaitAsync(ct);
        try
        {
            var rep = ReportOf(url);
            var p = Pace.GetOrAdd(rep, _ => (DateTime.MinValue, GapSec));
            if (p.Last.AddSeconds(p.GapSec) > DateTime.UtcNow) throw new LaterException();
            var r = await PostOnceAsync(url, json, ct);
            if (TooOften(r.Text))
            {
                Pace[rep] = (DateTime.UtcNow, Math.Min(600, p.GapSec * 2));   // Falcon still said too often: wait longer before this report again
                log.LogInformation("Falcon: too often for {R} - next call in {S} s", rep, Math.Min(600, p.GapSec * 2));
                throw new LaterException();
            }
            Pace[rep] = (DateTime.UtcNow, GapSec);
            return r;
        }
        finally { PaceGate.Release(); }
    }
    async Task<(int Code, string Text)> PostOnceAsync(string url, string json, CancellationToken ct)
    {
        var client = http.CreateClient("falcon");
        client.Timeout = TimeSpan.FromSeconds(60);
        async Task<(HttpResponseMessage Res, string Text)> Send(string? tk, int form)
        {
            var rq = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (tk is not null)
                switch (form)
                {
                    case 1: rq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tk); break;
                    case 2: rq.Headers.TryAddWithoutValidation("Authorization", "Token " + tk); break;
                    case 3: rq.Headers.TryAddWithoutValidation("token", tk); rq.Headers.TryAddWithoutValidation("Authorization", tk); break;
                    case 4: rq.Headers.TryAddWithoutValidation("x-access-token", tk); rq.Headers.TryAddWithoutValidation("Authorization", tk); break;
                    default: rq.Headers.TryAddWithoutValidation("Authorization", tk); break;
                }
            var r = await client.SendAsync(rq, ct);
            return (r, await r.Content.ReadAsStringAsync(ct));
        }
        static bool Refused(HttpResponseMessage r, string t) => (int)r.StatusCode is 401 or 403
            || t.Contains("token", StringComparison.OrdinalIgnoreCase) && (t.Contains("invalid", StringComparison.OrdinalIgnoreCase) || t.Contains("expired", StringComparison.OrdinalIgnoreCase));
        var tok = await TokenAsync(false, ct);
        var (res, text) = await Send(tok, headerForm);
        if (tok is not null && Refused(res, text))
        {
            // v0.17.77: Falcon refused - a new token, then each way of writing the token in the header; the one Falcon accepts is kept
            var fresh = await TokenAsync(true, ct);
            foreach (var form in new[] { headerForm, 0, 1, 2, 3, 4 }.Distinct())
            {
                res.Dispose(); (res, text) = await Send(fresh, form);
                if (!Refused(res, text)) { if (headerForm != form) { headerForm = form; log.LogInformation("Falcon accepts the token in header form {F}", form); } break; }
            }
        }
        using var _res = res;
        return ((int)res.StatusCode, text);
    }

    /// <summary>v0.17.52: one call to any Falcon custom API; returns the "data" rows.</summary>
    public async Task<List<JsonElement>> CallAsync(string url, Dictionary<string, string> body, CancellationToken ct)
    {
        var (code, text) = await PostAsync(url, JsonSerializer.Serialize(body), ct);
        if (code is < 200 or > 299) throw new InvalidOperationException($"Falcon answered {code}: {text[..Math.Min(200, text.Length)]}");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && !string.Equals(st.GetString(), "success", StringComparison.OrdinalIgnoreCase))
        {
            var msg = root.TryGetProperty("message", out var m) ? m.ToString() : st.GetString();
            if (msg?.Contains("no data", StringComparison.OrdinalIgnoreCase) == true || msg?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true) return new();
            throw new InvalidOperationException("Falcon: " + msg);
        }
        return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().Select(x => x.Clone()).ToList() : new();
    }

    static string? Str(JsonElement r, params string[] keys)
    {
        foreach (var k in keys)
            if (r.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            { var t = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText(); if (!string.IsNullOrWhiteSpace(t) && t != "--" && t != "NA") return t.Trim(); }
        return null;
    }
    static double? Num(JsonElement r, params string[] keys) => double.TryParse(Str(r, keys), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    // v0.17.83: Falcon's server is in India - its times (in answers AND in the dates we send) are India time (UTC+5:30), not Dubai time.
    // Read as Dubai time, every signal looked 90 minutes in the future ("last signal -90 min ago") and the end of today was cut off.
    public static int FalconUtcOffsetMin = 330;
    static DateTime? When(JsonElement r, params string[] keys) => DateTime.TryParseExact(Str(r, keys), "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? DateTime.SpecifyKind(t.AddMinutes(-FalconUtcOffsetMin), DateTimeKind.Utc) : null;
    static double Mins(string? hhmm) { if (string.IsNullOrWhiteSpace(hhmm)) return 0; var p = hhmm.Split(':'); return p.Length >= 2 && int.TryParse(p[0], out var h) && int.TryParse(p[1], out var m) ? h * 60 + m + (p.Length == 3 && int.TryParse(p[2], out var se) ? se / 60.0 : 0) : 0; }

    /// <summary>One call to the Travel Summary API. Returns one row per IMEI that answered.</summary>
    public async Task<List<Summary>> PullAsync(string url, IEnumerable<string> imeis, DateTime fromDubai, DateTime toDubai, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["start_date_time"] = F(fromDubai), ["end_date_time"] = F(toDubai), ["imei_nos"] = string.Join(",", imeis) });
        var (code, text) = await PostAsync(url, body, ct);
        if (code is < 200 or > 299) throw new InvalidOperationException($"Falcon answered {code}: {text[..Math.Min(200, text.Length)]}");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && !string.Equals(st.GetString(), "success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Falcon: " + (root.TryGetProperty("message", out var m) ? m.ToString() : st.GetString()));
        var list = new List<Summary>();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in data.EnumerateArray())
        {
            string? S(string k) => r.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Number ? v.GetRawText() : null) : null;
            double? N(string k) { var s = S(k); return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null; }
            double Min(string k) { var s = S(k); if (string.IsNullOrWhiteSpace(s)) return 0; var p = s.Split(':'); return p.Length == 3 && int.TryParse(p[0], out var h) && int.TryParse(p[1], out var mi) && int.TryParse(p[2], out var se) ? h * 60 + mi + se / 60.0 : 0; }
            DateTime? T(string k) => DateTime.TryParseExact(S(k), "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? DateTime.SpecifyKind(t.AddHours(-4), DateTimeKind.Utc) : null;
            var imei = S("imei_no") ?? S("imei") ?? "";
            if (imei.Length == 0) continue;
            list.Add(new Summary(imei, S("vehicle_information") ?? S("vehicle_info"), N("running_km") ?? N("total_running_km") ?? 0, N("start_odometer"), N("end_odometer"),
                T("first_ignition_on"), T("last_ignition_off"), Min("running_duration"), Min("idle_duration"), Min("stop_duration"), N("max_speed"), N("avg_spped") ?? N("avg_speed"),
                (int)(N("speeding") ?? 0), (int)(N("Idle_no") ?? N("idle_no") ?? 0), S("start_location"), S("end_location")));
        }
        return list;
    }

    /// <summary>All the given IMEIs over one period: one call with them comma-separated; if Falcon answers for fewer, one call each from then on.</summary>
    async Task<List<Summary>> PullManyAsync(AppDbContext db, string url, List<string> imeis, DateTime from, DateTime to, CancellationToken ct)
    {
        if (imeis.Count == 0) return new();
        // v0.17.78: always ONE call for all vehicles (a vehicle that did not move simply has no row) - one call per vehicle is refused by Falcon
        return await PullAsync(url, imeis, from, to, ct);
    }

    public static Task SeedAsync(AppDbContext db, CancellationToken ct) => SeedImeisAsync(db, ct);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (int.TryParse((await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Falcon.FrequencySec", ct))?.Value, out var fq)) FrequencySec = Math.Clamp(fq, 2, 3600);
        if (int.TryParse((await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Falcon.UtcOffsetMin", ct))?.Value, out var tzOff)) FalconUtcOffsetMin = Math.Clamp(tzOff, -720, 840);
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var url = await UrlAsync(db, KeyTravelUrl, ct);
        if (string.IsNullOrEmpty(url)) return;
        await SeedImeisAsync(db, ct);
        var fleet = await db.FleetVehicles.Where(v => v.TrackerImei != null && v.TrackerImei != "").ToListAsync(ct);
        var cars = await db.Vehicles.Where(v => v.TrackerImei != null && v.TrackerImei != "").ToListAsync(ct);
        var byImei = new Dictionary<string, (Guid Id, string Plate)>();
        foreach (var v in fleet) byImei[Clean(v.TrackerImei)] = (v.Id, v.PlateNo);
        foreach (var c in cars) byImei.TryAdd(Clean(c.TrackerImei), (c.Id, c.PlateNumber));
        if (byImei.Count == 0) return;
        var nowD = Dubai(DateTime.UtcNow); var today = DateOnly.FromDateTime(nowD);
        var runUntil = DateTime.UtcNow.AddMinutes(4);   // extra calls (older days, each van's day) carry on in the next round

        // 1) today so far, every vehicle (one call). Falcon allows each report once every 2 minutes: the extra Travel Summary
        //    calls below (yesterday, older days, each van's working day) wait their turn - one more each round.
        //    Rounds take turns: one round today's totals, the next round the next waiting extra (so both move on).
        if (++travelRound % 2 == 1)
            try { await SaveDaysAsync(db, await PullManyAsync(db, url, byImei.Keys.ToList(), today.ToDateTime(TimeOnly.MinValue), nowD, ct), today, byImei, ct); }
            catch (LaterException) { }
        try
        {
        // 2) yesterday once more after midnight (complete day), and one older missing day per run (up to 60 days back)
        var yesterday = today.AddDays(-1);
        var yDone = await db.FalconDays.AsNoTracking().Where(d => d.Date == yesterday).MaxAsync(d => (DateTime?)d.UpdatedUtc, ct);
        if (yDone is null || Dubai(yDone.Value) < today.ToDateTime(new TimeOnly(0, 5)))
            await SaveDaysAsync(db, await PullManyAsync(db, url, byImei.Keys.ToList(), yesterday.ToDateTime(TimeOnly.MinValue), yesterday.ToDateTime(new TimeOnly(23, 59, 59)), ct), yesterday, byImei, ct);
        // 3) each van's working day, exactly from its start to its end
        var fleetIds = fleet.ToDictionary(v => v.Id);
        var since = DateTime.UtcNow.AddDays(-3);
        var fleetIdList = fleetIds.Keys.ToList();
        var days = await db.FleetDays.Where(d => fleetIdList.Contains(d.VehicleId) && d.StartUtc >= since
            && (d.Status == FleetDayStatus.Active || d.TrackerUtc == null || (d.EndUtc != null && d.TrackerUtc < d.EndUtc.Value.AddMinutes(15)))).ToListAsync(ct);
        foreach (var d in days.OrderBy(x => x.TrackerUtc ?? DateTime.MinValue))
        {
            if (DateTime.UtcNow >= runUntil) break;
            var v = fleetIds[d.VehicleId];
            var endUtc = d.EndUtc ?? DateTime.UtcNow;
            var row = (await PullAsync(url, new[] { Clean(v.TrackerImei) }, Dubai(d.StartUtc), Dubai(endUtc), ct)).FirstOrDefault();
            if (row is null) continue;
            d.TrackerKm = Math.Round(row.RunningKm, 1); d.TrackerStartOdo = row.StartOdo; d.TrackerEndOdo = row.EndOdo; d.TrackerMaxKmh = row.MaxKmh;
            d.TrackerSpeeding = row.Speeding; d.TrackerIdleMin = Math.Round(row.IdleMin, 1); d.TrackerRunMin = Math.Round(row.RunMin, 1); d.TrackerUtc = DateTime.UtcNow;
            // the tracker's own odometer is not the dashboard's: learn the difference from the driver's confirmed start photo
            if (d.StartOdometerKm > 0 && row.StartOdo is double so && so > 0 && d.AiStartStatus is not ("Differs" or "Suspicious")) v.TrackerOffsetKm = Math.Round(d.StartOdometerKm - so, 1);
            if (row.EndOdo is double eo && v.TrackerOffsetKm is double off && eo + off > (v.LastOdometerKm ?? 0)) v.LastOdometerKm = Math.Round(eo + off);
            // odometer photos against the tracker (only once the day has ended)
            if (d.EndOdometerKm is double e && d.Status == FleetDayStatus.Completed)
            {
                var photoKm = e - d.StartOdometerKm;
                var gap = Math.Abs(photoKm - row.RunningKm);
                var note = gap > Math.Max(5, row.RunningKm * 0.10) ? $"Odometer photos: {photoKm:0} km, GPS tracker: {row.RunningKm:0} km (difference {gap:0} km)" : null;
                if (note is not null && d.TrackerNote is null)
                {
                    var drv = await db.Employees.AsNoTracking().Where(x => x.Id == d.DriverId).Select(x => x.FullName).FirstOrDefaultAsync(ct);
                    foreach (var sid in await db.Employees.AsNoTracking().Where(x => x.IsActive && x.FleetRole == FleetRole.Supervisor).Select(x => x.Id).ToListAsync(ct))
                        audit.Notify(sid, null, $"Van {v.PlateNo}: odometer differs from the tracker", $"{drv}, {Dubai(d.StartUtc):dd MMM}: {note}. The tracker km is used; check the odometer photos.", "#/fleet?t=today");
                }
                d.TrackerNote = note;
            }
        }
        await db.SaveChangesAsync(ct);
        // older missing days last (each van's day comes first)
        var have = (await db.FalconDays.AsNoTracking().Where(d => d.Date >= today.AddDays(-60)).Select(d => d.Date).Distinct().ToListAsync(ct)).ToHashSet();
        for (var k = 2; k <= 60 && DateTime.UtcNow < runUntil; k++)
        {
            var d = today.AddDays(-k);
            if (have.Contains(d)) continue;
            var rows = await PullManyAsync(db, url, byImei.Keys.ToList(), d.ToDateTime(TimeOnly.MinValue), d.ToDateTime(new TimeOnly(23, 59, 59)), ct);
            if (rows.Count == 0) rows.Add(new Summary(byImei.Keys.First(), null, 0, null, null, null, null, 0, 0, 0, null, null, 0, 0, null, null));   // mark the day as asked
            await SaveDaysAsync(db, rows, d, byImei, ct);
            break;
        }

        await db.SaveChangesAsync(ct);
        }
        catch (LaterException) { await db.SaveChangesAsync(ct); }
        // v0.17.52 (agreed 29 Dec 2026): live positions, stops at donors, driving violations, silent trackers
        var problems = new List<string>();
        async Task Try(string what, Func<Task> work) { try { await work(); } catch (LaterException) { } catch (Exception ex) when (!ct.IsCancellationRequested) { problems.Add($"{what}: {ex.Message}"); db.ChangeTracker.Clear(); } }
        await Try("Live", () => LiveAsync(db, audit, byImei, ct));
        await Try("Vans", () => VansFromTrackerAsync(db, audit, scope.ServiceProvider.GetRequiredService<FleetCollectionService>(), ct));   // v0.17.85
        var rs = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetAsync();
        await Try("Stops", () => StopsAsync(db, fleet, (rs.OfficeLat, rs.OfficeLng), ct));
        await Try("Eco driving", () => EcoAsync(db, ct));
        await Try("Inactive", () => InactiveAsync(db, audit, byImei, ct));
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(" | ", problems));
        var row0 = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyLastOk, ct);
        if (row0 is null) db.AppSettings.Add(new AppSetting { Key = KeyLastOk, Value = DateTime.UtcNow.ToString("O") }); else row0.Value = DateTime.UtcNow.ToString("O");
        var err = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyLastError, ct);
        if (err is not null) db.AppSettings.Remove(err);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>v0.17.50: Tarahum's Falcon device list (29 Dec 2026). A vehicle with no IMEI yet gets its tracker by plate (same plate
    /// code + number); a vehicle whose plate does not match yet (e.g. S-68005 before it is corrected to K-68005) is left for the office.</summary>
    static readonly (string Plate, string Imei)[] FalconList =
    {
        ("DD-43819", "869066062196754"), ("G-19236", "869066062217808"), ("H-77653", "869066062209060"), ("H-85144", "869066062129755"),
        ("H-85150", "869066062184073"), ("K-68005", "869066062209177"), ("K-68082", "869066062217832"), ("N-37148", "869066062147831"),
        ("P-44291", "869066062122495"), ("P-70738", "869066062217600"), ("P-72390", "869066062205183"), ("S-49832", "869066062209052"),
        ("X-20788", "869066062217824"),
    };

    static async Task Put(AppDbContext db, string key, string value, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value }); else row.Value = value;
        await db.SaveChangesAsync(ct);
    }
    static async Task SeedImeisAsync(AppDbContext db, CancellationToken ct)
    {
        var fleet = await db.FleetVehicles.ToListAsync(ct);
        var cars = await db.Vehicles.Where(v => v.IsActive).ToListAsync(ct);
        var used = fleet.Select(v => v.TrackerImei).Concat(cars.Select(c => c.TrackerImei)).Where(x => !string.IsNullOrEmpty(x)).ToHashSet();
        var changed = false;
        foreach (var (plate, imei) in FalconList)
        {
            if (used.Contains(imei)) continue;
            // exact plate (code + number) only - a fleet van first, then a car
            var f = fleet.FirstOrDefault(v => string.IsNullOrEmpty(v.TrackerImei) && Plates.Same(v.PlateNo, plate));
            if (f is not null) { f.TrackerImei = imei; used.Add(imei); changed = true; continue; }
            var c = cars.FirstOrDefault(v => string.IsNullOrEmpty(v.TrackerImei) && Plates.Same(v.PlateNumber, plate));
            if (c is not null) { c.TrackerImei = imei; used.Add(imei); changed = true; }
        }
        if (changed) await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ v0.17.52 live
    async Task LiveAsync(AppDbContext db, AuditService audit, Dictionary<string, (Guid Id, string Plate)> byImei, CancellationToken ct)
    {
        var url = await UrlAsync(db, KeyLiveUrl, ct); if (url is null) return;
        // v0.17.78: exactly as Falcon's example - today from midnight to now, "imei_no": "" = every vehicle in one answer
        var nowL = Dubai(DateTime.UtcNow);
        // v0.17.82: Falcon answered "Invalid Request Parameters" to one way of asking - each way is tried in turn (one per round,
        // Falcon allows the report once every 2 minutes) and the way Falcon accepts is kept
        var forms = new List<Dictionary<string, string>>
        {
            new() { ["start_date_time"] = F(nowL.Date), ["end_date_time"] = F(nowL.Date.AddDays(1).AddSeconds(-1)), ["imei_no"] = "" },   // Falcon's example: the whole day
            new() { ["imei_nos"] = string.Join(",", byImei.Keys) },                                                                      // the form used before 0.17.78
            new() { ["start_date_time"] = F(nowL.Date), ["end_date_time"] = F(nowL), ["imei_no"] = "" },
            new() { ["start_date_time"] = F(nowL.Date), ["end_date_time"] = F(nowL.Date.AddDays(1).AddSeconds(-1)), ["imei_no"] = string.Join(",", byImei.Keys) },
        };
        var formRow = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "Falcon.LiveForm", ct);
        var form = int.TryParse(formRow?.Value, out var fi) ? Math.Clamp(fi, 0, forms.Count - 1) : 0;
        List<JsonElement> rows;
        try { rows = await CallAsync(url, forms[form], ct); }
        catch (LaterException) { throw; }
        catch (Exception ex)
        {
            if (ex.Message.Contains("Invalid Request", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("parameter", StringComparison.OrdinalIgnoreCase))
                await Put(db, "Falcon.LiveForm", ((form + 1) % forms.Count).ToString(), ct);   // next round asks the next way
            await Put(db, "Falcon.LiveError", $"{DateTime.UtcNow:O} {ex.Message}", ct); throw;
        }
        // v0.17.80: a van whose tracker IMEI is not saved is matched by its plate number in Falcon's vehicle name, and its IMEI is saved
        var noImei = await db.FleetVehicles.Where(v => v.IsActive && (v.TrackerImei == null || v.TrackerImei == "")).ToListAsync(ct);
        foreach (var r in rows)
        {
            var imei0 = Clean(Str(r, "imei_no", "display_imei_no")); if (imei0.Length == 0 || byImei.ContainsKey(imei0)) continue;
            var name = Str(r, "0bject_name", "object_name", "vehicle_information") ?? "";
            var tokens = System.Text.RegularExpressions.Regex.Matches(name, @"\d{3,}").Select(m2 => m2.Value).ToHashSet();
            var van = noImei.FirstOrDefault(v => { var d = new string((v.PlateNo ?? "").Where(char.IsDigit).ToArray()); return d.Length >= 3 && tokens.Contains(d); });
            if (van is null) continue;
            van.TrackerImei = imei0; noImei.Remove(van); byImei[imei0] = (van.Id, van.PlateNo);
            log.LogInformation("Falcon tracker {I} matched to van {P} by plate", imei0, van.PlateNo);
        }
        var have = await db.FalconLives.ToListAsync(ct);
        foreach (var r in rows)
        {
            var imei = Clean(Str(r, "imei_no", "display_imei_no")); if (imei.Length == 0) continue;
            var x = have.FirstOrDefault(h => h.Imei == imei);
            if (x is null) { x = new FalconLive { Imei = imei }; db.FalconLives.Add(x); have.Add(x); }
            var coords = Str(r, "coordinates") ?? "";
            var m = System.Text.RegularExpressions.Regex.Match(coords, @"(-?\d+\.\d+)\s*,\s*(-?\d+\.\d+)");
            if (m.Success) { x.Lat = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); x.Lng = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); }
            else if (Num(r, "latitude", "lat", "Latitude") is double la && Num(r, "longitude", "lng", "lon", "Longitude") is double lo && la != 0 && lo != 0) { x.Lat = la; x.Lng = lo; }   // v0.17.83: other answer forms
            x.VehicleId = byImei.TryGetValue(imei, out var v) ? v.Id : null; x.Plate = Str(r, "0bject_name", "object_name", "vehicle_information") ?? (byImei.TryGetValue(imei, out var v2) ? v2.Plate : null);
            x.SpeedKmh = Num(r, "speed"); x.Ignition = Str(r, "ignition_status") is string ig ? ig.Equals("On", StringComparison.OrdinalIgnoreCase) : null;
            x.Status = Str(r, "status_hidden", "vehicle_mode"); x.Place = Str(r, "location", "address"); x.LastDataUtc = When(r, "last_data"); x.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        // v0.17.80: when the live positions last came, and how many trackers answered (shown on the live map)
        await Put(db, "Falcon.LiveOkUtc", DateTime.UtcNow.ToString("O"), ct);
        await Put(db, "Falcon.LiveCount", rows.Count.ToString(), ct);
        await Put(db, "Falcon.LiveError", "", ct);
    }

    // ------------------------------------------------------------------ v0.17.85 the tracker instead of the phone for fleet vans
    /// <summary>Agreed 31 Dec 2026: a fleet van with a working Falcon tracker is followed by the tracker, not the driver's phone.
    /// "Working" = the tracker sent a position in the last 15 minutes (otherwise the phone is used, so nothing is lost).
    /// Private cars and vehicles without a Falcon tracker keep using the phone.</summary>
    public static async Task<bool> LiveTrackedAsync(AppDbContext db, Guid fleetVehicleId, CancellationToken ct)
    {
        var imei = await db.FleetVehicles.AsNoTracking().Where(v => v.Id == fleetVehicleId).Select(v => v.TrackerImei).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(imei)) return false;
        var since = DateTime.UtcNow.AddMinutes(-15);
        return await db.FalconLives.AsNoTracking().AnyAsync(x => x.Imei == imei && x.LastDataUtc >= since && x.Lat != null, ct);
    }

    /// <summary>A day of a van followed by its tracker (its km and stops came from Falcon).</summary>
    public static async Task<bool> DayTrackedAsync(AppDbContext db, FleetDay d, CancellationToken ct) =>
        d.TrackerKm is > 0 || await db.FalconStops.AsNoTracking().AnyAsync(x => x.DayId == d.Id, ct);

    static readonly Guid LiveImport = new("f41c0a00-0000-4000-8000-000000000085");

    /// <summary>Each working van with a tracker: its position, "Nearby" at the donor, arrival at the office to unload and the
    /// over-120 km/h alert now come from the tracker; the route is kept for the day's playback.</summary>
    async Task VansFromTrackerAsync(AppDbContext db, AuditService audit, FleetCollectionService fleet, CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddMinutes(-15);
        var lives = await db.FalconLives.AsNoTracking().Where(x => x.Lat != null && x.Lng != null && x.LastDataUtc >= since).ToListAsync(ct);
        if (lives.Count == 0) return;
        var vans = await db.FleetVehicles.AsNoTracking().Where(v => v.TrackerImei != null && v.TrackerImei != "").ToListAsync(ct);
        var days = await db.FleetDays.Where(d => d.Status == FleetDayStatus.Active).ToListAsync(ct);
        foreach (var d in days)
        {
            var v = vans.FirstOrDefault(x => x.Id == d.VehicleId); if (v is null) continue;
            var t = lives.FirstOrDefault(x => x.Imei == Clean(v.TrackerImei)); if (t?.LastDataUtc is not DateTime at) continue;
            var lat = t.Lat!.Value; var lng = t.Lng!.Value;
            { d.LastLat = lat; d.LastLng = lng; d.LastSpeedKmh = t.SpeedKmh; d.LastSeenUtc = at; }
            var plate = new string((v.PlateNo ?? "").Where(char.IsDigit).ToArray());
            if (plate.Length > 0 && !await db.TrackerPoints.AnyAsync(p => p.Plate == plate && p.Utc == at, ct))
                db.TrackerPoints.Add(new TrackerPoint { Plate = plate, Utc = at, Lat = lat, Lng = lng, SpeedKmh = t.SpeedKmh, ImportId = LiveImport });
            await fleet.CheckNearbyAsync(d, lat, lng, ct);
            await fleet.CheckUnloadArrivedAsync(d, new[] { (at, lat, lng) }, ct);
            if (d.SpeedAlertUtc is null && t.SpeedKmh > 120)
            {
                d.SpeedAlertUtc = DateTime.UtcNow;
                var who = await db.Employees.AsNoTracking().Where(e => e.Id == d.DriverId).Select(e => e.FullName).FirstOrDefaultAsync(ct);
                var body = $"{who} ({v.PlateNo}) drove at {t.SpeedKmh:0} km/h at {at.AddHours(4):HH:mm} (Falcon tracker). https://www.google.com/maps?q={lat.ToString(CultureInfo.InvariantCulture)},{lng.ToString(CultureInfo.InvariantCulture)}";
                foreach (var sid in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct))
                    audit.Notify(sid, null, "Van over 120 km/h", body, $"fleet:day:{d.Id}");
                audit.Notify(null, UserRole.Admin, "Van over 120 km/h", body, $"fleet:day:{d.Id}");
            }
        }
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ v0.17.52 stops: real arrival at donors, unplanned stops
    async Task StopsAsync(AppDbContext db, List<FleetVehicle> fleet, (double, double) office, CancellationToken ct)
    {
        var url = await UrlAsync(db, KeyStopsUrl, ct); if (url is null) return;
        var since = DateTime.UtcNow.AddDays(-2);
        var ids = fleet.Select(v => v.Id).ToList();
        // vans working now, or whose day ended in the last 30 minutes (one more look to catch the last stops)
        var days = await db.FleetDays.Where(d => ids.Contains(d.VehicleId) && d.StartUtc >= since && (d.Status == FleetDayStatus.Active || (d.EndUtc != null && d.EndUtc > DateTime.UtcNow.AddMinutes(-30)))).ToListAsync(ct);
        // v0.17.78: one van per round (Falcon allows the report once every 2 minutes) - the vans take turns
        if (days.Count > 1) { var k = stopsTurn++ % days.Count; days = days.Skip(k).Concat(days.Take(k)).ToList(); }
        foreach (var d in days)
        {
            var v = fleet.First(x => x.Id == d.VehicleId); var imei = Clean(v.TrackerImei);
            var rows = await CallAsync(url, new() { ["start_date_time"] = F(Dubai(d.StartUtc)), ["end_date_time"] = F(Dubai(d.EndUtc ?? DateTime.UtcNow)), ["imei_no"] = imei,
                ["time_range_start_time"] = "", ["time_range_end_time"] = "", ["duration_filter_condition"] = "greater_than", ["duration_filter"] = "2" }, ct);
            var jobs = await db.FleetJobs.Where(j => j.DayId == d.Id && j.Lat != null && j.Lng != null).ToListAsync(ct);
            var stored = await db.FalconStops.Where(x => x.Imei == imei && x.ArrivalUtc >= d.StartUtc.AddHours(-1)).ToListAsync(ct);
            foreach (var r in rows)
            {
                if (When(r, "arrival_time") is not DateTime arr) continue;
                var x = stored.FirstOrDefault(s => s.ArrivalUtc == arr);
                if (x is null) { x = new FalconStop { Imei = imei, ArrivalUtc = arr }; db.FalconStops.Add(x); stored.Add(x); }
                var map = Str(r, "maplocation") ?? "";
                var mm = System.Text.RegularExpressions.Regex.Match(map, @"^(-?\d+\.\d+),(-?\d+\.\d+)");
                if (mm.Success) { x.Lat = double.Parse(mm.Groups[1].Value, CultureInfo.InvariantCulture); x.Lng = double.Parse(mm.Groups[2].Value, CultureInfo.InvariantCulture); }
                var dep = When(r, "started_at2");
                x.DepartUtc = dep is DateTime dd && dd > arr && (d.EndUtc is null || dd <= d.EndUtc.Value.AddHours(1)) ? dd : null;
                x.Place = Str(r, "location"); x.ParkMin = Mins(Str(r, "park_time")); x.IdleMin = Mins(Str(r, "idle_duration")); x.VehicleId = v.Id; x.DayId = d.Id;
                // what the stop was
                FleetJob? near = x.Lat is double la && x.Lng is double lo ? jobs.Select(j => (j, km: FuelTrack.Core.Calc.GeoMath.HaversineKm(la, lo, j.Lat!.Value, j.Lng!.Value))).Where(t => t.km <= 0.3).OrderBy(t => t.km).Select(t => t.j).FirstOrDefault() : null;
                if (near is not null)
                {
                    x.Kind = "donor"; x.JobId = near.Id; x.JobName = near.DonorName;
                    if (near.TrackerArrivedUtc is null || arr < near.TrackerArrivedUtc) near.TrackerArrivedUtc = arr;
                    if (x.DepartUtc is DateTime left && (near.TrackerLeftUtc is null || left > near.TrackerLeftUtc)) near.TrackerLeftUtc = left;
                }
                else if (x.Lat is double la2 && x.Lng is double lo2 && FuelTrack.Core.Calc.GeoMath.HaversineKm(la2, lo2, office.Item1, office.Item2) <= 0.5) x.Kind = "yard";
                else if (System.Text.RegularExpressions.Regex.IsMatch(x.Place ?? "", "ENOC|ADNOC|EPPCO|Emarat|Petrol|Fuel|Gas Station", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) x.Kind = "fuel";
                else x.Kind = "other";
            }
            await db.SaveChangesAsync(ct);
        }
    }

    // ------------------------------------------------------------------ v0.17.52 driving violations on the person who drove
    async Task EcoAsync(AppDbContext db, CancellationToken ct)
    {
        var url = await UrlAsync(db, KeyEcoUrl, ct); if (url is null) return;
        var nowD = Dubai(DateTime.UtcNow);
        // today, and yesterday once more after midnight
        // v0.17.78: today and yesterday take turns (one call per round)
        foreach (var day in (ecoTurn++ % 3 == 2 ? new[] { DateOnly.FromDateTime(nowD).AddDays(-1) } : new[] { DateOnly.FromDateTime(nowD) }))
        {
            if (day < DateOnly.FromDateTime(nowD) && nowD.TimeOfDay > TimeSpan.FromMinutes(30)) continue;
            var rows = await CallAsync(url, new() { ["start_date_time"] = F(day.ToDateTime(TimeOnly.MinValue)), ["end_date_time"] = F(day == DateOnly.FromDateTime(nowD) ? nowD : day.ToDateTime(new TimeOnly(23, 59, 59))),
                ["company_names"] = "Tarahum Charity Foundation", ["employee_nos"] = "" }, ct);
            var fleet = await db.FleetVehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNo }).ToListAsync(ct);
            var cars = await db.Vehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNumber, v.EmployeeId }).ToListAsync(ct);
            var from = day.ToDateTime(TimeOnly.MinValue).AddHours(-4); var to = from.AddDays(1);
            var have = await db.FalconViolations.Where(x => x.Utc >= from && x.Utc < to).ToListAsync(ct);
            var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= from.AddHours(-12) && d.StartUtc < to).Select(d => new { d.VehicleId, d.DriverId, d.StartUtc, d.EndUtc }).ToListAsync(ct);
            var trips = await db.Trips.AsNoTracking().Where(t => t.StartUtc >= from.AddHours(-12) && t.StartUtc < to).Select(t => new { t.VehicleId, t.EmployeeId, t.StartUtc, t.EndUtc }).ToListAsync(ct);
            var custody = await db.VehicleCustodies.AsNoTracking().Where(c => c.TakenUtc < to && (c.ReturnedUtc == null || c.ReturnedUtc > from)).Select(c => new { c.VehicleId, c.EmployeeId, c.TakenUtc, c.ReturnedUtc }).ToListAsync(ct);
            foreach (var r in rows)
            {
                var plate = Str(r, "object_name", "vehicle_information") ?? ""; var kind = Str(r, "violation") ?? "Violation";
                if (When(r, "data_time") is not DateTime utc || plate.Length == 0) continue;
                if (have.Any(h => h.Plate == plate && h.Utc == utc && h.Kind == kind)) continue;
                var vid = fleet.FirstOrDefault(v => Plates.Same(v.PlateNo, plate))?.Id ?? cars.FirstOrDefault(c => Plates.Same(c.PlateNumber, plate))?.Id;
                Guid? driver = null;
                if (vid is Guid g)
                    driver = days.FirstOrDefault(d => d.VehicleId == g && d.StartUtc <= utc && (d.EndUtc ?? DateTime.UtcNow) >= utc)?.DriverId
                        ?? trips.FirstOrDefault(t => t.VehicleId == g && t.StartUtc <= utc && (t.EndUtc ?? DateTime.UtcNow) >= utc)?.EmployeeId
                        ?? custody.FirstOrDefault(c => c.VehicleId == g && c.TakenUtc <= utc && (c.ReturnedUtc ?? DateTime.UtcNow) >= utc)?.EmployeeId
                        ?? cars.FirstOrDefault(c => c.Id == g)?.EmployeeId;
                var x = new FalconViolation { Plate = plate, Utc = utc, Kind = kind, DurationMin = Mins(Str(r, "duration")), Points = (int)(Num(r, "penalty_points") ?? 0),
                    Place = Str(r, "location"), MaxKmh = Num(r, "max_speed"), VehicleId = vid, DriverId = driver };
                db.FalconViolations.Add(x); have.Add(x);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    // ------------------------------------------------------------------ v0.17.52 trackers that stopped reporting
    async Task InactiveAsync(AppDbContext db, AuditService audit, Dictionary<string, (Guid Id, string Plate)> byImei, CancellationToken ct)
    {
        var lives = await db.FalconLives.Where(l => l.VehicleId != null).ToListAsync(ct);
        var url = await UrlAsync(db, KeyInactiveUrl, ct);
        var nowD = Dubai(DateTime.UtcNow);
        if (url is not null && nowD.Minute < 3)   // once an hour is enough
        {
            var rows = await CallAsync(url, new() { ["start_date_time"] = F(nowD.AddDays(-1)), ["end_date_time"] = F(nowD), ["imei_nos"] = string.Join(",", byImei.Keys) }, ct);
            foreach (var r in rows)
                if (lives.FirstOrDefault(l => l.Imei == Clean(Str(r, "imei_no"))) is { } l) l.InactiveDays = (int)(Num(r, "inactive_days") ?? 0);
        }
        // silent for a day or more (no signal), or the Inactive report says so: tell the supervisors and the vehicle inspector, once a day
        var who = await db.Employees.AsNoTracking().Where(e => e.IsActive && (e.FleetRole == FleetRole.Supervisor || e.IsVehicleInspector)).Select(e => e.Id).ToListAsync(ct);
        foreach (var l in lives)
        {
            var silentH = l.LastDataUtc is DateTime ld ? (DateTime.UtcNow - ld).TotalHours : 0;
            if ((silentH >= 24 || l.InactiveDays >= 1) && (l.SilentNotifiedUtc is null || l.SilentNotifiedUtc < DateTime.UtcNow.AddHours(-24)))
            {
                foreach (var id in who) audit.Notify(id, null, $"GPS tracker silent: {l.Plate}", $"The Falcon tracker on {l.Plate} has not reported for {(silentH >= 24 ? $"{silentH / 24:0} day(s)" : $"{l.InactiveDays} day(s)")}. Last place: {l.Place ?? "unknown"}. Check the tracker (power, SIM) or tell Falcon.", "#/settings");
                l.SilentNotifiedUtc = DateTime.UtcNow;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    static string Clean(string? imei) => new string((imei ?? "").Where(char.IsDigit).ToArray());

    async Task SaveDaysAsync(AppDbContext db, List<Summary> rows, DateOnly date, Dictionary<string, (Guid Id, string Plate)> byImei, CancellationToken ct)
    {
        var existing = await db.FalconDays.Where(x => x.Date == date).ToListAsync(ct);
        foreach (var r in rows)
        {
            var imei = Clean(r.Imei);
            var x = existing.FirstOrDefault(e => e.Imei == imei);
            if (x is null) { x = new FalconDay { Imei = imei, Date = date }; db.FalconDays.Add(x); existing.Add(x); }
            x.VehicleId = byImei.TryGetValue(imei, out var v) ? v.Id : null; x.Plate = r.Plate ?? (byImei.TryGetValue(imei, out var v2) ? v2.Plate : null);
            x.RunningKm = Math.Round(r.RunningKm, 1); x.StartOdo = r.StartOdo; x.EndOdo = r.EndOdo; x.FirstOnUtc = r.FirstOnUtc; x.LastOffUtc = r.LastOffUtc;
            x.RunMin = Math.Round(r.RunMin, 1); x.IdleMin = Math.Round(r.IdleMin, 1); x.StopMin = Math.Round(r.StopMin, 1); x.MaxKmh = r.MaxKmh; x.AvgKmh = r.AvgKmh;
            x.Speeding = r.Speeding; x.IdleCount = r.IdleCount; x.StartPlace = r.StartPlace; x.EndPlace = r.EndPlace; x.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        // Tarahum cars: learn the dashboard difference from the first odometer photo of a day taken before the engine started
        foreach (var r in rows.Where(r => r.StartOdo is > 0 && r.FirstOnUtc is not null))
            if (byImei.TryGetValue(Clean(r.Imei), out var cv) && await db.Vehicles.FirstOrDefaultAsync(c => c.Id == cv.Id, ct) is { } car0)
            {
                var dayStart = date.ToDateTime(TimeOnly.MinValue).AddHours(-4);
                var first = await db.OdometerReadings.AsNoTracking().Where(o => o.VehicleId == car0.Id && o.CapturedUtc >= dayStart && o.CapturedUtc <= r.FirstOnUtc!.Value.AddMinutes(5) && o.ConfirmedValueKm > 0)
                    .OrderBy(o => o.CapturedUtc).FirstOrDefaultAsync(ct);
                if (first is not null) car0.TrackerOffsetKm = Math.Round(first.ConfirmedValueKm - r.StartOdo!.Value, 1);
            }
        // ... and keep their last odometer up to date once that difference is known
        foreach (var r in rows.Where(r => r.EndOdo is not null))
            if (byImei.TryGetValue(Clean(r.Imei), out var v) && await db.Vehicles.FirstOrDefaultAsync(c => c.Id == v.Id, ct) is { } car && car.TrackerOffsetKm is double off && r.EndOdo!.Value + off > (car.LastOdometerKm ?? 0))
                car.LastOdometerKm = Math.Round(r.EndOdo.Value + off);
        await db.SaveChangesAsync(ct);
    }
}
