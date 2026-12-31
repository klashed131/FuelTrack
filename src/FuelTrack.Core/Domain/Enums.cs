namespace FuelTrack.Core.Domain;

/// <summary>Manager = direct manager. ProcurementManager approves top-ups after the direct manager. Procurement processes (loads the card).</summary>
/// <summary>Developer = super user (everything incl. system settings); Admin = everyone's data + setup, no system settings.</summary>
public enum UserRole { Employee = 0, Manager = 1, Finance = 2, Admin = 3, Procurement = 4, ProcurementManager = 5, Developer = 6 }

public enum FuelGrade { EPlus91 = 91, Special95 = 95, Super98 = 98, Diesel = 1 }

public enum OdometerDisplayType { DigitalSegment = 0, DigitalTft = 1, Mechanical = 2 }

public enum TripStatus { Active = 0, Completed = 1, AutoEnded = 2, Cancelled = 3, PendingApproval = 4 }   // 4 = added later, waits for the manager

public enum DistanceSource { None = 0, Gps = 1, Odometer = 2, Route = 3 }   // v0.17.1: Route = road distance from start to end (no usable GPS or odometer)

public enum ReviewStatus { Pending = 0, Ok = 1, Flagged = 2, Reviewed = 3 }

public enum OdometerReadingKind { TripStart = 0, TripEnd = 1, FuelFill = 2, Manual = 3 }

public enum OcrConfidenceLevel { None = 0, Low = 1, Medium = 2, High = 3 }

public enum ReceiptStatus { Submitted = 0, Verified = 1, Rejected = 2 }

/// <summary>
/// Approval chain: PendingApproval (direct manager) → ManagerApproved (procurement manager) → Approved (ready to process) → ToppedUp (card loaded).
/// PendingJustification / InfoRequested = waiting for the employee to explain or upload documents.
/// </summary>
public enum RequestKind { TopUp = 0, Reimbursement = 1 }

public enum TopUpStatus { PendingJustification = 0, PendingApproval = 1, Approved = 2, Rejected = 3, InfoRequested = 4, ToppedUp = 5, ManagerApproved = 6 }

public enum FlagSeverity { Info = 0, Warning = 1, Critical = 2 }

public enum FlagStatus { Open = 0, Resolved = 1, Dismissed = 2 }

public enum PriceSource { Manual = 0, Auto = 1, Seed = 2 }

public enum FlagCode
{
    // Trip
    OdometerGpsMismatch,
    OdometerWentBackwards,
    GpsGap,
    MockLocation,
    OutsideWorkHours,
    WeekendTrip,
    TripAutoEnded,
    OdometerEdited,
    RouteDetour,
    LowOcrConfidence,
    // Receipt
    DuplicateReceipt,
    OverTankCapacity,
    FuelGradeMismatch,
    PriceMismatch,
    NoTripsAroundFill,
    ReceiptEdited,
    ReceiptMathMismatch,
    // Driver / card
    FrequentOdometerEdits,
    ConsumptionAboveNormal,
    SpendAboveExpected,
    EarlyTopUpRequest,
    // System
    FuelPriceMissing,
    // Receipt (added v0.7.2 - kept at the end so stored values don't change)
    ReceiptVehicleMismatch,
    ReceiptCustomerMismatch,
    ReceiptDetailsMismatch,
    ManualTrip,
    // added v0.9.6 (kept at the end)
    ImpossibleOdometer,
    // added v0.13: Tarahum AI checks of the photos (kept at the end)
    AiOdometerDiffers,
    AiPhotoSuspicious,
    AiReceiptDiffers,
    AiNotFuelReceipt,
    AiRegistrationDiffers,
    // added v0.14.0: odometer-based fuel statement (kept at the end)
    FuelNotExplainedByKm,
    PersonalFuelOwed,
    // added v0.17.1 (kept at the end)
    DistanceFromRoute
}

// ---------- Fleet (vans / pickups, v0.10) ----------
/// <summary>Fleet job of an employee, set in employee access. Separate from the sign-in role.</summary>
public enum FleetRole { None = 0, Driver = 1, Helper = 2, Supervisor = 3 }
public enum FleetFuel { Petrol = 0, Diesel = 1 }
public enum FleetDayStatus { Active = 0, Completed = 1 }
/// <summary>Donor collection state. v0.12: Arrived = at the door, waiting for the donor; Loading = the team is loading.</summary>
public enum FleetJobStatus { Pending = 0, Arrived = 1, Collected = 2, NotAvailable = 3, Rescheduled = 4, Cancelled = 5, Rejected = 6, Loading = 7, StockIn = 8 }

// ---------- Fleet collections (v0.12) ----------
/// <summary>Condition of a collected item. Only New, Excellent and Good are collected (Tarahum rule: nothing below 65%).</summary>
public enum ItemCondition { New = 0, Excellent = 1, Good = 2, Rejected = 3, Fair = 4 }   // Fair: v0.17.71 (agreed 31 Dec 2026)
public enum RejectReason { None = 0, Damaged = 1, TooOld = 2, NotFitToDistribute = 3, Other = 4, NotWorking = 5 }
public enum FleetVehicleStatus { InUse = 0, Workshop = 1, OffRoad = 2 }
/// <summary>A line on a vehicle's timeline.</summary>
public enum VehicleRecordKind { Service = 0, Repair = 1, Registration = 2, Insurance = 3, Permit = 4, Purchase = 5, Fine = 6, Tyres = 7, Accident = 8, Other = 9, CarWash = 10, Fuel = 11 }   // v0.17.15: car wash and petrol bills
