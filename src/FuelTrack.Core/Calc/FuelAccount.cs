namespace FuelTrack.Core.Calc;

/// <summary>A fuel event for the account: a card fill (+ litres) or a work trip (− litres).</summary>
public record FuelEvent(DateTime Utc, double Litres, decimal Aed, double Km, bool IsFill);

public record FuelAccountResult(
    double TankLitres,
    double LPer100Km,
    double FullTankRangeKm,
    double InCarLitres,          // Tarahum fuel still in the car now (0 .. tank size)
    double WorkKmLeft,           // work km that fuel still covers
    double FilledLitres,         // card fuel added in the period
    double WorkLitres,           // fuel the work trips used in the period
    double WorkKm,
    double NonWorkLitres,        // card fuel that can't still be in the tank and wasn't used for work = personal use
    decimal NonWorkAed,
    double OwedLitres,           // work trips that ran on the employee's own fuel (no Tarahum fuel left)
    decimal AvgPriceAed,
    DateTime? LastFillUtc);

/// <summary>
/// Fuel account per car ("fuel wallet"): every litre bought with the Tarahum card goes into the car's tank,
/// every work trip takes out the litres it needed (distance × the car's consumption). The car can only hold one tank,
/// so card fuel above a full tank that the work trips did not use must have been used for other driving.
/// This replaces comparing a month's bills with a month's trips, which is wrong when a full tank lasts several weeks.
/// </summary>
public static class FuelAccount
{
    /// <param name="tolerancePct">Allowance for estimates (consumption, gauge, rounding) before fuel counts as non-work.</param>
    public static FuelAccountResult Compute(IEnumerable<FuelEvent> events, double tankLitres, double lPer100Km,
        DateTime? periodFromUtc = null, double tolerancePct = 10)
    {
        tankLitres = tankLitres > 5 ? tankLitres : 60;
        lPer100Km = lPer100Km > 1 ? lPer100Km : 9;
        var cap = tankLitres * (1 + tolerancePct / 100);
        double balance = 0, filled = 0, work = 0, workKm = 0, nonWork = 0, owed = 0;
        decimal nonWorkAed = 0, spent = 0;
        double bought = 0;
        DateTime? lastFill = null;
        foreach (var e in events.OrderBy(e => e.Utc).ThenBy(e => e.IsFill ? 1 : 0))
        {
            var inPeriod = periodFromUtc is null || e.Utc >= periodFromUtc;
            if (e.IsFill)
            {
                lastFill = e.Utc;
                bought += e.Litres; spent += e.Aed;
                var price = e.Litres > 0 ? e.Aed / (decimal)e.Litres : 0;
                balance += e.Litres;
                if (inPeriod) filled += e.Litres;
                if (balance > cap)
                {
                    var extra = balance - tankLitres;
                    balance = tankLitres;
                    if (inPeriod) { nonWork += extra; nonWorkAed += (decimal)extra * price; }
                }
            }
            else
            {
                if (inPeriod) { work += e.Litres; workKm += e.Km; }
                balance -= e.Litres;
                if (balance < 0)
                {
                    if (inPeriod) owed += -balance;
                    balance = 0;
                }
            }
        }
        var avg = bought > 0 ? Math.Round(spent / (decimal)bought, 2) : 0;
        balance = Math.Min(balance, tankLitres);
        return new FuelAccountResult(
            Math.Round(tankLitres, 1), Math.Round(lPer100Km, 1), Math.Round(tankLitres / lPer100Km * 100, 0),
            Math.Round(balance, 1), Math.Round(balance / lPer100Km * 100, 0),
            Math.Round(filled, 1), Math.Round(work, 1), Math.Round(workKm, 1),
            Math.Round(nonWork, 1), Math.Round(nonWorkAed, 2), Math.Round(owed, 1), avg, lastFill);
    }
}
