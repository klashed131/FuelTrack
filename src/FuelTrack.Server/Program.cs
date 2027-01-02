using System.Text.Json.Serialization;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory // so it works as a Windows Service
});

// Runs as a normal console app, or as a Windows Service when installed with sc.exe
builder.Host.UseWindowsService(o => o.ServiceName = "FuelTrack Server");

var storageRoot = builder.Configuration["Storage:Root"] ?? Path.Combine(AppContext.BaseDirectory, "data");
Directory.CreateDirectory(storageRoot);

// ---------- Database ----------
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default"), sql => sql.EnableRetryOnFailure()));

// ---------- Login (bearer tokens; keys kept on disk so tokens survive restarts) ----------
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(storageRoot, "keys")))
    .SetApplicationName("FuelTrack");
builder.Services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme)
    .AddBearerToken(o =>
    {
        o.BearerTokenExpiration = TimeSpan.FromHours(12);
        o.RefreshTokenExpiration = TimeSpan.FromDays(90); // "Remember me": staff stay signed in (renewed each time they use it)
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Approver, p => p.RequireRole(nameof(UserRole.Manager), nameof(UserRole.Finance), nameof(UserRole.Admin), nameof(UserRole.Developer)))
    .AddPolicy(Policies.FinanceOrAdmin, p => p.RequireRole(nameof(UserRole.Finance), nameof(UserRole.Admin), nameof(UserRole.Procurement), nameof(UserRole.ProcurementManager), nameof(UserRole.Developer)))
    .AddPolicy(Policies.Procurement, p => p.RequireRole(nameof(UserRole.Procurement), nameof(UserRole.ProcurementManager), nameof(UserRole.Admin), nameof(UserRole.Developer)))
    .AddPolicy(Policies.AdminOnly, p => p.RequireRole(nameof(UserRole.Admin), nameof(UserRole.Developer)))
    .AddPolicy(Policies.DeveloperOnly, p => p.RequireRole(nameof(UserRole.Developer)));
builder.Services.AddScoped<IPasswordHasher<Employee>, PasswordHasher<Employee>>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, FuelTrack.Server.Auth.ClearForbiddenHandler>();

// ---------- App services ----------
builder.Services.AddScoped<AccessService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<PriceService>();
builder.Services.AddScoped<TripProcessor>();
builder.Services.AddScoped<ConsumptionService>();
builder.Services.AddScoped<PlacesService>();
builder.Services.AddScoped<ReceiptProcessor>();
builder.Services.AddScoped<FuelUsageService>();
builder.Services.AddScoped<TopUpService>();
builder.Services.AddScoped<AgreementService>();
builder.Services.AddScoped<FuelAccountService>();
builder.Services.AddScoped<FuelStatementService>();   // v0.14.0
builder.Services.AddScoped<DataCleanupService>();   // v0.14.2
builder.Services.AddSingleton<ProblemLog>();   // v0.15
builder.Services.AddScoped<CarCustodyService>();   // v0.15
builder.Services.AddSingleton<PushService>();   // v0.15
builder.Services.AddScoped<RoutePlanner>();   // v0.15
builder.Services.AddHostedService<ThumbnailBackfill>();
builder.Services.AddHostedService<StockCodeBackfill>();   // v0.17.71
builder.Services.AddScoped<SpeedService>();   // v0.15.7
builder.Services.AddHostedService<SpeedLimitFiller>();
builder.Services.AddHostedService<WorkReminders>();   // v0.17.32
builder.Services.AddHostedService<PerformanceRecords>();   // v0.20.0: performance from both apps, every month
builder.Services.AddScoped<ProblemFixer>();   // v0.20.2: Fix automatically on the Problems card
builder.Services.AddSingleton<DevAgent>();   // v0.20.0: developer Tarahum AI (super user)
builder.Services.AddHostedService(sp => sp.GetRequiredService<DevAgent>());
builder.Services.AddHttpClient("falcon");
builder.Services.AddSingleton<FalconSync>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FalconSync>());   // v0.17.49: Falcon GPS tracker
builder.Services.AddHostedService<LoadingEffortFiller>();
builder.Services.AddHostedService<PlaceSurvey>();
builder.Services.AddHostedService<PerfWarmer>();   // v0.17.86: scores kept ready, screens open at once   // v0.17.85: villa / building / floor / walk from the map and phones
builder.Services.AddHostedService<FuelTrack.Server.Controllers.VehicleCareReminder>();
builder.Services.AddHostedService<FuelTrack.Server.Services.Vehicle3DMaker>();   // v0.16.6
builder.Services.AddHostedService<FuelTrack.Server.Services.TripRecalculator>();   // v0.17.1
builder.Services.AddHostedService<FuelTrack.Server.Services.SupervisorTodo>();   // v0.17.3   // v0.16.1   // v0.15.8   // v0.15.1: previews for older photos
builder.Services.AddHostedService(sp => sp.GetRequiredService<PushService>());
builder.Services.AddHttpClient("push");
builder.Services.AddHostedService<HealthMonitor>();   // v0.15
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<DemoDataService>();
builder.Services.AddScoped<CardStatusService>();
// v0.12 fleet collections, vehicle records and the online AI
builder.Services.AddScoped<AiService>();
builder.Services.AddScoped<AssistantReports>();   // v0.17.16
builder.Services.AddSingleton<GeminiLiveStream>();
builder.Services.AddScoped<FleetCollectionService>();
builder.Services.AddScoped<FleetReportService>();
builder.Services.AddScoped<CostValueService>();   // v0.17.29
builder.Services.AddScoped<FleetVehicleService>();
builder.Services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromSeconds(300));   // v0.17.56: long scans are read in the background
builder.Services.AddHostedService<FleetHousekeeping>();
builder.Services.AddHostedService<AiChecksService>();
builder.Services.AddHttpClient("geo", c => c.Timeout = TimeSpan.FromSeconds(12)).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<DonorLocator>();   // v0.13.45: map positions from short links / addresses   // v0.13: Tarahum AI checks of odometer photos, fuel bills, registration cards
builder.Services.AddSingleton<LivePositions>();
builder.Services.AddSingleton<FileStorage>();
builder.Services.AddHttpClient<RouteService>(c => c.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddHttpClient("prices", c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("FuelTrack/1.0 (company fuel tracking)");
});
builder.Services.AddSingleton<FuelPriceUpdater>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FuelPriceUpdater>());
builder.Services.AddSingleton<BackupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupService>());

builder.Services.AddControllers(o => o.Filters.Add<FuelTrack.Server.Services.ArabicResultFilter>())
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "FuelTrack API", Version = "v1", Description = "© Faraz Moula. All rights reserved." });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", In = ParameterLocation.Header,
        Description = "Paste the accessToken from /api/auth/login"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        { new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }, Array.Empty<string>() }
    });
});
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

// v0.17.29: answers are sent compressed (smaller, quicker over the internet)
builder.Services.AddResponseCompression(o => { o.EnableForHttps = true; o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>(); o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>(); });
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
var app = builder.Build();
app.UseResponseCompression();

// ---------- Create / upgrade the database, then seed ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.GetMigrations().Any()) db.Database.Migrate();   // normal path once migrations exist
    else db.Database.EnsureCreated();                                // first run before any migration was added
    await Seed.RunAsync(db, app.Configuration, scope.ServiceProvider.GetRequiredService<IPasswordHasher<Employee>>());
    try { await new WorkService(db).SeedAsync(); } catch (Exception ex) { app.Logger.LogWarning(ex, "Job roles seed"); }   // v0.17.32
    try { await PilotState.LoadAsync(db); } catch (Exception ex) { app.Logger.LogWarning(ex, "Pilot mode state"); }   // v0.17.66

    // One-time: re-check recent fuel bills with the current receipt reader (fixes findings made by older versions)
    const string recheckKey = "Maint.RecheckReceipts.v0.8";
    if (!await db.AppSettings.AnyAsync(x => x.Key == recheckKey))
    {
        var rp = scope.ServiceProvider.GetRequiredService<ReceiptProcessor>();
        var since = DateTime.UtcNow.AddDays(-120);
        foreach (var r in await db.FuelReceipts.Where(r => r.CreatedUtc >= since).ToListAsync())
        {
            try { await rp.ProcessAsync(r); } catch (Exception ex) { app.Logger.LogWarning(ex, "Recheck of receipt {Id} failed", r.Id); }
        }
        db.AppSettings.Add(new AppSetting { Key = recheckKey, Value = DateTime.UtcNow.ToString("o") });
        await db.SaveChangesAsync();
    }

    // v0.21.2 (asked 2 Jan 2027): the test pieces made while testing the BMS handover / warehouse photos on 2 Jan 2027
    // (numbers 00857-00865) are taken off the stock once. Only pieces added that day at a BMS handover or warehouse stock-in
    // by the System Administrator / Faraz account, still in stock and never given to a family. The upgrade backed up the database first.
    const string testKey = "Maint.RemoveTestPieces.20270102";
    if (!await db.AppSettings.AnyAsync(x => x.Key == testKey))
    {
        try
        {
            var dayStart = new DateTime(2027, 1, 1, 20, 0, 0, DateTimeKind.Utc); var dayEnd = dayStart.AddDays(1);
            var rows = await db.FleetItems.Where(i => (i.AddedSource == "Handover" || i.AddedSource == "Warehouse") && i.CreatedUtc >= dayStart && i.CreatedUtc < dayEnd
                && i.StockStatus == "InStock" && i.BmsSubmissionId == null && i.Code != null).ToListAsync();
            var test = rows.Where(i =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(i.Code!, @"(\d{5})$");
                var by = (i.AddedBy ?? "").ToLowerInvariant();
                return m.Success && int.Parse(m.Groups[1].Value) is >= 857 and <= 865 && (by.Contains("system administrator") || by.Contains("faraz"));
            }).ToList();
            var jobIds = test.Select(i => i.JobId).Distinct().ToList();
            db.FleetItems.RemoveRange(test);
            await db.SaveChangesAsync();
            var emptyJobs = await db.FleetJobs.Where(j => jobIds.Contains(j.Id) && j.Status == FleetJobStatus.StockIn && !db.FleetItems.Any(i => i.JobId == j.Id)).ToListAsync();
            db.FleetJobs.RemoveRange(emptyJobs);
            db.AppSettings.Add(new AppSetting { Key = testKey, Value = $"{DateTime.UtcNow:o} removed {test.Count}: {string.Join(", ", test.Select(i => i.Code))}" });
            await db.SaveChangesAsync();
            app.Logger.LogInformation("Test pieces removed: {Codes}", string.Join(", ", test.Select(i => i.Code)));
        }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Removing the 2 Jan test pieces"); }
    }

    // v0.21.3: the same once more for the test pieces made after 0.21.2 (00866-00899, added before 13:30 UAE on 2 Jan 2027)
    const string testKey2 = "Maint.RemoveTestPieces.20270102b";
    if (!await db.AppSettings.AnyAsync(x => x.Key == testKey2))
    {
        try
        {
            var dayStart = new DateTime(2027, 1, 1, 20, 0, 0, DateTimeKind.Utc); var dayEnd = new DateTime(2027, 1, 2, 9, 30, 0, DateTimeKind.Utc);
            var rows = await db.FleetItems.Where(i => (i.AddedSource == "Handover" || i.AddedSource == "Warehouse") && i.CreatedUtc >= dayStart && i.CreatedUtc < dayEnd
                && i.StockStatus == "InStock" && i.BmsSubmissionId == null && i.Code != null).ToListAsync();
            var test = rows.Where(i =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(i.Code!, @"(\d{5})$");
                var by = (i.AddedBy ?? "").ToLowerInvariant();
                return m.Success && int.Parse(m.Groups[1].Value) is >= 866 and <= 899 && (by.Contains("system administrator") || by.Contains("faraz"));
            }).ToList();
            var jobIds = test.Select(i => i.JobId).Distinct().ToList();
            db.FleetItems.RemoveRange(test);
            await db.SaveChangesAsync();
            var emptyJobs = await db.FleetJobs.Where(j => jobIds.Contains(j.Id) && j.Status == FleetJobStatus.StockIn && !db.FleetItems.Any(i => i.JobId == j.Id)).ToListAsync();
            db.FleetJobs.RemoveRange(emptyJobs);
            db.AppSettings.Add(new AppSetting { Key = testKey2, Value = $"{DateTime.UtcNow:o} removed {test.Count}: {string.Join(", ", test.Select(i => i.Code))}" });
            await db.SaveChangesAsync();
            app.Logger.LogInformation("Test pieces removed: {Codes}", string.Join(", ", test.Select(i => i.Code)));
        }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Removing the 2 Jan test pieces (2)"); }
    }

}

// v0.22.0 (2 Jan 2027): January 2027 was saved automatically with December's prices. The official prices set by the UAE Fuel
// Price Committee on 31 Dec 2026 are put in once, and January's trips, bills and fleet days are re-calculated.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    const string key = "Maint.FuelPrices.Jan2027";
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.AppSettings.AnyAsync(x => x.Key == key)) return;
        var jan = new DateOnly(2027, 1, 1);
        var rows = await db.FuelPrices.Where(p => p.Month == jan).ToListAsync();
        var wrong = rows.Count == 0 || rows.Any(p => p.Source == PriceSource.Auto && p.Grade == FuelGrade.Super98 && p.PriceAed == 3.28m);
        if (wrong)
        {
            var svc = scope.ServiceProvider.GetRequiredService<PriceService>();
            var url = "UAE Fuel Price Committee, 31 Dec 2026 (WAM, The National, Khaleej Times)";
            foreach (var (g, v) in new[] { (FuelGrade.Super98, 3.07m), (FuelGrade.Special95, 2.95m), (FuelGrade.EPlus91, 2.88m), (FuelGrade.Diesel, 3.54m) })
                await svc.SetAsync(jan, g, v, PriceSource.Manual, url);
            await db.SaveChangesAsync();
            var n = await FuelPriceUpdater.RecalculateMonthAsync(scope.ServiceProvider, jan, CancellationToken.None);
            app.Logger.LogInformation("January 2027 fuel prices corrected; {N} trips and bills re-calculated", n);
        }
        db.AppSettings.Add(new AppSetting { Key = key, Value = $"{DateTime.UtcNow:o} {(wrong ? "corrected" : "already right")}" });
        await db.SaveChangesAsync();
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Correcting the January 2027 fuel prices"); }
}));

// One-time after upgrading to v0.9.7: recalculate recent trips with the agreed rules (measured consumption, official /
// personal split, impossible-odometer check). Runs in the background so the portal is available straight away.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    // v0.12: fixed figure per car (maker's × UAE factor), no traffic weight, lower distance on odometer/GPS mismatch,
    // personal fuel bills - every recent trip is recalculated once with the agreed rules
    const string key = "Maint.Recalculate.v0.12";
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.AppSettings.AnyAsync(x => x.Key == key)) return;
        var tp = scope.ServiceProvider.GetRequiredService<TripProcessor>();
        var cs = scope.ServiceProvider.GetRequiredService<ConsumptionService>();
        var since = DateTime.UtcNow.AddDays(-150);
        // pass 1 checks every trip's odometer; then each car is measured from its bills; pass 2 uses the measured figures
        for (var pass = 1; pass <= 2; pass++)
        {
            if (pass == 2)
            {
                foreach (var v in await db.Vehicles.ToListAsync()) { v.StartingFigureSource = v.StartingFigureSource == "manual" ? "manual" : null; await cs.RefreshAsync(v); }
                await db.SaveChangesAsync();
            }
            var ids = await db.Trips.Where(t => t.StartUtc >= since && t.EndUtc != null && t.Status != TripStatus.Active && t.Status != TripStatus.Cancelled)
                .OrderBy(t => t.StartUtc).Select(t => t.Id).ToListAsync();
            foreach (var id in ids)
            {
                try
                {
                    var t = await db.Trips.FirstAsync(x => x.Id == id);
                    await tp.ProcessAsync(t);
                    await db.SaveChangesAsync();
                }
                catch (Exception ex) { app.Logger.LogWarning(ex, "Recalculation of trip {Id} failed", id); }
            }
        }
        db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
        await db.SaveChangesAsync();
        app.Logger.LogInformation("v0.9.7 recalculation finished");
    }
    catch (Exception ex) { app.Logger.LogError(ex, "v0.9.7 recalculation failed (will retry at next start)"); }
}));

// Web dashboard (wwwroot) at http://<server>:5080/
// The page is always sent fresh and points to this server version's files (?v=<version>), so after an upgrade
// browsers and Cloudflare never keep using an old app.js / styles.css.
var webVersion = (System.Reflection.Assembly.GetExecutingAssembly()
    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "1")
    .Split('+')[0] + "-" + new[] { "app.js", "i18n.js", "styles.css" }
        .Select(f => Path.Combine(app.Environment.WebRootPath, f)).Where(System.IO.File.Exists)
        .Select(f => System.IO.File.GetLastWriteTimeUtc(f).Ticks).DefaultIfEmpty(0).Max().ToString("x");
NexusGateway.Use(app, () => webVersion);   // v0.17.88: Tarahum Nexus home, /logistics and /bms
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    if (HttpMethods.IsGet(ctx.Request.Method) && (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)))
    {
        var file = Path.Combine(app.Environment.WebRootPath, "index.html");
        var html = System.Text.RegularExpressions.Regex.Replace(await System.IO.File.ReadAllTextAsync(file), @"\?v=[\w.\-]+", "?v=" + webVersion);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        await ctx.Response.WriteAsync(html);
        return;
    }
    await next();
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c =>
    {
        var name = c.File.Name;
        // versioned files can be cached; anything asked for without the current version is re-checked every time
        var versioned = c.Context.Request.Query["v"].ToString() == webVersion;
        if (name.EndsWith(".js") || name.EndsWith(".css") || name.EndsWith(".html"))
            c.Context.Response.Headers.CacheControl = versioned ? "public, max-age=31536000, immutable" : "no-cache";
    }
});

// v0.13.5: every server error is written to logs\errors-yyyy-MM-dd.log and the app / portal get the real reason
// (instead of only "Server error (500)"), so a problem can be found without remote access to the server.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (SheetFormatException fx) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = 400;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new { message = fx.Message }));
    }
    catch (Exception ex) when (!ctx.Response.HasStarted && ex is not OperationCanceledException)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            await File.AppendAllTextAsync(Path.Combine(dir, $"errors-{DateTime.UtcNow.AddHours(4):yyyy-MM-dd}.log"),
                $"{DateTime.UtcNow.AddHours(4):HH:mm:ss} [{id}] {ctx.Request.Method} {ctx.Request.Path}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
        app.Logger.LogError(ex, "Request {Path} failed ({Id})", ctx.Request.Path, id);
        var inner = ex; while (inner.InnerException is not null) inner = inner.InnerException;
        ctx.Response.StatusCode = 500;
        ctx.Response.ContentType = "application/json";
        var msg = $"Server error {id}: {inner.GetType().Name}: {inner.Message}";
        await ctx.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new { message = msg.Length > 300 ? msg[..300] : msg }));
    }
});

// v0.15.2: a portal or app request that takes more than 5 seconds is listed on the Problems page, so slow screens can be found
app.Use(async (ctx, next) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    await next();
    var path = ctx.Request.Path.Value ?? "";
    if (path.StartsWith("/api/") && ctx.Request.Method == "GET" && !ctx.WebSockets.IsWebSocketRequest)
        SpeedStats.Add(System.Text.RegularExpressions.Regex.Replace(path, "[0-9a-fA-F-]{32,36}|(?<=/)\\d+(?=/|$)", "{id}"), sw.ElapsedMilliseconds);   // v0.17.29: speed check
    // v0.20.2: big reports and documents (PDF, Excel, a year of performance) may take up to 20 s; everything else 5 s
    if (sw.ElapsedMilliseconds > (ProblemFixer.HeavyScreen(path) ? 20000 : 5000) && path.StartsWith("/api/") && !path.Contains("/photo/") && !path.Contains("/report") && ctx.Request.Method == "GET")
    {
        var key = System.Text.RegularExpressions.Regex.Replace(path, "[0-9a-fA-F-]{32,36}", "{id}");
        ProblemLog.Current?.Report("slow:" + key, "Speed", $"Slow screen: {key}", $"Took {sw.ElapsedMilliseconds / 1000.0:0.0} s to answer", severity: "Info");
    }
});
app.UseSwagger();
app.UseSwaggerUI(c => c.DocumentTitle = "FuelTrack API");
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });   // v0.17.22: Tarahum AI live voice call
app.UseCors();
app.UseAuthentication();
// v0.17.66: pilot mode - requests of pilot users (and pilot handovers from Tarahum BMS) are noted so they can be removed later
app.Use(async (ctx, next) =>
{
    if (PilotState.On)
    {
        var id = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        PilotState.Active = (Guid.TryParse(id, out var g) && PilotState.Users.Contains(g))
            || ((ctx.Request.Path.Value ?? "").StartsWith("/api/nexus/") && ctx.Request.Headers["X-Pilot"] == "1");
    }
    await next();
});
app.UseAuthorization();
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", serverUtc = DateTime.UtcNow, version = typeof(Program).Assembly.GetName().Version?.ToString(),
        product = "FuelTrack", developer = "Faraz Moula", copyright = $"© {DateTime.UtcNow.Year} Faraz Moula. All rights reserved." }))
   .AllowAnonymous();

// v0.17.64 (asked 30 Dec 2026): the upgrade's system check - database, files and AI set-up. Answers only on this computer
// (not through the internet tunnel, which always adds CF-Connecting-IP).
app.MapGet("/api/health/deep", async (HttpContext http, AppDbContext db, FileStorage files, AiService ai) =>
{
    var ip = http.Connection.RemoteIpAddress;
    if (ip is null || !System.Net.IPAddress.IsLoopback(ip) || http.Request.Headers.ContainsKey("CF-Connecting-IP")) return Results.NotFound();
    var checks = new List<object>(); var ok = true;
    async Task Check(string name, Func<Task<string>> f)
    {
        try { checks.Add(new { name, ok = true, detail = await f() }); }
        catch (Exception ex) { ok = false; checks.Add(new { name, ok = false, detail = ex.GetType().Name + ": " + ex.Message }); }
    }
    await Check("Database", async () => $"{await db.Employees.CountAsync()} employees, {await db.Vehicles.CountAsync()} cars, {await db.FleetJobs.IgnoreQueryFilters().CountAsync()} donor visits, {await db.FleetItems.CountAsync()} items");
    await Check("Database writes", async () => { var k = "Maint.HealthCheck"; var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k); if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = DateTime.UtcNow.ToString("o") }); else row.Value = DateTime.UtcNow.ToString("o"); await db.SaveChangesAsync(); return "ok"; });
    await Check("Photos folder", async () => { var t = files.FullPath(Path.Combine("healthcheck", "write-test.txt")); Directory.CreateDirectory(Path.GetDirectoryName(t)!); await File.WriteAllTextAsync(t, "ok"); File.Delete(t); return "writable"; });
    await Check("Tarahum AI", async () => await ai.VisionReadyAsync() ? "set up" : "no AI key saved (AI features off)");
    return Results.Ok(new { ok, version = typeof(Program).Assembly.GetName().Version?.ToString(), checks });
}).AllowAnonymous();

app.Run();
