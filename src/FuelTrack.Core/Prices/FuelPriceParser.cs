using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Prices;

/// <summary>
/// Reads UAE fuel prices out of a web page (official or news) announcing the monthly prices.
/// Looks for phrases like "Special 95 ... Dh3.16" / "Special 95: AED 3.16" / table rows.
/// Only accepts sensible values (1.50 – 8.00 AED) and needs at least the three petrol grades.
/// </summary>
public static class FuelPriceParser
{
    private static readonly (FuelGrade grade, string pattern)[] Grades =
    {
        (FuelGrade.Super98, @"super\s*98"),
        (FuelGrade.Special95, @"special\s*95"),
        (FuelGrade.EPlus91, @"e[\s\-]*plus\s*91"),
        (FuelGrade.Diesel, @"diesel"),
    };

    // price shortly after the grade name, optionally preceded by a currency word
    private const string PriceAfter = @"[^0-9]{0,40}?(?:aed|dhs?|dirhams?)?\s*([0-9]\.[0-9]{2})";

    public static Dictionary<FuelGrade, decimal> Parse(string htmlOrText)
    {
        var text = WebUtility.HtmlDecode(Regex.Replace(htmlOrText, "<[^>]+>", " "));
        text = Regex.Replace(text, @"\s+", " ");
        var result = new Dictionary<FuelGrade, decimal>();

        foreach (var (grade, pattern) in Grades)
        {
            // The first match after the grade name is normally the NEW price ("will cost Dh3.16, compared to Dh4.04")
            var m = Regex.Match(text, pattern + PriceAfter, RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            if (decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var price)
                && price is >= 1.5m and <= 8m)
                result[grade] = price;
        }
        return result;
    }

    public static bool IsComplete(Dictionary<FuelGrade, decimal> prices) =>
        prices.ContainsKey(FuelGrade.Super98) && prices.ContainsKey(FuelGrade.Special95) && prices.ContainsKey(FuelGrade.EPlus91);
}
