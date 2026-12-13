// FuelTrack staff agreement: versions, signing and the signed official form.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record SignRequest(string? Language, int TickedCount, string? Declaration, string SignaturePng, string? Device);

public class AgreementService(AppDbContext db, FileStorage files, AuditService audit, IWebHostEnvironment env,
    IServiceScopeFactory scopes, ILogger<AgreementService> log)
{
    public const string FormTitleEn = "Own Car, Fuel Card and Location Agreement";
    public const string FormTitleAr = "اتفاقية استخدام السيارة الخاصة وبطاقة الوقود والموقع";

    /// <summary>Everyone signs except the built-in system (developer) account.</summary>
    public static bool AppliesTo(Employee e) => e.Role != UserRole.Developer;

    public async Task<AgreementVersion> CurrentAsync(CancellationToken ct = default)
    {
        var v = await db.AgreementVersions.Where(x => x.IsCurrent).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync(ct);
        if (v is not null) return v;
        // First run: version 1 from the text built into the server
        var st = Res("v1.statements.txt").Split("===");
        v = new AgreementVersion
        {
            VersionNo = 1, Title = FormTitleEn, BodyEn = Res("v1.en.md"), BodyAr = Res("v1.ar.md"),
            StatementsEn = st[0].Trim(), StatementsAr = st.Length > 1 ? st[1].Trim() : st[0].Trim(),
            PublishedUtc = DateTime.UtcNow, IsCurrent = true
        };
        db.AgreementVersions.Add(v);
        await db.SaveChangesAsync(ct);
        return v;
    }

    private static string Res(string name)
    {
        var asm = typeof(AgreementService).Assembly;
        var res = asm.GetManifestResourceNames().First(n => n.EndsWith("Agreement." + name, StringComparison.OrdinalIgnoreCase));
        using var s = asm.GetManifestResourceStream(res)!;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>True when this user still has to sign the current agreement.</summary>
    public async Task<bool> MustSignAsync(Guid employeeId, CancellationToken ct = default)
    {
        var e = await db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == employeeId, ct);
        if (e is null || !AppliesTo(e)) return false;
        var v = await CurrentAsync(ct);
        return await SignatureForAsync(employeeId, v.VersionNo, ct) is null;
    }

    public Task<AgreementSignature?> SignatureForAsync(Guid employeeId, int versionNo, CancellationToken ct = default) =>
        db.AgreementSignatures.AsNoTracking().Where(s => s.EmployeeId == employeeId && s.VersionNo == versionNo)
            .OrderByDescending(s => s.SignedUtc).FirstOrDefaultAsync(ct);

    public static List<string> Statements(AgreementVersion v, string lang, string? cardLast4)
    {
        var raw = lang == "ar" ? v.StatementsAr : v.StatementsEn;
        var card = string.IsNullOrWhiteSpace(cardLast4) ? (lang == "ar" ? "(لا توجد بطاقة بعد)" : "(not issued yet)") : "•••• " + cardLast4;
        return raw.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
            .Select(l => l.Replace("{version}", $"{v.VersionNo}.0").Replace("{card}", card)).ToList();
    }

    public async Task<AgreementSignature> SignAsync(Employee emp, SignRequest req, string? ip, CancellationToken ct = default)
    {
        var v = await CurrentAsync(ct);
        var lang = req.Language == "ar" ? "ar" : "en";
        var card = await db.FuelCards.AsNoTracking().Where(c => c.AssignedEmployeeId == emp.Id && c.IsActive).Select(c => c.CardLast4).FirstOrDefaultAsync(ct);
        var statements = Statements(v, lang, card);
        if (req.TickedCount < statements.Count) throw new InvalidOperationException("Please tick every statement before signing.");
        byte[] png;
        try { png = Convert.FromBase64String(req.SignaturePng.Contains(',') ? req.SignaturePng[(req.SignaturePng.IndexOf(',') + 1)..] : req.SignaturePng); }
        catch { throw new InvalidOperationException("The signature could not be read. Please sign again."); }
        if (png.Length < 200) throw new InvalidOperationException("Please sign in the box.");

        var manager = emp.ManagerId is Guid m ? await db.Employees.AsNoTracking().Where(x => x.Id == m).Select(x => x.FullName).FirstOrDefaultAsync(ct) : null;
        var car = await db.Vehicles.AsNoTracking().Where(x => x.EmployeeId == emp.Id && x.IsActive).OrderByDescending(x => x.UpdatedUtc).FirstOrDefaultAsync(ct);
        var count = await db.AgreementSignatures.CountAsync(ct);
        var now = DateTime.UtcNow;
        var sig = new AgreementSignature
        {
            EmployeeId = emp.Id, AgreementVersionId = v.Id, VersionNo = v.VersionNo, Language = lang, SignedUtc = now,
            ReferenceNo = $"TCF-AGR-{now.AddHours(4):yyyy}-{count + 1:00000}", Device = Trim(req.Device, 200), IpAddress = Trim(ip, 60),
        };
        var snapshot = new
        {
            reference = sig.ReferenceNo, version = v.VersionNo, title = lang == "ar" ? FormTitleAr : FormTitleEn, language = lang,
            employee = new { emp.FullName, emp.EmployeeNo, emp.JobTitle, emp.Department, manager },
            car = car is null ? null : new { car.PlateNumber, car.Make, car.Model, car.Year },
            card = card is null ? null : "•••• " + card,
            statements, declaration = string.IsNullOrWhiteSpace(req.Declaration) ? (lang == "ar" ? "لا يوجد" : "None") : req.Declaration!.Trim(),
            signedLocal = now.AddHours(4).ToString("yyyy-MM-dd HH:mm") + " (UAE)", device = sig.Device, ip = sig.IpAddress
        };
        sig.SnapshotJson = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
        var dir = files.Under("documents", "agreements", emp.Id.ToString("N"));
        Directory.CreateDirectory(dir);
        var sigFile = Path.Combine(dir, $"{sig.Id:N}-signature.png");
        await File.WriteAllBytesAsync(sigFile, png, ct);
        sig.SignaturePath = sigFile;
        var body = lang == "ar" ? v.BodyAr : v.BodyEn;
        sig.Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sig.SnapshotJson + "\n" + body).Concat(png).ToArray()));
        sig.FormPath = Path.Combine(dir, $"{sig.Id:N}-form.html");
        await File.WriteAllTextAsync(sig.FormPath, RenderForm(sig, v, null), Encoding.UTF8, ct);

        db.AgreementSignatures.Add(sig);
        var e = await db.Employees.FirstAsync(x => x.Id == emp.Id, ct);
        e.LocationConsentUtc = now; e.LocationConsentVersion = $"agreement v{v.VersionNo}";
        audit.Log(emp.Id, "AgreementSigned", nameof(AgreementSignature), sig.Id, $"v{v.VersionNo} {lang} {sig.ReferenceNo} sha256 {sig.Sha256[..16]}");
        audit.Notify(null, UserRole.Admin, "Agreement signed", $"{emp.FullName} ({emp.EmployeeNo}) signed the staff agreement v{v.VersionNo}. Reference {sig.ReferenceNo}.", "/employees");
        await db.SaveChangesAsync(ct);
        MakePdfLater(sig.Id);
        return sig;
    }

    private static string? Trim(string? s, int n) => s is null ? null : s.Length > n ? s[..n] : s;

    /// <summary>HR confirms they received and checked the signed form; the form is re-issued with the HR line filled in.</summary>
    public async Task AcknowledgeAsync(AgreementSignature sig, Guid hrId, CancellationToken ct = default)
    {
        sig.HrAckById = hrId; sig.HrAckUtc = DateTime.UtcNow;
        var v = await db.AgreementVersions.AsNoTracking().FirstAsync(x => x.Id == sig.AgreementVersionId, ct);
        var hr = await db.Employees.AsNoTracking().Where(x => x.Id == hrId).Select(x => x.FullName).FirstOrDefaultAsync(ct);
        await File.WriteAllTextAsync(sig.FormPath, RenderForm(sig, v, hr), Encoding.UTF8, ct);
        sig.PdfPath = null;
        audit.Log(hrId, "AgreementAcknowledged", nameof(AgreementSignature), sig.Id, sig.ReferenceNo);
        await db.SaveChangesAsync(ct);
        MakePdfLater(sig.Id);
    }

    public string RenderForm(AgreementSignature sig, AgreementVersion v, string? hrName) => AgreementForm.Render(sig, v, hrName, env.WebRootPath);

    public static string MarkdownToHtml(string md) => AgreementForm.MarkdownToHtml(md);

    // ---------- PDF (Microsoft Edge or Chrome in headless mode, if installed) ----------
    private void MakePdfLater(Guid sigId) => _ = Task.Run(async () =>
    {
        try
        {
            using var scope = scopes.CreateScope();
            var sdb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sig = await sdb.AgreementSignatures.FirstOrDefaultAsync(x => x.Id == sigId);
            if (sig is null || !File.Exists(sig.FormPath)) return;
            var pdf = Path.ChangeExtension(sig.FormPath, ".pdf");
            if (await HtmlToPdfAsync(sig.FormPath, pdf)) { sig.PdfPath = pdf; await sdb.SaveChangesAsync(); }
        }
        catch (Exception ex) { log.LogWarning(ex, "Agreement PDF not created; the HTML form is used instead"); }
    });

    private static readonly string[] Browsers =
    {
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    };

    public static async Task<bool> HtmlToPdfAsync(string html, string pdf)
    {
        var exe = Browsers.FirstOrDefault(File.Exists);
        if (exe is null) return false;
        var profile = Path.Combine(Path.GetTempPath(), "fueltrack-pdf-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (File.Exists(pdf)) File.Delete(pdf);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            };
            foreach (var a in new[] { "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                         "--no-pdf-header-footer", "--print-to-pdf-no-header", $"--user-data-dir={profile}", $"--print-to-pdf={pdf}",
                         new Uri(html).AbsoluteUri })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } return false; }
            return File.Exists(pdf) && new FileInfo(pdf).Length > 1000;
        }
        finally { try { Directory.Delete(profile, true); } catch { } }
    }
}
