// v0.16.6 (agreed with Faraz Moula, 25 Dec 2026): a real 3D model of each vehicle, made by AI (Tripo3D) from the vehicle's
// own inspection photos (front + left / back / right) - its true shape, colour, stickers and logo. Made once, automatically,
// from the first inspection with a front photo and at least one more side; "Remake" makes it again (e.g. after repainting).
// The finished model is kept on the server (Tripo keeps its files only 7 days). Until it is ready, the drawn model is shown.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record Model3DState(string State, string? TaskId = null, Guid? InspectionId = null, string? Message = null, DateTime? Utc = null, int Progress = 0);

public static class Vehicle3D
{
    public static string Key(Guid vehicleId) => "Veh.Model3D." + vehicleId;
    public static string FilePath(FileStorage files, Guid vehicleId) => files.Under("documents", "models3d", vehicleId + ".glb");
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

    public static async Task<Model3DState?> GetAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(x => x.Key == Key(id)).Select(x => x.Value).FirstOrDefaultAsync(ct);
        try { return v is null ? null : JsonSerializer.Deserialize<Model3DState>(v, J); } catch { return null; }
    }

    public static async Task SetAsync(AppDbContext db, Guid id, Model3DState s, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == Key(id), ct);
        var json = JsonSerializer.Serialize(s with { Utc = DateTime.UtcNow }, J);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = Key(id), Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The newest inspection of this vehicle that has a front photo and at least one more side (newest photo per side).</summary>
    public static async Task<(Guid InspectionId, Dictionary<string, string> Photos)?> PhotosAsync(AppDbContext db, FileStorage files, Guid vehicleId, Guid? inspectionId, CancellationToken ct)
    {
        var ins = await db.VehicleInspections.AsNoTracking().Where(x => x.VehicleId == vehicleId && (inspectionId == null || x.Id == inspectionId))
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.CreatedUtc).Select(x => new { x.Id, x.Status }).Take(12).ToListAsync(ct);
        foreach (var (iid, done) in ins.Select(x => (x.Id, x.Status == "Done")))
        {
            var ph = await db.InspectionPhotos.AsNoTracking().Where(p => p.InspectionId == iid && (p.Side == "Front" || p.Side == "Left" || p.Side == "Back" || p.Side == "Right"))
                .OrderByDescending(p => p.CreatedUtc).ToListAsync(ct);
            var map = new Dictionary<string, string>();
            foreach (var p in ph)
            {
                var f = files.Under("documents", "inspections", p.PhotoPath);
                if (!map.ContainsKey(p.Side) && File.Exists(f)) map[p.Side] = f;
            }
            // a finished inspection, or all four sides already taken (so a half-done inspection doesn't make a poorer model)
            if (map.ContainsKey("Front") && map.Count >= 2 && (done || map.Count == 4 || inspectionId is not null)) return (iid, map);
        }
        return null;
    }
}

public class Vehicle3DMaker(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<Vehicle3DMaker> log) : BackgroundService
{
    static string? baseUrl;   // the international site first, the other one if it can't be reached
    static readonly string[] Bases = { "https://openapi.tripo3d.ai/v3", "https://openapi.tripo3d.com/v3" };
    public static void Poke() => poke.TrySetResult();
    static TaskCompletionSource poke = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(90), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RoundAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "3D models"); }
            poke = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(45), stop), poke.Task);
        }
    }

    async Task<HttpResponseMessage> SendAsync(Func<string, HttpRequestMessage> make, CancellationToken ct)
    {
        // v0.17.74: a key is made for ONE Tripo3D site (international .ai or China .com). If one site does not accept the key
        // (401/403) the other is tried too, and the server only stays with a site that accepted the key - before, one missed
        // answer from the international site left every later request on the China site, which refused the key.
        var c = http.CreateClient("ai");
        HttpResponseMessage? refused = null;
        foreach (var b in baseUrl is null ? Bases : new[] { baseUrl }.Concat(Bases.Where(x => x != baseUrl)))
        {
            try
            {
                var r = await c.SendAsync(make(b), ct);
                if ((int)r.StatusCode is 401 or 403) { refused?.Dispose(); refused = r; if (baseUrl == b) baseUrl = null; continue; }
                refused?.Dispose(); baseUrl = b; return r;
            }
            catch (HttpRequestException) { }
        }
        if (refused is not null) return refused;
        throw new HttpRequestException("Tripo3D can't be reached from the server (internet or firewall).");
    }

    static string Err(JsonNode? n, string fallback) => n?["message"]?.GetValue<string>() ?? n?["data"]?["error_message"]?.GetValue<string>() ?? fallback;

    async Task RoundAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var files = scope.ServiceProvider.GetRequiredService<FileStorage>();
        var ai = scope.ServiceProvider.GetRequiredService<AiService>();
        var key = FuelTrack.Server.Controllers.FleetRecordsController.CleanKey((await ai.GetSettingsAsync(ct)).Tripo3dApiKey?.Trim());   // v0.17.81: no invisible characters
        if (string.IsNullOrEmpty(key)) return;
        var fleet = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => v.Id).ToListAsync(ct);
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")).Select(v => v.Id).ToListAsync(ct);
        var started = 0;
        var keyMark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key + "|v0.17.76")))[..16];
        var mark = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "Veh3D.KeyMark", ct);
        if (mark?.Value != keyMark)
        {
            // a new key (or this fix): vehicles that failed only because the key was refused are tried again by themselves
            foreach (var vid in fleet.Concat(cars))
                if (await Vehicle3D.GetAsync(db, vid, ct) is { State: "failed" } f && (f.Message ?? "").StartsWith("The Tripo3D key was not accepted"))
                    await Vehicle3D.SetAsync(db, vid, new Model3DState("queued", null, f.InspectionId, "Being tried again with the Tripo3D key"), ct);
            if (mark is null) db.AppSettings.Add(new AppSetting { Key = "Veh3D.KeyMark", Value = keyMark }); else mark.Value = keyMark;
            await db.SaveChangesAsync(ct);
        }
        // v0.17.25: models made from a catalogue photo are made again once, from the vehicle's own photos
        if (!await db.AppSettings.AnyAsync(x => x.Key == "Veh3D.OwnPhotos.v1", ct))
        {
            foreach (var vid in fleet.Concat(cars))
                if (await Vehicle3D.GetAsync(db, vid, ct) is { } old && old.State != "making" && (old.Message ?? "").StartsWith("Catalogue model"))
                    await Vehicle3D.SetAsync(db, vid, new Model3DState("queued", null, null, "Being made again from this vehicle's own photos"), ct);
            db.AppSettings.Add(new AppSetting { Key = "Veh3D.OwnPhotos.v1", Value = DateTime.UtcNow.ToString("o") });
            await db.SaveChangesAsync(ct);
        }
        foreach (var vid in fleet.Concat(cars))
        {
            if (ct.IsCancellationRequested) return;
            var st = await Vehicle3D.GetAsync(db, vid, ct);
            if (st?.State == "making" && st.TaskId is string task) { await PollAsync(db, files, key, vid, st, task, ct); continue; }
            if (started >= 2 || !(st is null || st.State == "queued")) continue;   // made once; "Remake" asks again
            var photos = await Vehicle3D.PhotosAsync(db, files, vid, st?.InspectionId, ct);
            if (photos is null) { if (st?.State == "queued" && st.InspectionId is null) await Vehicle3D.SetAsync(db, vid, st with { Message = "Waiting for a front photo and one more side" }, ct); continue; }
            started++;
            // v0.17.25 (agreed with Faraz Moula, 28 Dec 2026): the model is made from the vehicle's OWN inspection photos, so it has
            // its real colour, spare wheel, stickers and details (the catalogue model looked like a different car)
            await StartAsync(db, key, vid, photos.Value.InspectionId, photos.Value.Photos, ct);
        }
    }

    async Task StartAsync(AppDbContext db, string key, Guid vid, Guid iid, Dictionary<string, string> photos, CancellationToken ct)
    {
        try
        {
            var inputs = new JsonArray();
            foreach (var (side, f) in photos)
            {
                var big = f + ".l.jpg";   // up to 1600 px: sharp enough, quick to send
                var path = await Thumbnails.MakeAsync(f, big, null, 1600) ? big : f;
                var bytes = await File.ReadAllBytesAsync(path, ct);
                using var up = await SendAsync(b =>
                {
                    var form = new MultipartFormDataContent();
                    var fc = new ByteArrayContent(bytes); fc.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                    form.Add(fc, "file", side.ToLowerInvariant() + ".jpg");
                    var rq = new HttpRequestMessage(HttpMethod.Post, b + "/files") { Content = form };
                    rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    return rq;
                }, ct);
                var uj = JsonNode.Parse(await up.Content.ReadAsStringAsync(ct));
                var token = uj?["data"]?["file_token"]?.GetValue<string>();
                if (!up.IsSuccessStatusCode || token is null) throw new InvalidOperationException(Fail((int)up.StatusCode, Err(uj, "photo upload failed")));
                inputs.Add(new JsonObject { [side.ToLowerInvariant()] = token });
            }
            var body = new JsonObject
            {
                ["inputs"] = inputs, ["model"] = "v3.5-20261108", ["texture"] = true, ["pbr"] = true,
                ["texture_quality"] = "detailed", ["texture_version"] = "v3.5-20260815", ["delight"] = true, ["geometry_quality"] = "standard", ["face_limit"] = 150000, ["export_orientation"] = "+x",
            }.ToJsonString();
            using var r = await SendAsync(b =>
            {
                var rq = new HttpRequestMessage(HttpMethod.Post, b + "/generation/multiview-to-model") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
                rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return rq;
            }, ct);
            var j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
            var task = j?["data"]?["task_id"]?.GetValue<string>();
            if (!r.IsSuccessStatusCode || task is null) throw new InvalidOperationException(Fail((int)r.StatusCode, Err(j, "the 3D model could not be started")));
            await Vehicle3D.SetAsync(db, vid, new Model3DState("making", task, iid, $"Made from {photos.Count} photos ({string.Join(", ", photos.Keys)})"), ct);
            log.LogInformation("3D model started for {V}: {T}", vid, task);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await Vehicle3D.SetAsync(db, vid, new Model3DState("failed", null, iid, ex.Message), ct);
        }
    }

    /// <summary>Finds catalogue photos of the same make and model (Wikimedia Commons, free to use), lets Tarahum AI pick the cleanest,
    /// and asks Tripo3D for a model from it. False when no usable photo is found.</summary>
    async Task<bool> StartCatalogueAsync(AppDbContext db, FileStorage files, AiService ai, string key, Guid vid, Guid iid, CancellationToken ct)
    {
        string make = "", model = "", year = "";
        var fv = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vid, ct);
        if (fv is not null) { make = fv.Make ?? ""; model = fv.Model ?? ""; year = fv.Year?.ToString() ?? ""; }
        else if (await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vid, ct) is { } car) { make = car.Make ?? ""; model = car.Model ?? ""; year = car.Year?.ToString() ?? ""; }
        string? note = null, colour = "the vehicle's own colour";
        var shapeJson = await db.AppSettings.AsNoTracking().Where(x => x.Key == "Veh.Shape." + vid).Select(x => x.Value).FirstOrDefaultAsync(ct);
        if (shapeJson is not null) try { using var sd = JsonDocument.Parse(shapeJson); note = sd.RootElement.TryGetProperty("note", out var n) ? n.GetString() : null; colour = sd.RootElement.TryGetProperty("colorHex", out var c) ? c.GetString() ?? colour : colour; } catch { }
        var name = note ?? $"{make} {model} {year}".Trim();
        if (string.IsNullOrWhiteSpace(make) && string.IsNullOrWhiteSpace(note)) return false;
        try
        {
            var c = http.CreateClient("ai");
            var urls = new List<string>();
            var cleanNote = note is null ? null : System.Text.RegularExpressions.Regex.Replace(note, @"\(.*?\)", " ");
            foreach (var q in new[] { cleanNote, $"{make} {model} {year}", $"{make} {model}" }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
            {
                if (urls.Count >= 10) break;
                var api = "https://commons.wikimedia.org/w/api.php?action=query&format=json&generator=search&gsrnamespace=6&gsrlimit=15&prop=imageinfo&iiprop=url|size|mime&iiurlwidth=1600&gsrsearch="
                    + Uri.EscapeDataString("filetype:bitmap " + q!.Trim());
                using var rq = new HttpRequestMessage(HttpMethod.Get, api);
                rq.Headers.UserAgent.ParseAdd("TarahumLogistics/0.17 (https://tarahumdrive.com; Tarahum Charity Foundation)");
                using var r = await c.SendAsync(rq, ct);
                if (!r.IsSuccessStatusCode) continue;
                var pages = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["query"]?["pages"]?.AsObject();
                if (pages is null) continue;
                foreach (var (_, pg) in pages)
                {
                    var ii = pg?["imageinfo"]?[0];
                    var w = ii?["width"]?.GetValue<int>() ?? 0; var h = ii?["height"]?.GetValue<int>() ?? 0;
                    var mime = ii?["mime"]?.GetValue<string>() ?? "";
                    var u = ii?["thumburl"]?.GetValue<string>() ?? ii?["url"]?.GetValue<string>();
                    if (u is null || w < 800 || h < 400 || w < h || !(mime.Contains("jpeg") || mime.Contains("png"))) continue;   // landscape photos only
                    if (!urls.Contains(u)) urls.Add(u);
                    if (urls.Count >= 10) break;
                }
            }
            if (urls.Count == 0) { log.LogInformation("No catalogue photo found for {N}", name); return false; }
            var dir = files.Under("documents", "models3d", "catalogue", vid.ToString("N"));
            Directory.CreateDirectory(dir);
            var got = new List<(string Full, byte[] Small)>();
            foreach (var (u, k) in urls.Select((u, k) => (u, k)))
            {
                try
                {
                    using var rq = new HttpRequestMessage(HttpMethod.Get, u);
                    rq.Headers.UserAgent.ParseAdd("TarahumLogistics/0.17 (https://tarahumdrive.com; Tarahum Charity Foundation)");
                    using var r = await c.SendAsync(rq, ct);
                    if (!r.IsSuccessStatusCode) continue;
                    var full = Path.Combine(dir, $"c{k}.jpg");
                    await File.WriteAllBytesAsync(full, await r.Content.ReadAsByteArrayAsync(ct), ct);
                    var small = full + ".p.jpg";
                    if (!await Thumbnails.MakeAsync(full, small, null, 640)) continue;
                    got.Add((full, await File.ReadAllBytesAsync(small, ct)));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogDebug(ex, "catalogue photo"); }
            }
            var pick = await ai.PickCatalogueAsync(name, colour, got.Select(g => g.Small).ToList(), ct);
            if (pick is null) { log.LogInformation("No usable catalogue photo for {N}", name); return false; }
            var chosen = got[pick.Value.Index].Full;
            File.Copy(chosen, Path.Combine(dir, "chosen.jpg"), true);
            var bytes = await File.ReadAllBytesAsync(chosen, ct);
            using var up = await SendAsync(b =>
            {
                var form = new MultipartFormDataContent();
                var fc = new ByteArrayContent(bytes); fc.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(fc, "file", "catalogue.jpg");
                var rq = new HttpRequestMessage(HttpMethod.Post, b + "/files") { Content = form };
                rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return rq;
            }, ct);
            var uj = JsonNode.Parse(await up.Content.ReadAsStringAsync(ct));
            var token = uj?["data"]?["file_token"]?.GetValue<string>();
            if (!up.IsSuccessStatusCode || token is null) throw new InvalidOperationException(Fail((int)up.StatusCode, Err(uj, "photo upload failed")));
            var body = new JsonObject
            {
                ["input"] = token, ["model"] = "v3.5-20261108", ["texture"] = true, ["pbr"] = true, ["texture_quality"] = "detailed",
                ["texture_version"] = "v3.5-20260815", ["delight"] = true, ["geometry_quality"] = "detailed", ["face_limit"] = 200000, ["export_orientation"] = "+x",
            }.ToJsonString();
            using var cr = await SendAsync(b =>
            {
                var rq = new HttpRequestMessage(HttpMethod.Post, b + "/generation/image-to-model") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
                rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return rq;
            }, ct);
            var j = JsonNode.Parse(await cr.Content.ReadAsStringAsync(ct));
            var task = j?["data"]?["task_id"]?.GetValue<string>();
            if (!cr.IsSuccessStatusCode || task is null) throw new InvalidOperationException(Fail((int)cr.StatusCode, Err(j, "the 3D model could not be started")));
            await Vehicle3D.SetAsync(db, vid, new Model3DState("making", task, iid, $"Catalogue model of {name}"), ct);
            log.LogInformation("3D catalogue model started for {V} ({N}): {T}", vid, name, task);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            await Vehicle3D.SetAsync(db, vid, new Model3DState("failed", null, iid, ex.Message), ct);
            return true;   // a Tripo3D problem (key, credit): don't spend more on the photo route
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Catalogue 3D model"); return false; }
    }

    static string Fail(int code, string msg) => code switch
    {
        // v0.17.76: Tripo3D's own words are shown too, so the real reason is visible (wrong key, key for another site, no API access...)
        401 or 403 => $"The Tripo3D key was not accepted ({code}: {msg}). Both Tripo3D sites were tried. Check it in Settings > AI services.",
        402 => "The Tripo3D account has no credit left. Add credit at platform.tripo3d.ai.",
        429 => "Tripo3D is busy (too many requests). It will be tried again with Remake.",
        _ => $"Tripo3D: {msg} ({code})",
    };

    async Task PollAsync(AppDbContext db, FileStorage files, string key, Guid vid, Model3DState st, string task, CancellationToken ct)
    {
        using var r = await SendAsync(b => { var rq = new HttpRequestMessage(HttpMethod.Get, b + "/tasks/" + task); rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key); return rq; }, ct);
        var j = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
        var d = j?["data"];
        var status = d?["status"]?.GetValue<string>();
        if (status is "queued" or "running")
        {
            var pr = d?["progress"]?.GetValue<int>() ?? 0;
            if (pr != st.Progress) await Vehicle3D.SetAsync(db, vid, st with { Progress = pr }, ct);
            if (st.Utc is DateTime u && DateTime.UtcNow - u > TimeSpan.FromHours(3)) await Vehicle3D.SetAsync(db, vid, st with { State = "failed", Message = "Tripo3D took too long. Press Remake." }, ct);
            return;
        }
        if (status == "success" && d?["output"]?["model_url"]?.GetValue<string>() is string url)
        {
            var bytes = await http.CreateClient("ai").GetByteArrayAsync(url, ct);
            var path = Vehicle3D.FilePath(files, vid);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path + ".tmp", bytes, ct);
            File.Move(path + ".tmp", path, true);
            await Vehicle3D.SetAsync(db, vid, st with { State = "ready", Progress = 100 }, ct);
            log.LogInformation("3D model ready for {V} ({K} KB)", vid, bytes.Length / 1024);
            return;
        }
        if (!r.IsSuccessStatusCode && (int)r.StatusCode is 401 or 403 or 429 or >= 500) return;   // try again next round
        await Vehicle3D.SetAsync(db, vid, st with { State = "failed", Message = "Tripo3D could not make the model: " + (d?["error_message"]?.GetValue<string>() ?? status ?? "unknown error") }, ct);
    }
}
