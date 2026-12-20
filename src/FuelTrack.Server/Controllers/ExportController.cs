// Tarahum Logistics - v0.13.27: every table in the portal can be viewed, printed to PDF or saved as Excel the same way.
// The page sends its table as data; the server returns the Tarahum page (logo top right, watermark), the PDF or the Excel file.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/export")]
public class ExportController(IWebHostEnvironment env, ILogger<ExportController> log) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Export([FromBody] DocModel m, [FromQuery] string? format, CancellationToken ct)
    {
        var name = m.FileName is { Length: > 0 } f ? DocRender.SafeName(f) : DocRender.SafeName(m.Title);
        if (format == "xlsx") return File(DocRender.Xlsx(m), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
        var html = DocRender.Html(m, env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        if (format != "pdf") return Content(html, "text/html; charset=utf-8");
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, log, ct);
        return pdf is null ? StatusCode(503, new { message = "The PDF could not be made on the server. " + (PdfPrinter.LastError ?? "") }) : File(pdf, "application/pdf", name + ".pdf");
    }

    /// <summary>Prints any HTML page the portal already shows (e.g. a vehicle report) to PDF.</summary>
    [HttpPost("pdf")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> Pdf([FromForm] string html, [FromForm] string? name, CancellationToken ct)
    {
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, log, ct);
        return pdf is null ? StatusCode(503, new { message = "The PDF could not be made on the server. " + (PdfPrinter.LastError ?? "") })
            : File(pdf, "application/pdf", DocRender.SafeName(name ?? "Tarahum report") + ".pdf");
    }
}
