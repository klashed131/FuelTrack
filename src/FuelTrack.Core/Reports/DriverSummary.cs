using System.Text;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Reports;

public record DriverPeriodStats(
    string EmployeeName,
    string PeriodLabel,
    int Trips,
    double Km,
    double ExpectedLitres,
    decimal ExpectedCostAed,
    int Receipts,
    double ReceiptLitres,
    decimal ReceiptsAed,
    decimal TopUpsAed,
    int OdometerReadings,
    int OdometerEdits,
    double? CarRatedLPer100,
    double? CarLearnedLPer100,
    IReadOnlyList<(FlagCode Code, FlagSeverity Severity, string Message)> OpenFlags,
    FuelAccountResult? Account = null);

public record DriverSummaryResult(string Status, string Text, List<string> Cautions);

/// <summary>Writes the plain-language monthly summary for one driver (rule-based, no cloud AI).</summary>
public static class DriverSummary
{
    public static DriverSummaryResult Build(DriverPeriodStats s, double varianceThresholdPct, double frequentEditPct, double consumptionAbovePct, decimal minVarianceAed = 50m)
    {
        var cautions = new List<string>();

        double? variance = s.ExpectedCostAed > 0
            ? (double)((s.ReceiptsAed - s.ExpectedCostAed) / s.ExpectedCostAed * 100)
            : null;

        var extra = s.ReceiptsAed - s.ExpectedCostAed;
        if (s.Account is { } acc)
        {
            // Fuel account: a full tank can last weeks, so bills are not compared with one month's trips
            variance = null;
            if (acc.NonWorkLitres > 0 && acc.NonWorkAed > minVarianceAed / 2)
                cautions.Add($"About {acc.NonWorkLitres:0.#} L of card fuel (≈ {acc.NonWorkAed:0} AED) seems to have been used for non-work driving (estimate).");
        }
        else
        {
            if (variance is double v && v > varianceThresholdPct && extra > minVarianceAed)
                cautions.Add($"Spent {extra:0} AED ({v:0}%) more on fuel than the logged trips need.");
            if (s.Trips == 0 && s.ReceiptsAed > minVarianceAed)
                cautions.Add("Fuel was bought but no trips were logged.");
        }

        if (s.OdometerReadings >= 4)
        {
            var editPct = 100.0 * s.OdometerEdits / s.OdometerReadings;
            if (editPct >= frequentEditPct)
                cautions.Add($"{editPct:0}% of odometer readings were corrected by hand.");
        }

        if (s.CarRatedLPer100 is double rated && s.CarLearnedLPer100 is double learned &&
            learned > rated * (1 + consumptionAbovePct / 100))
            cautions.Add($"Car uses {learned:0.0} L/100 km vs. {rated:0.0} rated — check the car or the fill-ups.");

        var critical = s.OpenFlags.Count(f => f.Severity == FlagSeverity.Critical);
        var warnings = s.OpenFlags.Count(f => f.Severity == FlagSeverity.Warning);
        foreach (var grp in s.OpenFlags.Where(f => f.Severity != FlagSeverity.Info).GroupBy(f => f.Code))
            cautions.Add(grp.Count() == 1 ? grp.First().Message : $"{grp.Count()}× {Describe(grp.Key)}");

        var status = critical > 0 ? "Needs attention"
                   : cautions.Count > 0 || warnings > 0 ? "Review recommended"
                   : "All clear";

        var sb = new StringBuilder();
        sb.AppendLine($"{s.EmployeeName} — {s.PeriodLabel}");
        if (s.Trips == 0)
            sb.AppendLine("No work trips were logged in this period.");
        else
            sb.AppendLine($"Made {s.Trips} work trip{(s.Trips == 1 ? "" : "s")} covering {s.Km:0.#} km. " +
                          $"These should use about {s.ExpectedLitres:0.#} L of fuel (≈ {s.ExpectedCostAed:0.00} AED).");
        sb.AppendLine($"Submitted {s.Receipts} fuel bill{(s.Receipts == 1 ? "" : "s")}: {s.ReceiptLitres:0.#} L for {s.ReceiptsAed:0.00} AED. " +
                      $"Card top-ups in the period: {s.TopUpsAed:0} AED.");
        if (s.Account is { } a)
            sb.AppendLine($"Estimated Tarahum fuel in the car: {a.InCarLitres:0.#} L, enough for about {a.WorkKmLeft:0} km of work driving (a full {a.TankLitres:0} L tank covers about {a.FullTankRangeKm:0} km at {a.LPer100Km:0.#} L/100 km).");
        else if (variance is double vv)
            sb.AppendLine($"Fuel bought vs. trips: {(vv >= 0 ? "+" : "")}{vv:0}%.");
        sb.Append($"Status: {status}.");
        if (cautions.Count > 0)
        {
            sb.Append("\nNeeds attention:");
            foreach (var c in cautions) sb.Append($"\n • {c}");
        }

        return new DriverSummaryResult(status, sb.ToString(), cautions);
    }

    public static string Describe(FlagCode c) => c switch
    {
        FlagCode.OdometerGpsMismatch => "odometer and GPS distance did not match",
        FlagCode.OdometerWentBackwards => "odometer reading lower than before",
        FlagCode.GpsGap => "GPS gaps during trips",
        FlagCode.MockLocation => "fake GPS detected",
        FlagCode.RouteDetour => "trips longer than the expected route",
        FlagCode.DuplicateReceipt => "duplicate receipts",
        FlagCode.OverTankCapacity => "fills larger than the tank",
        FlagCode.FuelGradeMismatch => "wrong fuel grade bought",
        FlagCode.PriceMismatch => "receipt price differs from official price",
        FlagCode.NoTripsAroundFill => "fuel bought with no trips around it",
        FlagCode.ReceiptMathMismatch => "receipt totals that don't add up",
        _ => c.ToString()
    };
}
