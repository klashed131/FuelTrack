using FuelTrack.Core.Domain;
using FuelTrack.Core.Ocr;

namespace FuelTrack.Server.Contracts;

// ---------- Auth ----------
public record LoginRequest(string EmployeeNo, string Password);
public record RefreshRequest(string RefreshToken);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record MeDto(Guid Id, string EmployeeNo, string FullName, UserRole Role, string? Department, bool MustChangePassword, bool IsDriver, bool IsSuperUser = false, DateTime? LocationConsentUtc = null, FleetRole FleetRole = FleetRole.None, bool IsVehicleInspector = false, bool HasJobRoles = false, bool HasReports = false);

// ---------- Sync (phone → server) ----------
public record SyncPush(
    string DeviceId,
    string? Platform,
    string? AppVersion,
    List<TripDto>? Trips,
    List<TripStopDto>? Stops,
    List<GpsPointDto>? GpsPoints,
    List<OdometerReadingDto>? OdometerReadings,
    List<ReceiptDto>? Receipts);

public record TripDto(
    Guid Id, Guid VehicleId, string? Purpose, string? ClientOrProject, TripStatus Status,
    DateTime StartUtc, DateTime? EndUtc,
    double StartLat, double StartLng, string? StartPlace,
    double? EndLat, double? EndLng, string? EndPlace,
    Guid? StartOdometerReadingId, Guid? EndOdometerReadingId,
    int IdleAlertsCount, bool MockLocationDetected,
    bool IsPersonal = false, bool StartedFromHome = false, bool EndedAtHome = false, string? Destination = null, string? AwayChoice = null);

public record TripStopDto(Guid Id, Guid TripId, double Lat, double Lng, string? PlaceName, DateTime ArrivedUtc, DateTime? LeftUtc, string? Note);

public record GpsPointDto(Guid TripId, DateTime T, double Lat, double Lng, double? Acc, double? Speed, bool Mock);

public record OdometerReadingDto(
    Guid Id, Guid VehicleId, Guid? TripId, OdometerReadingKind Kind, DateTime CapturedUtc,
    double? Lat, double? Lng, double? OcrValueKm, OcrConfidenceLevel OcrConfidence,
    List<OcrText>? OcrTexts, double? ExpectedValueKm, double ConfirmedValueKm);

public record ReceiptDto(
    Guid Id, Guid VehicleId, Guid? FuelCardId, string? ReceiptNumber, string? StationName, DateTime ReceiptUtc,
    FuelGrade? FuelGrade, double Litres, decimal PricePerLitre, decimal TotalAed, bool IsFullTank, double? OdometerKm,
    double? UploadLat, double? UploadLng, string? OcrRawText, bool WasEdited, bool IsPersonal = false);

public record FlagDto(Guid Id, FlagCode Code, FlagSeverity Severity, string Message, FlagStatus Status, Guid? TripId, Guid? ReceiptId, DateTime CreatedUtc);

public record TripResultDto(Guid Id, double? FinalDistanceKm, DistanceSource Source, double? EstimatedLitres, decimal? EstimatedCostAed,
    ReviewStatus ReviewStatus, List<FlagDto> Flags);

public record SyncPushResult(DateTime ServerUtc, int Trips, int Stops, int GpsPoints, int OdometerReadings, int Receipts,
    List<TripResultDto> TripResults, List<Guid> PhotosNeeded, List<string> Errors, string? Message = null);

// ---------- Sync (server → phone) ----------
public record VehicleDto(Guid Id, string PlateNumber, string Make, string Model, int? Year, FuelGrade FuelGrade,
    double TankCapacityLitres, double RatedLPer100Km, double? LearnedLPer100Km, double? LastOdometerKm,
    OdometerDisplayType OdometerDisplayType, int OdometerDigitCount,
    double OdoRegionX, double OdoRegionY, double OdoRegionW, double OdoRegionH, bool HasReferencePhoto,
    double? FigureLPer100Km = null, string? FigureSource = null, double? UaeFactor = null, string? Ownership = null);

public record CardDto(Guid Id, string Provider, string CardLast4, string? Label, decimal StandardTopUpAed, decimal EstimatedBalanceAed);

public record PriceDto(DateOnly Month, FuelGrade Grade, decimal PriceAed);

public record AppConfigDto(int IdleAlertMinutes, double OdometerGpsTolerancePct, string[] ServerAddresses);

public record NotificationDto(Guid Id, string Title, string Body, string? Link, bool IsRead, DateTime CreatedUtc);

public record SyncPull(DateTime ServerUtc, MeDto Me, List<VehicleDto> Vehicles, List<CardDto> Cards, List<PriceDto> Prices,
    AppConfigDto Config, List<TripResultDto> RecentTrips, List<NotificationDto> Notifications);

// ---------- Phone-side setup ----------
public record VehicleUpsert(string PlateNumber, string Make, string Model, int? Year, FuelGrade FuelGrade,
    double TankCapacityLitres, double RatedLPer100Km, double? CityFactor, double? EngineLitres = null, int? Cylinders = null,
    string? FigureSource = null, string? FigureFrom = null, string? Ownership = null, Guid? MainUserId = null);   // v0.15: car type

public record OdometerProfileUpdate(OdometerDisplayType DisplayType, int DigitCount, double X, double Y, double W, double H);

public record OdometerCheckRequest(Guid VehicleId, List<OcrText> Texts, double? GpsKmSinceLast);

// ---------- Top-ups ----------
public record TopUpPreviewRequest(Guid FuelCardId);
public record TopUpSubmit(Guid? Id, Guid FuelCardId, decimal Amount, string? Justification, string? SettleMethod = null);
public record TopUpJustify(string Justification);
public record TopUpActionRequest(string Action, string? Note, decimal? Amount);
public record TopUpLoaded(decimal? AmountAed, string? Reference, string? Note);
public record BrandingUpdate(string OrganizationName);

// ---------- Review ----------
public record ReviewRequest(string? Note, bool Accept);
public record ResolveFlagRequest(bool Dismiss, string? Note);

// ---------- Admin ----------
public record EmployeeUpsert(string EmployeeNo, string FullName, string? Email, string? Phone, string? Department,
    UserRole Role, Guid? ManagerId, bool IsDriver, bool IsActive, string? NewPassword, string? JobTitle = null, bool? IsSuperUser = null, bool? NoCarForWork = null, FleetRole? FleetRole = null, bool? IsVehicleInspector = null, string? LicenceExpiry = null);

/// <summary>Live position from the phone during a trip; Stop = trip ended.</summary>
public record LivePing(Guid? TripId, double Lat, double Lng, double? SpeedKmh, bool Stop = false);

/// <summary>One row of the HR employee list (Excel).</summary>
public record ImportRow(string EmployeeNo, string FullName, string? Department, string? JobTitle, string? ManagerName, string? Email);
public record EmployeeImport(List<ImportRow> Rows, string? ProcurementManagerNo, string? ProcurementNo);

public record CardUpsert(string CardLast4, string? Label, Guid? AssignedEmployeeId, decimal StandardTopUpAed, bool IsActive, string? Provider);

public record ManualTopUp(decimal AmountAed, DateTime? TopUpUtc, string? Notes);

public record PriceSet(int Year, int Month, FuelGrade Grade, decimal PriceAed);

public record AdminVehicleUpsert(Guid? EmployeeId, string PlateNumber, string Make, string Model, int? Year, FuelGrade FuelGrade,
    double TankCapacityLitres, double RatedLPer100Km, double? CityFactor, int? OdometerDigitCount, bool IsActive,
    string? FigureSource = null, string? FigureFrom = null, string? Ownership = null);
