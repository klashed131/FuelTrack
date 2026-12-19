using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Ocr;
using FuelTrack.Core.Prices;
using FuelTrack.Core.Reports;
using FuelTrack.Core.Rules;

// Dependency-free self-test: run with `dotnet run --project tests/FuelTrack.Core.Tests`
int pass = 0, fail = 0;
void Check(string name, bool ok, string? detail = null)
{
    if (ok) { pass++; Console.WriteLine($"  ✔ {name}"); }
    else { fail++; Console.WriteLine($"  ✘ {name} {detail}"); }
}
var s = new RuleSettings();

Console.WriteLine("GPS distance");
{
    // Dubai: DIFC → Dubai Mall area, roughly 3 km in straight-line steps
    var t0 = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);
    var pts = new List<TrackPoint>();
    for (int i = 0; i <= 30; i++)
        pts.Add(new TrackPoint(t0.AddSeconds(i * 15), 25.2130 - i * 0.0009, 55.2790 - i * 0.0003, 8));
    // parked jitter at the end (should add ~0 km)
    for (int i = 1; i <= 40; i++)
        pts.Add(new TrackPoint(t0.AddSeconds(450 + i * 15), 25.1860 + (i % 2) * 0.00004, 55.2700, 10));
    // one wild GPS jump (should be rejected)
    pts.Add(new TrackPoint(t0.AddSeconds(452), 25.30, 55.40, 8));
    var a = GeoMath.AnalyseTrack(pts);
    var straight = GeoMath.HaversineKm(25.2130, 55.2790, 25.1860, 55.2700);
    Check($"track ≈ straight line ({a.DistanceKm} vs {straight:0.00} km)", Math.Abs(a.DistanceKm - straight) < 0.15);
    Check("wild jump rejected", a.PointsRejected >= 1);
    Check("no gap reported", a.GapMinutes == 0);

    // GPS switched off for 10 min while driving 8 km
    var gap = new List<TrackPoint> { new(t0, 25.20, 55.27, 5), new(t0.AddMinutes(10), 25.27, 55.30, 5) };
    var g = GeoMath.AnalyseTrack(gap);
    Check($"gap detected ({g.GapMinutes} min)", g.GapMinutes >= 9.9);
}

// ---------------------------------------------------------------- speed
{
    var t0 = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    var sp = new List<(DateTime, double?, double?)>();
    for (int i = 0; i < 60; i++) sp.Add((t0.AddSeconds(i * 5), i < 30 ? 100.0 : 150.0, 8.0)); // 2.5 min at 100, 2.5 min at 150
    sp.Add((t0.AddSeconds(301), 240.0, 8.0));   // single GPS spike: must not count as top speed
    sp.Add((t0.AddSeconds(306), 0.0, 8.0));
    var st = GeoMath.Speeds(sp, 140);
    Check($"top speed ignores one-point spike ({st.MaxKmh})", st.MaxKmh == 150);
    Check($"average while moving ({st.AvgMovingKmh})", st.AvgMovingKmh is > 120 and < 130);
    Check($"time above 140 ≈ 2.4 min ({st.OverLimitMinutes})", st.OverLimitMinutes is > 2.2 and < 2.6);
}

Console.WriteLine("Distance decision & fuel");
{
    var d1 = FuelCalculator.DecideDistance(41.2, 42, 15);
    Check("odometer wins when both agree", d1.FinalKm == 42 && d1.Source == DistanceSource.Odometer && !d1.Mismatch);
    var d2 = FuelCalculator.DecideDistance(30, 42, 15);
    Check($"mismatch flagged ({d2.DifferencePct}%)", d2.Mismatch);
    var d3 = FuelCalculator.DecideDistance(3.2, 4, 15);
    Check("short trip: 1 km rounding not flagged", !d3.Mismatch);
    var d5 = FuelCalculator.DecideDistance(10, 12.5, 15);
    Check("2.5 km difference on a short trip (25%) → not flagged", !d5.Mismatch);
    var d4 = FuelCalculator.DecideDistance(12.5, null, 15);
    Check("GPS used when no odometer", d4.FinalKm == 12.5 && d4.Source == DistanceSource.Gps);

    var car = new Vehicle { RatedLPer100Km = 8, CityFactor = 1.15 };
    var l = FuelCalculator.EffectiveLPer100Km(car);
    var est = FuelCalculator.Estimate(42, l, 3.16m);
    Check($"42 km @ {l} L/100 → {est.Litres} L = {est.CostAed} AED", est.Litres == 3.86 && est.CostAed == 12.20m);

    var fills = new[]
    {
        new FullTankFill(DateTime.UtcNow, 10000, 50, true),
        new FullTankFill(DateTime.UtcNow, 10300, 20, false),
        new FullTankFill(DateTime.UtcNow, 10600, 28, true),  // 48 L over 600 km = 8.0
        new FullTankFill(DateTime.UtcNow, 11100, 45, true),  // 45 L over 500 km = 9.0
    };
    var learned = FuelCalculator.LearnConsumption(fills);
    Check($"learned consumption = {learned} L/100 km", learned == 8.5);

    // v0.12: a fill with no odometer reading between two full tanks still counts (it was skipped before)
    var t = new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);
    var withBlank = new[]
    {
        new FullTankFill(t, 20000, 50, true),
        new FullTankFill(t.AddDays(3), 0, 20, false),        // no odometer typed
        new FullTankFill(t.AddDays(6), 20500, 30, true),     // 20 + 30 = 50 L over 500 km = 10.0
    };
    var l2 = FuelCalculator.LearnConsumption(withBlank);
    Check($"fill without odometer counted ({l2} L/100 km)", l2 == 10.0);
}

Console.WriteLine("Odometer reading");
{
    // Clean read, 5 frames, trip meter and range also visible in the box
    var frames = Enumerable.Range(0, 5).SelectMany(f => new[]
    {
        new OcrText("084354", 0.93, f),
        new OcrText("TRIP A 312.4", 0.9, f),
        new OcrText("RANGE 420 km", 0.85, f),
    }).ToList();
    var r1 = OdometerReader.Read(frames, digitCount: 6, lastKnownKm: 84312, gpsKmSinceLast: 41.6);
    Check($"picks odometer {r1.ValueKm}, ignores trip & range → {r1.Confidence}", r1.ValueKm == 84354 && r1.Confidence == OcrConfidenceLevel.High);

    // OCR confusions: O→0, S→5, B→8
    var r2 = OdometerReader.Read(new[] { new OcrText("O84S5B", 0.7, 0), new OcrText("084358", 0.8, 1), new OcrText("O84358", 0.75, 2) },
        digitCount: 6, lastKnownKm: 84312, gpsKmSinceLast: 44);
    Check($"fixes O/S/B confusions → {r2.ValueKm}", r2.ValueKm == 84358);

    // Lower than last reading must never be chosen
    var r3 = OdometerReader.Read(new[] { new OcrText("84112", 0.95, 0), new OcrText("84112", 0.95, 1) },
        digitCount: 6, lastKnownKm: 84312, gpsKmSinceLast: 40);
    Check("rejects reading lower than last", r3.ValueKm is null && r3.Confidence == OcrConfidenceLevel.None);

    // Misread far from expected → low confidence, staff must check
    var r4 = OdometerReader.Read(new[] { new OcrText("89354", 0.9, 0), new OcrText("89354", 0.9, 1) },
        digitCount: 6, lastKnownKm: 84312, gpsKmSinceLast: 40);
    Check($"far from expected → {r4.Confidence}: \"{r4.Message}\"", r4.Confidence == OcrConfidenceLevel.Low);

    // Spaced thousands "84 354"
    var r5 = OdometerReader.Read(new[] { new OcrText("84 354 km", 0.88, 0), new OcrText("84354", 0.9, 1), new OcrText("84354", 0.9, 2) },
        digitCount: 6, lastKnownKm: 84312, gpsKmSinceLast: 42);
    Check($"handles spaced digits → {r5.ValueKm}", r5.ValueKm == 84354);

    // First use of a car: nothing to compare with
    var r6 = OdometerReader.Read(new[] { new OcrText("123456", 0.95, 0), new OcrText("123456", 0.94, 1) }, digitCount: 6);
    Check($"first reading without history → {r6.ValueKm} ({r6.Confidence})", r6.ValueKm == 123456 && r6.Confidence >= OcrConfidenceLevel.Medium);
}

Console.WriteLine("Flags");
{
    var car = new Vehicle { TankCapacityLitres = 60, FuelGrade = FuelGrade.Special95 };
    var rc = new FuelReceipt { Litres = 75, PricePerLitre = 3.28m, TotalAed = 246m, FuelGrade = FuelGrade.Super98 };
    var f = FlagRules.CheckReceipt(new ReceiptCheckInput(rc, car, 3.28m, false, 0), s);
    Check("over tank capacity", f.Any(x => x.Code == FlagCode.OverTankCapacity));
    Check("higher grade = note only (Info)", f.Any(x => x.Code == FlagCode.FuelGradeMismatch && x.Severity == FlagSeverity.Info));
    var cheaper = FlagRules.CheckReceipt(new ReceiptCheckInput(new FuelReceipt { Litres = 30, PricePerLitre = 3.09m, TotalAed = 92.7m, FuelGrade = FuelGrade.EPlus91 }, car, 3.09m, false, 3), s);
    Check("cheaper grade, normal bill → no findings at all", cheaper.Count == 0);
    var small = FlagRules.CheckReceipt(new ReceiptCheckInput(new FuelReceipt { Litres = 6, PricePerLitre = 3.16m, TotalAed = 18.96m }, car, 3.16m, false, 0), s);
    Check("small 6 L top-off with no trips → not flagged", small.Count == 0);
    var oldPrice = FlagRules.CheckReceipt(new ReceiptCheckInput(new FuelReceipt { Litres = 40, PricePerLitre = 4.04m, TotalAed = 161.6m }, car, 3.16m, false, 2, 4.04m), s);
    Check("1st-of-month bill at last month's price → accepted", !oldPrice.Any(x => x.Code == FlagCode.PriceMismatch));
    Check("no trips around fill", f.Any(x => x.Code == FlagCode.NoTripsAroundFill));
    Check("price ok not flagged", !f.Any(x => x.Code == FlagCode.PriceMismatch));

    // Saturday 10:00 UAE = 06:00 UTC
    var trip = new Trip { StartUtc = new DateTime(2026, 12, 12, 6, 0, 0, DateTimeKind.Utc), GpsGapMinutes = 7, StartOdometerKm = 84000, Status = TripStatus.AutoEnded };
    var tf = FlagRules.CheckTrip(new TripCheckInput(trip, false, null, 84312, false, true, OcrConfidenceLevel.High), s);
    Check("weekend trip", tf.Any(x => x.Code == FlagCode.WeekendTrip));
    Check("odometer went backwards", tf.Any(x => x.Code == FlagCode.OdometerWentBackwards));
    Check("short GPS gap with no distance problem → not flagged", !tf.Any(x => x.Code == FlagCode.GpsGap));
    Check("auto-ended = note only; hand-typed reading alone → not flagged",
        tf.Any(x => x.Code == FlagCode.TripAutoEnded && x.Severity == FlagSeverity.Info) && !tf.Any(x => x.Code == FlagCode.OdometerEdited));

    var mm = new Trip { StartUtc = new DateTime(2026, 12, 9, 6, 0, 0, DateTimeKind.Utc), OdometerDistanceKm = 88, GpsDistanceKm = 61, GpsGapMinutes = 9 };
    var mf = FlagRules.CheckTrip(new TripCheckInput(mm, true, 30.7, null, false, true, OcrConfidenceLevel.Low), s);
    var msg = mf.Single(x => x.Code == FlagCode.OdometerGpsMismatch).Message;
    Check($"one clear mismatch finding with reasons: \"{msg}\"", mf.Count(x => x.Severity >= FlagSeverity.Warning) == 1 && msg.Contains("typed by hand") && msg.Contains("GPS was off"));
}

Console.WriteLine("Top-up justification");
{
    var ok = TopUpJustifier.Build(new TopUpInput("Ahmed K.", "4417", 500, new DateTime(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc),
        1500, 1486, 486, 153.8, 4, 23, 1612, 145, 458.2m, 0), s);
    Check($"within limits ({ok.VariancePct}%)", !ok.RequiresJustification);
    Console.WriteLine("\n" + Indent(ok.SummaryText) + "\n");

    var bad = TopUpJustifier.Build(new TopUpInput("Sara M.", "2290", 500, DateTime.UtcNow.AddDays(-10),
        1000, 760, 260, 82, 2, 6, 310, 28.5, 90m, 2), s);
    Check("over-spend + early + flags → justification", bad.RequiresJustification && bad.OverExpected && bad.IsEarly);
    var minor = TopUpJustifier.Build(new TopUpInput("Priya N.", "1111", 500, DateTime.UtcNow.AddDays(-20),
        500, 470, 130, 41, 2, 5, 140, 12.5, 90m, 0), s);
    Check($"+44% but only 40 AED over → no justification needed ({minor.VariancePct}%)", !minor.RequiresJustification);
    Console.WriteLine("\n" + Indent(bad.SummaryText) + "\n");
}

Console.WriteLine("Driver summary");
{
    var sum = DriverSummary.Build(new DriverPeriodStats("Ahmed K.", "December 2026", 23, 1612, 145, 458.2m, 4, 153.8, 486m, 500m,
        46, 3, 8, 8.4, new List<(FlagCode, FlagSeverity, string)> { (FlagCode.WeekendTrip, FlagSeverity.Info, "Trip on a weekend") }), 15, 30, 25);
    Check($"status = {sum.Status}", sum.Status == "All clear");
    Console.WriteLine("\n" + Indent(sum.Text) + "\n");
}

Console.WriteLine("Fuel price parser");
{
    const string news = "<p>The new rates will apply from December 1, 2026: Super 98 petrol will cost Dh3.28 per litre, compared to Dh4.16 in November. " +
                        "Special 95 petrol will cost Dh3.16 per litre, compared to the current rate of Dh4.04. E-Plus 91 will cost Dh3.09 a litre. Diesel: Dh4.24</p>";
    var p = FuelPriceParser.Parse(news);
    Check($"parsed {string.Join(", ", p.Select(kv => $"{kv.Key}={kv.Value}"))}",
        p[FuelGrade.Special95] == 3.16m && p[FuelGrade.Super98] == 3.28m && p[FuelGrade.EPlus91] == 3.09m && p[FuelGrade.Diesel] == 4.24m);
    var table = "<tr><td>Special 95</td><td>AED 3.16</td></tr><tr><td>Super 98</td><td>AED 3.28</td></tr><tr><td>E-Plus 91</td><td>AED 3.09</td></tr>";
    Check("parses table layout", FuelPriceParser.IsComplete(FuelPriceParser.Parse(table)));
}

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

static string Indent(string t) => string.Join("\n", t.Split('\n').Select(l => "      " + l));
