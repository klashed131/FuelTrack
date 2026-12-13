using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Rules;

namespace FuelTrack.Core.Reports;

public record TopUpInput(
    string EmployeeName,
    string CardLast4,
    decimal LastTopUpAed,
    DateTime? LastTopUpUtc,
    decimal AllTimeTopUpsAed,
    decimal AllTimeReceiptsAed,
    decimal ReceiptsSinceAed,
    double ReceiptsSinceLitres,
    int ReceiptsSinceCount,
    int TripsSinceCount,
    double TripsSinceKm,
    double ExpectedLitres,
    decimal ExpectedCostAed,
    int OpenFlags,
    FuelAccountResult? Account = null);

public record TopUpJustification(
    double? VariancePct,
    decimal EstimatedCardBalanceAed,
    bool IsEarly,
    bool OverExpected,
    bool RequiresJustification,
    string Verdict,
    string SummaryText,
    List<string> Reasons);

/// <summary>
/// Builds the automatic justification shown on a top-up request:
/// money spent (receipts) vs. fuel the logged trips should have used.
/// </summary>
public static class TopUpJustifier
{
    public static TopUpJustification Build(TopUpInput x, RuleSettings s)
    {
        double? variance = x.ExpectedCostAed > 0
            ? Math.Round((double)((x.ReceiptsSinceAed - x.ExpectedCostAed) / x.ExpectedCostAed * 100), 1)
            : null;

        var balance = Math.Max(0, x.AllTimeTopUpsAed - x.AllTimeReceiptsAed);
        var isEarly = x.LastTopUpAed > 0 &&
                      balance > x.LastTopUpAed * (decimal)(s.EarlyTopUpRemainingPct / 100);
        var extraAed = x.ReceiptsSinceAed - x.ExpectedCostAed;
        // Both the % and the amount must be meaningful — small differences are never a reason to block
        var over = variance is double v && v > s.SpendVarianceThresholdPct && extraAed > s.MinVarianceAed;
        isEarly = isEarly && balance > s.MinVarianceAed;
        var noTrips = x.TripsSinceCount == 0 && x.ReceiptsSinceAed > s.MinVarianceAed;
        if (x.Account is { } acc)
        {
            // Fuel account replaces bills-vs-trips: fuel still in the tank is not overspending
            extraAed = acc.NonWorkAed;
            variance = acc.FilledLitres > 0 ? Math.Round(acc.NonWorkLitres / acc.FilledLitres * 100, 1) : null;
            over = acc.NonWorkAed > s.MinVarianceAed;
            noTrips = false;
        }

        var reasons = new List<string>();
        if (over && x.Account is { } a1)
            reasons.Add($"About {a1.NonWorkLitres:0.#} L of card fuel (≈ {a1.NonWorkAed:0} AED) since the last top-up seems to have been used for non-work driving: the car holds {a1.TankLitres:0} L and work trips used about {a1.WorkLitres:0.#} L (estimate).");
        else if (over) reasons.Add($"Fuel bought is {extraAed:0} AED ({variance:0}%) more than the logged trips need (limit {s.SpendVarianceThresholdPct:0}%).");
        if (noTrips) reasons.Add($"{x.ReceiptsSinceAed:0} AED of fuel was bought but no trips were logged in this period.");
        if (isEarly) reasons.Add($"The card should still have about {balance:0} AED left from the last top-up.");
        if (x.OpenFlags > 0) reasons.Add($"{x.OpenFlags} open finding{(x.OpenFlags == 1 ? "" : "s")} on trips or bills still need an explanation.");

        var requires = reasons.Count > 0;
        var verdict = requires ? "Justification required before approval" : "Within limits — ready for approval";

        var sb = new StringBuilder();
        sb.AppendLine($"{x.EmployeeName} — Card ••{x.CardLast4} — Top-up request");
        sb.AppendLine(x.LastTopUpUtc is DateTime d
            ? $"Last top-up: {x.LastTopUpAed:0} AED on {d.AddHours(s.UtcOffsetHours):d MMM yyyy}"
            : "Last top-up: none recorded");
        sb.AppendLine($"Receipts submitted: {x.ReceiptsSinceAed:0.00} AED ({x.ReceiptsSinceCount} bills, {x.ReceiptsSinceLitres:0.#} L)");
        sb.AppendLine($"Trips logged: {x.TripsSinceCount} trips, {x.TripsSinceKm:0.#} km → expected {x.ExpectedLitres:0.#} L ≈ {x.ExpectedCostAed:0.00} AED");
        if (x.Account is { } a2)
        {
            sb.AppendLine($"Estimated Tarahum fuel in the car: {a2.InCarLitres:0.#} L ≈ {a2.WorkKmLeft:0} km of work driving (full tank {a2.TankLitres:0} L ≈ {a2.FullTankRangeKm:0} km)");
            sb.AppendLine($"Estimated card fuel used for non-work driving: {a2.NonWorkLitres:0.#} L ≈ {a2.NonWorkAed:0.00} AED");
        }
        else
            sb.AppendLine(variance is null
                ? "Difference: cannot be calculated (no trip fuel expected)"
                : $"Difference: {(x.ReceiptsSinceAed - x.ExpectedCostAed):+0.00;-0.00} AED ({variance:+0;-0}%)");
        sb.AppendLine($"Estimated card balance: {balance:0.00} AED");
        sb.AppendLine($"Open findings: {x.OpenFlags}");
        sb.Append($"Result: {(requires ? "⚠ " : "✅ ")}{verdict}");
        foreach (var r in reasons) sb.Append($"\n • {r}");

        return new TopUpJustification(variance, balance, isEarly, over, requires, verdict, sb.ToString(), reasons);
    }
}
