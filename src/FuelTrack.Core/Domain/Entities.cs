namespace FuelTrack.Core.Domain;

/// <summary>
/// Base for records that the phone can create offline. The Id is generated on the phone (GUID),
/// so the same record can be uploaded many times and is stored only once.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public class Employee : Entity
{
    public string EmployeeNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Department { get; set; }
    /// <summary>Job position from HR (e.g. "Social Researcher").</summary>
    public string? JobTitle { get; set; }
    public UserRole Role { get; set; } = UserRole.Employee;
    /// <summary>Extra developer access (system settings) on top of the normal role, e.g. procurement manager + super user.</summary>
    public bool IsSuperUser { get; set; }
    public Guid? ManagerId { get; set; }
    public Employee? Manager { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>True for staff who drive for work and use the mobile app.</summary>
    public bool IsDriver { get; set; }
    public string PasswordHash { get; set; } = "";
    public bool MustChangePassword { get; set; } = true;
    /// <summary>Wrong passwords in a row. 5 locks the account for 15 minutes.</summary>
    public int FailedLogins { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    /// <summary>When the employee accepted the location-tracking notice in the app (null = not yet).</summary>
    public DateTime? LocationConsentUtc { get; set; }
    public string? LocationConsentVersion { get; set; }
    public List<Vehicle> Vehicles { get; set; } = new();
}

public class Vehicle : Entity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public string PlateNumber { get; set; } = "";
    public string Make { get; set; } = "";
    public string Model { get; set; } = "";
    public int? Year { get; set; }
    public FuelGrade FuelGrade { get; set; } = FuelGrade.Special95;
    public double TankCapacityLitres { get; set; } = 60;
    /// <summary>Manufacturer / combined rating in litres per 100 km.</summary>
    public double RatedLPer100Km { get; set; } = 8.0;
    /// <summary>Real consumption learned from full-tank to full-tank fills. Null until enough data.</summary>
    public double? LearnedLPer100Km { get; set; }
    /// <summary>Multiplier on the rated figure for city driving (UAE traffic + A/C). Default 1.15.</summary>
    public double CityFactor { get; set; } = 1.15;
    public double? LastOdometerKm { get; set; }

    // Odometer camera profile (set once per car from a reference photo)
    public OdometerDisplayType OdometerDisplayType { get; set; } = OdometerDisplayType.DigitalSegment;
    public int OdometerDigitCount { get; set; } = 6;
    /// <summary>Marked odometer area on the reference photo, normalised 0..1 (x, y, width, height).</summary>
    public double OdoRegionX { get; set; }
    public double OdoRegionY { get; set; }
    public double OdoRegionW { get; set; }
    public double OdoRegionH { get; set; }
    public string? OdometerReferencePhoto { get; set; }
    public bool IsActive { get; set; } = true;
}

public class FuelCard : Entity
{
    public string Provider { get; set; } = "ENOC";
    /// <summary>Only the last 4 digits are stored — never the full card number.</summary>
    public string CardLast4 { get; set; } = "";
    public string? Label { get; set; }
    public Guid? AssignedEmployeeId { get; set; }
    public Employee? AssignedEmployee { get; set; }
    public decimal StandardTopUpAed { get; set; } = 500m;
    public bool IsActive { get; set; } = true;
}

public class CardTopUp : Entity
{
    public Guid FuelCardId { get; set; }
    public FuelCard? FuelCard { get; set; }
    public Guid EmployeeId { get; set; }
    public decimal AmountAed { get; set; }
    public DateTime TopUpUtc { get; set; } = DateTime.UtcNow;
    public Guid? TopUpRequestId { get; set; }
    public Guid? RecordedById { get; set; }
    public string? Notes { get; set; }
}

public class Trip : Entity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }
    public string? Purpose { get; set; }
    public string? ClientOrProject { get; set; }
    public TripStatus Status { get; set; } = TripStatus.Active;

    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public double StartLat { get; set; }
    public double StartLng { get; set; }
    public string? StartPlace { get; set; }
    public double? EndLat { get; set; }
    public double? EndLng { get; set; }
    public string? EndPlace { get; set; }

    public Guid? StartOdometerReadingId { get; set; }
    public Guid? EndOdometerReadingId { get; set; }
    public double? StartOdometerKm { get; set; }
    public double? EndOdometerKm { get; set; }

    // Calculated on the server
    public double? GpsDistanceKm { get; set; }
    public double? OdometerDistanceKm { get; set; }
    public double? ExpectedRouteKm { get; set; }
    public double? FinalDistanceKm { get; set; }
    public DistanceSource DistanceSource { get; set; }
    public double? LPer100KmUsed { get; set; }
    public double? EstimatedLitres { get; set; }
    public decimal? FuelPriceAed { get; set; }
    public decimal? EstimatedCostAed { get; set; }
    public double GpsGapMinutes { get; set; }
    /// <summary>Top speed seen on the GPS (km/h).</summary>
    public double? MaxSpeedKmh { get; set; }
    /// <summary>Average speed while moving (km/h).</summary>
    public double? AvgSpeedKmh { get; set; }
    /// <summary>Minutes driven above the speed limit setting.</summary>
    public double OverSpeedMinutes { get; set; }
    public int IdleAlertsCount { get; set; }
    public bool MockLocationDetected { get; set; }
    public ReviewStatus ReviewStatus { get; set; } = ReviewStatus.Pending;
    public string? ReviewNote { get; set; }
    /// <summary>Trip added later by the employee (forgot to record it): no GPS, counts only after the manager approves.</summary>
    public bool IsManual { get; set; }
    public string? ManualReason { get; set; }
    public double? ManualKm { get; set; }
    public Guid? ReviewedById { get; set; }

    public List<TripStop> Stops { get; set; } = new();
}

public class TripStop : Entity
{
    public Guid TripId { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public string? PlaceName { get; set; }
    public DateTime ArrivedUtc { get; set; }
    public DateTime? LeftUtc { get; set; }
    public string? Note { get; set; }
}

/// <summary>High-volume table, so it uses a numeric key. Duplicates are blocked by (TripId, TimestampUtc).</summary>
public class GpsPoint
{
    public long Id { get; set; }
    public Guid TripId { get; set; }
    public DateTime TimestampUtc { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double? AccuracyM { get; set; }
    public double? SpeedKmh { get; set; }
    public bool IsMock { get; set; }
}

public class OdometerReading : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid? TripId { get; set; }
    public OdometerReadingKind Kind { get; set; }
    public string? PhotoPath { get; set; }
    public DateTime CapturedUtc { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    /// <summary>What OCR read (before any correction).</summary>
    public double? OcrValueKm { get; set; }
    public OcrConfidenceLevel OcrConfidence { get; set; }
    public string? OcrCandidatesJson { get; set; }
    public double? ExpectedValueKm { get; set; }
    /// <summary>Value confirmed by the staff member.</summary>
    public double ConfirmedValueKm { get; set; }
    public bool WasEdited { get; set; }
}

public class FuelReceipt : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid? FuelCardId { get; set; }
    public string? PhotoPath { get; set; }
    public string? ImageHash { get; set; }
    public string? ReceiptNumber { get; set; }
    public string? StationName { get; set; }
    public DateTime ReceiptUtc { get; set; }
    public FuelGrade? FuelGrade { get; set; }
    public double Litres { get; set; }
    public decimal PricePerLitre { get; set; }
    public decimal TotalAed { get; set; }
    public bool IsFullTank { get; set; }
    public double? OdometerKm { get; set; }
    public double? UploadLat { get; set; }
    public double? UploadLng { get; set; }
    public string? OcrRawText { get; set; }
    public bool WasEdited { get; set; }
    public ReceiptStatus Status { get; set; } = ReceiptStatus.Submitted;
    public Guid? ReviewedById { get; set; }
    public string? ReviewNote { get; set; }
}

public class TopUpRequest : Entity
{
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid FuelCardId { get; set; }
    public decimal RequestedAmountAed { get; set; }
    public DateTime PeriodStartUtc { get; set; }
    public DateTime PeriodEndUtc { get; set; }

    // Snapshot of the automatic justification at the time of the request
    public decimal LastTopUpAed { get; set; }
    public decimal ReceiptsTotalAed { get; set; }
    public double ReceiptsLitres { get; set; }
    public int TripsCount { get; set; }
    public double TripsKm { get; set; }
    public double ExpectedLitres { get; set; }
    public decimal ExpectedCostAed { get; set; }
    public double? VariancePct { get; set; }
    public decimal EstimatedCardBalanceAed { get; set; }
    public int OpenFlagsCount { get; set; }
    public bool RequiresJustification { get; set; }
    public string? Justification { get; set; }
    public string SummaryText { get; set; } = "";

    public TopUpStatus Status { get; set; }

    // Stage 1: direct manager
    public Guid? ManagerById { get; set; }
    public DateTime? ManagerUtc { get; set; }
    public string? ManagerNote { get; set; }
    // Stage 2: procurement manager
    public Guid? ProcurementManagerById { get; set; }
    public DateTime? ProcurementManagerUtc { get; set; }
    public string? ProcurementManagerNote { get; set; }
    // More information requested from the employee (by any stage); returns to that stage when answered
    public Guid? InfoRequestedById { get; set; }
    public DateTime? InfoRequestedUtc { get; set; }
    public string? InfoRequestNote { get; set; }
    public TopUpStatus? InfoReturnStatus { get; set; }
    public DateTime? JustifiedUtc { get; set; }

    /// <summary>Final decision (rejection) — or legacy single-step approval.</summary>
    public Guid? DecidedById { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? DecisionNote { get; set; }
}

public class Flag : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid? TripId { get; set; }
    public Guid? ReceiptId { get; set; }
    public Guid? TopUpRequestId { get; set; }
    public FlagCode Code { get; set; }
    public FlagSeverity Severity { get; set; }
    public string Message { get; set; } = "";
    public FlagStatus Status { get; set; } = FlagStatus.Open;
    public Guid? ResolvedById { get; set; }
    public string? ResolutionNote { get; set; }
}

public class FuelPrice
{
    public int Id { get; set; }
    /// <summary>First day of the month the price applies to.</summary>
    public DateOnly Month { get; set; }
    public FuelGrade Grade { get; set; }
    public decimal PriceAed { get; set; }
    public PriceSource Source { get; set; }
    public string? SourceUrl { get; set; }
    public DateTime RecordedUtc { get; set; } = DateTime.UtcNow;
}

public class Notification : Entity
{
    /// <summary>Specific person, or null to target everyone with <see cref="TargetRole"/>.</summary>
    public Guid? RecipientId { get; set; }
    public UserRole? TargetRole { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Link { get; set; }
    public bool IsRead { get; set; }
}

public class DeviceSync
{
    public int Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string DeviceId { get; set; } = "";
    public string? Platform { get; set; }
    public string? AppVersion { get; set; }
    public DateTime LastSyncUtc { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string? EntityId { get; set; }
    public string? Details { get; set; }
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

public class AppSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
