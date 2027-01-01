using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<FuelCard> FuelCards => Set<FuelCard>();
    public DbSet<CardTopUp> CardTopUps => Set<CardTopUp>();
    public DbSet<FuelSettlement> FuelSettlements => Set<FuelSettlement>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<TripStop> TripStops => Set<TripStop>();
    public DbSet<GpsPoint> GpsPoints => Set<GpsPoint>();
    public DbSet<OdometerReading> OdometerReadings => Set<OdometerReading>();
    public DbSet<FuelReceipt> FuelReceipts => Set<FuelReceipt>();
    public DbSet<TopUpRequest> TopUpRequests => Set<TopUpRequest>();
    public DbSet<AgreementVersion> AgreementVersions => Set<AgreementVersion>();
    public DbSet<AgreementSignature> AgreementSignatures => Set<AgreementSignature>();
    public DbSet<AllowanceApproval> AllowanceApprovals => Set<AllowanceApproval>();
    public DbSet<Flag> Flags => Set<Flag>();
    public DbSet<FuelPrice> FuelPrices => Set<FuelPrice>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<DeviceSync> DeviceSyncs => Set<DeviceSync>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<PilotChange> PilotChanges => Set<PilotChange>();   // v0.17.66 pilot mode
    public DbSet<Place> Places => Set<Place>();
    public DbSet<FleetVehicle> FleetVehicles => Set<FleetVehicle>();
    public DbSet<FleetDay> FleetDays => Set<FleetDay>();
    public DbSet<FleetPoint> FleetPoints => Set<FleetPoint>();
    public DbSet<FleetDutyPoint> FleetDutyPoints => Set<FleetDutyPoint>();
    public DbSet<FleetStop> FleetStops => Set<FleetStop>();
    public DbSet<FleetJob> FleetJobs => Set<FleetJob>();
    public DbSet<FleetVehicleRecord> FleetVehicleRecords => Set<FleetVehicleRecord>();
    public DbSet<FleetCall> FleetCalls => Set<FleetCall>();
    public DbSet<FleetDonorPin> FleetDonorPins => Set<FleetDonorPin>();
    public DbSet<VoiceNote> VoiceNotes => Set<VoiceNote>();
    public DbSet<FleetItem> FleetItems => Set<FleetItem>();
    public DbSet<FleetFine> FleetFines => Set<FleetFine>();
    public DbSet<FleetHelperRating> FleetHelperRatings => Set<FleetHelperRating>();
    public DbSet<FleetReport> FleetReports => Set<FleetReport>();
    public DbSet<FleetFuelFill> FleetFuelFills => Set<FleetFuelFill>();
    public DbSet<FalconDay> FalconDays => Set<FalconDay>();   // v0.17.49
    public DbSet<FalconLive> FalconLives => Set<FalconLive>();   // v0.17.52
    public DbSet<FalconStop> FalconStops => Set<FalconStop>();
    public DbSet<WarehouseTally> WarehouseTallies => Set<WarehouseTally>();
    public DbSet<FalconViolation> FalconViolations => Set<FalconViolation>();
    public DbSet<FleetUnload> FleetUnloads => Set<FleetUnload>();
    public DbSet<JobRole> JobRoles => Set<JobRole>();             // v0.17.32
    public DbSet<JobAssignment> JobAssignments => Set<JobAssignment>();
    public DbSet<WorkLog> WorkLogs => Set<WorkLog>();
    public DbSet<WorkNote> WorkNotes => Set<WorkNote>();
    public DbSet<SystemProblem> SystemProblems => Set<SystemProblem>();
    public DbSet<RoadLimit> RoadLimits => Set<RoadLimit>();   // v0.15.7
    public DbSet<VehicleInspection> VehicleInspections => Set<VehicleInspection>();   // v0.16.1
    public DbSet<InspectionPhoto> InspectionPhotos => Set<InspectionPhoto>();
    public DbSet<VehicleCheck> VehicleChecks => Set<VehicleCheck>();
    public DbSet<SupervisorTask> SupervisorTasks => Set<SupervisorTask>();
    public DbSet<DamageCase> DamageCases => Set<DamageCase>();   // v0.16.5
    public DbSet<VehicleCustody> VehicleCustodies => Set<VehicleCustody>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<TrackerPoint> TrackerPoints => Set<TrackerPoint>();
    public DbSet<TrackerImport> TrackerImports => Set<TrackerImport>();
    public DbSet<BmsDayActivity> BmsDayActivities => Set<BmsDayActivity>();   // v0.20.0
    public DbSet<PerformanceMonth> PerformanceMonths => Set<PerformanceMonth>();
    public DbSet<Appraisal> Appraisals => Set<Appraisal>();
    public DbSet<DevTask> DevTasks => Set<DevTask>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Ids are created on the phone, never by the database
        foreach (var type in new[] { typeof(Employee), typeof(Vehicle), typeof(FuelCard), typeof(CardTopUp), typeof(Trip),
                     typeof(TripStop), typeof(OdometerReading), typeof(FuelReceipt), typeof(TopUpRequest), typeof(Flag), typeof(Notification) })
            b.Entity(type).Property(nameof(Entity.Id)).ValueGeneratedNever();

        b.Entity<Employee>(e =>
        {
            e.HasIndex(x => x.EmployeeNo).IsUnique();
            e.Property(x => x.EmployeeNo).HasMaxLength(50);
            e.Property(x => x.FullName).HasMaxLength(200);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Phone).HasMaxLength(50);
            e.Property(x => x.Department).HasMaxLength(100);
            e.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Vehicle>(e =>
        {
            e.Property(x => x.PlateNumber).HasMaxLength(30);
            e.Property(x => x.Make).HasMaxLength(60);
            e.Property(x => x.Model).HasMaxLength(60);
            e.HasIndex(x => x.PlateNumber);
            e.HasOne(x => x.Employee).WithMany(x => x.Vehicles).HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<FuelCard>(e =>
        {
            e.Property(x => x.CardLast4).HasMaxLength(4);
            e.Property(x => x.StandardTopUpAed).HasPrecision(10, 2);
            e.HasOne(x => x.AssignedEmployee).WithMany().HasForeignKey(x => x.AssignedEmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CardTopUp>(e =>
        {
            e.Property(x => x.AmountAed).HasPrecision(10, 2);
            e.HasOne(x => x.FuelCard).WithMany().HasForeignKey(x => x.FuelCardId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.FuelCardId, x.TopUpUtc });
        });

        b.Entity<Trip>(e =>
        {
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vehicle).WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Stops).WithOne().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.FuelPriceAed).HasPrecision(6, 3);
            e.Property(x => x.EstimatedCostAed).HasPrecision(10, 2);
            e.HasIndex(x => new { x.EmployeeId, x.StartUtc });
            e.HasIndex(x => new { x.VehicleId, x.StartUtc });
        });

        b.Entity<GpsPoint>(e =>
        {
            e.HasOne<Trip>().WithMany().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.TripId, x.TimestampUtc }).IsUnique();
        });

        b.Entity<OdometerReading>(e =>
        {
            e.HasIndex(x => new { x.VehicleId, x.CapturedUtc });
            e.HasIndex(x => x.TripId);
        });

        b.Entity<FuelReceipt>(e =>
        {
            e.Property(x => x.PricePerLitre).HasPrecision(6, 3);
            e.Property(x => x.TotalAed).HasPrecision(10, 2);
            e.Property(x => x.ReceiptNumber).HasMaxLength(60);
            e.Property(x => x.StationName).HasMaxLength(150);
            e.Property(x => x.ImageHash).HasMaxLength(64);
            e.HasIndex(x => new { x.EmployeeId, x.ReceiptUtc });
            e.HasIndex(x => x.ImageHash);
            e.HasIndex(x => x.ReceiptNumber);
        });

        b.Entity<TopUpRequest>(e =>
        {
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            foreach (var p in new[] { nameof(TopUpRequest.RequestedAmountAed), nameof(TopUpRequest.LastTopUpAed),
                         nameof(TopUpRequest.ReceiptsTotalAed), nameof(TopUpRequest.ExpectedCostAed), nameof(TopUpRequest.EstimatedCardBalanceAed),
                         nameof(TopUpRequest.NonWorkAed), nameof(TopUpRequest.ClaimHistoryAed) })
                e.Property(p).HasPrecision(10, 2);
            e.HasIndex(x => new { x.Status, x.CreatedUtc });
        });

        b.Entity<Flag>(e =>
        {
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasIndex(x => new { x.EmployeeId, x.Status });
            e.HasIndex(x => x.TripId);
            e.HasIndex(x => x.ReceiptId);
        });

        b.Entity<FuelPrice>(e =>
        {
            e.Property(x => x.PriceAed).HasPrecision(6, 3);
            e.HasIndex(x => new { x.Month, x.Grade }).IsUnique();
        });

        b.Entity<Notification>(e => e.HasIndex(x => new { x.RecipientId, x.IsRead }));
        b.Entity<DeviceSync>(e => e.HasIndex(x => new { x.EmployeeId, x.DeviceId }).IsUnique());
        b.Entity<AuditLog>(e => e.HasIndex(x => x.Utc));
        // v0.8.1: lookups used on every page / app start
        b.Entity<AgreementSignature>(e => e.HasIndex(x => new { x.EmployeeId, x.VersionNo }));
        b.Entity<AllowanceApproval>(e => e.HasIndex(x => new { x.EmployeeId, x.Month }));
        b.Entity<FuelReceipt>(e => e.HasIndex(x => new { x.VehicleId, x.ReceiptUtc }));
        b.Entity<TopUpRequest>(e => e.HasIndex(x => new { x.Kind, x.EmployeeId }));
        b.Entity<AppSetting>(e => e.HasKey(x => x.Key));
        b.Entity<Place>(e => e.Property(x => x.Name).HasMaxLength(120));
        // Fleet (v0.10)
        b.Entity<FleetVehicle>(e => { e.Property(x => x.PlateNo).HasMaxLength(30); e.Property(x => x.Name).HasMaxLength(120); e.Property(x => x.Type).HasMaxLength(30); });
        b.Entity<FleetDay>(e => { e.HasIndex(x => new { x.DriverId, x.StartUtc }); e.HasIndex(x => x.Status); e.Property(x => x.FuelCostAed).HasPrecision(10, 2); });
        b.Entity<FleetPoint>(e => e.HasIndex(x => new { x.DayId, x.Utc }));
        b.Entity<FleetDutyPoint>(e => e.HasIndex(x => new { x.EmployeeId, x.Utc }));
        b.Entity<FleetUnload>(e => { e.HasIndex(x => x.DayId); e.Property(x => x.FuelAed).HasPrecision(12, 2); });
        b.Entity<TrackerPoint>(e => { e.HasIndex(x => new { x.Plate, x.Utc }).IsUnique(); e.Property(x => x.Plate).HasMaxLength(20); });
        b.Entity<PushDevice>(e => { e.HasIndex(x => x.Token).IsUnique(); e.Property(x => x.Token).HasMaxLength(200); });
        b.Entity<VehicleCustody>(e => e.HasIndex(x => new { x.VehicleId, x.TakenUtc }));
        b.Entity<VehicleInspection>(e => { e.HasIndex(x => new { x.VehicleId, x.Date }); e.Property(x => x.Plate).HasMaxLength(40); });
        b.Entity<InspectionPhoto>(e => e.HasIndex(x => x.InspectionId));
        b.Entity<SupervisorTask>(e => { e.HasIndex(x => x.Key).IsUnique(); e.HasIndex(x => x.Done); e.Property(x => x.Key).HasMaxLength(200); e.Property(x => x.Kind).HasMaxLength(20); });   // v0.17.3
        b.Entity<DamageCase>(e => { e.HasIndex(x => new { x.VehicleId, x.Status }); e.Property(x => x.Plate).HasMaxLength(40); });
        b.Entity<VehicleCheck>(e => { e.HasIndex(x => new { x.VehicleId, x.Date }); e.Property(x => x.Plate).HasMaxLength(40); });
        b.Entity<RoadLimit>(e => { e.HasKey(x => x.Cell); e.Property(x => x.Cell).HasMaxLength(40); });   // v0.15.7
        b.Entity<SystemProblem>(e => { e.HasIndex(x => new { x.Key, x.ResolvedUtc }); e.Property(x => x.Key).HasMaxLength(200); e.Property(x => x.Title).HasMaxLength(300); });
        b.Entity<FuelSettlement>(e => { e.HasIndex(x => new { x.EmployeeId, x.Utc }); e.Property(x => x.Aed).HasPrecision(12, 2); });
        b.Entity<TopUpRequest>(e => e.Property(x => x.OwedAed).HasPrecision(12, 2));
        b.Entity<FleetStop>(e => e.HasIndex(x => x.DayId));
        b.Entity<FleetJob>(e => { e.HasQueryFilter(x => x.ArchivedUtc == null && x.Status != FleetJobStatus.StockIn); /* v0.17.64: stock-in entries are not donor visits */ e.HasIndex(x => new { x.Date, x.DriverId }); e.Property(x => x.DonorName).HasMaxLength(200); });
        // Fleet collections (v0.12)
        b.Entity<FleetJob>(e => e.Property(x => x.LegFuelAed).HasPrecision(10, 2));
        b.Entity<FleetVehicle>(e => { e.Property(x => x.PurchasePriceAed).HasPrecision(12, 2); e.Property(x => x.MarketValueLowAed).HasPrecision(12, 2); e.Property(x => x.MarketValueHighAed).HasPrecision(12, 2); });
        b.Entity<FleetVehicleRecord>(e => { e.HasIndex(x => new { x.VehicleId, x.Date }); e.HasIndex(x => x.ExpiryDate); e.Property(x => x.CostAed).HasPrecision(12, 2); e.Property(x => x.Title).HasMaxLength(200); });
        b.Entity<FleetCall>(e => e.HasIndex(x => x.JobId));
        b.Entity<FleetDonorPin>(e => { e.HasIndex(x => x.DonorKey); e.Property(x => x.DonorKey).HasMaxLength(200); });
        b.Entity<VoiceNote>(e => { e.HasIndex(x => x.JobId); e.HasIndex(x => x.ItemId); e.Property(x => x.Id).ValueGeneratedNever(); });
        b.Entity<FleetItem>(e => { e.HasIndex(x => x.Code); e.HasIndex(x => x.Section); e.Property(x => x.Code).HasMaxLength(20); e.Property(x => x.Section).HasMaxLength(12); e.Property(x => x.Fingerprint).HasMaxLength(400); e.Property(x => x.AddedBy).HasMaxLength(120); e.Property(x => x.AddedSource).HasMaxLength(20); e.HasIndex(x => x.JobId); e.HasIndex(x => x.BmsSubmissionId); e.HasIndex(x => x.StockStatus); e.HasIndex(x => x.DayId); e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.UnitValueLowAed).HasPrecision(12, 2); e.Property(x => x.UnitValueHighAed).HasPrecision(12, 2); e.Property(x => x.Category).HasMaxLength(100); });
        b.Entity<FleetReport>(e => e.HasIndex(x => x.DayId));
        b.Entity<FleetFine>(e => { e.HasIndex(x => x.DriverId); e.HasIndex(x => x.Status); e.HasIndex(x => x.FineNo); e.Property(x => x.AmountAed).HasPrecision(10, 2);
            e.Property(x => x.Status).HasMaxLength(20); e.Property(x => x.FineNo).HasMaxLength(60); e.Property(x => x.PlateText).HasMaxLength(40); e.Property(x => x.Source).HasMaxLength(60); });
        b.Entity<FleetHelperRating>(e => { e.HasIndex(x => new { x.HelperId, x.DayId }); e.HasIndex(x => new { x.HelperId, x.Month }); e.Property(x => x.Month).HasMaxLength(7); e.Property(x => x.Source).HasMaxLength(20); });
        b.Entity<FalconLive>(e => { e.HasKey(x => x.Imei); e.Property(x => x.Imei).HasMaxLength(30); });
        b.Entity<BmsDayActivity>(e => { e.HasIndex(x => new { x.BmsUserId, x.Name, x.Date, x.Legacy }).IsUnique(); e.HasIndex(x => new { x.EmployeeId, x.Date }); e.Property(x => x.Name).HasMaxLength(150); });
        b.Entity<PerformanceMonth>(e => { e.HasIndex(x => new { x.EmployeeId, x.Month }).IsUnique(); e.Property(x => x.Month).HasMaxLength(7); e.Property(x => x.Role).HasMaxLength(60); });
        b.Entity<Appraisal>(e => { e.HasIndex(x => x.EmployeeId); e.HasIndex(x => x.ManagerId); e.Property(x => x.FromMonth).HasMaxLength(7); e.Property(x => x.ToMonth).HasMaxLength(7); e.Property(x => x.Status).HasMaxLength(12); e.Property(x => x.Overall).HasPrecision(4, 2); e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict); });
        b.Entity<DevTask>(e => { e.HasIndex(x => x.CreatedUtc); e.Property(x => x.Status).HasMaxLength(16); e.Property(x => x.AppliedRef).HasMaxLength(60); });
        b.Entity<WarehouseTally>(e => { e.HasIndex(x => new { x.StaffName, x.Date }).IsUnique(); e.HasIndex(x => x.EmployeeId); e.Property(x => x.StaffName).HasMaxLength(100); e.Property(x => x.StaffUser).HasMaxLength(100); });
        b.Entity<FalconStop>(e => { e.HasIndex(x => new { x.Imei, x.ArrivalUtc }).IsUnique(); e.HasIndex(x => x.DayId); e.Property(x => x.Imei).HasMaxLength(30); e.Property(x => x.Kind).HasMaxLength(20); });
        b.Entity<FalconViolation>(e => { e.HasIndex(x => new { x.Plate, x.Utc, x.Kind }).IsUnique(); e.HasIndex(x => new { x.DriverId, x.Utc }); e.Property(x => x.Plate).HasMaxLength(30); e.Property(x => x.Kind).HasMaxLength(40); });
        b.Entity<FalconDay>(e => { e.HasIndex(x => new { x.Imei, x.Date }).IsUnique(); e.HasIndex(x => new { x.VehicleId, x.Date }); e.Property(x => x.Imei).HasMaxLength(30); });
        b.Entity<FleetFuelFill>(e => { e.HasIndex(x => x.ImportKey).IsUnique(); e.HasIndex(x => new { x.VehicleId, x.Utc }); e.Property(x => x.AmountAed).HasPrecision(10, 2); e.Property(x => x.ImportKey).HasMaxLength(200); });
    }

    // v0.17.66 (asked 30 Dec 2026): pilot mode - every change a pilot user makes is noted, so switching pilot mode off removes it
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { NoteStock(); NotePilot(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) { NoteStock(); NotePilot(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
    // v0.17.71 (agreed 31 Dec 2026): each piece gets its code, section and fingerprint, and its value follows the fair price list
    private static long _codeSeq = -1;
    private static readonly object _codeLock = new();
    public long NextCodeNumber()
    {
        lock (_codeLock)
        {
            if (_codeSeq < 0)
            {
                long max = 0;
                foreach (var c in Set<FleetItem>().IgnoreQueryFilters().AsNoTracking().Where(i => i.Code != null).Select(i => i.Code!).ToList())
                    if (c.Length > 5 && long.TryParse(c[^5..], out var n) && n > max) max = n;
                _codeSeq = max;
            }
            return ++_codeSeq;
        }
    }
    public static void ResetCodeNumbers() { lock (_codeLock) _codeSeq = -1; }
    private void NoteStock()
    {
        foreach (var e in ChangeTracker.Entries().ToList())
        {
            if (e.Entity is not FleetItem i || e.State is not (EntityState.Added or EntityState.Modified)) continue;
            StockFix(i);
            if (string.IsNullOrEmpty(i.Code)) i.Code = StockCatalog.Code(i.Category, i.Description, NextCodeNumber());
        }
    }
    /// <summary>Section, fingerprint and the fair value cap of one piece (the code is given by the caller).</summary>
    public static void StockFix(FleetItem i)
    {
        i.Section = StockCatalog.Section(i.Category, i.Description);
        var fp = StockCatalog.Fingerprint(i);
        i.Fingerprint = fp.Length > 400 ? fp[..400] : fp;
        var low = StockCatalog.FairUnit(i.Category, i.Description, i.Condition, i.UnitValueLowAed, i.Unit);
        if (low is not null && i.UnitValueLowAed is not null)
        {
            i.UnitValueLowAed = low;
            if (i.UnitValueHighAed is null || i.UnitValueHighAed > low * 1.5m) i.UnitValueHighAed = Math.Round(low.Value * 1.5m);
            if (i.UnitValueHighAed < low) i.UnitValueHighAed = low;
        }
    }
    private void NotePilot()
    {
        if (!FuelTrack.Server.Services.PilotState.Active) return;
        var notes = new List<PilotChange>();
        foreach (var e in ChangeTracker.Entries())
        {
            if (e.Entity is not Entity ent || e.Entity is PilotChange) continue;
            var kind = e.State switch { EntityState.Added => "Added", EntityState.Modified => "Modified", EntityState.Deleted => "Deleted", _ => null };
            if (kind is null) continue;
            string? json = null;
            if (kind != "Added")
                try { json = System.Text.Json.JsonSerializer.Serialize(e.OriginalValues.ToObject(), e.Entity.GetType(), FuelTrack.Server.Services.PilotState.Json); } catch { }
            notes.Add(new PilotChange { Kind = kind, TypeName = e.Entity.GetType().FullName ?? "", EntityId = ent.Id, Json = json });
        }
        if (notes.Count > 0) PilotChanges.AddRange(notes);
    }
}
