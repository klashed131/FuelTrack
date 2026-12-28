// Tarahum Logistics - one way to view, print (PDF) and export (Excel) every report.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FuelTrack.Server.Services;

/// <summary>v0.13.27: prints HTML to PDF with Microsoft Edge or Google Chrome. Every print gets its own fresh browser profile, the
/// browser is stopped if it hangs, and a second try runs without the sandbox (needed when the server runs as a Windows service).</summary>
public static class PdfPrinter
{
    private static readonly string[] Browsers =
    {
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        "/usr/bin/chromium", "/usr/bin/google-chrome", "/usr/bin/microsoft-edge",
    };
    private static readonly SemaphoreSlim One = new(2);
    public static string? LastError { get; private set; }
    private static (string Exe, string[] Mode)? lastOk;

    public static string? Browser() => Browsers.FirstOrDefault(File.Exists);

    public static async Task<bool> PrintAsync(string htmlPath, string pdfPath, ILogger? log = null, CancellationToken ct = default)
    {
        var all = Browsers.Where(File.Exists).ToList();
        if (all.Count == 0) { LastError = "Microsoft Edge or Google Chrome is not installed on the server."; return false; }
        await One.WaitAsync(ct);
        try
        {
            // v0.17.25: the browser and mode that worked last time are tried first (no slow failed tries each time)
            if (lastOk is { } ok && File.Exists(ok.Exe) && await TryAsync(ok.Exe, ok.Mode, htmlPath, pdfPath, log, ct)) { LastError = null; return true; }
            foreach (var exe in all)
                foreach (var attempt in new[] { new[] { "--headless=new" }, new[] { "--headless=new", "--no-sandbox" }, new[] { "--headless", "--no-sandbox", "--disable-dev-shm-usage" } })
                    if (await TryAsync(exe, attempt, htmlPath, pdfPath, log, ct)) { LastError = null; lastOk = (exe, attempt); return true; }
            return false;
        }
        finally { One.Release(); }
    }

    private static async Task<bool> TryAsync(string exe, string[] mode, string htmlPath, string pdfPath, ILogger? log, CancellationToken ct)
    {
        var profile = Path.Combine(Path.GetTempPath(), "tarahum-pdf-" + Guid.NewGuid().ToString("N"));
        Process? p = null;
        try
        {
            if (File.Exists(pdfPath)) File.Delete(pdfPath);
            Directory.CreateDirectory(profile);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in mode) psi.ArgumentList.Add(a);
            foreach (var a in new[] { "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync",
                         "--no-pdf-header-footer", "--print-to-pdf-no-header", "--run-all-compositor-stages-before-draw", "--virtual-time-budget=3000", "--disable-background-networking", "--disable-component-update", "--disable-default-apps", "--mute-audio", "--hide-scrollbars",
                         $"--user-data-dir={profile}", $"--print-to-pdf={pdfPath}", new Uri(htmlPath).AbsoluteUri })
                psi.ArgumentList.Add(a);
            p = Process.Start(psi);
            if (p is null) { LastError = "The browser did not start."; return false; }
            // read what the browser writes, otherwise it can stop when its output buffer is full
            var err = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(75));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } LastError = "The browser took too long to print."; return false; }
            for (var i = 0; i < 20 && !(File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 1000); i++) await Task.Delay(150, ct);
            if (File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 1000) return true;
            var e = await err;
            LastError = $"{Path.GetFileNameWithoutExtension(exe)} could not print (exit {p.ExitCode}, user {Environment.UserName}): " + (e.Length > 300 ? e[^300..] : e).Trim();
            log?.LogWarning("PDF printing ({Mode}) failed: {Err}", string.Join(' ', mode), LastError);
            return false;
        }
        catch (Exception ex) { LastError = ex.Message; log?.LogWarning(ex, "PDF printing failed"); return false; }
        finally
        {
            try { if (p is { HasExited: false }) p.Kill(true); } catch { }
            p?.Dispose();
            try { Directory.Delete(profile, true); } catch { }
        }
    }

    /// <summary>HTML text → PDF bytes (null when no browser could print it).</summary>
    public static async Task<byte[]?> HtmlToPdfAsync(string html, ILogger? log = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "tarahum-doc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var h = Path.Combine(dir, "doc.html"); var pdf = Path.Combine(dir, "doc.pdf");
            await File.WriteAllTextAsync(h, html, Encoding.UTF8, ct);
            return await PrintAsync(h, pdf, log, ct) ? await File.ReadAllBytesAsync(pdf, ct) : null;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

// ---------------------------------------------------------------------- the document model
/// <summary>A report as data: title, tiles, then sections of text and tables. The same model becomes the page, the PDF and the Excel file.</summary>
public record DocModel(string Title, string? Subtitle, string? Lang, List<DocTile>? Tiles, List<DocSection> Sections, string? Note = null, string? FileName = null);
public record DocTile(string Label, string Value, string? Sub = null, bool Hi = false);
public record DocCol(string H, string? Fmt = null);                 // Fmt: text | int | dec1 | aed | pct
public record DocRow(List<JsonElement?> Cells, string? Style = null); // Style: group | subtotal | total | muted
public record DocSection(string Heading, string? Text = null, List<DocCol>? Columns = null, List<DocRow>? Rows = null, string? Check = null, bool PageBreak = false,
    List<DocBar>? Bars = null, List<string>? Points = null, string? Note = null);
/// <summary>v0.15.7: a bar like the portal's (value bar, a grey mark for the fleet average, a coloured verdict).
/// Tone: good | ok | bad | info. Pct and AvgPct are 0-100 along the bar.</summary>
public record DocBar(string Label, string Value, double Pct, double? AvgPct = null, string? Tone = null, string? Verdict = null, string? Note = null, string? Avg = null);

public static class DocRender
{
    public static JsonElement? V(object? x) => x is null ? null : JsonSerializer.SerializeToElement(x);
    public static DocRow Row(params object?[] cells) => new(cells.Select(V).ToList());
    public static DocRow RowS(string style, params object?[] cells) => new(cells.Select(V).ToList(), style);

    private static string Text(JsonElement? c) => c is not JsonElement e ? "" : e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "", JsonValueKind.Number => e.GetRawText(), JsonValueKind.True => "✓", JsonValueKind.False => "", _ => "",
    };
    private static double? Num(JsonElement? c)
    {
        if (c is not JsonElement e) return null;
        if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
        if (e.ValueKind == JsonValueKind.String && double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }
    private static string Fmt(JsonElement? c, string? f)
    {
        var n = Num(c);
        if (n is null || f is null or "text") return Text(c);
        return f switch
        {
            "int" => n.Value.ToString("#,##0", CultureInfo.InvariantCulture),
            "dec1" => n.Value.ToString("#,##0.0", CultureInfo.InvariantCulture),
            "aed" => n.Value.ToString(Math.Abs(n.Value) >= 1000 || n.Value == Math.Round(n.Value) ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture),
            "pct" => n.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%",
            _ => Text(c),
        };
    }
    private static bool IsNum(string? f) => f is "int" or "dec1" or "aed" or "pct";

    public static string Html(DocModel m, string webRoot)
    {
        var ar = m.Lang == "ar";
        string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        var sb = new StringBuilder();
        if (m.Tiles is { Count: > 0 })
        {
            sb.Append($"<div class=\"tiles\" style=\"grid-template-columns:repeat({Math.Min(5, m.Tiles.Count)},1fr)\">");
            foreach (var t in m.Tiles) sb.Append($"<div class=\"tile{(t.Hi ? " hi" : "")}\"><div class=\"tl\">{E(t.Label)}</div><div class=\"tv\">{E(t.Value)}</div>{(t.Sub is null ? "" : $"<div class=\"ts\">{E(t.Sub)}</div>")}</div>");
            sb.Append("</div>");
        }
        foreach (var s in m.Sections)
        {
            sb.Append($"<div class=\"sec{(s.PageBreak ? " pb" : "")}\">{(s.Heading.Length > 0 ? $"<h2 class=\"sec\">{E(s.Heading)}</h2>" : "")}");
            if (!string.IsNullOrWhiteSpace(s.Text)) sb.Append($"<p class=\"sum\">{E(s.Text)}</p>");
            if (s.Points is { Count: > 0 }) sb.Append("<ul class=\"pts\">" + string.Concat(s.Points.Select(x => $"<li>{E(x)}</li>")) + "</ul>");
            if (s.Bars is { Count: > 0 })
            {
                static string Col(string? t) => t switch { "good" => "#16a34a", "ok" => "#d97706", "bad" => "#dc2626", _ => "#4f46e5" };
                sb.Append("<table class=\"bars\"><tbody>");
                foreach (var b in s.Bars)
                {
                    var pct = Math.Clamp(b.Pct, 0, 100).ToString("0.#", CultureInfo.InvariantCulture);
                    var avg = b.AvgPct is double ap ? $"<em style=\"{(ar ? "right" : "left")}:{Math.Clamp(ap, 0, 100).ToString("0.#", CultureInfo.InvariantCulture)}%\"></em>" : "";
                    sb.Append($"<tr><td class=\"bl\">{E(b.Label)}{(b.Note is null ? "" : $"<small>{E(b.Note)}</small>")}</td>" +
                        $"<td class=\"bt\"><span class=\"tr\"><i style=\"width:{pct}%;background:{Col(b.Tone)}\"></i>{avg}</span></td>" +
                        $"<td class=\"bv\"><b>{E(b.Value)}</b>{(b.Avg is null ? "" : $"<small>{E(b.Avg)}</small>")}</td>" +
                        $"<td class=\"bc\">{(b.Verdict is null ? "" : $"<span class=\"vd {b.Tone}\">{E(b.Verdict)}</span>")}</td></tr>");
                }
                sb.Append("</tbody></table>");
            }
            if (!string.IsNullOrWhiteSpace(s.Check)) sb.Append($"<div class=\"check\">{E(s.Check)}</div>");
            if (s.Columns is { Count: > 0 })
            {
                var cols = s.Columns;
                sb.Append("<table class=\"items\"><thead><tr>");
                foreach (var c in cols) sb.Append($"<th class=\"{(IsNum(c.Fmt) ? "n" : "")}\">{E(c.H)}</th>");
                sb.Append("</tr></thead><tbody>");
                foreach (var r in s.Rows ?? new())
                {
                    if (r.Style == "group") { sb.Append($"<tr class=\"grp\"><td colspan=\"{cols.Count}\">{E(Text(r.Cells.FirstOrDefault()))}</td></tr>"); continue; }
                    sb.Append($"<tr class=\"{E(r.Style)}\">");   // v0.17.14: escaped (audit)
                    for (var i = 0; i < cols.Count; i++)
                    {
                        var cell = i < r.Cells.Count ? r.Cells[i] : null;
                        var txt = Fmt(cell, cols[i].Fmt);
                        if (Text(cell).StartsWith("http")) txt = $"<a href=\"{E(Text(cell))}\">{E(ar ? "الخريطة" : "map")}</a>";
                        else txt = E(txt);
                        sb.Append($"<td class=\"{(IsNum(cols[i].Fmt) ? "n" : "")}\">{txt}</td>");
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>");
                if ((s.Rows ?? new()).Count == 0) sb.Append($"<div class=\"sm\" style=\"padding:6px\">{E(ar ? "لا شيء في هذه الفترة." : "Nothing in this period.")}</div>");
            }
            if (!string.IsNullOrWhiteSpace(s.Note)) sb.Append($"<div class=\"snote\">{E(s.Note)}</div>");
            sb.Append("</div>");
        }
        if (!string.IsNullOrWhiteSpace(m.Note)) sb.Append($"<div class=\"fine\">{E(m.Note)}</div>");
        // v0.15.4: a wide table (many columns) makes the page on screen as wide as the table, so nothing sticks out of it
        if (m.Sections.Any(x => (x.Columns?.Count ?? 0) > 8))
            sb.Append("<script>document.body.classList.add('wide')</script><style>@media screen { body.wide { max-width: none !important; width: max-content; min-width: 780px; } }</style>");
        sb.Append("<style>.pts{margin:4px 0 8px;padding-inline-start:18px}.pts li{margin:3px 0;line-height:1.45}" +
            ".bars{width:100%;border-collapse:collapse;margin:2px 0 6px}.bars td{padding:5px 4px;border-bottom:1px solid #EEF2F7;vertical-align:middle}" +
            ".bars .bl{width:34%;font-weight:600}.bars .bl small,.bars .bv small{display:block;font-weight:400;color:#64748B;font-size:8pt}" +
            ".bars .bt{width:34%}.bars .tr{display:block;position:relative;height:9px;background:#EEF2F7;border-radius:6px}" +
            ".bars .tr i{display:block;height:9px;border-radius:6px;min-width:3px}.bars .tr em{position:absolute;top:-3px;width:2px;height:15px;background:#475569}" +
            ".bars .bv{width:16%;text-align:end}.bars .bc{width:16%;text-align:end}" +
            ".vd{display:inline-block;padding:2px 8px;border-radius:999px;font-size:8pt;font-weight:700;white-space:nowrap}.vd.good{background:#DCFCE7;color:#166534}" +
            ".vd.ok{background:#FEF3C7;color:#92400E}.vd.bad{background:#FEE2E2;color:#991B1B}.vd.info{background:#EEF2FF;color:#3730A3}.snote{color:#64748B;font-size:8.5pt;margin:2px 0 6px}</style>");
        sb.Append("<style>.grp td{background:#EEF2FF;color:#3730A3;font-weight:800;font-size:9.5pt;padding:6px}.subtotal td{font-weight:700;background:#F8FAFC}.total td{font-weight:800;border-top:1.5px solid #0F172A}.muted td{color:#94A3B8}.pb{page-break-before:always}.sec{margin-top:6px}</style>");
        return FleetReportService.Shell2(webRoot, ar, m.Title, m.Subtitle ?? "", sb.ToString());
    }

    // ------------------------------------------------------------------ Excel (.xlsx) without any extra package
    public static byte[] Xlsx(DocModel m)
    {
        var ar = m.Lang == "ar";
        var rows = new List<string>();
        var merges = new List<string>();
        var r = 0;
        var maxCols = Math.Max(2, m.Sections.Select(s => s.Columns?.Count ?? 1).DefaultIfEmpty(1).Max());
        var widths = new double[Math.Max(maxCols, 6)];
        string Col(int i) { var s = ""; i++; while (i > 0) { var m2 = (i - 1) % 26; s = (char)('A' + m2) + s; i = (i - 1) / 26; } return s; }
        string Esc(string s) => SecurityElement(s);
        void Width(int i, string s) { if (i < widths.Length) widths[i] = Math.Max(widths[i], Math.Min(60, s.Length * 1.1 + 2)); }
        string Str(int c, string v, int style) { Width(c, v); return $"<c r=\"{Col(c)}{r}\" t=\"inlineStr\" s=\"{style}\"><is><t xml:space=\"preserve\">{Esc(v)}</t></is></c>"; }
        string NumC(int c, double v, int style) { Width(c, v.ToString("#,##0.00", CultureInfo.InvariantCulture)); return $"<c r=\"{Col(c)}{r}\" s=\"{style}\"><v>{v.ToString(CultureInfo.InvariantCulture)}</v></c>"; }
        void Line(params string[] cells) { rows.Add($"<row r=\"{r}\">{string.Concat(cells)}</row>"); }
        // styles: 0 normal, 1 title, 2 bold, 3 header, 4 int, 5 dec1, 6 aed, 7 group, 8 bold int, 9 bold aed, 10 muted, 11 bold dec1
        r++; Line(Str(0, m.Title, 1));
        if (!string.IsNullOrWhiteSpace(m.Subtitle)) { r++; Line(Str(0, m.Subtitle!, 10)); }
        r++; Line(Str(0, ar ? "مؤسسة تراحم الخيرية · تراحم لوجستيكس" : "Tarahum Charity Foundation · Tarahum Logistics", 10));
        if (m.Tiles is { Count: > 0 })
        {
            r++;
            foreach (var t in m.Tiles) { r++; Line(Str(0, t.Label, 2), Str(1, t.Value, 0), t.Sub is null ? "" : Str(2, t.Sub, 10)); }
        }
        foreach (var s in m.Sections)
        {
            r += 1;
            if (s.Heading.Length > 0) { r++; Line(Str(0, s.Heading, 7)); merges.Add($"A{r}:{Col(Math.Max(1, (s.Columns?.Count ?? 2) - 1))}{r}"); }
            if (!string.IsNullOrWhiteSpace(s.Text)) { r++; Line(Str(0, s.Text!, 0)); }
            if (!string.IsNullOrWhiteSpace(s.Check)) { r++; Line(Str(0, s.Check!, 10)); }
            foreach (var pt in s.Points ?? new()) { r++; Line(Str(0, "• " + pt, 0)); }
            foreach (var b in s.Bars ?? new()) { r++; Line(Str(0, b.Label, 2), Str(1, b.Value, 0), Str(2, b.Avg ?? "", 10), Str(3, b.Verdict ?? "", 0), Str(4, b.Note ?? "", 10)); }
            if (!string.IsNullOrWhiteSpace(s.Note) && s.Columns is not { Count: > 0 }) { r++; Line(Str(0, s.Note!, 10)); }
            if (s.Columns is not { Count: > 0 } cols) continue;
            r++; Line(cols.Select((c, i) => Str(i, c.H, 3)).ToArray());
            foreach (var row in s.Rows ?? new())
            {
                r++;
                if (row.Style == "group") { Line(Str(0, Text(row.Cells.FirstOrDefault()), 7)); continue; }
                var bold = row.Style is "subtotal" or "total";
                var cells = new List<string>();
                for (var i = 0; i < cols.Count; i++)
                {
                    var cell = i < row.Cells.Count ? row.Cells[i] : null;
                    var n = IsNum(cols[i].Fmt) ? Num(cell) : null;
                    if (n is double d) cells.Add(NumC(i, cols[i].Fmt == "pct" ? d : d, cols[i].Fmt switch { "int" => bold ? 8 : 4, "dec1" => bold ? 11 : 5, _ => bold ? 9 : 6 }));
                    else { var t = Text(cell); if (t.Length > 0) cells.Add(Str(i, t, bold ? 2 : row.Style == "muted" ? 10 : 0)); }
                }
                Line(cells.ToArray());
            }
        }
        if (!string.IsNullOrWhiteSpace(m.Note)) { r += 2; Line(Str(0, m.Note!, 10)); }

        var colsXml = string.Concat(widths.Select((w, i) => $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{Math.Max(10, w).ToString("0.#", CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>"));
        var sheet = $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheetViews><sheetView workbookViewId="0"{(ar ? " rightToLeft=\"1\"" : "")}/></sheetViews><cols>{colsXml}</cols><sheetData>{string.Concat(rows)}</sheetData>{(merges.Count > 0 ? $"<mergeCells count=\"{merges.Count}\">{string.Concat(merges.Select(x => $"<mergeCell ref=\"{x}\"/>"))}</mergeCells>" : "")}<pageSetup orientation="landscape" fitToWidth="1" fitToHeight="0"/></worksheet>""";
        var styles = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><numFmts count="2"><numFmt numFmtId="164" formatCode="#,##0.0"/><numFmt numFmtId="165" formatCode="#,##0.00"/></numFmts><fonts count="5"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="16"/><color rgb="FF0F172A"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FF3730A3"/><name val="Calibri"/></font><font><sz val="10"/><color rgb="FF64748B"/><name val="Calibri"/></font></fonts><fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFF1F5F9"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFEEF2FF"/></patternFill></fill></fills><borders count="2"><border><left/><right/><top/><bottom/><diagonal/></border><border><left/><right/><top/><bottom style="thin"><color rgb="FFCBD5E1"/></bottom><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="12"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="0" fontId="2" fillId="2" borderId="1" xfId="0" applyFont="1" applyFill="1" applyBorder="1"/><xf numFmtId="3" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="0" fontId="3" fillId="3" borderId="0" xfId="0" applyFont="1" applyFill="1"/><xf numFmtId="3" fontId="2" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/><xf numFmtId="165" fontId="2" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/><xf numFmtId="0" fontId="4" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="164" fontId="2" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""";
        var sheetName = SecurityElement(new string((ar ? "التقرير" : "Report").Take(31).ToArray()));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string xml) { var e = zip.CreateEntry(name, CompressionLevel.Optimal); using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)); w.Write(xml); }
            Add("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add("xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{sheetName}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Add("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            Add("xl/styles.xml", styles);
            Add("xl/worksheets/sheet1.xml", sheet);
        }
        return ms.ToArray();
    }

    /// <summary>Turns any report page into a document model (its headings and tables), so every page can also be saved as Excel.</summary>
    public static DocModel FromHtml(string html, string title, string? lang = null)
    {
        static string Clean(string x) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(x, "<br\\s*/?>", " "), "<[^>]+>", " ")).Replace('\u00A0', ' ').Trim() is var t ? Regex.Replace(t, "\\s+", " ") : "";
        html = Regex.Replace(html, "<(script|style)[\\s\\S]*?</\\1>", "", RegexOptions.IgnoreCase);
        var t1 = Regex.Match(html, "<h1[^>]*>([\\s\\S]*?)</h1>", RegexOptions.IgnoreCase);
        var sub = Regex.Match(html, "class=\"subt?\"[^>]*>([\\s\\S]*?)</div>", RegexOptions.IgnoreCase);
        var secs = new List<DocSection>();
        string? heading = null;
        foreach (Match m in Regex.Matches(html, "<h2[^>]*>([\\s\\S]*?)</h2>|<table[\\s\\S]*?</table>", RegexOptions.IgnoreCase))
        {
            if (m.Value.StartsWith("<h2", StringComparison.OrdinalIgnoreCase)) { heading = Clean(m.Groups[1].Value); continue; }
            var rows = Regex.Matches(m.Value, "<tr[\\s\\S]*?</tr>", RegexOptions.IgnoreCase).Select(r =>
                Regex.Matches(r.Value, "<t([hd])[^>]*>([\\s\\S]*?)</t[hd]>", RegexOptions.IgnoreCase).Select(c => (Head: c.Groups[1].Value == "h", Text: Clean(c.Groups[2].Value))).ToList()).Where(r => r.Count > 0).ToList();
            if (rows.Count == 0) continue;
            var head = rows[0].All(c => c.Head) ? rows[0].Select(c => c.Text).ToList() : null;
            var body = head is null ? rows : rows.Skip(1).ToList();
            var n = Math.Max(head?.Count ?? 0, body.Count == 0 ? 0 : body.Max(r => r.Count));
            static double? N(string x) => double.TryParse(Regex.Replace(x, "(AED|درهم|km|كم|L|%)$", "").Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
            var fmts = Enumerable.Range(0, n).Select(i => body.Where(r => i < r.Count && r[i].Text.Length > 0 && r[i].Text != "—").ToList() is var vals && vals.Count > 0 && vals.All(r => N(r[i].Text) is not null) ? (vals.Any(r => r[i].Text.Contains('.')) ? "aed" : "int") : "text").ToList();
            var cols = Enumerable.Range(0, n).Select(i => new DocCol(head is not null && i < head.Count ? head[i] : "", fmts[i])).ToList();
            var drows = body.Select(r => new DocRow(Enumerable.Range(0, n).Select(i => i >= r.Count ? null : fmts[i] != "text" && N(r[i].Text) is double d ? V(d) : V(r[i].Text)).ToList(),
                r.Count > 0 && r.All(c => c.Head) ? "subtotal" : null)).ToList();
            secs.Add(new DocSection(heading ?? "", Columns: cols, Rows: drows));
            heading = null;
        }
        return new DocModel(t1.Success ? Clean(t1.Groups[1].Value) : title, sub.Success ? Clean(sub.Groups[1].Value) : null, lang, null, secs, null, title);
    }

    private static string SecurityElement(string s) => Regex.Replace(WebUtility.HtmlEncode(s).Replace("&#39;", "'"), "[\\x00-\\x08\\x0B\\x0C\\x0E-\\x1F]", "");

    public static string SafeName(string s) => Regex.Replace(string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or '_' ? c : ' ')), "\\s+", " ").Trim();
}
