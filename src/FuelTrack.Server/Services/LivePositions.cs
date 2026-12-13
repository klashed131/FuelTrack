using System.Collections.Concurrent;

namespace FuelTrack.Server.Services;

/// <summary>Where staff are while a trip is running (sent by the phone about once a minute; kept in memory only).
/// Nothing is recorded when no trip is running.</summary>
public record LivePosition(Guid EmployeeId, Guid? TripId, double Lat, double Lng, double? SpeedKmh, DateTime Utc);

public class LivePositions
{
    private readonly ConcurrentDictionary<Guid, LivePosition> _all = new();
    public void Set(LivePosition p) => _all[p.EmployeeId] = p;
    public void Clear(Guid employeeId) => _all.TryRemove(employeeId, out _);
    /// <summary>Position if updated in the last 10 minutes.</summary>
    public LivePosition? Get(Guid employeeId) =>
        _all.TryGetValue(employeeId, out var p) && (DateTime.UtcNow - p.Utc).TotalMinutes <= 10 ? p : null;
}
