namespace FuelTrack.Core.Calc;

/// <summary>
/// A fuel event for the account: a fill (+ litres) or driving (− litres).
/// <paramref name="IsPersonal"/>: on a fill, paid from the employee's own pocket (point 38); on driving, personal driving.
/// </summary>
public record FuelEvent(DateTime Utc, double Litres, decimal Aed, double Km, bool IsFill, bool IsPersonal = false);

public record FuelAccountResult(
    double TankLitres,
    double LPer100Km,
    double FullTankRangeKm,
    double InCarLitres,          // Tarahum fuel still in the car now (0 .. tank size)
    double WorkKmLeft,           // work km that fuel still covers
    double FilledLitres,         // card fuel added in the period
    double WorkLitres,           // fuel the work trips used in the period
    double WorkKm,
    double NonWorkLitres,        // Tarahum fuel used for non-work driving and not paid back yet (period)
    decimal NonWorkAed,
    double OwedLitres,           // work trips that ran on the employee's own fuel (no Tarahum fuel left)
    decimal AvgPriceAed,
    DateTime? LastFillUtc,
    // v0.12 (point 38): the employee's own fuel in the same car
    double PersonalInCarLitres = 0,
    double PersonalFilledLitres = 0,
    double PersonalUsedLitres = 0,
    double RepaidLitres = 0);

/// <summary>
/// Fuel account per car ("fuel wallet"): every litre bought with the Tarahum card goes into the car's tank, every work trip
/// takes out the litres it needed (distance × the car's figure). The car can only hold one tank, so card fuel above a full
/// tank that the work trips did not use must have been used for other driving.
/// v0.12 (point 38, agreed 19 Dec 2026): the tank holds two kinds of fuel. A bill paid from the employee's own pocket first
/// pays back Tarahum fuel that was used for non-work driving, and the rest is the employee's own fuel. Personal driving (and
/// fuel that disappeared above a full tank) uses the employee's own fuel first, and Tarahum's only when there is none left.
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
        double tarahum = 0, own = 0, filled = 0, work = 0, workKm = 0, nonWork = 0, owed = 0;
        double ownFilled = 0, ownUsed = 0, repaid = 0, debt = 0;
        decimal spent = 0;
        double bought = 0;
        DateTime? lastFill = null;

        // Tarahum fuel taken for non-work use (counted, and owed back until a personal bill pays it back)
        void NonWork(double litres, bool inPeriod)
        {
            if (litres <= 0) return;
            debt += litres;
            if (inPeriod) nonWork += litres;
        }

        foreach (var e in events.OrderBy(e => e.Utc).ThenBy(e => e.IsFill ? 1 : 0))
        {
            var inPeriod = periodFromUtc is null || e.Utc >= periodFromUtc;
            if (e.IsFill && !e.IsPersonal)
            {
                lastFill = e.Utc;
                bought += e.Litres; spent += e.Aed;
                tarahum += e.Litres;
                if (inPeriod) filled += e.Litres;
            }
            else if (e.IsFill)
            {
                // own pocket: first pays back Tarahum fuel used for non-work driving, the rest is the employee's fuel
                if (inPeriod) ownFilled += e.Litres;
                var back = Math.Min(e.Litres, debt);
                debt -= back; tarahum += back;
                if (inPeriod) repaid += back;
                own += e.Litres - back;
            }
            else if (!e.IsPersonal)
            {
                if (inPeriod) { work += e.Litres; workKm += e.Km; }
                tarahum -= e.Litres;
                if (tarahum < 0)
                {
                    if (inPeriod) owed += -tarahum;         // the work ran on the employee's own fuel
                    own = Math.Max(0, own + tarahum);
                    tarahum = 0;
                }
            }
            else
            {
                // personal driving: own fuel first, then Tarahum's
                var fromOwn = Math.Min(own, e.Litres);
                own -= fromOwn;
                if (inPeriod) ownUsed += fromOwn;
                var rest = e.Litres - fromOwn;
                var fromTarahum = Math.Min(tarahum, rest);
                tarahum -= fromTarahum;
                NonWork(fromTarahum, inPeriod);
            }

            // more fuel than one tank can hold: the difference was burned on driving that was not logged
            if (tarahum + own > cap)
            {
                var extra = tarahum + own - tankLitres;
                var fromOwn = Math.Min(own, extra);
                own -= fromOwn;
                var fromTarahum = Math.Min(tarahum, extra - fromOwn);
                tarahum -= fromTarahum;
                NonWork(fromTarahum, inPeriod);
            }
        }
        var avg = bought > 0 ? Math.Round(spent / (decimal)bought, 2) : 0;
        var net = Math.Max(0, nonWork - repaid);
        tarahum = Math.Min(tarahum, tankLitres);
        own = Math.Min(own, Math.Max(0, tankLitres - tarahum));
        return new FuelAccountResult(
            Math.Round(tankLitres, 1), Math.Round(lPer100Km, 1), Math.Round(tankLitres / lPer100Km * 100, 0),
            Math.Round(tarahum, 1), Math.Round(tarahum / lPer100Km * 100, 0),
            Math.Round(filled, 1), Math.Round(work, 1), Math.Round(workKm, 1),
            Math.Round(net, 1), Math.Round((decimal)net * avg, 2), Math.Round(owed, 1), avg, lastFill,
            Math.Round(own, 1), Math.Round(ownFilled, 1), Math.Round(ownUsed, 1), Math.Round(repaid, 1));
    }
}
