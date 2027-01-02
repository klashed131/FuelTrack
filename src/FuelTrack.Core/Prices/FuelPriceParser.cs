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

    // a price after the grade name, optionally preceded by a currency word; 1 or 2 decimals ("Dh3.7" is 3.70)
    private static readonly Regex Price = new(@"(?:aed|dhs?|dirhams?)?\s*([0-9]\.[0-9]{1,2})(?![0-9])", RegexOptions.IgnoreCase);
    // v0.22.0 (2 Jan 2027): "compared to Dh3.28 in December" / "from Dh3.28" / "previous rate of" is LAST month's price - never taken
    private static readonly Regex OldPrice = new(@"(compared|from|previous|last month|was\b|were\b|instead of|down from|up from|earlier)[^0-9]{0,25}$", RegexOptions.IgnoreCase);

    public static Dictionary<FuelGrade, decimal> Parse(string htmlOrText)
    {
        var text = WebUtility.HtmlDecode(Regex.Replace(htmlOrText, "<[^>]+>", " "));
        text = Regex.Replace(text, @"\s+", " ");
        var result = new Dictionary<FuelGrade, decimal>();

        foreach (var (grade, pattern) in Grades)
        {
            // the first price after the grade name that is not last month's ("will cost Dh3.16, compared to Dh4.04")
            foreach (Match g in Regex.Matches(text, pattern, RegexOptions.IgnoreCase))
            {
                var tail = text.Substring(g.Index + g.Length, Math.Min(70, text.Length - g.Index - g.Length));
                var found = false; var last = 0;
                foreach (Match m in Price.Matches(tail))
                {
                    if (OldPrice.IsMatch(tail[last..m.Index])) { last = m.Index + m.Length; continue; }   // last month's price - skip it
                    if (decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) && price is >= 1.5m and <= 8m)
                    { result[grade] = price; found = true; }
                    break;
                }
                if (found) break;
            }
        }
        return result;
    }

    /// <summary>v0.22.0: the grades must fit together - Super 98 above Special 95 above E-Plus 91, and only a few fils apart
    /// (a typo such as "Super 98 Dh3.70" next to "E-Plus 91 Dh2.88" is not accepted).</summary>
    public static bool IsSensible(Dictionary<FuelGrade, decimal> p) =>
        IsComplete(p) && p[FuelGrade.Super98] > p[FuelGrade.Special95] && p[FuelGrade.Special95] > p[FuelGrade.EPlus91]
        && p[FuelGrade.Super98] - p[FuelGrade.EPlus91] <= 0.40m;

    public static bool IsComplete(Dictionary<FuelGrade, decimal> prices) =>
        prices.ContainsKey(FuelGrade.Super98) && prices.ContainsKey(FuelGrade.Special95) && prices.ContainsKey(FuelGrade.EPlus91);
}
