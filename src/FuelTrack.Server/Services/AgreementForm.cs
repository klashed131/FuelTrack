// The signed agreement as an official form (letterhead, watermark, details, signature, security code).
// (c) 2026 Faraz Moula. All rights reserved.
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;

namespace FuelTrack.Server.Services;

public static class AgreementForm
{
    // ---------- the official form ----------
    private static string DataUri(string webRoot, string rel, string type)
    {
        var p = Path.Combine(webRoot, rel);
        return File.Exists(p) ? $"data:{type};base64,{Convert.ToBase64String(File.ReadAllBytes(p))}" : "";
    }

    public static string Render(AgreementSignature sig, AgreementVersion v, string? hrName, string webRoot)
    {
        var ar = sig.Language == "ar";
        using var doc = JsonDocument.Parse(sig.SnapshotJson);
        var s = doc.RootElement;
        string Str(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var x) && x.ValueKind != JsonValueKind.Null ? x.ToString() : "—";
        var emp = s.GetProperty("employee");
        var car = s.GetProperty("car");
        var carText = car.ValueKind == JsonValueKind.Null ? "—" : $"{Str(car, "PlateNumber")} · {Str(car, "Make")} {Str(car, "Model")} {Str(car, "Year")}".Replace(" —", "");
        var sigPng = File.Exists(sig.SignaturePath) ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(sig.SignaturePath)) : "";
        string L(string en, string arText) => ar ? arText : en;
        string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        var statements = string.Join("", s.GetProperty("statements").EnumerateArray().Select(x => $"<li><span class=\"tick\">☑</span> {E(x.GetString())}</li>"));
        var signedLocal = Str(s, "signedLocal");
        var hrLine = sig.HrAckUtc is DateTime h
            ? $"{E(hrName)} · {h.AddHours(4):yyyy-MM-dd HH:mm}"
            : L("Pending HR verification", "بانتظار تحقق الموارد البشرية");
        var body = MarkdownToHtml(ar ? v.BodyAr : v.BodyEn);
        var logo = DataUri(webRoot, "img/logo.png", "image/png");
        var emblem = DataUri(webRoot, "img/emblem.png", "image/png");
        return $$"""
<!DOCTYPE html>
<html lang="{{(ar ? "ar" : "en")}}" dir="{{(ar ? "rtl" : "ltr")}}" translate="no" class="notranslate">
<head><meta charset="utf-8"><title>{{E(sig.ReferenceNo)}} · {{E(Str(emp, "FullName"))}}</title>
<style>
@page { size: A4; margin: 16mm 14mm 18mm; }
* { box-sizing: border-box; }
body { font-family: "Segoe UI", "Noto Naskh Arabic", "Arial", sans-serif; color: #0f1f3d; font-size: 10.5pt; line-height: 1.5; margin: 0; }
.wm { position: fixed; top: 50%; left: 50%; width: 62%; transform: translate(-50%, -50%); opacity: .07; z-index: -1; }
.head { display: flex; direction: ltr; flex-direction: row-reverse; align-items: center; justify-content: space-between; border-bottom: 3px solid #c4a46b; padding-bottom: 8px; margin-bottom: 12px; }
.head img { height: 62px; }
.head .meta { text-align: left; font-size: 9pt; color: #44506a; }
h1 { font-size: 15pt; margin: 4px 0 2px; color: #0b3a78; }
h2 { font-size: 11.5pt; margin: 14px 0 4px; color: #0b3a78; page-break-after: avoid; }
p { margin: 4px 0; }
table { width: 100%; border-collapse: collapse; margin: 6px 0; font-size: 9.5pt; page-break-inside: avoid; }
th, td { border: 1px solid #c9d2e3; padding: 5px 7px; text-align: start; vertical-align: top; }
th { background: #eef3fb; }
.box { border: 1px solid #c9d2e3; border-radius: 6px; padding: 10px 12px; margin-top: 10px; page-break-inside: avoid; }
ul.st { list-style: none; padding: 0; margin: 6px 0; }
ul.st li { margin: 4px 0; }
.tick { color: #0b7a4b; font-weight: bold; }
.sig img { max-height: 90px; max-width: 280px; }
.hash { font-family: Consolas, monospace; font-size: 8pt; word-break: break-all; color: #44506a; }
.foot { margin-top: 8px; font-size: 8pt; color: #6a7590; border-top: 1px solid #c9d2e3; padding-top: 6px; }
.print { position: fixed; bottom: 14px; inset-inline-start: 14px; padding: 9px 16px; background: #0b3a78; color: #fff; border: 0; border-radius: 10px; cursor: pointer; font: 600 13px/1.2 system-ui, sans-serif; box-shadow: 0 6px 16px rgba(11,58,120,.3); z-index: 5; }   /* v0.17.28: bottom corner, away from the logo */
@media print { .print { display: none; } }
</style></head>
<body>
{{(emblem.Length > 0 ? $"<img class=\"wm\" src=\"{emblem}\" alt=\"\">" : "")}}
<button class="print" onclick="window.print()" id="ftPrint">{{L("Print / Save as PDF", "طباعة / حفظ PDF")}}</button><script>try{if(window.self!==window.top)document.getElementById('ftPrint').remove()}catch(e){}</script>
<div class="head">
  {{(logo.Length > 0 ? $"<img src=\"{logo}\" alt=\"Tarahum Charity Foundation\">" : "<b>Tarahum Charity Foundation</b>")}}
  <div class="meta" dir="{{(ar ? "rtl" : "ltr")}}">{{L("Reference", "المرجع")}}: <b>{{E(sig.ReferenceNo)}}</b><br>{{L("Version", "الإصدار")}} {{sig.VersionNo}}.0 · {{L("Signed", "تاريخ التوقيع")}} {{E(signedLocal)}}</div>
</div>
<h1>{{(ar ? AgreementService.FormTitleAr : AgreementService.FormTitleEn)}}</h1>
<table>
<tr><th>{{L("Employee name", "اسم الموظف")}}</th><td>{{E(Str(emp, "FullName"))}}</td><th>{{L("Employee ID", "الرقم الوظيفي")}}</th><td>{{E(Str(emp, "EmployeeNo"))}}</td></tr>
<tr><th>{{L("Job title", "المسمى الوظيفي")}}</th><td>{{E(Str(emp, "JobTitle"))}}</td><th>{{L("Department", "القسم")}}</th><td>{{E(Str(emp, "Department"))}}</td></tr>
<tr><th>{{L("Direct manager", "المدير المباشر")}}</th><td>{{E(Str(emp, "manager"))}}</td><th>{{L("Fuel card no.", "رقم بطاقة الوقود")}}</th><td>{{E(Str(s, "card"))}}</td></tr>
<tr><th>{{L("Registered Car", "السيارة المسجّلة")}}</th><td colspan="3">{{E(carText)}}</td></tr>
</table>
{{body}}
<div class="box">
<ul class="st">{{statements}}</ul>
<p><b>{{L("Declaration of interests", "الإقرار بالمصالح")}}:</b> {{E(Str(s, "declaration"))}}</p>
</div>
<div class="box">
<table>
<tr><th>{{L("Employee signature", "توقيع الموظف")}}</th><th>{{L("Date and time", "التاريخ والوقت")}}</th><th>{{L("Reference no.", "رقم المرجع")}}</th></tr>
<tr><td class="sig">{{(sigPng.Length > 0 ? $"<img src=\"{sigPng}\" alt=\"signature\">" : "")}}</td><td>{{E(signedLocal)}}<br><span class="hash">{{E(Str(s, "device"))}}</span></td><td>{{E(sig.ReferenceNo)}}</td></tr>
</table>
<table>
<tr><th colspan="2">{{L("For Human Resources", "خاص بالموارد البشرية")}}</th></tr>
<tr><td>{{L("Received and verified by", "استلمه وتحقق منه")}}</td><td>{{hrLine}}</td></tr>
</table>
<p class="hash">{{L("Document security code (SHA-256)", "رمز أمان المستند (SHA-256)")}}: {{sig.Sha256}}</p>
<div class="foot">{{L("Signed electronically in FuelTrack. Any change to this document changes its security code.", "وُقّع إلكترونياً في FuelTrack. أي تعديل على هذا المستند يغيّر رمز الأمان الخاص به.")}} · Tarahum Charity Foundation, Dubai, UAE</div>
</div>
</body></html>
""";
    }

    /// <summary>Small markdown reader for the agreement text: ## headings, **bold**, pipe tables, paragraphs.</summary>
    public static string MarkdownToHtml(string md)
    {
        var sb = new StringBuilder();
        var lines = md.Replace("\r", "").Split('\n');
        string Inline(string t) => Regex.Replace(WebUtility.HtmlEncode(t), @"\*\*(.+?)\*\*", "<b>$1</b>");
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i].Trim();
            if (l.Length == 0) continue;
            if (l.StartsWith("## ")) { sb.Append("<h2>").Append(Inline(l[3..])).Append("</h2>"); continue; }
            if (l.StartsWith('|'))
            {
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                    if (!cells.All(c => Regex.IsMatch(c, @"^:?-{3,}:?$"))) rows.Add(cells);
                    i++;
                }
                i--;
                sb.Append("<table>");
                for (var r = 0; r < rows.Count; r++)
                {
                    sb.Append("<tr>");
                    foreach (var c in rows[r]) sb.Append(r == 0 ? "<th>" : "<td>").Append(Inline(c)).Append(r == 0 ? "</th>" : "</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</table>");
                continue;
            }
            sb.Append("<p>").Append(Inline(l)).Append("</p>");
        }
        return sb.ToString();
    }

}
