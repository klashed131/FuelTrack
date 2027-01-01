// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): the developer Tarahum AI for the super user. It works like a developer on both
// apps: reads and searches the code, logs and data (read-only), finds the cause, makes exact code edits, test-builds a copy and
// fixes its own errors, then explains what it found and changed. Nothing reaches the live apps until the super user presses
// Apply: Tarahum BMS keeps a backup and puts the old files back by itself if BMS does not come back healthy; Tarahum Logistics
// is installed with its normal upgrade (backup, build, health check, automatic roll-back).
// (c) 2027 Faraz Moula. All rights reserved.
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class DevAgent(IServiceScopeFactory scopes, ILogger<DevAgent> log, IWebHostEnvironment env) : BackgroundService
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    public record Step(string Say, string Tool, string Args, string Result, DateTime Utc);
    public record Change(string App, string Path, string? Old, string? New, string? Content);
    static readonly Regex Eid = new(@"\b784[-\s]?\d{4}[-\s]?\d{7}[-\s]?\d\b", RegexOptions.Compiled);
    static readonly Regex SecretCol = new("(pass|hash|token|secret|key|salt|signature|otp|session|stamp)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly string[] DenyDirs = { "bin", "obj", ".git", ".vs", "node_modules", "downloads", "TestResults" };
    const int MaxSteps = 40;

    // ------------------------------------------------------------------ where things are
    public static string SourceRoot(IWebHostEnvironment env)
    {
        if (Directory.Exists(@"C:\FuelTrack\source") && File.Exists(@"C:\FuelTrack\source\FuelTrack.sln")) return @"C:\FuelTrack\source";
        var d = new DirectoryInfo(env.ContentRootPath);
        for (var i = 0; i < 6 && d is not null; i++, d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "FuelTrack.sln"))) return d.FullName;
        return @"C:\FuelTrack\source";
    }
    static string DevRoot => OperatingSystem.IsWindows() ? @"C:\FuelTrack\dev" : Path.Combine(Path.GetTempPath(), "fueltrack-dev");
    public static string Version => typeof(DevAgent).Assembly.GetName().Version?.ToString(3) ?? "0";

    static string Mask(string s) => Eid.Replace(s, m => "784-****-*******-" + m.Value[^1]);
    static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + $"\n… ({s.Length - n} more characters)";

    (string Full, string Rel) Safe(string root, string? rel, bool write = false)
    {
        rel = (rel ?? "").Replace('\\', '/').TrimStart('/');
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Outside the Tarahum Logistics source folder");
        var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => DenyDirs.Contains(p, StringComparer.OrdinalIgnoreCase))) throw new InvalidOperationException("Build output and history folders are not open");
        var name = Path.GetFileName(full);
        if (name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pfx") || name.EndsWith(".key") || name.EndsWith(".pem") || name.Contains("secret", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Settings and key files are never open to Tarahum AI");
        if (write && (parts.Contains("Migrations", StringComparer.OrdinalIgnoreCase) || !Regex.IsMatch(name, @"\.(cs|js|html|css|json|md|ps1|bat|sh|csproj|txt|svg)$", RegexOptions.IgnoreCase)))
            throw new InvalidOperationException("Tarahum AI may change only code files (never the database history)");
        return (full, rel);
    }

    // ------------------------------------------------------------------ the tools
    async Task<string> ToolAsync(AppDbContext db, DevTask t, string tool, JsonElement a, List<Change> changes, CancellationToken ct)
    {
        string S(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var app = S("app").ToLowerInvariant().Contains("bms") ? "bms" : "logistics";
        var root = SourceRoot(env);
        switch (tool)
        {
            case "list":
                if (app == "bms") return await BmsAsync(db, HttpMethod.Get, "/api/nexus/dev/list?path=" + Uri.EscapeDataString(S("path")), null, ct);
                {
                    var (full, _) = Safe(root, S("path"));
                    if (!Directory.Exists(full)) return "Not a folder.";
                    var sb = new StringBuilder();
                    foreach (var d in Directory.GetDirectories(full).OrderBy(x => x)) if (!DenyDirs.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase) && !Path.GetFileName(d).StartsWith('.')) sb.AppendLine(Path.GetFileName(d) + "/");
                    foreach (var f in Directory.GetFiles(full).OrderBy(x => x)) sb.AppendLine($"{Path.GetFileName(f)}  ({new FileInfo(f).Length} bytes)");
                    return sb.ToString();
                }
            case "read":
                if (app == "bms") return await BmsAsync(db, HttpMethod.Get, $"/api/nexus/dev/read?path={Uri.EscapeDataString(S("path"))}&from={Uri.EscapeDataString(S("from"))}&count=400", null, ct);
                {
                    var (full, rel) = Safe(root, S("path"));
                    if (!File.Exists(full)) return "No such file: " + rel;
                    var lines = await File.ReadAllLinesAsync(full, ct);
                    var from = int.TryParse(S("from"), out var fr) ? Math.Max(1, fr) : 1; var to = Math.Min(lines.Length, from + 399);
                    var sb = new StringBuilder($"{rel}  (lines {from}-{to} of {lines.Length})\n");
                    for (var i = from; i <= to; i++) sb.Append(i.ToString().PadLeft(5)).Append("  ").AppendLine(Mask(lines[i - 1].Length > 600 ? lines[i - 1][..600] + " …" : lines[i - 1]));
                    return sb.ToString();
                }
            case "search":
                if (app == "bms") return await BmsAsync(db, HttpMethod.Get, $"/api/nexus/dev/search?pattern={Uri.EscapeDataString(S("pattern"))}&path={Uri.EscapeDataString(S("path"))}", null, ct);
                {
                    Regex rx; try { rx = new Regex(S("pattern"), RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)); } catch (Exception ex) { return "Bad search pattern: " + ex.Message; }
                    var (full, _) = Safe(root, S("path"));
                    var hits = new List<string>();
                    foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                    {
                        if (hits.Count >= 80) break;
                        var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                        if (rel.Split('/').Any(p => DenyDirs.Contains(p, StringComparer.OrdinalIgnoreCase)) || Path.GetFileName(f).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!Regex.IsMatch(f, @"\.(cs|js|html|css|json|md|ps1|bat|sh|csproj|py|txt)$", RegexOptions.IgnoreCase) || new FileInfo(f).Length > 3_000_000) continue;
                        var n = 0;
                        foreach (var l in await File.ReadAllLinesAsync(f, ct)) { n++; if (rx.IsMatch(l)) { hits.Add($"{rel}:{n}: {Mask(l.Trim().Length > 240 ? l.Trim()[..240] : l.Trim())}"); if (hits.Count >= 80) break; } }
                    }
                    return hits.Count == 0 ? "No match." : string.Join('\n', hits);
                }
            case "sql":
                if (app == "bms") return await BmsAsync(db, HttpMethod.Post, "/api/nexus/dev/sql", new { query = S("query") }, ct);
                return await SqlAsync(db, S("query"), ct);
            case "logs":
                if (app == "bms") return await BmsAsync(db, HttpMethod.Get, "/api/nexus/dev/logs", null, ct);
                {
                    var sb = new StringBuilder();
                    var open = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).OrderByDescending(p => p.LastUtc).Take(25).ToListAsync(ct);
                    sb.AppendLine("Open problems (Tarahum Logistics):");
                    foreach (var p in open) sb.AppendLine($"- [{p.Severity}] {p.Area}: {p.Title} – {p.Detail} (x{p.Count}, last {p.LastUtc:yyyy-MM-dd HH:mm} UTC)");
                    var logs = OperatingSystem.IsWindows() ? @"C:\FuelTrack\logs" : Path.Combine(root, "logs");
                    if (Directory.Exists(logs))
                        foreach (var f in new DirectoryInfo(logs).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(2))
                            sb.AppendLine($"== {f.Name}\n" + string.Join('\n', (await File.ReadAllLinesAsync(f.FullName, ct)).TakeLast(60).Select(Mask)));
                    return sb.ToString();
                }
            case "health":
                return $"Tarahum Logistics v{Version}, running. Tarahum BMS: " + await BmsAsync(db, HttpMethod.Get, "/api/nexus/health", null, ct);
            case "edit":
            case "write":
                {
                    var path = S("path").Replace('\\', '/').TrimStart('/');
                    if (app == "logistics") Safe(root, path, true);
                    var c = tool == "write" ? new Change(app, path, null, null, S("content")) : new Change(app, path, S("old"), S("new"), null);
                    if (tool == "edit" && string.IsNullOrEmpty(c.Old)) return "An edit needs the exact old text copied from the file (without the line numbers).";
                    if (app == "logistics")
                    {
                        // check it applies now, so a wrong edit is found at once
                        var cur = Current(root, changes, path);
                        try { Apply1(cur, c); } catch (Exception ex) { return "The edit was NOT staged: " + ex.Message; }
                    }
                    else
                    {
                        var r = await BmsAsync(db, HttpMethod.Post, "/api/nexus/dev/check", new { edits = changes.Where(x => x.App == "bms").Append(c).Select(Bms) }, ct);
                        if (r.Contains("\"ok\": false") || r.Contains("\"ok\":false")) return "The edit was NOT staged: " + Cut(r, 3000);
                    }
                    changes.Add(c); t.Tested = false;
                    return $"Staged ({changes.Count} change(s) so far). Call test when all edits are made.";
                }
            case "test":
                return await TestAsync(db, t, changes, ct);
        }
        return "Unknown tool.";
    }

    static object Bms(Change c) => c.Content is not null && c.Old is null ? new { path = c.Path, content = c.Content } : new { path = c.Path, old = c.Old, @new = c.New ?? "" };

    static string? Current(string root, List<Change> changes, string path)
    {
        var full = Path.Combine(root, path);
        string? text = File.Exists(full) ? File.ReadAllText(full) : null;
        foreach (var c in changes.Where(x => x.App == "logistics" && x.Path == path)) text = Apply1(text, c);
        return text;
    }
    static string Apply1(string? text, Change c)
    {
        if (c.Content is not null && c.Old is null) return c.Content;
        if (text is null) throw new InvalidOperationException($"{c.Path} does not exist – write the whole new file instead");
        var n = CountOf(text, c.Old!);
        if (n != 1)
        {
            // Windows line ends: try the same text with \r\n
            var o2 = c.Old!.Replace("\r\n", "\n").Replace("\n", "\r\n");
            if (CountOf(text, o2) == 1) return text.Replace(o2, (c.New ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"));
            throw new InvalidOperationException($"the old text was found {n} times in {c.Path} (it must be exactly once – copy more lines)");
        }
        var i = text.IndexOf(c.Old!, StringComparison.Ordinal);
        return text[..i] + (c.New ?? "") + text[(i + c.Old!.Length)..];
    }
    static int CountOf(string s, string f) { if (f.Length == 0) return 0; int n = 0, i = 0; while ((i = s.IndexOf(f, i, StringComparison.Ordinal)) >= 0) { n++; i += f.Length; } return n; }

    async Task<string> SqlAsync(AppDbContext db, string q, CancellationToken ct)
    {
        q = q.Trim().TrimEnd(';');
        if (!Regex.IsMatch(q, @"^\s*(select|with)\b", RegexOptions.IgnoreCase) || q.Contains(';') ||
            Regex.IsMatch(q, @"\b(insert|update|delete|merge|exec|execute|drop|alter|create|truncate|grant|revoke|into|openrowset|openquery|xp_|sp_)\b", RegexOptions.IgnoreCase))
            return "Only one read-only SELECT is allowed.";
        if (Regex.IsMatch(q, @"\bAppSettings\b", RegexOptions.IgnoreCase)) return "The settings table holds keys and is not open to queries. Ask for the setting you need by name.";
        var conn = db.Database.GetDbConnection();
        var close = conn.State != System.Data.ConnectionState.Open;
        if (close) await conn.OpenAsync(ct);
        try
        {
            await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.ReadUncommitted, ct);
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx; cmd.CommandTimeout = 20; cmd.CommandText = q;
            var sb = new StringBuilder();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                var hide = Enumerable.Range(0, r.FieldCount).Select(i => SecretCol.IsMatch(r.GetName(i))).ToArray();
                sb.AppendLine(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(r.GetName)));
                var n = 0;
                while (n < 200 && await r.ReadAsync(ct))
                {
                    n++;
                    sb.AppendLine(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => hide[i] ? "***" : r.IsDBNull(i) ? "" : Mask(Convert.ToString(r.GetValue(i)) ?? "") is var v && v.Length > 200 ? v[..200] : Mask(Convert.ToString(r.GetValue(i)) ?? ""))));
                }
                sb.AppendLine($"({n} row(s){(n == 200 ? ", first 200 shown" : "")})");
            }
            await tx.RollbackAsync(ct);
            return sb.ToString();
        }
        catch (Exception ex) { return "SQL error: " + ex.GetBaseException().Message; }
        finally { if (close) await conn.CloseAsync(); }
    }

    static async Task<string> BmsAsync(AppDbContext db, HttpMethod m, string path, object? body, CancellationToken ct)
    {
        var (code, text) = await NexusGateway.BmsCallAsync(db, m, path, body, ct);
        if (code == 0) return "Tarahum BMS could not be reached: " + text;
        try
        {
            using var d = JsonDocument.Parse(text);
            if (d.RootElement.TryGetProperty("text", out var t)) return t.GetString() ?? "";
            if (d.RootElement.TryGetProperty("error", out var e)) return "BMS: " + e.GetString();
        }
        catch { }
        return Cut(text, 20000);
    }

    // ------------------------------------------------------------------ test build
    async Task<string> TestAsync(AppDbContext db, DevTask t, List<Change> changes, CancellationToken ct)
    {
        if (changes.Count == 0) return "Nothing is staged to test.";
        var report = new StringBuilder(); var diff = new StringBuilder(); var ok = true;
        var bms = changes.Where(c => c.App == "bms").ToList();
        if (bms.Count > 0)
        {
            var (code, text) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/dev/check", new { edits = bms.Select(Bms) }, ct);
            try
            {
                using var d = JsonDocument.Parse(text);
                var bok = d.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean();
                ok &= bok;
                report.AppendLine(bok ? "Tarahum BMS: the changed files compile." : "Tarahum BMS problems:\n" + string.Join('\n', d.RootElement.TryGetProperty("problems", out var p) ? p.EnumerateArray().Select(x => x.GetString()) : new[] { text }));
                if (d.RootElement.TryGetProperty("diff", out var df)) diff.AppendLine(df.GetString());
            }
            catch { ok = false; report.AppendLine($"Tarahum BMS could not check the change ({code}): {Cut(text, 800)}"); }
        }
        var lg = changes.Where(c => c.App == "logistics").ToList();
        if (lg.Count > 0)
        {
            var root = SourceRoot(env);
            var stage = Path.Combine(DevRoot, t.Id.ToString("N"), "FuelTrack");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            CopyTree(root, stage);
            foreach (var path in lg.Select(c => c.Path).Distinct())
            {
                var before = File.Exists(Path.Combine(root, path)) ? await File.ReadAllTextAsync(Path.Combine(root, path), ct) : "";
                var after = Current(root, lg, path) ?? "";
                var f = Path.Combine(stage, path); Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                await File.WriteAllTextAsync(f, after, new UTF8Encoding(false), ct);
                diff.AppendLine(SimpleDiff(path, before, after));
            }
            var (exit, output) = await RunAsync("dotnet", $"build \"{Path.Combine(stage, "src", "FuelTrack.Server", "FuelTrack.Server.csproj")}\" -c Release -nologo -v q -clp:NoSummary", stage, TimeSpan.FromMinutes(10), ct);
            var errors = output.Split('\n').Where(l => l.Contains(" error ")).Select(l => l.Replace(stage, "").Trim()).Distinct().Take(30).ToList();
            ok &= exit == 0 && errors.Count == 0;
            report.AppendLine(exit == 0 && errors.Count == 0 ? "Tarahum Logistics: the test build of a copy succeeded (no errors)." : "Tarahum Logistics build errors:\n" + (errors.Count > 0 ? string.Join('\n', errors) : Cut(output, 3000)));
        }
        t.Tested = ok; t.TestLog = report.ToString(); t.Diff = Cut(Mask(diff.ToString()), 120_000);
        return (ok ? "TEST PASSED.\n" : "TEST FAILED – fix these and test again.\n") + report;
    }

    static string SimpleDiff(string path, string a, string b)
    {
        var x = a.Replace("\r\n", "\n").Split('\n'); var y = b.Replace("\r\n", "\n").Split('\n');
        int s = 0; while (s < x.Length && s < y.Length && x[s] == y[s]) s++;
        int e = 0; while (e < x.Length - s && e < y.Length - s && x[^(e + 1)] == y[^(e + 1)]) e++;
        var sb = new StringBuilder($"--- a/{path}\n+++ b/{path}\n@@ line {s + 1} @@\n");
        for (var i = Math.Max(0, s - 2); i < s; i++) sb.AppendLine(" " + x[i]);
        for (var i = s; i < x.Length - e; i++) sb.AppendLine("-" + x[i]);
        for (var i = s; i < y.Length - e; i++) sb.AppendLine("+" + y[i]);
        for (var i = y.Length - e; i < Math.Min(y.Length, y.Length - e + 2); i++) sb.AppendLine(" " + y[i]);
        return sb.ToString();
    }

    static void CopyTree(string from, string to)
    {
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, d);
            if (rel.Split(Path.DirectorySeparatorChar, '/').Any(p => DenyDirs.Contains(p, StringComparer.OrdinalIgnoreCase) || p == "mobile")) continue;
            Directory.CreateDirectory(Path.Combine(to, rel));
        }
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, f);
            if (rel.Split(Path.DirectorySeparatorChar, '/').Any(p => DenyDirs.Contains(p, StringComparer.OrdinalIgnoreCase) || p == "mobile")) continue;
            var dest = Path.Combine(to, rel); Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, true);
        }
    }

    static async Task<(int Exit, string Output)> RunAsync(string exe, string args, string cwd, TimeSpan max, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"; psi.Environment["DOTNET_NOLOGO"] = "1";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(ct); var e = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(max);
        try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, "The test build took too long."); }
        return (p.ExitCode, await o + "\n" + await e);
    }

    // ------------------------------------------------------------------ the thinking loop
    const string Rules = """
You are the senior software developer of Tarahum Charity Foundation's own software, working directly for the super user
(Faraz Moula, the owner). You are inside the live system and can use tools. Two apps:
- Tarahum Logistics: ASP.NET Core 8 (C#), EF Core on SQL Server, Windows service on port 5080. Source (app "logistics"):
  src/FuelTrack.Server (Controllers/, Services/, Data/AppDbContext.cs, Program.cs, wwwroot/ = the web app: app.js, perf.js,
  fleet.js, ops.js, nexus.html, i18n.js ...), src/FuelTrack.Core/Domain/Entities.cs, tools/ (upgrade scripts). New tables get
  their database update automatically at install. Tarahum Nexus (one sign-in, Settings for all apps) is part of it.
- Tarahum BMS (app "bms"): Python 3 standard-library web server (server.py + bms_*.py), SQLite database, pages in web/
  (index.html, mobile.html, assets/*.js, *.css). Reached through Nexus at /bms.
How to work (like a top engineer):
1. Understand the request. Investigate with search/read FIRST - find the exact code, read enough around it. Check logs,
   health and data (read-only sql) when it is a fault. Never guess file names or code: look.
2. Find the real cause. Plan the smallest correct change that keeps every existing feature working (never remove features).
3. Make exact edits: "old" must be copied exactly from a read result WITHOUT the line-number column, long enough to be unique.
   Keep the existing style, bilingual text (English + Arabic in i18n.js / the page), and the owner's rules: Tarahum logo top
   right; never show the AI company or key to staff (only the super user); never weaken sign-in, privacy or security; no
   beneficiary personal data leaves BMS.
4. Call test. If it fails, read the errors, fix with more edits, test again until it passes.
5. finish: explain in plain words - what was wrong (or the answer), what you changed (files), how it was tested, and that it
   goes live only when he presses Apply (BMS restarts for a few seconds; a Logistics change installs with a full backup and
   automatic roll-back). If the request is only a question, answer it from what you found and finish without edits.
If something is impossible or risky, say so honestly and propose the safe way. One tool per step. Be thorough but quick.
Tools: list(app,path) | read(app,path,from) | search(app,pattern regex,path) | sql(app,query SELECT only) | logs(app) |
health() | edit(app,path,old,new) | write(app,path,content = whole new file) | test() | finish(say = the full answer).
""";
    const string Schema = """{"type":"object","properties":{"say":{"type":"string"},"tool":{"type":"string","enum":["list","read","search","sql","logs","health","edit","write","test","finish"]},"app":{"type":"string"},"path":{"type":"string"},"pattern":{"type":"string"},"query":{"type":"string"},"from":{"type":"string"},"old":{"type":"string"},"new":{"type":"string"},"content":{"type":"string"}},"required":["say","tool","app","path","pattern","query","from","old","new","content"],"additionalProperties":false}""";

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> Running = new();

    public Task StartAsync(Guid id) { _ = Task.Run(() => RunAsync(id)); return Task.CompletedTask; }

    async Task RunAsync(Guid id)
    {
        if (!Running.TryAdd(id, true)) return;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ai = scope.ServiceProvider.GetRequiredService<AiService>();
            var t = await db.DevTasks.FirstAsync(x => x.Id == id);
            var steps = JsonSerializer.Deserialize<List<Step>>(t.StepsJson, J) ?? new();
            var changes = JsonSerializer.Deserialize<List<Change>>(t.ChangesJson, J) ?? new();
            for (var n = steps.Count; n < MaxSteps; n++)
            {
                var prompt = new StringBuilder(Rules);
                prompt.AppendLine($"\nTarahum Logistics v{Version}. Today {DateTime.UtcNow.AddHours(4):yyyy-MM-dd HH:mm} (UAE).");
                prompt.AppendLine("\nTHE SUPER USER ASKS:\n" + t.Task);
                prompt.AppendLine($"\nSteps so far ({steps.Count} of at most {MaxSteps}; staged changes: {changes.Count}; tested: {(t.Tested ? "yes, passed" : "no")}):");
                for (var i = 0; i < steps.Count; i++)
                {
                    var keep = i >= steps.Count - 4 ? 14000 : i >= steps.Count - 10 ? 2500 : 500;
                    prompt.AppendLine($"[{i + 1}] {steps[i].Tool}({steps[i].Args}) – {steps[i].Say}\n{Cut(steps[i].Result, keep)}");
                }
                if (n >= MaxSteps - 3) prompt.AppendLine("\nYou are nearly out of steps: test if needed, then finish now with what you have.");
                prompt.AppendLine("\nWhat is your next step? Answer with the JSON (fill unused fields with \"\").");
                var res = await ai.AskJsonAsync(prompt.ToString(), Schema);
                if (res is not JsonElement step)
                {
                    t.Status = "Failed"; t.Answer = "Tarahum AI is not answering right now (check the AI key in Nexus → Settings → Tarahum AI). Nothing was changed.";
                    break;
                }
                string Sv(string k) => step.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var tool = Sv("tool");
                if (tool == "finish")
                {
                    if (changes.Count > 0 && !t.Tested) { steps.Add(new Step("Testing before finishing", "test", "", await TestAsync(db, t, changes, CancellationToken.None), DateTime.UtcNow)); }
                    t.Answer = Sv("say"); t.Status = "Done";
                    break;
                }
                var args = string.Join(", ", new[] { "app", "path", "pattern", "query", "from" }.Select(k => (k, Sv(k))).Where(x => x.Item2.Length > 0).Select(x => $"{x.k}={(x.Item2.Length > 120 ? x.Item2[..120] + "…" : x.Item2)}"));
                string result;
                try { result = await ToolAsync(db, t, tool, step, changes, CancellationToken.None); }
                catch (Exception ex) { result = "Error: " + ex.Message; }
                steps.Add(new Step(Sv("say"), tool, args, Cut(result, 30000), DateTime.UtcNow));
                t.StepsJson = JsonSerializer.Serialize(steps, J); t.ChangesJson = JsonSerializer.Serialize(changes, J); t.UpdatedUtc = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
            if (t.Status == "Working") { t.Status = "Done"; t.Answer ??= "I ran out of steps before finishing. Here is where I got to – ask me to continue."; }
            t.StepsJson = JsonSerializer.Serialize(steps, J); t.ChangesJson = JsonSerializer.Serialize(changes, J); t.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Developer Tarahum AI");
            try
            {
                using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var t = await db.DevTasks.FirstAsync(x => x.Id == id); t.Status = "Failed"; t.Answer = "Stopped: " + ex.Message; await db.SaveChangesAsync();
            }
            catch { }
        }
        finally { Running.TryRemove(id, out _); }
    }

    // ------------------------------------------------------------------ apply (only after the super user's OK)
    public async Task<string> ApplyAsync(AppDbContext db, DevTask t, CancellationToken ct)
    {
        var changes = JsonSerializer.Deserialize<List<Change>>(t.ChangesJson, J) ?? new();
        if (changes.Count == 0) return "There is nothing to apply.";
        if (!t.Tested) { var r = await TestAsync(db, t, changes, ct); if (!t.Tested) { await db.SaveChangesAsync(ct); return "The test did not pass, so nothing was applied:\n" + r; } }
        var said = new List<string>();
        var bms = changes.Where(c => c.App == "bms").ToList();
        if (bms.Count > 0)
        {
            var (code, text) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/dev/apply", new { edits = bms.Select(Bms), note = "Tarahum AI: " + (t.Task.Length > 200 ? t.Task[..200] : t.Task) }, ct);
            using var d = JsonDocument.Parse(code == 200 ? text : "{}");
            if (!(d.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean())) return "Tarahum BMS did not take the change: " + NexusGateway.BmsMessage(text) + " (nothing was changed in Logistics either).";
            var stamp = d.RootElement.GetProperty("stamp").GetString();
            t.AppliedRef = "bms:" + stamp;
            said.Add(d.RootElement.TryGetProperty("restart", out var rs) && rs.GetBoolean() ? "Tarahum BMS: installed; BMS restarts for a few seconds and puts the old files back by itself if it does not come back healthy." : "Tarahum BMS: installed (no restart needed).");
        }
        var lg = changes.Where(c => c.App == "logistics").ToList();
        if (lg.Count > 0)
        {
            var dir = Path.Combine(DevRoot, t.Id.ToString("N"));
            var stage = Path.Combine(dir, "FuelTrack");
            if (!Directory.Exists(stage)) return "The tested copy is missing – test again first.";
            var root = SourceRoot(env);
            var header = await File.ReadAllTextAsync(Path.Combine(root, "tools", "upgrade-header.bat"), ct);
            var ps = (await File.ReadAllTextAsync(Path.Combine(root, "tools", "upgrade.ps1"), ct)).Replace("__VERSION__", Version);
            foreach (var bo in Directory.GetDirectories(stage, "*", SearchOption.AllDirectories).Where(d => Path.GetFileName(d) is "bin" or "obj").ToList()) { try { Directory.Delete(bo, true); } catch { } }   // the test build output is not sent
            var zip = Path.Combine(dir, "payload.zip"); if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(stage, zip, CompressionLevel.Optimal, true);
            var bat = Path.Combine(dir, "apply.bat");
            await File.WriteAllTextAsync(bat, header.Replace("\r\n", "\n").Replace("\n", "\r\n") + ps.Replace("\r\n", "\n").Replace("\n", "\r\n") + "##FT_PAYLOAD\r\n" + Convert.ToBase64String(await File.ReadAllBytesAsync(zip, ct)) + "\r\n", new UTF8Encoding(false), ct);
            var result = Path.Combine(dir, "result.txt"); if (File.Exists(result)) File.Delete(result);
            var run = Path.Combine(dir, "run.cmd");
            await File.WriteAllTextAsync(run, $"@echo off\r\nset FT_UNATTENDED=1\r\nset FT_RESULT={result}\r\ncall \"{bat}\"\r\n", ct);
            if (!OperatingSystem.IsWindows()) return "The Logistics change can only be installed on the Windows server.";
            var (e1, o1) = await RunAsync("schtasks", $"/create /tn \"Tarahum AI change\" /tr \"{run}\" /sc once /st 23:59 /ru SYSTEM /rl HIGHEST /f", dir, TimeSpan.FromSeconds(30), ct);
            var (e2, o2) = await RunAsync("schtasks", "/run /tn \"Tarahum AI change\"", dir, TimeSpan.FromSeconds(30), ct);
            if (e1 != 0 || e2 != 0) return "Windows did not start the install: " + Cut(o1 + o2, 600);
            t.AppliedRef = (t.AppliedRef is null ? "" : t.AppliedRef + ";") + "logistics:" + t.Id.ToString("N");
            said.Add("Tarahum Logistics: installing now with a full backup – the server restarts in about 2-5 minutes and goes back to the previous version by itself if the check fails.");
        }
        t.Status = "Applying"; t.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return string.Join("\n", said);
    }

    /// <summary>After Apply: BMS watchdog result, and after the Logistics restart the install result.</summary>
    public async Task CheckAppliedAsync(AppDbContext db, DevTask t, CancellationToken ct)
    {
        if (t.Status != "Applying" || t.AppliedRef is null) return;
        var done = true; var bad = false;
        foreach (var part in t.AppliedRef.Split(';'))
        {
            if (part.StartsWith("bms:"))
            {
                var (code, text) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/dev/changes", null, ct);
                if (code != 200) { done = false; continue; }
                using var d = JsonDocument.Parse(text);
                var c = d.RootElement.GetProperty("changes").EnumerateArray().FirstOrDefault(x => x.GetProperty("stamp").GetString() == part[4..]);
                var st = c.ValueKind == JsonValueKind.Object ? c.GetProperty("status").GetString() : null;
                if (st is "watching" or "applying" or null) done = false; else if (st == "rolled_back") bad = true;
            }
            else if (part.StartsWith("logistics:"))
            {
                var res = Path.Combine(DevRoot, part[10..], "result.txt");
                if (!File.Exists(res)) { done = false; continue; }
                if (!(await File.ReadAllTextAsync(res, ct)).StartsWith("ok")) bad = true;
            }
        }
        if (!done) return;
        t.Status = bad ? "RolledBack" : "Applied"; t.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(40), stop); } catch { return; }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                // a job that was thinking when the server restarted is finished honestly
                foreach (var t in await db.DevTasks.Where(x => x.Status == "Working" && x.UpdatedUtc < DateTime.UtcNow.AddMinutes(-15)).ToListAsync(stop))
                    if (!Running.ContainsKey(t.Id)) { t.Status = "Failed"; t.Answer ??= "The server restarted while I was working. Ask again to continue."; }
                foreach (var t in await db.DevTasks.Where(x => x.Status == "Applying").ToListAsync(stop)) await CheckAppliedAsync(db, t, stop);
                await db.SaveChangesAsync(stop);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { log.LogDebug(ex, "Developer Tarahum AI check"); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch { return; }
        }
    }
}
