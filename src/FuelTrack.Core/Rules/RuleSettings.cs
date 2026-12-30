namespace FuelTrack.Core.Rules;

/// <summary>All thresholds the admin can change from the dashboard. Stored as JSON in AppSettings.</summary>
public record RuleSettings
{
    /// <summary>Odometer km vs GPS km allowed difference before flagging (%).</summary>
    public double OdometerGpsTolerancePct { get; init; } = 15;
    /// <summary>Card spend vs expected fuel cost allowed difference before justification is required (%).</summary>
    public double SpendVarianceThresholdPct { get; init; } = 15;
    /// <summary>Minutes without movement before the "end trip?" alert.</summary>
    public int IdleAlertMinutes { get; init; } = 5;
    /// <summary>A gap in GPS points longer than this while the car moved counts as a GPS gap.</summary>
    public int GpsGapMinutes { get; init; } = 3;
    /// <summary>Distance driven vs expected road route before flagging a detour (%).</summary>
    public double RouteDetourPct { get; init; } = 30;
    public TimeOnly WorkDayStart { get; init; } = new(7, 0);
    public TimeOnly WorkDayEnd { get; init; } = new(19, 0);
    /// <summary>UAE weekend by default.</summary>
    public DayOfWeek[] WeekendDays { get; init; } = { DayOfWeek.Saturday, DayOfWeek.Sunday };
    /// <summary>Local time offset for work-hour checks (UAE = +4).</summary>
    public double UtcOffsetHours { get; init; } = 4;
    /// <summary>Allowed difference between receipt price/litre and official price (AED).</summary>
    public decimal PriceToleranceAed { get; init; } = 0.03m;
    /// <summary>Share of odometer readings edited by hand in a month before flagging (%).</summary>
    public double FrequentEditPct { get; init; } = 30;
    /// <summary>Learned consumption this much above rated (×CityFactor) flags the car (%).</summary>
    public double ConsumptionAbovePct { get; init; } = 25;
    /// <summary>If the card should still hold more than this share of the last top-up, a new request is "early" (%).</summary>
    public double EarlyTopUpRemainingPct { get; init; } = 25;
    /// <summary>Ignore money differences smaller than this, even if the % is high (AED).</summary>
    public decimal MinVarianceAed { get; init; } = 50m;
    /// <summary>Fuel account: card fuel may exceed one tank by this much before it counts as non-work use (%).</summary>
    public double FuelAccountTolerancePct { get; init; } = 10;
    /// <summary>Odometer vs GPS differences smaller than this are never flagged (km).</summary>
    public double MinOdometerGapKm { get; init; } = 3;
    /// <summary>Fills smaller than this are not checked for "no trips around fill" (litres).</summary>
    public double MinFillLitresToCheck { get; init; } = 10;
    /// <summary>Speed shown as "above limit" in trip reports (km/h). UAE highways are mostly 120–140.</summary>
    public double SpeedLimitKmh { get; init; } = 140;
    /// <summary>Tell the employee's manager every time new trips/bills arrive from a phone.</summary>
    public bool NotifyManagersOnSync { get; init; } = true;
    /// <summary>Tarahum office location: trips to/from home are measured against the route back to here.</summary>
    public double OfficeLat { get; init; } = 25.2321436;
    public double OfficeLng { get; init; } = 55.5612512;
    /// <summary>v0.17.27 (agreed 28 Dec 2026): the primary vehicle inspector does all vehicle work (care, papers, costs, ENOC, fines);
    /// the secondary inspector only confirms; the head of supervisors oversees all supervisors.</summary>
    public Guid? PrimaryInspectorId { get; init; }
    /// <summary>v0.17.28 (asked 28 Dec 2026): a donor not reached by this time (Dubai) is late. Was 11:30; changeable in Settings.</summary>
    public string FleetLateAt { get; init; } = "13:30";
    public Guid? SecondInspectorId { get; init; }
    public Guid? HeadSupervisorId { get; init; }
    /// <summary>v0.17.31 (agreed 28 Dec 2026): who receives the collected items at the warehouse (reminders go to them), and a backup.</summary>
    public Guid? WarehouseReceiverId { get; init; }
    public Guid? WarehouseBackupId { get; init; }
    /// <summary>v0.17.32 (agreed 28 Dec 2026): someone acting for a person on leave (e.g. Farid for Majid): he gets that person's
    /// tasks, reminders, team view and KPIs for the dates; the person on leave is not scored for those days.</summary>
    public List<ActingRow> Acting { get; init; } = new();
    /// <summary>Who acts for this person on that day (null = nobody).</summary>
    public Guid? ActingFor(Guid? id, DateOnly day) => id is Guid g ? Acting.FirstOrDefault(a => a.ForId == g && a.From <= day && a.To >= day)?.EmployeeId : null;
    /// <summary>The head of supervisors today: the person acting for him while he is on leave, otherwise the head.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? HeadNow => ActingFor(HeadSupervisorId, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4))) ?? HeadSupervisorId;
    /// <summary>The head and whoever acts for him today (both may see the team).</summary>
    public bool IsHeadNow(Guid id) => id == HeadNow || id == HeadSupervisorId;
    /// <summary>v0.17.21: a car or van within this distance of the office is "at the office" (metres).</summary>
    public double OfficeRadiusM { get; init; } = 500;
    /// <summary>v0.17.21: the Google Maps link of the office; the server reads the location from it.</summary>
    public string? OfficeMapLink { get; init; } = "https://maps.app.goo.gl/ugA356eGmAncZoaz6";
    /// <summary>The link the saved location was read from (when it differs from OfficeMapLink, it is read again).</summary>
    public string? OfficeLinkResolved { get; init; }
    /// <summary>True when (lat, lng) is within the office radius.</summary>
    public bool AtOffice(double? lat, double? lng) => lat is double a && lng is double b && FuelTrack.Core.Calc.GeoMath.HaversineKm(a, b, OfficeLat, OfficeLng) * 1000 <= OfficeRadiusM;
    /// <summary>A stop at least this long at one place counts as a work visit (minutes).</summary>
    public int WorkVisitMinutes { get; init; } = 10;
    /// <summary>Bills ÷ odometer km over at least this distance give the car's measured consumption (km).</summary>
    public double MinKmToMeasure { get; init; } = 500;
    /// <summary>v0.12 (point 32): one UAE driving factor for every car (city traffic + A/C), applied to the maker's official
    /// combined figure. Written into the policy; changing it re-calculates the trips.</summary>
    public double UaeDrivingFactor { get; init; } = 1.20;
        /// <summary>Server addresses the app tries in order (office LAN first, then internet).</summary>
    public string[] ServerAddresses { get; init; } = { "http://fueltrack-server.local:5080" };
}

/// <summary>v0.17.32: EmployeeId acts for ForId (on leave) from From to To (inclusive).</summary>
public record ActingRow(Guid EmployeeId, Guid ForId, DateOnly From, DateOnly To, string? Note = null);
