// v0.15 (agreed with Faraz Moula, 24 Dec 2026): app notifications also arrive on the phone when the app is closed
// (Apple push). Ready now; it starts sending once the Apple Developer push key is entered in Settings > Push notifications.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class PushService(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<PushService> log) : BackgroundService
{
    public const string KTeam = "Push.TeamId", KKey = "Push.KeyId", KP8 = "Push.KeyP8", KBundle = "Push.BundleId", KSandbox = "Push.Sandbox";
    private string? _jwt; private DateTime _jwtUtc;

    public record PushSettings(string? TeamId, string? KeyId, string? KeyP8, string BundleId, bool Sandbox)
    {
        public bool Ready => !string.IsNullOrWhiteSpace(TeamId) && !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(KeyP8);
    }

    public static async Task<PushSettings> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.AppSettings.AsNoTracking().Where(s => s.Key.StartsWith("Push.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return new PushSettings(rows.GetValueOrDefault(KTeam), rows.GetValueOrDefault(KKey), rows.GetValueOrDefault(KP8),
            rows.GetValueOrDefault(KBundle) is { Length: > 0 } b ? b : "ae.tarahum.fueltrack", rows.GetValueOrDefault(KSandbox) == "true");
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(40), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Push round failed"); }
            await Task.Delay(TimeSpan.FromSeconds(15), stop);
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var s = await LoadAsync(db, ct);
        if (!s.Ready) return;
        var since = DateTime.UtcNow.AddMinutes(-15);
        var notes = await db.Notifications.Where(n => n.PushedUtc == null && n.CreatedUtc > since && n.RecipientId != null).OrderBy(n => n.CreatedUtc).Take(50).ToListAsync(ct);
        if (notes.Count == 0) return;
        var people = notes.Select(n => n.RecipientId!.Value).Distinct().ToList();
        var devices = await db.PushDevices.Where(d => people.Contains(d.EmployeeId) && d.LastError == null).ToListAsync(ct);
        foreach (var n in notes)
        {
            foreach (var d in devices.Where(d => d.EmployeeId == n.RecipientId))
            {
                var (ok, err) = await SendAsync(s, d.Token, n.Title, n.Body, n.Link, ct);
                if (!ok && err is "BadDeviceToken" or "Unregistered" or "DeviceTokenNotForTopic") d.LastError = err;
                if (!ok) ProblemLog.Current?.Report("push-failed", "Server", "Push notifications are failing", $"Apple answered: {err}", "#/settings");
                else ProblemLog.Current?.Resolve("push-failed");
            }
            n.PushedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>One push to one phone. (true, null) or (false, Apple's reason).</summary>
    public async Task<(bool ok, string? reason)> SendAsync(PushSettings s, string token, string title, string body, string? link, CancellationToken ct)
    {
        try
        {
            var host = s.Sandbox ? "https://api.sandbox.push.apple.com" : "https://api.push.apple.com";
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{host}/3/device/{token}") { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher };
            req.Headers.TryAddWithoutValidation("authorization", "bearer " + Jwt(s));
            req.Headers.TryAddWithoutValidation("apns-topic", s.BundleId);
            req.Headers.TryAddWithoutValidation("apns-push-type", "alert");
            var payload = JsonSerializer.Serialize(new { aps = new { alert = new { title, body }, sound = "default" }, link });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var c = http.CreateClient("push");
            var r = await c.SendAsync(req, ct);
            if (r.IsSuccessStatusCode) return (true, null);
            var txt = await r.Content.ReadAsStringAsync(ct);
            try { using var j = JsonDocument.Parse(txt); return (false, j.RootElement.GetProperty("reason").GetString()); } catch { return (false, $"HTTP {(int)r.StatusCode}"); }
        }
        catch (Exception ex) { return (false, ex.GetBaseException().Message); }
    }

    /// <summary>Apple's sign-in for push (ES256, renewed every 40 minutes).</summary>
    private string Jwt(PushSettings s)
    {
        if (_jwt is not null && DateTime.UtcNow - _jwtUtc < TimeSpan.FromMinutes(40)) return _jwt;
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", kid = s.KeyId!.Trim() }));
        var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new { iss = s.TeamId!.Trim(), iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));
        using var ec = ECDsa.Create();
        var pem = s.KeyP8!.Replace("-----BEGIN PRIVATE KEY-----", "").Replace("-----END PRIVATE KEY-----", "").Replace("\r", "").Replace("\n", "").Trim();
        ec.ImportPkcs8PrivateKey(Convert.FromBase64String(pem), out _);
        var sig = ec.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        _jwt = $"{header}.{claims}.{B64(sig)}"; _jwtUtc = DateTime.UtcNow;
        return _jwt;
    }

    public void Reset() => _jwt = null;
}
