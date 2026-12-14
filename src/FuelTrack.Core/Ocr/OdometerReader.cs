using System.Text;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Ocr;

/// <summary>One piece of text the OCR engine found in one camera frame.</summary>
public record OcrText(string Text, double Confidence, int Frame = 0);

public record OdometerCandidate(double ValueKm, int Votes, double AvgConfidence, double Score, string Reason);

public record OdometerResult(
    double? ValueKm,
    OcrConfidenceLevel Confidence,
    double? ExpectedKm,
    IReadOnlyList<OdometerCandidate> Candidates,
    string Message);

/// <summary>
/// Picks the odometer value out of everything OCR read inside the marked area.
/// The same logic runs on the phone (instant result) and on the server (re-check).
///
/// Strategy:
///  1. Clean each text: fix common OCR confusions (O→0, I→1, S→5, B→8 …) in digit-like words.
///  2. Ignore trip meters (numbers with a decimal like 123.4) and numbers with the wrong digit count.
///  3. Reject anything lower than the last known reading (odometers never go backwards).
///  4. Vote across frames, and prefer the value closest to what we expect
///     (last reading + GPS km driven since then).
/// </summary>
public static class OdometerReader
{
    private static readonly Dictionary<char, char> Confusions = new()
    {
        ['O'] = '0', ['o'] = '0', ['D'] = '0', ['Q'] = '0',
        ['I'] = '1', ['l'] = '1', ['i'] = '1', ['|'] = '1', ['!'] = '1',
        ['S'] = '5', ['s'] = '5',
        ['B'] = '8',
        ['Z'] = '2', ['z'] = '2',
        ['G'] = '6', ['b'] = '6',
        ['T'] = '7',
        ['g'] = '9', ['q'] = '9',
    };

    private static readonly Regex Token = new(@"[0-9A-Za-z|!.,' ]+", RegexOptions.Compiled);

    public static OdometerResult Read(
        IEnumerable<OcrText> texts,
        int? digitCount = null,
        double? lastKnownKm = null,
        double? gpsKmSinceLast = null)
    {
        double? expected = lastKnownKm is not null && gpsKmSinceLast is not null
            ? Math.Round(lastKnownKm.Value + gpsKmSinceLast.Value)
            : null;
        // How far from "expected" we still accept with confidence
        double tolerance = Math.Max(20, (gpsKmSinceLast ?? 0) * 0.2);

        var raw = new List<(double value, double conf, int frame)>();
        var frames = new HashSet<int>();

        foreach (var t in texts)
        {
            frames.Add(t.Frame);
            foreach (var value in ExtractNumbers(t.Text, digitCount))
                raw.Add((value, t.Confidence, t.Frame));
        }

        int frameCount = Math.Max(1, frames.Count);

        var candidates = raw
            .GroupBy(r => r.value)
            .Select(g =>
            {
                var value = g.Key;
                var votes = g.Select(x => x.frame).Distinct().Count();
                var conf = g.Average(x => x.conf);
                var reasons = new List<string>();
                double score = conf * 0.4 + (double)votes / frameCount * 0.3;

                if (lastKnownKm is not null && value < lastKnownKm.Value)
                {
                    score = -1; reasons.Add("lower than last reading");
                }
                else if (expected is not null)
                {
                    var diff = Math.Abs(value - expected.Value);
                    var closeness = Math.Max(0, 1 - diff / (tolerance * 3));
                    score += closeness * 0.3;
                    reasons.Add(diff <= tolerance ? "matches expected" : $"{diff:0} km from expected");
                }
                else
                {
                    score += 0.15; // nothing to compare with
                }
                return new OdometerCandidate(value, votes, Math.Round(conf, 2), Math.Round(score, 3), string.Join("; ", reasons));
            })
            .Where(c => c.Score >= 0)
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Votes)
            .ToList();

        if (candidates.Count == 0)
            return new OdometerResult(null, OcrConfidenceLevel.None, expected, candidates,
                "Could not read the odometer. Please move closer, avoid glare and try again, or type the reading.");

        var best = candidates[0];
        var agreement = (double)best.Votes / frameCount;
        var withinExpected = expected is null || Math.Abs(best.ValueKm - expected.Value) <= tolerance;
        var clearWinner = candidates.Count == 1 || best.Score - candidates[1].Score > 0.1;

        OcrConfidenceLevel level;
        if (withinExpected && agreement >= 0.6 && best.AvgConfidence >= 0.8 && clearWinner)
            level = OcrConfidenceLevel.High;
        else if (withinExpected && agreement >= 0.4 && best.AvgConfidence >= 0.5)
            level = OcrConfidenceLevel.Medium;
        else
            level = OcrConfidenceLevel.Low;

        var msg = level switch
        {
            OcrConfidenceLevel.High => "Reading looks correct. Please confirm.",
            OcrConfidenceLevel.Medium => "Please check the highlighted reading before confirming.",
            _ => expected is not null && !withinExpected
                ? $"Reading {best.ValueKm:0} is far from the expected ~{expected:0} km. Please check carefully or retake the photo."
                : "Low confidence. Please check the reading or retake the photo."
        };

        return new OdometerResult(best.ValueKm, level, expected, candidates, msg);
    }

    /// <summary>Whole-km numbers found in one OCR string, after cleaning.</summary>
    public static IEnumerable<double> ExtractNumbers(string text, int? digitCount)
    {
        // speed, trip meter, range, average, clock, temperature, fuel economy: never the odometer
        if (Regex.IsMatch(text, @"(?i)(km\s*/\s*h|kmh|mph|km/l|l/100|/h|trip|range|avg|ave|dte|fuel|temp|°|%|:|eco)")) yield break;
        text = Regex.Replace(text, @"(?i)(odometer|odo|total|kms|km|miles|mi)", " ");
        foreach (Match m in Token.Matches(text))
        {
            var word = m.Value.Trim();
            if (word.Length == 0) continue;

            // Only fix letters in words that are mostly digits already (avoid turning "ODO" into "000")
            var digits = word.Count(char.IsDigit);
            var letters = word.Count(char.IsLetter);
            if (digits == 0 || letters > digits) continue;

            // Trip meter: a decimal part like 123.4 / 123,4 → skip
            if (Regex.IsMatch(word, @"\d[.,]\d{1}$")) continue;

            var sb = new StringBuilder();
            foreach (var ch in word)
            {
                if (char.IsDigit(ch)) sb.Append(ch);
                else if (Confusions.TryGetValue(ch, out var fixedCh)) sb.Append(fixedCh);
                // spaces, thousands separators and apostrophes (e.g. 84 312 / 84,312 / 84'312) are dropped
            }

            var s = sb.ToString();
            if (s.Length < 3 || s.Length > 7) continue;
            if (digitCount is int n && s.Length != n && s.TrimStart('0').Length > n) continue;
            if (digitCount is int n2 && s.Length < n2 - 2) continue; // too short to be this odometer

            if (double.TryParse(s, out var value)) yield return value;
        }
    }
}
