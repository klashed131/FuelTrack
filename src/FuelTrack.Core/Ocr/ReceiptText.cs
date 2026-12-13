using System.Globalization;
using System.Text.RegularExpressions;

namespace FuelTrack.Core.Ocr;

/// <summary>Values read from the text of a fuel receipt photo (same rules as the phone).</summary>
public record ReceiptRead(double? Litres, decimal? PricePerLitre, decimal? TotalAed, string? ReceiptNumber, DateTime? LocalDate);

/// <summary>
/// Reads litres, price per litre, total, receipt number and date from OCR text of a UAE fuel receipt
/// (ENOC / ADNOC / EMARAT layouts). Used for the audit report: what the photo says vs what was submitted.
/// </summary>
public static class ReceiptText
{
    private static double? D(string s) => double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static ReceiptRead Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, null, null, null, null);
        const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        double? litres = null;
        var lit = Regex.Match(text, @"(\d{1,3}[.,]\d{1,3})\s*(L\b|LTR|LITRE|LITER|LTRS)", I);
        if (lit.Success) litres = D(lit.Groups[1].Value);
        else
        {
            var lit2 = Regex.Match(text, @"(VOLUME|QTY|QUANTITY|LITRES?)[^\d]{0,12}(\d{1,3}[.,]\d{1,3})", I);
            if (lit2.Success) litres = D(lit2.Groups[2].Value);
        }

        double? price = null;
        var pr = Regex.Match(text, @"(\d[.,]\d{2})\s*(AED)?\s*/\s*(L|LTR)", I);
        if (pr.Success) price = D(pr.Groups[1].Value);
        else
        {
            var pr2 = Regex.Match(text, @"(PRICE|RATE|UNIT)[^\d]{0,14}(\d[.,]\d{2})", I);
            if (pr2.Success) price = D(pr2.Groups[2].Value);
        }

        double? total = null;
        var tot = Regex.Matches(text, @"(TOTAL|AMOUNT|NET|SALE|PAID|CARD)[^\d]{0,16}(\d{1,4}[.,]\d{2})", I);
        if (tot.Count > 0) total = D(tot[^1].Groups[2].Value);
        if (total is null)
        {
            var aed = Regex.Matches(text, @"AED\s*(\d{1,4}[.,]\d{2})|(\d{1,4}[.,]\d{2})\s*AED", I);
            if (aed.Count > 0) total = D(aed[^1].Groups[1].Success ? aed[^1].Groups[1].Value : aed[^1].Groups[2].Value);
        }
        if (total is null && litres is double l && price is double p) total = Math.Round(l * p, 2);
        if (litres is null && total is double t && price is double p2 && p2 > 0) litres = Math.Round(t / p2, 2);

        string? no = null;
        var n = Regex.Match(text, @"(RECEIPT|INVOICE|TRANS(ACTION)?|BILL|REF)\s*(NO|NUMBER|#)?\s*[:.#]?\s*([A-Z0-9-]{4,})", I);
        if (n.Success) no = n.Groups[4].Value;

        DateTime? date = null;
        var dm = Regex.Match(text, @"\b(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})\b");
        if (dm.Success)
        {
            var y = int.Parse(dm.Groups[3].Value); if (y < 100) y += 2000;
            var day = int.Parse(dm.Groups[1].Value); var mo = int.Parse(dm.Groups[2].Value);
            var tm = Regex.Match(text, @"\b([01]?\d|2[0-3]):([0-5]\d)\b");
            if (mo is >= 1 and <= 12 && day is >= 1 and <= 31 && y is > 2000 and < 2100)
                try { date = new DateTime(y, mo, day, tm.Success ? int.Parse(tm.Groups[1].Value) : 12, tm.Success ? int.Parse(tm.Groups[2].Value) : 0, 0); } catch { }
        }

        return new(litres, price is null ? null : (decimal)price, total is null ? null : (decimal)total, no, date);
    }
}
