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
    /// <summary>v0.16.1: may do vehicle inspections and the weekly checklist (supervisors always may).</summary>
    public bool IsVehicleInspector { get; set; }
    /// <summary>v0.17.3: driving licence valid until (reminder on the supervisor's to-do list).</summary>
    public DateOnly? LicenceExpiry { get; set; }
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
    /// <summary>Employee does not drive for work (chose "I don't use my car for work" at first sign-in).</summary>
    public bool NoCarForWork { get; set; }
    public DateTime? TourAppDoneUtc { get; set; }
    public DateTime? TourWebDoneUtc { get; set; }
    public string? LocationConsentVersion { get; set; }
    /// <summary>Fleet job (driver / helper / supervisor of the vans and pickups). None = not part of the fleet.</summary>
    public FleetRole FleetRole { get; set; }
    /// <summary>v0.11: optional home location (private: only used to recognise trips from / to home).</summary>
    public double? HomeLat { get; set; }
    public double? HomeLng { get; set; }
    public List<Vehicle> Vehicles { get; set; } = new();
}

/// <summary>v0.17.15 (agreed with Faraz Moula, 26 Dec 2026): what fleet vans and Tarahum cars share for papers, oil and service,
/// so the same bills, reminders and to-do items work for both.</summary>
public interface IServicedVehicle
{
    Guid Id { get; }
    DateOnly? RegistrationExpiry { get; set; }
    DateOnly? InsuranceExpiry { get; set; }
    double? OilLastKm { get; set; }
    DateOnly? OilLastDate { get; set; }
    double? OilNextKm { get; set; }
    DateOnly? OilNextDate { get; set; }
    string? OilNextSource { get; set; }
    int? ServiceIntervalKm { get; set; }
    int? ServiceIntervalMonths { get; set; }
    DateOnly? NextServiceDate { get; set; }
    double? NextServiceKm { get; set; }
    double? LastOdometerKm { get; set; }
    DateTime UpdatedUtc { get; set; }
}

public class Vehicle : Entity, IServicedVehicle
{
    /// <summary>v0.15 (agreed 24 Dec 2026): Personal (the employee's own car) | TarahumAssigned (a Tarahum car with a main user,
    /// e.g. a VIP car, also shared) | TarahumPool (a Tarahum car anyone takes). For Tarahum cars EmployeeId is the main user.</summary>
    public string Ownership { get; set; } = "Personal";
    /// <summary>v0.17.45: the ENOC VIP tag fitted to this car (Tarahum cars fuelled on the VIP account), so statement fills land on it.</summary>
    public string? VipTagNo { get; set; }
    /// <summary>v0.17.49: the Falcon GPS tracker fitted to this van (IMEI), and how far its odometer is from the dashboard (dashboard - tracker).</summary>
    public string? TrackerImei { get; set; }
    public double? TrackerOffsetKm { get; set; }
    /// <summary>v0.15: what Tarahum AI read on the registration card: "Tarahum" (owned by Tarahum), "Other" or null (not read yet).</summary>
    public string? RegisteredOwner { get; set; }
    public Guid? EmployeeId { get; set; }   // v0.17.55: may be empty (no main user)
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
    // v0.9.7: engine details picked by the driver, and the car's measured consumption
    public double? EngineLitres { get; set; }
    public int? Cylinders { get; set; }
    /// <summary>Where the starting figure came from ("model", "engine size", "manual").</summary>
    public string? StartingFigureSource { get; set; }
    /// <summary>Measured from this car's own bills ÷ its odometer km (the figure every calculation uses once known).</summary>
    public double? MeasuredLPer100Km { get; set; }
    public double? MeasuredKm { get; set; }
    public double? MeasuredLitres { get; set; }
    public DateTime? MeasuredFromUtc { get; set; }
    public DateTime? MeasuredToUtc { get; set; }
    /// <summary>v0.12 (point 32): where the maker's figure came from (car list, or the office's source when set by hand).</summary>
    public string? FigureSourceNote { get; set; }

    // Odometer camera profile (set once per car from a reference photo)
    public OdometerDisplayType OdometerDisplayType { get; set; } = OdometerDisplayType.DigitalSegment;
    public int OdometerDigitCount { get; set; } = 6;
    /// <summary>Marked odometer area on the reference photo, normalised 0..1 (x, y, width, height).</summary>
    public double OdoRegionX { get; set; }
    public double OdoRegionY { get; set; }
    public double OdoRegionW { get; set; }
    public double OdoRegionH { get; set; }
    public string? OdometerReferencePhoto { get; set; }
    /// <summary>Photo of the registration card (Mulkiya), relative to the storage root.</summary>
    public string? RegistrationCardPath { get; set; }
    public DateTime? RegistrationCardUtc { get; set; }
    // v0.17.15: papers, oil and service for Tarahum cars (same as the fleet vans), from Vehicle care bills or typed in
    public DateOnly? RegistrationExpiry { get; set; }
    public DateOnly? InsuranceExpiry { get; set; }
    public double? OilLastKm { get; set; }
    public DateOnly? OilLastDate { get; set; }
    public double? OilNextKm { get; set; }
    public DateOnly? OilNextDate { get; set; }
    public string? OilNextSource { get; set; }
    public int? ServiceIntervalKm { get; set; }
    public int? ServiceIntervalMonths { get; set; }
    public DateOnly? NextServiceDate { get; set; }
    public double? NextServiceKm { get; set; }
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
    /// <summary>Other information the driver adds about the trip (free text).</summary>
    public string? DriverNote { get; set; }
    public string? ClientOrProject { get; set; }
    // v0.9.7: official / personal
    /// <summary>The driver chose "personal" when starting: nothing is charged to Tarahum.</summary>
    public bool IsPersonal { get; set; }
    public bool StartedFromHome { get; set; }
    public bool EndedAtHome { get; set; }
    /// <summary>v0.10.2: trip started away from Tarahum (not from home). "ToTarahum" or "WorkPlace" = all Tarahum's;
    /// "NotWork" = Tarahum covers the Salik-free distance from the start back to Tarahum, the rest is personal.</summary>
    public string? AwayChoice { get; set; }
    public string? Destination { get; set; }
    public double? OfficialKm { get; set; }
    public double? PersonalKm { get; set; }
    public double? OfficialLitres { get; set; }
    public double? PersonalLitres { get; set; }
    public decimal? OfficialCostAed { get; set; }
    public decimal? PersonalCostAed { get; set; }
    /// <summary>How hard this trip was on fuel vs the car's average (traffic, stops, speed), 1.0 = average.</summary>
    public double? TrafficFactor { get; set; }
    /// <summary>Plain-language explanation of the official / personal split.</summary>
    public string? SplitNote { get; set; }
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
    // v0.11: how the trip was driven (from GPS speed)
    public double? DrivingMinutes { get; set; }
    public double? IdleMinutes { get; set; }
    public int LongIdleCount { get; set; }
    public int HarshBrakeCount { get; set; }
    public int HarshAccelCount { get; set; }
    public int Over120Count { get; set; }
    public double Over120Minutes { get; set; }
    public double NightMinutes { get; set; }
    public int? DrivingScore { get; set; }
    public bool MockLocationDetected { get; set; }
    public ReviewStatus ReviewStatus { get; set; } = ReviewStatus.Pending;
    public string? ReviewNote { get; set; }
    /// <summary>Trip added later by the employee (forgot to record it): no GPS, counts only after the manager approves.</summary>
    public bool IsManual { get; set; }
    /// <summary>Month (yyyy-MM) whose approved vehicle-use allowance included this trip; null = not paid yet.</summary>
    public string? AllowanceMonth { get; set; }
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
    /// <summary>v0.13: Tarahum AI's own reading of the photo, done afterwards on the server (the driver never waits).
    /// AiStatus: Match | Differs | Unreadable | Suspicious (photo of a screen / printout, not a real dashboard).</summary>
    public double? AiValueKm { get; set; }
    public string? AiStatus { get; set; }
    public string? AiNote { get; set; }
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
    /// <summary>v0.12 (point 38): paid from the employee's own pocket. The litres are the employee's own fuel in the car,
    /// personal driving uses them first, and they are never counted as Tarahum card spend.</summary>
    public bool IsPersonal { get; set; }
    /// <summary>v0.13: Tarahum AI's reading of the bill photo (Match | Differs | NotFuelReceipt | Unreadable) and what it read.</summary>
    public string? AiStatus { get; set; }
    public string? AiJson { get; set; }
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

    // ----- Fuel reimbursement (fuel paid personally) uses the same approval chain -----
    public RequestKind Kind { get; set; } = RequestKind.TopUp;
    // Fuel account at the time of the request (Tarahum fuel in the car, card fuel used for non-work driving)
    public double? FuelInCarLitres { get; set; }
    public double? WorkKmLeft { get; set; }
    public double? NonWorkLitres { get; set; }
    public decimal? NonWorkAed { get; set; }
    public Guid? ClaimVehicleId { get; set; }
    public DateTime? ClaimReceiptUtc { get; set; }
    public string? ClaimStation { get; set; }
    public string? ClaimReceiptNumber { get; set; }
    public double? ClaimLitres { get; set; }
    public decimal? ClaimPricePerLitre { get; set; }
    public string? ClaimFuelGrade { get; set; }
    public string? ClaimPlate { get; set; }
    // ----- v0.14.0: odometer-based fuel statement at the time of the request -----
    /// <summary>What the employee owed for personal km (Tarahum fuel) when asking, and how it is settled.</summary>
    public double? OwedLitres { get; set; }
    public decimal? OwedAed { get; set; }
    /// <summary>ReduceTopUp (taken off this top-up) or OwnFuel (the employee fills own fuel next).</summary>
    public string? SettleMethod { get; set; }
    public double? UnexplainedLitres { get; set; }
    public string? StatementJson { get; set; }
    // Tarahum AI review of the explanation and documents (a recommendation, never a decision)
    public string? AiRecommendation { get; set; }   // Approve | Reject | AskMore
    public string? AiConfidence { get; set; }       // High | Medium | Low
    public string? AiReasons { get; set; }
    public string? AiAskFor { get; set; }
    public DateTime? AiReviewedUtc { get; set; }
    public bool ClaimPlateMatches { get; set; }
    public string? ClaimOcrText { get; set; }
    public string? ClaimReason { get; set; }
    public DateTime? ClaimTermsAcceptedUtc { get; set; }
    public int ClaimHistoryCount { get; set; }
    public decimal ClaimHistoryAed { get; set; }
    public Guid? ReimbursedById { get; set; }
    public DateTime? ReimbursedUtc { get; set; }
    public string? ReimbursedNote { get; set; }
}

/// <summary>A published version of the staff agreement (text in English and Arabic).</summary>
public class AgreementVersion : Entity
{
    public int VersionNo { get; set; }
    public string Title { get; set; } = "";
    public string BodyEn { get; set; } = "";
    public string BodyAr { get; set; } = "";
    /// <summary>One statement per line; {version} and {card} are filled in when shown.</summary>
    public string StatementsEn { get; set; } = "";
    public string StatementsAr { get; set; } = "";
    public DateTime PublishedUtc { get; set; }
    public Guid? PublishedById { get; set; }
    public bool IsCurrent { get; set; }
}

/// <summary>An employee's signed copy of an agreement version (the official record).</summary>
public class AgreementSignature : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid AgreementVersionId { get; set; }
    public int VersionNo { get; set; }
    public string ReferenceNo { get; set; } = "";
    public string Language { get; set; } = "en";
    public DateTime SignedUtc { get; set; }
    public string SignaturePath { get; set; } = "";
    public string? Device { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>JSON of everything signed: employee, car, card, statements, declaration.</summary>
    public string SnapshotJson { get; set; } = "";
    /// <summary>SHA-256 of the signed content + signature image, printed on the form to detect changes.</summary>
    public string Sha256 { get; set; } = "";
    public string FormPath { get; set; } = "";
    public string? PdfPath { get; set; }
    public Guid? HrAckById { get; set; }
    public DateTime? HrAckUtc { get; set; }
}

/// <summary>Monthly vehicle-use allowance approved for an employee (AED 10 per qualifying trip).</summary>
public class AllowanceApproval : Entity
{
    public Guid EmployeeId { get; set; }
    public string Month { get; set; } = "";
    public int Trips { get; set; }
    public decimal AmountAed { get; set; }
    public Guid ApprovedById { get; set; }
    public DateTime ApprovedUtc { get; set; }
    public string? Note { get; set; }
    public Guid? PaidById { get; set; }
    public DateTime? PaidUtc { get; set; }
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
    /// <summary>v0.16: when it was first read (a supervisor's response time).</summary>
    public DateTime? ReadUtc { get; set; }
    /// <summary>v0.15: sent to the person's phone as a push notification (null = not yet / push not set up).</summary>
    public DateTime? PushedUtc { get; set; }
}

/// <summary>v0.15: a phone that can receive push notifications (Apple push token).</summary>
public class PushDevice : Entity
{
    public Guid EmployeeId { get; set; }
    public string Token { get; set; } = "";
    public string Platform { get; set; } = "ios";
    public DateTime LastSeenUtc { get; set; }
    public string? LastError { get; set; }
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

/// <summary>v0.14.0: Tarahum fuel used for personal km that the employee paid back (taken off a top-up).</summary>
public class FuelSettlement : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid VehicleId { get; set; }
    public DateTime Utc { get; set; } = DateTime.UtcNow;
    public double Litres { get; set; }
    public decimal Aed { get; set; }
    /// <summary>ReduceTopUp (taken off a card top-up) or Manual (office).</summary>
    public string Method { get; set; } = "ReduceTopUp";
    public Guid? TopUpRequestId { get; set; }
    public Guid? ById { get; set; }
    public string? Note { get; set; }
}

public class AppSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}


// ===================== Fleet: vans and pickups (v0.10) =====================

/// <summary>A Tarahum van / pickup / truck. Fuel through an ENOC VIP tag.</summary>
public class FleetVehicle : Entity, IServicedVehicle
{
    // v0.17.16: which section uses it (e.g. In-Kind Donation) or the one person it is given to (from the vehicle list / Excel import)
    public string? Section { get; set; }
    public Guid? AssignedToId { get; set; }
    public string PlateNo { get; set; } = "";
    public string Name { get; set; } = "";              // e.g. "Isuzu 3-ton pickup"
    public string Type { get; set; } = "Pickup";        // Pickup | Van | Truck | Other
    public double? CapacityTons { get; set; }
    public double? CargoLengthM { get; set; }
    public double? CargoWidthM { get; set; }
    public double? CargoHeightM { get; set; }
    public FleetFuel Fuel { get; set; }
    public string? VipTagNo { get; set; }
    /// <summary>v0.17.49: the Falcon GPS tracker fitted to this van (IMEI), and how far its odometer is from the dashboard (dashboard - tracker).</summary>
    public string? TrackerImei { get; set; }
    public double? TrackerOffsetKm { get; set; }
    /// <summary>Litres per 100 km used until measured from the ENOC VIP statement.</summary>
    public double? LPer100Km { get; set; }
    public int OdometerDigitCount { get; set; } = 6;
    public string? OdometerDisplayType { get; set; }
    public double? LastOdometerKm { get; set; }
    public bool IsActive { get; set; } = true;

    // ---- v0.12 vehicle register ----
    /// <summary>Point 37: the maker's official L/100 km (× the UAE driving factor) until ENOC VIP statements measure it.</summary>
    public double? OfficialLPer100Km { get; set; }
    /// <summary>Point 37: measured from the ENOC VIP statement litres ÷ odometer km (the figure used once known).</summary>
    public double? MeasuredLPer100Km { get; set; }
    public double? MeasuredKm { get; set; }
    public double? MeasuredLitres { get; set; }
    public DateTime? MeasuredUtc { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public int? Year { get; set; }
    public FleetVehicleStatus Status { get; set; }
    /// <summary>Petrol grade used for the fuel price (diesel vehicles always use the diesel price).</summary>
    public FuelGrade? PetrolGrade { get; set; }
    public DateOnly? AcquiredDate { get; set; }
    public decimal? PurchasePriceAed { get; set; }
    public DateOnly? RegistrationExpiry { get; set; }
    public DateOnly? InsuranceExpiry { get; set; }
    // v0.17.3 (agreed 26 Dec 2026): oil change read from the workshop bills (the km written on the bill or sticker)
    public double? OilLastKm { get; set; }
    public DateOnly? OilLastDate { get; set; }
    public double? OilNextKm { get; set; }
    public DateOnly? OilNextDate { get; set; }
    public string? OilNextSource { get; set; }
    public int? ServiceIntervalKm { get; set; }
    public int? ServiceIntervalMonths { get; set; }
    public DateOnly? NextServiceDate { get; set; }
    public double? NextServiceKm { get; set; }
    /// <summary>AI estimate of today's UAE selling price (range, AED). Reports use the low end.</summary>
    public decimal? MarketValueLowAed { get; set; }
    public decimal? MarketValueHighAed { get; set; }
    public DateTime? MarketValueUtc { get; set; }
    public string? MarketValueNote { get; set; }
}

/// <summary>v0.12 (point 37): one fill from an ENOC VIP statement (uploaded as Excel).</summary>
public class FleetFuelFill
{
    public long Id { get; set; }
    public Guid? VehicleId { get; set; }
    public string? TagNo { get; set; }
    public string? PlateNo { get; set; }
    public DateTime Utc { get; set; }
    public double Litres { get; set; }
    public decimal AmountAed { get; set; }
    public string? Product { get; set; }
    /// <summary>Same row uploaded twice is stored once.</summary>
    public string ImportKey { get; set; } = "";
}

/// <summary>v0.12: one dated line on a vehicle's timeline (service, repair, renewal, permit, document…).</summary>
public class FleetVehicleRecord : Entity
{
    /// <summary>v0.16.1: "fleet" (a van) or "car" (a Tarahum staff car); VehicleId is that vehicle's id (Guid.Empty = not matched yet).</summary>
    public string VehicleKind { get; set; } = "fleet";
    /// <summary>v0.16.1: fingerprint of the uploaded file, so the same bill is not filed twice.</summary>
    public string? FileHash { get; set; }
    public string? PlateOnDocument { get; set; }
    public Guid VehicleId { get; set; }
    public VehicleRecordKind Kind { get; set; }
    public DateOnly Date { get; set; }
    public double? OdometerKm { get; set; }
    public string Title { get; set; } = "";
    public string? Details { get; set; }
    public string? Workshop { get; set; }
    public decimal? CostAed { get; set; }
    /// <summary>Registration, insurance or permit valid until (alerts 30 days before).</summary>
    public DateOnly? ExpiryDate { get; set; }
    public string? ReferenceNo { get; set; }
    public string? DocumentPath { get; set; }
    public string? DocumentName { get; set; }
    /// <summary>What the AI read from the document (kept for checking), JSON.</summary>
    public string? AiJson { get; set; }
    /// <summary>False while the AI's reading waits for a person to confirm it.</summary>
    /// <summary>v0.17.34 (agreed 28 Dec 2026): an estimate or quotation - its amount is kept here and counted only once approved.</summary>
    public decimal? EstimateAed { get; set; }
    /// <summary>v0.17.34: the parts of one bill (split by kind or between vehicles) and its supporting papers share this id.</summary>
    public Guid? BillGroupId { get; set; }
    /// <summary>v0.17.34: what Tarahum AI asked a person to check on this bill (one per line).</summary>
    public string? Warnings { get; set; }
    /// <summary>v0.17.34: this record's share of the bill when it is split between vehicles (%), and a paper with no cost of its own.</summary>
    public decimal? SharePct { get; set; }
    public bool Supporting { get; set; }
    public bool Confirmed { get; set; } = true;
    public Guid? CreatedById { get; set; }
    /// <summary>Reminder already sent for this expiry date.</summary>
    public DateTime? ReminderSentUtc { get; set; }
}

/// <summary>v0.12: every call the driver made to a donor from the app (counted per stop).</summary>
public class FleetCall
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public Guid? ByEmployeeId { get; set; }
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

/// <summary>v0.12: where the van actually stopped for a donor, to correct that donor's pin next time.</summary>
public class FleetDonorPin
{
    public long Id { get; set; }
    /// <summary>Donor's phone digits (last 9), or the donor name in lower case when there is no phone.</summary>
    public string DonorKey { get; set; } = "";
    public double Lat { get; set; }
    public double Lng { get; set; }
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

/// <summary>v0.12: a spoken note (driver never types): the recording, what was said and the English / Arabic text.</summary>
public class VoiceNote : Entity
{
    public Guid? JobId { get; set; }
    public Guid? ItemId { get; set; }
    public Guid? ByEmployeeId { get; set; }
    public string AudioPath { get; set; } = "";
    /// <summary>Language heard: ur, ar or en.</summary>
    public string? Language { get; set; }
    public string? Original { get; set; }
    public string? TextEn { get; set; }
    public string? TextAr { get; set; }
    /// <summary>Reason picked from the list by what was said (rejected items), if any.</summary>
    public RejectReason? Reason { get; set; }
    /// <summary>v0.13: what the driver said about the stop, as Tarahum AI understood it (outcome, new date, reason), JSON.</summary>
    public string? HintJson { get; set; }
    /// <summary>Waiting = not transcribed yet (no AI service, or it failed; tried again later).</summary>
    public bool Done { get; set; }
}

/// <summary>v0.12: a group of items collected (or rejected) at a stop, from one photo. Counts are confirmed by the driver.</summary>
public class FleetItem : Entity
{
    /// <summary>v0.16: when "Does it work?" was answered (follow-up in the supervisor's score).</summary>
    public DateTime? TestedUtc { get; set; }
    // v0.15.8 (agreed 25 Dec 2026): Tarahum AI's estimate of the work to load one piece, for the helpers' appraisal
    public double? WeightKg { get; set; }
    public string? SizeClass { get; set; }          // small | medium | large | very large
    public int? Carriers { get; set; }              // people needed to carry one piece
    public string? Dismantle { get; set; }          // no | maybe | yes
    // v0.17.71 (agreed 31 Dec 2026): every piece has a code (for example FUR-SOF-00123), its BMS section group
    // (clothing | furniture | food), a short fingerprint of words (type, colour, material, brand, size) used to find the
    // 3 likeliest pieces at a handover, and who added it (warehouse stock-in staff)
    public string? Code { get; set; }
    public string? Section { get; set; }
    public string? Fingerprint { get; set; }
    public string? AddedBy { get; set; }
    public string? AddedSource { get; set; }        // Collection | Warehouse | Handover
    public int? DrawnPieces { get; set; }           // a packed clothing box/bag: garments handed out from it so far (one box = 25 garments)
    public double? DismantleMin { get; set; }       // minutes to take one piece apart (when needed)
    public double? LoadMin { get; set; }            // minutes to carry one piece to the van and load it (place not included)
    // v0.15 (agreed 24 Dec 2026): warehouse receiving and the donated stock
    /// <summary>Received | Missing | Damaged (null = not checked in yet)</summary>
    public string? ReceiveStatus { get; set; }
    public int? ReceivedCount { get; set; }
    public DateTime? ReceivedUtc { get; set; }
    public Guid? ReceivedById { get; set; }
    public string? ReceiveNote { get; set; }
    /// <summary>InStock | Distributed | Disposed (null = not received yet)</summary>
    public string? StockStatus { get; set; }
    public string? StockLocation { get; set; }
    public DateTime? StockOutUtc { get; set; }
    public string? StockOutTo { get; set; }
    public string? StockOutNote { get; set; }
    public Guid? StockOutById { get; set; }
    // v0.17.64 (agreed with Faraz Moula, 30 Dec 2026): handed out through Tarahum BMS - which distribution and which household
    public int? BmsSubmissionId { get; set; }
    public string? BmsHouseholdNo { get; set; }
    public string? BmsHouseholdName { get; set; }
    /// <summary>When part of a piece's count was given out, the given part became its own item; this is the item it came from.</summary>
    public Guid? SplitFromId { get; set; }
    /// <summary>v0.17.67: reserved for a BMS handover being prepared (ticked on a tablet) until this time, so no other tablet takes it.</summary>
    public DateTime? ReservedUntil { get; set; }
    public string? ReservedFor { get; set; }
    /// <summary>v0.17.67: unit of the count for stock in (piece, kg, bag, box, carton, set, pair); null = piece.</summary>
    public string? Unit { get; set; }

    public Guid JobId { get; set; }
    public Guid? DayId { get; set; }
    /// <summary>Photo the group was identified from (several groups can share one photo).</summary>
    public string? PhotoPath { get; set; }
    public Guid PhotoId { get; set; }
    /// <summary>v0.13.29: how many times Tarahum AI tried to recognise this photo by itself; after 3 failed tries it gives up for good.</summary>
    public int AiTries { get; set; }
    public bool AiGaveUp { get; set; }
    /// <summary>v0.15.2: where this item is on a photo shared with other items: "ymin,xmin,ymax,xmax" on a 0-1000 scale.
    /// Every view (portal, app, report) shows this part of the photo. Null = the whole photo.</summary>
    public string? CropBox { get; set; }
    /// <summary>v0.15.2: how many times Tarahum AI was asked to place the items of an older shared photo (gives up after 2).</summary>
    public int CropTries { get; set; }
    public string Category { get; set; } = "";          // e.g. Sofa, Cupboard, TV, Toys, Plates
    public string? CategoryAr { get; set; }
    public string? Description { get; set; }            // e.g. "5-seater sofa set", "TV, 55 inch"
    public string? DescriptionAr { get; set; }
    public string? Brand { get; set; }                  // "Unknown" when no logo is visible
    public string? Size { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>What the AI counted before the driver confirmed (kept to show what was changed).</summary>
    public int? AiCount { get; set; }
    public ItemCondition Condition { get; set; } = ItemCondition.Good;
    /// <summary>AI condition score 0-100 (below 65 the app suggests Rejected).</summary>
    public int? AiScore { get; set; }
    public RejectReason RejectReason { get; set; }
    public string? RejectNote { get; set; }
    public string? RejectNoteAr { get; set; }
    /// <summary>Typical UAE second-hand price range for ONE item in this condition (AED). Totals use the low end × count.</summary>
    public decimal? UnitValueLowAed { get; set; }
    public decimal? UnitValueHighAed { get; set; }
    public bool ValueEditedByUser { get; set; }
    public string? AiJson { get; set; }
    public bool Confirmed { get; set; }
    public Guid? ByEmployeeId { get; set; }
    /// <summary>v0.13.1: needs electricity or batteries (TV, fridge, washing machine, laptop...). Such items are asked "Does it work?".</summary>
    public bool IsElectrical { get; set; }
    /// <summary>Works | NotWorking | NotTested (electrical items only). Not tested = value 0 until tested (agreed 20 Dec 2026).</summary>
    public string? WorkingStatus { get; set; }
    /// <summary>Marked not working by the warehouse / office after collection.</summary>
    public bool NotWorkingFoundLater { get; set; }
    /// <summary>v0.13.49: looks like the same item as this one on another photo of the same donor (the team decides).</summary>
    public Guid? DupOfId { get; set; }
    /// <summary>The team said it is a different item: not asked again.</summary>
    public bool DupChecked { get; set; }
}

/// <summary>v0.12: a branded collection report saved on the server (PDF, or the HTML page when no PDF printer is available).</summary>
public class FleetReport : Entity
{
    public Guid DayId { get; set; }
    public string Language { get; set; } = "en";
    public string Path { get; set; } = "";
    public bool IsPdf { get; set; }
    public Guid? ByEmployeeId { get; set; }
}

/// <summary>A driver's working day with one vehicle: km out/in, time out/in, the route and every stop.</summary>
public class FleetDay : Entity
{
    /// <summary>v0.15.7: when the supervisor was told the van went over 120 km/h this day (told once a day).</summary>
    public DateTime? SpeedAlertUtc { get; set; }
    /// <summary>v0.13: Tarahum AI's reading of the odometer photos out / in (Match | Differs | Unreadable | Suspicious).</summary>
    public double? AiStartKm { get; set; }
    public string? AiStartStatus { get; set; }
    public double? AiEndKm { get; set; }
    public string? AiEndStatus { get; set; }
    /// <summary>v0.13: Tarahum AI's short summary of the day for the report (English and Arabic).</summary>
    public string? AiSummaryEn { get; set; }
    public string? AiSummaryAr { get; set; }
    public Guid DriverId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid? Helper1Id { get; set; }
    public Guid? Helper2Id { get; set; }
    public FleetDayStatus Status { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public double StartOdometerKm { get; set; }
    public double? EndOdometerKm { get; set; }
    public string? StartPhotoPath { get; set; }
    public string? EndPhotoPath { get; set; }
    public double? StartLat { get; set; }
    public double? StartLng { get; set; }
    public double? EndLat { get; set; }
    public double? EndLng { get; set; }
    public double GpsKm { get; set; }
    /// <summary>v0.17.49 (agreed 29 Dec 2026): what the van's Falcon GPS tracker recorded for exactly this working day (start to end).
    /// When present, the tracker km is the day's official km; the odometer photos are checked against it.</summary>
    public double? TrackerKm { get; set; }
    public double? TrackerStartOdo { get; set; }
    public double? TrackerEndOdo { get; set; }
    public double? TrackerMaxKmh { get; set; }
    public int? TrackerSpeeding { get; set; }
    public double? TrackerIdleMin { get; set; }
    public double? TrackerRunMin { get; set; }
    public DateTime? TrackerUtc { get; set; }
    /// <summary>Odometer photos vs tracker: null = fine or not checked; otherwise a short note shown to the supervisor.</summary>
    public string? TrackerNote { get; set; }
    public double DrivingMinutes { get; set; }
    public double StoppedMinutes { get; set; }
    public int StopCount { get; set; }
    public double? Litres { get; set; }
    public decimal? FuelCostAed { get; set; }
    public double? LastLat { get; set; }
    public double? LastLng { get; set; }
    public double? LastSpeedKmh { get; set; }
    public DateTime? LastSeenUtc { get; set; }
}

public class FleetPoint
{
    public long Id { get; set; }
    public Guid DayId { get; set; }
    public DateTime Utc { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double? SpeedKmh { get; set; }
    public double? AccuracyM { get; set; }
}

/// <summary>v0.13.52: where a fleet driver was in working hours (07:00-16:00 Dubai) on a day he has donors, outside a
/// started collection day (before "Left base", after "End the day", or when he never started it).</summary>
public class FleetDutyPoint
{
    public long Id { get; set; }
    public Guid EmployeeId { get; set; }
    public DateTime Utc { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double? SpeedKmh { get; set; }
    public double? AccuracyM { get; set; }
}

/// <summary>v0.15 (agreed 24 Dec 2026): a point from the vans' GPS tracker (Falcon), imported from its exported report.
/// Used by Play the day when the phone's GPS is missing, and to compare the tracker with the phone.</summary>
public class TrackerPoint
{
    public long Id { get; set; }
    public string Plate { get; set; } = "";      // digits of the plate, e.g. "44291"
    public DateTime Utc { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double? SpeedKmh { get; set; }
    public double? OdometerKm { get; set; }
    public Guid ImportId { get; set; }
}

public class TrackerImport : Entity
{
    public string FileName { get; set; } = "";
    public Guid ById { get; set; }
    public int Points { get; set; }
    public string? Plates { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
}

/// <summary>v0.15 (agreed 24 Dec 2026): who had a Tarahum car and when - taken and returned with an odometer photo.
/// The person who takes it starts a new period (the last one ends at the taker's reading; the main user is told).</summary>
public class VehicleCustody : Entity
{
    public Guid VehicleId { get; set; }
    public Guid EmployeeId { get; set; }
    public DateTime TakenUtc { get; set; }
    public double TakenKm { get; set; }
    public Guid? TakenReadingId { get; set; }
    public DateTime? ReturnedUtc { get; set; }
    public double? ReturnedKm { get; set; }
    public Guid? ReturnedReadingId { get; set; }
    public bool ClosedByNextTaker { get; set; }
    public string? Note { get; set; }
}

/// <summary>v0.15 (agreed 24 Dec 2026): something that failed or needs attention (a trip that could not be calculated,
/// a backup that failed, low disk space...). Shown on the portal's Problems page and as a banner in the app and portal.
/// The same problem is counted again instead of being added twice.</summary>
public class SystemProblem : Entity
{
    public string Key { get; set; } = "";          // e.g. "trip-calc:{id}" - one open problem per key
    public string Area { get; set; } = "";         // Trips, Backup, Server, AI, Fleet, App
    public string Severity { get; set; } = "Warning";   // Warning | Error
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
    public string? Link { get; set; }              // where to look in the portal, e.g. #/trips?id=...
    public DateTime FirstUtc { get; set; }
    public DateTime LastUtc { get; set; }
    public int Count { get; set; } = 1;
    public DateTime? ResolvedUtc { get; set; }
    public Guid? ResolvedById { get; set; }
    public bool AutoResolved { get; set; }
}

/// <summary>v0.14.4 (agreed 24 Dec 2026): the van went back to the office to unload because it was full, then out again to
/// the remaining donors. Its own trip: km, minutes and fuel; the next donor's drive starts from the office.</summary>
public class FleetUnload : Entity
{
    public Guid DayId { get; set; }
    public string Reason { get; set; } = "Button";          // VehicleFull | Button
    public Guid? AfterJobId { get; set; }
    public DateTime StartUtc { get; set; }
    public double? StartLat { get; set; }
    public double? StartLng { get; set; }
    public DateTime? ArrivedUtc { get; set; }
    public bool ArrivedAuto { get; set; }
    public DateTime? DoneUtc { get; set; }
    public DateTime? CancelledUtc { get; set; }
    public double? PlannedKm { get; set; }
    public double? PlannedMinutes { get; set; }
    public string? RouteSource { get; set; }
    public double? ActualKm { get; set; }
    public decimal? FuelAed { get; set; }
}

/// <summary>A place where the vehicle stood still (worked out from the route; a donor stop links to its job).</summary>
public class FleetStop
{
    public long Id { get; set; }
    public Guid DayId { get; set; }
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double Minutes { get; set; }
    public Guid? JobId { get; set; }
    /// <summary>v0.13.47: a real standstill of 10 min or more, not at a donor, the base or a saved place (traffic / signals don't count).</summary>
    public bool Unexplained { get; set; }
}

/// <summary>A donor collection planned for a day (uploaded by the supervisor) and what happened there.</summary>
public class FleetJob : Entity
{
    /// <summary>v0.16: when a driver was (last) given this donor - planning ahead is part of the supervisor's score.</summary>
    public DateTime? AssignedUtc { get; set; }
    // v0.15.8 (agreed 25 Dec 2026): where the team loaded, read by Tarahum AI from the photos, and the loading time it expects
    public string? SiteKind { get; set; }           // villa / open area | building | corridor | basement / storage | stairs | cluttered
    public double? SiteExtraMin { get; set; }       // extra minutes for the place (stairs, long corridors, clearing space)
    public string? SiteNote { get; set; }
    /// <summary>v0.17.85 (agreed 31 Dec 2026): the place seen from the map and the team's phones - villa, townhouse, building
    /// (floor, lift), warehouse; how far the team walked from the parked van; the minutes this adds to the visit.</summary>
    public string? PlaceKind { get; set; }
    public int? PlaceFloor { get; set; }
    public int? PlaceLevels { get; set; }
    public bool? PlaceLift { get; set; }
    public double? PlaceWalkM { get; set; }
    public double? PlaceExtraMin { get; set; }
    public string? PlaceSource { get; set; }
    public string? PlaceNote { get; set; }
    public int PlaceTries { get; set; }
    public double? ExpectedLoadMin { get; set; }    // the whole visit: items + taking apart + the place
    public int EffortTries { get; set; }
    /// <summary>v0.17.32: who added the donor (a call taken and accepted counts for him).</summary>
    public Guid? CreatedById { get; set; }
    public DateOnly Date { get; set; }
    public Guid? DriverId { get; set; }
    public Guid? VehicleId { get; set; }
    public Guid? DayId { get; set; }
    public string DonorName { get; set; } = "";
    public string? DonorPhone { get; set; }
    public string? Address { get; set; }
    public string? MapLink { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public string? Items { get; set; }
    public string? Notes { get; set; }
    public int Sequence { get; set; }
    public FleetJobStatus Status { get; set; }
    /// <summary>v0.17.52 (agreed 29 Dec 2026): when the van's GPS tracker shows it parked at this donor (within ~300 m) and drove off.</summary>
    public DateTime? TrackerArrivedUtc { get; set; }
    public DateTime? TrackerLeftUtc { get; set; }
    public DateTime? ArrivedUtc { get; set; }
    public double? ArrivedLat { get; set; }
    public double? ArrivedLng { get; set; }
    /// <summary>How far the phone was from the donor location when "Arrived" was tapped (null = location unknown).</summary>
    public double? ArrivedDistanceM { get; set; }
    public DateTime? DoneUtc { get; set; }
    public string? OutcomeNote { get; set; }
    public string? OutcomePhotoPath { get; set; }
    public DateOnly? RescheduleDate { get; set; }
    /// <summary>Driver's answer after the stop: true = vehicle full, false = still has space.</summary>
    public bool? VehicleFull { get; set; }

    // ---- v0.12: legs, arrival in three steps, voice notes, items ----
    /// <summary>First time the phone was within ~500 m of the pin.</summary>
    public DateTime? NearbyUtc { get; set; }
    /// <summary>Team let in and loading (ArrivedUtc → LoadingUtc = waiting for the donor).</summary>
    public DateTime? LoadingUtc { get; set; }
    public int CallCount { get; set; }
    /// <summary>When the drive to this stop began (day start or the previous stop's "Done here").</summary>
    public DateTime? LegStartUtc { get; set; }
    public double? LegPlannedKm { get; set; }
    public double? LegPlannedMinutes { get; set; }
    /// <summary>v0.13.52: who worked out the planned leg: "Google Maps" (with live traffic) or "OpenStreetMap" (road, no traffic).</summary>
    public string? LegRouteSource { get; set; }
    /// <summary>v0.13.53: latest drive time WITH LIVE TRAFFIC from the van to this donor (driver's iPhone: Apple Maps).</summary>
    public double? EtaKm { get; set; }
    public double? EtaMinutes { get; set; }
    public DateTime? EtaUtc { get; set; }
    public decimal? LegFuelAed { get; set; }
    /// <summary>GPS km actually driven on this leg (worked out when the stop is done).</summary>
    public double? LegActualKm { get; set; }
    /// <summary>The donor's pin was moved from an earlier visit (where the van really stopped).</summary>
    public bool PinCorrected { get; set; }
    /// <summary>v0.13.45: position found from the address only (area level); the first visit corrects it.</summary>
    public bool PinApprox { get; set; }
    /// <summary>v0.13.49: "Arrived" was tapped before the van got there; ArrivedUtc was moved to when GPS shows it arrived.</summary>
    public DateTime? ArrivedPressedUtc { get; set; }
    public bool ArrivedChecked { get; set; }
    public DateTime? GeoTriedUtc { get; set; }
    public RejectReason RejectReason { get; set; }
    /// <summary>Outcome note in Arabic (OutcomeNote is English); filled by the voice note.</summary>
    public string? OutcomeNoteAr { get; set; }
    public Guid? OutcomeVoiceId { get; set; }
    /// <summary>v0.13.42: a duplicate request (same donor name and phone, never visited) is archived; deleted 30 days later.</summary>
    public DateTime? ArchivedUtc { get; set; }
    public string? ArchivedReason { get; set; }
    public Guid? DuplicateOfId { get; set; }
}


/// <summary>v0.11: a named place (Dubai Radio, Ajman Bank…), shared by everyone, shown on trips and reports.</summary>
public class Place : Entity
{
    public string Name { get; set; } = "";
    public double Lat { get; set; }
    public double Lng { get; set; }
    public double RadiusM { get; set; } = 150;
    public Guid? CreatedById { get; set; }
    public bool IsActive { get; set; } = true;
}


/// <summary>v0.13.41: a road fine (Dubai Police / RTA) read from a screenshot. The fine does not name the driver: the system
/// suggests who had the van at that time, and the office confirms before it goes on the driver's record.</summary>
public class FleetFine : Entity
{
    public Guid? VehicleId { get; set; }
    public string? PlateText { get; set; }
    public string? FineNo { get; set; }
    public DateTime? OccurredUtc { get; set; }
    public string? Place { get; set; }
    public string? Violation { get; set; }
    public decimal? AmountAed { get; set; }
    public int BlackPoints { get; set; }
    public string? Source { get; set; }
    public string? PhotoPath { get; set; }
    public string? AiJson { get; set; }
    public Guid? SuggestedDriverId { get; set; }
    public Guid? SuggestedDayId { get; set; }
    public string? SuggestionNote { get; set; }
    public Guid? DriverId { get; set; }
    /// <summary>ToCheck, Confirmed or Dismissed.</summary>
    public string Status { get; set; } = "ToCheck";
    public Guid? ConfirmedById { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
    public string? Notes { get; set; }
    public Guid? CreatedById { get; set; }
}

/// <summary>v0.13.41: how a helper (labourer) did: the driver rates each helper at the end of the day (DayId set),
/// the supervisor once a month (Month set). 3 = good, 2 = OK, 1 = poor.</summary>
public class FleetHelperRating : Entity
{
    public Guid HelperId { get; set; }
    public Guid? DayId { get; set; }
    public string? Month { get; set; }
    public Guid RaterId { get; set; }
    /// <summary>Driver or Supervisor.</summary>
    public string Source { get; set; } = "Driver";
    public int Rating { get; set; }
    public string? Note { get; set; }
}


/// <summary>v0.15.7 (agreed 25 Dec 2026): the road speed limit at a place (about 200 m square), from TomTom, kept so each
/// place is asked once. LimitKmh null = TomTom knows no limit there.</summary>
public class RoadLimit
{
    public string Cell { get; set; } = "";
    public int? LimitKmh { get; set; }
    public DateTime CheckedUtc { get; set; }
}


/// <summary>v0.16.1 (agreed 25 Dec 2026): a weekly vehicle inspection - photos of each side and the AC, damages found by
/// Tarahum AI and confirmed by the inspector, two signatures, and the damage-responsibility declaration.</summary>
public class VehicleInspection : Entity
{
    public Guid VehicleId { get; set; }
    public string VehicleKind { get; set; } = "fleet";
    public string Plate { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateOnly? NextDate { get; set; }
    public double? OdometerKm { get; set; }
    public string? Notes { get; set; }
    public Guid? Inspector1Id { get; set; }
    public string? Inspector1Sign { get; set; }     // file path of the signature image
    public DateTime? Inspector1SignedUtc { get; set; }
    public Guid? Inspector2Id { get; set; }
    public string? Inspector2Sign { get; set; }
    public DateTime? Inspector2SignedUtc { get; set; }
    public string Status { get; set; } = "Draft";  // Draft | Done
    public int NewDamages { get; set; }
    public string? AiSummary { get; set; }
    public string? UsersBetween { get; set; }       // who had the vehicle since the last inspection (names)
    /// <summary>v0.16.5: marks on the 3D model [{id, x, y, z, zone, type, severity, note, isNew, source: ai|manual, photoId}].</summary>
    public string? MarksJson { get; set; }
}

/// <summary>v0.16.5 (agreed 25 Dec 2026): new damage found at an inspection, investigated: the inspector decides who was
/// responsible (from the people who had the vehicle since the last inspection) and a supervisor or admin confirms. A
/// confirmed "responsible" lowers that person's Vehicle care score.</summary>
public class DamageCase : Entity
{
    public Guid InspectionId { get; set; }
    public Guid VehicleId { get; set; }
    public string Plate { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateOnly? SinceDate { get; set; }
    public string Description { get; set; } = "";
    public string Severity { get; set; } = "minor";     // the worst new damage: minor | medium | major
    public string Status { get; set; } = "Open";         // Open | Proposed | Confirmed
    public string? CandidatesJson { get; set; }          // [{employeeId, name, role, days, km, detail}]
    public string? DecisionsJson { get; set; }           // [{employeeId, name, outcome: responsible|not|unknown, note}]
    public Guid? DecidedById { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public Guid? ConfirmedById { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
    public string? ConfirmNote { get; set; }
}

public class InspectionPhoto : Entity
{
    public Guid InspectionId { get; set; }
    public string Side { get; set; } = "";         // Front | Back | Left | Right | AC | Other
    public string PhotoPath { get; set; } = "";
    public string? DamagesJson { get; set; }        // [{type, where, severity, isNew, confirmed}]
    public string? Note { get; set; }
}

/// <summary>v0.16.1: the weekly preventive-maintenance checklist (toolbox, fire extinguisher, first aid kit, triangle,
/// sticker, inside cleaning) with corrective actions that stay open until fixed.</summary>
public class VehicleCheck : Entity
{
    public Guid VehicleId { get; set; }
    public string VehicleKind { get; set; } = "fleet";
    public string Plate { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateOnly? NextDate { get; set; }
    public Guid? DriverId { get; set; }
    public Guid? InspectorId { get; set; }
    public string ItemsJson { get; set; } = "[]";   // [{key, label, ok, note, photo, fixedUtc, fixedById}]
    public string? CorrectiveAction { get; set; }
    public int OpenIssues { get; set; }
}


/// <summary>v0.17.3 (agreed with Faraz Moula, 26 Dec 2026): one item on the fleet supervisors' to-do list (documents running out,
/// oil change and service, the monthly ENOC statement, the weekly fines and Salik check, planning tomorrow). It is reminded
/// 30, 7 and 1 day before and every day once overdue, closes by itself when the upload or record is made, and the admin is
/// told when it is 3 days overdue.</summary>
public class SupervisorTask : Entity
{
    public string Key { get; set; } = "";
    public string Kind { get; set; } = "";          // Document | Licence | Oil | Service | Enoc | Fines | Plan
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string? Link { get; set; }
    public Guid? VehicleId { get; set; }
    public Guid? EmployeeId { get; set; }
    public DateOnly? DueDate { get; set; }
    public double? DueKm { get; set; }
    public double? NowKm { get; set; }
    public bool Done { get; set; }
    public DateTime? DoneUtc { get; set; }
    public Guid? DoneById { get; set; }
    public string? DoneNote { get; set; }
    public string? RemindedStages { get; set; }     // e.g. "30,7,1,od:2026-12-27"
    public DateTime? EscalatedUtc { get; set; }
}

// ---------------------------------------------------------------------------------------------------------------------------------
// v0.17.32 (agreed with Faraz Moula, 28 Dec 2026): job roles beyond the fleet (clothes and furniture display, reception eligibility
// check, assisting staff, donor calls), each with its own duties and KPI weights. Employees are given one or more roles (with a
// share of their score, and dates for a daily help assignment); what they did each day is in the work log, written by Tarahum AI
// when they tell it, by the quick daily form, or counted by the system.

/// <summary>A job role and its KPIs (KpisJson: [{key, label, labelAr, kind: count|check|rating|auto, target, weight, hint}]).</summary>
public class JobRole : Entity
{
    public string Name { get; set; } = "";
    public string? NameAr { get; set; }
    public string? Description { get; set; }
    public string KpisJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

/// <summary>An employee in a job role: SharePct of their score; From/To limit the days (a one-day help assignment has From = To).</summary>
public class JobAssignment : Entity
{
    public Guid EmployeeId { get; set; }
    public Guid JobRoleId { get; set; }
    public int SharePct { get; set; } = 100;
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Note { get; set; }
    public Guid? ById { get; set; }
}

/// <summary>One figure of one day's work (e.g. beneficiaries = 23, area_ready = 1, rating = 4). Source: ai | form | auto | rating.</summary>
public class WorkLog : Entity
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public Guid? JobRoleId { get; set; }
    public string Key { get; set; } = "";
    public decimal Value { get; set; }
    public string? Note { get; set; }
    public string Source { get; set; } = "form";
    public Guid? ById { get; set; }
}

/// <summary>v0.17.32: a reminder asked of Tarahum AI ("remind me at 4 pm to call the donor"), or a note kept on a donor or vehicle.</summary>
public class WorkNote : Entity
{
    public Guid EmployeeId { get; set; }
    public string Text { get; set; } = "";
    public DateTime? RemindUtc { get; set; }
    public DateTime? SentUtc { get; set; }
    public string? OnKind { get; set; }      // donor | vehicle | null
    public string? OnId { get; set; }        // donor job id / vehicle id
    public string? OnName { get; set; }
    public bool Done { get; set; }
}


/// <summary>v0.17.49 (agreed 29 Dec 2026): one vehicle's day from the Falcon tracker "Travel Summary" API (vans and Tarahum cars).</summary>
public class FalconDay
{
    public long Id { get; set; }
    public string Imei { get; set; } = "";
    public DateOnly Date { get; set; }
    public Guid? VehicleId { get; set; }
    public string? Plate { get; set; }
    public double RunningKm { get; set; }
    public double? StartOdo { get; set; }
    public double? EndOdo { get; set; }
    public DateTime? FirstOnUtc { get; set; }
    public DateTime? LastOffUtc { get; set; }
    public double RunMin { get; set; }
    public double IdleMin { get; set; }
    public double StopMin { get; set; }
    public double? MaxKmh { get; set; }
    public double? AvgKmh { get; set; }
    public int Speeding { get; set; }
    public int IdleCount { get; set; }
    public string? StartPlace { get; set; }
    public string? EndPlace { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>v0.17.52: the latest live state of a Falcon tracker (Object Status API).</summary>
public class FalconLive
{
    public string Imei { get; set; } = "";
    public Guid? VehicleId { get; set; }
    public string? Plate { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public double? SpeedKmh { get; set; }
    public bool? Ignition { get; set; }
    public string? Status { get; set; }
    public string? Place { get; set; }
    public DateTime? LastDataUtc { get; set; }
    public int InactiveDays { get; set; }
    public DateTime? SilentNotifiedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>v0.17.52: a stop of a vehicle from the Falcon "Stoppage Detail" API, and what it was (donor, yard, fuel, other).</summary>
public class FalconStop
{
    public long Id { get; set; }
    public string Imei { get; set; } = "";
    public Guid? VehicleId { get; set; }
    public DateTime ArrivalUtc { get; set; }
    public DateTime? DepartUtc { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public string? Place { get; set; }
    public double ParkMin { get; set; }
    public double IdleMin { get; set; }
    public string Kind { get; set; } = "other";     // donor | yard | fuel | other
    public Guid? JobId { get; set; }
    public string? JobName { get; set; }
    public Guid? DayId { get; set; }
}

/// <summary>v0.17.52: a driving violation from the Falcon "Eco Driving Detail" API (idling, speeding, harsh driving), on the person who drove.</summary>
public class FalconViolation
{
    public long Id { get; set; }
    public string Plate { get; set; } = "";
    public Guid? VehicleId { get; set; }
    public DateTime Utc { get; set; }
    public string Kind { get; set; } = "";
    public double DurationMin { get; set; }
    public int Points { get; set; }
    public string? Place { get; set; }
    public double? MaxKmh { get; set; }
    public Guid? DriverId { get; set; }
}


/// <summary>v0.17.66 (asked by Faraz Moula, 30 Dec 2026): one change made in pilot mode by a pilot user (or a pilot BMS handover),
/// so it can be taken back when pilot mode is switched off. Added = remove it; Modified / Deleted = put the old values back.</summary>
public class PilotChange : Entity
{
    public string Kind { get; set; } = "";        // Added | Modified | Deleted
    public string TypeName { get; set; } = "";    // the entity's full .NET type name
    public Guid EntityId { get; set; }
    public string? Json { get; set; }             // the values before the change (Modified / Deleted)
}


/// <summary>v0.17.85 (agreed 31 Dec 2026): what a warehouse staff member checked and added in Tarahum BMS → Warehouse stock-in
/// on one day (sent by BMS), so whoever is made warehouse staff is counted in performance.</summary>
public class WarehouseTally
{
    public long Id { get; set; }
    public string StaffName { get; set; } = "";
    public string? StaffUser { get; set; }
    public Guid? EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public int CheckedLines { get; set; }
    public int CheckedPieces { get; set; }
    public int AddedLines { get; set; }
    public int AddedPieces { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

// ---------------------------------------------------------------- v0.20.0 (asked by Faraz Moula, 1 Jan 2027)
/// <summary>The work one BMS person did on one day, read from Tarahum BMS (counts only). Legacy = from the old system's
/// imported visits (by staff name).</summary>
public class BmsDayActivity
{
    public long Id { get; set; }
    public int? BmsUserId { get; set; }
    public string Name { get; set; } = "";
    public Guid? EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public bool Legacy { get; set; }
    public int Served { get; set; }
    public int ServedFurniture { get; set; }
    public int ServedClothing { get; set; }
    public int ServedFood { get; set; }
    public int Checks { get; set; }
    public int Registered { get; set; }
    public int Cancelled { get; set; }
    public int Seconds { get; set; }
    public int Timed { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One person's performance record of one month (kept; the running month is refreshed every day).</summary>
public class PerformanceMonth
{
    public long Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string Month { get; set; } = "";        // yyyy-MM
    public int? Score { get; set; }
    public string Role { get; set; } = "";
    public string PartsJson { get; set; } = "[]";   // the parts of the score (label, points, weight)
    public string FactsJson { get; set; } = "{}";   // key figures of the month from both apps
    public bool Final { get; set; }
    public DateTime ComputedUtc { get; set; }
}

/// <summary>An appraisal a manager writes for one person, with Tarahum AI's help; printed as a Tarahum PDF for HR.</summary>
public class Appraisal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public Guid ManagerId { get; set; }
    public string FromMonth { get; set; } = "";     // yyyy-MM
    public string ToMonth { get; set; } = "";
    public string Status { get; set; } = "Draft";   // Draft | Final
    public string ScoresJson { get; set; } = "[]";  // monthly scores of the period (kept as they were)
    public string RatingsJson { get; set; } = "{}"; // the manager's 1-5 rating and comment for each of the 5 areas
    public decimal? Overall { get; set; }
    public string? Strengths { get; set; }
    public string? Improvements { get; set; }
    public string? Goals { get; set; }
    public string? ManagerComments { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinalUtc { get; set; }
    public bool Prepared { get; set; }                  // v0.20.2: the system has scored it and Tarahum AI has written it
    public string TranslationsJson { get; set; } = "{}"; // v0.20.2: the written text in the other language (for the PDF)
}

/// <summary>A developer job of Tarahum AI (super user): the steps it took, its answer and the code change it prepared.</summary>
public class DevTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ById { get; set; }
    public string Task { get; set; } = "";
    public string Status { get; set; } = "Working";   // Working | Done | Failed | Applying | Applied | RolledBack | Undone
    public string StepsJson { get; set; } = "[]";
    public string? Answer { get; set; }
    public string ChangesJson { get; set; } = "[]";   // edits: app, path, old, new / content
    public string? Diff { get; set; }
    public bool Tested { get; set; }
    public string? TestLog { get; set; }
    public string? AppliedRef { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
