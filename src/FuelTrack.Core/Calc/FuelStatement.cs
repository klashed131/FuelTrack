namespace FuelTrack.Core.Calc;

// v0.14.0 (agreed with Faraz Moula, 24 Dec 2026): odometer-based fuel statement for staff cars.
//   Rule: work driving must be recorded in the app. Odometer km − recorded work km = personal km.
//   Personal km × the car's consumption − the employee's own fuel − what was already settled = what the employee owes Tarahum.
//   Check: all fuel bought (card + own) can't be more than the driving needed plus one tank; anything above that is
//   "fuel not explained by km" and goes to review (never charged on a guess). Tolerance: 3 L or 5 %, whichever is bigger.
// (c) 2026 Faraz Moula. All rights reserved.

public record FuelStatementInput(
    DateTime StartUtc,          // when the statement starts (go-live of the new rules or the car's first reading after it)
    double? StartOdometerKm,    // first odometer reading on or after StartUtc
    double? LatestOdometerKm,   // latest odometer reading (trip or fill)
    DateTime? LatestUtc,
    double WorkKm,              // recorded work trips since StartUtc
    double LPer100Km,
    string RateSource,          // "measured" | "full tank" | "provisional"
    double CardLitres,          // Tarahum card fuel since StartUtc
    double OwnLitres,           // own-pocket fuel since StartUtc (bills uploaded)
    double SettledLitres,       // paid back already (top-up reductions)
    double TankLitres,
    decimal PricePerLitre);

public record FuelStatementResult(
    bool Started,
    double DrivenKm, double WorkKm, double PersonalKm,
    double WorkLitres, double PersonalLitres,
    double CardLitres, double OwnLitres, double SettledLitres,
    double OwedLitres, decimal OwedAed,       // what the employee still owes Tarahum (0 when settled)
    double CreditLitres,                      // own fuel not used yet (at most one tank)
    double UnexplainedLitres, double ToleranceLitres, bool NeedsReview,
    double LPer100Km, string RateSource, decimal PricePerLitre, double TankLitres,
    string Status);                           // NotStarted | Settled | Owes | Review

public static class FuelStatement
{
    public const double TolLitres = 3, TolPct = 5;

    public static FuelStatementResult Compute(FuelStatementInput x)
    {
        var rate = x.LPer100Km > 1 ? x.LPer100Km : 9;
        var tank = x.TankLitres > 5 ? x.TankLitres : 60;
        if (x.StartOdometerKm is not double a || x.LatestOdometerKm is not double b || b < a)
            return new FuelStatementResult(false, 0, 0, 0, 0, 0, Math.Round(x.CardLitres, 1), Math.Round(x.OwnLitres, 1), Math.Round(x.SettledLitres, 1),
                0, 0, 0, 0, TolLitres, false, Math.Round(rate, 1), x.RateSource, x.PricePerLitre, Math.Round(tank, 1), "NotStarted");

        var driven = b - a;
        var work = Math.Min(x.WorkKm, driven);                 // work can't be more than the odometer moved
        var personal = Math.Max(0, driven - work);
        var workL = work * rate / 100;
        var personalL = personal * rate / 100;

        var balance = personalL - x.OwnLitres - x.SettledLitres;   // + owes, − own fuel not used yet
        var owed = Math.Max(0, balance);
        var credit = Math.Min(tank, Math.Max(0, -balance));

        var needed = workL + personalL;
        var tol = Math.Max(TolLitres, needed * TolPct / 100);
        var unexplained = Math.Max(0, x.CardLitres + x.OwnLitres - needed - tank);
        var review = unexplained > tol;

        var owedL = Math.Round(owed, 1);
        var status = review ? "Review" : owedL > 0.5 ? "Owes" : "Settled";
        return new FuelStatementResult(true, Math.Round(driven, 1), Math.Round(work, 1), Math.Round(personal, 1),
            Math.Round(workL, 1), Math.Round(personalL, 1), Math.Round(x.CardLitres, 1), Math.Round(x.OwnLitres, 1), Math.Round(x.SettledLitres, 1),
            owedL, Math.Round((decimal)owed * x.PricePerLitre, 2), Math.Round(credit, 1),
            Math.Round(unexplained, 1), Math.Round(tol, 1), review, Math.Round(rate, 1), x.RateSource, x.PricePerLitre, Math.Round(tank, 1), status);
    }
}
