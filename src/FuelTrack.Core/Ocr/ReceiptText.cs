using System.Globalization;
using System.Text.RegularExpressions;

namespace FuelTrack.Core.Ocr;

/// <summary>Everything read from the text of a fuel receipt photo (same rules as the phone app).</summary>
public record ReceiptRead(double? Litres, decimal? PricePerLitre, decimal? TotalAed, string? ReceiptNumber, DateTime? LocalDate)
{
    public string? Station { get; init; }          // "ENOC"
    public string? SiteNo { get; init; }           // "1103"
    public string? Grade { get; init; }            // Special95 / Super98 / EPlus91 / Diesel
    public string? Plate { get; init; }            // "DXB P 44291" (as printed: P-DXB-44291)
    public string? CustomerName { get; init; }     // "TARAHUM CHARITY FOUNDATION"
    public string? CustomerCode { get; init; }
    public decimal? AmountExVatAed { get; init; }  // 183.91
    public decimal? VatAed { get; init; }          // 9.20
    public string? PaymentTransaction { get; init; }
    public string? AuthCode { get; init; }
    public string? PumpNo { get; init; }
    public string? PaymentMethod { get; init; }
    public string? VatRegistration { get; init; }
    /// <summary>True when litres × price = total and amount + VAT = total on the receipt itself.</summary>
    public bool Consistent { get; init; }
}

/// <summary>
/// Reads UAE fuel receipts (ENOC tax invoice layout first, ADNOC / EMARAT similar).
/// OCR often splits a printed row into its label and value, and mixes up the order of lines, so the
/// money values are chosen by checking the receipt's own arithmetic (litres × unit price = total,
/// amount + 5% VAT = total) instead of trusting the nearest label.
/// </summary>
public static class ReceiptText
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly string[] Emirates = { "DXB", "AUH", "SHJ", "AJM", "RAK", "FUJ", "UAQ" };

    private static double? D(string? s) =>
        s != null && double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? G(Match m, int g = 1) => m.Success ? m.Groups[g].Value.Trim() : null;

    /// <summary>Plate as "DXB P 44291" so it can be compared with the car's plate however it was typed.</summary>
    public static string PlateKey(string? plate)
    {
        if (string.IsNullOrWhiteSpace(plate)) return "";
        var u = plate.ToUpperInvariant()
            .Replace("DUBAI", "DXB").Replace("ABU DHABI", "AUH").Replace("ABUDHABI", "AUH").Replace("SHARJAH", "SHJ")
            .Replace("AJMAN", "AJM").Replace("FUJAIRAH", "FUJ").Replace("RAS AL KHAIMAH", "RAK");
        var parts = Regex.Matches(u, "[A-Z]+|[0-9]+").Select(m => m.Value).ToList();
        var em = parts.FirstOrDefault(p => Emirates.Contains(p)) ?? "";
        var num = parts.Where(p => char.IsDigit(p[0])).OrderByDescending(p => p.Length).FirstOrDefault() ?? "";
        var code = parts.FirstOrDefault(p => !char.IsDigit(p[0]) && p != em && p.Length <= 2) ?? "";
        return $"{em} {code} {num.TrimStart('0')}".Trim();
    }

    public static ReceiptRead Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, null, null, null, null);
        var up = text.ToUpperInvariant();
        var flat = Regex.Replace(up, @"\s+", " ");   // label and value may be on different OCR lines

        // ---- all money-looking numbers (1.23 / 193.11 / 61.11)
        var nums = Regex.Matches(flat, @"(?<![\d.,])(\d{1,4}[.,]\d{2,3})(?!\d)")
            .Select(m => D(m.Groups[1].Value)).OfType<double>().ToList();
        // v0.13.6: ENOC prints whole-dirham totals without decimals ("TOTAL: AED 200")
        var whole = Regex.Matches(flat, @"(?:AED|TOTAL\s*:?)\s*(\d{1,4})(?![\d.,])", I).Select(m => D(m.Groups[1].Value)).OfType<double>().Where(x => x >= 5).ToList();
        nums.AddRange(whole);

        // ---- unit price (AED per litre, VAT included on UAE receipts)
        double? price = D(G(Regex.Match(flat, @"UNIT\s*PRICE[^0-9]{0,20}(\d{1,2}[.,]\d{2,3})", I)))
                        ?? D(G(Regex.Match(flat, @"(\d[.,]\d{2,3})\s*(?:AED)?\s*/\s*(?:L|LTR|LITRE)\b", I)))
                        ?? D(G(Regex.Match(flat, @"(?:PRICE|RATE)[^0-9]{0,16}(\d[.,]\d{2,3})", I)));
        if (price is < 1 or > 6) price = null;

        // ---- product row: SPECIAL 61.11 183.91 (product, litres, amount without VAT)
        var row = Regex.Match(flat, @"(SPECIAL|SUPER|E[\s-]?PLUS|DIESEL|PETROL|GASOLINE)[^0-9]{0,12}(\d{1,3}[.,]\d{2,3})\s+(?:AED\s*)?(\d{1,4}[.,]\d{2})", I);
        double? rowLitres = D(G(row, 2)), rowAmount = D(G(row, 3));

        var labelledTotals = Regex.Matches(flat, @"(?<!SUB\s?)TOTAL\s*(?:AMOUNT)?\s*:?[^0-9]{0,24}?(\d{1,4}(?:[.,]\d{2})?)(?![\d.,%])", I)
            .Select(m => D(m.Groups[1].Value)).OfType<double>().ToList();
        double? vat = D(G(Regex.Match(flat, @"\bVAT(?!\s*(?:RATE|REG|NO|%|\d))\s*(?:AMOUNT)?\s*:?\s*(?:AED)?\s*(\d{1,3}[.,]\d{2})(?!\s*%)", I)));

        // ---- choose litres + total by the receipt's own arithmetic
        double? litres = null, total = null, exVat = rowAmount;
        bool consistent = false;
        if (price is double p)
        {
            var best = (from l in nums.Append(rowLitres ?? -1).Where(x => x is >= 1 and <= 250).Distinct()
                        from t in nums.Where(x => x >= 3 && x <= 3000).Distinct()
                        let err = Math.Abs(l * p - t)
                        where t > l && err <= Math.Max(0.06, t * 0.003)
                        orderby (labelledTotals.Contains(t) ? 0 : 1), (l == rowLitres ? 0 : 1), err
                        select (l, t)).FirstOrDefault();
            if (best.t > 0) { litres = best.l; total = best.t; consistent = true; }
        }
        // amount + 5% VAT = total
        if (total is null || exVat is null || vat is null)
        {
            var tri = (from a in nums.Where(x => x >= 2).Distinct()
                       from v in nums.Where(x => x > 0 && x < 300).Distinct()
                       let t = Math.Round(a + v, 2)
                       where Math.Abs(a * 0.05 - v) <= 0.06 && nums.Any(x => Math.Abs(x - t) <= 0.011)
                       orderby (labelledTotals.Any(x => Math.Abs(x - t) <= 0.011) ? 0 : 1), -t
                       select (a, v, t)).FirstOrDefault();
            if (tri.t > 0 && (total is null || Math.Abs(tri.t - total.Value) <= 0.02))
            {
                total ??= tri.t; exVat ??= tri.a; vat ??= tri.v;
                consistent = consistent || litres is not null;
            }
        }
        // unit price not next to its label (OCR order): find price × litres = the total already confirmed by VAT / label
        if (price is null && total is double knownTotal)
        {
            var guess = (from pc in nums.Where(x => x is >= 1.5 and <= 5).Distinct()
                         from l in nums.Append(rowLitres ?? -1).Where(x => x is >= 1 and <= 250 && x != pc).Distinct()
                         let err = Math.Abs(l * pc - knownTotal)
                         where err <= Math.Max(0.06, knownTotal * 0.003)
                         orderby (l == rowLitres ? 0 : 1), err
                         select (pc, l)).FirstOrDefault();
            if (guess.l > 0) { price = guess.pc; litres = guess.l; consistent = exVat is not null && vat is not null; }
        }
        if (total is null && labelledTotals.Count > 0)
            total = labelledTotals.GroupBy(x => x).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
        if (total is null)
        {
            var aed = Regex.Matches(flat, @"AED\s*(\d{1,4}(?:[.,]\d{2})?)(?![\d.,])", I).Select(m => D(m.Groups[1].Value)).OfType<double>().ToList();
            if (aed.Count > 0) total = aed.Max();
        }
        litres ??= rowLitres ?? D(G(Regex.Match(flat, @"(\d{1,3}[.,]\d{1,3})\s*(?:L\b|LTR|LTRS|LITRES?|LITERS?)", I)))
                   ?? D(G(Regex.Match(flat, @"(?:VOLUME|QTY|QUANTITY)[^0-9]{0,16}(\d{1,3}[.,]\d{1,3})", I)));
        if (litres is null && total is double tt && price is double pp && pp > 0) litres = Math.Round(tt / pp, 2);
        if (price is null && litres is double ll && total is double t2 && ll > 0) price = Math.Round(t2 / ll, 2);

        // ---- date + time (UAE receipts: dd/MM/yyyy, 4:10 PM)
        DateTime? when = null;
        var dm = Regex.Match(flat, @"DATE\s*:?\s*(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})", I);
        if (!dm.Success) dm = Regex.Match(flat, @"\b(\d{1,2})[/\-.](\d{1,2})[/\-.](20\d{2}|\d{2})\b");
        if (dm.Success)
        {
            var y = int.Parse(dm.Groups[3].Value); if (y < 100) y += 2000;
            var day = int.Parse(dm.Groups[1].Value); var mo = int.Parse(dm.Groups[2].Value);
            var tm = Regex.Match(flat, @"TIME\s*:?\s*(\d{1,2})[:.](\d{2})\s*(AM|PM)?", I);
            if (!tm.Success) tm = Regex.Match(flat, @"\b(\d{1,2}):(\d{2})(?::\d{2})?\s*(AM|PM)?\b", I);
            int h = 12, mi = 0;
            if (tm.Success)
            {
                h = int.Parse(tm.Groups[1].Value); mi = int.Parse(tm.Groups[2].Value);
                var ampm = tm.Groups[3].Value;
                if (ampm == "PM" && h < 12) h += 12;
                if (ampm == "AM" && h == 12) h = 0;
            }
            if (mo is >= 1 and <= 12 && day is >= 1 and <= 31 && y is > 2000 and < 2100 && h < 24 && mi < 60)
                try { when = new DateTime(y, mo, day, h, mi, 0); } catch { }
        }

        // ---- identifiers
        var sale = G(Regex.Match(flat, @"SALE\s*TRANS(?:ACTION)?\s*(?:NO)?\s*:?\s*(\d{10,})", I));
        var payment = G(Regex.Match(flat, @"PAYMENT\s*TRANS(?:ACTION)?\s*(?:NO)?\s*:?\s*(\d{6,})", I));
        var vatReg = G(Regex.Match(flat, @"VAT\s*REG(?:ISTRATION)?\s*(?:NO)?\s*:?\s*(\d{15})", I));
        // v0.13.6: the RECEIPT NO line first; a receipt number always has digits ("SALE TRANS: ONLINE" is not one)
        var receiptNo = G(Regex.Match(flat, @"RECEIPT\s*(?:NO|NUMBER|#)\s*[:.#]?\s*([A-Z-]*\d[A-Z0-9-]{3,})", I)) ?? sale
            ?? G(Regex.Match(flat, @"(?:INVOICE|BILL|TRANS(?:ACTION)?)\s*(?:NO|NUMBER|#)\s*[:.#]?\s*([A-Z-]*\d[A-Z0-9-]{3,})", I))
            // a long transaction-style number that is not the VAT registration or the payment transaction
            ?? Regex.Matches(flat, @"\b\d{16,22}\b").Select(m => m.Value).FirstOrDefault(v => v != vatReg && v != payment);

        string? plate = null;
        var pm = Regex.Match(flat, @"\b([A-Z]{1,2})\s*[-\s]\s*(DXB|AUH|SHJ|AJM|RAK|FUJ|UAQ)\s*[-\s]\s*(\d{1,5})\b", I);
        if (pm.Success) plate = $"{pm.Groups[2].Value} {pm.Groups[1].Value} {pm.Groups[3].Value}";
        else
        {
            pm = Regex.Match(flat, @"\b(DXB|AUH|SHJ|AJM|RAK|FUJ|UAQ)\s*[-\s]\s*([A-Z]{1,2})\s*[-\s]\s*(\d{1,5})\b", I);
            if (pm.Success) plate = $"{pm.Groups[1].Value} {pm.Groups[2].Value} {pm.Groups[3].Value}";
            else
            {
                var vm = Regex.Match(flat, @"VEHICLE\s*(?:NO)?\s*:?\s*([A-Z0-9][A-Z0-9 \-]{3,14}\d)", I);
                if (vm.Success && Regex.IsMatch(vm.Groups[1].Value, @"\d{3,}")) plate = vm.Groups[1].Value.Trim();
            }
        }

        string? grade = null;
        var g = row.Success ? row.Groups[1].Value : flat;
        if (Regex.IsMatch(g, @"SUPER|\b98\b", I)) grade = "Super98";
        else if (Regex.IsMatch(g, @"SPECIAL|\b95\b", I)) grade = "Special95";
        else if (Regex.IsMatch(g, @"E[\s-]?PLUS|\b91\b", I)) grade = "EPlus91";
        else if (Regex.IsMatch(g, "DIESEL", I)) grade = "Diesel";

        var station = Regex.Match(flat, @"\b(ENOC|EPPCO|ADNOC|EMARAT)\b", I) is { Success: true } st ? st.Groups[1].Value : null;
        // customer name: the words between the customer lines and VEHICLE (labels and numbers removed)
        string? customer = null;
        var cm = Regex.Match(flat, @"CUSTOMER\b(.{0,120}?)\bVEHICLE\b", I);
        if (cm.Success)
        {
            var words = Regex.Replace(cm.Groups[1].Value, @"\b(CUSTOMER|CODE|NAME|NO)\b|[:\d]", " ", I);
            words = Regex.Replace(words, @"\s+", " ").Trim();
            if (words.Length >= 3) customer = words;
        }
        if (customer is null && flat.Contains("TARAHUM")) customer = "TARAHUM CHARITY FOUNDATION";

        return new ReceiptRead(litres, price is null ? null : Math.Round((decimal)price, 3), total is null ? null : Math.Round((decimal)total, 2), receiptNo, when)
        {
            Station = station,
            SiteNo = G(Regex.Match(flat, @"\bSITE\s*(?:NO)?\s*:?\s*(\d{2,6})", I)),
            Grade = grade,
            Plate = plate,
            CustomerName = customer,
            CustomerCode = G(Regex.Match(flat, @"CUSTOMER\s*(?:CODE)?\s*:?\s*(\d{6,})", I)),
            AmountExVatAed = exVat is null ? null : Math.Round((decimal)exVat, 2),
            VatAed = vat is null ? null : Math.Round((decimal)vat, 2),
            PaymentTransaction = payment,
            AuthCode = G(Regex.Match(flat, @"AUTH(?:ORI[SZ]ATION)?\s*CODE\s*:?\s*([A-Z0-9]{4,10})", I)),
            PumpNo = G(Regex.Match(flat, @"PUMP\s*(?:NO)?\s*:?\s*(\d{1,3})\b", I)),
            PaymentMethod = G(Regex.Match(flat, @"\b(RFID\s*/\s*[A-Z]{2})\b", I)) ?? G(Regex.Match(flat, @"\b(FLEET\s*CARD|CREDIT\s*CARD|DEBIT\s*CARD|CASH|RFID)\b", I)),
            VatRegistration = vatReg,
            Consistent = consistent,
        };
    }
}
