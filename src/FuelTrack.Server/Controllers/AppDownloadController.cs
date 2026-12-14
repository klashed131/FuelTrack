// Public download page for the Tarahum FuelTrack mobile apps: https://tarahumdrive.com/app
// (c) 2026 Faraz Moula. All rights reserved.
using System.Net;
using System.Text.Json;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
public class AppDownloadController(FileStorage files, IWebHostEnvironment env) : ControllerBase
{
    private string Dir => files.Under("downloads");
    private string Apk => Path.Combine(Dir, "FuelTrack.apk");
    private string Ipa => Path.Combine(Dir, "FuelTrack.ipa");
    private string MetaPath => Path.Combine(Dir, "apps.json");

    public record AppMeta(string? AndroidVersion = null, DateTime? AndroidUtc = null, long? AndroidBytes = null, string? IphoneLink = null, string? IphoneNote = null,
        string? IosVersion = null, string? IosBuild = null, string? IosBundleId = null, string? IosMinOs = null, DateTime? IosUtc = null, long? IosBytes = null,
        Dictionary<string, string>? IosPrivacy = null);

    private AppMeta Meta()
    {
        try { if (System.IO.File.Exists(MetaPath)) return JsonSerializer.Deserialize<AppMeta>(System.IO.File.ReadAllText(MetaPath)) ?? new(); }
        catch { }
        return new();
    }

    /// <summary>https://tarahumdrive.com when reached through the tunnel; http://… on the server PC itself.</summary>
    private string Origin()
    {
        var host = Request.Host.Host;
        var local = host == "localhost" || System.Net.IPAddress.TryParse(host, out _) || !host.Contains('.');
        return (local ? Request.Scheme : "https") + "://" + Request.Host.Value;
    }

    private string SourceUrl => Origin() + "/app/ios-source.json";

    private void Save(AppMeta m)
    {
        Directory.CreateDirectory(Dir);
        System.IO.File.WriteAllText(MetaPath, JsonSerializer.Serialize(m));
    }

    /// <summary>The download page (no sign-in needed; signing in happens inside the app).</summary>
    [AllowAnonymous, HttpGet("/app")]
    public ContentResult Page()
    {
        var m = Meta();
        var hasApk = System.IO.File.Exists(Apk);
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var size = hasApk ? $"{new FileInfo(Apk).Length / 1048576.0:0} MB" : "";
        var updated = hasApk ? System.IO.File.GetLastWriteTimeUtc(Apk).AddHours(4).ToString("d MMM yyyy") : "";
        var logo = System.IO.File.Exists(Path.Combine(env.WebRootPath, "img", "logo-white.png")) ? "/img/logo-white.png" : "";
        var hasIpa = System.IO.File.Exists(Ipa);
        var src = SourceUrl;
        var iosMb = ((m.IosBytes ?? 0) / 1048576.0).ToString("0");
        var iosDay = (m.IosUtc ?? DateTime.UtcNow).AddHours(4).ToString("d MMM yyyy");
        var iphone = !string.IsNullOrWhiteSpace(m.IphoneLink)
            ? $"<a class=\"btn\" href=\"{E(m.IphoneLink)}\">Download for iPhone</a><p class=\"small\">{E(m.IphoneNote ?? "Opens Apple TestFlight. Install TestFlight first if asked, then tap Install.")}</p>"
            : hasIpa
            ? $$$"""
              <p class="muted">{{{E(m.IphoneNote ?? "The iPhone app is installed once at the office with AltStore (free). Bring your iPhone to the FuelTrack administrator for the first setup.")}}}</p>
              <div class="small">Current version: <b>{{{E(m.IosVersion)}}} ({{{E(m.IosBuild)}}})</b> · {{{iosMb}}} MB · updated {{{iosDay}}}</div>
              <ol><li><b>Updates:</b> open AltStore → <b>My Apps</b> → tap <b>Update</b> next to FuelTrack.</li>
               <li><b>Keep it working:</b> the app must be renewed every 7 days. AltStore does this by itself on the office Wi-Fi, or open AltStore and tap <b>Refresh All</b>. FuelTrack warns you 3 days before.</li>
               <li><b>Updates list address</b> (added in AltStore → Sources during setup):<br><code id="src">{{{E(src)}}}</code> <button class="copy" onclick="navigator.clipboard.writeText('{{{E(src)}}}');this.textContent='Copied'">Copy</button></li></ol>
              <a class="small" href="/app/iphone.ipa">Download the iPhone file (FuelTrack.ipa, for the setup PC)</a>
              """
            : $"<p class=\"muted\">{E(m.IphoneNote ?? "The iPhone app will be available here shortly. Until then, please use the web portal on your iPhone.")}</p>";
        var html = $$"""
<!DOCTYPE html><html lang="en" translate="no" class="notranslate"><head><meta charset="utf-8"><meta name="google" content="notranslate"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Tarahum FuelTrack – Download the app</title>
<style>
 body{margin:0;font-family:-apple-system,Segoe UI,Roboto,Arial,sans-serif;background:#f3f5fa;color:#0f172a}
 header{background:linear-gradient(135deg,#0b1f4d,#1d3b8b);color:#fff;padding:18px 20px 64px}
 .top{display:flex;align-items:center;justify-content:space-between;max-width:760px;margin:0 auto}
 .top img{height:46px}
 h1{max-width:760px;margin:26px auto 0;font-size:28px} .sub{max-width:760px;margin:6px auto 0;opacity:.8}
 main{max-width:760px;margin:-40px auto 40px;padding:0 16px;display:grid;gap:14px}
 .card{background:#fff;border-radius:18px;padding:20px;box-shadow:0 6px 24px rgba(15,23,42,.08)}
 h2{margin:0 0 6px;font-size:19px} .muted{color:#475569} .small{font-size:13px;color:#64748b}
 .btn{display:inline-block;background:#1d4ed8;color:#fff;text-decoration:none;padding:13px 20px;border-radius:12px;font-weight:700;margin:8px 0}
 .btn.green{background:#059669} ol{padding-left:20px;color:#334155;line-height:1.6}
 code{background:#eef2ff;border-radius:6px;padding:2px 6px;font-size:13px;word-break:break-all}
 .copy{border:0;background:#1d4ed8;color:#fff;border-radius:8px;padding:3px 10px;font-size:12px;margin-left:4px;cursor:pointer}
</style></head><body>
<header><div class="top"><b>Tarahum FuelTrack</b>{{(logo == "" ? "" : $"<img src=\"{logo}\" alt=\"Tarahum Charity Foundation\">")}}</div>
<h1>Download the app</h1><div class="sub">Fuel &amp; trip control for Tarahum Charity Foundation staff. Sign in with the username and password you were given.</div></header>
<main>
 <div class="card"><h2>Android</h2>
  {{(hasApk ? $"<a class=\"btn green\" href=\"/app/android\">Download for Android</a><div class=\"small\">{E(m.AndroidVersion)} {size} · updated {updated}</div>" : "<p class=\"muted\">The Android app will be available here shortly.</p>")}}
  <ol><li>Open this page on the Android phone and tap <b>Download for Android</b>.</li>
   <li>Open the downloaded file. If asked, allow your browser to <b>install unknown apps</b>.</li>
   <li>Tap <b>Install</b>, open FuelTrack and sign in.</li></ol></div>
 <div class="card"><h2>iPhone</h2>{{iphone}}</div>
 <div class="card"><h2>Web portal</h2><p class="muted">Managers, procurement, finance, HR and audit can also use the portal in any browser.</p>
  <a class="btn" href="/">Open tarahumdrive.com</a></div>
 <p class="small" style="text-align:center">© 2026 Faraz Moula. Tarahum FuelTrack, developed for Tarahum Charity Foundation. For authorised users only.</p>
</main></body></html>
""";
        return Content(html, "text/html; charset=utf-8");
    }

    [AllowAnonymous, HttpGet("/app/android")]
    public IActionResult Android()
    {
        if (!System.IO.File.Exists(Apk)) return NotFound("The Android app has not been uploaded yet.");
        return PhysicalFile(Apk, "application/vnd.android.package-archive", "Tarahum-FuelTrack.apk", enableRangeProcessing: true);
    }

    [Authorize(Policy = "AdminOnly"), HttpGet("/api/admin/app-files")]
    public IActionResult Info()
    {
        var m = Meta();
        var has = System.IO.File.Exists(Apk);
        return Ok(new { android = has, androidVersion = m.AndroidVersion, androidMb = has ? Math.Round(new FileInfo(Apk).Length / 1048576.0, 1) : 0,
            androidUtc = has ? System.IO.File.GetLastWriteTimeUtc(Apk) : (DateTime?)null, m.IphoneLink, m.IphoneNote, folder = Dir,
            ios = System.IO.File.Exists(Ipa), iosVersion = m.IosVersion, iosBuild = m.IosBuild, iosMb = Math.Round((m.IosBytes ?? 0) / 1048576.0, 1), iosUtc = m.IosUtc,
            source = SourceUrl });
    }

    /// <summary>Upload a new Android app file (from the release on GitHub). Large files: upload from the server PC.</summary>
    [Authorize(Policy = "AdminOnly"), HttpPost("/api/admin/app-files/android")]
    [DisableRequestSizeLimit, RequestFormLimits(MultipartBodyLengthLimit = 400_000_000)]
    public async Task<IActionResult> UploadAndroid(IFormFile file, [FromForm] string? version, CancellationToken ct)
    {
        if (file is null || file.Length < 1_000_000) return BadRequest(new { message = "Choose the FuelTrack.apk file." });
        Directory.CreateDirectory(Dir);
        var tmp = Apk + ".uploading";
        await using (var s = System.IO.File.Create(tmp)) await file.CopyToAsync(s, ct);
        // an .apk is a zip file: it starts with "PK"
        var head = new byte[2];
        await using (var r = System.IO.File.OpenRead(tmp)) _ = await r.ReadAsync(head, ct);
        if (head[0] != (byte)'P' || head[1] != (byte)'K') { System.IO.File.Delete(tmp); return BadRequest(new { message = "This is not an Android app file (.apk)." }); }
        System.IO.File.Move(tmp, Apk, overwrite: true);
        var m = Meta();
        Save(m with { AndroidVersion = string.IsNullOrWhiteSpace(version) ? m.AndroidVersion : version.Trim(), AndroidUtc = DateTime.UtcNow, AndroidBytes = file.Length });
        return Ok(new { ok = true });
    }

    [AllowAnonymous, HttpGet("/app/iphone.ipa")]
    public IActionResult IphoneFile()
    {
        if (!System.IO.File.Exists(Ipa)) return NotFound("The iPhone app has not been uploaded yet.");
        return PhysicalFile(Ipa, "application/octet-stream", "FuelTrack.ipa", enableRangeProcessing: true);
    }

    /// <summary>AltStore "source": the update list AltStore checks to offer new FuelTrack versions.</summary>
    [AllowAnonymous, HttpGet("/app/ios-source.json")]
    public IActionResult AltStoreSource()
    {
        var m = Meta();
        var o = Origin();
        var versions = new List<object>();
        if (System.IO.File.Exists(Ipa) && m.IosVersion is not null)
            versions.Add(new
            {
                version = m.IosVersion,
                buildVersion = m.IosBuild ?? "1",
                date = (m.IosUtc ?? System.IO.File.GetLastWriteTimeUtc(Ipa)).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                localizedDescription = $"FuelTrack {m.IosVersion} (build {m.IosBuild})",
                downloadURL = o + "/app/iphone.ipa?v=" + Uri.EscapeDataString(m.IosBuild ?? ""),
                size = new FileInfo(Ipa).Length,
                minOSVersion = m.IosMinOs,
            });
        Response.Headers.CacheControl = "no-cache";
        return new JsonResult(new
        {
            name = "Tarahum FuelTrack",
            identifier = "ae.tarahum.fueltrack.source",
            subtitle = "Fuel & trip control for Tarahum Charity Foundation staff",
            website = o + "/app",
            iconURL = o + "/img/apple-touch-icon.png",
            tintColor = "1d4ed8",
            apps = new[]
            {
                new
                {
                    name = "Tarahum FuelTrack",
                    bundleIdentifier = m.IosBundleId ?? "ae.tarahum.fueltrack",
                    developerName = "Faraz Moula · Tarahum Charity Foundation",
                    subtitle = "Trips, odometer, fuel bills and allowance",
                    localizedDescription = "Tarahum FuelTrack records work trips with the odometer scanner and GPS, fuel bills and top-ups, reimbursements and the vehicle allowance. For authorised Tarahum Charity Foundation staff only.",
                    iconURL = o + "/img/apple-touch-icon.png",
                    tintColor = "1d4ed8",
                    appPermissions = new { entitlements = Array.Empty<string>(), privacy = m.IosPrivacy ?? new Dictionary<string, string>() },
                    versions,
                },
            },
            news = Array.Empty<object>(),
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
    }

    /// <summary>Latest app versions, checked by the app to show "New version available".</summary>
    [AllowAnonymous, HttpGet("/api/app/latest")]
    public IActionResult Latest()
    {
        var m = Meta();
        var o = Origin();
        return Ok(new
        {
            android = System.IO.File.Exists(Apk) ? new { version = m.AndroidVersion, url = o + "/app/android" } : null,
            iphone = System.IO.File.Exists(Ipa) ? new { version = m.IosVersion, build = m.IosBuild, source = SourceUrl, testflight = m.IphoneLink } : null,
        });
    }

    /// <summary>Upload a new iPhone app file (FuelTrack.ipa from the GitHub release). Version details are read from the file.</summary>
    [Authorize(Policy = "AdminOnly"), HttpPost("/api/admin/app-files/ios")]
    [DisableRequestSizeLimit, RequestFormLimits(MultipartBodyLengthLimit = 400_000_000)]
    public async Task<IActionResult> UploadIos(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length < 100_000) return BadRequest(new { message = "Choose the FuelTrack.ipa file." });
        Directory.CreateDirectory(Dir);
        var tmp = Ipa + ".uploading";
        await using (var s = System.IO.File.Create(tmp)) await file.CopyToAsync(s, ct);
        var info = IpaInfo.Read(tmp);
        if (info is null) { System.IO.File.Delete(tmp); return BadRequest(new { message = "This is not an iPhone app file (.ipa)." }); }
        System.IO.File.Move(tmp, Ipa, overwrite: true);
        var m = Meta();
        Save(m with { IosVersion = info.Version, IosBuild = info.Build, IosBundleId = info.BundleId, IosMinOs = info.MinOs, IosUtc = DateTime.UtcNow,
            IosBytes = file.Length, IosPrivacy = info.Privacy });
        return Ok(new { ok = true, version = info.Version, build = info.Build });
    }

    public record IphoneReq(string? Link, string? Note);

    [Authorize(Policy = "AdminOnly"), HttpPost("/api/admin/app-files/iphone")]
    public IActionResult SetIphone(IphoneReq r)
    {
        var m = Meta();
        Save(m with { IphoneLink = string.IsNullOrWhiteSpace(r.Link) ? null : r.Link.Trim(), IphoneNote = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim() });
        return Ok(new { ok = true });
    }
}
